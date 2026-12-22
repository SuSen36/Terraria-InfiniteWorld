using System.Runtime.CompilerServices;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;

internal sealed class SmoothFrameMaterials(int count)
{
    internal readonly bool[] Brick = new bool[count], Moss = new bool[count], Pile = new bool[count], Rope = new bool[count];
    internal readonly bool[] Blend = new bool[count], Solid = new bool[count], Stone = new bool[count], DirtMerge = new bool[count];
}

internal static class SmoothFraming
{
    private const int NeighborCount = 8;
    private const int PlantFrameSalt = 0x46524D50;

    // 合并查询也会递归，不能按四邻重帧的深度上限复用同一组邻格。
    [InlineArray(NeighborCount)]
    private struct FrameNeighbors
    {
        private int _first;
    }

    internal static bool SmoothCanKill(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot tile = inputLayer.Cell(x, y), above = inputLayer.Cell(x, y - 1);
        bool allowed = tile.HasTile;
        if (above.HasTile)
        {
            ushort type = above.TileType;
            if (type is 21 or 26 or 72 or 77 or 88 or 467 or 488) allowed = false;
            else if (tile.TileType != type && TileID.Sets.IsATreeTrunk[type])
                allowed &= above.FrameY >= 198 || above.FrameX == 66 && above.FrameY is >= 0 and <= 44 || above.FrameX == 88 && above.FrameY is >= 66 and <= 110;
            else if (type == 323 && tile.TileType != type && above.FrameX is 66 or 220) allowed = false;
            else if (type == 80 && tile.TileType != type && above.FrameX / 18 is 0 or 1 or 4 or 5) allowed = false;
        }
        return allowed;
    }

    internal static SmoothFrameMaterials CreateSmoothFrameMaterials(TerrainRegionSettings settings)
    {
        // 邻格也可能来自模组结构。使用当前引擎的注册范围，离线回放的存档表可能比引擎长。
        bool[] platforms = TileID.Sets.Platforms;
        SmoothFrameMaterials tables = new(platforms.Length);
        for (int index = 0; index < platforms.Length; index++)
        {
            ushort type = checked((ushort)index);
            tables.Brick[type] = settings.StructureRules.IsBrick(type);
            tables.Moss[type] = type is >= 179 and <= 183 or 381 or 534 or 536 or 539 or 625 or 627;
            tables.Pile[type] = type is >= 330 and <= 333;
            tables.Rope[type] = type is 213 or 214 or 353 or 365 or 366 or 449 or 450 or 451 or 504;
            tables.Blend[type] = type == 357;
            bool solid = type < TileID.Count ? SolidGenerationMaterial(type)
                : type < settings.ResetSolidity.Length && settings.ResetSolidity[type] && !settings.StructureRules.IsSolidTop(type);
            tables.Solid[type] = type != 137 && (solid || platforms[type]);
            tables.Stone[type] = type is >= 63 and <= 68 or 130 or 131 or 566;
            tables.DirtMerge[type] = settings.StructureRules.MergesWithDirt(type);
        }
        return tables;
    }

    private const int SmoothLanternHeight = 2, SmoothLanternFrameStep = 18, SmoothLanternDustSamples = 10;

    private static void FrameSmoothLantern(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        TileSnapshot part = layer.Cell(x, y);
        int top = y - part.FrameY / SmoothLanternFrameStep % SmoothLanternHeight;
        int frameY = part.FrameY / (SmoothLanternFrameStep * SmoothLanternHeight) * SmoothLanternFrameStep * SmoothLanternHeight;
        TileSnapshot upper = layer.Cell(x, top), lower = layer.Cell(x, top + 1), ceiling = layer.Cell(x, top - 1);
        bool intact = upper.TileType == TileID.HangingLanterns && lower.TileType == TileID.HangingLanterns &&
            upper.FrameY == frameY && lower.FrameY == frameY + SmoothLanternFrameStep;
        bool supported = ceiling.HasTile && (TileID.Sets.Platforms[ceiling.TileType] || ceiling.TileType == TileID.PlanterBox ||
            !ceiling.Inactive && layer._smoothFrameTables!.Solid[ceiling.TileType] && !layer._settings.StructureRules.IsSolidTop(ceiling.TileType));
        if (!layer._destroyObject && (!intact || !supported))
        {
            layer._destroyObject = true;
            for (int row = top; row < top + SmoothLanternHeight; row++)
            {
                ref TileSnapshot tile = ref layer.Cell(x, row);
                if (!tile.HasTile || tile.TileType != TileID.HangingLanterns) continue;
                // Check1x2Top按上、下部件拆除；专服每格仍消耗十次碎屑材质随机数。
                for (int dust = 0; dust < SmoothLanternDustSamples; dust++) layer._random.Next(2);
                tile = ref layer.Cell(x, row, true);
                tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
                tile.TileType = tile.TileColor = tile.TileFrameNumber = 0;
                tile.FrameX = tile.FrameY = -1;
                for (int col = x - 1; col <= x + 1; col++)
                    for (int neighborY = row - 1; neighborY <= row + 1; neighborY++)
                        layer.SmoothFrame(col, neighborY, col == x && neighborY == row);
            }
            layer._destroyObject = false;
        }
    }

    internal static void SmoothFrame(this PassLayer layer, int i, int j, bool reset = false)
    {
        if (i <= 5 || j <= 5 || i >= layer._settings.Width - 5 || j >= layer._settings.Height - 5) return;
        ref TileSnapshot tile = ref layer.Cell(i, j);
        int material = tile.TileType;
        SmoothFrameMaterials tables = layer._smoothFrameTables ??= CreateSmoothFrameMaterials(layer._settings);
        bool[] solid = tables.Solid;
        if (tile.LiquidAmount > 0 && !tile.CheckingLiquid && (!tile.HasTile || tile.Inactive || material == 546 || !solid[material] || TileID.Sets.Platforms[material]) && layer.LiquidCount < ActiveLiquidLimit + BufferedLiquidLimit)
        {
            if (layer.UsesSettleQueue) layer.EnqueueSettleCell(i, j);
            else
            {
                if (layer.LiquidCount < ActiveLiquidLimit) layer.Cell(i, j, true).SkipLiquid = false;
                layer.QueueFrameLiquid(i, j);
            }
        }
        if (tile.HasTile && layer.FrameMicroDecoration(i, j, material)) return;
        if (tile.HasTile && layer._latePassSolid != null && material is 165 or 178 or 184 or 185 or 186 or 187)
        {
            layer.FrameLateDecoration(i, j, material);
            return;
        }
        if (tile.HasTile && layer.IsSecondLiquidSettlement)
        {
            if (material is 3 or 24 or 61 or 71 or 73 or 74 or 110 or 113 or 201 or 233 or 637)
            {
                layer.FrameSettlePlant(i, j, tile);
                return;
            }
            if (material is 12 or 16 or 34)
            {
                layer.FrameSettleFurniture(i, j);
                return;
            }
            if (material is 82 or 83 or 84 && layer.UsesSettleQueue)
            {
                layer.FrameMicroHerb(i, j);
                return;
            }
            if (material == 10 && layer.UsesSettleQueue)
            {
                layer.FrameSettleDoor(i, j);
                return;
            }
        }
        if (tile.HasTile && material == 28 && layer.FrameSettlePot(i, j)) return;
        if (tile.HasTile && layer.FrameCoastalObject(i, j)) return;
        if (!tile.HasTile || layer._settings.StructureRules.IsFrameImportant((ushort)material))
        {
            if (tile.HasTile && material == TileID.HangingLanterns) FrameSmoothLantern(layer, (i, j));
            else if (tile.HasTile && layer.FramingPiles) layer.FramePileObject(i, j);
            else if (tile.HasTile && material is 484 or 485) layer.CheckUnderworldDesertObject(i, j);
            else layer.FrameJungleTile(i, j, reset);
            return;
        }
        bool[] brick = tables.Brick, moss = tables.Moss, pile = tables.Pile, rope = tables.Rope;
        bool[] blend = tables.Blend, stone = tables.Stone, dirtMerge = tables.DirtMerge;
        if (stone[material]) material = 1;
        int oldX = tile.FrameX, oldY = tile.FrameY;
        FrameNeighbors neighbors = default;
        // 中心已由 layer.Cell 装入。同块只算一次索引，跨块按原顺序触发延迟装入。
        (int colSlot, int colCell) = layer._columnIndex[i];
        (int rowSlot, int rowCell) = layer._rowIndex[j];
        int stride = layer._geometry.Height;
        int center = colCell + rowCell;
        TileSnapshot[]? cells = colCell > 0 && colCell + stride < layer._geometry.Width * stride && rowCell > 0 && rowCell + 1 < stride
            ? layer._blocks[layer.BufferSlot(colSlot + rowSlot)]?.Tiles : null;
        // 上下格的绳索判定在递归合并之后，需保留进入本层时的快照。
        TileSnapshot above = cells != null ? cells[center - 1] : layer.Cell(i, j - 1);
        TileSnapshot below = cells != null ? cells[center + 1] : layer.Cell(i, j + 1);
        ref readonly TileSnapshot leftTile = ref (cells != null ? ref cells[center - stride] : ref layer.Cell(i - 1, j));
        ref readonly TileSnapshot rightTile = ref (cells != null ? ref cells[center + stride] : ref layer.Cell(i + 1, j));
        ref readonly TileSnapshot lowerLeft = ref (cells != null ? ref cells[center - stride + 1] : ref layer.Cell(i - 1, j + 1));
        ref readonly TileSnapshot lowerRight = ref (cells != null ? ref cells[center + stride + 1] : ref layer.Cell(i + 1, j + 1));
        ref readonly TileSnapshot upperLeft = ref (cells != null ? ref cells[center - stride - 1] : ref layer.Cell(i - 1, j - 1));
        ref readonly TileSnapshot upperRight = ref (cells != null ? ref cells[center + stride - 1] : ref layer.Cell(i + 1, j - 1));
        neighbors[2] = leftTile.HasTile ? (stone[leftTile.TileType] ? 1 : leftTile.TileType) : -1;
        if (leftTile.HasTile && leftTile.Slope is 1 or 3) neighbors[2] = -1;
        neighbors[3] = rightTile.HasTile ? (stone[rightTile.TileType] ? 1 : rightTile.TileType) : -1;
        if (rightTile.HasTile && rightTile.Slope is 2 or 4) neighbors[3] = -1;
        neighbors[0] = above.HasTile ? (stone[above.TileType] ? 1 : above.TileType) : -1;
        if (above.HasTile && above.Slope is 3 or 4) neighbors[0] = -1;
        neighbors[1] = below.HasTile ? (stone[below.TileType] ? 1 : below.TileType) : -1;
        if (below.HasTile && below.Slope is 1 or 2) neighbors[1] = -1;
        neighbors[4] = upperLeft.HasTile ? (stone[upperLeft.TileType] ? 1 : upperLeft.TileType) : -1;
        neighbors[5] = upperRight.HasTile ? (stone[upperRight.TileType] ? 1 : upperRight.TileType) : -1;
        neighbors[6] = lowerLeft.HasTile ? (stone[lowerLeft.TileType] ? 1 : lowerLeft.TileType) : -1;
        neighbors[7] = lowerRight.HasTile ? (stone[lowerRight.TileType] ? 1 : lowerRight.TileType) : -1;
        if (tile.Slope == 2)
        {
            neighbors[0] = -1;
            neighbors[2] = -1;
        }
        else if (tile.Slope == 1)
        {
            neighbors[0] = -1;
            neighbors[3] = -1;
        }
        else if (tile.Slope == 4)
        {
            neighbors[1] = -1;
            neighbors[2] = -1;
        }
        else if (tile.Slope == 3)
        {
            neighbors[1] = -1;
            neighbors[3] = -1;
        }
        if (material == 668)
        {
            material = 0;
        }
        // 先归一泥土，再按归一后的类型判断砖块或堆物，二者之间没有递归读回。
        bool[]? group = brick, except = null;
        if (TileID.Sets.Snow[material]) except = TileID.Sets.Ices;
        else if (TileID.Sets.Ices[material]) except = TileID.Sets.Snow;
        else if (material == 162) except = TileID.Sets.IcesSnow;
        else if (brick[material])
        {
            if (TileID.Sets.GrassSpecial[material]) except = TileID.Sets.Mud;
            else if (material == 633) except = TileID.Sets.Ash;
        }
        else group = pile[material] ? pile : null;
        bool[] dirt = TileID.Sets.Dirt;
        for (int k = 0; k < NeighborCount; k++)
        {
            int type = neighbors[k];
            if (type < 0) continue;
            if (dirt[type]) type = 0;
            if (group != null && group[type] && (except == null || !except[type])) type = material;
            neighbors[k] = type;
        }
        if ((TileID.Sets.Stone[material] || moss[material]) && neighbors[1] == 165)
        {
            if (below.FrameY == 72)
            {
                neighbors[1] = material;
            }
            else if (below.FrameY == 0)
            {
                neighbors[1] = material;
            }
        }
        if ((TileID.Sets.Stone[material] || moss[material]) && neighbors[0] == 165)
        {
            if (above.FrameY == 90)
            {
                neighbors[0] = material;
            }
            else if (above.FrameY == 54)
            {
                neighbors[0] = material;
            }
        }
        if (material == 225)
        {
            if (neighbors[1] == 165)
            {
                neighbors[1] = material;
            }
            if (neighbors[0] == 165)
            {
                neighbors[0] = material;
            }
        }
        if ((TileID.Sets.Ices[material] || material == 147) && neighbors[1] == 165)
        {
            neighbors[1] = material;
        }
        if ((tile.Slope == 1 || tile.Slope == 2) && neighbors[1] > -1 && !TileID.Sets.Platforms[neighbors[1]])
        {
            neighbors[1] = material;
        }
        if (neighbors[0] > -1 && (above.Slope == 1 || above.Slope == 2) && !TileID.Sets.Platforms[neighbors[0]])
        {
            neighbors[0] = material;
        }
        if ((tile.Slope == 3 || tile.Slope == 4) && neighbors[0] > -1 && !TileID.Sets.Platforms[neighbors[0]])
        {
            neighbors[0] = material;
        }
        if (neighbors[1] > -1 && (below.Slope == 3 || below.Slope == 4) && !TileID.Sets.Platforms[neighbors[1]])
        {
            neighbors[1] = material;
        }
        if (material == 124)
        {
            if (neighbors[0] > -1 && solid[neighbors[0]] && !TileID.Sets.Platforms[neighbors[0]])
            {
                neighbors[0] = material;
            }
            if (neighbors[1] > -1 && solid[neighbors[1]] && !TileID.Sets.Platforms[neighbors[1]])
            {
                neighbors[1] = material;
            }
        }
        if (neighbors[0] > -1 && above.HalfBlock && !TileID.Sets.Platforms[neighbors[0]])
        {
            neighbors[0] = material;
        }
        if (neighbors[2] > -1 && leftTile.HalfBlock)
        {
            if (tile.HalfBlock)
            {
                neighbors[2] = material;
            }
            else if (leftTile.TileType != material)
            {
                neighbors[2] = -1;
            }
        }
        if (neighbors[3] > -1 && rightTile.HalfBlock)
        {
            if (tile.HalfBlock)
            {
                neighbors[3] = material;
            }
            else if (rightTile.TileType != material)
            {
                neighbors[3] = -1;
            }
        }
        if (tile.HalfBlock)
        {
            if (neighbors[2] != material)
            {
                neighbors[2] = -1;
            }
            if (neighbors[3] != material)
            {
                neighbors[3] = -1;
            }
            neighbors[0] = -1;
        }
        if (below.HalfBlock)
        {
            neighbors[1] = -1;
        }
        int variant = tile.TileFrameNumber;
        if (reset)
        {
            variant = (layer._version == ChunkGenerator.RegionalGlowingMushroomsVersion)
                ? new ChunkRandomState(layer._settings.Seed, layer.PlantGlobalX(i)).HashRange(j, PlantFrameSalt, 0, 3)
                : layer.FrameRandom.Next(3);
            layer.Cell(i, j, true).TileFrameNumber = (byte)variant;
        }
        layer.LastMaterialMerge = layer._smoothFrameMerge = Edge.None;
        if (!rope[material] && TileID.Sets.BlockMergesWithMergeAllBlock[material])
        {
            MergeSet(material, blend);
        }
        if (blend[material])
        {
            MergeSet(material, TileID.Sets.BlockMergesWithMergeAllBlock);
        }
        if (TileID.Sets.ForcedDirtMerging[material])
        {
            MergeSet(material, TileID.Sets.Dirt);
        }

        if (TileID.Sets.Dirt[material])
        {
            // TestMerge 会递归重帧，必须按上、下、左、右依次读回合并结果。
            for (int side = 0; side < 4; side++)
                if (neighbors[side] >= 0 && (dirtMerge[neighbors[side]] || TileID.Sets.Snow[neighbors[side]])) TestNeighbor(side);
            MergeSet(material, TileID.Sets.Conversion.MergesWithDirtInASpecialWay);
            for (int corner = 4; corner < 8; corner++)
                if (neighbors[corner] >= 0 && dirtMerge[neighbors[corner]]) neighbors[corner] = material;
            MergeSet(0, TileID.Sets.Dirt);
            MergeSet(-2, TileID.Sets.Mud);
            Merge(0, 191);
            MergeSet(material, TileID.Sets.ForcedDirtMerging);
        }
        else if (rope[material])
        {
            if (material != 504 && neighbors[0] != material && (above.HasTile && rope[above.TileType]))
            {
                neighbors[0] = material;
            }
            if (neighbors[1] != material && (below.HasTile && rope[below.TileType]))
            {
                neighbors[1] = material;
            }
            if (material != 504 && neighbors[0] > -1 && solid[neighbors[0]] && !TileID.Sets.Platforms[neighbors[0]])
            {
                neighbors[0] = material;
            }
            if (neighbors[1] > -1 && solid[neighbors[1]])
            {
                neighbors[1] = material;
            }
            if (material != 504 && neighbors[0] != material)
            {
                if (neighbors[2] > -1 && solid[neighbors[2]])
                {
                    neighbors[2] = material;
                }
                if (neighbors[3] > -1 && solid[neighbors[3]])
                {
                    neighbors[3] = material;
                }
            }
        }
        else
        {
            switch (material)
            {
            case 53:
                Test(397);
                Test(396);
                break;
            case 234:
                Test(399);
                Test(401);
                break;
            case 112:
                Test(398);
                Test(400);
                break;
            case 116:
                Test(402);
                Test(403);
                break;
            }
        }
        if (dirtMerge[material])
        {
            MergeSet(-2, TileID.Sets.Dirt);
            if (material == 1)
            {
                if ((double)j > layer._region._rockLayer)
                {
                    TestSet(TileID.Sets.Mud);
                }
                TestSet(TileID.Sets.Ash);
            }
        }
        else
        {
            if (!TileID.Sets.HellSpecial[material])
            {
                if (material == 57)
                {
                    Merge(-2, 1);
                    Merge(material, 633);
                    TestSet(TileID.Sets.HellSpecial);
                }
                else if (!TileID.Sets.Mud[material])
                {
                    switch (material)
                    {
                    case 211:
                        Merge(59, 60, sidesOnly: true);
                        MergeSet(-2, TileID.Sets.Mud);
                        break;
                    case 225:
                    case 226:
                        MergeSet(-2, TileID.Sets.Mud);
                        break;
                    case 60:
                        Merge(59, 211, sidesOnly: true);
                        break;
                    case 189:
                        TestSet(TileID.Sets.MergesWithClouds);
                        break;
                    case 196:
                        Merge(-2, 189);
                        Merge(material, 460);
                        break;
                    case 460:
                        Merge(-2, 189);
                        Merge(material, 196);
                        break;
                    default:
                        if (TileID.Sets.Snow[material])
                        {
                            TestSet(TileID.Sets.IcesSlush);
                        }
                        else if (!TileID.Sets.IcesSlush[material])
                        {
                            switch (material)
                            {
                            case 162:
                                MergeSet(-2, TileID.Sets.IcesSnow);
                                break;
                            case 32:
                                if (neighbors[1] == 23)
                                {
                                    neighbors[1] = material;
                                }
                                break;
                            case 352:
                                if (neighbors[1] == 199)
                                {
                                    neighbors[1] = material;
                                }
                                break;
                            case 69:
                                if (neighbors[1] == 60)
                                {
                                    neighbors[1] = material;
                                }
                                break;
                            case 655:
                                if (neighbors[1] == 60)
                                {
                                    neighbors[1] = material;
                                }
                                break;
                            case 51:
                                for (int k = 0; k < NeighborCount; k++)
                                    if (neighbors[k] >= 0 && layer._settings.StructureRules.AllowsAttachment((ushort)neighbors[k])) neighbors[k] = material;
                                break;
                            case 192:
                                Test(191);
                                break;
                            case 191:
                                Merge(-2, 192);
                                MergeSet(material, TileID.Sets.Dirt);
                                break;
                            case 384:
                                Test(383);
                                break;
                            case 383:
                                Merge(-2, 384);
                                MergeSet(material, TileID.Sets.Mud);
                                break;
                            case 407:
                                Merge(-2, 404);
                                break;
                            case 404:
                                Merge(-2, 396);
                                Test(407);
                                break;
                            case 397:
                                Merge(-2, 53);
                                Test(396);
                                break;
                            case 396:
                                Merge(-2, 397);
                                Merge(-2, 53);
                                Test(404);
                                break;
                            case 398:
                                Merge(-2, 112);
                                Test(400);
                                break;
                            case 400:
                                Merge(-2, 398);
                                Merge(-2, 112);
                                break;
                            case 399:
                                Merge(-2, 234);
                                Test(401);
                                break;
                            case 401:
                                Merge(-2, 399);
                                Merge(-2, 234);
                                break;
                            case 402:
                                Merge(-2, 116);
                                Test(403);
                                break;
                            case 403:
                                Merge(-2, 402);
                                Merge(-2, 116);
                                break;
                            }
                        }
                        else
                        {
                            Merge(-2, 147);
                        }
                        break;
                    }
                }
                else
                {
                    if ((double)j > layer._region._rockLayer)
                    {
                        Merge(-2, 1);
                    }
                    MergeSet(material, TileID.Sets.GrassSpecial);
                    TestSet(TileID.Sets.JungleSpecial);
                    if ((double)j < layer._region._rockLayer)
                    {
                        TestSet(TileID.Sets.Dirt);
                    }
                    else
                    {
                        MergeSet(material, TileID.Sets.Dirt, sidesOnly: true);
                    }
                }
            }
            else
            {
                MergeSet(-2, TileID.Sets.Ash);
            }
        }
        if (material == 0)
        {
            MergeSet(material, moss);
            MergeSet(material, TileID.Sets.tileMossBrick);
        }
        else if (moss[material] || TileID.Sets.tileMossBrick[material])
        {
            MergeSet(material, TileID.Sets.Dirt);
        }
        else if (stone[material] || material == 1)
        {
            MergeSet(material, moss);
        }
        else if (material == 38)
        {
            MergeSet(material, TileID.Sets.tileMossBrick);
        }
        if (TileID.Sets.Conversion.Grass[material])
        {
            MergeSet(material, TileID.Sets.Ore);
        }
        else if (TileID.Sets.Ore[material])
        {
            MergeSet(material, TileID.Sets.Conversion.Grass);
        }
        if (material >= 0 && TileID.Sets.Mud[material])
        {
            MergeSet(material, TileID.Sets.OreMergesWithMud);
        }
        else if (TileID.Sets.OreMergesWithMud[material])
        {
            MergeSet(material, TileID.Sets.Mud);
        }

        bool grass = TileID.Sets.Grass[material] || TileID.Sets.GrassSpecial[material] || moss[material] || TileID.Sets.NeedsGrassFraming[material] || TileID.Sets.tileMossBrick[material];
        int atlas = material;
        if (grass)
        {
            int substrate = TileID.Sets.GrassSpecial[material] ? 59 : moss[material] ? 1 : TileID.Sets.tileMossBrick[material] ? 38 : TileID.Sets.NeedsGrassFramingDirt[material];
            if (material is 2 or 477) Merge(substrate, 23);
            if (material == 23) Merge(substrate, 2);
            atlas = 2;
            for (int k = 0; k < NeighborCount; k++)
                neighbors[k] = neighbors[k] == material ? atlas : neighbors[k] == substrate ? 0 : neighbors[k] >= 0 && solid[neighbors[k]] ? int.MaxValue : -1;
        }
        else if (material == 51)
            for (int k = 0; k < NeighborCount; k++)
                if (neighbors[k] >= 0 && layer._settings.StructureRules.AllowsAttachment((ushort)neighbors[k])) neighbors[k] = material;
        (int fx, int fy, Edge edges) = MaterialFraming.SelectFrame(neighbors, atlas, variant, ((i + j) & 1) != 0);
        layer._smoothFrameMerge |= edges;
        layer.LastMaterialMerge = layer._smoothFrameMerge;
        if (oldX != fx || oldY != fy)
        {
            // 邻页首次写入会分离试画副本。递归刷帧也必须看到副本上的新帧，不能沿用借入页的引用。
            tile = ref layer.Cell(i, j, true);
            tile.FrameX = (short)fx;
            tile.FrameY = (short)fy;
        }
        bool convertedVine = layer._latePassSolid != null && TileID.Sets.IsVine[material] && VinesPass.FrameVineSupport(layer, (i, j));
        if (!convertedVine && oldX >= 0 && oldY >= 0 && oldX != tile.FrameX && oldY != tile.FrameY && layer._smoothDepth + 1 < FrameDepthLimit)
        {
            Edge saved = layer._smoothFrameMerge;
            layer._smoothDepth++;
            layer.SmoothFrame(i - 1, j);
            layer.SmoothFrame(i + 1, j);
            layer.SmoothFrame(i, j - 1);
            layer.SmoothFrame(i, j + 1);
            layer._smoothDepth--;
            layer.LastMaterialMerge = layer._smoothFrameMerge = saved;
        }

        void Merge(int to, int from, bool sidesOnly = false)
        {
            for (int k = 0; k < (sidesOnly ? 4 : NeighborCount); k++)
                if (neighbors[k] == from) neighbors[k] = to;
        }
        void MergeSet(int to, bool[] from, bool sidesOnly = false)
        {
            for (int k = 0; k < (sidesOnly ? 4 : NeighborCount); k++)
                if (neighbors[k] >= 0 && from[neighbors[k]]) neighbors[k] = to;
        }
        void Test(int from)
        {
            for (int k = 0; k < NeighborCount; k++) if (neighbors[k] == from) TestNeighbor(k);
        }
        void TestSet(bool[] from)
        {
            for (int k = 0; k < NeighborCount; k++) if (neighbors[k] >= 0 && from[neighbors[k]]) TestNeighbor(k);
        }
        void TestNeighbor(int k)
        {
            if (k < 4) layer.SmoothFrame(i + (k == 2 ? -1 : k == 3 ? 1 : 0), j + (k == 0 ? -1 : k == 1 ? 1 : 0));
            Edge opposite = k switch { 0 => Edge.Down, 1 => Edge.Up, 2 => Edge.Right, _ => Edge.Left };
            if (k >= 4 || (layer._smoothFrameMerge & opposite) != 0) neighbors[k] = material;
        }
    }
}
