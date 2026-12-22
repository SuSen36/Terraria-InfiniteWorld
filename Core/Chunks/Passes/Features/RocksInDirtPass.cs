using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>按区域地形的三段高度范围生成石块。</summary>
public sealed class RocksInDirtPass : ChunkGenPass
{
    public RocksInDirtPass()
        : base("Rocks In Dirt", 0.9f,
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
        foreach ((int column, int row) in ctx.Region.RocksInDirt.Value[owner])
        {
            int x = column - start;
            int y = ctx.LocalY(row);
            TileSnapshot tile = ctx.Chunk[x, y];
            // 该前缀只生成泥、石、沙。地表以上的沙受保护，空气也保留底层材料。
            if (tile.TileType == TileID.Dirt || (tile.TileType == TileID.Sand && row >= ctx.Region.WorldLayers.Surface))
            {
                tile.TileType = TileID.Stone;
                ctx.Chunk[x, y] = tile;
            }
        }
    }

    internal static MaterialFootprint BuildPlan(RegionalTerrain region)
    {
        TerrainRegionSettings settings = region.Settings;
        MaterialFootprint hits = new(region, TileID.Stone, Draw);
        return hits;

        void Draw(MaterialFootprint.Batch batch)
        {
            RegionalTileRunner.TrajectoryRandom random = batch.Random;
            RegionalTileRunner runner = batch.Runner;
            MountCavesPass.SurfaceTileReader tiles = new(batch.Terrain, includeMountains: true);
            double area = (double)batch.Width * settings.Height;
            int shallowCount = SourceDensity.Count(batch.Seed, 0, area * 0.00015);
            for (int i = 0; i < shallowCount; i++)
            {
                int x = random.Next(batch.Width);
                int y = random.Next(batch.SurfaceLow + 1);
                runner.Run((x, y), (random.Next(4, 15), random.Next(5, 40), 0, 0));
            }
            int middleCount = SourceDensity.Count(batch.Seed, 1, area * 0.0002);
            for (int i = 0; i < middleCount; i++)
            {
                int x = random.Next(batch.Width);
                int y = random.Next(batch.SurfaceLow, batch.SurfaceHigh + 1);
                // 此步只改类型，判断 active 可以复用前序地形。
                if (!tiles.Read(batch.Left + x, y - 10).Active) y = random.Next(batch.SurfaceLow, batch.SurfaceHigh + 1);
                runner.Run((x, y), (random.Next(4, 10), random.Next(5, 30), 0, 0));
            }
            int deepCount = SourceDensity.Count(batch.Seed, 2, area * 0.0045);
            for (int i = 0; i < deepCount; i++)
            {
                int x = random.Next(batch.Width);
                int y = random.Next(batch.SurfaceHigh, batch.RockHigh + 1);
                runner.Run((x, y), (random.Next(2, 7), random.Next(2, 23), 0, 0));
            }
        }
    }
}
