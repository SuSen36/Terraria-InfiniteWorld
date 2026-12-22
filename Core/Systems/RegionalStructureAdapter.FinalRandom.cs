using System;
using Terraria;
using Terraria.Utilities;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class RegionalStructureAdapter
{
    internal static void PublishFinalRandom(ChunkGenerator generator)
    {
        RegionalTerrain region = generator.InitialRegion;
        if (region.RequireLayer(generator.ActiveVersion).Random is not FinalCleanupPass.FinalGenerationRandom exit)
            throw new InvalidOperationException("Missing final world generation random state.");
        UnifiedRandom generation = new(region._regionSeed);
        long count = exit.Samples;
        for (long draw = 0; draw < count; draw++) generation.Next();
        UnifiedRandom main = new(region._regionSeed);
        for (int draw = 0; draw < exit.MainSamples; draw++) main.Next(6, 11);
        WorldGen._genRand = generation;
        Main.rand = main;
    }
}
