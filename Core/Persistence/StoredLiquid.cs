namespace TerrariaInfiniteWorld.Core.Persistence;

/// <summary>液体更新队列条目的持久化 DTO。</summary>
public readonly record struct StoredLiquid
{
	public long GlobalX { get; init; }

	public int Y { get; init; }

	// 仅初始建图投影使用，队列入档仍沿用既有格式。
	public int? InitialWaveOrder { get; init; }

	public int Kill { get; init; }

	public int Delay { get; init; }

	/// <summary>为 true 表示存储的图格进入活动窗口后被此记录唤醒。</summary>
	public bool Deferred { get; init; }
}

/// <summary>液体缓冲区条目的持久化 DTO。</summary>
public readonly record struct StoredLiquidBuffer
{
	public long GlobalX { get; init; }

	public int Y { get; init; }

	// 仅初始建图投影使用，队列入档仍沿用既有格式。
	public int? InitialWaveOrder { get; init; }
}