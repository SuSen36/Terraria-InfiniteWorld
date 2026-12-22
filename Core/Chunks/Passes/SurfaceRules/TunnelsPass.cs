using System;
using System.Collections.Generic;
using System.Linq;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>沿地表采样双向隧道，湖泊选址与图格共用同一组中心。</summary>
public sealed class TunnelsPass : ChunkGenPass
{
    private const int SampleCount = 10;
    private const double TunnelDensity = 0.0015;

    public TunnelsPass()
        : base("Tunnels", 0.6f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        int left = ctx.RegionStartX;
        int surface = ctx.Region.WorldLayers.Surface;
        TileSnapshot[] tiles = ctx.Chunk.GenerationTiles;
        foreach ((int column, int row) in ctx.Region.Tunnels[ctx.RegionOwner])
        {
            int index = ctx.LocalY(row) * ctx.Geometry.Width + column - left;
            ref TileSnapshot tile = ref tiles[index];
            if (tile.TileType != TileID.Sand || row >= surface) tile.TileType = TileID.Dirt;
            tile.HasTile = true;
            tile.LiquidAmount = 0;
            tile.LiquidType = (ushort)LiquidID.Water;
        }
    }

    internal sealed record TunnelPlan(ILookup<ChunkCoord, (int X, int Y)> Tiles, IReadOnlyList<int> Centers);

    internal static TunnelPlan BuildPlan(RegionalTerrain region, int seed)
    {
        TunnelPlan plan;
        {
            SurfaceFillSources columns = new(region, ChunkGenerator.RegionalTunnelsVersion);
            plan = new TunnelPlan(columns, Array.Empty<int>());
        }
        return plan;
    }

    internal static SurfaceFillSources.Stamp Draw(RegionalTerrain region, (int Offset, int Seed) source)
    {
        TerrainRegionSettings settings = region.Settings;
        int width = ChunkGeometry.DefaultWidth;
        int count = (int)(width * TunnelDensity);
        if (settings.Remix) count = (int)(count * 1.5);
        count = SourceDensity.Count(source.Seed, 0, width * TunnelDensity * (settings.Remix ? 1.5 : 1.0));
        SurfaceFillSources.Stamp stamp = new();
        Random random = new(source.Seed);
        RegionalTileRunner runner = new(settings, random, (x, y, _) => stamp.Tiles.Add((source.Offset + x, y)), continuousEdge: true);
        MountCavesPass.SurfaceTileReader tiles = new(region, stamp.Tiles);
        Span<(int X, int Y)> samples = stackalloc (int, int)[SampleCount];
        for (int tunnel = 0; tunnel < count; tunnel++)
        {
            int x = random.Next(width);
            ;
            // 无限沙带没有回绕终点。只在起点后一个来源宽度内开启重试，整批共用高度游标。
            int retryEnd = x + width;
            int y = 0;
            bool reject;
            do
            {
                reject = false;
                for (int i = 0; i < samples.Length; i++)
                {
                    int column = source.Offset + x;
                    (bool active, bool isSand) = tiles.Read(column, y);
                    while (!active && y + 1 < settings.Height) (active, isSand) = tiles.Read(column, ++y);
                    reject |= !active || isSand;
                    samples[i] = (x, y - random.Next(11, 16));
                    x += random.Next(5, 11);
                }
            } while (reject && ((x < retryEnd)));
            if (reject) continue;
            (int center, int row) = samples[SampleCount / 2];
            stamp.Centers.Add((source.Offset + center, row));
            foreach ((int X, int Y) sample in samples)
            {
                runner.Run(sample, (random.Next(5, 8), random.Next(6, 9), -2.0, -0.3));
                runner.Run(sample, (random.Next(5, 8), random.Next(6, 9), 2.0, -0.3));
            }
        }
        return stamp;
    }
}
