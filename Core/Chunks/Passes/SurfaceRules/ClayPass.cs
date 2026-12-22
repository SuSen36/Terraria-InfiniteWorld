using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>按区域地层高度生成黏土团，并还原首个实块起五格内的黏土。</summary>
public sealed class ClayPass : ChunkGenPass
{
    internal const int SurfaceDepth = 5;
    private const int EdgeMargin = 5;

    public ClayPass()
        : base("Clay", 0.7f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        int start = ctx.RegionStartX;
        ChunkCoord owner = ctx.RegionOwner;
        (MaterialFootprint footprint, int[] firstActive) = ctx.Region.Clay.Value;
        foreach ((int column, int row) in footprint[owner])
        {
            int x = column - start;
            int y = ctx.LocalY(row);
            TileSnapshot tile = ctx.Chunk[x, y];
            if (tile.TileType != TileID.Dirt && tile.TileType != TileID.Stone) continue;
            int surface = firstActive[column];
            tile.TileType = row >= surface && row < surface + SurfaceDepth ? TileID.Dirt : TileID.ClayBlock;
            ctx.Chunk[x, y] = tile;
        }
    }

    internal static (MaterialFootprint Footprint, int[] FirstActive) BuildPlan(RegionalTerrain region)
    {
        TerrainRegionSettings settings = region.Settings;
        int[] firstActive = new int[settings.Width];
        Array.Fill(firstActive, settings.Height);
        MountCavesPass.SurfaceTileReader terrain = new(region, includeMountains: true);
        MaterialFootprint? hits = null;
        hits = new(region, TileID.ClayBlock, Draw, FindSurface);
        return (hits, firstActive);

        void Draw(MaterialFootprint.Batch batch)
        {
            RegionalTileRunner.TrajectoryRandom random = batch.Random;
            RegionalTileRunner runner = batch.Runner;
            double area = (double)batch.Width * settings.Height;
            int shallowCount = SourceDensity.Count(batch.Seed, 0, area * 2e-5);
            for (int i = 0; i < shallowCount; i++)
            {
                int x = random.Next(batch.Width);
                int y = random.Next(batch.SurfaceLow);
                runner.Run((x, y), (random.Next(4, 14), random.Next(10, 50), 0, 0));
            }
            if (settings.Remix)
            {
                // 母本在 GenVars.rockLayer 保存地形末列的原始岩层高度。
                int lower = (batch.RockHigh) - 25;
                int middleCount = SourceDensity.Count(batch.Seed, 1, area * 7e-5);
                for (int i = 0; i < middleCount; i++)
                {
                    int x = random.Next(batch.Width);
                    int y = random.Next(lower, settings.Height - 350);
                    runner.Run((x, y), (random.Next(8, 15), random.Next(5, 50), 0, 0));
                }
            }
            else
            {
                int deepCount = SourceDensity.Count(batch.Seed, 2, area * 5e-5);
                for (int i = 0; i < deepCount; i++)
                {
                    int x = random.Next(batch.Width);
                    int y = random.Next(batch.SurfaceLow, batch.SurfaceHigh + 1);
                    runner.Run((x, y), (random.Next(8, 14), random.Next(15, 45), 0, 0));
                }
                int lowerBandCount = SourceDensity.Count(batch.Seed, 3, area * 2e-5);
                for (int i = 0; i < lowerBandCount; i++)
                {
                    int x = random.Next(batch.Width);
                    int y = random.Next(batch.SurfaceHigh, batch.RockHigh + 1);
                    runner.Run((x, y), (random.Next(8, 15), random.Next(5, 50), 0, 0));
                }
            }
        }

        void FindSurface((int Left, int Right) columns)
        {
            int stop = region.WorldLayers.Surface - 1;
            for (int x = columns.Left; x < columns.Right; x++)
            {
                if (!hits!.HasHitAbove(x, stop + SurfaceDepth - 1)) continue;
                int y = terrain.FirstPossibleRow(x, stop);
                while (y < stop && !terrain.Read(x, y).Active) y++;
                if (y < stop) firstActive[x] = y;
            }
        }
    }
}
