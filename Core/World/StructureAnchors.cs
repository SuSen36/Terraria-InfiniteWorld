using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.Biomes;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 结构锚点系统。为原版"每个世界 N 个"的大型结构提供确定性定位。
///
/// 原版模式：Dungeon 在世界右侧、Temple 在 Jungle 区域、浮空岛均匀分布等，
/// 都依赖 maxTilesX 的固定比例定位。
///
/// 无限世界模式：结构按固定间隔排列，间隔由 hash 决定波动。
/// index=0 在 spawn 附近，正负方向各延伸。
/// 群系限定结构（Temple、Pyramid）只在对应群系段内选取锚点。
///
/// 参考原版 WorldGen.cs：
///   - Dungeon: 世界右侧约 30% 处
///   - Jungle Temple: Jungle 区域内
///   - Floating Islands: 均匀分布在天空中
///   - Pyramids: Desert 区域内
/// </summary>
internal sealed class StructureAnchors
{
	private readonly int _seed;
	private readonly BiomeStream _biomes;

	/// <summary>结构锚点缓存：(structureSalt, index) → globalX</summary>
	private readonly Dictionary<(int, long), long> _cache = new();

	public StructureAnchors(int seed, BiomeStream biomes)
	{
		_seed = seed;
		_biomes = biomes;
	}

	/// <summary>index=0 在 spawn 附近，正方向 index=1,2,3,...，负方向 index=-1,-2,...</summary>
	public long GetAnchorX(StructureSalt structure, long index)
	{
		int salt = (int)structure;
		var key = (salt, index);
		if (_cache.TryGetValue(key, out long cached))
			return cached;

		long x = ComputeAnchorX(salt, index, structure);
		_cache[key] = x;
		return x;
	}

	public List<long> GetAnchorsInRange(StructureSalt structure, long startX, long endX)
	{
		List<long> result = new();
		long interval = GetBaseInterval(structure);

		// 估算可能的 index 范围
		long minIndex = (startX / interval) - 2;
		long maxIndex = (endX / interval) + 2;

		for (long i = minIndex; i <= maxIndex; i++)
		{
			long anchorX = GetAnchorX(structure, i);
			if (anchorX >= startX && anchorX < endX)
				result.Add(anchorX);
		}

		return result;
	}

	/// <summary>在指定群系类型的段内确定性选取一个位置。</summary>
	public long GetBiomeAnchoredX(StructureSalt structure, long index, BiomeType requiredBiome)
	{
		int salt = (int)structure;
		var key = (salt * 7919, index); // 用不同 salt 区分群系限定版本
		if (_cache.TryGetValue(key, out long cached))
			return cached;

		long x = ComputeBiomeAnchoredX(salt, index, requiredBiome);
		_cache[key] = x;
		return x;
	}

	private long ComputeAnchorX(int salt, long index, StructureSalt structure)
	{
		long interval = GetBaseInterval(structure);

		// 基础位置：index * interval
		long baseX = index * interval;

		// 加上 hash 波动（±interval/4 范围内）
		long fluctuation = HashRange(index, salt * 100, -(int)(interval / 4), (int)(interval / 4));
		long x = baseX + fluctuation;

		return x;
	}

	private long ComputeBiomeAnchoredX(int salt, long index, BiomeType requiredBiome)
	{
		// 策略：从 index * baseInterval 出发，向两侧搜索最近的 requiredBiome 段，
		// 在该段内选取一个确定性位置
		long interval = GenDensity.VanillaLargeMaxTilesX;
		long startSearch = index * interval;
		long fluctuation = HashRange(index, salt * 200, -(int)(interval / 4), (int)(interval / 4));
		startSearch += fluctuation;

		// 在 startSearch 附近查找 requiredBiome 段
		BiomeSegment segment = _biomes.GetSegment(startSearch);

		// 如果当前段不是目标群系，向两侧搜索（最多搜索 20 个段）
		if (segment.Type != requiredBiome)
		{
			for (int offset = 1; offset <= 20; offset++)
			{
				BiomeSegment rightSeg = _biomes.GetSegment(startSearch + offset * 500);
				if (rightSeg.Type == requiredBiome)
				{
					segment = rightSeg;
					break;
				}

				BiomeSegment leftSeg = _biomes.GetSegment(startSearch - offset * 500);
				if (leftSeg.Type == requiredBiome)
				{
					segment = leftSeg;
					break;
				}
			}
		}

		if (segment.Type != requiredBiome)
		{
			// 未找到目标群系段，返回一个不太可能被用到的位置
			return long.MinValue;
		}

		// 在段内选取确定性位置（段中心 ± hash 偏移，不超过段边界）
		long segCenter = segment.StartX + segment.Width / 2;
		int maxOffset = segment.Width / 4;
		int offset2 = HashRange(index, salt * 300, -maxOffset, maxOffset);
		long anchorX = segCenter + offset2;

		// 确保不超出段边界
		if (anchorX < segment.StartX)
			anchorX = segment.StartX;
		if (anchorX >= segment.StartX + segment.Width)
			anchorX = segment.StartX + segment.Width - 1;

		return anchorX;
	}

	/// <summary>基于原版大世界中该结构的密度换算。</summary>
	private static long GetBaseInterval(StructureSalt structure)
	{
		return structure switch
		{
			// 原版大世界 1 个 Dungeon → 每 8400 列 1 个
			StructureSalt.Dungeon => GenDensity.VanillaLargeMaxTilesX,
			// 原版大世界 1 个 Temple → 每 8400 列 1 个
			StructureSalt.JungleTemple => GenDensity.VanillaLargeMaxTilesX,
			// 原版大世界 ~8 个浮空岛 → 每 ~1050 列 1 个
			StructureSalt.FloatingIsland => GenDensity.VanillaLargeMaxTilesX / 8,
			// 原版大世界 ~3 个金字塔 → 每 ~2800 列 1 个
			StructureSalt.Pyramid => GenDensity.VanillaLargeMaxTilesX / 3,
			// 原版大世界 ~8 个蜘蛛洞 → 每 ~1050 列 1 个
			StructureSalt.SpiderCave => GenDensity.VanillaLargeMaxTilesX / 8,
			// 原版大世界 ~5 个宝石洞 → 每 ~1680 列 1 个
			StructureSalt.GemCave => GenDensity.VanillaLargeMaxTilesX / 5,
			// 原版大世界 ~5 个蜂巢 → 每 ~1680 列 1 个
			StructureSalt.Hive => GenDensity.VanillaLargeMaxTilesX / 5,
			_ => GenDensity.VanillaLargeMaxTilesX,
		};
	}

	private int Hash(long value, int salt)
	{
		unchecked
		{
			long v = value;
			v ^= (long)salt * 1103515245L;
			v ^= _seed * 2147483647L;
			v = (v ^ (v >> 30)) * -4658895280553007687L;
			v = (v ^ (v >> 27)) * -7723592293110705685L;
			v ^= v >> 31;
			return (int)(v & int.MaxValue);
		}
	}

	private int HashRange(long value, int salt, int min, int max)
	{
		return max <= min ? min : min + Hash(value, salt) % (max - min);
	}
}

/// <summary>
/// 结构类型 salt 值。用于区分不同结构的锚点序列。
/// 每种结构有独立的 hash salt，确保不同结构的位置不相关。
/// </summary>
internal enum StructureSalt
{
	Dungeon = 1001,
	JungleTemple = 1002,
	FloatingIsland = 1003,
	Pyramid = 1004,
	SpiderCave = 1005,
	GemCave = 1006,
	Hive = 1007,
	EnchantedSword = 1008,
	Campsite = 1009,
	Oasis = 1010,
}