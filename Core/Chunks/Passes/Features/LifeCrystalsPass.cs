using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class LifeCrystalsPass : ChunkGenPass
{
    private const int Border = 40;
    private const int AttemptLimit = 10000;
    private const double Density = 2E-05;

    public LifeCrystalsPass()
        : base("Life Crystals", 1.0f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalLifeCrystalsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        {
            UndergroundDecoration.Apply(ctx, new UndergroundDecoration.Work(InputVersion, static settings =>
            {
                double density = settings.Height * Density * settings.StarGameMultiplier * (settings.Anniversary ? 1.2 : 1.0);
                return [new(0, density, settings.Remix ? -1 : -3, settings.Height - (settings.Remix ? 400 : 300))];
            }, Generate));
        }
    }

    private static void Generate(PassLayer input, UndergroundDecoration.Candidate? candidate)
    {
            TerrainRegionSettings settings = input.Region.Settings;
            Random random = candidate?.Random ?? input.Random;
            (int surface, int rock) = input.Region.WorldLayers;
            ushort crackedType = input.Region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
            double target = (double)(settings.Width * settings.Height) * Density;
            if (settings.Anniversary) target *= 1.2;
            target *= settings.StarGameMultiplier;
            int minY = (int)(surface * 2.0 + rock) / 3;
            for (int i = 0; i < (candidate.HasValue ? 1 : (int)target); i++)
            {
                for (int attempt = 0; attempt < (candidate.HasValue ? 1 : AttemptLimit); attempt++)
                {
                    int y = candidate?.Y ?? random.Next(minY, settings.Height - 300);
                    if (settings.Remix && !candidate.HasValue) y = random.Next(surface, settings.Height - 400);
                    int x = candidate?.X ?? random.Next(Border, settings.Width - Border);
                    int end = candidate.HasValue ? Math.Min(settings.Height, y + UndergroundDecoration.SearchDepth) : settings.Height;
                    while (y < end)
                    {
                        ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(x, y, end - y);
                        int offset = 0;
                        while (offset < column.Length && (!column[offset].HasTile || !SupportsCrystal(column[offset].TileType))) offset++;
                        y += offset;
                        if (offset < column.Length) break;
                    }
                    if (y >= end || y < 2) continue;
                    TileSnapshot right = input.Cell(x, y), left = input.Cell(x - 1, y);
                    if (!left.HasTile || left.Inactive || right.Inactive || !SupportsCrystal(left.TileType)) continue;
                    TileSnapshot upperRight = input.Cell(x, y - 2), upperLeft = input.Cell(x - 1, y - 2);
                    if (upperRight.LiquidType is (ushort)LiquidID.Lava or (ushort)LiquidID.Shimmer || upperLeft.LiquidType == LiquidID.Lava) continue;
                    TileSnapshot lowerRight = input.Cell(x, y - 1);
                    if (upperRight.HasTile || upperLeft.HasTile || lowerRight.HasTile || input.Cell(x - 1, y - 1).HasTile) continue;
                    if (lowerRight.WallType is (>= 7 and <= 9) or (>= 94 and <= 99)) continue;
                    for (int col = x - 1; col <= x; col++)
                    {
                        TileSnapshot floor = col == x ? right : left;
                        if (floor.Slope != 0 || floor.HalfBlock)
                        {
                            ref TileSnapshot support = ref input.Cell(col, y, true);
                            support.Slope = 0;
                            support.HalfBlock = false;
                        }
                        for (int row = y - 2; row < y; row++)
                        {
                            ref TileSnapshot crystal = ref input.Cell(col, row, true);
                            crystal.HasTile = true;
                            crystal.TileType = TileID.Heart;
                            crystal.FrameX = (short)((col - x + 1) * 18);
                            crystal.FrameY = (short)((row - y + 2) * 18);
                        }
                    }
                    break;
                }
            }

            bool SupportsCrystal(ushort type) => type != crackedType && type is not (162 or 190 or 192 or 226) &&
                (!settings.Good || type != 56) && (SolidGenerationMaterial(type) || type is 19 or 239 or 380 or 427);
    }

}
