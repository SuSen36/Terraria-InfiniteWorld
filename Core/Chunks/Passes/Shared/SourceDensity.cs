using System;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

// 来源列只是空间索引。独立泊松计数相加仍服从同一密度，跨边界不补足或扣减名额。
internal sealed class SourceDensity
{
    private const int CountSalt = 0x434E54;
    private const double MaxMean = 32;

    private SourceDensity() { }

    internal static int Count(int seed, int band, double expected)
    {
        if (!double.IsFinite(expected) || expected < 0 || expected > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(expected));
        ChunkRandomState domain = new(seed, band);
        long draw = 0;
        int count = 0;
        // 分段避免大密度时 exp(-λ) 下溢。计数不消耗放置轨迹的随机流。
        double threshold = Math.Exp(-MaxMean);
        for (double remaining = expected; remaining > 0; remaining -= MaxMean)
        {
            if (remaining < MaxMean) threshold = Math.Exp(-remaining);
            double product = 1;
            do
            {
                product *= domain.HashFloat(draw++, CountSalt);
                if (product <= threshold) break;
                count++;
            } while (true);
        }
        return count;
    }
}
