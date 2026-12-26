namespace TerrariaInfiniteWorld.Core.Persistence;

public readonly record struct StoredLiquid
{
	public long GlobalX { get; init; }

	public int Y { get; init; }

	// 仅初始建图投影使用，队列入档仍沿用既有格式。
	public int? InitialWaveOrder { get; init; }

	public int Kill { get; init; }

	public int Delay { get; init; }

	/// <summary>为true表示存储的图格进入活动窗口后被此记录唤醒。</summary>
	public bool Deferred { get; init; }
}

public readonly record struct StoredLiquidBuffer
{
	public long GlobalX { get; init; }

	public int Y { get; init; }

	// 仅初始建图投影使用，队列入档仍沿用既有格式。
	public int? InitialWaveOrder { get; init; }
}