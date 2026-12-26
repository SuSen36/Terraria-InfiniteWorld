using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 在批量生成之前调用 <see cref="Prepare"/>，让生成器提前准备必要的segment数据。
/// </summary>
public interface IChunkGeneratorPreloader
{
    /// <summary>为即将生成的一批chunk坐标做预加载准备。</summary>
    void Prepare(IReadOnlyCollection<ChunkCoord> coords, ChunkGeometry geometry);
}