using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Threading;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

// 来源按全局块列派生，写入按目标块列裁剪。相交来源的合并顺序与请求顺序无关。
internal abstract class TrajectoryColumns<T> where T : class
{
    protected const int SourceWidth = ChunkGeometry.DefaultWidth;
    protected readonly record struct Source(int Offset, int Width, int Seed, int SurfaceLow, int SurfaceHigh, int RockLow, int RockHigh);
    private readonly Dictionary<int, T> _sources = new();
    private readonly bool[] _ready;
    private readonly int _first, _end;
    protected abstract (int Radius, int Id, int Salt) Domain { get; }
    protected abstract T GenerateSource(Source source);
    protected abstract void Merge(int owner, T writes);
    protected virtual Action<(int Left, int Right)>? OnReady => null;
    internal RegionalTerrain Region { get; }

    protected TrajectoryColumns(RegionalTerrain region)
    {
        Region = region;
        int width = region.Settings.Width;
        Int128 origin = (Int128)region.RegionIndex * width;
        _first = (int)Int128.Max(0, (Int128)long.MinValue - origin);
        _end = (int)Int128.Min(width, (Int128)long.MaxValue - origin + 1);
        _ready = new bool[(width + SourceWidth - 1) / SourceWidth];
    }

    protected (int Start, int End) OwnedColumns(Source source) => (_first - source.Offset, _end - source.Offset);

    protected void PrepareColumn(int owner)
    {
        if (!Volatile.Read(ref _ready[owner]))
        {
            lock (_sources)
            {
                if (!_ready[owner])
                {
                    (int radius, int id, int salt) = Domain;
                    for (int index = owner - radius; index <= owner + radius; index++)
                    {
                        if (!_sources.TryGetValue(index, out T? writes))
                        {
                            int offset = index * SourceWidth;
                            Int128 start = (Int128)Region.RegionIndex * Region.Settings.Width + offset;
                            if (start < long.MinValue || start + SourceWidth - 1 > long.MaxValue) continue;
                            ChunkRandomState state = new(Region.Settings.Seed, ChunkGeometry.FloorDiv((long)start, SourceWidth));
                            writes = GenerateSource(SampleSource(((long)start, offset), state.HashRange(id, salt, 0, int.MaxValue)));
                            _sources.Add(index, writes);
                        }
                        Merge(owner, writes);
                    }
                    OnReady?.Invoke((owner * SourceWidth, (owner + 1) * SourceWidth));
                    Volatile.Write(ref _ready[owner], true);
                }
            }
        }
    }

    private Source SampleSource((long Start, int Offset) column, int seed)
    {
        long center = column.Start + SourceWidth / 2;
        double surfaceLow = double.MaxValue, surfaceHigh = double.MinValue;
        double rockLow = double.MaxValue, rockHigh = double.MinValue;
        for (int delta = -SourceWidth; delta <= SourceWidth; delta += SourceWidth)
        {
            long x = (long)Int128.Clamp((Int128)center + delta, long.MinValue, long.MaxValue);
            (double surface, double rock) = Region.Profile.SampleContinuousLayers(x);
            surfaceLow = Math.Min(surfaceLow, surface);
            surfaceHigh = Math.Max(surfaceHigh, surface);
            rockLow = Math.Min(rockLow, rock);
            rockHigh = Math.Max(rockHigh, rock);
        }
        return new Source(column.Offset, SourceWidth, seed, (int)surfaceLow, (int)surfaceHigh, (int)rockLow, (int)rockHigh);
    }
}

internal sealed class RegionalTileRunner(TerrainRegionSettings settings, Random random, Action<int, int, bool>? carve = null, SandPatchesPass.SandPatchPlan? sand = null, bool continuousEdge = false)
{
    // 有种子Random的减法序列：拿到连续55个结果后，后续结果由间距55和34的两项唯一确定。
    // 沙团按步复制游标。洞穴在接缝另一侧仅推进确定不会产生写入的半径抽样。
    internal sealed class TrajectoryRandom : Random
    {
        private const int Period = 55, Lag = 34;
        private int[] _words = new int[Period];
        private int _index;

        internal TrajectoryRandom(int seed) : base(0)
        {
            Random source = new(seed);
            for (int i = 0; i < Period; i++) _words[i] = source.Next();
        }

        internal TrajectoryRandom Copy()
        {
            TrajectoryRandom copy = (TrajectoryRandom)MemberwiseClone();
            copy._words = (int[])_words.Clone();
            return copy;
        }

        internal void Advance(int count)
        {
            _index += count;
            while (_index >= Period)
            {
                // 前34项读取偏移21的旧值，后21项必须读取已更新的前缀。
                int i = 0;
                if (Vector256.IsHardwareAccelerated)
                {
                    ref int start = ref _words[0];
                    for (; i <= Lag - Vector256<int>.Count; i += Vector256<int>.Count)
                    {
                        Vector256<int> delta = Vector256.LoadUnsafe(ref start, (nuint)i) - Vector256.LoadUnsafe(ref start, (nuint)(i + Period - Lag));
                        (delta + ((delta >> 31) & Vector256.Create(int.MaxValue))).StoreUnsafe(ref start, (nuint)i);
                    }
                }
                for (; i < Lag; i++)
                {
                    int value = _words[i] - _words[i + Period - Lag];
                    _words[i] = value + ((value >> 31) & int.MaxValue);
                }
                if (Vector256.IsHardwareAccelerated)
                {
                    ref int start = ref _words[0];
                    for (; i <= Period - Vector256<int>.Count; i += Vector256<int>.Count)
                    {
                        Vector256<int> delta = Vector256.LoadUnsafe(ref start, (nuint)i) - Vector256.LoadUnsafe(ref start, (nuint)(i - Lag));
                        (delta + ((delta >> 31) & Vector256.Create(int.MaxValue))).StoreUnsafe(ref start, (nuint)i);
                    }
                }
                for (; i < Period; i++)
                {
                    int value = _words[i] - _words[i - Lag];
                    _words[i] = value + ((value >> 31) & int.MaxValue);
                }
                _index -= Period;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override double NextDouble()
        {
            int value = _words[_index];
            if (++_index == Period) Advance(0);
            return value * (1.0 / int.MaxValue);
        }

        public override int Next(int maxValue) => Next(0, maxValue);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override int Next(int minValue, int maxValue)
        {
            int value = _words[_index];
            if (++_index == Period) Advance(0);
            return minValue + (int)(value * (1.0 / int.MaxValue) * (maxValue - minValue));
        }
    }

    internal const int JitterCount = 21;
    private const int MaxCachedStrength = 30;
    private static readonly double[] JitterFactors = new double[JitterCount];
    internal static ReadOnlySpan<double> RadiusFactors => JitterFactors;
    private static readonly double[] RadiusTable = new double[MaxCachedStrength * JitterCount];
    private HashSet<(int X, int Y)>? _touched;
    internal HashSet<(int X, int Y)> Touched => _touched ??= new();

    static RegionalTileRunner()
    {
        for (int jitter = -10; jitter <= 10; jitter++)
            JitterFactors[jitter + 10] = 1.0 + jitter * 0.015;
        // 小洞、岩层洞穴、灰烬柱和丛林墙斑反复使用相同的整数强度。
        for (int strength = 1; strength <= MaxCachedStrength; strength++)
        {
            int offset = (strength - 1) * JitterCount;
            for (int i = 0; i < JitterCount; i++)
                RadiusTable[offset + i] = strength * 0.5 * JitterFactors[i];
        }
    }

    internal static ReadOnlySpan<double> RadiusLimits(double strength, Span<double> scratch)
    {
        // 特殊种子调整后的强度可能带小数，不取整或改写浮点乘法顺序。
        ReadOnlySpan<double> limits;
        if (strength >= 1 && strength <= MaxCachedStrength && strength == (int)strength)
            limits = RadiusTable.AsSpan(((int)strength - 1) * JitterCount, JitterCount);
        else
        {
            double radius = strength * 0.5;
            for (int i = 0; i < JitterCount; i++)
                scratch[i] = radius * JitterFactors[i];
            limits = scratch;
        }
        return limits;
    }

    // 灰烬柱的水平漂移可累积千步。每次笔刷有独立的读带，不能用命中格为自己授予读取权。
    internal Action<int>? SelectBrushColumn { get; init; }
    internal (int Start, int End)? OwnedColumns { get; set; }

    internal void Run((int X, int Y) origin, (double Strength, int Steps, double SpeedX, double SpeedY) path, bool noYChange = false, bool mud = false, bool ash = false)
    {
        Random rng = random;
        TrajectoryRandom? trajectory = rng as TrajectoryRandom;
        Action<int, int, bool>? onHit = carve;
        bool drunk = settings.Drunk;
        int maxX = settings.Width - 1, maxY = settings.Height - 1;
        int minY = ash && drunk ? Math.Max(1, settings.Height - 300) : 1;
        double strength = path.Strength;
        int steps = path.Steps;
        if (drunk)
        {
            strength *= 1.0 + rng.Next(-80, 81) * 0.01;
            steps = (int)(steps * (1.0 + rng.Next(-80, 81) * 0.01));
        }
        else if (settings.Remix) strength *= 1.0 + rng.Next(-50, 51) * 0.01;
        else if (settings.Good && !ash)
        {
            strength *= 1.0 + rng.Next(-80, 81) * 0.015;
            steps += rng.Next(3);
        }
        double cx = origin.X, cy = origin.Y;
        double vx = rng.Next(-10, 11) * 0.1, vy = rng.Next(-10, 11) * 0.1;
        // 母本先采样速度，再覆盖传入的速度。
        if (path.SpeedX != 0 || path.SpeedY != 0) (vx, vy) = (path.SpeedX, path.SpeedY);
        bool lava = settings.Good && rng.Next(4) == 0;
        ReadOnlySpan<double> limits = sand == null && strength > 0 && steps > 0
            ? RadiusLimits(strength, stackalloc double[JitterCount]) : default;
        int remaining = steps;
        bool ashPillar = ash && noYChange && trajectory != null && !drunk && vy > 0 && strength <= 50;
        double previousX = 0, previousY = 0;
        int previousLeft = 0, previousRight = 0, previousTop = 0, previousBottom = 0;
        while (strength > 0 && remaining > 0)
        {
            if (drunk && rng.Next(30) == 0)
            {
                cx += rng.Next(-100, 101) * 0.05;
                cy += rng.Next(-100, 101) * 0.05;
            }
            double size = strength * ((double)remaining / steps);
            double halfSize = size * 0.5;
            remaining--;
            // 普通灰烬柱竖直向下且半径只会缩小。越过底边后只剩每步一次水平速度抽样。
            if (ash && noYChange && !drunk && vy > 0 && strength <= 50 && cy - halfSize >= maxY)
            {
                if (trajectory != null) trajectory.Advance(remaining + 1);
                else for (int step = 0; step <= remaining; step++) rng.Next(-10, 11);
                break;
            }
            int left = continuousEdge ? (int)Math.Floor(cx - halfSize) : Math.Max(1, (int)(cx - halfSize));
            int right = continuousEdge ? (int)Math.Floor(cx + halfSize) : Math.Min(maxX, (int)(cx + halfSize));
            // 酒醉世界的灰烬在此高度以上直接跳过，连逐格半径抽样也不消耗。
            int top = Math.Max(minY, (int)(cy - halfSize));
            int bottom = Math.Min(maxY, (int)(cy + halfSize));
            if (sand != null)
            {
                sand.Record((left, top, right, bottom), (cx, cy, strength));
            }
            else if (top < bottom && left < right)
            {
                SelectBrushColumn?.Invoke(left + (right - left) / 2);
                // 接缝轨迹两侧共享同一条流。裁掉不属于本区的列，保留每步速度抽样前的完整消耗量。
                int tail = 0;
                if (OwnedColumns is (int start, int end) && rng is TrajectoryRandom cursor)
                {
                    int first = Math.Clamp(start, left, right);
                    int stop = Math.Clamp(end, first, right);
                    if (first > left) cursor.Advance((first - left) * (bottom - top));
                    tail = (right - stop) * (bottom - top);
                    left = first;
                    right = stop;
                }
                for (int col = left; col < right; col++)
                {
                    if (lava && !continuousEdge && (col < RegionalTerrain.BeachDistance + 50 || col >= settings.Width - RegionalTerrain.BeachDistance - 50)) lava = false;
                    double distanceX = Math.Abs(col - cx);
                    // 同一灰烬柱的写入幂等且不抽样。只略过前一步最小菱形严格内部，边缘仍逐格判定。
                    int stop = bottom, resume = bottom;
                    if (ashPillar && col >= previousLeft && col < previousRight)
                    {
                        double inner = limits[0] - Math.Abs(col - previousX);
                        int from = Math.Max(Math.Max(top, previousTop), (int)(previousY - inner) + 1);
                        int to = Math.Min(Math.Min(bottom, previousBottom), (int)(previousY + inner));
                        if (from < to) (stop, resume) = (from, to);
                    }
                    int row = top;
                    while (row < bottom)
                    {
                        for (; row < stop; row++)
                        {
                            // 回调可能消费同一条流，不能预取下一行的扰动。
                            int jitter = trajectory != null ? trajectory.Next(JitterCount) : rng.Next(-10, 11) + 10;
                            if (distanceX + Math.Abs(row - cy) >= limits[jitter]) continue;
                            if (onHit != null) onHit(col, row, lava);
                            else Touched.Add((col, row));
                        }
                        if (row == bottom) break;
                        trajectory!.Advance(resume - row);
                        row = resume;
                        stop = bottom;
                    }
                }
                if (ashPillar)
                {
                    (previousX, previousY) = (cx, cy);
                    (previousLeft, previousRight, previousTop, previousBottom) = (left, right, top, bottom);
                }
                if (tail != 0) ((TrajectoryRandom)rng).Advance(tail);
            }
            else if (lava && !continuousEdge && left < right && (left < RegionalTerrain.BeachDistance + 50 || right > settings.Width - RegionalTerrain.BeachDistance - 50))
            {
                lava = false;
            }
            cx += vx;
            cy += vy;
            if (!drunk || rng.Next(3) != 0)
            {
                for (int threshold = 50; size > threshold; threshold += 50)
                {
                    cx += vx;
                    cy += vy;
                    remaining--;
                    vy += rng.Next(-10, 11) * 0.05;
                    vx += rng.Next(-10, 11) * 0.05;
                }
            }
            vx += rng.Next(-10, 11) * 0.05;
            if (drunk) vx += rng.Next(-10, 11) * 0.25;
            vx = Math.Clamp(vx, -1.0, 1.0);
            if (!noYChange) vy = Math.Clamp(vy + rng.Next(-10, 11) * 0.05, -1.0, 1.0);
            else if (!mud && size < 3.0) vy = Math.Clamp(vy, -1.0, 1.0);
        }
    }
}
