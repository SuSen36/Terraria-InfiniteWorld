using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 异步区块生成泵。
///
/// 模型：请求 → 优先级队列 → 线程池按区域并行生成
///       → 完成队列 → 主线程按帧预算提交。
///
/// 线程边界（已对现有管线核实）：
///   1. 所有 Pass 只读写 ChunkData，不触碰 Main.tile，因此生成可以离开主线程；
///   2. Pass 读取的 Terraria 全局（Main.tileSolid / Main.tileStone / WorldGen.*WorldGen）
///      都是只读表；
///   3. 每个生成器独占可变缓存。同一区域的请求串行，未声明隔离方式的生成器只使用一个槽；
///   4. 写 Main.tile（ApplyChunk）、SectionTileFrame、VanillaPersistenceAdapter 一律留在主线程。
///
/// 调用方只需要：主线程每 tick 调一次 <see cref="Pump"/>，回调里做 ApplyChunk。
/// </summary>
public sealed class AsyncChunkGenerationPump : IDisposable
{
    private readonly struct PendingRequest
    {
        public readonly ChunkCoord Coord;
        public readonly ChunkGenPriority Priority;
        public readonly long Sequence;
        public readonly long QueuedTimestamp;

        public PendingRequest(ChunkCoord coord, ChunkGenPriority priority, long sequence, long queuedTimestamp)
        {
            Coord = coord;
            Priority = priority;
            Sequence = sequence;
            QueuedTimestamp = queuedTimestamp;
        }
    }

    private readonly IChunkGeneratorPreloader? _preloader;
    private readonly ChunkGeometry _geometry;
    private readonly ChunkPumpSettings _settings;

    // 临时预算（8400×1800 双邪恶实测）。整区首次生成移除后，撤掉按区域估算的并发限制，并复核空闲回收阈值。
    private const long ColdRegionBudgetBytes = 1536L * 1024 * 1024;

    private sealed class Worker(IChunkGenerator generator)
    {
        internal readonly IChunkGenerator Generator = generator;
        internal readonly HashSet<long> Published = new();
        internal long? Region;
        internal bool Busy;
        internal bool Cold;
    }

    private readonly Worker[] _workers;
    private readonly int _regionWidth;
    private bool _generatingNow;
    private const long IdleTrimDelayMs = 60_000;
    private long _nextTrimCheck;
    private long? _lastGeneratedRegion;

    private readonly object _sync = new();
    private readonly List<PendingRequest> _pending = new();
    private readonly HashSet<ChunkCoord> _queued = new();
    private readonly HashSet<ChunkCoord> _prepared = new();
    private readonly List<ChunkData> _completed = new();

    private int _epoch;
    private int _inFlight;
    private long _sequence;
    private long _generatedTotal;
    private long _appliedTotal;
    private long _droppedStale;
    private long _discardedByConsumer;
    private double _averageGenerationMs;
    private const long FailureRetryDelayMs = 5_000;
    private readonly Dictionary<ChunkCoord, (long Until, string Type)> _retryAfter = new();
    private (long Count, ChunkCoord Coord, Exception? Error) _failures;
    private volatile bool _failuresChanged;
    private bool _disposed;

    public AsyncChunkGenerationPump(
        IChunkGenerator generator,
        ChunkGeometry geometry,
        ChunkPumpSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(generator);
        _geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
        _settings = settings ?? ChunkPumpSettings.Default;
        if (_settings.MaxConcurrency < 1 || _settings.MaxCompletedResults < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "MaxConcurrency and MaxCompletedResults must be >= 1");
        }

        _preloader = generator as IChunkGeneratorPreloader;
        int count = generator is ChunkGenerator ? _settings.MaxConcurrency : 1;
        _workers = new Worker[count];
        _workers[0] = new Worker(generator);
        if (generator is ChunkGenerator terrain)
        {
            _regionWidth = terrain.Profile.Regions!.Width;
            terrain.Profile.CopyPublishedRegions(_workers[0].Published);
            for (int i = 1; i < count; i++)
                _workers[i] = new Worker(new ChunkGenerator(terrain));
        }
    }

    internal void UpdateRegionCenter(ActiveWindow window)
    {
        // 复合窗口的中点可能是空槽，取距中点最近的有效槽，不跨 gap 推算全局坐标。
        int middle = window.Width / 2;
        int nearest = -1;
        int distance = int.MaxValue;
        for (int left = 0; left < window.Width; left += window.ChunkWidth)
        {
            if (!window.ContainsLocal(left, 0)) continue;
            int x = Math.Clamp(middle, left, left + window.ChunkWidth - 1);
            int delta = Math.Abs(x - middle);
            if (delta >= distance) continue;
            nearest = x;
            distance = delta;
            if (delta == 0) break;
        }
        if (_regionWidth > 0)
        {
            long center = ChunkGeometry.FloorDiv(window.ToGlobalX(nearest), _regionWidth);
            foreach (Worker worker in _workers)
            {
                if (worker.Generator is ChunkGenerator terrain)
                    Volatile.Write(ref terrain.Profile.CacheCenterRegion, center);
            }
        }
    }

    /// <summary>后台最近一次生成抛出的异常（用于日志，不打断主流程）。</summary>
    public Exception? LastError
    {
        get { lock (_sync) { return _failures.Error; } }
    }

    // 在 _sync 内记录。只有仍有需求的坐标才会再入队，不替玩家产生新的请求。
    private void RecordFailure(ChunkCoord coord, Exception error)
    {
        _retryAfter[coord] = (Environment.TickCount64 + FailureRetryDelayMs, error.GetType().Name);
        _failures = (_failures.Count + 1, coord, error);
        _failuresChanged = true;
    }

    // 主线程在故障集合变化或定期汇总时同步坐标和类型。失效请求不再阻塞玩家，但异常仍须落日志。
    internal (long Count, ChunkCoord Coord, Exception? Error) TakeFailures(Dictionary<ChunkCoord, string> active, bool interval)
    {
        (long Count, ChunkCoord Coord, Exception? Error) report = default;
        if (_failuresChanged || interval)
        {
            lock (_sync)
            {
                if (interval || active.Count == 0)
                {
                    report = _failures;
                    _failures.Count = 0;
                }
                // 保留已重新排队或正在重试的故障；无人再请求的旧预取不能影响后续提示。
                long now = Environment.TickCount64;
                active.Clear();
                foreach ((ChunkCoord coord, (long until, string type)) in _retryAfter)
                {
                    if (until <= now && !_queued.Contains(coord))
                        _retryAfter.Remove(coord);
                    else
                        active[coord] = type;
                }
                _failuresChanged = false;
            }
        }
        return report;
    }

    // 光照只需调度提示，避免绘制线程等待生成锁。
    internal bool HasGenerationInFlight => Volatile.Read(ref _inFlight) > 0;

    /// <summary>是否还有待处理、在途或已完成未提交的工作。</summary>
    public bool HasWork
    {
        get { lock (_sync) { return _pending.Count > 0 || _completed.Count > 0 || _inFlight > 0; } }
    }

    // 只回收尚未开始的玩家预取。升为预测或可见的请求、在途任务和已完成快照归原管线处理。
    internal int ReconcileBackground(IReadOnlySet<ChunkCoord> required, IReadOnlySet<ChunkCoord> entering)
    {
        int capacity;
        lock (_sync)
        {
            int retained = 0;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                PendingRequest request = _pending[i];
                if (request.Priority != ChunkGenPriority.Background)
                    break;
                if (required.Contains(request.Coord) || entering.Contains(request.Coord))
                {
                    retained++;
                    continue;
                }
                _pending.RemoveAt(i);
                _queued.Remove(request.Coord);
            }
            capacity = Math.Min(_settings.MaxQueued - _pending.Count, _settings.MaxQueuedBackground - retained);
        }
        return capacity;
    }

    /// <summary>请求生成一个 chunk。已排队或在途时重复请求只做优先级提升。</summary>
    /// <returns>true 表示新入队；false 表示已存在被合并，或因队列上限被拒绝。</returns>
    public bool Request(ChunkCoord coord, ChunkGenPriority priority, int streamKey = -1)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return false;
            }

            if (_queued.Contains(coord))
            {
                if (priority != ChunkGenPriority.Background)
                    UpgradePriority(coord, priority);
                return false;
            }

            if (_pending.Count >= _settings.MaxQueued)
            {
                // 同级按入队顺序推进，重试不得替换另一处远区已经排好的任务。
                if (_pending.Count == 0 || priority >= _pending[^1].Priority)
                    return false;
                _queued.Remove(_pending[^1].Coord);
                _pending.RemoveAt(_pending.Count - 1);
            }

            if (priority == ChunkGenPriority.Background &&
                CountPending(ChunkGenPriority.Background) >= _settings.MaxQueuedBackground)
            {
                return false;
            }

            _queued.Add(coord);
            InsertSorted(new PendingRequest(coord, priority, ++_sequence, Stopwatch.GetTimestamp()));
            return true;
        }
    }

    /// <summary>批量请求。已存在的坐标只提升优先级。</summary>
    public int RequestMany(IReadOnlyCollection<ChunkCoord> coords, ChunkGenPriority priority, int streamKey = -1)
    {
        if (coords == null || coords.Count == 0)
        {
            return 0;
        }

        int added = 0;
        foreach (ChunkCoord coord in coords)
        {
            if (Request(coord, priority, streamKey))
            {
                added++;
            }
        }

        return added;
    }

    internal IReadOnlyList<ChunkData> CompletedSnapshot
    {
        get { lock (_sync) { return _completed.ToArray(); } }
    }

    /// <summary>
    /// 主线程每帧按预算提交区块并补充后台任务。窗口切换时可排空已完成结果且不启动新任务。
    /// </summary>
    /// <param name="apply">主线程应用回调，返回 false 表示结果已失效。</param>
    /// <param name="drain">提交所有已完成结果，忽略帧预算。</param>
    /// <returns>本次实际提交的 chunk 数。</returns>
    public int Pump(Func<ChunkData, bool>? apply = null, bool drain = false)
    {
        int applied = 0;
        long frameStart = Stopwatch.GetTimestamp();

        while (drain || applied == 0 ||
            (applied < _settings.MaxCommitsPerFrame && ElapsedMs(frameStart) < _settings.AdditionalCommitBudgetMs))
        {
            ChunkData chunk;
            lock (_sync)
            {
                if (_completed.Count == 0)
                {
                    break;
                }

                chunk = _completed[0];
            }

            bool consumed = apply == null || apply(chunk);
            lock (_sync)
            {
                if (_completed.Remove(chunk))
                {
                    _queued.Remove(chunk.Coord);
                }
            }

            if (consumed)
            {
                applied++;
                Interlocked.Increment(ref _appliedTotal);
            }
            else
            {
                Interlocked.Increment(ref _discardedByConsumer);
            }

            if (!drain && ElapsedMs(frameStart) >= _settings.FrameBudgetMs)
            {
                break;
            }
        }

        if (!drain)
        {
            StartWorkers();
        }
        return applied;
    }

    /// <summary>
    /// 主线程立即取得指定 chunk。复用已完成的结果，或接管仍在排队的请求。
    /// </summary>
    public ChunkData GenerateNow(ChunkCoord coord)
    {
        ChunkData? chunk = null;
        Worker owner = _workers[0];
        int epoch;
        lock (_sync)
        {
            while (_inFlight > 0 && !_disposed)
            {
                Monitor.Wait(_sync);
            }

            ObjectDisposedException.ThrowIf(_disposed, this);
            epoch = _epoch;
            int completedIndex = _completed.FindIndex(result => result.Coord == coord);
            if (completedIndex >= 0)
            {
                chunk = _completed[completedIndex];
                _completed.RemoveAt(completedIndex);
                _queued.Remove(coord);
            }
            else
            {
                int pendingIndex = _pending.FindIndex(request => request.Coord == coord);
                if (pendingIndex >= 0)
                {
                    _pending.RemoveAt(pendingIndex);
                }

                _queued.Add(coord);
                if (_workers.Length > 1)
                {
                    long region = ChunkGeometry.FloorDiv(_geometry.GetChunkStartX(coord), _regionWidth);
                    owner = SelectWorker(region, 1) ?? _workers[0];
                }
                _generatingNow = true;
                _inFlight++;
            }
        }

        if (chunk == null)
        {
            try
            {
                PrepareIfNeeded(coord);
                chunk = owner.Generator.Generate(coord, _geometry);
                Interlocked.Increment(ref _generatedTotal);
            }
            finally
            {
                lock (_sync)
                {
                    if (epoch == _epoch)
                    {
                        _queued.Remove(coord);
                        if (chunk != null && _retryAfter.Remove(coord)) _failuresChanged = true;
                    }
                    if (owner.Generator is ChunkGenerator terrain)
                    {
                        terrain.Profile.CopyPublishedRegions(owner.Published);
                        if (chunk != null) _lastGeneratedRegion = ChunkGeometry.FloorDiv(_geometry.GetChunkStartX(coord), _regionWidth);
                        _nextTrimCheck = Environment.TickCount64 + IdleTrimDelayMs;
                    }
                    _generatingNow = false;
                    _inFlight--;
                    Monitor.PulseAll(_sync);
                }
            }
        }
        return chunk;
    }

    /// <summary>
    /// 作废从旧生成状态取得的排队、在途与已完成结果。
    /// 在途任务完成后会因 epoch 不匹配被丢弃。
    /// </summary>
    public void Invalidate()
    {
        lock (_sync)
        {
            _epoch++;
            _pending.Clear();
            _queued.Clear();
            _completed.Clear();
            _prepared.Clear();
            // 平移只作废请求，不丢弃主线程尚未记录的失败。
            _retryAfter.Clear();
            _failuresChanged = true;
        }
    }

    /// <summary>清空队列（语义同 Invalidate）。</summary>
    public void Clear() => Invalidate();

    /// <summary>
    /// 等待所有在途生成任务结束（窗口移动 / 世界重建前调用，之后主线程可直接操作生成器）。
    /// 返回 false 表示超时。
    /// </summary>
    public bool WaitForIdle(int timeoutMs = 5000)
    {
        long deadline = Stopwatch.GetTimestamp() + (long)(timeoutMs / 1000.0 * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            lock (_sync)
            {
                if (_inFlight == 0)
                {
                    return true;
                }
            }

            Thread.Sleep(1);
        }

        lock (_sync)
        {
            return _inFlight == 0;
        }
    }

    public ChunkPumpStats GetStats()
    {
        lock (_sync)
        {
            return new ChunkPumpStats(
                _pending.Count,
                _inFlight,
                _completed.Count,
                _generatedTotal,
                _appliedTotal,
                _droppedStale,
                DroppedOverflow: 0,
                _discardedByConsumer,
                _averageGenerationMs);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (!_disposed)
            {
                _disposed = true;
                Invalidate();
                Monitor.PulseAll(_sync);
                while (_inFlight > 0)
                {
                    Monitor.Wait(_sync);
                }
            }
        }
    }

    private void StartWorkers()
    {
        lock (_sync)
        {
            if (!_disposed && _nextTrimCheck != 0 && _inFlight == 0 && _pending.Count == 0 && _completed.Count == 0 &&
                Environment.TickCount64 >= _nextTrimCheck)
                TrimIdleRegions();
            int limit = Math.Min(_workers.Length, _settings.MaxCompletedResults - _completed.Count);
            long coldSlots = 1;
            // 临时限流仅覆盖首次请求仍会拉取整区前态的阶段。
            bool exclusiveCold = false;
            // 光照使用同一线程池。队列有积压或上次 GC 已报告高内存负载时，不再增加在途任务。
            if (limit > 1 && _pending.Count > 0 && _inFlight < limit)
            {
                GCMemoryInfo memory = GC.GetGCMemoryInfo();
                if (ThreadPool.PendingWorkItemCount > 0 || memory.MemoryLoadBytes >= memory.HighMemoryLoadThresholdBytes)
                    limit = 1;
                long headroom = memory.HighMemoryLoadThresholdBytes - memory.MemoryLoadBytes;
                exclusiveCold = headroom < ColdRegionBudgetBytes;
                coldSlots = Math.Max(1, headroom / ColdRegionBudgetBytes);
                foreach (Worker running in _workers)
                {
                    if (!running.Busy || !running.Cold) continue;
                    coldSlots--;
                    if (exclusiveCold) limit = 1;
                }
            }
            for (int i = 0; !_disposed && !_generatingNow && i < _pending.Count && _inFlight < limit; i++)
            {
                PendingRequest request = _pending[i];
                if (_retryAfter.Count != 0 && _retryAfter.TryGetValue(request.Coord, out (long Until, string Type) failure) && Environment.TickCount64 < failure.Until)
                    continue;
                long region = _regionWidth == 0 ? 0 : ChunkGeometry.FloorDiv(_geometry.GetChunkStartX(request.Coord), _regionWidth);
                Worker? worker = SelectWorker(region, limit);
                if (worker == null) continue;
                bool cold = !worker.Published.Contains(region);
                if (cold && coldSlots <= 0) continue;
                // 余量不足时仅保留独占推进的机会。到达冷区请求后停止补入后续热区，等在途任务排空。
                if (cold && exclusiveCold)
                {
                    if (_inFlight > 0) break;
                    limit = 1;
                }

                int epoch = _epoch;
                if (!ThreadPool.QueueUserWorkItem(static job => job.Pump.GenerateBackground(job.Worker, (job.Coord, job.Epoch)),
                    (Pump: this, Worker: worker, request.Coord, Epoch: epoch), preferLocal: false))
                {
                    RecordFailure(request.Coord, new InvalidOperationException("Could not queue chunk generation."));
                    break;
                }
                _pending.RemoveAt(i--);
                if (cold) coldSlots--;
                worker.Cold = cold;
                worker.Region = region;
                worker.Busy = true;
                _inFlight++;
            }
        }
    }

    // 只在泵完全空闲且余量不足一个冷区时释放旧计划。保留最近完成的区域，避免连续进场反复冷启动。
    private void TrimIdleRegions()
    {
        GCMemoryInfo memory = GC.GetGCMemoryInfo();
        _nextTrimCheck = Environment.TickCount64 + IdleTrimDelayMs;
        if (memory.HighMemoryLoadThresholdBytes - memory.MemoryLoadBytes < ColdRegionBudgetBytes)
        {
            foreach (Worker worker in _workers)
            {
                if (worker.Generator is not ChunkGenerator terrain) continue;
                long? keep = _lastGeneratedRegion is long region && worker.Published.Contains(region) ? region : null;
                terrain.Profile.TrimIdleRegions(keep);
                terrain.Profile.CopyPublishedRegions(worker.Published);
                worker.Region = keep;
            }
            _nextTrimCheck = 0;
        }
    }

    private Worker? SelectWorker(long region, int limit)
    {
        // 按已发布的末层复用整个缓存。忙碌区域不能借用另一个槽重复构建，其他区域可以越过它。
        Worker? available = null;
        foreach (Worker worker in _workers)
        {
            if (worker.Busy && worker.Region == region || worker.Published.Contains(region))
            {
                available = worker.Busy ? null : worker;
                break;
            }
            if (!worker.Busy && (available == null || limit > 1 && available.Region != null && worker.Region == null))
                available = worker;
        }
        return available;
    }

    private void GenerateBackground(Worker worker, (ChunkCoord Coord, int Epoch) request)
    {
        ChunkData? result = null;
        try
        {
            if (request.Epoch == Volatile.Read(ref _epoch))
            {
                PrepareIfNeeded(request.Coord);
                long started = Stopwatch.GetTimestamp();
                result = worker.Generator.Generate(request.Coord, _geometry);
                RecordGenerationTime(started);
                Interlocked.Increment(ref _generatedTotal);
            }
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                if (request.Epoch == _epoch)
                    RecordFailure(request.Coord, ex);
            }
        }
        finally
        {
            lock (_sync)
            {
                if (request.Epoch == _epoch && result != null)
                {
                    _completed.Add(result);
                    if (_retryAfter.Remove(request.Coord)) _failuresChanged = true;
                }
                else if (request.Epoch == _epoch)
                    _queued.Remove(request.Coord);
                else if (result != null)
                    _droppedStale++;
                if (worker.Generator is ChunkGenerator terrain)
                {
                    terrain.Profile.CopyPublishedRegions(worker.Published);
                    if (result != null) _lastGeneratedRegion = worker.Region;
                    _nextTrimCheck = Environment.TickCount64 + IdleTrimDelayMs;
                }
                worker.Busy = false;
                _inFlight--;
                Monitor.PulseAll(_sync);
            }
        }
    }

    // 实现预加载接口的生成器使用单槽，Prepare 与 Generate 不会交错。
    private void PrepareIfNeeded(ChunkCoord coord)
    {
        if (_preloader == null)
        {
            return;
        }

        List<ChunkCoord> batch;
        lock (_sync)
        {
            if (_prepared.Contains(coord))
            {
                return;
            }

            if (_prepared.Count >= _settings.MaxPreparedMemory)
            {
                _prepared.Clear();
            }

            batch = new List<ChunkCoord>(_settings.MaxPrepareBatch);
            _prepared.Add(coord);
            batch.Add(coord);

            for (int i = 0; i < _pending.Count && batch.Count < _settings.MaxPrepareBatch; i++)
            {
                ChunkCoord queuedCoord = _pending[i].Coord;
                if (_prepared.Add(queuedCoord))
                {
                    batch.Add(queuedCoord);
                }
            }
        }

        _preloader.Prepare(batch, _geometry);
    }

    private void UpgradePriority(ChunkCoord coord, ChunkGenPriority priority)
    {
        for (int i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Coord != coord)
            {
                continue;
            }

            if (priority < _pending[i].Priority)
            {
                PendingRequest upgraded = new(
                    _pending[i].Coord,
                    priority,
                    _pending[i].Sequence,
                    _pending[i].QueuedTimestamp);
                _pending.RemoveAt(i);
                InsertSorted(upgraded);
            }

            return;
        }
    }

    private void InsertSorted(PendingRequest request)
    {
        int index = _pending.Count;
        for (int i = 0; i < _pending.Count; i++)
        {
            if (request.Priority < _pending[i].Priority)
            {
                index = i;
                break;
            }
        }

        _pending.Insert(index, request);
    }

    private int CountPending(ChunkGenPriority priority)
    {
        int count = 0;
        for (int i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Priority == priority)
            {
                count++;
            }
        }

        return count;
    }

    private void RecordGenerationTime(long startedTimestamp)
    {
        double ms = ElapsedMs(startedTimestamp);
        lock (_sync)
        {
            _averageGenerationMs = _averageGenerationMs <= 0.0
                ? ms
                : _averageGenerationMs * 0.9 + ms * 0.1;
        }
    }

    private static double ElapsedMs(long startedTimestamp)
    {
        return (Stopwatch.GetTimestamp() - startedTimestamp) * 1000.0 / Stopwatch.Frequency;
    }
}
