using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class LateCaveDecoration
{
    internal static void FrameExposedGem(this PassLayer inputLayer, int x, int y)
    {
        int variant = inputLayer._random.Next(3) * 18;
        TileSnapshot below = inputLayer.Cell(x, y + 1), left = inputLayer.Cell(x - 1, y), right = inputLayer.Cell(x + 1, y), above = inputLayer.Cell(x, y - 1);
        int basis = Supports(below) && !below.HalfBlock && below.Slope is not (1 or 2) ? 0 : Supports(left) && left.TileType != 10 && !left.HalfBlock && left.Slope is not (1 or 3) ? 108 : Supports(right) && right.TileType != 10 && !right.HalfBlock && right.Slope is not (2 or 4) ? 162 : Supports(above) && above.Slope is not (3 or 4) ? 54 : -1;
        ref TileSnapshot gem = ref inputLayer.Cell(x, y);
        if (basis >= 0 && (gem.FrameY < basis || gem.FrameY > basis + 36)) inputLayer.Cell(x, y, true).FrameY = (short)(basis + variant);

        bool Supports(TileSnapshot support) => support.HasTile && !support.Inactive && SolidGenerationMaterial(support.TileType) && support.TileType != inputLayer._caveCrackedBrick && support.TileType is not (190 or 192 or 225 or 226);
    }
}
