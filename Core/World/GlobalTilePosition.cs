namespace TerrariaInfiniteWorld.Core.World;

/// <summary>全局图格坐标：X 为 long（无限水平），Y 为 int。</summary>
public readonly record struct GlobalTilePosition(long X, int Y);
