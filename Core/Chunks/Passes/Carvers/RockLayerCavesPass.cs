using System;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

/// <summary>在泥土层洞穴之后重放岩层轨迹，包括颠倒世界的水平双向轨迹。</summary>
public sealed class RockLayerCavesPass : ChunkGenPass
{
    private const double Density = 0.00013;

    public RockLayerCavesPass(bool earlyTerrain = false)
        : base("Rock Layer Caves", 1.2f,
            category: earlyTerrain ? PassCategory.TerrainShape : PassCategory.CaveAndCarving,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        HoleReplay.Apply(ctx, ctx.Region.RockLayerCaveColumns);
    }

    internal static void PlaceCaves(HoleReplay replay)
    {
        TerrainRegionSettings settings = replay.Region.Settings;
        Random random = replay.Random;
        double density = replay.Area * Density;
        int count = (int)density;
        count = SourceDensity.Count(replay.SourceSeed, 0, density * (settings.Remix ? 1.1 : 1.0));
        for (int i = 0; replay.RockHighInBounds && i < count; i++)
        {
            bool flood = random.Next(10) == 0;
            int strength = random.Next(6, 20);
            int steps = random.Next(50, HoleReplay.RockStepLimit);
            if (settings.Remix)
            {
                strength = (int)(strength * 0.7);
                steps = (int)(steps * 0.7);
            }
            int x = random.Next(replay.MinX, replay.MaxX);
            int y = random.Next(replay.Layers.RockHigh, settings.Height);
            replay.Run((x, y, flood), (strength, steps, 0, 0, false));
        }
        int horizontalCount = 0;
        if (settings.Remix) horizontalCount = SourceDensity.Count(replay.SourceSeed, 1, density * 0.4);
        for (int i = 0; replay.RockHighInBounds && i < horizontalCount; i++)
        {
            bool flood = random.Next(10) == 0;
            int strength = random.Next(7, 26);
            int steps = random.Next(50, HoleReplay.DirtStepLimit);
            double vx = random.Next(100, HoleReplay.RemixRockSpeedBound * 10 + 1) * 0.1;
            double vy = random.Next(-10, 11) * 0.02;
            int x = random.Next(replay.MinX, replay.MaxX);
            int y = random.Next(replay.Layers.RockHigh, settings.Height);
            replay.Run((x, y, flood), (strength, steps, vx, vy, true));
        }
    }
}
