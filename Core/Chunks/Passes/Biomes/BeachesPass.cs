using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.OceanSandPlan;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

/// <summary>同一气候段的海滩、海床和水体由一个全局剖面决定。</summary>
public sealed class BeachesPass : BiomePass
{
    public BeachesPass() : base("Beaches", BiomeType.Ocean, 1.0f,
        category: PassCategory.TerrainShape, readScope: PassReadScope.GlobalLogicalWorld,
        writeScope: PassWriteScope.TargetChunkOnly,
        randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalBeachesVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        PassLayer? published = ApplyLayer(ctx, static layer =>
        {
            OceanBasin.Publish(layer);
        });
        // 原先已是空气或沙的格也属于海岸，不能只标记发生图格变化的部分。
        if (published?.Region._ocean.Value.Basin is OceanBasin basin)
        {
            int top = ctx.ChunkStartY, bottom = top + ctx.Geometry.Height;
            foreach (OceanBasin.Column column in basin.Page((int)ctx.RegionOwner.X, sample: false))
            {
                if (column.Top >= bottom || column.End <= top) continue;
                int x = column.X - ctx.RegionStartX;
                BiomeType biome = column.ScanEnd != 0 ? BiomeType.Ocean : BiomeType.Beach;
                for (int y = Math.Max(top, column.Top); y < Math.Min(bottom, column.End); y++) ctx.BiomeMap[x, ctx.LocalY(y)] = biome;
                ctx.Chunk.Dirty = true;
            }
        }
    }

    internal static void ShapeWater(ref TileSnapshot tile, (int Y, int Level, int Bed) column)
    {
        tile.WallType = 0;
        if (column.Y < column.Bed)
        {
            tile.HasTile = false;
            if (column.Y >= column.Level)
            {
                tile.LiquidAmount = column.Y == column.Level ? (byte)127 : byte.MaxValue;
                if (column.Y > column.Level && tile.LiquidType == LiquidID.Lava) tile.LiquidType = (ushort)LiquidID.Water;
            }
        }
        else if (column.Y > column.Level)
        {
            tile.TileType = TileID.Sand;
            tile.HasTile = true;
        }
    }

    // 母本最外侧的陡降段含左端31列、右端30列。连续海盆只使用自然岸坡和床厚。
    internal static (double Depth, int Bed)[] HalfProfile(Random random, (int Width, int Edge, bool Florida) half)
    {
        (double Depth, int Bed)[] columns = new (double, int)[half.Width];
        int count = 0;
        double depth = 1.0;
        for (int offset = 0; offset < columns.Length; offset++)
        {
            if (offset < half.Width - half.Edge)
            {
                count++;
                double scale = count switch
                {
                    < 3 => 0.2, < 6 => 0.15, < 9 => 0.1, < 15 => 0.07, < 50 => 0.05,
                    < 75 => 0.04, < 100 => 0.03, < 125 => 0.02, < 150 => 0.01,
                    < 175 => 0.005, < 200 => 0.001, < 230 => 0.01, < 235 => 0.05,
                    < 240 => 0.1, < 245 => 0.05, < 255 => 0.01, _ => 0.0
                };
                if (half.Florida) scale = count switch
                {
                    < 3 => 0.001, < 6 => 0.002, < 9 => 0.004, < 15 => 0.007, < 50 => 0.01,
                    < 75 => 0.014, < 100 => 0.019, < 125 => 0.027, < 150 => 0.038,
                    < 175 => 0.052, < 200 => 0.08, < 230 => 0.12, < 235 => 0.16,
                    < 240 => 0.27, < 245 => 0.43, < 255 => 0.6, _ => 0.0
                };
                if (count < 255) depth += random.Next(10, 20) * scale;
            }
            else depth += 1.0;
            columns[offset] = (depth, random.Next(15, 20));
        }
        return columns;
    }

    /// <summary>气候格定义完整海盆，区域只持有相交引用，剖面按横向区块页采样。</summary>
    internal sealed class OceanBasin
    {
        // 与BiomeStream.FindClimateSegment的气候格对齐，岸宽从中心返回的海洋区间推导。
        private const int ClimateWidth = BiomeStream.RegionWidth;
        private const int PageWidth = ChunkGeometry.DefaultWidth;
        private const int WaterSalt = 7503;
        private const int BedSalt = 7502;
        private const int SandSalt = 7501;
        private const int SurfaceClearance = 48;
        private const int MaxCap = 200 + 4;
        private const int CacheSlots = 256;
        private static readonly ConditionalWeakTable<TerrainProfile, Cell?[]> SharedCells = new();
        private readonly RegionalTerrain _region;
        private readonly long _origin;
        private readonly Cell?[] _sources;
        private readonly Column[]?[] _pages;
        private readonly PassLayer _dungeon;

        internal readonly record struct Column(int X, int Top, int End, int Water, int Bed,
            int ScanEnd);

        internal sealed record Cell(long Center, int Radius, int Side, int Water, BiomeSegment Ocean, ChunkRandomState Random)
        {
            internal (double Depth, int Bed)[] Half { get; } = CreateHalf(Random, (Ocean.Width / 2, Side));
            internal SandColumn[] Sand { get; } = SandProfile(new RegionalTileRunner.TrajectoryRandom(
                Random.HashRange(0, SandSalt, 0, int.MaxValue)), Radius);
        }

        internal static (double Depth, int Bed)[] CreateHalf(ChunkRandomState source, (int Width, int Side) shape)
        {
            Random random = new(source.HashRange(0, BedSalt, 0, int.MaxValue));
            int floridaSide = random.Next(4) == 0 ? random.Next(2) : -1;
            (int width, int side) = shape;
            int edge = side == 0 ? 31 : 30;
            (double Depth, int Bed)[] half = HalfProfile(random, (width, edge, side == floridaSide));
            // 母本只给出单岸。保留第一列入水和自然最深点，世界边缘的封口段不参与海心拼接。
            double floor = half[width - edge - 1].Depth;
            int shore = 0;
            while (shore < width - edge - 1 && half[shore].Depth * 0.75 <= 3.0) shore++;
            double start = half[shore].Depth;
            for (int i = shore + 1; i < width; i++)
            {
                // 岸边斜率为平均坡度的一半，海心切线水平。两岸共享剖面及原有沙床厚度。
                double t = (double)(i - shore) / (width - 1 - shore);
                double curve = t * (0.5 + t * (2.0 - 1.5 * t));
                half[i].Depth = start + (floor - start) * curve;
            }
            return half;
        }

        // 腐化早于海滩落地，只查来源格，不能要求海滩层或扫描图格。
        internal static bool Intersects(RegionalTerrain region, (int Left, int Right) interval)
        {
            Int128 origin = (Int128)region.RegionIndex * region.Settings.Width;
            return Intersects(region.Profile, (origin + interval.Left, origin + interval.Right));
        }

        internal static bool Intersects(TerrainProfile profile, (Int128 Left, Int128 Right) interval) =>
            FirstOverlap(profile, interval).HasValue;

        internal static (Int128 Left, Int128 Right)? FirstOverlap(TerrainProfile profile, (Int128 Left, Int128 Right) interval)
        {
            long first = ChunkGeometry.FloorDiv((long)Int128.Max(long.MinValue, interval.Left - BiomeStream.MaxBeachRadius), ClimateWidth);
            long last = ChunkGeometry.FloorDiv((long)Int128.Min(long.MaxValue, interval.Right - 1 + BiomeStream.MaxBeachRadius), ClimateWidth);
            (Int128 Left, Int128 Right)? found = null;
            for (long index = first; !found.HasValue && index <= last; index++)
            {
                long center = index * ClimateWidth + ClimateWidth / 2;
                if (profile.ClimateAt(center).Type != BiomeType.Ocean) continue;
                int radius = BiomeStream.OceanExtent(profile.Regions!, center).Radius;
                Int128 left = (Int128)center - radius, right = (Int128)center + radius;
                if (left < interval.Right && right > interval.Left) found = (left, right);
            }
            return found;
        }

        internal static int SeaLevel(TerrainProfile profile, BiomeSegment ocean)
        {
            ChunkRandomState random = new(profile.Regions!.Seed, ocean.StartX);
            // 基础地形已镜像同一半海的平台，母本只取起始列，不对两侧水位做事后协调。
            int floor = (int)profile.SampleContinuousLayers(ocean.StartX).Surface;
            return floor + random.HashRange(0, WaterSalt, 1, 5);
        }

        private OceanBasin(PassLayer layer)
        {
            _region = layer.Region;
            _origin = layer.RegionOriginX;
            int count = (_region.Settings.Width + PageWidth - 1) / PageWidth;
            _sources = new Cell?[count];
            _pages = new Column[]?[count];
            Array.Fill(_pages, Array.Empty<Column>());
            _dungeon = _region.RequireLayer(ChunkGenerator.RegionalDungeonVersion);
        }

        internal static void Publish(PassLayer layer)
        {
            OceanBasin basin = new(layer);
            OceanLayout layout = layer.Region._ocean.Value;
            layout.Basin = basin;
            HashSet<ChunkCoord> owners = new();
            foreach (Cell cell in layout.Cells) basin.Register(cell, owners);
            layer.VisitFootprint = basin.Visit;
            layer.BindSource(owners, basin.ApplyOwner);
        }

        internal static OceanLayout BuildPlan(RegionalTerrain region)
        {
            OceanLayout layout = new();
            Int128 origin = (Int128)region.RegionIndex * region.Settings.Width;
            const int reach = BiomeStream.MaxBeachRadius + ShellPilesPass.ShoreReach;
            long first = ChunkGeometry.FloorDiv((long)Int128.Max(long.MinValue, origin - reach), ClimateWidth);
            long last = ChunkGeometry.FloorDiv((long)Int128.Min(long.MaxValue, origin + region.Settings.Width - 1 + reach), ClimateWidth);
            for (long index = first; index <= last; index++)
            {
                Cell? cell = ResolveCell(region.Profile, index);
                if (cell == null) continue;
                layout.Cells.Add(cell);
                // 沙丘选址已排除海岸，此时首个实体格就是地形列顶。只记录材质段，不填洞或激活空气。
                int center = checked((int)(cell.Center - origin));
                int end = Math.Min(region.Settings.Width, center + cell.Radius);
                for (int x = Math.Max(0, center - cell.Radius); x < end; x++)
                {
                    int distance = x < center ? center - x - 1 : x - center;
                    SandColumn sand = cell.Sand[cell.Side == 0 ? distance : cell.Radius - 1 - distance];
                    int surface = (int)region.Surface[x], top = surface;
                    if (top * 2 >= region.WorldLayers.Surface + region.WorldLayers.Rock) continue;
                    int bottom = Math.Min(region.Settings.Height, top + sand.Thickness);
                    int skip = sand.Skip;
                    while (skip != 0)
                    {
                        int gap = surface + BitOperations.TrailingZeroCount((uint)skip);
                        layout.AddColumn(x, (top, gap));
                        top = gap + 1;
                        skip &= skip - 1;
                    }
                    layout.AddColumn(x, (top, bottom));
                }
            }
            return layout;
        }

        private static Cell? ResolveCell(TerrainProfile profile, long index)
        {
            Cell?[] cache = SharedCells.GetValue(profile, static _ => new Cell?[CacheSlots]);
            long axis = index * ClimateWidth + ClimateWidth / 2;
            int slot = (int)(index & (CacheSlots - 1));
            Cell? cell = Volatile.Read(ref cache[slot]);
            if (cell?.Center != axis)
            {
                BiomeSegment center = profile.ClimateAt(axis);
                if (center.Type != BiomeType.Ocean) return null;
                (int radius, _, int side) = BiomeStream.OceanExtent(profile.Regions!, axis);
                ChunkRandomState random = new(profile.Regions!.Seed, center.StartX);
                Cell candidate = new(axis, radius, side, SeaLevel(profile, center), center, random);
                Cell? prior = Interlocked.CompareExchange(ref cache[slot], candidate, cell);
                cell = prior?.Center == axis ? prior : candidate;
            }
            return cell;
        }

        private void Register(Cell cell, HashSet<ChunkCoord> owners)
        {
            OceanLayout layout = _region._ocean.Value;
            int width = _region.Settings.Width;
            int center = checked((int)unchecked(cell.Center - _origin));
            int first = Math.Max(0, center - cell.Radius), end = Math.Min(width, center + cell.Radius);
            // 海盆本身没有相交页时，离岸起点仍可能向本区投射卫星堆。
            int shell = 0;
            while (shell < cell.Half.Length && cell.Half[shell].Depth * 0.75 <= 3.0) shell++;
            for (int side = 0; side < 2; side++)
            {
                int axis = center - 1 + side, direction = side == 0 ? -1 : 1;
                int anchor = axis + direction * (cell.Half.Length - 1 - shell);
                long shore = cell.Center + (side == 0 ? -cell.Half.Length : cell.Half.Length - 1);
                if (anchor >= -ShellPilesPass.ShoreReach && anchor < width + ShellPilesPass.ShoreReach)
                    layout.Shores.Add((anchor, (int)_region.Profile.SampleContinuousLayers(shore).Surface, -direction));
            }
            if (first < end)
            {
                int top = Math.Max(0, Math.Min(_region._surfaceLow, cell.Water) - SurfaceClearance);
                int bottom = Math.Max(_region._surfaceHigh + MaxCap, cell.Water + (int)Math.Ceiling(cell.Half[^1].Depth) + 19);
                int lastY = Math.Min(_region.Settings.Height, bottom) - 1;
                for (int page = first / PageWidth; page <= (end - 1) / PageWidth; page++)
                {
                    // 海心最小间隔两格，两个最大半径之间仍有超过一页的空隙。
                    _sources[page] = cell;
                    _pages[page] = null;
                    for (int row = top / ChunkGeometry.DefaultHeight; row <= lastY / ChunkGeometry.DefaultHeight; row++)
                        owners.Add(new ChunkCoord(page, row));
                }
            }
        }

        internal ReadOnlySpan<Column> Page(int index, bool sample = true)
        {
            Column[]? page = Volatile.Read(ref _pages[index]);
            if (page == null && sample)
            {
                Cell cell = _sources[index]!;
                int center = checked((int)unchecked(cell.Center - _origin));
                int first = Math.Max(index * PageWidth, center - cell.Radius);
                int end = Math.Min((index + 1) * PageWidth, center + cell.Radius);
                page = new Column[end - first];
                for (int x = first; x < end; x++)
                {
                    int fromAxis = x < center ? center - x - 1 : x - center;
                    SandColumn sand = cell.Sand[cell.Side == 0 ? fromAxis : cell.Radius - 1 - fromAxis];
                    int surface = (int)_region.Surface[x];
                    int top = surface, scanEnd = 0, bed = surface;
                    if (fromAxis < cell.Half.Length)
                    {
                        (double depth, int cap) = cell.Half[cell.Half.Length - 1 - fromAxis];
                        bed = (int)Math.Ceiling(cell.Water + depth * 0.75 - 3.0);
                        scanEnd = (int)Math.Ceiling(cell.Water + depth + cap);
                        top = Math.Max(0, Math.Min(surface, cell.Water) - SurfaceClearance);
                    }
                    int bottom = Math.Min(_region.Settings.Height, Math.Max(scanEnd, surface + sand.Thickness));
                    page[x - first] = new Column(x, top, bottom, cell.Water, bed, scanEnd);
                }
                page = Interlocked.CompareExchange(ref _pages[index], page, null) ?? page;
            }
            return page;
        }

        private void Visit(ChunkCoord owner, Action<int, int> visit)
        {
            int top = owner.Y * ChunkGeometry.DefaultHeight;
            int bottom = top + ChunkGeometry.DefaultHeight;
            foreach (Column column in Page((int)owner.X))
            for (int y = Math.Max(top, column.Top); y < Math.Min(bottom, column.End); y++) visit(column.X, y);
        }

        private void ApplyOwner(IRegionalPassContext layer, ChunkCoord owner)
        {
            int top = layer.Geometry.GetChunkStartY(owner);
            int bottom = top + layer.Geometry.Height;
            // 入口的空气格也属于地牢，不能只测试当前格的墙或实心类型。
            ReadOnlySpan<(int Index, TileSnapshot Tile)> edits = _dungeon.ChangesFor(owner);
            Span<ulong> protectedTiles = stackalloc ulong[(ChunkGeometry.DefaultWidth * ChunkGeometry.DefaultHeight + 63) / 64];
            if (!edits.IsEmpty)
            {
                protectedTiles.Clear();
                foreach ((int index, _) in edits) protectedTiles[index >> 6] |= 1UL << (index & 63);
            }
            foreach (Column column in Page((int)owner.X))
            for (int y = Math.Max(top, column.Top); y < Math.Min(bottom, column.ScanEnd); y++)
            {
                int index = column.X % PageWidth * layer.Geometry.Height + y - top;
                if (!edits.IsEmpty && (protectedTiles[index >> 6] & (1UL << (index & 63))) != 0) continue;
                ref readonly TileSnapshot tile = ref layer.Cell(column.X, y);
                if (tile.WallType is 7 or 8 or 9 or (>= 94 and <= 99) ||
                    tile.HasTile && !TileID.Sets.CanBeClearedDuringGeneration[tile.TileType]) continue;
                TileSnapshot result = tile;
                ShapeWater(ref result, (y, column.Water, column.Bed));
                if (result.WallType != tile.WallType || result.HasTile != tile.HasTile || result.TileType != tile.TileType ||
                    result.LiquidAmount != tile.LiquidAmount || result.LiquidType != tile.LiquidType) layer.Cell(column.X, y, true) = result;
            }
        }
    }
}
