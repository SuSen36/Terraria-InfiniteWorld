
namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 每区块确定性随机状态。
///
/// 封装种子 + 区块坐标，提供确定性 hash 随机数。
///
/// 所有方法都是确定性的——相同 (seed, chunkX, salt) 产生相同结果，
/// 确保无限世界中同一区块每次生成结果一致。
///
/// </summary>
public readonly struct ChunkRandomState
{
	private readonly int _seed;
	private readonly long _chunkX;

	public ChunkRandomState(int seed, long chunkX)
	{
		_seed = seed;
		_chunkX = chunkX;
	}

	/// <summary>
	/// 确定性 hash 范围随机数。
	/// </summary>
	public int HashRange(long value, int salt, int minInclusive, int maxExclusive)
	{
		if (minInclusive >= maxExclusive)
			return minInclusive;

		long range = (long)maxExclusive - minInclusive;
		long hash = Hash64(value, salt);
		return minInclusive + (int)((ulong)hash % (ulong)range);
	}

	/// <summary>
	/// 确定性 hash 浮点数 [0, 1)。
	/// </summary>
	public double HashFloat(long value, int salt)
	{
		long hash = Hash64(value, salt);
		return (hash & long.MaxValue) / (double)long.MaxValue;
	}

	/// <summary>
	/// 确定性 hash 符号浮点数 [-1, 1)。
	/// </summary>
	public double HashSignedFloat(long value, int salt)
	{
		long hash = Hash64(value, salt);
		return (hash & long.MaxValue) / (double)long.MaxValue * 2.0 - 1.0;
	}

	/// <summary>
	/// 确定性 bool。
	/// </summary>
	public bool HashBool(long value, int salt)
	{
		return (Hash64(value, salt) & 1) == 1;
	}

	/// <summary>
	/// 确定性 2D 噪声值 [-1, 1)。
	/// </summary>
	public double HashNoise2D(long x, long y, int salt)
	{
		long h = Hash64(x, salt);
		long v = Hash64(y, (int)h);
		return (v & long.MaxValue) / (double)long.MaxValue * 2.0 - 1.0;
	}

	/// <summary>
	/// 64-bit 确定性 hash。
	/// 使用 splitmix64 风格算法，确保跨平台一致性。
	/// </summary>
	private long Hash64(long value, int salt)
	{
		unchecked
		{
			long h = value;
			h ^= _chunkX * (long)0x9E3779B97F4A7C15L;
			h ^= salt * 1103515245L;
			h ^= _seed * 2147483647L;
			h = (h ^ (h >> 30)) * -4658895280553007687L;
			h = (h ^ (h >> 27)) * -7723592293110705685L;
			h ^= h >> 31;
			return h;
		}
	}
}