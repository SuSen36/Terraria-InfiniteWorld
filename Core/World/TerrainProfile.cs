using System;
using System.Collections.Generic;
using System.Threading;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.IceBiomePass;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>按全局列查询地表和岩层。</summary>
public sealed class TerrainProfile
{
	private readonly CoordinateNoise _surfaceNoise;
	private readonly CoordinateNoise _rockNoise;
	internal Action<int, ChunkCoord, bool>? SourceOwnerObserved;
	internal TerrainRegionSettings? Regions { get; init; }
	internal DungeonEntranceIndex? DungeonEntrances { get; init; }
	internal BiomeSegment ClimateAt(long globalX) => _biomes.FindClimateSegment(globalX);
	internal WorldDepthLevels? PublishedLevels { get; set; }
	private const int SnowSalt = 0x534E4F57;
	private const int SnowCacheSize = 64;
	private readonly (long Start, SnowBand? Band, bool Valid)[] _snowSources = new (long, SnowBand?, bool)[SnowCacheSize];
	private readonly (long Start, SnowLayout? Page)[] _snowPages = new (long, SnowLayout?)[SnowCacheSize];

	internal SnowBand? SnowSource(long start)
	{
		int slot = (int)((start / BiomeStream.RegionWidth) & (SnowCacheSize - 1));
		ref (long Start, SnowBand? Band, bool Valid) entry = ref _snowSources[slot];
		if (!entry.Valid || entry.Start != start)
		{
			SnowBand? band = null;
			if (_biomes.IsSource(start, BiomeType.Snow))
			{
				ChunkRandomState source = new(Regions!.Seed, start);
				int seed = source.HashRange(ChunkGenerator.RegionalSnowVersion, SnowSalt, 0, int.MaxValue);
				int margin = 5 + 3 * Regions.Height;
				band = new SnowBand(Regions, (seed, PublishedLevels!.Lava, margin, margin + BiomeStream.RegionWidth, margin));
				long left = unchecked(start + (band.MinX - margin));
				if (BiomeLayout.Intersects(Regions, (left, band.MaxX - band.MinX, BiomeLayout.SnowGap))) band = null;
			}
			entry = (start, band, true);
		}
		return entry.Band;
	}

	internal SnowLayout SnowPage(long globalX)
	{
		long key = ChunkGeometry.FloorDiv(globalX, BiomeStream.RegionWidth);
		long start = key * BiomeStream.RegionWidth;
		ref (long Start, SnowLayout? Page) entry = ref _snowPages[(int)(key & (SnowCacheSize - 1))];
		if (entry.Page == null || entry.Start != start)
		{
			SnowLayout page = new(this, (null, start, BiomeStream.RegionWidth));
			entry = (start, page);
		}
		return entry.Page;
	}

	private const int RegionCapacity = 8;
	// 未绑定活动窗口的独立生成器仍按 LRU。区宽至少一整列区块，实际区号不会取到 long.MinValue。
	internal long CacheCenterRegion = long.MinValue;
	private readonly Dictionary<long, RegionalTerrain> _regions = new();
	private readonly LinkedList<long> _recentRegions = new();

	// 在生成器空闲时复制至多八个区域号。相邻读取创建的局部输入不能算已完成的区域。
	internal void CopyPublishedRegions(HashSet<long> published)
	{
		lock (_regions)
		{
			published.Clear();
			foreach (KeyValuePair<long, RegionalTerrain> entry in _regions)
			{
				if (entry.Value[ChunkGenerator.GeneratorVersion] != null)
					published.Add(entry.Key);
			}
		}
	}

	// 空闲内存回收由生成泵指定唯一可保留区，不套用活跃期的距离排序。
	internal void TrimIdleRegions(long? keep)
	{
		lock (_regions)
		{
			RegionalTerrain? retained = null;
			if (keep.HasValue)
				_regions.TryGetValue(keep.Value, out retained);
			_regions.Clear();
			_recentRegions.Clear();
			if (retained != null && keep.HasValue)
			{
				_regions.Add(keep.Value, retained);
				_recentRegions.AddFirst(keep.Value);
			}
		}
	}

	internal RegionalTerrain? FindCachedRegion(long globalX)
	{
		long index = ChunkGeometry.FloorDiv(globalX, Regions!.Width);
		lock (_regions)
			return TouchRegion(index);
	}

	private RegionalTerrain? TouchRegion(long index)
	{
		if (_regions.TryGetValue(index, out RegionalTerrain? region) && _recentRegions.First!.Value != index)
		{
			LinkedListNode<long> node = _recentRegions.Find(index)!;
			_recentRegions.Remove(node);
			_recentRegions.AddFirst(node);
		}
		return region;
	}

	internal RegionalTerrain RegionAt(long globalX)
	{
		TerrainRegionSettings settings = Regions ?? throw new InvalidOperationException("Missing region settings.");
		long index = ChunkGeometry.FloorDiv(globalX, settings.Width);
		lock (_regions)
		{
			RegionalTerrain? region = TouchRegion(index);
			if (region == null)
			{
				if (_regions.Count >= RegionCapacity) EvictDistantRegion();
				region = new RegionalTerrain(settings, index, this);
				_regions.Add(index, region);
				_recentRegions.AddFirst(index);
			}
			return region;
		}
	}

	private void EvictDistantRegion()
	{
		// 从最久未用的一端起步，同距不替换。移窗只更新中心，满容量缺页才比较距离。
		LinkedListNode<long> victim = _recentRegions.Last!;
		long center = Volatile.Read(ref CacheCenterRegion);
		if (center != long.MinValue)
		{
			Int128 farthest = Int128.Abs((Int128)victim.Value - center);
			for (LinkedListNode<long>? node = victim.Previous; node != null; node = node.Previous)
			{
				Int128 distance = Int128.Abs((Int128)node.Value - center);
				if (distance <= farthest) continue;
				victim = node;
				farthest = distance;
			}
		}
		_regions.Remove(victim.Value);
		_recentRegions.Remove(victim);
	}

	private readonly int _maxTilesY;
	private readonly BiomeStream _biomes;

	private const int ParamBlendWidth = 60;

	public TerrainProfile(int seed, int maxTilesY, BiomeStream biomes)
	{
		_surfaceNoise = new CoordinateNoise(seed ^ 0x4865);
		_rockNoise = new CoordinateNoise(seed ^ 0x5281);
		_maxTilesY = maxTilesY;
		_biomes = biomes;
	}

	private const int DetailPeriod = 64;
	private readonly record struct LayerNoise(double Broad, double Hills, double Detail, double Depth);

	private LayerNoise SampleNoise(long x) => new(_surfaceNoise.Sample(x, 1024) - 0.5,
		_surfaceNoise.Sample(x, 256) - 0.5, _surfaceNoise.Sample(x, DetailPeriod) - 0.5, _rockNoise.Sample(x, 512));

	private const int CoastSalt = 0x434F4153;
	private const int CoastTransition = 96;
	private readonly (long Key, long Center, double[]? Shelf, bool Valid)[] _coasts = new (long, long, double[]?, bool)[SnowCacheSize];

	internal (double Surface, double Rock) SampleContinuousLayers(long globalX)
	{
		(double surface, double rock) = ResolveLayers(SampleNoise(globalX));
		if (PublishedLevels != null)
		{
			(long center, double[]? shelf) = CoastAt(globalX);
			if (shelf != null) surface = CoastSurface(globalX, (center, shelf, surface));
		}
		return (surface, rock);
	}

	// 海心两侧共用母本 Plateau 的一次游走。地表采样不读已生成的区块或海洋 Pass。
	private (long Center, double[]? Shelf) CoastAt(long globalX)
	{
		long key = ChunkGeometry.FloorDiv(globalX, BiomeStream.RegionWidth);
		ref (long Key, long Center, double[]? Shelf, bool Valid) entry = ref _coasts[(int)(key & (SnowCacheSize - 1))];
		if (!entry.Valid || entry.Key != key)
		{
			entry = (key, 0, null, true);
			for (long source = key - 1; source <= key + 1; source++)
			{
				if (_biomes.Background(source, this) != BiomeType.Ocean) continue;
				long center = source * BiomeStream.RegionWidth + BiomeStream.RegionWidth / 2;
				TerrainRegionSettings settings = Regions!;
				(int radius, _, int side) = BiomeStream.OceanExtent(settings, center);
				double[] shelf = new double[radius + settings.Padding];
				Random random = new(new ChunkRandomState(settings.Seed, center).HashRange(0, CoastSalt, 0, int.MaxValue));
				double height = ResolveLayers(SampleNoise(center)).Surface;
				for (int i = 0; i < shelf.Length; i++)
				{
					int chance = (settings.Drunk || settings.Good || settings.Remix) && random.Next(2) == 0 ? 6 : 7;
					while (random.Next(chance) == 0) height += random.Next(-1, 2);
					height = Math.Clamp(height, settings.Height * 0.17, settings.Height * 0.23);
					shelf[side == 0 ? i : shelf.Length - 1 - i] = height;
				}
				entry = (key, center, shelf, true);
				break;
			}
		}
		return (entry.Center, entry.Shelf);
	}

	private static double CoastSurface(long x, (long Center, double[] Shelf, double Inland) column)
	{
		long dx = unchecked(x - column.Center);
		long distance = dx < 0 ? -1 - dx : dx;
		double surface = column.Inland;
		if (distance < column.Shelf.Length) surface = column.Shelf[distance];
		else if (distance < column.Shelf.Length + CoastTransition)
		{
			double t = (distance - column.Shelf.Length + 1) / (double)CoastTransition;
			surface = column.Shelf[^1] + (surface - column.Shelf[^1]) * (t * t * (3 - 2 * t));
		}
		return surface;
	}

	private (double Surface, double Rock) ResolveLayers(LayerNoise noise)
	{
		double relief = noise.Broad * 0.065 + noise.Hills * 0.035 + noise.Detail * 0.010;
		double surface = _maxTilesY * (0.215 + relief * (Regions!.Drunk ? 1.4 : 1.0));
		double rock = Regions.Remix ? _maxTilesY * (0.55 + 0.1 * noise.Depth)
			: surface + _maxTilesY * (0.14 + 0.08 * noise.Depth);
		return (surface, rock);
	}

	// 每个噪声分量在最细网格内单调，端点逐分量取界能排除不可能改写极值的区间。
	// 只用真实采样点更新极值，混合分量的界本身不参与生成。
	internal (double Surface, double SurfaceLow, double SurfaceHigh, double Rock, double RockLow, double RockHigh)
		ContinuousBounds(long regionIndex)
	{
		int width = Regions!.Width;
		long first = unchecked(regionIndex * width);
		long last = unchecked(first + width - 1);
		(double surface, double rock) = SampleContinuousLayers(last);
		double surfaceLow = surface, surfaceHigh = surface, rockLow = rock, rockHigh = rock;
		int offset = 0;
		while (offset < width)
		{
			long start = unchecked(first + offset);
			int length = Math.Min(width - offset, DetailPeriod - ChunkGeometry.FloorMod(start, DetailPeriod));
			long end = start + (length - 1);
			LayerNoise left = SampleNoise(start), right = SampleNoise(end);
			(long center, double[]? shelf) = PublishedLevels == null ? (0L, null) : CoastAt(start);
			if (shelf != null && unchecked(end - center) >= -shelf.Length - CoastTransition && unchecked(start - center) < shelf.Length + CoastTransition)
			{
				// 海岸游走不满足噪声单调假设，仅在相交的最细区间核对高度。
				for (int i = 0; i < length; i++)
				{
					(double s, double r) = SampleContinuousLayers(start + i);
					surfaceLow = Math.Min(surfaceLow, s);
					surfaceHigh = Math.Max(surfaceHigh, s);
					rockLow = Math.Min(rockLow, r);
					rockHigh = Math.Max(rockHigh, r);
				}
				offset += length;
				continue;
			}
			Include(left);
			Include(right);
			Visit((start, left), (end, right));
			offset += length;
		}
		return (surface, surfaceLow, surfaceHigh, rock, rockLow, rockHigh);

		void Include(LayerNoise noise)
		{
			(double s, double r) = ResolveLayers(noise);
			surfaceLow = Math.Min(surfaceLow, s);
			surfaceHigh = Math.Max(surfaceHigh, s);
			rockLow = Math.Min(rockLow, r);
			rockHigh = Math.Max(rockHigh, r);
		}

		void Visit((long X, LayerNoise Value) from, (long X, LayerNoise Value) to)
		{
			LayerNoise a = from.Value, b = to.Value;
			(double minS, double minR) = ResolveLayers(new LayerNoise(Math.Min(a.Broad, b.Broad),
				Math.Min(a.Hills, b.Hills), Math.Min(a.Detail, b.Detail), Math.Min(a.Depth, b.Depth)));
			(double maxS, double maxR) = ResolveLayers(new LayerNoise(Math.Max(a.Broad, b.Broad),
				Math.Max(a.Hills, b.Hills), Math.Max(a.Detail, b.Detail), Math.Max(a.Depth, b.Depth)));
			if (to.X - from.X > 1 && (minS < surfaceLow || maxS > surfaceHigh || minR < rockLow || maxR > rockHigh))
			{
				long x = from.X + (to.X - from.X) / 2;
				LayerNoise sample = SampleNoise(x);
				Include(sample);
				Visit(from, (x, sample));
				Visit((x, sample), to);
			}
		}
	}

	public double GetSurfaceY(long globalX) => GetColumnState(globalX).Surface;

	public int GetSurfaceYInt(long globalX) => Regions != null ? (int)GetColumnState(globalX).Surface : (int)Math.Round(GetColumnState(globalX).Surface);

	public double GetRockLayerY(long globalX) => GetColumnState(globalX).Rock;

	public int GetRockLayerYInt(long globalX) => Regions != null ? (int)Math.Ceiling(GetColumnState(globalX).Rock) : (int)Math.Round(GetColumnState(globalX).Rock);

	/// <summary>获取 globalX 处的完整地形状态（surface + rock）。</summary>
	public GenerationPassShared.TerrainState GetColumnState(long globalX)
	{
		GenerationPassShared.TerrainState state;
		if (Regions != null)
		{
			(double surface, double rock) = SampleContinuousLayers(globalX);
			state = new GenerationPassShared.TerrainState { Surface = surface, Rock = rock };
		}
		else if (Regions != null)
		{
			RegionalTerrain region = RegionAt(globalX);
			int column = ChunkGeometry.FloorMod(globalX, Regions.Width);
			state = new GenerationPassShared.TerrainState { Surface = region.Surface[column], Rock = region.Rock[column] };
		}
		else
		{
			BiomeStream.ParamsBlend blend = _biomes.GetTerrainParamsBlend(globalX, ParamBlendWidth);
			BiomeData left = BiomeRegistry.Get(blend.Left);
			BiomeData right = BiomeRegistry.Get(blend.Right);
			double relief = (_surfaceNoise.Sample(globalX, 256) - 0.5) * 0.060
				+ (_surfaceNoise.Sample(globalX, 64) - 0.5) * 0.018
				+ (_surfaceNoise.Sample(globalX, 16) - 0.5) * 0.005;
			double surface = _maxTilesY * (0.215 + relief * Lerp(left.TerrainAmplitude, right.TerrainAmplitude, blend.T))
				+ Lerp(left.BaseHeightOffset, right.BaseHeightOffset, blend.T);
			double rock = surface + _maxTilesY * (0.14 + 0.08 * _rockNoise.Sample(globalX, 192))
				+ Lerp(left.RockLayerDepthOffset, right.RockLayerDepthOffset, blend.T);
			state = new GenerationPassShared.TerrainState { Surface = surface, Rock = Math.Max(surface + 1d, rock) };
		}
		return state;
	}

	/// <summary>
	/// 批量填充 [startX, startX+count) 范围的地形高度。
	/// </summary>
	public void FillColumnStates(long startX, int count, double[] surface, int[] surfaceInt, int[] rock, bool useTileBoundaries = false)
	{
		for (int i = 0; i < count; i++)
		{
			GenerationPassShared.TerrainState state = GetColumnState(checked(startX + i));
			surface[i] = state.Surface;
			surfaceInt[i] = useTileBoundaries ? (int)state.Surface : (int)Math.Round(state.Surface);
			rock[i] = useTileBoundaries ? (int)Math.Ceiling(state.Rock) : (int)Math.Round(state.Rock);
		}
	}

	private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}
