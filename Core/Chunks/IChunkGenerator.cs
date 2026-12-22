using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// chunk 生成器接口。根据坐标和几何参数生成新的 <see cref="ChunkData"/>。
/// </summary>
public interface IChunkGenerator
{
    /// <summary>为指定坐标生成一个完整的 chunk。</summary>
    ChunkData Generate(ChunkCoord coord, ChunkGeometry geometry);
}