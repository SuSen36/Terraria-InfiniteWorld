using System;
using System.Collections.Generic;
using System.Drawing;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 初始世界和远区使用同一条区块管线。默认版本按母本顺序注册从Reset到Final Cleanup的107项。
/// </summary>
public sealed class ChunkGenerator : IChunkGenerator
{
	// 仅观察实际来源块，参数依次为消费版本、全球块坐标、是否重建历史前态。
	public event Action<int, ChunkCoord, bool> SourceOwnerObserved
	{
		add => _terrainProfile.SourceOwnerObserved += value;
		remove => _terrainProfile.SourceOwnerObserved -= value;
	}

	private readonly WorldGenSettings _settings;
	private readonly int _seed;
	private readonly int _maxTilesY;
	private readonly double _worldSurfaceBase;
	private readonly double _rockLayerBase;
	private readonly int _waterLine;
	private readonly int _lavaLine;
	private readonly ChunkGenPipeline _pipeline;
	internal IReadOnlyList<ChunkGenPass> Passes => _pipeline.Passes;
	private readonly BiomeStream _biomeStream;
	private readonly TerrainProfile _terrainProfile;
	private TerrainProfile? _runtimeProfile;
	private readonly BiomeBlender _biomeBlender;

	/// <summary>
	/// 区域批次层链ID。各Pass经<see cref="Passes.ChunkGenPass.InputVersion"/>按此序串接
	/// <see cref="World.RegionalTerrain"/>层链，中间值不可单独变动或复用，否则与相邻Pass编号冲突；
	/// 算法变更时只允许末尾追加新Pass或递增<see cref="GeneratorVersion"/>。
	/// 持久化校验只比对<see cref="GeneratorVersion"/>单值：chunk版本不匹配即整体重置重生成。
	/// 88与90为仓库创建前已删除的Pass保留的空号；23同为空号（原占位常量已删除）。空号不得复用。
	/// </summary>
	public const int RegionalTerrainVersion = 10;
	public const int RegionalSandPatchesVersion = 11;
	public const int RegionalTunnelsVersion = 12;
	public const int RegionalMountCavesVersion = 13;
	public const int RegionalDirtWallBackgroundsVersion = 14;
	public const int RegionalRocksInDirtVersion = 15;
	public const int RegionalDirtInRocksVersion = 16;
	public const int RegionalClayVersion = 17;
	public const int RegionalSmallHolesVersion = 18;
	public const int RegionalDirtLayerCavesVersion = 19;
	public const int RegionalRockLayerCavesVersion = 20;
	public const int RegionalSurfaceCavesVersion = 21;
	public const int RegionalWavyCavesVersion = 22;
	public const int RegionalSnowVersion = 24;
	public const int RegionalGrassVersion = 25;
	public const int RegionalJungleVersion = 26;
	public const int RegionalMudGrassVersion = 27;
	public const int RegionalBeeMudGrassVersion = 28;
	public const int RegionalFullDesertVersion = 29;
	public const int RegionalFloatingIslandsVersion = 30;
	public const int RegionalMushroomVersion = 31;
	public const int RegionalMarbleVersion = 32;
	public const int RegionalGraniteVersion = 33;
	public const int RegionalDirtToMudVersion = 34;
	public const int RegionalSiltVersion = 35;
	public const int RegionalShiniesVersion = 36;
	public const int RegionalWebsVersion = 37;
	public const int RegionalUnderworldVersion = 38;
	public const int RegionalCorruptionVersion = 39;
	public const int RegionalLakesVersion = 40;
	public const int RegionalDungeonVersion = 41;
	public const int RegionalSlushVersion = 42;
	public const int RegionalMountainCavesVersion = 43;
	public const int RegionalBeachesVersion = 44;
	public const int RegionalGemsVersion = 45;
	public const int RegionalGravitatingSandVersion = 46;
	public const int RegionalOceanCavesVersion = 47;
	public const int RegionalShimmerVersion = 48;
	public const int RegionalCleanUpDirtVersion = 49;
	public const int RegionalPyramidsVersion = 50;
	public const int RegionalDirtRockWallRunnerVersion = 51;
	public const int RegionalLivingTreesVersion = 52;
	public const int RegionalWoodTreeWallsVersion = 53;
	public const int RegionalAltarsVersion = 54;
	public const int RegionalWetJungleVersion = 55;
	public const int RegionalJungleTempleVersion = 56;
	public const int RegionalHivesVersion = 57;
	public const int RegionalJungleChestsVersion = 58;
	public const int RegionalSettleLiquidsVersion = 59;
	public const int RegionalRemoveWaterFromSandVersion = 60;
	public const int RegionalOasisVersion = 61;
	public const int RegionalShellPilesVersion = 62;
	public const int RegionalSmoothWorldVersion = 63;
	public const int RegionalWaterfallsVersion = 64;
	public const int RegionalIceVersion = 65;
	public const int RegionalWallVarietyVersion = 66;
	public const int RegionalLifeCrystalsVersion = 67;
	public const int RegionalStatuesVersion = 68;
	public const int RegionalBuriedChestsVersion = 69;
	public const int RegionalSurfaceChestsVersion = 70;
	public const int RegionalJungleChestsPlacementVersion = 71;
	public const int RegionalWaterChestsVersion = 72;
	public const int RegionalSpiderCavesVersion = 73;
	public const int RegionalGemCavesVersion = 74;
	public const int RegionalMossVersion = 75;
	public const int RegionalTempleVersion = 76;
	public const int RegionalCaveWallsVersion = 77;
	public const int RegionalJungleTreesVersion = 78;
	public const int RegionalFloatingIslandHousesVersion = 79;
	public const int RegionalQuickCleanupVersion = 80;
	public const int RegionalPotsVersion = 81;
	public const int RegionalHellforgeVersion = 82;
	public const int RegionalSpreadingGrassVersion = 83;
	public const int RegionalSurfaceOreAndStoneVersion = 84;
	public const int RegionalPlaceFallenLogVersion = 85;
	public const int RegionalTrapsVersion = 86;
	public const int RegionalPilesVersion = 87;
	public const int RegionalGrassWallVersion = 89;
	public const int RegionalSunflowersVersion = 91;
	public const int RegionalPlantingTreesVersion = 92;
	public const int RegionalHerbsVersion = 93;
	public const int RegionalDyePlantsVersion = 94;
	public const int RegionalWebsAndHoneyVersion = 95;
	public const int RegionalWeedsVersion = 96;
	public const int RegionalGlowingMushroomsVersion = 97;
	public const int RegionalJunglePlantsVersion = 98;
	public const int RegionalVinesVersion = 99;
	public const int RegionalFlowersVersion = 100;
	public const int RegionalMushroomsVersion = 101;
	public const int RegionalGemsInIceBiomeVersion = 102;
	public const int RegionalRandomGemsVersion = 103;
	public const int RegionalMossGrassVersion = 104;
	public const int RegionalJungleMudWallsVersion = 105;
	public const int RegionalLarvaVersion = 106;
	public const int RegionalSettleLiquidsAgainVersion = 107;
	public const int RegionalCactusPalmCoralVersion = 108;
	public const int RegionalTileCleanupVersion = 109;
	public const int RegionalLihzahrdAltarsVersion = 110;
	public const int RegionalMicroBiomesVersion = 111;
	public const int RegionalWaterPlantsVersion = 112;
	public const int RegionalStalacVersion = 113;
	public const int RegionalRemoveBrokenTrapsVersion = 114;
	public const int RegionalFinalCleanupVersion = 115;
	public const int GeneratorVersion = RegionalFinalCleanupVersion;
	// 开发版新世界的默认边界单独固定，历史存档沿用已保存的生成版本。
	public const int DefaultWorldVersion = RegionalFinalCleanupVersion;
	internal IEnumerable<Rectangle> InitialStoneStructures => _terrainProfile.RegionAt(0L).StoneStructures;
	internal IReadOnlyList<Point> InitialMushrooms => InitialRegion._mushrooms?.Centers ?? throw new InvalidOperationException("Mushroom stage has not run.");
	public int ActiveVersion { get; }
	internal (Rectangle Underground, Rectangle Hive, Rectangle Bounds, Rectangle Structure, bool Skip) InitialDesert => _terrainProfile.RegionAt(0L).DesertState;

	// 主线程与生成槽使用同一份世界参数，但不共享可变的气候缓存。区域重置种子不决定气候布局。
	internal TerrainProfile RuntimeProfile
	{
		get
		{
			if (_runtimeProfile == null)
			{
				BiomeStream biomes = new(_seed, _settings.Crimson);
				_runtimeProfile = new TerrainProfile(_seed, _maxTilesY, biomes)
				{
					Regions = _terrainProfile.Regions,
					PublishedLevels = PublishedLevels
				};
				biomes.SnowTerrain = _runtimeProfile;
			}
			return _runtimeProfile;
		}
	}

	internal (long Center, int Radius, int Level)? FindConchOcean(long playerX, int direction)
	{
		// 与海盆生成共用气候格。只查坐标，不创建沿途区域或请求区块。
		TerrainProfile profile = RuntimeProfile;
		TerrainRegionSettings settings = profile.Regions!;
		const int maxSources = 128;
		const int step = BiomeStream.RegionWidth;
		long index = ChunkGeometry.FloorDiv(playerX, step);
		(long, int, int)? target = null;
		for (int offset = 0; offset < maxSources; offset++)
		{
			Int128 axis = ((Int128)index + direction * offset) * step + step / 2;
			if (axis < (Int128)long.MinValue + Math.Max(440, BiomeStream.MaxBeachRadius) || axis > (Int128)long.MaxValue - Math.Max(440, BiomeStream.MaxBeachRadius)) break;
			long center = (long)axis;
			BiomeSegment ocean = profile.ClimateAt(center);
			if (ocean.Type != BiomeType.Ocean) continue;
			int radius = BiomeStream.OceanExtent(settings, center).Radius;
			if ((axis - playerX) * direction <= radius) continue;
			target = (center, radius, BeachesPass.OceanBasin.SeaLevel(profile, ocean));
			break;
		}
		return target;
	}

	internal RegionalTerrain InitialRegion => _terrainProfile.RegionAt(0L);
	public DungeonEntranceIndex? DungeonEntrances => _terrainProfile.DungeonEntrances;
	internal WorldDepthLevels? PublishedLevels => _terrainProfile.PublishedLevels;
	internal int InitialJungleExit => _terrainProfile.RegionAt(0L).JungleExit;

	/// <summary>
	/// 使用WorldGenSettings构造，集中注入生成参数。
	/// </summary>
	public ChunkGenerator(WorldGenSettings settings) : this(settings, null)
	{
	}

	internal TerrainProfile Profile => _terrainProfile;

	// 只共享已确定的世界参数与线程安全的入口索引。区域发布链、群系缓存和Pass实例由各执行槽独占。
	internal ChunkGenerator(ChunkGenerator source) : this(source._settings, source)
	{
	}

	private ChunkGenerator(WorldGenSettings settings, ChunkGenerator? source)
	{
		_settings = settings;
		if (settings.GeneratorVersion != GeneratorVersion)
			throw new ArgumentOutOfRangeException(nameof(settings), "Unsupported terrain generator version.");
		if (settings.Regions == null)
			throw new ArgumentException("Regional generators require world creation region settings.", nameof(settings));
		ActiveVersion = settings.GeneratorVersion;
		_seed = settings.Seed;
		_maxTilesY = settings.MaxTilesY;
		_worldSurfaceBase = settings.WorldSurface;
		_rockLayerBase = settings.RockLayer;
		_waterLine = settings.WaterLine;
		_lavaLine = settings.LavaLine;

		if (source == null) BiomeRegistry.RegisterVanillaBiomes();

		_biomeStream = new BiomeStream(settings.Seed, settings.Crimson);

		_terrainProfile = new TerrainProfile(settings.Seed, _maxTilesY, _biomeStream)
		{
			// 初始建图与远区重载在此绑定一次，后台执行槽只共享绑定结果。
			Regions = source?.Profile.Regions ?? settings.Regions.StructureAdapter?.BindGenerationTiles(settings.Regions) ?? settings.Regions,
			DungeonEntrances = settings.DungeonEntrances
		};

		if (settings.Regions is { } regionSettings)
		{
			WorldDepthLevels levels = source?.PublishedLevels ?? regionSettings.PublishedLevels ?? TerrainPass.InitialLevels(_terrainProfile);
			_terrainProfile.PublishedLevels = levels;
			(_worldSurfaceBase, _rockLayerBase, _waterLine, _lavaLine) = (levels.Surface, levels.Rock, levels.Water, levels.Lava);
		}
		_biomeStream.SnowTerrain = _terrainProfile;
		_biomeBlender = new BiomeBlender(_biomeStream);


		_pipeline = BuildPipeline();
	}

	public ChunkData Generate(ChunkCoord coord, ChunkGeometry geometry)
	{
		return GenerateUpToStage(coord, geometry, ChunkGenerationStage.Complete);
	}

	/// <summary>
	/// 生成Chunk到指定阶段。如果Chunk已达到或超过该阶段，直接返回。
	/// 支持从已有ChunkData继续生成（断点恢复）。
	/// </summary>
	public ChunkData GenerateUpToStage(ChunkCoord coord, ChunkGeometry geometry,
		ChunkGenerationStage targetStage, ChunkData? existingChunk = null) =>
		GenerateUpToStage(coord, geometry, targetStage, existingChunk, null);

	internal ChunkData GenerateUpToStage(ChunkCoord coord, ChunkGeometry geometry,
		ChunkGenerationStage targetStage, ChunkData? existingChunk, TileSnapshot[]? spawnInput, Action<int>? initialPassStarting = null)
	{
		ChunkData chunk = existingChunk ?? new ChunkData(coord, geometry.Width, geometry.Height);

		// 版本不匹配时强制重生成
		if (chunk.Generated) return chunk;

		if (existingChunk != null && chunk.GeneratorVersion != ActiveVersion && chunk.GenerationStage != ChunkGenerationStage.Uninitialized)
			throw new InvalidOperationException("Cannot resume a partial chunk from a different generator version.");

		if (chunk.GeneratorVersion != ActiveVersion)
		{
			chunk.GenerationStage = ChunkGenerationStage.Uninitialized;
			chunk.GeneratorVersion = ActiveVersion;
		}

		if (ChunkGenerationStages.IsOrAfter(chunk.GenerationStage, targetStage))
		{
			return chunk;
		}

		ChunkGenContext ctx = new(coord, geometry, chunk, _seed, _biomeStream,
			_maxTilesY, _worldSurfaceBase, _rockLayerBase, _waterLine, _lavaLine,
			_terrainProfile, _biomeBlender) { SpawnInput = spawnInput, InitialPassStarting = initialPassStarting };

		// 设置默认地表后处理修正器
		// 默认为空，其他Mod可通过ctx.SurfaceModifier注入自定义修正
		ctx.SurfaceModifier = null;

		_pipeline.ExecuteUpToCategory(ctx, chunk.GenerationStage, targetStage);

		chunk.GenerationStage = targetStage;
		chunk.GeneratorVersion = ActiveVersion;

		if (targetStage == ChunkGenerationStage.Complete)
		{
			chunk.Generated = true;
		}

		chunk.Dirty = true;
		return chunk;
	}

	/// <summary>
	/// 连续模式合并海沙和海滩，母本保留两个观察点。Reset、Spawn Point和Guide由原版执行。
	/// </summary>
	private ChunkGenPipeline BuildPipeline()
	{
		ChunkGenPipeline pipeline = new();


		pipeline.AddStage(ChunkGenerationStage.TerrainShape,
			new TerrainPass(),
			new DunesPass());
		pipeline.AddStage(ChunkGenerationStage.TerrainShape,
			new SandPatchesPass(),
			new TunnelsPass(),
			new MountCavesPass(),
			new DirtWallBackgroundsPass(),
			new RocksInDirtPass(),
			new DirtInRocksPass(),
			new ClayPass(),
			new SmallHolesPass(true),
			new DirtLayerCavesPass(true),
			new RockLayerCavesPass(true),
			new SurfaceCavesPass(true),
			new WavyCavesPass(),
			new IceBiomePass(),
			new GrassPass(true),
			new JunglePass(),
			new MudCavesToGrassPass(),
			new FullDesertPass(),
			new FloatingIslandsPass(),
			new MushroomPatchesPass(),
			new MarblePass(),
			new GranitePass(),
			new DirtToMudPass(),
			new SiltPass(),
			new ShiniesPass(),
			new WebsPass(),
			new UnderworldPass(),
			new CorruptionPass(),
			new LakesPass());

		pipeline.AddStage(ChunkGenerationStage.StructureAndMacro,
			new DungeonPass(),
			new SlushPass(),
			new MountainCavesPass(),
			new BeachesPass(),
			new GemsPass(),
			new GravitatingSandPass(),
			new OceanCavesPass(),
			new ShimmerPass(RegionalShimmerVersion),
			new CleanUpDirtPass(RegionalCleanUpDirtVersion),
			new PyramidsPass(),
			new DirtRockWallRunnerPass(),
			new LivingTreesPass(RegionalLivingTreesVersion),
			new LivingTreesPass(RegionalWoodTreeWallsVersion, woodTreeWalls: true),
			new AltarsPass(),
			new WetJunglePass(),
			new JungleTemplePass(RegionalJungleTempleVersion),
			new HivesPass(RegionalHivesVersion),
			new JungleChestsPass(RegionalJungleChestsVersion));
		// 母本在两次沉降前转换蜂蜜世界的材质。正式路径保留转换，不启动全图沉降。
		bool beeMaterials = _terrainProfile.Regions?.NotTheBees == true;
		if (beeMaterials) pipeline.AddStage(ChunkGenerationStage.StructureAndMacro, new BeeMaterialPass(RegionalSettleLiquidsVersion));
		pipeline.AddStage(ChunkGenerationStage.StructureAndMacro,
			new RemoveWaterFromSandPass(),
			new OasisPass(),
			new ShellPilesPass(RegionalShellPilesVersion),
			new SmoothWorldPass(RegionalSmoothWorldVersion),
			new WaterfallsPass());
		if (beeMaterials) pipeline.AddStage(ChunkGenerationStage.StructureAndMacro, new BeeMaterialPass(RegionalIceVersion));
		pipeline.AddStage(ChunkGenerationStage.StructureAndMacro, new IcePass(), new WallVarietyPass());
		if (beeMaterials) pipeline.AddStage(ChunkGenerationStage.StructureAndMacro, new BeeMaterialPass(RegionalLifeCrystalsVersion));
		pipeline.AddStage(ChunkGenerationStage.StructureAndMacro,
			new LifeCrystalsPass(),
			new StatuesPass(RegionalStatuesVersion),
			new BuriedChestsPass(RegionalBuriedChestsVersion),
			new SurfaceChestsPass(RegionalSurfaceChestsVersion),
			new JungleChestsPass(RegionalJungleChestsPlacementVersion),
			new WaterChestsPass(RegionalWaterChestsVersion),
			new SpiderCavesPass(RegionalSpiderCavesVersion),
			new GemCavesPass(RegionalGemCavesVersion),
			new MossPass(RegionalMossVersion),
			new JungleTemplePass(JungleTemplePass.Observation.Furnishing, RegionalTempleVersion),
			new CaveWallsPass(RegionalCaveWallsVersion),
			new JungleTreesPass(RegionalJungleTreesVersion),
			new FloatingIslandsPass(houseBoundary: true),
			new QuickCleanupPass(RegionalQuickCleanupVersion),
			new PotsPass(RegionalPotsVersion),
			new UnderworldPass(RegionalHellforgeVersion),
			new SpreadingGrassPass(_terrainProfile.Regions?.Remix == true),
			new SurfaceOreAndStonePass(RegionalSurfaceOreAndStoneVersion),
			new PlaceFallenLogPass(RegionalPlaceFallenLogVersion),
			new TrapsPass(RegionalTrapsVersion),
			new PilesPass(RegionalPilesVersion));

		pipeline.AddStage(ChunkGenerationStage.ResourceAndObject,
			new GrassWallPass());

		pipeline.AddStage(ChunkGenerationStage.SurfaceDecoration,
			new SunflowersPass(),
			new PlantingTreesPass(RegionalPlantingTreesVersion),
			new HerbsPass(),
			new DyePlantsPass(),
			new WebsAndHoneyPass(),
			new WeedsPass(),
			new GlowingMushroomsPass(),
			new JunglePlantsPass(),
			new VinesPass(),
			new FlowersPass(),
			new MushroomsPass(),
			new GemsInIceBiomePass(),
			new RandomGemsPass(),
			new MossGrassPass(),
			new MudWallsInJunglePass(),
			new HivesPass(HivesPass.Observation.Larva, RegionalLarvaVersion));
		if (beeMaterials) pipeline.AddStage(ChunkGenerationStage.SurfaceDecoration, new BeeMaterialPass(RegionalSettleLiquidsAgainVersion));
		pipeline.AddStage(ChunkGenerationStage.SurfaceDecoration,
			new CactusPalmCoralPass(RegionalCactusPalmCoralVersion),
			new TileCleanupPass(RegionalTileCleanupVersion),
			new JungleTemplePass(JungleTemplePass.Observation.Altars, RegionalLihzahrdAltarsVersion),
			new MicroBiomesPass(RegionalMicroBiomesVersion),
			new WaterPlantsPass(RegionalWaterPlantsVersion),
			new StalacPass(),
			new RemoveBrokenTrapsPass(),
			new FinalCleanupPass(RegionalFinalCleanupVersion));
		ChunkGenTasks.Bind(pipeline);
		return pipeline;
	}
}
