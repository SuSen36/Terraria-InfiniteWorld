using System;
using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.World;

public sealed partial record TerrainRegionSettings
{
    public int BeachBordersWidth { get; init; }
    public bool[] ResetSolidity { get; init; } = Array.Empty<bool>();
    public int OrePatchCapacity { get; init; }
    public int JungleMinX { get; init; }
    public int JungleMaxX { get; init; }
    public int InitialTileCount { get; init; }
    public bool Halloween { get; init; }
    internal IRegionalDecorationRules DecorationRules => StructureRules as IRegionalDecorationRules ?? throw new InvalidOperationException("Regional decorations require tile and wall rules.");
}

public interface IRegionalDecorationRules
{
    IReadOnlyList<bool> CrimsonTiles { get; }
    IReadOnlyList<bool> CorruptTiles { get; }
    IReadOnlyList<bool> ResetFrame { get; }
    IReadOnlyList<bool> Grass { get; }
    IReadOnlyList<bool> Clouds { get; }
    IReadOnlyList<bool> Sand { get; }
    IReadOnlyList<bool> BasicChest { get; }
    IReadOnlyList<bool> Tables { get; }
    IReadOnlyList<bool> Paintings { get; }
    IReadOnlyList<bool> Clearable { get; }
    IReadOnlyList<bool> Moss { get; }
    ReadOnlySpan<bool> Platforms { get; }
    ReadOnlySpan<bool> NotReallySolid { get; }
    ReadOnlySpan<bool> CommonSaplings { get; }
    ReadOnlySpan<bool> IgnoredBySaplings { get; }
    ReadOnlySpan<bool> TreeSaplings { get; }
    ReadOnlySpan<bool> ConvertibleGrass { get; }
    ReadOnlySpan<bool> ConvertibleMoss { get; }
    ReadOnlySpan<bool> ConvertibleStone { get; }
    ReadOnlySpan<bool> GolfGrass { get; }
    ReadOnlySpan<bool> BreakableWhenPlacing { get; }
    ReadOnlySpan<bool> ResetsPlacementFrame { get; }
    ReadOnlySpan<bool> HousingWalls { get; }
    ReadOnlySpan<bool> PlantWalls { get; }
    ReadOnlySpan<bool> ProtectedWalls { get; }
    ReadOnlySpan<bool> WallSpreadStopsAtAir { get; }
    ReadOnlySpan<bool> SolidTops { get; }
    ReadOnlySpan<bool> CuttableTiles { get; }
    ReadOnlySpan<bool> ObsidianKill { get; }
    bool IsClosedDoor(int type);
    bool CanGrowModTree(int type);
    bool CanGrowModPalmTree(int type);
    bool SupportsPumpkin(int pumpkinType, ushort ground);
}
