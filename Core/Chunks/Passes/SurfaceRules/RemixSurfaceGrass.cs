using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

internal static class RemixSurfaceGrass
{
    internal static bool BlocksMovingLiquid(this PassLayer inputLayer, in TileSnapshot tile) => inputLayer._version == ChunkGenerator.RegionalSpreadingGrassVersion
        ? tile.HasTile && !tile.Inactive && tile.TileType is not (138 or 484 or 546) && (inputLayer._lateSolid[tile.TileType] || tile.TileType == 379) && !inputLayer._settings.StructureRules.IsSolidTop(tile.TileType)
        : inputLayer.BlocksInitialLiquid(tile);

    internal static void ConvertRemixMaterial(this PassLayer inputLayer, int x, int y, bool crimson)
    {
        TileSnapshot tile = inputLayer.Cell(x, y);
        ushort wall = tile.WallType;
        int newWall = WallID.Sets.Conversion.Grass[wall] ? crimson ? 81 : 69 : WallID.Sets.Conversion.Stone[wall] ? crimson ? 83 : 3 :
            WallID.Sets.Conversion.HardenedSand[wall] ? crimson ? 218 : 217 : WallID.Sets.Conversion.Sandstone[wall] ? crimson ? 221 : 220 :
            WallID.Sets.Conversion.NewWall1[wall] ? crimson ? 192 : 188 : WallID.Sets.Conversion.NewWall2[wall] ? crimson ? 193 : 189 :
            WallID.Sets.Conversion.NewWall3[wall] ? crimson ? 194 : 190 : WallID.Sets.Conversion.NewWall4[wall] ? crimson ? 195 : 191 : wall;
        if (wall != 0 && newWall != wall)
        {
            inputLayer.Cell(x, y, true).WallType = (ushort)newWall;
            inputLayer.SquareWallFrame(x, y);
        }
        ushort type = tile.TileType;
        int target = inputLayer._lateInput.Moss[type] || TileID.Sets.Conversion.Stone[type] ? crimson ? 203 : 25 : TileID.Sets.Conversion.JungleGrass[type] ? crimson ? 662 : 661 :
            TileID.Sets.Conversion.Grass[type] ? crimson ? 199 : 23 : TileID.Sets.Conversion.Ice[type] ? crimson ? 200 : 163 : TileID.Sets.Conversion.Sand[type] ? crimson ? 234 : 112 :
            TileID.Sets.Conversion.HardenedSand[type] ? crimson ? 399 : 398 : TileID.Sets.Conversion.Sandstone[type] ? crimson ? 401 : 400 : TileID.Sets.Conversion.Thorn[type] ? crimson ? 352 : 32 : type;
        if (tile.HasTile && target != type)
        {
            TileSnapshot tree = inputLayer.Cell(x, y - 1);
            if (tree.HasTile && (tree.TileType is 5 or 72 or 323 or 596 or 616) && (target is 203 or 25 or 662 or 661 or 199 or 23 or 200 or 163 or 234 or 112))
            {
                bool valid = tree.TileType == 323 ? TileID.Sets.Conversion.Sand[target] : tree.TileType == 5 && (TileID.Sets.Conversion.Grass[target] || TileID.Sets.Conversion.JungleGrass[target]);
                if (!valid) inputLayer.KillDecorationTile(x, y - 1);
            }
            inputLayer.Cell(x, y, true).TileType = (ushort)target;
            inputLayer.FrameDecorationSquare(x, y);
        }
    }
}
