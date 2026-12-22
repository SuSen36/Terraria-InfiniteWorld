using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class CatTail
{
    private const int Margin = 50;
    private const int NeighborRadius = 7;
    private const int MaxOccupiedColumns = 3;
    private const int MinDepth = 2;
    private const int MaxDepth = 7;
    private const int FrameSize = 18;
    private const short TipFrame = 90;

    internal static Point PlaceCatTail(PassLayer input, (int X, int Y) anchor)
    {
        (int x, int y) = anchor;
        TerrainRegionSettings settings = input.Region.Settings;
        Point result = new(-1, -1);
        bool valid = x >= Margin && x <= settings.Width - Margin && y >= Margin && y <= settings.Height - Margin;
        if (valid)
        {
            ref readonly TileSnapshot start = ref input.Cell(x, y);
            valid = (!start.HasTile || start.TileType == TileID.MushroomPlants) && start.LiquidAmount > 0 && start.LiquidType == LiquidID.Water;
        }
        if (valid)
        {
            while (input.Cell(x, y).LiquidAmount > 0 && y > Margin) y--;
            y++;
            ref readonly TileSnapshot water = ref input.Cell(x, y);
            valid = !water.HasTile && !input.Cell(x, y - 1).HasTile && water.LiquidAmount > 0 && water.LiquidType == LiquidID.Water &&
                water.WallType is 0 or WallID.MushroomUnsafe or WallID.CrimsonGrassUnsafe or WallID.CorruptGrassUnsafe or >= WallID.GrassUnsafe and <= WallID.Flower;
        }
        if (valid)
        {
            // 母本按有香蒲的列计数，同一株的多节只占一列。
            int occupied = 0;
            for (int col = x - NeighborRadius; col <= x + NeighborRadius; col++)
            for (int row = y - NeighborRadius; row <= y + NeighborRadius; row++)
            {
                if (input.Cell(col, row) is not { HasTile: true, TileType: TileID.Cattail }) continue;
                occupied++;
                break;
            }
            valid = occupied <= MaxOccupiedColumns;
        }

        int bottom = y;
        while (valid)
        {
            ref readonly TileSnapshot cell = ref input.Cell(x, bottom);
            if (cell.HasTile && SolidGenerationMaterial(cell.TileType) || bottom >= settings.Height - Margin) break;
            valid = !cell.HasTile || cell.TileType == TileID.MushroomPlants;
            if (valid) bottom++;
        }
        if (valid && bottom - y is >= MinDepth and <= MaxDepth)
        {
            ref readonly TileSnapshot ground = ref input.Cell(x, bottom);
            short frame = ground.TileType switch
            {
                TileID.Grass or TileID.GolfGrass => 0,
                TileID.Sand when x >= BeachDistance && x <= settings.Width - BeachDistance => FrameSize,
                TileID.CrimsonGrass or TileID.Crimsand or TileID.CrimsonJungleGrass => 54,
                TileID.CorruptGrass or TileID.Ebonsand or TileID.CorruptJungleGrass => 72,
                TileID.MushroomGrass => 90,
                _ => -1
            };
            valid = ground.HasTile && !ground.Inactive && frame >= 0;
            if (valid && ground.Slope is 1 or 2 && input.FrameRandom.Next(3) != 0)
                input.Cell(x, bottom, true).Slope = 0;
            else if (ground.Slope is 1 or 2 || ground.HalfBlock)
                valid = false;

            if (valid)
            {
                int stem = bottom - 1;
                ref TileSnapshot tile = ref input.Cell(x, stem, true);
                tile.HasTile = true;
                tile.TileType = TileID.Cattail;
                tile.FrameX = 0;
                tile.FrameY = frame;
                tile.HalfBlock = false;
                tile.Slope = 0;
                LateGrowth.CopyAshTreeColor(ref tile, ground);
                input.FrameDecorationSquare(x, stem);
                result = new Point(x, stem);
            }
        }
        return result;
    }

    internal static void GrowCatTail(PassLayer input, Point stem)
    {
        int x = stem.X, y = stem.Y;
        TerrainRegionSettings settings = input.Region.Settings;
        // 生长探查经过的格也属于原有写集，保留首次触碰的顺序。
        while (input.Cell(x, y, true).LiquidAmount > 0 && y > Margin) y--;
        y++;
        while (true)
        {
            ref readonly TileSnapshot cell = ref input.Cell(x, y, true);
            if (cell.HasTile && SolidGenerationMaterial(cell.TileType) || y >= settings.Height - Margin) break;
            y++;
        }
        y--;
        while (input.Cell(x, y, true) is { HasTile: true, TileType: TileID.Cattail }) y--;
        y++;
        ref TileSnapshot top = ref input.Cell(x, y, true);
        ref TileSnapshot above = ref input.Cell(x, y - 1, true);
        if (top.FrameX == TipFrame && above.HasTile && settings.DecorationRules.CuttableTiles[above.TileType])
            input.KillDecorationTile(x, y - 1);

        if (!above.HasTile)
        {
            short frame = top.FrameX;
            short next = TipFrame;
            if (frame == 0)
                top.FrameX = FrameSize;
            else if (frame == FrameSize)
                top.FrameX = (short)(FrameSize * input.FrameRandom.Next(2, 5));
            else if (frame == TipFrame)
            {
                // 露出水面后，仅上方两格畅通且下三格有水时才抽取续长判定。
                bool extend = above.LiquidAmount > 0 || !input.Cell(x, y - 2, true).HasTile &&
                    (top.LiquidAmount > 0 || input.Cell(x, y + 1, true).LiquidAmount > 0 || input.Cell(x, y + 2, true).LiquidAmount > 0) &&
                    input.FrameRandom.Next(3) == 0;
                int offset = extend ? 0 : input.FrameRandom.Next(3) * FrameSize;
                top.FrameX = extend ? (short)108 : (short)(126 + offset);
                next = extend ? TipFrame : (short)(180 + offset);
            }
            if (frame is FrameSize or TipFrame)
            {
                above.HasTile = true;
                above.TileType = TileID.Cattail;
                above.FrameX = next;
                above.FrameY = top.FrameY;
                above.HalfBlock = false;
                above.Slope = 0;
                LateGrowth.CopyAshTreeColor(ref above, top);
            }
            if (frame is 0 or FrameSize or TipFrame) input.FrameDecorationSquare(x, y);
            input.FrameDecorationSquare(x, y - 1, resetFrame: false);
        }
    }
}
