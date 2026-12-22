using System;
using Terraria;
using Terraria.ID;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

/// <summary>
/// 原版 <c>WorldGen.ShroomPatch</c> 的 chunk 版本。
///
/// 逐段对齐：
///   num  = rand(80,100) * scale，每步 num -= rand(0,3)；
///   num2 = rand(20,26) * scale，每步 num2 -= 1；
///   起点 pos = (i, j - num2 * 0.3)，方向 dir = (rand(-100,101)*0.005, rand(-200,-100)*0.005)；
///   每步在 [pos ± num * 0.5] 内按垂直压扁 2.3 倍的椭圆判定：
///     hypot(dx, dy*2.3) &lt; r * 0.8  且该格有岩浆 → 清空液体；
///     hypot &lt; r * 0.2 且位于 pos 上方        → 挖空，已有墙则改成蘑菇墙(80)；
///     否则 hypot &lt; r * 0.4 * (0.95..1.05)     → 填泥(59)，同样把墙改成 80；
///   随后推进 pos，dir.X 与 dir.Y 都 clamp 到 ±0.5（Y 一直向上）。
///
/// scale = Main.maxTilesX / 4200，与原版一致；世界尺寸变化时蘑菇地按比例放大。
/// </summary>
public static class ShroomPatchChunk
{
    private const ushort MudTile = TileID.Mud;
    private const ushort MushroomWall = WallID.MushroomUnsafe;

    public static void Run(ChunkGenContext ctx, long centerX, int centerY, int seed)
    {
        uint state = unchecked((uint)seed * 2654435761u + 0x7F4A7C15u);
        if (state == 0u)
        {
            state = 0x2545F491u;
        }

        double scale = Main.maxTilesX / 4200.0;
        if (scale <= 0.0)
        {
            scale = 1.0;
        }

        double num = NextRange(ref state, 80, 100) * scale;
        double num2 = NextRange(ref state, 20, 26) * scale;
        double lastStep = num2 - 1.0;

        double posX = centerX;
        double posY = centerY - num2 * 0.3;
        double dirX = NextRange(ref state, -100, 101) * 0.005;
        double dirY = NextRange(ref state, -200, -100) * 0.005;

        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;

        while (num > 0.0 && num2 > 0.0)
        {
            num -= NextRange(ref state, 0, 3);
            num2 -= 1.0;

            long minX = (long)Math.Floor(posX - num * 0.5);
            long maxX = (long)Math.Ceiling(posX + num * 0.5);
            int minY = (int)Math.Floor(posY - num * 0.5);
            int maxY = (int)Math.Ceiling(posY + num * 0.5);

            double radius = num * NextRange(ref state, 80, 120) * 0.01;
            if (radius <= 0.0)
            {
                radius = 1.0;
            }

            bool lastPhase = Math.Abs(num2 - lastStep) < 0.0001;

            for (long globalX = minX; globalX <= maxX; globalX++)
            {
                if (globalX < chunkStartX || globalX >= chunkEndX)
                {
                    continue;
                }

                int localX = (int)(globalX - chunkStartX);
                double dx = globalX - posX;

                for (int globalY = minY; globalY <= maxY; globalY++)
                {
                    if (!ctx.IsInChunkY(globalY))
                    {
                        continue;
                    }

                    double dy = (globalY - posY) * 2.3;
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    int localY = globalY - ctx.ChunkStartY;
                    TileSnapshot tile = ctx.Chunk[localX, localY];

                    if (distance < radius * 0.8 && tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava)
                    {
                        tile.LiquidAmount = 0;
                        ctx.Chunk[localX, localY] = tile;
                    }

                    if (distance < radius * 0.2 && globalY < posY)
                    {
                        ClearTile(ref tile);
                        if (tile.WallType > 0)
                        {
                            tile.WallType = MushroomWall;
                        }

                        ctx.Chunk[localX, localY] = tile;
                        continue;
                    }

                    double shellScale = 0.4 * (0.95 + NextUnit(ref state) * 0.1);
                    if (distance < radius * shellScale)
                    {
                        tile.TileType = MudTile;
                        if (lastPhase && globalY > posY)
                        {
                            tile.HasTile = true;
                        }

                        if (tile.WallType > 0)
                        {
                            tile.WallType = MushroomWall;
                        }

                        ctx.Chunk[localX, localY] = tile;
                    }
                }
            }

            posX += dirX;
            posY += dirY;
            posX += dirX;

            dirX += NextRange(ref state, -100, 110) * 0.005;
            dirY -= NextRange(ref state, 0, 110) * 0.005;

            if (dirX > -0.5 && dirX < 0.5)
            {
                dirX = dirX < 0.0 ? -0.5 : 0.5;
            }

            if (dirX > 0.5)
            {
                dirX = 0.5;
            }
            else if (dirX < -0.5)
            {
                dirX = -0.5;
            }

            if (dirY > 0.5)
            {
                dirY = 0.5;
            }
            else if (dirY < -0.5)
            {
                dirY = -0.5;
            }
        }
    }

    private static void ClearTile(ref TileSnapshot tile)
    {
        if (tile.HasTile)
        {
            tile.HasTile = false;
            tile.TileType = 0;
            tile.FrameX = 0;
            tile.FrameY = 0;
        }
    }

    private static double NextUnit(ref uint state)
    {
        state = unchecked(state * 1664525u + 1013904223u);
        return (state >> 8) / 16777216.0;
    }

    private static int NextRange(ref uint state, int min, int max)
    {
        if (max <= min)
        {
            return min;
        }

        state = unchecked(state * 1664525u + 1013904223u);
        return min + (int)((state >> 8) % (uint)(max - min));
    }
}
