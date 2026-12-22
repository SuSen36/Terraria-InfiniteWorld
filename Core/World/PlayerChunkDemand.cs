using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>玩家附近的全局区块需求。与本地槽位无关，交叠区域按最近的需求源排序。</summary>
internal sealed class PlayerChunkDemand
{
    private readonly HashSet<ChunkCoord> _unique = new();
    private readonly List<ChunkCoord> _centers = new();
    private readonly List<ChunkCoord> _ordered = new();
    private readonly List<ChunkCoord> _offsets = new();
    private readonly long _firstColumn;
    private readonly long _lastColumn;
    private int _nextCenter;

    internal PlayerChunkDemand(ChunkGeometry geometry, int radius)
    {
        _firstColumn = long.MinValue / geometry.Width;
        _lastColumn = ChunkGeometry.FloorDiv(long.MaxValue - (geometry.Width - 1), geometry.Width);
        for (int x = -radius; x <= radius; x++)
        {
            for (int y = -radius; y <= radius; y++)
                _offsets.Add(new ChunkCoord(x, y));
        }
        _offsets.Sort(static (a, b) =>
        {
            int distance = (a.X * a.X + a.Y * a.Y).CompareTo(b.X * b.X + b.Y * b.Y);
            return distance != 0 ? distance : a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y);
        });
    }

    internal IReadOnlySet<ChunkCoord> Required => _unique;
    internal IReadOnlyList<ChunkCoord> Ordered => _ordered;

    internal void Refresh(List<ChunkCoord> sources, int rows)
    {
        _unique.Clear();
        _centers.Clear();
        _ordered.Clear();
        foreach (ChunkCoord source in sources)
        {
            if (source.X >= _firstColumn && source.X <= _lastColumn && (uint)source.Y < (uint)rows && _unique.Add(source))
                _centers.Add(source);
        }
        _unique.Clear();
        int count = _centers.Count;
        int start = count == 0 ? 0 : _nextCenter % count;
        _nextCenter = count == 0 ? 0 : start + 1;
        // 同一偏移先覆盖所有玩家，队列不足时下次从另一名玩家开始。
        foreach (ChunkCoord offset in _offsets)
        {
            for (int i = 0; i < count; i++)
            {
                ChunkCoord center = _centers[(start + i) % count];
                ChunkCoord coord = new(center.X + offset.X, center.Y + offset.Y);
                if (coord.X < _firstColumn || coord.X > _lastColumn || (uint)coord.Y >= (uint)rows)
                    continue;
                if (_unique.Add(coord))
                    _ordered.Add(coord);
            }
        }
    }
}
