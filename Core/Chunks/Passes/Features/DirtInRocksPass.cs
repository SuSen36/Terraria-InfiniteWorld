using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>按区域岩层低界生成泥土轨迹。</summary>
public sealed class DirtInRocksPass : ChunkGenPass
{
    public DirtInRocksPass()
        : base("Dirt In Rocks", 0.9f,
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
        (MaterialFootprint footprint, int[] remixStart) = ctx.Region.DirtInRocks.Value;
        foreach ((int column, int row) in footprint[owner])
        {
            int x = column - start;
            int y = ctx.LocalY(row);
            TileSnapshot tile = ctx.Chunk[x, y];
            // 此前缀只有泥、石、沙。母本写入底层 type，保护地表线以上的沙。
            if (tile.TileType == TileID.Stone || (tile.TileType == TileID.Sand && row >= ctx.Region.WorldLayers.Surface))
            {
                tile.TileType = TileID.Dirt;
                ctx.Chunk[x, y] = tile;
            }
        }
        if (ctx.Region.Settings.Remix) SwapRemixDirtAndStone(ctx, remixStart);
    }

    private static void SwapRemixDirtAndStone(ChunkGenContext ctx, int[] remixStart)
    {
        int start = ctx.RegionStartX;
        int bottom = Math.Min(ctx.Geometry.Height, ctx.LocalY(ctx.Region.Settings.Height));
        for (int x = 0; x < ctx.Geometry.Width; x++)
        {
            int top = Math.Max(0, ctx.LocalY(remixStart[start + x]));
            for (int y = top; y < bottom; y++)
            {
                TileSnapshot tile = ctx.Chunk[x, y];
                if (!tile.HasTile || (tile.TileType != TileID.Dirt && tile.TileType != TileID.Stone)) continue;
                tile.TileType = tile.TileType == TileID.Dirt ? TileID.Stone : TileID.Dirt;
                ctx.Chunk[x, y] = tile;
            }
        }
    }

    internal static (MaterialFootprint Footprint, int[] RemixStart) BuildPlan(RegionalTerrain region)
    {
        TerrainRegionSettings settings = region.Settings;
        int[] remixStart = settings.Remix ? new int[settings.Width] : Array.Empty<int>();
        MaterialFootprint hits = new(region, TileID.Dirt, Draw);
        return (hits, remixStart);

        void Draw(MaterialFootprint.Batch batch)
        {
            RegionalTileRunner.TrajectoryRandom random = batch.Random;
            RegionalTileRunner runner = batch.Runner;
            double area = (double)batch.Width * settings.Height;
            int count = SourceDensity.Count(batch.Seed, 0, area * 0.005);
            for (int i = 0; i < count; i++)
            {
                int x = random.Next(batch.Width);
                int y = random.Next(batch.RockLow, settings.Height);
                runner.Run((x, y), (random.Next(2, 6), random.Next(2, 40), 0, 0));
            }
            // 颠倒世界沿用该来源最后一条轨迹之后的随机状态。
            if (settings.Remix && batch.Owned)
                for (int x = 0; x < batch.Width; x++) remixStart[batch.Left + x] = region.WorldLayers.Surface + random.Next(-1, 3);
        }
    }
}
