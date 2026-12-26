using System;
using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.Chunks;

namespace TerrariaInfiniteWorld.Core.World;

internal interface IMicroBiomeTileRules
{
    ReadOnlySpan<bool> PlacementTiles { get; }
    IReadOnlyList<bool> ContainerTiles { get; }
    IReadOnlyList<bool> DungeonTiles { get; }
    IReadOnlyList<bool> HammerProtected { get; }
    bool BlocksAshRemoval(TileSnapshot above);
}

public enum MicroRangeScale { None, WorldWidth, WorldArea }

public readonly record struct MicroBiomeRange(int Minimum, int Maximum, MicroRangeScale Scale = MicroRangeScale.None)
{
    internal (int Min, int Max) Bounds(TerrainRegionSettings settings)
    {
        double factor = Scale switch
        {
            MicroRangeScale.WorldWidth => (double)settings.Width / 4200.0,
            MicroRangeScale.WorldArea => (double)settings.Width * settings.Height / 5040000.0,
            _ => 1.0
        };
        return ((int)(factor * Minimum), (int)(factor * Maximum));
    }
}

public sealed record MicroBiomeSettings
{
    public MicroBiomeRange DeadManChests { get; init; } = new(10, 20, MicroRangeScale.WorldWidth);
    public MicroBiomeRange ThinIcePatchCount { get; init; } = new(3, 5, MicroRangeScale.WorldWidth);
    public MicroBiomeRange SwordShrineAttempts { get; init; } = new(1, 2, MicroRangeScale.WorldWidth);
    public MicroBiomeRange CampsiteCount { get; init; } = new(6, 11, MicroRangeScale.WorldArea);
    public MicroBiomeRange ExplosiveTrapCount { get; init; } = new(14, 29, MicroRangeScale.WorldArea);
    public MicroBiomeRange LivingTreeCount { get; init; } = new(6, 11, MicroRangeScale.WorldWidth);
    public MicroBiomeRange LongTrackCount { get; init; } = new(1, 2, MicroRangeScale.WorldWidth);
    public MicroBiomeRange StandardTrackCount { get; init; } = new(4, 7, MicroRangeScale.WorldArea);
    public MicroBiomeRange LongTrackLength { get; init; } = new(400, 1000, MicroRangeScale.WorldWidth);
    public MicroBiomeRange StandardTrackLength { get; init; } = new(150, 300, MicroRangeScale.WorldWidth);
    public double SwordShrinePlacementChance { get; init; } = 0.5;
    public double ChanceOfEntrance { get; init; } = 0.3333333;
    public double ChanceOfRealSword { get; init; } = 1.0;
    public MicroBiomeRange NumberOfDartTraps { get; init; } = new(3, 6);
    public MicroBiomeRange NumberOfBoulderTraps { get; init; } = new(2, 4);
    public MicroBiomeRange NumberOfStepsBetweenBoulderTraps { get; init; } = new(2, 4);
}

public sealed partial record TerrainRegionSettings
{
    public MicroBiomeSettings MicroBiomes { get; init; } = new();
}
