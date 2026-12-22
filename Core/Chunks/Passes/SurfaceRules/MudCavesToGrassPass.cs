using System;
using System.Collections.Generic;
using System.Threading;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.BeeMaterials;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

public sealed class MudCavesToGrassPass : ChunkGenPass
{
    internal const int ClumpLimit = 20;
    private const byte SolidCell = 1, LavaCell = 2;
    private const int ScanMargin = 10, CounterMargin = 5;
    private const byte VisitedCell = 4, LargeCell = 8, ClearedCell = 16, CachedClear = 32;
    // 低六位只供泥团连通性使用。高两位一直更新到花岗岩结束，之后是蛛网只读的支撑前态。
    internal const byte Support = 64, BackWall = 128;
    private const byte Publishing = byte.MaxValue;

    public MudCavesToGrassPass()
        : base("Mud Caves To Grass", 0.8f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        Apply((ctx.Region, ctx.Geometry, ctx.RegionOwner), (ctx.Chunk.GenerationTiles, 1, ctx.Geometry.Width));
    }

    internal static void Apply((RegionalTerrain Region, ChunkGeometry Geometry, ChunkCoord Owner) area,
        (TileSnapshot[]? Tiles, int XStride, int YStride) output)
    {
        RegionalTerrain region = area.Region;
        ChunkGeometry geometry = area.Geometry;
        int ownerX = checked((int)geometry.GetChunkStartX(area.Owner)), ownerY = geometry.GetChunkStartY(area.Owner);
        int width = geometry.Width, height = geometry.Height;
        int worldWidth = region.Settings.Width, worldHeight = region.Settings.Height;
        bool bees = region.Settings.NotTheBees;
        JunglePass.JungleField jungle = region.Jungle;
        bool history = !bees && output.Tiles != null && output.YStride == 1;
        ChunkGenPipeline.RequireMudSource(region, area.Owner);
        List<int>? grass = null, clear = null;
        int firstRow = 0, endRow = height;
        // 蜂蜜世界要重做材料转换。普通世界在丛林之前没有泥块，入口泥块均由同一张写入位图投影。
        // 连通性和暴露只看前态掩码，目标行界相同时可以直接按目标排列写回两类改格。
        if (!bees && output.Tiles != null)
        {
            (int First, int End, int[] Grass, int[] Clear) edits;
            bool recorded;
            lock (jungle._clumpInputs) recorded = jungle.MudEdits.TryGetValue(area.Owner, out edits);
            if (!recorded || !history)
                (firstRow, endRow) = FindActiveRows((width, height), (output.Tiles, output.YStride));
            if (recorded && (history || (firstRow, endRow) == (edits.First, edits.End)))
            {
                foreach (int index in edits.Grass)
                {
                    int destination = history ? index : index / height + index % height * width;
                    ref TileSnapshot tile = ref output.Tiles[destination];
                    tile.TileType = TileID.JungleGrass;
                    tile.TileColor = 0;
                    tile.InvisibleBlock = tile.FullbrightBlock = false;
                }
                foreach (int index in edits.Clear)
                {
                    int destination = history ? index : index / height + index % height * width;
                    output.Tiles[destination].HasTile = false;
                }
                return;
            }
        }
        else if (!bees)
        {
            byte[] mask = ClumpInput((region.Jungle, area.Owner));
            firstRow = height;
            endRow = 0;
            for (int col = 0; col < width * height && (firstRow != 0 || endRow != height); col += height)
            {
                int row = 0;
                while (row < firstRow && (mask[col + row] & SolidCell) == 0) row++;
                firstRow = row;
                row = height - 1;
                while (row >= endRow && (mask[col + row] & SolidCell) == 0) row--;
                endRow = row + 1;
            }
            if (endRow == 0) firstRow = 0;
        }
        if (firstRow == endRow) return;

        // 目标块和历史块的排列不同，分量判定只依赖同一份丛林前态和扫描行界。
        // 只查已发布的掩码，首次装入仍从左上邻块开始。末两字节保存有效行半开区间。
        bool cacheable = width == ChunkGeometry.DefaultWidth && height == ChunkGeometry.DefaultHeight;
        bool reuse = false;
        if (cacheable)
        {
            lock (jungle._clumpInputs)
            {
                reuse = jungle._clumpInputs.TryGetValue(area.Owner, out byte[]? prior) &&
                    prior[^1] == endRow && prior[^2] == firstRow;
            }
        }
        // 普通世界的泥格只来自丛林写入。没有泥格的页和仅查询支撑的调用都只消费清块结果。
        bool clearOnly = !bees && (output.Tiles == null || !jungle.Frozen.TryGetValue(area.Owner, out JunglePass.JungleField.Page page) || !page.HasMud);
        int firstY = ownerY + firstRow, endY = Math.Min(ownerY + endRow, worldHeight);
        // 复用清块位时，草化仍需一格邻带的原始实心位和蜂蜜替换后的熔岩位。
        int margin = reuse ? 1 : ClumpLimit;
        int left = Math.Max(0, ownerX - margin), top = Math.Max(0, ownerY + firstRow - margin);
        int right = Math.Min(worldWidth, ownerX + width + margin);
        int bottom = Math.Min(worldHeight, ownerY + endRow + margin);
        // 仅清块时没有草化的八邻域依赖；复用的清除位只需本页。
        const int center = 4, allPages = (1 << 9) - 1;
        int required = allPages;
        if (!bees && cacheable)
        {
            required = reuse ? 1 << center : ClumpPages(ClumpInput((jungle, area.Owner)),
                (ownerX, ownerY, width, height, worldWidth, worldHeight));
            // 清块只依赖四连通分量；草化只在边缘实心泥格的八邻域越页。不能丢掉角上的熔岩否决。
            if (!clearOnly && required != allPages)
            {
                for (int y = firstRow; y < endRow; y++)
                {
                    IncludeMudEdge(0, y);
                    IncludeMudEdge(width - 1, y);
                }
                for (int x = 1; x < width - 1; x++)
                {
                    if (firstRow == 0) IncludeMudEdge(x, 0);
                    if (endRow == height) IncludeMudEdge(x, height - 1);
                }
            }
            if ((required & 0b000_000_111) == 0) left = Math.Max(left, ownerX);
            if ((required & 0b111_000_000) == 0) right = Math.Min(right, ownerX + width);
            if ((required & 0b001_001_001) == 0) top = Math.Max(top, ownerY);
            if ((required & 0b100_100_100) == 0) bottom = Math.Min(bottom, ownerY + height);
        }
        void IncludeMudEdge(int x, int y)
        {
            ref readonly TileSnapshot tile = ref output.Tiles![x * output.XStride + y * output.YStride];
            if (tile.HasTile && tile.TileType == TileID.Mud)
            {
                int horizontal = x == 0 ? -3 : x == width - 1 ? 3 : 0;
                int vertical = y == 0 ? -1 : y == height - 1 ? 1 : 0;
                required |= (1 << (center + horizontal)) | (1 << (center + vertical)) |
                    (1 << (center + horizontal + vertical));
            }
        }
        int stride = bottom - top + 2;
        byte[] input = new byte[(right - left + 2) * stride];
        Span<int> honeyEnds = bees ? stackalloc int[right - left] : Span<int>.Empty;
        int beeEnd = worldHeight - BeeBottomMargin;
        if (bees)
        {
            int inlandEnd = Math.Min(beeEnd, region.TerrainPassLayers.Lava + 3);
            int coastEnd = Math.Min(inlandEnd, region.WorldLayers.Rock + 1);
            for (int x = left; x < right; x++)
            {
                bool coast = (region.Profile.ClimateAt(checked(region.RegionIndex * worldWidth + x)).Type is BiomeType.Ocean or BiomeType.Beach);
                honeyEnds[x - left] = coast ? coastEnd : inlandEnd;
            }
        }

        byte[]? ownerChoices = null, ownerMask = null;
        for (int col = left; col < right;)
        {
            int localX = geometry.GetLocalX(col);
            int nextCol = Math.Min(right, col + geometry.Width - localX);
            for (int y = top; y < bottom;)
            {
                ChunkCoord key = geometry.GetChunkCoord(col, y);
                int localY = geometry.GetLocalY(y);
                int count = Math.Min(bottom - y, height - localY);
                int slot = center + (int)(key.X - area.Owner.X) * 3 + key.Y - area.Owner.Y;
                if ((required & (1 << slot)) == 0)
                {
                    y += count;
                    continue;
                }
                byte[] clump = ClumpInput((jungle, key));
                byte[]? choices = bees && y < beeEnd ? jungle.Bees.ForOwner(key) : null;
                if (key == area.Owner)
                {
                    ownerChoices = choices;
                    ownerMask = clump;
                }

                int source = localX * height + localY;
                int target = (col - left + 1) * stride + y - top + 1;
                for (int x = col; x < nextCol; x++, source += height, target += stride)
                {
                    Array.Copy(clump, source, input, target, count);
                    if (choices == null) continue;

                    int honeyCount = Math.Min(count, honeyEnds[x - left] - y);
                    for (int offset = 0; offset < honeyCount; offset++)
                    {
                        ref byte flags = ref input[target + offset];
                        if ((flags & LavaCell) != 0 && (choices[source + offset] & BeeSkip) == 0)
                            flags &= SolidCell | CachedClear;
                    }
                }
                y += count;
            }
            col = nextCol;
        }
        byte[]? publish = null;
        if (!reuse)
        {
            clear = MarkSmallClumps((input, stride, left, top, right, bottom),
                (worldWidth, worldHeight, ownerX, ownerY, clearOnly ? width : 0, height, firstY, endY));
            // 同一块只允许一次写入缓存。并发回读及行界不同的调用只使用自己的判定。
            lock (jungle._clumpInputs)
            {
                if (cacheable && ownerMask != null && ownerMask[^1] == 0)
                {
                    ownerMask[^1] = Publishing;
                    publish = ownerMask;
                }
            }
        }
        byte clearFlag = reuse ? CachedClear : ClearedCell;

        if (clearOnly && !reuse && clear != null)
        {
            if (history) clear.Sort();
            foreach (int index in clear)
            {
                if (publish != null) publish[index] = (byte)((publish[index] & ~Support) | CachedClear);
                if (output.Tiles == null) continue;
                int destination = history ? index : index / height * output.XStride + index % height * output.YStride;
                output.Tiles[destination].HasTile = false;
            }
        }
        int grassTop = Math.Max(firstY, ScanMargin), grassBottom = Math.Min(endY, worldHeight - ScanMargin);
        int inputColumn = (ownerX - left + 1) * stride + firstY - top + 1;
        int outputColumn = firstRow * output.YStride;
        int choiceColumn = firstRow;
        int columnEnd = clearOnly && !reuse ? ownerX : ownerX + width;
        for (int x = ownerX; x < columnEnd; x++, inputColumn += stride, outputColumn += output.XStride, choiceColumn += height)
        {
            int cell = inputColumn, destination = outputColumn, choiceIndex = choiceColumn;
            bool grassColumn = x >= ScanMargin && x < worldWidth - ScanMargin;
            int honeyEnd = bees ? honeyEnds[x - left] : 0;
            for (int y = firstY; y < endY; y++, cell++, destination += output.YStride, choiceIndex++)
            {
                byte choice = ownerChoices != null && y < beeEnd ? ownerChoices[choiceIndex] : BeeSkip;
                if (publish != null)
                {
                    if ((choice & (BeeSkip | BeeWall)) == BeeWall) publish[choiceIndex] |= BackWall;
                    if ((input[cell] & clearFlag) != 0) publish[choiceIndex] = (byte)((publish[choiceIndex] & ~Support) | CachedClear);
                }
                if (output.Tiles == null) continue;
                ref TileSnapshot tile = ref output.Tiles[destination];
                if ((choice & BeeSkip) == 0)
                {
                    if (tile.HasTile && !tile.Inactive)
                    {
                        tile.TileType = tile.TileType switch
                        {
                            TileID.Dirt or TileID.Mud => TileID.Mud,
                            TileID.Grass => (choice & BeeDeep) != 0 ? TileID.MushroomGrass : TileID.JungleGrass,
                            >= 63 and <= 68 => TileID.CrispyHoneyBlock,
                            TileID.Sand when (choice & BeeSand) != 0 => TileID.HoneyBlock,
                            _ when (choice & BeeDeep) != 0 => TileID.CrispyHoneyBlock,
                            _ when (choice & BeeHive) != 0 => TileID.Hive,
                            _ => tile.TileType
                        };
                    }
                    if ((choice & BeeWall) != 0) tile.WallType = HiveWall;
                    if (y < honeyEnd && tile.LiquidAmount > 0) tile.LiquidType = (ushort)LiquidID.Honey;
                }

                if (grassColumn && y >= grassTop && y < grassBottom && tile.HasTile && tile.TileType == TileID.Mud && Exposed((input, stride), cell))
                {
                    if (history) (grass ??= new()).Add(destination);
                    tile.TileType = TileID.JungleGrass;
                    tile.TileColor = 0;
                    tile.InvisibleBlock = tile.FullbrightBlock = false;
                }
                // 草化后的类型和涂层仍留在被清掉的格中。暴露判定始终读取清块前的实心位。
                if ((input[cell] & clearFlag) == 0) continue;
                if (history) (clear ??= new()).Add(destination);
                tile.HasTile = false;
            }
        }
        if (history)
        {
            lock (jungle._clumpInputs)
                jungle.MudEdits.Add(area.Owner, (firstRow, endRow, grass?.ToArray() ?? [], clear?.ToArray() ?? []));
        }
        if (publish != null)
        {
            lock (jungle._clumpInputs)
            {
                publish[^2] = (byte)firstRow;
                publish[^1] = (byte)endRow;
                Monitor.PulseAll(jungle._clumpInputs);
            }
        }
    }

    // 未被沙漠至花岗岩写过的来源只需完成泥团判定，不推进材料游标，也不借用后期图格。
    internal static byte[] ReadSupport((RegionalTerrain Region, ChunkGeometry Geometry) area, ChunkCoord key)
    {
        JunglePass.JungleField jungle = area.Region.Jungle;
        lock (jungle._clumpInputs)
        {
            byte[] mask = ClumpInput((jungle, key));
            while (mask[^1] == Publishing) Monitor.Wait(jungle._clumpInputs);
            if (mask[^1] == 0)
                Apply((area.Region, area.Geometry, key), (null, 0, 0));
            return mask;
        }
    }

    internal static byte[] ClumpInput((JunglePass.JungleField Jungle, ChunkCoord Key) input, JungleBlock? source = null)
    {
        (JunglePass.JungleField jungle, ChunkCoord key) = input;
        ChunkGenPipeline.RequireMudSource(jungle._region, key);
        lock (jungle._clumpInputs)
        {
            if (!jungle._clumpInputs.TryGetValue(key, out byte[]? cells))
            {
                // 冻结页的支撑、背墙与熔岩只取决于调色板，邻带读取无需展开完整图格页。
                if (jungle.Frozen.TryGetValue(key, out JunglePass.JungleField.Page page))
                {
                    Span<byte> flags = page.Palette.Length <= 512 ? stackalloc byte[page.Palette.Length] : new byte[page.Palette.Length];
                    for (int i = 0; i < flags.Length; i++) flags[i] = Mask(in page.Palette[i]);
                    cells = new byte[page.Indices.Length + 2];
                    for (int i = 0; i < page.Indices.Length; i++) cells[i] = flags[page.Indices[i]];
                }
                else
                {
                    source ??= jungle.ReadMudGrassSource(key, retain: true);
                    cells = new byte[source.Tiles.Length + 2];
                    for (int i = 0; i < source.Tiles.Length; i++) cells[i] = Mask(in source.Tiles[i]);
                }
                jungle._clumpInputs.Add(key, cells);
            }
            return cells;
        }

        static byte Mask(in TileSnapshot tile) => (byte)((tile.HasTile ? SolidCell | Support : 0) |
            (tile.WallType != 0 ? BackWall : 0) | (tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava ? LavaCell : 0));
    }

    private static (int First, int End) FindActiveRows((int Width, int Height) size, (TileSnapshot[] Tiles, int YStride) input)
    {
        int first = size.Height, end = size.Height;
        if (input.YStride == size.Width)
        {
            int from = 0, to = input.Tiles.Length - 1;
            while (from <= to && !input.Tiles[from].HasTile) from++;
            while (to >= from && !input.Tiles[to].HasTile) to--;
            if (from <= to) (first, end) = (from / size.Width, to / size.Width + 1);
        }
        else
        {
            end = 0;
            for (int x = 0, column = 0; x < size.Width && (first != 0 || end != size.Height); x++, column += size.Height)
            {
                int y = 0;
                while (y < first && !input.Tiles[column + y].HasTile) y++;
                first = y;

                y = size.Height - 1;
                while (y >= end && y >= first && !input.Tiles[column + y].HasTile) y--;
                if (y >= end && y >= first) end = y + 1;
            }
            if (end == 0) end = first;
        }
        return (first, end);
    }

    private static bool Exposed((byte[] Cells, int Stride) input, int center)
    {
        bool exposed = false;
        for (int column = center - input.Stride; column <= center + input.Stride; column += input.Stride)
        {
            byte above = input.Cells[column - 1], middle = input.Cells[column], below = input.Cells[column + 1];
            // 熔岩只否决当前列及之前的暴露，右侧仍可重新判定为空。
            if (((above | middle | below) & LavaCell) != 0) exposed = false;
            else if (((above & middle & below) & SolidCell) == 0) exposed = true;
        }
        return exposed;
    }

    // 页位按 X、Y 排列。只有本地四连通分量不足20格时，邻页才能改变是否清除。
    private static int ClumpPages(byte[] cells, (int X, int Y, int Width, int Height, int WorldWidth, int WorldHeight) page)
    {
        const int center = 4;
        int required = 1 << center;
        if (page.X > 0) IncludeEdge((0, 1, page.Height), -3);
        if (page.X + page.Width < page.WorldWidth) IncludeEdge(((page.Width - 1) * page.Height, 1, page.Height), 3);
        if (page.Y > 0) IncludeEdge((0, page.Height, page.Width), -1);
        if (page.Y + page.Height < page.WorldHeight) IncludeEdge((page.Height - 1, page.Height, page.Width), 1);
        return required;

        void IncludeEdge((int Start, int Step, int Length) edge, int side)
        {
            bool vertical = edge.Step == 1;
            int origin = vertical ? page.Y : page.X;
            int limit = vertical ? page.WorldHeight : page.WorldWidth;
            for (int pos = 0; pos < edge.Length;)
            {
                int first = pos;
                while (pos < edge.Length && (cells[edge.Start + pos * edge.Step] & SolidCell) != 0) pos++;
                if (pos == first)
                {
                    pos++;
                    continue;
                }
                // 母本计数器不越过世界外缘。短边段还可能连接到本页内的大块岩层。
                bool inside = origin + first >= CounterMargin && origin + pos - 1 <= limit - CounterMargin;
                if (inside && (pos - first >= ClumpLimit || LargeInside(edge.Start + first * edge.Step))) continue;
                int slot = center + side, step = vertical ? 1 : 3;
                required |= 1 << slot;
                // 分量可绕过角点进入另外两页，即使它们与本页的公共边为空。
                if (first < ClumpLimit) required |= (1 << (slot - step)) | (1 << (center - step));
                if (pos > edge.Length - ClumpLimit) required |= (1 << (slot + step)) | (1 << (center + step));
            }
        }

        bool LargeInside(int seed)
        {
            Span<int> component = stackalloc int[ClumpLimit];
            ReadOnlySpan<int> offsets = stackalloc int[] { -page.Height, page.Height, -1, 1 };
            component[0] = seed;
            int count = 1;
            for (int i = 0; i < count && count < ClumpLimit; i++)
            {
                foreach (int offset in offsets)
                {
                    int next = component[i] + offset;
                    if ((uint)next >= page.Width * page.Height || (cells[next] & SolidCell) == 0) continue;
                    int y = next % page.Height;
                    if (offset == 1 && y == 0 || offset == -1 && y == page.Height - 1) continue;
                    int x = page.X + next / page.Height;
                    if (x < CounterMargin || x > page.WorldWidth - CounterMargin || page.Y + y < CounterMargin ||
                        page.Y + y > page.WorldHeight - CounterMargin || component[..count].Contains(next)) continue;
                    component[count++] = next;
                    if (count == ClumpLimit) break;
                }
            }
            return count == ClumpLimit;
        }
    }

    private static List<int>? MarkSmallClumps((byte[] Cells, int Stride, int Left, int Top, int Right, int Bottom) input,
        (int Width, int Height, int OwnerX, int OwnerY, int CollectWidth, int PageHeight, int FirstY, int EndY) world)
    {
        List<int>? clear = null;
        // 小于20格的四连通分量至多延伸18格。从合格列段末端计数与从段首等价。
        Span<int> component = stackalloc int[ClumpLimit];
        ReadOnlySpan<int> offsets = stackalloc int[] { -input.Stride, input.Stride, -1, 1 };
        bool checkMargin = input.Left < CounterMargin || input.Right - 1 > world.Width - CounterMargin ||
            input.Top < CounterMargin || input.Bottom - 1 > world.Height - CounterMargin;
        int startY = Math.Max(input.Top, ScanMargin), endY = Math.Min(input.Bottom, world.Height - ScanMargin - 1);
        int startX = Math.Max(input.Left, ScanMargin), endX = Math.Min(input.Right, world.Width - ScanMargin);
        int column = (startX - input.Left + 1) * input.Stride + startY - input.Top + 1;
        for (int x = startX; x < endX; x++, column += input.Stride)
        {
            for (int cell = column, end = column + endY - startY; cell < end; cell++)
            {
                // 邻块的 CachedClear 不参与本次连通性判断。
                if ((input.Cells[cell] & (SolidCell | VisitedCell | LargeCell | ClearedCell)) != SolidCell) continue;
                if ((input.Cells[cell + 1] & SolidCell) != 0) continue;

                component[0] = cell;
                input.Cells[cell] |= VisitedCell;
                bool large = false;
                int count = 1;
                for (int i = 0; i < count && count < ClumpLimit && !large; i++)
                {
                    foreach (int offset in offsets)
                    {
                        int next = component[i] + offset;
                        byte flags = input.Cells[next];
                        if ((flags & (SolidCell | VisitedCell | ClearedCell)) != SolidCell) continue;
                        if (checkMargin)
                        {
                            int nextX = input.Left + next / input.Stride - 1;
                            int nextY = input.Top + next % input.Stride - 1;
                            if (nextX < CounterMargin || nextX > world.Width - CounterMargin ||
                                nextY < CounterMargin || nextY > world.Height - CounterMargin) continue;
                        }
                        if ((flags & LargeCell) != 0)
                        {
                            large = true;
                            break;
                        }
                        input.Cells[next] = (byte)(flags | VisitedCell);
                        component[count++] = next;
                        if (count == ClumpLimit) break;
                    }
                }
                byte result = large || count == ClumpLimit ? LargeCell : ClearedCell;
                for (int i = 0; i < count; i++)
                {
                    ref byte flags = ref input.Cells[component[i]];
                    flags = (byte)((flags & ~VisitedCell) | result);
                    if (result != ClearedCell || world.CollectWidth == 0) continue;
                    int localX = input.Left + component[i] / input.Stride - 1 - world.OwnerX;
                    int y = input.Top + component[i] % input.Stride - 1;
                    if ((uint)localX < (uint)world.CollectWidth && y >= world.FirstY && y < world.EndY)
                        (clear ??= new()).Add(localX * world.PageHeight + y - world.OwnerY);
                }
            }
        }
        return clear;
    }
}
