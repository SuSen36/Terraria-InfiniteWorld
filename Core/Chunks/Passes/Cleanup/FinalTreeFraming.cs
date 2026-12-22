using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;

internal static class FinalTreeFraming
{
    internal static void FrameFinalTree(this PassLayer inputLayer, int x, int y, ushort treeType)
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
        bool flag = num4 >= 0 && (treeType == 634 ? num4 == 633 : inputLayer._settings.StructureRules.IsGemTreeGround((ushort)num4));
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
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 110;
                    tile.FrameY = (short)(66 + 22 * tile.TileFrameNumber);
                }
            }
            else if (flag3)
            {
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 88;
                    tile.FrameY = (short)(22 * tile.TileFrameNumber);
                }
            }
            else if (flag2)
            {
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 66;
                    tile.FrameY = (short)(66 + 22 * tile.TileFrameNumber);
                }
            }
            else
            {
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 0;
                    tile.FrameY = (short)(22 * tile.TileFrameNumber);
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
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 0;
                    tile.FrameY = (short)(22 * tile.TileFrameNumber);
                }
            }
            else if (!flag3)
            {
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 0;
                    tile.FrameY = (short)(132 + 22 * tile.TileFrameNumber);
                }
            }
            else if (!flag2)
            {
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 66;
                    tile.FrameY = (short)(132 + 22 * tile.TileFrameNumber);
                }
            }
            else
            {
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 88;
                    tile.FrameY = (short)(132 + 22 * tile.TileFrameNumber);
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
                        if (tile.TileFrameNumber < 3)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = (short)(132 + 22 * tile.TileFrameNumber);
                        }
                    }
                    else if (flag3)
                    {
                        if (tile.TileFrameNumber < 3)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = (short)(22 * tile.TileFrameNumber);
                        }
                    }
                    else if (flag2)
                    {
                        if (tile.TileFrameNumber < 3)
                        {
                            tile.FrameX = 132;
                            tile.FrameY = (short)(66 + 22 * tile.TileFrameNumber);
                        }
                    }
                }
                else if (flag3 && flag2)
                {
                    if (tile.TileFrameNumber < 3)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = (short)(132 + 22 * tile.TileFrameNumber);
                    }
                }
                else if (flag3)
                {
                    if (tile.TileFrameNumber < 3)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = (short)(22 * tile.TileFrameNumber);
                    }
                }
                else if (flag2)
                {
                    if (tile.TileFrameNumber < 3)
                    {
                        tile.FrameX = 154;
                        tile.FrameY = (short)(66 + 22 * tile.TileFrameNumber);
                    }
                }
            }
            else
            {
                if (tile.TileFrameNumber < 3)
                {
                    tile.FrameX = 110;
                    tile.FrameY = (short)(22 * tile.TileFrameNumber);
                }
            }
        }
        if (tile.FrameX != frameX && tile.FrameY != frameY && frameX >= 0 && frameY >= 0)
        {
            Reframe(x - 1, y);
            Reframe(x + 1, y);
            Reframe(x, y - 1);
            Reframe(x, y + 1);
        }
        void Reframe(int col, int row)
        {
            inputLayer.FrameDecorationTile(col, row);
            TileSnapshot next = inputLayer.Cell(col, row);
            if (next.HasTile && next.TileType is >= 583 and <= 589 or 634) inputLayer.FrameFinalTree(col, row, next.TileType);
        }
    }
}
