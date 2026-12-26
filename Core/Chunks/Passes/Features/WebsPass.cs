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
                // 平滑和蜂巢只消费尚未提交的笔触。已提交的目标由Changes提供实际改格。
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
    internal static void IntersectCuts(PassLayer source, (int X, int Top, int Bottom, bool[] Seen) cuts)
    {
        ChunkGeometry geometry = source.Geometry;
        TerrainRegionSettings settings = source.Region.Settings;
        ChunkCoord first = geometry.GetChunkCoord(Math.Max(0, cuts.X - BrushReach), Math.Max(0, cuts.Top - BrushReach));
        ChunkCoord last = geometry.GetChunkCoord(Math.Min(settings.Width - 1, cuts.X + BrushReach), Math.Min(settings.Height - 1, cuts.Bottom + BrushReach));
        for (long col = first.X; col <= last.X; col++)
        for (int row = first.Y; row <= last.Y; row++)
        {
            int slot = checked((int)col * source._rows + row);
            if (cuts.Seen[slot]) continue;
            cuts.Seen[slot] = true;
            source.NeedsInput(new ChunkCoord(col, row));
        }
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
        int reach = SearchSide + BrushReach;
        // 原点和挂点都要在本区读取支撑。先裁掉必然失败的原点，不为它们打开相邻区域。
        int first = (int)Int128.Max(0, long.MinValue - regionOrigin);
        int last = (int)Int128.Min(settings.Width - 1, long.MaxValue - regionOrigin);
        long minX = (long)(regionOrigin + Math.Clamp(left - reach, first, last));
        long maxX = (long)(regionOrigin + Math.Clamp(left + width - 1 + reach, first, last));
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
            int origin = checked((int)((Int128)x - regionOrigin));
            int start = Math.Max(1, (int)region.Surface[origin]);
            if (floor <= start || (row + 1) * SourceSize <= start) continue;
            double weight = Density * settings.Height * SourceSize * SourceSize / (floor - start);
            int trials = (int)Math.Ceiling(weight);
            double chance = weight / trials;
            for (int trial = 0; trial < trials; trial++)
            {
                long key = ((long)row << 32) | (uint)trial;
                if (source.HashFloat(key, SiteSalt + 1) >= chance) continue;
                int y = row * SourceSize + source.HashRange(key, SiteSalt + 2, 0, SourceSize);
                if (y < start || y < minY || y >= maxY || !caves.IsCut(origin, y)) continue;

                int originY = y;
                int ceiling = Math.Max(start, y - SearchUp);
                while (y > ceiling && caves.IsCut(origin, y - 1)) y--;
                // 纵向不相交时，水平寻壁与独立的笔刷随机域都不会产生本块命中。
                if (y == ceiling || y + BrushReach < top || y - BrushReach >= bottom) continue;
                ChunkRandomState position = new(settings.Seed, x);
                Random random = new(position.HashRange(key, SiteSalt + 3, 0, int.MaxValue));
                int direction = random.Next(2) == 0 ? -1 : 1;
                int anchor = origin;
                int limit = direction < 0 ? Math.Max(first, origin - SearchSide + 1) : Math.Min(last, origin + SearchSide - 1);
                while (anchor != limit && caves.IsCut(anchor + direction, y)) anchor += direction;
                if ((uint)(anchor + direction) >= settings.Width) continue;
                if (anchor + BrushReach < left || anchor - BrushReach >= left + width) continue;
                // 先裁出实际落在本块的笔触，避免仅因搜索范围相交就回读邻块前态。
                brush.Clear();
                int strength = random.Next(4, 11), steps = random.Next(2, 4);
                // 在来源坐标系内走完整笔刷；裁剪不改变随机消耗，也不受求值方的区域原点影响。
                RegionalTileRunner runner = new(settings, random, (dx, hitY, _) =>
                {
                    int hitX = anchor + dx;
                    if ((uint)(hitX - left) >= width || hitY < top || hitY >= bottom) return;
                    brush.Add((hitX, hitY));
                }, continuousEdge: true);
                runner.Run((0, y), (strength, steps, direction, -1.0));
                if (brush.Count != 0)
                {
                    // 掩码只提出候选。起点、洞顶和侧壁必须在写网前的真实地形上同时成立。
                    plan.Add(new Brush(origin, originY, anchor, y, direction, brush.ToArray()));
                }
            }
        }
        return plan;
    }

    // 洞穴切口是独立的前序来源数据，不是第37层的图格前态；同一来源不因邻块生成与否而改址。
    private sealed class CaveSites(RegionalTerrain region)
    {
        private int _column = -1;
        private byte[]? _small, _dirt, _rock;

        internal bool IsCut(int x, int y)
        {
            if (_column != x)
            {
                _small = region.SmallHoleColumns[x];
                _dirt = region.DirtLayerCaveColumns[x];
                _rock = region.RockLayerCaveColumns[x];
                _column = x;
            }
            int row = y >> 2, mask = 3 << ((y & 3) * 2);
            return (((_small?[row] ?? 0) | (_dirt?[row] ?? 0) | (_rock?[row] ?? 0)) & mask) != 0;
        }
    }

    private static void AddWeb(PassLayer input, (int X, int Y, int Surface) hit)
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
