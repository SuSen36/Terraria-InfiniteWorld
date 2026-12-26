using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// chunk持久化存储接口，负责chunk数据的存取。
/// </summary>
public interface IChunkStore
{
    bool Exists(ChunkCoord coord);

    /// <summary>从存储中加载chunk，不存在则返回null。</summary>
    ChunkData? Load(ChunkCoord coord);

    /// <summary>将chunk数据保存到存储，并清除其Dirty标记。</summary>
    void Save(ChunkData chunk);
}