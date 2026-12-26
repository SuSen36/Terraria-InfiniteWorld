using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using Microsoft.Xna.Framework;
using Newtonsoft.Json.Linq;
using Terraria;
using Terraria.Chat;
using Terraria.DataStructures;
using Terraria.GameContent.Generation;
using Terraria.GameContent.NetModules;
using Terraria.ID;
using Terraria.IO;
using Terraria.Localization;
using Terraria.Map;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;
using Terraria.ModLoader.IO;
using Terraria.Net.Sockets;
using Terraria.WorldBuilding;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.Compat;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using FileUtilities = Terraria.Utilities.FileUtilities;
using StoneRectangle = System.Drawing.Rectangle;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// 无限世界核心系统。管理滑动窗口、chunk生成/加载/卸载/持久化、
/// 世界特征扫描、自动保存、边界控制和多人同步等全部逻辑。
/// </summary>
public sealed partial class InfiniteWorldSystem : ModSystem
{
	private const int DataVersion = 3;
	private const string SaveMagic = "TIW";
	private const int RespawnWindowPaddingTiles = 10;
	private const int TravelRetryTicks = 5;
	private static readonly RegionalStructureAdapter StructureAdapter = new();
	private TerrainRegionSettings? _regionSettings;
	private const string RegionSettingsKey = "terrainRegionSettings";
	/// <summary>窗口状态同步间隔（tick）。</summary>
	private const int WindowSyncIntervalTicks = 300;
	private const int PreloadRefreshTicks = 30;
	private const int LiquidCrossViewEdgePadding = 8;
	private const long UnassignedNpcSpawnLimitView = long.MinValue;
	private const string WorldRevisionKey = "vanillaWorldRevision";
	private const string WorldIdentityKey = "vanillaWorldId";
	private readonly object _layoutSaveLock = new();
	private sealed record WorldSaveCapture(ActiveWindow Layout, GlobalTilePosition Spawn, WorldSavePair Files)
	{
		internal int WorldId { get; } = Main.worldID;
	}
	[ThreadStatic] private static WorldSaveCapture _savingWorld;
	private bool _loadedWorldLayout;
	private const string WorldSpawnGlobalXKey = "worldSpawnGlobalX";
	private const string WorldSpawnTileYKey = "worldSpawnTileY";
	/// <summary>触发重定位的最小chunk数，按chunk几何派生而非绝对图格。</summary>
	private const int RecenterThresholdChunks = 4;
	/// <summary>单次重定位位移上限的chunk数。</summary>
	private const int RecenterShiftChunks = 10;
	/// <summary>预加载阈值在原位预留的chunk数。</summary>
	private const int DynamicBoundaryPaddingChunks = 4;
	private static long[] _npcSpawnLimitViewOrigins = Array.Empty<long>();
	private static bool UsesRemoteWindowState => Main.netMode == NetmodeID.MultiplayerClient;
	private readonly ChunkGeometry _geometry = new();
	private readonly DynamicWorldBoundaryController _boundaries;
	private readonly DirtyChunkTracker _dirtyChunks = new();
	private ActiveWindow? _window;
	private IChunkStore? _store;
	private IChunkGenerator? _generator;
	private List<(Tile Tile, TileSnapshot Final)>? _pendingSpawnDecoration;
	/// <summary>异步生成泵。与_generator同生命周期，负责把阻塞生成移出主线程。</summary>
	private AsyncChunkGenerationPump? _chunkPump;
	private const int DiagnosticIntervalTicks = 600;
	private int _pumpStatsLogTimer;
	private readonly Dictionary<ChunkCoord, string> _failedGeneration = new();
	private readonly Dictionary<int, GenerationAlert> _generationAlerts = new();
	private readonly record struct GenerationAlert(ISocket? Socket, ChunkCoord Coord, uint? Since, uint Last, bool Reminded);
	private readonly Dictionary<(LayoutWait Reason, int Player), uint> _layoutWaitLogs = new();
	private readonly HashSet<ChunkCoord> _generatedChunks = new();
	private readonly PlayerChunkDemand _playerDemand;
	private readonly List<ChunkCoord> _demandSources = new();
	private bool _pendingLayoutSections;
	private int _preloadCountdown;
	private ActiveWindow? _boundaryCoverageLayout;
	private bool _initialized;
	private bool _leftEdgeGenerated;
	private bool _rightEdgeGenerated;
	private bool _lastSyncedLeftEdgeGenerated;
	private bool _lastSyncedRightEdgeGenerated;
	private int _windowSyncTimer;
	private long _layoutRevision;
	private long _receivedLayoutRevision = -1;
	private (long Revision, byte[] Bytes, int Next) _layoutFragments;
	private GlobeIndex _globes = new();
	private bool _importLegacyGlobes;
	private ActiveWindow? _lastSyncedLayout;
	private bool _pendingLoadedWorldChunking;
	private bool _clientIsInfiniteWorld;
	private bool _hasWorldSpawn;
	private long _worldSpawnGlobalX;
	private int _worldSpawnTileY;

	[ThreadStatic]
	private static int _modTileCheckDepth;

	[ThreadStatic]
	private static int _spawnContextDepth;

	[ThreadStatic]
	private static PlayerSpawnContext _currentSpawnContext;

	[ThreadStatic]
	private static int _currentSpawningPlayer = -1;

	private delegate void CheckModTileOrig(int i, int j, int type);
	private delegate void CheckModTileHook(CheckModTileOrig orig, int i, int j, int type);

	private int RecenterThresholdTiles => RecenterThresholdChunks * _geometry.Width;

	public InfiniteWorldSystem()
	{
		_boundaries = new DynamicWorldBoundaryController(RecenterThresholdTiles);
		_playerDemand = new PlayerChunkDemand(_geometry, RecenterThresholdChunks);
	}

	internal bool IsInfiniteWorld => UsesRemoteWindowState
		? _clientIsInfiniteWorld
		: InfiniteWorldCreationSystem.IsInfiniteWorld(Main.ActiveWorldFileData);

	private delegate void WriteTagOrig(TagCompound root, Stream stream, bool compress);
	private delegate void WriteTagHook(WriteTagOrig orig, TagCompound root, Stream stream, bool compress);

	private void WriteWorldTag(WriteTagOrig orig, TagCompound root, Stream stream, bool compress)
	{
		bool infiniteHeader = compress && root.TryGet("0header", out TagCompound header) &&
			header.TryGet("modHeaders", out TagCompound headers) && headers.TryGet(FullName, out TagCompound marker) &&
			HasInfiniteWorldHeaderTag(marker);
		// tML会捕获单个系统的保存异常。缺少世界头或本次布局都不能发布为正本。
		if (_savingWorld is WorldSaveCapture save && compress && root.ContainsKey("0header") && root.ContainsKey("modData") &&
			(!infiniteHeader || !root.GetList<TagCompound>("modData").Any(entry =>
				entry.GetString("mod") == Mod.Name && entry.GetString("name") == Name &&
				entry.TryGet("data", out TagCompound data) && data.ContainsKey(WorldRevisionKey) &&
				data.GetLong(WorldRevisionKey) == Main.WorldFileMetadata.Revision && data.GetInt(WorldIdentityKey) == save.WorldId)))
			throw new InvalidDataException("Infinite world layout was not exported. Refusing to replace .twld.");
		if (infiniteHeader)
		{
			// TagIO逐个写入帧平面的int。先合并小写入，再压缩同一份大端NBT，保留tML的写回与回读校验。
			Stopwatch timer = Stopwatch.StartNew();
			long tagTicks;
			using (GZipStream gzip = new(stream, CompressionLevel.Fastest, leaveOpen: true))
			{
				WorldTagBuffer buffered = new(gzip);
				using (buffered) orig(root, buffered, false);
				tagTicks = timer.ElapsedTicks - buffered.OutputTicks;
			}
			timer.Stop();
			double tagMs = tagTicks * 1000d / Stopwatch.Frequency;
			Mod.Logger.Debug($"World tag compression: {timer.ElapsedMilliseconds} ms. nbt={tagMs:F1} gzipAndOutput={timer.Elapsed.TotalMilliseconds - tagMs:F1} ms");
		}
		else
			orig(root, stream, compress);
	}

	public override void Load()
	{
		Mod.Logger.Debug($"LiquidData snapshot ID range: 0..{TileSnapshotAdapter.MaxLiquidType}.");
		LoadMapLighting();
		RegisterGameplayCompatibilityHooks();
		RegisterTownNpcHomeHooks();
		WriteTagOrig writeTag = TagIO.ToStream;
		MonoModHooks.Add(writeTag.Method, new WriteTagHook(WriteWorldTag));
		On_Sign.TextSign += OnSignTextChanged;

		On_WorldGen.GrowCactus += GrowCactusDetour;
		CheckModTileOrig checkModTile = TileLoader.CheckModTile;
		MonoModHooks.Add(checkModTile.Method, new CheckModTileHook(CheckModTileDetour));
		On_StructureMap.CanPlace_Rectangle_BooleanArray_int += StructureCanPlaceDetour;
		On_NetLiquidModule.CreateAndBroadcastByChunk += BroadcastLiquidsDetour;
		On_Liquid.Update += LiquidUpdateDetour;
	}

	public override void ClearWorld()
	{
		ClearNpcProjections();
		MagicStorageCompat.Instance?.ClearWorld();
		ImproveGameCompat.Instance?.ClearWorld();
		_globes = new();
		_importLegacyGlobes = false;
		_pylonTrips.Clear();
		_randomTeleports.Clear();
		_localPylonTrip = null;
		_pylonIndex.Clear();
		_unloadedPylons.Clear();
		_incomingPylons.Clear();
		_mapPylons = Array.Empty<PylonMarker>();
		_pylonsDirty = false;
		using MapLightTransition mapLightTransition = Main.dedServ ? default : new(this, waitForLocalPlayer: false);

		_dungeonEntrances = null;
		_visitedDungeonEntrances.Clear();
		_visibleDungeonEntrances.Clear();
		_dungeonNpcEntranceWindow = null;
		_regionSettings = null;
		_pendingSpawnDecoration = null;
		_window = null;
		_store = null;
		_generator = null;
		_chunkPump?.Dispose();
		_chunkPump = null;
		ResetNpcSpawnLimitViews();
		VanillaPersistenceAdapter.ResetWorldState();
		_dirtyChunks.Clear();
		_invasions.Clear();
		_armies.Clear();
		_activeArmy = null;
		_armySyncPending = false;
		_displayedBattle = null;
		_rosterWindow = null;
		_townRoster = [];
		_iconSource = null;
		_residentIcons.Clear();
		_rosterBuffer.Clear();
		_residentsByType.Clear();
		_visibleHeads.Clear();
		_storedResidents.Clear();
		_projectedInvasion = null;
		PendingInvasionItem = 0;
		_invasionTargetX = null;
		_coastCheck = default;
		_coastWindow = null;
		_coasts = default;
		_visualRanges = default;
		_visualEdits.Clear();
		Array.Clear(_spreadSources);
		lock (_stripeRanges)
			_stripeRanges.Clear();
		_potionRequest = null;
		_potionLighting = null;
		_invasionSender = -1;
		_hardmodeWindow = null;
		_completedHardmodeWindow = null;
		_generatedChunks.Clear();
		_activeLiquidOffsets.Clear();
		_demandSources.Clear();
		_playerDemand.Refresh(_demandSources, 0);
		_joinRequests.Clear();
		_joinChunks.Clear();
		_pendingLayoutSections = false;
		_preloadCountdown = 0;
		_layoutRevision = 0;
		_receivedLayoutRevision = -1;
		_layoutFragments = default;
		_outgoingLayout = null;
		_lastLayoutAttempt = null;
		_layoutWaitLogs.Clear();
		_failedGeneration.Clear();
		_generationAlerts.Clear();
		_pumpStatsLogTimer = 0;
		InvalidateBoundaryCoverage();
		_initialized = false;
		_leftEdgeGenerated = false;
		_rightEdgeGenerated = false;
		_lastSyncedLeftEdgeGenerated = false;
		_lastSyncedRightEdgeGenerated = false;
		_windowSyncTimer = 0;
		_lastSyncedLayout = null;
		_pendingLoadedWorldChunking = false;
		_clientIsInfiniteWorld = false;
		_hasWorldSpawn = false;
		_worldSpawnGlobalX = 0L;
		_worldSpawnTileY = 0;
		_boundaries.RestoreFinite();
	}

	public override void OnWorldLoad()
	{
		_loadedWorldLayout = false;
		if (!IsInfiniteWorld)
		{
			return;
		}

		EnsureRuntime();
	}

	public override void PostWorldLoad()
	{
		if (!IsInfiniteWorld)
		{
			return;
		}

		if (Main.netMode != NetmodeID.MultiplayerClient)
		{
			if (!_loadedWorldLayout)
				throw new InvalidDataException("Infinite world layout is missing. Restore the matching .wld and .twld files.");
			MagicStorageCompat.Instance?.FinishWorldLoad(_window!);
			if (_importLegacyGlobes) ImproveGameCompat.Instance?.ImportLegacy(_globes, _window!);
			ImproveGameCompat.Instance?.Project(_window!, (_globes, _dungeonEntrances));
			_pendingLoadedWorldChunking = true;
		}
	}

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "skipFramingDuringGen")]
	private static extern ref bool SkipFramingDuringGen(WorldGen? owner);

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "mossType")]
	private static extern ref int[] MossType(WorldGen? owner);

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "neonMossType")]
	private static extern ref ushort NeonMossType(WorldGen? owner);

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "mergeUp")]
	private static extern ref bool MergeUp(WorldGen? owner);

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "mergeDown")]
	private static extern ref bool MergeDown(WorldGen? owner);

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "mergeLeft")]
	private static extern ref bool MergeLeft(WorldGen? owner);

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "mergeRight")]
	private static extern ref bool MergeRight(WorldGen? owner);

	public override void PostWorldGen()
	{
		if (!IsInfiniteWorld)
		{
			return;
		}

		if (_pendingSpawnDecoration != null)
		{
			foreach ((Tile tile, TileSnapshot final) in _pendingSpawnDecoration) TileSnapshotAdapter.Apply(tile, final);
			_pendingSpawnDecoration = null;
		}
		EnsureRuntime();
		if (_initialized)
		{
			return;
		}

		TryCaptureWorldSpawnTruthFromMain();
		// 原版出生点和初始NPC仍需使用建图期间的特殊种子标志及随机流。
		if (_generator is ChunkGenerator generator)
		{
			WorldGen.notTheBees = false;
			WorldGen.getGoodWorldGen = false;
			WorldGen.noTileActions = false;
			Main.tileSolid[659] = true;
			Main.tileSolid[GenVars.crackedType] = true;
			Main.tileSolid[484] = true;
			WorldGen.gen = false;
			RegionalStructureAdapter.PublishFinalRandom(generator);
			Main.AnglerQuestSwap();
			SkipFramingDuringGen(null) = false;
		}
		_initialized = true;
		ImproveGameCompat.Instance?.Project(_window!, (_globes, _dungeonEntrances));
		RefreshDynamicBoundaryCoverage();
		_lastSyncedLayout = _window;
	}

	public override void ModifyWorldGenTasks(List<GenPass> tasks, ref double totalWeight)
	{
		if (IsInfiniteWorld)
		{
			GenPass reset = tasks.Single(pass => pass.Name == "Reset");
			GenPass spawn = tasks.Single(pass => pass.Name == "Spawn Point");
			GenPass guide = tasks.Single(pass => pass.Name == "Guide");
			double terrainWeight = tasks.Where(pass => pass != reset && pass != spawn && pass != guide).Sum(pass => pass.Weight);
			tasks.Clear();
			tasks.Add(reset);
			tasks.Add(new PassLegacy("InfiniteWorld Initial Generation", (progress, _) => FillInitialWindowTerrain(progress), terrainWeight));
			tasks.Add(spawn);
			tasks.Add(guide);
			totalWeight = tasks.Sum(pass => pass.Weight);
		}
	}

	public static TerrainRegionSettings CaptureTerrainRegionSettings()
	{
		GameConfiguration dunes = GenVars.configuration.GetPassConfiguration("Dunes");
		WorldGenRange count = dunes.Get<WorldGenRange>("Count");
		WorldGenRange marble = GenVars.configuration.GetPassConfiguration("Marble").Get<WorldGenRange>("Count");
		WorldGenRange granite = GenVars.configuration.GetPassConfiguration("Granite").Get<WorldGenRange>("Count");
		JToken biome = GenVars.configuration.Get<JObject>("Biomes")["DunesBiome"]!;
		WorldGenRange width = biome["SingleDunesWidth"]!.ToObject<WorldGenRange>()!;
		int[] statues = GenVars.statueList?.Select(point => (ushort)point.X | (point.Y << 16)).ToArray() ?? Array.Empty<int>();
		Dictionary<ushort, string>? tileNames = null;
		foreach (int value in statues.Append(GenVars.copper).Append(GenVars.iron).Append(GenVars.silver).Append(GenVars.gold).Append(GenVars.jungleHut))
		{
			ushort type = (ushort)value;
			if (type >= TileID.Count && TileLoader.GetTile(type) != null)
				(tileNames ??= new())[type] = new TileDefinition(type).ToString();
		}
		return new TerrainRegionSettings(WorldGen._lastSeed, Main.maxTilesX, Main.maxTilesY, GenVars.leftBeachEnd, GenVars.rightBeachStart,
			GenVars.configuration.GetPassConfiguration("Terrain").Get<int>("FlatBeachPadding"), GenVars.jungleOriginX, GenVars.snowOriginLeft,
			GenVars.snowOriginRight, count.ScaledMinimum, count.ScaledMaximum, dunes.Get<double>("ChanceOfPyramid"), width.ScaledMinimum,
			width.ScaledMaximum, biome.Value<double>("HeightScale"), WorldGen.drunkWorldGen, WorldGen.remixWorldGen, WorldGen.getGoodWorldGen,
			WorldGen.tenthAnniversaryWorldGen, GenVars.maxTunnels - 1 - GenVars.numTunnels, WorldGen.dontStarveWorldGen, GenVars.dungeonSide, WorldGen.notTheBees,
			GenVars.configuration.Get<JObject>("Biomes")["DesertBiome"]?.Value<double?>("ChanceOfEntrance") ?? 0.3333, WorldGen.crimson, GenVars.crimsonLeft,
			marble.ScaledMinimum, marble.ScaledMaximum, granite.ScaledMinimum, granite.ScaledMaximum,
			(ushort)GenVars.copper, (ushort)GenVars.iron, (ushort)GenVars.silver, (ushort)GenVars.gold)
		{
			AllOreVariants = true,
			StructureAdapter = StructureAdapter,
			MicroBiomes = CaptureMicroBiomeSettings(),
			BastCount = GenVars.extraBastStatueCount,
			BastLimit = GenVars.extraBastStatueCountMax,
			DungeonLocation = GenVars.dungeonLocation,
			JungleHut = GenVars.jungleHut,
			NoTraps = WorldGen.noTrapsWorldGen,
			UnderworldChests = GenVars.hellChestItem is [int first, int second, int third, int fourth, int fifth]
				? new UnderworldChestOrder(first, second, third, fourth, fifth) : null,
			UnderworldChestIndex = GenVars.hellChest,
			BeachBordersWidth = GenVars.beachBordersWidth,
			OrePatchCapacity = GenVars.maxOrePatch,
			JungleMinX = GenVars.jungleMinX,
			JungleMaxX = GenVars.jungleMaxX,
			InitialTileCount = WorldGen.numTileCount,
			Halloween = Main.halloween,
			WorldGenActive = WorldGen.gen,
			GeneratingWorld = WorldGen.generatingWorld,
			LiquidServerMode = Main.netMode == NetmodeID.Server,
			ReducedMaxLiquids = Main.Setting_UseReducedMaxLiquids,
			StatueTiles = statues,
			TileNames = tileNames,
			VanillaTileCount = TileID.Count,
			TrappedStatues = GenVars.StatuesWithTraps?.ToArray() ?? Array.Empty<int>(),
			JungleItemCount = GenVars.JungleItemCount,
			StarGameMultiplier = Main.starGame ? Main.starGameMath(0.2) : 1.0,
			GeneratedShadowKey = GenVars.generatedShadowKey
		};
	}

	private static WorldGenSettings CaptureWorldSettings(int generatorVersion, DungeonEntranceIndex? dungeonEntrances = null)
	{
		int height = Main.maxTilesY;
		int surface = (int)(height * 0.3);
		int rock = (int)(surface + height * 0.2);
		int seed = Main.ActiveWorldFileData?.Seed ?? Main.worldID;
		bool bothEvils = InfiniteWorldCreationSystem.CreatingBothEvils;
		return new WorldGenSettings(seed, surface, rock, height, WorldGen.crimson, generatorVersion)
		{
			DungeonEntrances = dungeonEntrances,
			Regions = CaptureTerrainRegionSettings() with { BothEvils = bothEvils, ResetSolidity = (bool[])Main.tileSolid.Clone() }
		};
	}

	private void FillInitialWindowTerrain(GenerationProgress progress)
	{
		long stageStart = Stopwatch.GetTimestamp();
		_dungeonEntrances ??= new(Main.maxTilesX, Main.maxTilesY);
		WorldGenSettings settings = CaptureWorldSettings(ChunkGenerator.DefaultWorldVersion, _dungeonEntrances);
		_regionSettings = settings.Regions;
		_chunkPump?.Dispose();
		_chunkPump = null;
		ChunkGenerator generator = new(settings);
		if (_regionSettings != null && generator.PublishedLevels is WorldDepthLevels levels)
			_regionSettings = _regionSettings with { PublishedLevels = levels };
		_generator = generator;
		if (settings.Regions != null)
		{
			RegionalTerrain region = generator.InitialRegion;
			(Main.worldSurface, Main.rockLayer) = region.WorldLayers;
			(GenVars.worldSurface, GenVars.worldSurfaceLow, GenVars.worldSurfaceHigh,
				GenVars.rockLayer, GenVars.rockLayerLow, GenVars.rockLayerHigh, GenVars.waterLine, GenVars.lavaLine) = region.TerrainPassLayers;
		}
		else (Main.worldSurface, Main.rockLayer) = (settings.WorldSurface, settings.RockLayer);
		EnsureRuntime();
		VanillaPersistenceAdapter.InitialWaveQueueOrder waveQueue = new(_window!, Main.maxTilesX);
		List<ChunkCoord> coords = new(EnumerateActiveChunks());
		progress.Message = $"0/{coords.Count}";
		IReadOnlyList<ChunkGenPass> passes = generator.Passes;
		double totalPassWeight = passes.Sum(pass => pass.Weight);
		double[] passStarts = new double[passes.Count];
		double completedWeight = 0;
		for (int index = 0; index < passes.Count; index++)
		{
			passStarts[index] = totalPassWeight > 0 ? completedWeight / totalPassWeight : (double)index / passes.Count;
			completedWeight += passes[index].Weight;
		}
		int completedChunks = 0;
		Action<int> reportPass = index =>
		{
			progress.Set((completedChunks + passStarts[index]) / coords.Count);
			if (completedChunks == 0)
				progress.Message = $"0/{coords.Count} · {passes[index].Name} ({index + 1}/{passes.Count})";
		};
		Dictionary<(long, int), StoredChest> chests = new();
		Liquid.numLiquid = LiquidBuffer.numLiquidBuffer = 0;
		List<StructureOrigin> initialIslands = new();
		Stopwatch clock = Stopwatch.StartNew();
		long setupMs = (long)Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
		long firstChunkMs = 0, secondChunkMs = 0, previousChunkEnd = 0, maxRemainingMs = 0;
		ChunkCoord slowestOwner = default;
		// 原版选点会把树枝当作地面。保留装饰前的占用和液体状态，原版初始化结束后补投影差异格。
		TileSnapshot[] spawnInput = new TileSnapshot[_geometry.Width * _geometry.Height];
		_pendingSpawnDecoration = new();
		RegionalTerrain initial = generator.InitialRegion;
		for (int i = 0; i < coords.Count; i++)
		{
			int top = _geometry.GetChunkStartY(coords[i]);
			bool captureSpawn = top <= Main.worldSurface || initial.Settings.Remix;
			ChunkData chunk = generator.GenerateUpToStage(coords[i], _geometry, ChunkGenerationStage.Complete, null, captureSpawn ? spawnInput : null, reportPass);
			ApplyChunk(chunk);
			if (captureSpawn) CollectSpawnEdits(chunk, top);
			foreach (StoredChest chest in chunk.Chests) chests.Add((chest.GlobalX, chest.Y), chest);
			waveQueue.Include(chunk);
			initialIslands.AddRange(chunk.StructureOrigins.Where(origin => origin.Type == StructureType.FloatingIsland));
			SaveChunk(chunk, transferOwnership: true);
			long chunkEnd = clock.ElapsedMilliseconds;
			if (i == 0) firstChunkMs = chunkEnd;
			else if (i == 1 || chunkEnd - previousChunkEnd > maxRemainingMs)
			{
				maxRemainingMs = chunkEnd - previousChunkEnd;
				slowestOwner = coords[i];
				if (i == 1) secondChunkMs = maxRemainingMs;
			}
			previousChunkEnd = chunkEnd;
			completedChunks = i + 1;
			progress.Message = $"{completedChunks}/{coords.Count}";
			if (completedChunks < coords.Count) progress.Set((double)completedChunks / coords.Count);
		}
		MagicStorageCompat.Instance?.RebuildLinks();
		long chunksMs = clock.ElapsedMilliseconds;
		waveQueue.Apply();
		ProjectInitialIslands(_window!, initialIslands, housesComplete: true);
		{
			GenVars.numMushroomBiomes = 0;
			foreach (var center in generator.InitialMushrooms)
			{
				if (!_window!.ContainsGlobal(center.X, center.Y)) continue;
				GenVars.mushroomBiomesPosition[GenVars.numMushroomBiomes++] = new Point(_window.ToLocalX(center.X), center.Y);
			}
		}
		if (settings.Regions != null)
		{
			foreach (StoneRectangle area in generator.InitialRegion._dunes.Value.Structures)
			{
				if (_window!.ContainsGlobal(area.Left, 0) && _window.ContainsGlobal((long)area.Right - 1, 0))
					GenVars.structures.AddStructure(new Rectangle(_window.ToLocalX(area.Left), area.Y, area.Width, area.Height), 20);
			}
		}
		GenVars.JungleX = generator.InitialJungleExit;
		{
			var (underground, hive, bounds, structure, skip) = generator.InitialDesert;
			GenVars.UndergroundDesertLocation = new Rectangle(underground.X, underground.Y, underground.Width, underground.Height);
			GenVars.UndergroundDesertHiveLocation = new Rectangle(hive.X, hive.Y, hive.Width, hive.Height);
			GenVars.desertHiveLeft = bounds.Left;
			GenVars.desertHiveHigh = bounds.Top;
			GenVars.desertHiveRight = bounds.Right - 1;
			GenVars.desertHiveLow = bounds.Bottom - 1;
			GenVars.skipDesertTileCheck = skip;
			GenVars.structures.AddStructure(new Rectangle(structure.X, structure.Y, structure.Width, structure.Height), 10);
		}
		{
			foreach (StoneRectangle area in generator.InitialStoneStructures)
				GenVars.structures.AddStructure(new Rectangle(area.X, area.Y, area.Width, area.Height), 8);
		}
		if (generator.InitialRegion[ChunkGenerator.RegionalDungeonVersion]?.Dungeon is { } dungeon && _window!.ContainsGlobal(dungeon.Entrance.X, dungeon.Entrance.Y))
		{
			Main.dungeonX = _window.ToLocalX(dungeon.Entrance.X);
			Main.dungeonY = dungeon.Entrance.Y;
			GenVars.crackedType = dungeon.CrackedType;
			if (!NPC.AnyNPCs(NPCID.OldMan))
			{
				int slot = NPC.NewNPC(new EntitySource_WorldGen(), Main.dungeonX * 16 + 8, Main.dungeonY * 16, NPCID.OldMan);
				if (slot < Main.maxNPCs)
				{
					NPC oldMan = Main.npc[slot];
					oldMan.homeless = false;
					oldMan.homeTileX = Main.dungeonX;
					oldMan.homeTileY = Main.dungeonY;
					_visitedDungeonEntrances.Add(dungeon.Entrance);
				}
				else Mod.Logger.Warn("The dungeon entrance was generated while all NPC slots were occupied.");
			}
			if (_window.ContainsGlobal(dungeon.Routing.X, dungeon.Routing.Y))
			{
				GenVars.dungeonX = _window.ToLocalX(dungeon.Routing.X);
				GenVars.dungeonY = dungeon.Routing.Y;
			}
		}
		// InitialRegion固定为全局第零区，中心与贝壳起点的区域横坐标即全局横坐标。
		if (generator.InitialRegion[ChunkGenerator.RegionalShimmerVersion]?.ShimmerCenter is { } shimmer && _window!.ContainsGlobal(shimmer.X, shimmer.Y))
		{
			int x = _window.ToLocalX(shimmer.X);
			GenVars.shimmerPosition = new(x, shimmer.Y);
			const int shimmerSpan = 200;
			GenVars.structures.AddProtectedStructure(new Rectangle(x - shimmerSpan / 2, shimmer.Y - shimmerSpan / 2, shimmerSpan, shimmerSpan));
		}
		if (JungleTemplePass.ReadTemple(generator.InitialRegion) is { } temple
			&& _window!.ContainsGlobal(temple.TopLeft.X, temple.TopLeft.Y) && _window.ContainsGlobal(temple.BottomRight.X - 1, temple.BottomRight.Y - 1))
		{
			GenVars.tLeft = _window.ToLocalX(temple.TopLeft.X);
			GenVars.tRight = _window.ToLocalX(temple.BottomRight.X - 1) + 1;
			GenVars.tTop = temple.TopLeft.Y;
			GenVars.tBottom = temple.BottomRight.Y;
			GenVars.tRooms = temple.Rooms;
			GenVars.lAltarX = _window.ToLocalX(temple.Altar.X);
			GenVars.lAltarY = temple.Altar.Y;
		}
		{
			GenVars.numLarva = 0;
			int larvaCapacity = Math.Min(GenVars.larvaX.Length, GenVars.larvaY.Length);
			foreach (GlobalTilePosition larva in HivesPass.ReadHiveLarvae(generator.InitialRegion))
			{
				if (GenVars.numLarva >= larvaCapacity) break;
				if (!_window!.ContainsGlobal(larva.X, larva.Y)) continue;
				GenVars.larvaX[GenVars.numLarva] = _window.ToLocalX(larva.X);
				GenVars.larvaY[GenVars.numLarva++] = larva.Y;
			}
			foreach ((GlobalTilePosition start, int width, int height) in HivesPass.ReadHiveProtectedAreas(generator.InitialRegion))
			{
				if (_window!.ContainsGlobal(start.X, start.Y) && _window.ContainsGlobal(start.X + width - 1, start.Y + height - 1))
					GenVars.structures.AddProtectedStructure(new Rectangle(_window.ToLocalX(start.X), start.Y, width, height));
			}
		}
		{
			GenVars.numJChests = 0;
			foreach ((GlobalTilePosition center, GlobalTilePosition start, int width, int height) in JungleChestsPass.ReadJungleHuts(generator.InitialRegion))
			{
				if (_window!.ContainsGlobal(center.X, center.Y))
				{
					int index = GenVars.numJChests++;
					GenVars.JChestX[index] = _window.ToLocalX(center.X);
					GenVars.JChestY[index] = center.Y;
				}
				if (_window.ContainsGlobal(start.X, start.Y) && _window.ContainsGlobal(start.X + width - 1, start.Y + height - 1))
					GenVars.structures.AddProtectedStructure(new Rectangle(_window.ToLocalX(start.X), start.Y, width, height));
			}
		}
		{
			GenVars.numOasis = 0;
			foreach ((GlobalTilePosition center, int width) in generator.InitialRegion.RequireLayer(ChunkGenerator.RegionalOasisVersion).OasisPositions!)
			{
				if (!_window!.ContainsGlobal(center.X, center.Y)) continue;
				int index = GenVars.numOasis++;
				GenVars.oasisPosition[index] = new Point(_window.ToLocalX(center.X), center.Y);
				GenVars.oasisWidth[index] = width;
			}
		}
		if (generator.InitialRegion[ChunkGenerator.RegionalShellPilesVersion] is { } shells)
		{
			if (_window!.ContainsGlobal(shells.LeftShellStart.X, shells.LeftShellStart.Y))
			{
				GenVars.shellStartXLeft = _window.ToLocalX(shells.LeftShellStart.X);
				GenVars.shellStartYLeft = shells.LeftShellStart.Y;
			}
			if (_window.ContainsGlobal(shells.RightShellStart.X, shells.RightShellStart.Y))
			{
				GenVars.shellStartXRight = _window.ToLocalX(shells.RightShellStart.X);
				GenVars.shellStartYRight = shells.RightShellStart.Y;
			}
		}
		PublishInitialCrackedBricks(generator.InitialRegion, _window!);
		ProjectInitialDecorationState(generator, _window!);
		if (generator.InitialRegion.GrassWallCount is { } count)
		{
			WorldGen.numTileCount = count.Count;
			WorldGen.maxTileCount = count.Limit;
		}
		if (generator.InitialRegion.InitialLateJungleBounds is { } jungle)
		{
			GenVars.jungleMinX = _window!.ToLocalX(jungle.Min);
			GenVars.jungleMaxX = _window.ToLocalX(jungle.Max);
		}
		for (int version = ChunkGenerator.RegionalJungleChestsVersion; version <= generator.ActiveVersion; version++)
			foreach ((ushort type, bool solid) in generator.InitialRegion.SolidityChanges(version)) Main.tileSolid[type] = solid;
		Liquid.quickSettle = false;
		GenVars.JungleItemCount = generator.InitialRegion.InitialJungleLootIndex;
		MicroBiomesPass.State micro = generator.InitialRegion.RequireLayer(ChunkGenerator.RegionalMicroBiomesVersion).Micro;
		if (micro.CaveCountChanged)
			(WorldGen.numTileCount, WorldGen.maxTileCount, WorldGen.rockCount, WorldGen.iceCount, WorldGen.sandCount, WorldGen.lavaCount, WorldGen.shroomCount) = generator.InitialRegion.CaveCounts;
		VanillaPersistenceAdapter.RestoreInitialChests(chests, generator.InitialRegion, _window!);
		foreach ((StoneRectangle bounds, bool protect) in micro.MicroStructures)
		{
			int anchor = Math.Clamp(bounds.X, 0, generator.InitialRegion.Settings.Width - 1);
			Rectangle area = new(_window!.ToLocalX(anchor) + (bounds.X - anchor), bounds.Y, bounds.Width, bounds.Height);
			if (protect) GenVars.structures.AddProtectedStructure(area);
			else GenVars.structures.AddStructure(area);
		}
		RegionalStructureAdapter.PublishMicroEffects(generator.InitialRegion, _window!);
		progress.Set(1.0);
		Mod.Logger.Info($"Initial Complete v{generator.ActiveVersion}, {coords.Count} chunks: first={firstChunkMs}ms, remaining={chunksMs - firstChunkMs}ms, publish={clock.ElapsedMilliseconds - chunksMs}ms, setup={setupMs}ms, firstReady={setupMs + firstChunkMs}ms, second={secondChunkMs}ms, maxRemaining={maxRemainingMs}ms, owner={slowestOwner}");

		void CollectSpawnEdits(ChunkData chunk, int top)
		{
			long left = _geometry.GetChunkStartX(chunk.Coord);
			foreach (PassLayer layer in initial.PublishedLayers)
			{
				if (layer._version <= ChunkGenerator.RegionalPilesVersion) continue;
				foreach ((int index, _) in layer.ChangesFor(chunk.Coord))
				{
					int x = index / chunk.Height, y = index % chunk.Height;
					ref TileSnapshot before = ref spawnInput[y * chunk.Width + x];
					TileSnapshot final = chunk[x, y];
					if (before.HasTile == final.HasTile && before.LiquidAmount == final.LiquidAmount &&
						(!initial.Settings.Remix || before.TileType == final.TileType && before.Inactive == final.Inactive)) continue;
					Tile tile = Main.tile[_window!.ToLocalX(left + x), top + y];
					_pendingSpawnDecoration.Add((tile, final));
					TileSnapshotAdapter.Apply(tile, before);
					before = final;
				}
			}
		}
	}

	internal static void PublishInitialCrackedBricks(RegionalTerrain region, ActiveWindow window)
	{
		SmoothWorldPass.BrickEvents? bricks = region[ChunkGenerator.RegionalSmoothWorldVersion]?.BrickEvents;
		while (Main.netMode != NetmodeID.MultiplayerClient && bricks != null && bricks.Published < bricks.Effects.Count)
		{
			SmoothWorldPass.CrackedBrickEffect effect = bricks.Effects[bricks.Published++];
			if (!window.ContainsGlobal(effect.Tile.X, effect.Tile.Y)) continue;
			int x = window.ToLocalX(effect.Tile.X), y = effect.Tile.Y;
			if (effect.BrickType == 0)
			{
				if (Main.netMode == NetmodeID.Server) NetMessage.TrySendData(MessageID.TileManipulation, number: 20, number2: x, number3: y);
			}
			else
			{
				int type = ProjectileID.BlueDungeonDebris + effect.BrickType - TileID.CrackedBlueDungeonBrick;
				int slot = Projectile.NewProjectile(new EntitySource_TileBreak(x, y), x * 16 + 8, y * 16 + 8, 0f, 0.41f, type, 20, 0f, Main.myPlayer);
				Projectile projectile = Main.projectile[slot];
				if (Main.netMode == NetmodeID.Server) projectile.netUpdate = true;
				projectile.wet = effect.Wet && !projectile.ignoreWater;
				projectile.honeyWet = Collision.honey = effect.Wet && effect.Liquid == LiquidID.Honey;
				projectile.shimmerWet = Collision.shimmer = effect.Wet && effect.Liquid == LiquidID.Shimmer;
			}
		}
	}

	internal static void ProjectInitialDecorationState(ChunkGenerator generator, ActiveWindow window)
	{
		RegionalTerrain region = generator.InitialRegion;
		GenVars.extraBastStatueCount = region.InitialBastCount;
		GenVars.hellChest = region.ChestLoot.HellIndex;
		GenVars.generatedShadowKey = region.ChestLoot.ShadowKeyGenerated;
		foreach (StoneRectangle room in region.InitialCaveRooms)
			GenVars.structures.AddProtectedStructure(new Rectangle(window.ToLocalX(room.X), room.Y, room.Width, room.Height));
		GenVars.JungleItemCount = region.InitialJungleLootIndex;
		(WorldGen.numTileCount, WorldGen.maxTileCount, WorldGen.rockCount, WorldGen.iceCount, WorldGen.sandCount, WorldGen.lavaCount, WorldGen.shroomCount) = region.CaveCounts;
		if (region[ChunkGenerator.RegionalMossVersion] is { } mossLayer && (!region.Settings.NotTheBees || region.Settings.Remix))
		{
			mossLayer.Caves._mossPalette.CopyTo(MossType(null), 0);
			NeonMossType(null) = mossLayer.Caves._neonMoss;
			if (mossLayer.Caves._mossTile != 0) (GenVars.mossTile, GenVars.mossWall) = (mossLayer.Caves._mossTile, mossLayer.Caves._mossWall);
		}
		if (region.InitialMerge is { } merge)
		{
			MergeUp(null) = merge.Up;
			MergeDown(null) = merge.Down;
			MergeLeft(null) = merge.Left;
			MergeRight(null) = merge.Right;
		}
		GenVars.skyIslandHouseCount = region.InitialFurnishedIslandCount;
		{
			GenVars.numOrePatch = 0;
			foreach (int globalX in region.InitialOrePatches)
				GenVars.orePatchX[GenVars.numOrePatch++] = window.ToLocalX(globalX);
		}
		{
			(int x, int y) = region.InitialFallenLog;
			GenVars.logX = x < 0 ? x : window.ToLocalX(x);
			GenVars.logY = y;
		}
	}

	internal static void ProjectInitialIslands(ActiveWindow window, IEnumerable<StructureOrigin> origins, bool housesComplete)
	{
		GenVars.numIslandHouses = 0;
		GenVars.skyIslandHouseCount = 0;
		foreach (StructureOrigin origin in origins.OrderBy(island => island.IslandOrder))
		{
			int slot = GenVars.numIslandHouses++;
			GenVars.floatingIslandHouseX[slot] = window.ToLocalX(origin.OriginX);
			GenVars.floatingIslandHouseY[slot] = origin.OriginY;
			GenVars.floatingIslandStyle[slot] = origin.IslandStyle;
			GenVars.skyLake[slot] = origin.IsSkyLake;
			if (housesComplete && !origin.IsSkyLake) GenVars.skyIslandHouseCount++;
		}
	}

	public override void LoadWorldData(TagCompound tag)
	{
		if (!IsInfiniteWorld)
		{
			_initialized = false;
			_window = null;
			_store = null;
			_generator = null;
			_lastSyncedLayout = null;
			_hasWorldSpawn = false;
			_worldSpawnGlobalX = 0L;
			_worldSpawnTileY = 0;
			return;
		}

		ActiveWindow savedLayout = WindowLayoutSaveData.Read(tag, (Main.maxTilesX, Main.maxTilesY));
		bool paired = tag.ContainsKey(WorldRevisionKey) || tag.ContainsKey(WorldIdentityKey);
		bool hasSpawn = tag.ContainsKey(WorldSpawnGlobalXKey) && tag.ContainsKey(WorldSpawnTileYKey);
		if (paired && (!tag.ContainsKey(WorldRevisionKey) || !tag.ContainsKey(WorldIdentityKey) || !hasSpawn ||
			tag.GetLong(WorldRevisionKey) != Main.WorldFileMetadata.Revision || tag.GetInt(WorldIdentityKey) != Main.worldID))
			throw new InvalidDataException($"Mismatched .wld and .twld (world {Main.worldID}, revision {Main.WorldFileMetadata.Revision}). Restore both files from the same backup.");

		// 窗外出生点在原版头中只有临时坐标，不能拿它反推全局位置。
		long spawnX = hasSpawn ? tag.GetLong(WorldSpawnGlobalXKey) : 0L;
		int spawnY = hasSpawn ? tag.GetInt(WorldSpawnTileYKey) : 0;
		if (hasSpawn && savedLayout.ContainsGlobal(spawnX, spawnY) &&
			(savedLayout.ToLocalX(spawnX) != Main.spawnTileX || spawnY != Main.spawnTileY))
		{
			string mismatch = $"Projected spawn ({savedLayout.ToLocalX(spawnX)}, {spawnY}) differs from .wld ({Main.spawnTileX}, {Main.spawnTileY}).";
			if (paired)
				throw new InvalidDataException(mismatch + " Restore both files from the same backup.");
			Mod.Logger.Warn(mismatch + " Legacy world without revision. Verify the backup pair before saving.");
		}

		TwldChunkStore loadedStore = new();
		int skippedChunkCount = loadedStore.LoadWorldData(tag, out bool chunksContainerCorrupted);
		if (chunksContainerCorrupted)
		{
			throw new InvalidDataException("Infinite world chunk container is unreadable. Restore a backup before loading this world.");
		}
		else if (skippedChunkCount > 0)
		{
			throw new InvalidDataException($"Failed to read {skippedChunkCount} saved infinite-world chunks. Restore a backup before loading this world.");
		}

		_initialized = tag.GetBool("initialized");
		_window = savedLayout;
		MagicStorageCompat.Instance?.LoadWorld(tag);
		LoadPylonIndex(tag);
		ReadBiomeVisuals(tag);
		_chunkPump?.UpdateRegionCenter(savedLayout);
		RestoreActiveLiquidTypes(tag);
		ReadDungeonEntrances(tag);
		_importLegacyGlobes = !_globes.Read(tag, savedLayout.Height);
		_invasions.Clear();
		if (tag.ContainsKey(InvasionsKey))
		{
			using BinaryReader reader = new(new MemoryStream(tag.GetByteArray(InvasionsKey), writable: false));
			ReadInvasions(reader);
		}
		ProjectInvasion(_invasions.Count == 0 ? null : _invasions[0]);
		lock (_stripeRanges)
		{
			_stripeRanges.Clear();
			if (tag.ContainsKey(StripeRangesKey))
				foreach (TagCompound stripe in tag.GetList<TagCompound>(StripeRangesKey))
					_stripeRanges.Add(new GlobalRange(stripe.GetLong("left"), stripe.GetLong("right")));
		}
		_lastSyncedLayout = _window;
		_store = loadedStore;
		TerrainRegionSettings? regions = JsonSerializer.Deserialize<TerrainRegionSettings>(tag.GetString(RegionSettingsKey));
		if (regions == null || regions.Width != Main.maxTilesX || regions.Height != Main.maxTilesY)
			throw new InvalidDataException("Invalid infinite terrain region dimensions.");
		regions = regions with { StructureAdapter = StructureAdapter };
		if (_regionSettings != regions || _generator is ChunkGenerator loadedGenerator && loadedGenerator.DungeonEntrances != _dungeonEntrances)
		{
			// OnWorldLoad可先于模组数据加载创建生成器，此时还未开始区块更新。
			_chunkPump?.Dispose();
			_chunkPump = null;
			_generator = null;
			_regionSettings = regions;
		}

		EnsureRuntime();
		if (hasSpawn)
		{
			_hasWorldSpawn = true;
			_worldSpawnGlobalX = spawnX;
			_worldSpawnTileY = spawnY;
		}
		else
		{
			TryCaptureWorldSpawnTruthFromMain();
		}
		_loadedWorldLayout = true;
	}

	// 原版先写 .wld，随后WorldIO才从Main.tile和NPC数组提取 .twld，锁住SaveWorldData已经太晚。
	private void SaveWithStableLayout(On_WorldFile.orig_InternalSaveWorld orig, bool cloud, bool resetTime)
	{
		if (!IsInfiniteWorld || UsesRemoteWindowState)
		{
			orig(cloud, resetTime);
			return;
		}
		lock (_layoutSaveLock)
		{
			if (_savingWorld != null)
				throw new InvalidOperationException("Cannot start a second world save inside a world save.");
			CompletePendingLoadedWorldChunking();
			EnsureRuntime();
			if (!_hasWorldSpawn && !TryCaptureWorldSpawnTruthFromMain())
				throw new InvalidDataException("Cannot save an infinite world without a mapped spawn point.");
			string path = Main.worldPathName;
			using WorldSavePair files = cloud || path == null ? null : new WorldSavePair(path);
			_savingWorld = new WorldSaveCapture(_window!, new GlobalTilePosition(_worldSpawnGlobalX, _worldSpawnTileY), files);
			try
			{
				orig(cloud, resetTime);
				if (files != null && files.HasWrites)
				{
					FileUtilities.RemoveReadOnlyAttribute(path);
					FileUtilities.RemoveReadOnlyAttribute(Path.ChangeExtension(path, ".twld"));
					files.Publish();
				}
			}
			finally
			{
				_savingWorld = null;
			}
		}
	}

	public override void SaveWorldData(TagCompound tag)
	{
		if (!IsInfiniteWorld || UsesRemoteWindowState)
		{
			return;
		}

		Stopwatch saveTimer = Stopwatch.StartNew();
		if (_savingWorld == null)
		{
			CompletePendingLoadedWorldChunking();
			EnsureRuntime();
		}
		else if (!ReferenceEquals(_savingWorld.Layout, _window) || _savingWorld.WorldId != Main.worldID)
			throw new InvalidDataException("World or layout changed between vanilla and mod serialization.");
		long prepareMs = saveTimer.ElapsedMilliseconds;
		FlushActiveWindow();
		long flushedMs = saveTimer.ElapsedMilliseconds;
		RefreshDynamicBoundaryCoverage();
		if (!_hasWorldSpawn)
		{
			TryCaptureWorldSpawnTruthFromMain();
		}

		if (_dungeonEntrances != null)
			tag[DungeonEntrancesKey] = _dungeonEntrances.Snapshot().Select(entrance => new TagCompound { ["x"] = entrance.X, ["y"] = entrance.Y, ["visited"] = _visitedDungeonEntrances.Contains(entrance) }).ToList();
		if (_regionSettings != null)
		{
			if (_regionSettings.PublishedLevels == null && _generator is ChunkGenerator { PublishedLevels: WorldDepthLevels levels })
				_regionSettings = _regionSettings with { PublishedLevels = levels };
			tag[RegionSettingsKey] = JsonSerializer.Serialize(_regionSettings);
		}
		tag["version"] = DataVersion;
		tag["initialized"] = _initialized;
		WindowLayoutSaveData.Write(tag, _savingWorld?.Layout ?? _window!);
		lock (TileEntity.EntityCreationLock)
			MagicStorageCompat.Instance?.SaveWorld(tag, _window!);
		SavePylonIndex(tag);
		ImproveGameCompat.Instance?.Capture(_globes, _window!);
		_globes.Write(tag);
		lock (_visualEdits)
		{
			if (_visualEdits.Count != 0)
				tag[BiomeVisualsKey] = _visualEdits.Select(pair => new TagCompound { ["source"] = pair.Key, ["styles"] = pair.Value }).ToList();
		}
		if (_invasions.Count != 0)
		{
			using MemoryStream data = new();
			using BinaryWriter writer = new(data);
			writer.Write(_invasions.Count);
			foreach (Invasion battle in _invasions) battle.Write(writer);
			tag[InvasionsKey] = data.ToArray();
		}
		lock (_stripeRanges)
		{
			if (_stripeRanges.Count != 0)
				tag[StripeRangesKey] = _stripeRanges.Select(range => new TagCompound { ["left"] = range.LeftInclusive, ["right"] = range.RightInclusive }).ToList();
		}
		if (_hasWorldSpawn)
		{
			tag[WorldSpawnGlobalXKey] = _savingWorld?.Spawn.X ?? _worldSpawnGlobalX;
			tag[WorldSpawnTileYKey] = _savingWorld?.Spawn.Y ?? _worldSpawnTileY;
		}

		if (_store is TwldChunkStore twldStore)
		{
			// 活动区不重复保存区块，只补原版图格流无法表达的液体。
			long metadataMs = saveTimer.ElapsedMilliseconds;
			SaveActiveLiquidTypes(tag);
			long liquidsMs = saveTimer.ElapsedMilliseconds;
			// 保持运行时chunk状态不变，仅在导出时筛选活动chunk。
			HashSet<ChunkCoord> activeChunks = new(EnumerateActiveChunks());
			long exportStartMs = saveTimer.ElapsedMilliseconds;
			string exportDetails = twldStore.ExportWorldData(tag, activeChunks, _chunkPump?.CompletedSnapshot);
			long totalMs = saveTimer.ElapsedMilliseconds;
			Mod.Logger.Debug($"World chunk snapshot: {totalMs} ms. prepare={prepareMs} flush={flushedMs - prepareMs} " +
				$"metadata={metadataMs - flushedMs} liquids={liquidsMs - metadataMs} activeSet={exportStartMs - liquidsMs} export={totalMs - exportStartMs} ms. {exportDetails}");
		}
		if (_savingWorld != null)
		{
			tag[WorldRevisionKey] = (long)Main.WorldFileMetadata.Revision;
			tag[WorldIdentityKey] = _savingWorld.WorldId;
		}
	}

	public override void SaveWorldHeader(TagCompound tag)
	{
		if (!IsInfiniteWorld)
		{
			return;
		}

		tag["saveKind"] = "InfiniteWorld";
		if (_regionSettings?.BothEvils == true) tag[nameof(TerrainRegionSettings.BothEvils)] = true;
	}

	internal static bool HasInfiniteWorldHeaderTag(TagCompound tag)
	{
		return tag.ContainsKey("saveKind")
			&& tag.GetString("saveKind") == "InfiniteWorld";
	}

	public override void NetSend(BinaryWriter writer)
	{
		TryGetWindowState(out InfiniteWorldWindowSyncState state);
		state.Write(writer);
		writer.Write(state.IsInfiniteWorld && _hasWorldSpawn);
		writer.Write(state.IsInfiniteWorld ? _worldSpawnGlobalX : 0L);
		writer.Write(state.IsInfiniteWorld ? _worldSpawnTileY : 0);
		if (state.IsInfiniteWorld)
		{
			writer.Write(_invasions.Count);
			foreach (Invasion battle in _invasions) battle.Write(writer);
			WriteArmies(writer);
		}
	}

	public override void NetReceive(BinaryReader reader)
	{
		InfiniteWorldWindowSyncState state = InfiniteWorldWindowSyncState.Read(reader, (Main.maxTilesX, Main.maxTilesY));
		bool hasWorldSpawn = reader.ReadBoolean();
		long worldSpawnGlobalX = reader.ReadInt64();
		int worldSpawnTileY = reader.ReadInt32();
		if (state.IsInfiniteWorld && state.Revision < _receivedLayoutRevision)
			return;
		ReceiveWindowState(state);
		if (!IsInfiniteWorld)
		{
			return;
		}

		_hasWorldSpawn = hasWorldSpawn;
		_worldSpawnGlobalX = worldSpawnGlobalX;
		_worldSpawnTileY = worldSpawnTileY;
		ReadInvasions(reader);
		ReadArmies(reader);
	}

	public override void PreSaveAndQuit()
	{
		if (!IsInfiniteWorld || UsesRemoteWindowState)
		{
			return;
		}

		EnsureRuntime();
		if (Main.netMode == NetmodeID.Server)
		{
			MarkActivePlayerAreasDirty();
		}
		else
		{
			MarkActivePlayerAreaDirty(Main.LocalPlayer);
		}
		FlushActiveWindow();
	}

	public override void OnWorldUnload()
	{
		ClearNpcProjections();
		_potionRequest = null;
		_potionLighting = null;
		if (!Main.dedServ && Main.LocalPlayer is { } player && player.TryGetModPlayer(out InfiniteWorldPlayer peer) && peer.Portal.HasValue)
		{
			peer.Portal = null;
			peer.Player.PotionOfReturnOriginalUsePosition = null;
			peer.Player.PotionOfReturnHomePosition = null;
		}
		_pendingLoadedWorldChunking = false;
		if (_store != null)
		{
			FlushActiveWindow();
		}

		_chunkPump?.Dispose();
		_chunkPump = null;
		_boundaries.RestoreFinite();
	}

	public override bool HijackGetData(ref byte messageType, ref BinaryReader reader, int playerNumber)
	{
		bool blocked = false;
		if (Main.netMode == NetmodeID.Server && (uint)playerNumber < Main.maxPlayers &&
			Netplay.Clients[playerNumber].State == PlayingState && IsInfiniteWorld)
		{
			InfiniteWorldPlayer peer = Main.player[playerNumber].GetModPlayer<InfiniteWorldPlayer>();
			blocked = RejectWorldPacket(peer, (messageType, reader));
		}
		else if (UsesRemoteWindowState && IsInfiniteWorld && messageType == MessageID.SyncNPC && _traceNpcSync.Count != 0)
		{
			// tML会为下一个接收器重置读指针。原版23号包本身没有布局版本。
			int slot = reader.ReadInt16();
			if (_traceNpcSync.Remove(slot))
				Mod.Logger.Debug($"NpcProjection next SyncNPC peer={Main.myPlayer} slot={slot} x={reader.ReadSingle()} projectedRevision={_receivedNpcRevision} layoutRevision={_receivedLayoutRevision}");
		}
		else if (UsesRemoteWindowState && IsInfiniteWorld && messageType == MessageID.InvasionProgressReport)
		{
			// 78没有战场标识。局部战场只接收带全局坐标的进度，月亮事件仍用原包。
			reader.ReadInt32();
			reader.ReadInt32();
			blocked = reader.ReadSByte() is >= ArmyIcon and <= 7;
		}
		return blocked;
	}

	public override void PreUpdatePlayers()
	{
		if (!IsInfiniteWorld)
		{
			return;
		}

		if (_hardmodeWindow != null && _completedHardmodeWindow == _hardmodeWindow)
		{
			// 后台转换直接改写tile和墙，只在主线程登记已映射的chunk，不扫描图格。
			MarkLocalAreaDirty(0, 0, _hardmodeWindow.Width - 1, _hardmodeWindow.Height - 1);
			_hardmodeWindow = null;
			_completedHardmodeWindow = null;
		}
		if (UsesRemoteWindowState && (_invasions.Count != 0 || _projectedInvasion != null))
		{
			Invasion? local = LayoutInputSuspended ? null : BattleAt(Main.LocalPlayer.position.X);
			if (_projectedInvasion != local) ProjectInvasion(local);
		}
		if (_potionRequest != null && !Main.dedServ)
			AdvanceReturnPotion(Main.LocalPlayer);
		UpdateDynamicWorldBounds();
		KeepPlayersInsideMappedSegments();
	}

	public override void PostUpdatePlayers()
	{
		if (_localPylonTrip is PylonTrip trip)
			CheckLocalPylonTrip(trip);
		if (IsInfiniteWorld)
			KeepPlayersInsideMappedSegments();
	}

	public override void ModifyScreenPosition()
	{
		if (!IsInfiniteWorld)
		{
			return;
		}

		UpdateDynamicWorldBounds();
	}

	public override void PreUpdateWorld()
	{
		if (!IsInfiniteWorld)
		{
			return;
		}

		_boundaries.RestoreFinite();
		CompletePendingLoadedWorldChunking();
		VanillaPersistenceAdapter.RemoveUnsafeLiquidUpdates(_window);
	}

	public override void PostUpdateEverything()
	{
		if (ImproveGameCompat.Instance is { } globes && _window != null && _initialized && IsInfiniteWorld)
			globes.Update(_window, _layoutRevision);
	}

	public override void PostUpdateWorld()
	{
		if (!IsInfiniteWorld)
		{
			return;
		}

		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			return;
		}

		EnsureRuntime();
		if (_suspendedNpcGroups.Count != 0)
			UpdateSuspendedNpcs(null);
		if (_initialized && _window != null) RefreshTownRoster(_window);
		if (_pylonsDirty && _initialized)
			RefreshPylonIndex();
		if (_pylonTrips.Count != 0)
			AdvancePylonTrips();
		if (_randomTeleports.Count != 0)
			AdvanceRandomTeleports();
		PrepareNearbyRecenterTargetWindows();
		if (Main.netMode == NetmodeID.Server)
		{
			if (_preloadCountdown == 0 && _window != null && _store != null)
			{
				AdvanceServerPlacements();
				if (_chunkPump != null)
					RefreshPlayerChunkDemand();
				if (_window is { IsContiguous: false } && _joinRequests.Count == 0 && _pylonTrips.Count == 0 && _randomTeleports.Count == 0 && !_pendingLayoutSections)
					TryReunitePlayers();
				_preloadCountdown = PreloadRefreshTicks;
			}
			if (_preloadCountdown > 0)
				_preloadCountdown--;
			TryRecenterAroundPlayers();
			MarkActivePlayerAreasDirty();
			SyncWindowStateIfNeeded(force: false);
			if (_pendingLayoutSections)
				CompleteLayoutSections();
		}
		else if (!Main.dedServ)
		{
			if (_window is { IsContiguous: false } && _pylonTrips.Count == 0 && _randomTeleports.Count == 0 && Main.GameUpdateCount % PreloadRefreshTicks == 0)
				TryReunitePlayers();
			if (!TryRecenterAroundPlayer(Main.LocalPlayer))
			{
				TryRecenterAroundScreen();
			}

			MarkActivePlayerAreaDirty(Main.LocalPlayer);
		}

		// 把后台已完成的chunk按帧预算写进世界，并补充在途任务。
		_chunkPump?.Pump(ApplyPumpedChunk);
		LogChunkPumpStats();
	}

	// 预取失败不等于玩家被挡住。只有实际移动请求连续受阻，才追加一次等待提示。
	private void ReportGenerationFailure(Player player, (ChunkCoord Coord, bool Waiting) failure)
	{
		int slot = player.whoAmI;
		bool server = Main.netMode == NetmodeID.Server;
		RemoteClient? client = server ? Netplay.Clients[slot] : null;
		bool connected = server ? client is { State: PlayingState, PendingTermination: false } && client.IsConnected()
			: Main.netMode == NetmodeID.SinglePlayer && !Main.gameMenu;
		if (connected && player.active && !player.dead && _failedGeneration.TryGetValue(failure.Coord, out string? type))
		{
			uint now = Main.GameUpdateCount;
			bool first = !_generationAlerts.TryGetValue(slot, out GenerationAlert alert) || alert.Socket != client?.Socket;
			uint? since = first || unchecked(now - alert.Last) > 1 ? null : alert.Since;
			if (failure.Waiting) since ??= now;
			bool reminded = !first && alert.Reminded;
			bool stalled = !reminded && since.HasValue && unchecked(now - since.Value) >= DiagnosticIntervalTicks;
			_generationAlerts[slot] = new(client?.Socket, failure.Coord, since, now, reminded || stalled);
			if (first || stalled)
			{
				string log = server ? "server.log" : "client.log";
				string message = stalled
					? $"Infinite World: Still waiting for chunk {failure.Coord} to generate ({type}). If this persists, keep {log} for troubleshooting."
					: $"Infinite World: Chunk {failure.Coord} failed to generate ({type}). See {log} for details.";
				if (server)
					ChatHelper.SendChatMessageToClient(NetworkText.FromLiteral(message), Color.OrangeRed, slot);
				else
					Main.NewText(message, Color.OrangeRed);
			}
		}
	}

	// 首次故障立即记录，重复异常与泵统计按原周期汇总。
	private void LogChunkPumpStats()
	{
		if (_chunkPump == null)
		{
			return;
		}

		bool interval = ++_pumpStatsLogTimer >= DiagnosticIntervalTicks;
		(long failures, ChunkCoord coord, Exception? error) = _chunkPump.TakeFailures(_failedGeneration, interval);
		foreach ((int slot, GenerationAlert alert) in _generationAlerts)
		{
			// 同一批有多块失败时，首块重试成功不代表这次移动已经畅通。
			bool waiting = alert.Since.HasValue && alert.Last == Main.GameUpdateCount;
			if (_failedGeneration.Count == 0 || !Main.player[slot].active || (!waiting && !_failedGeneration.ContainsKey(alert.Coord)))
				_generationAlerts.Remove(slot);
		}
		if (failures > 0 && error != null)
		{
			long region = ChunkGeometry.FloorDiv(_geometry.GetChunkStartX(coord), _regionSettings!.Width);
			Mod.Logger.Error($"Chunk generation failed {failures} time(s) in the last {DiagnosticIntervalTicks} ticks. Last chunk: {coord}, region: {region}, layout: {_layoutRevision}.", error);
			if (Main.netMode == NetmodeID.SinglePlayer && !Main.gameMenu && !_generationAlerts.ContainsKey(Main.myPlayer))
				ReportGenerationFailure(Main.LocalPlayer, (coord, false));
		}
		if (!interval) return;
		_pumpStatsLogTimer = 0;
		if (!Mod.Logger.IsDebugEnabled)
			return;

		ChunkPumpStats stats = _chunkPump.GetStats();
		if (stats.Queued == 0 && stats.InFlight == 0 && stats.Completed == 0 && stats.AppliedTotal == 0)
		{
			return;
		}

		Mod.Logger.Debug(
			$"Chunk pump: {stats.Queued} queued, {stats.InFlight} in flight, {stats.AppliedTotal} applied. " +
			$"Average generation time: {stats.AverageGenerationMs:0.0} ms. Dropped {stats.DroppedStale} stale and {stats.DroppedOverflow} overflow requests.");
	}

	private static ChunkPumpSettings ResolveChunkPumpSettings()
	{
		if (Main.netMode == NetmodeID.Server)
		{
			return ChunkPumpSettings.Default;
		}

		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			return ChunkPumpSettings.LowLatency;
		}

		return ChunkPumpSettings.HighThroughput;
	}

	/// <summary>
	/// 泵的应用回调（主线程）。
	/// 落盘与窗口位置无关：recenter预生成的chunk在窗口移动前也必须先存进store，
	/// 否则移动后重新生成会丢掉结构注册表已经产生的跨区块一致性。
	/// 只有确实落在当前窗口内的chunk才写Main.tile并做section framing。
	/// </summary>
	private bool ApplyPumpedChunk(ChunkData chunk)
	{
		// 请求排队后可能已捕获到更新的快照，迟到的生成结果不能覆盖它。
		if (!chunk.Generated || _window == null || _store == null || _generatedChunks.Contains(chunk.Coord) || _store.Exists(chunk.Coord))
		{
			return false;
		}

		SaveChunk(chunk);

		long chunkStartX = _geometry.GetChunkStartX(chunk.Coord);
		int chunkStartY = _geometry.GetChunkStartY(chunk.Coord);
		int chunkEndY = chunkStartY + chunk.Height - 1;

		if (!_window.ContainsGlobal(chunkStartX, 0))
		{
			return true;
		}

		if (chunkEndY < 0 || chunkStartY >= _window.Height)
		{
			return true;
		}

		ApplyChunk(chunk);
		MagicStorageCompat.Instance?.RebuildLinks();
		FrameChunkRange(new[] { chunk.Coord });
		if (chunk.StructureOrigins.Count != 0 && ImproveGameCompat.Instance is { } globes)
		{
			globes.Capture(_globes, _window);
			globes.Project(_window, (_globes, _dungeonEntrances));
			if (Main.netMode == NetmodeID.Server) globes.Send(_layoutRevision, -1);
		}
		if (_dungeonEntrances != null && _dungeonEntrances.TryGet(chunkStartX, out GlobalTilePosition entrance) && _geometry.GetChunkCoord(entrance.X, entrance.Y) == chunk.Coord)
			ReconcileDungeonOldMan();
		return true;
	}

	private void OnSignTextChanged(On_Sign.orig_TextSign orig, int index, string text)
	{
		// 文字编辑不会触发图格更新，告示牌也可能位于玩家所在区块之外。
		Sign? sign = Main.sign[index];
		string? previous = sign?.text;
		orig(index, text);
		if (sign != null && (Main.sign[index] != sign || previous != sign.text))
		{
			MarkLocalAreaDirty(sign.x, sign.y, sign.x, sign.y);
		}
	}

	private void MarkActivePlayerAreasDirty()
	{
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			MarkActivePlayerAreaDirty(Main.player[i]);
		}
	}

	private void MarkActivePlayerAreaDirty(Player player)
	{
		if (!player.active || player.dead)
		{
			return;
		}

		int left = (int)(player.position.X / 16f) - 2;
		int right = (int)((player.position.X + player.width) / 16f) + 2;
		int top = (int)(player.position.Y / 16f) - 2;
		int bottom = (int)((player.position.Y + player.height) / 16f) + 2;
		MarkLocalAreaDirty(left, top, right, bottom);
	}

	private void MarkActiveNpcAreasDirty()
	{
		if (_window == null)
		{
			return;
		}

		// NPC离开或死亡后，旧快照仍需在原区块离窗前重采。离窗后再由恢复路径登记。
		lock (VanillaPersistenceAdapter.NpcSnapshotOwners)
		{
			foreach (ChunkCoord owner in VanillaPersistenceAdapter.NpcSnapshotOwners)
			{
				if (!_window.ContainsGlobal(_geometry.GetChunkStartX(owner), _geometry.GetChunkStartY(owner))) continue;
				_dirtyChunks.MarkDirty(owner);
			}
			VanillaPersistenceAdapter.NpcSnapshotOwners.Clear();
		}

		for (int i = 0; i < Main.npc.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || !NPCLoader.SavesAndLoads(npc))
			{
				continue;
			}

			int tileX = (int)(npc.position.X / 16f);
			int tileY = (int)(npc.position.Y / 16f);
			if (!_window.ContainsLocal(tileX, tileY))
			{
				continue;
			}

			ChunkCoord coord = _geometry.GetChunkCoord(_window.ToGlobalX(tileX), tileY);
			_dirtyChunks.MarkDirty(coord);
		}
	}

	public bool TryCapturePlayerPosition(Player player, out double globalPixelX, out float pixelY)
	{
		globalPixelX = 0d;
		pixelY = 0f;
		if (!IsInfiniteWorld || !_initialized || _window == null || !player.active || player.dead)
		{
			return false;
		}

		if (Main.netMode == NetmodeID.MultiplayerClient && player.whoAmI != Main.myPlayer)
		{
			return false;
		}

		int localX = (int)Math.Floor(player.position.X / 16d);
		if (!_window.ContainsLocal(localX, 0))
			return false;
		globalPixelX = _window.ToGlobalX(localX) * 16d + (player.position.X - localX * 16d);
		pixelY = player.position.Y;
		return true;
	}

	public bool TryRestorePlayerPosition(Player player, double globalPixelX, float pixelY)
	{
		if (!IsInfiniteWorld)
		{
			return false;
		}

		if (Main.netMode == NetmodeID.MultiplayerClient && player.whoAmI != Main.myPlayer)
		{
			return false;
		}

		if (!_initialized || !player.active || player.dead || !double.IsFinite(globalPixelX) || !float.IsFinite(pixelY)
			|| globalPixelX / 16d <= long.MinValue || (globalPixelX + player.width) / 16d >= long.MaxValue)
		{
			return false;
		}

		EnsureRuntime();
		if (_window == null)
		{
			return false;
		}

		long globalTileX = (long)Math.Floor(globalPixelX / 16d);
		long rightTileX = (long)Math.Ceiling((globalPixelX + player.width) / 16d) - 1;
		if (rightTileX < globalTileX || !TryCoverRelocationRange(new GlobalRange(globalTileX, rightTileX), player))
		{
			return false;
		}

		float localPixelX = (float)(_window.ToLocalX(globalTileX) * 16d + (globalPixelX - globalTileX * 16d));
		if (localPixelX < 0f || localPixelX > _window.Width * 16f - player.width)
		{
			return false;
		}

		float maxPixelY = Math.Max(0f, _window.Height * 16f - player.height);
		player.position = new Vector2(localPixelX, Math.Clamp(pixelY, 0f, maxPixelY));
		player.oldPosition = player.position + player.BlehOldPositionFixer;
		player.velocity = Vector2.Zero;
		if (Main.netMode == NetmodeID.Server && Netplay.Clients[player.whoAmI].State == PlayingState)
			RemoteClient.CheckSection(player.whoAmI, player.Center);
		player.fallStart = (int)(player.position.Y / 16f);
		player.fallStart2 = player.fallStart;
		if (player.whoAmI == Main.myPlayer)
		{
			Main.screenPosition = player.Center - new Vector2(Main.screenWidth / 2f, Main.screenHeight / 2f);
		}
		return true;
	}

	private bool TryProjectSavedPlayerSpawnIntoWindow(Player player, out int localTileX, out int localTileY)
	{
		localTileX = 0;
		localTileY = 0;
		InfiniteWorldPlayer infinitePlayer = player.GetModPlayer<InfiniteWorldPlayer>();
		if (!infinitePlayer.TryGetSavedPositionForCurrentWorld(out double globalPixelX, out float pixelY))
		{
			return false;
		}

		// 尽量与原版Spawn_SetPosition的逆运算保持一致：
		// X = floorX * 16 + 8 - width / 2，Y = floorY * 16 - height。
		long spawnGlobalTileX = (long)Math.Round((globalPixelX + player.width / 2d - 8d) / 16d, MidpointRounding.AwayFromZero);
		int spawnTileY = Math.Clamp((int)Math.Round((pixelY + player.height) / 16f, MidpointRounding.AwayFromZero), 0, Main.maxTilesY - 1);
		if (!MoveWindowToContain(spawnGlobalTileX, player))
		{
			return false;
		}

		localTileX = _window!.ToLocalX(spawnGlobalTileX);
		localTileY = spawnTileY;
		if (!WorldGen.InWorld(localTileX, localTileY, 0))
		{
			return false;
		}
		return true;
	}

	private bool TryCaptureWorldSpawnTruthFromMain()
	{
		if (!IsInfiniteWorld)
		{
			return false;
		}

		if (Main.spawnTileY < 0 || (_window != null && !_window.ContainsLocal(Main.spawnTileX, Main.spawnTileY)))
		{
			return false;
		}

		_worldSpawnGlobalX = _window == null
			? Main.spawnTileX
			: _window.ToGlobalX(Main.spawnTileX);
		_worldSpawnTileY = Main.spawnTileY;
		_hasWorldSpawn = true;
		return true;
	}

	private bool TryProjectGlobalTileIntoCurrentWindow(long globalTileX, int tileY, out int localTileX, out int localTileY)
	{
		localTileX = 0;
		localTileY = tileY;
		if (!IsInfiniteWorld || _window == null || !_window.ContainsGlobal(globalTileX, 0))
		{
			return false;
		}

		localTileX = _window.ToLocalX(globalTileX);
		return WorldGen.InWorld(localTileX, localTileY, 0);
	}

	private bool TryProjectGlobalTileIntoWindow(Player player, long globalTileX, int tileY, out int localTileX, out int localTileY)
	{
		localTileX = 0;
		localTileY = tileY;
		if (!IsInfiniteWorld)
		{
			return false;
		}

		EnsureRuntime();
		if (_window == null || !MoveWindowToContain(globalTileX, player))
		{
			return false;
		}

		localTileX = _window.ToLocalX(globalTileX);
		localTileY = tileY;
		return WorldGen.InWorld(localTileX, localTileY, 0);
	}

	internal bool TrySetInfiniteBedSpawn(Player player, int localTileX, int tileY)
	{
		if (!IsInfiniteWorld || _window == null || !_window.ContainsLocal(localTileX, tileY))
		{
			return false;
		}

		long globalTileX = _window.ToGlobalX(localTileX);
		player.GetModPlayer<InfiniteWorldPlayer>().SetInfiniteBedSpawn(globalTileX, tileY);
		return true;
	}

	internal bool TryProjectInfiniteBedSpawnIntoWindow(Player player, out int localTileX, out int localTileY)
	{
		InfiniteWorldPlayer infinitePlayer = player.GetModPlayer<InfiniteWorldPlayer>();
		if (!infinitePlayer.TryGetInfiniteBedSpawn(out long globalTileX, out int tileY))
		{
			localTileX = 0;
			localTileY = 0;
			return false;
		}

		return TryProjectGlobalTileIntoWindow(player, globalTileX, tileY, out localTileX, out localTileY);
	}

	internal void MigrateLegacyBedSpawn(Player player)
	{
		InfiniteWorldPlayer infinitePlayer = player.GetModPlayer<InfiniteWorldPlayer>();
		if (infinitePlayer.TryGetInfiniteBedSpawn(out _, out _))
		{
			return;
		}

		if (player.SpawnX < 0 || player.SpawnY < 0)
		{
			return;
		}

		TrySetInfiniteBedSpawn(player, player.SpawnX, player.SpawnY);
	}

	private static void GrowCactusDetour(On_WorldGen.orig_GrowCactus orig, int i, int j)
	{
		if (!ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld)
		{
			orig(i, j);
			return;
		}

		if (!IsSafeCactusGrowthLocation(i, j))
		{
			return;
		}

		orig(i, j);
	}

	private static void CheckModTileDetour(CheckModTileOrig orig, int i, int j, int type)
	{
		if (!ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld)
		{
			orig(i, j, type);
			return;
		}

		if (_modTileCheckDepth > 0)
		{
			return;
		}

		_modTileCheckDepth++;
		try
		{
			orig(i, j, type);
		}
		finally
		{
			_modTileCheckDepth--;
		}
	}

	private static bool StructureCanPlaceDetour(On_StructureMap.orig_CanPlace_Rectangle_BooleanArray_int orig, StructureMap self, Rectangle area, bool[] validTiles, int padding)
	{
		if (!ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld)
		{
			return orig(self, area, validTiles, padding);
		}

		if (!IsStructurePlacementInTileMap(area, padding))
		{
			return false;
		}

		try
		{
			return orig(self, area, validTiles, padding);
		}
		catch (IndexOutOfRangeException)
		{
			return false;
		}
	}

	private static void BroadcastLiquidsDetour(On_NetLiquidModule.orig_CreateAndBroadcastByChunk orig, HashSet<int> changes)
	{
		// NetPacket的16位长度包含5字节头、2字节计数和每格6字节数据。
		const int maxChanges = (ushort.MaxValue - 5 - sizeof(ushort)) / (sizeof(int) + 2 * sizeof(byte));
		if (changes.Count <= maxChanges || !ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld)
		{
			orig(changes);
		}
		else
		{
			HashSet<int> batch = new(maxChanges);
			foreach (int coordinate in changes)
			{
				batch.Add(coordinate);
				if (batch.Count < maxChanges) continue;
				orig(batch);
				batch.Clear();
			}
			if (batch.Count != 0) orig(batch);
		}
	}

	private void LiquidUpdateDetour(On_Liquid.orig_Update orig, Liquid self)
	{
		ActiveWindow? window = _window;
		bool local = window != null && _store != null && !UsesRemoteWindowState;
		bool checkEdge = local && (!window!.IsContiguous || self.x < LiquidCrossViewEdgePadding ||
			self.x >= window.Width - LiquidCrossViewEdgePadding);
		// 沉降期间窗口已确定，非水液体仍需记录干格和相邻区块的类型变化。
		if (local && window!.ContainsLocal(self.x, self.y) && Main.tile[self.x, self.y].LiquidType != LiquidID.Water)
			MarkProjectedAreaDirty(window, new Rectangle(self.x - LiquidSpreadRadius, self.y - 1, LiquidSpreadRadius * 2 + 1, 3));
		if (checkEdge)
			CaptureOutboundLiquidFlow(self);
		orig(self);
		if (checkEdge)
			CaptureOutboundLiquidFlow(self);
	}

	private void CaptureOutboundLiquidFlow(Liquid liquid)
	{
		if (_window == null || liquid == null || (uint)liquid.y >= _window.Height ||
			!_window.TryGetLocalSegment(liquid.x, out int start, out int end) ||
			(liquid.x - start >= LiquidCrossViewEdgePadding && end - 1 - liquid.x >= LiquidCrossViewEdgePadding))
		{
			return;
		}

		Tile sourceTile = Main.tile[liquid.x, liquid.y];
		if (sourceTile == null || sourceTile.LiquidAmount == 0)
		{
			return;
		}

		long first = _window.ToGlobalX(start);
		long last = _window.ToGlobalX(end - 1);
		if (liquid.x - start < LiquidCrossViewEdgePadding && first > long.MinValue && !_window.ContainsGlobal(first - 1, liquid.y))
		{
			TryCaptureOutboundLiquidUpdate(sourceTile, first - 1, liquid.y);
		}

		if (end - 1 - liquid.x < LiquidCrossViewEdgePadding && last < long.MaxValue && !_window.ContainsGlobal(last + 1, liquid.y))
		{
			TryCaptureOutboundLiquidUpdate(sourceTile, last + 1, liquid.y);
		}
	}

	/// <summary>主线程只读查询。活动投影可包含尚未写回的修改，未生成的远区不视为空气。</summary>
	public bool TryReadGlobalTile(GlobalTilePosition position, out TileSnapshot tile)
	{
		TileSnapshot? snapshot = null;
		if (_initialized && _window != null && !UsesRemoteWindowState && IsInfiniteWorld &&
			(uint)position.Y < (uint)_window.Height)
		{
			if (_window.ContainsGlobal(position.X, position.Y))
				snapshot = TileSnapshotAdapter.Capture(Main.tile[_window.ToLocalX(position.X), position.Y]);
			else if (_store is TwldChunkStore store)
				snapshot = store.ReadTile(position, _geometry);
		}
		tile = snapshot.GetValueOrDefault();
		return snapshot.HasValue;
	}

	private void TryCaptureOutboundLiquidUpdate(Tile sourceTile, long globalX, int y)
	{
		if (!TryReadGlobalTile(new GlobalTilePosition(globalX, y), out TileSnapshot snapshot) ||
			snapshot.LiquidAmount == 0 || snapshot.LiquidType != sourceTile.LiquidType)
			return;

		// 只有需要写入延迟队列的候选才复制区块。
		ChunkData? chunk = LoadStoredChunk(_geometry.GetChunkCoord(globalX, y));
		if (chunk == null || chunk.Liquids.Exists(liquid => liquid.GlobalX == globalX && liquid.Y == y))
			return;

		chunk.Liquids.Add(new StoredLiquid
		{
			GlobalX = globalX,
			Y = y,
			Deferred = true
		});
		chunk.Dirty = true;
		SaveChunk(chunk);
	}

	private static bool IsStructurePlacementInTileMap(Rectangle area, int padding)
	{
		long left = (long)area.X - padding;
		long top = (long)area.Y - padding;
		long right = (long)area.X + area.Width + padding;
		long bottom = (long)area.Y + area.Height + padding;
		return right > left &&
			bottom > top &&
			left >= 0L &&
			top >= 0L &&
			right <= Main.tile.Width &&
			bottom <= Main.tile.Height &&
			right <= Main.maxTilesX &&
			bottom <= Main.maxTilesY;
	}

	private bool TryApplyPerViewNearbyNpcCounts(out float[] originalNearbyNpcCounts, out bool[] activeBeforeSpawn)
	{
		originalNearbyNpcCounts = Array.Empty<float>();
		activeBeforeSpawn = Array.Empty<bool>();
		if (!IsInfiniteWorld || _window == null || Main.gameMenu || Main.netMode == NetmodeID.MultiplayerClient)
		{
			return false;
		}

		EnsureNpcSpawnLimitViews();
		ClearInactiveNpcSpawnLimitViews();
		originalNearbyNpcCounts = new float[Main.maxPlayers];
		activeBeforeSpawn = CaptureActiveNpcSlots();
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (player == null)
			{
				continue;
			}

			originalNearbyNpcCounts[i] = player.nearbyActiveNPCs;
			if (player.active && !player.dead)
			{
				player.nearbyActiveNPCs = CountNearbyNpcsInCurrentSpawnLimitView(player);
			}
		}

		return true;
	}

	private static void RestoreNearbyNpcCounts(float[] originalNearbyNpcCounts)
	{
		for (int i = 0; i < originalNearbyNpcCounts.Length && i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (player != null)
			{
				player.nearbyActiveNPCs = originalNearbyNpcCounts[i];
			}
		}
	}

	private static bool IsPlayerSpawningIntoWorld(Player player)
	{
		return _spawnContextDepth > 0
			&& _currentSpawnContext == PlayerSpawnContext.SpawningIntoWorld
			&& _currentSpawningPlayer == player.whoAmI;
	}

	private static bool[] CaptureActiveNpcSlots()
	{
		bool[] activeSlots = new bool[Main.npc.Length];
		for (int i = 0; i < Main.npc.Length; i++)
		{
			NPC npc = Main.npc[i];
			activeSlots[i] = npc != null && npc.active;
		}

		return activeSlots;
	}

	private float CountNearbyNpcsInCurrentSpawnLimitView(Player player)
	{
		Rectangle activeRange = GetNpcActiveRange(player);
		float nearbyNpcSlots = 0f;
		for (int i = 0; i < Main.npc.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (!CountsTowardSpawnLimit(npc) || !activeRange.Intersects(npc.Hitbox) || !IsNpcInCurrentSpawnLimitView(i, player))
			{
				continue;
			}

			nearbyNpcSlots += GetNpcSpawnSlots(npc);
		}

		return nearbyNpcSlots;
	}

	private static Rectangle GetNpcActiveRange(Player player)
	{
		int activeRangeX = (int)(NPC.sWidth * 2.1);
		int activeRangeY = (int)(NPC.sHeight * 2.1);
		return new Rectangle((int)(player.Center.X - activeRangeX), (int)(player.Center.Y - activeRangeY), activeRangeX * 2, activeRangeY * 2);
	}

	private static bool CountsTowardSpawnLimit(NPC npc)
	{
		return npc != null && npc.active && !npc.townNPC && npc.type != NPCID.BoundGoblin && npc.type != NPCID.BoundWizard && npc.type != NPCID.BoundMechanic && npc.releaseOwner == byte.MaxValue && npc.lifeMax > 0;
	}

	private bool IsNpcInCurrentSpawnLimitView(int npcIndex, Player player)
	{
		bool nearby;
		if (_window is { IsContiguous: false } segmented)
		{
			int playerX = (int)Math.Floor(player.Center.X / 16d);
			int npcX = (int)Math.Floor(Main.npc[npcIndex].Center.X / 16d);
			nearby = segmented.TryGetLocalSegment(playerX, out int start, out int end) && npcX >= start && npcX < end;
		}
		else
		{
			long originX = npcIndex < _npcSpawnLimitViewOrigins.Length ? _npcSpawnLimitViewOrigins[npcIndex] : UnassignedNpcSpawnLimitView;
			nearby = originX == UnassignedNpcSpawnLimitView || (_window != null && originX == _window.OriginX);
		}
		return nearby;
	}

	private static float GetNpcSpawnSlots(NPC npc)
	{
		float slots = npc.npcSlots;
		if (Main.slimeRain && npc.type >= NPCID.None && npc.type < Main.slimeRainNPC.Length && Main.slimeRainNPC[npc.type])
		{
			slots *= Main.slimeRainNPCSlots;
		}

		return slots;
	}

	private void AssignNewNpcSpawnLimitViews(bool[] activeBeforeSpawn)
	{
		if (!TryGetWindowOrigin(out long originX))
		{
			return;
		}

		EnsureNpcSpawnLimitViews();
		for (int i = 0; i < Main.npc.Length && i < activeBeforeSpawn.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (npc != null && npc.active && !activeBeforeSpawn[i])
			{
				_npcSpawnLimitViewOrigins[i] = originX;
			}
		}
	}

	private void AssignUntrackedNpcSpawnLimitViews()
	{
		if (!TryGetWindowOrigin(out long originX))
		{
			return;
		}

		EnsureNpcSpawnLimitViews();
		for (int i = 0; i < Main.npc.Length && i < _npcSpawnLimitViewOrigins.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (npc == null || !npc.active || _npcSpawnLimitViewOrigins[i] != UnassignedNpcSpawnLimitView)
			{
				continue;
			}

			int tileX = (int)(npc.position.X / 16f);
			int tileY = (int)(npc.position.Y / 16f);
			if (_window?.ContainsLocal(tileX, tileY) == true)
			{
				_npcSpawnLimitViewOrigins[i] = originX;
			}
		}
	}

	internal static void AssignNpcCurrentView(NPC npc)
	{
		if (npc == null || !ModContent.GetInstance<InfiniteWorldSystem>().TryGetWindowOrigin(out long originX))
		{
			return;
		}

		EnsureNpcSpawnLimitViews();
		int npcIndex = npc.whoAmI;
		if (npcIndex >= 0 && npcIndex < _npcSpawnLimitViewOrigins.Length)
		{
			_npcSpawnLimitViewOrigins[npcIndex] = originX;
		}
	}

	internal bool TryGetCurrentLayout(out ActiveWindow window)
	{
		window = _window!;
		return IsInfiniteWorld && window != null;
	}

	internal bool TryGetWindowOrigin(out long originX)
	{
		if (!IsInfiniteWorld)
		{
			originX = 0L;
			return false;
		}

		bool contiguous = _window?.IsContiguous == true;
		originX = contiguous ? _window!.OriginX : 0L;
		return contiguous;
	}

	internal bool TryGetDebugViewSnapshot(out ActiveWindow window, out ChunkCoord[] activeChunks, out int chunkWidth, out int chunkHeight, out int recenterThresholdTiles)
	{
		chunkWidth = _geometry.Width;
		chunkHeight = _geometry.Height;
		recenterThresholdTiles = RecenterThresholdTiles;
		activeChunks = Array.Empty<ChunkCoord>();
		window = _window ?? CreateActiveWindow(0L, Main.maxTilesX, Main.maxTilesY);
		if (!IsInfiniteWorld || _window == null)
		{
			return false;
		}

		activeChunks = EnumerateActiveChunks().ToArray();
		return true;
	}

	private static void EnsureNpcSpawnLimitViews()
	{
		if (_npcSpawnLimitViewOrigins.Length == Main.npc.Length)
		{
			return;
		}

		_npcSpawnLimitViewOrigins = new long[Main.npc.Length];
		ResetNpcSpawnLimitViews();
	}

	private static void ResetNpcSpawnLimitViews()
	{
		EnsureNpcSpawnLimitViews();
		Array.Fill(_npcSpawnLimitViewOrigins, UnassignedNpcSpawnLimitView);
	}

	private static void ClearInactiveNpcSpawnLimitViews()
	{
		EnsureNpcSpawnLimitViews();
		for (int i = 0; i < Main.npc.Length && i < _npcSpawnLimitViewOrigins.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (npc == null || !npc.active)
			{
				_npcSpawnLimitViewOrigins[i] = UnassignedNpcSpawnLimitView;
			}
		}
	}

	private static bool IsSafeCactusGrowthLocation(int i, int j)
	{
		return WorldGen.InWorld(i, j, Math.Max(WorldGen.cactusWaterWidth, WorldGen.cactusWaterHeight));
	}

	private void UpdateDynamicWorldBounds()
	{
		// 多人布局只发布已就绪列。另一端没有平移余量时，收紧全服边界会把已落位玩家挤出原列。
		bool lockEdges = Main.netMode == NetmodeID.SinglePlayer && _window?.IsContiguous == true && _initialized && _store != null;
		_boundaries.Apply(_window, lockEdges, _leftEdgeGenerated, _rightEdgeGenerated);
	}

	private void RefreshDynamicBoundaryCoverage()
	{
		if (UsesRemoteWindowState)
		{
			return;
		}

		if (_window == null || _store == null)
		{
			_leftEdgeGenerated = false;
			_rightEdgeGenerated = false;
			InvalidateBoundaryCoverage();
			return;
		}

		if (_boundaryCoverageLayout == _window)
			return;

		_leftEdgeGenerated = _window.IsContiguous && TryEnsureRecenterTargetWindowReady(-1, generateMissing: false, out _);
		_rightEdgeGenerated = _window.IsContiguous && TryEnsureRecenterTargetWindowReady(1, generateMissing: false, out _);
		_boundaryCoverageLayout = _window;
	}

	private void PrepareNearbyRecenterTargetWindows()
	{
		if (_window == null || Main.gameMenu || UsesRemoteWindowState)
		{
			return;
		}

		if (!_window.IsContiguous)
		{
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player.active && !player.dead)
					TryRecenterAroundSegment(player, preloadOnly: true);
			}
			return;
		}

		bool prepareLeft = false;
		bool prepareRight = false;
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (!player.active || player.dead)
			{
				continue;
			}

			int playerTileX = (int)(player.Center.X / 16f);
			prepareLeft |= IsNearLeftRecenterBoundary(playerTileX);
			prepareRight |= IsNearRightRecenterBoundary(playerTileX);
		}

		if (Main.netMode != NetmodeID.Server && !Main.dedServ)
		{
			int screenLeftTile = (int)(Main.screenPosition.X / 16f);
			int screenRightTile = (int)((Main.screenPosition.X + Main.screenWidth) / 16f);
			prepareLeft |= IsNearLeftRecenterBoundary(screenLeftTile);
			prepareRight |= IsNearRightRecenterBoundary(screenRightTile);
		}

		if (prepareLeft)
		{
			TryEnsureRecenterTargetWindowReady(-1, generateMissing: true, out _);
		}

		if (prepareRight)
		{
			TryEnsureRecenterTargetWindowReady(1, generateMissing: true, out _);
		}

		if (prepareLeft || prepareRight)
		{
			RefreshDynamicBoundaryCoverage();
		}
	}

	private void RefreshPlayerChunkDemand()
	{
		ActiveWindow window = _window!;
		_demandSources.Clear();
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (!player.active)
				continue;

			InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
			if (player.dead && peer.PreparedRespawn is RespawnDestination spawn)
				_demandSources.Add(_geometry.GetChunkCoord(spawn.Tile.X, spawn.Tile.Y));
			if (player.dead)
				continue;

			// 未获得槽位的目标只登记位置，不为其临时出生点和远区提交预取。
			if (peer.AwaitingRestoreAck && !peer.JoinPlaced)
				continue;
			int x = (int)Math.Floor(player.Center.X / 16d);
			int y = Math.Clamp((int)Math.Floor(player.Center.Y / 16d), 0, window.Height - 1);
			if (window.ContainsLocal(x, y))
				_demandSources.Add(_geometry.GetChunkCoord(window.ToGlobalX(x), y));
		}

		int rows = ChunkGeometry.FloorDiv(window.Height - 1, _geometry.Height) + 1;
		_playerDemand.Refresh(_demandSources, rows);
		// 出生区不常占活动槽，缺失列复用现有生成泵；已落盘的列无需再生成。
		if (_hasWorldSpawn)
			EnsureSpawnArea(_worldSpawnGlobalX, preload: true);
		int available = _chunkPump!.ReconcileBackground(_playerDemand.Required, _joinChunks);
		foreach (ChunkCoord coord in _joinChunks)
		{
			if (available <= 0)
				break;
			if (_chunkPump.Request(coord, ChunkGenPriority.Background))
				available--;
		}
		IReadOnlyList<ChunkCoord> ordered = _playerDemand.Ordered;
		for (int i = 0; i < ordered.Count && available > 0; i++)
		{
			ChunkCoord coord = ordered[i];
			if (window.ContainsGlobal(_geometry.GetChunkStartX(coord), 0) || _store!.Exists(coord))
				continue;
			if (_chunkPump.Request(coord, ChunkGenPriority.Background))
				available--;
		}
	}

	private bool IsNearLeftRecenterBoundary(int tileX)
	{
		return tileX < GetRecenterPreloadThresholdTiles();
	}

	private bool IsNearRightRecenterBoundary(int tileX)
	{
		return tileX > _window!.Width - GetRecenterPreloadThresholdTiles();
	}

	/// <summary>
	/// recenter的预生成起点（距窗口边缘的格数）。
	/// 必须显著大于recenter触发点（<see cref="RecenterThresholdTiles"/>）：
	/// 否则entering chunk会全压在触发之后才生成，玩家先撞软墙、再看到地形补上来。
	/// </summary>
	private int GetRecenterPreloadThresholdTiles()
	{
		int width = _window!.Width;
		int padded = RecenterThresholdTiles + DynamicBoundaryPaddingChunks * _geometry.Width / 2;
		int byWidth = width / 3;
		return Math.Clamp(Math.Max(padded, byWidth), 64, Math.Max(64, width / 2));
	}

	private bool TryEnsureRecenterTargetWindowReady(int direction, bool generateMissing, out ChunkCoord? failure)
	{
		failure = null;
		if (_window?.IsContiguous != true || _store == null)
		{
			return false;
		}

		if (generateMissing && UsesRemoteWindowState)
		{
			return false;
		}

		int shiftTiles = GetRecenterShiftTiles();
		long firstColumn = _geometry.GetChunkCoord(_window.ToGlobalX(0), 0).X;
		long pastLastColumn = firstColumn + _window.Width / _geometry.Width;
		int count = shiftTiles / _geometry.Width;
		long start = direction < 0 ? firstColumn - count : pastLastColumn;
		return TryEnsureRecenterColumnsReady(start, count, generateMissing, out failure);
	}

	private bool TryEnsureRecenterColumnsReady(long start, int count, bool generateMissing, out ChunkCoord? failure)
	{
		failure = null;
		int lastRow = ChunkGeometry.FloorDiv(_window!.Height - 1, _geometry.Height);
		bool ready = true;
		for (long column = start; column < start + count; column++)
		{
			for (int row = 0; row <= lastRow; row++)
			{
				ChunkCoord coord = new(column, row);
				if (IsChunkGenerated(coord))
					continue;

				ready = false;
				if (generateMissing && !failure.HasValue && _failedGeneration.Count != 0 && _failedGeneration.ContainsKey(coord))
					failure = coord;
				if (generateMissing && _store?.Exists(coord) == false)
					_chunkPump?.Request(coord, ChunkGenPriority.Predictive);
			}
		}

		return ready;
	}

	internal bool IsChunkGenerated(ChunkCoord coord)
	{
		bool generated = _generatedChunks.Contains(coord);
		if (!generated && _store != null)
		{
			generated = _store is TwldChunkStore store ? store.IsGenerated(coord) : _store.Load(coord)?.Generated == true;
			if (generated) _generatedChunks.Add(coord);
		}
		return generated;
	}

	private int GetRecenterShiftTiles()
	{
		int limit = Math.Min(RecenterShiftChunks * _geometry.Width, _window!.Width / 3);
		return limit / _geometry.Width * _geometry.Width;
	}

	internal bool TryGetWindowState(out InfiniteWorldWindowSyncState state, bool refreshBoundaryCoverage = true)
	{
		if (!IsInfiniteWorld)
		{
			state = default;
			return false;
		}

		EnsureRuntime();
		if (_window == null)
		{
			state = default;
			return false;
		}

		if (refreshBoundaryCoverage && !UsesRemoteWindowState)
		{
			RefreshDynamicBoundaryCoverage();
		}

		bool leftOpen = _leftEdgeGenerated && GetSafeRecenterShift(-1) != 0;
		bool rightOpen = _rightEdgeGenerated && GetSafeRecenterShift(1) != 0;
		bool hasClimate = _initialized && EnsureWindowClimate(_window);
		state = new InfiniteWorldWindowSyncState(_window, UsesRemoteWindowState ? _receivedLayoutRevision : _layoutRevision, _initialized, leftOpen, rightOpen)
		{
			Coasts = hasClimate ? _coasts : default,
			Visuals = hasClimate ? _visualRanges : default
		};
		return true;
	}

	internal void ReceiveGlobePositions(BinaryReader reader)
	{
		long revision = reader.ReadInt64();
		if (revision == _receivedLayoutRevision && TryGetCurrentLayout(out ActiveWindow window))
			ImproveGameCompat.Instance?.Receive(reader, window);
	}

	internal InfiniteWorldWindowSyncState? ReadWindowFragment(BinaryReader reader)
	{
		long revision = reader.ReadInt64();
		int length = reader.ReadInt32();
		int offset = reader.ReadInt32();
		// 每个槽的ExtraAI至多一个原版包，另留布局、群系和定长状态空间。
		int maxLayoutBytes = (Main.maxNPCs + 16) * ushort.MaxValue;
		if (revision < 0 || length <= InfiniteWorldNet.LayoutFragmentBytes || length > maxLayoutBytes || (uint)offset >= length)
			throw new InvalidDataException("Invalid layout fragment bounds.");
		if (offset == 0)
			_layoutFragments = (revision, new byte[length], 0);
		if (_layoutFragments.Revision != revision || _layoutFragments.Bytes?.Length != length || _layoutFragments.Next != offset)
			throw new InvalidDataException("Out-of-order layout fragment.");
		int count = Math.Min(InfiniteWorldNet.LayoutFragmentBytes, length - offset);
		int read = reader.Read(_layoutFragments.Bytes, offset, count);
		if (read != count) throw new EndOfStreamException();
		_layoutFragments.Next += count;
		InfiniteWorldWindowSyncState? state = null;
		if (_layoutFragments.Next == length)
		{
			using BinaryReader complete = new(new MemoryStream(_layoutFragments.Bytes, writable: false));
			_layoutFragments = default;
			state = InfiniteWorldWindowSyncState.Read(complete, (Main.maxTilesX, Main.maxTilesY));
			if (state.Value.Revision != revision || complete.BaseStream.Position != length)
				throw new InvalidDataException("Layout fragment revision or length mismatch.");
		}
		return state;
	}

	internal void ReceiveWindowState(InfiniteWorldWindowSyncState state)
	{
		if (UsesRemoteWindowState)
		{
			_clientIsInfiniteWorld = state.IsInfiniteWorld;
		}

		if (!IsInfiniteWorld)
		{
			return;
		}

		ActiveWindow next = state.Layout!;
		if (!state.Npcs.IsEmpty && Mod.Logger.IsDebugEnabled)
			Mod.Logger.Debug($"NpcProjection incoming peer={Main.myPlayer} packetRevision={state.Revision} previousLayout={_receivedLayoutRevision} count={state.Npcs.Length}");
		if (state.Revision < _receivedLayoutRevision)
			return;
		bool layoutChanged = _window == null || !_window.Columns.SequenceEqual(next.Columns);
		if (state.Revision == _receivedLayoutRevision && layoutChanged)
			throw new InvalidDataException("Conflicting window layouts for the same revision.");
		bool wasInitialized = _initialized;
		ActiveWindow? previous = _window;
		bool shouldMove = UsesRemoteWindowState && wasInitialized && previous != null && layoutChanged;
		WindowColumnTransition? transition = shouldMove ? new WindowColumnTransition(previous!, next) : null;
		bool shouldRefreshClientMap = UsesRemoteWindowState && (wasInitialized != state.Initialized || layoutChanged);
		using MapLightTransition mapLightTransition = shouldRefreshClientMap
			? new(this, waitForLocalPlayer: true) : default;
		if (UsesRemoteWindowState && wasInitialized && _window != null && shouldRefreshClientMap)
		{
			ModContent.GetInstance<InfiniteWorldPlayerMapSystem>().CaptureCurrentWindow(_window);
		}

		_initialized = state.Initialized;
		_window = layoutChanged ? next : previous!;
		if (layoutChanged && !UsesRemoteWindowState) _chunkPump?.UpdateRegionCenter(next);
		if (layoutChanged && UsesRemoteWindowState) ImproveGameCompat.Instance?.ClearWorld();
		if (UsesRemoteWindowState)
		{
			_coasts = state.Coasts;
			_visualRanges = state.Visuals;
			_coastWindow = _window;
		}
		_receivedLayoutRevision = state.Revision;
		EnsureRuntime();
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			_leftEdgeGenerated = state.LeftEdgeGenerated;
			_rightEdgeGenerated = state.RightEdgeGenerated;
		}
		else
		{
			RefreshDynamicBoundaryCoverage();
		}

		UpdateDynamicWorldBounds();
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			if (transition != null)
			{
				if (!previous!.KeepsLocalSegment(next, (int)(Main.LocalPlayer.Center.X / EntityTilePixels)))
					Main.LocalPlayer.CloseSign();
				VanillaPersistenceAdapter.RemapWindowObjects(previous!, next);
				ShiftEntities(previous!, next);
				RemapLocalTiles(transition);
				MagicStorageCompat.Instance?.RebuildLinks();
				mapLightTransition.CompleteMove(next);
			}

			ReceiveNpcProjection(state);
			if (shouldRefreshClientMap)
			{
				if (_initialized)
				{
					ModContent.GetInstance<InfiniteWorldPlayerMapSystem>().RestoreCurrentWindow(_window);
				}

				// 原版允许客户端网络线程处理封包，地图绘制标志在主线程统一更新。
				Main.QueueMainThreadAction(RequestMapRedraw);
			}

			if (_initialized)
			{
				RefreshProjectedHomes();
				Main.LocalPlayer.GetModPlayer<InfiniteWorldPlayer>().TryRestoreSavedSpawnPlacement(this);
			}

			return;
		}

		if (_initialized)
		{
			RestoreActiveWindow();
			Main.PylonSystem.RequestImmediateUpdate();
			RefreshProjectedHomes();
		}
	}

	private static void RemapSectionState(WindowColumnTransition transition)
	{
		WorldSections previous = Main.sectionManager;
		WorldSections moved = new(Main.maxSectionsX, Main.maxSectionsY);
		for (int x = 0; x < Main.maxSectionsX; x++)
		{
			int source = transition.SourceSlots[x];
			if (source < 0)
				continue;
			for (int y = 0; y < Main.maxSectionsY; y++)
			{
				if (!previous.SectionLoaded(source, y))
				{
					continue;
				}

				moved.SetSectionLoaded(x, y);
				if (previous.SectionFramed(source, y) && !previous.SectionNeedsRefresh(source, y))
				{
					moved.SetSectionFramed(x, y);
				}
			}
		}

		Main.sectionManager = moved;
	}

	private void SyncWindowStateIfNeeded(bool force, WindowColumnTransition? transition = null)
	{
		if (Main.netMode != NetmodeID.Server || !TryGetWindowState(out InfiniteWorldWindowSyncState state))
		{
			return;
		}

		// 边缘请求可能随玩家折返而撤销。给复活和入场重试各留一个完整周期。
		if (transition == null && _lastLayoutAttempt is uint attempt && Main.GameUpdateCount - attempt > RespawnRetryTicks * 2)
			CancelLayoutPreparation();
		_windowSyncTimer++;
		bool boundaryChanged = state.LeftEdgeGenerated != _lastSyncedLeftEdgeGenerated || state.RightEdgeGenerated != _lastSyncedRightEdgeGenerated;
		if (!force && state.Layout == _lastSyncedLayout && !boundaryChanged && _windowSyncTimer < WindowSyncIntervalTicks)
		{
			return;
		}

		if (transition == null && _lastSyncedLayout != null && state.Layout != _lastSyncedLayout)
			transition = new WindowColumnTransition(_lastSyncedLayout, state.Layout!);
		_windowSyncTimer = 0;
		ActiveWindow? previous = _lastSyncedLayout;
		if (transition != null)
			_lastLayoutAttempt = null;
		_lastSyncedLayout = state.Layout;
		_lastSyncedLeftEdgeGenerated = state.LeftEdgeGenerated;
		_lastSyncedRightEdgeGenerated = state.RightEdgeGenerated;

		// ModPacket广播按broadcast选择连接。布局必须先于所有使用新局部坐标的section和实体包。
		for (int i = 0; transition != null && i < Main.maxPlayers; i++)
		{
			RemoteClient client = Netplay.Clients[i];
			if (client == null || client.State != PlayingState || !client.IsConnected() ||
				client.PendingTermination || !NetMessage.buffer[i].broadcast)
				continue;
			InfiniteWorldPlayer peer = Main.player[i].GetModPlayer<InfiniteWorldPlayer>();
			if (!peer.Handoff.Published && (peer.Handoff.Phase == LayoutPhase.Prepared || peer.Player.dead || !force))
				peer.Handoff = new LayoutHandoff(LayoutPhase.AwaitingProjection, Main.GameUpdateCount, state.Revision) { Source = previous };
		}
		if (transition != null && _npcProjections.Count != 0)
			state = state with { Npcs = CaptureNpcProjection() };
		InfiniteWorldNet.SendWindowState(state);
		if (transition != null)
		{
			ImproveGameCompat.Instance?.Send(state.Revision, -1);
			RemapSentSections(transition);
			_pendingLayoutSections = true;
			_preloadCountdown = 0;
		}
		else if (!_pendingLayoutSections)
			FinishLayoutSync(state.Revision);
	}

	// 传送和重生会先移窗再落位。按落位后的中心补齐各连接缺失的section，最后才允许确认。
	private void CompleteLayoutSections()
	{
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (!player.active)
				continue;
			InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
			if (peer.Handoff.Revision != _layoutRevision)
				continue;
			if (!player.dead)
				RemoteClient.CheckSection(i, player.Center);
			else if (peer.PreparedRespawn.HasValue)
				PublishRespawn(peer);
		}
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			if (Main.player[i].active)
				NetMessage.SendData(MessageID.PlayerControls, number: i);
		}
		SyncUnprojectedNpcs();
		_pendingLayoutSections = false;
		FinishLayoutSync(_layoutRevision);
	}

	private void CompletePendingLoadedWorldChunking()
	{
		if (!_pendingLoadedWorldChunking || Main.netMode == NetmodeID.MultiplayerClient)
		{
			return;
		}

		_pendingLoadedWorldChunking = false;
		EnsureRuntime();
		EnsureLoadedWorldIsChunked();
		Main.PylonSystem.RequestImmediateUpdate();
		RefreshPylonIndex();
		if (Main.netMode == NetmodeID.Server || (_hasWorldSpawn && _window!.ContainsGlobal(_worldSpawnGlobalX, _worldSpawnTileY)))
			UpdateSpawnProjection();
		ReconcileDungeonOldMan();
	}

	private void UpdateSpawnProjection()
	{
		// 进服握手用Main.spawnTileX选择首批section。出生点不在窗口时只替换临时投影。
		ActiveWindow window = _window!;
		if (_hasWorldSpawn && window.ContainsGlobal(_worldSpawnGlobalX, _worldSpawnTileY))
		{
			Main.spawnTileX = window.ToLocalX(_worldSpawnGlobalX);
			Main.spawnTileY = _worldSpawnTileY;
		}
		else if (!window.TryGetLocalSegment(Main.spawnTileX, out int start, out int end)
			|| Main.spawnTileX <= start || Main.spawnTileX >= end - 1)
		{
			int slot = 0;
			while (!window.Columns[slot].HasValue)
				slot++;
			int x = slot * window.ChunkWidth + window.ChunkWidth / 2;
			int floor = FindClearWorldSpawnFloor(x, Main.spawnTileY);
			Main.spawnTileX = x;
			if (floor >= 0)
				Main.spawnTileY = floor;
		}
	}

	private void EnsureLoadedWorldIsChunked()
	{
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			return;
		}

		if (!_initialized)
		{
			_initialized = true;
			AssignUntrackedNpcSpawnLimitViews();
			FlushActiveWindow();
			RefreshDynamicBoundaryCoverage();
			_lastSyncedLayout = _window;
			return;
		}

		// .wld已恢复活动图格，.twld导出时排除了这些块。首次离窗由FlushWindowChunks捕获完整快照。
		foreach (ChunkCoord coord in EnumerateActiveChunks())
			_generatedChunks.Add(coord);
		RefreshDynamicBoundaryCoverage();
	}

	private void EnsureRuntime()
	{
			_window ??= CreateActiveWindow(0, Main.maxTilesX, Main.maxTilesY);
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			return;
		}

		_store ??= new TwldChunkStore();
		int seed = Main.ActiveWorldFileData?.Seed ?? Main.worldID;
		// OnWorldLoad可能在持久化的世界创建设置可读之前执行。
		if (_regionSettings == null) return;
		_generator ??= new ChunkGenerator(new WorldGenSettings(seed, Main.worldSurface, Main.rockLayer, Main.maxTilesY, WorldGen.crimson, ChunkGenerator.DefaultWorldVersion)
		{
			Regions = _regionSettings,
			DungeonEntrances = _dungeonEntrances ??= new(Main.maxTilesX, Main.maxTilesY)
		});

		if (_chunkPump == null)
		{
			_chunkPump = new AsyncChunkGenerationPump(_generator, _geometry, ResolveChunkPumpSettings());
			_chunkPump.UpdateRegionCenter(_window);
		}
	}

	// 原版RandomizeCaveBackgrounds从八种普通洞穴样式中选四个槽，DrawBackground再加上编号偏移。
	private const int FirstCaveBackground = 3;
	private const int CaveBackgroundCount = BiomeVisuals.CaveCount;

	private (int LocalX, int LocalY)? GetWindowBackgroundSource()
	{
		(int LocalX, int LocalY)? source = null;
		if (!Main.dedServ && _initialized && _window is ActiveWindow window && UseRuntimeCoast)
		{
			int playerX = (int)Math.Floor(Main.LocalPlayer.Center.X / (double)EntityTilePixels);
			if (window.TryGetLocalSegment(playerX, out int start, out int end))
			{
				int centerX = (int)((Main.screenPosition.X + Main.screenWidth / 2f) / EntityTilePixels);
				int centerY = (int)((Main.screenPosition.Y + Main.screenHeight / 2f) / EntityTilePixels);
				source = (Math.Clamp(centerX, start, end - 1), centerY);
			}
		}
		return source;
	}

	public bool TryChooseSurfaceBackgroundStyle(int currentStyle, out int style)
	{
		style = currentStyle;
		bool selected = false;
		if (currentStyle <= SurfaceBackgroundID.Empty && GetWindowBackgroundSource() is { } source)
		{
			if (WorldGen.oceanDepths(source.LocalX, source.LocalY))
			{
				style = GetOceanSurfaceBackgroundStyle();
				selected = true;
			}
			else if (IsForestSurfaceBackgroundStyle(currentStyle))
			{
				style = SurfaceBackgroundID.Forest1;
				selected = true;
			}
		}
		return selected;
	}

	public bool TryChooseUndergroundBackgroundStyle(int currentStyle, out int style)
	{
		style = currentStyle;
		bool selected = false;
		// 海岸判定在原版选择阶段已经执行。只校正普通洞穴，不能覆盖其后的蘑菇地或模组选择。
		if (currentStyle is >= FirstCaveBackground and < FirstCaveBackground + CaveBackgroundCount &&
			GetWindowBackgroundSource() is { } source)
		{
			if (WorldGen.oceanDepths(source.LocalX, source.LocalY))
			{
				style = Main.LocalPlayer.ZoneCorrupt ? 19 : Main.LocalPlayer.ZoneCrimson ? 21 : Main.LocalPlayer.ZoneHallow ? 20 : 18;
			}
			else
			{
				style = Main.caveBackStyle[0] + FirstCaveBackground;
			}
			selected = true;
		}
		return selected;
	}

	private static int GetOceanSurfaceBackgroundStyle()
	{
		Player player = Main.LocalPlayer;
		if (player.ZoneHallow)
		{
			return SurfaceBackgroundID.Hallow;
		}

		if (player.ZoneCorrupt)
		{
			return Main.SceneMetrics.BloodTileCount <= Main.SceneMetrics.EvilTileCount ? SurfaceBackgroundID.Corruption : SurfaceBackgroundID.Crimson;
		}

		if (player.ZoneCrimson)
		{
			return SurfaceBackgroundID.Crimson;
		}

		return Main.SceneMetrics.HoneyBlockCount <= 400 ? SurfaceBackgroundID.Ocean : SurfaceBackgroundID.Jungle;
	}

	private static bool IsForestSurfaceBackgroundStyle(int style)
	{
		return style == SurfaceBackgroundID.Forest1 || style == SurfaceBackgroundID.Forest2 || style == SurfaceBackgroundID.Forest3 || style == SurfaceBackgroundID.Forest4;
	}

	internal bool TryPrepareRespawnWindow(long globalTileX, Player player, [CallerMemberName] string source = "")
	{
		bool ready = false;
		if (!UsesRemoteWindowState && IsInfiniteWorld && _initialized &&
			_window != null && player.active && globalTileX >= long.MinValue + RespawnWindowPaddingTiles &&
			globalTileX <= long.MaxValue - RespawnWindowPaddingTiles)
		{
			GlobalRange target = new(globalTileX - RespawnWindowPaddingTiles, globalTileX + RespawnWindowPaddingTiles);
			if (Main.netMode == NetmodeID.Server && player.dead && !_window.ContainsGlobalRange(target.LeftInclusive, target.RightInclusive))
			{
				ActiveWindow? resident = PlanSharedWindow(target, (player, ResidentOnly: true));
				ready = resident != null && ExecuteChunkAlignedWindowMove(resident, player, source);
			}
			else
				ready = TryCoverRelocationRange(target, player, source);
		}
		return ready;
	}

	private bool TryCoverRelocationRange(GlobalRange target, Player player, [CallerMemberName] string source = "")
	{
		bool ready = _window!.ContainsGlobalRange(target.LeftInclusive, target.RightInclusive);
		if (!ready && !UsesRemoteWindowState)
		{
			ActiveWindow? next = PlanSharedWindow(target, (player, ResidentOnly: false));
			ready = next != null && CanApplySharedLayout(next, player)
				&& (Main.netMode != NetmodeID.Server || PrepareEnteringColumns(next))
				&& ExecuteChunkAlignedWindowMove(next, player, source);
		}
		return ready;
	}

	private bool PrepareEnteringColumns(ActiveWindow next, Player? movingPlayer = null)
	{
		ActiveWindow current = _window!;
		bool ready = true;
		ChunkCoord? firstFailure = null;
		foreach (long? column in next.Columns)
		{
			if (column is not long entering || current.ContainsGlobal(_geometry.GetChunkStartX(new ChunkCoord(entering, 0)), 0))
				continue;

			// 任一列缺失时仍要发完其余请求，避免按列串行等待多个往返。
			ready &= TryEnsureRecenterColumnsReady(entering, 1, generateMissing: true, out ChunkCoord? failure);
			firstFailure ??= failure;
		}
		if (movingPlayer != null && firstFailure is ChunkCoord failed)
			ReportGenerationFailure(movingPlayer, (failed, true));
		return ready;
	}

	private ActiveWindow? PlanSharedWindow(GlobalRange target, (Player? Relocating, bool ResidentOnly) placement)
	{
		ActiveWindow window = _window!;
		List<GlobalRange> required = new() { target };
		CollectOccupiedRanges(required, placement.Relocating);
		long center = target.LeftInclusive + (target.RightInclusive - target.LeftInclusive) / 2;
		GlobalRange preferred = _geometry.GetPreloadColumns(center, window.Width);
		SharedWindowLayoutPlanner planner = new(window, placement.ResidentOnly ? IsResident : null)
		{
			ContiguousMarginColumns = placement.Relocating == null && !placement.ResidentOnly
				? Math.Min(RecenterThresholdTiles / window.ChunkWidth + 1, window.Columns.Length / 4) : 0
		};
		return planner.Plan(required, preferred);

		bool IsResident(long column) => window.ContainsGlobal(_geometry.GetChunkStartX(new ChunkCoord(column, 0)), 0)
			|| TryEnsureRecenterColumnsReady(column, 1, generateMissing: false, out _);
	}

	private void CollectOccupiedRanges(List<GlobalRange> required, Player? relocatingPlayer)
	{
		ActiveWindow window = _window!;
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (!player.active)
				continue;

			if (Main.netMode == NetmodeID.Server && TryGetPendingRespawnTarget(player, out long pendingX))
				required.Add(new GlobalRange(pendingX - RespawnWindowPaddingTiles, pendingX + RespawnWindowPaddingTiles));
			if (!player.dead && player != relocatingPlayer && TryGetPlayerWindowRange(player, out GlobalRange occupied))
			{
				int localX = window.ToLocalX(occupied.LeftInclusive);
				window.TryGetLocalSegment(localX, out int start, out int end);
				int left = Math.Max(start, localX - RespawnWindowPaddingTiles);
				int right = Math.Min(end - 1, window.ToLocalX(occupied.RightInclusive) + RespawnWindowPaddingTiles);
				required.Add(new GlobalRange(window.ToGlobalX(left), window.ToGlobalX(right)));
			}
		}
	}

	private bool TryGetPlayerWindowRange(Player player, out GlobalRange range)
	{
		ActiveWindow window = _window!;
		int left = (int)Math.Floor(player.position.X / 16d);
		int right = (int)Math.Ceiling(((double)player.position.X + player.width) / 16d) - 1;
		bool mapped = window.TryGetLocalSegment(left, out _, out int end) && right >= left && right < end;
		range = mapped ? new GlobalRange(window.ToGlobalX(left), window.ToGlobalX(right)) : default;
		return mapped;
	}

	private bool CanApplySharedLayout(ActiveWindow next, Player? relocatingPlayer, bool reportWait = false)
	{
		bool allowed = true;
		// 联机等待目标分区确认时，普通移窗可以继续，但不能撤掉已经投影的晶塔检查范围。
		foreach (PylonTrip trip in _pylonTrips)
		{
			long x = trip.Marker.Tile.X;
			int margin = PylonTargetMargin;
			if (relocatingPlayer == null && _window!.ContainsGlobalRange(x - margin, x + margin) &&
				!next.ContainsGlobalRange(x - margin, x + margin))
			{
				allowed = false;
				break;
			}
		}
		for (int i = 0; allowed && Main.netMode == NetmodeID.Server && i < Main.maxPlayers; i++)
		{
			RemoteClient client = Netplay.Clients[i];
			// 入场时原版已发送旧布局的section，但玩家此时不能接收常规布局广播。
			if (client != null && client.IsActive && client.State >= JoiningState && client.State < PlayingState)
			{
				if (reportWait && ShouldLogLayoutWait(LayoutWait.Joining, i))
					Mod.Logger.Debug($"Cannot replace layout {_layoutRevision} while player {i} is joining (state {client.State}).");
				allowed = false;
				break;
			}

			Player player = Main.player[i];
			if (!player.active)
				continue;

			if (TryGetPendingRespawnTarget(player, out long pendingX) &&
				!next.ContainsGlobalRange(pendingX - RespawnWindowPaddingTiles, pendingX + RespawnWindowPaddingTiles))
			{
				if (reportWait && ShouldLogLayoutWait(LayoutWait.Respawn, i))
					Mod.Logger.Debug($"Layout {_layoutRevision} must keep player {i}'s respawn point at global X {pendingX} in view.");
				allowed = false;
				break;
			}
			if (!player.dead && player != relocatingPlayer &&
				(!TryGetPlayerWindowRange(player, out GlobalRange occupied) ||
				!next.ContainsGlobalRange(occupied.LeftInclusive, occupied.RightInclusive)))
			{
				if (reportWait && ShouldLogLayoutWait(LayoutWait.Occupied, i))
					Mod.Logger.Debug($"Cannot replace layout {_layoutRevision} without moving player {i} out of view (local X {player.Center.X / EntityTilePixels:0.0}).");
				allowed = false;
				break;
			}
		}
		return allowed;
	}

	private void KeepPlayersInsideMappedSegments()
	{
		if (_window is { IsContiguous: false } window && _initialized && !Main.gameMenu)
		{
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (!player.active || player.dead || (UsesRemoteWindowState && player.whoAmI != Main.myPlayer))
					continue;

				int tileX = (int)Math.Floor(player.Center.X / 16d);
				int oldTileX = (int)Math.Floor((player.oldPosition.X + player.width * 0.5d) / 16d);
				if (!window.TryGetLocalSegment(tileX, out int start, out int end) &&
					!window.TryGetLocalSegment(oldTileX, out start, out end))
					continue;

				float left = start * 16f;
				float right = end * 16f - player.width;
				float x = Math.Clamp(player.position.X, left, right);
				if (x != player.position.X)
				{
					player.position.X = x;
					player.oldPosition.X = x;
					player.velocity.X = 0f;
				}
			}
		}
	}

	private void TryReunitePlayers()
	{
		// 玩家传送汇合或离线后，剩余玩家可能一直不触发片段边缘检查。
		// 用所有存活玩家的中点选首选列，保留与分段触发相同的双侧余量。
		long left = long.MaxValue;
		long right = long.MinValue;
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (!player.active || player.dead || !TryGetPlayerWindowRange(player, out GlobalRange occupied))
				continue;

			left = Math.Min(left, occupied.LeftInclusive);
			right = Math.Max(right, occupied.RightInclusive);
		}

		if (right >= left && (decimal)right - left < _window!.Width)
		{
			GlobalRange occupied = new(left, right);
			ActiveWindow? joined = PlanSharedWindow(occupied, (null, ResidentOnly: false));
			if (joined is { IsContiguous: true } && CanApplySharedLayout(joined, null))
			{
				// 仍预取整窗，但玩家之间已经接通时，不等远端边缘。单段不随每个预取列反复移窗。
				if (!PrepareEnteringColumns(joined))
					joined = _window.ContainsGlobalRange(left, right) ? null : PlanSharedWindow(occupied, (null, ResidentOnly: true));
				if (joined != null)
					ExecuteChunkAlignedWindowMove(joined);
			}
		}
	}

	private enum LayoutWait
	{
		Clearance, NoPlan, Unchanged, Generation, Joining, Respawn, Occupied, Hardmode,
		Sections, Connection, Preparing, Prepared, Projection, Acknowledgment
	}

	// 同一玩家的不同闸门分别节流，避免生成等待掩盖随后的握手阻塞。
	private bool ShouldLogLayoutWait(LayoutWait reason, int player = -1)
	{
		uint now = Main.GameUpdateCount;
		bool due = Mod.Logger.IsDebugEnabled && (!_layoutWaitLogs.TryGetValue((reason, player), out uint previous) ||
			unchecked(now - previous) >= DiagnosticIntervalTicks);
		if (due)
			_layoutWaitLogs[(reason, player)] = now;
		return due;
	}

	private void TryRecenterAroundPlayers()
	{
		if (_window == null || Main.gameMenu)
		{
			return;
		}

		if (!_window.IsContiguous)
		{
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (player.active && !player.dead && TryRecenterAroundSegment(player, preloadOnly: false))
					break;
			}
			return;
		}

		Player? edgePlayer = null;
		bool needsLeft = false;
		bool needsRight = false;
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (!player.active || player.dead)
				continue;

			int x = (int)(player.Center.X / 16f);
			int direction = GetRecenterDirection(x, x);
			if (direction != 0)
				edgePlayer ??= player;
			needsLeft |= direction < 0;
			needsRight |= direction > 0;
		}
		int shiftDirection = needsLeft ? -1 : 1;
		if (needsLeft != needsRight && GetSafeRecenterShift(shiftDirection, reportWait: true) != 0)
			TryRecenterInDirection(shiftDirection);
		else if (edgePlayer != null)
		{
			if (needsLeft && needsRight && ShouldLogLayoutWait(LayoutWait.Clearance, edgePlayer.whoAmI))
				Mod.Logger.Debug($"Players reached both edges of layout {_layoutRevision}. Trying a shared segment for player {edgePlayer.whoAmI}.");
			TryRecenterAroundSegment(edgePlayer, preloadOnly: false);
		}
	}

	private bool TryRecenterAroundPlayer(Player player)
	{
		if (_window == null || Main.gameMenu || UsesRemoteWindowState)
		{
			return false;
		}

		if (!player.active || player.dead)
		{
			return false;
		}

		int playerTileX = (int)(player.Center.X / 16f);
		return _window.IsContiguous
			? TryRecenterInDirection(GetRecenterDirection(playerTileX, playerTileX))
			: TryRecenterAroundSegment(player, preloadOnly: false);
	}

	private bool TryRecenterAroundScreen()
	{
		if (_window?.IsContiguous != true || Main.gameMenu || UsesRemoteWindowState)
		{
			return false;
		}

		int screenLeftTile = (int)(Main.screenPosition.X / 16f);
		int screenRightTile = (int)((Main.screenPosition.X + Main.screenWidth) / 16f);
		return TryRecenterInDirection(GetRecenterDirection(screenLeftTile, screenRightTile));
	}

	private bool TryRecenterAroundSegment(Player player, bool preloadOnly)
	{
		ActiveWindow window = _window!;
		int x = (int)Math.Floor(player.Center.X / 16d);
		bool moved = false;
		if (window.TryGetLocalSegment(x, out int start, out int end))
		{
			int width = end - start;
			int threshold = Math.Min(RecenterThresholdTiles, width / 4);
			int trigger = preloadOnly ? Math.Clamp(GetRecenterPreloadThresholdTiles(), threshold, width / 3) : threshold;
			int direction = x - start < trigger ? -1 : end - 1 - x < trigger ? 1 : 0;
			if (direction != 0)
			{
				int steps = Math.Max(1, Math.Min(GetRecenterShiftTiles(), width / 3) / window.ChunkWidth);
				long globalX = window.ToGlobalX(x);
				long firstTile = long.MinValue / window.ChunkWidth * window.ChunkWidth;
				long lastTile = (long.MaxValue - window.ChunkWidth + 1) / window.ChunkWidth * window.ChunkWidth + (window.ChunkWidth - 1);
				long targetX = (long)Math.Clamp((decimal)globalX + direction * (long)window.ChunkWidth, firstTile, lastTile);
				ActiveWindow? shared = PlanSharedWindow(new GlobalRange(Math.Min(globalX, targetX), Math.Max(globalX, targetX)), (null, ResidentOnly: false));
				ActiveWindow? next = window.IsContiguous || shared?.IsContiguous == true ? shared :
					PlanSegmentRecenter(new GlobalRange(start, end - 1), (direction * steps, threshold));
				if (next == null && !window.ContainsGlobalRange(Math.Min(globalX, targetX), Math.Max(globalX, targetX)))
					next = shared;
				bool changed = next != null && !window.Columns.SequenceEqual(next.Columns);
				if (!changed && !preloadOnly && ShouldLogLayoutWait(next == null ? LayoutWait.NoPlan : LayoutWait.Unchanged, player.whoAmI))
					Mod.Logger.Debug($"No new segment for player {player.whoAmI} at global X {globalX} (layout {_layoutRevision}, local [{start}, {end}), {(direction < 0 ? "left" : "right")}, plan {(next == null ? "unavailable" : "unchanged")}).");
				if (next != null && changed && CanApplySharedLayout(next, null, reportWait: !preloadOnly))
				{
					bool ready = PrepareEnteringColumns(next, preloadOnly ? null : player);
					if (!preloadOnly && !ready && ShouldLogLayoutWait(LayoutWait.Generation, player.whoAmI))
						Mod.Logger.Debug($"Waiting for segment generation to the {(direction < 0 ? "left" : "right")} of player {player.whoAmI} at global X {globalX} (layout {_layoutRevision}).");
					moved = !preloadOnly && ready && ExecuteChunkAlignedWindowMove(next);
				}
			}
		}
		return moved;
	}

	private ActiveWindow? PlanSegmentRecenter(GlobalRange localSegment, (int Steps, int Threshold) shift)
	{
		ActiveWindow window = _window!;
		int width = window.ChunkWidth;
		int start = (int)localSegment.LeftInclusive;
		int end = (int)localSegment.RightInclusive + 1;
		int direction = Math.Sign(shift.Steps);
		int steps = Math.Abs(shift.Steps);
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (!player.active || player.dead || player.Center.X < start * 16f || player.Center.X >= end * 16f)
				continue;

			double clearance = direction > 0 ? player.position.X / 16d - start : end - ((double)player.position.X + player.width) / 16d;
			steps = (int)Math.Clamp(Math.Floor((clearance - shift.Threshold) / width), 0d, steps);
		}

		ActiveWindow? next = null;
		int firstSlot = start / width;
		int lastSlot = end / width - 1;
		long first = window.Columns[firstSlot].Value;
		long last = window.Columns[lastSlot].Value;
		for (int step = steps; step > 0 && next == null; step--)
		{
			long firstColumn = first + direction * step;
			long lastColumn = last + direction * step;
			if (firstColumn < long.MinValue / width || lastColumn > (long.MaxValue - (width - 1)) / width)
				continue;

			bool overlaps = false;
			for (int slot = 0; slot < window.Columns.Length; slot++)
			{
				if ((slot < firstSlot || slot > lastSlot) && window.Columns[slot] is long column && column >= firstColumn && column <= lastColumn)
					overlaps = true;
			}
			if (overlaps)
				continue;

			long?[] columns = window.Columns.ToArray();
			for (int slot = firstSlot; slot <= lastSlot; slot++)
				columns[slot] = firstColumn + (slot - firstSlot);
			ActiveWindow candidate = new(columns, window.Height, width);
			if (CanApplySharedLayout(candidate, null))
				next = candidate;
		}
		return next;
	}

	private int GetRecenterDirection(int leftTile, int rightTile)
	{
		if (leftTile < RecenterThresholdTiles)
		{
			return -1;
		}

		return rightTile > _window!.Width - RecenterThresholdTiles ? 1 : 0;
	}

	private int GetSafeRecenterShift(int direction, bool reportWait = false)
	{
		int limit = _window?.IsContiguous == true ? GetRecenterShiftTiles() : 0;
		if (Main.netMode == NetmodeID.Server)
		{
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				RemoteClient client = Netplay.Clients[i];
				if (client != null && client.IsActive && client.State >= JoiningState && client.State < PlayingState)
				{
					if (reportWait && ShouldLogLayoutWait(LayoutWait.Joining, i))
						Mod.Logger.Debug($"Cannot shift layout {_layoutRevision} {(direction < 0 ? "left" : "right")} while player {i} is joining (state {client.State}).");
					limit = 0;
					break;
				}

				Player player = Main.player[i];
				if (!player.active || limit == 0)
					continue;
				bool movable = limit >= _geometry.Width;

				if (TryGetPendingRespawnTarget(player, out long pendingX) && _window!.ContainsGlobal(pendingX, 0))
				{
					int x = _window.ToLocalX(pendingX);
					int pendingClearance = direction > 0 ? x : _window.Width - 1 - x;
					limit = Math.Clamp(pendingClearance - RespawnWindowPaddingTiles, 0, limit);
					if (reportWait && movable && limit < _geometry.Width && ShouldLogLayoutWait(LayoutWait.Respawn, i))
						Mod.Logger.Debug($"Player {i}'s respawn point at global X {pendingX} prevents shifting layout {_layoutRevision} {(direction < 0 ? "left" : "right")}.");
				}
				if (player.dead)
					continue;

				double clearance = direction > 0 ? player.position.X / 16d
					: _window!.Width - ((double)player.position.X + player.width) / 16d;
				limit = (int)Math.Clamp(clearance - RecenterThresholdTiles, 0d, limit);
				if (reportWait && movable && limit < _geometry.Width && ShouldLogLayoutWait(LayoutWait.Occupied, i))
					Mod.Logger.Debug($"Player {i} has only {clearance:0.0} tiles of clearance to shift layout {_layoutRevision} {(direction < 0 ? "left" : "right")}.");
			}
		}

		return direction * (limit / _geometry.Width * _geometry.Width);
	}

	private bool TryRecenterInDirection(int direction)
	{
		int shift = direction == 0 ? 0 : GetSafeRecenterShift(direction);
		ChunkCoord? failure = null;
		bool ready = shift != 0 && TryEnsureRecenterTargetWindowReady(direction, generateMissing: true, out failure);
		if (failure is ChunkCoord failed && Main.netMode == NetmodeID.Server)
		{
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				Player player = Main.player[i];
				if (!player.active || player.dead) continue;
				int x = (int)(player.Center.X / EntityTilePixels);
				if (GetRecenterDirection(x, x) == direction)
					ReportGenerationFailure(player, (failed, true));
			}
		}
		else if (failure.HasValue && Main.netMode == NetmodeID.SinglePlayer)
			ReportGenerationFailure(Main.LocalPlayer, (failure.Value, true));
		if (direction != 0 && !ready && ShouldLogLayoutWait(shift == 0 ? LayoutWait.Clearance : LayoutWait.Generation))
			Mod.Logger.Debug($"Waiting for {(shift == 0 ? "clearance" : "chunk generation")} to shift layout {_layoutRevision} {(direction < 0 ? "left" : "right")} ({Math.Abs(shift)} tiles, left ready: {_leftEdgeGenerated}, right ready: {_rightEdgeGenerated}).");
		if (ready)
		{
			long origin = checked(_window!.OriginX + shift);
			ready = ExecuteChunkAlignedWindowMove(CreateActiveWindow(origin, _window.Width, _window.Height));
		}
		return ready;
	}

	private bool MoveWindowToContain(long globalTileX, Player relocatingPlayer)
	{
		return _window != null && TryCoverRelocationRange(new GlobalRange(globalTileX, globalTileX), relocatingPlayer);
	}

	private bool ExecuteChunkAlignedWindowMove(ActiveWindow next, Player? relocatingPlayer = null, [CallerMemberName] string source = "")
	{
		if (_hardmodeWindow != null && ShouldLogLayoutWait(LayoutWait.Hardmode))
			Mod.Logger.Debug($"Waiting for hardmode conversion to finish before moving layout {_layoutRevision}.");
		// 保存线程可以等待已开始的移动。游戏线程不等磁盘，也不在保存期间发起交互准备。
		bool moved = false;
		if (_hardmodeWindow == null && _savingWorld == null && Monitor.TryEnter(_layoutSaveLock))
		{
			try
			{
				moved = CanApplySharedLayout(next, relocatingPlayer, reportWait: true) &&
					CanCommitNetworkWindowMove(next, relocatingPlayer) && CommitWindowMove(next, source);
			}
			finally
			{
				Monitor.Exit(_layoutSaveLock);
			}
		}
		return moved;
	}

	private bool CommitWindowMove(ActiveWindow next, string source)
	{
		Stopwatch timing = Stopwatch.StartNew();
		int reused = 0;
		ActiveWindow previous = _window!;
		if (_pylonsDirty)
			RefreshPylonIndex();
		WindowColumnTransition transition = new(previous, next);
		List<ChunkCoord> leavingChunks = new();
		List<ChunkCoord> enteringChunks = new();
		int rows = ChunkGeometry.FloorDiv(next.Height - 1, _geometry.Height) + 1;
		for (int slot = 0; slot < transition.SourceSlots.Length; slot++)
		{
			long? oldColumn = previous.Columns[slot];
			long? newColumn = next.Columns[slot];
			// 空槽不算复用；同一全球列换了本地槽仍需要搬运。
			if (transition.SourceSlots[slot] >= 0)
			{
				reused += rows;
			}
			if (oldColumn == newColumn)
				continue;

			if (oldColumn.HasValue && !next.ContainsGlobal(previous.ToGlobalX(slot * _geometry.Width), 0))
			{
				for (int row = 0; row < rows; row++)
					leavingChunks.Add(new ChunkCoord(oldColumn.Value, row));
			}
			if (newColumn.HasValue && transition.SourceSlots[slot] < 0)
			{
				for (int row = 0; row < rows; row++)
					enteringChunks.Add(new ChunkCoord(newColumn.Value, row));
			}
		}

		PlayerAnchor[] playerAnchors = CapturePlayerAnchors(previous);
		long revision = checked(_layoutRevision + 1);
		// 已落入存储的进入块无需接管生成器。与专服一样保留按全局坐标排队的工作，
		// 迟到结果仍由ApplyPumpedChunk核对存储和当前窗口，不能清空其他位置的预取。
		bool residentOnly = Main.netMode == NetmodeID.Server ||
			(_store is TwldChunkStore store && enteringChunks.All(store.IsGenerated));
		if (!residentOnly)
		{
			if (_chunkPump?.WaitForIdle() == false)
			{
				Mod.Logger.Warn($"Postponed window change while chunk generation is still running. source={source} revision={_layoutRevision} entering={enteringChunks.Count} planAndWaitMs={timing.Elapsed.TotalMilliseconds:F1}");
				return false;
			}
			_chunkPump?.Pump(ApplyPumpedChunk, drain: true);
			_chunkPump?.Invalidate();
			_failedGeneration.Clear();
			_generationAlerts.Clear();
		}

		MarkActiveNpcAreasDirty();

		Dictionary<ChunkCoord, (ChunkData Chunk, bool LoadedFromStore)> enteringChunkData = new(enteringChunks.Count);
		List<ChunkCoord> missingEnteringChunks = new();
		foreach (ChunkCoord coord in enteringChunks)
		{
			ChunkData? storedChunk = LoadStoredChunk(coord);
			if (storedChunk != null)
			{
				enteringChunkData[coord] = (storedChunk, LoadedFromStore: true);
			}
			else
			{
				missingEnteringChunks.Add(coord);
			}
		}

		if (missingEnteringChunks.Count > 0)
		{
			if (residentOnly)
			{
				foreach (ChunkCoord missing in missingEnteringChunks)
					_chunkPump?.Request(missing, ChunkGenPriority.Visible);
				return false;
			}
			if (_generator == null)
			{
				return false;
			}

			if (_generator is IChunkGeneratorPreloader preloader)
			{
				preloader.Prepare(missingEnteringChunks, _geometry);
			}

			foreach (ChunkCoord coord in missingEnteringChunks)
			{
				ChunkData chunk = _generator.Generate(coord, _geometry);
				if (!chunk.Generated)
				{
					return false;
				}

				// 后续坐标生成失败时，重试仍能从存储读取本区块。
				SaveChunk(chunk);
				enteringChunkData[coord] = (chunk, LoadedFromStore: false);
			}
		}

		using MapLightTransition mapLightTransition = Main.dedServ ? default : new(this, waitForLocalPlayer: true);
		ModContent.GetInstance<InfiniteWorldPlayerMapSystem>().CaptureCurrentWindow(_window!);
		FlushWindowChunks(leavingChunks);
		foreach (ChunkCoord coord in leavingChunks)
			_activeLiquidOffsets.Remove(coord);

		ImproveGameCompat.Instance?.Capture(_globes, previous);
		VanillaPersistenceAdapter.RemapWindowObjects(previous, next);
		_window = next;
		_chunkPump?.UpdateRegionCenter(next);
		_layoutRevision = revision;
		ShiftEntities(previous, _window);
		if (!previous.IsContiguous && next.IsContiguous)
			ResetNpcSpawnLimitViews();
		RemapLocalTiles(transition);

		RestoreWindowMoveChunks(enteringChunks, enteringChunkData);
		ImproveGameCompat.Instance?.Project(next, (_globes, _dungeonEntrances));
		UpdateSuspendedNpcs(next);
		if (Main.netMode == NetmodeID.Server || (_hasWorldSpawn && _window!.ContainsGlobal(_worldSpawnGlobalX, _worldSpawnTileY)))
			UpdateSpawnProjection();
		ModContent.GetInstance<InfiniteWorldPlayerMapSystem>().RestoreCurrentWindow(_window!);
		RequestMapRedraw();

		RefreshProjectedHomes();
		RestorePlayerAnchors(playerAnchors, next);
		mapLightTransition.CompleteMove(next);
		SyncWindowStateIfNeeded(force: true, transition);
		RefreshTownRoster(next);
		MagicStorageCompat.Instance?.SyncRestoredCenters();
		// 重映射与回窗都不走晶塔的Place/Kill。原版增删包使用局部坐标，必须晚于布局包。
		Main.PylonSystem.RequestImmediateUpdate();
		RefreshPylonIndex();
		ReconcileDungeonOldMan();
		Mod.Logger.Info($"WindowMove source={source} revision={revision} left={(next.IsContiguous ? next.ToGlobalX(0) : (long?)null)} " +
			$"entering={enteringChunks.Count} leaving={leavingChunks.Count} reused={reused} missing={missingEnteringChunks.Count} " +
			$"total={timing.Elapsed.TotalMilliseconds:F1}ms");
		return true;
	}

	private ActiveWindow CreateActiveWindow(long originX, int width, int height)
	{
		return new ActiveWindow(originX, width, height, _geometry.Width);
	}

	private static void RemapSentSections(WindowColumnTransition transition)
	{
		int rows = Main.maxSectionsY;
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			RemoteClient client = Netplay.Clients[i];
			if (!Main.player[i].active || client == null || !client.IsConnected())
				continue;

			bool[,] sent = client.TileSections;
			foreach ((int source, int dest) in transition.Copies)
			{
				for (int row = 0; row < rows; row++)
					sent[dest, row] = sent[source, row];
			}
			foreach (int dest in transition.ClearSlots)
			{
				for (int row = 0; row < rows; row++)
					sent[dest, row] = false;
			}
		}
	}

	private void FlushActiveWindow()
	{
		if (_hardmodeWindow != null && _hardmodeWindow == _window)
			MarkLocalAreaDirty(0, 0, _window.Width - 1, _window.Height - 1);
		if (_window == null || _store == null)
		{
			return;
		}

		// 地图投影不在这里捕获。Main.Map只在两个时机可靠：窗口平移前
		// （ExecuteChunkAlignedWindowMove）和WorldMap.Save钩子里。世界保存路径调用本方法时
		// Main.Map可能已卸载/重建，在这里捕获会让NRE冒进SaveWorldData，
		// 并连带丢掉整个mod的世界数据。
		MarkActiveNpcAreasDirty();
		List<ChunkCoord> activeChunks = new(EnumerateActiveChunks());
		if (_generator is IChunkGeneratorPreloader preloader)
		{
			preloader.Prepare(activeChunks, _geometry);
		}

		foreach (ChunkCoord coord in activeChunks)
		{
			// 干净的活动块已由原版保存。离窗路径仍须检查存储中是否有实际副本。
			if (!_dirtyChunks.IsDirty(coord) && (_generatedChunks.Contains(coord) || _store.Exists(coord)))
			{
				continue;
			}

			CaptureAndSaveChunk(coord);
		}

		RefreshDynamicBoundaryCoverage();
	}

	private void RestoreActiveWindow(IReadOnlySet<NpcPersistenceKey>? carriedNpcs = null)
	{
		if (_chunkPump?.WaitForIdle() == false)
		{
			Mod.Logger.Warn("Skipped restoring the active window while chunk generation is still running.");
			return;
		}
		_chunkPump?.Pump(ApplyPumpedChunk, drain: true);
		_chunkPump?.Invalidate();
		_failedGeneration.Clear();
		_generationAlerts.Clear();

		int loadedChunkCount = 0;
		int generatedChunkCount = 0;
		int regeneratedChunkCount = 0;

		if (_window == null || _store == null || _generator == null)
		{
			return;
		}

		List<ChunkCoord> activeChunks = new(EnumerateActiveChunks());
		if (_generator is IChunkGeneratorPreloader preloader)
		{
			preloader.Prepare(activeChunks, _geometry);
		}

		HashSet<ChunkCoord> chunksToCapture = new();
		Dictionary<ChunkCoord, ChunkData> chunksToSave = new();
		foreach (ChunkCoord coord in activeChunks)
		{
			ChunkData? storedChunk = LoadStoredChunk(coord);
			bool loadedFromStore = storedChunk != null;
			ChunkData chunk;
			if (storedChunk != null)
			{
				if (_generator is ChunkGenerator gen
					&& !storedChunk.Generated && ChunkGenerationStages.IsBefore(storedChunk.GenerationStage, ChunkGenerationStage.Complete))
				{
					chunk = gen.GenerateUpToStage(coord, _geometry,
						ChunkGenerationStage.Complete, storedChunk);
					regeneratedChunkCount++;
				}
				else
				{
					chunk = storedChunk;
				}
			}
			else
			{
				chunk = _generator.Generate(coord, _geometry);
			}
			if (!loadedFromStore)
			{
				if (!chunk.Generated)
					throw new InvalidOperationException($"Generator did not complete active chunk {coord}.");

				SaveChunk(chunk);
			}

			ApplyChunk(chunk, carriedNpcs);
			if (loadedFromStore)
			{
				loadedChunkCount++;
			}
			else
			{
				generatedChunkCount++;
			}

			if (!loadedFromStore || (chunk.Dirty && _dirtyChunks.IsDirty(coord)))
			{
				chunksToCapture.Add(coord);
			}
			else if (chunk.Dirty)
			{
				chunksToSave[coord] = chunk;
			}
			else
			{
				_dirtyChunks.MarkClean(chunk.Coord);
			}
		}

		MagicStorageCompat.Instance?.RebuildLinks();
		ImproveGameCompat.Instance?.Project(_window, (_globes, _dungeonEntrances));
		if (activeChunks.Count > 0)
		{
			// 对齐原版section管线：图格载入局部地图后，将局部section标记为已加载，
			// 并按section而非零散chunk加帧。
			Main.sectionManager?.SetTilesLoaded(0, 0, Main.maxTilesX - 1, Main.maxTilesY - 1);
			bool skippedFullSectionFrame = generatedChunkCount == 0;
			if (!skippedFullSectionFrame)
				FrameChunkRange(activeChunks);
		}

		foreach (ChunkCoord coord in chunksToCapture)
		{
			CaptureAndSaveChunk(coord);
		}

		foreach (KeyValuePair<ChunkCoord, ChunkData> pending in chunksToSave)
		{
			if (!chunksToCapture.Contains(pending.Key))
			{
				SaveChunk(pending.Value);
			}
		}

		RefreshDynamicBoundaryCoverage();
		UpdateDynamicWorldBounds();
		RequestMapRedraw();
	}

	private void FlushWindowChunks(IReadOnlyCollection<ChunkCoord> coords)
	{
		if (_store == null || coords.Count == 0)
		{
			return;
		}

		foreach (ChunkCoord coord in coords)
		{
			bool isDirty = _dirtyChunks.IsDirty(coord);
			bool existsInStore = _store is TwldChunkStore saved ? saved.IsGenerated(coord) : _store.Exists(coord);
			if (!isDirty && existsInStore)
			{
				continue;
			}

			CaptureAndSaveChunk(coord);
		}
	}

	private void RestoreWindowMoveChunks(
		IReadOnlyCollection<ChunkCoord> enteringChunks,
		IReadOnlyDictionary<ChunkCoord, (ChunkData Chunk, bool LoadedFromStore)> enteringChunkData)
	{
		if (_window == null)
		{
			return;
		}

		HashSet<long> generatedColumns = new();
		HashSet<ChunkCoord> chunksToCapture = new();
		Dictionary<ChunkCoord, ChunkData> chunksToSave = new();
		foreach (ChunkCoord coord in enteringChunks)
		{
			(ChunkData chunk, bool loadedFromStore) = enteringChunkData[coord];
			ApplyChunk(chunk);
			if (!loadedFromStore)
			{
				generatedColumns.Add(coord.X);
			}

			if (!loadedFromStore || (chunk.Dirty && _dirtyChunks.IsDirty(coord)))
			{
				chunksToCapture.Add(coord);
			}
			else if (chunk.Dirty)
			{
				chunksToSave[coord] = chunk;
			}
			else
			{
				_dirtyChunks.MarkClean(chunk.Coord);
			}
		}

		MagicStorageCompat.Instance?.RebuildLinks();
		if (enteringChunks.Count > 0 && (generatedColumns.Count != 0 || Main.sectionManager != null))
		{
			// 一个布局可以同时在两端换列。按列分组，避免把中间保留的片段和隔离槽一起加帧。
			foreach (IGrouping<long, ChunkCoord> column in enteringChunks.GroupBy(coord => coord.X))
			{
				int x = _window.ToLocalX(_geometry.GetChunkStartX(column.First()));
				Main.sectionManager?.SetTilesLoaded(x, 0, x + _geometry.Width - 1, _window.Height - 1);
				if (generatedColumns.Contains(column.Key))
					FrameChunkRange(column.ToArray());
			}
		}

		foreach (ChunkCoord coord in chunksToCapture)
		{
			CaptureAndSaveChunk(coord);
		}

		foreach (KeyValuePair<ChunkCoord, ChunkData> pending in chunksToSave)
		{
			if (!chunksToCapture.Contains(pending.Key))
			{
				SaveChunk(pending.Value);
			}
		}

		RefreshDynamicBoundaryCoverage();
		UpdateDynamicWorldBounds();
	}

	private void RemapLocalTiles(WindowColumnTransition transition)
	{
		int width = _geometry.Width;
		int height = _window!.Height;
		foreach ((int source, int dest) in transition.Copies)
		{
			for (int offset = 0; offset < width; offset++)
			{
				for (int y = 0; y < height; y++)
					Main.tile[dest * width + offset, y].CopyFrom(Main.tile[source * width + offset, y]);
			}
		}
		foreach (int dest in transition.ClearSlots)
		{
			for (int offset = 0; offset < width; offset++)
			{
				for (int y = 0; y < height; y++)
					Main.tile[dest * width + offset, y].ClearEverything();
			}
		}

		// 原版只为尚未加帧的section计算方块和墙的连接。完成标记必须跟随源列，不能留在旧槽位。
		if (!Main.dedServ && Main.sectionManager != null)
			RemapSectionState(transition);
	}

	private static void RequestMapRedraw()
	{
		if (Main.dedServ || !Main.mapEnabled || Main.Map == null)
		{
			return;
		}

		// 增量队列中的局部坐标属于旧窗口。未探索格透明，无法覆盖旧窗口的像素。
		// 走原版地图加载的绘制入口，先清空纹理，再让section从新投影重绘。
		MapHelper.numUpdateTile = 0;
		Main.sectionManager?.ClearMapDraw();
		Main.clearMap = true;
		Main.loadMap = true;
	}

	private IEnumerable<ChunkCoord> EnumerateActiveChunks()
	{
		if (_window == null)
		{
			yield break;
		}

		int rows = ChunkGeometry.FloorDiv(_window.Height - 1, _geometry.Height) + 1;
		for (int localX = 0; localX < _window.Width; localX += _geometry.Width)
		{
			if (!_window.ContainsLocal(localX, 0))
				continue;

			long column = _geometry.GetChunkCoord(_window.ToGlobalX(localX), 0).X;
			for (int row = 0; row < rows; row++)
				yield return new ChunkCoord(column, row);
		}
	}

	private void CaptureAndSaveChunk(ChunkCoord coord)
	{
		ActiveWindow window = _window!;
		ChunkData chunk = LoadStoredChunk(coord) ?? new ChunkData(coord, _geometry.Width, _geometry.Height);
		chunk.Generated = true;
		_activeLiquidOffsets.Remove(coord, out List<ushort>? offsets);
		offsets?.Clear();

		for (int x = 0; x < _geometry.Width; x++)
		{
			long globalX = _geometry.GetChunkStartX(coord) + x;
			if (!window.ContainsGlobal(globalX, 0))
				continue;

			int localX = window.ToLocalX(globalX);
			for (int y = 0; y < _geometry.Height; y++)
			{
				int localY = _geometry.GetChunkStartY(coord) + y;
				if (localY < 0 || localY >= window.Height)
				{
					continue;
				}

				TileSnapshot tile = TileSnapshotAdapter.Capture(Main.tile[localX, localY]);
				chunk.SetTileWithoutDirty(x, y, tile);
				if (tile.LiquidType > LiquidID.Shimmer || tile.LiquidAmount == 0 && tile.LiquidType != LiquidID.Water)
					(offsets ??= new()).Add(checked((ushort)(x * _geometry.Height + y)));
			}
		}

		if (offsets is { Count: > 0 })
			_activeLiquidOffsets.Add(coord, offsets);
		chunk.Dirty = true;
		VanillaPersistenceAdapter.Capture(chunk, _geometry, window);
		SaveChunk(chunk, transferOwnership: true);
	}

	public void MarkLocalAreaDirty(int leftTile, int topTile, int rightTile, int bottomTile)
	{
		if (!IsInfiniteWorld || UsesRemoteWindowState || _window == null)
		{
			return;
		}

		MarkProjectedAreaDirty(_window, new Rectangle(leftTile, topTile, rightTile - leftTile + 1, bottomTile - topTile + 1));
	}

	private void MarkProjectedAreaDirty(ActiveWindow window, Rectangle area)
	{
		int leftTile = Math.Clamp(area.Left, 0, window.Width - 1);
		int rightTile = Math.Clamp(area.Right - 1, 0, window.Width - 1);
		int topTile = Math.Clamp(area.Top, 0, window.Height - 1);
		int bottomTile = Math.Clamp(area.Bottom - 1, 0, window.Height - 1);
		if (leftTile > rightTile)
		{
			(leftTile, rightTile) = (rightTile, leftTile);
		}

		if (topTile > bottomTile)
		{
			(topTile, bottomTile) = (bottomTile, topTile);
		}

		int firstLocalX = leftTile - leftTile % _geometry.Width;
		int firstRow = topTile / _geometry.Height;
		int lastRow = bottomTile / _geometry.Height;
		for (int x = firstLocalX; x <= rightTile; x += _geometry.Width)
		{
			if (!window.ContainsLocal(x, 0))
				continue;

			long column = _geometry.GetChunkCoord(window.ToGlobalX(x), 0).X;
			for (int row = firstRow; row <= lastRow; row++)
				_dirtyChunks.MarkDirty(new ChunkCoord(column, row));
		}
	}

	private ChunkData? LoadStoredChunk(ChunkCoord coord)
	{
		ChunkData? chunk = _store?.Load(coord);
		if (chunk?.Generated == true)
		{
			_generatedChunks.Add(coord);
		}

		return chunk;
	}

	private void SaveChunk(ChunkData chunk, bool transferOwnership = false)
	{
		if (transferOwnership && _store is TwldChunkStore store) store.SaveOwnedChunk(chunk);
		else _store!.Save(chunk);
		if (chunk.Generated && _generatedChunks.Add(chunk.Coord))
		{
			InvalidateBoundaryCoverage();
		}

		_dirtyChunks.MarkClean(chunk.Coord);
	}

	private void InvalidateBoundaryCoverage()
	{
		_boundaryCoverageLayout = null;
	}

	private void ApplyChunk(ChunkData chunk, IReadOnlySet<NpcPersistenceKey>? carriedNpcs = null, bool applyTiles = true)
	{
		_globes.Record(chunk);
		VanillaPersistenceAdapter.ClearLocalRange(chunk, _geometry, _window!, carriedNpcs);
		if (applyTiles) ProjectChunkTiles(chunk);
		VanillaPersistenceAdapter.Restore(chunk, _window!, carriedNpcs);
		// 持久化适配器会恢复模组方块身份。进度替换必须在它之后、区块加帧与同步之前执行。
		if (applyTiles && Main.netMode != NetmodeID.MultiplayerClient && !WorldGen.gen)
		{
			foreach (Func<ChunkTileUpgrade?> resolve in ChunkGenTasks.Upgrades)
			{
				if (resolve() is ChunkTileUpgrade upgrade) ApplyTileUpgrade(chunk, upgrade);
			}
		}
	}

	private void ApplyTileUpgrade(ChunkData chunk, ChunkTileUpgrade upgrade)
	{
		int top = _geometry.GetChunkStartY(chunk.Coord);
		int end = Math.Min(Math.Min(top + chunk.Height, _window!.Height), upgrade.EndY);
		if (top >= end || upgrade.From == upgrade.To) return;
		if (upgrade.From >= TileLoader.TileCount || upgrade.To >= TileLoader.TileCount ||
			Main.tileFrameImportant[upgrade.From] || Main.tileFrameImportant[upgrade.To])
			throw new InvalidOperationException($"Invalid simple tile upgrade {upgrade.From} -> {upgrade.To}.");
		long left = _geometry.GetChunkStartX(chunk.Coord);
		bool changed = false;
		for (int x = 0; x < chunk.Width; x++)
		{
			int localX = _window.ToLocalX(left + x);
			for (int y = top; y < end; y++)
			{
				Tile tile = Main.tile[localX, y];
				if (!tile.HasTile || tile.TileType != upgrade.From) continue;
				tile.TileType = upgrade.To;
				WorldGen.SquareTileFrame(localX, y);
				changed = true;
			}
		}
		if (changed)
		{
			chunk.Dirty = true;
			_dirtyChunks.MarkDirty(chunk.Coord);
		}
	}

	private void ProjectChunkTiles(ChunkData chunk)
	{
		ActiveWindow window = _window!;
		bool indexGlobes = ImproveGameCompat.Instance != null;
		long globalStartX = _geometry.GetChunkStartX(chunk.Coord);
		int localStartY = _geometry.GetChunkStartY(chunk.Coord);
		int firstY = Math.Max(0, -localStartY);
		int endY = Math.Min(chunk.Height, window.Height - localStartY);
		_activeLiquidOffsets.Remove(chunk.Coord, out List<ushort>? offsets);
		offsets?.Clear();
		for (int x = 0; x < chunk.Width; x++)
		{
			int localX = window.ToLocalX(globalStartX + x);
			for (int y = firstY; y < endY; y++)
			{
				TileSnapshot tile = chunk[x, y];
				Tile projected = Main.tile[localX, localStartY + y];
				TileSnapshotAdapter.Apply(projected, tile);
				if (indexGlobes && GlobeIndex.IsCandidate(tile))
					_globes.Observe(new GlobalTilePosition(globalStartX + x, localStartY + y), projected);
				if (tile.LiquidType > LiquidID.Shimmer || tile.LiquidAmount == 0 && tile.LiquidType != LiquidID.Water)
					(offsets ??= new()).Add(checked((ushort)(x * _geometry.Height + y)));
			}
		}
		if (offsets is { Count: > 0 })
			_activeLiquidOffsets.Add(chunk.Coord, offsets);
	}

	private void FrameChunkRange(IReadOnlyCollection<ChunkCoord> coords)
	{
		if (_window == null || coords.Count == 0)
		{
			return;
		}

		int minSectionX = int.MaxValue;
		int maxSectionX = int.MinValue;
		int minSectionY = int.MaxValue;
		int maxSectionY = int.MinValue;
		foreach (ChunkCoord coord in coords)
		{
			int localStartX = _window.ToLocalX(_geometry.GetChunkStartX(coord));
			int localStartY = _geometry.GetChunkStartY(coord);
			int sectionX = Netplay.GetSectionX(localStartX);
			int sectionY = Netplay.GetSectionY(localStartY);
			minSectionX = Math.Min(minSectionX, sectionX);
			maxSectionX = Math.Max(maxSectionX, sectionX);
			minSectionY = Math.Min(minSectionY, sectionY);
			maxSectionY = Math.Max(maxSectionY, sectionY);
		}

		if (Main.sectionManager != null)
		{
			WorldGen.SectionTileFrame(minSectionX, minSectionY, maxSectionX, maxSectionY);
		}
		else
		{
			WorldGen.GetSectionBounds(minSectionX, minSectionY, maxSectionX, maxSectionY, out int left, out int right, out int top, out int bottom);
			// 专用服务器没有客户端section管理器，仍需对新投影的图格加帧。
			for (int x = left - 1; x <= right; x++)
			{
				for (int y = top - 1; y <= bottom; y++)
					WorldGen.Reframe(x, y, resetFrame: true);
			}
		}
	}

	private void ShiftEntities(ActiveWindow previous, ActiveWindow next)
	{
		bool contiguous = previous.IsContiguous && next.IsContiguous;
		double uniformShift = contiguous ? (double)((decimal)previous.OriginX - next.OriginX) : 0d;
		bool StaysMapped(float pixelX)
		{
			int x = (int)Math.Floor(pixelX / 16d);
			return previous.ContainsLocal(x, 0) && next.ContainsGlobal(previous.ToGlobalX(x), 0);
		}

		Vector2 OffsetAt(float pixelX)
		{
			int localX = (int)Math.Floor(pixelX / 16d);
			double shift = 0;
			if (contiguous)
				shift = uniformShift;
			else if (previous.ContainsLocal(localX, 0))
			{
				long globalX = previous.ToGlobalX(localX);
				if (next.ContainsGlobal(globalX, 0))
					shift = next.ToLocalX(globalX) - localX;
			}
			return new Vector2((float)(shift * 16d), 0f);
		}

		Vector2 screenOffset = OffsetAt(Main.screenPosition.X);
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (player == null || !player.active)
			{
				continue;
			}

			player.GetModPlayer<InfiniteWorldPlayer>().ProjectWorldPoints(next);
			Vector2 offset = OffsetAt(player.position.X);
			if (!contiguous && i == Main.myPlayer)
				screenOffset = offset;
			player.position += offset;
			player.oldPosition += offset;
		}

		if (!UsesRemoteWindowState)
			ProjectNpcGroups(previous, next);
		foreach (NPC npc in Main.npc)
		{
			if (npc == null || !npc.active)
			{
				continue;
			}

			if (!StaysMapped(npc.position.X))
			{
				npc.active = false;
				continue;
			}

			Vector2 offset = OffsetAt(npc.position.X);
			MoveNpcProjection(npc, offset.X);
		}

		foreach (Item item in Main.item)
		{
			if (item == null || !item.active)
			{
				continue;
			}

			if (StaysMapped(item.position.X))
				item.position += OffsetAt(item.position.X);
			else
				item.active = false;
		}

		foreach (Projectile projectile in Main.projectile)
		{
			if (projectile == null || !projectile.active)
			{
				continue;
			}

			if (!StaysMapped(projectile.position.X))
			{
				projectile.active = false;
				continue;
			}

			Vector2 offset = OffsetAt(projectile.position.X);
			projectile.position += offset;
			projectile.oldPosition += offset;
		}

		Main.screenPosition += screenOffset;
	}

	private readonly record struct PlayerAnchor(int WhoAmI, long? GlobalTileX, float PixelOffsetX, float LocalY, float OldLocalY);

	private static PlayerAnchor[] CapturePlayerAnchors(ActiveWindow window)
	{
		List<PlayerAnchor> anchors = new();
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (player == null || !player.active)
				continue;

			int x = (int)Math.Floor(player.position.X / 16d);
			long? globalX = window.ContainsLocal(x, 0) ? window.ToGlobalX(x) : null;
			anchors.Add(new PlayerAnchor(i, globalX, player.position.X - x * 16, player.position.Y, player.oldPosition.Y));
		}
		return anchors.ToArray();
	}

	private static void RestorePlayerAnchors(PlayerAnchor[] anchors, ActiveWindow window)
	{
		foreach (PlayerAnchor anchor in anchors)
		{
			Player player = Main.player[anchor.WhoAmI];
			if (player == null || !player.active)
				continue;

			if (anchor.GlobalTileX is long globalX && window.ContainsGlobal(globalX, 0))
			{
				float x = window.ToLocalX(globalX) * 16 + anchor.PixelOffsetX;
				player.oldPosition.X += x - player.position.X;
				player.position.X = x;
			}
			player.position.Y = anchor.LocalY;
			player.oldPosition.Y = anchor.OldLocalY;
		}
	}

}
