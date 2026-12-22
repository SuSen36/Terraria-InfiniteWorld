using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.JungleTileRules;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class MaterialFraming
{
    internal static readonly Point[] Neighbors = { new(0,-1), new(0,1), new(-1,0), new(1,0), new(-1,-1), new(1,-1), new(-1,1), new(1,1) };
    internal static readonly Edge[] Opposite = { Edge.Down, Edge.Up, Edge.Right, Edge.Left };
    private static readonly byte[,] CaveHouseMarbleFrameVariants =
    {
        { 1, 3, 1 },
        { 0, 2, 0 },
        { 1, 1, 3 },
        { 0, 0, 2 }
    };

    internal static Edge Frame(this RegionalTileField input, int x, int y, bool reset = false, bool frameLiquidReaction = false, bool callerReframes = false)
    {
        frameLiquidReaction |= input.FramingStructureObjects || input.LateCaveFraming;
        Edge merged = input._mergeEdges;
        if (x > 5 && x < input._settings.Width - 5 && y > 5 && y < input._settings.Height - 5)
        {
            ref TileSnapshot tile = ref input.Cell(x,y);
            if (!tile.HasTile && (tile.HalfBlock || tile.Slope != 0 || tile.TileColor != 0 || tile.InvisibleBlock || tile.FullbrightBlock))
            {
                input.Cell(x,y,true);
                tile.HalfBlock = tile.InvisibleBlock = tile.FullbrightBlock = false;
                tile.Slope = tile.TileColor = 0;
            }
            if (tile.LiquidAmount > 0 && !tile.CheckingLiquid && (!tile.HasTile || tile.Inactive || tile.TileType is 165 or 187 or 484 or 485 || frameLiquidReaction && (!UnderworldTerrain.BlocksQuickWater(tile) || input.LateCaveFraming && input is PassLayer late && late.NonSolidAtCaveStage(tile.TileType))) && input.HasLiquidCapacity)
            {
                input.QueueFrameLiquid(x, y);
            }
            if (tile.HasTile)
            {
                if (input is PassLayer { FramingCaveHouses: true } house && !input._destroyObject && (tile.TileType is 10 or 14 or TileID.WorkBenches or 34 or 86 or 87 or 101 or 105 or 186 or 377 or 469 or 506 || tile.TileType == 185 && tile.FrameY == 18))
                    BuriedChestsPass.FrameHouseFurniture(house, (x, y));
                else if (input.LateCaveFraming && !input._destroyObject && tile.TileType is 12 or 639 && input is PassLayer crystalField)
                    FrameCaveCrystal(crystalField, (x, y), in tile);
                else if (tile.TileType == 178 && input is PassLayer { FrameCaveGems: true } gems) gems.FrameExposedGem(x, y);
                else if (tile.TileType == 165 && input is PassLayer field) field.CheckStoneDecoration(x,y);
                else if (tile.TileType == 187 && !input._destroyObject) CheckDesertPile(input, (x, y), in tile);
                else if (frameLiquidReaction && tile.TileType is 484 or 485 && input is PassLayer underworld) underworld.CheckUnderworldDesertObject(x, y);
                else if ((input.FramingStructureObjects || input.LateCaveFraming) && input._settings.StructureRules.IsPlatform(tile.TileType)) UnderworldPass.FrameHellPlatform(input, x, y);
                else if (tile.TileType is not (165 or 187 or 484 or 485) &&
                    (!(input.FramingStructureObjects || input.LateCaveFraming) || !input._settings.StructureRules.IsFrameImportant(tile.TileType))) merged = FrameMaterial(input, ref tile, x, y, reset, frameLiquidReaction, callerReframes);
            }
        }
        return merged;
    }

    private static void FrameCaveCrystal(PassLayer input, (int X, int Y) position, in TileSnapshot part)
    {
        (int x, int y) = position;
        // 递归拆除可能清空原格，后续检查仍以拆除前的类型为准。
        ushort type = part.TileType;
        int left = part.FrameX is 0 or 36 ? x : x - 1;
        int top = part.FrameY == 0 ? y : y - 1;
        bool valid = true;
        for (int col = left; col < left + 2; col++)
        {
            ref TileSnapshot floor = ref input.Cell(col, top + 2);
            bool platform = input._settings.StructureRules.IsPlatform(floor.TileType);
            int frame = floor.FrameX / 18;
            valid &= floor.HasTile && !floor.Inactive && !floor.HalfBlock && (input.IsCaveFrameSupport(floor.TileType) || platform || floor.TileType is 239 or 380 or 427) &&
                (floor.Slope is not (1 or 2) || platform && frame is (>= 0 and <= 7) or (>= 12 and <= 16) or 25 or 26);
            for (int row = top; row < top + 2; row++)
            {
                ref TileSnapshot piece = ref input.Cell(col, row);
                valid &= piece.HasTile && !piece.Inactive && piece.TileType == type;
            }
        }
        if (!valid)
        {
            input._destroyObject = true;
            for (int col = left; col < left + 2; col++)
                for (int row = top; row < top + 2; row++)
                {
                    ref TileSnapshot piece = ref input.Cell(col, row);
                    if (!piece.HasTile || piece.TileType != type) continue;
                    input.Cell(col, row, true);
                    piece.HasTile = piece.Inactive = piece.HalfBlock = piece.InvisibleBlock = piece.FullbrightBlock = false;
                    piece.TileType = piece.TileFrameNumber = piece.TileColor = 0;
                    piece.FrameX = piece.FrameY = -1;
                    if (input._settings.StructureRules.BlocksWaterDrawing(type)) input.SquareWallFrame(col, row);
                    for (int i = col - 1; i <= col + 1; i++)
                        for (int j = row - 1; j <= row + 1; j++) input.Frame(i, j, i == col && j == row);
                }
            input._destroyObject = false;
        }
    }

    internal static void QueueFrameLiquid(this RegionalTileField input, int x, int y)
    {
        ChunkCoord owner = input._geometry.GetChunkCoord(x, y);
        if (input is PassLayer { TrialWater: { } trial })
        {
            if (!trial.TryGetValue(owner, out List<(int X, int Y)>? events)) trial.Add(owner, events = new());
            if (input.LiquidCount + events.Count < ActiveLiquidLimit + BufferedLiquidLimit)
            {
                input.Cell(x, y, true).CheckingLiquid = true;
                events.Add((x, y));
            }
        }
        else if (input.TargetSlot < 0 || input.PlanningEvents || owner.X * input._rows + owner.Y == input.TargetSlot)
        {
            input.Cell(x, y, true).CheckingLiquid = true;
            if (!input.Water.TryGetValue(owner, out List<(int X, int Y, int Order)>? queue))
            {
                queue = new();
                input.Water.Add(owner, queue);
            }
            queue.Add((x, y, input.LiquidCount++));
        }
        else input.Cell(x, y, true).CheckingLiquid = true;
    }

    private static void CheckDesertPile(RegionalTileField input, (int X, int Y) position, in TileSnapshot part)
    {
        int baseFrame = part.FrameX / 54 * 54;
        int left = position.X - part.FrameX % 54 / 18;
        int top = position.Y - part.FrameY % 36 / 18;
        bool invalid = false;
        for (int col = left; col < left + 3; col++)
        {
            ref TileSnapshot floor = ref input.Cell(col, top + 2);
            invalid |= !floor.HasTile || floor.Inactive || floor.HalfBlock || floor.Slope is 1 or 2 ||
                (baseFrame / 54 is >= 29 and <= 34
                    ? floor.TileType is not (53 or 112 or 116 or 234 or 396 or 397 or 398 or 399 or 400 or 401 or 402 or 403)
                    : !IsJunglePassSolid(floor.TileType) && floor.TileType != TileID.LeafBlock);
            for (int row = top; row < top + 2; row++)
            {
                ref TileSnapshot tile = ref input.Cell(col, row);
                invalid |= !tile.HasTile || tile.TileType != 187 || tile.FrameX != baseFrame + (col - left) * 18 || tile.FrameY != (row - top) * 18;
            }
        }
        if (invalid)
        {
            input._destroyObject = true;
            for (int col = left; col < left + 3; col++)
                for (int row = top; row < top + 3; row++)
                {
                    ref TileSnapshot tile = ref input.Cell(col, row);
                    if (!tile.HasTile || tile.TileType != 187) continue;
                    input.Cell(col, row, true);
                    tile.HasTile = tile.HalfBlock = tile.InvisibleBlock = tile.FullbrightBlock = tile.Inactive = false;
                    tile.FrameX = tile.FrameY = -1;
                    tile.TileType = tile.TileColor = tile.TileFrameNumber = 0;
                    for (int i = col - 1; i <= col + 1; i++)
                        for (int j = row - 1; j <= row + 1; j++) input.Frame(i, j, i == col && j == row);
                }
            input._destroyObject = false;
            for (int col = left - 1; col < left + 4; col++)
                for (int row = top - 1; row < top + 4; row++) input.Frame(col, row);
        }
    }

    private static Edge FrameMaterial(RegionalTileField input, ref TileSnapshot tile, int x, int y, bool reset, bool frameLiquidReaction, bool callerReframes)
    {
        int material = StoneType(tile.TileType);
        short oldX = tile.FrameX, oldY = tile.FrameY;
        byte slope = tile.Slope;
        bool half = tile.HalfBlock;
        bool mergeBricks = Brick(material) || material == TileID.BreakableIce;
        bool snow = mergeBricks && TileID.Sets.Snow[material];
        bool ice = mergeBricks && TileID.Sets.Ices[material];
        // 中心格已由 Frame 物化。只有跨块的邻域需要逐格走 Cell，保持首次读块顺序。
        (int colSlot, int colCell) = input._columnIndex[x];
        (int rowSlot, int rowCell) = input._rowIndex[y];
        int stride = input._geometry.Height;
        int center = colCell + rowCell;
        JungleBlock block = input._blocks[input.BufferSlot(colSlot + rowSlot)]!;
        TileSnapshot[]? local = colCell > 0 && colCell < (input._geometry.Width - 1) * stride && rowCell > 0 && rowCell < stride - 1
            ? block.Tiles : null;
        // 对应下方同材质分支。原始类型直接匹配才跳过归一化，斜角与原判定一样不检查坡形。
        int same = 0;
        if (local != null && slope == 0 && !half)
        {
            int left = center - stride, right = center + stride;
            ref readonly TileSnapshot up = ref local[center - 1];
            ref readonly TileSnapshot down = ref local[center + 1];
            ref readonly TileSnapshot west = ref local[left];
            ref readonly TileSnapshot east = ref local[right];
            if (!up.HasTile || up.TileType != material || up.Slope != 0 || up.HalfBlock) same = 0;
            else if (!down.HasTile || down.TileType != material || down.Slope != 0 || down.HalfBlock) same = 1;
            else if (!west.HasTile || west.TileType != material || west.Slope != 0 || west.HalfBlock) same = 2;
            else if (!east.HasTile || east.TileType != material || east.Slope != 0 || east.HalfBlock) same = 3;
            else if (!local[left - 1].HasTile || local[left - 1].TileType != material) same = 4;
            else if (!local[right - 1].HasTile || local[right - 1].TileType != material) same = 5;
            else if (!local[left + 1].HasTile || local[left + 1].TileType != material) same = 6;
            else if (!local[right + 1].HasTile || local[right + 1].TileType != material) same = 7;
            else same = 8;
        }
        bool hasOtherMaterial = false;
        Span<int> n = stackalloc int[8];
        // 部分命中时从首个不匹配的邻格继续，跨块仍逐个调用 Cell。
        if (same > 0 && same < n.Length) n[..same].Fill(material);
        for (int i = same; i < n.Length; i++)
        {
            Point step = Neighbors[i];
            ref TileSnapshot near = ref (local != null ? ref local[center + step.X * stride + step.Y] : ref input.Cell(x + step.X, y + step.Y));
            if (!near.HasTile)
            {
                n[i] = -1;
                continue;
            }
            int id = StoneType(near.TileType);
            if (id == material && (i >= 4 || slope == 0 && near.Slope == 0 && !half && !near.HalfBlock))
            {
                n[i] = material;
                continue;
            }
            bool cut = i switch
            {
                0 => near.Slope is 3 or 4 || slope is 1 or 2,
                1 => near.Slope is 1 or 2 || slope is 3 or 4,
                2 => near.Slope is 1 or 3 || slope is 2 or 4,
                3 => near.Slope is 2 or 4 || slope is 1 or 3,
                _ => false
            };
            if (cut)
            {
                n[i] = -1;
                continue;
            }
            if (id != material && mergeBricks && Brick(id) &&
                !(material == TileID.BreakableIce && TileID.Sets.IcesSnow[id]) &&
                !(snow && TileID.Sets.Ices[id] || ice && TileID.Sets.Snow[id]) &&
                (material is not (60 or 70) || id != 59)) id = material;
            if (id == 165 && (material == 225 && i < 2 || (material == 1 && (i == 0 && near.FrameY is 90 or 54 || i == 1 && near.FrameY is 72 or 0)) || material is 147 or 161 && i == 1)) id = material;
            // 此后的斜坡和半砖规则只会改为本材质或空气，提前记录至多多走一次合并分支。
            hasOtherMaterial |= id != material;
            if (i >= 4)
            {
                n[i] = id;
                continue;
            }
            if (i < 2 && (i == 1 ? slope is 1 or 2 || near.Slope is 3 or 4 : slope is 3 or 4 || near.Slope is 1 or 2 || near.HalfBlock) &&
                (!input.LateCaveFraming || !TileID.Sets.Platforms[id])) id = material;
            if (i is 2 or 3 && near.HalfBlock) id = half ? material : near.TileType != material ? -1 : id;
            if (input.LateCaveFraming && material == TileID.WoodenBeam && i < 2 && input is PassLayer beamField && beamField.IsCaveFrameSupport((ushort)id)) id = material;
            if (half && (i == 0 || i is 2 or 3 && id != material) || i == 1 && near.HalfBlock) id = -1;
            n[i] = id;
        }
        input._mergeEdges = Edge.None;
        if (reset)
        {
            // 已登记的格子仍须参与清理轮次的触及集合，帧号抽样始终发生在递归合并前。
            if (input._cleanupTouched != null || !block.Dirty[center]) input.Cell(x, y, true);
            tile.TileFrameNumber = (byte)input.FrameRandom.Next(3);
        }
        bool caveHouseMarble = material is TileID.MarbleBlock or TileID.Marble &&
            false && input is PassLayer { FramingCaveHouses: true };
        if (same == n.Length && caveHouseMarble) n.Fill(material);
        if (caveHouseMarble && material == TileID.MarbleBlock)
        {
            for (int i = 0; i < n.Length; i++)
                if (n[i] >= 0 && TileID.Sets.BlockMergesWithMergeAllBlock[n[i]]) n[i] = material;
        }
        else if (caveHouseMarble) n.Replace(TileID.MarbleBlock, TileID.Marble);
        bool mergesDirt = MergesDirt(material);
        // 同材质和空气不会触发异材质递归。泥土自合并和冰雪集合仍按原规则判定。
        bool needsMerge = hasOtherMaterial || material == TileID.Dirt && mergesDirt || material is TileID.SnowBlock or TileID.BreakableIce;
        if (needsMerge)
        {
            if (same == n.Length) n.Fill(material);
            if (material == TileID.Dirt)
            {
                for (int i = 0; i < 8; i++)
                {
                    if ((n[i] == material ? mergesDirt : MergesDirt(n[i])) || n[i] == 147 && i < 4)
                    {
                        if (i >= 4 || (input.Frame(x + Neighbors[i].X, y + Neighbors[i].Y, frameLiquidReaction: frameLiquidReaction) & Opposite[i]) != 0) n[i] = 0;
                    }
                    if (n[i] is TileID.Grass or TileID.LivingWood) n[i] = TileID.Dirt;
                    else if (n[i] == 59) n[i] = -2;
                }
            }
            else if (material == TileID.LivingWood) { n.Replace(TileID.LeafBlock, -2); n.Replace(TileID.Dirt, TileID.LivingWood); }
            else if (material == TileID.LeafBlock) TestMerge(n, TileID.LivingWood);
            if (material == 53) { TestMerge(n, 397); TestMerge(n, 396); }
            if (mergesDirt)
            {
                n.Replace(0, -2);
                if (material == 1 && y > input._region._rockLayer) TestMerge(n, 59);
            }
            else if (material == 189)
            {
                for (int i = 0; i < n.Length; i++)
                    if (n[i] is 196 or 460 && (i >= 4 || (input.Frame(x + Neighbors[i].X, y + Neighbors[i].Y, frameLiquidReaction: frameLiquidReaction) & Opposite[i]) != 0)) n[i] = material;
            }
            else if (material is 196 or 460) { n.Replace(189, -2); n.Replace(material == 196 ? 460 : 196, material); }
            else if (material == 397) { n.Replace(53,-2); TestMerge(n,396); }
            else if (material == 396) { n.Replace(397,-2); n.Replace(53,-2); TestMerge(n,404); }
            else if (material == 404) n.Replace(396,-2);
            else if (material == TileID.SnowBlock)
            {
                for (int i = 0; i < n.Length; i++)
                {
                    if (n[i] < 0 || !TileID.Sets.IcesSlush[n[i]]) continue;
                    if (i >= 4 || (input.Frame(x + Neighbors[i].X, y + Neighbors[i].Y, frameLiquidReaction: frameLiquidReaction) & Opposite[i]) != 0) n[i] = material;
                }
            }
            else if (TileID.Sets.IcesSlush[material]) n.Replace(TileID.SnowBlock, -2);
            else if (material == TileID.BreakableIce)
            {
                for (int i = 0; i < n.Length; i++)
                    if (n[i] >= 0 && TileID.Sets.IcesSnow[n[i]]) n[i] = -2;
            }
            else if (material == 59)
            {
                if (y > input._region._rockLayer) n.Replace(1,-2);
                for (int i=0; i<8; i++)
                {
                    if (n[i] is 60 or 70) n[i] = 59;
                    else if (n[i] is 211 or 225 && (i >= 4 || (input.Frame(x + Neighbors[i].X,y + Neighbors[i].Y, frameLiquidReaction: frameLiquidReaction) & Opposite[i]) != 0)) n[i] = 59;
                }
                if (y < input._region._rockLayer) TestMerge(n,0);
                else n[..4].Replace(0,59);
            }
            else if (material is 211 or 225)
            {
                if (material == 211) n[..4].Replace(60,59);
                n.Replace(59,-2);
            }
            else if (material == 60) n[..4].Replace(211,59);
            bool filterGrass = frameLiquidReaction && material is TileID.Grass or TileID.JungleGrass or TileID.MushroomGrass;
            bool cobweb = frameLiquidReaction && material == TileID.Cobweb;
            bool grass = frameLiquidReaction && TileID.Sets.Conversion.Grass[material];
            bool ore = frameLiquidReaction && TileID.Sets.Ore[material];
            bool mud = frameLiquidReaction && TileID.Sets.Mud[material];
            bool mudOre = frameLiquidReaction && TileID.Sets.OreMergesWithMud[material];
            for (int i = 0; i < n.Length; i++)
            {
                int id = n[i];
                if (id < 0 || id == material) continue;
                if (filterGrass && !IsJunglePassSolid((ushort)id)) n[i] = -1;
                if (cobweb && input._settings.StructureRules.AllowsAttachment((ushort)id) ||
                    grass && TileID.Sets.Ore[id] || ore && TileID.Sets.Conversion.Grass[id] ||
                    mud && TileID.Sets.OreMergesWithMud[id] || mudOre && TileID.Sets.Mud[id]) n[i] = material;
                if (material == 211 && n[i] == 2 || material == 2 && n[i] == 211) n[i] = material;
                if (n[i] is 165 or 187 or 484 or 485) n[i] = -1;
            }
        }
        const int LargeFrameRowOffset = 90;
        // 坐标变体只选择图集帧，保留 reset 抽样写入的 TileFrameNumber。
        bool marbleBlock = caveHouseMarble && material == TileID.MarbleBlock;
        int variant = marbleBlock ? CaveHouseMarbleFrameVariants[y % 4, x % 3] : tile.TileFrameNumber;
        bool fourthMarbleFrame = marbleBlock && variant == 3;
        if (fourthMarbleFrame) variant = 2;
        // 普通满邻域在图集中只有中心帧。草地奇偶、特殊合并及后期规则仍由原选帧逻辑处理。
        bool interior = same == n.Length && !needsMerge && !caveHouseMarble;
        bool centerFrame = interior && input.LateFrameRules == null && material is not (2 or 60 or 70);
        if (centerFrame && reset && !tile.Inactive && input is FullDesertPass.DesertField { InteriorColumns: { } columns })
            columns[y * FullDesertPass.DesertField.FrameColumns + x % FullDesertPass.DesertField.FrameColumns] = x;
        if (interior && !centerFrame) n.Fill(material);
        int? substrate = input.LateFrameRules?.PrepareFrame(n, material);
        (int fx, int fy, Edge edges) = centerFrame ? (18 + 18 * variant, 18, Edge.None)
            : SelectFrame(n, material, variant, ((x + y) & 1) != 0, substrate);
        if (fourthMarbleFrame) fy += LargeFrameRowOffset;
        edges |= input._mergeEdges;
        input._mergeEdges = edges;
        if (fx != oldX || fy != oldY)
        {
            if (input._cleanupTouched != null || !reset && !block.Dirty[center]) input.Cell(x, y, true);
            tile.FrameX = (short)fx;
            tile.FrameY = (short)fy;
            if (!callerReframes && fx != oldX && fy != oldY && oldX >= 0 && oldY >= 0)
            {
                if (++input._reframeDepth < FrameDepthLimit)
                {
                    if (frameLiquidReaction && !input.LateCaveFraming)
                    {
                        input.FrameJungleTile(x - 1, y);
                        input.FrameJungleTile(x + 1, y);
                        input.FrameJungleTile(x, y - 1);
                        input.FrameJungleTile(x, y + 1);
                    }
                    else
                    {
                        input.Frame(x - 1, y);
                        input.Frame(x + 1, y);
                        input.Frame(x, y - 1);
                        input.Frame(x, y + 1);
                    }
                }
                input._reframeDepth--;
            }
        }
        input._mergeEdges = edges;
        return edges;

        int StoneType(int type) => type is >= 63 and <= 68 || input.LateFrameRules != null && type is 130 or 131 or 566 ? 1 : type;
        bool Brick(int type) => frameLiquidReaction ? input._settings.StructureRules.IsBrick((ushort)type) : type is 1 or 2 or 53 or 59 or 60 or 70 or 147 or 161 or 225 or 229;
        bool MergesDirt(int type) => frameLiquidReaction
            ? type >= 0 && input._settings.StructureRules.MergesWithDirt((ushort)type)
            : type is 1 or 40 or 53 or 229 or 230 or 367 or 368;
        void TestMerge(Span<int> tiles,int type)
        {
            for (int i=0; i<tiles.Length; i++)
            {
                if (tiles[i] != type) continue;
                if (i >= 4 || (input.Frame(x + Neighbors[i].X, y + Neighbors[i].Y, frameLiquidReaction: frameLiquidReaction) & Opposite[i]) != 0) tiles[i] = material;
            }
        }
    }

    // 对应 WorldGen.TileFrame 的草边、材料过渡和普通自动拼接图集，保留母本优先级。
    internal static (int X, int Y, Edge Merge) SelectFrame(ReadOnlySpan<int> neighbors, int material, int variant, bool odd, int? grassSubstrate = null)
    {
        int up = neighbors[0], down = neighbors[1], left = neighbors[2], right = neighbors[3];
        int upLeft = neighbors[4], upRight = neighbors[5], downLeft = neighbors[6], downRight = neighbors[7];
        int substrate = grassSubstrate ?? (material is 60 or 70 ? 59 : 0);
        bool grass = grassSubstrate.HasValue || material is 2 or 60 or 70;
        int fx = -1, fy = -1;
        Edge merged = Edge.None;
        bool covered = grass && (up == material || up == substrate) && (down == material || down == substrate) &&
            (left == material || left == substrate) && (right == material || right == substrate);
        if (covered && upLeft != -1 && upRight != -1 && downLeft != -1 && downRight != -1)
        {
            (fx, fy) = odd ? (108 + 18 * variant, 198) : (18 + 18 * variant, 18);
        }
        else if (grass)
        {
            if (up != material && up != substrate && (down == material || down == substrate))
            {
                if (left == substrate && right == material)
                {
                    (fx, fy) = (18 * variant, 198);
                }
                else if (left == material && right == substrate)
                {
                    (fx, fy) = (54 + 18 * variant, 198);
                }
            }
            else if (down != material && down != substrate && (up == material || up == substrate))
            {
                if (left == substrate && right == material)
                {
                    (fx, fy) = (18 * variant, 216);
                }
                else if (left == material && right == substrate)
                {
                    (fx, fy) = (54 + 18 * variant, 216);
                }
            }
            else if (left != material && left != substrate && (right == material || right == substrate))
            {
                if (up == substrate && down == material)
                {
                    (fx, fy) = (72, 144 + 18 * variant);
                }
                else if (down == material && up == substrate)
                {
                    (fx, fy) = (72, 90 + 18 * variant);
                }
            }
            else if (right != material && right != substrate && (left == material || left == substrate))
            {
                if (up == substrate && down == material)
                {
                    (fx, fy) = (90, 144 + 18 * variant);
                }
                else if (down == material && right == up)
                {
                    (fx, fy) = (90, 90 + 18 * variant);
                }
            }
            else if (up == material && down == material && left == material && right == material)
            {
                if (upLeft != material && upRight != material && downLeft != material && downRight != material)
                {
                    if (downRight == substrate)
                    {
                        (fx, fy) = (108 + 18 * variant, 324);
                    }
                    else if (upRight == substrate)
                    {
                        (fx, fy) = (108 + 18 * variant, 342);
                    }
                    else if (downLeft == substrate)
                    {
                        (fx, fy) = (108 + 18 * variant, 360);
                    }
                    else if (upLeft == substrate)
                    {
                        (fx, fy) = (108 + 18 * variant, 378);
                    }
                    else
                    {
                        (fx, fy) = (144 + 54 * variant, 234);
                    }
                }
                else if (upLeft != material && downRight != material)
                {
                    (fx, fy) = (36 + 18 * variant, 306);
                }
                else if (upRight != material && downLeft != material)
                {
                    (fx, fy) = (90 + 18 * variant, 306);
                }
                else if (upLeft != material && upRight == material && downLeft == material && downRight == material)
                {
                    (fx, fy) = (54, 108 + 36 * variant);
                }
                else if (upLeft == material && upRight != material && downLeft == material && downRight == material)
                {
                    (fx, fy) = (36, 108 + 36 * variant);
                }
                else if (upLeft == material && upRight == material && downLeft != material && downRight == material)
                {
                    (fx, fy) = (54, 90 + 36 * variant);
                }
                else if (upLeft == material && upRight == material && downLeft == material && downRight != material)
                {
                    (fx, fy) = (36, 90 + 36 * variant);
                }
            }
            else if (up == material && down == substrate && left == material && right == material && upLeft == -1 && upRight == -1)
            {
                (fx, fy) = (108 + 18 * variant, 18);
            }
            else if (up == substrate && down == material && left == material && right == material && downLeft == -1 && downRight == -1)
            {
                (fx, fy) = (108 + 18 * variant, 36);
            }
            else if (up == material && down == material && left == substrate && right == material && upRight == -1 && downRight == -1)
            {
                (fx, fy) = (198, 18 * variant);
            }
            else if (up == material && down == material && left == material && right == substrate && upLeft == -1 && downLeft == -1)
            {
                (fx, fy) = (180, 18 * variant);
            }
            else if (up == material && down == substrate && left == material && right == material)
            {
                if (upRight != -1)
                {
                    (fx, fy) = (54, 108 + 36 * variant);
                }
                else if (upLeft != -1)
                {
                    (fx, fy) = (36, 108 + 36 * variant);
                }
            }
            else if (up == substrate && down == material && left == material && right == material)
            {
                if (downRight != -1)
                {
                    (fx, fy) = (54, 90 + 36 * variant);
                }
                else if (downLeft != -1)
                {
                    (fx, fy) = (36, 90 + 36 * variant);
                }
            }
            else if (up == material && down == material && left == material && right == substrate)
            {
                if (upLeft != -1)
                {
                    (fx, fy) = (54, 90 + 36 * variant);
                }
                else if (downLeft != -1)
                {
                    (fx, fy) = (54, 108 + 36 * variant);
                }
            }
            else if (up == material && down == material && left == substrate && right == material)
            {
                if (upRight != -1)
                {
                    (fx, fy) = (36, 90 + 36 * variant);
                }
                else if (downRight != -1)
                {
                    (fx, fy) = (36, 108 + 36 * variant);
                }
            }
            else if ((up == substrate && down == material && left == material && right == material) || (up == material && down == substrate && left == material && right == material) || (up == material && down == material && left == substrate && right == material) || (up == material && down == material && left == material && right == substrate))
            {
                (fx, fy) = (18 + 18 * variant, 18);
            }
            if (covered)
            {
                if (upLeft != material && upLeft != substrate && (upRight == material || upRight == substrate) && (downLeft == material || downLeft == substrate) && (downRight == material || downRight == substrate))
                {
                    (fx, fy) = (54, 108 + 36 * variant);
                }
                else if (upRight != material && upRight != substrate && (upLeft == material || upLeft == substrate) && (downLeft == material || downLeft == substrate) && (downRight == material || downRight == substrate))
                {
                    (fx, fy) = (36, 108 + 36 * variant);
                }
                else if (downLeft != material && downLeft != substrate && (upLeft == material || upLeft == substrate) && (upRight == material || upRight == substrate) && (downRight == material || downRight == substrate))
                {
                    (fx, fy) = (54, 90 + 36 * variant);
                }
                else if (downRight != material && downRight != substrate && (upLeft == material || upLeft == substrate) && (downLeft == material || downLeft == substrate) && (upRight == material || upRight == substrate))
                {
                    (fx, fy) = (36, 90 + 36 * variant);
                }
            }
            if (up != substrate && up != material && down == material && left != substrate && left != material && right == material && downRight != substrate && downRight != material)
            {
                (fx, fy) = (90 + 18 * variant, 270);
            }
            else if (up != substrate && up != material && down == material && left == material && right != substrate && right != material && downLeft != substrate && downLeft != material)
            {
                (fx, fy) = (144 + 18 * variant, 270);
            }
            else if (down != substrate && down != material && up == material && left != substrate && left != material && right == material && upRight != substrate && upRight != material)
            {
                (fx, fy) = (90 + 18 * variant, 288);
            }
            else if (down != substrate && down != material && up == material && left == material && right != substrate && right != material && upLeft != substrate && upLeft != material)
            {
                (fx, fy) = (144 + 18 * variant, 288);
            }
            else if (up != material && up != substrate && down == material && left == material && right == material && downLeft != material && downLeft != substrate && downRight != material && downRight != substrate)
            {
                (fx, fy) = (144 + 54 * variant, 216);
            }
            else if (down != material && down != substrate && up == material && left == material && right == material && upLeft != material && upLeft != substrate && upRight != material && upRight != substrate)
            {
                (fx, fy) = (144 + 54 * variant, 252);
            }
            else if (left != material && left != substrate && down == material && up == material && right == material && upRight != material && upRight != substrate && downRight != material && downRight != substrate)
            {
                (fx, fy) = (126 + 54 * variant, 234);
            }
            else if (right != material && right != substrate && down == material && up == material && left == material && upLeft != material && upLeft != substrate && downLeft != material && downLeft != substrate)
            {
                (fx, fy) = (162 + 54 * variant, 234);
            }
            else if (up != substrate && up != material && (down == substrate || down == material) && left == substrate && right == substrate)
            {
                (fx, fy) = (36 + 18 * variant, 270);
            }
            else if (down != substrate && down != material && (up == substrate || up == material) && left == substrate && right == substrate)
            {
                (fx, fy) = (36 + 18 * variant, 288);
            }
            else if (left != substrate && left != material && (right == substrate || right == material) && up == substrate && down == substrate)
            {
                (fx, fy) = (0, 270 + 18 * variant);
            }
            else if (right != substrate && right != material && (left == substrate || left == material) && up == substrate && down == substrate)
            {
                (fx, fy) = (18, 270 + 18 * variant);
            }
            else if (up == material && down == substrate && left == substrate && right == substrate)
            {
                (fx, fy) = (198 + 18 * variant, 288);
            }
            else if (up == substrate && down == material && left == substrate && right == substrate)
            {
                (fx, fy) = (198 + 18 * variant, 270);
            }
            else if (up == substrate && down == substrate && left == material && right == substrate)
            {
                (fx, fy) = (198 + 18 * variant, 306);
            }
            else if (up == substrate && down == substrate && left == substrate && right == material)
            {
                (fx, fy) = (144 + 18 * variant, 306);
            }
            if (up != material && up != substrate && down == material && left == material && right == material)
            {
                if ((downLeft == substrate || downLeft == material) && downRight != substrate && downRight != material)
                {
                    (fx, fy) = (18 * variant, 324);
                }
                else if ((downRight == substrate || downRight == material) && downLeft != substrate && downLeft != material)
                {
                    (fx, fy) = (54 + 18 * variant, 324);
                }
            }
            else if (down != material && down != substrate && up == material && left == material && right == material)
            {
                if ((upLeft == substrate || upLeft == material) && upRight != substrate && upRight != material)
                {
                    (fx, fy) = (18 * variant, 342);
                }
                else if ((upRight == substrate || upRight == material) && upLeft != substrate && upLeft != material)
                {
                    (fx, fy) = (54 + 18 * variant, 342);
                }
            }
            else if (left != material && left != substrate && up == material && down == material && right == material)
            {
                if ((upRight == substrate || upRight == material) && downRight != substrate && downRight != material)
                {
                    (fx, fy) = (54 + 18 * variant, 360);
                }
                else if ((downRight == substrate || downRight == material) && upRight != substrate && upRight != material)
                {
                    (fx, fy) = (18 * variant, 360);
                }
            }
            else if (right != material && right != substrate && up == material && down == material && left == material)
            {
                if ((upLeft == substrate || upLeft == material) && downLeft != substrate && downLeft != material)
                {
                    (fx, fy) = (18 * variant, 378);
                }
                else if ((downLeft == substrate || downLeft == material) && upLeft != substrate && upLeft != material)
                {
                    (fx, fy) = (54 + 18 * variant, 378);
                }
            }
            if (up == substrate) up = -2;
            if (down == substrate) down = -2;
            if (left == substrate) left = -2;
            if (right == substrate) right = -2;
            if (upLeft == substrate) upLeft = -2;
            if (upRight == substrate) upRight = -2;
            if (downLeft == substrate) downLeft = -2;
            if (downRight == substrate) downRight = -2;
        }
        const Edge AllEdges = Edge.Up | Edge.Down | Edge.Left | Edge.Right;
        Edge connected = (up == material ? Edge.Up : Edge.None) | (down == material ? Edge.Down : Edge.None) |
            (left == material ? Edge.Left : Edge.None) | (right == material ? Edge.Right : Edge.None);
        if (fx == -1 && fy == -1 && connected == AllEdges)
        {
            // 原图集依次覆盖四个对角，最后命中的右下角优先。
            if (downRight == -2) (fx, fy) = (0, 90 + 36 * variant);
            else if (downLeft == -2) (fx, fy) = (18, 90 + 36 * variant);
            else if (upRight == -2) (fx, fy) = (0, 108 + 36 * variant);
            else if (upLeft == -2) (fx, fy) = (18, 108 + 36 * variant);
        }
        else if (fx == -1 && fy == -1 && (up == -2 || down == -2 || left == -2 || right == -2))
        {
            if (up >= 0 && up != material) up = -1;
            if (down >= 0 && down != material) down = -1;
            if (left >= 0 && left != material) left = -1;
            if (right >= 0 && right != material) right = -1;
            if ((up == material || up == -2) && (down == material || down == -2) &&
                (left == material || left == -2) && (right == material || right == -2))
            {
                merged = AllEdges ^ connected;
                (fx, fy) = merged switch
                {
                    Edge.Up => (144 + 18 * variant, 108),
                    Edge.Down => (144 + 18 * variant, 90),
                    Edge.Left => (162, 126 + 18 * variant),
                    Edge.Right => (144, 126 + 18 * variant),
                    Edge.Up | Edge.Left => (36, 90 + 36 * variant),
                    Edge.Up | Edge.Right => (54, 90 + 36 * variant),
                    Edge.Down | Edge.Left => (36, 108 + 36 * variant),
                    Edge.Down | Edge.Right => (54, 108 + 36 * variant),
                    Edge.Left | Edge.Right => (180, 126 + 18 * variant),
                    Edge.Up | Edge.Down => (144 + 18 * variant, 180),
                    Edge.Up | Edge.Left | Edge.Right => (198, 90 + 18 * variant),
                    Edge.Down | Edge.Left | Edge.Right => (198, 144 + 18 * variant),
                    Edge.Up | Edge.Down | Edge.Right => (216, 144 + 18 * variant),
                    Edge.Up | Edge.Down | Edge.Left => (216, 90 + 18 * variant),
                    AllEdges => (108 + 18 * variant, 198),
                    _ => (-1, -1)
                };
            }
            else if (up == -1 || down == -1 || left == -1 || right == -1)
            {
                if (!grass)
                {
                    if (up == -1 && down == -2 && left == material && right == material)
                    {
                        (fx, fy) = (234 + 18 * variant, 0);
                        merged |= Edge.Down;
                    }
                    else if (up == -2 && down == -1 && left == material && right == material)
                    {
                        (fx, fy) = (234 + 18 * variant, 18);
                        merged |= Edge.Up;
                    }
                    else if (up == material && down == material && left == -1 && right == -2)
                    {
                        (fx, fy) = (234 + 18 * variant, 36);
                        merged |= Edge.Right;
                    }
                    else if (up == material && down == material && left == -2 && right == -1)
                    {
                        (fx, fy) = (234 + 18 * variant, 54);
                        merged |= Edge.Left;
                    }
                }
                if (up != -1 && down != -1 && left == -1 && right == material)
                {
                    if (up == -2 && down == material)
                    {
                        (fx, fy) = (72, 144 + 18 * variant);
                        merged |= Edge.Up;
                    }
                    else if (down == -2 && up == material)
                    {
                        (fx, fy) = (72, 90 + 18 * variant);
                        merged |= Edge.Down;
                    }
                }
                else if (up != -1 && down != -1 && left == material && right == -1)
                {
                    if (up == -2 && down == material)
                    {
                        (fx, fy) = (90, 144 + 18 * variant);
                        merged |= Edge.Up;
                    }
                    else if (down == -2 && up == material)
                    {
                        (fx, fy) = (90, 90 + 18 * variant);
                        merged |= Edge.Down;
                    }
                }
                else if (up == -1 && down == material && left != -1 && right != -1)
                {
                    if (left == -2 && right == material)
                    {
                        (fx, fy) = (18 * variant, 198);
                        merged |= Edge.Left;
                    }
                    else if (right == -2 && left == material)
                    {
                        (fx, fy) = (54 + 18 * variant, 198);
                        merged |= Edge.Right;
                    }
                }
                else if (up == material && down == -1 && left != -1 && right != -1)
                {
                    if (left == -2 && right == material)
                    {
                        (fx, fy) = (18 * variant, 216);
                        merged |= Edge.Left;
                    }
                    else if (right == -2 && left == material)
                    {
                        (fx, fy) = (54 + 18 * variant, 216);
                        merged |= Edge.Right;
                    }
                }
                else if (up != -1 && down != -1 && left == -1 && right == -1)
                {
                    if (up == -2 && down == -2)
                    {
                        (fx, fy) = (108, 216 + 18 * variant);
                        merged |= Edge.Up;
                        merged |= Edge.Down;
                    }
                    else if (up == -2)
                    {
                        (fx, fy) = (126, 144 + 18 * variant);
                        merged |= Edge.Up;
                    }
                    else if (down == -2)
                    {
                        (fx, fy) = (126, 90 + 18 * variant);
                        merged |= Edge.Down;
                    }
                }
                else if (up == -1 && down == -1 && left != -1 && right != -1)
                {
                    if (left == -2 && right == -2)
                    {
                        (fx, fy) = (162 + 18 * variant, 198);
                        merged |= Edge.Left;
                        merged |= Edge.Right;
                    }
                    else if (left == -2)
                    {
                        (fx, fy) = (18 * variant, 252);
                        merged |= Edge.Left;
                    }
                    else if (right == -2)
                    {
                        (fx, fy) = (54 + 18 * variant, 252);
                        merged |= Edge.Right;
                    }
                }
                else if (up == -2 && down == -1 && left == -1 && right == -1)
                {
                    (fx, fy) = (108, 144 + 18 * variant);
                    merged |= Edge.Up;
                }
                else if (up == -1 && down == -2 && left == -1 && right == -1)
                {
                    (fx, fy) = (108, 90 + 18 * variant);
                    merged |= Edge.Down;
                }
                else if (up == -1 && down == -1 && left == -2 && right == -1)
                {
                    (fx, fy) = (18 * variant, 234);
                    merged |= Edge.Left;
                }
                else if (up == -1 && down == -1 && left == -1 && right == -2)
                {
                    (fx, fy) = (54 + 18 * variant, 234);
                    merged |= Edge.Right;
                }
            }
        }
        if (fx < 0 || fy < 0)
        {
            if (grass)
            {
                if (up == -2) connected |= Edge.Up;
                if (down == -2) connected |= Edge.Down;
                if (left == -2) connected |= Edge.Left;
                if (right == -2) connected |= Edge.Right;
                if (upLeft == -2) upLeft = material;
                if (upRight == -2) upRight = material;
                if (downLeft == -2) downLeft = material;
                if (downRight == -2) downRight = material;
            }
            if (connected == AllEdges)
            {
                if (upLeft != material && upRight != material)
                {
                    (fx, fy) = (108 + 18 * variant, 18);
                }
                else if (downLeft != material && downRight != material)
                {
                    (fx, fy) = (108 + 18 * variant, 36);
                }
                else if (upLeft != material && downLeft != material)
                {
                    (fx, fy) = (180, 18 * variant);
                }
                else if (upRight != material && downRight != material)
                {
                    (fx, fy) = (198, 18 * variant);
                }
                else
                {
                    (fx, fy) = (18 + 18 * variant, 18);
                }
            }
            else
            {
                (fx, fy) = connected switch
                {
                    Edge.Down | Edge.Left | Edge.Right => (18 + 18 * variant, 0),
                    Edge.Up | Edge.Left | Edge.Right => (18 + 18 * variant, 36),
                    Edge.Up | Edge.Down | Edge.Right => (0, 18 * variant),
                    Edge.Up | Edge.Down | Edge.Left => (72, 18 * variant),
                    Edge.Down | Edge.Right => (36 * variant, 54),
                    Edge.Down | Edge.Left => (18 + 36 * variant, 54),
                    Edge.Up | Edge.Right => (36 * variant, 72),
                    Edge.Up | Edge.Left => (18 + 36 * variant, 72),
                    Edge.Up | Edge.Down => (90, 18 * variant),
                    Edge.Left | Edge.Right => (108 + 18 * variant, 72),
                    Edge.Down => (108 + 18 * variant, 0),
                    Edge.Up => (108 + 18 * variant, 54),
                    Edge.Right => (162, 18 * variant),
                    Edge.Left => (216, 18 * variant),
                    Edge.None => (162 + 18 * variant, 54),
                    _ => (-1, -1)
                };
            }
        }
        if (fx < 0 || fy < 0) (fx, fy) = (18 + variant * 18, 18);
        return (fx, fy, merged);
    }
}
