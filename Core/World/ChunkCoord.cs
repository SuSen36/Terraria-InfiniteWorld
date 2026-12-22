namespace TerrariaInfiniteWorld.Core.World;

/// <summary>chunk 坐标：X 为 long（支持无限水平），Y 为 int。</summary>
public readonly record struct ChunkCoord(long X, int Y)
{
    public override string ToString() => $"{X}.{Y}";
}
