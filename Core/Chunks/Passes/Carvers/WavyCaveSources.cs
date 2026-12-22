using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.WavyCavesPass;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

internal sealed class WavyCaveSources : TrajectoryColumns<List<WaveSlice>>, IReadOnlyList<WaveSlice>
{
    internal const int SourceSalt = 0x574156;
    // 每层最多一次同深度的泥土→非泥土合帧。先覆盖能触及目标的杀格，再覆盖这些格重帧所读的前态。
    private const int FrameReach = 2 * FrameDepthLimit;
    private const int ReplayMargin = 2 * FrameReach + 1;
    internal const int InputColumns = (ReplayMargin + FrameReach + SourceWidth) / SourceWidth;
    private const int QueueRadius = (StepLimit - 1 + FrameReach + SourceWidth - 1) / SourceWidth;
    protected override (int Radius, int Id, int Salt) Domain =>
        ((StepLimit - 1 + ReplayMargin + SourceWidth - 1) / SourceWidth, ChunkGenerator.RegionalWavyCavesVersion, SourceSalt);

    private readonly List<WaveSlice>[] _slices;
    private readonly Lazy<Column>[] _columns;
    private readonly List<WaterHit>?[] _pending;
    private readonly Dictionary<(int X, int Y), int> _orders = new();
    private int _nextColumn, _nextSource;
    internal WaveEffects Effects { get; }

    private sealed record Column(ILookup<ChunkCoord, WaveEdit> Tiles, List<WaterHit> Water, HashSet<int> WetRows);

    internal WavyCaveSources(RegionalTerrain region) : base(region)
    {
        int count = region.Settings.Width / SourceWidth;
        _slices = new List<WaveSlice>[count];
        _columns = new Lazy<Column>[count];
        _pending = new List<WaterHit>?[count + 2 * QueueRadius];
        for (int i = 0; i < count; i++)
        {
            int owner = i;
            _slices[i] = new();
            _columns[i] = new(() =>
            {
                PrepareColumn(owner);
                List<WaterHit> water = new();
                ILookup<ChunkCoord, WaveEdit> tiles = Replay(Region, (owner * SourceWidth, _slices[owner], water));
                return new Column(tiles, water, water.Select(hit => hit.Y / ChunkGeometry.DefaultHeight).ToHashSet());
            });
        }
        Effects = new WaveEffects(new Lookup<WaveEdit>(count, i => _columns[i].Value.Tiles),
            new Lookup<(int X, int Y, bool Buffered, int Order)>(count, Water)
            {
                HasHits = key => _columns[(int)key.X].Value.WetRows.Contains(key.Y)
            });
    }

    protected override List<WaveSlice> GenerateSource(Source source) => Draw(Region, (source.Seed, source.Offset));

    protected override void Merge(int owner, List<WaveSlice> writes)
    {
        int left = owner * SourceWidth - ReplayMargin;
        int right = (owner + 1) * SourceWidth + ReplayMargin;
        foreach (WaveSlice slice in writes)
        {
            if (slice.X >= left && slice.X < right) _slices[owner].Add(slice);
        }
    }

    private ILookup<ChunkCoord, (int X, int Y, bool Buffered, int Order)> Water(int owner)
    {
        List<WaterHit> hits = _columns[owner].Value.Water;
        ChunkGeometry geometry = new();
        lock (_pending)
        {
            // 只有实际入队才需要前缀序号。按来源封口，等其能触及的最右列就绪后再分配连续队列槽。
            int last = hits.Count == 0 ? -1 : hits[^1].SourceX / SourceWidth + QueueRadius;
            int limit = ActiveLiquidLimit + BufferedLiquidLimit;
            while (_nextSource <= last && _orders.Count < limit)
            {
                while (_nextColumn <= _nextSource && _nextColumn < _columns.Length)
                {
                    foreach (WaterHit hit in _columns[_nextColumn].Value.Water)
                        (_pending[hit.SourceX / SourceWidth + QueueRadius] ??= new()).Add(hit);
                    _nextColumn++;
                }
                List<WaterHit>? bucket = _pending[_nextSource];
                _pending[_nextSource++] = null;
                if (bucket == null) continue;
                bucket.Sort(static (a, b) => (a.Step, a.Visit, a.X, a.Y).CompareTo((b.Step, b.Visit, b.X, b.Y)));
                foreach (WaterHit hit in bucket)
                {
                    if (_orders.Count == limit) break;
                    _orders.Add((hit.X, hit.Y), _orders.Count);
                }
            }
            return hits.Where(hit => _orders.ContainsKey((hit.X, hit.Y)))
                .Select(hit => (hit.X, hit.Y, Order: _orders[(hit.X, hit.Y)]))
                .ToLookup(hit => geometry.GetChunkCoord(hit.X, hit.Y), hit => (hit.X, hit.Y, hit.Order >= ActiveLiquidLimit, hit.Order));
        }
    }

    // SmoothWorld 只取实际归属的切片，不能让回放边带泄漏到区域索引。
    public int Count => Enumerable.Count(this);
    public WaveSlice this[int index] => Enumerable.ElementAt(this, index);
    public IEnumerator<WaveSlice> GetEnumerator()
    {
        for (int owner = 0; owner < _slices.Length; owner++)
        {
            PrepareColumn(owner);
            int left = owner * SourceWidth;
            foreach (WaveSlice slice in _slices[owner])
                if ((uint)(slice.X - left) < SourceWidth) yield return slice;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private sealed class Lookup<T> : ILookup<ChunkCoord, T>
    {
        private readonly Lazy<ILookup<ChunkCoord, T>>[] _groups;

        internal Predicate<ChunkCoord>? HasHits { get; init; }

        internal Lookup(int count, Func<int, ILookup<ChunkCoord, T>> load)
        {
            _groups = new Lazy<ILookup<ChunkCoord, T>>[count];
            for (int i = 0; i < count; i++)
            {
                int owner = i;
                _groups[i] = new(() => load(owner));
            }
        }

        public IEnumerable<T> this[ChunkCoord key] => (ulong)key.X < (ulong)_groups.Length && (HasHits == null || HasHits(key))
            ? _groups[(int)key.X].Value[key] : Array.Empty<T>();
        public int Count => Enumerable.Count(this);
        public bool Contains(ChunkCoord key) => this[key].Any();
        public IEnumerator<IGrouping<ChunkCoord, T>> GetEnumerator()
        {
            foreach (Lazy<ILookup<ChunkCoord, T>> column in _groups)
                foreach (IGrouping<ChunkCoord, T> group in column.Value) yield return group;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
