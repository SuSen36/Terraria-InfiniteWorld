using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 追踪哪些chunk坐标对应的数据已被修改（脏），需要在下次保存时写入磁盘。
/// </summary>
public sealed class DirtyChunkTracker
{
    private readonly HashSet<ChunkCoord> _dirtyChunks = [];

    /// <summary>当前所有脏chunk坐标的只读集合。</summary>
    public IReadOnlyCollection<ChunkCoord> DirtyChunks => _dirtyChunks;

    public void MarkDirty(ChunkCoord coord)
    {
        _dirtyChunks.Add(coord);
    }

    /// <summary>将指定坐标标记为已清洁（已保存）。</summary>
    public void MarkClean(ChunkCoord coord)
    {
        _dirtyChunks.Remove(coord);
    }

    public bool IsDirty(ChunkCoord coord)
    {
        return _dirtyChunks.Contains(coord);
    }

    public void Clear()
    {
        _dirtyChunks.Clear();
    }
}