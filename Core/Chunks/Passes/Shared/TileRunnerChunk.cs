using System;
using Terraria.ID;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

/// <summary>
/// 原版 <c>WorldGen.TileRunner</c> 的 chunk 版本。
///
/// 逐行对齐的主循环：
///   半径 num = strength * (remaining / steps)，每步先算半径再 remaining -= 1；
///   遍历 [pos ± num * 0.5] 的矩形，对曼哈顿距离 &lt; strength * 0.5 * (1 ± 1.5%) 的格写入；
///   随后 pos += dir，dir 每步受 rand(-10..10) * 0.05 扰动并 clamp 到 ±1。
///
/// type 语义与原版一致：
///   type &gt;= 0  把格填成该 tile；
///   type == -1  把格挖空；
///   type == -2  挖空并按 waterLine / lavaLine 灌水或岩浆。
///
/// 与原版的差异与理由：
///   1. 原版用全局 genRand 顺序流，随机数按格消耗；按 chunk 裁剪遍历会让序列错位。
///      因此每个 runner 用独立 LCG 流（种子由调用方给出），遍历范围与 chunk 无关，
///      只在写入时裁到本 chunk——同一次 runner 在任何 chunk 上重放结果一致。
///   2. 跳过 type 专属分支（墙、特定 tile 的额外规则）。需要时由调用方另加。
/// </summary>
public static class TileRunnerChunk
{
    /// <summary>单步内允许写入的最大半径，用于防止异常参数导致巨量遍历。</summary>
    private const double MaxHalfExtent = 400.0;

    public static void Run(
        ChunkGenContext ctx,
        long centerX,
        int centerY,
        double strength,
        int steps,
        int type,
        int seed,
        bool addTile = false,
        bool overRide = true,
        double speedX = 0.0,
        double speedY = 0.0)
    {
        if (strength <= 0.0 || steps <= 0 || ctx.Geometry.Width <= 0)
        {
            return;
        }

        uint state = unchecked((uint)seed * 2654435761u + 0x9E3779B9u);
        if (state == 0u)
        {
            state = 0xA341316Cu;
        }

        bool fixedDirection = speedX != 0.0 || speedY != 0.0;
        bool carve = type < 0;
        bool flood = type == -2;
        ushort fillType = carve ? (ushort)0 : (ushort)type;

        double posX = centerX;
        double posY = centerY;
        double dirX = fixedDirection ? speedX : NextUnit(ref state) * 2.0 - 1.0;
        double dirY = fixedDirection ? speedY : NextUnit(ref state) * 2.0 - 1.0;

        double remaining = steps;
        double halfExtent = Math.Min(strength * 0.5, MaxHalfExtent);

        while (remaining > 0.0)
        {
            double radius = strength * (remaining / steps);
            remaining -= 1.0;

            long minX = (long)Math.Floor(posX - radius * 0.5);
            long maxX = (long)Math.Ceiling(posX + radius * 0.5);
            int minY = (int)Math.Floor(posY - radius * 0.5);
            int maxY = (int)Math.Ceiling(posY + radius * 0.5);

            long chunkStartX = ctx.ChunkStartX;
            long chunkEndX = chunkStartX + ctx.Geometry.Width;

            for (long globalX = minX; globalX <= maxX; globalX++)
            {
                for (int globalY = minY; globalY <= maxY; globalY++)
                {
                    // 随机数必须在写入判定之前按原版顺序消耗，否则同一次 runner 在不同 chunk 上
                    // 会得到不同的序列。
                    double jitter = 1.0 + NextRange(ref state, -10, 11) * 0.015;
                    double distance = Math.Abs(globalX - posX) + Math.Abs(globalY - posY);
                    if (distance >= halfExtent * jitter)
                    {
                        continue;
                    }

                    if (globalX < chunkStartX || globalX >= chunkEndX || !ctx.IsInChunkY(globalY))
                    {
                        continue;
                    }

                    int localX = (int)(globalX - chunkStartX);
                    int localY = globalY - ctx.ChunkStartY;
                    TileSnapshot tile = ctx.Chunk[localX, localY];

                    if (carve)
                    {
                        CarveCell(ctx, ref tile, globalY, flood);
                        ctx.Chunk[localX, localY] = tile;
                        continue;
                    }

                    if (!overRide && tile.HasTile)
                    {
                        continue;
                    }

                    // 原版 TileRunner 的 addTile 默认为 false：只改 type、不把格子激活。
                    // 因此在空气里撒石头/土/矿不会产生可见方块；只有 addTile=true 时才填实。
                    if (!addTile && !tile.HasTile)
                    {
                        continue;
                    }

                    if (tile.HasTile && !TileID.Sets.CanBeClearedDuringGeneration[tile.TileType])
                    {
                        continue;
                    }

                    tile.TileType = fillType;
                    tile.FrameX = 0;
                    tile.FrameY = 0;
                    if (addTile)
                    {
                        tile.HasTile = true;
                        tile.LiquidAmount = 0;
                    }

                    ctx.Chunk[localX, localY] = tile;
                }
            }

            if (!fixedDirection)
            {
                dirX += NextRange(ref state, -10, 11) * 0.05;
                if (dirX > 1.0)
                {
                    dirX = 1.0;
                }
                else if (dirX < -1.0)
                {
                    dirX = -1.0;
                }

                dirY += NextRange(ref state, -10, 11) * 0.05;
                if (dirY > 1.0)
                {
                    dirY = 1.0;
                }
                else if (dirY < -1.0)
                {
                    dirY = -1.0;
                }
            }

            posX += dirX;
            posY += dirY;
        }
    }

    /// <summary>
    /// 原版 type &lt; 0 分支：清空格子；type == -2 时按水位灌水或岩浆。
    /// 水位以上或岩浆线以下灌水，岩浆线以下为岩浆。
    /// </summary>
    private static void CarveCell(ChunkGenContext ctx, ref TileSnapshot tile, int globalY, bool flood)
    {
        if (flood && (globalY < ctx.WaterLine || globalY > ctx.LavaLine))
        {
            tile.LiquidAmount = byte.MaxValue;
            tile.LiquidType = (ushort)(globalY > ctx.LavaLine ? LiquidID.Lava : LiquidID.Water);
        }

        if (tile.HasTile)
        {
            tile.HasTile = false;
            tile.TileType = 0;
            tile.FrameX = 0;
            tile.FrameY = 0;
        }
    }

    /// <summary>LCG 推进并返回 [0,1) 的 double，用于方向初始扰动。</summary>
    private static double NextUnit(ref uint state)
    {
        state = unchecked(state * 1664525u + 1013904223u);
        return (state >> 8) / 16777216.0;
    }

    /// <summary>返回 [min, max) 的整数，对应原版 genRand.Next(min, max)。</summary>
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
