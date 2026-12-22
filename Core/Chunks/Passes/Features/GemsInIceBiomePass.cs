using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class GemsInIceBiomePass : ChunkGenPass
{
    private const ushort GemTile = 178;
    private const double AttemptDensity = 0.25;
    private const int MinReach = 1;
    private const int ReachEnd = 4;
    private const int StyleRollCount = 12;

    public GemsInIceBiomePass()
        : base("Gems In Ice Biome", 0.5f,
            category: PassCategory.ResourceAndObject,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalGemsInIceBiomeVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            RegionalTerrain region = input.Region;
            {
                FeatureSources.BindGems(input, static (layer, site) =>
                {
                    int x = site.X, y = site.Y;
                    if (layer.Cell(x, y) is not { HasTile: true, TileType: TileID.SnowBlock or TileID.IceBlock or TileID.BreakableIce or TileID.Slush }) return;
                    Random shape = new(site.Seed);
                    shape.Next();
                    int left = x - shape.Next(MinReach, ReachEnd), right = x + shape.Next(MinReach, ReachEnd);
                    int top = y - shape.Next(MinReach, ReachEnd), bottom = y + shape.Next(MinReach, ReachEnd);
                    int style = shape.Next(StyleRollCount) switch { < 3 => 0, < 6 => 1, < 8 => 2, < 10 => 3, 10 => 4, _ => 5 };
                    for (int col = Math.Max(0, left); col < Math.Min(layer.Region.Settings.Width, right); col++)
                    for (int row = top; row < bottom; row++)
                        if (!layer.Cell(col, row).HasTile) layer.PlaceLateGrowth((col, row), GemTile, style);
                });
                return;
            }
        });
    }

}
