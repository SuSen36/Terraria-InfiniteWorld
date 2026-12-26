namespace TerrariaInfiniteWorld.Core.World;

/// <summary>全局图格坐标：X为long（无限水平），Y为int。</summary>
public readonly record struct GlobalTilePosition(long X, int Y);
