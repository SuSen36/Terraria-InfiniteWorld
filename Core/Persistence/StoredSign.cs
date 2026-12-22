namespace TerrariaInfiniteWorld.Core.Persistence;

/// <summary>告示牌的区块快照，编辑时由原版 Sign 持有当前文本。</summary>
public readonly record struct StoredSign()
{
	public long GlobalX { get; init; }

	public int Y { get; init; }

	public string Text { get; init; } = string.Empty;
}