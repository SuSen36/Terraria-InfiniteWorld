using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.OceanSandPlan;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>按来源选址并生成地表土山。</summary>
public sealed class MountCavesPass : ChunkGenPass
{
    internal const double MountainDensity = 0.001;
    private const int Spacing = 100;

    public MountCavesPass()
        : base("Mount Caves", 0.7f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        int start = ctx.RegionStartX;
        foreach ((int column, int row) in ctx.Region.Mountains[ctx.RegionOwner])
        {
            int x = column - start;
            int y = ctx.LocalY(row);
            TileSnapshot tile = ctx.Chunk[x, y];
            if (tile.HasTile) continue;
            tile.HasTile = true;
            tile.TileType = TileID.Dirt;
            ctx.Chunk[x, y] = tile;
        }
    }

    internal sealed record MountainPlan(ILookup<ChunkCoord, (int X, int Y)> Tiles, Lazy<IReadOnlyList<(int X, int Y)>> AnchorList)
    {
        internal IReadOnlyList<(int X, int Y)> Anchors => AnchorList.Value;
        internal readonly ConcurrentDictionary<ChunkCoord, byte[]> Owners = new();
    }

    internal static MountainPlan BuildPlan(RegionalTerrain region, int seed)
    {
        MountainPlan plan;
        {
            SurfaceFillSources columns = new(region, ChunkGenerator.RegionalMountCavesVersion);
            plan = new MountainPlan(columns, new(() => columns.Centers.ToArray()));
        }
        return plan;
    }

    internal static SurfaceFillSources.Stamp Draw(RegionalTerrain region,
        (int Offset, int Seed, int Count, List<(int X, int Y)>? Neighbors) source)
    {
        TerrainRegionSettings settings = region.Settings;
        int surface = region.WorldLayers.Surface;
        Random random = new(source.Seed);
        SurfaceTileReader tiles = new(region);
        SurfaceFillSources.Stamp stamp = new();
        int minX = (int)(settings.Width * 0.25), maxX = (int)(settings.Width * 0.75);
        int count = source.Count;
        for (int attempt = 0; attempt < count; attempt++)
        {
            int x = random.Next(ChunkGeometry.DefaultWidth);
            int column = source.Offset + x;
            // 相邻列的山体横向覆盖小于间距，不会改变通过间距检查的起点高度。
            bool blocked = false;
            foreach ((int previous, int _) in stamp.Centers) blocked |= Math.Abs(previous - column) < Spacing;
            if (source.Neighbors != null)
                foreach ((int previous, int _) in source.Neighbors) blocked |= Math.Abs(previous - column) < Spacing;
            if (blocked) continue;
            int y = 0;
            while (y < surface && !stamp.Tiles.Contains((column, y)) && !tiles.Read(column, y).Active) y++;
            if (y == surface) continue;
            for (int col = column - 50; col < column + 50 && !blocked; col++)
            {
                for (int row = y - 25; row < y + 25 && !blocked; row++)
                {
                    (bool active, bool sand) = tiles.Read(col, row);
                    blocked = active && sand;
                }
            }
            if (blocked) continue;
            MarkMountain(x, y);
            stamp.Centers.Add((column, y));
        }
        return stamp;

        void MarkMountain(int x, int y)
        {
            double size = random.Next(80, 120);
            double steps = random.Next(40, 55);
            if (settings.Remix) steps *= 1.5;
            double cx = x, cy = y + steps / 2.0;
            double vx = random.Next(-10, 11) * 0.1, vy = random.Next(-20, -10) * 0.1;
            while (size > 0 && steps > 0)
            {
                size -= random.Next(4);
                steps--;
                int left = (int)Math.Floor(cx - size * 0.5);
                int right = (int)Math.Floor(cx + size * 0.5);
                int top = Math.Max(0, (int)(cy - size * 0.5));
                int bottom = Math.Min(settings.Height, (int)(cy + size * 0.5));
                double radius = size * random.Next(80, 120) * 0.01 * 0.4;
                for (int col = left; col < right; col++)
                {
                    double dx = col - cx;
                    for (int row = top; row < bottom; row++)
                    {
                        double dy = row - cy;
                        if (dx * dx + dy * dy < radius * radius) stamp.Tiles.Add((source.Offset + col, row));
                    }
                }
                cx += vx;
                cy += vy;
                vx = Math.Clamp(vx + random.Next(-10, 11) * 0.05, -0.5, 0.5);
                vy = Math.Clamp(vy + random.Next(-10, 11) * 0.05, -1.5, -0.5);
            }
        }
    }

    internal sealed class SurfaceTileReader(RegionalTerrain region, HashSet<(int X, int Y)>? liveTunnels = null, bool includeMountains = false, int liveOffset = 0)
    {
        private const byte Dune = 1, ActiveDune = 2, SandMaterial = 4, Tunnel = 8, Mountain = 16;
        private const int CellCount = ChunkGeometry.DefaultWidth * ChunkGeometry.DefaultHeight;
        private readonly ChunkGeometry _geometry = new();
        private Dictionary<ChunkCoord, byte[]>? _local;
        private byte[]? _current;
        private int _left, _top;
        private SurfaceTileReader? _neighbor;
        private long _neighborIndex;

        // 只跨过当前列已证实为空的区间。按原顺序访问所经 owner，不能跳过其延迟装入。
        internal int FirstPossibleRow(int x, int limit)
        {
            int row = 1;
            int stop = includeMountains && liveTunnels == null ? Math.Min(limit, (int)region.Surface[x]) : row;
            while (row < stop)
            {
                if (_current == null || (uint)(x - _left) >= ChunkGeometry.DefaultWidth || (uint)(row - _top) >= ChunkGeometry.DefaultHeight)
                    SelectOwner(x, row);
                int bottom = _top + ChunkGeometry.DefaultHeight;
                int rise = _current!.Length == 0 ? 0 : _current[CellCount + x - _left];
                row = Math.Min(stop, Math.Max(row, bottom - rise));
                if (rise != 0) break;
            }
            return row;
        }

        internal bool ReadWallActive(int x, int y)
        {
            // 跨界墙顶也要看到实际填格，不能用裸地形代替已完成的隧道和土山。
            return Read(x, y).Active;
        }

        private (bool Active, bool Sand) ReadNeighbor(int x, int y)
        {
            int width = region.Settings.Width;
            Int128 global = (Int128)region.RegionIndex * width + x;
            (bool Active, bool Sand) tile = default;
            if (global >= long.MinValue && global <= long.MaxValue)
            {
                long index = ChunkGeometry.FloorDiv((long)global, width);
                int local = ChunkGeometry.FloorMod(x, width);
                if (_neighbor == null || _neighborIndex != index)
                {
                    // 隧道仍读同一份实时切口，不能进入邻区的隧道计划。土山只读到隧道层。
                    _neighbor = new SurfaceTileReader(region.Profile.RegionAt((long)global), liveTunnels, includeMountains, x - local);
                    _neighborIndex = index;
                }
                tile = _neighbor.Read(local, y);
            }
            return tile;
        }

        private void SelectOwner(int x, int y)
        {
            ChunkCoord owner = _geometry.GetChunkCoord(x, y);
            _left = checked((int)_geometry.GetChunkStartX(owner));
            _top = _geometry.GetChunkStartY(owner);
            // 隧道与土山还在生成时只能读当前轨迹，后续 Pass 共享已完成的不可变标记。
            if (includeMountains && liveTunnels == null)
            {
                ConcurrentDictionary<ChunkCoord, byte[]> surface = region.MountainSurface.Owners;
                if (!surface.TryGetValue(owner, out _current)) _current = surface.GetOrAdd(owner, LoadOwner(owner));
            }
            else if (!(_local ??= new()).TryGetValue(owner, out _current))
            {
                _current = LoadOwner(owner);
                _local.Add(owner, _current);
            }
        }

        internal (bool Active, bool Sand) Read(int x, int y)
        {
            (bool Active, bool Sand) tile;
            if ((uint)x >= region.Settings.Width) tile = ReadNeighbor(x, y);
            else
            {
                if (_current == null || (uint)(x - _left) >= ChunkGeometry.DefaultWidth || (uint)(y - _top) >= ChunkGeometry.DefaultHeight)
                    SelectOwner(x, y);
                byte flags = _current!.Length == 0 ? (byte)0 : _current[(x - _left) * ChunkGeometry.DefaultHeight + y - _top];
                bool touched = (flags & Tunnel) != 0 || liveTunnels?.Contains((x + liveOffset, y)) == true;
                bool active = touched || ((flags & Dune) == 0 ? y >= (int)region.Surface[x] : (flags & ActiveDune) != 0);
                bool mountainFill = !active && (flags & Mountain) != 0;
                tile = (active || mountainFill, (flags & SandMaterial) != 0 && (!touched || y < region._worldSurface) && !mountainFill);
            }
            return tile;
        }

        private byte[] LoadOwner(ChunkCoord owner)
        {
            IReadOnlyList<KeyValuePair<(int X, int Y), TileSnapshot>> dunes = region._dunes.Value[owner];
            region._ocean.Value.Owners.TryGetValue(owner, out OceanOwner? ocean);
            IReadOnlyList<(int X, int Y)> patches = region._sandPatches.Value[owner];
            ILookup<ChunkCoord, (int X, int Y)>? tunnels = liveTunnels == null ? region.Tunnels : null;
            ILookup<ChunkCoord, (int X, int Y)>? mountains = includeMountains ? region.Mountains : null;
            byte[] cells = Array.Empty<byte>();
            if (dunes.Count > 0 || ocean != null || patches.Count > 0 || tunnels?.Contains(owner) == true || mountains?.Contains(owner) == true)
            {
                // 末尾每列一字节，记录块底到最早填格行的距离（1..150），零表示未填格。
                // 海沙与沙斑只改材质。沙丘清空格不会使实际首格提前。
                cells = new byte[includeMountains ? CellCount + ChunkGeometry.DefaultWidth : CellCount];
                foreach (((int x, int y), TileSnapshot tile) in dunes)
                    Stamp((x, y), (byte)(Dune | (tile.HasTile ? ActiveDune : 0) | (tile.TileType == TileID.Sand ? SandMaterial : 0)));
                if (ocean != null)
                    foreach ((int x, int top, int end) in ocean.Columns)
                    {
                        int first = Index(x, top), stop = first + end - top;
                        for (int i = first; i < stop; i++) cells[i] |= SandMaterial;
                    }
                foreach ((int x, int y) in patches) cells[Index(x, y)] |= SandMaterial;
                if (tunnels != null)
                    foreach ((int x, int y) in tunnels[owner]) Stamp((x, y), Tunnel);
                if (mountains != null)
                    foreach ((int x, int y) in mountains[owner]) Stamp((x, y), Mountain);
            }
            void Stamp((int X, int Y) point, byte flags)
            {
                (int x, int y) = point;
                int index = Index(x, y);
                if ((flags & Dune) != 0) cells[index] = flags;
                else cells[index] |= flags;
                if (includeMountains && (flags & (ActiveDune | Tunnel | Mountain)) != 0)
                {
                    ref byte rise = ref cells[CellCount + x - _left];
                    rise = Math.Max(rise, (byte)(_top + ChunkGeometry.DefaultHeight - y));
                }
            }
            int Index(int x, int y) => (x - _left) * ChunkGeometry.DefaultHeight + y - _top;
            return cells;
        }
    }
}
