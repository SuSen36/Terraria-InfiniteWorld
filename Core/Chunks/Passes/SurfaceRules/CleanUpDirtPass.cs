using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.WavyCavesPass;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>
/// 清理地表浮空泥土墙 / 凹坑残留墙。对应原版 "Clean Up Dirt" 生成段。
///
/// 原版不是撒团器，而是一条逐列状态机：每列从 y=0 扫到 worldSurface，
/// 在「还没撞到第一块实心块」的阶段里，把本列的四种不安全泥土墙抹成空气墙，
/// 并顺带清左右各 1~3 格的泥土墙（±1 无条件，±2/±3 各 50%）；
/// 一旦本列出现非沙实心块，阶段结束。之后只有遇到「本列 5 格 + 左右各 2 格全是空气」
/// 的天窗时才会重新进入清理阶段——天窗判定就是原版避免把洞穴内部的墙当浮空墙清掉的闸门。
///
/// 原版整体跑两趟：先左→右（沙/黑沙/血沙都不算实心块），再右→左（只有普通沙不算）。
/// 第二趟刻意放宽保护范围，用来补掉第一趟清墙后新露出的邪恶沙漠地表残留墙体，两趟都保留。
///
/// 无限世界：两趟顺序、两趟的沙保护差异、以及 50% 判定都按原版保留。
/// 两遍在连通候选内保序；相隔足够远的候选不共享随机流。
/// </summary>
public sealed class CleanUpDirtPass : ChunkGenPass
{
    /// <summary>原版横向清墙的最大偏移（i±3）。</summary>
    private const int NeighborReach = 3;

    private const int SaltNeighborClear = 7301;

    private readonly int _regionalVersion;

    public CleanUpDirtPass() : this(0)
    {
    }

    public CleanUpDirtPass(int regionalVersion)
        : base("Clean Up Dirt", 0.5f,
            category: regionalVersion > 0 ? PassCategory.TerrainShape : PassCategory.CleanupAndFraming,
            readScope: regionalVersion > 0 ? PassReadScope.TargetPlusLocalNeighbor : PassReadScope.TargetChunkOnly,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    // 仅在两列的读写区间完全不交时断开。两遍共享曝光与删墙状态，不能按块边界截断。
    internal sealed class WallPlan
    {
        internal readonly int[][] Rows;
        internal readonly List<(int Left, int Right)> Runs = new();
        internal readonly int Radius;

        internal WallPlan(PassLayer prior)
        {
            Rows = CollectDirtWallCandidates(prior);
            for (int x = NeighborReach; x < Rows.Length - NeighborReach; x++)
            {
                if (Rows[x].Length == 0) continue;
                if (Runs.Count == 0 || x - Runs[^1].Right >= NeighborReach * 2) Runs.Add((x, x + 1));
                else Runs[^1] = (Runs[^1].Left, x + 1);
            }
            foreach ((int left, int right) in Runs)
                Radius = Math.Max(Radius, (right - 1 + NeighborReach) / prior.Geometry.Width - (left - NeighborReach) / prior.Geometry.Width);
        }
    }

    private static readonly int[] DirtWallOffsets = [-1, -2, -3, 1, 2, 3];

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, layer =>
        {
            WallPlan plan = ctx.DirtWalls ?? throw new InvalidOperationException("Missing dirt wall candidates.");
            ctx.DirtWalls = null;
            int[][] rows = plan.Rows;
            List<PassLayer.Site> sites = new(plan.Runs.Count);
            foreach ((int left, int right) in plan.Runs)
            {
                Rectangle area = Rectangle.FromLTRB(left - NeighborReach, 0, right + NeighborReach, layer.Region.WorldLayers.Surface);
                sites.Add(new(area, 0, () => Sweep((left, right))));
            }
            layer.BindSites(sites);
            // 只交接可能删墙的行。不能把整块天空当成后续坡面与排液的输入。
            layer.VisitFootprint = (owner, visit) =>
            {
                int left = (int)layer.Geometry.GetChunkStartX(owner), right = left + layer.Geometry.Width;
                int top = layer.Geometry.GetChunkStartY(owner), bottom = top + layer.Geometry.Height;
                for (int x = Math.Max(NeighborReach, left - NeighborReach); x < Math.Min(rows.Length - NeighborReach, right + NeighborReach); x++)
                foreach (int y in rows[x])
                {
                    if (y < top || y >= bottom) continue;
                    for (int col = Math.Max(x - NeighborReach, left); col < Math.Min(x + NeighborReach + 1, right); col++) visit(col, y);
                }
            };

            void Sweep((int Left, int Right) span)
            {
                // 两遍共享删墙位，末尾按列、行顺序枚举置位，不再对坐标做哈希和二次排序。
                int left = span.Left - NeighborReach;
                int stride = (layer._region._worldSurface + 4 + 63) / 64;
                ulong[] removed = new ulong[(span.Right + NeighborReach - left) * stride];
                for (int sweep = 0; sweep < 2; sweep++)
                {
                    bool forward = sweep == 0;
                    int first = forward ? span.Left : Math.Min(span.Right - 1, layer._settings.Width - 5);
                    int end = forward ? span.Right : Math.Max(4, span.Left - 1);
                    for (int x = first; forward ? x < end : x > end; x += forward ? 1 : -1)
                    {
                        ChunkRandomState random = new(layer._settings.Seed, checked(layer.RegionOriginX + x));
                        bool exposed = true;
                        int previous = -1;
                        foreach (int y in rows[x])
                        {
                            // 实心非沙必定封闭，开窗必定恢复。两者之间的行沿用进入时的状态。
                            for (int r = y - 1; r > previous; r--)
                            {
                                ref TileSnapshot above = ref layer.Cell(x, r);
                                if (above.HasTile && !Protected(above.TileType, forward)) { exposed = false; break; }
                                if (Open((x, r), in above)) { exposed = true; break; }
                            }
                            previous = y;
                            ref TileSnapshot center = ref layer.Cell(x, y);
                            if (!exposed) { exposed = Open((x, y), in center); continue; }
                            ushort wall = center.WallType;
                            if (wall is 2 or 40 or 64 || forward && wall == 86) removed[(x - left) * stride + (y >> 6)] |= 1UL << (y & 63);
                            if (Protected(center.TileType, forward)) continue;
                            foreach (int dx in DirtWallOffsets)
                            {
                                if (Wall(x + dx, y) is not (2 or 40)) continue;
                                if (Math.Abs(dx) == 1 || random.HashRange(y, SaltNeighborClear + sweep * 8 + dx, 0, 2) == 0)
                                    removed[(x + dx - left) * stride + (y >> 6)] |= 1UL << (y & 63);
                            }
                            exposed = !center.HasTile;
                        }
                    }
                }

                for (int word = 0; word < removed.Length; word++)
                for (ulong bits = removed[word]; bits != 0; bits &= bits - 1)
                    layer.Cell(left + word / stride, word % stride * 64 + BitOperations.TrailingZeroCount(bits), true).WallType = 0;

                static bool Protected(ushort type, bool forward) => type == 53 || forward && type is (112 or 234);
                bool Removed(int x, int y) => (removed[(x - left) * stride + (y >> 6)] & (1UL << (y & 63))) != 0;
                ushort Wall(int x, int y) => Removed(x, y) ? (ushort)0 : layer.Cell(x, y).WallType;
                bool Open((int X, int Y) at, in TileSnapshot first)
                {
                    (int x, int y) = at;
                    return !first.HasTile && !layer.Cell(x, y + 1).HasTile && !layer.Cell(x, y + 2).HasTile && !layer.Cell(x, y + 3).HasTile
                        && (first.WallType == 0 || Removed(x, y)) && Wall(x, y + 1) == 0 && Wall(x, y + 2) == 0 && Wall(x, y + 3) == 0 && Wall(x, y + 4) == 0
                        && Wall(x - 1, y) == 0 && Wall(x + 1, y) == 0 && Wall(x - 2, y) == 0 && Wall(x + 2, y) == 0;
                }
            }
        });
    }

    private static int[] CollectNativeDirtWallStarts(PassLayer layer)
    {
        int width = layer._settings.Width, limit = layer._region._worldSurface;
        int[] surface = new int[width];
        for (int x = 0; x < width; x++) surface[x] = (int)layer._region.Surface[x];
        Dictionary<(int X, int Y), bool> overrides = new();
        foreach (((int x, int y), TileSnapshot tile) in layer._region._dunes.Value.SelectMany(group => group))
            if (y < limit && tile.HasTile != (y >= surface[x])) overrides.Add((x, y), tile.HasTile);
        foreach ((int x, int y) in layer._region.Tunnels.Concat(layer._region.Mountains).SelectMany(group => group))
        {
            if (y >= limit) continue;
            if (y < surface[x]) overrides[(x, y)] = true;
            else overrides.Remove((x, y));
        }

        // 纯地表从三列中最深的地表再下一行开始铺墙。只在地形改写处复核双层实心顶。
        int[] starts = new int[width];
        Array.Fill(starts, limit);
        Func<int, int, bool> active = Active;
        for (int x = 1; x < width - 1; x++)
        {
            int y = 1 + Math.Max(0, Math.Max(surface[x], Math.Max(surface[x - 1], surface[x + 1])));
            if (y < limit && DirtWallBackgroundsPass.HasDirtWallRoof((x, y), active)) starts[x] = y;
        }
        foreach ((int x, int y) in overrides.Keys)
        {
            for (int col = Math.Max(1, x - 1); col <= Math.Min(width - 2, x + 1); col++)
                for (int row = Math.Max(1, y); row <= y + 2 && row < starts[col]; row++)
                    if (DirtWallBackgroundsPass.HasDirtWallRoof((col, row), active)) starts[col] = row;
        }
        return starts;

        bool Active(int x, int y) => overrides.TryGetValue((x, y), out bool active) ? active : y >= surface[x];
    }

    private static int[][] CollectDirtWallCandidates(PassLayer layer)
    {
        int width = layer._settings.Width, limit = layer._region._worldSurface;
        HashSet<int>?[] candidates = new HashSet<int>?[width];
        int[] nativeWall = CollectNativeDirtWallStarts(layer);
        int[] nearWall = new int[width];
        Array.Fill(nearWall, limit);
        for (int x = NeighborReach; x < width - NeighborReach; x++)
        {
            for (int col = x - NeighborReach; col <= x + NeighborReach; col++) nearWall[x] = Math.Min(nearWall[x], nativeWall[col]);
            // 原始天空一直延伸至首块的上一行；首块自身也以 exposed 状态处理。
            for (int y = nearWall[x]; y < limit && y <= (int)layer._region.Surface[x]; y++) Add(x, y);
        }

        foreach (((int x, int y), TileSnapshot tile) in layer._region._dunes.Value.SelectMany(group => group)) Input((x, y), tile, true);
        foreach ((int x, int y) in layer._region._ocean.Value.SelectMany(group => group)) Opening(x, y, false);
        foreach ((int x, int y) in layer._region._sandPatches.Value.InRange((NeighborReach, 0, width - NeighborReach, limit - 1))) Opening(x, y, false);
        foreach (KeyValuePair<(int X, int Y), SurfaceCut> cut in layer._region._surfaceCaves.Value.SelectMany(group => group)) Opening(cut.Key.X, cut.Key.Y, true);
        if (layer._settings.DontStarve)
            foreach (WaveEdit edit in layer._region._waveEffects.Value.Tiles.SelectMany(group => group))
                if (edit.Killed) Opening(edit.X, edit.Y, true);

        // 三种洞穴保存首次命中的两位事件。仅读候选墙带及小土团的下边缘，跳过全零字节。
        foreach (HoleReplay mask in new[] { layer._region._smallHoles.Value, layer._region._dirtLayerCaves.Value, layer._region._rockLayerCaves.Value })
        {
            for (int x = NeighborReach; x < width - NeighborReach; x++)
            {
                if (mask[x] is not byte[] column || nearWall[x] >= limit) continue;
                int start = Math.Max(0, nearWall[x] - 1) / 4;
                int end = Math.Min(column.Length, (limit + MudCavesToGrassPass.ClumpLimit + 3) / 4);
                for (int i = start; i < end; i++)
                {
                    int hits = column[i];
                    for (int y = 4 * i; hits != 0; hits >>= 2, y++)
                        if ((hits & 3) != 0) Opening(x, y, true);
                }
            }
        }

        foreach ((ChunkCoord owner, JunglePass.JungleField.Page block) in layer._region.Jungle.Frozen) AddBlock(owner, block, true);
        AddChanges(layer._region._desert!);
        AddChanges(layer._region._islands!);
        AddChanges(layer._region._mushrooms!);
        foreach (PassLayer field in layer._region.PublishedLayers)
        {
            // 矿脉只改类型，不会新增空气、沙或墙。原来的开口与墙已在前序候选中。
            if (field._version >= ChunkGenerator.RegionalCleanUpDirtVersion || field._version == ChunkGenerator.RegionalShiniesVersion) continue;
            if (field._version is ChunkGenerator.RegionalMountainCavesVersion or ChunkGenerator.RegionalBeachesVersion or ChunkGenerator.RegionalOceanCavesVersion or ChunkGenerator.RegionalShimmerVersion)
                field.VisitCandidates((x, y) => Opening(x, y, false));
            AddChanges(field);
        }
        return Array.ConvertAll(candidates, set => set == null ? Array.Empty<int>() : set.Order().ToArray());

        void Add(int x, int y) => (candidates[x] ??= new HashSet<int>()).Add(y);
        void Opening(int x, int y, bool beforeClumps)
        {
            // 原生小土团小于 MudCavesToGrassPass.ClumpLimit；同列向下必在此距离内遇到生成前的空气。
            int from = beforeClumps ? y - MudCavesToGrassPass.ClumpLimit + 2 : y + 1;
            for (int row = Math.Max(nearWall[x], from); row <= y + 1 && row < limit; row++) Add(x, row);
        }
        void Input((int X, int Y) point, TileSnapshot tile, bool beforeClumps)
        {
            (int x, int y) = point;
            if (!tile.HasTile) Opening(x, y, beforeClumps);
            else if (tile.TileType is 53 or 112 or 234) Opening(x, y, false);
            if (y >= limit || tile.WallType is not (2 or 40 or 64 or 86)) return;
            int reach = tile.WallType is 2 or 40 ? NeighborReach : 0;
            for (int col = Math.Max(NeighborReach, x - reach); col <= Math.Min(width - NeighborReach - 1, x + reach); col++) Add(col, y);
        }
        void AddChanges(RegionalTileField field)
        {
            foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] entries) in field.Changes)
            {
                int top = layer._geometry.GetChunkStartY(owner);
                if (top >= limit) continue;
                int left = checked((int)layer._geometry.GetChunkStartX(owner));
                foreach ((int index, TileSnapshot tile) in entries)
                    Input((left + index / layer._geometry.Height, top + index % layer._geometry.Height), tile, false);
            }
        }
        void AddBlock(ChunkCoord owner, JunglePass.JungleField.Page block, bool beforeClumps)
        {
            int top = layer._geometry.GetChunkStartY(owner);
            if (top < limit + (beforeClumps ? MudCavesToGrassPass.ClumpLimit : 0))
            {
                int left = checked((int)layer._geometry.GetChunkStartX(owner));
                for (int word = 0; word < block.Written.Length; word++)
                for (ulong bits = block.Written[word]; bits != 0; bits &= bits - 1)
                {
                    int index = word * 64 + BitOperations.TrailingZeroCount(bits);
                    Input((left + index / layer._geometry.Height, top + index % layer._geometry.Height), block.Palette[block.Indices[index]], beforeClumps);
                }
            }
        }
    }
}
