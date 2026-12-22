using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// chunk 持久化存储接口，负责 chunk 数据的存取。
/// </summary>
public interface IChunkStore
{
    /// <summary>判断指定坐标的 chunk 是否已存在于存储中。</summary>
    bool Exists(ChunkCoord coord);

    /// <summary>从存储中加载 chunk，不存在则返回 null。</summary>
    ChunkData? Load(ChunkCoord coord);

    /// <summary>将 chunk 数据保存到存储，并清除其 Dirty 标记。</summary>
    void Save(ChunkData chunk);
}