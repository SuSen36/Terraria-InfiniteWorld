using System;
using Terraria.ID;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

/// <summary>
/// 宝箱放置的公共实现。原版各处都用 `PlaceChest(x, y, forcedStyle)`：
/// 箱子是 2x2 多格物件，tile 21（Containers），frame 布局为
/// `FrameX = style*36 + dx*18`、`FrameY = dy*18`。
///
/// 这里的区别是：不写箱内物品（原版由 AddBuriedChest 在放置时就填战利品，
/// 区块版留给后续战利品阶段），并且要求 2x2 区域与下方托底都在本 chunk 内，
/// 避免跨 chunk 写出半截箱子。
/// </summary>
public static class ChestPlacementChunk
{
    public const int ChestWidth = 2;
    public const int ChestHeight = 2;

    /// <summary>箱子下方必须有实心托底，否则不成立。</summary>
    public static bool CanPlace(ChunkGenContext ctx, int localX, int localY)
    {
        if (localX < 0 || localX + ChestWidth > ctx.Geometry.Width)
        {
            return false;
        }

        if (localY < 0 || localY + ChestHeight > ctx.Geometry.Height)
        {
            return false;
        }

        for (int dx = 0; dx < ChestWidth; dx++)
        {
            for (int dy = 0; dy < ChestHeight; dy++)
            {
                if (ctx.Chunk[localX + dx, localY + dy].HasTile)
                {
                    return false;
                }
            }

            // 托底：箱子底下那一行必须实心。
            if (!ctx.Chunk[localX + dx, localY + ChestHeight].HasTile)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 写 2x2 箱子。调用前应先用 <see cref="CanPlace"/> 确认空间。
    /// </summary>
    public static void Place(ChunkGenContext ctx, int localX, int localY, int style)
    {
        for (int dx = 0; dx < ChestWidth; dx++)
        {
            for (int dy = 0; dy < ChestHeight; dy++)
            {
                int x = localX + dx;
                int y = localY + dy;
                if (x < 0 || x >= ctx.Geometry.Width || y < 0 || y >= ctx.Geometry.Height)
                {
                    continue;
                }

                TileSnapshot tile = ctx.Chunk[x, y];
                tile.HasTile = true;
                tile.TileType = TileID.Containers;
                tile.FrameX = (short)(style * 36 + dx * 18);
                tile.FrameY = (short)(dy * 18);
                tile.Slope = 0;
                tile.HalfBlock = false;
                tile.LiquidAmount = 0;
                ctx.Chunk[x, y] = tile;
            }
        }
    }

    /// <summary>
    /// 在 [searchTop, searchBottom] 内自上而下找第一处可放置的位置。
    /// 返回局部 Y；找不到返回 int.MinValue。
    /// </summary>
    public static int FindSlot(ChunkGenContext ctx, int localX, int searchTop, int searchBottom)
    {
        int limit = Math.Min(searchBottom, ctx.Geometry.Height - ChestHeight - 1);
        for (int localY = Math.Max(0, searchTop); localY <= limit; localY++)
        {
            if (CanPlace(ctx, localX, localY))
            {
                return localY;
            }
        }

        return int.MinValue;
    }

    /// <summary>
    /// 箱子样式：原版按深度/群系选样式，这里给出常用几档，调用方按需选择。
    /// </summary>
    public const int StyleUnderground = 1;
    public const int StyleCavern = 2;
    public const int StyleOcean = 15;
    public const int StyleIvy = 10;
}
