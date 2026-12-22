using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 苔藓。对应原版 "Moss" 生成段。
///
/// 原版这一段是六件独立的事，参数逐字：
///   1. <c>randMoss</c>：world 级摇三种苔藓色 mossType[0..2]（0..4 互不相同），
///      neonMossType 从 {539,536,534,625} 里取一个。
///   2. <c>setMoss</c>：按 x 落在世界宽度的 1/3、2/3 分界选 mossType 下标，
///      mossWall = 54 + mossType[i]，mossTile = 179 + mossType[i]。
///   3. 霓虹苔藓：num = maxTilesX/2100（大世界 4）块，y ∈ [rockLayer+40, lavaLine-40)，
///      附近 ±50 内出现 70/60/367/368/161/147/396/397/地牢砖就换点；成功后 neonMossBiome
///      做半径 60..80 ×(maxTilesX/4200) 的游走团，把露头石头刷成霓虹苔。
///   4. 苔藓斑块：maxTilesX*0.01（84）个，y ∈ [mid(surface,rock), waterLine)，
///      setMoss + Spread.Moss（364-459 的无界 BFS：洞内刷苔藓墙，实心面把 1 号石刷成 mossTile）。
///   5. 逐列点苔：三档。
///      a. maxTilesX 次（每列一次），y ∈ [mid, lavaLine)，type == 1 → 直接改成 mossTile；
///      b. maxTilesX*0.05次，同带，要求 type == 1 且四邻有空位；
///      c. maxTilesX*0.065次，y ∈ [waterLine, UnderworldLayer)，四邻有空位且 ±25 内
///         岩浆格 > 20 → 改成 381（岩浆苔）。
///   6. 邻格扩散：全图扫描，凡是 Main.tileMoss 的格，把四邻的 1 号石也刷成同种苔。
///
/// 正式模式从全球固定距离来源抽取霓虹、洞室、点苔、露头及岩浆苔候选，失败不补足区域配额。
/// 苔藓色带按全球 X 周期化；洞室门槛、材料验证、邻格扩散和修改候选的顺序沿用母本。
/// 跨区域的材料验证与洞室输入尚未接通，所有者边界仍受现有读写范围限制。
/// </summary>
public sealed class MossPass : ChunkGenPass
{
    /// <summary>大型世界宽度：setMoss 的三分之一分界按它周期化。</summary>
    internal const int CaveLimit = 2500;
    private const int MossPeriod = GenDensity.VanillaLargeMaxTilesX;

    /// <summary>苔藓色带宽度 = 8400 / 3。</summary>
    private const int MossBandWidth = MossPeriod / 3;

    /// <summary>普通苔藓图格基址（原版 setMoss：179 + mossType）。</summary>
    private const int MossTileBase = 179;

    /// <summary>普通苔藓墙基址（原版 setMoss：54 + mossType）。</summary>
    private const int MossWallBase = 54;

    /// <summary>1 = 石头；苔藓只长在石头上（原版 type == 1）。</summary>
    private const ushort StoneTile = 1;

    /// <summary>381 = 岩浆苔。</summary>
    private const ushort LavaMossTile = 381;

    /// <summary>原版 neonMossBiome 的四色候选。</summary>
    private static readonly ushort[] NeonMossTiles = { 539, 536, 534, 625 };

    /// <summary>斑块 BFS 的访问上限：原版会铺满整条洞，区块版必须给每 chunk 定预算。</summary>
    private const int MaxPatchCells = 600;

    /// <summary>斑块数量 = maxTilesX * 0.01（大世界 84）⇒ 列距 100。</summary>
    private const int PatchCount = 84;

    /// <summary>霓虹苔藓块数 = maxTilesX / 2100（大世界 4）⇒ 列距 2100。</summary>
    private const int NeonPlotCount = GenDensity.VanillaLargeMaxTilesX / 2100;

    /// <summary>露头苔次数 = maxTilesX * 0.05（大世界 420）⇒ 列距 20。</summary>
    private const int ExposedMossCount = 420;

    /// <summary>岩浆苔次数 = maxTilesX * 0.065（大世界 546）⇒ 列距 15。</summary>
    private const int LavaMossCount = 546;

    /// <summary>岩浆苔的岩浆浓度阈值（原版：±25 内岩浆格 > 20）。</summary>
    private const int LavaMossThreshold = 20;

    /// <summary>岩浆浓度采样半径（原版 num18 = 25）。</summary>
    private const int LavaSampleRadius = 25;

    /// <summary>原版 Main.UnderworldLayer 的近似：世界底部 200 行是地狱。</summary>
    private const int UnderworldLayerOffset = 200;

    /// <summary>霓虹团半径基数（原版：rad 60..80，再乘 maxTilesX/4200）。</summary>
    private const int NeonRadiusMin = 60;
    private const int NeonRadiusMax = 80;

    /// <summary>霓虹团步数（原版：30..40 步，每步半径 ×0.98）。</summary>
    private const int NeonStepsMin = 30;
    private const int NeonStepsMax = 40;

    private const int SaltMossColor = 11001;
    private const int SaltNeonColor = 11002;
    private const int SaltPatchColumn = 11003;
    private const int SaltPatchDepth = 11004;
    private const int SaltNeonColumn = 11005;
    private const int SaltNeonDepth = 11006;
    private const int SaltNeonWalk = 11007;
    private const int SaltPointColumn = 11008;
    private const int SaltPointDepth = 11009;
    private const int SaltExposedColumn = 11010;
    private const int SaltExposedDepth = 11011;
    private const int SaltLavaColumn = 11012;
    private const int SaltLavaDepth = 11013;

    private static readonly int PatchSpacing = Spacing(PatchCount);
    private static readonly int NeonSpacing = Spacing(NeonPlotCount);
    private static readonly int ExposedSpacing = Spacing(ExposedMossCount);
    private static readonly int LavaSpacing = Spacing(LavaMossCount);

    private readonly int _regionalVersion;

    public MossPass() : this(0)
    {
    }

    internal MossPass(int regionalVersion)
        : base("Moss", 0.5f,
            category: PassCategory.ResourceAndObject,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            Point shimmer = layer._region.RequireLayer(ChunkGenerator.RegionalShimmerVersion).ShimmerCenter!.Value;
            IEnumerable<(int X, int Y)> previousMoss = PreviousMossCells(layer);
            ushort crackedBrick = layer._region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
            SortedSet<(int X, int Y)> candidates = new(previousMoss);
            layer._caveCrackedBrick = crackedBrick;
            layer._caveIceSolid = layer._caveWoodSolid = true;
            layer.Caves._mossCursor = (-1, -1);
            layer.Caves._mossCandidates = candidates;
            if (!layer._settings.NotTheBees || layer._settings.Remix)
            {
                RollMossPalette(layer);
                double neonDensity = 1.0 / 2100 * (layer._settings.Remix ? 1.5 : layer._settings.Anniversary ? 2 : 1);
                foreach ((int? candidateX, Random random) in FeatureSources.Attempts(layer, (SaltNeonColumn, neonDensity, -1)))
                {
                    int num4 = candidateX ?? random.Next(100, layer._settings.Width - 100);
                    layer.SelectEventColumn(num4);
                    layer.Caves._neonMoss = NeonMossTypes[random.Next(NeonMossTypes.Length)];
                    if (layer._settings.Anniversary && !layer._settings.Remix)
                    {
                        if (random.Next(2) == 0)
                        {
                            RollMossPalette(layer, (true, random));
                        }
                    }
                    // 材料验证依赖完整的左右五十列，邻区输入尚未开放时保留所有者边界限制。
                    if ((num4 < 50 || num4 >= layer._settings.Width - 50)) continue;
                    (int surface, _, int rock, _) = FeatureSources.Bounds(layer.Region, num4);
                    int num5 = !layer._settings.Remix ? random.Next(rock + 40, layer._region._holeLavaLine - 40) : random.Next(surface + 50, rock - 50);
                    bool flag = false;
                    int num6 = 50;
                    for (int i = num4 - num6; i <= num4 + num6; i++)
                    {
                        for (int j = num5 - num6; j <= num5 + num6; j++)
                        {
                            ref TileSnapshot tile = ref layer.Cell(i, j);
                            if (tile.HasTile)
                            {
                                int type = tile.TileType;
                                if (layer._settings.Remix)
                                {
                                    if (type == 60 || type == 161 || type == 147 || (type is 41 or 43 or 44) || type == 25 || type == 203)
                                    {
                                        flag = true;
                                        i = num4 + num6 + 1;
                                        break;
                                    }
                                }
                                else if (type == 70 || type == 60 || type == 367 || type == 368 || type == 161 || type == 147 || type == 396 || type == 397 || (type is 41 or 43 or 44))
                                {
                                    flag = true;
                                    i = num4 + num6 + 1;
                                    break;
                                }
                            }
                        }
                    }
                    if (!flag)
                    {
                        int maxY = layer._region._holeLavaLine;
                        if (layer._settings.Remix)
                        {
                            maxY = rock + 50;
                        }
                        SpreadNeonMoss((layer, random), (num4, num5, maxY));
                    }
                }
                layer.Caves._caveLimit = CaveLimit;
                foreach ((int? candidateX, Random random) in FeatureSources.Attempts(layer, (SaltPatchColumn, 0.01, (int)(layer._settings.Width * 0.01))))
                {
                    int num8 = candidateX ?? random.Next(200, layer._settings.Width - 200);
                    layer.SelectEventColumn(num8);
                    (int surface, _, int rock, _) = FeatureSources.Bounds(layer.Region, num8);
                    int num9 = random.Next(((surface + rock) / 2), layer._region._holeWaterLine);
                    if (layer._settings.Remix)
                    {
                        num9 = random.Next(surface, rock);
                    }
                    if (!(NearShimmer(num8, num9)))
                    {
                        int num10 = layer.CountCave(num8, num9);
                        if (num10 is >= 10 and < CaveLimit && layer.Caves._caveLava == 0 && layer.Caves._caveIce == 0 && layer.Caves._caveRock != 0 && layer.Caves._caveShroom == 0)
                        {
                            SelectMoss(layer, num8, num9);
                            SpreadCaveMoss(layer, num8, num9);
                        }
                    }
                }
                foreach ((int? candidateX, Random random) in FeatureSources.Attempts(layer, (SaltPointColumn, 1.0, layer._settings.Width)))
                {
                    int num11 = candidateX ?? random.Next(50, layer._settings.Width - 50);
                    layer.SelectEventColumn(num11);
                    (int surface, _, int rock, _) = FeatureSources.Bounds(layer.Region, num11);
                    int num12 = !layer._settings.Remix ? random.Next(((surface + rock) / 2), layer._region._holeLavaLine) : random.Next(surface, layer._settings.Height - 300);
                    if (!(NearShimmer(num11, num12)) && layer.Cell(num11, num12).TileType == 1)
                    {
                        SelectMoss(layer, num11, num12);
                        SetCandidate(num11, num12, layer.Caves._mossTile);
                    }
                }
                foreach ((int? candidateX, Random random) in FeatureSources.Attempts(layer, (SaltExposedColumn, 0.05, -1)))
                {
                    int num14 = candidateX ?? random.Next(50, layer._settings.Width - 50);
                    layer.SelectEventColumn(num14);
                    if ((num14 == 0 || num14 == layer._settings.Width - 1)) continue;
                    (int surface, _, int rock, _) = FeatureSources.Bounds(layer.Region, num14);
                    int num15 = !layer._settings.Remix ? random.Next(((surface + rock) / 2), layer._region._holeLavaLine) : random.Next(surface, layer._settings.Height - 300);
                    if (!(NearShimmer(num14, num15)) && layer.Cell(num14, num15).TileType == 1 && (!layer.Cell(num14 - 1, num15).HasTile || !layer.Cell(num14 + 1, num15).HasTile || !layer.Cell(num14, num15 - 1).HasTile || !layer.Cell(num14, num15 + 1).HasTile))
                    {
                        SelectMoss(layer, num14, num15);
                        SetCandidate(num14, num15, layer.Caves._mossTile);
                    }
                }
                foreach ((int? candidateX, Random random) in FeatureSources.Attempts(layer, (SaltLavaColumn, 0.065 * (layer._settings.Remix ? 2 : 1), -1)))
                {
                    int num16 = candidateX ?? random.Next(50, layer._settings.Width - 50);
                    layer.SelectEventColumn(num16);
                    if ((num16 < LavaSampleRadius || num16 >= layer._settings.Width - LavaSampleRadius)) continue;
                    int rock = FeatureSources.Bounds(layer.Region, num16).RockLow;
                    int num17 = ((!layer._settings.Remix) ? random.Next(layer._region._holeWaterLine, (layer._settings.Height - 200)) : random.Next(layer._region._holeLavaLine, rock + 50));
                    if (layer.Cell(num16, num17).TileType == 1 && (!layer.Cell(num16 - 1, num17).HasTile || !layer.Cell(num16 + 1, num17).HasTile || !layer.Cell(num16, num17 - 1).HasTile || !layer.Cell(num16, num17 + 1).HasTile))
                    {
                        int num18 = 25;
                        int num19 = 0;
                        for (int m = num16 - num18; m < num16 + num18; m++)
                        {
                            for (int n = num17 - num18; n < num17 + num18; n++)
                            {
                                ref TileSnapshot tile = ref layer.Cell(m, n);
                                if (tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava)
                                {
                                    num19++;
                                }
                            }
                        }
                        if (num19 > 20)
                        {
                            SetCandidate(num16, num17, 381);
                        }
                    }
                }
                while (candidates.Count != 0)
                {
                    (int x, int y) = candidates.Min;
                    candidates.Remove((x, y));
                    layer.SelectEventColumn(x);
                    TileSnapshot seed = layer.Cell(x, y);
                    if (!seed.HasTile || seed.TileType is not (>= 179 and <= 183 or 381 or 534 or 536 or 539 or 625 or 627)) continue;
                    layer.Caves._mossCursor = (x, y);
                    foreach (Point offset in CaveWallSpread.CaveNeighbors) layer.SpreadGrass(x + offset.X, y + offset.Y, 1, seed.TileType);
                }
                layer.Caves._mossCandidates = null;
            }
            bool NearShimmer(int x, int y) => (double)(x - shimmer.X) * (x - shimmer.X) + (double)(y - shimmer.Y) * (y - shimmer.Y) < 150 * 150;
            void SetCandidate(int x, int y, ushort type)
            {
                ref TileSnapshot tile = ref layer.Cell(x, y, true);
                tile.TileType = type;
                if (tile.HasTile) candidates.Add((x, y));
            }
            layer.Caves.Visited = null;
            layer.BindEvents();
        });
    }

    private static int Spacing(int count)
    {
        if (count <= 0)
        {
            return GenDensity.VanillaLargeMaxTilesX;
        }

        return Math.Max(1, (int)Math.Round(GenDensity.VanillaLargeMaxTilesX / (double)count));
    }

    /// <summary>
    /// 三种苔藓色：原版 randMoss 用 while 保证互不相同；这里用同一种"撞了就顺移"的语义，
    /// 但种子来自世界种子，因此同一种子下三种色序恒定。
    /// </summary>
    private static int[] MossColors(ChunkGenContext ctx)
    {
        var colors = new int[3];
        colors[0] = ctx.Hash(0, SaltMossColor) % 5;
        colors[1] = ctx.Hash(1, SaltMossColor) % 5;
        while (colors[1] == colors[0])
        {
            colors[1] = (colors[1] + 1) % 5;
        }

        colors[2] = ctx.Hash(2, SaltMossColor) % 5;
        while (colors[2] == colors[0] || colors[2] == colors[1])
        {
            colors[2] = (colors[2] + 1) % 5;
        }

        return colors;
    }

    /// <summary>对应 setMoss：按 X 落在周期内哪三分之一决定苔藓色，再换成 (tile, wall)。</summary>
    private static void ResolveMoss(ChunkGenContext ctx, int[] colors, long globalX, out ushort mossTile, out ushort mossWall)
    {
        int phase = (int)(((globalX % MossPeriod) + MossPeriod) % MossPeriod);
        int third = Math.Min(2, phase / MossBandWidth);
        mossTile = (ushort)(MossTileBase + colors[third]);
        mossWall = (ushort)(MossWallBase + colors[third]);
    }

    /// <summary>
    /// 霓虹苔藓块：原版 neonMossBiome 是"半径 60..80×2、30..40 步、每步 ×0.98"的游走团。
    /// 区块版只保留几何与判定（露头石头），团的起点/方向由 band 哈希决定，跨 chunk 可重放。
    /// </summary>
    private static void ScatterNeonPlots(ChunkGenContext ctx, int minY, int maxY)
    {
        if (maxY <= minY)
        {
            return;
        }

        ushort neonTile = NeonMossTiles[ctx.Hash(0, SaltNeonColor) % NeonMossTiles.Length];
        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;
        long firstBand = ChunkGeometry.FloorDiv(chunkStartX - 120, NeonSpacing);
        long lastBand = ChunkGeometry.FloorDiv(chunkEndX + 120, NeonSpacing);

        for (long band = firstBand; band <= lastBand; band++)
        {
            long globalX = band * NeonSpacing + ctx.HashRange(band, SaltNeonColumn, 0, NeonSpacing);
            int startY = ctx.HashRange(band, SaltNeonDepth, minY, maxY);

            // 团可以横向游走 ~120 格，所以两端都要外扩；只有起点在带内时才有意义。
            if (!ctx.IsInChunkX(globalX))
            {
                continue;
            }

            double radius = ctx.HashRange(band, SaltNeonDepth + 1, NeonRadiusMin, NeonRadiusMax)
                * (GenDensity.VanillaLargeMaxTilesX / 4200.0);
            int steps = ctx.HashRange(band, SaltNeonDepth + 2, NeonStepsMin, NeonStepsMax);

            double posX = globalX;
            double posY = startY;
            double dirX = ctx.HashRange(band, SaltNeonWalk, -10, 11) * 0.1;
            double dirY = ctx.HashRange(band, SaltNeonWalk + 1, -10, 11) * 0.1;

            for (int step = 0; step < steps; step++)
            {
                radius *= 0.98;
                PaintNeonDisc(ctx, posX, posY, radius, neonTile);

                posX += dirX;
                posY += dirY;

                // 原版：方向每步受 ±2 扰动并 clamp 到 ±10。
                dirX += ctx.HashRange(band, SaltNeonWalk + 2 + step * 2, -2, 3);
                dirY += ctx.HashRange(band, SaltNeonWalk + 3 + step * 2, -2, 3);
                dirX = Math.Clamp(dirX, -10.0, 10.0);
                dirY = Math.Clamp(dirY, -10.0, 10.0);
            }
        }
    }

    /// <summary>把圆内"露头石头"刷成霓虹苔：对应原版的 Length &lt; num8*0.8 与四邻有空位。</summary>
    private static void PaintNeonDisc(ChunkGenContext ctx, double centerX, double centerY, double radius, ushort neonTile)
    {
        double limit = radius * 0.8;
        int minX = (int)Math.Floor(centerX - limit);
        int maxX = (int)Math.Ceiling(centerX + limit);
        int minY = (int)Math.Floor(centerY - limit);
        int maxY = (int)Math.Ceiling(centerY + limit);

        for (int globalX = minX; globalX <= maxX; globalX++)
        {
            if (!ctx.IsInChunkX(globalX))
            {
                continue;
            }

            for (int globalY = minY; globalY <= maxY; globalY++)
            {
                if (!ctx.IsInChunkY(globalY))
                {
                    continue;
                }

                double dx = globalX - centerX;
                double dy = globalY - centerY;
                if (dx * dx + dy * dy >= limit * limit)
                {
                    continue;
                }

                int localX = ctx.LocalX(globalX);
                int localY = ctx.LocalY(globalY);
                TileSnapshot tile = ctx.Chunk[localX, localY];
                if (!tile.HasTile || tile.TileType != StoneTile)
                {
                    continue;
                }

                if (!HasExposedNeighbour(ctx, localX, localY))
                {
                    continue;
                }

                tile.TileType = neonTile;
                ctx.Chunk[localX, localY] = tile;
            }
        }
    }

    /// <summary>
    /// 苔藓斑块：原版 setMoss + Spread.Moss 的无界 BFS（洞内刷苔藓墙，实心面把石头刷成苔藓）。
    /// 裁到本 chunk 并限访问数，越界邻格视为边界。
    /// </summary>
    private static void ScatterMossPatches(ChunkGenContext ctx, int minY, int maxY)
    {
        if (maxY <= minY)
        {
            return;
        }

        int[] colors = MossColors(ctx);
        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;
        long firstBand = ChunkGeometry.FloorDiv(chunkStartX - PatchSpacing, PatchSpacing);
        long lastBand = ChunkGeometry.FloorDiv(chunkEndX + PatchSpacing, PatchSpacing);

        for (long band = firstBand; band <= lastBand; band++)
        {
            long globalX = band * PatchSpacing + ctx.HashRange(band, SaltPatchColumn, 0, PatchSpacing);
            if (!ctx.IsInChunkX(globalX))
            {
                continue;
            }

            int startY = ctx.HashRange(band, SaltPatchDepth, minY, maxY);
            if (!ctx.IsInChunkY(startY))
            {
                continue;
            }

            int localX = ctx.LocalX(globalX);
            int localY = ctx.LocalY(startY);
            if (ctx.Chunk[localX, localY].HasTile)
            {
                continue;
            }

            PatchBfs(ctx, localX, localY, colors);
        }
    }

    private static void PatchBfs(ChunkGenContext ctx, int startLocalX, int startLocalY, int[] colors)
    {
        Queue<(int X, int Y)> queue = new();
        HashSet<long> queued = new();
        HashSet<long> visited = new();
        long startKey = ((long)startLocalX << 32) ^ (uint)startLocalY;
        queued.Add(startKey);
        queue.Enqueue((startLocalX, startLocalY));

        int visitedCount = 0;
        while (queue.Count > 0 && visitedCount < MaxPatchCells)
        {
            (int x, int y) = queue.Dequeue();
            long key = ((long)x << 32) ^ (uint)y;
            if (!visited.Add(key))
            {
                continue;
            }

            visitedCount++;
            TileSnapshot tile = ctx.Chunk[x, y];
            long globalX = ctx.GlobalX(x);
            ResolveMoss(ctx, colors, globalX, out ushort mossTile, out ushort mossWall);

            if (tile.HasTile || tile.WallType != 0)
            {
                // 贴着洞的实心面只在没墙时补苔藓墙，石头则刷成苔藓。
                if (tile.HasTile)
                {
                    if (tile.WallType == 0)
                    {
                        tile.WallType = mossWall;
                    }

                    if (tile.TileType == StoneTile)
                    {
                        tile.TileType = mossTile;
                    }

                    ctx.Chunk[x, y] = tile;
                }

                continue;
            }

            tile.WallType = mossWall;
            ctx.Chunk[x, y] = tile;

            Enqueue(ctx, queue, queued, x - 1, y);
            Enqueue(ctx, queue, queued, x + 1, y);
            Enqueue(ctx, queue, queued, x, y - 1);
            Enqueue(ctx, queue, queued, x, y + 1);
        }
    }

    /// <summary>
    /// 逐列点苔（原版每列一次）：随机点正好落在石头上就整格刷成苔藓，不看是否露头。
    /// 这是原版苔藓总量的主体，因此列距 = 1。
    /// </summary>
    private static void ScatterPointMoss(ChunkGenContext ctx, int minY, int maxY)
    {
        if (maxY <= minY)
        {
            return;
        }

        int[] colors = MossColors(ctx);
        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;

        for (long globalX = chunkStartX; globalX < chunkEndX; globalX++)
        {
            long band = globalX;
            int startY = ctx.HashRange(band, SaltPointDepth, minY, maxY);
            if (!ctx.IsInChunkY(startY))
            {
                continue;
            }

            int localX = ctx.LocalX(globalX);
            int localY = ctx.LocalY(startY);
            TileSnapshot tile = ctx.Chunk[localX, localY];
            if (!tile.HasTile || tile.TileType != StoneTile)
            {
                continue;
            }

            ResolveMoss(ctx, colors, globalX, out ushort mossTile, out _);
            tile.TileType = mossTile;
            ctx.Chunk[localX, localY] = tile;
        }
    }

    /// <summary>露头苔：石头且至少一邻是空的才刷，避免整片岩体内部变苔。</summary>
    private static void ScatterExposedMoss(ChunkGenContext ctx, int minY, int maxY)
    {
        if (maxY <= minY)
        {
            return;
        }

        int[] colors = MossColors(ctx);
        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;
        long firstBand = ChunkGeometry.FloorDiv(chunkStartX - 1, ExposedSpacing);
        long lastBand = ChunkGeometry.FloorDiv(chunkEndX + 1, ExposedSpacing);

        for (long band = firstBand; band <= lastBand; band++)
        {
            long globalX = band * ExposedSpacing + ctx.HashRange(band, SaltExposedColumn, 0, ExposedSpacing);
            if (!ctx.IsInChunkX(globalX))
            {
                continue;
            }

            int startY = ctx.HashRange(band, SaltExposedDepth, minY, maxY);
            if (!ctx.IsInChunkY(startY))
            {
                continue;
            }

            int localX = ctx.LocalX(globalX);
            int localY = ctx.LocalY(startY);
            TileSnapshot tile = ctx.Chunk[localX, localY];
            if (!tile.HasTile || tile.TileType != StoneTile || !HasExposedNeighbour(ctx, localX, localY))
            {
                continue;
            }

            ResolveMoss(ctx, colors, globalX, out ushort mossTile, out _);
            tile.TileType = mossTile;
            ctx.Chunk[localX, localY] = tile;
        }
    }

    /// <summary>
    /// 岩浆苔：石头、露头、且 ±25 内岩浆格超过 20 个才刷成 381。
    /// 采样窗口裁到本 chunk：跨 chunk 的岩浆统计由各 chunk 自己近似，宁少不多。
    /// </summary>
    private static void ScatterLavaMoss(ChunkGenContext ctx, int minY, int maxY)
    {
        if (maxY <= minY)
        {
            return;
        }

        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;
        long firstBand = ChunkGeometry.FloorDiv(chunkStartX - 1, LavaSpacing);
        long lastBand = ChunkGeometry.FloorDiv(chunkEndX + 1, LavaSpacing);

        for (long band = firstBand; band <= lastBand; band++)
        {
            long globalX = band * LavaSpacing + ctx.HashRange(band, SaltLavaColumn, 0, LavaSpacing);
            if (!ctx.IsInChunkX(globalX))
            {
                continue;
            }

            int startY = ctx.HashRange(band, SaltLavaDepth, minY, maxY);
            if (!ctx.IsInChunkY(startY))
            {
                continue;
            }

            int localX = ctx.LocalX(globalX);
            int localY = ctx.LocalY(startY);
            TileSnapshot tile = ctx.Chunk[localX, localY];
            if (!tile.HasTile || tile.TileType != StoneTile || !HasExposedNeighbour(ctx, localX, localY))
            {
                continue;
            }

            if (CountLavaAround(ctx, localX, localY) <= LavaMossThreshold)
            {
                continue;
            }

            tile.TileType = LavaMossTile;
            ctx.Chunk[localX, localY] = tile;
        }
    }

    private static int CountLavaAround(ChunkGenContext ctx, int localX, int localY)
    {
        int count = 0;
        int minX = Math.Max(0, localX - LavaSampleRadius);
        int maxX = Math.Min(ctx.Geometry.Width - 1, localX + LavaSampleRadius);
        int minY = Math.Max(0, localY - LavaSampleRadius);
        int maxY = Math.Min(ctx.Geometry.Height - 1, localY + LavaSampleRadius);

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                TileSnapshot tile = ctx.Chunk[x, y];
                if (tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava)
                {
                    count++;
                    if (count > LavaMossThreshold)
                    {
                        return count;
                    }
                }
            }
        }

        return count;
    }

    /// <summary>
    /// 邻格扩散：凡是苔藓图格，把四邻的石头刷成同种苔藓。
    /// 只扫本 chunk 且单遍扫描，因此不会沿着一整片岩体无限传染。
    /// </summary>
    private static void SpreadToNeighbours(ChunkGenContext ctx)
    {
        for (int x = 0; x < ctx.Geometry.Width; x++)
        {
            for (int y = 0; y < ctx.Geometry.Height; y++)
            {
                TileSnapshot tile = ctx.Chunk[x, y];
                if (!tile.HasTile || !Main.tileMoss[tile.TileType])
                {
                    continue;
                }

                ushort mossTile = tile.TileType;
                TrySpread(ctx, x - 1, y, mossTile);
                TrySpread(ctx, x + 1, y, mossTile);
                TrySpread(ctx, x, y - 1, mossTile);
                TrySpread(ctx, x, y + 1, mossTile);
            }
        }
    }

    private static void TrySpread(ChunkGenContext ctx, int x, int y, ushort mossTile)
    {
        if (x < 0 || x >= ctx.Geometry.Width || y < 0 || y >= ctx.Geometry.Height)
        {
            return;
        }

        TileSnapshot tile = ctx.Chunk[x, y];
        if (!tile.HasTile || tile.TileType != StoneTile)
        {
            return;
        }

        tile.TileType = mossTile;
        ctx.Chunk[x, y] = tile;
    }

    private static bool HasExposedNeighbour(ChunkGenContext ctx, int localX, int localY)
    {
        return IsOpen(ctx, localX - 1, localY) || IsOpen(ctx, localX + 1, localY)
            || IsOpen(ctx, localX, localY - 1) || IsOpen(ctx, localX, localY + 1);
    }

    /// <summary>越界按"不空"处理：接缝处不会因为邻居 chunk 未生成而误判为露头。</summary>
    private static bool IsOpen(ChunkGenContext ctx, int localX, int localY)
    {
        if (localX < 0 || localX >= ctx.Geometry.Width || localY < 0 || localY >= ctx.Geometry.Height)
        {
            return false;
        }

        return !ctx.Chunk[localX, localY].HasTile;
    }

    private static void Enqueue(ChunkGenContext ctx, Queue<(int X, int Y)> queue, HashSet<long> queued, int x, int y)
    {
        if (x < 0 || x >= ctx.Geometry.Width || y < 0 || y >= ctx.Geometry.Height)
        {
            return;
        }

        long key = ((long)x << 32) ^ (uint)y;
        if (queued.Add(key))
        {
            queue.Enqueue((x, y));
        }
    }

    private static readonly ushort[] NeonMossTypes = [539, 536, 534, 625];

    internal static IEnumerable<(int X, int Y)> PreviousMossCells(PassLayer layer)
    {
        HashSet<(int X, int Y)> locations = new();
        IReadOnlyList<bool> moss = layer._settings.DecorationRules.Moss;
        // 先按版本和实际提交顺序合并，之后的 Cell 回读不得改变本轮来源。
        for (int version = ChunkGenerator.RegionalMarbleVersion; version < layer._version; version++)
        {
            if (layer._region[version] is not PassLayer { MossSources: { } sources } field) continue;
            locations.UnionWith(sources);
            field.MossSources = null;
        }
        foreach ((int x, int y) in locations)
        {
            layer.SelectEventColumn(x);
            if (layer.Cell(x, y) is { HasTile: true, TileType: ushort type } && moss[type]) yield return (x, y);
        }
    }

    private static void RollMossPalette(PassLayer layer, (bool JustNeon, System.Random? Random) roll = default)
    {
        Random random = roll.Random ?? (new Random(new ChunkRandomState(layer._settings.Seed, 0).HashRange(layer._version, SaltMossColor, 0, int.MaxValue)));
        layer.Caves._neonMoss = NeonMossTypes[random.Next(NeonMossTypes.Length)];
        if (!roll.JustNeon)
            for (int slot = 0; slot < layer.Caves._mossPalette.Length; slot++)
            {
                int color;
                do { color = random.Next(5); } while (Array.IndexOf(layer.Caves._mossPalette, color, 0, slot) >= 0);
                layer.Caves._mossPalette[slot] = color;
            }
    }

    private static void SelectMoss(PassLayer layer, int x, int y)
    {
        int band = (int)ChunkGeometry.FloorMod(layer.PlantGlobalX(x), MossPeriod) / MossBandWidth;
        int color = layer.Caves._mossPalette[band];
        layer.Caves._mossWall = (ushort)(54 + color);
        layer.Caves._mossTile = (ushort)(179 + color);
    }

    private static void SpreadCaveMoss(PassLayer layer, int startX, int startY)
    {
        Queue<Point> queue = new();
        HashSet<Point> queued = new();
        Point startPoint = new(startX, startY);
        queued.Add(startPoint);
        queue.Enqueue(startPoint);
        while (queue.TryDequeue(out Point point))
        {
            int x = point.X, y = point.Y;
            if (x < 1 || y < 1 || x >= layer._settings.Width - 1 || y >= layer._settings.Height - 1) continue;
            ref TileSnapshot tile = ref layer.Cell(x, y);
            bool stop = layer.CaveSolid(x, y) || tile.WallType != 0;
            if (tile.WallType == 0 && (!stop || tile.HasTile)) layer.Cell(x, y, true).WallType = layer.Caves._mossWall;
            if (stop && tile.HasTile && tile.TileType == 1)
            {
                layer.Cell(x, y, true).TileType = layer.Caves._mossTile;
                layer.Caves._mossCandidates!.Add((x, y));
            }
            if (stop) continue;
            foreach (Point offset in CaveWallSpread.CaveNeighbors)
            {
                Point neighbor = new(x + offset.X, y + offset.Y);
                if (queued.Add(neighbor)) queue.Enqueue(neighbor);
            }
        }
    }

    private static void SpreadNeonMoss((PassLayer Layer, Random Random) source, (int X, int Y, int MaxY) target)
    {
        (PassLayer layer, Random random) = source;
        (int i, int j, int maxY) = target;
        (int surface, _, int rock, _) = FeatureSources.Bounds(layer.Region, i);
        double centerX = i, centerY = j;
        double speedX = random.NextDouble() * 4 - 2, speedY = random.NextDouble() * 4 - 2;
        if (speedX == 0) speedX = 1;
        while (speedX * speedX + speedY * speedY < 16) { speedX *= 1.5; speedY *= 1.5; }
        double num = random.Next(60, 80);
        double num2 = random.Next(30, 40);
        double num3 = (MossPeriod) / 4200.0;
        if (layer._settings.Good)
        {
            num3 *= 1.5;
        }
        num *= num3;
        num2 *= num3;
        while (num2 > 0.0)
        {
            num *= 0.98;
            num2 -= 1.0;
            int num4 = (int)(centerX - num);
            int num5 = (int)(centerX + num);
            int num6 = (int)(centerY - num);
            int num7 = (int)(centerY + num);
            if (num4 < 1)
            {
                num4 = 1;
            }
            if (num5 > layer._settings.Width - 1)
            {
                num5 = layer._settings.Width - 1;
            }
            if (num6 < 1)
            {
                num6 = 1;
            }
            if (num7 > layer._settings.Height - 1)
            {
                num7 = layer._settings.Height - 1;
            }
            if (layer._settings.Remix)
            {
                if ((double)num6 < (surface))
                {
                    num6 = (int)surface;
                    if (speedY < 5.0)
                    {
                        speedY = 5.0;
                    }
                }
            }
            else if ((double)num6 < (rock))
            {
                num6 = (int)rock;
                if (speedY < 5.0)
                {
                    speedY = 5.0;
                }
            }
            if (num7 > maxY)
            {
                num7 = maxY;
                if (speedY > -5.0)
                {
                    speedY = -5.0;
                }
            }
            double num8 = num * (1.0 + random.NextDouble() * 0.4 - 0.2);
            for (int k = num4; k < num5; k++)
            {
                for (int l = num6; l < num7; l++)
                {
                    double dx = k - centerX, dy = l - centerY;
                    if (!(dx * dx + dy * dy < num8 * 0.8 * (num8 * 0.8))) continue;
                    ref TileSnapshot tile = ref layer.Cell(k, l);
                    if (tile.HasTile && tile.TileType == 1 && (!layer.Cell(k - 1, l).HasTile || !layer.Cell(k + 1, l).HasTile || !layer.Cell(k, l - 1).HasTile || !layer.Cell(k, l + 1).HasTile))
                    {
                        layer.SpreadGrass(k - 1, l, 1, layer.Caves._neonMoss);
                    }
                }
            }
            centerX += speedX;
            centerY += speedY;
            speedX += random.NextDouble() * 4.0 - 2.0;
            speedY += random.NextDouble() * 4.0 - 2.0;
            speedY = Math.Clamp(speedY, -10.0, 10.0);
            speedX = Math.Clamp(speedX, -10.0, 10.0);
        }
    }
}
