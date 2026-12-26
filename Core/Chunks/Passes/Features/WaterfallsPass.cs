using System;
using System.Collections.Generic;
using System.Numerics;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class WaterfallsPass : ChunkGenPass
{
    private const int Margin = 20;
    private const int TopReachSalt = 0x5746414C;
    private const int BottomReachSalt = TopReachSalt + 1;
    private const int MaterialChanceSalt = TopReachSalt + 2;

    public WaterfallsPass()
        : base("Waterfalls", 4118.666f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalWaterfallsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            ushort crackedType = input.Region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
            int right = settings.Width - Margin, end = settings.Height - Margin;
            int width = input.Geometry.Width, height = input.Geometry.Height;
            ulong[][] wet = LiquidSettlement.CurrentWetColumns(input);
            // 瀑布不改变湿格。只合并能从雪冰列进入的连续水面，不能在页界截断铺冰。
            LiquidSettlement.State drain = input.Region.RequireLayer(ChunkGenerator.RegionalRemoveWaterFromSandVersion).LiquidQueue;
            ulong[] ice = drain.IceColumns ?? throw new InvalidOperationException("Missing ice floor candidates.");
            List<(int Left, int Right)> runs = drain.IceRuns;
            int[] ends = new int[settings.Height];
            for (int page = 0; page < ice.Length; page++)
            for (ulong bits = ice[page]; bits != 0; bits &= bits - 1)
            {
                int x = page * 64 + BitOperations.TrailingZeroCount(bits);
                if (x >= settings.Width || wet[x] is not ulong[] words) continue;
                ulong carry = 0;
                for (int word = 0; word < words.Length; word++)
                {
                    ulong value = words[word];
                    ulong heads = value & ~((value << 1) | carry);
                    carry = value >> 63;
                    for (; heads != 0; heads &= heads - 1)
                    {
                        int y = word * 64 + BitOperations.TrailingZeroCount(heads);
                        if (y >= ends.Length || ends[y] > x) continue;
                        ulong mask = 1UL << (y & 63);
                        int first = x, last = x + 1;
                        while (first > 0 && ((wet[first - 1]?[word] ?? 0) & mask) != 0) first--;
                        while (last < settings.Width && ((wet[last]?[word] ?? 0) & mask) != 0) last++;
                        ends[y] = last;
                        while (runs.Count > 0 && runs[^1].Right >= first)
                        {
                            first = Math.Min(first, runs[^1].Left);
                            last = Math.Max(last, runs[^1].Right);
                            runs.RemoveAt(runs.Count - 1);
                        }
                        runs.Add((first, last));
                    }
                }
            }
            foreach ((int first, int last) in runs)
                drain.IceRadius = Math.Max(drain.IceRadius, 3 + (last - first + 2 * RegionalTerrain.FrameDepthLimit + 8) / width);
            HashSet<ChunkCoord> owners = new();
            (int Left, int Right, int Top, int Bottom)[] bounds = new (int, int, int, int)[((settings.Width + width - 1) / width) * input._rows];
            // 每个湿字只登记左右两格可能受影响的页。第一遍只改变半砖，第二遍仍可用同一份液体索引。
            for (int x = Margin - 2; x < right + 2; x++)
            {
                if (wet[x] is not ulong[] words) continue;
                int leftPage = Math.Max(Margin, x - 2) / width, rightPage = Math.Min(right - 1, x + 2) / width;
                for (int word = 0; word < words.Length; word++)
                {
                    ulong bits = words[word];
                    if (bits == 0) continue;
                    int first = Math.Max(Margin, word * 64 + BitOperations.TrailingZeroCount(bits));
                    int last = Math.Min(end - 1, word * 64 + BitOperations.Log2(bits));
                    if (first > last) continue;
                    for (int column = leftPage; column <= rightPage; column++)
                    for (int page = first / height; page <= last / height; page++)
                    {
                        ref (int Left, int Right, int Top, int Bottom) area = ref bounds[column * input._rows + page];
                        if (area.Bottom == 0)
                        {
                            area = (x, x, first, last);
                            owners.Add(new ChunkCoord(column, page));
                        }
                        area.Right = x;
                        area.Top = Math.Min(area.Top, first);
                        area.Bottom = Math.Max(area.Bottom, last);
                    }
                }
            }
            foreach (ChunkCoord owner in owners)
            {
                int left = (int)input.Geometry.GetChunkStartX(owner), top = input.Geometry.GetChunkStartY(owner);
                int first = Math.Max(Margin, top), last = Math.Min(end, top + height);
                // 从湿列到候选、从候选到支撑各至多两格。只给真正越过页边的读带保留前态。
                (int minX, int maxX, int minY, int maxY) = bounds[(int)owner.X * input._rows + owner.Y];
                int leftPage = (Math.Max(left, minX - 2) - 2) / width;
                int rightPage = Math.Min(settings.Width - 1, Math.Min(left + width - 1, maxX + 2) + 2) / width;
                int earliest = Math.Max(first, minY);
                int latest = Math.Min(last, maxY + 1);
                if (earliest < first + Margin - 1)
                for (int x = Math.Max(Math.Max(Margin, left), minX - 1); x < Math.Min(Math.Min(right, left + width), maxX + 2); x++)
                {
                    ulong[]? a = wet[x - 1], b = wet[x + 1];
                    if (a == null && b == null) continue;
                    // 页首19格没有可能的锤击，就不会调用PreviousPound，上一页的长湿段无需回溯。
                    int startWord = first >> 6, shift = first & 63;
                    ulong head = ((a?[startWord] ?? 0) | (b?[startWord] ?? 0)) >> shift;
                    if (shift + Margin - 1 > 64 && startWord + 1 < (a ?? b)!.Length)
                        head |= ((a?[startWord + 1] ?? 0) | (b?[startWord + 1] ?? 0)) << (64 - shift);
                    if ((head & ((1UL << (Margin - 1)) - 1)) == 0) continue;
                    int row = first;
                    // 连续的湿段不逐格回退，只查相邻候选间是否存在至少20格的断点。
                    while (row > Margin)
                    {
                        int word = (row - 1) >> 6;
                        int high = (row - 1) & 63;
                        ulong bits = ((a?[word] ?? 0) | (b?[word] ?? 0)) << (63 - high);
                        if (bits == 0 && word > 0 && high < Margin - 1)
                        {
                            word--;
                            high = 63;
                            bits = (a?[word] ?? 0) | (b?[word] ?? 0);
                        }
                        if (bits == 0) break;
                        int gap = BitOperations.LeadingZeroCount(bits);
                        int previous = word * 64 + high - gap;
                        if (row - previous >= Margin) break;
                        row = Math.Max(Margin, previous + 1 - BitOperations.LeadingZeroCount(~(bits << gap)));
                    }
                    earliest = Math.Min(earliest, row);
                }
                for (int page = leftPage; page <= rightPage; page++)
                for (int row = (earliest - Margin + 1) / height; row <= Math.Min(settings.Height - 1, latest + Margin - 1) / height; row++)
                    if (page != owner.X || row != owner.Y) input.DeclareNeighbor(owner, new ChunkCoord(page, row));
            }
            input.VisitFootprint = (owner, visit) =>
            {
                int left = (int)input.Geometry.GetChunkStartX(owner), top = input.Geometry.GetChunkStartY(owner);
                int first = Math.Max(Margin, top), last = Math.Min(end, top + height);
                for (int offset = 1; offset <= 2; offset++)
                for (int x = Math.Max(Margin, left); x < Math.Min(right, left + width); x++)
                for (int word = first >> 6; word <= (last - 1) >> 6; word++)
                {
                    ulong bits = (wet[x - offset]?[word] ?? 0) | (wet[x + offset]?[word] ?? 0);
                    if (word == first >> 6) bits &= ulong.MaxValue << (first & 63);
                    if (word == (last - 1) >> 6) bits &= ulong.MaxValue >> (63 - ((last - 1) & 63));
                    for (; bits != 0; bits &= bits - 1) visit(x, word * 64 + BitOperations.TrailingZeroCount(bits));
                }
            };
            input.BindSource(owners, (_, owner) =>
            {
                int left = (int)input.Geometry.GetChunkStartX(owner), top = input.Geometry.GetChunkStartY(owner);
                int first = Math.Max(Margin, top), last = Math.Min(end, top + height);
                TileSnapshot[] tiles = input._blocks[input.BufferSlot(input.TargetSlot)]!.Tiles;
                Span<(int Y, bool Half)> pending = stackalloc (int, bool)[height];
                (int minX, int maxX, int minY, int maxY) = bounds[input.TargetSlot];
                int start = Math.Max(first, minY), stop = Math.Min(last, maxY + 1);
                for (int x = Math.Max(Math.Max(Margin, left), minX - 2); x < Math.Min(Math.Min(right, left + width), maxX + 3); x++)
                {
                    int column = (x - left) * height, count = 0;
                    int prior = -Margin;
                    bool checkedPrefix = first == Margin;
                    for (int word = start >> 6; word <= (stop - 1) >> 6; word++)
                    {
                        ulong near = (wet[x - 1]?[word] ?? 0) | (wet[x + 1]?[word] ?? 0);
                        ulong far = (wet[x - 2]?[word] ?? 0) | (wet[x + 2]?[word] ?? 0);
                        ulong bits = near | far;
                        if (word == first >> 6) bits &= ulong.MaxValue << (first & 63);
                        if (word == (last - 1) >> 6) bits &= ulong.MaxValue >> (63 - ((last - 1) & 63));
                        for (; bits != 0; bits &= bits - 1)
                        {
                            int bit = BitOperations.TrailingZeroCount(bits), y = word * 64 + bit;
                            int index = column + y - top;
                            ref readonly TileSnapshot center = ref tiles[index];
                            if (!WaterfallSolid(in center)) continue;
                            // 两轮都要求下方实心。边缘只在本页一侧不能排除落点时借邻列。
                            if (y + 1 < last && !WaterfallSolid(in tiles[index + 1])) continue;
                            if (x == left && WaterfallSolid(in tiles[index + height]) ||
                                x == left + width - 1 && WaterfallSolid(in tiles[index - height])) continue;
                            ref readonly TileSnapshot a = ref (x > left ? ref tiles[index - height] : ref input.Cell(x - 1, y));
                            ref readonly TileSnapshot b = ref (x + 1 < left + width ? ref tiles[index + height] : ref input.Cell(x + 1, y));
                            ulong mask = 1UL << bit;
                            if ((near & mask) != 0 && !a.HasTile && !b.HasTile)
                            {
                                int from = EligibleStart(x, y);
                                if (from >= 0 && !checkedPrefix && from < first) prior = PreviousPound(x, first);
                                if (from >= 0) checkedPrefix = true;
                                if (from >= 0 && prior < from)
                                {
                                    prior = y;
                                    input.Cell(x, y, true).HalfBlock = true;
                                    continue;
                                }
                            }
                            // 第一轮要求两侧都为空，不可能在实心中心旁新造半砖。第二轮也不能跨实心邻格传递。
                            if ((far & mask) == 0 || center.TileType is 48 or 232 || !(a.HalfBlock || b.HalfBlock)) continue;
                            bool poundLeft = a.HalfBlock && !WaterfallSolid(in b) && input.Cell(x - 2, y).LiquidAmount > 0;
                            bool poundRight = b.HalfBlock && !WaterfallSolid(in a) && input.Cell(x + 2, y).LiquidAmount > 0;
                            if (poundLeft || poundRight) pending[count++] = (y, poundLeft != poundRight);
                        }
                    }
                    // 仅最后一格的第二轮候选可能依赖下一页首行的第一轮锤击。此时本列尚未写入第二轮。
                    if (count > 0 && pending[count - 1].Y == last - 1 && last < end &&
                        (((wet[x - 1]?[last >> 6] ?? 0) | (wet[x + 1]?[last >> 6] ?? 0)) & (1UL << (last & 63))) != 0 &&
                        EligibleStart(x, last) >= 0) count--;
                    foreach ((int y, bool half) in pending[..count])
                    {
                        ref readonly TileSnapshot below = ref (y + 1 < last ? ref tiles[column + y + 1 - top] : ref input.Cell(x, y + 1));
                        if (WaterfallSolid(in below) && CanPound(x, y)) input.Cell(x, y, true).HalfBlock = half;
                    }
                }
            });

            // 每个落点仅依赖上一次获准的锤击。只有本页首个有效落点触及上页才回溯。
            int PreviousPound(int x, int first)
            {
                int cursor = first, earliest = first - Margin + 1, prior = -Margin;
                List<(int Y, int From)>? chain = null;
                while (cursor > Margin && cursor > earliest)
                {
                    int word = (cursor - 1) >> 6;
                    ulong bits = ((wet[x - 1]?[word] ?? 0) | (wet[x + 1]?[word] ?? 0)) & (ulong.MaxValue >> (63 - ((cursor - 1) & 63)));
                    cursor = word * 64;
                    while (bits != 0)
                    {
                        int y = cursor + BitOperations.Log2(bits);
                        if (y < earliest || y < Margin) break;
                        bits ^= 1UL << (y & 63);
                        int from = EligibleStart(x, y);
                        if (from < 0) continue;
                        (chain ??= new()).Add((y, from));
                        earliest = Math.Min(earliest, from);
                    }
                }
                for (int i = (chain?.Count ?? 0) - 1; i >= 0; i--)
                    if (prior < chain![i].From) prior = chain[i].Y;
                return prior;
            }

            int EligibleStart(int x, int y)
            {
                int start = -1;
                ref readonly TileSnapshot center = ref input.Cell(x, y);
                if (WaterfallSolid(in center) && !input.Cell(x - 1, y).HasTile && WaterfallSolid(in input.Cell(x, y + 1)) &&
                    !input.Cell(x + 1, y).HasTile && (input.Cell(x - 1, y).LiquidAmount != 0 || input.Cell(x + 1, y).LiquidAmount != 0))
                {
                    ChunkRandomState source = new(settings.Seed, input.PlantGlobalX(x));
                    int from = y - source.HashRange(y, TopReachSalt, 8, Margin);
                    int to = y + source.HashRange(y, BottomReachSalt, 8, Margin);
                    bool clear = center.TileType is not (75 or 76) || source.HashRange(y, MaterialChanceSalt, 0, 10) == 0;
                    for (int row = from; clear && row <= to; row++) clear = !input.Cell(x, row).HalfBlock;
                    if (clear && CanPound(x, y)) start = from;
                }
                return start;
            }

            bool WaterfallSolid(in TileSnapshot tile)
            {
                return tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 && tile.TileType is not (190 or 191 or 192) &&
                    tile.TileType != crackedType && SolidGenerationMaterial(tile.TileType);
            }

            bool CanPound(int x, int y)
            {
                TileSnapshot tile = input.Cell(x, y), above = input.Cell(x, y - 1);
                bool allowed = tile.TileType is not (10 or 30 or 48 or 137 or 138 or 190 or 232 or 380 or 387 or 388 or 476 or 484 or 664 or 665);
                if (above.HasTile)
                {
                    ushort type = above.TileType;
                    if (type is 21 or 26 or 77 or 88 or 235 or 237 or 441 or 467 or 468 or 470 or 475 or 488 or 597) allowed = false;
                    else if (tile.TileType != type && type is 5 or 72 or 583 or 584 or 585 or 586 or 587 or 588 or 589 or 596 or 616 or 634)
                        allowed &= type != 72 && (above.FrameY >= 198 || above.FrameX == 66 && above.FrameY is >= 0 and <= 44 || above.FrameX == 88 && above.FrameY is >= 66 and <= 110);
                    else if (type == 323 && tile.TileType != type && above.FrameX is 66 or 220) allowed = false;
                    else if (type == 80 && tile.TileType != type && above.FrameX / 18 is 0 or 1 or 4 or 5) allowed = false;
                }
                if (allowed && tile.TileType == 235)
                {
                    int left = x - tile.FrameX % 54 / 18;
                    for (int col = left; col < left + 3; col++)
                    {
                        ref readonly TileSnapshot support = ref input.Cell(col, y - 1);
                        if (support.HasTile && support.TileType is 21 or 88 or 441 or 467 or 468 or 470 or 475) allowed = false;
                    }
                }
                return allowed;
            }
        });
    }
}
