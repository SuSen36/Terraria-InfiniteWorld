using System;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

/// <summary>微光湖的选点、重试和造型共用一个来源，所有相交块只接收各自的裁片。</summary>
public sealed class ShimmerPass : ChunkGenPass
{
    private const int EdgeMargin = 200;
    // 湖半径最大124，开口可再走101格并向前探查两格。
    internal const int OpeningReach = 250;
    private const int TreeSalt = 0x53485400;
    private readonly int _regionalVersion;

    public ShimmerPass(int regionalVersion)
        : base("Shimmer", 1f,
            category: PassCategory.BiomeMaterial,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.ClippedFromSourceEvents,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            int width = layer._settings.Width;
            bool right = layer._settings.DungeonSide < 0;
            int minX = right ? (int)(width * 0.89) : EdgeMargin;
            int maxX = right ? width - EdgeMargin : (int)(width * 0.11);
            int fallbackMinX = right ? (int)(width * 0.8) : EdgeMargin;
            int fallbackMaxX = right ? width - EdgeMargin : (int)(width * 0.2);
            Rectangle bounds = Rectangle.FromLTRB(Math.Max(0, fallbackMinX - OpeningReach), 0,
                Math.Min(width, fallbackMaxX + OpeningReach), layer._settings.Height);

            // BindSites 会重建随机流。沿用本层创建时的种子，第一次抽样仍是中心 Y。
            layer.BindSites([new PassLayer.Site(bounds, layer._region._regionSeed, Draw)]);

            void Draw()
            {
                int num = 50;
                int num2 = (int)(layer._region._worldSurface + layer._region._rockLayer) / 2 + num;
                int num3 = (int)((double)((layer._settings.Height - 250) * 2) + layer._region._rockLayer) / 3;
                if (num3 > layer._settings.Height - 330 - 100 - 30)
                {
                    num3 = layer._settings.Height - 330 - 100 - 30;
                }
                if (num3 <= num2)
                {
                    num3 = num2 + 50;
                }
                int num4 = layer._random.Next(num2, num3);
                int num5 = layer._random.Next(minX, maxX);
                int num6 = (int)layer._region._worldSurface + 150;
                int num7 = (int)(layer._region._rockLayer + layer._region._worldSurface + 200.0) / 2;
                if (num7 <= num6)
                {
                    num7 = num6 + 50;
                }
                if (layer._settings.Anniversary)
                {
                    num4 = layer._random.Next(num6, num7);
                }
                int num8 = 0;
                while (!ShimmerMakeBiome(layer, num5, num4))
                {
                    num8++;
                    if (layer._settings.Anniversary && num8 < 10000)
                    {
                        num4 = layer._random.Next(num6, num7);
                        num5 = layer._random.Next(minX, maxX);
                    }
                    else if (num8 > 20000)
                    {
                        num4 = layer._random.Next((int)layer._region._worldSurface + 100 + 20, num3);
                        num5 = layer._random.Next(fallbackMinX, fallbackMaxX);
                    }
                    else
                    {
                        num4 = layer._random.Next((int)(layer._region._worldSurface + layer._region._rockLayer) / 2 + 20, num3);
                        num5 = layer._random.Next(minX, maxX);
                    }
                }
                layer.ShimmerCenter = new Point(num5, num4);
                int num9 = 200;
                Rectangle lake = new(num5 - num9 / 2, num4 - num9 / 2, num9, num9);
                layer.Structures.Add(lake);
                layer.PlacedStructures.Add((StructureType.Shimmer, num5, num4, lake));
            }
        })?.ProjectStructures(ctx);
    }

    private static bool ShimmerMakeBiome(PassLayer layer, int X, int Y)
    {
        int num = layer._random.Next(2);
        double num2 = 0.6;
        double num3 = 1.3;
        double num4 = 0.3;
        if (num == 0)
        {
            num2 = 0.55;
            num3 = 2.0;
        }
        num2 *= 1.05 - layer._random.NextDouble() * 0.1;
        num3 *= 1.05 - layer._random.NextDouble() * 0.1;
        num4 *= 1.0 - layer._random.NextDouble() * 0.1;
        int num5 = layer._random.Next(105, 125);
        int num6 = (int)((double)num5 * num4);
        int num7 = (int)((double)num5 * num2);
        int num8 = layer._random.Next(9, 13);
        int num9 = X - num5;
        int num10 = X + num5;
        int num11 = Y - num5;
        int num12 = Y + num5;
        for (int i = num11; i <= num12; i++)
        {
            for (int j = num9; j <= num10; j++)
            {
                if (j < 50 || i < 50 || j >= layer._settings.Width - 50 || i >= layer._settings.Height - 50)
                {
                    return false;
                }
                if (layer.Cell(j, i).TileType == 203 || layer.Cell(j, i).TileType == 25)
                {
                    return false;
                }
            }
        }
        int num13 = Y;
        if (layer._random.Next(4) == 0)
        {
            num13 = Y - layer._random.Next(2);
        }
        int num14 = Y - num8;
        if (layer._random.Next(4) == 0)
        {
            num14 = Y - num8 - layer._random.Next(2);
        }
        for (int k = num11; k <= num12; k++)
        {
            for (int l = num9; l <= num10; l++)
            {
                ref TileSnapshot drained = ref layer.Cell(l, k, true);
                drained.LiquidAmount = 0;
                if (layer._random.Next(4) == 0)
                {
                    num13 = Y - layer._random.Next(2);
                }
                if (layer._random.Next(4) == 0)
                {
                    num14 = Y - num8 + layer._random.Next(2);
                }
                int num15 = ((k <= Y) ? ((int)Math.Sqrt(Math.Pow((double)Math.Abs(l - X) * (1.0 + layer._random.NextDouble() * 0.02), 2.0) + Math.Pow((double)Math.Abs(k - Y) * 1.4 * (1.0 + layer._random.NextDouble() * 0.02), 2.0))) : ((int)Math.Sqrt(Math.Pow((double)Math.Abs(l - X) * (1.0 + layer._random.NextDouble() * 0.02), 2.0) + Math.Pow((double)Math.Abs(k - Y) * 1.2 * (1.0 + layer._random.NextDouble() * 0.02), 2.0))));
                if (num15 < num5)
                {
                    layer.Cell(l, k, true).TileColor = 0;
                    layer.Cell(l, k, true).WallColor = 0;
                    layer.Cell(l, k, true).Slope = 0;
                    layer.Cell(l, k, true).HalfBlock = false;
                    layer.Cell(l, k, true).TileType = 1;
                    if (l > num9 + 5 + layer._random.Next(2) && l < num10 - 5 - layer._random.Next(2))
                    {
                        layer.Cell(l, k, true).HasTile = true;
                    }
                    if ((double)num15 < (double)num5 * 0.9)
                    {
                        layer.Cell(l, k, true).WallType = 0;
                    }
                }
                num15 = (int)Math.Sqrt(Math.Pow((double)Math.Abs(l - X) * (1.0 + layer._random.NextDouble() * 0.02), 2.0) + Math.Pow((double)Math.Abs(k - Y) * num3 * (1.0 + layer._random.NextDouble() * 0.02), 2.0));
                if (k > num14 && k < num13)
                {
                    layer.Cell(l, k, true).HasTile = false;
                }
                if (k < num13 && num15 < (int)((double)num7 * (1.0 + layer._random.NextDouble() * 0.02)))
                {
                    layer.Cell(l, k, true).HasTile = false;
                }
                num15 = (int)Math.Sqrt(Math.Pow((double)Math.Abs(l - X) * (1.0 + layer._random.NextDouble() * 0.02), 2.0) + Math.Pow((double)(Math.Abs(k - Y) * 2) * (1.0 + layer._random.NextDouble() * 0.02), 2.0));
                if (k < Y - 1 || num15 >= (int)((double)num6 * (1.0 + layer._random.NextDouble() * 0.025)))
                {
                    continue;
                }
                if (k <= Y + 2 || num15 != num6 - 1 || layer._random.Next(2) != 0)
                {
                    layer.Cell(l, k, true).HasTile = false;
                }
                if (k >= Y)
                {
                    if (k == Y)
                    {
                        layer.Cell(l, k, true).LiquidAmount = 127;
                    }
                    else
                    {
                        layer.Cell(l, k, true).LiquidAmount = byte.MaxValue;
                    }
                    layer.Cell(l, k, true).LiquidType = (ushort)LiquidID.Shimmer;
                }
            }
        }
        if (num == 0)
        {
            num9 = (int)((double)X - (double)num5 * num4) - layer._random.Next(-15, 1) - 5;
            num10 = (int)((double)X + (double)num5 * num4) + layer._random.Next(0, 16);
            int m = num9;
            int num16 = 0;
            for (; m < num10; m += layer._random.Next(9, 14))
            {
                int num17 = Y - 3;
                while (!layer.Cell(m, num17).HasTile)
                {
                    num17--;
                }
                num17 -= 4;
                int num18 = layer._random.Next(5, 10);
                int num19 = layer._random.Next(15, 21);
                int n = m - num18;
                while (num18 > 0)
                {
                    for (n = m - num18; n < m + num18; n++)
                    {
                        layer.Cell(n, num17, true).HasTile = true;
                        layer.Cell(n, num17, true).TileType = 1;
                    }
                    num16++;
                    if (layer._random.Next(3) < num16)
                    {
                        num16 = 0;
                        num18--;
                        m += layer._random.Next(-1, 2);
                    }
                    if (num19 <= 0)
                    {
                        num18--;
                    }
                    num19--;
                    num17++;
                }
                n -= layer._random.Next(1, 3);
                layer.Cell(n, num17 - 2, true).HasTile = true;
                layer.Cell(n, num17 - 2, true).TileType = 1;
                layer.Cell(n, num17 - 1, true).HasTile = true;
                layer.Cell(n, num17 - 1, true).TileType = 1;
                layer.Cell(n, num17, true).HasTile = true;
                layer.Cell(n, num17, true).TileType = 1;
                if (layer._random.Next(2) == 0)
                {
                    layer.Cell(n, num17 + 1, true).HasTile = true;
                    layer.Cell(n, num17 + 1, true).TileType = 1;
                    layer.PlaceStoneTight(n, num17 + 2);
                }
                else
                {
                    layer.PlaceStoneTight(n, num17 + 1);
                }
            }
        }
        ShimmerMakeBiomeOpening(layer, -1, X - num5, Y, num8);
        ShimmerMakeBiomeOpening(layer, 1, X + num5, Y, num8);
        int num20 = 70;
        for (int num21 = 0; num21 < 500; num21++)
        {
            int num22 = layer._random.Next(X - num20, X + num20);
            int num23 = layer._random.Next(Y - 2, Y + 3);
            int num24 = layer._random.Next(7);
            int treeTileType = 0;
            switch (num24)
            {
            case 0:
                treeTileType = 583;
                break;
            case 1:
                treeTileType = 584;
                break;
            case 2:
                treeTileType = 585;
                break;
            case 3:
                treeTileType = 586;
                break;
            case 4:
                treeTileType = 587;
                break;
            case 5:
                treeTileType = 588;
                break;
            case 6:
                treeTileType = 589;
                break;
            }
            if (layer.SolidCell(num22 - 1, num23) && layer.SolidCell(num22 + 1, num23))
            {
                GrowShimmerTree(layer, (ushort)treeTileType, num22, num23);
            }
        }
        return true;
    }

    private static void ShimmerMakeBiomeOpening(PassLayer layer, int direction, int X, int Y, int caveOpenningSize)
    {
        int num = X;
        caveOpenningSize--;
        bool flag;
        do
        {
            num += direction;
            flag = true;
            for (int i = Y - caveOpenningSize + 1; i < Y - 1; i++)
            {
                if (layer.SolidCell(num, i))
                {
                    flag = false;
                }
                if (layer.SolidCell(num + direction, i))
                {
                    flag = false;
                }
                if (layer.SolidCell(num + direction * 2, i))
                {
                    flag = false;
                }
                layer.Cell(num, i, true).HasTile = false;
            }
            for (int j = Y - caveOpenningSize; j < Y; j++)
            {
                layer.Cell(num - direction, j, true).HasTile = false;
            }
            if (layer.SolidCell(num - direction, Y - caveOpenningSize - 1))
            {
                layer.Cell(num - direction, Y - caveOpenningSize - 1, true).WallType = 0;
            }
            if (layer.SolidCell(num - direction, Y))
            {
                layer.Cell(num - direction, Y, true).WallType = 0;
            }
            if (layer._random.Next(2) == 0)
            {
                Y += layer._random.Next(-1, 2);
            }
        }
        while (!flag && num >= 50 && num <= layer._settings.Width - 50 && Math.Abs(num - X) <= 100);
    }

    internal static bool GrowShimmerTree(PassLayer inputLayer, ushort treeType, int checkedX, int checkedY)
    {
        Random random = inputLayer.DecorationRandom ?? inputLayer._random;
        int i;
        for (i = checkedY; inputLayer.Cell(checkedX, i).TileType == 590; i++)
        {
        }
        if (inputLayer.Cell(checkedX - 1, i - 1).LiquidAmount != 0 || inputLayer.Cell(checkedX, i - 1).LiquidAmount != 0 || inputLayer.Cell(checkedX + 1, i - 1).LiquidAmount != 0)
        {
            return false;
        }
        TileSnapshot tile = inputLayer.Cell(checkedX, i);
        if (!(tile.HasTile && !tile.Inactive) || tile.HalfBlock || tile.Slope != 0)
        {
            return false;
        }
        bool flag = inputLayer._settings.StructureRules.IsGemTreeWall(inputLayer.Cell(checkedX, i - 1).WallType);
        if (!inputLayer._settings.StructureRules.IsGemTreeGround(tile.TileType) || !flag)
        {
            return false;
        }
        if ((!inputLayer.Cell(checkedX - 1, i).HasTile || !inputLayer._settings.StructureRules.IsGemTreeGround(inputLayer.Cell(checkedX - 1, i).TileType)) && (!inputLayer.Cell(checkedX + 1, i).HasTile || !inputLayer._settings.StructureRules.IsGemTreeGround(inputLayer.Cell(checkedX + 1, i).TileType)))
        {
            return false;
        }
        TileSnapshot cache = tile;

        int num = 2;
        ChunkRandomState source = new(inputLayer.Region.Settings.Seed, inputLayer.PlantGlobalX(checkedX));
        int num2 = source.HashRange(i, TreeSalt, 7, 13);
        int num3 = num2 + 4;
        if (!ShimmerTreeClear(inputLayer, (checkedX - num, checkedX + num), (i - num3, i - 1)))
        {
            return false;
        }
        bool flag2 = false;
        bool flag3 = false;
        int num4;
        for (int j = i - num2; j < i; j++)
        {
            ref TileSnapshot tile2 = ref inputLayer.Cell(checkedX, j, true);
            tile2.TileFrameNumber = (byte)(source.HashRange(j, TreeSalt + 1, 0, 3));
            tile2.HasTile = true;
            tile2.TileType = treeType;
            tile2.TileColor = cache.TileColor;

            tile2.FullbrightBlock = cache.FullbrightBlock;

            tile2.InvisibleBlock = cache.InvisibleBlock;
            num4 = (source.HashRange(j, TreeSalt + 2, 0, 3));
            int num5 = (source.HashRange(j, TreeSalt + 3, 0, 10));
            if (j == i - 1 || j == i - num2)
            {
                num5 = 0;
            }
            int attempt = 0;
            while (((num5 == 5 || num5 == 7) && flag2) || ((num5 == 6 || num5 == 7) && flag3))
            {
                attempt++;
                num5 = (source.HashRange(j, TreeSalt + 4 + attempt * 32, 0, 10));
            }
            flag2 = false;
            flag3 = false;
            if (num5 == 5 || num5 == 7)
            {
                flag2 = true;
            }
            if (num5 == 6 || num5 == 7)
            {
                flag3 = true;
            }
            switch (num5)
            {
            case 1:
                if (num4 == 0)
                {
                    tile2.FrameX = 0;
                    tile2.FrameY = 66;
                }
                if (num4 == 1)
                {
                    tile2.FrameX = 0;
                    tile2.FrameY = 88;
                }
                if (num4 == 2)
                {
                    tile2.FrameX = 0;
                    tile2.FrameY = 110;
                }
                break;
            case 2:
                if (num4 == 0)
                {
                    tile2.FrameX = 22;
                    tile2.FrameY = 0;
                }
                if (num4 == 1)
                {
                    tile2.FrameX = 22;
                    tile2.FrameY = 22;
                }
                if (num4 == 2)
                {
                    tile2.FrameX = 22;
                    tile2.FrameY = 44;
                }
                break;
            case 3:
                if (num4 == 0)
                {
                    tile2.FrameX = 44;
                    tile2.FrameY = 66;
                }
                if (num4 == 1)
                {
                    tile2.FrameX = 44;
                    tile2.FrameY = 88;
                }
                if (num4 == 2)
                {
                    tile2.FrameX = 44;
                    tile2.FrameY = 110;
                }
                break;
            case 4:
                if (num4 == 0)
                {
                    tile2.FrameX = 22;
                    tile2.FrameY = 66;
                }
                if (num4 == 1)
                {
                    tile2.FrameX = 22;
                    tile2.FrameY = 88;
                }
                if (num4 == 2)
                {
                    tile2.FrameX = 22;
                    tile2.FrameY = 110;
                }
                break;
            case 5:
                if (num4 == 0)
                {
                    tile2.FrameX = 88;
                    tile2.FrameY = 0;
                }
                if (num4 == 1)
                {
                    tile2.FrameX = 88;
                    tile2.FrameY = 22;
                }
                if (num4 == 2)
                {
                    tile2.FrameX = 88;
                    tile2.FrameY = 44;
                }
                break;
            case 6:
                if (num4 == 0)
                {
                    tile2.FrameX = 66;
                    tile2.FrameY = 66;
                }
                if (num4 == 1)
                {
                    tile2.FrameX = 66;
                    tile2.FrameY = 88;
                }
                if (num4 == 2)
                {
                    tile2.FrameX = 66;
                    tile2.FrameY = 110;
                }
                break;
            case 7:
                if (num4 == 0)
                {
                    tile2.FrameX = 110;
                    tile2.FrameY = 66;
                }
                if (num4 == 1)
                {
                    tile2.FrameX = 110;
                    tile2.FrameY = 88;
                }
                if (num4 == 2)
                {
                    tile2.FrameX = 110;
                    tile2.FrameY = 110;
                }
                break;
            default:
                if (num4 == 0)
                {
                    tile2.FrameX = 0;
                    tile2.FrameY = 0;
                }
                if (num4 == 1)
                {
                    tile2.FrameX = 0;
                    tile2.FrameY = 22;
                }
                if (num4 == 2)
                {
                    tile2.FrameX = 0;
                    tile2.FrameY = 44;
                }
                break;
            }
            if (num5 == 5 || num5 == 7)
            {
                ref TileSnapshot tile3 = ref inputLayer.Cell(checkedX - 1, j, true);
                tile3.HasTile = true;
                tile3.TileType = treeType;
                tile3.TileColor = cache.TileColor;

                tile3.FullbrightBlock = cache.FullbrightBlock;

                tile3.InvisibleBlock = cache.InvisibleBlock;
                num4 = (source.HashRange(j, TreeSalt + 5, 0, 3));
                if ((source.HashRange(j, TreeSalt + 6, 0, 3)) < 2)
                {
                    if (num4 == 0)
                    {
                        tile3.FrameX = 44;
                        tile3.FrameY = 198;
                    }
                    if (num4 == 1)
                    {
                        tile3.FrameX = 44;
                        tile3.FrameY = 220;
                    }
                    if (num4 == 2)
                    {
                        tile3.FrameX = 44;
                        tile3.FrameY = 242;
                    }
                }
                else
                {
                    if (num4 == 0)
                    {
                        tile3.FrameX = 66;
                        tile3.FrameY = 0;
                    }
                    if (num4 == 1)
                    {
                        tile3.FrameX = 66;
                        tile3.FrameY = 22;
                    }
                    if (num4 == 2)
                    {
                        tile3.FrameX = 66;
                        tile3.FrameY = 44;
                    }
                }
            }
            if (num5 != 6 && num5 != 7)
            {
                continue;
            }
            ref TileSnapshot tile4 = ref inputLayer.Cell(checkedX + 1, j, true);
            tile4.HasTile = true;
            tile4.TileType = treeType;
            tile4.TileColor = cache.TileColor;

            tile4.FullbrightBlock = cache.FullbrightBlock;

            tile4.InvisibleBlock = cache.InvisibleBlock;
            num4 = (source.HashRange(j, TreeSalt + 7, 0, 3));
            if ((source.HashRange(j, TreeSalt + 8, 0, 3)) < 2)
            {
                if (num4 == 0)
                {
                    tile4.FrameX = 66;
                    tile4.FrameY = 198;
                }
                if (num4 == 1)
                {
                    tile4.FrameX = 66;
                    tile4.FrameY = 220;
                }
                if (num4 == 2)
                {
                    tile4.FrameX = 66;
                    tile4.FrameY = 242;
                }
            }
            else
            {
                if (num4 == 0)
                {
                    tile4.FrameX = 88;
                    tile4.FrameY = 66;
                }
                if (num4 == 1)
                {
                    tile4.FrameX = 88;
                    tile4.FrameY = 88;
                }
                if (num4 == 2)
                {
                    tile4.FrameX = 88;
                    tile4.FrameY = 110;
                }
            }
        }
        bool flag4 = false;
        bool flag5 = false;
        if ((inputLayer.Cell(checkedX - 1, i).HasTile && !inputLayer.Cell(checkedX - 1, i).Inactive) && !inputLayer.Cell(checkedX - 1, i).HalfBlock && inputLayer.Cell(checkedX - 1, i).Slope == 0 && inputLayer._settings.StructureRules.SupportsTree(inputLayer.Cell(checkedX - 1, i).TileType))
        {
            flag4 = true;
        }
        if ((inputLayer.Cell(checkedX + 1, i).HasTile && !inputLayer.Cell(checkedX + 1, i).Inactive) && !inputLayer.Cell(checkedX + 1, i).HalfBlock && inputLayer.Cell(checkedX + 1, i).Slope == 0 && inputLayer._settings.StructureRules.SupportsTree(inputLayer.Cell(checkedX + 1, i).TileType))
        {
            flag5 = true;
        }
        if ((source.HashRange(i, TreeSalt + 9, 0, 3)) == 0)
        {
            flag4 = false;
        }
        if ((source.HashRange(i, TreeSalt + 10, 0, 3)) == 0)
        {
            flag5 = false;
        }
        if (flag5)
        {
            inputLayer.Cell(checkedX + 1, i - 1, true).HasTile = true;
            inputLayer.Cell(checkedX + 1, i - 1, true).TileType = treeType;
            inputLayer.Cell(checkedX + 1, i - 1, true).TileColor = cache.TileColor;

            inputLayer.Cell(checkedX + 1, i - 1, true).FullbrightBlock = cache.FullbrightBlock;

            inputLayer.Cell(checkedX + 1, i - 1, true).InvisibleBlock = cache.InvisibleBlock;
            num4 = (source.HashRange(i, TreeSalt + 11, 0, 3));
            if (num4 == 0)
            {
                inputLayer.Cell(checkedX + 1, i - 1, true).FrameX = 22;
                inputLayer.Cell(checkedX + 1, i - 1, true).FrameY = 132;
            }
            if (num4 == 1)
            {
                inputLayer.Cell(checkedX + 1, i - 1, true).FrameX = 22;
                inputLayer.Cell(checkedX + 1, i - 1, true).FrameY = 154;
            }
            if (num4 == 2)
            {
                inputLayer.Cell(checkedX + 1, i - 1, true).FrameX = 22;
                inputLayer.Cell(checkedX + 1, i - 1, true).FrameY = 176;
            }
        }
        if (flag4)
        {
            inputLayer.Cell(checkedX - 1, i - 1, true).HasTile = true;
            inputLayer.Cell(checkedX - 1, i - 1, true).TileType = treeType;
            inputLayer.Cell(checkedX - 1, i - 1, true).TileColor = cache.TileColor;

            inputLayer.Cell(checkedX - 1, i - 1, true).FullbrightBlock = cache.FullbrightBlock;

            inputLayer.Cell(checkedX - 1, i - 1, true).InvisibleBlock = cache.InvisibleBlock;
            num4 = (source.HashRange(i, TreeSalt + 12, 0, 3));
            if (num4 == 0)
            {
                inputLayer.Cell(checkedX - 1, i - 1, true).FrameX = 44;
                inputLayer.Cell(checkedX - 1, i - 1, true).FrameY = 132;
            }
            if (num4 == 1)
            {
                inputLayer.Cell(checkedX - 1, i - 1, true).FrameX = 44;
                inputLayer.Cell(checkedX - 1, i - 1, true).FrameY = 154;
            }
            if (num4 == 2)
            {
                inputLayer.Cell(checkedX - 1, i - 1, true).FrameX = 44;
                inputLayer.Cell(checkedX - 1, i - 1, true).FrameY = 176;
            }
        }
        num4 = (source.HashRange(i, TreeSalt + 13, 0, 3));
        if (flag4 && flag5)
        {
            if (num4 == 0)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 88;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 132;
            }
            if (num4 == 1)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 88;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 154;
            }
            if (num4 == 2)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 88;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 176;
            }
        }
        else if (flag4)
        {
            if (num4 == 0)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 0;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 132;
            }
            if (num4 == 1)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 0;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 154;
            }
            if (num4 == 2)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 0;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 176;
            }
        }
        else if (flag5)
        {
            if (num4 == 0)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 66;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 132;
            }
            if (num4 == 1)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 66;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 154;
            }
            if (num4 == 2)
            {
                inputLayer.Cell(checkedX, i - 1, true).FrameX = 66;
                inputLayer.Cell(checkedX, i - 1, true).FrameY = 176;
            }
        }
        if ((source.HashRange(i, TreeSalt + 14, 0, 13)) != 0)
        {
            num4 = (source.HashRange(i, TreeSalt + 15, 0, 3));
            if (num4 == 0)
            {
                inputLayer.Cell(checkedX, i - num2, true).FrameX = 22;
                inputLayer.Cell(checkedX, i - num2, true).FrameY = 198;
            }
            if (num4 == 1)
            {
                inputLayer.Cell(checkedX, i - num2, true).FrameX = 22;
                inputLayer.Cell(checkedX, i - num2, true).FrameY = 220;
            }
            if (num4 == 2)
            {
                inputLayer.Cell(checkedX, i - num2, true).FrameX = 22;
                inputLayer.Cell(checkedX, i - num2, true).FrameY = 242;
            }
        }
        else
        {
            num4 = (source.HashRange(i, TreeSalt + 16, 0, 3));
            if (num4 == 0)
            {
                inputLayer.Cell(checkedX, i - num2, true).FrameX = 0;
                inputLayer.Cell(checkedX, i - num2, true).FrameY = 198;
            }
            if (num4 == 1)
            {
                inputLayer.Cell(checkedX, i - num2, true).FrameX = 0;
                inputLayer.Cell(checkedX, i - num2, true).FrameY = 220;
            }
            if (num4 == 2)
            {
                inputLayer.Cell(checkedX, i - num2, true).FrameX = 0;
                inputLayer.Cell(checkedX, i - num2, true).FrameY = 242;
            }
        }
        if (inputLayer._version == ChunkGenerator.RegionalStalacVersion)
        {
            inputLayer.RangeFrame(checkedX - 2, i - num2 - 1, checkedX + 2, i + 1);
            return true;
        }
        for (int col = checkedX - 3; col <= checkedX + 3; col++)
            for (int row = i - num2 - 2; row <= i + 2; row++)
            {
                ref TileSnapshot segment = ref inputLayer.Cell(col, row);
                if (!segment.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(segment.TileType)) inputLayer.Frame(col, row);
                else if (segment.TileType is >= 583 and <= 589 && segment.TileFrameNumber < 3)
                {
                    // RangeFrame 的 CheckTreeWithSettings 以已保存的 frameNumber 重选连枝和根部的帧。
                    int fx = segment.FrameX, fy = segment.FrameY;
                    bool fork = fx == 88 && fy is >= 0 and <= 44 || fx == 66 && fy is >= 66 and <= 130 ||
                        fx == 110 && fy is >= 66 and <= 110 || fx == 132 && fy is >= 0 and <= 176;
                    bool root = fx is (0 or 66 or 88) && fy is >= 132 and <= 176;
                    if (fork || root)
                    {
                        ref TileSnapshot left = ref inputLayer.Cell(col - 1, row);
                        ref TileSnapshot right = ref inputLayer.Cell(col + 1, row);
                        bool hasLeft = left.HasTile && left.TileType == segment.TileType;
                        bool hasRight = right.HasTile && right.TileType == segment.TileType;
                        (int frameX, int baseY) = (root, hasLeft, hasRight) switch
                        {
                            (false, true, true) => (110, 66), (false, true, false) => (88, 0),
                            (false, false, true) => (66, 66), (true, true, true) => (88, 132),
                            (true, true, false) => (66, 132), (true, false, true) => (0, 132),
                            _ => (0, 0)
                        };
                        int frameY = baseY + 22 * segment.TileFrameNumber;
                        if (fx != frameX || fy != frameY)
                        {
                            ref TileSnapshot framed = ref inputLayer.Cell(col, row, true);
                            framed.FrameX = (short)frameX;
                            framed.FrameY = (short)frameY;
                        }
                    }
                }
                ref TileSnapshot wall = ref inputLayer.Cell(col, row);
                if (wall.WallType == 0) continue;
                int mask = (inputLayer.Cell(col,row-1).WallType != 0 ? 1 : 0) | (inputLayer.Cell(col-1,row).WallType != 0 ? 2 : 0) |
                    (inputLayer.Cell(col+1,row).WallType != 0 ? 4 : 0) | (inputLayer.Cell(col,row+1).WallType != 0 ? 8 : 0);
                ushort frame = DecorationFraming.DesertWallFrame(mask,col,row,wall.WallFrameBits & 3);
                if (frame != wall.WallFrameBits) inputLayer.Cell(col,row,true).WallFrameBits = frame;
            }
        return true;
    }

    private static bool ShimmerTreeClear(PassLayer inputLayer, (int Left, int Right) columns, (int Top, int Bottom) rows)
    {
        bool clear = columns.Left >= 0 && columns.Right < inputLayer._settings.Width && rows.Top >= 0 && rows.Bottom < inputLayer._settings.Height;
        for (int col = columns.Left; clear && col <= columns.Right; col++)
            for (int row = rows.Top; row <= rows.Bottom; row++)
            {
                ref TileSnapshot tile = ref inputLayer.Cell(col, row);
                if (!tile.HasTile) continue;
                if (inputLayer._settings.StructureRules.IsSapling(tile.TileType)) break;
                if (inputLayer._settings.StructureRules.IgnoresSapling(tile.TileType)) continue;
                clear = false;
                break;
            }
        return clear;
    }
}
