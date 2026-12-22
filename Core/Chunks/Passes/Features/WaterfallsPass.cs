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
            // 每个湿字只登记左右两格可能受影响的页。第一遍只改变半砖，第二遍仍可用同一份液体索引。
            for (int x = Margin - 2; x < right + 2; x++)
            {
                if (wet[x] is not ulong[] words) continue;
                int leftPage = Math.Max(Margin, x - 2) / width, rightPage = Math.Min(right - 1, x + 2) / width;
                int lastPage = -1;
                for (int word = 0; word < words.Length; word++)
                {
                    ulong bits = words[word];
                    if (bits == 0) continue;
                    int first = Math.Max(Margin, word * 64 + BitOperations.TrailingZeroCount(bits));
                    int last = Math.Min(end - 1, word * 64 + BitOperations.Log2(bits));
                    if (first > last) continue;
                    for (int page = Math.Max(lastPage + 1, first / height); page <= last / height; page++)
                    {
                        owners.Add(new ChunkCoord(leftPage, page));
                        if (rightPage != leftPage) owners.Add(new ChunkCoord(rightPage, page));
                    }
                    lastPage = last / height;
                }
            }
            foreach (ChunkCoord owner in owners)
            {
                int left = (int)input.Geometry.GetChunkStartX(owner), top = input.Geometry.GetChunkStartY(owner);
                int first = Math.Max(Margin, top), last = Math.Min(end, top + height);
                int leftPage = Math.Max(0, left - 3) / width, rightPage = Math.Min(settings.Width - 1, left + width + 2) / width;
                int earliest = first;
                for (int x = Math.Max(Margin, left - 1); x < Math.Min(right, left + width + 1); x++)
                {
                    ulong[]? a = wet[x - 1], b = wet[x + 1];
                    if (a == null && b == null) continue;
                    // 页首19格没有可能的锤击，就不会调用 PreviousPound，上一页的长湿段无需回溯。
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
                for (int row = (earliest - Margin + 1) / height; row <= Math.Min(settings.Height - 1, last + Margin - 1) / height; row++)
                    if (page != owner.X || row != owner.Y) input.DeclareNeighbor(owner, new ChunkCoord(page, row));
            }
            input.VisitFootprint = (owner, visit) => Project(owner, visit);
            input.BindSource(owners, (_, owner) => Project(owner, null));

            void Project(ChunkCoord owner, Action<int, int>? visit)
            {
                int left = (int)input.Geometry.GetChunkStartX(owner), top = input.Geometry.GetChunkStartY(owner);
                int first = Math.Max(Margin, top), last = Math.Min(end, top + height);
                HashSet<(int X, int Y)>? border = null;
                for (int x = Math.Max(Margin, left - 1); x < Math.Min(right, left + width + 1); x++)
                {
                    bool inside = x >= left && x < left + width;
                    if (visit != null && !inside) continue;
                    int begin = first;
                    int stop = visit == null && inside && last < end ? last + 1 : last;
                    int prior = -Margin;
                    bool checkedPrefix = first == Margin;
                    for (int word = begin >> 6; word <= (stop - 1) >> 6; word++)
                    {
                        ulong bits = (wet[x - 1]?[word] ?? 0) | (wet[x + 1]?[word] ?? 0);
                        if (word == begin >> 6) bits &= ulong.MaxValue << (begin & 63);
                        if (word == (stop - 1) >> 6) bits &= ulong.MaxValue >> (63 - ((stop - 1) & 63));
                        for (; bits != 0; bits &= bits - 1)
                        {
                            int y = word * 64 + BitOperations.TrailingZeroCount(bits);
                            if (visit != null) { visit(x, y); continue; }
                            int from = EligibleStart(x, y);
                            if (from < 0 || prior >= from) continue;
                            if (!checkedPrefix && from < first)
                            {
                                prior = PreviousPound(x, first);
                                checkedPrefix = true;
                                if (prior >= from) continue;
                            }
                            checkedPrefix = true;
                            prior = y;
                            if (inside && y >= first && y < last) input.Cell(x, y, true).HalfBlock = true;
                            else if (y >= first) (border ??= new()).Add((x, y));
                        }
                    }
                }
                // 第二遍只能锤击两侧均不实心的中心，已锤击的格不会改变下一个实心中心的判定。
                for (int x = Math.Max(Margin, left); x < Math.Min(right, left + width); x++)
                for (int word = first >> 6; word <= (last - 1) >> 6; word++)
                {
                    ulong bits = (wet[x - 2]?[word] ?? 0) | (wet[x + 2]?[word] ?? 0);
                    if (word == first >> 6) bits &= ulong.MaxValue << (first & 63);
                    if (word == (last - 1) >> 6) bits &= ulong.MaxValue >> (63 - ((last - 1) & 63));
                    for (; bits != 0; bits &= bits - 1)
                    {
                        int y = word * 64 + BitOperations.TrailingZeroCount(bits);
                        if (visit != null) { visit(x, y); continue; }
                        ref readonly TileSnapshot center = ref input.Cell(x, y);
                        if (center.TileType is 48 or 232 || !WaterfallSolid(in center) || !WaterfallSolid(in input.Cell(x, y + 1)) || border?.Contains((x, y + 1)) == true) continue;
                        ref readonly TileSnapshot a = ref input.Cell(x - 1, y);
                        ref readonly TileSnapshot b = ref input.Cell(x + 1, y);
                        bool halfLeft = a.HalfBlock || border?.Contains((x - 1, y)) == true;
                        bool halfRight = b.HalfBlock || border?.Contains((x + 1, y)) == true;
                        bool poundLeft = (halfRight || !WaterfallSolid(in b)) && halfLeft && input.Cell(x - 2, y).LiquidAmount > 0;
                        bool poundRight = (halfLeft || !WaterfallSolid(in a)) && halfRight && input.Cell(x + 2, y).LiquidAmount > 0;
                        if ((poundLeft || poundRight) && CanPound(x, y)) input.Cell(x, y, true).HalfBlock = poundLeft != poundRight;
                    }
                }
            }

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
