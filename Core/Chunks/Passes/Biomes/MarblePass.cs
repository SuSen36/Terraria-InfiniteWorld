using System;
using System.Drawing;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

public sealed class MarblePass : BiomePass
{
    public MarblePass()
        : base("Marble", BiomeType.Marble, 1.0f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {

    }

    internal override int InputVersion => ChunkGenerator.RegionalMarbleVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer => layer.BindStoneSites(PlaceMarble))?.ProjectStructures(ctx);
    }

    private static Rectangle PlaceMarble(PassLayer layer, (Point Center, int Seed) site)
    {
        Point origin = site.Center;
        Random random = new(site.Seed);
        const int scale = 3;
        int width = random.Next(80, 150) / scale, height = random.Next(40, 60) / scale;
        int hollow = (height * scale - random.Next(20, 30)) / scale;
        origin.Offset(-width * scale / 2, -height * scale / 2);
        (int Shape, bool Wall)[,] slabs = new (int, bool)[width + 2, height + 2];
        for (int x = -1; x <= width; x++)
        {
            double position = (double)(x - width / 2) / width + 0.5;
            double edgeDistance = Math.Abs(position - 0.5);
            int taper = (int)((0.5 - edgeDistance) * 5.0) - 2;
            for (int y = -1; y <= height; y++)
            {
                bool ground = false;
                for (int i = 0; !ground && i < scale; i++)
                    for (int j = 0; j < scale; j++)
                        if (layer.StoneSolidOrSloped(origin.X + x * scale + i, origin.Y + y * scale + j)) { ground = true; break; }
                int distance = Math.Abs(y - height / 2) - hollow / 4 + taper;
                bool wall = true, solid = false;
                if (distance > 3) { solid = ground; wall = false; }
                else if (distance > 0) { solid = y > height / 2 || ground; wall = y < height / 2 || distance <= 2; }
                else if (distance == 0) solid = random.Next(2) == 0 && (y > height / 2 || ground);
                if (edgeDistance > 0.35 + random.NextDouble() * 0.1 && !ground) wall = solid = false;
                slabs[x + 1, y + 1] = (solid ? 15 : 0, wall);
            }
        }
        for (int x = 1; x <= width; x++)
            for (int y = 1; y <= height; y++)
            {
                if (slabs[x, y].Shape == 0) continue;
                int mask = (slabs[x,y-1].Shape != 0 ? 8 : 0) | (slabs[x,y+1].Shape != 0 ? 4 : 0) |
                    (slabs[x-1,y].Shape != 0 ? 2 : 0) | (slabs[x+1,y].Shape != 0 ? 1 : 0);
                slabs[x,y].Shape = mask is 10 or 9 or 6 or 5 or 4 ? mask : 15;
            }
        int rx = width / 2, ry = height / 2;
        double left = random.NextDouble() * 2 - 1, center = random.NextDouble() * 2 - 1, right = random.NextDouble() * 2 - 1;
        ushort stone = layer._settings.Drunk ? (ushort)368 : (ushort)367;
        ushort stoneWall = layer._settings.Drunk ? (ushort)180 : (ushort)178;
        double offset = 0;
        for (int x = 0; x <= width; x++)
        {
            double dx = (double)ry / rx * (x - rx);
            int radius = Math.Min(ry, (int)Math.Sqrt(Math.Max(0.0, (ry + 1) * (ry + 1) - dx * dx)));
            offset += x >= rx ? center + (right - center) * ((double)x / rx - 1) : left + (center - left) * ((double)x / rx);
            for (int y = ry - radius; y <= ry + radius; y++)
            {
                (int shape, bool wall) = slabs[x+1,y+1];
                int startRow = origin.Y + y * scale + (int)offset;
                int low = 0, high = scale;
                for (int i = -1; i <= scale; i++)
                {
                    if ((i == -1 || i == scale) && random.Next(2) == 0) continue;
                    if (random.Next(2) == 0) low--;
                    if (random.Next(2) == 0) high++;
                    int col = origin.X + x * scale + i;
                    for (int j = low; j < high; j++)
                    {
                        int row = startRow + j;

                        ref TileSnapshot tile = ref layer.Cell(col,row,true);
                        StonePlacement.ResetStone(ref tile, stone);
                        tile.HasTile = shape switch { 0 => false, 4 => j >= scale / 2, 5 => i >= scale - j, 6 => i < j, 9 => i > j, 10 => i < scale - j, _ => true };
                        if (wall) tile.WallType = stoneWall;
                        layer.Frame(col,row,true);
                        layer.Frame(col+1,row,true);
                        layer.Frame(col-1,row,true);
                        layer.Frame(col,row+1,true);
                        layer.Frame(col,row-1,true);
                        layer.SquareWallFrame(col,row);
                        layer.SmoothStone(col,row);
                        if (layer.StoneSolid(col,row-1) && random.Next(4) == 0) layer.PlaceStoneTight(col,row, random);
                        if (layer.StoneSolid(col,row) && random.Next(4) == 0) layer.PlaceStoneTight(col,row-1, random);
                    }
                }
            }
        }
        return new Rectangle(origin.X, origin.Y, width * scale, height * scale);
    }
}
