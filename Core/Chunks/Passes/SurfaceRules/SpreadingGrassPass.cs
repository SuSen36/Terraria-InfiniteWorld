using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>
/// 地表草蔓延与表层材质扩散。对应原版 "Spreading Grass"（AddGenPasses 第 70 项）。
///
/// 原版两轮：
///   1. 逐格扫 [50, maxTilesX-50) × [50, worldSurface]：
///      丛林草(60) 的 3×3 邻域里，泥土(0) 若有空气则变丛林草、否则变泥(59)；
///      石(1)/黏土(40)/矿 的 3×3 邻域里若存在空气且能识别出主导地表材质
///     （沙 53、泥 59、丛林草 60、冰 147、雪 161、腐化 199/23），就整格替换成该材质。
///   2. 逐列从上往下：上方有空气时遇到泥土(0) 就执行 SpreadGrass(0 → 2)。
///
/// 普通地表不抽样；颠倒世界按全局列与行独立抽取曝光和侵染概率。
/// </summary>
public sealed class SpreadingGrassPass : ChunkGenPass
{
    internal SpreadingGrassPass(bool remix)
        : base("Spreading Grass", 127.7581f,
            category: PassCategory.BiomeMaterial,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: remix ? PassRandomMode.CoordinateSeeded : PassRandomMode.NoRandom)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalSpreadingGrassVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            IEnumerable<Point> orderedCandidates = layer._lateInput.Candidates;
            IEnumerable<Point> exposedRuns = layer._lateInput.Exposed;
            int jungleMin = layer._lateInput.JungleMin, jungleMax = layer._lateInput.JungleMax;
            if (!layer._settings.NotTheBees || layer._settings.Remix)
            {
                foreach(Point p in orderedCandidates)
                {
                    int i = p.X, j = p.Y;
                    layer.SelectEventColumn(i);
                    ref readonly TileSnapshot candidate = ref layer.Cell(i, j);
                    int type = candidate.TileType;

                    if (candidate.HasTile && type == 60)
                    {
                        for (int k = i - 1; k <= i + 1; k++)
                        {
                            for (int l = j - 1; l <= j + 1; l++)
                            {
                                if (layer.Cell(k, l) is { HasTile: true, TileType: 0 })
                                {
                                    if (!layer.Cell(k, l - 1).HasTile)
                                    {
                                        layer.Cell(k, l, true).TileType = 60;
                                    }
                                    else
                                    {
                                        layer.Cell(k, l, true).TileType = 59;
                                    }
                                }
                            }
                        }
                    }
                    else if (type == 1 || type == 40 || layer._settings.StructureRules.IsOre((ushort)type))
                    {
                        int num = 3;
                        bool flag = false;
                        ushort num2 = 0;
                        for (int m = i - num; m <= i + num; m++)
                        {
                            for (int n = j - num; n <= j + num; n++)
                            {
                                ref readonly TileSnapshot neighbor = ref layer.Cell(m, n);
                                if (neighbor.HasTile)
                                {
                                    if (neighbor.TileType == 53 || num2 == 53)
                                    {
                                        num2 = 53;
                                    }
                                    else if (neighbor.TileType is 59 or 60 or 147 or 161 or 199 or 23)
                                    {
                                        num2 = neighbor.TileType;
                                    }
                                }
                                else if (n < j && neighbor.WallType == 0)
                                {
                                    flag = true;
                                }
                            }
                        }
                        if (flag)
                        {
                            switch (num2)
                            {
                            case 23:
                            case 199:
                                if (layer.Cell(i, j - 1).HasTile)
                                {
                                    num2 = 0;
                                }
                                break;
                            case 59:
                            case 60:
                                if (i >= jungleMin && i <= jungleMax)
                                {
                                    num2 = (ushort)(layer.Cell(i, j - 1).HasTile ? 59u : 60u);
                                }
                                break;
                            }
                            layer.Cell(i, j, true).TileType = num2;
                        }
                    }

                }
                foreach (Point p in exposedRuns)
                {
                    layer.SelectEventColumn(p.X);
                    ref readonly TileSnapshot tile = ref layer.Cell(p.X, p.Y);
                    if (!tile.HasTile || tile.TileType is not (TileID.Dirt or TileID.Grass)) continue;
                    CheckSurfaceClump(layer, p);
                    if (layer.Cell(p.X, p.Y) is { HasTile: true, TileType: TileID.Dirt }) layer.SpreadGrass(p.X, p.Y, TileID.Dirt, TileID.Grass);
                }
            }
            // 先按原序消费地表，再接回实际排液量。提前借入其它地表页会改变曝光枚举。
            PassLayer cleanup = layer.Region.RequireLayer(ChunkGenerator.RegionalQuickCleanupVersion);
            cleanup.VisitSources?.Invoke((x, y) =>
            {
                layer.SelectEventColumn(x);
                layer.Cell(x, y);
            });
            layer.LiquidCount += cleanup.CleanupLiquidEvents;
            if (layer._settings.Remix) SpreadRemixGrass(layer);
            layer.BindEvents();
        });
    }

    // 山洞、地牢和斜坡会在母本的首次清团后切断地表。只复查草化命中的土层，
    // 沿用 tileCounter 的四连通上限和只撤销 active 的语义，不拆除相邻物件的支撑。
    private static void CheckSurfaceClump(PassLayer layer, Point start)
    {
        Span<Point> cells = stackalloc Point[MudCavesToGrassPass.ClumpLimit];
        ReadOnlySpan<Point> directions = stackalloc Point[] { new(-1, 0), new(1, 0), new(0, -1), new(0, 1) };
        // 上限为20格，任意待查邻格距起点不超过19。空格也记入本次访问，避免重复借页。
        const int radius = MudCavesToGrassPass.ClumpLimit - 1;
        Span<ulong> seen = stackalloc ulong[radius * 2 + 1];
        seen.Clear();
        seen[radius] = 1UL << radius;
        cells[0] = start;
        int count = 1;
        bool anchored = false;
        for (int i = 0; i < count && !anchored; i++)
        {
            foreach (Point delta in directions)
            {
                Point next = new(cells[i].X + delta.X, cells[i].Y + delta.Y);
                ref ulong column = ref seen[next.X - start.X + radius];
                ulong bit = 1UL << (next.Y - start.Y + radius);
                if ((column & bit) != 0) continue;
                column |= bit;
                if ((uint)next.X >= layer._settings.Width || (uint)next.Y >= layer._settings.Height)
                {
                    anchored = true;
                    break;
                }
                ref readonly TileSnapshot tile = ref layer.Cell(next.X, next.Y);
                if (!tile.HasTile) continue;
                if (tile.TileType is not (TileID.Dirt or TileID.Grass) || !layer._lateInput.Clearable[tile.TileType])
                {
                    anchored = true;
                    break;
                }
                cells[count++] = next;
                anchored = count == cells.Length;
                if (anchored) break;
            }
        }
        if (!anchored)
            foreach (Point p in cells[..count]) layer.Cell(p.X, p.Y, true).HasTile = false;
    }

    private static void SpreadRemixGrass(PassLayer layer)
    {
        LateDecorationCandidates index = layer._region._decorationCandidates!;
        for (int sweep = 0; sweep < 2; sweep++)
        for (int x = 5; x < layer._settings.Width - 5; x++)
        {
            ChunkRandomState domain = new(layer._settings.Seed, checked(layer.RegionOriginX + x));
            int top = (int)layer._lateInput.RockLow + domain.HashRange(sweep, layer._version, -1, 2);
            ReadOnlySpan<ulong> words = index.RemixColumn(x);
            for (int w = top / 64; w < words.Length && w * 64 < layer._settings.Height - 200; w++)
            for (ulong bits = words[w]; bits != 0; bits &= bits - 1)
            {
                int y = w * 64 + BitOperations.TrailingZeroCount(bits);
                if (y < top || y >= layer._settings.Height - 200) continue;
                layer.SelectEventColumn(x);
                ref readonly TileSnapshot tile = ref layer.Cell(x, y);
                if (sweep == 0 && tile.HasTile && tile.TileType == 0)
                {
                    bool exposed = false;
                    for (int dx = -1; dx <= 1 && !exposed; dx++)
                        for (int dy = -1; dy <= 1; dy++) exposed |= !layer.Cell(x + dx, y + dy).HasTile;
                    if (exposed) layer.Cell(x, y, true).TileType = 2;
                }
                else if (sweep == 1 && tile.TileType == 2 && !layer.Cell(x, y - 1).HasTile && domain.HashRange(y, layer._version + 1, 0, 20) == 0) SunflowersPass.Place(layer, (x, y - 1));
            }
        }
        int edge = layer._settings.Width / 7;
        for (int x = 10; x < layer._settings.Width - 10; x++)
        {
            ChunkRandomState domain = new(layer._settings.Seed, checked(layer.RegionOriginX + x));
            int end = x < edge + 2 || x >= layer._settings.Width - edge - 2 ? layer._settings.Height - 10 : layer._region._worldSurface + 2;
            layer.SelectEventColumn(x);
            for (int y = 10; y < end; y++)
            {
                if (!(y < layer._region._worldSurface + domain.HashRange(y, layer._version + 2, 0, 3) ||
                    x < edge + domain.HashRange(y, layer._version + 3, 0, 3) ||
                    x >= layer._settings.Width - edge - domain.HashRange(y, layer._version + 4, 0, 3))) continue;
                bool crimson = layer._settings.Drunk ? (x < layer._settings.Width / 2 + domain.HashRange(y, layer._version + 5, -2, 3)) == layer._settings.CrimsonLeft : layer._settings.Crimson;
                for (int col = x - 1; col <= x + 1; col++)
                {
                    ReadOnlySpan<ulong> words = index.RemixColumn(col);
                    for (int row = y - 1; !words.IsEmpty && row <= y + 1; row++)
                        if ((words[row / 64] & (1UL << (row & 63))) != 0) layer.ConvertRemixMaterial(col, row, crimson);
                }
                ReadOnlySpan<ulong> center = index.RemixColumn(x);
                if (center.IsEmpty || (center[y / 64] & (1UL << (y & 63))) == 0) continue;
                ref readonly TileSnapshot color = ref layer.Cell(x, y);
                if (color.TileColor == 0 && color.WallColor == 0) continue;
                ref TileSnapshot painted = ref layer.Cell(x, y, true);
                painted.TileColor = painted.WallColor = 0;
            }
        }
        layer._lateSolid[225] = true;
        layer.IndexUnderworldLiquidSources();
        if (layer._settings.GeneratingWorld) layer.ClearSettleShimmerWater(layer._lateInput.Shimmer);
        layer.SettleUnderworldLiquid();
        if (layer._settings.GeneratingWorld) layer.ClearSettleShimmerWater(layer._lateInput.Shimmer);
        foreach ((int x, int y) in layer.IndexedSettleRows((layer._settings.Height - 200, layer._settings.Height - 136), ((int)(layer._settings.Width * 0.31), (int)(layer._settings.Width * 0.69) + 14)))
        {
            layer.SelectEventColumn(x);
            if (layer.Cell(x, y).LiquidAmount != 0) layer.Cell(x, y, true).LiquidAmount = 0;
        }
        layer._lateSolid[225] = layer._lateSolid[484] = false;
    }
}
