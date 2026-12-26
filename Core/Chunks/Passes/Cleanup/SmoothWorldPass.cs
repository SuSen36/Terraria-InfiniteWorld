using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;

/// <summary>
/// 第55项的两轮改形都读取前面已改写的邻格。削块与补块还会扩展后续候选。
/// </summary>
public sealed class SmoothWorldPass : ChunkGenPass
{
    internal readonly record struct CrackedBrickEffect(GlobalTilePosition Tile, ushort BrickType, bool Wet = false, ushort Liquid = default);

    internal sealed class BrickEvents
    {
        internal readonly List<CrackedBrickEffect> Effects = new();
        internal int Published;
    }

    private readonly int _regionalVersion;

    public SmoothWorldPass() : this(0)
    {
    }

    public SmoothWorldPass(int regionalVersion)
        : base("Smooth World", 5841.608f,
            category: PassCategory.CleanupAndFraming,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.VanillaSequential)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    // 只借当前事件页的实时列。跨页仍由Cell按母本的短路顺序取前态，所有写入仍走原脏标路径。
    internal readonly struct EventColumn
    {
        private readonly PassLayer _layer;
        private readonly TileSnapshot[] _tiles;
        private readonly int _x, _start, _offset, _height;

        internal EventColumn(PassLayer layer, (int X, int Y) at)
        {
            _layer = layer;
            _x = at.X;
            (int column, _offset) = layer._columnIndex[_x];
            (int row, int cell) = layer._rowIndex[at.Y];
            _start = at.Y - cell;
            _height = layer.Geometry.Height;
            int slot = layer.BufferSlot(column + row);
            JungleBlock page = layer._blocks[slot] ??= layer.LoadInput(layer.Geometry.GetChunkCoord(_x, at.Y));
            _tiles = page.Tiles;
        }

        internal int Start => _start;
        internal int End => _start + _height;
        internal ref readonly TileSnapshot this[int dx, int y]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                int row = y - _start;
                int index = _offset + dx * _height + row;
                return ref ((uint)row < (uint)_height && (uint)index < (uint)_tiles.Length
                    ? ref _tiles[index] : ref _layer.Cell(_x + dx, y));
            }
        }
    }

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, [MethodImpl(MethodImplOptions.AggressiveOptimization)] static (PassLayer layer) =>
        {
            ulong[] candidates = CollectSmoothCandidates(layer);
            int height = layer._settings.Height, words = (height + 63) / 64;
            int end = height - SmoothMargin;
            int lastWord = (end - 1) >> 6;
            // 第一轮会补块和递归重帧。只在实时页上判断暴露面，不能用入口掩码替代刚改过的邻格。
            for (int x = SmoothMargin; x < layer._settings.Width - SmoothMargin; x++)
            {
                layer.SelectEventColumn(x);
                EventColumn page = default;
                Span<ulong> column = candidates.AsSpan(x * words, words);
                for (int word = SmoothMargin / 64; word <= lastWord; word++)
                {
                    ulong remaining = ulong.MaxValue;
                    while ((column[word] & remaining) != 0)
                    {
                        int bit = BitOperations.TrailingZeroCount(column[word] & remaining);
                        int y = word * 64 + bit;
                        remaining = (ulong.MaxValue - 1) << bit;
                        if (y < SmoothMargin || y >= end) continue;
                        if (y >= page.End) page = new(layer, (x, y));
                        ref readonly TileSnapshot center = ref page[0, y];
                        bool covered = y > page.Start && page[0, y - 1].HasTile;
                        if (!covered || y + 1 == page.End || !page[0, y + 1].HasTile || center.HasTile && TileID.Sets.Conversion.Sand[center.TileType])
                            FirstSweep((x, y), in page);
                        // 第二轮只处理露顶实块和已有上坡。重帧可能改变上方支撑，不能沿用写前值。
                        if (center.Slope is not (1 or 2) && (!center.HasTile || covered && page[0, y - 1].HasTile))
                            column[word] &= ~(1UL << bit);
                    }
                }
            }

            // 第二轮只改坡面，不再增删方块。按母本逐格抽取随机数，只有命中候选时才借页。
            Random random = layer._random;
            for (int x = SmoothMargin; x < layer._settings.Width - SmoothMargin; x++)
            {
                layer.SelectEventColumn(x);
                EventColumn page = default;
                int next = SmoothMargin;
                ReadOnlySpan<ulong> column = candidates.AsSpan(x * words, words);
                for (int word = SmoothMargin / 64; word <= lastWord; word++)
                for (ulong bits = column[word]; bits != 0; bits &= bits - 1)
                {
                    int y = word * 64 + BitOperations.TrailingZeroCount(bits);
                    if (y < SmoothMargin || y >= end) continue;
                    while (next < y) { random.Next(2); next++; }
                    if (y >= page.End) page = new(layer, (x, y));
                    bool exposed = random.Next(2) == 0 && !page[0, y - 1].HasTile;
                    if (exposed || page[0, y].Slope is 1 or 2) SecondSweep((x, y, exposed), in page);
                    next = y + 1;
                }
                while (next < end) { random.Next(2); next++; }
            }

            layer.PlaceCavityLiquids();
            layer.BindEvents();

            [MethodImpl(MethodImplOptions.AggressiveOptimization)]
            void FirstSweep((int X, int Y) at, in EventColumn page)
            {
                (int i, int j) = at;
                ref readonly TileSnapshot center = ref page[0, j];
                // 削块、补块和递归重帧会原地改写中心格，后续判断不能缓存其值。
                if (center.TileType is not (48 or 137 or 232 or 191 or 151 or 274))
                {
                    if (!page[0, j - 1].HasTile && page[-1, j].TileType != 136 && page[1, j].TileType != 136)
                    {
                        ref readonly TileSnapshot left = ref page[-1, j];
                        ref readonly TileSnapshot right = ref page[1, j];
                        if (center.HasTile && SmoothSolid(center) && TileID.Sets.CanBeClearedDuringGeneration[center.TileType])
                        {
                            if (!left.HalfBlock && !right.HalfBlock && left.Slope == 0 && right.Slope == 0)
                            {
                                if (SmoothSolid(page[0, j + 1]))
                                {
                                    if (!SmoothSolid(left) && !page[-1, j + 1].HalfBlock && SmoothSolid(page[-1, j + 1]) && SmoothSolid(right) && !page[1, j - 1].HasTile)
                                    {
                                        if (layer._random.Next(2) == 0)
                                        {
                                            SetSlope(i, j, 2);
                                        }
                                        else
                                        {
                                            ToggleHalf(i, j);
                                        }
                                    }
                                    else if (!SmoothSolid(right) && !page[1, j + 1].HalfBlock && SmoothSolid(page[1, j + 1]) && SmoothSolid(left) && !page[-1, j - 1].HasTile)
                                    {
                                        if (layer._random.Next(2) == 0)
                                        {
                                            SetSlope(i, j, 1);
                                        }
                                        else
                                        {
                                            ToggleHalf(i, j);
                                        }
                                    }
                                    else if (SmoothSolid(page[1, j + 1]) && SmoothSolid(page[-1, j + 1]) && !right.HasTile && !left.HasTile)
                                    {
                                        ToggleHalf(i, j);
                                    }
                                    if (SmoothSolid(center))
                                    {
                                        if (SmoothSolid(left) && SmoothSolid(page[1, j + 2]) && !right.HasTile && !page[1, j + 1].HasTile && !page[-1, j - 1].HasTile)
                                        {
                                            RemoveSmoothTile(i, j);
                                        }
                                        else if (SmoothSolid(right) && SmoothSolid(page[-1, j + 2]) && !left.HasTile && !page[-1, j + 1].HasTile && !page[1, j - 1].HasTile)
                                        {
                                            RemoveSmoothTile(i, j);
                                        }
                                        else if (!page[-1, j + 1].HasTile && !left.HasTile && SmoothSolid(right) && SmoothSolid(page[0, j + 2]))
                                        {
                                            if (layer._random.Next(5) == 0)
                                            {
                                                RemoveSmoothTile(i, j);
                                            }
                                            else if (layer._random.Next(5) == 0)
                                            {
                                                ToggleHalf(i, j);
                                            }
                                            else
                                            {
                                                SetSlope(i, j, 2);
                                            }
                                        }
                                        else if (!page[1, j + 1].HasTile && !right.HasTile && SmoothSolid(left) && SmoothSolid(page[0, j + 2]))
                                        {
                                            if (layer._random.Next(5) == 0)
                                            {
                                                RemoveSmoothTile(i, j);
                                            }
                                            else if (layer._random.Next(5) == 0)
                                            {
                                                ToggleHalf(i, j);
                                            }
                                            else
                                            {
                                                SetSlope(i, j, 1);
                                            }
                                        }
                                    }
                                }
                                if (SmoothSolid(center) && !left.HasTile && !right.HasTile)
                                {
                                    RemoveSmoothTile(i, j);
                                }
                            }
                        }
                        else if (!center.HasTile && (left.HasTile || right.HasTile) &&
                            page[0, j + 1].TileType is not (151 or 274))
                        {
                            ushort rightType = right.TileType;
                            if (rightType is not (190 or 48 or 232) && SmoothSolid(page[-1, j + 1]) && SmoothSolid(right) && !left.HasTile && !page[1, j - 1].HasTile)
                            {
                                PlaceSmoothTile(i, j, rightType == 495 ? rightType : page[0, j + 1].TileType);
                                if (layer._random.Next(2) == 0)
                                {
                                    SetSlope(i, j, 2);
                                }
                                else
                                {
                                    ToggleHalf(i, j);
                                }
                            }
                            ushort leftType = left.TileType;
                            if (leftType is not (190 or 48 or 232) && SmoothSolid(page[1, j + 1]) && SmoothSolid(left) && !right.HasTile && !page[-1, j - 1].HasTile)
                            {
                                PlaceSmoothTile(i, j, leftType == 495 ? leftType : page[0, j + 1].TileType);
                                if (layer._random.Next(2) == 0)
                                {
                                    SetSlope(i, j, 1);
                                }
                                else
                                {
                                    ToggleHalf(i, j);
                                }
                            }
                        }
                    }
                    else if (!page[0, j + 1].HasTile && layer._random.Next(2) == 0 && SmoothSolid(center) && !page[-1, j].HalfBlock && !page[1, j].HalfBlock && page[-1, j].Slope == 0 && page[1, j].Slope == 0 && SmoothSolid(page[0, j - 1]))
                    {
                        if (SmoothSolid(page[-1, j]) && !SmoothSolid(page[1, j]) && SmoothSolid(page[-1, j - 1]))
                        {
                            SetSlope(i, j, 3);
                        }
                        else if (SmoothSolid(page[1, j]) && !SmoothSolid(page[-1, j]) && SmoothSolid(page[1, j - 1]))
                        {
                            SetSlope(i, j, 4);
                        }
                    }
                    if (center.HasTile && TileID.Sets.Conversion.Sand[center.TileType])
                    {
                        SmoothSurfaceSand(layer, (i, j), CanShape(i, j));
                    }
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveOptimization)]
            void SecondSweep((int X, int Y, bool Exposed) at, in EventColumn page)
            {
                (int k, int l, bool exposed) = at;
                ref readonly TileSnapshot center = ref page[0, l];
                if (exposed && center.TileType is not (137 or 48 or 232 or 191 or 151 or 274 or 75 or 76) &&
                    SmoothSolid(center) && page[-1, l].TileType != 137 && page[1, l].TileType != 137)
                {
                    bool supported = SmoothSolid(page[0, l + 1]);
                    if (supported && SmoothSolid(page[1, l]) && !page[-1, l].HasTile)
                    {
                        SetSlope(k, l, 2);
                    }
                    if (supported && SmoothSolid(page[-1, l]) && !page[1, l].HasTile)
                    {
                        SetSlope(k, l, 1);
                    }
                }
                if (center.Slope == 1 && !SmoothSolid(page[-1, l]))
                {
                    SetSlope(k, l);
                    ToggleHalf(k, l);
                }
                if (center.Slope == 2 && !SmoothSolid(page[1, l]))
                {
                    SetSlope(k, l);
                    ToggleHalf(k, l);
                }
            }

            void RemoveSmoothTile(int x, int y)
            {
                ref TileSnapshot tile = ref layer.Cell(x, y);
                if (!tile.HasTile || !layer.SmoothCanKill(x, y)) return;
                ushort type = tile.TileType;
                // KillTile在专服仍逐粒选择灰尘种类，这些分支与地形共用genRand。
                int dustSamples = type switch
                {
                    2 or 23 or 25 or 37 or 58 or 76 or 109 or 204 or 370 or 385 or 477 or 478 or 492 or 633 or 641 or 661 or 684 => 10,
                    _ => 0
                };
                for (int i = 0; i < dustSamples; i++) layer._random.Next();
                layer.Cell(x, y, true);
                if (type is >= 481 and <= 483)
                {
                    long globalX = checked(layer._geometry.GetChunkStartX(new ChunkCoord(layer._firstChunk, 0)) + x);
                    ReadOnlySpan<(int X, int Y)> offsets = [(-1,0),(1,0),(0,-1),(0,1),(-1,-1),(1,-1),(-1,1),(1,1)];
                    for (int direction = 0; direction < offsets.Length; direction++)
                    {
                        (int dx, int dy) = offsets[direction];
                        TileSnapshot neighbor = layer.Cell(x + dx, y + dy);
                        if (neighbor.HasTile && layer._random.Next(direction == 2 ? 3 : 6) == 0 && neighbor.TileType is >= 481 and <= 483)
                        {
                            tile.HasTile = false;
                            RemoveSmoothTile(x + dx, y + dy);
                            (layer.BrickEvents ??= new BrickEvents()).Effects.Add(new(new GlobalTilePosition(checked(globalX + dx), y + dy), 0));
                        }
                    }
                    // 10×10碎砖弹的湿碰撞底边为格内第11像素。发布时窗口液面可能已改变。
                    TileSnapshot liquid = tile;
                    bool wet = liquid.LiquidAmount > 80;
                    if (liquid.LiquidAmount == 0 && tile.HasTile && tile.Slope != 0)
                    {
                        liquid = layer.Cell(x, y - 1);
                        wet = liquid.LiquidAmount > 0;
                    }
                    (layer.BrickEvents ??= new BrickEvents()).Effects.Add(new(new GlobalTilePosition(globalX, y), type, wet, liquid.LiquidType));
                }
                tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
                tile.FrameX = tile.FrameY = -1;
                tile.Slope = tile.TileColor = tile.TileFrameNumber = 0;
                if (type == 58 && y > layer._settings.Height - 200 || type == 230 && layer._settings.Good && layer._random.Next(2) == 0)
                {
                    tile.LiquidType = (ushort)LiquidID.Lava;
                    tile.LiquidAmount = 128;
                }
                if (layer._settings.StructureRules.BlocksWaterDrawing(type)) layer.SquareWallFrame(x, y);
                tile.TileType = 0;
                for (int col = x - 1; col <= x + 1; col++)
                    for (int row = y - 1; row <= y + 1; row++) layer.SmoothFrame(col, row, col == x && row == y);
                ExtendContour(x, y);
            }

            void PlaceSmoothTile(int x, int y, ushort material)
            {
                ref TileSnapshot tile = ref layer.Cell(x, y, true);
                if (material is 2 or 23 or 60 or 70 or 109 or 199 or 633 or 661 or 662) return;
                if ((tile.LiquidAmount != 0 || tile.CheckingLiquid) && (material is 3 or 4 or 24 or 27 or 32 or 51 or 69 or 72 or 201 or 352 or 529 or 624 or 637 or 656 || TileID.Sets.TreeSapling[material])) return;
                if (TileID.Sets.ResetsHalfBrickPlacementAttempt[material])
                {
                    tile.HalfBlock = false;
                    tile.FrameX = tile.FrameY = 0;
                }
                tile.HasTile = true;
                tile.TileType = material;
                if (layer._settings.Anniversary && !layer._settings.Remix && material is 53 or 396 or 397) tile.TileColor = 7;
                if (layer._settings.StructureRules.BlocksWaterDrawing(material)) layer.SquareWallFrame(x, y);
                for (int col = x - 1; col <= x + 1; col++)
                    for (int row = y - 1; row <= y + 1; row++) layer.SmoothFrame(col, row, col == x && row == y);
                ExtendContour(x, y);
            }

            void ExtendContour(int x, int y)
            {
                int first = (y - 2) >> 6, last = (y + 2) >> 6;
                ulong low = ulong.MaxValue << ((y - 2) & 63);
                ulong high = ulong.MaxValue >> (63 - ((y + 2) & 63));
                if (first == last) low &= high;
                for (int col = x - 2; col <= x + 2; col++)
                {
                    candidates[col * words + first] |= low;
                    if (first != last) candidates[col * words + last] |= high;
                }
            }

            static bool SmoothSolid(in TileSnapshot tile) => tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 &&
                SolidGenerationMaterial(tile.TileType) && tile.TileType != 137;
            // 母本按当前材料和上方支撑判断，不按地牢历史写集拒绝坡面与碎砖反应。
            bool CanShape(int x, int y) =>
                layer.Cell(x, y).TileType is not (10 or 30 or 48 or 137 or 138 or 190 or 232 or 380 or 387 or 388 or 476 or 484 or 664 or 665)
                && (!layer.Cell(x, y - 1).HasTile || !TileID.Sets.PreventsTileHammeringIfOnTopOfIt[layer.Cell(x, y - 1).TileType]) && layer.SmoothCanKill(x, y);
            void SetSlope(int x, int y, byte slope = 0)
            {
                if (CanShape(x, y))
                {
                    ref TileSnapshot tile = ref layer.Cell(x, y, true);
                    tile.HalfBlock = false;
                    tile.Slope = slope;
                }
            }
            void ToggleHalf(int x, int y)
            {
                if (CanShape(x, y))
                {
                    ref TileSnapshot tile = ref layer.Cell(x, y, true);
                    tile.HalfBlock = !tile.HalfBlock;
                }
            }
        });
    }

    private static ulong[] CollectSmoothCandidates(PassLayer layer)
    {
        int width = layer.Region.Settings.Width, height = layer.Region.Settings.Height;
        int words = (height + 63) / 64;
        (ulong[] active, ulong[] special, ulong[] candidates) = layer.ReadContourInput(SmoothMargin - 2);
        // 先沿列扩展两格，再合并左右各两列。跨字的两位来自相邻字，不能在扩展前裁掉边界外的轮廓。
        int lastRow = height - SmoothMargin - 1;
        int lastWord = lastRow / 64;
        for (int x = SmoothMargin - 2; x < width - SmoothMargin + 2; x++)
        {
            ReadOnlySpan<ulong> column = active.AsSpan(x * words, words);
            Span<ulong> edges = special.AsSpan(x * words, words);
            for (int word = 0; word < words; word++)
            {
                ulong current = column[word];
                ulong above = current << 1 | (word == 0 ? 0UL : column[word - 1] >> 63);
                edges[word] |= (current ^ above) | (current ^ active[(x - 1) * words + word]);
            }
            for (int word = SmoothMargin / 64; word <= lastWord; word++)
            {
                ulong bits = edges[word];
                ulong expanded = bits | bits << 1 | bits << 2 | bits >> 1 | bits >> 2;
                if (word > 0) expanded |= edges[word - 1] >> 62 | edges[word - 1] >> 63;
                if (word + 1 < words) expanded |= edges[word + 1] << 62 | edges[word + 1] << 63;
                if (word == SmoothMargin / 64) expanded &= ulong.MaxValue << (SmoothMargin & 63);
                if (word == lastWord) expanded &= ulong.MaxValue >> (63 - (lastRow & 63));
                if (expanded == 0) continue;
                for (int col = x - 2; col <= x + 2; col++) candidates[col * words + word] |= expanded;
            }
        }
        return candidates;
    }

    private const int SmoothMargin = 20;

    private static void SmoothSurfaceSand(PassLayer layer, (int X, int Y) at, bool canPound)
    {
        (int x, int y) = at;
        if (canPound && x >= 20 && x < layer._settings.Width - 20 && y >= 20 && y < layer._settings.Height - 20)
        {
            TileSnapshot tile = layer.Cell(x, y);
            if (tile.HasTile && !tile.Inactive && tile.TileType is 53 or 112 or 116 or 234)
            {
                TileSnapshot above = layer.Cell(x, y - 1), below = layer.Cell(x, y + 1);
                TileSnapshot left = layer.Cell(x - 1, y), right = layer.Cell(x + 1, y);
                int mask = (above.HasTile && !above.Inactive ? 8 : 0) |
                    (below.HasTile && !below.Inactive && (below.TileType != 137 && SolidGenerationMaterial(below.TileType)) ? 4 : 0) |
                    (left.HasTile && !left.Inactive && (left.TileType != 137 && SolidGenerationMaterial(left.TileType)) ? 2 : 0) |
                    (right.HasTile && !right.Inactive && (right.TileType != 137 && SolidGenerationMaterial(right.TileType)) ? 1 : 0);
                bool unchanged = mask is 9 or 10 && !(above.TileType != 137 && SolidGenerationMaterial(above.TileType));
                byte slope = mask switch { 10 => 3, 9 => 4, 6 => 1, 5 => 2, _ => 0 };
                if (!unchanged && (tile.Slope != slope || tile.HalfBlock != (mask == 4)))
                {
                    tile.Slope = slope;
                    tile.HalfBlock = mask == 4;
                    layer.Cell(x, y, true) = tile;
                }
            }
        }
    }
}
