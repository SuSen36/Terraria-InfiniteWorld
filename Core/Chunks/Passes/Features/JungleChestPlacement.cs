using System;
using System.Drawing;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class JungleChestPlacement
{
    internal const int CandidateAttempts = 32;
    internal const int CandidateReach = 32;

    internal static Random FeatureRandom(this PassLayer layer, (int X, int Y, int Salt) anchor)
    {
        ChunkRandomState domain = new(layer._settings.Seed, layer.PlantGlobalX(anchor.X));
        return new Random(domain.HashRange(anchor.Y, anchor.Salt, 0, int.MaxValue));
    }

    internal static bool CanPlaceJungleStructure(this PassLayer inputLayer, Rectangle area, int padding)
    {
        Rectangle search = Rectangle.Inflate(area, padding, padding);
        bool allowed = search.Left >= 0 && search.Top >= 0 && search.Right < inputLayer._settings.Width && search.Bottom < inputLayer._settings.Height;
        foreach (PassLayer prior in inputLayer._region.PublishedLayers)
        {
            if (!allowed || prior._version >= inputLayer._version) break;
            if (!prior.ShimmerCenter.HasValue && prior._version != ChunkGenerator.RegionalHivesVersion && !prior.HasJungleChestCenters) continue;
            foreach (Rectangle occupied in prior.Structures)
                if (search.IntersectsWith(occupied)) { allowed = false; break; }
        }
        foreach (Rectangle occupied in inputLayer.Structures)
            if (search.IntersectsWith(occupied)) { allowed = false; break; }
        for (int col = search.Left; allowed && col < search.Right; col++)
            for (int row = search.Top; allowed && row < search.Bottom; row++)
            {
                TileSnapshot tile = inputLayer.Cell(col, row);
                allowed = !tile.HasTile || tile.TileType is not (225 or 41 or 481 or 43 or 482 or 44 or 483 or 226 or 203 or 112 or 25 or 70 or 151 or 21 or 31 or 467 or 12 or 665 or 639);
            }
        return allowed;
    }
}
