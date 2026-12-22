using System;
using Terraria.ID;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

/// <summary>
/// 原版 <c>WorldGen.Mountinater</c> 的 chunk 版本。
///
/// 逐段对齐：
///   num  = rand(80,120) 初始半径，每步 num -= rand(0,4)；
///   num3 = rand(40,55) 步数；
///   起点 pos = (i, j + num3 / 2)，方向 dir = (rand(-10,11)*0.1, rand(-20,-10)*0.1)；
///   每步在 [pos ± num * 0.5] 内，对 hypot(dx,dy) &lt; num * rand(80,120) * 0.01 * 0.4 的空格填泥土；
///   随后 pos += dir，dir.X 受 rand(-10,11)*0.05 扰动并 clamp 到 ±0.5，
///   dir.Y clamp 到 [-1.5, -0.5]（始终向上）。
///
/// 每步的随机调用都在格子循环之外，因此按 chunk 裁剪遍历不会改变随机序列，
/// 同一次生成在任何 chunk 上重放结果一致。
/// </summary>
internal static class MountainChunk
{
    private const ushort FillTile = TileID.Dirt;

    public static void Run(ChunkGenContext ctx, long centerX, int groundY, int seed)
    {
        uint state = unchecked((uint)seed * 2654435761u + 0x85EBCA6Bu);
        if (state == 0u)
        {
            state = 0xC2B2AE35u;
        }

        double num = NextRange(ref state, 80, 120);
        double num3 = NextRange(ref state, 40, 55);
        double posX = centerX;
        double posY = groundY + num3 / 2.0;
        double dirX = NextRange(ref state, -10, 11) * 0.1;
        double dirY = NextRange(ref state, -20, -10) * 0.1;

        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;

        while (num > 0.0 && num3 > 0.0)
        {
            num -= NextRange(ref state, 0, 4);
            num3 -= 1.0;

            long minX = (long)Math.Floor(posX - num * 0.5);
            long maxX = (long)Math.Ceiling(posX + num * 0.5);
            int minY = (int)Math.Floor(posY - num * 0.5);
            int maxY = (int)Math.Ceiling(posY + num * 0.5);

            double radius = num * NextRange(ref state, 80, 120) * 0.01 * 0.4;
            double radiusSquared = radius * radius;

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

                    double dy = globalY - posY;
                    if (dx * dx + dy * dy >= radiusSquared)
                    {
                        continue;
                    }

                    int localY = globalY - ctx.ChunkStartY;
                    TileSnapshot tile = ctx.Chunk[localX, localY];
                    if (tile.HasTile)
                    {
                        continue;
                    }

                    tile.HasTile = true;
                    tile.TileType = FillTile;
                    tile.FrameX = 0;
                    tile.FrameY = 0;
                    ctx.Chunk[localX, localY] = tile;
                }
            }

            posX += dirX;
            posY += dirY;

            dirX += NextRange(ref state, -10, 11) * 0.05;
            if (dirX > 0.5)
            {
                dirX = 0.5;
            }
            else if (dirX < -0.5)
            {
                dirX = -0.5;
            }

            dirY += NextRange(ref state, -10, 11) * 0.05;
            if (dirY > -0.5)
            {
                dirY = -0.5;
            }
            else if (dirY < -1.5)
            {
                dirY = -1.5;
            }
        }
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
