using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class LateOrePatches
{
    internal static bool LateSolidTile(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot tile = inputLayer.Cell(x,y);
        return tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 && inputLayer.LateSolid(tile.TileType) && !inputLayer._settings.StructureRules.IsPlatform(tile.TileType);
    }
}
