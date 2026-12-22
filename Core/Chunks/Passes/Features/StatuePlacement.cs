using System;
using System.Drawing;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class StatuePlacement
{
    internal static void PlaceRegionalStatue(this PassLayer inputLayer, Point anchor, RegionalStatue statue)
    {
        int x = anchor.X, y = anchor.Y;
        ref TileSnapshot source = ref inputLayer.Cell(x, y);
        if (!source.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(source.TileType))
        {
            inputLayer.Cell(x, y, true);
            source.HalfBlock = false;
            source.FrameX = source.FrameY = 0;
        }
        bool fits = true;
        for (int col = x; col <= x + 1; col++)
        {
            fits &= inputLayer.Cell(col, y + 1).TileType != inputLayer._caveCrackedBrick && inputLayer.StructureSupport(col, y + 1) && inputLayer.Cell(col, y + 1).TileType is not (162 or 190 or 192 or 225) && (inputLayer._caveTempleSolid || inputLayer.Cell(col, y + 1).TileType != 226) && (!inputLayer._caveTempleSolid || inputLayer._caveWoodSolid || inputLayer.Cell(col, y + 1).TileType != 232);
            for (int row = y - 2; row <= y; row++) fits &= !inputLayer.Cell(col, row).HasTile;
        }
        if (fits)
            for (int col = 0; col < 2; col++)
                for (int row = 0; row < 3; row++)
                {
                    ref TileSnapshot tile = ref inputLayer.Cell(x + col, y - 2 + row, true);
                    tile.HasTile = true;
                    tile.TileType = statue.Type;
                    tile.FrameX = (short)(statue.Style % 55 * 36 + col * 18);
                    tile.FrameY = (short)(statue.Style / 55 * 54 + row * 18);
                }
        inputLayer.FrameStructureNeighbors(x, y);
        if (source.HasTile)
        {
            if (inputLayer._settings.StructureRules.BlocksWaterDrawing(source.TileType)) inputLayer.SquareWallFrame(x, y);
            inputLayer.FrameStructureNeighbors(x, y);
        }
    }

    internal static void PlaceStatuePlate(this PassLayer inputLayer, int x, int y)
    {
        bool placed = false;
        for (int col = x - 10; col <= x + 10 && !placed; col++)
            for (int row = y - 10; row <= y + 10; row++)
            {
                if (inputLayer.Cell(col, row).HasTile || !inputLayer.StructureSupport(col, row + 1) || inputLayer.Cell(col, row + 1).TileType == inputLayer._caveCrackedBrick || inputLayer.Cell(col, row + 1).TileType is 162 or 190 or 192 or 225 or 226) continue;
                ref TileSnapshot plate = ref inputLayer.Cell(col, row, true);
                plate.HasTile = true;
                plate.TileType = 135;
                plate.HalfBlock = false;
                plate.FrameX = plate.FrameY = 0;
                inputLayer.FrameStructureNeighbors(col, row);
                if (inputLayer._settings.StructureRules.BlocksWaterDrawing(135)) inputLayer.SquareWallFrame(col, row);
                inputLayer.FrameStructureNeighbors(col, row);
                for (int wire = Math.Min(x, col); wire <= Math.Max(x, col); wire++) inputLayer.Cell(wire, y, true).WireRed = true;
                for (int wire = Math.Min(y, row); wire <= Math.Max(y, row); wire++) inputLayer.Cell(col, wire, true).WireRed = true;
                placed = true;
                break;
            }
    }
}
