using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.WavyCavesPass;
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

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            ulong[][] candidates = CollectSmoothCandidates(layer);
            int height = layer._settings.Height;
            // 保护只在写入时检查，不裁掉轮廓候选；第二轮跳过的坐标仍须逐个推进随机流。
            for (int sweep = 0; sweep < 2; sweep++)
            {
                for (int x = SmoothMargin; x < layer._settings.Width - SmoothMargin; x++)
                {
                    layer.SelectEventColumn(x);
                    int next = SmoothMargin;
                    ulong[] column = candidates[x];
                    for (int word = SmoothMargin / 64; word <= (height - SmoothMargin - 1) / 64; word++)
                    {
                        ulong remaining = ulong.MaxValue;
                        while ((column[word] & remaining) != 0)
                        {
                            int bit = BitOperations.TrailingZeroCount(column[word] & remaining);
                            int y = word * 64 + bit;
                            remaining = (ulong.MaxValue - 1) << bit;
                            if (y < SmoothMargin || y >= height - SmoothMargin) continue;
                            if (sweep == 0) FirstSweep(x, y);
                            else
                            {
                                while (next < y) { layer._random.Next(2); next++; }
                                SecondSweep(x, y);
                                next = y + 1;
                            }
                        }
                    }
                    if (sweep == 1)
                        while (next < height - SmoothMargin) { layer._random.Next(2); next++; }
                }
            }

            layer.PlaceCavityLiquids();
            layer.BindEvents();

            void FirstSweep(int i, int j)
            {
                // 削块、补块和递归重帧会原地改写中心格，后续判断不能缓存其值。
                ref readonly TileSnapshot center = ref layer.Cell(i, j);
                if (center.TileType is not (48 or 137 or 232 or 191 or 151 or 274))
                {
                    if (!layer.Cell(i, j - 1).HasTile && layer.Cell(i - 1, j).TileType != 136 && layer.Cell(i + 1, j).TileType != 136)
                    {
                        if (SmoothSolid(i, j) && TileID.Sets.CanBeClearedDuringGeneration[center.TileType])
                        {
                            if (!layer.Cell(i - 1, j).HalfBlock && !layer.Cell(i + 1, j).HalfBlock && layer.Cell(i - 1, j).Slope == 0 && layer.Cell(i + 1, j).Slope == 0)
                            {
                                if (SmoothSolid(i, j + 1))
                                {
                                    if (!SmoothSolid(i - 1, j) && !layer.Cell(i - 1, j + 1).HalfBlock && SmoothSolid(i - 1, j + 1) && SmoothSolid(i + 1, j) && !layer.Cell(i + 1, j - 1).HasTile)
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
                                    else if (!SmoothSolid(i + 1, j) && !layer.Cell(i + 1, j + 1).HalfBlock && SmoothSolid(i + 1, j + 1) && SmoothSolid(i - 1, j) && !layer.Cell(i - 1, j - 1).HasTile)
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
                                    else if (SmoothSolid(i + 1, j + 1) && SmoothSolid(i - 1, j + 1) && !layer.Cell(i + 1, j).HasTile && !layer.Cell(i - 1, j).HasTile)
                                    {
                                        ToggleHalf(i, j);
                                    }
                                    if (SmoothSolid(i, j))
                                    {
                                        if (SmoothSolid(i - 1, j) && SmoothSolid(i + 1, j + 2) && !layer.Cell(i + 1, j).HasTile && !layer.Cell(i + 1, j + 1).HasTile && !layer.Cell(i - 1, j - 1).HasTile)
                                        {
                                            RemoveSmoothTile(i, j);
                                        }
                                        else if (SmoothSolid(i + 1, j) && SmoothSolid(i - 1, j + 2) && !layer.Cell(i - 1, j).HasTile && !layer.Cell(i - 1, j + 1).HasTile && !layer.Cell(i + 1, j - 1).HasTile)
                                        {
                                            RemoveSmoothTile(i, j);
                                        }
                                        else if (!layer.Cell(i - 1, j + 1).HasTile && !layer.Cell(i - 1, j).HasTile && SmoothSolid(i + 1, j) && SmoothSolid(i, j + 2))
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
                                        else if (!layer.Cell(i + 1, j + 1).HasTile && !layer.Cell(i + 1, j).HasTile && SmoothSolid(i - 1, j) && SmoothSolid(i, j + 2))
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
                                if (SmoothSolid(i, j) && !layer.Cell(i - 1, j).HasTile && !layer.Cell(i + 1, j).HasTile)
                                {
                                    RemoveSmoothTile(i, j);
                                }
                            }
                        }
                        else if (!center.HasTile && layer.Cell(i, j + 1).TileType is not (151 or 274))
                        {
                            ushort rightType = layer.Cell(i + 1, j).TileType;
                            if (rightType is not (190 or 48 or 232) && SmoothSolid(i - 1, j + 1) && SmoothSolid(i + 1, j) && !layer.Cell(i - 1, j).HasTile && !layer.Cell(i + 1, j - 1).HasTile)
                            {
                                PlaceSmoothTile(i, j, rightType == 495 ? rightType : layer.Cell(i, j + 1).TileType);
                                if (layer._random.Next(2) == 0)
                                {
                                    SetSlope(i, j, 2);
                                }
                                else
                                {
                                    ToggleHalf(i, j);
                                }
                            }
                            ushort leftType = layer.Cell(i - 1, j).TileType;
                            if (leftType is not (190 or 48 or 232) && SmoothSolid(i + 1, j + 1) && SmoothSolid(i - 1, j) && !layer.Cell(i + 1, j).HasTile && !layer.Cell(i - 1, j - 1).HasTile)
                            {
                                PlaceSmoothTile(i, j, leftType == 495 ? leftType : layer.Cell(i, j + 1).TileType);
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
                    else if (!layer.Cell(i, j + 1).HasTile && layer._random.Next(2) == 0 && SmoothSolid(i, j) && !layer.Cell(i - 1, j).HalfBlock && !layer.Cell(i + 1, j).HalfBlock && layer.Cell(i - 1, j).Slope == 0 && layer.Cell(i + 1, j).Slope == 0 && SmoothSolid(i, j - 1))
                    {
                        if (SmoothSolid(i - 1, j) && !SmoothSolid(i + 1, j) && SmoothSolid(i - 1, j - 1))
                        {
                            SetSlope(i, j, 3);
                        }
                        else if (SmoothSolid(i + 1, j) && !SmoothSolid(i - 1, j) && SmoothSolid(i + 1, j - 1))
                        {
                            SetSlope(i, j, 4);
                        }
                    }
                    if (TileID.Sets.Conversion.Sand[center.TileType])
                    {
                        SmoothSurfaceSand(layer, (i, j), CanShape(i, j));
                    }
                }
            }

            void SecondSweep(int k, int l)
            {
                bool exposed = layer._random.Next(2) == 0 && !layer.Cell(k, l - 1).HasTile;
                ref readonly TileSnapshot center = ref layer.Cell(k, l);
                if (exposed && center.TileType is not (137 or 48 or 232 or 191 or 151 or 274 or 75 or 76) &&
                    SmoothSolid(k, l) && layer.Cell(k - 1, l).TileType != 137 && layer.Cell(k + 1, l).TileType != 137)
                {
                    bool supported = SmoothSolid(k, l + 1);
                    if (supported && SmoothSolid(k + 1, l) && !layer.Cell(k - 1, l).HasTile)
                    {
                        SetSlope(k, l, 2);
                    }
                    if (supported && SmoothSolid(k - 1, l) && !layer.Cell(k + 1, l).HasTile)
                    {
                        SetSlope(k, l, 1);
                    }
                }
                if (center.Slope == 1 && !SmoothSolid(k - 1, l))
                {
                    SetSlope(k, l);
                    ToggleHalf(k, l);
                }
                if (center.Slope == 2 && !SmoothSolid(k + 1, l))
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
                // KillTile 在专服仍逐粒选择灰尘种类，这些分支与地形共用 genRand。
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
                    // 10×10 碎砖弹的湿碰撞底边为格内第 11 像素。发布时窗口液面可能已改变。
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
                for (int col = x - 2; col <= x + 2; col++)
                    for (int row = y - 2; row <= y + 2; row++) candidates[col][row / 64] |= 1UL << (row & 63);
            }

            bool SmoothSolid(int x, int y)
            {
                ref TileSnapshot tile = ref layer.Cell(x, y);
                bool crackedDungeonBrick = layer._version == ChunkGenerator.RegionalDungeonVersion && layer._crackedType != 0 && tile.TileType == layer._crackedType;
                return !crackedDungeonBrick && tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 &&
                    SolidGenerationMaterial(tile.TileType) && tile.TileType != 137;
            }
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

    private static ulong[][] CollectSmoothCandidates(PassLayer layer)
    {
        int width = layer._settings.Width, height = layer._settings.Height;
        int words = (height + 63) / 64;
        ulong[][] active = new ulong[width][], unresolved = new ulong[width][];
        ulong[][] special = new ulong[width][], candidates = new ulong[width][];
        for (int x = 0; x < width; x++)
        {
            int surface = (int)layer._region.Surface[x];
            active[x] = new ulong[words];
            unresolved[x] = new ulong[words];
            special[x] = new ulong[words];
            candidates[x] = new ulong[words];
            for (int word = surface / 64; word < words; word++)
                active[x][word] = word == surface / 64 ? ulong.MaxValue << (surface & 63) : ulong.MaxValue;
        }

        // 仅这些足迹能改变第 20 项以前的活动位。其余基础材料保持整列的地表阶跃。
        foreach (IGrouping<ChunkCoord, KeyValuePair<(int X, int Y), TileSnapshot>> group in layer._region._dunes.Value)
            foreach (KeyValuePair<(int X, int Y), TileSnapshot> edit in group) Mark(edit.Key);
        foreach (IGrouping<ChunkCoord, (int X, int Y)> group in layer._region.Tunnels.Concat(layer._region.Mountains).Concat(layer._region._grass.Value))
            foreach ((int x, int y) in group) Mark((x, y));
        foreach (IGrouping<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>> group in layer._region._surfaceCaves.Value)
            foreach (KeyValuePair<(int X, int Y), SurfaceCut> edit in group) Mark(edit.Key);
        PassLayer? webs = layer._region[ChunkGenerator.RegionalWebsVersion];
        foreach (HoleReplay mask in new[] { layer._region._smallHoles.Value, layer._region._dirtLayerCaves.Value, layer._region._rockLayerCaves.Value })
        {
            for (int x = 0; x < width; x++)
            {
                if (mask[x] is not byte[] column) continue;
                int first = column.Length, last = -1;
                for (int i = 0; i < column.Length; i++)
                {
                    if (column[i] == 0) continue;
                    first = Math.Min(first, i);
                    last = i;
                    for (int hit = column[i], y = i * 4; hit != 0; hit >>= 2, y++)
                        if ((hit & 3) != 0) Mark((x, y));
                }
                if (last >= first && webs?.HasCandidates != null)
                    WebsPass.IntersectCuts(webs, (x, first * 4, last * 4 + 3));
            }
        }
        foreach (WaveSlice slice in layer._region._waveSlices.Value)
            for (int y = slice.Top; y < slice.End; y++) Mark((slice.X, y));
        if (layer._settings.DontStarve)
            foreach (IGrouping<ChunkCoord, WaveEdit> group in layer._region._waveEffects.Value.Tiles)
                foreach (WaveEdit edit in group) Mark((edit.X, edit.Y));
        foreach ((ChunkCoord owner, JunglePass.JungleField.Page block) in layer._region.Jungle.Frozen)
        {
            int left = checked((int)layer._geometry.GetChunkStartX(owner)), top = layer._geometry.GetChunkStartY(owner);
            int rows = layer._geometry.Height;
            // 页内是逐列连续的位图。按列切开跨字片段，直接并入前态掩码。
            for (int dx = 0; dx < layer._geometry.Width; dx++)
            {
                ulong[] target = unresolved[left + dx];
                int count = Math.Min(rows, height - top);
                for (int row = 0; row < count; row += 64)
                {
                    int index = dx * rows + row, word = index >> 6, shift = index & 63;
                    ulong bits = block.Written[word] >> shift;
                    if (shift != 0 && word + 1 < block.Written.Length) bits |= block.Written[word + 1] << (64 - shift);
                    bits &= ulong.MaxValue >> Math.Max(0, row + 64 - count);
                    int dest = (top + row) >> 6, offset = top & 63;
                    target[dest] |= bits << offset;
                    if (offset != 0 && dest + 1 < target.Length) target[dest + 1] |= bits >> (64 - offset);
                }
            }
        }

        // 第 20 项删除的连通分量少于 20 格，任一成员向左、向右各 19 格内必有空气。
        // 用可能的空气作上界，只对这种不确定位置查询最终输入，保留完整岩层的跳过能力。
        // 一个连续窗口同时是右侧列的左邻带和左侧列的右邻带。分组后缀与下一组前缀合并，
        // 每个窗口只算一次。由左至右先写入左邻条件，再与右邻条件相交；期间不改 unresolved。
        const int reach = MudCavesToGrassPass.ClumpLimit - 1;
        const int firstColumn = SmoothMargin - 2;
        int end = width - firstColumn;
        // 雪带包含跨区来源和尾部；平滑未解析的两侧边带仍保守保留。
        ulong[] iceColumns = new ulong[(width + 63) / 64];
        foreach ((int left, int right) in layer.Region.Snow.Bands)
            for (int x = left; x < right; x++) iceColumns[x >> 6] |= 1UL << (x & 63);
        for (int x = 0; x < firstColumn; x++)
        {
            iceColumns[x >> 6] |= 1UL << (x & 63);
            int right = width - 1 - x;
            iceColumns[right >> 6] |= 1UL << (right & 63);
        }
        Span<ulong> suffix = stackalloc ulong[reach];
        for (int group = firstColumn - reach; group <= end; group += reach)
        {
            for (int word = 0; word < words; word++)
            {
                ulong tail = 0, head = 0;
                for (int offset = reach - 1; offset >= 0; offset--)
                {
                    int x = Math.Clamp(group + offset, 0, width - 1);
                    tail |= ~active[x][word] | unresolved[x][word];
                    suffix[offset] = tail;
                }
                for (int offset = 0; offset < reach && group + offset <= end; offset++)
                {
                    int left = group + offset - 1, right = group + offset + reach;
                    ulong air = suffix[offset] | head;
                    if (right < end) candidates[right][word] = air & active[right][word];
                    if (left >= firstColumn) candidates[left][word] &= air;
                    int next = Math.Clamp(right, 0, width - 1);
                    head |= ~active[next][word] | unresolved[next][word];
                }
            }
        }
        for (int x = 0; x < width; x++)
        {
            for (int word = 0; word < words; word++) unresolved[x][word] |= candidates[x][word];
            Array.Clear(candidates[x]);
        }
        // 平滑只需要绿洲实际改变的地表，不能把整条寻址带（含天空）标记成改格。
        layer.Region.RequireLayer(ChunkGenerator.RegionalPyramidsVersion).VisitSources?.Invoke((x, y) => { layer.SelectEventColumn(x); layer.Cell(x, y); });
        layer.Region.RequireLayer(ChunkGenerator.RegionalHivesVersion).VisitSources?.Invoke((x, y) => { layer.SelectEventColumn(x); layer.Cell(x, y); });
        PassLayer huts = layer.Region.RequireLayer(ChunkGenerator.RegionalJungleChestsVersion);
        huts.VisitSources?.Invoke((x, y) => { layer.SelectEventColumn(x); layer.Cell(x, y); });
        PassLayer oasis = layer.Region.RequireLayer(ChunkGenerator.RegionalOasisVersion);
        oasis.VisitSources?.Invoke((x, y) => { layer.SelectEventColumn(x); layer.Cell(x, y); });
        // 排水计划只登记可能的落点。此处结构已解析，在既有改格遍历中补回真正的湿格。
        PassLayer drain = layer.Region.RequireLayer(ChunkGenerator.RegionalRemoveWaterFromSandVersion);
        List<PassLayer>? pending = drain.LiquidQueue.PendingWetSites;
        // 浮岛可能完全悬在未读取的空气块内。先解析稀疏起点，未提交的裁片由 VisitCandidates 标记。
        foreach (StructureOrigin island in layer._region._islands!.ResolveOrigins(layer))
            Mark((checked((int)island.OriginX), island.OriginY));
        foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] edits) in layer._region._desert!.Changes)
            foreach ((int i, TileSnapshot tile) in edits) Record(Position(owner, i), tile);
        foreach (PassLayer prior in layer._region.PublishedLayers)
        {
            if (prior._version >= layer._version) break;
            // 浮岛起点到这里才全部确定。已提交页与待投影裁片必须向同一湿列索引交接实际水源。
            bool addWet = prior._version == ChunkGenerator.RegionalFloatingIslandsVersion || pending?.Contains(prior) == true;
            if (addWet)
            {
                if (!prior.PendingLiquidBounds.IsEmpty) throw new InvalidOperationException($"Unresolved liquid site {prior._version}.");
                prior.VisitCandidates(drain.MarkUnderworldLiquid, wetOnly: true);
            }
            prior.VisitCandidates((x, y) => Mark((x, y)));
            foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] edits) in prior.Changes)
            foreach ((int i, TileSnapshot tile) in edits)
            {
                (int x, int y) = Position(owner, i);
                Record((x, y), tile);
                if (addWet && tile.LiquidAmount != 0) drain.MarkUnderworldLiquid(x, y);
            }
            if (prior._version == ChunkGenerator.RegionalCorruptionVersion)
                foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] edits) in prior.Evil.SurfaceChanges)
                    foreach ((int i, TileSnapshot tile) in edits) Record(Position(owner, i), tile);
        }
        drain.LiquidQueue.PendingWetSites = null;
        drain.LiquidQueue.IceColumns = iceColumns;
        for (int x = SmoothMargin - 2; x < width - SmoothMargin + 2; x++)
        {
            // 未决位从上往下消费。同一页内只借一次列，空列不移动事件带。
            ReadOnlySpan<TileSnapshot> page = default;
            int start = 0;
            for (int word = 0; word < words; word++)
                for (ulong bits = unresolved[x][word]; bits != 0; bits &= bits - 1)
                {
                    int y = word * 64 + BitOperations.TrailingZeroCount(bits);
                    if (y < SmoothMargin - 2 || y >= height - SmoothMargin + 2) continue;
                    if (y >= start + page.Length)
                    {
                        if (page.IsEmpty) layer.SelectEventColumn(x);
                        page = layer.ReadStoneColumn(x, y, height - y);
                        start = y;
                    }
                    Record((x, y), page[y - start]);
                }
        }
        // 先沿列扩展两格，再合并左右各两列。跨字的两位来自相邻字，不能在扩展前裁掉边界外的轮廓。
        int lastRow = height - SmoothMargin - 1;
        int lastWord = lastRow / 64;
        for (int x = SmoothMargin - 2; x < width - SmoothMargin + 2; x++)
        {
            ulong[] column = active[x];
            ulong[] edges = special[x];
            for (int word = 0; word < words; word++)
            {
                ulong current = column[word];
                ulong above = current << 1 | (word == 0 ? 0UL : column[word - 1] >> 63);
                edges[word] |= (current ^ above) | (current ^ active[x - 1][word]);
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
                for (int col = x - 2; col <= x + 2; col++) candidates[col][word] |= expanded;
            }
        }
        return candidates;

        void Mark((int X, int Y) at) => unresolved[at.X][at.Y / 64] |= 1UL << (at.Y & 63);
        (int X, int Y) Position(ChunkCoord owner, int index) =>
            (checked((int)layer._geometry.GetChunkStartX(owner)) + index / layer._geometry.Height, layer._geometry.GetChunkStartY(owner) + index % layer._geometry.Height);
        void Record((int X, int Y) at, TileSnapshot tile)
        {
            (int x, int y) = at;
            int word = y / 64;
            ulong bit = 1UL << (y & 63);
            // MakeWateryIceThing 检查底层类型，未激活的雪和冰也能作为托层。
            if (tile.TileType is TileID.SnowBlock or TileID.IceBlock) iceColumns[x >> 6] |= 1UL << (x & 63);
            unresolved[x][word] &= ~bit;
            if (tile.HasTile) active[x][word] |= bit;
            else active[x][word] &= ~bit;
            bool unusual = tile.HalfBlock || tile.Slope != 0 || tile.TileType == 136 ||
                tile.HasTile && (tile.Inactive || tile.TileType == 137 || !SolidGenerationMaterial(tile.TileType));
            if (unusual) special[x][word] |= bit;
            else special[x][word] &= ~bit;
        }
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
