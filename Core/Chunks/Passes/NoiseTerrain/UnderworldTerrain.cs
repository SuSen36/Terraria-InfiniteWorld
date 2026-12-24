using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;

internal static class UnderworldTerrain
{
    internal sealed class State
    {
        internal List<(int Depth, int X)>? Openings;
        internal (int Left, int Right)? SpillBounds;
        internal ulong[][] _underworldWetRows = [];
        internal ulong[][]? PendingSettleRows;
        // 仅在一次自下而上的沉降中有效。记录已经横扫过的空段及首个可下落点。
        internal (int Left, int Right, int Spill, bool ClosedSide)[]? FallRows;
        // 同一轮按行从左向右推进。实底或满液支撑的连续液带可原地结算。
        internal (int NextX, int Y, int EndX) _supportedLiquidRun;
        // 只保留上一次完整探查的封闭区间。NextX 为零表示下落后的连续空段。
        internal (int Y, int Left, int Right, int NextX, int LastDry) _closedSpan;
    }

    internal static void SetRegionalLava(this PassLayer inputLayer, (int X, int Y) position, bool lava)
    {
        ref TileSnapshot tile = ref inputLayer.Cell(position.X, position.Y, true);
        if (lava) tile.LiquidType = (ushort)LiquidID.Lava;
        else if (tile.LiquidType == LiquidID.Lava)
            tile.LiquidType = (ushort)LiquidID.Water;
    }

    internal static void RunUnderworldRunner(this PassLayer inputLayer, int x, int y, double strength, int steps, int type, bool addTile = false,
        double speedX = 0, double speedY = 0, bool noYChange = false)
    {
        RegionalTileRunner runner = inputLayer.CreateUnderworldRunner((type, addTile, noYChange));
        runner.Run((x, y), (strength, steps, speedX, speedY), noYChange, ash: type == TileID.Ash);
    }

    internal static RegionalTileRunner CreateUnderworldRunner(this PassLayer inputLayer, (int Type, bool AddTile, bool NoYChange) operation, Func<int, int>? lavaSurface = null)
    {
        (int type, bool addTile, bool noYChange) = operation;
        // 灰烬柱命中后必写，直接借用可写格，避免重复定位和脏位检查。
        bool placeAsh = type == TileID.Ash && addTile;
        return new RegionalTileRunner(inputLayer._settings, inputLayer._random, (col, row, lava) =>
        {
            ref TileSnapshot tile = ref inputLayer.Cell(col, row, placeAsh);
            if (type < 0 && tile.TileType != TileID.Sand && tile.HasTile)
            {
                ref TileSnapshot carved = ref inputLayer.Cell(col, row, true);
                if (lavaSurface != null)
                {
                    bool submerged = row >= lavaSurface(col);
                    carved.LiquidAmount = submerged ? byte.MaxValue : (byte)0;
                    carved.LiquidType = (ushort)(submerged ? LiquidID.Lava : LiquidID.Water);
                }
                else if (type == -2 && (row < inputLayer._region._holeWaterLine || row > inputLayer._region._holeLavaLine))
                {
                    bool hot = row > inputLayer._region._holeLavaLine && (!inputLayer._settings.Remix ||
                        ((row < inputLayer._region._rockLayer - 80 || row > inputLayer._settings.Height - 350) && !inputLayer.OceanDepths(col, row)));
                    carved.LiquidAmount = byte.MaxValue;
                    if (lava || hot) carved.LiquidType = (ushort)LiquidID.Lava;
                    else if (carved.LiquidType == LiquidID.Lava) carved.LiquidType = (ushort)LiquidID.Water;
                    inputLayer.MarkUnderworldLiquid(col, row);
                }
                carved.HasTile = false;
            }
            else if (type >= 0 && (!inputLayer._settings.Drunk || type != 57 || row >= inputLayer._settings.Height - 300))
            {
                bool surface = row < inputLayer._region._worldSurface;
                bool replace = ShiniesPass.CanReplace(tile.TileType, ((ushort)type, surface));
                if (replace || addTile || noYChange && surface)
                {
                    ref TileSnapshot placed = ref (placeAsh ? ref tile : ref inputLayer.Cell(col, row, true));
                    if (replace) placed.TileType = (ushort)type;
                    if (addTile)
                    {
                        placed.HasTile = true;
                        placed.LiquidAmount = 0;
                        if (placed.LiquidType == LiquidID.Lava) placed.LiquidType = (ushort)LiquidID.Water;
                    }
                    if (noYChange && surface) placed.WallType = 2;
                }
            }
        }) { SelectBrushColumn = inputLayer._version == ChunkGenerator.RegionalUnderworldVersion ? inputLayer.SelectEventColumn : null };
    }

    internal static bool OceanDepths(this PassLayer inputLayer, int x, int y)
    {
        bool ocean = false;
        if (y <= (inputLayer._region._worldSurface + inputLayer._region._rockLayer) / 2.0 + 40.0)
        {
            {
                long global = unchecked(inputLayer.RegionOriginX + x);
                BiomeType type = inputLayer.Region.Profile.ClimateAt(global).Type;
                ocean = type is BiomeType.Ocean or BiomeType.Beach;
            }
        }
        return ocean;
    }

    internal static void PlaceFortObject(this PassLayer inputLayer, int x, int y, int type, int style)
    {
        if (type == 19)
        {
            ref TileSnapshot platform = ref inputLayer.Cell(x, y, true);
            // 两处 HellFort 调用在 forced PlaceTile 前都已清空该格。
            if (TileID.Sets.ResetsHalfBrickPlacementAttempt[TileID.Platforms])
            {
                platform.HalfBlock = false;
                platform.FrameX = 0;
            }
            platform.FrameY = (short)(18 * style);
            platform.HasTile = true;
            platform.TileType = TileID.Platforms;
            if (inputLayer._settings.StructureRules.BlocksWaterDrawing(platform.TileType)) inputLayer.SquareWallFrame(x, y);
            UnderworldPass.FrameHellSquare(inputLayer, x, y);
        }
        else UnderworldPass.PlaceHellFortDoor(inputLayer, (x, y), style);
    }

    internal static void SettleWaterAt(this PassLayer inputLayer, int originX, int originY)
    {
        (int originSlot, int originCell) = inputLayer._columnIndex[originX];
        (int originRowSlot, int originRowCell) = inputLayer._rowIndex[originY];
        JungleBlock source = inputLayer._blocks[inputLayer.BufferSlot(originSlot + originRowSlot)] ??= inputLayer.LoadInput(inputLayer._geometry.GetChunkCoord(originX, originY));
        int originIndex = originCell + originRowCell;
        int num3 = source.Tiles[originIndex].LiquidAmount;
        if (num3 == 0) return;
        // 试画可能从只读邻页开始排液，必须先隔离，再取得后续使用的数组引用。
        if (inputLayer.TargetSlot >= 0 && !source.IsTrial)
        {
            inputLayer.Cell(originX, originY, true);
            source = inputLayer._blocks[inputLayer.BufferSlot(originSlot + originRowSlot)]!;
        }
        ref TileSnapshot origin = ref source.Tiles[originIndex];

        // 旧索引可命中干格，确认有液体后才按 Cell 的顺序登记写入。
        inputLayer._cleanupTouched?.Add((originX, originY));
        if (!source.Dirty[originIndex])
        {
            source.Dirty[originIndex] = true;
            source.Modified.Add(originIndex);
        }
        ushort original = origin.LiquidType;
        State sources = inputLayer.LiquidSources;
        (int Left, int Right, int Spill, bool ClosedSide)[]? falls = sources.FallRows;
        if (falls != null)
        {
            falls[originY] = default;
            falls[originY - 1] = default;
        }
        if (sources._supportedLiquidRun.NextX == originX && sources._supportedLiquidRun.Y == originY && originX <= sources._supportedLiquidRun.EndX)
        {
            // 两个调用方都从湿格位图取起点，原地结算不需要再次置位。
            sources._supportedLiquidRun.NextX++;
            inputLayer.MergeUnderworldLiquids(originX, originY, original, source.Tiles, originIndex, originRowCell);
            return;
        }
        sources._supportedLiquidRun = default;
        (int Y, int Left, int Right, int NextX, int LastDry) span = sources._closedSpan;
        sources._closedSpan = default;
        int num = originX;
        int num2 = originY;
        bool flag = original == LiquidID.Honey;
        bool flag2 = original == LiquidID.Shimmer;
        ushort b = original;
        // 原版水的类型位为零。快照用 None 表示无水，非水类型位即使清空液量也要保留。
        origin.LiquidAmount = 0;
        bool flag3 = true;
        int stride = inputLayer._geometry.Height;
        int fallLimit = inputLayer._settings.Height - 5;
        // 生产者只处理自身开口，不能把上次沉降的横向探查结果借给另一个来源。
        bool local = sources.Openings != null;
        int leftLimit = local ? Math.Max(0, originX - inputLayer.Geometry.Width) : 4;
        int rightLimit = local ? Math.Min(inputLayer._settings.Width - 1, originX + inputLayer.Geometry.Width) : inputLayer._settings.Width - 4;
        if (sources.SpillBounds is { } band)
        {
            leftLimit = Math.Max(leftLimit, band.Left);
            rightLimit = Math.Min(rightLimit, band.Right);
        }
        while (true)
        {
            bool firstScan = num2 == originY;
            int belowY = num2 + 1;
            (int fallColumnSlot, int fallColumnCell) = firstScan ? (originSlot, originCell) : inputLayer._columnIndex[num];
            (int Slot, int Cell) belowRow = inputLayer._rowIndex[belowY];
            JungleBlock below = inputLayer._blocks[inputLayer.BufferSlot(fallColumnSlot + belowRow.Slot)] ??=
                inputLayer.LoadInput(inputLayer._geometry.GetChunkCoord(num, belowY));
            ref readonly TileSnapshot belowTile = ref below.Tiles[fallColumnCell + belowRow.Cell];
            bool flag4 = false;
            while (num2 < fallLimit && belowTile.LiquidAmount == 0 && (!belowTile.HasTile || !inputLayer.BlocksMovingLiquid(belowTile)))
            {
                num2++;
                flag4 = true;
                flag3 = false;
                belowY++;
                // 同块内一列连续，只有真正落到下一块时才触发其首次读取。
                belowRow.Cell++;
                if (belowRow.Cell == stride)
                {
                    belowRow = inputLayer._rowIndex[belowY];
                    below = inputLayer._blocks[inputLayer.BufferSlot(fallColumnSlot + belowRow.Slot)] ??=
                        inputLayer.LoadInput(inputLayer._geometry.GetChunkCoord(num, belowY));
                }
                belowTile = ref below.Tiles[fallColumnCell + belowRow.Cell];
            }
            if (flag4 && !flag && !flag2)
            {
                if (inputLayer._settings.Remix)
                {
                    b = (ushort)((num2 > inputLayer._region._holeLavaLine && ((double)num2 < inputLayer._region._rockLayer - 80.0 || num2 > inputLayer._settings.Height - 350) && !inputLayer.OceanDepths(num, num2)) ? LiquidID.Lava : LiquidID.Water);
                }
                else if (num2 > inputLayer._region._holeWaterLine)
                {
                    b = (ushort)LiquidID.Lava;
                }
            }
            // 仅首次横扫前没有补液等中途写入。直落后两侧都被液体挡住，同层则只有左侧如此。
            if (firstScan && span.Y == num2 && num >= span.Left && num <= span.Right &&
                (flag4 ? span.NextX == 0 : span.NextX == originX))
            {
                int rightDry = span.Right;
                if (!flag4)
                {
                    // 同层右侧可穿过液体。下一个起点只会清空自己，右侧的空格上界只会向左移。
                    rightDry = Math.Max(num, span.LastDry);
                    // 整段已经横扫过，沿列主序回退到块边界时才重新定位。
                    while (rightDry > num)
                    {
                        (int slot, int cell) = inputLayer._columnIndex[rightDry];
                        TileSnapshot[] tiles = inputLayer._blocks[inputLayer.BufferSlot(slot + originRowSlot)]!.Tiles;
                        while (cell >= 0 && rightDry > num && tiles[cell + originRowCell].LiquidAmount != 0)
                        {
                            rightDry--;
                            cell -= stride;
                        }
                        if (cell >= 0) break;
                    }
                    span.NextX++;
                }
                // 原顺序为左、右交替递增距离，最后访问的空格最远，等距时右侧在后。
                num = num - span.Left > rightDry - num ? span.Left : rightDry;
                if (num == span.Left) span.Left++;
                else if (flag4) span.Right--;
                span.LastDry = num == rightDry ? rightDry - 1 : rightDry;
                if (span.Left <= span.Right && span.NextX <= span.Right) sources._closedSpan = span;
                break;
            }
            // 真正直落后，两侧都只允许穿过干格。等距先探左侧，未探完的一侧不能越界推断。
            bool recordFall = falls != null && !flag3;
            if (recordFall)
            {
                ref (int Left, int Right, int Spill, bool ClosedSide) run = ref falls![num2];
                if (run.Left > 0 && num >= run.Left && num <= run.Right)
                {
                    if (run.Spill == 0)
                    {
                        num = num - run.Left > run.Right - num ? run.Left : run.Right;
                        break;
                    }
                    bool spillLeft = run.Spill < num;
                    if (run.ClosedSide || (spillLeft ? num - run.Spill <= run.Right - num + 1 : run.Spill - num <= num - run.Left))
                    {
                        num = run.Spill;
                        num2++;
                        continue;
                    }
                }
            }
            int num4 = -1;
            int num5 = 0;
            int landing = num;
            bool flag5 = false;
            bool flag6 = false;
            bool flag7 = false;
            bool supportedRun = flag3 && num2 == originY;
            bool closedCandidate = firstScan && (flag4 || !origin.HasTile);
            int left = num, right = num;
            (int Slot, int Cell) scanRow = inputLayer._rowIndex[num2];
            // 两侧各保留上次探查格正下方的引用。跨块时等到该侧真正推进才读下一块。
            bool sameBlockRow = scanRow.Slot == belowRow.Slot;
            ref readonly TileSnapshot leftSupport = ref belowTile;
            ref readonly TileSnapshot rightSupport = ref belowTile;
            // 横扫只往下一行补液。左侧只放行空格，右侧沿用上次向右探查的结果。
            bool centerEmpty = firstScan || flag4 || inputLayer.Cell(num, num2).LiquidAmount == 0;
            bool rightEmpty = true;
            while (true)
            {
                int probeX = num + num5 * num4;
                bool empty = num5 == 0 ? centerEmpty : num4 == -1 || rightEmpty;
                ref readonly TileSnapshot support = ref (num4 == -1 ? ref leftSupport : ref rightSupport);
                if (!sameBlockRow && num5 != 0) support = ref inputLayer.Cell(probeX, belowY);
                if (empty) landing = probeX;
                if (num4 == -1 && probeX <= leftLimit)
                {
                    flag6 = true;
                }
                else if (num4 == 1 && probeX >= rightLimit)
                {
                    flag5 = true;
                }
                byte supportAmount = support.LiquidAmount;
                // 空支撑格若允许下落，下面的下落分支会先退出，不能发布本段。
                // 走到两侧封闭时，无液体的实底与满液底一样不接收后续液体。
                if (supportAmount is > 0 and < byte.MaxValue)
                {
                    recordFall = false;
                    closedCandidate = false;
                    supportedRun = false;
                    if (support.LiquidType == b)
                    {
                        if (falls != null) falls[belowY] = falls[num2] = default;
                        int transfer = Math.Min(byte.MaxValue - supportAmount, num3);
                        inputLayer.Cell(probeX, belowY, true).LiquidAmount += (byte)transfer;
                        num3 -= transfer;
                        if (num3 == 0) break;
                    }
                }
                else if (probeX < originX || (probeX > originX && empty)) supportedRun = false;
                // 中心正下方已由直落循环判定，换向时只需重读可能刚补过的液量。
                if (num5 != 0 && num2 < fallLimit && supportAmount == 0 && (!support.HasTile || !inputLayer.BlocksMovingLiquid(support)))
                {
                    if (recordFall)
                    {
                        // 左侧先找到出口时，右侧只查到距离 d-1。右侧先找到时左侧已查到 d。
                        if (num4 < 0) falls![num2] = (probeX + 1, flag5 ? right : num + num5 - 1, probeX, flag5);
                        else falls![num2] = (flag6 ? left : num - num5, probeX - 1, probeX, flag6);
                    }
                    flag7 = true;
                    break;
                }
                int nextX = (num4 < 0 ? flag6 : flag5) ? probeX : probeX + num4;
                (int nextSlot, int nextCell) = inputLayer._columnIndex[nextX];
                JungleBlock next = inputLayer._blocks[inputLayer.BufferSlot(nextSlot + scanRow.Slot)] ??=
                    inputLayer.LoadInput(inputLayer._geometry.GetChunkCoord(nextX, num2));
                int nextIndex = nextCell + scanRow.Cell;
                ref readonly TileSnapshot tile3 = ref next.Tiles[nextIndex];
                bool nextEmpty = tile3.LiquidAmount == 0;
                bool blocked = (!nextEmpty && (!flag3 || num4 != 1)) || (tile3.HasTile && inputLayer.BlocksMovingLiquid(tile3));
                if (num4 == -1)
                {
                    flag6 |= blocked;
                    if (flag6) left = probeX;
                    else if (sameBlockRow) leftSupport = ref next.Tiles[nextIndex + 1];
                }
                else
                {
                    flag5 |= blocked;
                    if (flag5) right = probeX;
                    else if (sameBlockRow) rightSupport = ref next.Tiles[nextIndex + 1];
                    rightEmpty = nextEmpty;
                }
                if (flag6 && flag5)
                {
                    if (recordFall && right > left) falls![num2] = (left, right, 0, true);
                    // 起点暂时清空，其余格均非空。下一格左侧会被恢复的起点挡住。
                    if (!local && supportedRun && probeX > originX)
                        sources._supportedLiquidRun = (originX + 1, originY, probeX);
                    else if (!local && closedCandidate && right > left)
                    {
                        // 左侧全空，直落时右侧也全空。填掉端点后，已读的外侧阻挡仍然有效。
                        int lastDry = landing == left ? right : landing - 1;
                        if (landing == left) left++;
                        else if (flag4) right--;
                        if (flag4 || originX < right)
                            sources._closedSpan = (num2, left, right, flag4 ? 0 : originX + 1, lastDry);
                    }
                    break;
                }
                // 右侧探完才增加距离，右侧封闭后则每次只推进左侧。
                if (num4 == 1 || flag5) num5++;
                num4 = flag5 ? -1 : flag6 ? 1 : -num4;
            }
            num = landing;
            if (num3 == 0 || !flag7)
            {
                break;
            }
            num2++;
        }
        bool atOrigin = num == originX && num2 == originY;
        ref TileSnapshot settled = ref (atOrigin && inputLayer._cleanupTouched == null
            ? ref origin : ref inputLayer.Cell(num, num2, true));
        settled.LiquidAmount = (byte)num3;
        settled.LiquidType = b;
        if (settled.LiquidAmount > 0)
        {
            if (!atOrigin)
            {
                if (falls != null)
                {
                    ref (int Left, int Right, int Spill, bool ClosedSide) run = ref falls[num2];
                    if (run.Spill != 0 || run.Left == run.Right) run = default;
                    else if (num == run.Left) run.Left++;
                    else if (num == run.Right) run.Right--;
                    else if (num > run.Left && num < run.Right) run = default;
                    ref (int Left, int Right, int Spill, bool ClosedSide) above = ref falls[num2 - 1];
                    if (above.Spill == num || num >= above.Left && num <= above.Right) above = default;
                }
                if (!local) inputLayer.MarkUnderworldLiquid(num, num2);
                (originSlot, originCell) = inputLayer._columnIndex[num];
                (originRowSlot, originRowCell) = inputLayer._rowIndex[num2];
                source = inputLayer._blocks[inputLayer.BufferSlot(originSlot + originRowSlot)]!;
                originIndex = originCell + originRowCell;
            }
            if (!local || num >= 2 && num < inputLayer._settings.Width - 2 && num2 >= 2)
                inputLayer.MergeUnderworldLiquids(num, num2, original, source.Tiles, originIndex, originRowCell);
        }

    }

    internal static bool BlocksQuickWater(in TileSnapshot tile) => tile.HasTile && !tile.Inactive &&
        tile.TileType is not (138 or 484 or 546) && SolidGenerationMaterial(tile.TileType);

    internal static void MarkUnderworldLiquid(this PassLayer inputLayer, int x, int y)
    {
        if (inputLayer.LiquidQueue.WetColumns is { } columns)
        {
            if (columns[x] == null) inputLayer.LiquidQueue.SandDrainColumns?.Add(x);
            ulong[] words = columns[x] ??= new ulong[(inputLayer._settings.Height + 63) / 64];
            words[y / 64] |= 1UL << (y & 63);
        }
        else
        {
            ulong[] row = inputLayer.LiquidSources._underworldWetRows[y] ??= new ulong[(inputLayer._settings.Width + 63) / 64];
            row[x / 64] |= 1UL << (x & 63);
        }
    }

    internal static void IndexUnderworldLiquidSources(this PassLayer inputLayer)
    {
        int firstVersion = ChunkGenerator.RegionalMarbleVersion;
        if (inputLayer._version == ChunkGenerator.RegionalSettleLiquidsVersion &&
            inputLayer.Region[ChunkGenerator.RegionalUnderworldVersion]?.LiquidSources is { PendingSettleRows: { } prefix } sources)
        {
            inputLayer.LiquidSources._underworldWetRows = prefix;
            sources.PendingSettleRows = null;
            firstVersion = ChunkGenerator.RegionalUnderworldVersion;
        }
        else
        {
            if (inputLayer.LiquidQueue.WetColumns == null) inputLayer.LiquidSources._underworldWetRows = new ulong[inputLayer._settings.Height][];
            // 洞穴的两位命中记录中，只有高位为一的 Water/Lava 会注入液体。
            foreach (HoleReplay mask in new[] { inputLayer._region._smallHoles.Value, inputLayer._region._dirtLayerCaves.Value, inputLayer._region._rockLayerCaves.Value })
            {
                for (int x = 0; x < mask.Length; x++)
                {
                    if (mask[x] is not byte[] column) continue;
                    for (int i = 0; i < column.Length; i++)
                    {
                        for (uint wet = (uint)(column[i] & 0xaa); wet != 0; wet &= wet - 1)
                            inputLayer.MarkUnderworldLiquid(x, i * 4 + BitOperations.TrailingZeroCount(wet) / 2);
                    }
                }
            }
            foreach (IGrouping<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>> owner in inputLayer._region._surfaceCaves.Value)
                foreach (((int x, int y), SurfaceCut cut) in owner)
                    if (cut == SurfaceCut.WetTunnel) inputLayer.MarkUnderworldLiquid(x, y);

            foreach ((ChunkCoord key, JunglePass.JungleField.Page block) in inputLayer._region.Jungle.Frozen)
            {
                int left = checked((int)inputLayer._geometry.GetChunkStartX(key));
                int top = inputLayer._geometry.GetChunkStartY(key);
                for (int word = 0; word < block.Written.Length; word++)
                for (ulong bits = block.Written[word]; bits != 0; bits &= bits - 1)
                {
                    int index = word * 64 + BitOperations.TrailingZeroCount(bits);
                    if (block.Palette[block.Indices[index]].LiquidAmount != 0)
                        inputLayer.MarkUnderworldLiquid(left + index / inputLayer._geometry.Height, top + index % inputLayer._geometry.Height);
                }
            }
            MarkChanges(inputLayer._region._desert!);
            MarkChanges(inputLayer._region._islands!);
            MarkChanges(inputLayer._region._mushrooms!);
        }
        foreach (PassLayer prior in inputLayer._region.PublishedLayers)
        {
            if (prior._version >= inputLayer._version) break;
            // Shinies 只改矿石类型，保留的液体坐标已由更早的输入标记。
            // 此处无需物化矿石 owner；真实读块仍由历史前态入口重放矿石。
            if (prior._version < firstVersion || prior._version == ChunkGenerator.RegionalShiniesVersion) continue;
            // 未投影的湿草列仅提交可能的水位，实际取水时由所属块复核。
            if (prior._version == ChunkGenerator.RegionalWetJungleVersion)
                prior.VisitCandidates(inputLayer.MarkUnderworldLiquid);
            else if (prior._version is ChunkGenerator.RegionalShimmerVersion or ChunkGenerator.RegionalHivesVersion)
            {
                // 候选包围盒不能进入永久湿列，否则本轮落下的水会被当作原始来源再分配。
                if (inputLayer.LiquidQueue.WetColumns != null && !prior.PendingLiquidBounds.IsEmpty)
                {
                    inputLayer.LiquidQueue.PendingWetSites ??= new();
                    inputLayer.LiquidQueue.PendingWetSites.Add(prior);
                    continue;
                }
                prior.VisitCandidates(inputLayer.MarkUnderworldLiquid, wetOnly: true);
            }
            MarkChanges(prior);
        }

        void MarkChanges(RegionalTileField field)
        {
            int stride = inputLayer._geometry.Height;
            foreach ((ChunkCoord key, (int Index, TileSnapshot Tile)[] edits) in field.Changes)
            {
                int left = checked((int)inputLayer._geometry.GetChunkStartX(key));
                int top = inputLayer._geometry.GetChunkStartY(key);
                for (int i = 0; i < edits.Length; i++)
                {
                    if (edits[i].Tile.LiquidAmount == 0) continue;
                    int index = edits[i].Index;
                    inputLayer.MarkUnderworldLiquid(left + index / stride, top + index % stride);
                }
            }
        }
    }

    internal static void SettleUnderworldLiquid(this PassLayer inputLayer)
    {
        inputLayer.LiquidSources._supportedLiquidRun = default;
        inputLayer.LiquidSources._closedSpan = default;
        inputLayer.LiquidSources.FallRows = new (int, int, int, bool)[inputLayer._settings.Height];
        // 初始前缀执行 Underworld 时 gen 为真、generatingWorld 为假；只执行 QuickWater 的沉降与接触反应。
        for (int y = inputLayer._settings.Height - 3; y >= 3; y--)
        {
            if (inputLayer.LiquidSources._underworldWetRows[y] is not ulong[] row) continue;
            for (int word = 0; word < row.Length; word++)
            {
                ulong remaining = ulong.MaxValue;
                ulong pending = row[word];
                while (pending != 0)
                {
                    int bit = BitOperations.TrailingZeroCount(pending);
                    int x = word * 64 + bit;
                    remaining = (ulong.MaxValue - 1) << bit;
                    if (x >= 4 && x < inputLayer._settings.Width - 4)
                    {
                        if (inputLayer.PlanningEvents)
                        {
                            inputLayer.SelectEventColumn(x);
                            inputLayer.LiquidSources.SpillBounds = (x - inputLayer.Geometry.Width, x + inputLayer.Geometry.Width);
                        }
                        inputLayer.SettleWaterAt(x, y);
                    }
                    // 沉降可在本字右侧新增液格，下一轮必须重读。
                    pending = row[word] & remaining;
                }
            }
        }
        inputLayer.LiquidSources.FallRows = null;
        if (inputLayer.PlanningEvents) inputLayer.LiquidSources.SpillBounds = null;
    }

    internal static readonly (int X, int Y)[] LiquidNeighbors = [(-1,0),(1,0),(0,-1),(0,1)];

    internal static readonly ushort[] ReactiveLiquids = [(ushort)LiquidID.Lava,(ushort)LiquidID.Honey,(ushort)LiquidID.Shimmer];

    private static void MergeUnderworldLiquids(this PassLayer inputLayer, int x, int y, ushort original,
        TileSnapshot[] tiles, int index, int rowCell)
    {
        int stride = inputLayer._geometry.Height;
        bool interior = rowCell > 0 && rowCell + 1 < stride && index >= stride && index + stride < tiles.Length;
        bool mixed;
        if (interior)
        {
            ref readonly TileSnapshot left = ref tiles[index - stride];
            ref readonly TileSnapshot right = ref tiles[index + stride];
            ref readonly TileSnapshot above = ref tiles[index - 1];
            ref readonly TileSnapshot below = ref tiles[index + 1];
            mixed = left.LiquidAmount != 0 && left.LiquidType != original ||
                right.LiquidAmount != 0 && right.LiquidType != original ||
                above.LiquidAmount != 0 && above.LiquidType != original ||
                below.LiquidAmount != 0 && below.LiquidType != original;
        }
        else
        {
            // 边界仍按左、右、上、下短路，不能提前加载邻块。
            mixed = false;
            foreach ((int dx, int dy) in LiquidNeighbors)
            {
                ref readonly TileSnapshot neighbor = ref inputLayer.Cell(x + dx, y + dy);
                if (neighbor.LiquidAmount == 0 || neighbor.LiquidType == original) continue;
                mixed = true;
                break;
            }
        }
        if (mixed)
        {
            // 发生反应后，后续种类必须重新读取已变化的邻格。
            State sources = inputLayer.LiquidSources;
            sources._supportedLiquidRun = default;
            sources._closedSpan = default;
            if (sources.FallRows != null) Array.Clear(sources.FallRows);
            foreach (ushort kind in ReactiveLiquids)
            {
                bool atCenter = original == kind;
                foreach ((int dx, int dy) in LiquidNeighbors)
                {
                    ref readonly TileSnapshot neighbor = ref (interior
                        ? ref tiles[index + dx * stride + dy] : ref inputLayer.Cell(x + dx, y + dy));
                    if (neighbor.LiquidAmount == 0 || (neighbor.LiquidType == kind) == atCenter) continue;
                    inputLayer.MergeUnderworldAt(atCenter ? (x, y) : (x + dx, y + dy), kind);
                    break;
                }
            }
        }
    }

    internal static void MergeUnderworldAt(this PassLayer inputLayer, (int X, int Y) center, ushort kind)
    {
        (int x, int y) = center;
        if (inputLayer.LiquidQueue._settleCapacity != 0 && kind == LiquidID.Lava && inputLayer._settings.GeneratingWorld && !inputLayer._settings.Remix)
            inputLayer.ApplySettleDesertLava(x, y);
        TileSnapshot source = inputLayer.Cell(x, y);
        if (!source.HalfBlock && source.Slope == 0 && (inputLayer._version is ChunkGenerator.RegionalSpreadingGrassVersion or ChunkGenerator.RegionalSettleLiquidsAgainVersion ? inputLayer.BlocksMovingLiquid(source) : BlocksQuickWater(source))) return;
        int volume = 0;
        ushort other = (ushort)LiquidID.Water;
        for (int i = 0; i < 3; i++)
        {
            (int dx, int dy) = LiquidNeighbors[i];
            ref readonly TileSnapshot next = ref inputLayer.Cell(x + dx, y + dy);
            if (next.LiquidType == kind) continue;
            if ((int)next.LiquidType > (int)other) other = next.LiquidType;
            volume += next.LiquidAmount;
            if (next.LiquidAmount > 0)
            {
                ref TileSnapshot drained = ref inputLayer.Cell(x + dx, y + dy, true);
                drained.LiquidAmount = 0;
                inputLayer.LiquidSources.Openings?.Add((1 - y - dy, x + dx));
            }
        }
        bool below = volume == 0;
        if (below)
        {
            TileSnapshot lower = inputLayer.Cell(x, y + 1);
            if (lower.LiquidAmount == 0 || lower.LiquidType == kind) return;
            bool underContainer = source.HasTile && TileID.Sets.IsAContainer[source.TileType] && !TileID.Sets.IsAContainer[lower.TileType];
            // LiquidCheck 只在向下反应且上格不是水时额外切除可割图格。
            if (lower.HasTile && (kind != LiquidID.Water && inputLayer._settings.DecorationRules.CuttableTiles[lower.TileType] ||
                inputLayer._settings.DecorationRules.ObsidianKill[lower.TileType])) inputLayer.BreakLiquidContactTile(x, y + 1);
            if (inputLayer.Cell(x, y + 1).HasTile && !underContainer) return;
            other = lower.LiquidType;
            volume = source.LiquidAmount;
            ref TileSnapshot upper = ref inputLayer.Cell(x, y, true);
            upper.LiquidAmount = 0;
            inputLayer.LiquidSources.Openings?.Add((1 - y, x));
            if (volume < 24 || upper.LiquidType == kind) upper.LiquidType = (ushort)LiquidID.Water;
            y++;
        }
        if (volume < 24) return;
        if (!below && source.HasTile && inputLayer._settings.DecorationRules.ObsidianKill[source.TileType]) inputLayer.BreakLiquidContactTile(x, y);
        ref TileSnapshot tile = ref inputLayer.Cell(x, y);
        if (!below && tile.HasTile) return;
        inputLayer.Cell(x, y, true);
        tile.LiquidAmount = 0;
        if (!below && tile.LiquidType == kind) tile.LiquidType = (ushort)LiquidID.Water;
        // 下方反应只清量，PlaceTile 保留下格液体类型，包括零容量的熔岩位。
        if (tile.HasTile && tile.TileType == 488)
        {
            inputLayer.FrameUnderworldReaction(x, y);
            return;
        }
        if (!tile.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(tile.TileType))
        {
            tile.HalfBlock = false;
            tile.FrameX = tile.FrameY = 0;
        }
        tile.HasTile = true;
        tile.TileType = (ushort)(kind == LiquidID.Shimmer || other == LiquidID.Shimmer ? 659 :
            kind == LiquidID.Honey || other == LiquidID.Honey ? (kind == LiquidID.Lava || other == LiquidID.Lava ? 230 : 229) : 56);
        // PlaceTile 成功时先 SquareTileFrame，LiquidCheck 随后独立再调用一次。
        inputLayer.FrameUnderworldReaction(x, y);
        inputLayer.FrameUnderworldReaction(x, y);
    }

    internal static void FrameUnderworldReaction(this PassLayer inputLayer, int x, int y)
    {
        if (inputLayer._version == ChunkGenerator.RegionalSmoothWorldVersion)
        {
            for (int col = x - 1; col <= x + 1; col++)
                for (int row = y - 1; row <= y + 1; row++) inputLayer.SmoothFrame(col, row, col == x && row == y);
            return;
        }
        if (inputLayer._version == ChunkGenerator.RegionalSettleLiquidsAgainVersion)
        {
            inputLayer.FrameDecorationSquare(x, y);
            return;
        }
        for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
            {
                if (col <= 5 || col >= inputLayer._settings.Width - 5 || row <= 5 || row >= inputLayer._settings.Height - 5) continue;
                TileSnapshot tile = inputLayer.Cell(col, row);
                if (tile.HasTile && col == x && row == y && !inputLayer._settings.StructureRules.IsFrameImportant(tile.TileType))
                    inputLayer.Cell(col, row, true).TileFrameNumber = (byte)inputLayer._random.Next(0, 3);
                inputLayer.FrameLiquidNeighbor(col, row);
            }
    }

    internal static void FrameLiquidNeighbor(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot tile = inputLayer.Cell(x, y);
        ushort type = tile.TileType;
        if (!tile.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(type) ||
            type is TileID.Stalactite or TileID.LargePiles2 or TileID.RollingCactus or TileID.AntlionLarva)
        {
            inputLayer.Frame(x, y, frameLiquidReaction: true);
        }
        else
        {
            // TileFrame 先唤醒液体，再按物件类型校验支撑。物件的图集帧不能按地形连接重算。
            if (tile.LiquidAmount != 0 && !tile.CheckingLiquid && !inputLayer.BlocksMovingLiquid(tile) && inputLayer.LiquidCount < ActiveLiquidLimit + BufferedLiquidLimit)
                inputLayer.QueueFrameLiquid(x, y);
            if (type == TileID.Torches || inputLayer._settings.StructureRules.IsPlatform(type)) UnderworldPass.FrameHellNeighbor(inputLayer, x, y, 0);
            else if (type == TileID.ClosedDoor) inputLayer.FrameSettleDoor(x, y);
            else if (type == TileID.Pots) inputLayer.CheckPlantPlacementPot(x, y);
            else if (type is TileID.Plants or TileID.CorruptPlants or TileID.JunglePlants or TileID.MushroomPlants or
                TileID.Plants2 or TileID.JunglePlants2 or TileID.HallowedPlants or TileID.HallowedPlants2 or
                TileID.CrimsonPlants or TileID.PlantDetritus or TileID.AshPlants) inputLayer.FrameSettlePlant(x, y, tile);
            else if (inputLayer._lateSolid.Length != 0 && type is TileID.Tables or TileID.Chairs or TileID.Heart or TileID.ManaCrystal or
                TileID.Statues or TileID.PressurePlates or TileID.LargePiles or TileID.Painting3X3 or TileID.GemLocks) inputLayer.FramePileObject(x, y);
            else inputLayer.FrameDecorationTile(x, y);
        }
    }

    internal static void CheckUnderworldDesertObject(this PassLayer inputLayer, int x, int y)
    {
        if (inputLayer._version == ChunkGenerator.RegionalFinalCleanupVersion && (inputLayer._checkingDecoration || inputLayer._destroyingPile)) return;
        bool smoothWorld = inputLayer._version == ChunkGenerator.RegionalSmoothWorldVersion;
        if (smoothWorld && inputLayer._destroyObject) return;
        TileSnapshot tile = inputLayer.Cell(x, y);
        ushort type = tile.TileType;
        int left = x - tile.FrameX % 36 / 18, top = y - tile.FrameY % 36 / 18;
        int style = tile.FrameX / 36;
        bool invalid = false, supported = false;
        for (int col = left; !inputLayer._breakingUnderworldDecoration && col < left + 2; col++)
        {
            TileSnapshot floor = inputLayer.Cell(col, top + 2);
            bool solid = floor.HasTile && !floor.Inactive && !floor.HalfBlock && BlocksQuickWater(floor);
            if (type == TileID.RollingCactus)
            {
                bool supportsCactus = solid && floor.Slope is not (1 or 2);
                supported |= supportsCactus;
            }
            else invalid |= !solid || floor.Slope != 0;
            for (int row = top; row < top + 2; row++)
            {
                TileSnapshot part = inputLayer.Cell(col, row);
                invalid |= !part.HasTile || part.TileType != type || part.FrameX != style * 36 + (col - left) * 18 || part.FrameY != (row - top) * 18;
            }
        }
        if (!inputLayer._breakingUnderworldDecoration && (invalid || type == TileID.RollingCactus && !supported))
        {
            bool wasDestroyingObject = inputLayer._destroyObject;
            inputLayer._destroyObject = true;
            inputLayer._breakingUnderworldDecoration = true;
            for (int col = left; col < left + 2; col++)
                for (int row = top; row < top + 2; row++)
                    if (inputLayer.Cell(col, row).HasTile && inputLayer.Cell(col, row).TileType == type) inputLayer.BreakLiquidContactTile(col, row);
            inputLayer._breakingUnderworldDecoration = false;
            inputLayer._destroyObject = wasDestroyingObject;
            for (int col = left - 1; col <= left + 2; col++)
                for (int row = top - 1; row <= top + 2; row++)
                {
                    if (smoothWorld) inputLayer.SmoothFrame(col, row);
                    else if (inputLayer._version is >= ChunkGenerator.RegionalVinesVersion and <= ChunkGenerator.RegionalSettleLiquidsAgainVersion) inputLayer.FrameDecorationTile(col, row);
                    else if (col > 5 && col < inputLayer._settings.Width - 5 && row > 5 && row < inputLayer._settings.Height - 5) inputLayer.FrameLiquidNeighbor(col, row);
                }
        }
    }

    internal static void BreakLiquidContactTile(this PassLayer inputLayer, int x, int y)
    {
        ref TileSnapshot tile = ref inputLayer.Cell(x, y);
        ushort type = tile.TileType;
        TileSnapshot below = inputLayer.Cell(x, y + 1);
        bool blocked = !tile.HasTile || below is { HasTile: true, TileType: TileID.ClosedDoor, FrameY: >= 594 and <= 646, FrameX: < 54 };
        // CheckTileBreakability 对非实心、非顶面物件只检查下方锁门。混合反应的类型筛选在 LiquidCheck 调用点完成。
        if (!blocked && (inputLayer.BlocksMovingLiquid(tile) || inputLayer._settings.StructureRules.IsSolidTop(type)))
        {
            TileSnapshot above = inputLayer.Cell(x, y - 1);
            ushort support = above.TileType;
            bool protectedTop = type != support && (TileID.Sets.PreventsTileRemovalIfOnTopOfIt[support] || support == TileID.Hellforge);
            if (TileID.Sets.IsATreeTrunk[support])
                protectedTop &= !(above.FrameX == 66 && above.FrameY is >= 0 and <= 44 || above.FrameX == 88 && above.FrameY is >= 66 and <= 110 || above.FrameY >= 198);
            else if (support == TileID.PalmTree) protectedTop &= above.FrameX is 66 or 220;
            else if (support == TileID.Cactus && type != support) protectedTop = above.FrameX / 18 is 0 or 1 or 4 or 5;
            blocked = above.HasTile && (protectedTop || TileID.Sets.IsAContainer[support] && !TileID.Sets.IsAContainer[type] ||
                above is { TileType: TileID.ClosedDoor, FrameY: >= 594 and <= 646, FrameX: < 54 } ||
                tile is { TileType: TileID.ClosedDoor, FrameY: >= 594 and <= 646, FrameX: < 54 });
        }
        if (!blocked && inputLayer._version is >= ChunkGenerator.RegionalVinesVersion and <= ChunkGenerator.RegionalSettleLiquidsAgainVersion)
            inputLayer.KillDecorationTile(x, y);
        else if (!blocked)
        {
            if (type == TileID.Cobweb && tile.WallType == WallID.SpiderUnsafe) inputLayer._random.Next(4);
            inputLayer.Cell(x, y, true);
            tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
            tile.FrameX = tile.FrameY = -1;
            if (inputLayer._settings.StructureRules.BlocksWaterDrawing(type)) inputLayer.SquareWallFrame(x, y);
            tile.TileType = tile.TileColor = tile.TileFrameNumber = 0;
            inputLayer.FrameUnderworldReaction(x, y);
        }
    }
}
