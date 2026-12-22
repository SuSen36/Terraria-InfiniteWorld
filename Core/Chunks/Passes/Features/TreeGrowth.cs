using System;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class TreeGrowth
{
    internal static bool EmptyTileCheck(this PassLayer inputLayer, int startX, int endX, int startY, int endY, int ignoreID = -1)
    {
        if (startX < 0)
        {
            return false;
        }
        if (endX >= inputLayer._settings.Width)
        {
            return false;
        }
        if (startY < 0)
        {
            return false;
        }
        if (endY >= inputLayer._settings.Height)
        {
            return false;
        }
        bool flag = false;
        if (ignoreID != -1 && inputLayer._settings.DecorationRules.CommonSaplings[ignoreID])
        {
            flag = true;
        }
        for (int i = startX; i < endX + 1; i++)
        {
            for (int j = startY; j < endY + 1; j++)
            {
                if (!inputLayer.Cell(i, j).HasTile)
                {
                    continue;
                }
                switch (ignoreID)
                {
                case -1:
                    return false;
                case 11:
                    if (inputLayer.Cell(i, j).TileType == 11)
                    {
                        continue;
                    }
                    return false;
                case 71:
                    if (inputLayer.Cell(i, j).TileType == 71)
                    {
                        continue;
                    }
                    return false;
                }
                if (flag)
                {
                    if (inputLayer._settings.DecorationRules.CommonSaplings[inputLayer.Cell(i, j).TileType])
                    {
                        break;
                    }
                    if (!inputLayer._settings.DecorationRules.IgnoredBySaplings[inputLayer.Cell(i, j).TileType])
                    {
                        return false;
                    }
                }
            }
        }
        return true;
    }

    internal static bool GrowTree(this PassLayer inputLayer, int i, int y, Random? random = null, int? surfaceY = null)
    {
        random ??= inputLayer._random;
        int j;
        for (j = y; inputLayer._settings.DecorationRules.TreeSaplings[inputLayer.Cell(i, j).TileType]; j++)
        {
        }
        if ((inputLayer.Cell(i - 1, j - 1).LiquidAmount != 0 || inputLayer.Cell(i, j - 1).LiquidAmount != 0 || inputLayer.Cell(i + 1, j - 1).LiquidAmount != 0) && !inputLayer._settings.NotTheBees)
        {
            return false;
        }
        if ((inputLayer.Cell(i, j).HasTile && !inputLayer.Cell(i, j).Inactive) && !inputLayer.Cell(i, j).HalfBlock && inputLayer.Cell(i, j).Slope == 0 && inputLayer._settings.StructureRules.SupportsTree(inputLayer.Cell(i, j).TileType) && ((inputLayer._settings.Remix && (double)j > (surfaceY ?? inputLayer._region._worldSurface)) || inputLayer.Cell(i, j - 1).WallType == 0 || inputLayer._settings.DecorationRules.PlantWalls[inputLayer.Cell(i, j - 1).WallType]) && ((inputLayer.Cell(i - 1, j).HasTile && inputLayer._settings.StructureRules.SupportsTree(inputLayer.Cell(i - 1, j).TileType)) || (inputLayer.Cell(i + 1, j).HasTile && inputLayer._settings.StructureRules.SupportsTree(inputLayer.Cell(i + 1, j).TileType))))
        {
            TileSnapshot cache = inputLayer.Cell(i, j);
            int num = 2;
            int num2 = random.Next(5, 17);
            int num3 = num2 + 4;
            if (inputLayer.Cell(i, j).TileType == 60)
            {
                num3 += 5;
            }
            bool flag = false;
            if (inputLayer.Cell(i, j).TileType == 70 && inputLayer.EmptyTileCheck(i - num, i + num, j - num3, j - 3, 20) && inputLayer.EmptyTileCheck(i - 1, i + 1, j - 2, j - 1, 20))
            {
                flag = true;
            }
            if (inputLayer.EmptyTileCheck(i - num, i + num, j - num3, j - 1, 20))
            {
                flag = true;
            }
            if (flag)
            {
                bool flag2 = inputLayer._settings.Remix && (double)j < (surfaceY ?? inputLayer._region._worldSurface);
                bool flag3 = false;
                bool flag4 = false;
                int num4;
                for (int k = j - num2; k < j; k++)
                {
                    inputLayer.Cell(i, k, true).TileFrameNumber = (byte)random.Next(3);
                    inputLayer.Cell(i, k, true).HasTile = true;
                    inputLayer.Cell(i, k, true).TileType = 5;
                    LateGrowth.CopyAshTreeColor(ref inputLayer.Cell(i, k, true), cache);
                    num4 = random.Next(3);
                    int num5 = random.Next(10);
                    if (k == j - 1 || k == j - num2)
                    {
                        num5 = 0;
                    }
                    while (((num5 == 5 || num5 == 7) && flag3) || ((num5 == 6 || num5 == 7) && flag4))
                    {
                        num5 = random.Next(10);
                    }
                    flag3 = false;
                    flag4 = false;
                    if (num5 == 5 || num5 == 7)
                    {
                        flag3 = true;
                    }
                    if (num5 == 6 || num5 == 7)
                    {
                        flag4 = true;
                    }
                    switch (num5)
                    {
                    case 1:
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 0;
                            inputLayer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 0;
                            inputLayer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 0;
                            inputLayer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    case 2:
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 22;
                            inputLayer.Cell(i, k, true).FrameY = 0;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 22;
                            inputLayer.Cell(i, k, true).FrameY = 22;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 22;
                            inputLayer.Cell(i, k, true).FrameY = 44;
                        }
                        break;
                    case 3:
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 44;
                            inputLayer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 44;
                            inputLayer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 44;
                            inputLayer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    case 4:
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 22;
                            inputLayer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 22;
                            inputLayer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 22;
                            inputLayer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    case 5:
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 88;
                            inputLayer.Cell(i, k, true).FrameY = 0;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 88;
                            inputLayer.Cell(i, k, true).FrameY = 22;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 88;
                            inputLayer.Cell(i, k, true).FrameY = 44;
                        }
                        break;
                    case 6:
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 66;
                            inputLayer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 66;
                            inputLayer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 66;
                            inputLayer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    case 7:
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 110;
                            inputLayer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 110;
                            inputLayer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 110;
                            inputLayer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    default:
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 0;
                            inputLayer.Cell(i, k, true).FrameY = 0;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 0;
                            inputLayer.Cell(i, k, true).FrameY = 22;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i, k, true).FrameX = 0;
                            inputLayer.Cell(i, k, true).FrameY = 44;
                        }
                        break;
                    }
                    if (num5 == 5 || num5 == 7)
                    {
                        inputLayer.Cell(i - 1, k, true).HasTile = true;
                        inputLayer.Cell(i - 1, k, true).TileType = 5;
                        LateGrowth.CopyAshTreeColor(ref inputLayer.Cell(i - 1, k, true), cache);
                        num4 = random.Next(3);
                        if (random.Next(3) < 2 && !flag2)
                        {
                            if (num4 == 0)
                            {
                                inputLayer.Cell(i - 1, k, true).FrameX = 44;
                                inputLayer.Cell(i - 1, k, true).FrameY = 198;
                            }
                            if (num4 == 1)
                            {
                                inputLayer.Cell(i - 1, k, true).FrameX = 44;
                                inputLayer.Cell(i - 1, k, true).FrameY = 220;
                            }
                            if (num4 == 2)
                            {
                                inputLayer.Cell(i - 1, k, true).FrameX = 44;
                                inputLayer.Cell(i - 1, k, true).FrameY = 242;
                            }
                        }
                        else
                        {
                            if (num4 == 0)
                            {
                                inputLayer.Cell(i - 1, k, true).FrameX = 66;
                                inputLayer.Cell(i - 1, k, true).FrameY = 0;
                            }
                            if (num4 == 1)
                            {
                                inputLayer.Cell(i - 1, k, true).FrameX = 66;
                                inputLayer.Cell(i - 1, k, true).FrameY = 22;
                            }
                            if (num4 == 2)
                            {
                                inputLayer.Cell(i - 1, k, true).FrameX = 66;
                                inputLayer.Cell(i - 1, k, true).FrameY = 44;
                            }
                        }
                    }
                    if (num5 != 6 && num5 != 7)
                    {
                        continue;
                    }
                    inputLayer.Cell(i + 1, k, true).HasTile = true;
                    inputLayer.Cell(i + 1, k, true).TileType = 5;
                    LateGrowth.CopyAshTreeColor(ref inputLayer.Cell(i + 1, k, true), cache);
                    num4 = random.Next(3);
                    if (random.Next(3) < 2 && !flag2)
                    {
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i + 1, k, true).FrameX = 66;
                            inputLayer.Cell(i + 1, k, true).FrameY = 198;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i + 1, k, true).FrameX = 66;
                            inputLayer.Cell(i + 1, k, true).FrameY = 220;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i + 1, k, true).FrameX = 66;
                            inputLayer.Cell(i + 1, k, true).FrameY = 242;
                        }
                    }
                    else
                    {
                        if (num4 == 0)
                        {
                            inputLayer.Cell(i + 1, k, true).FrameX = 88;
                            inputLayer.Cell(i + 1, k, true).FrameY = 66;
                        }
                        if (num4 == 1)
                        {
                            inputLayer.Cell(i + 1, k, true).FrameX = 88;
                            inputLayer.Cell(i + 1, k, true).FrameY = 88;
                        }
                        if (num4 == 2)
                        {
                            inputLayer.Cell(i + 1, k, true).FrameX = 88;
                            inputLayer.Cell(i + 1, k, true).FrameY = 110;
                        }
                    }
                }
                int num6 = random.Next(3);
                bool flag5 = false;
                bool flag6 = false;
                if ((inputLayer.Cell(i - 1, j).HasTile && !inputLayer.Cell(i - 1, j).Inactive) && !inputLayer.Cell(i - 1, j).HalfBlock && inputLayer.Cell(i - 1, j).Slope == 0 && inputLayer._settings.StructureRules.SupportsTree(inputLayer.Cell(i - 1, j).TileType))
                {
                    flag5 = true;
                }
                if ((inputLayer.Cell(i + 1, j).HasTile && !inputLayer.Cell(i + 1, j).Inactive) && !inputLayer.Cell(i + 1, j).HalfBlock && inputLayer.Cell(i + 1, j).Slope == 0 && inputLayer._settings.StructureRules.SupportsTree(inputLayer.Cell(i + 1, j).TileType))
                {
                    flag6 = true;
                }
                if (!flag5)
                {
                    if (num6 == 0)
                    {
                        num6 = 2;
                    }
                    if (num6 == 1)
                    {
                        num6 = 3;
                    }
                }
                if (!flag6)
                {
                    if (num6 == 0)
                    {
                        num6 = 1;
                    }
                    if (num6 == 2)
                    {
                        num6 = 3;
                    }
                }
                if (flag5 && !flag6)
                {
                    num6 = 2;
                }
                if (flag6 && !flag5)
                {
                    num6 = 1;
                }
                if (num6 == 0 || num6 == 1)
                {
                    inputLayer.Cell(i + 1, j - 1, true).HasTile = true;
                    inputLayer.Cell(i + 1, j - 1, true).TileType = 5;
                    LateGrowth.CopyAshTreeColor(ref inputLayer.Cell(i + 1, j - 1, true), cache);
                    num4 = random.Next(3);
                    if (num4 == 0)
                    {
                        inputLayer.Cell(i + 1, j - 1, true).FrameX = 22;
                        inputLayer.Cell(i + 1, j - 1, true).FrameY = 132;
                    }
                    if (num4 == 1)
                    {
                        inputLayer.Cell(i + 1, j - 1, true).FrameX = 22;
                        inputLayer.Cell(i + 1, j - 1, true).FrameY = 154;
                    }
                    if (num4 == 2)
                    {
                        inputLayer.Cell(i + 1, j - 1, true).FrameX = 22;
                        inputLayer.Cell(i + 1, j - 1, true).FrameY = 176;
                    }
                }
                if (num6 == 0 || num6 == 2)
                {
                    inputLayer.Cell(i - 1, j - 1, true).HasTile = true;
                    inputLayer.Cell(i - 1, j - 1, true).TileType = 5;
                    LateGrowth.CopyAshTreeColor(ref inputLayer.Cell(i - 1, j - 1, true), cache);
                    num4 = random.Next(3);
                    if (num4 == 0)
                    {
                        inputLayer.Cell(i - 1, j - 1, true).FrameX = 44;
                        inputLayer.Cell(i - 1, j - 1, true).FrameY = 132;
                    }
                    if (num4 == 1)
                    {
                        inputLayer.Cell(i - 1, j - 1, true).FrameX = 44;
                        inputLayer.Cell(i - 1, j - 1, true).FrameY = 154;
                    }
                    if (num4 == 2)
                    {
                        inputLayer.Cell(i - 1, j - 1, true).FrameX = 44;
                        inputLayer.Cell(i - 1, j - 1, true).FrameY = 176;
                    }
                }
                num4 = random.Next(3);
                switch (num6)
                {
                case 0:
                    if (num4 == 0)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 88;
                        inputLayer.Cell(i, j - 1, true).FrameY = 132;
                    }
                    if (num4 == 1)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 88;
                        inputLayer.Cell(i, j - 1, true).FrameY = 154;
                    }
                    if (num4 == 2)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 88;
                        inputLayer.Cell(i, j - 1, true).FrameY = 176;
                    }
                    break;
                case 1:
                    if (num4 == 0)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 0;
                        inputLayer.Cell(i, j - 1, true).FrameY = 132;
                    }
                    if (num4 == 1)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 0;
                        inputLayer.Cell(i, j - 1, true).FrameY = 154;
                    }
                    if (num4 == 2)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 0;
                        inputLayer.Cell(i, j - 1, true).FrameY = 176;
                    }
                    break;
                case 2:
                    if (num4 == 0)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 66;
                        inputLayer.Cell(i, j - 1, true).FrameY = 132;
                    }
                    if (num4 == 1)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 66;
                        inputLayer.Cell(i, j - 1, true).FrameY = 154;
                    }
                    if (num4 == 2)
                    {
                        inputLayer.Cell(i, j - 1, true).FrameX = 66;
                        inputLayer.Cell(i, j - 1, true).FrameY = 176;
                    }
                    break;
                }
                if (random.Next(13) != 0 && !flag2)
                {
                    num4 = random.Next(3);
                    if (num4 == 0)
                    {
                        inputLayer.Cell(i, j - num2, true).FrameX = 22;
                        inputLayer.Cell(i, j - num2, true).FrameY = 198;
                    }
                    if (num4 == 1)
                    {
                        inputLayer.Cell(i, j - num2, true).FrameX = 22;
                        inputLayer.Cell(i, j - num2, true).FrameY = 220;
                    }
                    if (num4 == 2)
                    {
                        inputLayer.Cell(i, j - num2, true).FrameX = 22;
                        inputLayer.Cell(i, j - num2, true).FrameY = 242;
                    }
                }
                else
                {
                    num4 = random.Next(3);
                    if (num4 == 0)
                    {
                        inputLayer.Cell(i, j - num2, true).FrameX = 0;
                        inputLayer.Cell(i, j - num2, true).FrameY = 198;
                    }
                    if (num4 == 1)
                    {
                        inputLayer.Cell(i, j - num2, true).FrameX = 0;
                        inputLayer.Cell(i, j - num2, true).FrameY = 220;
                    }
                    if (num4 == 2)
                    {
                        inputLayer.Cell(i, j - num2, true).FrameX = 0;
                        inputLayer.Cell(i, j - num2, true).FrameY = 242;
                    }
                }
                inputLayer.RangeFrame(i - 2, j - num2 - 1, i + 2, j + 1);
                return true;
            }
        }
        return false;
    }

    internal static bool GrowTreeWithSettings(this PassLayer inputLayer, int checkedX, int checkedY, ushort treeType, Random? random = null)
    {
        random ??= inputLayer._random;
        int i;
        for (i = checkedY; inputLayer.Cell(checkedX, i).TileType == (treeType - 1); i++)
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
        bool flag = inputLayer._settings.DecorationRules.PlantWalls[inputLayer.Cell(checkedX, i - 1).WallType];
        if (!inputLayer._settings.DecorationRules.ConvertibleGrass[tile.TileType] || !flag)
        {
            return false;
        }
        if ((!inputLayer.Cell(checkedX - 1, i).HasTile || !inputLayer._settings.DecorationRules.ConvertibleGrass[inputLayer.Cell(checkedX - 1, i).TileType]) && (!inputLayer.Cell(checkedX + 1, i).HasTile || !inputLayer._settings.DecorationRules.ConvertibleGrass[inputLayer.Cell(checkedX + 1, i).TileType]))
        {
            return false;
        }
        TileSnapshot cache = inputLayer.Cell(checkedX, i);
        int num = 2;
        int num2 = random.Next(7, 12 + 1);
        int num3 = num2 + 4;
        if (!inputLayer.EmptyTileCheck(checkedX - num, checkedX + num, i - num3, i - 1, 20))
        {
            return false;
        }
        bool flag2 = false;
        bool flag3 = false;
        int num4;
        for (int j = i - num2; j < i; j++)
        {
            ref TileSnapshot tile2 = ref inputLayer.Cell(checkedX, j, true);
            tile2.TileFrameNumber = (byte)random.Next(3);
            tile2.HasTile = true;
            tile2.TileType = treeType;
            LateGrowth.CopyAshTreeColor(ref tile2, cache);
            num4 = random.Next(3);
            int num5 = random.Next(10);
            if (j == i - 1 || j == i - num2)
            {
                num5 = 0;
            }
            while (((num5 == 5 || num5 == 7) && flag2) || ((num5 == 6 || num5 == 7) && flag3))
            {
                num5 = random.Next(10);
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
                LateGrowth.CopyAshTreeColor(ref tile3, cache);
                num4 = random.Next(3);
                if (random.Next(3) < 2)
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
            LateGrowth.CopyAshTreeColor(ref tile4, cache);
            num4 = random.Next(3);
            if (random.Next(3) < 2)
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
        if (random.Next(3) == 0)
        {
            flag4 = false;
        }
        if (random.Next(3) == 0)
        {
            flag5 = false;
        }
        if (flag5)
        {
            inputLayer.Cell(checkedX + 1, i - 1, true).HasTile = true;
            inputLayer.Cell(checkedX + 1, i - 1, true).TileType = treeType;
            LateGrowth.CopyAshTreeColor(ref inputLayer.Cell(checkedX + 1, i - 1, true), cache);
            num4 = random.Next(3);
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
            LateGrowth.CopyAshTreeColor(ref inputLayer.Cell(checkedX - 1, i - 1, true), cache);
            num4 = random.Next(3);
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
        num4 = random.Next(3);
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
        if (random.Next(13) != 0)
        {
            num4 = random.Next(3);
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
            num4 = random.Next(3);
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
        inputLayer.RangeFrame(checkedX - 2, i - num2 - 1, checkedX + 2, i + 1);
        return true;
    }

    internal static bool GrowPalmTree(this PassLayer inputLayer, int i, int y, Random? random = null)
    {
        random ??= inputLayer._random;
        int num = y;
        if (!inputLayer.InsideDecorationRegion(i, y))
        {
            return false;
        }
        while (inputLayer._settings.DecorationRules.TreeSaplings[inputLayer.Cell(i, num).TileType])
        {
            num++;
        }
        ref TileSnapshot tile = ref inputLayer.Cell(i, num);
        ref TileSnapshot tile2 = ref inputLayer.Cell(i, num - 1, true);
        byte color = 0;


        if (!tile.HasTile || tile.HalfBlock || tile.Slope != 0)
        {
            return false;
        }
        if (tile2.WallType != 0 || tile2.LiquidAmount != 0)
        {
            return false;
        }
        bool flag = true;
        if (tile.TileType != 53 && tile.TileType != 234 && tile.TileType != 116 && tile.TileType != 112)
        {
            flag = false;
        }
        if (!flag && !inputLayer._settings.DecorationRules.CanGrowModPalmTree(tile.TileType))
        {
            return false;
        }
        if (!inputLayer.EmptyTileCheck(i, i, num - 2, num - 1, 20))
        {
            return false;
        }
        if (!inputLayer.EmptyTileCheck(i - 1, i + 1, num - 30, num - 3, 20))
        {
            return false;
        }
        int num2 = random.Next(10, 21);
        int num3 = random.Next(-8, 9);
        num3 *= 2;
        short num4 = 0;
        for (int j = 0; j < num2; j++)
        {
            tile = ref inputLayer.Cell(i, num - 1 - j, true);
            if (j == 0)
            {
                tile.HasTile = true;
                tile.TileType = 323;
                tile.FrameX = 66;
                tile.FrameY = 0;
                tile.TileColor = color;
                continue;
            }
            if (j == num2 - 1)
            {
                tile.HasTile = true;
                tile.TileType = 323;
                tile.FrameX = (short)(22 * random.Next(4, 7));
                tile.FrameY = num4;
                tile.TileColor = color;
                continue;
            }
            if (num4 != num3)
            {
                double num5 = (double)j / (double)num2;
                if (!(num5 < 0.25))
                {
                    if ((!(num5 < 0.5) || random.Next(13) != 0) && (!(num5 < 0.7) || random.Next(9) != 0) && num5 < 0.95)
                    {
                        random.Next(5);
                    }
                    short num6 = (short)Math.Sign(num3);
                    num4 += (short)(num6 * 2);
                }
            }
            tile.HasTile = true;
            tile.TileType = 323;
            tile.FrameX = (short)(22 * random.Next(0, 3));
            tile.FrameY = num4;
            tile.TileColor = color;
        }
        inputLayer.RangeFrame(i - 2, num - num2 - 1, i + 2, num + 1);

        return true;
    }

    internal static void CheckTree(this PassLayer inputLayer, int i, int j)
    {
        int num = -1;
        int num2 = -1;
        int num3 = -1;
        int num4 = -1;
        ref TileSnapshot tile = ref inputLayer.Cell(i, j, true);
        int type = tile.TileType;
        tile = ref inputLayer.Cell(i, j);
        int frameX = tile.FrameX;
        tile = ref inputLayer.Cell(i, j);
        int frameY = tile.FrameY;

        {
            tile = ref inputLayer.Cell(i - 1, j);
            if (tile.HasTile)
            {
                tile = ref inputLayer.Cell(i - 1, j);
                num2 = tile.TileType;
            }
        }

        {
            tile = ref inputLayer.Cell(i + 1, j);
            if (tile.HasTile)
            {
                tile = ref inputLayer.Cell(i + 1, j);
                num3 = tile.TileType;
            }
        }

        {
            tile = ref inputLayer.Cell(i, j - 1);
            if (tile.HasTile)
            {
                tile = ref inputLayer.Cell(i, j - 1);
                num = tile.TileType;
            }
        }

        {
            tile = ref inputLayer.Cell(i, j + 1);
            if (tile.HasTile)
            {
                tile = ref inputLayer.Cell(i, j + 1);
                num4 = tile.TileType;
            }
        }

        {
            tile = ref inputLayer.Cell(i - 1, j - 1);
            if (tile.HasTile)
            {
                tile = ref inputLayer.Cell(i - 1, j - 1);
                _ = tile.TileType;
            }
        }

        {
            tile = ref inputLayer.Cell(i + 1, j - 1);
            if (tile.HasTile)
            {
                tile = ref inputLayer.Cell(i + 1, j - 1);
                _ = tile.TileType;
            }
        }

        {
            tile = ref inputLayer.Cell(i - 1, j + 1);
            if (tile.HasTile)
            {
                tile = ref inputLayer.Cell(i - 1, j + 1);
                _ = tile.TileType;
            }
        }

        {
            tile = ref inputLayer.Cell(i + 1, j + 1);
            if (tile.HasTile)
            {
                tile = ref inputLayer.Cell(i + 1, j + 1);
                _ = tile.TileType;
            }
        }
        if (num4 == 23 || num4 == 661)
        {
            num4 = 2;
        }
        if (num4 == 477)
        {
            num4 = 2;
        }
        if (num4 == 60)
        {
            num4 = 2;
        }
        if (num4 == 70)
        {
            num4 = 2;
        }
        if (num4 == 109)
        {
            num4 = 2;
        }
        if (num4 == 147)
        {
            num4 = 2;
        }
        if (num4 == 199 || num4 == 662)
        {
            num4 = 2;
        }
        if (num4 == 492)
        {
            num4 = 2;
        }
        if (inputLayer._settings.DecorationRules.CanGrowModTree(num4))
        {
            num4 = 2;
        }
        if (num4 != 2 && num4 != type)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameX == 0)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY <= 130)
                {
                    goto IL_03b4;
                }
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameX == 22)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY <= 130)
                {
                    goto IL_03b4;
                }
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameX == 44)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY <= 130)
                {
                    goto IL_03b4;
                }
            }
        }
        goto IL_03be;
        IL_03b4:
        inputLayer.KillDecorationTile(i, j);
        goto IL_03be;
        IL_05e9:
        if (num2 == type && num3 == type)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 0)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 110;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 66;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 1)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 110;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 88;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 2)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 110;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 110;
            }
        }
        else if (num2 == type)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 0)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 88;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 0;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 1)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 88;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 22;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 2)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 88;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 44;
            }
        }
        else if (num3 == type)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 0)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 66;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 66;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 1)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 66;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 88;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 2)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 66;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 110;
            }
        }
        else
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 0)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 0;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 0;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 1)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 0;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 22;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 2)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 0;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 44;
            }
        }
        goto IL_0978;
        IL_0e29:
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX == 44)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY != 198)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY != 220)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.FrameY != 242)
                    {
                        goto IL_0eb1;
                    }
                }
            }
            goto IL_0e9a;
        }
        goto IL_0eb1;
        IL_0f1f:
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX == 66)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY != 198)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY != 220)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.FrameY != 242)
                    {
                        goto IL_0fa7;
                    }
                }
            }
            goto IL_0f90;
        }
        goto IL_0fa7;
        IL_103b:
        if (num2 == type || num3 == type)
        {
            if (num4 == type)
            {
                if (num2 == type && num3 == type)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 0)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 132;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 1)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 154;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 2)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 176;
                    }
                }
                else if (num2 == type)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 0)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 0;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 1)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 22;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 2)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 44;
                    }
                }
                else if (num3 == type)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 0)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 66;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 1)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 88;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 2)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 132;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 110;
                    }
                }
            }
            else if (num2 == type && num3 == type)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 0)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 132;
                }
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 1)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 154;
                }
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 2)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 176;
                }
            }
            else if (num2 == type)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 0)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 0;
                }
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 1)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 22;
                }
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 2)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 44;
                }
            }
            else if (num3 == type)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 0)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 66;
                }
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 1)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 88;
                }
                tile = ref inputLayer.Cell(i, j);
                if (tile.TileFrameNumber == 2)
                {
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameX = 154;
                    tile = ref inputLayer.Cell(i, j);
                    tile.FrameY = 110;
                }
            }
        }
        else
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 0)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 110;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 0;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 1)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 110;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 22;
            }
            tile = ref inputLayer.Cell(i, j);
            if (tile.TileFrameNumber == 2)
            {
                tile = ref inputLayer.Cell(i, j);
                tile.FrameX = 110;
                tile = ref inputLayer.Cell(i, j);
                tile.FrameY = 44;
            }
        }
        goto IL_16e6;
        IL_0f90:
        if (num2 != type)
        {
            inputLayer.KillDecorationTile(i, j);
        }
        goto IL_16e6;
        IL_0fa7:
        if (num4 == -1 || num4 == 23)
        {
            inputLayer.KillDecorationTile(i, j);
        }
        else if (num != type)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY < 198)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameX != 22)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.FrameX != 44)
                    {
                        goto IL_103b;
                    }
                }
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY < 132)
                {
                    goto IL_103b;
                }
            }
        }
        goto IL_16e6;
        IL_0978:
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameY >= 132)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY <= 176)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameX != 0)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.FrameX != 66)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        if (tile.FrameX != 88)
                        {
                            goto IL_0dbd;
                        }
                    }
                }
                if (num4 != 2)
                {
                    inputLayer.KillDecorationTile(i, j);
                }
                if (num2 != type && num3 != type)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 0)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 0;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 0;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 1)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 0;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 22;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 2)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 0;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 44;
                    }
                }
                else if (num2 != type)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 0)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 0;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 132;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 1)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 0;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 154;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 2)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 0;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 176;
                    }
                }
                else if (num3 != type)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 0)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 66;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 132;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 1)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 66;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 154;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 2)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 66;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 176;
                    }
                }
                else
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 0)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 88;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 132;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 1)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 88;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 154;
                    }
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.TileFrameNumber == 2)
                    {
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameX = 88;
                        tile = ref inputLayer.Cell(i, j);
                        tile.FrameY = 176;
                    }
                }
            }
        }
        goto IL_0dbd;
        IL_0dbd:
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX != 66)
        {
            goto IL_0e29;
        }
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameY != 0)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY != 22)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY != 44)
                {
                    goto IL_0e29;
                }
            }
        }
        goto IL_0e9a;
        IL_0e9a:
        if (num3 != type)
        {
            inputLayer.KillDecorationTile(i, j);
        }
        goto IL_16e6;
        IL_16e6:
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX != frameX)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY != frameY && frameX >= 0 && frameY >= 0)
            {
                inputLayer.FrameDecorationTile(i - 1, j);
                inputLayer.FrameDecorationTile(i + 1, j);
                inputLayer.FrameDecorationTile(i, j - 1);
                inputLayer.FrameDecorationTile(i, j + 1);
            }
        }
        return;
        IL_0eb1:
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX != 88)
        {
            goto IL_0f1f;
        }
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameY != 66)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY != 88)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY != 110)
                {
                    goto IL_0f1f;
                }
            }
        }
        goto IL_0f90;
        IL_03be:
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX >= 22)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameX <= 44)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY >= 132)
                {
                    tile = ref inputLayer.Cell(i, j);
                    if (tile.FrameY <= 176)
                    {
                        if (num4 != 2)
                        {
                            inputLayer.KillDecorationTile(i, j);
                        }
                        else
                        {
                            tile = ref inputLayer.Cell(i, j);
                            if (tile.FrameX != 22 || num2 != type)
                            {
                                tile = ref inputLayer.Cell(i, j);
                                if (tile.FrameX != 44 || num3 != type)
                                {
                                    inputLayer.KillDecorationTile(i, j);
                                }
                            }
                        }
                        goto IL_0978;
                    }
                }
            }
        }
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX == 88)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY >= 0)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY <= 44)
                {
                    goto IL_05e9;
                }
            }
        }
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX == 66)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY >= 66)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY <= 130)
                {
                    goto IL_05e9;
                }
            }
        }
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX == 110)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY >= 66)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY <= 110)
                {
                    goto IL_05e9;
                }
            }
        }
        tile = ref inputLayer.Cell(i, j);
        if (tile.FrameX == 132)
        {
            tile = ref inputLayer.Cell(i, j);
            if (tile.FrameY >= 0)
            {
                tile = ref inputLayer.Cell(i, j);
                if (tile.FrameY <= 176)
                {
                    goto IL_05e9;
                }
            }
        }
        goto IL_0978;
    }

    internal static void CheckTreeWithSettings(this PassLayer inputLayer, int x, int y, ushort treeType)
    {
        int num = -1;
        int num2 = -1;
        int num3 = -1;
        int num4 = -1;
        ref TileSnapshot tile = ref inputLayer.Cell(x, y, true);
        int type = tile.TileType;
        int frameX = tile.FrameX;
        int frameY = tile.FrameY;
        if (inputLayer.Cell(x - 1, y).HasTile)
        {
            num2 = inputLayer.Cell(x - 1, y).TileType;
        }
        if (inputLayer.Cell(x + 1, y).HasTile)
        {
            num3 = inputLayer.Cell(x + 1, y).TileType;
        }
        if (inputLayer.Cell(x, y - 1).HasTile)
        {
            num = inputLayer.Cell(x, y - 1).TileType;
        }
        if (inputLayer.Cell(x, y + 1).HasTile)
        {
            num4 = inputLayer.Cell(x, y + 1).TileType;
        }
        bool flag = num4 >= 0 && inputLayer._settings.DecorationRules.ConvertibleGrass[num4];
        bool flag2 = num3 == type;
        bool flag3 = num2 == type;
        if (!flag && num4 != type && ((tile.FrameX == 0 && tile.FrameY <= 130) || (tile.FrameX == 22 && tile.FrameY <= 130) || (tile.FrameX == 44 && tile.FrameY <= 130)))
        {
            inputLayer.KillDecorationTile(x, y);
        }
        if (tile.FrameX >= 22 && tile.FrameX <= 44 && tile.FrameY >= 132 && tile.FrameY <= 176)
        {
            if (!flag)
            {
                inputLayer.KillDecorationTile(x, y);
            }
            else if (!(tile.FrameX == 22 && flag3) && !(tile.FrameX == 44 && flag2))
            {
                inputLayer.KillDecorationTile(x, y);
            }
        }
        else if ((tile.FrameX == 88 && tile.FrameY >= 0 && tile.FrameY <= 44) || (tile.FrameX == 66 && tile.FrameY >= 66 && tile.FrameY <= 130) || (tile.FrameX == 110 && tile.FrameY >= 66 && tile.FrameY <= 110) || (tile.FrameX == 132 && tile.FrameY >= 0 && tile.FrameY <= 176))
        {
            if (flag3 && flag2)
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 110;
                    tile.FrameY = 66;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 110;
                    tile.FrameY = 88;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 110;
                    tile.FrameY = 110;
                }
            }
            else if (flag3)
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 88;
                    tile.FrameY = 0;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 88;
                    tile.FrameY = 22;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 88;
                    tile.FrameY = 44;
                }
            }
            else if (flag2)
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 66;
                    tile.FrameY = 66;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 66;
                    tile.FrameY = 88;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 66;
                    tile.FrameY = 110;
                }
            }
            else
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 0;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 22;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 44;
                }
            }
        }
        if (tile.FrameY >= 132 && tile.FrameY <= 176 && (tile.FrameX == 0 || tile.FrameX == 66 || tile.FrameX == 88))
        {
            if (!flag)
            {
                inputLayer.KillDecorationTile(x, y);
            }
            if (!flag3 && !flag2)
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 0;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 22;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 44;
                }
            }
            else if (!flag3)
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 132;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 154;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 0;
                    tile.FrameY = 176;
                }
            }
            else if (!flag2)
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 66;
                    tile.FrameY = 132;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 66;
                    tile.FrameY = 154;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 66;
                    tile.FrameY = 176;
                }
            }
            else
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 88;
                    tile.FrameY = 132;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 88;
                    tile.FrameY = 154;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 88;
                    tile.FrameY = 176;
                }
            }
        }
        if ((tile.FrameX == 66 && (tile.FrameY == 0 || tile.FrameY == 22 || tile.FrameY == 44)) || (tile.FrameX == 44 && (tile.FrameY == 198 || tile.FrameY == 220 || tile.FrameY == 242)))
        {
            if (!flag2)
            {
                inputLayer.KillDecorationTile(x, y);
            }
        }
        else if ((tile.FrameX == 88 && (tile.FrameY == 66 || tile.FrameY == 88 || tile.FrameY == 110)) || (tile.FrameX == 66 && (tile.FrameY == 198 || tile.FrameY == 220 || tile.FrameY == 242)))
        {
            if (!flag3)
            {
                inputLayer.KillDecorationTile(x, y);
            }
        }
        else if (num4 == -1)
        {
            inputLayer.KillDecorationTile(x, y);
        }
        else if (num != type && tile.FrameY < 198 && ((tile.FrameX != 22 && tile.FrameX != 44) || tile.FrameY < 132))
        {
            if (flag3 || flag2)
            {
                if (num4 == type)
                {
                    if (flag3 && flag2)
                    {
                        if (tile.TileFrameNumber == 0)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 132;
                        }
                        if (tile.TileFrameNumber == 1)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 154;
                        }
                        if (tile.TileFrameNumber == 2)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 176;
                        }
                    }
                    else if (flag3)
                    {
                        if (tile.TileFrameNumber == 0)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 0;
                        }
                        if (tile.TileFrameNumber == 1)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 22;
                        }
                        if (tile.TileFrameNumber == 2)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 44;
                        }
                    }
                    else if (flag2)
                    {
                        if (tile.TileFrameNumber == 0)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 66;
                        }
                        if (tile.TileFrameNumber == 1)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 88;
                        }
                        if (tile.TileFrameNumber == 2)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = 110;
                        }
                    }
                }
                else if (flag3 && flag2)
                {
                    if (tile.TileFrameNumber == 0)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 132;
                    }
                    if (tile.TileFrameNumber == 1)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 154;
                    }
                    if (tile.TileFrameNumber == 2)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 176;
                    }
                }
                else if (flag3)
                {
                    if (tile.TileFrameNumber == 0)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 0;
                    }
                    if (tile.TileFrameNumber == 1)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 22;
                    }
                    if (tile.TileFrameNumber == 2)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 44;
                    }
                }
                else if (flag2)
                {
                    if (tile.TileFrameNumber == 0)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 66;
                    }
                    if (tile.TileFrameNumber == 1)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 88;
                    }
                    if (tile.TileFrameNumber == 2)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = 110;
                    }
                }
            }
            else
            {
                if (tile.TileFrameNumber == 0)
                {
                    tile.FrameX = 110;
                    tile.FrameY = 0;
                }
                if (tile.TileFrameNumber == 1)
                {
                    tile.FrameX = 110;
                    tile.FrameY = 22;
                }
                if (tile.TileFrameNumber == 2)
                {
                    tile.FrameX = 110;
                    tile.FrameY = 44;
                }
            }
        }
        if (tile.FrameX != frameX && tile.FrameY != frameY && frameX >= 0 && frameY >= 0)
        {
            inputLayer.FrameDecorationTile(x - 1, y);
            inputLayer.FrameDecorationTile(x + 1, y);
            inputLayer.FrameDecorationTile(x, y - 1);
            inputLayer.FrameDecorationTile(x, y + 1);
        }
    }

    internal static void CheckPalmTree(this PassLayer inputLayer, int i, int j)
    {
        int num = -1;
        int num2 = -1;
        int type = inputLayer.Cell(i, j).TileType;
        int frameX = inputLayer.Cell(i, j).FrameX;
        int frameY = inputLayer.Cell(i, j).FrameY;
        if (inputLayer.Cell(i, j - 1).HasTile)
        {
            num = inputLayer.Cell(i, j - 1).TileType;
        }
        if (inputLayer.Cell(i, j + 1).HasTile)
        {
            num2 = inputLayer.Cell(i, j + 1).TileType;
        }
        if (num2 == 53)
        {
            num2 = 53;
        }
        if (num2 == 234)
        {
            num2 = 53;
        }
        if (num2 == 116)
        {
            num2 = 53;
        }
        if (num2 == 112)
        {
            num2 = 53;
        }
        if (inputLayer._settings.DecorationRules.CanGrowModPalmTree(num2))
        {
            num2 = 53;
        }
        if (num2 != 53 && num2 != type)
        {
            inputLayer.KillDecorationTile(i, j);
        }
        if ((inputLayer.Cell(i, j).FrameX == 66 || inputLayer.Cell(i, j).FrameX == 220) && num2 != 53)
        {
            inputLayer.KillDecorationTile(i, j);
        }
        if (num != type && inputLayer.Cell(i, j).FrameX <= 44)
        {
            inputLayer.Cell(i, j, true).FrameX = (short)(inputLayer._random.Next(7, 10) * 22);
        }
        else if (num != type && inputLayer.Cell(i, j).FrameX == 66)
        {
            inputLayer.Cell(i, j, true).FrameX = 220;
        }
        if (inputLayer.Cell(i, j).FrameX != frameX && inputLayer.Cell(i, j).FrameY != frameY && frameX >= 0 && frameY >= 0)
        {
            inputLayer.FrameDecorationTile(i - 1, j);
            inputLayer.FrameDecorationTile(i + 1, j);
            inputLayer.FrameDecorationTile(i, j - 1);
            inputLayer.FrameDecorationTile(i, j + 1);
        }
    }

    internal static bool InsideDecorationRegion(this PassLayer inputLayer, int x, int y, int margin = 0) => x >= margin && x < inputLayer._settings.Width - margin && y >= margin && y < inputLayer._settings.Height - margin;

    internal static void RangeFrame(this PassLayer inputLayer, int left, int top, int right, int bottom)
    {
        for (int x = left - 1; x <= right + 1; x++)
        for (int y = top - 1; y <= bottom + 1; y++)
        {
            if (!inputLayer.InsideDecorationRegion(x, y, 1)) continue;
            inputLayer.FrameDecorationTile(x, y);
            TileSnapshot wall = inputLayer.Cell(x, y);
            if (wall.WallType == 0) continue;
            int mask = (inputLayer.Cell(x, y - 1).WallType != 0 ? 1 : 0) | (inputLayer.Cell(x - 1, y).WallType != 0 ? 2 : 0) | (inputLayer.Cell(x + 1, y).WallType != 0 ? 4 : 0) | (inputLayer.Cell(x, y + 1).WallType != 0 ? 8 : 0);
            ushort frame = DecorationFraming.DesertWallFrame(mask, x, y, wall.WallFrameBits & 3);
            if (wall.WallFrameBits != frame) inputLayer.Cell(x, y, true).WallFrameBits = frame;
        }
    }

    internal static void FrameDecorationTile(this PassLayer inputLayer, int x, int y, bool reset = false)
    {
        if (inputLayer.InsideDecorationRegion(x, y, 6))
        {
            TileSnapshot before = inputLayer.Cell(x, y);
            if (inputLayer._smoothFrameTables == null)
            {
                inputLayer._smoothFrameTables = SmoothFraming.CreateSmoothFrameMaterials(inputLayer._settings);
                inputLayer._smoothFrameTables.Solid[137] = true;
                inputLayer._smoothFrameTables.Solid[162] = inputLayer._smoothFrameTables.Solid[229] = inputLayer._smoothFrameTables.Solid[232] = false;
                if (inputLayer._settings.Good) inputLayer._smoothFrameTables.Solid[56] = false;
                if (inputLayer.Region[ChunkGenerator.RegionalDungeonVersion]?.Dungeon is { } dungeon) inputLayer._smoothFrameTables.Solid[dungeon.CrackedType] = false;
                if (inputLayer._latePassSolid is { } table) Array.Copy(table, inputLayer._smoothFrameTables.Solid, Math.Min(table.Length, inputLayer._smoothFrameTables.Solid.Length));
            }
            inputLayer.SmoothFrame(x, y, reset);
            if (inputLayer._version < ChunkGenerator.RegionalVinesVersion && before.HasTile && before.TileType == 178) inputLayer.FrameDecorationGem(x, y);
            else if (before.HasTile && before.TileType == 443) inputLayer.FrameDecorationGeyser(x, y);
            else if (inputLayer._latePassSolid == null && before.HasTile && before.TileType == 165 && !inputLayer._checkingDecoration) inputLayer.CheckTight(x, y);
            else if (before.HasTile && before.TileType is 5 or 72) inputLayer.CheckTree(x, y);
            else if (before.HasTile && before.TileType is 616 or 596) inputLayer.CheckTreeWithSettings(x, y, before.TileType);
            else if (inputLayer._version == ChunkGenerator.RegionalStalacVersion && before.HasTile && before.TileType is >= 583 and <= 589) inputLayer.FrameFinalTree(x, y, before.TileType);
            else if (inputLayer._version == ChunkGenerator.RegionalRemoveBrokenTrapsVersion && before.HasTile && inputLayer._settings.StructureRules.IsBoulder(before.TileType)) inputLayer.FrameBrokenTrapBoulder(x, y);
            else if (before.HasTile && before.TileType == 323) inputLayer.CheckPalmTree(x, y);
            if (inputLayer._version >= ChunkGenerator.RegionalWaterPlantsVersion && before.HasTile) inputLayer.FrameFinalWaterPlant(x, y);
        }
    }

    internal static void KillDecorationTile(this PassLayer inputLayer, int x, int y)
    {
        if (inputLayer.Cell(x, y).HasTile)
        {
            ref TileSnapshot tile = ref inputLayer.Cell(x, y, true);
            // 蜘蛛墙上的蛛网在建图禁止掉落时仍会执行掉落判定。
            if (inputLayer._version == ChunkGenerator.RegionalSettleLiquidsAgainVersion && tile.TileType == 51 && tile.WallType == 62) inputLayer._random.Next(4);
            // RangeFrame 折断宝石树时，母本即使在专服也会为粒子抽取随机数。
            if (inputLayer._version == ChunkGenerator.RegionalStalacVersion && tile.TileType is >= 583 and <= 589)
                for (int dust = 0; dust < 10; dust++) inputLayer._random.Next(10);
            tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
            tile.TileType = tile.TileFrameNumber = tile.TileColor = 0;
            tile.FrameX = tile.FrameY = -1;
            inputLayer.FrameDecorationSquare(x, y);
        }
    }
}
