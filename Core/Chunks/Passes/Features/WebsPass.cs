using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules.MudCavesToGrassPass;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>按全球来源生成洞穴蛛网，只提交目标块内的命中；参考模式保留母本顺序。</summary>
public sealed class WebsPass : ChunkGenPass
{
    private const double Density = 0.0006;
    private const int SourceSize = 16;
    private const int SiteSalt = 0x574542 + ChunkGenerator.RegionalWebsVersion * 397;
    private const int SearchUp = 120, SearchSide = 32, BottomMargin = 20;
    // 醉酒最多5步，每步位移不超过6格，笔刷半径不超过9格；好世界最多5步、半径11格。
    private const int BrushReach = 40;

    public WebsPass()
        : base("Webs", 0.5f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalWebsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        {
            ApplyLayer(ctx, static layer =>
            {
                Dictionary<ChunkCoord, List<Brush>> plans = new();
                // 平滑和蜂巢只消费尚未提交的笔触。已提交的目标由 Changes 提供实际改格。
                layer.VisitSources = visit =>
                {
                    foreach (List<Brush> pending in plans.Values)
                    foreach (Brush site in pending)
                    foreach ((int x, int y) in site.Hits) visit(x, y);
                };
                layer.HasCandidates = owner =>
                {
                    if (!plans.TryGetValue(owner, out List<Brush>? plan))
                    {
                        plan = VisitHits(layer, owner);
                        plans.Add(owner, plan);
                    }
                    return plan.Count != 0;
                };
                layer.BindSource(null, (_, owner) =>
                {
                    List<Brush> plan = plans[owner];
                    plans.Remove(owner);
                    int surface = layer.Region.WorldLayers.Surface;
                    ChunkGeometry geometry = layer.Geometry;
                    int left = checked((int)geometry.GetChunkStartX(owner)), top = geometry.GetChunkStartY(owner);
                    ReadOnlyMemory<byte> neighbor = default;
                    ChunkCoord previous = default;
                    // 支撑只读实块和背景墙。泥化、淤泥和矿脉只改类型，花岗岩出口就是本阶段的支撑面。
                    byte SupportAt(int x, int y)
                    {
                        byte flags;
                        if ((uint)(x - left) < geometry.Width && (uint)(y - top) < geometry.Height)
                        {
                            ref readonly TileSnapshot tile = ref layer.Cell(x, y);
                            flags = (byte)((tile.HasTile ? Support : 0) | (tile.WallType != 0 ? BackWall : 0));
                        }
                        else
                        {
                            ChunkCoord key = geometry.GetChunkCoord(x, y);
                            if (neighbor.IsEmpty || previous != key)
                            {
                                neighbor = layer.ReadSupport(key);
                                previous = key;
                            }
                            flags = neighbor.Span[geometry.GetLocalX(x) * geometry.Height + geometry.GetLocalY(y)];
                        }
                        return flags;
                    }
                    int accepted = 0;
                    for (int i = 0; i < plan.Count; i++)
                    {
                        Brush site = plan[i];
                        byte seed = SupportAt(site.Origin, site.Start);
                        if ((seed & Support) != 0 || site.Start <= surface && (seed & BackWall) == 0) continue;
                        byte corner = SupportAt(site.Anchor, site.Y);
                        if ((corner & Support) != 0 || site.Y <= surface && (corner & BackWall) == 0) continue;
                        if ((SupportAt(site.Origin, site.Y - 1) & Support) == 0 || (SupportAt(site.Anchor + site.Direction, site.Y) & Support) == 0) continue;
                        int row = site.Start;
                        while (row > site.Y && (SupportAt(site.Origin, row - 1) & Support) == 0) row--;
                        if (row != site.Y) continue;
                        int col = site.Origin;
                        while (col != site.Anchor && (SupportAt(col, site.Y) & Support) == 0) col += site.Direction;
                        if (col == site.Anchor) plan[accepted++] = site;
                    }
                    for (int i = 0; i < accepted; i++)
                    foreach ((int x, int y) in plan[i].Hits) AddWeb(layer, (x, y, surface));
                });
            });
        }
    }

    private readonly record struct Brush(int Origin, int Start, int Anchor, int Y, int Direction, (int X, int Y)[] Hits);

    // 笔刷中心必在洞穴切口内。用消费者已读到的切口区间反查可能相交的目标，跳过已提交的目标。
    internal static void IntersectCuts(PassLayer source, (int X, int Top, int Bottom) cuts)
    {
        ChunkGeometry geometry = source.Geometry;
        TerrainRegionSettings settings = source.Region.Settings;
        ChunkCoord first = geometry.GetChunkCoord(Math.Max(0, cuts.X - BrushReach), Math.Max(0, cuts.Top - BrushReach));
        ChunkCoord last = geometry.GetChunkCoord(Math.Min(settings.Width - 1, cuts.X + BrushReach), Math.Min(settings.Height - 1, cuts.Bottom + BrushReach));
        for (long col = first.X; col <= last.X; col++)
        for (int row = first.Y; row <= last.Y; row++)
            source.NeedsInput(new ChunkCoord(col, row));
    }

    private static List<Brush> VisitHits(PassLayer layer, ChunkCoord owner)
    {
        RegionalTerrain region = layer.Region;
        TerrainRegionSettings settings = region.Settings;
        ChunkGeometry geometry = layer.Geometry;
        int left = checked((int)geometry.GetChunkStartX(owner));
        int top = geometry.GetChunkStartY(owner);
        int width = geometry.Width;
        int bottom = Math.Min(settings.Height, top + geometry.Height);
        Int128 regionOrigin = (Int128)region.RegionIndex * settings.Width;
        Int128 globalLeft = regionOrigin + left;
        int reach = SearchSide + BrushReach;
        long minX = (long)Int128.Clamp(globalLeft - reach, long.MinValue, long.MaxValue);
        long maxX = (long)Int128.Clamp(globalLeft + width - 1 + reach, long.MinValue, long.MaxValue);
        int minY = Math.Max(1, top - BrushReach);
        int floor = settings.Height - BottomMargin;
        int maxY = Math.Min(floor, bottom + SearchUp + BrushReach);
        CaveSites caves = new(region);
        List<Brush> plan = new();
        List<(int X, int Y)> brush = new();
        // 两侧枚举相同的全球网格。失败不补抽；重叠笔刷按来源列、行、尝试号排序。
        for (long column = ChunkGeometry.FloorDiv(minX, SourceSize); column <= ChunkGeometry.FloorDiv(maxX, SourceSize); column++)
        for (int row = minY / SourceSize; row * SourceSize < maxY; row++)
        {
            ChunkRandomState source = new(settings.Seed, column);
            long x = column * SourceSize + source.HashRange(row, SiteSalt, 0, SourceSize);
            if (x < minX || x > maxX) continue;
            int start = Math.Max(1, (int)region.Profile.SampleContinuousLayers(x).Surface);
            if (floor <= start || (row + 1) * SourceSize <= start) continue;
            double weight = Density * settings.Height * SourceSize * SourceSize / (floor - start);
            int trials = (int)Math.Ceiling(weight);
            double chance = weight / trials;
            for (int trial = 0; trial < trials; trial++)
            {
                long key = ((long)row << 32) | (uint)trial;
                if (source.HashFloat(key, SiteSalt + 1) >= chance) continue;
                int y = row * SourceSize + source.HashRange(key, SiteSalt + 2, 0, SourceSize);
                if (y < start || y < minY || y >= maxY || !caves.IsCut(x, y)) continue;

                int originY = y;
                int ceiling = Math.Max(start, y - SearchUp);
                while (y > ceiling && caves.IsCut(x, y - 1)) y--;
                if (y == ceiling) continue;
                ChunkRandomState position = new(settings.Seed, x);
                Random random = new(position.HashRange(key, SiteSalt + 3, 0, int.MaxValue));
                int direction = random.Next(2) == 0 ? -1 : 1;
                int offset = direction;
                while (Math.Abs(offset) < SearchSide && (Int128)x + offset >= long.MinValue && (Int128)x + offset <= long.MaxValue &&
                    caves.IsCut(x + offset, y)) offset += direction;
                offset -= direction;
                Int128 center = (Int128)x + offset;
                // 先裁出实际落在本块的笔触，避免仅因搜索范围相交就回读邻块前态。
                brush.Clear();
                int strength = random.Next(4, 11), steps = random.Next(2, 4);
                // 在来源坐标系内走完整笔刷；裁剪不改变随机消耗，也不受求值方的区域原点影响。
                RegionalTileRunner runner = new(settings, random, (dx, hitY, _) =>
                {
                    Int128 hitX = center + dx - globalLeft;
                    if (hitX < 0 || hitX >= width || hitY < top || hitY >= bottom) return;
                    brush.Add((left + (int)hitX, hitY));
                }, continuousEdge: true);
                runner.Run((0, y), (strength, steps, direction, -1.0));
                if (brush.Count != 0)
                {
                    // 掩码只提出候选。起点、洞顶和侧壁必须在写网前的真实地形上同时成立。
                    int origin = checked((int)((Int128)x - regionOrigin));
                    int anchor = checked((int)(center - regionOrigin));
                    if ((uint)origin >= settings.Width || (uint)anchor >= settings.Width || (uint)(anchor + direction) >= settings.Width) continue;
                    plan.Add(new Brush(origin, originY, anchor, y, direction, brush.ToArray()));
                }
            }
        }
        return plan;
    }

    // 洞穴切口是独立的前序来源数据，不是第37层的图格前态；同一来源不因邻块生成与否而改址。
    private sealed class CaveSites(RegionalTerrain region)
    {
        private RegionalTerrain _terrain = region;
        private long? _column;
        private byte[]? _small, _dirt, _rock;

        internal bool IsCut(long x, int y)
        {
            if (_column != x)
            {
                int width = _terrain.Settings.Width;
                long index = ChunkGeometry.FloorDiv(x, width);
                if (index != _terrain.RegionIndex) _terrain = _terrain.Profile.RegionAt(x);
                int local = ChunkGeometry.FloorMod(x, width);
                _small = _terrain.SmallHoleColumns[local];
                _dirt = _terrain.DirtLayerCaveColumns[local];
                _rock = _terrain.RockLayerCaveColumns[local];
                _column = x;
            }
            int row = y >> 2, mask = 3 << ((y & 3) * 2);
            return (((_small?[row] ?? 0) | (_dirt?[row] ?? 0) | (_rock?[row] ?? 0)) & mask) != 0;
        }
    }

    private static void AddWeb(IRegionalPassContext input, (int X, int Y, int Surface) hit)
    {
        (int x, int y, int surface) = hit;
        ref readonly TileSnapshot tile = ref input.Cell(x, y);
        bool replace = !tile.HasTile && ShiniesPass.CanReplace(tile.TileType, (TileID.Cobweb, y < surface));
        // addTile独立于类型替换，即便保护材料也要激活、排液。
        if (!tile.HasTile || tile.LiquidAmount != 0 || tile.LiquidType == LiquidID.Lava)
        {
            ref TileSnapshot edited = ref input.Cell(x, y, true);
            if (replace) edited.TileType = TileID.Cobweb;
            edited.HasTile = true;
            edited.LiquidAmount = 0;
            if (edited.LiquidType == LiquidID.Lava) edited.LiquidType = (ushort)LiquidID.Water;
        }
    }

}
