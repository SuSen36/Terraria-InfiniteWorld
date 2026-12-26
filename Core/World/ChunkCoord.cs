namespace TerrariaInfiniteWorld.Core.World;

/// <summary>chunk坐标：X为long（支持无限水平），Y为int。</summary>
public readonly record struct ChunkCoord(long X, int Y)
{
    public override string ToString() => $"{X}.{Y}";
}
