using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 海底贝壳堆。对应原版 "Shell Piles"（AddGenPasses），
/// 几何在 <c>WorldGen.ShellPile</c>。
///
/// 原版只处理左右两片海洋，各自一半概率整段跳过：
///   1. 起点 = GenVars.shellStartX*（Beaches 记下的海洋水面列），Y 先减 50；
///   2. ShellPile 从起点向下找第一块实心，越过 worldSurface 放弃；必须 type==53 Sand 且无背景墙，
///      否则整堆放弃，然后 Y 上移一格当堆心；
///   3. 堆心按 (rand*0.6-0.3, rand*0.5+0.5) 起步，重复 rand(3,6) 轮：
///      每轮在 [X±num2*4] × [num±num2*4] 里按椭圆阈值 num2*rand(70,91)% 判命中，
///      命中格按 rand(6) 决定放 495 ShellPile 还是铺沙 53，堆顶格下方顺次补
///      495 / 53 / 397（硬化沙）；每轮重心按速度漂移、速度再受 rand ±0.1 扰动并 clamp；
///      num2 = rand(2,4)，其中 1/10 的概率 +1；
///   4. 起点附近按 10..35 / 40..65 / 70..95 / 100..125 的偏移再撒最多 5 个卫星堆，
///      每个以 1/maxValue 的概率出现，maxValue = rand(2,4)。
/// 海盆提供全球岸线；先确定主堆和卫星的距离，再独立寻底，避免一侧失败改变另一侧的抽样。
/// </summary>
public sealed class ShellPilesPass : ChunkGenPass
{
    /// <summary>与 BeachesPass 同源：海洋列的地表被夹在 MaxTilesY 的这个比例以内。</summary>
    private const double SeaShelfFraction = 0.23;

    /// <summary>原版 genRand.Next(1, 5)：水面比岸线地表再低 1..4 格。</summary>
    private const int SeaLevelDropMin = 1;
    private const int SeaLevelDropMax = 5;

    /// <summary>BeachesPass 的海盆最深阈值；搜索越过它就没有海床可言了。</summary>
    private const int MaxOceanDepth = 130;

    /// <summary>原版 ShellPile 的搜索起点在水面之上 50 格（shellStartY -= 50）。</summary>
    private const int SearchStartAboveSeaLevel = 50;

    /// <summary>原版堆心游走的半径基数 num2 = genRand.Next(2, 4)，以及 1/10 概率 +1。</summary>
    private const int RadiusMin = 2;
    private const int RadiusMax = 4;
    private const int RadiusRareBonus = 1;

    /// <summary>原版轮数 num3 = genRand.Next(3, 6)。</summary>
    private const int PassMin = 3;
    private const int PassMax = 6;

    /// <summary>原版椭圆阈值：num2 * genRand.Next(70, 91) * 0.01。</summary>
    private const int ThresholdMin = 70;
    private const int ThresholdMax = 91;

    /// <summary>原版把水平距离乘 0.6，堆因此是横扁的。</summary>
    private const double HorizontalScale = 0.6;

    /// <summary>主堆出现概率 3/4（原版 genRand.Next(4) != 0）。</summary>
    private const int MainPileChanceDenominator = 4;

    /// <summary>卫星堆偏移区间（原版 10..125 格，分五段）。</summary>
    private const int SatelliteNearMin = 10;
    private const int SatelliteNearMax = 35;
    private const int SatelliteMidMin = 40;
    private const int SatelliteMidMax = 65;
    private const int SatelliteFarMin = 70;
    private const int SatelliteFarMax = 95;
    private const int SatelliteFarthestMin = 100;
    private const int SatelliteFarthestMax = 125;

    private const int SaltAnchorJitter = 14401;
    private const int SaltSeaLevelDrop = 14402;
    private const int SaltMainPile = 14403;
    private const int SaltSatellitePresence = 14404;
    private const int SaltSatelliteOffset = 14405;
    private const int SaltSatelliteSide = 14406;
    private const int SaltPileSeed = 14407;

    private readonly int? _regionalVersion;

    public ShellPilesPass() : this(null)
    {
    }

    public ShellPilesPass(int? regionalVersion)
        : base("Shell Piles", 0.5f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: regionalVersion.HasValue ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion.GetValueOrDefault();

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            PassLayer beaches = layer._region.RequireLayer(ChunkGenerator.RegionalBeachesVersion);
            layer.LeftShellStart = beaches.LeftShellStart;
            layer.RightShellStart = beaches.RightShellStart;
            List<PassLayer.Site> sites = new();
            if (layer._settings.DontStarve && layer._settings.Width > 200)
            {
                // 每840列一个稀疏来源，八次选址预算。只在自己的来源区间重试，不用全区成功数补位。
                const int spacing = 840, attempts = 8, reach = 22;
                long first = ChunkGeometry.FloorDiv(layer.RegionOriginX, spacing);
                long last = ChunkGeometry.FloorDiv(checked(layer.RegionOriginX + layer._settings.Width - 1), spacing);
                for (long band = first; band <= last; band++)
                {
                    ChunkRandomState domain = new(layer._settings.Seed, band);
                    int center = checked((int)((Int128)band * spacing + domain.HashRange(layer._version, 0, 0, spacing) - layer.RegionOriginX));
                    if (center < 100 || center >= layer._settings.Width - 100) continue;
                    const int jitter = 60;
                    Rectangle area = new(center - jitter - reach, 0, 2 * (jitter + reach) + 1, layer._settings.Height);
                    sites.Add(new(area, domain.HashRange(layer._version, 1, 0, int.MaxValue), () =>
                    {
                        for (int attempt = 0; attempt < attempts; attempt++)
                        {
                            int x = center + layer._random.Next(-jitter, jitter + 1);
                            if (x < 100 || x >= layer._settings.Width - 100 || Math.Abs(x - layer._settings.Width / 2) <= 100) continue;
                            int y = layer._region._worldSurface / 2;
                            while (y <= layer._region._worldSurface && !layer.SolidCell(x, y)) y++;
                            if (y > layer._region._worldSurface || layer.Cell(x, y).TileType is not (0 or 2) || layer.Cell(x, y).WallType != 0) continue;
                            bool occupied = false;
                            for (int col = Math.Max(x - 130, 30); col <= Math.Min(x + 130, layer._settings.Width - 30) && !occupied; col++)
                            {
                                for (int row = Math.Max(y - 60, 30); row <= Math.Min(y + 60, layer._settings.Height - 30); row++)
                                {
                                    TileSnapshot tile = layer.Cell(col, row);
                                    if (!tile.HasTile || tile.TileType is not (PileMarble or 191)) continue;
                                    occupied = true;
                                    break;
                                }
                            }
                            if (occupied) continue;
                            PlaceMarblePile(layer, x, y - 1);
                            break;
                        }
                    }));
                }
            }
            int shores = layer.Region._ocean.Value.Shores.Count;
            for (int side = 0; side < shores && !layer._settings.NotTheBees; side++)
            {
                (int startX, int startY, int outward) = layer.Region._ocean.Value.Shores[side];
                ChunkRandomState domain = new(layer._settings.Seed, layer.PlantGlobalX(startX));
                int seed = domain.HashRange(startY, layer._version + outward, 0, int.MaxValue);
                foreach ((int offset, int ordinal) in ShorePiles(seed, outward))
                {
                    int center = startX + offset;
                    int reach = ordinal == 0 ? 20 + Math.Abs(offset) + 16 : 16;
                    int top = Math.Max(0, startY - 80);
                    Rectangle area = new(center - reach, top, 2 * reach + 1, Math.Max(1, layer._region._worldSurface + 32 - top));
                    int brushSeed = new ChunkRandomState(seed, ordinal).HashRange(layer._version, 0, 0, int.MaxValue);
                    sites.Add(new(area, brushSeed, () =>
                    {
                        int x = startX, y = startY;
                        if (ordinal == 0)
                        {
                            for (int col = Math.Max(1, startX - 20); col <= Math.Min(layer._settings.Width - 2, startX + 20); col++)
                            {
                                for (int row = Math.Max(1, startY - 10); row <= Math.Min(layer._settings.Height - 1, startY + 10); row++)
                                {
                                    TileSnapshot sand = layer.Cell(col, row), air = layer.Cell(col, row - 1), sea = layer.Cell(col + outward, row);
                                    if (!sand.HasTile || sand.TileType != TileID.Sand || air.HasTile || air.LiquidAmount != 0 || sea.HasTile || sea.LiquidAmount == 0) continue;
                                    x = col;
                                    y = row;
                                }
                            }
                        }
                        PlaceShellPile(layer, x + offset, y - 50);
                    }));
                }
            }
            layer.BindSites(sites);
        });
    }

    /// <summary>
    /// 一段海洋带：取锚点列 → 求海面与海床 → 落主堆与卫星堆。
    /// 锚点列只由本带的 StartX/Length 决定，任何 chunk 上都算得出同一个值。
    /// </summary>
    private static void TryPlaceBandPiles(ChunkGenContext ctx, BiomeSegment ocean)
    {
        int length = Math.Max(1, ocean.Width);
        long centerX = ocean.StartX + length / 2;
        long jitter = ctx.HashRange(ocean.StartX, SaltAnchorJitter, -(length / 8 + 1), length / 8 + 1);
        long anchorX = centerX + jitter;

        // 锚点落在别的 chunk：那一段由那个 chunk 负责，这里不写也不读。
        if (!ctx.IsInChunkX(anchorX))
        {
            return;
        }

        int seaLevel = ResolveSeaLevel(ctx, ocean);
        if (seaLevel <= 0 || seaLevel >= ctx.MaxTilesY)
        {
            return;
        }

        int apexY = FindPileApex(ctx, ctx.LocalX(anchorX), seaLevel);
        if (apexY < 0)
        {
            return;
        }

        // 主堆：3/4 概率。
        if (ctx.Hash(ocean.StartX, SaltMainPile) % MainPileChanceDenominator != 0)
        {
            int seed = ctx.Hash(anchorX, SaltPileSeed);
            ShellPile(ctx, anchorX, apexY, seed);
        }

        // 卫星堆：原版 5 个偏移槽位，每个以 1/maxValue 的概率出现（maxValue = rand(2,4)）。
        int maxValue = ctx.HashRange(ocean.StartX, SaltSatellitePresence, 2, 4);
        PlaceSatellite(ctx, ocean, anchorX, apexY, 0, SatelliteNearMin, SatelliteNearMax, maxValue);
        PlaceSatellite(ctx, ocean, anchorX, apexY, 1, SatelliteMidMin, SatelliteMidMax, maxValue);
        PlaceSatellite(ctx, ocean, anchorX, apexY, 2, SatelliteFarMin, SatelliteFarMax, maxValue);
        PlaceSatellite(ctx, ocean, anchorX, apexY, 3, SatelliteFarthestMin, SatelliteFarthestMax, maxValue);
        // 原版最后一个是 x + rand(10,25)（另一侧，距离更近）。
        PlaceSatellite(ctx, ocean, anchorX, apexY, 4, SatelliteNearMin, 26, maxValue);
    }

    private static void PlaceSatellite(
        ChunkGenContext ctx,
        BiomeSegment ocean,
        long anchorX,
        int apexY,
        int slot,
        int minOffset,
        int maxOffset,
        int maxValue)
    {
        if (maxValue <= 1)
        {
            return;
        }

        int kick = ctx.Hash(ocean.StartX * 31 + slot, SaltSatellitePresence);
        if (kick % maxValue != 0)
        {
            return;
        }

        int offset = ctx.HashRange(ocean.StartX * 31 + slot, SaltSatelliteOffset, minOffset, maxOffset);
        bool toRight = (ctx.Hash(ocean.StartX * 31 + slot, SaltSatelliteSide) & 1) == 0;
        long pileX = toRight ? anchorX + offset : anchorX - offset;

        int seed = ctx.Hash(pileX, SaltPileSeed + slot);
        ShellPile(ctx, pileX, apexY, seed);
    }

    /// <summary>
    /// 海面高度：沿用 BeachesPass 的算法，两处必须一致，否则贝壳堆会贴到一条比实际水面高或低的线上。
    /// WaterLine 是从岩层比例推出来的，在海洋地表之下几百格，不能直接当海面。
    /// </summary>
    private static int ResolveSeaLevel(ChunkGenContext ctx, BiomeSegment ocean)
    {
        int shelfY = (int)(ctx.MaxTilesY * SeaShelfFraction);

        if (ctx.TerrainProfile == null)
        {
            int oceanLevel = (int)((ctx.WorldSurfaceBase + ctx.RockLayerBase) / 2.0 + 40.0);
            return Math.Min(oceanLevel, shelfY);
        }

        long leftShore = ocean.StartX;
        long rightShore = ocean.StartX + Math.Max(1, ocean.Width) - 1;
        int shoreY = Math.Max(ctx.TerrainProfile.GetSurfaceYInt(leftShore), ctx.TerrainProfile.GetSurfaceYInt(rightShore));
        if (shoreY <= 0 || shoreY > shelfY)
        {
            shoreY = shelfY;
        }

        return shoreY + ctx.HashRange(ocean.StartX, SaltSeaLevelDrop, SeaLevelDropMin, SeaLevelDropMax);
    }

    /// <summary>
    /// 原版 ShellPile 的入口判定：从水面之上 50 格向下找第一块实心，必须是 Sand 且无背景墙，
    /// 再上移一格作为堆心。越过 worldSurface 或越过 chunk 底端都算这列没有海床。
    /// </summary>
    private static int FindPileApex(ChunkGenContext ctx, int localX, int seaLevel)
    {
        int chunkTopY = ctx.ChunkStartY;
        int chunkBottomY = chunkTopY + ctx.Geometry.Height - 1;

        int fromY = Math.Max(chunkTopY, seaLevel - SearchStartAboveSeaLevel);
        int toY = Math.Min(chunkBottomY, Math.Min(ctx.MaxTilesY - 1, seaLevel + MaxOceanDepth));
        int worldSurface = (int)ctx.WorldSurfaceBase;

        for (int globalY = fromY; globalY <= toY; globalY++)
        {
            if (globalY > worldSurface)
            {
                return -1;
            }

            TileSnapshot tile = ctx.Chunk[localX, globalY - chunkTopY];
            if (!tile.HasTile)
            {
                continue;
            }

            // 原版：第一块实心必须是 Sand 且 wall == 0，否则整堆放弃。
            if (tile.TileType != TileID.Sand || tile.WallType != 0)
            {
                return -1;
            }

            // 堆心在沙床上一格；那一格必须是水下（有液体），否则贝壳会顶出海面。
            int apexY = globalY - 1;
            if (apexY < chunkTopY)
            {
                return -1;
            }

            TileSnapshot aboveWater = ctx.Chunk[localX, apexY - chunkTopY];
            if (aboveWater.HasTile || aboveWater.LiquidAmount == 0)
            {
                return -1;
            }

            return apexY;
        }

        return -1;
    }

    /// <summary>
    /// 原版 WorldGen.ShellPile 的 chunk 版：椭圆阈值 + 重心漂移的堆形。
    /// 随机数在写入判定之前按固定遍历顺序消耗（X 递增、Y 递减），与 chunk 裁剪无关，
    /// 所以同一堆在任何 chunk 上重放都得到同一形状。
    /// </summary>
    private static void ShellPile(ChunkGenContext ctx, long centerX, int apexY, int seed)
    {
        uint state = unchecked((uint)seed * 2654435761u + 0x9E3779B9u);
        if (state == 0u)
        {
            state = 0xA341316Cu;
        }

        double posX = centerX;
        double posY = apexY;
        double velocityX = NextUnit(ref state) * 0.6 - 0.3;
        double velocityY = NextUnit(ref state) * 0.5 + 0.5;

        double radius = NextRange(ref state, RadiusMin, RadiusMax);
        if (NextRange(ref state, 0, 10) == 0)
        {
            radius += RadiusRareBonus;
        }

        int passes = NextRange(ref state, PassMin, PassMax);
        double reach = radius * 4.0;

        for (int pass = 0; pass < passes; pass++)
        {
            long leftX = (long)Math.Floor(centerX - reach);
            long rightX = (long)Math.Ceiling(centerX + reach);
            int topY = (int)Math.Floor(apexY + reach);
            int bottomY = (int)Math.Ceiling(apexY - reach);

            for (long x = leftX; x <= rightX; x++)
            {
                for (int y = topY; y > bottomY; y--)
                {
                    double threshold = radius * NextRange(ref state, ThresholdMin, ThresholdMax) * 0.01;
                    double dx = (x - posX) * HorizontalScale;
                    double dy = y - posY;
                    if (Math.Sqrt(dx * dx + dy * dy) >= threshold)
                    {
                        continue;
                    }

                    // 原版：堆心（num，不是漂移后的重心）下方两行一律落贝壳，其余格 1/6 概率落贝壳，
                    // 落空的铺沙。短路顺序与原版一致，所以随机数消耗次数也一样。
                    bool shell = y <= apexY + 1 || NextRange(ref state, 0, 6) == 0;
                    if (shell)
                    {
                        PlaceShellStack(ctx, x, y);
                    }
                    else if (!TryGetTile(ctx, x, y, out TileSnapshot existing) || existing.TileType != TileID.ShellPile)
                    {
                        SetTile(ctx, x, y, TileID.Sand);
                    }
                }
            }

            posX += velocityX;
            posY += velocityY;

            velocityX += NextUnit(ref state) * 0.2 - 0.1;
            if (velocityX > 0.3)
            {
                velocityX = 0.3;
            }
            else if (velocityX < -0.3)
            {
                velocityX = -0.3;
            }

            velocityY += NextUnit(ref state) * 0.2 - 0.1;
            if (velocityY > 1.0)
            {
                velocityY = 1.0;
            }
            else if (velocityY < 0.5)
            {
                velocityY = 0.5;
            }
        }
    }

    /// <summary>
    /// 原版命中格的三层结构：贝壳 → 贝壳 → 沙 → 硬化沙，逐层只在下方为空时补。
    /// 越出 chunk 的层读不到，按"非空"处理：不盲写，也不在 chunk 边界外凭空加壳。
    /// </summary>
    private static void PlaceShellStack(ChunkGenContext ctx, long x, int y)
    {
        SetTile(ctx, x, y, TileID.ShellPile);

        if (!TryGetTile(ctx, x, y + 1, out TileSnapshot below) || below.HasTile)
        {
            return;
        }

        SetTile(ctx, x, y + 1, TileID.ShellPile);

        if (!TryGetTile(ctx, x, y + 2, out TileSnapshot below2) || below2.HasTile)
        {
            return;
        }

        SetTile(ctx, x, y + 2, TileID.Sand);

        if (!TryGetTile(ctx, x, y + 3, out TileSnapshot below3) || below3.HasTile)
        {
            return;
        }

        SetTile(ctx, x, y + 3, TileID.HardenedSand);
    }

    /// <summary>写入单格图格（堆内不保留液体：贝壳把水挤出这一格，交后续液体结算摊平）。</summary>
    private static void SetTile(ChunkGenContext ctx, long globalX, int globalY, ushort tileType)
    {
        if (!ctx.IsInChunk(globalX, globalY))
        {
            return;
        }

        int localX = ctx.LocalX(globalX);
        int localY = ctx.LocalY(globalY);
        TileSnapshot tile = ctx.Chunk[localX, localY];
        tile.HasTile = true;
        tile.TileType = tileType;
        tile.FrameX = 0;
        tile.FrameY = 0;
        tile.Slope = 0;
        tile.HalfBlock = false;
        tile.LiquidAmount = 0;
        tile.LiquidType = (ushort)LiquidID.Water;
        ctx.Chunk.SetTileWithoutDirty(localX, localY, tile);
    }

    private static bool TryGetTile(ChunkGenContext ctx, long globalX, int globalY, out TileSnapshot tile)
    {
        if (!ctx.IsInChunk(globalX, globalY))
        {
            tile = default;
            return false;
        }

        tile = ctx.Chunk[ctx.LocalX(globalX), ctx.LocalY(globalY)];
        return true;
    }

    /// <summary>LCG 推进并返回 [0,1)，对应原版 genRand.NextDouble()。</summary>
    private static double NextUnit(ref uint state)
    {
        state = unchecked(state * 1664525u + 1013904223u);
        return (state >> 8) / 16777216.0;
    }

    /// <summary>返回 [min, max)，对应原版 genRand.Next(min, max)。</summary>
    private static int NextRange(ref uint state, int min, int max)
    {
        if (max <= min)
        {
            return min;
        }

        state = unchecked(state * 1664525u + 1013904223u);
        return min + (int)((state >> 8) % (uint)(max - min));
    }

    private const ushort ShellBlock = 495;

    private const ushort HardenedSand = 397;

    internal const int ShoreReach = 20 + 27 + 124 + 16;

    // 主堆在岸边校正位置；卫星以连续海盆的同一岸线为基准，不依赖另一侧的试画结果。
    internal static IEnumerable<(int Offset, int Ordinal)> ShorePiles(int seed, int outward)
    {
        Random random = new(seed);
        if (random.Next(2) == 0)
        {
            int shift = random.Next(5);
            if (random.Next(2) == 0) shift += random.Next(10);
            if (random.Next(3) == 0) shift += random.Next(15);
            if (random.Next(4) != 0) yield return (outward * shift, 0);
            int chance = random.Next(2, 4);
            for (int i = 0; i < ShellOffsets.Length; i++)
            {
                if (random.Next(chance) != 0) continue;
                int distance = random.Next(ShellOffsets[i].Min, ShellOffsets[i].Max);
                yield return (outward * (shift + (i == ShellOffsets.Length - 1 ? -distance : distance)), i + 1);
            }
        }
    }

    private static readonly (int Min, int Max)[] ShellOffsets = { (10, 35), (40, 65), (70, 95), (100, 125), (10, 25) };

    private static void PlaceShellPile(PassLayer layer, int x, int y)
    {
        bool valid = x >= 0 && x < layer._settings.Width && y >= 0;
        while (valid && y <= layer._region._worldSurface && !layer.SolidCell(x, y)) y++;
        if (valid && y <= layer._region._worldSurface && layer.Cell(x, y).TileType == TileID.Sand && layer.Cell(x, y).WallType == 0)
        {
            y--;
            double cx = x, cy = y;
            double vx = layer._random.NextDouble() * 0.6 - 0.3, vy = layer._random.NextDouble() * 0.5 + 0.5;
            int radius = layer._random.Next(2, 4);
            if (layer._random.Next(10) == 0) radius++;
            int steps = layer._random.Next(3, 6);
            for (int step = 0; step < steps; step++)
            {
                for (int col = x - radius * 4; col <= x + radius * 4; col++)
                {
                    double dx = (cx - col) * 0.6;
                    for (int row = y + radius * 4; row > y - radius * 4; row--)
                    {
                        double limit = radius * layer._random.Next(70, 91) * 0.01;
                        double dy = cy - row;
                        if (dx * dx + dy * dy >= limit * limit) continue;
                        bool shell = row <= y + 1 || layer._random.Next(6) == 0;
                        if (col < 0 || col >= layer._settings.Width || row < 0 || row + 3 >= layer._settings.Height) continue;
                        if (!shell && layer.Cell(col, row).TileType == ShellBlock) continue;
                        for (int depth = 0; depth <= (shell ? 3 : 0); depth++)
                        {
                            if (depth > 0 && layer.Cell(col, row + depth).HasTile) break;
                            ref TileSnapshot tile = ref layer.Cell(col, row + depth, true);
                            tile.HasTile = true;
                            tile.TileType = !shell || depth == 2 ? TileID.Sand : depth == 3 ? HardenedSand : ShellBlock;
                            tile.HalfBlock = false;
                            tile.Slope = 0;
                        }
                    }
                }
                cx += vx;
                cy += vy;
                // 母本未保存 Clamp 返回值。
                vx += layer._random.NextDouble() * 0.2 - 0.1;
                vy += layer._random.NextDouble() * 0.2 - 0.1;
            }
        }
    }

    private const ushort PileMarble = 367;

    private static readonly byte[] MarbleStatueStyles = { 63, 64, 65, 66, 68, 69, 70, 71, 72, 73, 75, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 77, 78, 67, 74, 37, 2 };


    private static void PlaceMarblePile(PassLayer layer, int x, int y)
    {
        double cx = x, cy = y;
        double vx = layer._random.NextDouble() * 0.6 - 0.3, vy = layer._random.NextDouble() * 0.5 + 0.5;
        int radius = layer._random.Next(2, 4);
        if (layer._random.Next(10) == 0) radius++;
        int steps = layer._random.Next(3, 6);
        for (int step = 0; step < steps; step++)
        {
            for (int col = x - radius * 5; col <= x + radius * 5; col++)
            {
                for (int row = y + radius * 3; row > y - radius * 3; row--)
                {
                    double limit = radius * layer._random.Next(70, 91) * 0.01 * 1.2;
                    double dx = cx - col, dy = cy - row;
                    if (dx * dx + dy * dy > 900.0)
                    {
                        cx = x;
                        cy = y;
                        vx = layer._random.NextDouble() * 0.6 - 0.3;
                        vy = layer._random.NextDouble() * 0.5 + 0.5;
                        continue;
                    }
                    dx *= 0.25;
                    dy *= 0.8;
                    if (dx * dx + dy * dy >= limit * limit || !layer.Cell(col, row).HasTile) continue;
                    ref TileSnapshot marble = ref layer.Cell(col, row, true);
                    marble.TileType = PileMarble;
                    marble.Slope = 0;
                    marble.HalfBlock = false;
                }
            }
            cx += vx;
            cy += vy;
            vx += layer._random.NextDouble() * 0.2 - 0.1;
            vy += (0.1 + layer._random.NextDouble() * 0.1) * 0.8;
        }
        int statues = 0;
        for (int col = x - radius * 5; col <= x + radius * 5 && statues < 3; col++)
        {
            if (col % 2 == 1 || (statues > 0 && layer._random.Next(5) != 0)) continue;
            int floor = (int)cy - 20;
            while (floor < layer._settings.Height && !layer.Cell(col, floor).HasTile) floor++;
            if (floor >= layer._settings.Height || layer.Cell(col, floor).TileType != PileMarble || layer.Cell(col, floor - 1).HasTile) continue;
            if (PlaceMarbleStatue(layer, col, floor)) statues++;
        }
    }

    private static bool PlaceMarbleStatue(PassLayer layer, int x, int floor)
    {
        int index = layer._random.Next(2, 44 + MarbleStatueStyles.Length);
        ushort type = index == 34 ? (ushort)349 : (ushort)105;
        int style = index switch { 34 => 0, 43 => 50, >= 44 => MarbleStatueStyles[index - 44], _ => index };
        bool fits = true;
        for (int col = x; col <= x + 1; col++)
        {
            TileSnapshot support = layer.Cell(col, floor);
            bool platform = support.TileType is 19 or 427 or (>= 435 and <= 439);
            fits &= support.HasTile && !support.Inactive && !support.HalfBlock && ((support.TileType != 137 && SolidGenerationMaterial(support.TileType)) || support.TileType is 239 or 380 || platform) &&
                (support.Slope == 0 || (platform && support.Slope is 1 or 2));
            for (int row = floor - 3; row < floor; row++) fits &= !layer.Cell(col, row).HasTile;
        }
        if (fits)
        {
            for (int dx = 0; dx < 2; dx++)
            {
                for (int dy = 0; dy < 3; dy++)
                {
                    ref TileSnapshot tile = ref layer.Cell(x + dx, floor - 3 + dy, true);
                    tile.HasTile = true;
                    tile.TileType = type;
                    tile.FrameX = (short)((style % 55) * 36 + dx * 18);
                    tile.FrameY = (short)((style / 55) * 54 + dy * 18);
                    tile.TileColor = 26;
                }
            }
        }
        return fits;
    }
}
