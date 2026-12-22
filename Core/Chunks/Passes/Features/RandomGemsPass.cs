using System;
using Terraria.ID;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class RandomGemsPass : ChunkGenPass
{
    private const ushort GemTile = 178;
    private const int AmberStyle = 6;

    public RandomGemsPass()
        : base("Random Gems", 0.5f,
            category: PassCategory.ResourceAndObject,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalRandomGemsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            FeatureSources.BindGems(input, static (layer, site) =>
            {
                int x = site.X, y = site.Y;
                ref readonly TileSnapshot tile = ref layer.Cell(x, y);
                if (tile.HasTile || tile.LiquidType == LiquidID.Lava) return;
                if (site.Band == 0 ? tile.WallType == 27 || layer.Region.Settings.StructureRules.IsDungeonWall(tile.WallType)
                    : tile.WallType is not (216 or 187)) return;
                Random shape = new(site.Seed);
                shape.Next(); // 首次抽样已用于分桶时的纵坐标。
                if (site.Band == 0)
                {
                    int style = shape.Next(12) switch { < 3 => 0, < 6 => 1, < 8 => 2, < 10 => 3, 10 => 4, _ => 5 };
                    layer.PlaceLateGrowth((x, y), GemTile, style);
                }
                else
                {
                    int left = x - shape.Next(1, 4), right = x + shape.Next(1, 4);
                    int top = y - shape.Next(1, 4), bottom = y + shape.Next(1, 4);
                    for (int col = Math.Max(0, left); col < Math.Min(layer.Region.Settings.Width, right); col++)
                    for (int row = top; row < bottom; row++)
                        if (!layer.Cell(col, row).HasTile) layer.PlaceLateGrowth((col, row), GemTile, AmberStyle);
                }
            });
        });
    }

}
