using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class SunflowersPass : ChunkGenPass
{
    private const double PatchesPerColumn = 0.002;
    private const int CandidateSalt = 0x5346;

    public SunflowersPass()
        : base("Sunflowers", 0.5f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalSunflowersVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            const int reach = 16;
            input.BindPatches((CandidateSalt, PatchesPerColumn, reach), (owner, trials) =>
            {
                foreach (PlantPlacement.Trial trial in trials)
                {
                    Random random = trial.RandomForShape();
                    int left = Math.Max(0, trial.X - random.Next(10) - 7);
                    int right = Math.Min(settings.Width - 1, trial.X + random.Next(10) + 7);
                    for (int x = left; x < right; x++)
                    for (int y = input.SkipOpenSky(x, 1), end = (int)input.Region.Surface[x] + 1; y < end; y++)
                    {
                        ref readonly TileSnapshot ground = ref input.Cell(x, y);
                        if (!ground.HasTile) continue;
                        if (y >= 4 && ground.TileType == TileID.Grass && !input.Cell(x, y - 1).HasTile)
                        {
                            // 来源跨区后另一侧的成功次数不能推进本列的花头与茎帧。
                            int seed = trial.State.HashRange(x - trial.X, PlantPlacement.ShapeSalt, 0, int.MaxValue);
                            input.FrameSeed = seed;
                            Place(input, (x, y - 1), new Random(seed));
                        }
                        break;
                    }
                }
            });
        });
    }

    internal static void Place(PassLayer input, (int X, int Y) anchor, Random? random = null)
    {
        (int x, int y) = anchor;
        if (input.PreparePlantPlacement(anchor, TileID.Sunflower))
        {
            bool valid = true;
            for (int col = x; col <= x + 1; col++)
            {
                ref readonly TileSnapshot floor = ref input.Cell(col, y + 1);
                valid &= floor.HasTile && !floor.Inactive && !floor.HalfBlock && floor.Slope == 0 && floor.TileType is 2 or 109;
                for (int row = y - 3; row <= y; row++)
                    valid &= !input.Cell(col, row).HasTile && input.Cell(col, row).WallType == 0;
            }
            if (valid)
            {
                random ??= input.Random;
                int head = random.Next(3);
                for (int col = 0; col < 2; col++)
                for (int row = 0; row < 4; row++)
                {
                    int style = random.Next(3);
                    ref TileSnapshot tile = ref input.Cell(x + col, y - 3 + row, true);
                    tile.TileType = TileID.Sunflower;
                    tile.HasTile = true;
                    tile.FrameX = (short)(18 * col + 36 * (row < 2 ? head : style));
                    tile.FrameY = (short)(18 * row);
                }
            }
            input.FrameDecorationSquare(x, y);
            if (input.Cell(x, y).HasTile) input.FrameDecorationSquare(x, y);
        }
    }
}
