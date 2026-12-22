using System;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class MushroomsPass : ChunkGenPass
{
    private const int WidthSalt = 0x4D555300;
    private const int HeightSalt = WidthSalt + 1;

    public MushroomsPass()
        : base("Mushrooms", 0.6f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.VanillaSequential)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalMushroomsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        {
            UndergroundDecoration.Apply(ctx, new UndergroundDecoration.Work(InputVersion, static settings =>
            {
                return [new(0, 0.002 * (settings.Remix ? 9 : 1), settings.Remix ? -2 : 5,
                    settings.Remix ? settings.Height - 350 : -1)];
            }, Generate));
        }
    }

    private static void Generate(PassLayer input, UndergroundDecoration.Candidate? candidate)
    {
            TerrainRegionSettings settings = input.Region.Settings;
            (int surface, int rock) = input.Region.WorldLayers;
            int count = (int)(settings.Width * 0.002) * (settings.Remix ? 9 : 1);
            for (int attempt = 0; attempt < (candidate.HasValue ? 1 : count); attempt++)
            {
                int x, y, width, height;
                if (candidate is UndergroundDecoration.Candidate site)
                {
                    x = site.X;
                    y = site.Y;
                    ChunkRandomState shape = new(settings.Seed, input.PlantGlobalX(x));
                    width = settings.Remix ? shape.HashRange(y, WidthSalt, 8, 17) : shape.HashRange(y, WidthSalt, 4, 10);
                    height = settings.Remix ? shape.HashRange(y, HeightSalt, 8, 17) : shape.HashRange(y, HeightSalt, 15, 30);
                }
                else
                {
                    Random random = input.Random;
                    x = random.Next(20, settings.Width - 20);
                    width = random.Next(4, 10);
                    height = random.Next(15, 30);
                    y = 1;
                    if (settings.Remix)
                    {
                        // Remix在重选宽高前仍消耗母本的两次抽样。
                        width = random.Next(8, 17);
                        height = random.Next(8, 17);
                        y = random.Next(rock, settings.Height - 350);
                    }
                }
                if (settings.Remix)
                {
                    if (!input.Cell(x, y).HasTile) continue;
                }
                else
                {
                    int searchEnd = candidate.HasValue ? Math.Min(settings.Height - 9, y + UndergroundDecoration.SearchDepth) : surface - 1;
                    y = input.SkipOpenSky(x, y);
                    while (y < searchEnd && !input.Cell(x, y).HasTile) y++;
                    if (y >= searchEnd) continue;
                }
                if (y < height) continue;
                int right = Math.Min(x + width, settings.Width - 9);
                int end = Math.Min(y + height, settings.Height - 9);
                for (int col = Math.Max(10, x - width); col < right; col++)
                for (int row = y - height; row < end;)
                {
                    ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(col, row, end - row);
                    for (int offset = 0; offset < column.Length; offset++)
                    {
                        ushort type = column[offset].TileType;
                        if (type is 3 or 24 or 201) input.Cell(col, row + offset, true).FrameX = (short)(type == 201 ? 270 : 144);
                    }
                    row += column.Length;
                }
            }
    }

}
