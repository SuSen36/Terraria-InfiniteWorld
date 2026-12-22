using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.BeachesPass;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

/// <summary>从海床挖出洞道，记录最后一个可藏宝的位置。</summary>
public sealed class OceanCavesPass : ChunkGenPass
{
    private const int EntranceStart = 55, EntranceEnd = 95;
    private const int MinRadius = 17, MaxRadius = 25;
    private const int MinBudget = 600, MaxBudget = 800;
    private const double RadiusFloor = 4.0;
    private const double DescendBudgetStep = 0.5;
    private const int WaterHalfWidth = 2, WaterHeight = 100;
    private const int SandHeight = 43, SupportHeight = 50, SupportWidth = 20, SupportJitter = 3;
    private const ushort Cavity = 264;
    private const int EntranceSalt = 0x4F43454E, ShapeSalt = 0x4F435348, SupportSalt = 0x4F435355, FringeSalt = 0x4F434652;
    // 每步最多前进一格、消耗至少 0.5 预算；洞壳范围也覆盖水柱、支撑及散沙。
    private const int BasinCaveReach = MaxBudget * 2 + MaxRadius * 3;

    public OceanCavesPass() : base("Create Ocean Caves", 0.5f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalOceanCavesVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, CarveBasins);
    }

    private static void CarveBasins(PassLayer layer)
    {
        TerrainRegionSettings settings = layer.Region.Settings;
        Int128 origin = (Int128)layer.Region.RegionIndex * settings.Width;
        const int climateWidth = BiomeStream.RegionWidth;
        long first = ChunkGeometry.FloorDiv((long)Int128.Max(long.MinValue, origin - BasinCaveReach), climateWidth);
        long last = ChunkGeometry.FloorDiv((long)Int128.Min(long.MaxValue, origin + settings.Width - 1 + BasinCaveReach), climateWidth);
        TerrainProfile profile = layer.Region.Profile;
        Projection plan = new(layer);
        for (long index = first; index <= last; index++)
        {
            long center = index * climateWidth + climateWidth / 2;
            BiomeSegment ocean = profile.ClimateAt(center);
            if (ocean.Type != BiomeType.Ocean) continue;

            int halfWidth = ocean.Width / 2;
            ChunkRandomState basin = new(settings.Seed, ocean.StartX);
            int water = 0;
            (double Depth, int Bed)[]? half = null;
            for (int side = 0; side < 2; side++)
            {
                if (basin.HashRange(side, EntranceSalt, 0, settings.Remix ? 2 : 3) != 0 && !settings.Drunk && !settings.Anniversary) continue;
                // 中心是两个半海的分界；以 center - 1 和 center 为各自的镜像第 0 列。
                int offshore = basin.HashRange(side + 2, EntranceSalt, EntranceStart, EntranceEnd);
                int fromCenter = side == 0 ? -offshore - 1 : offshore;
                long entrance = center + fromCenter;
                Int128 local = entrance - origin;
                if (local + BasinCaveReach < 0 || local - BasinCaveReach >= settings.Width) continue;
                if (half == null)
                {
                    water = OceanBasin.SeaLevel(profile, ocean);
                    half = OceanBasin.CreateHalf(basin, (halfWidth, BiomeStream.OceanExtent(settings, center).Side));
                }
                int distance = halfWidth - 1 - offshore;
                int bed = Math.Max(water + 1, (int)Math.Ceiling(water + half[distance].Depth * 0.75 - 3.0));
                int coast = BeachDistance - 50 - Math.Abs(fromCenter);
                int direction = side == 0 ? -1 : 1;
                Random shape = new(basin.HashRange(side, ShapeSalt, 0, int.MaxValue));
                plan.Trace(((int)local, bed, direction, coast), shape);
            }
        }
        plan.Publish();
    }

    private readonly record struct Step(int Origin, int Bed, double X, double Y, double Radius, bool Open,
        int Axis, int Water, int Support, int Left, int Right, int End, int Sand, ChunkRandomState Random, int Index);

    private sealed class Projection(PassLayer layer)
    {
        private readonly List<Step> _steps = new();
        private readonly Dictionary<ChunkCoord, List<int>> _columns = new();
        private readonly Dictionary<int, List<int>> _tracks = new();

        private bool Protected(int x, int y)
        {
            TileSnapshot tile = layer.Cell(x, y);
            return tile.HasTile && !TileID.Sets.CanBeClearedDuringGeneration[tile.TileType] ||
                tile.WallType is 83 or 3 or (>= 7 and <= 9) or (>= 94 and <= 99) ||
                tile.TileType is 203 or 25 or 41 or 43 or 44 or 26 or 31;
        }

        private void FillWater(int x, int y)
        {
            ref TileSnapshot tile = ref layer.Cell(x, y, true);
            tile.LiquidAmount = byte.MaxValue;
            tile.LiquidType = (ushort)LiquidID.Water;
        }

        internal void Trace((int X, int Y, int Direction, int Coast) source, Random random)
        {
            int width = layer._settings.Width, height = layer._settings.Height;
            int offset = source.X;
            int i = 0, j = source.Y;
            bool startsRightward = (source.Direction > 0);
            double centerX = i, centerY = j;
            double vx = startsRightward ? 0.25 + random.NextDouble() * 0.25 : -0.35 - random.NextDouble() * 0.5;
            double vy = 0.4 + random.NextDouble() * 0.25;
            double radius = random.Next(MinRadius, MaxRadius);
            double budget = random.Next(MinBudget, MaxBudget);
            // 支撑不消耗轨迹的随机数：保护格和区界不得改变跨区轨迹。
            ChunkRandomState support = new(random.Next(), 0);
            (int surface, int rock) = layer.Region.WorldLayers;
            (int X, int Y) treasure = default;
            bool diving = true;
            for (int step = 0; radius > RadiusFloor && budget > 0.0; step++)
            {
                bool land = (centerX * source.Direction > source.Coast);
                if (land)
                {
                    radius *= 0.96;
                    budget *= 0.96;
                }
                bool open = radius >= RadiusFloor + 2.0 && budget >= 20.0;
                radius -= diving ? 0.01 + random.NextDouble() * 0.01 : 0.02 + random.NextDouble() * 0.02;
                budget -= diving ? DescendBudgetStep : 1.0;
                int axis = (int)Math.Floor(centerX);
                if (open) treasure = (axis + offset, (int)centerY);
                int top = Math.Max(1, (int)(centerY - radius * 3.0));
                int bottom = Math.Min(height - 1, (int)(centerY + radius * 3.0));
                int water = Math.Max(top, (int)Math.Floor(centerY) + 1);
                int start = Math.Max(top, (int)Math.Ceiling(centerY));
                double dx = axis - centerX;
                while (start < bottom && open && Math.Sqrt(dx * dx + (start - centerY) * (start - centerY)) < radius * 0.5 + 1.0) start++;
                bool lower = start < bottom && (vx < 0.0 ? axis < i : axis > i) &&
                    Math.Sqrt(dx * dx + (start - centerY) * (start - centerY)) < radius * 1.5 + 1.0;
                long key = step * 3L;
                int length = SupportHeight + support.HashRange(key, SupportSalt, 0, SupportJitter);
                int sand = SandHeight + support.HashRange(key + 1, SupportSalt, 0, SupportJitter);
                int span = SupportWidth + support.HashRange(key + 2, SupportSalt, 0, SupportJitter);
                // 母本先确定横界，再按剩余预算与半径依次截断支撑高度。
                double budgetScale = Math.Min(1.0, budget / 100.0);
                double radiusScale = Math.Min(1.0, (radius - RadiusFloor) / 5.0);
                length = lower ? (int)((int)(length * budgetScale) * radiusScale) : 0;
                sand = (int)((int)(sand * budgetScale) * radiusScale);
                int x = offset + axis;
                int left = vx < 0.0 ? x - span : x, right = vx < 0.0 ? x : x + span;
                Index(new Step(offset, j, centerX, centerY, radius, open, x, water < bottom ? water : height,
                    start, left, right, Math.Min(height, start + length), start + sand, support, step));
                centerX += vx;
                centerY += vy;
                vx += random.NextDouble() * 0.1 - 0.05;
                vy += random.NextDouble() * 0.1 - 0.05;
                if (diving)
                {
                    if (centerY > (surface * 2.0 + rock) / 3.0 && centerY > j + 30) diving = false;
                    vy = Math.Clamp(vy, 0.35, 1.0);
                }
                else
                {
                    if (startsRightward)
                    {
                        if (vx < 0.5) vx += 0.02;
                    }
                    else if (vx > -0.5) vx -= 0.02;

                    if (!open)
                    {
                        if (vy < 0.0) vy *= 0.95;
                        vy += 0.04;
                    }
                    else if (centerY < (surface * 4.0 + rock) / 5.0)
                    {
                        if (vy < 0.0) vy *= 0.97;
                        vy += 0.02;
                    }
                    else if (vy > -0.1)
                    {
                        vy *= 0.99;
                        vy -= 0.01;
                    }
                    vy = Math.Clamp(vy, -1.0, 1.0);
                }
                vx = (startsRightward ? Math.Clamp(vx, 0.1, 1.0) : Math.Clamp(vx, -1.0, -0.1));
            }
            if (((uint)treasure.X < width && treasure.Y > 0 && treasure.Y < height))
                layer.OceanCaveTreasure.Add(treasure);
        }

        // 水柱、洞壳和支撑只查询本列。按轨迹顺序记录每列命中的步，索引不触碰图格。
        private void Index(Step step)
        {
            double reach = step.Radius * 1.5 + 1.0;
            int left = step.Origin + (int)Math.Floor(step.X - reach);
            int right = step.Origin + (int)Math.Ceiling(step.X + reach);
            if (step.End > step.Support)
            {
                left = Math.Min(left, step.Left - 1);
                right = Math.Max(right, step.Right + 1);
            }
            int id = _steps.Count;
            _steps.Add(step);
            for (int x = Math.Max(0, left); x <= Math.Min(layer._settings.Width - 1, right); x++)
            {
                if (!_tracks.TryGetValue(x, out List<int>? track)) _tracks.Add(x, track = new());
                track.Add(id);
            }
        }

        internal void Publish()
        {
            ChunkGeometry geometry = layer.Geometry;
            foreach ((int x, List<int> track) in _tracks)
            {
                int top = layer._settings.Height, bottom = 0;
                foreach (int id in track)
                {
                    Step step = _steps[id];
                    double reach = step.Radius * 1.5 + 1.0;
                    top = Math.Min(top, Math.Max(1, (int)(step.Y - reach)));
                    bottom = Math.Max(bottom, (int)(step.Y + reach) + 1);
                    if (step.End > step.Support && x >= step.Left - 1 && x <= step.Right + 1) bottom = Math.Max(bottom, step.End);
                    if (Math.Abs(x - step.Axis) <= WaterHalfWidth) bottom = Math.Max(bottom, step.Water + WaterHeight);
                }
                bottom = Math.Min(layer._settings.Height, bottom);
                for (int y = top; y < bottom; y += geometry.Height - geometry.GetLocalY(y))
                {
                    ChunkCoord owner = geometry.GetChunkCoord(x, y);
                    if (!_columns.TryGetValue(owner, out List<int>? columns)) _columns.Add(owner, columns = new());
                    columns.Add(x);
                    int pageTop = geometry.GetChunkStartY(owner);
                    int first = pageTop;
                    // 只有支撑的向下停止条件读取更早行。倒序求出前序支撑覆盖的最小起点，邻页写入由试写块隔离。
                    for (int i = track.Count - 1; i >= 0; i--)
                    {
                        Step step = _steps[track[i]];
                        if (step.Support < first && step.End > first && x >= step.Left - 1 && x <= step.Right + 1)
                            first = step.Support;
                    }
                    _firstRows.Add((owner, x), first);
                    for (int row = first; row < pageTop; row += geometry.Height - geometry.GetLocalY(row))
                        layer.DeclareNeighbor(owner, geometry.GetChunkCoord(x, row));
                }
                _bounds.Add(x, (top, bottom));
            }
            layer.VisitFootprint = (owner, visit) =>
            {
                int top = geometry.GetChunkStartY(owner);
                foreach (int x in _columns[owner])
                {
                    (int first, int end) = _bounds[x];
                    for (int y = Math.Max(first, top); y < Math.Min(end, top + geometry.Height); y++) visit(x, y);
                }
            };
            layer.BindSource(new HashSet<ChunkCoord>(_columns.Keys), ApplyOwner);
        }

        private readonly Dictionary<(ChunkCoord Owner, int X), int> _firstRows = new();
        private readonly Dictionary<int, (int First, int End)> _bounds = new();

        private void ApplyOwner(IRegionalPassContext input, ChunkCoord owner)
        {
            int top = input.Geometry.GetChunkStartY(owner), bottom = top + input.Geometry.Height;
            foreach (int x in _columns[owner])
            {
                List<int> track = _tracks[x];
                int first = _firstRows[(owner, x)];
                foreach (int id in track)
                {
                    Step step = _steps[id];
                    bool support = step.End > first && step.Support < bottom && step.Support < step.End &&
                        x >= step.Left - 1 && x <= step.Right + 1;
                    bool water = Math.Abs(x - step.Axis) <= WaterHalfWidth && step.Water < bottom && step.Water + WaterHeight > first;
                    // 轴线事件在左列之后、右列之前发生。轴线本列保留逐行的注水与铺沙顺序。
                    if (x > step.Axis && (support || water))
                    {
                        ApplyAxisEvents(step, (x, first, bottom, support, water));
                    }
                    double reach = step.Radius * 1.5 + 1.0;
                    int col = x - step.Origin;
                    double dx = col - step.X;
                    int start = Math.Max(first, Math.Max(1, (int)(step.Y - reach)));
                    int end = Math.Min(bottom, Math.Min(layer._settings.Height - 1, (int)(step.Y + reach) + 1));
                    if (x == step.Axis && water && step.Water < start) FillColumn(step, (x, first, bottom));
                    for (int y = start; y < end; y++)
                    {
                        double dy = y - step.Y;
                        double distance = Math.Sqrt(dx * dx + dy * dy);
                        if (distance >= reach) continue;
                        bool writable = !Protected(x, y);
                        bool carve = step.Open && distance < step.Radius * 0.5 + 1.0;
                        bool leftward = step.Left < step.Axis;
                        bool paintShell = writable && !carve && layer.Cell(x, y).TileType != Cavity;
                        if (writable && carve)
                        {
                            ref TileSnapshot tile = ref layer.Cell(x, y, true);
                            tile.TileType = Cavity;
                            tile.HasTile = false;
                        }
                        else if (paintShell && y < step.Y && (leftward ? col < step.X : col > step.X))
                        {
                            if (distance < step.Radius * 1.1 + 1.0)
                            {
                                ref TileSnapshot tile = ref layer.Cell(x, y, true);
                                tile.TileType = TileID.HardenedSand;
                                if (tile.LiquidAmount == byte.MaxValue) tile.WallType = WallID.None;
                            }
                            else if (layer.Cell(x, y).TileType != TileID.HardenedSand)
                                layer.Cell(x, y, true).TileType = TileID.Sand;
                        }
                        else if (paintShell && y >= step.Y && (leftward ? col < 0 : col > 0))
                        {
                            ref TileSnapshot tile = ref layer.Cell(x, y, true);
                            if (tile.LiquidAmount == byte.MaxValue) tile.WallType = WallID.None;
                            tile.TileType = TileID.Sand;
                            tile.HasTile = true;
                        }
                        if (x == step.Axis && support && y == step.Support) PaintSupport(step, (x, first, bottom));
                        if (writable && distance < step.Radius * 1.3 + 1.0 && y > step.Bed - 10) FillWater(x, y);
                        if (x == step.Axis && water && y == step.Water) FillColumn(step, (x, first, bottom));
                    }
                    if (x < step.Axis && (support || water))
                    {
                        ApplyAxisEvents(step, (x, first, bottom, support, water));
                    }
                }
            }
        }

        private void ApplyAxisEvents(Step step, (int X, int First, int Bottom, bool Support, bool Water) slice)
        {
            // 硬化沙受生成保护。先铺沙会阻止较早一行本应完成的注水，同一行则先铺沙。
            (int X, int First, int Bottom) column = (slice.X, slice.First, slice.Bottom);
            bool waterFirst = step.Water < step.Support;
            if (slice.Water && waterFirst) FillColumn(step, column);
            if (slice.Support) PaintSupport(step, column);
            if (slice.Water && !waterFirst) FillColumn(step, column);
        }

        private void FillColumn(Step step, (int X, int First, int Bottom) slice)
        {
            int end = Math.Min(slice.Bottom, step.Water + WaterHeight);
            for (int y = Math.Max(slice.First, step.Water); y < end; y++)
                if (!Protected(slice.X, y)) FillWater(slice.X, y);
        }

        private void PaintSupport(Step step, (int X, int First, int Bottom) slice)
        {
            int x = slice.X;
            int end = Math.Min(slice.Bottom, step.End);
            for (int y = Math.Max(slice.First, step.Support); y < end; y++)
            {
                if (Protected(x, y)) break;
                bool deep = y > step.Sand;
                if (deep && layer.SolidCell(x, y) && layer.Cell(x, y).TileType != TileID.Sand) break;
                bool core = x >= step.Left && x <= step.Right;
                long fringeKey = (step.Index * (2L * (SupportWidth + SupportJitter) + 1) + x - step.Axis) * (SupportHeight + SupportJitter) + y - step.Support;
                bool fringe = x < step.Right && step.Random.HashRange(fringeKey, FringeSalt, 0, 3) == 0 ||
                    x > step.Left && step.Random.HashRange(fringeKey, -FringeSalt, 0, 3) == 0;
                if (!core && !fringe) continue;
                ref TileSnapshot tile = ref layer.Cell(x, y, true);
                tile.TileType = core && deep && !fringe ? TileID.HardenedSand : TileID.Sand;
                tile.HasTile = true;
            }
        }
    }
}
