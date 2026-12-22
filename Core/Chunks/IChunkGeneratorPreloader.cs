using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// chunk 生成器的预加载接口。
/// 在批量生成之前调用 <see cref="Prepare"/>，让生成器提前准备必要的 segment 数据。
/// </summary>
public interface IChunkGeneratorPreloader
{
    /// <summary>为即将生成的一批 chunk 坐标做预加载准备。</summary>
    void Prepare(IReadOnlyCollection<ChunkCoord> coords, ChunkGeometry geometry);
}