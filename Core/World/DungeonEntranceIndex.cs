using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>当前世界已知的区域地牢入口。每个区域只保存一个全局图格坐标。</summary>
public sealed class DungeonEntranceIndex
{
	private readonly int _regionWidth;
	private readonly int _worldHeight;
	private readonly ConcurrentDictionary<long, GlobalTilePosition> _entrances = new();

	public DungeonEntranceIndex(int regionWidth, int worldHeight)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(regionWidth);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(worldHeight);
		_regionWidth = regionWidth;
		_worldHeight = worldHeight;
	}

	/// <summary>用任意全局 X 查询所在区域已发布的入口。可在生成期间从游戏线程调用。</summary>
	public bool TryGet(long globalX, out GlobalTilePosition entrance) =>
		_entrances.TryGetValue(ChunkGeometry.FloorDiv(globalX, _regionWidth), out entrance);

	/// <summary>取得独立的保存快照，按全局 X 排序。</summary>
	public GlobalTilePosition[] Snapshot()
	{
		KeyValuePair<long, GlobalTilePosition>[] entries = _entrances.ToArray();
		GlobalTilePosition[] snapshot = new GlobalTilePosition[entries.Length];
		for (int i = 0; i < entries.Length; i++)
			snapshot[i] = entries[i].Value;
		Array.Sort(snapshot, static (left, right) => left.X.CompareTo(right.X));
		return snapshot;
	}

	/// <summary>从当前世界存档导入已确认的入口。重复导入同一坐标成功，冲突或越界返回 false。</summary>
	public bool Restore(GlobalTilePosition entrance) =>
		entrance.Y > 0 && entrance.Y < _worldHeight &&
		_entrances.GetOrAdd(ChunkGeometry.FloorDiv(entrance.X, _regionWidth), entrance) == entrance;

	internal GlobalTilePosition Publish(GlobalTilePosition entrance) =>
		_entrances.GetOrAdd(ChunkGeometry.FloorDiv(entrance.X, _regionWidth), entrance);
}
