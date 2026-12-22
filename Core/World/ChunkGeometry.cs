using System;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// chunk 几何工具类。定义 chunk 默认尺寸（200×150），
/// 提供全局坐标↔chunk 坐标的转换，以及 FloorDiv/FloorMod 负数安全运算。
/// </summary>
public sealed class ChunkGeometry
{
    /// <summary>默认 chunk 宽度（图格），与 Terraria 网络 section 对齐。</summary>
    public const int DefaultWidth = 200;
    /// <summary>默认 chunk 高度（图格）。</summary>
    public const int DefaultHeight = 150;

    public ChunkGeometry(int width = DefaultWidth, int height = DefaultHeight)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }

    public ChunkCoord GetChunkCoord(long globalTileX, int tileY)
    {
        return new ChunkCoord(FloorDiv(globalTileX, Width), FloorDiv(tileY, Height));
    }

    public int GetLocalX(long globalTileX)
    {
        return FloorMod(globalTileX, Width);
    }

    public int GetLocalY(int tileY)
    {
        return FloorMod(tileY, Height);
    }

    public long GetChunkStartX(ChunkCoord coord)
    {
        return coord.X * Width;
    }

    public int GetChunkStartY(ChunkCoord coord)
    {
        return checked(coord.Y * Height);
    }

    /// <summary>以玩家所在列为中心，计算完整窗口宽度的预加载列（两端都包含）。</summary>
    public GlobalRange GetPreloadColumns(long globalTileX, int windowWidth)
    {
        if (windowWidth <= 0 || windowWidth % Width != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(windowWidth));
        }

        int count = windowWidth / Width;
        long center = FloorDiv(globalTileX, Width);
        // 只有整列的每个 tile 均能表示为 long 时，才能交给生成器。
        long first = long.MinValue / Width;
        long last = FloorDiv(long.MaxValue - (Width - 1), Width);
        long start = Math.Clamp(center, first + count / 2, last - (count - 1 - count / 2)) - count / 2;
        return new GlobalRange(start, start + (count - 1));
    }

    public static long FloorDiv(long value, int divisor)
    {
        long quotient = value / divisor;
        long remainder = value % divisor;
        return remainder < 0 ? quotient - 1 : quotient;
    }

    public static int FloorDiv(int value, int divisor)
    {
        int quotient = value / divisor;
        int remainder = value % divisor;
        return remainder < 0 ? quotient - 1 : quotient;
    }

    public static int FloorMod(long value, int divisor)
    {
        long result = value % divisor;
        return (int)(result < 0 ? result + divisor : result);
    }

    public static int FloorMod(int value, int divisor)
    {
        int result = value % divisor;
        return result < 0 ? result + divisor : result;
    }
}
