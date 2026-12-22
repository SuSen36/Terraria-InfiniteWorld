using System;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

/// <summary>
/// 把「全图撒 N 个 TileRunner」改写成「按全局 X 分带、每带固定若干团」的撒点器。
///
/// 原版很多 pass 形如 <c>for (i &lt; area * density) TileRunner(rand(x), rand(y), ...)</c>，
/// 数量与整张地图面积成正比。无限世界没有整图面积，因此折算成**每 chunk 期望团数**，
/// 再按全局 X 分带布置：每个带由 <c>band</c> 唯一确定，任何 chunk 都能独立重放附近的带，
/// 从而保证跨 chunk 一致、不依赖生成顺序。
/// </summary>
public static class PatchScatterChunk
{
    /// <summary>
    /// 在 chunk 覆盖的范围内重放附近所有分带的 TileRunner。
    /// </summary>
    /// <param name="patchesPerChunk">折算到每个 chunk（宽度 = ChunkGeometry.Width）的期望团数。</param>
    /// <param name="searchRadius">单团可能影响的最大水平半径，用于确定需要重放的分带范围。</param>
    public static void Run(
        ChunkGenContext ctx,
        int salt,
        double patchesPerChunk,
        int searchRadius,
        int minY,
        int maxY,
        int minStrength,
        int maxStrength,
        int minSteps,
        int maxSteps,
        int type,
        bool overRide = true,
        bool addTile = false)
    {
        Run(ctx, salt, patchesPerChunk, searchRadius, minY, maxY,
            minStrength, maxStrength, minSteps, maxSteps,
            _ => type, overRide, addTile);
    }

    /// <summary>
    /// 与固定 type 的重载相同，但每团的目标 tile 由 <paramref name="typeSelector"/> 按分带决定，
    /// 用于「按概率决定挖空 / 挖空并灌水」这类原版行为。
    /// </summary>
    public static void Run(
        ChunkGenContext ctx,
        int salt,
        double patchesPerChunk,
        int searchRadius,
        int minY,
        int maxY,
        int minStrength,
        int maxStrength,
        int minSteps,
        int maxSteps,
        Func<long, int> typeSelector,
        bool overRide = true,
        bool addTile = false)
    {
        if (patchesPerChunk <= 0.0 || ctx.Geometry.Width <= 0 || typeSelector == null)
        {
            return;
        }

        int bandSpacing = Math.Max(8, (int)Math.Round(ctx.Geometry.Width / patchesPerChunk));
        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;

        long firstBand = Core.World.ChunkGeometry.FloorDiv(chunkStartX - searchRadius, bandSpacing);
        long lastBand = Core.World.ChunkGeometry.FloorDiv(chunkEndX + searchRadius, bandSpacing);

        int lowestY = Math.Min(minY, maxY);
        int highestY = Math.Max(minY, maxY);
        if (highestY <= lowestY)
        {
            return;
        }

        for (long band = firstBand; band <= lastBand; band++)
        {
            long centerX = band * bandSpacing + ctx.HashRange(band, salt, 0, bandSpacing);
            int centerY = ctx.HashRange(band, salt + 1, lowestY, highestY);
            int strength = ctx.HashRange(band, salt + 2, minStrength, maxStrength);
            int steps = ctx.HashRange(band, salt + 3, minSteps, maxSteps);
            int seed = ctx.Hash(band, salt + 4);
            int resolvedType = typeSelector(band);

            TileRunnerChunk.Run(ctx, centerX, centerY, strength, steps, resolvedType, seed, addTile, overRide);
        }
    }
}
