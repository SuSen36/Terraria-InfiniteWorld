using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;
namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
/// <summary>
/// 地下丛林树。对应原版 "Jungle Trees"（AddGenPasses）
/// 与 <c>WorldGen.GrowUndergroundTree</c>。
///
/// 原版逐列逐格尝试：x ∈ [0, maxTilesX)、j ∈ [worldSurface-1, maxTilesY-350)，
/// 每格 1/10 概率调 GrowUndergroundTree(x, j)。函数内部先卡底座：
///   必须是 60 JungleGrass 且激活、非半砖、无斜坡，且左右邻格至少一格也是 60；
///   树干高 num2 = rand(5,15)，留白高度 num3 = num2+2（丛林草再 +5），
///   整段必须通过 EmptyTileCheck（上方没有阻挡），然后逐格写 5 Trees 并按 0..9 的随机分支选 frame。
///
/// 为什么逐格而不是撒团：原版的"树"是竖直柱体 + 侧枝，密度来自每格 1/10 的独立掷骰，
/// 用团状撒点会长出横向鼓包，所以这里保留逐格判定，只把 genRand 换成按 (全局 X, 全局 Y) 的哈希。
///
/// 无限世界适配：
///   - x 的边界余量（原版 [0, maxTilesX)）与世界宽度无关，去掉；y 上界仍是 maxTilesY-350；
///   - 树干向上长，可能越过 chunk 顶：越界的格不写，由上方 chunk 自行判定它那一格
///     （它同样会命中同一底座、算出同一高度，写自己可见的那段，树干因此能跨 chunk 接上）；
///   - 原版 GrowUndergroundTree 的枝干 frame 表（10 个分支 × 3 个变体）与根系检查只复现到
///     "树干 + 一档侧枝 + 树冠"这一级：本工程没有树物件系统，多格 frame 由运行时重算；
///     未复现的部分在类注释里明示，避免把简化当成原版行为。
/// </summary>
public sealed class JungleTreesPass : ChunkGenPass
{
    /// <summary>原版每格 1/10 概率尝试长树。</summary>
    private const int ChanceDenominator = 10;
    /// <summary>原版树干高 num2 = rand(5, 15)。</summary>
    private const int TrunkMinHeight = 5;
    private const int TrunkMaxHeight = 15;
    /// <summary>原版留白高度 num3 = num2 + 2，且底座是丛林草时再 +5。</summary>
    private const int ClearanceExtra = 2;
    private const int JungleClearanceExtra = 5;
    /// <summary>原版 y 上界 maxTilesY-350。</summary>
    private const int BottomSlack = 350;
    private const ushort JungleGrass = TileID.JungleGrass;
    private const ushort TrunkTile = TileID.Trees;
    private const ushort LeafTile = TileID.LeafBlock;
    private const int SaltAttempt = 15301;
    private const int SaltHeight = 15302;
    private const int SaltVariant = 15303;
    private const int SaltBranch = 15304;
    private const int SaltLeaf = 15305;
    private readonly int _regionalVersion;
    public JungleTreesPass() : this(0)
    {
    }
    internal JungleTreesPass(int regionalVersion) : base("Jungle Trees", 0.6f, category: PassCategory.SurfaceDecoration, readScope: PassReadScope.TargetPlusLocalNeighbor, writeScope: PassWriteScope.TargetChunkOnly, randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }
    internal override int InputVersion => _regionalVersion;
    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            const int frameReach = TrunkMaxHeight + ClearanceExtra;
            const int margin = 3;
            LatePassIndex.GrowthSnapshot index = layer.Region.LateIndex.FreezeGrowth(1 << LatePassIndex.JungleGrassGroup);
            Dictionary<ChunkCoord, List<Point>> candidates = new();
            layer.HasCandidates = owner =>
            {
                if (candidates.ContainsKey(owner)) return candidates[owner].Count != 0;
                int left = checked((int)layer.Geometry.GetChunkStartX(owner));
                int top = layer.Geometry.GetChunkStartY(owner);
                int bottom = Math.Min(layer._settings.Height - BottomSlack, top + layer.Geometry.Height + frameReach);
                List<Point> entries = new();
                if (bottom > top)
                {
                    foreach ((int x, ulong[]?[] groups) in index.GrowthColumns((Math.Max(1, left - margin), Math.Min(layer._settings.Width - 1, left + layer.Geometry.Width + margin)), (Math.Max(0, top - 2), bottom, 1)))
                    {
                        foreach (int y in LatePassIndex.Rows(groups[LatePassIndex.JungleGrassGroup]))
                        {
                            if (y < top - 2 || y >= bottom || y < (int)layer.Region.Surface[x] - 1 || y >= layer._settings.Height - BottomSlack) continue;
                            if (x + margin < left || x - margin >= left + layer.Geometry.Width) continue;
                            entries.Add(new Point(x, y));
                        }
                    }
                }
                candidates.Add(owner, entries);
                return entries.Count != 0;
            };
            layer.BindSource(null, (_, owner) =>
            {
                foreach (Point candidate in candidates[owner])
                {
                    ChunkRandomState key = new(layer._settings.Seed, layer.PlantGlobalX(candidate.X));
                    if (key.HashRange(candidate.Y, SaltAttempt, 0, ChanceDenominator) != 0 && !layer._settings.Drunk) continue;
                    GrowUndergroundTree(layer, (candidate, new Random(key.HashRange(candidate.Y, SaltHeight, 0, int.MaxValue))), owner);
                }
            });
        });
    }
    /// <summary>
    /// 原版底座判定：本格是丛林草且左右有一侧也是丛林草。邻格落在 chunk 外读不到时按"不是"处理，
    /// 只在两侧都读得到且至少一侧是草时才成立——这样同一底座在相邻 chunk 上不会得出不同结论。
    /// </summary>
    private static bool IsJungleGrassBase(ChunkGenContext ctx, int localX, int localY)
    {
        if (localY < 0 || localY >= ctx.Geometry.Height)
        {
            return false;
        }
        TileSnapshot baseTile = ctx.Chunk[localX, localY];
        if (!baseTile.HasTile || baseTile.TileType != JungleGrass || baseTile.HalfBlock || baseTile.Slope != 0)
        {
            return false;
        }
        bool leftGrass = localX - 1 >= 0 && ctx.Chunk[localX - 1, localY].HasTile && ctx.Chunk[localX - 1, localY].TileType == JungleGrass;
        bool rightGrass = localX + 1 < ctx.Geometry.Width && ctx.Chunk[localX + 1, localY].HasTile && ctx.Chunk[localX + 1, localY].TileType == JungleGrass;
        return leftGrass || rightGrass;
    }
    /// <summary>
    /// 原版树干 + 分枝的 chunk 版：向上写树干，留白高度不足就整棵放弃；
    /// 越出 chunk 的格不写（上方 chunk 会用同一 cellKey 算出同一棵树、写它自己那段）。
    /// </summary>
    private static void GrowTree(ChunkGenContext ctx, int localX, int localY, long cellKey)
    {
        int trunkHeight = ctx.HashRange(cellKey, SaltHeight, TrunkMinHeight, TrunkMaxHeight);
        int clearance = trunkHeight + ClearanceExtra + JungleClearanceExtra;
        // 原版 EmptyTileCheck(x-1, x+1, y-num3, y-1, 20)：整段留白里不能有图格。
        // 越界的格读不到，按"看不见就不算阻挡"处理——否则 chunk 顶附近永远长不出树。
        for (int dy = 1; dy <= clearance; dy++)
        {
            int probeY = localY - dy;
            if (probeY < 0)
            {
                break;
            }
            for (int dx = -1; dx <= 1; dx++)
            {
                int probeX = localX + dx;
                if (probeX < 0 || probeX >= ctx.Geometry.Width)
                {
                    continue;
                }
                if (ctx.Chunk[probeX, probeY].HasTile)
                {
                    return;
                }
            }
        }
        int variant = ctx.HashRange(cellKey, SaltVariant, 0, 3);
        for (int dy = 1; dy <= trunkHeight; dy++)
        {
            int trunkY = localY - dy;
            if (trunkY < 0)
            {
                break;
            }
            WriteTrunk(ctx, localX, trunkY, variant);
            // 原版每格都有 1/10 概率长侧枝；这里每棵树最多长两档，避免树干被侧枝占满。
            if (dy >= 2 && dy <= trunkHeight - 2 && ctx.Hash(cellKey + dy, SaltBranch) % 10 == 0)
            {
                int direction = (ctx.Hash(cellKey + dy, SaltBranch + 1) & 1) == 0 ? -1 : 1;
                WriteBranch(ctx, localX + direction, trunkY, variant);
            }
        }
        // 树冠：原版由 GrowUndergroundTree 的分枝 case 写入 5 Trees 的冠部帧；
        // 这里用 192 LeafBlock 在顶部铺 3×2，保证从地表看得到树，多格 frame 交给运行时。
        int crownY = localY - trunkHeight - 1;
        for (int dx = -1; dx <= 1; dx++)
        {
            for (int dy = 0; dy <= 1; dy++)
            {
                int leafX = localX + dx;
                int leafY = crownY - dy;
                if (leafX < 0 || leafX >= ctx.Geometry.Width || leafY < 0)
                {
                    continue;
                }
                if (ctx.Hash((ctx.GlobalX(leafX) << 20) ^ (uint)(ctx.ChunkStartY + leafY), SaltLeaf) % 4 == 0)
                {
                    continue;
                }
                TileSnapshot leaf = ctx.Chunk[leafX, leafY];
                if (leaf.HasTile)
                {
                    continue;
                }
                leaf.HasTile = true;
                leaf.TileType = LeafTile;
                leaf.FrameX = 0;
                leaf.FrameY = 0;
                leaf.Slope = 0;
                leaf.HalfBlock = false;
                leaf.LiquidAmount = 0;
                leaf.LiquidType = (ushort)LiquidID.Water;
                ctx.Chunk.SetTileWithoutDirty(leafX, leafY, leaf);
            }
        }
    }
    private static void WriteTrunk(ChunkGenContext ctx, int localX, int localY, int variant)
    {
        TileSnapshot tile = ctx.Chunk[localX, localY];
        tile.HasTile = true;
        tile.TileType = TrunkTile;
        tile.FrameX = 0;
        tile.FrameY = (short)(variant * 22);
        tile.Slope = 0;
        tile.HalfBlock = false;
        tile.LiquidAmount = 0;
        tile.LiquidType = (ushort)LiquidID.Water;
        ctx.Chunk.SetTileWithoutDirty(localX, localY, tile);
    }
    /// <summary>侧枝：一格横向树干贴图。原版的侧枝是多格带拐角的 frame，这里只保留"有枝"的形态。</summary>
    private static void WriteBranch(ChunkGenContext ctx, int localX, int localY, int variant)
    {
        if (localX < 0 || localX >= ctx.Geometry.Width || localY < 0 || localY >= ctx.Geometry.Height)
        {
            return;
        }
        if (ctx.Chunk[localX, localY].HasTile)
        {
            return;
        }
        WriteTrunk(ctx, localX, localY, variant);
    }
    private static bool UndergroundTreeSpaceIsClear(PassLayer layer, int left, int right, int top, int bottom, int sapling)
    {
        bool clear = left >= 0 && right < layer._settings.Width && top >= 0 && bottom < layer._settings.Height;
        for (int x = left; x <= right && clear; x++) for (int y = top; y <= bottom; y++)
        {
            TileSnapshot tile = layer.Cell(x, y);
            if (!tile.HasTile) continue;
            if (layer._settings.StructureRules.IsSapling(tile.TileType)) break;
            if (!layer._settings.StructureRules.IgnoresSapling(tile.TileType))
            {
                clear = false;
                break;
            }
        }
        return clear;
    }
    private static void GrowUndergroundTree(PassLayer layer, (Point Base, System.Random Random) tree, ChunkCoord owner)
    {
        int i = tree.Base.X, y = tree.Base.Y;
        Random random = tree.Random;
        ref TileSnapshot soil = ref layer.Cell(i, y);
        if (soil.TileType != 60 || !soil.HasTile || soil.Inactive || soil.HalfBlock || soil.Slope != 0 || (layer.Cell(i - 1, y) is not
        {
            HasTile: true, TileType: 60
        }
        && layer.Cell(i + 1, y) is not
        {
            HasTile: true, TileType: 60
        }
        ))
        {
            return;
        }
        int num = 1;
        int num2 = random.Next(5, 15);
        int num3 = num2 + 2 + 5;
        if (!UndergroundTreeSpaceIsClear(layer, i - num, i + num, y - num3, y - 1, 20))
        {
            return;
        }
        bool flag = false;
        bool flag2 = false;
        int num4;
        for (int j = y - num2; j < y; j++)
        {
            if (layer.Geometry.GetChunkCoord(i, j) != owner) continue;
            ref TileSnapshot stem = ref layer.Cell(i, j, true);
            stem.TileFrameNumber = (byte)random.Next(3);
            stem.HasTile = true;
            stem.TileType = 5;
            num4 = random.Next(3);
            int num5 = random.Next(10);
            if (j == y - 1 || j == y - num2)
            {
                num5 = 0;
            }
            while (((num5 == 5 || num5 == 7) && flag) || ((num5 == 6 || num5 == 7) && flag2))
            {
                num5 = random.Next(10);
            }
            flag = false;
            flag2 = false;
            if (num5 == 5 || num5 == 7)
            {
                flag = true;
            }
            if (num5 == 6 || num5 == 7)
            {
                flag2 = true;
            }
            switch (num5)
            {
                case 1:
                if (num4 == 0)
                {
                    stem.FrameX = 0;
                    stem.FrameY = 66;
                }
                if (num4 == 1)
                {
                    stem.FrameX = 0;
                    stem.FrameY = 88;
                }
                if (num4 == 2)
                {
                    stem.FrameX = 0;
                    stem.FrameY = 110;
                }
                break;
                case 2:
                if (num4 == 0)
                {
                    stem.FrameX = 22;
                    stem.FrameY = 0;
                }
                if (num4 == 1)
                {
                    stem.FrameX = 22;
                    stem.FrameY = 22;
                }
                if (num4 == 2)
                {
                    stem.FrameX = 22;
                    stem.FrameY = 44;
                }
                break;
                case 3:
                if (num4 == 0)
                {
                    stem.FrameX = 44;
                    stem.FrameY = 66;
                }
                if (num4 == 1)
                {
                    stem.FrameX = 44;
                    stem.FrameY = 88;
                }
                if (num4 == 2)
                {
                    stem.FrameX = 44;
                    stem.FrameY = 110;
                }
                break;
                case 4:
                if (num4 == 0)
                {
                    stem.FrameX = 22;
                    stem.FrameY = 66;
                }
                if (num4 == 1)
                {
                    stem.FrameX = 22;
                    stem.FrameY = 88;
                }
                if (num4 == 2)
                {
                    stem.FrameX = 22;
                    stem.FrameY = 110;
                }
                break;
                case 5:
                if (num4 == 0)
                {
                    stem.FrameX = 88;
                    stem.FrameY = 0;
                }
                if (num4 == 1)
                {
                    stem.FrameX = 88;
                    stem.FrameY = 22;
                }
                if (num4 == 2)
                {
                    stem.FrameX = 88;
                    stem.FrameY = 44;
                }
                break;
                case 6:
                if (num4 == 0)
                {
                    stem.FrameX = 66;
                    stem.FrameY = 66;
                }
                if (num4 == 1)
                {
                    stem.FrameX = 66;
                    stem.FrameY = 88;
                }
                if (num4 == 2)
                {
                    stem.FrameX = 66;
                    stem.FrameY = 110;
                }
                break;
                case 7:
                if (num4 == 0)
                {
                    stem.FrameX = 110;
                    stem.FrameY = 66;
                }
                if (num4 == 1)
                {
                    stem.FrameX = 110;
                    stem.FrameY = 88;
                }
                if (num4 == 2)
                {
                    stem.FrameX = 110;
                    stem.FrameY = 110;
                }
                break;
                default:
                if (num4 == 0)
                {
                    stem.FrameX = 0;
                    stem.FrameY = 0;
                }
                if (num4 == 1)
                {
                    stem.FrameX = 0;
                    stem.FrameY = 22;
                }
                if (num4 == 2)
                {
                    stem.FrameX = 0;
                    stem.FrameY = 44;
                }
                break;
            }
            if (num5 == 5 || num5 == 7)
            {
                ref TileSnapshot leftBranch = ref layer.Cell(i - 1, j, true);
                leftBranch.HasTile = true;
                leftBranch.TileType = 5;
                num4 = random.Next(3);
                if (random.Next(3) < 2)
                {
                    if (num4 == 0)
                    {
                        leftBranch.FrameX = 44;
                        leftBranch.FrameY = 198;
                    }
                    if (num4 == 1)
                    {
                        leftBranch.FrameX = 44;
                        leftBranch.FrameY = 220;
                    }
                    if (num4 == 2)
                    {
                        leftBranch.FrameX = 44;
                        leftBranch.FrameY = 242;
                    }
                }
                else
                {
                    if (num4 == 0)
                    {
                        leftBranch.FrameX = 66;
                        leftBranch.FrameY = 0;
                    }
                    if (num4 == 1)
                    {
                        leftBranch.FrameX = 66;
                        leftBranch.FrameY = 22;
                    }
                    if (num4 == 2)
                    {
                        leftBranch.FrameX = 66;
                        leftBranch.FrameY = 44;
                    }
                }
            }
            if (num5 != 6 && num5 != 7)
            {
                continue;
            }
            ref TileSnapshot rightBranch = ref layer.Cell(i + 1, j, true);
            rightBranch.HasTile = true;
            rightBranch.TileType = 5;
            num4 = random.Next(3);
            if (random.Next(3) < 2)
            {
                if (num4 == 0)
                {
                    rightBranch.FrameX = 66;
                    rightBranch.FrameY = 198;
                }
                if (num4 == 1)
                {
                    rightBranch.FrameX = 66;
                    rightBranch.FrameY = 220;
                }
                if (num4 == 2)
                {
                    rightBranch.FrameX = 66;
                    rightBranch.FrameY = 242;
                }
            }
            else
            {
                if (num4 == 0)
                {
                    rightBranch.FrameX = 88;
                    rightBranch.FrameY = 66;
                }
                if (num4 == 1)
                {
                    rightBranch.FrameX = 88;
                    rightBranch.FrameY = 88;
                }
                if (num4 == 2)
                {
                    rightBranch.FrameX = 88;
                    rightBranch.FrameY = 110;
                }
            }
        }
        int num6 = random.Next(3);
        ref TileSnapshot leftSoil = ref layer.Cell(i - 1, y);
        bool flag3 = leftSoil.HasTile && !leftSoil.Inactive && !leftSoil.HalfBlock && leftSoil.Slope == 0 && (leftSoil.TileType is 2 or 23 or 60 or 109 or 147 || layer._settings.StructureRules.SupportsTree(leftSoil.TileType));
        ref TileSnapshot rightSoil = ref layer.Cell(i + 1, y);
        bool flag4 = rightSoil.HasTile && !rightSoil.Inactive && !rightSoil.HalfBlock && rightSoil.Slope == 0 && (rightSoil.TileType is 2 or 23 or 60 or 109 or 147 || layer._settings.StructureRules.SupportsTree(rightSoil.TileType));
        if (!flag3)
        {
            if (num6 == 0)
            {
                num6 = 2;
            }
            if (num6 == 1)
            {
                num6 = 3;
            }
        }
        if (!flag4)
        {
            if (num6 == 0)
            {
                num6 = 1;
            }
            if (num6 == 2)
            {
                num6 = 3;
            }
        }
        if (flag3 && !flag4)
        {
            num6 = 2;
        }
        if (flag4 && !flag3)
        {
            num6 = 1;
        }
        if (num6 == 0 || num6 == 1)
        {
            ref TileSnapshot rightRoot = ref layer.Cell(i + 1, y - 1, true);
            rightRoot.HasTile = true;
            rightRoot.TileType = 5;
            num4 = random.Next(3);
            if (num4 == 0)
            {
                rightRoot.FrameX = 22;
                rightRoot.FrameY = 132;
            }
            if (num4 == 1)
            {
                rightRoot.FrameX = 22;
                rightRoot.FrameY = 154;
            }
            if (num4 == 2)
            {
                rightRoot.FrameX = 22;
                rightRoot.FrameY = 176;
            }
        }
        if (num6 == 0 || num6 == 2)
        {
            ref TileSnapshot leftRoot = ref layer.Cell(i - 1, y - 1, true);
            leftRoot.HasTile = true;
            leftRoot.TileType = 5;
            num4 = random.Next(3);
            if (num4 == 0)
            {
                leftRoot.FrameX = 44;
                leftRoot.FrameY = 132;
            }
            if (num4 == 1)
            {
                leftRoot.FrameX = 44;
                leftRoot.FrameY = 154;
            }
            if (num4 == 2)
            {
                leftRoot.FrameX = 44;
                leftRoot.FrameY = 176;
            }
        }
        num4 = random.Next(3);
        if (num6 is 0 or 1 or 2)
        {
            ref TileSnapshot rootBase = ref layer.Cell(i, y - 1, true);
            rootBase.FrameX = num6 switch
            {
                0 => (short)88,
                1 => (short)0,
                _ => (short)66
            };
            if (num4 == 0)
            {
                rootBase.FrameY = 132;
            }
            if (num4 == 1)
            {
                rootBase.FrameY = 154;
            }
            if (num4 == 2)
            {
                rootBase.FrameY = 176;
            }
        }
        if (random.Next(8) != 0)
        {
            num4 = random.Next(3);
            ref TileSnapshot crown = ref layer.Cell(i, y - num2, true);
            if (num4 == 0)
            {
                crown.FrameX = 22;
                crown.FrameY = 198;
            }
            if (num4 == 1)
            {
                crown.FrameX = 22;
                crown.FrameY = 220;
            }
            if (num4 == 2)
            {
                crown.FrameX = 22;
                crown.FrameY = 242;
            }
        }
        else
        {
            num4 = random.Next(3);
            ref TileSnapshot crown = ref layer.Cell(i, y - num2, true);
            if (num4 == 0)
            {
                crown.FrameX = 0;
                crown.FrameY = 198;
            }
            if (num4 == 1)
            {
                crown.FrameX = 0;
                crown.FrameY = 220;
            }
            if (num4 == 2)
            {
                crown.FrameX = 0;
                crown.FrameY = 242;
            }
        }
        int frameLeft = Math.Max(1, i - 3);
        int frameRight = Math.Min(layer._settings.Width - 2, i + 3);
        for (int col = frameLeft; col <= frameRight; col++) for (int row = y - num2 - 2; row <= y + 2; row++)
        {
            if (layer.Geometry.GetChunkCoord(col, row) != owner) continue;
            ref TileSnapshot segment = ref layer.Cell(col, row);
            if (segment.HasTile && layer._settings.StructureRules.IsFrameImportant(segment.TileType) && segment.LiquidAmount > 0 && !segment.CheckingLiquid && !UnderworldTerrain.BlocksQuickWater(segment) && layer.LiquidCount < ActiveLiquidLimit + BufferedLiquidLimit) layer.QueueFrameLiquid(col, row);
            if (!segment.HasTile || !layer._settings.StructureRules.IsFrameImportant(segment.TileType)) layer.Frame(col, row, frameLiquidReaction: true);
            else if (segment.TileType == 5 && segment.TileFrameNumber < 3)
            {
                if (segment.LiquidAmount > 0 && !segment.CheckingLiquid && layer.LiquidCount < ActiveLiquidLimit + BufferedLiquidLimit)
                {
                    layer.Cell(col, row, true).CheckingLiquid = true;
                    ChunkCoord waterOwner = layer._geometry.GetChunkCoord(col, row);
                    if (!layer.Water.TryGetValue(waterOwner, out List<(int, int, int)>? queue)) layer.Water.Add(waterOwner, queue = new());
                    queue.Add((col, row, layer.LiquidCount++));
                }
                // RangeFrame 的 CheckTreeWithSettings 以已保存的 frameNumber 重选连枝和根部的帧。
                int fx = segment.FrameX, fy = segment.FrameY;
                bool fork = fx == 88 && fy is >= 0 and <= 44 || fx == 66 && fy is >= 66 and <= 130 || fx == 110 && fy is >= 66 and <= 110 || fx == 132 && fy is >= 0 and <= 176;
                bool root = fx is (0 or 66 or 88) && fy is >= 132 and <= 176;
                if (fx is 22 or 44 && fy is >= 132 and <= 176)
                {
                    TileSnapshot ground = layer.Cell(col, row + 1);
                    TileSnapshot trunk = layer.Cell(col + (fx == 22 ? -1 : 1), row);
                    if (!ground.HasTile || !layer._settings.StructureRules.SupportsTree(ground.TileType) || !trunk.HasTile || trunk.TileType != 5)
                    {
                        // KillTile 对灰烬树的十个碎屑分别抽取两次生成随机数。
                        for (int dust = 0; dust < 10; dust++)
                        {
                            random.Next(10);
                            random.Next(12);
                        }
                        layer.Cell(col, row, true);
                        segment.HasTile = segment.HalfBlock = segment.Inactive = segment.InvisibleBlock = segment.FullbrightBlock = false;
                        segment.TileType = segment.TileColor = segment.TileFrameNumber = 0;
                        segment.FrameX = segment.FrameY = -1;
                        UnderworldPass.FrameHellSquare(layer, col, row);
                    }
                }
                else if (fork || root)
                {
                    ref TileSnapshot left = ref layer.Cell(col - 1, row);
                    ref TileSnapshot right = ref layer.Cell(col + 1, row);
                    bool hasLeft = left.HasTile && left.TileType == segment.TileType;
                    bool hasRight = right.HasTile && right.TileType == segment.TileType;
                    (int frameX, int baseY) = (root, hasLeft, hasRight) switch
                    {
                        (false, true, true) => (110, 66),
                        (false, true, false) => (88, 0),
                        (false, false, true) => (66, 66),
                        (true, true, true) => (88, 132),
                        (true, true, false) => (66, 132),
                        (true, false, true) => (0, 132),
                        _ => (0, 0)
                    };
                    int frameY = baseY + 22 * segment.TileFrameNumber;
                    if (fx != frameX || fy != frameY)
                    {
                        ref TileSnapshot framed = ref layer.Cell(col, row, true);
                        framed.FrameX = (short)frameX;
                        framed.FrameY = (short)frameY;
                    }
                }
            }
            layer.FrameLateWall(col, row);
        }
    }
}
