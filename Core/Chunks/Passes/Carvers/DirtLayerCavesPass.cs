using System;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

/// <summary>在小孔之后按母本顺序重放泥土层洞穴。</summary>
public sealed class DirtLayerCavesPass : ChunkGenPass
{
    private const double Density = 3E-05;

    public DirtLayerCavesPass(bool earlyTerrain = false)
        : base("Dirt Layer Caves", 1.1f,
            category: earlyTerrain ? PassCategory.TerrainShape : PassCategory.CaveAndCarving,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        HoleReplay.Apply(ctx, ctx.Region.DirtLayerCaveColumns);
    }

    internal static void PlaceCaves(HoleReplay replay)
    {
        TerrainRegionSettings settings = replay.Region.Settings;
        Random random = replay.Random;
        int caves = (int)(replay.Area * Density);
        caves = SourceDensity.Count(replay.SourceSeed, 0, replay.Area * Density * (settings.Remix ? 2 : 1));
        for (int i = 0; replay.RockHighInBounds && i < caves; i++)
        {
            bool flood = random.Next(6) == 0;
            int x, y;
            {
                x = random.Next(replay.MinX, replay.MaxX);
                y = random.Next(replay.Layers.SurfaceLow, replay.Layers.RockHigh + 1);
            }             int strength = random.Next(5, 15);
            int steps = random.Next(30, HoleReplay.DirtStepLimit);
            if (settings.Remix)
            {
                strength = (int)(strength * 1.1);
                steps = (int)(steps * 1.9);
            }
            replay.Run((x, y, flood), (strength, steps, 0, 0, false));
        }
    }
}
