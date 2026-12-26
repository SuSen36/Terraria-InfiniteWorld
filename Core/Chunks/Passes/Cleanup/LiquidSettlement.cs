using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;

internal static class LiquidSettlement
{
    internal const int SandDrainTop = 100;
    private const int SandDrainMargin = 400;
    internal sealed class State
    {
        internal ulong[][] _settleColumns = [];
        internal List<int>? SandDrainColumns;
        internal List<PassLayer>? PendingWetSites;
        internal ulong[][]? WetColumns;
        internal ulong[]? IceColumns;
        internal readonly List<(int Left, int Right)> IceRuns = new();
        internal int IceRadius;
        internal int NextWetVersion;
        internal List<(int X, int Y, int Kill)>? _settleActive;
        internal List<(int X, int Y)>? _settleBuffer;
        internal ushort _settleCrackedType;
        internal int _settleCapacity;
    }

    internal static (List<(int X, int Y, int Kill)> Active, List<(int X, int Y)> Buffer, int Capacity) BeginSettlement(this PassLayer inputLayer)
    {
        bool generatingWorld = inputLayer._settings.WorldGenActive && inputLayer._settings.GeneratingWorld;
        Point? center = generatingWorld
            ? inputLayer._region[ChunkGenerator.RegionalShimmerVersion]?.ShimmerCenter ?? throw new InvalidOperationException("Settle Liquids requires the generated Shimmer center.")
            : null;
        inputLayer.LiquidQueue._settleCrackedType = inputLayer._region[ChunkGenerator.RegionalDungeonVersion]?.Dungeon?.CrackedType ?? throw new InvalidOperationException("Settle Liquids requires the generated Dungeon state.");
        inputLayer.LiquidQueue._settleCapacity = inputLayer._settings.ReducedMaxLiquids ? 5000 : ActiveLiquidLimit + 1;
        if (inputLayer._version == ChunkGenerator.RegionalSettleLiquidsAgainVersion)
        {
            inputLayer._latePassSolid![10] = inputLayer._latePassSolid[138] = inputLayer._latePassSolid[190] = inputLayer._latePassSolid[191] = inputLayer._latePassSolid[192] = inputLayer._latePassSolid[484] = inputLayer._latePassSolid[546] = false;
            inputLayer._latePassSolid[379] = true;
            LatePassIndex latePass = inputLayer._region._latePassIndex!;
            inputLayer.LiquidSources._underworldWetRows = latePass.LiquidRows ?? throw new InvalidOperationException("Missing post-Larva liquid index.");
        }
        else
        {
            inputLayer.IndexUnderworldLiquidSources();
            // WaterCheck也清理已经干涸的旧队列格。旧顺序在第一次WaterCheck时被丢弃。
            if (inputLayer._settings.DontStarve)
                foreach (IGrouping<ChunkCoord, (int X, int Y, bool Buffered, int Order)> group in inputLayer._region._waveEffects.Value.Water)
                    foreach ((int x, int y, _, _) in group) inputLayer.MarkUnderworldLiquid(x, y);
            foreach (IGrouping<ChunkCoord, (int X, int Y, int Order)> group in inputLayer._region.Jungle.Queues)
                foreach ((int x, int y, _) in group) inputLayer.MarkUnderworldLiquid(x, y);
            foreach (PassLayer stage in inputLayer._region.PublishedLayers)
                if (stage._version < inputLayer._version)
                foreach (List<(int X, int Y, int Order)> queue in stage.Water.Values)
                    foreach ((int x, int y, _) in queue) inputLayer.MarkUnderworldLiquid(x, y);
        }

        if (center.HasValue) inputLayer.ClearSettleShimmerWater(center.Value);
        foreach ((int x, int y) in inputLayer.IndexedSettleRows((3, inputLayer._settings.Height - 3), (4, inputLayer._settings.Width - 5)))
            inputLayer.SettleWaterAt(x, y);
        if (center.HasValue) inputLayer.ClearSettleShimmerWater(center.Value);

        inputLayer.LiquidQueue._settleColumns = new ulong[inputLayer._settings.Width][];
        foreach ((int x, int y) in inputLayer.IndexedSettleRows((0, inputLayer._settings.Height - 1), (0, inputLayer._settings.Width - 1)))
        {
            ref TileSnapshot tile = ref inputLayer.Cell(x, y);
            if (tile.LiquidAmount > 0 || tile.CheckingLiquid) inputLayer.IndexSettleColumn(x, y);
        }
        // QuickWater的帧更新已发出AddWater；只有进入活动队列的格在入队时清除SkipLiquid。
        foreach (List<(int X, int Y, int Order)> queue in inputLayer.Water.Values)
        {
            foreach ((int x, int y, int order) in queue)
            {
                if (order < inputLayer.LiquidQueue._settleCapacity - 1 && inputLayer.Cell(x, y).SkipLiquid) inputLayer.Cell(x, y, true).SkipLiquid = false;
                inputLayer.IndexSettleColumn(x, y);
            }
        }
        if (inputLayer._version == ChunkGenerator.RegionalSettleLiquidsAgainVersion) inputLayer._region._latePassIndex!.LiquidRows = null;
        inputLayer.LiquidSources._underworldWetRows = [];
        inputLayer.LiquidQueue._settleActive = new();
        inputLayer.LiquidQueue._settleBuffer = new();
        return (inputLayer.LiquidQueue._settleActive, inputLayer.LiquidQueue._settleBuffer, inputLayer.LiquidQueue._settleCapacity);
    }

    internal static void FinishSettlement(this PassLayer inputLayer)
    {
        for (int i = 0; i < inputLayer.LiquidQueue._settleActive.Count + inputLayer.LiquidQueue._settleBuffer.Count; i++)
        {
            (int x, int y) = i < inputLayer.LiquidQueue._settleActive.Count ? (inputLayer.LiquidQueue._settleActive[i].X, inputLayer.LiquidQueue._settleActive[i].Y) : inputLayer.LiquidQueue._settleBuffer[i - inputLayer.LiquidQueue._settleActive.Count];
            ChunkCoord key = inputLayer._geometry.GetChunkCoord(x, y);
            if (!inputLayer.Water.TryGetValue(key, out List<(int X, int Y, int Order)>? queue)) inputLayer.Water.Add(key, queue = new());
            int order = i < inputLayer.LiquidQueue._settleActive.Count ? i : ActiveLiquidLimit + i - inputLayer.LiquidQueue._settleActive.Count;
            queue.Add((x, y, order));
        }
        inputLayer.LiquidCount = inputLayer.LiquidQueue._settleActive.Count + inputLayer.LiquidQueue._settleBuffer.Count;
        if (inputLayer._version == ChunkGenerator.RegionalSettleLiquidsVersion)
        {
            // 湿格按列升序遍历，每列只保留第一次命中，仍逐格清除结算后已干的标记。
            List<int> columns = new();
            int lastColumn = -1;
            int lastFloorExclusive = inputLayer._region._worldSurface - 1;
            foreach ((int x, int y) in new SettleColumnCells(inputLayer.LiquidQueue._settleColumns))
            {
                if (inputLayer.Cell(x, y).LiquidAmount == 0)
                {
                    inputLayer.LiquidQueue._settleColumns[x][y / 64] &= ~(1UL << (y & 63));
                    continue;
                }
                if (x == lastColumn || x < SandDrainMargin || x >= inputLayer._settings.Width - SandDrainMargin ||
                    y < SandDrainTop || y + 1L >= lastFloorExclusive) continue;
                columns.Add(x);
                lastColumn = x;
            }
            inputLayer.LiquidQueue.SandDrainColumns = columns;
            inputLayer.LiquidQueue.WetColumns = inputLayer.LiquidQueue._settleColumns;
            inputLayer.LiquidQueue.NextWetVersion = inputLayer._version + 1;
        }
        inputLayer.LiquidQueue._settleColumns = [];
        inputLayer.LiquidQueue._settleActive = null;
        inputLayer.LiquidQueue._settleBuffer = null;
    }

    internal static void ReleaseUnsupportedLiquids(this PassLayer input)
    {
        int height = input.Region.Settings.Height;
        // 削块和开挖会撤掉上一格的支撑。只检查当前生产者写过的格与其竖直邻格，
        // 在冻结写集前沿原液柱向上推进。下落产生的改动与本次开挖一起发布。
        List<(int Depth, int X)>? openings = null;
        int strideY = input.Geometry.Height;
        // 上下格可能首次借入其它块，新增的只读槽不属于本次写集。
        bool trial = input.TargetSlot >= 0;
        bool ordered = input.PlanningEvents;
        // 固定起始页数，跨页检查可能借入新的只读页。先收集全部开口，再按深度推进。
        int count = ordered ? input.EventOwners.Count : trial ? input._blocks.Length : input.LoadedSlots.Count;
        (int rx, int ry) = input.SourceRadius.GetValueOrDefault();
        int stride = 2 * ry + 1;
        for (int i = 0; i < count; i++)
        {
            ChunkCoord owner;
            JungleBlock block;
            if (ordered)
            {
                owner = input.EventOwners[i];
                block = input.Region.OwnerInputs[owner].Block!;
            }
            else
            {
                int slot = trial ? i : input.LoadedSlots[i];
                if (input._blocks[slot] is not JungleBlock loaded || trial && !loaded.IsTrial) continue;
                block = loaded;
                owner = trial
                    ? new ChunkCoord(input.TargetSlot / input._rows + slot / stride - rx, input.TargetSlot % input._rows + slot % stride - ry)
                    : new ChunkCoord(slot / input._rows, slot % input._rows);
            }
            if (block.Modified.Count == 0) continue;
            int left = checked((int)input.Geometry.GetChunkStartX(owner)), top = input.Geometry.GetChunkStartY(owner);
            foreach (int index in block.Modified)
            {
                ref readonly TileSnapshot tile = ref block.Tiles[index];
                if (UnderworldTerrain.BlocksQuickWater(tile)) continue;
                int dx = index / strideY;
                int sourceIndex = index - (tile.LiquidAmount == 0 ? 1 : 0);
                int x = left + dx, y = top + sourceIndex - dx * strideY;
                if (y <= 0 || y >= height - 5) continue;
                bool crosses = y < top || y + 1 >= top + strideY;
                if (crosses && ordered) input.SelectEventColumn(x);
                ref readonly TileSnapshot source = ref (y < top ? ref input.Cell(x, y) : ref block.Tiles[sourceIndex]);
                if (source.LiquidAmount == 0 || source.LiquidType > LiquidID.Lava || UnderworldTerrain.BlocksQuickWater(source)) continue;
                ref readonly TileSnapshot below = ref (y + 1 >= top + strideY ? ref input.Cell(x, y + 1) : ref block.Tiles[sourceIndex + 1]);
                if (below.LiquidAmount == 0 && !UnderworldTerrain.BlocksQuickWater(below))
                    (openings ??= new()).Add((-y, x));
            }
        }
        if (openings != null)
        {
            openings.Sort();
            input.LiquidSources.Openings = openings;
            for (int i = 0; i < openings.Count; i++)
            {
                (int depth, int x) = openings[i];
                if (ordered) input.SelectEventColumn(x);
                for (int y = -depth; y > 0; y--)
                {
                    ref readonly TileSnapshot source = ref input.Cell(x, y);
                    if (source.LiquidAmount == 0 || source.LiquidType > LiquidID.Lava || UnderworldTerrain.BlocksQuickWater(source)) break;
                    ref readonly TileSnapshot below = ref input.Cell(x, y + 1);
                    if (below.LiquidAmount != 0 || UnderworldTerrain.BlocksQuickWater(below)) break;
                    input.SettleWaterAt(x, y);
                }
            }
            input.LiquidSources.Openings = null;
        }
    }

    internal static void PlaceCavityLiquids(this PassLayer input)
    {
        ulong[][] columns = CurrentWetColumns(input);
        int width = input.Geometry.Width, height = input.Region.Settings.Height;
        int lastX = input._settings.Width - 1, pageHeight = input.Geometry.Height;
        // 每次探边只保留当前行水量。溢流重探会覆盖新区间，提交前该行不会再被修改。
        byte[] amounts = new byte[width * 2 + 1];
        // 同一行的溢流只依赖本行和下一行。只复用已完整探明的出口，不缓存液量或跨页引用。
        (int Column, int Exit, ushort Kind)[] spills = new (int, int, ushort)[height];
        ushort kind = 0;
        int stride = (width + 63) / 64;
        // 只转置一页湿格。按高度从下往上消费原始来源，新落点不再作为来源入队。
        Span<ulong> rows = stackalloc ulong[64 * stride];
        for (int word = (height - 1) / 64; word >= 0; word--)
        for (int start = 0; start < columns.Length; start += width)
        {
            rows.Clear();
            ulong pending = 0;
            int end = Math.Min(start + width, columns.Length);
            for (int x = start; x < end; x++)
            {
                ulong wet = columns[x]?[word] ?? 0;
                pending |= wet;
                int offset = x - start;
                for (; wet != 0; wet &= wet - 1)
                    rows[BitOperations.TrailingZeroCount(wet) * stride + offset / 64] |= 1UL << (offset & 63);
            }
            if (pending == 0) continue;
            input.SelectEventColumn(start);
            // 同一湿行段按原次序探测；仅在跨竖页时换页，溢流写入立即对后续支撑判定可见。
            SmoothWorldPass.EventColumn page = default;
            while (pending != 0)
            {
                int bit = BitOperations.Log2(pending);
                pending ^= 1UL << bit;
                int y = word * 64 + bit;
                if (y <= 0 || y >= height - 5) continue;
                if (y < page.Start || y >= page.End) page = new(input, (start, y));
                int next = start;
                for (int i = 0; i < stride; i++)
                for (ulong mask = rows[bit * stride + i]; mask != 0; mask &= mask - 1)
                {
                    int x = start + i * 64 + BitOperations.TrailingZeroCount(mask);
                    if (x < next) continue;
                    int dx = x - start;
                    ref readonly TileSnapshot tile = ref page[dx, y];
                    if (tile.LiquidAmount == 0 || tile.LiquidType is not ((ushort)LiquidID.Water or (ushort)LiquidID.Lava) || UnderworldTerrain.BlocksQuickWater(tile)) continue;
                    kind = tile.LiquidType;
                    bool supported = Full(page[dx, y + 1]);
                    if (supported && (x == 0 || Full(page[dx - 1, y])) && (x == columns.Length - 1 || Full(page[dx + 1, y]))) continue;
                    if (supported && kind == LiquidID.Water && y <= input.Region.WorldLayers.Surface && input.OceanDepths(x, y)) continue;
                    next = FillBasin((x, y), tile.LiquidAmount);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        int FillBasin((int X, int Y) at, int remaining)
        {
            (int x, int y) = at;
            // 只沿重力可达的开口分配水量。横向固定一块，竖直沿当前列到世界底部。
            int min = Math.Max(0, x - width), max = Math.Min(lastX, x + width);
            int bottom = height - 5;
            int next = x + 1;
            int column = x, row = y;
            while (remaining > 0 && row <= bottom)
            {
                int from = row;
                SmoothWorldPass.EventColumn path = new(input, (column, row));
                while (row < bottom)
                {
                    ref readonly TileSnapshot floor = ref path[0, row + 1];
                    if (floor.LiquidAmount != 0 || UnderworldTerrain.BlocksQuickWater(floor)) break;
                    row++;
                    if (row == path.End) path = new(input, (column, row));
                }
                // 与母本SettleWaterAt一致，只有实际下落才按所在深度转换水和岩浆。
                if (row > from && input._settings.Remix)
                    kind = (ushort)(row > input.Region._holeLavaLine && (row < input.Region._rockLayer - 80 || row > height - 350) &&
                        !input.OceanDepths(column, row) ? LiquidID.Lava : LiquidID.Water);
                else if (row > from && row > input.Region._holeWaterLine) kind = (ushort)LiquidID.Lava;
                // 选最近的出口，等距取左。若出口仍在当前来源的半径内，截短另一侧不会改变选择。
                ref (int Column, int Exit, ushort Kind) spill = ref spills[row];
                if (spill.Column == column && spill.Exit != column && spill.Kind == kind && spill.Exit >= min && spill.Exit <= max)
                {
                    column = spill.Exit;
                    continue;
                }
                ref readonly TileSnapshot center = ref path[0, row];
                if (center.LiquidAmount != 0 && center.LiquidType != kind) break;
                // 母本先补同类未满格，不能穿过薄液层直接落到更低的腔体。
                ref readonly TileSnapshot below = ref path[0, row + 1];
                if (row < bottom && below.LiquidAmount is > 0 and < byte.MaxValue && below.LiquidType == kind && !UnderworldTerrain.BlocksQuickWater(below))
                {
                    int moved = Math.Min(remaining, byte.MaxValue - below.LiquidAmount);
                    spills[row] = spills[row + 1] = default;
                    spills[y - 1] = spills[y] = default;
                    input.Cell(column, row + 1, true).LiquidAmount += (byte)moved;
                    remaining -= moved;
                    input.Cell(x, y, true).LiquidAmount = (byte)remaining;
                    if (remaining == 0) break;
                }
                if (row < bottom && !Full(below)) break;
                // 向两侧探边时同时累计液量。遇到溢流口仍按原方向重新寻底，不提交本行。
                int total = (row == y ? 0 : remaining) + center.LiquidAmount;
                (int rowSlot, int rowCell) = input._rowIndex[row];
                amounts[column - min] = center.LiquidAmount;
                (int left, bool west) = Edge(-1, min);
                (int right, bool east) = Edge(1, max);
                (int, bool) Edge(int step, int limit)
                {
                    int col = column;
                    bool spill = false, blocked = false;
                    int delta = step * pageHeight;
                    while (col != limit && !spill && !blocked)
                    {
                        int nx = col + step;
                        (int slot, int offset) = input._columnIndex[nx];
                        JungleBlock page = input._blocks[input.BufferSlot(slot + rowSlot)] ??= input.LoadInput(input.Geometry.GetChunkCoord(nx, row));
                        TileSnapshot[] tiles = page.Tiles;
                        for (int index = offset + rowCell; (uint)index < (uint)tiles.Length && col != limit; index += delta)
                        {
                            ref readonly TileSnapshot side = ref tiles[index];
                            blocked = side.LiquidAmount != 0 && side.LiquidType != kind || UnderworldTerrain.BlocksQuickWater(side);
                            if (blocked) break;
                            col += step;
                            amounts[col - min] = side.LiquidAmount;
                            total += side.LiquidAmount;
                            if (row == bottom) continue;
                            ref readonly TileSnapshot floor = ref (rowCell + 1 < pageHeight ? ref tiles[index + 1] : ref input.Cell(col, row + 1));
                            spill = !Full(floor);
                            if (spill) break;
                        }
                    }
                    return (col, spill);
                }
                if (west || east)
                {
                    int exit = west && (!east || column - left <= right - column) ? left : right;
                    // 被本来源横向边界截断时，其他来源可能看见更近的出口。
                    if ((west || left > min) && (east || right < max)) spills[row] = (column, exit, kind);
                    column = exit;
                    continue;
                }

                int span = right - left + 1;
                int excess = Math.Max(0, total - byte.MaxValue * span);
                if (excess == remaining) break;
                total -= excess;
                spills[row - 1] = spills[row] = default;
                spills[y - 1] = spills[y] = default;
                if (row != y) input.Cell(x, y, true).LiquidAmount = (byte)excess;
                else next = right + 1;
                int level = total / span, remainder = total % span;
                for (int k = left; k <= right; k++)
                {
                    byte amount = (byte)(level + (k - left < remainder ? 1 : 0));
                    if (amounts[k - min] == amount) continue;
                    ref TileSnapshot liquid = ref input.Cell(k, row, true);
                    liquid.LiquidAmount = amount;
                    liquid.LiquidType = kind;
                }
                // 下层刚满，余量重新从原来的入口进入上一层，不能悬在溢流口上方。
                kind = input.Cell(x, y).LiquidType;
                remaining = excess;
                column = x;
                row = y;
            }
            return next;
        }

        bool Full(in TileSnapshot tile) => tile.LiquidAmount == byte.MaxValue ||
            tile.LiquidAmount != 0 && tile.LiquidType != kind || UnderworldTerrain.BlocksQuickWater(tile);
    }

    internal static ulong[][] CurrentWetColumns(PassLayer input)
    {
        // 同一区域只前进一次。瀑布的两遍候选共享快照，结冰只补其间发布的改动。
        State first = input.Region.RequireLayer(ChunkGenerator.RegionalRemoveWaterFromSandVersion).LiquidQueue;
        ulong[][] columns = first.WetColumns ?? throw new InvalidOperationException("Missing settled liquid columns.");
        // 瀑布只锤半砖。结冰读同一份湿列，半砖仍按前态从瀑布层取得。
        int end = Math.Min(input._version, ChunkGenerator.RegionalWaterfallsVersion);
        for (int version = first.NextWetVersion; version < end; version++)
        {
            PassLayer previous = input.Region.RequireLayer(version);
            foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] changes) in previous.Changes)
            {
                int left = checked((int)input.Geometry.GetChunkStartX(owner));
                int top = input.Geometry.GetChunkStartY(owner);
                foreach ((int index, TileSnapshot tile) in changes)
                {
                    int x = left + index / input.Geometry.Height, y = top + index % input.Geometry.Height;
                    if (tile.TileType is TileID.SnowBlock or TileID.IceBlock && first.IceColumns is { } ice)
                        ice[x >> 6] |= 1UL << (x & 63);
                    ulong mask = 1UL << (y & 63);
                    if (tile.LiquidAmount != 0)
                    {
                        ulong[] words = columns[x] ??= new ulong[(input.Region.Settings.Height + 63) / 64];
                        words[y / 64] |= mask;
                    }
                    else if (columns[x] is ulong[] dry) dry[y / 64] &= ~mask;
                }
            }
        }
        first.NextWetVersion = input._version;
        return columns;
    }

    internal static IEnumerable<(int X, int Y)> IndexedSettleRows(this PassLayer inputLayer, (int Top, int Bottom) rows, (int Left, int Right) cols)
    {
        for (int y = rows.Bottom; y >= rows.Top; y--)
        {
            if (inputLayer.LiquidSources._underworldWetRows[y] is not ulong[] row) continue;
            for (int word = cols.Left / 64; word <= cols.Right / 64; word++)
            {
                ulong remaining = ulong.MaxValue;
                ulong pending = row[word];
                while (pending != 0)
                {
                    int bit = BitOperations.TrailingZeroCount(pending);
                    int x = word * 64 + bit;
                    remaining = (ulong.MaxValue - 1) << bit;
                    // 下一次MoveNext重新读本字，可见刚落在同一行右侧的新液格。
                    if (x >= cols.Left && x <= cols.Right) yield return (x, y);
                    pending = row[word] & remaining;
                }
            }
        }
    }

    internal static void ClearSettleShimmerWater(this PassLayer inputLayer, Point center)
    {
        const int radius = 150;
        (int, int) rows = (Math.Max(0, center.Y - radius), Math.Min(inputLayer._settings.Height - 1, center.Y + radius / 2));
        (int, int) cols = (Math.Max(0, center.X - radius), Math.Min(inputLayer._settings.Width - 1, center.X + radius));
        foreach ((int x, int y) in inputLayer.IndexedSettleRows(rows, cols))
        {
            if (inputLayer.PlanningEvents) inputLayer.SelectEventColumn(x);
            int dx = x - center.X, dy = y - center.Y;
            TileSnapshot tile = inputLayer.Cell(x, y);
            if (dx * dx + dy * dy >= radius * radius || tile.LiquidAmount == 0 || tile.LiquidType == LiquidID.Shimmer) continue;
            inputLayer.Cell(x, y, true).LiquidAmount = 0;
        }
    }

    internal static void IndexSettleColumn(this PassLayer inputLayer, int x, int y)
    {
        ulong[] words = inputLayer.LiquidQueue._settleColumns[x] ??= new ulong[(inputLayer._settings.Height + 63) / 64];
        words[y / 64] |= 1UL << (y & 63);
    }

    private struct SettleColumnCells(ulong[][] columns)
    {
        private ulong[]? _words;
        private ulong _bits;
        private int _x = -1;
        private int _word;
        private int _y;

        public readonly (int X, int Y) Current => (_x, _y);
        public readonly SettleColumnCells GetEnumerator() => this;

        public bool MoveNext()
        {
            while (_bits == 0 && _x < columns.Length)
            {
                // 队列重建会修改索引，当前字仍按进入这一字时的快照遍历。
                if (_word > 0) _bits = _words![--_word];
                else if (++_x < columns.Length)
                {
                    _words = columns[_x];
                    _word = _words?.Length ?? 0;
                }
            }
            bool found = _bits != 0;
            if (found)
            {
                int bit = 63 - BitOperations.LeadingZeroCount(_bits);
                _bits &= ~(1UL << bit);
                _y = _word * 64 + bit;
            }
            return found;
        }
    }

    // 第50项关闭了137的实心判定；地牢只关闭本区域实际生成的裂砖类型。
    internal static bool IgnoresSettleSolid(this PassLayer inputLayer, ushort type) => inputLayer.LiquidQueue._settleCapacity != 0 &&
        (type is 10 or 190 or 191 or 192 || type == 137 && inputLayer._version == ChunkGenerator.RegionalSettleLiquidsVersion || (inputLayer.LiquidQueue._settleCrackedType != 0 && type == inputLayer.LiquidQueue._settleCrackedType));

    internal static bool BlocksInitialLiquid(this PassLayer inputLayer, in TileSnapshot tile) => inputLayer._version == ChunkGenerator.RegionalSettleLiquidsAgainVersion
        ? tile.HasTile && !tile.Inactive && tile.TileType is not (10 or 138 or 190 or 191 or 192 or 484 or 546) && inputLayer._latePassSolid![tile.TileType] && !inputLayer._settings.StructureRules.IsSolidTop(tile.TileType)
        : UnderworldTerrain.BlocksQuickWater(tile) && !inputLayer.IgnoresSettleSolid(tile.TileType);

    internal static void ApplySettleDesertLava(this PassLayer inputLayer, int x, int y)
    {
        bool desert = false;
        int top = Math.Max(0, y - 3), bottom = Math.Min(inputLayer._settings.Height - 1, y + 3);
        int right = Math.Min(inputLayer._settings.Width - 1, x + 3);
        for (int col = Math.Max(0, x - 3); !desert && col <= right; col++)
        {
            // 只读当前owner内的连续列，未命中才跨界，保留首次物化次序。
            int row = top;
            while (!desert && row <= bottom)
            {
                ReadOnlySpan<TileSnapshot> cells = inputLayer.ReadStoneColumn(col, row, bottom - row + 1);
                foreach (ref readonly TileSnapshot cell in cells)
                {
                    if (cell.WallType is not (187 or 216)) continue;
                    desert = true;
                    break;
                }
                row += cells.Length;
            }
        }
        if (desert)
        {
            for (int col = x - 3; col <= x + 3; col++)
                for (int row = y - 3; row <= y + 3; row++)
                    if (inputLayer.Cell(col, row).LiquidType != LiquidID.Lava) inputLayer.Cell(col, row, true).LiquidType = (ushort)LiquidID.Lava;
        }
    }

    internal static void RebuildSettleQueue(this PassLayer inputLayer)
    {
        State queue = inputLayer.LiquidQueue;
        queue._settleActive!.Clear();
        queue._settleBuffer!.Clear();
        inputLayer.Water.Clear();
        inputLayer.LiquidCount = 0;
        bool secondSettlement = inputLayer.UsesSettleQueue;
        int stride = inputLayer.Geometry.Height;
        int lastColumn = (inputLayer.Geometry.Width - 1) * stride;
        foreach ((int x, int y) in new SettleColumnCells(queue._settleColumns))
        {
            if (x < 1 || y < 1 || x >= inputLayer._settings.Width - 1 || y >= inputLayer._settings.Height - 1) continue;
            (int columnSlot, int columnCell) = inputLayer._columnIndex[x];
            (int rowSlot, int rowCell) = inputLayer._rowIndex[y];
            int slot = columnSlot + rowSlot;
            JungleBlock block = inputLayer._blocks[slot] ??= inputLayer.LoadInput(inputLayer.Geometry.GetChunkCoord(x, y));
            TileSnapshot[] tiles = block.Tiles;
            int index = columnCell + rowCell;
            ref TileSnapshot current = ref tiles[index];
            // 满液池内部没有入队或补液动作。跨块边缘仍沿用原读取顺序，避免提前物化邻块。
            if (!current.HasTile && !current.CheckingLiquid && current.LiquidAmount == byte.MaxValue &&
                columnCell != 0 && columnCell < lastColumn && rowCell > 0 && rowCell + 1 < stride &&
                tiles[index + 1].LiquidAmount == byte.MaxValue && tiles[index - stride].LiquidAmount == byte.MaxValue &&
                tiles[index + stride].LiquidAmount == byte.MaxValue &&
                (current.LiquidType != LiquidID.Lava || tiles[index + 1].LiquidType == LiquidID.Lava &&
                    tiles[index - stride].LiquidType == LiquidID.Lava && tiles[index + stride].LiquidType == LiquidID.Lava &&
                    (tiles[index - 1].LiquidAmount == 0 || tiles[index - 1].LiquidType == LiquidID.Lava))) continue;
            if (current.CheckingLiquid) inputLayer.Cell(x, y, true).CheckingLiquid = false;
            if (current.LiquidAmount == 0)
            {
                if (secondSettlement) queue._settleColumns[x][y >> 6] &= ~(1UL << (y & 63));
                continue;
            }
            if (inputLayer.BlocksInitialLiquid(current))
            {
                ref TileSnapshot solid = ref inputLayer.Cell(x, y, true);
                solid.LiquidAmount = 0;
                continue;
            }
            if (current.HasTile && inputLayer._settings.StructureRules.DiesInLiquid(current))
            {
                if (secondSettlement && current.TileType is 12 or 28 or 34) inputLayer.KillSettleTile(x, y);
                else if (current.TileType is 51 or 484) inputLayer.BreakLiquidContactTile(x, y);
                else inputLayer.BreakSettleObject(x, y);
                inputLayer.AdoptSettleFrameEvents();
            }
            ref readonly TileSnapshot below = ref (rowCell + 1 < stride ? ref tiles[index + 1] : ref inputLayer.Cell(x, y + 1));
            if (below.LiquidAmount < byte.MaxValue && !inputLayer.BlocksInitialLiquid(below))
            {
                if (below.LiquidAmount > 250) inputLayer.Cell(x, y + 1, true).LiquidAmount = byte.MaxValue;
                else inputLayer.EnqueueSettleCell(x, y, indexed: true);
            }
            // 入队只更改队列标记，重复AddWater不会改变顺序。保留液量比较在补满下格之后。
            if (current.CheckingLiquid) continue;
            ref readonly TileSnapshot left = ref (columnCell != 0 ? ref tiles[index - stride] : ref inputLayer.Cell(x - 1, y));
            ref readonly TileSnapshot right = ref (columnCell < lastColumn ? ref tiles[index + stride] : ref inputLayer.Cell(x + 1, y));
            bool enqueue = left.LiquidAmount != current.LiquidAmount && !inputLayer.BlocksInitialLiquid(left) ||
                right.LiquidAmount != current.LiquidAmount && !inputLayer.BlocksInitialLiquid(right);
            if (!enqueue && current.LiquidType == LiquidID.Lava)
            {
                ref readonly TileSnapshot above = ref (rowCell > 0 ? ref tiles[index - 1] : ref inputLayer.Cell(x, y - 1));
                enqueue = left.LiquidAmount != 0 && left.LiquidType != LiquidID.Lava ||
                    right.LiquidAmount != 0 && right.LiquidType != LiquidID.Lava ||
                    above.LiquidAmount != 0 && above.LiquidType != LiquidID.Lava ||
                    below.LiquidAmount != 0 && below.LiquidType != LiquidID.Lava;
            }
            if (enqueue) inputLayer.EnqueueSettleCell(x, y, indexed: true);
        }
    }

    internal static void FrameSettlePlant(this PassLayer inputLayer, int x, int y, TileSnapshot part)
    {
        if (part.TileType == 233)
        {
            int width = part.FrameY < 36 ? 3 : 2;
            int baseY = width == 3 ? 0 : 36;
            int left = x - part.FrameX / 18 % width, top = y - (part.FrameY - baseY) / 18;
            int baseX = part.FrameX / (18 * width) * (18 * width);
            bool intact = true;
            for (int col = left; !inputLayer._destroyingPile && col < left + width; col++)
            {
                intact &= inputLayer.Cell(col, top + 2) is { HasTile: true, Inactive: false, TileType: 60, Slope: 0, HalfBlock: false };
                for (int row = top; row < top + 2; row++)
                {
                    TileSnapshot tile = inputLayer.Cell(col, row);
                    intact &= tile.HasTile && tile.TileType == 233 && tile.FrameX == baseX + 18 * (col - left) && tile.FrameY == baseY + 18 * (row - top);
                }
            }
            if (!intact)
            {
                inputLayer._destroyingPile = true;
                for (int col = left; col < left + width; col++)
                    for (int row = top; row < top + width; row++)
                        if (inputLayer.Cell(col, row) is { HasTile: true, TileType: 233 }) inputLayer.KillDecorationTile(col, row);
                inputLayer._destroyingPile = false;
            }
        }
        else
        {
            TileSnapshot lower = inputLayer.Cell(x, y + 1);
            int floor = lower is { HasTile: true, Inactive: false, Slope: 0, HalfBlock: false } ? lower.TileType : -1;
            bool valid = part.TileType switch
            {
                3 or 73 => floor is 2 or 477 or 78 or 380 or 579, 24 => floor is 23 or 661,
                61 or 74 => floor == 60, 71 => floor == 70, 110 or 113 => floor is 109 or 492,
                201 => floor is 199 or 662, 637 => floor == 633, _ => true
            };
            if (!valid)
            {
                ushort replacement = floor switch
                {
                    23 or 661 => 24, 2 or 477 => (ushort)(part.TileType == 113 ? 73 : 3),
                    109 or 492 => (ushort)(part.TileType == 73 ? 113 : 110), 199 or 662 => 201,
                    60 => 61, 70 => 71, _ => part.TileType
                };
                if (replacement == part.TileType) inputLayer.KillDecorationTile(x, y);
                else
                {
                    ref TileSnapshot tile = ref inputLayer.Cell(x, y, true);
                    tile.TileType = replacement;
                    if ((part.TileType is 3 or 73 or 74 || replacement == 24) && tile.FrameX >= 162) tile.FrameX = 126;
                    int period = replacement == 61 ? 126 : replacement == 71 ? 72 : 0;
                    while (period > 0 && tile.FrameX > period) tile.FrameX -= (short)period;
                    if (part.TileType is 3 or 110 or 24 && part.FrameX == 144 || part.TileType == 201 && part.FrameX == 270)
                        tile.FrameX = replacement == 201 ? (short)270 : (short)144;
                }
            }
        }
    }

    internal static void FrameSettleDoor(this PassLayer inputLayer, int x, int y)
    {
        int top = y - inputLayer.Cell(x, y).FrameY % 54 / 18;
        TileSnapshot above = inputLayer.Cell(x, top - 1), below = inputLayer.Cell(x, top + 3);
        bool intact = inputLayer.BlocksInitialLiquid(above) && !above.HalfBlock && above.Slope == 0 && inputLayer.BlocksInitialLiquid(below) && !below.HalfBlock && below.Slope == 0;
        for (int row = top; row < top + 3; row++) intact &= inputLayer.Cell(x, row) is { HasTile: true, TileType: 10 };
        if (!intact && !inputLayer._destroyingPile)
        {
            inputLayer._destroyingPile = true;
            for (int row = top; row < top + 3; row++) inputLayer.KillDecorationTile(x, row);
            inputLayer._destroyingPile = false;
        }
    }

    internal static bool FrameSettlePot(this PassLayer inputLayer, int x, int y)
    {
        bool applies = inputLayer._version is ChunkGenerator.RegionalVinesVersion or ChunkGenerator.RegionalSettleLiquidsAgainVersion or ChunkGenerator.RegionalMicroBiomesVersion;
        if (applies && !inputLayer._destroyingPile)
        {
            TileSnapshot part = inputLayer.Cell(x, y);
            int left = x - part.FrameX / 18 % 2, top = y - part.FrameY / 18 % 2, style = part.FrameY / 36;
            bool valid = true;
            for (int col = left; col < left + 2; col++)
            {
                TileSnapshot floor = inputLayer.Cell(col, top + 2);
                valid &= floor.HasTile && !floor.Inactive && inputLayer._latePassSolid![floor.TileType] && !floor.HalfBlock && floor.Slope == 0;
                for (int row = top; row < top + 2; row++)
                {
                    TileSnapshot tile = inputLayer.Cell(col, row);
                    valid &= tile.HasTile && tile.TileType == 28 && tile.FrameX / 18 % 2 == col - left && tile.FrameY == style * 36 + (row - top) * 18;
                }
            }
            if (!valid)
            {
                inputLayer._destroyingPile = true;
                for (int col = left; col < left + 2; col++)
                    for (int row = top; row < top + 2; row++)
                        if (inputLayer.Cell(col, row).TileType == 28) inputLayer.KillDecorationTile(col, row);
                if (style is >= 25 and <= 30)
                {
                    int first = style < 28 ? 217 : 315;
                    int end = style < 28 ? 220 : 317;
                    inputLayer._random.Next(first, end);
                    inputLayer._random.Next(first, end);
                }
                else if (style is >= 31 and <= 33)
                    for (int pieces = inputLayer._random.Next(2, 5); pieces > 0; pieces--) inputLayer._random.Next(6);
                inputLayer._destroyingPile = false;
            }
        }
        return applies;
    }

    internal static void BreakSettleObject(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot source = inputLayer.Cell(x, y);
        (int width, int height) = source.TileType switch
        {
            240 or 440 => (3, 3), 241 => (4, 3), 242 => (6, 4),
            42 => (1, 2), 91 or 93 => (1, 3), 245 => (2, 3), 246 => (3, 2), _ => (1, 1)
        };
        int left = x - source.FrameX / 18 % width;
        int top = y - source.FrameY / 18 % height;
        bool dismantling = false;
        RemovePart(x, y);

        void RemovePart(int col, int row)
        {
            ref TileSnapshot tile = ref inputLayer.Cell(col, row, true);
            // KillTile为每个吊灯部件生成十次碎屑，每次都从genRand选择材质。
            if (tile.TileType is 34 or 42)
                for (int dust = 0; dust < 10; dust++) inputLayer._random.Next(2);
            tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
            tile.FrameX = tile.FrameY = -1;
            tile.TileType = tile.TileColor = tile.TileFrameNumber = 0;
            if (width == 1 && height == 1)
            {
                inputLayer.FrameUnderworldReaction(col, row);
                return;
            }
            for (int nx = col - 1; nx <= col + 1; nx++)
            {
                for (int ny = row - 1; ny <= row + 1; ny++)
                {
                    if (nx <= 5 || ny <= 5 || nx >= inputLayer._settings.Width - 5 || ny >= inputLayer._settings.Height - 5) continue;
                    TileSnapshot neighbor = inputLayer.Cell(nx, ny);
                    inputLayer.EnqueueSettleCell(nx, ny);
                    if (!neighbor.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(neighbor.TileType))
                        inputLayer.Frame(nx, ny, frameLiquidReaction: true);
                    else if (!dismantling && neighbor.TileType == source.TileType && nx >= left && nx < left + width && ny >= top && ny < top + height)
                    {
                        // TileFrame先唤醒首个存活部件，再由该部件的支撑检查递归拆除整件。
                        dismantling = true;
                        for (int i = left; i < left + width; i++)
                            for (int j = top; j < top + height; j++)
                                if (inputLayer.Cell(i, j).HasTile && inputLayer.Cell(i, j).TileType == source.TileType) RemovePart(i, j);
                    }
                    else if (neighbor.TileType is 165 or 187 or 484 or 485) inputLayer.Frame(nx, ny, frameLiquidReaction: true);
                }
            }
        }
    }

    internal static void FrameSettleFurniture(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot part = inputLayer.Cell(x, y);
        ushort type = part.TileType;
        int width = type == 34 ? 3 : 2, height = type == 16 ? 1 : width;
        int left = x - part.FrameX / 18 % width, top = y - part.FrameY / 18 % height;
        int baseX = part.FrameX / (18 * width) * (18 * width), baseY = part.FrameY / (18 * height) * (18 * height);
        if (!inputLayer._destroyingPile)
        {
            bool intact = true;
            for (int col = left; col < left + width; col++)
            {
                ref TileSnapshot floor = ref inputLayer.Cell(col, top + height);
                if (type == 16)
                    intact &= floor.HasTile && !floor.Inactive && !floor.HalfBlock &&
                        (inputLayer._latePassSolid![floor.TileType] || inputLayer._settings.StructureRules.IsSolidTop(floor.TileType)) &&
                        (floor.Slope is not (1 or 2) || inputLayer._settings.StructureRules.IsPlatform(floor.TileType) && floor.FrameX / 18 is >= 12 and <= 16 or >= 25 and <= 26);
                for (int row = top; row < top + height; row++)
                {
                    ref TileSnapshot tile = ref inputLayer.Cell(col, row);
                    intact &= tile.TileType == type && tile.FrameX == baseX + (col - left) * 18 &&
                        (type == 16 || tile.HasTile && tile.FrameY == baseY + (row - top) * 18);
                }
            }
            if (type == 34)
            {
                ref TileSnapshot anchor = ref inputLayer.Cell(left + 1, top - 1);
                intact &= anchor.HasTile && !anchor.Inactive && inputLayer.DecorationMaterialSolid(anchor.TileType);
            }
            if (!intact)
            {
                inputLayer._destroyingPile = true;
                for (int col = left; col < left + width; col++)
                    for (int row = top; row < top + height; row++)
                        if (inputLayer.Cell(col, row) is { HasTile: true } tile && tile.TileType == type) inputLayer.KillSettleTile(col, row);
                inputLayer._destroyingPile = false;
                if (type == 16)
                    for (int col = left; col < left + width; col++) inputLayer.FrameDecorationSquare(col, top);
            }
        }
    }

    internal static void KillSettleTile(this PassLayer inputLayer, int x, int y)
    {
        ref TileSnapshot tile = ref inputLayer.Cell(x, y);
        if (tile.HasTile)
        {
            if (tile.TileType == 34)
                for (int dust = 0; dust < 10; dust++) inputLayer._random.Next(2);
            inputLayer.Cell(x, y, true);
            tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
            tile.TileType = tile.TileFrameNumber = tile.TileColor = 0;
            tile.FrameX = tile.FrameY = -1;
            inputLayer.FrameDecorationSquare(x, y);
        }
    }

    internal static void EnqueueSettleCell(this PassLayer inputLayer, int x, int y, bool indexed = false, bool requeue = false)
    {
        // 缓冲和帧事件重入时，即使本次入队失败也必须登记清位。
        ref TileSnapshot tile = ref inputLayer.Cell(x, y, requeue);
        if (requeue) tile.CheckingLiquid = false;
        if (!tile.CheckingLiquid && tile.LiquidAmount > 0 && x >= 5 && x < inputLayer._settings.Width - 5 && y >= 5 && y < inputLayer._settings.Height - 5 && !inputLayer.BlocksInitialLiquid(tile))
        {
            State queue = inputLayer.LiquidQueue;
            bool active = queue._settleActive!.Count < queue._settleCapacity - 1;
            if (active || queue._settleBuffer!.Count < BufferedLiquidLimit)
            {
                if (!requeue) inputLayer.Cell(x, y, true);
                tile.CheckingLiquid = true;
                if (active)
                {
                    tile.SkipLiquid = false;
                    queue._settleActive.Add((x, y, 0));
                }
                else queue._settleBuffer!.Add((x, y));
                if (!indexed) inputLayer.IndexSettleColumn(x, y);
                inputLayer.LiquidCount = queue._settleActive.Count + queue._settleBuffer!.Count;
            }
        }
    }

    internal static void AdoptSettleFrameEvents(this PassLayer inputLayer)
    {
        // 同块帧事件通常已按发出顺序追加。先核对顺序，避免为局部反应展开并排序整个列表。
        List<(int X, int Y, int Order)>? ordered = null;
        if (inputLayer.Water.Count == 1)
        {
            foreach (List<(int X, int Y, int Order)> events in inputLayer.Water.Values) ordered = events;
            for (int i = 1; i < ordered!.Count; i++)
            {
                if (ordered[i - 1].Order <= ordered[i].Order) continue;
                ordered = null;
                break;
            }
        }
        if (ordered != null)
        {
            foreach ((int x, int y, _) in ordered) inputLayer.EnqueueSettleCell(x, y, requeue: true);
            inputLayer.Water.Clear();
        }
        else if (inputLayer.Water.Count != 0)
        {
            foreach ((int x, int y, _) in inputLayer.Water.Values.SelectMany(queue => queue).OrderBy(entry => entry.Order))
                inputLayer.EnqueueSettleCell(x, y, requeue: true);
            inputLayer.Water.Clear();
        }
    }

    internal static int UpdateSettleCell(this PassLayer inputLayer, List<(int X, int Y, int Kill)> active, int index)
    {
        // 活动格在入队时已经通过Cell(..., true) 登记写入，结算结束前不会发布该块。
        (int x, int y, int kill) = active[index];
        (int columnSlot, int columnCell) = inputLayer._columnIndex[x];
        (int rowSlot, int rowCell) = inputLayer._rowIndex[y];
        TileSnapshot[] tiles = inputLayer._blocks[columnSlot + rowSlot]!.Tiles;
        int center = columnCell + rowCell;
        ref TileSnapshot source = ref tiles[center];
        int initial = source.LiquidAmount;
        bool blocked = inputLayer.BlocksInitialLiquid(source);
        if (!blocked && y > inputLayer._settings.Height - 200 && source.LiquidType == LiquidID.Water && initial > 0)
            source.LiquidAmount -= (byte)Math.Min(2, initial);
        if (blocked || source.LiquidAmount == 0) kill = 999;
        else
        {
            // 只复用块内地址。反应、帧更新和补液之后仍从原数组读取，跨块按原次序首次取格。
            int stride = inputLayer._geometry.Height;
            bool interior = rowCell > 0 && rowCell + 1 < stride && columnCell >= stride && columnCell < (inputLayer._geometry.Width - 1) * stride;
            // 第一轮按邻格顺序立即处理岩浆。只记录还需唤醒的蜂蜜、微光，按原反应顺序取出。
            uint honey = 0, shimmer = 0;
            // 水的四邻也都标为水时，不可能唤醒熔岩、蜂蜜或微光。
            bool waterOnly = interior && source.LiquidType == LiquidID.Water &&
                (tiles[center - stride].LiquidType | tiles[center + stride].LiquidType |
                 tiles[center - 1].LiquidType | tiles[center + 1].LiquidType) == LiquidID.Water;
            if (!waterOnly && source.LiquidType != LiquidID.Lava)
            {
                for (int neighbor = 0; neighbor < UnderworldTerrain.LiquidNeighbors.Length; neighbor++)
                {
                    (int dx, int dy) = UnderworldTerrain.LiquidNeighbors[neighbor];
                    ref readonly TileSnapshot adjacent = ref (interior
                        ? ref tiles[center + dx * stride + dy] : ref inputLayer.Cell(x + dx, y + dy));
                    if (adjacent.LiquidType == LiquidID.Water || adjacent.LiquidAmount == 0 || adjacent.CheckingLiquid) continue;
                    if (adjacent.LiquidType == LiquidID.Lava) inputLayer.EnqueueSettleCell(x + dx, y + dy);
                    else if (adjacent.LiquidType == LiquidID.Honey) honey |= 1U << neighbor;
                    else if (adjacent.LiquidType == LiquidID.Shimmer) shimmer |= 1U << neighbor;
                }
            }
            if (source.LiquidType != LiquidID.Water || (honey | shimmer) != 0)
            {
                foreach (ushort kind in UnderworldTerrain.ReactiveLiquids)
                {
                    if (source.LiquidType == kind)
                    {
                        inputLayer.MergeUnderworldAt((x, y), kind);
                        inputLayer.AdoptSettleFrameEvents();
                        break;
                    }
                    uint pending = kind == LiquidID.Honey ? honey : kind == LiquidID.Shimmer ? shimmer : 0;
                    for (; pending != 0; pending &= pending - 1)
                    {
                        (int dx, int dy) = UnderworldTerrain.LiquidNeighbors[BitOperations.TrailingZeroCount(pending)];
                        inputLayer.EnqueueSettleCell(x + dx, y + dy);
                    }
                }
            }
            // 反应耗尽源格后，母本仍以液体类型0继续向下检查，即使移动量为零也会唤醒下格。
            ushort flowKind = source.LiquidType;
            ref readonly TileSnapshot below = ref (rowCell + 1 < stride ? ref tiles[center + 1] : ref inputLayer.Cell(x, y + 1));
            int belowAmount = below.LiquidAmount;
            if (belowAmount < byte.MaxValue && (belowAmount == 0 || below.LiquidType == flowKind) && !inputLayer.BlocksInitialLiquid(below))
            {
                int moved = Math.Min(byte.MaxValue - belowAmount, source.LiquidAmount);
                bool topUp = moved == 1 && source.LiquidAmount == byte.MaxValue;
                if (!topUp) source.LiquidAmount -= (byte)moved;
                ref TileSnapshot dest = ref inputLayer.Cell(x, y + 1, true);
                dest.LiquidAmount += (byte)moved;
                dest.LiquidType = flowKind;
                inputLayer.IndexSettleColumn(x, y + 1);
                if (!dest.CheckingLiquid && dest.LiquidAmount > 0) inputLayer.EnqueueSettleCell(x, y + 1, indexed: true);
                // 下格入队可能清位，因此两格都要在AddWater之后置位。
                dest.SkipLiquid = true;
                source.SkipLiquid = true;
                if (source.LiquidAmount > 250) source.LiquidAmount = byte.MaxValue;
                else if (!topUp) { inputLayer.EnqueueSettleCell(x - 1, y); inputLayer.EnqueueSettleCell(x + 1, y); }
            }
            if (source.LiquidAmount > 0)
            {
                // 液量超过250时只看左右一格。等量邻格即使被阻挡也不改变平均值，254仍需抽样。
                int level = source.LiquidAmount;
                bool balanced = interior && level > 250 && level != 254 &&
                    tiles[center - stride].LiquidAmount == level && tiles[center + stride].LiquidAmount == level;
                if (!balanced)
                {
                    bool localRow = columnCell >= 3 * stride && columnCell < (inputLayer._geometry.Width - 3) * stride;
                    inputLayer.LevelSettleRow((x, y, center, localRow ? tiles : null), ref source);
                }
            }
            int amount = source.LiquidAmount;
            if (amount == initial) kill++;
            else if (amount == 254 && initial == byte.MaxValue) { source.LiquidAmount = byte.MaxValue; kill++; }
            else { inputLayer.EnqueueSettleCell(x, y - 1); kill = 0; }
        }
        if (source.SkipLiquid) source.SkipLiquid = false;
        active[index] = (x, y, kill);
        return kill;
    }

    private static void LevelSettleRow(this PassLayer inputLayer, (int X, int Y, int Center, TileSnapshot[]? Tiles) position, ref TileSnapshot source)
    {
        (int x, int y, int center, TileSnapshot[]? tiles) = position;
        int stride = inputLayer._geometry.Height;
        int sourceAmount = source.LiquidAmount;
        ushort kind = source.LiquidType;
        Span<(int Column, byte Amount, bool SameKind, bool Queued)> neighbors = stackalloc (int, byte, bool, bool)[6];
        int count = 0;
        int total = sourceAmount < 3 ? sourceAmount - 1 : sourceAmount;
        for (int distance = 1; distance <= 3; distance++)
        {
            int priorCount = count, priorTotal = total;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                int offset = sign * distance;
                int col = x + offset;
                ref readonly TileSnapshot other = ref (tiles != null ? ref tiles[center + offset * stride] : ref inputLayer.Cell(col, y));
                byte amount = other.LiquidAmount;
                bool sameKind = other.LiquidType == kind;
                if ((amount == 0 ? distance > 1 : !sameKind) || inputLayer.BlocksInitialLiquid(other)) continue;
                neighbors[count++] = (col, amount, sameKind, other.CheckingLiquid);
                total += amount;
            }
            if (distance == 3 && count != 6)
            {
                count = priorCount;
                total = priorTotal;
            }
            if (count - priorCount != 2 || sourceAmount > 250) break;
        }
        // 满源只查左右一格。全满时没有改量、唤醒或254的随机抽样。
        if (count != 0 && total != byte.MaxValue * (count + 1))
        {
            byte target = (byte)Math.Round(total / (float)(count + 1));
            if (count == 2 && target == 254 && inputLayer._random.Next(30) == 0) target = byte.MaxValue;
            bool changed = false;
            bool sourceDifferent = sourceAmount != target;
            // 相邻格互不重叠，找平写入与入队只会改各自的格子。
            for (int i = 0; i < count; i++)
            {
                (int col, byte amount, bool sameKind, bool queued) = neighbors[i];
                bool different = amount != target;
                changed |= different;
                bool write = !sameKind || different;
                if (write)
                {
                    ref TileSnapshot tile = ref inputLayer.Cell(col, y, true);
                    tile.LiquidType = kind;
                    tile.LiquidAmount = target;
                    if (target > 0) inputLayer.IndexSettleColumn(col, y);
                }
                bool wake = count == 1 ? sourceDifferent : different || (count == 3 && sourceDifferent);
                if (wake && !queued && target > 0) inputLayer.EnqueueSettleCell(col, y, indexed: write);
            }
            // 宽行先唤醒液量有变化的格，再按原序补齐其余格。两遍之间不会释放队列容量。
            if (count >= 4 && sourceDifferent && target > 0)
                for (int i = 0; i < count; i++)
                    if (neighbors[i].Amount == target && !neighbors[i].Queued) inputLayer.EnqueueSettleCell(neighbors[i].Column, y);
            if ((count < 4 || changed || inputLayer.Cell(x, y - 1).LiquidAmount == 0) && sourceDifferent)
                source.LiquidAmount = target;
        }
    }

    internal static void DeleteSettleCell(this PassLayer inputLayer, int index, bool stuck)
    {
        State queue = inputLayer.LiquidQueue;
        List<(int X, int Y, int Kill)> active = queue._settleActive!;
        (int x, int y, _) = active[index];
        (int columnSlot, int columnCell) = inputLayer._columnIndex[x];
        (int rowSlot, int rowCell) = inputLayer._rowIndex[y];
        TileSnapshot[] tiles = inputLayer._blocks[columnSlot + rowSlot]!.Tiles;
        int center = columnCell + rowCell, stride = inputLayer._geometry.Height;
        ref TileSnapshot source = ref tiles[center];
        if (!stuck && source.LiquidAmount == 254) source.LiquidAmount = byte.MaxValue;
        ref readonly TileSnapshot left = ref (columnCell != 0 ? ref tiles[center - stride] : ref inputLayer.Cell(x - 1, y));
        ref readonly TileSnapshot right = ref (center + stride < tiles.Length ? ref tiles[center + stride] : ref inputLayer.Cell(x + 1, y));
        ref readonly TileSnapshot below = ref (rowCell + 1 < stride ? ref tiles[center + 1] : ref inputLayer.Cell(x, y + 1));
        bool flowing = !inputLayer.BlocksInitialLiquid(below) && below.LiquidAmount < byte.MaxValue;
        bool retry = source.LiquidAmount >= 20 && flowing && !stuck && !inputLayer.BlocksInitialLiquid(source);
        if (retry) active[index] = (x, y, 0);
        else
        {
            if (source.LiquidAmount < 2)
            {
                source.LiquidAmount = 0;
                if (left.LiquidAmount < 2) inputLayer.Cell(x - 1, y, true).LiquidAmount = 0;
                else inputLayer.EnqueueSettleCell(x - 1, y);
                if (right.LiquidAmount < 2) inputLayer.Cell(x + 1, y, true).LiquidAmount = 0;
                else inputLayer.EnqueueSettleCell(x + 1, y);
            }
            else if (source.LiquidAmount < 20 && (flowing || !inputLayer.BlocksInitialLiquid(left) && left.LiquidAmount < source.LiquidAmount ||
                !inputLayer.BlocksInitialLiquid(right) && right.LiquidAmount < source.LiquidAmount)) source.LiquidAmount = 0;
            if (source.LiquidAmount < 250 && inputLayer.Cell(x, y - 1).LiquidAmount > 0) inputLayer.EnqueueSettleCell(x, y - 1);
            if (source.LiquidAmount == 0) source.LiquidType = (ushort)LiquidID.Water;
            else
            {
                if (right.LiquidAmount is > 0 and < 250 && !inputLayer.BlocksInitialLiquid(right) && right.LiquidAmount != source.LiquidAmount) inputLayer.EnqueueSettleCell(x + 1, y);
                if (left.LiquidAmount is > 0 and < 250 && !inputLayer.BlocksInitialLiquid(left) && left.LiquidAmount != source.LiquidAmount) inputLayer.EnqueueSettleCell(x - 1, y);
                // 反应可能耗尽源格，烧草仍按反应前的种类判定。
                ushort kind = source.LiquidType;
                if (kind is (ushort)LiquidID.Lava or (ushort)LiquidID.Honey or (ushort)LiquidID.Shimmer)
                {
                    inputLayer.MergeUnderworldAt((x, y), kind);
                    if (kind == LiquidID.Lava) inputLayer.ScorchSettleGrass(x, y);
                    inputLayer.AdoptSettleFrameEvents();
                }
            }
            source.CheckingLiquid = false;
            active[index] = active[^1];
            active.RemoveAt(active.Count - 1);
            inputLayer.LiquidCount = active.Count + queue._settleBuffer!.Count;
            if (inputLayer._version == ChunkGenerator.RegionalSettleLiquidsAgainVersion && source.TileType is 82 or 83 or 84) inputLayer.FrameMicroHerb(x, y);
        }
    }

    internal static void ScorchSettleGrass(this PassLayer inputLayer, int x, int y)
    {
        for (int col = x - 1; col <= x + 1; col++)
        {
            for (int row = y - 1; row <= y + 1; row++)
            {
                ref readonly TileSnapshot tile = ref inputLayer.Cell(col, row);
                if (!tile.HasTile) continue;
                ushort material = tile.TileType switch { 2 or 23 or 109 or 199 or 477 or 492 => 0, 60 or 70 or 661 or 662 => 59, _ => tile.TileType };
                if (material == tile.TileType) continue;
                inputLayer.Cell(col, row, true).TileType = material;
                inputLayer.FrameUnderworldReaction(col, row);
            }
        }
    }
}
