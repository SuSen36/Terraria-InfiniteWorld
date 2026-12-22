using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class GroundPlants
{
    internal static bool PreparePlantPlacement(this PassLayer inputLayer, (int X, int Y) anchor, ushort type)
    {
        (int x, int y) = anchor;
        TileSnapshot before = inputLayer.Cell(x, y);
        bool valid = (before.LiquidAmount == 0 && !before.CheckingLiquid || type is not (3 or 24 or 27 or 32 or 51 or 69 or 72 or 201 or 352 or 637 or 656)) && (!before.HasTile || before.TileType != 488);
        if (valid && inputLayer._settings.DecorationRules.ResetsPlacementFrame[type] && (!before.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(before.TileType)))
        {
            ref TileSnapshot tile = ref inputLayer.Cell(x, y, true);
            tile.HalfBlock = false;
            tile.FrameX = tile.FrameY = 0;
        }
        return valid;
    }

    internal static void FrameDecorationSquare(this PassLayer inputLayer, int x, int y, bool resetFrame = true)
    {
        for (int col = x - 1; col <= x + 1; col++)
        for (int row = y - 1; row <= y + 1; row++)
        {
            if (col <= 5 || row <= 5 || col >= inputLayer._settings.Width - 5 || row >= inputLayer._settings.Height - 5) continue;
            inputLayer.FrameDecorationTile(col, row, resetFrame && col == x && row == y);
        }
    }

    private static readonly int[] PlanterFrames = { 6, 7, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 24, 27, 30, 33, 36, 39, 42 };

    private static readonly int[] GrassFlowerFrames = { 6, 7, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20 };

    private static readonly int[] CrimsonFlowerFrames = { 6, 7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 18, 19, 20, 21, 22 };

    private static readonly int[] AshFlowerFrames = { 6, 7, 8, 9, 10 };

    internal static void PlaceGroundPlant(this PassLayer inputLayer, (int X, int Y) anchor, ushort num, Random? random = null)
    {
                (int i, int j) = anchor;
                random ??= inputLayer._random;
                if (!inputLayer.PreparePlantPlacement(anchor, num)) return;
                ref TileSnapshot tile = ref inputLayer.Cell(i, j, true);
                if (j >= 1 && !inputLayer.Cell(i, j + 1).HalfBlock && inputLayer.Cell(i, j + 1).Slope == 0)
                {
                    if (num == 24 && random.Next(13) == 0)
                    {
                        tile.HasTile = true;
                        tile.TileType = 32;
                        inputLayer.FrameGroundPlantPlacement(i, j);
                    }
                    else if (num == 201 && random.Next(13) == 0)
                    {
                        tile.HasTile = true;
                        tile.TileType = 352;
                        inputLayer.FrameGroundPlantPlacement(i, j);
                    }
                    else if (inputLayer.Cell(i, j + 1).TileType == 78 || inputLayer.Cell(i, j + 1).TileType == 380 || inputLayer.Cell(i, j + 1).TileType == 579)
                    {
                        tile.HasTile = true;
                        tile.TileType = (ushort)num;
                        int num3 = PlanterFrames[random.Next(PlanterFrames.Length)];
                        switch (num3)
                        {
                        case 21:
                        case 24:
                        case 27:
                        case 30:
                        case 33:
                        case 36:
                        case 39:
                        case 42:
                            num3 += random.Next(3);
                            break;
                        }
                        tile.FrameX = (short)(num3 * 18);
                    }
                    else if (tile.WallType >= 0 && inputLayer._settings.DecorationRules.PlantWalls[tile.WallType] && inputLayer.Cell(i, j + 1).WallType >= 0 && inputLayer.Cell(i, j + 1).WallType < inputLayer._settings.DecorationRules.PlantWalls.Length && inputLayer._settings.DecorationRules.PlantWalls[inputLayer.Cell(i, j + 1).WallType])
                    {
                        if (random.Next(50) == 0 || ((num == 24 || num == 201) && random.Next(40) == 0))
                        {
                            tile.HasTile = true;
                            tile.TileType = (ushort)num;
                            if (num == 201)
                            {
                                tile.FrameX = 270;
                            }
                            else
                            {
                                tile.FrameX = 144;
                            }
                        }
                        else if (random.Next(35) == 0 || (inputLayer.Cell(i, j).WallType >= 63 && inputLayer.Cell(i, j).WallType <= 70))
                        {
                            tile.HasTile = true;
                            tile.TileType = (ushort)num;
                            int num4 = GrassFlowerFrames[random.Next(GrassFlowerFrames.Length)];
                            if (num == 201)
                            {
                                num4 = CrimsonFlowerFrames[random.Next(CrimsonFlowerFrames.Length)];
                            }
                            if (num == 637)
                            {
                                num4 = AshFlowerFrames[random.Next(AshFlowerFrames.Length)];
                            }
                            tile.FrameX = (short)(num4 * 18);
                        }
                        else
                        {
                            tile.HasTile = true;
                            tile.TileType = (ushort)num;
                            tile.FrameX = (short)(random.Next(6) * 18);
                        }
                    }
                }
                if (tile.HasTile) inputLayer.FrameGroundPlantPlacement(i, j);
            }

    internal static void FrameGroundPlantPlacement(this PassLayer inputLayer, int x, int y)
    {
        for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
            {
                if (!inputLayer.InsideDecorationRegion(col, row, 6)) continue;
                if (inputLayer._version == ChunkGenerator.RegionalWeedsVersion && inputLayer.Cell(col, row) is { HasTile: true, TileType: TileID.LargePiles2 })
                {
                    if (inputLayer._lateSolid.Length == 0)
                    {
                        inputLayer._lateSolid = (bool[])inputLayer._settings.ResetSolidity.Clone();
                        inputLayer._lateSolid[484] = inputLayer._lateSolid[659] = false;
                        for (int version = ChunkGenerator.RegionalJungleChestsVersion; version < inputLayer._version; version++)
                            foreach ((ushort type, bool solid) in inputLayer._region.SolidityChanges(version)) inputLayer._lateSolid[type] = solid;
                    }
                    // 禁止地形刷帧在 Check3x2 的拆除过程中重新校验同一物件。
                    inputLayer._destroyObject = true;
                    inputLayer.CheckLargePile(col, row);
                    inputLayer._destroyObject = false;
                }
                inputLayer.FrameDecorationTile(col, row, col == x && row == y);
            }
    }
}
