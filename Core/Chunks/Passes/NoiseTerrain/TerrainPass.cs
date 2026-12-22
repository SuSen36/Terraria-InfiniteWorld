using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;

/// <summary>
/// 区域剖面可早于区块生成被查询。Apply 只投影目标列，并在本块应用地表修正。
/// </summary>
public sealed class TerrainPass : ChunkGenPass
{
	public TerrainPass()
		: base("Terrain", 449.3721923828125,
			category: PassCategory.TerrainShape,
			readScope: PassReadScope.GlobalLogicalWorld,
			writeScope: PassWriteScope.TargetChunkOnly,
			randomMode: PassRandomMode.DeterministicHashApproximation)
	{
	}

	public override void Apply(ChunkGenContext ctx)
	{
		TerrainProfile profile = ctx.TerrainProfile;
		int width = ctx.Geometry.Width;
		int first = 0;
		RegionalTerrain? region = null;
		if (profile.Regions is TerrainRegionSettings settings &&
			ctx.ChunkStartX <= long.MaxValue - (width - 1))
		{
			first = ChunkGeometry.FloorMod(ctx.ChunkStartX, settings.Width);
			// 连续模式允许先查独立列，不能为了投影一个块提前物化整个冷区。
			if (width <= settings.Width - first)
				region = profile.FindCachedRegion(ctx.ChunkStartX);
		}
		if (region != null)
		{
			for (int x = 0; x < width; x++)
			{
				double surface = region.Surface[first + x];
				ctx.SurfaceY[x] = surface;
				ctx.SurfaceYInt[x] = (int)surface;
				ctx.RockLayerY[x] = (int)Math.Ceiling(region.Rock[first + x]);
			}
		}
		else
		{
			profile.FillColumnStates(ctx.ChunkStartX, width, ctx.SurfaceY, ctx.SurfaceYInt, ctx.RockLayerY, true);
		}

		TileSnapshot[] tiles = ctx.Chunk.GenerationTiles;
		int stride = ctx.Chunk.Width;
		for (int x = 0; x < width; x++) FillColumn(x);

		// 修正器首次调用时整块基础图格已就绪，后续调用依次看到前列的修正。
		if (ctx.SurfaceModifier is ITerrainModifier modifier)
		{
			for (int x = 0; x < width; x++)
			{
				double offset = modifier.Compute(new TerrainContext(ctx.GlobalX(x), ctx.SurfaceYInt[x]));
				ctx.SurfaceY[x] += offset;
				ctx.SurfaceYInt[x] = (int)ctx.SurfaceY[x];
				FillColumn(x);
			}
		}

		void FillColumn(int x)
		{
			int surface = ctx.SurfaceYInt[x];
			int rock = ctx.RockLayerY[x];
			for (int y = 0; y < ctx.Geometry.Height; y++)
			{
				int globalY = ctx.GlobalY(y);
				// 空气格也必须重置 active 与帧，同时保留其余未激活元数据。
				ref TileSnapshot tile = ref tiles[y * stride + x];
				tile.HasTile = globalY >= surface;
				if (tile.HasTile) tile.TileType = globalY < rock ? TileID.Dirt : TileID.Stone;
				tile.FrameX = -1;
				tile.FrameY = -1;
			}
		}
	}

	internal static WorldDepthLevels InitialLevels(TerrainProfile profile)
	{
		TerrainRegionSettings settings = profile.Regions!;
		(double _, double _, double highestSurface, double rock, double _, double highestRock) = profile.ContinuousBounds(0);
		Random random = new(settings.Seed);
		random.Next(90, 110);
		random.Next(90, 110);
		if (settings.Remix) random.Next(95, 106);
		int surfaceLevel = (int)(highestSurface + 25.0);
		int rockLevel = surfaceLevel + (int)((highestRock - surfaceLevel) / 6.0) * 6;
		int water = (rockLevel + settings.Height) / 2 + random.Next(-100, 20);
		int lava = water + random.Next(50, 80);
		if (settings.Remix) lava = (int)(surfaceLevel * 4.0 + rock) / 5;
		return new WorldDepthLevels(surfaceLevel, rockLevel, water, lava);
	}

	// TerrainProfile.RegionAt 在区域锁内构造一次，供初始层高发布、单列查询和 Apply 共用。
	internal static (TerrainColumns Surface, TerrainColumns Rock, int WorldSurface, int RockLayer,
		(double Surface, double SurfaceLow, double SurfaceHigh, double Rock, double RockLow, double RockHigh, int Water, int Lava) Layers)
		BuildColumns(RegionalTerrain region)
	{
		TerrainRegionSettings settings = region.Settings;
		Random random = new(region._regionSeed);
		double[] surfaces = Array.Empty<double>();
		double[] rocks = Array.Empty<double>();
		double surface = settings.Height * 0.3;
		surface *= random.Next(90, 110) * 0.005;
		double rock = surface + settings.Height * 0.2;
		rock *= random.Next(90, 110) * 0.01;
		if (settings.Remix)
		{
			rock = settings.Height * (settings.Width > 2500 ? 0.6 : 0.5);
			rock *= random.Next(95, 106) * 0.01;
		}

		double highestSurface = surface, highestRock = rock;
		double lowestSurface = surface, lowestRock = rock;
		{
			(surface, lowestSurface, highestSurface, rock, lowestRock, highestRock) = region.Profile.ContinuousBounds(region.RegionIndex);
		}

		int worldSurface = (int)(highestSurface + 25.0);
		int rockLayer = worldSurface + (int)((highestRock - worldSurface) / 6.0) * 6;
		int water = (rockLayer + settings.Height) / 2 + random.Next(-100, 20);
		int lava = water + random.Next(50, 80);
		if (settings.Remix) lava = (int)(worldSurface * 4.0 + rock) / 5;
		if ((region.Profile.PublishedLevels is WorldDepthLevels levels))
			(worldSurface, rockLayer, water, lava) = (levels.Surface, levels.Rock, levels.Water, levels.Lava);

		// 固定世界层高后才调整候选带间隔。
		const double minimumGap = 20.0;
		if (lowestRock < highestSurface + minimumGap)
		{
			double midpoint = (lowestRock + highestSurface) / 2.0;
			double halfGap = Math.Max(Math.Abs(lowestRock - highestSurface), minimumGap) / 2.0;
			lowestRock = midpoint + halfGap;
			highestSurface = midpoint - halfGap;
		}
		(TerrainColumns ground, TerrainColumns stone) = TerrainColumns.Create(region, (surfaces, rocks));
		return (ground, stone, worldSurface, rockLayer, (surface, lowestSurface, highestSurface, rock, lowestRock, highestRock, water, lava));

	}
}
