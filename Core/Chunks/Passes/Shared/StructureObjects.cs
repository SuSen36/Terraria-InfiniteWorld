using System;
using System.Drawing;
using Terraria.ID;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class StructureObjects
{
    internal static ref TileSnapshot StructureTile(this PassLayer inputLayer, int x, int y)
    {
        if (!inputLayer._structureBounds.Contains(x, y))
        {
            int left = Math.Min(x, inputLayer._structureBounds.Left), top = Math.Min(y, inputLayer._structureBounds.Top);
            int right = Math.Max(x + 1, inputLayer._structureBounds.Right), bottom = Math.Max(y + 1, inputLayer._structureBounds.Bottom);
            inputLayer._structureBounds = Rectangle.FromLTRB(left, top, right, bottom);
        }
        return ref inputLayer.Cell(x, y, true);
    }

    internal static bool TreeSolid(this PassLayer inputLayer, int x, int y) => inputLayer.SolidCell(x, y) && (!inputLayer._placingCaveHouses || !inputLayer.NonSolidAtCaveStage(inputLayer.Cell(x, y).TileType)) && (!inputLayer._treePassageOpen || inputLayer.Cell(x, y).TileType != 48);

    internal static bool StructureSupport(this PassLayer inputLayer, int x, int y)
    {
        ref TileSnapshot tile = ref inputLayer.Cell(x, y);
        bool crackedDungeonBrick = inputLayer._version == ChunkGenerator.RegionalDungeonVersion && inputLayer._crackedType != 0 && tile.TileType == inputLayer._crackedType;
        bool solid = !crackedDungeonBrick && (!inputLayer._placingCaveHouses || !inputLayer.NonSolidAtCaveStage(tile.TileType)) && (SolidGenerationMaterial(tile.TileType) || inputLayer._settings.StructureRules.IsPlatform(tile.TileType));
        return tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 && solid && (!inputLayer._treePassageOpen || tile.TileType != 48);
    }

    internal static void FrameStructureNeighbors(this PassLayer inputLayer, int x, int y)
    {
        inputLayer.FramingStructureObjects = true;
        for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++) inputLayer.Frame(col, row, col == x && row == y);
        inputLayer.FramingStructureObjects = false;
    }

    internal static void PlaceStructureObject(this PassLayer inputLayer, int x, int y, ushort type, int style = 0)
    {
        ref TileSnapshot anchor = ref inputLayer.Cell(x, y);
        if (!anchor.HasTile && TileID.Sets.ResetsHalfBrickPlacementAttempt[type])
        {
            ref TileSnapshot placed = ref inputLayer.StructureTile(x, y);
            placed.HalfBlock = false;
            placed.FrameX = placed.FrameY = 0;
        }
        if (anchor.HasTile) return;
        int width = type is 187 or 304 ? 3 : 1;
        int height = type switch { 10 or 91 or 304 => 3, 15 or 187 => 2, 19 => 1, _ => throw new ArgumentOutOfRangeException(nameof(type)) };
        int left = width == 3 ? x - 1 : x;
        int top = type == 91 ? y : y - height + 1;
        if (type == TileID.ClosedDoor && (inputLayer.Cell(x, y - 1).HasTile || inputLayer.Cell(x, y - 2).HasTile || !inputLayer.StructureSupport(x, y - 3)))
        {
            if (inputLayer.Cell(x, y + 1).HasTile || inputLayer.Cell(x, y + 2).HasTile || !inputLayer.StructureSupport(x, y + 3)) return;
            top = y;
        }
        bool valid = true;
        for (int col = left; col < left + width; col++)
        {
            for (int row = top; row < top + height; row++) valid &= !inputLayer.Cell(col, row).HasTile;
            if (type != 19 && type != 91) valid &= inputLayer.StructureSupport(col, top + height);
            if (type is 10 or 91) valid &= inputLayer.StructureSupport(col, top - 1);
        }
        if (valid)
        {
            for (int col = left; col < left + width; col++)
                for (int row = top; row < top + height; row++)
                {
                    ref TileSnapshot tile = ref inputLayer.StructureTile(col, row);
                    tile.HasTile = true;
                    tile.TileType = type;
                    if (type != 19)
                        tile.FrameX = (short)(type switch { 10 => style / 36 * 54 + inputLayer._random.Next(3) * 18, 91 => style * 18, 187 => style * 54 + (col - left) * 18, _ => (col - left) * 18 });
                    tile.FrameY = (short)((row - top) * 18 + (type switch { 10 => style % 36 * 54, 15 => style * 40, 19 => style * 18, _ => 0 }));
                }
        }
        if (type != 19) inputLayer.FrameStructureNeighbors(x, y);
        if (inputLayer.Cell(x, y).HasTile)
        {
            if (inputLayer._settings.StructureRules.BlocksWaterDrawing(type)) inputLayer.SquareWallFrame(x, y);
            inputLayer.FrameStructureNeighbors(x, y);
        }
    }

    internal static void PlaceStructurePile(this PassLayer inputLayer, int x, int y, int style, int rowStyle, ushort type)
    {
        int width = rowStyle == 1 ? 2 : 1;
        bool valid = inputLayer.Cell(x, y).LiquidType != LiquidID.Lava;
        for (int col = x; col < x + width; col++) valid &= !inputLayer.Cell(col, y).HasTile && inputLayer.StructureSupport(col, y + 1);
        if (valid)
            for (int offset = 0; offset < width; offset++)
            {
                ref TileSnapshot tile = ref inputLayer.StructureTile(x + offset, y);
                tile.HasTile = true;
                tile.TileType = type;
                tile.FrameX = (short)((style * width + offset) * 18);
                tile.FrameY = (short)(rowStyle * 18);
            }
    }

    internal static void PlaceStructurePot(this PassLayer inputLayer, int x, int y, ushort type, int style)
    {
        bool valid = !(inputLayer._settings.Remix && x > inputLayer._settings.Width * 0.48 && x < inputLayer._settings.Width * 0.52 && y > inputLayer._settings.Height - 220);
        for (int col = x; col < x + 2; col++)
            valid &= !inputLayer.Cell(col, y - 1).HasTile && !inputLayer.Cell(col, y).HasTile && inputLayer.StructureSupport(col, y + 1);
        if (valid)
        {
            int frame = inputLayer._random.Next(3) * 36;
            for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                {
                    ref TileSnapshot tile = ref inputLayer.StructureTile(x + dx, y - 1 + dy);
                    tile.HasTile = true;
                    tile.TileType = type;
                    tile.FrameX = (short)(frame + dx * 18);
                    tile.FrameY = (short)(style * 36 + dy * 18);
                    tile.HalfBlock = false;
                }
        }
    }
}
