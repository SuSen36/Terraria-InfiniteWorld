using System;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.IceBiomePass;

namespace TerrariaInfiniteWorld.Core.Biomes;

/// <summary>
/// 群系按全局气候单元直接定位，气候格只定位海心，水域和沙滩允许越过格界。
/// </summary>
public sealed class BiomeStream
{
	private readonly int _seed;
	private readonly bool _crimson;
	private readonly ClimateNoise _climate;

	/// <summary>
	/// 候选地表群系列表。气候参数最近点查询会从这些 biome 中选择。
	/// Evil 条目在运行时解析为 Corruption 或 Crimson。
	/// </summary>
	private static readonly BiomeType[] SurfaceBiomeCandidates = {
		BiomeType.Forest,
		BiomeType.Snow,
		BiomeType.Jungle,
		BiomeType.Desert,
		BiomeType.Corruption,
	};

	/// <summary>大陆性阈值：低于此值 → Ocean/Beach 区域。</summary>
	private const double OceanContinentalnessThreshold = 0.15;

	/// <summary>大陆性阈值：低于此值 → Beach 过渡带。</summary>
	private const double BeachContinentalnessThreshold = 0.25;

	internal TerrainProfile? SnowTerrain { get; set; }

	internal const int SnowFloorOffset = 140;
	internal const int RegionWidth = 512;
	private const int SourceSlots = 128;
	private const int MinShoreWidth = 50;
	internal const int MaxBeachRadius = 320 + 20 + 40;
	private const int OceanSideSalt = 7506;
	private readonly (long Start, double Cold, double Coast, bool Valid)[] _weights = new (long, double, double, bool)[SourceSlots];
	private readonly (long Start, BiomeType Type, bool Valid)[] _background = new (long, BiomeType, bool)[SourceSlots];
	private const int ReferenceShoreWidth = 128;
	private const int OceanLengthSalt = 7505;

	public BiomeStream(int seed, bool crimson)
	{
		_seed = seed;
		_crimson = crimson;
		_climate = new ClimateNoise(seed);
	}

	/// <summary>获取全局 X 坐标的群系类型。</summary>
	public BiomeType GetBiome(long globalX) => FindSegment(globalX).Type;

	/// <summary>获取指定 X 处的气候参数。</summary>
	public (double temp, double humid, double cont) GetClimate(long globalX) => _climate.GetAll(globalX);

	/// <summary>获取全局 X 坐标所属的群系段。</summary>
	public BiomeSegment GetSegment(long globalX) => FindSegment(globalX);

	/// <summary>
	/// 地形参数混合信息：左右 biome 和混合系数。
	/// t = 0 表示完全在左侧 biome，t = 1 表示完全在右侧 biome。
	/// 在过渡带内 t 从 0 线性过渡到 1。
	/// </summary>
	public readonly struct ParamsBlend
	{
		public readonly BiomeType Left;
		public readonly BiomeType Right;
		public readonly double T;

		public ParamsBlend(BiomeType left, BiomeType right, double t)
		{
			Left = left;
			Right = right;
			T = t;
		}
	}

	/// <summary>
	/// 靠近左边界时向左 biome 偏，靠近右边界时向右 biome 偏，段中间返回当前 biome。
	/// blendWidth 是过渡带的半宽（单侧宽度）。
	/// </summary>
	public ParamsBlend GetTerrainParamsBlend(long globalX, int blendWidth)
	{
		BiomeSegment current = FindSegment(globalX);
		long distToLeft = globalX - current.StartX;
		long distToRight = current.StartX + current.Width - globalX - 1;

		if (distToLeft >= blendWidth && distToRight >= blendWidth)
		{
			// 段内部，完全使用当前 biome 参数
			return new ParamsBlend(current.Type, current.Type, 0.0);
		}

		if (distToLeft < blendWidth)
		{
			// 靠近左边界，向左邻居混合
			BiomeSegment leftNeighbor = FindSegment(current.StartX - 1);
			double posInBlend = globalX - (leftNeighbor.StartX + leftNeighbor.Width - blendWidth);
			double t = Math.Clamp(posInBlend / (2 * blendWidth), 0.0, 1.0);
			return new ParamsBlend(leftNeighbor.Type, current.Type, t);
		}
		else
		{
			// 靠近右边界，向右邻居混合
			BiomeSegment rightNeighbor = FindSegment(current.StartX + current.Width);
			double posInBlend = globalX - (current.StartX + current.Width - blendWidth);
			double t = Math.Clamp(posInBlend / (2 * blendWidth), 0.0, 1.0);
			return new ParamsBlend(current.Type, rightNeighbor.Type, t);
		}
	}

	/// <summary>
	/// 带二维边界扰动的群系查询。
	/// 边界不再是直线，而是基于种子确定性扰动的不规则曲线。
	///
	/// 算法：
	///   1. 找到 globalX 所在的 biome 段及其左右邻居
	///   2. 基于 (globalX, depthLayer) 所在的扰动网格单元，计算四个角点的偏移位置
	///   3. 选择距离最近的角点，并返回该角点所属的 biome
	///
	/// 所有查询必须通过此入口以保证一致性。
	/// </summary>
	public BiomeType GetBiomeAt(long globalX, int depthFromSurface)
	{
		BiomeType biome = GetBackgroundBiomeAt(globalX, depthFromSurface);
		if (SnowTerrain is { PublishedLevels: not null } profile)
		{
			long y = (long)(int)profile.SampleContinuousLayers(globalX).Surface + depthFromSurface;
			SnowLayout page = profile.SnowPage(globalX);
			if (y >= 0 && y <= page.Bottom && page.Contains(ChunkGeometry.FloorMod(globalX, RegionWidth), (int)y)) biome = BiomeType.Snow;
		}
		return biome;
	}

	internal BiomeType GetBackgroundBiomeAt(long globalX, int depthFromSurface)
	{
		int depthLayer = GetDepthLayer(depthFromSurface);
		BiomeSegment current = FindClimateSegment(globalX, SnowTerrain?.PublishedLevels == null);

		// 远离边界时直接返回当前段 biome
		long distToLeft = globalX - current.StartX;
		long distToRight = current.StartX + current.Width - globalX - 1;
		long fuzzRadius = FuzzRadiusByLayer(depthLayer);

		if (distToLeft >= fuzzRadius && distToRight >= fuzzRadius)
		{
			// 段内部：仍然加轻微扰动，避免完全笔直的内部过渡
			return current.Type;
		}

		// 边界附近：四角落最近点扰动
		return GetBiomeNearBoundary(globalX, depthLayer, current, fuzzRadius);
	}

	/// <summary>
	/// 将深度映射为层索引。每层有独立的扰动偏移，使边界呈二维不规则形状。
	/// 0 = 地表层，1~3 = 地下各层，4 = 地狱层。
	/// </summary>
	private static int GetDepthLayer(int depthFromSurface)
	{
		if (depthFromSurface < 0) return 0;
		if (depthFromSurface < 40) return 0;
		if (depthFromSurface < 120) return 1;
		if (depthFromSurface < 250) return 2;
		if (depthFromSurface < 500) return 3;
		return 4;
	}

	/// <summary>每层的扰动半径（边界过渡带宽度）。</summary>
	private static int FuzzRadiusByLayer(int depthLayer)
	{
		return depthLayer switch
		{
			0 => 20,
			1 => 30,
			2 => 40,
			3 => 50,
			_ => 60
		};
	}

	/// <summary>
	/// 边界附近的四角落最近点扰动查询。
	/// 以边界为中心，左右各 fuzzRadius 范围作为过渡单元。
	/// 单元的四个角点各有一个随机偏移，查询点距离哪个角点近就属于该侧。
	/// </summary>
	private BiomeType GetBiomeNearBoundary(long globalX, int depthLayer, BiomeSegment current, long fuzzRadius)
	{
		// 确定左、右段
		long distToLeft = globalX - current.StartX;
		BiomeSegment leftSeg, rightSeg;
		long boundaryX;

		if (distToLeft < fuzzRadius)
		{
			leftSeg = FindClimateSegment(current.StartX - 1, SnowTerrain?.PublishedLevels == null);
			rightSeg = current;
			boundaryX = current.StartX;
		}
		else
		{
			leftSeg = current;
			rightSeg = FindClimateSegment(current.StartX + current.Width, SnowTerrain?.PublishedLevels == null);
			boundaryX = current.StartX + current.Width;
		}

		// 单元坐标：单元左边界 = boundaryX - fuzzRadius
		// 单元宽度 = 2 * fuzzRadius，单元高度 = 层高（虚拟 80）
		double unitLeft = -fuzzRadius;
		double unitBottom = depthLayer * 80.0;
		double unitTop = (depthLayer + 1) * 80.0;

		// 查询点的 Y 虚拟坐标：用 globalX 和 depthLayer 哈希出层内位置
		double queryX = globalX - boundaryX;
		double queryY = unitBottom + (Hash(globalX ^ ((long)depthLayer << 16), 800) & 0xFFFF) / 65535.0 * 80.0;

		// 四个角点基准位置 + 随机偏移
		// 种子由边界位置+深度层决定，保证稳定
		long seedX = boundaryX;
		int seedY = depthLayer;

		(double x, double y) c00 = (unitLeft + FuzzOffset(seedX, seedY, 0), unitBottom + FuzzOffset(seedX, seedY, 1));
		(double x, double y) c10 = (unitLeft + 2 * fuzzRadius + FuzzOffset(seedX, seedY, 2), unitBottom + FuzzOffset(seedX, seedY, 3));
		(double x, double y) c01 = (unitLeft + FuzzOffset(seedX, seedY, 4), unitTop + FuzzOffset(seedX, seedY, 5));
		(double x, double y) c11 = (unitLeft + 2 * fuzzRadius + FuzzOffset(seedX, seedY, 6), unitTop + FuzzOffset(seedX, seedY, 7));

		// 到四个角点的距离平方
		double d00 = DistSq(queryX, queryY, c00);
		double d10 = DistSq(queryX, queryY, c10);
		double d01 = DistSq(queryX, queryY, c01);
		double d11 = DistSq(queryX, queryY, c11);

		// 找最近角点：左侧角点 (0,0) (0,1) → left biome，右侧角点 (1,0) (1,1) → right biome
		double minDist = d00;
		BiomeType nearest = leftSeg.Type;

		if (d10 < minDist) { minDist = d10; nearest = rightSeg.Type; }
		if (d01 < minDist) { minDist = d01; nearest = leftSeg.Type; }
		if (d11 < minDist) { nearest = rightSeg.Type; }

		return nearest;
	}

	private static double DistSq(double x, double y, (double x, double y) p)
	{
		double dx = x - p.x;
		double dy = y - p.y;
		return dx * dx + dy * dy;
	}

	/// <summary>
	/// 生成 [-maxOffset, maxOffset] 范围内的确定性随机偏移。
	/// maxOffset 取 fuzzRadius 的一半，避免偏移过大导致边界翻转。
	/// </summary>
	private double FuzzOffset(long seedX, int seedY, int salt)
	{
		long combined = seedX ^ ((long)seedY << 24) ^ ((long)salt << 40);
		int h = Hash(combined, 950);
		return (h / (double)int.MaxValue - 0.5) * 2.0 * 15.0; // ±15
	}

	/// <summary>
	/// Granite/Marble 作为地下嵌入群系，不影响地表群系流。
	/// </summary>
	public BiomeType GetUndergroundSubBiome(long globalX, int depthFromSurface)
	{
		if (depthFromSurface < 30)
			return BiomeType.Forest;

		int hash = Hash(globalX, 700);
		int roll = hash % 100;
		if (roll < 5)
			return BiomeType.Granite;
		if (roll < 10)
			return BiomeType.Marble;
		return BiomeType.Forest;
	}

	private BiomeSegment FindSegment(long globalX)
	{
		BiomeSegment segment = FindClimateSegment(globalX, SnowTerrain?.PublishedLevels == null);
		if (SnowTerrain is { Regions: { } settings } profile)
		{
			SnowLayout snow = profile.SnowPage(globalX);
			int x = ChunkGeometry.FloorMod(globalX, RegionWidth);
			(int start, int end) = snow.SurfaceRun(x);
			int before = (int)Math.Min(x - start, globalX - segment.StartX);
			int after = Math.Min(end - x, segment.Width - (int)(globalX - segment.StartX));
			segment.StartX = globalX - before;
			segment.Width = before + after;
			if (snow.Contains(x, profile.GetSurfaceYInt(globalX))) segment.Type = BiomeType.Snow;
		}
		return segment;
	}

	internal BiomeSegment FindClimateSegment(long globalX, bool includeSnow = true)
	{
		long index = ChunkGeometry.FloorDiv(globalX, RegionWidth);
		long start = index * RegionWidth;
		long center = start + RegionWidth / 2;
		int offset = (int)(globalX - start);
		BiomeSegment segment;
		if (SnowTerrain is { Regions: not null, PublishedLevels: not null } profile)
		{
			BiomeType type = Background(index, profile);
			if (includeSnow && profile.SnowSource(start) != null) type = BiomeType.Snow;
			segment = new(start, RegionWidth, type, index * 3);
			// 中心格定位水域，邻格只需查询紧邻的两个来源。非海洋区段也要裁去相交的岸。
			for (long key = index - 1; key <= index + 1; key++)
			{
				if (Background(key, profile) != BiomeType.Ocean) continue;
				long axis = key * RegionWidth + RegionWidth / 2;
				(int radius, int water, _) = OceanExtent(profile.Regions!, axis);
				long distance = globalX - axis;
				if (distance < -radius) segment.Width = (int)(axis - radius - segment.StartX);
				else if (distance >= radius)
				{
					segment.StartX = axis + radius;
					segment.Width = (int)(start - segment.StartX) + RegionWidth;
				}
				else if (distance < -water) segment = new(axis - radius, radius - water, BiomeType.Beach, key * 3);
				else if (distance >= water) segment = new(axis + water, radius - water, BiomeType.Beach, key * 3 + 2);
				else segment = new(axis - water, 2 * water, BiomeType.Ocean, key * 3 + 1);
			}
		}
		else
		{
			BiomeType type = RollBiomeType(center, includeSnow);
			segment = new(start, RegionWidth, type, index * 3);
			if (type == BiomeType.Ocean)
			{
				const int shore = ReferenceShoreWidth;
				if (offset < shore) segment = new(start, shore, BiomeType.Beach, index * 3);
				else if (offset >= RegionWidth - shore) segment = new(start + RegionWidth - shore, shore, BiomeType.Beach, index * 3 + 2);
				else segment = new(start + shore, RegionWidth - 2 * shore, type, index * 3 + 1);
			}
		}
		return segment;
	}

	internal static (int Radius, int Water, int Side) OceanExtent(TerrainRegionSettings settings, long axis)
	{
		// 以 Reset 的一侧为母本。水面宽度受同一侧沙层限制，不按气候格截断。
		ChunkRandomState source = new(settings.Seed, axis);
		int side = source.HashRange(0, OceanSideSalt, 0, 2);
		int radius = side == 0 ? settings.LeftBeach : settings.Width - settings.RightBeach;
		int length = source.HashRange(0, OceanLengthSalt, 220, 260);
		if (settings.DungeonSide == (side == 0 ? 1 : -1)) length = 275;
		return (radius, Math.Min(length, radius - MinShoreWidth), side);
	}

	internal BiomeType Background(long index, TerrainProfile profile)
	{
		long start = index * RegionWidth;
		ref (long Start, BiomeType Type, bool Valid) entry = ref _background[(int)(index & (SourceSlots - 1))];
		if (!entry.Valid || entry.Start != start)
		{
			BiomeType type = ResolveBackground(start, profile);
			entry = (start, type, true);
		}
		return entry.Type;
	}

	// 只比较固定邻域的原始权重，不递归询问邻居是否已生成或已被选中。
	internal bool IsSource(long start, BiomeType kind)
	{
		TerrainRegionSettings settings = SnowTerrain!.Regions!;
		int radius = Math.Max(1, settings.Width / (2 * RegionWidth));
		double score = Weight(start);
		bool selected = double.IsFinite(score);
		for (int offset = -radius; selected && offset <= radius; offset++)
		{
			if (offset == 0) continue;
			long other = unchecked(start + offset * RegionWidth);
			double neighbor = Weight(other);
			selected = score < neighbor || score == neighbor && start < other;
		}
		return selected;

		double Weight(long x)
		{
			ref (long Start, double Cold, double Coast, bool Valid) entry = ref _weights[(int)((x / RegionWidth) & (SourceSlots - 1))];
			if (!entry.Valid || entry.Start != x)
			{
				long center = x + RegionWidth / 2;
				double cold = double.PositiveInfinity, coast = double.PositiveInfinity;
				if (!BiomeLayout.Intersects(settings, (x, RegionWidth, 0)))
				{
					coast = _climate.GetContinentalness(center);
					// 海岸低大陆性不能同时在雪带竞争中压过内陆候选。雪带仍允许跨任意来源边界。
					if (coast >= OceanContinentalnessThreshold && !BiomeLayout.Intersects(settings, (x, RegionWidth, BiomeLayout.SnowGap)))
						cold = _climate.GetTemperature(center) + Math.Max(0, 0.4 - coast);
				}
				entry = (x, cold, coast, true);
			}
			return kind == BiomeType.Snow ? entry.Cold : entry.Coast;
		}
	}

	private static bool ClearCoast(TerrainProfile profile, long center)
	{
		TerrainRegionSettings settings = profile.Regions!;
		int radius = OceanExtent(settings, center).Radius;
		long left = unchecked(center - radius);
		bool clear = center >= long.MinValue + radius && center <= long.MaxValue - radius &&
		    !BiomeLayout.Intersects(settings, (left, 2 * radius, 0));
		// 判斜带只取来源的包围区间；SnowPage 需要查询地表，不能反过来作为地形输入。
		int reach = 5 + 3 * settings.Height + radius;
		long first = ChunkGeometry.FloorDiv((long)Int128.Max(long.MinValue, (Int128)center - reach), RegionWidth);
		long last = ChunkGeometry.FloorDiv((long)Int128.Min(long.MaxValue, (Int128)center + reach), RegionWidth);
		for (long key = first; clear && key <= last; key++)
		{
			long start = key * RegionWidth;
			if (profile.SnowSource(start) is not SnowBand band) continue;
			long dx = start - center - band.Offset;
			clear = dx + band.MinX >= radius || dx + band.MaxX <= -radius;
		}
		return clear;
	}

	private BiomeType ResolveBackground(long start, TerrainProfile profile)
	{
		TerrainRegionSettings settings = profile.Regions!;
		long center = start + RegionWidth / 2;
		BiomeLayout layout = BiomeLayout.At(settings, ChunkGeometry.FloorDiv(center, settings.Width));
		int x = ChunkGeometry.FloorMod(center, settings.Width);
		BiomeType type;
		if (Math.Abs(x - layout.Jungle) < layout.JungleRadius) type = BiomeType.Jungle;
		else if (Math.Abs(x - layout.Desert) < layout.DesertRadius) type = BiomeType.Desert;
		else if (IsSource(start, BiomeType.Ocean) && ClearCoast(profile, center)) type = BiomeType.Ocean;
		else if (IsSource(unchecked(start - RegionWidth), BiomeType.Ocean) ||
		         IsSource(unchecked(start + RegionWidth), BiomeType.Ocean)) type = BiomeType.Forest;
		else
		{
			bool crimson = settings.BothEvils || settings.Drunk ? settings.CrimsonLeft == (x < settings.Width / 2) : _crimson;
			BiomeType evil = crimson ? BiomeType.Crimson : BiomeType.Corruption;
			(double temp, double humid, double cont) = _climate.GetAll(center);
			BiomeData forest = BiomeRegistry.Get(BiomeType.Forest);
			BiomeData desert = BiomeRegistry.Get(BiomeType.Desert);
			BiomeData red = BiomeRegistry.Get(BiomeType.Crimson);
			BiomeData purple = BiomeRegistry.Get(BiomeType.Corruption);
			// 干热草原到沙漠的中间点也可以承载沙丘。邪恶地貌的冷热两端共享选址，颜色由世界设置决定。
			double dry = Distance(((forest.Temperature + desert.Temperature) / 2, (forest.Humidity + desert.Humidity) / 2, desert.Continentalness));
			double temperate = Distance((forest.Temperature, forest.Humidity, forest.Continentalness));
			double tainted = Math.Min(Distance((red.Temperature, red.Humidity, red.Continentalness)),
				Distance((purple.Temperature, purple.Humidity, purple.Continentalness)));
			// 凉湿和暖湿两端都允许邪恶群系，避免整条湿润带只有森林。
			tainted = Math.Min(tainted, Distance((purple.Temperature, red.Humidity, purple.Continentalness)));
			type = dry < Math.Min(temperate, tainted) ? BiomeType.Desert : tainted < temperate ? evil : BiomeType.Forest;
			double Distance((double Temperature, double Humidity, double Continentalness) point)
			{
				double dt = temp - point.Temperature, dh = humid - point.Humidity, dc = (cont - point.Continentalness) * 0.5;
				return dt * dt + dh * dh + dc * dc;
			}
		}
		return type;
	}

	private BiomeType RollBiomeType(long centerX, bool includeSnow)
	{
		(double temp, double humid, double cont) = _climate.GetAll(centerX);
		if (cont < OceanContinentalnessThreshold) return BiomeType.Ocean;
		if (cont < BeachContinentalnessThreshold) return BiomeType.Beach;

		bool crimson = _crimson;
		if (SnowTerrain?.Regions is { BothEvils: true } regions)
			crimson = regions.CrimsonLeft == (ChunkGeometry.FloorMod(centerX, regions.Width) < regions.Width / 2);
		BiomeType best = BiomeType.Forest;
		double bestDist = double.MaxValue;

		foreach (BiomeType candidate in SurfaceBiomeCandidates)
		{
			if (candidate == BiomeType.Snow && (!includeSnow)) continue;
			BiomeType resolved = candidate == BiomeType.Corruption
				? (crimson ? BiomeType.Crimson : BiomeType.Corruption)
				: candidate;
			BiomeData data = BiomeRegistry.Get(resolved);

			double dt = temp - data.Temperature;
			double dh = humid - data.Humidity;
			double dc = (cont - data.Continentalness) * 0.5;

			double distSq = dt * dt + dh * dh + dc * dc;
			if (distSq < bestDist)
			{
				bestDist = distSq;
				best = resolved;
			}
		}

		return best;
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

}

public struct BiomeSegment
{
	public long StartX;
	public int Width;
	public BiomeType Type;
	public long SegmentIndex;

	// FindClimateSegment 为每个来源预留左岸、海面、右岸三个编号。
	internal readonly long ClimateSource => ChunkGeometry.FloorDiv(SegmentIndex, 3);

	public BiomeSegment(long startX, int width, BiomeType type, long segmentIndex)
	{
		StartX = startX;
		Width = width;
		Type = type;
		SegmentIndex = segmentIndex;
	}
}
