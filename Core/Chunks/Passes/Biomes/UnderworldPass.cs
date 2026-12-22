using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

public sealed class UnderworldPass : BiomePass
{
    internal const int LavaMargin = 10;
    internal const int AshRoofDepth = 20;
    private const int ProfilePeriod = 128;
    private const int RoofSalt = 0x7058, FloorSalt = 0x3e79, LavaSalt = 0x4c81;
    private const int RoofDepth = 175, FloorDepth = 19, LavaDepth = 88;
    private const int PillarSteps = 1000;
    private const int ForgeFailureLimit = 10000;
    private const int ColumnsPerForge = 200;
    private readonly int _version;

    public UnderworldPass() : this(ChunkGenerator.RegionalUnderworldVersion)
    {
    }

    internal UnderworldPass(int version)
        : base(version == ChunkGenerator.RegionalHellforgeVersion ? "Hellforge" : "Underworld", BiomeType.Underworld, 2.0f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: version == ChunkGenerator.RegionalHellforgeVersion ? PassRandomMode.SourceEventSeeded : PassRandomMode.VanillaSequential)
    {
        _version = version;
    }

    internal override int InputVersion => _version;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            if (input._version == ChunkGenerator.RegionalHellforgeVersion) FurnishHellforges(input);
            else
            {
                TerrainRegionSettings settings = input.Region.Settings;
                Random random = input.Random;
                int width = settings.Width, height = settings.Height;
                CoordinateNoise roofNoise = new(settings.Seed ^ RoofSalt);
                CoordinateNoise floorNoise = new(settings.Seed ^ FloorSalt);
                CoordinateNoise lavaNoise = new(settings.Seed ^ LavaSalt);
                long start = input.RegionOriginX;
                // 洞穴开凿时复用该列同一条熔岩面，避免每次命中重新采样噪声。
                int[] lavaLevels = new int[width];
                ChunkGeometry geometry = input.Geometry;
                Span<(int Roof, int Floor)> profile = stackalloc (int, int)[geometry.Width];
                // 底带由全球列剖面直接裁到每个owner，所有柱、洞、矿和地狱堡垒仍在同一份前态上按原序叠加。
                for (int left = 0; left < width; left += geometry.Width)
                {
                    input.SelectEventColumn(left);
                    int first = height, last = Math.Min(geometry.Width, width - left);
                    for (int dx = 0; dx < last; dx++)
                    {
                        long globalX = checked(start + left + dx);
                        int roof = height - RoofDepth + (int)Math.Round((roofNoise.Sample(globalX, ProfilePeriod) - 0.5) * 24);
                        int floor = height - FloorDepth + (int)Math.Round((floorNoise.Sample(globalX, ProfilePeriod) - 0.5) * 6);
                        lavaLevels[left + dx] = height - LavaDepth + (int)Math.Round((lavaNoise.Sample(globalX, ProfilePeriod) - 0.5) * 28);
                        profile[dx] = (roof, floor);
                        first = Math.Min(first, roof - AshRoofDepth);
                    }
                    ChunkCoord upper = geometry.GetChunkCoord(left, first);
                    for (int row = upper.Y; row < input._rows; row++)
                    {
                        ChunkCoord owner = new(upper.X, row);
                        int top = geometry.GetChunkStartY(owner), end = Math.Min(top + geometry.Height, height);
                        int slot = input.BufferSlot(input._columnIndex[left].Slot + input._rowIndex[top].Slot);
                        JungleBlock block = input._blocks[slot] ??= input.LoadInput(owner);
                        block.Modified.EnsureCapacity(last * (end - top));
                        for (int dx = 0; dx < last; dx++)
                        {
                            (int roof, int floorY) = profile[dx];
                            int lavaY = lavaLevels[left + dx];
                            int y = Math.Max(top, roof - AshRoofDepth);
                            if (y >= end) continue;
                            int begin = dx * geometry.Height + y - top;
                            Span<TileSnapshot> column = block.Tiles.AsSpan(begin, end - y);
                            for (int index = begin; index < begin + column.Length; index++)
                            {
                                input._cleanupTouched?.Add((left + dx, y + index - begin));
                                if (block.Dirty[index]) continue;
                                block.Dirty[index] = true;
                                block.Modified.Add(index);
                            }
                            int ashCount = Math.Clamp(roof - y, 0, column.Length);
                            foreach (ref TileSnapshot ash in column[..ashCount]) ash.TileType = TileID.Ash;
                            int lavaStart = Math.Clamp(lavaY - y, ashCount, column.Length);
                            int floorStart = Math.Clamp(floorY - y, lavaStart, column.Length);
                            foreach (ref TileSnapshot tile in column[ashCount..lavaStart])
                            {
                                tile.HasTile = false;
                                tile.LiquidAmount = 0;
                                if (tile.LiquidType == LiquidID.Lava) tile.LiquidType = (ushort)LiquidID.Water;
                            }
                            foreach (ref TileSnapshot lava in column[lavaStart..floorStart])
                            {
                                lava.HasTile = false;
                                lava.LiquidType = (ushort)LiquidID.Lava;
                                lava.LiquidAmount = byte.MaxValue;
                            }
                            foreach (ref TileSnapshot floorTile in column[floorStart..])
                            {
                                floorTile.HasTile = true;
                                floorTile.TileType = TileID.Ash;
                                floorTile.HalfBlock = false;
                                floorTile.Slope = 0;
                                floorTile.LiquidAmount = 0;
                                floorTile.LiquidType = (ushort)LiquidID.Water;
                            }
                        }
                    }
                }
                // 轨迹状态只存在于 Run 内，按写入规则复用本轮的回调和随机源。
                RegionalTileRunner pillars = input.CreateUnderworldRunner((TileID.Ash, true, true));
                RegionalTileRunner branches = input.CreateUnderworldRunner((TileID.Ash, true, false));
                RegionalTileRunner caves = input.CreateUnderworldRunner((-2, false, false), x => lavaLevels[x]);
                for (int x = 0; x < width; x++)
                {
                    if (random.Next(50) != 0) continue;
                    input.SelectEventColumn(x);
                    int y = height - 65;
                    while (!input.Cell(x, y).HasTile && y > height - 135) y--;
                    pillars.Run((random.Next(0, width), y + random.Next(20, 50)),
                        (random.Next(15, 20), PillarSteps, 0.0, random.Next(1, 3)), noYChange: true, ash: true);
                }
                bool centralCaves = settings.Drunk || settings.Remix;
                for (int x = 0; x < width; x++)
                {
                    if (random.Next(13) != 0) continue;
                    input.SelectEventColumn(x);
                    int y = height - 65;
                    while (y > height - 140)
                    {
                        ref readonly TileSnapshot tile = ref input.Cell(x, y);
                        if (tile.LiquidAmount == 0 && !tile.HasTile) break;
                        y--;
                    }
                    // 特殊种子在中心区外也要分别抽取主柱和支柱的概率。
                    bool outside = x <= width * 0.4 || x >= width * 0.6;
                    if (!centralCaves || random.Next(3) == 0 || outside)
                        pillars.Run((x, y - random.Next(2, 5)),
                            (random.Next(5, 30), PillarSteps, 0.0, random.Next(1, 3)), noYChange: true, ash: true);
                    double scale = random.Next(1, 3);
                    if (random.Next(3) == 0) scale *= 0.5;
                    if (!centralCaves || random.Next(3) == 0 || outside)
                    {
                        if (random.Next(2) == 0)
                            branches.Run((x, y - random.Next(2, 5)),
                                ((int)(random.Next(5, 15) * scale), (int)(random.Next(10, 15) * scale), 1.0, 0.3), ash: true);
                        if (random.Next(2) == 0)
                        {
                            scale = random.Next(1, 3);
                            branches.Run((x, y - random.Next(2, 5)),
                                ((int)(random.Next(5, 15) * scale), (int)(random.Next(10, 15) * scale), -1.0, 0.3), ash: true);
                        }
                    }
                    caves.Run((x + random.Next(-10, 10), y + random.Next(-10, 10)),
                        (random.Next(5, 15), random.Next(5, 10), random.Next(-1, 3), random.Next(-1, 3)));
                    if (random.Next(3) == 0)
                        caves.Run((x + random.Next(-10, 10), y + random.Next(-10, 10)),
                            (random.Next(10, 30), random.Next(10, 20), random.Next(-1, 3), random.Next(-1, 3)));
                    if (random.Next(5) == 0)
                        caves.Run((x + random.Next(-15, 15), y + random.Next(-15, 10)),
                            (random.Next(15, 30), random.Next(5, 20), random.Next(-1, 3), random.Next(-1, 3)));
                }
                for (int attempt = 0; attempt < width; attempt++)
                    caves.Run((random.Next(20, width - 20), random.Next(height - 180, height - 10)),
                        (random.Next(2, 7), random.Next(2, 7), 0, 0));
                if (centralCaves)
                {
                    for (int attempt = 0; attempt < width * 2; attempt++)
                        caves.Run((random.Next((int)(width * 0.35), (int)(width * 0.65)), random.Next(height - 180, height - 10)),
                            (random.Next(5, 20), random.Next(5, 10), 0, 0));
                }
                RegionalTileRunner ore = input.CreateUnderworldRunner((TileID.Hellstone, false, false));
                int deposits = (int)((width * height) * 0.0008);
                for (int attempt = 0; attempt < deposits; attempt++)
                    ore.Run((random.Next(0, width), random.Next(height - 140, height)),
                        (random.Next(2, 7), random.Next(3, 7), 0, 0));

                if (settings.Remix)
                {
                    int left = (int)(width * 0.38), right = (int)(width * 0.62);
                    int floor = height - 1, low = height - 135;
                    bool reachedPlateau = false;
                    for (int x = left; floor < height - 1 || x < right; x++)
                    {
                        if (!reachedPlateau)
                        {
                            floor -= random.Next(1, 4);
                            reachedPlateau = floor < low;
                        }
                        else if (x >= right) floor = Math.Min(height - 1, floor + random.Next(1, 4));
                        else
                        {
                            if ((x <= width / 2 - 5 || x >= width / 2 + 5) && random.Next(4) == 0)
                            {
                                if (random.Next(3) == 0) floor += random.Next(-1, 2);
                                else if (random.Next(6) == 0) floor += random.Next(-2, 3);
                                else if (random.Next(8) == 0) floor += random.Next(-4, 5);
                            }
                            floor = Math.Clamp(floor, height - 160, low);
                        }
                        input.SelectEventColumn(x);
                        for (int y = floor; y > floor - 20; y--) input.Cell(x, y, true).LiquidAmount = 0;
                        // 高原从底带内部开始，所有覆盖格都已经登记，仍通过可写入口保留改格标志。
                        for (int y = floor; y < height; y++)
                        {
                            ref TileSnapshot fill = ref input.Cell(x, y, true);
                            fill = new TileSnapshot { HasTile = true, TileType = TileID.Ash,
                                TileFrameNumber = fill.TileFrameNumber, WallFrameBits = (ushort)(fill.WallFrameBits & 3),
                                SkipLiquid = fill.SkipLiquid };
                        }
                    }
                    GrowAshForest((left, right + 15), true);
                }
                else if (!settings.Drunk) GrowAshForest((25, width - 25), false);
                int quarter = (int)(width * 0.25);
                for (int x = 100; x < width - 100; x++)
                {
                    if (centralCaves ? x > quarter && x < width - quarter : x < quarter || x > width - quarter) continue;
                    input.SelectEventColumn(x);
                    int y = height - 40;
                    while (true)
                    {
                        ref readonly TileSnapshot tile = ref input.Cell(x, y);
                        if (!tile.HasTile && tile.LiquidAmount == 0) break;
                        y--;
                    }
                    if (!input.Cell(x, y + 1).HasTile) continue;
                    ushort brick = (ushort)random.Next(75, 77);
                    if (random.Next(5) > 0) brick = 75;
                    // 好世界只覆盖砖种，墙沿用覆盖前的选择。
                    byte wall = brick == 75 ? (byte)14 : (byte)13;
                    if (settings.Good) brick = 76;
                    HellFort(input, x, y, brick, wall);
                    x += random.Next(30, 130);
                    if (random.Next(10) == 0) x += random.Next(0, 200);
                }
                input.DecorateHellForts();
                if (settings.Drunk) GrowAshForest((25, width - 25), false);
                input.LiquidSources._underworldWetRows = [];
                input.BindEvents();

                void GrowAshForest((int Left, int Right) range, bool plateau)
                {
                    bool edgesOnly = !plateau && !settings.Drunk;
                    for (int x = range.Left; x < range.Right; x++)
                    {
                        if (edgesOnly && x >= width * 0.17 && x <= width * 0.83) continue;
                        input.SelectEventColumn(x);
                        // 母本在每次判断行上界时重新抽样，包括退出循环的那一次。
                        ReadOnlySpan<TileSnapshot> column = default;
                        int pageStart = height - 300;
                        for (int y = pageStart; y < (plateau ? height - 115 : height - 100 + random.Next(-1, 2)); y++)
                        {
                            if (plateau)
                            {
                                ref TileSnapshot tile = ref input.Cell(x, y, true);
                                tile.LiquidAmount = 0;
                                if (tile.TileType != TileID.Ash || !tile.HasTile) continue;
                            }
                            else
                            {
                                if (y - pageStart == column.Length)
                                {
                                    pageStart = y;
                                    column = input.ReadStoneColumn(x, y, height - y);
                                }
                                ref readonly TileSnapshot tile = ref column[y - pageStart];
                                if (tile.TileType != TileID.Ash || !tile.HasTile) continue;
                            }
                            if (!input.Cell(x - 1, y - 1).HasTile || !input.Cell(x, y - 1).HasTile || !input.Cell(x + 1, y - 1).HasTile ||
                                !input.Cell(x - 1, y).HasTile || !input.Cell(x + 1, y).HasTile || !input.Cell(x - 1, y + 1).HasTile ||
                                !input.Cell(x, y + 1).HasTile || !input.Cell(x + 1, y + 1).HasTile)
                                input.Cell(x, y, true).TileType = TileID.AshGrass;
                        }
                    }
                    int end = plateau ? height - 115 : height - 50;
                    for (int x = range.Left; x < range.Right; x++)
                    {
                        if (edgesOnly && x >= width * 0.17 && x <= width * 0.83) continue;
                        input.SelectEventColumn(x);
                        for (int startY = height - 200; startY < end;)
                        {
                            ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(x, startY, end - startY);
                            for (int offset = 0; offset < column.Length; offset++)
                            {
                                ref readonly TileSnapshot tile = ref column[offset];
                                if (tile.TileType != TileID.AshGrass || !tile.HasTile) continue;
                                int y = startY + offset;
                                if (!input.Cell(x, y - 1).HasTile && random.Next(3) == 0)
                                    GrowAshTree(input, (x, y));
                            }
                            startY += column.Length;
                        }
                    }
                }
            }
        })?.ProjectStructures(ctx);
    }

    private static void HellFort(PassLayer inputLayer, int i, int j, ushort tileType, byte wallType)
    {
        Span<int> array = stackalloc int[5];
        Span<int> array2 = stackalloc int[5];
        Span<int> array3 = stackalloc int[10];
        Span<int> array4 = stackalloc int[10];
        int num = 8;
        int num2 = 20;
        if (inputLayer._settings.Drunk)
        {
            num /= 2;
            num2 *= 2;
        }
        array[2] = i - inputLayer._random.Next(num / 2, num2 / 2);
        array2[2] = i + inputLayer._random.Next(num / 2, num2 / 2);
        array[3] = array2[2];
        array2[3] = array[3] + inputLayer._random.Next(num, num2);
        array[4] = array2[3];
        array2[4] = array[4] + inputLayer._random.Next(num, num2);
        array2[1] = array[2];
        array[1] = array2[1] - inputLayer._random.Next(num, num2);
        array2[0] = array[1];
        array[0] = array2[0] - inputLayer._random.Next(num, num2);
        num = 6;
        num2 = 12;
        array3[3] = j - inputLayer._random.Next(num, num2);
        array4[3] = j;
        for (int k = 4; k < 10; k++)
        {
            array3[k] = array4[k - 1];
            array4[k] = array3[k] + inputLayer._random.Next(num, num2);
        }
        for (int num3 = 2; num3 >= 0; num3--)
        {
            array4[num3] = array3[num3 + 1];
            array3[num3] = array4[num3] - inputLayer._random.Next(num, num2);
        }
        bool flag = false;
        bool flag2 = false;
        bool[,] array5 = new bool[5, 10];
        int num4 = 3;
        int num5 = 3;
        for (int l = 0; l < 2; l++)
        {
            if (inputLayer._random.Next(3) == 0 || inputLayer._settings.Drunk)
            {
                flag = true;
                int num6 = inputLayer._random.Next(10);
                if (num6 < num4)
                {
                    num4 = num6;
                }
                if (num6 > num5)
                {
                    num5 = num6;
                }
                int num7 = 1;
                if (inputLayer._random.Next(2) == 0 || inputLayer._settings.Drunk)
                {
                    array5[0, num6] = true;
                    array5[1, num6] = true;
                    num7 = 0;
                }
                else
                {
                    array5[1, num6] = true;
                }
                int num8 = inputLayer._random.Next(2);
                if (num8 == 0)
                {
                    num8 = -1;
                }
                int num9 = inputLayer._random.Next(10);
                while (num9 > 0 && num6 >= 0 && num6 < 10)
                {
                    array5[num7, num6] = true;
                    num6 += num8;
                }
            }
            if (inputLayer._random.Next(3) == 0 || inputLayer._settings.Drunk)
            {
                flag2 = true;
                int num10 = inputLayer._random.Next(10);
                if (num10 < num4)
                {
                    num4 = num10;
                }
                if (num10 > num5)
                {
                    num5 = num10;
                }
                int num11 = 3;
                if (inputLayer._random.Next(2) == 0 || inputLayer._settings.Drunk)
                {
                    array5[3, num10] = true;
                    array5[4, num10] = true;
                    num11 = 4;
                }
                else
                {
                    array5[3, num10] = true;
                }
                int num12 = inputLayer._random.Next(2);
                if (num12 == 0)
                {
                    num12 = -1;
                }
                int num13 = inputLayer._random.Next(10);
                while (num13 > 0 && num10 >= 0 && num10 < 10)
                {
                    array5[num11, num10] = true;
                    num10 += num12;
                }
            }
        }
        for (int m = 0; m < 5; m++)
        {
            int num14 = array[m];
            bool flag3 = false;
            if (num14 < 10 || num14 > inputLayer._settings.Width - 10)
            {
                flag3 = true;
            }
            else
            {
                for (int n = (inputLayer._settings.Height - 200); n < inputLayer._settings.Height; n++)
                {
                    if (inputLayer.Cell(num14, n).WallType > 0)
                    {
                        flag3 = true;
                    }
                }
            }
            if (flag3)
            {
                for (int num15 = 0; num15 < 10; num15++)
                {
                    array5[m, num15] = false;
                }
            }
        }
        int num16 = inputLayer._random.Next(10);
        if (num16 < num4)
        {
            num4 = num16;
        }
        num16 = inputLayer._random.Next(10);
        if (num16 > num5)
        {
            num5 = num16;
        }
        if (!flag && !flag2)
        {
            while (num5 - num4 < 5)
            {
                num16 = inputLayer._random.Next(10);
                if (num16 < num4)
                {
                    num4 = num16;
                }
                num16 = inputLayer._random.Next(10);
                if (num16 > num5)
                {
                    num5 = num16;
                }
            }
        }
        for (int num17 = num4; num17 <= num5; num17++)
        {
            array5[2, num17] = true;
        }
        for (int num18 = 0; num18 < 5; num18++)
        {
            for (int num19 = 0; num19 < 10; num19++)
            {
                if (array5[num18, num19] && (array3[num19] < (inputLayer._settings.Height - 200) || array4[num19] > inputLayer._settings.Height - 20))
                {
                    array5[num18, num19] = false;
                }
            }
        }
        for (int num20 = 0; num20 < 5; num20++)
        {
            for (int num21 = 0; num21 < 10; num21++)
            {
                if (!array5[num20, num21])
                {
                    continue;
                }
                inputLayer.RegisterHellFortRoom(Rectangle.FromLTRB(array[num20], array3[num21], array2[num20] + 1, array4[num21] + 1));
                for (int num22 = array[num20]; num22 <= array2[num20]; num22++)
                {
                    for (int num23 = array3[num21]; num23 <= array4[num21]; num23++)
                    {
                        if (num22 < 10)
                        {
                            break;
                        }
                        if (num22 > inputLayer._settings.Width - 10)
                        {
                            break;
                        }
                        ref TileSnapshot roomTile = ref inputLayer.Cell(num22, num23, true);
                        roomTile.LiquidAmount = 0;
                        if (num22 == array[num20] || num22 == array2[num20] || num23 == array3[num21] || num23 == array4[num21])
                        {
                            roomTile.HasTile = true;
                            roomTile.TileType = tileType;
                            roomTile.HalfBlock = false;
                            roomTile.Slope = 0;
                        }
                        else
                        {
                            roomTile.WallType = wallType;
                            roomTile.HasTile = false;
                        }
                    }
                }
            }
        }
        Span<bool> candidates = stackalloc bool[10];
        int style = 19;
        int style2 = 13;
        for (int num24 = 0; num24 < 4; num24++)
        {
            candidates.Clear();
            bool flag4 = false;
            for (int num25 = 0; num25 < 10; num25++)
            {
                if (array5[num24, num25] && array5[num24 + 1, num25])
                {
                    candidates[num25] = true;
                    flag4 = true;
                }
            }
            while (flag4)
            {
                int num26 = inputLayer._random.Next(10);
                if (candidates[num26])
                {
                    flag4 = false;
                    inputLayer.Cell(array2[num24], array4[num26] - 1, true).HasTile = false;
                    inputLayer.Cell(array2[num24], array4[num26] - 2, true).HasTile = false;
                    inputLayer.Cell(array2[num24], array4[num26] - 3, true).HasTile = false;
                    inputLayer.Cell(array2[num24], array4[num26] - 1, true).WallType = wallType;
                    inputLayer.Cell(array2[num24], array4[num26] - 2, true).WallType = wallType;
                    inputLayer.Cell(array2[num24], array4[num26] - 3, true).WallType = wallType;
                    inputLayer.PlaceFortObject(array2[num24], array4[num26] - 1, 10, style);
                }
            }
        }
        for (int num27 = 0; num27 < 5; num27++)
        {
            for (int num28 = 0; num28 < 10; num28++)
            {
                if (!array5[num27, num28])
                {
                    continue;
                }
                if (num28 > 0 && array5[num27, num28 - 1])
                {
                    int num29 = inputLayer._random.Next(array[num27] + 2, array2[num27] - 1);
                    int num30 = inputLayer._random.Next(array[num27] + 2, array2[num27] - 1);
                    int num31 = 0;
                    while (num30 - num29 < 2 || num30 - num29 > 5)
                    {
                        num29 = inputLayer._random.Next(array[num27] + 2, array2[num27] - 1);
                        num30 = inputLayer._random.Next(array[num27] + 2, array2[num27] - 1);
                        num31++;
                        if (num31 > 10000)
                        {
                            break;
                        }
                    }
                    if (num31 > 10000)
                    {
                        break;
                    }
                    for (int num32 = num29; num32 <= num30 && num32 >= 20 && num32 <= inputLayer._settings.Width - 20; num32++)
                    {
                        inputLayer.Cell(num32, array3[num28], true).HasTile = false;
                        inputLayer.PlaceFortObject(num32, array3[num28], 19, style2);
                        inputLayer.Cell(num32, array3[num28], true).WallType = wallType;
                    }
                }
                if (num27 < 4 && array5[num27 + 1, num28] && inputLayer._random.Next(3) == 0)
                {
                    inputLayer.Cell(array2[num27], array4[num28] - 1, true).HasTile = false;
                    inputLayer.Cell(array2[num27], array4[num28] - 2, true).HasTile = false;
                    inputLayer.Cell(array2[num27], array4[num28] - 3, true).HasTile = false;
                    inputLayer.Cell(array2[num27], array4[num28] - 1, true).WallType = wallType;
                    inputLayer.Cell(array2[num27], array4[num28] - 2, true).WallType = wallType;
                    inputLayer.Cell(array2[num27], array4[num28] - 3, true).WallType = wallType;
                    inputLayer.PlaceFortObject(array2[num27], array4[num28] - 1, 10, style);
                }
            }
        }
        bool flag5 = false;
        for (int num33 = 0; num33 < 5; num33++)
        {
            candidates.Clear();
            for (int num34 = 0; num34 < 10; num34++)
            {
                if (array5[num33, num34])
                {
                    flag5 = true;
                    candidates[num34] = true;
                }
            }
            if (!flag5)
            {
                continue;
            }
            bool flag6 = false;
            for (int num35 = 0; num35 < 10; num35++)
            {
                if (candidates[num35])
                {
                    if (!inputLayer.Cell(array[num33] - 1, array4[num35] - 1).HasTile && !inputLayer.Cell(array[num33] - 1, array4[num35] - 2).HasTile && !inputLayer.Cell(array[num33] - 1, array4[num35] - 3).HasTile && inputLayer.Cell(array[num33] - 1, array4[num35] - 1).LiquidAmount == 0 && inputLayer.Cell(array[num33] - 1, array4[num35] - 2).LiquidAmount == 0 && inputLayer.Cell(array[num33] - 1, array4[num35] - 3).LiquidAmount == 0)
                    {
                        flag6 = true;
                    }
                    else
                    {
                        candidates[num35] = false;
                    }
                }
            }
            while (flag6)
            {
                int num36 = inputLayer._random.Next(10);
                if (candidates[num36])
                {
                    flag6 = false;
                    inputLayer.Cell(array[num33], array4[num36] - 1, true).HasTile = false;
                    inputLayer.Cell(array[num33], array4[num36] - 2, true).HasTile = false;
                    inputLayer.Cell(array[num33], array4[num36] - 3, true).HasTile = false;
                    inputLayer.PlaceFortObject(array[num33], array4[num36] - 1, 10, style);
                }
            }
            break;
        }
        bool flag7 = false;
        for (int num37 = 4; num37 >= 0; num37--)
        {
            candidates.Clear();
            for (int num38 = 0; num38 < 10; num38++)
            {
                if (array5[num37, num38])
                {
                    flag7 = true;
                    candidates[num38] = true;
                }
            }
            if (flag7)
            {
                bool flag8 = false;
                for (int num39 = 0; num39 < 10; num39++)
                {
                    if (candidates[num39])
                    {
                        if (num37 < 20 || num37 > inputLayer._settings.Width - 20)
                        {
                            break;
                        }
                        if (!inputLayer.Cell(array2[num37] + 1, array4[num39] - 1).HasTile && !inputLayer.Cell(array2[num37] + 1, array4[num39] - 2).HasTile && !inputLayer.Cell(array2[num37] + 1, array4[num39] - 3).HasTile && inputLayer.Cell(array2[num37] + 1, array4[num39] - 1).LiquidAmount == 0 && inputLayer.Cell(array2[num37] + 1, array4[num39] - 2).LiquidAmount == 0 && inputLayer.Cell(array2[num37] + 1, array4[num39] - 3).LiquidAmount == 0)
                        {
                            flag8 = true;
                        }
                        else
                        {
                            candidates[num39] = false;
                        }
                    }
                }
                while (flag8)
                {
                    int num40 = inputLayer._random.Next(10);
                    if (candidates[num40])
                    {
                        flag8 = false;
                        inputLayer.Cell(array2[num37], array4[num40] - 1, true).HasTile = false;
                        inputLayer.Cell(array2[num37], array4[num40] - 2, true).HasTile = false;
                        inputLayer.Cell(array2[num37], array4[num40] - 3, true).HasTile = false;
                        inputLayer.PlaceFortObject(array2[num37], array4[num40] - 1, 10, style);
                    }
                }
                break;
            }
        }
        bool flag9 = false;
        for (int num41 = 0; num41 < 10; num41++)
        {
            candidates.Clear();
            for (int num42 = 0; num42 < 5; num42++)
            {
                if (array5[num42, num41])
                {
                    flag9 = true;
                    candidates[num42] = true;
                }
            }
            if (!flag9)
            {
                continue;
            }
            bool flag10 = true;
            while (flag10)
            {
                int num43 = inputLayer._random.Next(5);
                if (!candidates[num43])
                {
                    continue;
                }
                int num44 = inputLayer._random.Next(array[num43] + 2, array2[num43] - 1);
                int num45 = inputLayer._random.Next(array[num43] + 2, array2[num43] - 1);
                int num46 = 0;
                while (num45 - num44 < 2 || num45 - num44 > 5)
                {
                    num44 = inputLayer._random.Next(array[num43] + 2, array2[num43] - 1);
                    num45 = inputLayer._random.Next(array[num43] + 2, array2[num43] - 1);
                    num46++;
                    if (num46 > 10000)
                    {
                        break;
                    }
                }
                if (num46 > 10000)
                {
                    break;
                }
                for (int num47 = num44; num47 <= num45 && num47 >= 10 && num47 <= inputLayer._settings.Width - 10; num47++)
                {
                    ref readonly TileSnapshot above = ref inputLayer.Cell(num47, array3[num41] - 1);
                    if (above.HasTile || above.LiquidAmount > 0)
                    {
                        flag10 = false;
                    }
                }
                if (flag10)
                {
                    for (int num48 = num44; num48 <= num45 && num48 >= 10 && num48 <= inputLayer._settings.Width - 10; num48++)
                    {
                        inputLayer.Cell(num48, array3[num41], true).HasTile = false;
                        inputLayer.PlaceFortObject(num48, array3[num41], 19, style2);
                    }
                }
                flag10 = false;
            }
            break;
        }
    }

    internal static void FurnishHellforges(PassLayer input)
    {
        TerrainRegionSettings settings = input.Region.Settings;
        PassLayer underworld = input.Region.RequireLayer(ChunkGenerator.RegionalUnderworldVersion);
        Dictionary<int, BitArray>? rooms = underworld._hellFortRooms;
        underworld._hellFortRooms = null;
        int top = settings.Height - 200;
        int reach = FrameDepthLimit + 3;
        input.BindColumns((reach, top - 2 - reach, settings.Height), column =>
        {
            if (rooms == null) return;
            int left = column.Left;
            List<Point> walls = new();
            for (int x = Math.Max(0, left); x < Math.Min(settings.Width, left + input.Geometry.Width); x++)
            {
                if (!rooms.TryGetValue(x, out BitArray? rows)) continue;
                for (int row = 0; row < rows.Length - 30; row++)
                {
                    if (!rows[row]) continue;
                    int y = top + row;
                    if (input.Cell(x, y).WallType is WallID.HellstoneBrickUnsafe or WallID.ObsidianBrickUnsafe)
                        walls.Add(new Point(x, y));
                }
            }
            // 堡房只在一半横向带内出现。母本每200列一次，未抽中堡墙不计失败。
            ChunkRandomState domain = new(settings.Seed, column.Index);
            int seed = domain.HashRange(input._version, 1, 0, int.MaxValue);
            int count = SourceDensity.Count(seed, 0, 2.0 * input.Geometry.Width / ColumnsPerForge);
            for (int forge = 0; walls.Count > 0 && forge < count; forge++)
            {
                ChunkRandomState candidate = new(seed, forge);
                int origin = left + candidate.HashRange(0, 1, 0, input.Geometry.Width);
                if ((uint)origin >= settings.Width) continue;
                for (int attempt = 0; attempt < ForgeFailureLimit; attempt++)
                {
                    Point point = walls[candidate.HashRange(attempt, 0, 0, walls.Count)];
                    int x = point.X, y = point.Y;
                    while (!input.Cell(x, y).HasTile && y < settings.Height - 20) y++;
                    input.PlaceLateObject(x, y - 1, TileID.Hellforge);
                    if (input.Cell(x, y - 1).TileType == TileID.Hellforge) break;
                }
            }
        });
    }

    // FrameMaterial 会递归访问相邻装饰。每一层都重新分派，避免将家具的图集帧当作地形帧重算。
    internal static void FrameHellNeighbor(RegionalTileField input, int x, int y, int depth, bool reset = false, bool underworld = false)
    {
        if (x <= 5 || y <= 5 || x >= input._settings.Width - 5 || y >= input._settings.Height - 5) return;
        TileSnapshot tile = input.Cell(x, y);
        if (!tile.HasTile || !input._settings.StructureRules.IsFrameImportant(tile.TileType))
        {
            int previousDepth = input._reframeDepth;
            input._reframeDepth = depth;
            Edge merged = tile.HasTile && tile.TileType is 57 or 58 or 633 or 75 or 76 ? FrameHellBrick(input, x, y, reset) : input.Frame(x, y, reset, frameLiquidReaction: underworld, callerReframes: true);
            input._reframeDepth = previousDepth;
            TileSnapshot framed = input.Cell(x, y);
            if (tile.HasTile && depth + 1 < FrameDepthLimit && tile.FrameX >= 0 && tile.FrameY >= 0 &&
                tile.FrameX != framed.FrameX && tile.FrameY != framed.FrameY)
            {
                FrameHellNeighbor(input, x - 1, y, depth + 1, underworld: underworld);
                FrameHellNeighbor(input, x + 1, y, depth + 1, underworld: underworld);
                FrameHellNeighbor(input, x, y - 1, depth + 1, underworld: underworld);
                FrameHellNeighbor(input, x, y + 1, depth + 1, underworld: underworld);
                input._mergeEdges = merged;
            }
        }
        else if (input.FramingStructureObjects && tile.TileType is TileID.Stalactite or TileID.LargePiles2 or TileID.RollingCactus or TileID.AntlionLarva)
        {
            int previousDepth = input._reframeDepth;
            input._reframeDepth = depth;
            input.Frame(x, y, reset);
            input._reframeDepth = previousDepth;
        }
        else if (tile.TileType == 4)
        {
            TileSnapshot below = input.Cell(x, y + 1), left = input.Cell(x - 1, y), right = input.Cell(x + 1, y);
            int variant = below.FrameX / 18;
            bool platform = input._settings.StructureRules.IsPlatform(below.TileType);
            bool platformTop = platform && !below.Inactive && (below.Slope is not (1 or 2) || variant is (>= 0 and <= 7) or (>= 12 and <= 16) or 25 or 26);
            bool floor = below.HasTile && !below.HalfBlock && ((below.Slope is not (1 or 2) && HellFortDecor.HellTorchSolid(below.TileType)) ||
                (platform && (platformTop || below.Slope is not (1 or 2))));
            bool onLeft = left.HasTile && (left.Slope & 1) == 0 && SideSupports(left, x - 1);
            bool onRight = right.HasTile && (right.Slope == 0 || (right.Slope & 1) == 1) && SideSupports(right, x + 1);
            short frame = (short)((tile.FrameX >= 66 ? 66 : 0) + (floor ? 0 : onLeft ? 22 : onRight ? 44 : 0));
            if (tile.FrameX != frame) input.Cell(x, y, true).FrameX = frame;

            bool SideSupports(TileSnapshot side, int col) => HellFortDecor.HellTorchSolid(side.TileType) || TileID.Sets.IsBeam[side.TileType] ||
                (TileID.Sets.IsATreeTrunk[side.TileType] && TileID.Sets.IsATreeTrunk[input.Cell(col, y - 1).TileType] && TileID.Sets.IsATreeTrunk[input.Cell(col, y + 1).TileType]);
        }
        else if (input._settings.StructureRules.IsPlatform(tile.TileType)) FrameHellPlatform(input, x, y);
    }

    internal static void FrameHellPlatform(RegionalTileField input, int x, int y)
    {
        TileSnapshot tile = input.Cell(x, y), left = input.Cell(x - 1, y), right = input.Cell(x + 1, y);
        TileSnapshot upperLeft = input.Cell(x - 1, y - 1), upperRight = input.Cell(x + 1, y - 1);
        TileSnapshot lowerLeft = input.Cell(x - 1, y + 1), lowerRight = input.Cell(x + 1, y + 1);
        int l = Neighbor(left), r = Neighbor(right);
        if (l < 0 && upperLeft.HasTile && upperLeft.TileType == tile.TileType && upperLeft.Slope == 1) l = 1;
        if (r < 0 && upperRight.HasTile && upperRight.TileType == tile.TileType && upperRight.Slope == 2) r = 1;
        if (l == 1 && left.Slope == 2 && r != 1) r = -1;
        if (r == 1 && right.Slope == 1 && l != 1) l = -1;
        int fx;
        if (tile.Slope == 1)
        {
            bool belowOpen = !lowerRight.HasTile && (!TileID.Sets.Platforms[lowerRight.TileType] || lowerRight.Slope == 2);
            bool leftOpen = !left.HasTile && (!TileID.Sets.Platforms[upperLeft.TileType] || upperLeft.Slope != 1);
            fx = TileID.Sets.Platforms[right.TileType] && right.Slope == 0 && !right.HalfBlock ? 468 :
                belowOpen ? (leftOpen ? 432 : 360) : (leftOpen ? 396 : 180);
        }
        else if (tile.Slope == 2)
        {
            bool belowOpen = !lowerLeft.HasTile && (!TileID.Sets.Platforms[lowerLeft.TileType] || lowerLeft.Slope == 1);
            bool rightOpen = !right.HasTile && (!TileID.Sets.Platforms[upperRight.TileType] || upperRight.Slope != 2);
            fx = TileID.Sets.Platforms[left.TileType] && left.Slope == 0 && !left.HalfBlock ? 450 :
                belowOpen ? (rightOpen ? 414 : 342) : (rightOpen ? 378 : 144);
        }
        else fx = (l, r) switch
        {
            (1, 1) => left.Slope == 2 ? (right.Slope == 1 ? 252 : 216) : (right.Slope == 1 ? 234 : 0),
            (1, -1) => left.Slope == 2 ? 270 : 18, (-1, 1) => right.Slope == 1 ? 288 : 36,
            (0, 1) => 54, (1, 0) => 72, (0, -1) => 108, (-1, 0) => 126, _ => 90
        };
        if (tile.FrameX != fx) input.Cell(x, y, true).FrameX = (short)fx;

        int Neighbor(TileSnapshot other) => !other.HasTile || !HellFortDecor.HellPlatformSolid(other.TileType) ||
            input is PassLayer { FramingCaveHouses: true } field && field.NonSolidAtCaveStage(other.TileType) ? -1 :
            TileID.Sets.Platforms[other.TileType] ? (tile.HalfBlock == other.HalfBlock ? 1 : -1) : tile.HalfBlock ? -1 : 0;
    }

    internal static Edge FrameHellBrick(RegionalTileField input, int x, int y, bool reset)
    {
        TileSnapshot tile = input.Cell(x, y);
        int material = tile.TileType;
        Span<int> neighbors = stackalloc int[8];
        for (int i = 0; i < neighbors.Length; i++)
        {
            Point step = MaterialFraming.Neighbors[i];
            TileSnapshot other = input.Cell(x + step.X, y + step.Y);
            int id = other.TileType is >= 63 and <= 68 ? 1 : other.TileType;
            bool cut = i switch
            {
                0 => other.Slope is 3 or 4 || tile.Slope is 1 or 2,
                1 => other.Slope is 1 or 2 || tile.Slope is 3 or 4,
                2 => other.Slope is 1 or 3 || tile.Slope is 2 or 4,
                3 => other.Slope is 2 or 4 || tile.Slope is 1 or 3,
                _ => false
            };
            int merged = !other.HasTile || cut ? -1 : material != TileID.Hellstone && Brick(id) && (material != TileID.AshGrass || id != TileID.Ash) ? material : id;
            if (merged >= 0 && !TileID.Sets.Platforms[merged] && (i == 0 && (other.HalfBlock || other.Slope is 1 or 2 || tile.Slope is 3 or 4) ||
                                                                  i == 1 && (other.Slope is 3 or 4 || tile.Slope is 1 or 2))) merged = material;
            if (merged >= 0 && i is 2 or 3 && other.HalfBlock) merged = tile.HalfBlock ? material : other.TileType == material ? merged : -1;
            if ((i == 1 && other.HalfBlock) || tile.HalfBlock && (i == 0 || i is 2 or 3 && merged != material)) merged = -1;
            if (merged >= 0 && TileID.Sets.HellSpecial[material] && TileID.Sets.Ash[merged]) merged = -2;
            if (material == TileID.AshGrass)
            {
                // MaterialFraming.SelectFrame 的草皮图集使用草和底土两种邻接身份。
                merged = merged == material ? TileID.Grass : merged == TileID.Ash ? TileID.Dirt :
                    merged >= 0 && JungleTileRules.IsJunglePassBlock((ushort)merged) ? int.MaxValue : -1;
            }
            neighbors[i] = merged;
        }
        if (material == TileID.Ash)
        {
            neighbors.Replace(TileID.Stone, -2);
            neighbors.Replace(TileID.AshGrass, TileID.Ash);
            for (int i = 0; i < neighbors.Length; i++)
            {
                if (neighbors[i] < 0 || !TileID.Sets.HellSpecial[neighbors[i]]) continue;
                if (i < 4)
                {
                    Point step = MaterialFraming.Neighbors[i];
                    // 合并探测仍是完整 TileFrame；邻块变帧会继续传播并登记沿途液体。
                    FrameHellNeighbor(input, x + step.X, y + step.Y, input._reframeDepth, underworld: true);
                    if ((input._mergeEdges & MaterialFraming.Opposite[i]) == 0) continue;
                }
                neighbors[i] = material;
            }
        }
        byte variant = tile.TileFrameNumber;
        if (reset) input.Cell(x, y, true).TileFrameNumber = variant = (byte)input._random.Next(0, 3);
        (int fx, int fy, Edge edges) = MaterialFraming.SelectFrame(neighbors, material == TileID.AshGrass ? TileID.Grass : material, variant, ((x + y) & 1) != 0);
        if (fx != tile.FrameX || fy != tile.FrameY)
        {
            ref TileSnapshot framed = ref input.Cell(x, y, true);
            framed.FrameX = (short)fx;
            framed.FrameY = (short)fy;
        }
        return input._mergeEdges = edges;

        // Initialize_TileAndNPCData 的 tileBrick 成员，母本先将这些邻块折成当前砖种再选帧。
        static bool Brick(int id) => id is 1 or 2 or 23 or 25 or 30 or (>= 37 and <= 39) or 41 or (>= 43 and <= 47) or
            53 or 54 or 57 or 59 or 60 or 70 or 75 or 76 or 109 or 112 or (>= 116 and <= 122) or 140 or 147 or 148 or
            (>= 150 and <= 164) or (>= 175 and <= 177) or (>= 179 and <= 183) or 188 or 190 or 191 or (>= 193 and <= 195) or
            (>= 198 and <= 200) or 202 or 203 or 206 or 208 or 225 or 226 or 229 or 234 or (>= 248 and <= 250) or 252 or 253 or
            (>= 255 and <= 268) or 273 or 274 or 311 or 315 or 321 or 322 or (>= 326 and <= 329) or (>= 345 and <= 348) or
            350 or 357 or 369 or 370 or 381 or 383 or 385 or 408 or 409 or (>= 415 and <= 418) or 458 or 459 or
            (>= 472 and <= 474) or (>= 477 and <= 479) or (>= 481 and <= 483) or 492 or 495 or 496 or 498 or
            (>= 500 and <= 503) or 507 or 508 or (>= 512 and <= 517) or (>= 534 and <= 537) or 539 or 540 or 562 or 563 or
            (>= 625 and <= 628) or 633 or 635 or 641 or 659 or 661 or 662 or 666 or 667 or (>= 669 and <= 692);
    }

    private static void GrowAshTree(PassLayer input, (int X, int Y) ground)
    {
        const int ClearanceRadius = 2, TopPadding = 4;
        const int FrameStep = 22, Variants = 3, RootY = 132, CrownY = 198;
        (int x, int floor) = ground;
        while (input.Cell(x, floor).TileType == TileID.Saplings) floor++;
        int bottom = floor - 1;
        bool clear = input.Cell(x - 1, bottom).LiquidAmount == 0 && input.Cell(x, bottom).LiquidAmount == 0 &&
            input.Cell(x + 1, bottom).LiquidAmount == 0;
        TileSnapshot soil = default;
        if (clear)
        {
            soil = input.Cell(x, floor);
            clear = soil.HasTile && !soil.Inactive && !soil.HalfBlock && soil.Slope == 0 &&
                WallID.Sets.AllowsPlantsToGrow[input.Cell(x, bottom).WallType] && soil.TileType == TileID.AshGrass &&
                ((input.Cell(x - 1, floor).HasTile && input.Cell(x - 1, floor).TileType == TileID.AshGrass) ||
                 (input.Cell(x + 1, floor).HasTile && input.Cell(x + 1, floor).TileType == TileID.AshGrass));
        }

        Random random = input.Random;
        int top = floor;
        if (clear)
        {
            top = floor - random.Next(7, 13);
            clear = top >= TopPadding;
        }
        for (int col = x - ClearanceRadius; clear && col <= x + ClearanceRadius; col++)
        for (int row = top - TopPadding; row < floor; row++)
        {
            TileSnapshot check = input.Cell(col, row);
            if (!check.HasTile) continue;
            // 树苗只终止当前列的检查，其他列仍须留空。
            if (TileID.Sets.CommonSapling[check.TileType]) break;
            if (TileID.Sets.IgnoredByGrowingSaplings[check.TileType]) continue;
            clear = false;
            break;
        }
        if (!clear) return;

        bool leftBranch = false, rightBranch = false;
        for (int row = top; row < floor; row++)
        {
            ref TileSnapshot trunk = ref input.Cell(x, row, true);
            trunk.TileFrameNumber = (byte)random.Next(Variants);
            trunk.HasTile = true;
            trunk.TileType = TileID.TreeAsh;
            LateGrowth.CopyAshTreeColor(ref trunk, soil);
            int variant = random.Next(Variants);
            // 首尾也消耗枝型随机数，同侧相邻的枝条只重抽枝型。
            int shape = random.Next(10);
            if (row == bottom || row == top) shape = 0;
            while ((shape is 5 or 7 && leftBranch) || (shape is 6 or 7 && rightBranch))
                shape = random.Next(10);
            leftBranch = shape is 5 or 7;
            rightBranch = shape is 6 or 7;
            (int frameX, int baseY) = shape switch
            {
                1 => (0, 66),
                2 => (22, 0),
                3 => (44, 66),
                4 => (22, 66),
                5 => (88, 0),
                6 => (66, 66),
                7 => (110, 66),
                _ => (0, 0)
            };
            trunk.FrameX = (short)frameX;
            trunk.FrameY = (short)(baseY + FrameStep * variant);

            for (int side = -1; side <= 1; side += 2)
            {
                if (side < 0 ? !leftBranch : !rightBranch) continue;
                ref TileSnapshot branch = ref input.Cell(x + side, row, true);
                branch.HasTile = true;
                branch.TileType = TileID.TreeAsh;
                LateGrowth.CopyAshTreeColor(ref branch, soil);
                int branchVariant = random.Next(Variants);
                bool leafy = random.Next(3) < 2;
                (int branchX, int branchY) = (side < 0, leafy) switch
                {
                    (true, true) => (44, CrownY),
                    (true, false) => (66, 0),
                    (false, true) => (66, CrownY),
                    (false, false) => (88, 66)
                };
                branch.FrameX = (short)branchX;
                branch.FrameY = (short)(branchY + FrameStep * branchVariant);
            }
        }

        bool leftRoot = false, rightRoot = false;
        for (int col = x - 1; col <= x + 1; col += 2)
        {
            bool supported = input.Cell(col, floor).HasTile && !input.Cell(col, floor).Inactive &&
                !input.Cell(col, floor).HalfBlock && input.Cell(col, floor).Slope == 0 &&
                input.Cell(col, floor).TileType is TileID.Grass or TileID.CorruptGrass or TileID.JungleGrass or
                    TileID.MushroomGrass or TileID.HallowedGrass or TileID.SnowBlock or TileID.CrimsonGrass or
                    TileID.GolfGrass or TileID.GolfGrassHallowed or TileID.AshGrass or TileID.CorruptJungleGrass or TileID.CrimsonJungleGrass;
            if (col < x) leftRoot = supported;
            else rightRoot = supported;
        }
        // 两侧无论能否支撑都按左、右抽取，实际放根则先右后左。
        if (random.Next(3) == 0) leftRoot = false;
        if (random.Next(3) == 0) rightRoot = false;
        for (int col = x + 1; col >= x - 1; col -= 2)
        {
            if (col > x ? !rightRoot : !leftRoot) continue;
            input.Cell(col, bottom, true).HasTile = true;
            input.Cell(col, bottom, true).TileType = TileID.TreeAsh;
            LateGrowth.CopyAshTreeColor(ref input.Cell(col, bottom, true), soil);
            int variant = random.Next(Variants);
            input.Cell(col, bottom, true).FrameX = (short)(col > x ? 22 : 44);
            input.Cell(col, bottom, true).FrameY = (short)(RootY + FrameStep * variant);
        }
        int rootVariant = random.Next(Variants);
        if (leftRoot || rightRoot)
        {
            input.Cell(x, bottom, true).FrameX = (short)(rightRoot ? (leftRoot ? 88 : 66) : 0);
            input.Cell(x, bottom, true).FrameY = (short)(RootY + FrameStep * rootVariant);
        }
        bool crown = random.Next(13) != 0;
        int crownVariant = random.Next(Variants);
        input.Cell(x, top, true).FrameX = (short)(crown ? FrameStep : 0);
        input.Cell(x, top, true).FrameY = (short)(CrownY + FrameStep * crownVariant);

        TerrainRegionSettings settings = input.Region.Settings;
        for (int col = x - 3; col <= x + 3; col++)
        for (int row = top - 2; row <= floor + 2; row++)
        {
            ref TileSnapshot segment = ref input.Cell(col, row);
            if (!segment.HasTile || !settings.StructureRules.IsFrameImportant(segment.TileType))
                FrameHellNeighbor(input, col, row, 0, underworld: true);
            else if (segment.TileType == TileID.TreeAsh && segment.TileFrameNumber < Variants)
                CheckAshTree(ref segment, (col, row));
            input.FrameLateWall(col, row);
        }

        void CheckAshTree(ref TileSnapshot segment, (int X, int Y) at)
        {
            (int col, int row) = at;
            if (segment.LiquidAmount > 0 && !segment.CheckingLiquid && input.HasLiquidCapacity)
                input.QueueFrameLiquid(col, row);

            int fx = segment.FrameX, fy = segment.FrameY;
            bool fork = fx == 88 && fy is >= 0 and <= 44 || fx == 66 && fy is >= 66 and <= 130 ||
                fx == 110 && fy is >= 66 and <= 110 || fx == 132 && fy is >= 0 and <= 176;
            bool root = fx is (0 or 66 or 88) && fy is >= RootY and <= 176;
            if (fx is 22 or 44 && fy is >= RootY and <= 176)
            {
                TileSnapshot support = input.Cell(col, row + 1);
                TileSnapshot trunk = input.Cell(col + (fx == 22 ? -1 : 1), row);
                if (!support.HasTile || support.TileType != TileID.AshGrass || !trunk.HasTile || trunk.TileType != TileID.TreeAsh)
                {
                    // KillTile 对灰烬树的十个碎屑分别抽取两次生成随机数。
                    for (int dust = 0; dust < 10; dust++)
                    {
                        random.Next(10);
                        random.Next(12);
                    }
                    input.Cell(col, row, true);
                    segment.HasTile = segment.HalfBlock = segment.Inactive = segment.InvisibleBlock = segment.FullbrightBlock = false;
                    segment.TileType = segment.TileColor = segment.TileFrameNumber = 0;
                    segment.FrameX = segment.FrameY = -1;
                    input.FrameHellSquare(col, row);
                }
            }
            else if (fork || root)
            {
                ref TileSnapshot left = ref input.Cell(col - 1, row);
                ref TileSnapshot right = ref input.Cell(col + 1, row);
                bool hasLeft = left.HasTile && left.TileType == segment.TileType;
                bool hasRight = right.HasTile && right.TileType == segment.TileType;
                (int frameX, int baseY) = (root, hasLeft, hasRight) switch
                {
                    (false, true, true) => (110, 66),
                    (false, true, false) => (88, 0),
                    (false, false, true) => (66, 66),
                    (true, true, true) => (88, RootY),
                    (true, true, false) => (66, RootY),
                    (true, false, true) => (0, RootY),
                    _ => (0, 0)
                };
                // RangeFrame 使用保存的帧号，和生成时另抽的图集变体无关。
                int frameY = baseY + FrameStep * segment.TileFrameNumber;
                if (fx != frameX || fy != frameY)
                {
                    ref TileSnapshot framed = ref input.Cell(col, row, true);
                    framed.FrameX = (short)frameX;
                    framed.FrameY = (short)frameY;
                }
            }
        }
    }
}
