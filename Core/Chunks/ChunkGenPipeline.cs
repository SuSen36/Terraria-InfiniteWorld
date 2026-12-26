using System;
using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 区块生成管线。阶段顺序由ChunkGenerationStages的parent链决定，注册顺序仅由内部构建过程维护。
/// </summary>
public sealed class ChunkGenPipeline
{
	private readonly List<ChunkGenPass> _passes = new();
	private (int Before, MaterialPass Pass)[]? _materials;
	private IReadOnlyList<int> _inputOrder = Array.Empty<int>();

	// 版本只作特征标识。生产顺序仍来自注册列表，调用方不能在取输入时自行扩大邻域。
	internal readonly record struct InputContract((int X, int Y)? Tiles, (int X, int Y) Support = default, bool DirtWallCandidates = false, bool ExactNeighbors = false, bool ExistingCandidatesOnly = false)
	{
		internal void Check(ChunkCoord center, ChunkCoord source)
		{
			if (Tiles is { } range && (Math.Abs(source.X - center.X) > range.X || Math.Abs(source.Y - center.Y) > range.Y))
				throw new InvalidOperationException($"Input {source} outside {range} of {center}.");
		}
	}

	// 绑定的请求中心来自管线。基础阶段和后续层在第一次物化前执行同一项校验。
	internal readonly record struct InputWindow(int Version, ChunkCoord Center, InputContract Contract, int Columns, int Rows)
	{
		internal void Check(ChunkCoord source)
		{
			if (source.X < 0 || source.X >= Columns || (uint)source.Y >= Rows)
				throw new InvalidOperationException($"Source {source} outside input {Version} at {Center}.");
			Contract.Check(Center, source);
		}
	}

	// 同步执行期间只有管线能发放读取权。嵌套的来源求值不能继承外层Pass的权限。
	[ThreadStatic] private static ChunkGenContext? _executing;
	[ThreadStatic] private static InputWindow _input;

	internal static InputWindow RequireInput(ChunkGenContext context, int version)
	{
		RegionalTerrain region = context.Region;
		InputWindow input = _input;
		if (_executing != context || PassLayer.EvaluatingIn(region) || MaterialPass.ReplayingIn(region) || input.Version != version ||
			version == 0 || input.Center != context.RegionOwner)
			throw new InvalidOperationException($"Invalid pipeline input {version} at {context.Coord}, active {input.Version}.");
		return input;
	}

	// 整区许可只在本阶段建计划时生效。持有已发布的层不能再次打开它的工作区。
	internal static void RequirePlan(RegionalTerrain region, int version)
	{
		if ((_executing == null || _executing.Region != region || _input.Version != version ||
			 PassLayer.EvaluatingIn(region) || MaterialPass.ReplayingIn(region)))
			throw new InvalidOperationException($"Inactive terrain plan {version}, active {_input.Version}.");
	}

	private static readonly InputContract MudInput = new((1, 1));
	[ThreadStatic] private static ChunkGenPass? _activePass;
	internal static string? ActiveConsumer => _activePass?.GetType().Name;

	// 从已校验的图格或支撑读取进入更早的泥草阶段。邻域不能以刚读到的邻块为中心再次扩张。
	internal static void RequireMudSource(RegionalTerrain region, ChunkCoord key)
	{
		{
			if (_executing == null || _executing.Region != region || MaterialPass.ReplayingIn(region) && !RegionalTileField.FoundationOwner.HasValue)
				throw new InvalidOperationException($"Inactive jungle source at {key}.");
			if (RegionalTileField.FoundationOwner is ChunkCoord owner)
				MudInput.Check(owner, key);
			else if (_activePass is MudCavesToGrassPass && !PassLayer.EvaluatingIn(region))
				MudInput.Check(_executing.RegionOwner, key);
			else if (!region.Settings.NotTheBees || PassLayer.EvaluatingIn(region) ||
				_input.Version != ChunkGenerator.RegionalFinalCleanupVersion)
				throw new InvalidOperationException($"No jungle source for {ActiveConsumer} at {key}.");
		}
	}

	private static InputContract DescribeInput(ChunkGenContext context, int version)
	{
		RegionalTerrain region = context.Region;
		InputContract contract = default;
		{
			int height = context.Geometry.Height;
			int furnishingRadius = 0;
			int dirtRadius = 0;
			if (version == ChunkGenerator.RegionalCleanUpDirtVersion)
			{
				lock (region.GenerationLock)
				{
					dirtRadius = region[version]?.SourceRadius?.X ??
						(context.DirtWalls ??= new CleanUpDirtPass.WallPlan(region.RequireLayer(ChunkGenerator.RegionalShimmerVersion))).Radius;
				}
			}
			if (version == ChunkGenerator.RegionalTempleVersion)
			{
				// 只用已发布父房元数据。最大房宽加左右刷帧、机关及两侧排液的覆盖范围。
				for (JungleTemplePass.Result? temple = region.RequireLayer(ChunkGenerator.RegionalJungleTempleVersion).Temple;
					temple != null; temple = temple.Next)
					furnishingRadius = Math.Max(furnishingRadius, 3 + (temple.Bounds.Width + 2 * JungleTemplePass.FurnishingReadBorder) / context.Geometry.Width);
			}
			contract = version switch
			{
				// 丛林泥刷按相交块列切片，横向只读刷帧邻页。沙漠重试各自以蜂巢中心为锚。
				ChunkGenerator.RegionalJungleVersion => new((1, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalFullDesertVersion => new((1 + (region.Layout.DesertRadius + RegionalTerrain.FrameDepthLimit) / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				// 任一相交页都可能首次试画整座岛。最下方候选页须能读到第0页，反向还须覆盖查底深度。
				ChunkGenerator.RegionalFloatingIslandsVersion => new((2, Math.Max(2,
					Math.Max(region.WorldLayers.Surface, region.SurfaceLow + FloatingIslandsPass.IslandField.Reach) / height))),
				ChunkGenerator.RegionalMushroomVersion => new((3, 4)),
				ChunkGenerator.RegionalGraniteVersion or ChunkGenerator.RegionalMarbleVersion => new((2, 2)),
				ChunkGenerator.RegionalLakesVersion => new((3, 3 + (region.WorldLayers.Surface - region.SurfaceLow + 20) / height)),
				// 同列支撑横跨至多25个轴位，单向速度至少0.1，纵移至多1。加洞壳与支撑高度不超过三页。
				ChunkGenerator.RegionalOceanCavesVersion => new((0, 3), ExactNeighbors: true),
				// 洞口100步内横移不超过150格、纵移不超过50格。长洞道只读取目标格。
				ChunkGenerator.RegionalMountainCavesVersion => new((1, 1), ExactNeighbors: true),
				// 同列半砖间距可沿连续湿格向上延伸，只有候选实际覆盖的页可借。
				ChunkGenerator.RegionalIceVersion => new((region.RequireLayer(ChunkGenerator.RegionalRemoveWaterFromSandVersion).LiquidQueue.IceRadius, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalWaterfallsVersion => new((1, (region.Settings.Height - 1) / height), ExactNeighbors: true),
				ChunkGenerator.RegionalWebsVersion => new((0, 0), (1, 2)),
				ChunkGenerator.RegionalCleanUpDirtVersion => new((dirtRadius, (region.WorldLayers.Surface + 3) / height)),
				ChunkGenerator.RegionalDirtRockWallRunnerVersion => new((0, 0), DirtWallCandidates: true),
				ChunkGenerator.RegionalBeachesVersion or
				ChunkGenerator.RegionalLivingTreesVersion => new((0, 0)),
				ChunkGenerator.RegionalSunflowersVersion or ChunkGenerator.RegionalFlowersVersion => new((1,
					version == ChunkGenerator.RegionalFlowersVersion && region.Settings.Remix ? 1 :
					Math.Max(1, ((int)region.TerrainPassLayers.SurfaceHigh + 2 * 30 + RegionalTerrain.FrameDepthLimit + 2) / height))),
				ChunkGenerator.RegionalWoodTreeWallsVersion or ChunkGenerator.RegionalVinesVersion or
				ChunkGenerator.RegionalJunglePlantsVersion or ChunkGenerator.RegionalSlushVersion or ChunkGenerator.RegionalGemsInIceBiomeVersion or
				ChunkGenerator.RegionalRandomGemsVersion or ChunkGenerator.RegionalMossGrassVersion or
				ChunkGenerator.RegionalWebsAndHoneyVersion or ChunkGenerator.RegionalLarvaVersion or
				ChunkGenerator.RegionalLihzahrdAltarsVersion or ChunkGenerator.RegionalJungleTreesVersion or ChunkGenerator.RegionalGlowingMushroomsVersion => new((1, 1)),
				ChunkGenerator.RegionalWetJungleVersion => new((0, Math.Max(0, (region.WorldLayers.Surface - 2) / height -
					(region.SurfaceLow - WetJunglePass.WetDepth) / height)), ExactNeighbors: true),
				ChunkGenerator.RegionalRemoveWaterFromSandVersion => new((0, Math.Max(0, (region.WorldLayers.Surface - 2) / height -
					LiquidSettlement.SandDrainTop / height)), ExactNeighbors: true, ExistingCandidatesOnly: true),
				ChunkGenerator.RegionalLifeCrystalsVersion or
				ChunkGenerator.RegionalPilesVersion or ChunkGenerator.RegionalMushroomsVersion => new((1, 2)),
				ChunkGenerator.RegionalStatuesVersion => new((1, 3)),
				ChunkGenerator.RegionalJungleMudWallsVersion => new((0, 0)),
				// 相交列在同一更早前态试画。计洞上限300，墙体连通上限1000，另含边框与刷帧。
				ChunkGenerator.RegionalAltarsVersion => new((1, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalGemCavesVersion => new((2, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalWallVarietyVersion => new((11, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalHellforgeVersion => new((1, 2)),
				ChunkGenerator.RegionalHerbsVersion or ChunkGenerator.RegionalPotsVersion => new((1, (region.Settings.Height - 1) / height)),
				// 矿带需核对相邻石斑的前一条矿带。倒木预留后继花丛的相交范围。
				ChunkGenerator.RegionalSurfaceOreAndStoneVersion => new((4, ((int)region.TerrainPassLayers.SurfaceHigh + 128) / height + 1)),
				ChunkGenerator.RegionalPlaceFallenLogVersion => new((3, region.Settings.Remix ? (region.Settings.Height - 1) / height :
					((int)region.TerrainPassLayers.SurfaceHigh + 100) / height + 1)),
				ChunkGenerator.RegionalPlantingTreesVersion => new((1, region.Settings.Remix ? (region.Settings.Height - 1) / height :
					((int)region.TerrainPassLayers.SurfaceHigh + 64) / height + 1)),
				ChunkGenerator.RegionalDyePlantsVersion => new((3, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalWeedsVersion => new((1, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalCactusPalmCoralVersion or
				ChunkGenerator.RegionalTileCleanupVersion or ChunkGenerator.RegionalWaterPlantsVersion or
				ChunkGenerator.RegionalStalacVersion => new((3, (region.Settings.Height - 1) / height)),
				// 贝壳堆最多偏移20+27+124格，另有16格笔刷；饥荒石堆查重130格，雕像可以向下寻底。
				ChunkGenerator.RegionalShellPilesVersion => new((2, region.Settings.DontStarve ? (region.Settings.Height - 1) / height :
					Math.Min((region.Settings.Height - 1) / height, (region.WorldLayers.Surface + 32) / height))),
				ChunkGenerator.RegionalJungleChestsPlacementVersion => new((3, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalFloatingIslandHousesVersion => new((3, (region.Settings.Height - 1) / height)),
				// 蜘蛛洞半径96，含邻箱检查和刷帧。洞墙通过四连通计数后才扩散，最多1500步。
				ChunkGenerator.RegionalSpiderCavesVersion => new((5, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalCaveWallsVersion => new((17, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalHivesVersion => new((1 + 2 * (region.Layout.JungleRadius + HivePlacement.SourceReach(region.Settings)) / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalShimmerVersion => new((1 + (region.Settings.Width / 5 + ShimmerPass.OpeningReach) / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalPyramidsVersion => new((14, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalJungleChestsVersion => new(((region.Settings.Width / 2 - 1) / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalOasisVersion => new((6, Math.Min((region.Settings.Height - 1) / height, (region.WorldLayers.Surface + 81) / height))),
				ChunkGenerator.RegionalQuickCleanupVersion or ChunkGenerator.RegionalSurfaceChestsVersion or ChunkGenerator.RegionalTrapsVersion => new((4, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalWaterChestsVersion => new((5, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalJungleTempleVersion => new(((region.Settings.Width / 2 - 1) / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalTempleVersion => new((furnishingRadius, (region.Settings.Height - 1) / height)),
				// 草化递归最多1000层，末端还需判定一圈邻格。墙洪泛按出队事件交接，不能截断连通分量。
				ChunkGenerator.RegionalSpreadingGrassVersion or ChunkGenerator.RegionalGrassWallVersion =>
					new((1 + EvilSpread.SpreadDepth / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				// 两遍坡面共用轮廓；开口排液最远移动一页，另留一页给边界刷帧。
				ChunkGenerator.RegionalSmoothWorldVersion or ChunkGenerator.RegionalBuriedChestsVersion => new((2, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalMossVersion => new((1 + MossPass.CaveLimit / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				// 轨道可能在长度检查前追加隧道；以上限缓冲而不是本次抽到的长度约束回读。
				ChunkGenerator.RegionalMicroBiomesVersion => new((1 + MicroBiomesPass.TrackCapacity / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalFinalCleanupVersion => new((2, (region.Settings.Height - 1) / height)),
				// 灰烬笔刷按轨迹步交接，堡垒五列房间加刷帧仍在一页内。双邪恶含草化递归。
				ChunkGenerator.RegionalUnderworldVersion => new((1, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalCorruptionVersion => new((1 + EvilSpread.SpreadDepth / context.Geometry.Width, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalDungeonVersion => new((2, (region.Settings.Height - 1) / height)),
				ChunkGenerator.RegionalRemoveBrokenTrapsVersion => new((5, (region.Settings.Height - 1) / height)),
				_ => throw new InvalidOperationException($"Missing terrain input contract for {version}.")
			};
		}
		if (contract.Tiles is { } extent && (extent.X < 0 || extent.Y < 0) || contract.Support.X < 0 || contract.Support.Y < 0 ||
			contract.ExactNeighbors && (contract.Tiles == null || contract.DirtWallCandidates) ||
			contract.ExistingCandidatesOnly && !contract.ExactNeighbors)
			throw new InvalidOperationException($"Invalid terrain input contract for {version}.");
		return contract;
	}

	public IReadOnlyList<ChunkGenPass> Passes { get; }

	internal ChunkGenPipeline()
	{
		Passes = _passes.AsReadOnly();
	}

	internal void AddPass(ChunkGenPass pass)
	{
		if (pass == null) throw new ArgumentNullException(nameof(pass));
		_passes.Add(pass);
		_materials = null;
	}

	internal void AddStage(ChunkGenerationStage stage, params ChunkGenPass[] passes)
	{
		if (_passes.Count > 0 && ChunkGenerationStages.IsBefore(stage, _passes[^1].ExecutionStage))
			throw new InvalidOperationException($"Stage {stage} would reverse the registered order.");
		foreach (ChunkGenPass pass in passes)
		{
			pass.ExecutionStage = stage;
			_passes.Add(pass);
			_materials = null;
		}
	}

	internal void InsertAt(int slot, ChunkTerrainPass.Bound pass)
	{
		_materials = null;
		_passes.Insert(slot, pass);
	}

	internal void ReplacePass(string targetName, ChunkGenPass pass)
	{
		int index = FindPassIndex(targetName);
		_materials = null;
		pass.ExecutionStage = _passes[index].ExecutionStage;
		_passes[index] = pass;
	}

	public ChunkGenPass? GetPass(string name)
	{
		return _passes.Find(p => p.Name == name);
	}

	public void Execute(ChunkGenContext ctx) =>
		ExecuteUpToCategory(ctx, ChunkGenerationStage.Uninitialized, ChunkGenerationStage.Complete);

	// 阶段划定列表的连续区间。恢复时仅重建已完成区间缺失的计划，绝不重复投影。
	public void ExecuteUpToCategory(ChunkGenContext ctx,
		ChunkGenerationStage fromStage, ChunkGenerationStage toStage)
	{
		if (_executing != null) throw new InvalidOperationException($"Nested pipeline at {ctx.Coord}.");
		if (ChunkGenerationStages.IsOrAfter(fromStage, toStage)) return;
		// 首个读取者的版本也是材料组的右开界。插入或替换后从同一注册表重新推导。
		if (_materials == null)
		{
			List<(int Before, MaterialPass Pass)> materials = new();
			List<int> order = new();
			int before = int.MaxValue;
			for (int i = _passes.Count - 1; i >= 0; i--)
			{
				ChunkGenPass pass = _passes[i];
				if (pass.InputVersion != 0)
				{
					before = pass.InputVersion;
					if (before >= ChunkGenerator.RegionalFloatingIslandsVersion)
					{
						if (order.Contains(before)) throw new InvalidOperationException($"Duplicate terrain input {before} for {pass.Name}.");
						order.Add(before);
					}
				}
				else if (pass is MaterialPass material)
				{
					if (pass is ChunkTerrainPass.Bound { Radius: > 0 } addon)
					{
						int previous = 0;
						for (int j = i - 1; j >= 0 && previous == 0; j--) previous = _passes[j].InputVersion;
						if (previous < ChunkGenerator.RegionalFloatingIslandsVersion || before == int.MaxValue)
							throw new InvalidOperationException($"{pass.Name} requires a published source and a following terrain layer.");
						(addon.Previous, addon.Before, addon.Pipeline) = (previous, before, this);
					}
					materials.Add((before, material));
				}
			}
			order.Reverse();
			_inputOrder = order.AsReadOnly();
			materials.Reverse();
			_materials = materials.ToArray();
		}
		ExecuteRange(ctx, (fromStage, toStage, null));
	}

	internal TileSnapshot[] ReadEarlierSource(ChunkTerrainPass.Bound consumer, ChunkCoord source)
	{
		ChunkGenContext current = _executing ?? throw new InvalidOperationException($"Inactive terrain source for {consumer.Name}.");
		ChunkGeometry geometry = current.Geometry;
		long start = geometry.GetChunkStartX(source);
		RegionalTerrain region = current.TerrainProfile.RegionAt(start);
		ChunkCoord key = geometry.GetChunkCoord(ChunkGeometry.FloorMod(start, region.Settings.Width), geometry.GetChunkStartY(source));
		lock (region.GenerationLock)
		{
			// 跨旧区借页时，基础图层的读取许可也必须归属来源区域，而不是外层消费者。
			ChunkGenContext earlier = current;
			if (region != current.Region)
			{
				ChunkData page = new(source, geometry.Width, geometry.Height) { GeneratorVersion = current.Chunk.GeneratorVersion };
				earlier = new(source, geometry, page, current.Seed, current.BiomeStream, current.MaxTilesY,
					current.WorldSurfaceBase, current.RockLayerBase, current.WaterLine, current.LavaLine, current.TerrainProfile, current.BiomeBlender);
				if (region[consumer.Previous] == null) ExecuteRange(earlier, (consumer.ExecutionStage, consumer.ExecutionStage, consumer));
			}
			PassLayer previous = region[consumer.Previous] ?? throw new InvalidOperationException($"Missing source before {consumer.Name} at {source}.");
			_executing = earlier;
			try
			{
				return previous.ReadMaterialSource(key, consumer);
			}
			finally
			{
				_executing = current;
			}
		}
	}

	private void ExecuteRange(ChunkGenContext ctx, (ChunkGenerationStage From, ChunkGenerationStage To, ChunkGenPass? Stop) range)
	{
		(ChunkGenContext? parent, InputWindow window, ChunkGenPass? caller) = (_executing, _input, _activePass);
		ctx.Materials = _materials!;
		_executing = ctx;
		try
		{
			int cursor = 0;
			foreach (ChunkGenerationStage stage in ChunkGenerationStages.GetStagesBetween(ChunkGenerationStage.Uninitialized, range.To))
			{
				ctx.IsPreparingInput = ChunkGenerationStages.IsOrAfter(range.From, stage);

				int start = cursor;
				while (cursor < _passes.Count && _passes[cursor].ExecutionStage == stage)
				{
					ChunkGenPass pass = _passes[cursor++];
					if (pass == range.Stop) break;
					if (ctx.IsPreparingInput && pass.InputVersion == 0) continue;
					if (ctx.IsPreparingInput && (pass.InputVersion < ChunkGenerator.RegionalFloatingIslandsVersion
						? pass.InputVersion < ctx.Region.NextFoundationInput : ctx.Region[pass.InputVersion] != null)) continue;
					if (pass.InputVersion >= ChunkGenerator.RegionalJungleVersion)
					{
						if (ctx.Region.InputOrder.Count == 0 && pass.InputVersion >= ChunkGenerator.RegionalFloatingIslandsVersion)
							ctx.Region.BindInputOrder(_inputOrder);
						TerrainRegionSettings settings = ctx.Region.Settings;
						InputContract contract = DescribeInput(ctx, pass.InputVersion);
						if (contract.ExactNeighbors &&
							(pass.ReadScope != PassReadScope.TargetPlusLocalNeighbor &&
								(pass.ReadScope != PassReadScope.TargetChunkOnly || contract.Tiles != (0, 0)) ||
							pass.WriteScope is not (PassWriteScope.TargetChunkOnly or PassWriteScope.ClippedFromSourceEvents) ||
							pass.RandomMode == PassRandomMode.VanillaSequential))
							throw new InvalidOperationException($"Invalid owner contract for {pass.Name}.");
						_input = new(pass.InputVersion, ctx.RegionOwner, contract,
							settings.Width / ctx.Geometry.Width, (settings.Height - 1) / ctx.Geometry.Height + 1);
					}
					else _input = default;
					ctx.InitialPassStarting?.Invoke(cursor - 1);
					_activePass = pass;
					pass.Apply(ctx);
					_activePass = null;
				}
				if (!ctx.IsPreparingInput && stage == ChunkGenerationStage.StructureAndMacro && ctx.SpawnInput is TileSnapshot[] before)
					ctx.Chunk.GenerationTiles.CopyTo(before, 0);
				if (!ctx.IsPreparingInput && cursor != start && ChunkGenerationStages.ShouldRefreshHeightmapAfter(stage))
					ctx.Chunk.RefreshHeightmap(ctx.ChunkStartY);
			}
		}
		finally
		{
			(_executing, _input, _activePass) = (parent, window, caller);
		}
	}

	private int FindPassIndex(string name)
	{
		int index = _passes.FindIndex(p => p.Name == name);
		if (index < 0)
			throw new KeyNotFoundException($"Pass '{name}' not found in pipeline.");
		return index;
	}
}
