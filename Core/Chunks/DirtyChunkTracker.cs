using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 追踪哪些 chunk 坐标对应的数据已被修改（脏），需要在下次保存时写入磁盘。
/// </summary>
public sealed class DirtyChunkTracker
{
    private readonly HashSet<ChunkCoord> _dirtyChunks = [];

    /// <summary>当前所有脏 chunk 坐标的只读集合。</summary>
    public IReadOnlyCollection<ChunkCoord> DirtyChunks => _dirtyChunks;

    /// <summary>将指定坐标标记为脏。</summary>
    public void MarkDirty(ChunkCoord coord)
    {
        _dirtyChunks.Add(coord);
    }

    /// <summary>将指定坐标标记为已清洁（已保存）。</summary>
    public void MarkClean(ChunkCoord coord)
    {
        _dirtyChunks.Remove(coord);
    }

    /// <summary>检查指定坐标是否为脏。</summary>
    public bool IsDirty(ChunkCoord coord)
    {
        return _dirtyChunks.Contains(coord);
    }

    public void Clear()
    {
        _dirtyChunks.Clear();
    }
}