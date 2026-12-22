using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class RegionalStructureAdapter : IRegionalDecorationRules
{
    IReadOnlyList<bool> IRegionalDecorationRules.CrimsonTiles => TileID.Sets.Crimson;
    IReadOnlyList<bool> IRegionalDecorationRules.CorruptTiles => TileID.Sets.Corrupt;
    IReadOnlyList<bool> IRegionalDecorationRules.ResetFrame => TileID.Sets.ResetsHalfBrickPlacementAttempt;
    IReadOnlyList<bool> IRegionalDecorationRules.Grass => TileID.Sets.Conversion.Grass;
    IReadOnlyList<bool> IRegionalDecorationRules.Clouds => TileID.Sets.Clouds;
    IReadOnlyList<bool> IRegionalDecorationRules.Sand => TileID.Sets.Conversion.Sand;
    IReadOnlyList<bool> IRegionalDecorationRules.BasicChest => TileID.Sets.BasicChest;
    IReadOnlyList<bool> IRegionalDecorationRules.Tables => Main.tileTable;
    IReadOnlyList<bool> IRegionalDecorationRules.Paintings => TileID.Sets.Paintings;
    IReadOnlyList<bool> IRegionalDecorationRules.Clearable => TileID.Sets.CanBeClearedDuringGeneration;
    IReadOnlyList<bool> IRegionalDecorationRules.Moss => Main.tileMoss;
    ReadOnlySpan<bool> IRegionalDecorationRules.Platforms => TileID.Sets.Platforms;
    ReadOnlySpan<bool> IRegionalDecorationRules.NotReallySolid => TileID.Sets.NotReallySolid;
    ReadOnlySpan<bool> IRegionalDecorationRules.CommonSaplings => TileID.Sets.CommonSapling;
    ReadOnlySpan<bool> IRegionalDecorationRules.IgnoredBySaplings => TileID.Sets.IgnoredByGrowingSaplings;
    ReadOnlySpan<bool> IRegionalDecorationRules.TreeSaplings => TileID.Sets.TreeSapling;
    ReadOnlySpan<bool> IRegionalDecorationRules.ConvertibleGrass => TileID.Sets.Conversion.Grass;
    ReadOnlySpan<bool> IRegionalDecorationRules.ConvertibleMoss => TileID.Sets.Conversion.Moss;
    ReadOnlySpan<bool> IRegionalDecorationRules.ConvertibleStone => TileID.Sets.Conversion.Stone;
    ReadOnlySpan<bool> IRegionalDecorationRules.GolfGrass => TileID.Sets.Conversion.GolfGrass;
    ReadOnlySpan<bool> IRegionalDecorationRules.BreakableWhenPlacing => TileID.Sets.BreakableWhenPlacing;
    ReadOnlySpan<bool> IRegionalDecorationRules.ResetsPlacementFrame => TileID.Sets.ResetsHalfBrickPlacementAttempt;
    ReadOnlySpan<bool> IRegionalDecorationRules.HousingWalls => Main.wallHouse;
    ReadOnlySpan<bool> IRegionalDecorationRules.PlantWalls => WallID.Sets.AllowsPlantsToGrow;
    ReadOnlySpan<bool> IRegionalDecorationRules.ProtectedWalls => WallID.Sets.CannotBeReplacedByWallSpread;
    ReadOnlySpan<bool> IRegionalDecorationRules.WallSpreadStopsAtAir => WallID.Sets.WallSpreadStopsAtAir;
    ReadOnlySpan<bool> IRegionalDecorationRules.SolidTops => Main.tileSolidTop;
    ReadOnlySpan<bool> IRegionalDecorationRules.CuttableTiles => Main.tileCut;
    ReadOnlySpan<bool> IRegionalDecorationRules.ObsidianKill => Main.tileObsidianKill;
    bool IRegionalDecorationRules.IsClosedDoor(int type) => TileLoader.IsClosedDoor(type);
    bool IRegionalDecorationRules.CanGrowModTree(int type) => TileLoader.CanGrowModTree(type);
    bool IRegionalDecorationRules.CanGrowModPalmTree(int type) => TileLoader.CanGrowModPalmTree(type);
    bool IRegionalDecorationRules.SupportsPumpkin(int pumpkinType, ushort ground) => Array.IndexOf(TileObjectData.GetTileData(pumpkinType, 0).AnchorValidTiles, (int)ground) >= 0;
}
