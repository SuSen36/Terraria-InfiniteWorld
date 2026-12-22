using System;
using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>以 section 列为槽位的唯一共享投影。空槽没有对应的世界坐标。</summary>
public sealed class ActiveWindow
{
    private readonly long?[] _columns;
    private readonly Dictionary<long, int> _slots = new();
    private readonly long? _contiguousOrigin;

    public ActiveWindow(long originX, int width, int height, int chunkWidth)
        : this(CreateContiguousColumns(originX, width, chunkWidth), height, chunkWidth)
    {
    }

    public ActiveWindow(ReadOnlySpan<long?> globalColumns, int height, int chunkWidth)
    {
        if (height <= 0 || chunkWidth <= 0 || globalColumns.IsEmpty)
            throw new ArgumentOutOfRangeException(nameof(globalColumns), "Window dimensions must be positive.");

        Width = checked(globalColumns.Length * chunkWidth);
        Height = height;
        ChunkWidth = chunkWidth;
        _columns = globalColumns.ToArray();
        bool contiguous = true;
        for (int slot = 0; slot < _columns.Length; slot++)
        {
            if (_columns[slot] is not long column)
            {
                contiguous = false;
                continue;
            }

            long start = checked(column * chunkWidth);
            _ = checked(start + (chunkWidth - 1));
            if (!_slots.TryAdd(column, slot))
                throw new ArgumentException("A global column cannot occupy two slots.", nameof(globalColumns));
            if (slot > 0 && _columns[slot - 1] is long previous && (column == long.MinValue || previous != column - 1))
                throw new ArgumentException("Distant global regions require an unmapped slot between them.", nameof(globalColumns));
        }

        if (_slots.Count == 0)
            throw new ArgumentException("A layout needs at least one mapped column.", nameof(globalColumns));
        if (contiguous)
            _contiguousOrigin = checked(_columns[0].Value * chunkWidth);
    }

    private static long?[] CreateContiguousColumns(long originX, int width, int chunkWidth)
    {
        if (chunkWidth <= 0 || width <= 0 || width % chunkWidth != 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Window width must contain whole columns.");
        if (originX % chunkWidth != 0)
            throw new ArgumentException("Window origin must be chunk-aligned.", nameof(originX));

        long first = originX / chunkWidth;
        long?[] columns = new long?[width / chunkWidth];
        for (int slot = 0; slot < columns.Length; slot++)
            columns[slot] = checked(first + slot);
        return columns;
    }

    public int Width { get; }
    public int Height { get; }
    public int ChunkWidth { get; }
    public ReadOnlySpan<long?> Columns => _columns;
    public bool IsContiguous => _contiguousOrigin.HasValue;
    public long OriginX => _contiguousOrigin ?? throw new InvalidOperationException("A segmented window has no single origin.");
    public long RightExclusive => checked(OriginX + Width);

    public long ToGlobalX(int localX)
    {
        if (!ContainsLocal(localX, 0))
            throw new ArgumentOutOfRangeException(nameof(localX));
        return _columns[localX / ChunkWidth].Value * ChunkWidth + localX % ChunkWidth;
    }

    public int ToLocalX(long globalX)
    {
        if (!_slots.TryGetValue(ChunkGeometry.FloorDiv(globalX, ChunkWidth), out int slot))
            throw new ArgumentOutOfRangeException(nameof(globalX));
        return slot * ChunkWidth + ChunkGeometry.FloorMod(globalX, ChunkWidth);
    }

    internal bool ContainsGlobalRange(long left, long right)
    {
        bool mapped = left <= right && ContainsGlobal(left, 0) && ContainsGlobal(right, 0);
        if (mapped)
        {
            int localLeft = ToLocalX(left);
            int localRight = ToLocalX(right);
            mapped = TryGetLocalSegment(localLeft, out _, out int end) &&
                localRight >= localLeft && localRight < end;
        }
        return mapped;
    }

    // 整段的两端和坐标都不变时，该段内的在途操作仍指向原对象。合并或拆段必须重新交接。
    internal bool KeepsLocalSegment(ActiveWindow next, int localX)
    {
        bool stable = false;
        if (ChunkWidth == next.ChunkWidth && Height == next.Height &&
            TryGetLocalSegment(localX, out int start, out int end) &&
            next.TryGetLocalSegment(localX, out int nextStart, out int nextEnd))
        {
            // 构造器保证同一段内全局列连续且严格递增。
            stable = start == nextStart && end == nextEnd && ToGlobalX(start) == next.ToGlobalX(start);
        }
        return stable;
    }

    internal bool TryGetLocalSegment(int localX, out int start, out int end)
    {
        start = 0;
        end = Width;
        bool mapped = ContainsLocal(localX, 0);
        if (mapped && !IsContiguous)
        {
            int first = localX / ChunkWidth;
            int last = first;
            while (first > 0 && _columns[first - 1].HasValue)
                first--;
            while (last + 1 < _columns.Length && _columns[last + 1].HasValue)
                last++;
            start = first * ChunkWidth;
            end = (last + 1) * ChunkWidth;
        }
        return mapped;
    }

    public bool ContainsLocal(int localX, int localY)
    {
        return (uint)localX < Width && (uint)localY < Height && _columns[localX / ChunkWidth].HasValue;
    }

    public bool ContainsGlobal(long globalX, int tileY)
    {
        return (uint)tileY < Height && _slots.ContainsKey(ChunkGeometry.FloorDiv(globalX, ChunkWidth));
    }
}
