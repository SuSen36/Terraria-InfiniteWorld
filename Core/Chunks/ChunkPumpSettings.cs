namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 区块生成请求优先级。数值越小越先执行，对应 Unbound 的 5 档。
/// </summary>
public enum ChunkGenPriority
{
    /// <summary>玩家脚下 / 站立面缺失，下一帧就会掉进虚空。</summary>
    Collision = 0,

    /// <summary>已在屏幕内或即将进入屏幕。</summary>
    Visible = 1,

    /// <summary>按速度预测的前方预取列。</summary>
    Predictive = 2,

    /// <summary>当前窗口内常规补全。</summary>
    Normal = 3,

    /// <summary>后台探测 / 合成来源，可随时丢弃。</summary>
    Background = 4
}

/// <summary>
/// 异步生成泵的可调参数。默认值取自对 Unbound 流式加载器的实测档位。
/// </summary>
public sealed class ChunkPumpSettings
{
    /// <summary>主线程每帧用于提交已完成 chunk 的总时间片（毫秒）。</summary>
    public double FrameBudgetMs { get; init; } = 2.0;

    /// <summary>主线程每帧最多提交的 chunk 数量。</summary>
    public int MaxCommitsPerFrame { get; init; } = 2;

    /// <summary>第 2 个及之后的提交，只有在本帧已耗时低于该值时才允许（毫秒）。</summary>
    public double AdditionalCommitBudgetMs { get; init; } = 1.25;

    /// <summary>等待主线程提交的结果上限。泵会为在途任务预留位置，容量用完时暂停启动任务。</summary>
    public int MaxCompletedResults { get; init; } = 16;

    /// <summary>等待队列总上限。</summary>
    public int MaxQueued { get; init; } = 160;

    /// <summary>等待队列中 Background 优先级条目的上限。</summary>
    public int MaxQueuedBackground { get; init; } = 80;

    /// <summary>独立区域的最大在途生成数。线程池积压或内存负载高时暂缓增加并发。</summary>
    public int MaxConcurrency { get; init; } = 4;

    /// <summary>单次 IChunkGeneratorPreloader.Prepare 的最大批量。</summary>
    public int MaxPrepareBatch { get; init; } = 64;

    /// <summary>已 Prepare 坐标的记忆上限，超出后整体清空重新预热。</summary>
    public int MaxPreparedMemory { get; init; } = 4096;

    public static ChunkPumpSettings Default { get; } = new();

    /// <summary>单机档：更宽的提交预算。</summary>
    public static ChunkPumpSettings HighThroughput { get; } = new()
    {
        FrameBudgetMs = 4.0,
        MaxCommitsPerFrame = 3,
        AdditionalCommitBudgetMs = 1.25
    };

    /// <summary>多人客户端档：压低单帧成本。</summary>
    public static ChunkPumpSettings LowLatency { get; } = new()
    {
        FrameBudgetMs = 1.0,
        MaxCommitsPerFrame = 1,
        AdditionalCommitBudgetMs = 1.0
    };
}

public readonly record struct ChunkPumpStats(
    int Queued,
    int InFlight,
    int Completed,
    long GeneratedTotal,
    long AppliedTotal,
    long DroppedStale,
    long DroppedOverflow,
    long DiscardedByConsumer,
    double AverageGenerationMs);
