using System;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class FlowersPass : ChunkGenPass
{
    internal const int LogReach = 45 + RegionalTerrain.FrameDepthLimit + 2;
    private const double PatchesPerColumn = 0.004;
    private const int CandidateSalt = 0x464C;

    public FlowersPass()
        : base("Flowers", 0.7f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalFlowersVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            PassLayer logs = input.Region.RequireLayer(ChunkGenerator.RegionalPlaceFallenLogVersion);
            int multiplier = settings.Remix ? 6 : 1;
            int maxSize = settings.Remix ? 45 : 30;
            input.BindPatches((CandidateSalt, PatchesPerColumn * multiplier, maxSize), (owner, trials) =>
            {
                int left = checked((int)input.Geometry.GetChunkStartX(owner));
                int top = input.Geometry.GetChunkStartY(owner);
                int margin = maxSize + RegionalTerrain.FrameDepthLimit + 2;
                foreach (PlantPlacement.Trial trial in trials)
                {
                    int x = trial.X;
                    Random random = trial.RandomForShape();
                    int width = random.Next(15, 30), height = random.Next(15, 30);
                    int y = height;
                    if (settings.Remix)
                    {
                        width = random.Next(15, 45);
                        height = random.Next(15, 45);
                        int rock = (int)input.Region.Profile.SampleContinuousLayers(input.PlantGlobalX(x)).Rock;
                        y = random.Next(rock, settings.Height - 350);
                    }
                    else
                    {
                        if ((uint)x >= settings.Width) continue;
                        int end = (int)input.Region.Surface[x] + height;
                        y = input.SkipOpenSky(x, y);
                        while (y < end && !input.Cell(x, y).HasTile) y++;
                        if (y >= end) continue;
                    }
                    if (y < top - margin || y >= top + input.Geometry.Height + margin) continue;
                    input.FrameSeed = trial.State.HashRange(0, PlantPlacement.ShapeSalt, 0, int.MaxValue);
                    PlacePatch((x, y, width, height), random);
                }
                foreach ((int X, int Y) log in logs.FlowerLogs)
                {
                    if (log.X < left - margin || log.X >= left + input.Geometry.Width + margin ||
                        log.Y < top - margin || log.Y >= top + input.Geometry.Height + margin) continue;
                    ChunkRandomState domain = new(settings.Seed, input.PlantGlobalX(log.X));
                    int seed = domain.HashRange(log.Y, CandidateSalt, 0, int.MaxValue);
                    input.FrameSeed = seed;
                    Random random = new(seed);
                    PlacePatch((log.X, log.Y, random.Next(15, maxSize), random.Next(15, maxSize)), random);
                }
            });

            void PlacePatch((int X, int Y, int Width, int Height) patch, Random random)
            {
                (int x, int y, int width, int height) = patch;
                int style = 21 + 3 * random.Next(8);
                int left = Math.Max(0, x - width);
                int right = Math.Min(settings.Width, x + width);
                int top = Math.Max(1, y - height);
                int bottom = Math.Min(settings.Height - 2, y + height);
                ReadOnlySpan<bool> solid = input.GrowthSolidity;
                for (int col = left; col < right; col++)
                for (int row = top; row < bottom; row++)
                {
                    ref readonly TileSnapshot tile = ref input.Cell(col, row);
                    if (tile.TileType == 488 || solid[tile.TileType]) continue;
                    if (tile.TileType == 3)
                    {
                        ref TileSnapshot flower = ref input.Cell(col, row, true);
                        flower.FrameX = (short)((style + random.Next(3)) * 18);
                        if (random.Next(3) != 0) flower.TileType = 73;
                        continue;
                    }
                    ref readonly TileSnapshot ground = ref input.Cell(col, row + 1);
                    bool replaceable = !tile.HasTile || tile.TileType is 185 or 186 or 187 ||
                        ((tile.TileType == 5));
                    if (!replaceable || ground.WallType != 0 || ground.TileType != 2 && (tile.HasTile || !OreOrStone(ground.TileType))) continue;
                    if (OreOrStone(ground.TileType))
                    {
                        input.Cell(col, row + 1, true).TileType = 2;
                        if (OreOrStone(input.Cell(col, row + 2).TileType)) input.Cell(col, row + 2, true).TileType = 2;
                    }
                    input.KillDecorationTile(col, row);
                    if (random.Next(2) == 0)
                    {
                        ref TileSnapshot floor = ref input.Cell(col, row + 1, true);
                        floor.Slope = 0;
                        floor.HalfBlock = false;
                    }
                    input.PlaceGroundPlant((col, row), 3, random);
                    if (input.Cell(col, row) is { HasTile: true, TileType: 3 })
                    {
                        ref TileSnapshot flower = ref input.Cell(col, row, true);
                        flower.FrameX = (short)((style + random.Next(3)) * 18);
                        if (random.Next(3) != 0) flower.TileType = 73;
                    }
                    if (OreOrStone(input.Cell(col, row + 2).TileType)) input.Cell(col, row + 2, true).TileType = 0;
                }
            }
            bool OreOrStone(ushort type) => type is 1 or 40 || settings.StructureRules.IsOre(type);
        });
    }

}
