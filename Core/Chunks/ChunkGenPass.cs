using System;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// Pass主要职责分类。仅用于审计生成职责、规划恢复批次，不用于排序或合并Pass。
/// </summary>
public enum PassCategory
{
	Foundation,
	TerrainShape,
	BiomeMaterial,
	CaveAndCarving,
	StructureAndMacro,
	ResourceAndObject,
	LiquidAndPhysics,
	SurfaceDecoration,
	CleanupAndFraming,
	WorldInitialization
}

/// <summary>
/// Pass读取范围。标识是否需要邻域 / sidecar / 全局逻辑数据。
/// 仅用于描述，不用于自动准备邻域任务。
/// </summary>
public enum PassReadScope
{
	TargetChunkOnly,
	TargetPlusLocalNeighbor,
	GlobalLogicalWorld,
	GeneratedSidecarData,
	VanillaWorldState
}

/// <summary>
/// Pass写入范围。标识流式生成的越界写入风险。
/// 仅用于描述，不用于自动允许跨Chunk写入。
/// </summary>
public enum PassWriteScope
{
	TargetChunkOnly,
	ClippedFromSourceEvents,
	CrossChunkDirectWrite,
	GlobalWorldWrite
}

/// <summary>
/// Pass随机性来源。标识与原版随机流的关系。
/// 仅用于描述，不用于强行把所有Pass改为坐标随机。
/// </summary>
public enum PassRandomMode
{
	VanillaSequential,
	CoordinateSeeded,
	SourceEventSeeded,
	DeterministicHashApproximation,
	NoRandom
}

/// <summary>
/// 区块生成Pass基类。参考原版WorldGen.AddGenPasses设计。
/// 每个Pass接收ChunkGenContext，独立执行一段生成逻辑。
///
/// 层级体系：
///   ChunkGenPass          — 顶层基类
///     BiomePass           — 群系类Pass（标记/替换/修饰群系区域）
///     StructurePass       — 结构类Pass（放置建筑/地牢/神庙等）
///     其他具体Pass       — 地形/洞穴/矿石/液体/装饰等
/// </summary>
public abstract class ChunkGenPass
{
	public string Name { get; }
	public double Weight { get; }
	public PassCategory Category { get; }
	internal virtual int InputVersion => 0;
	public ChunkGenerationStage ExecutionStage { get; internal set; }
	public PassReadScope ReadScope { get; }
	public PassWriteScope WriteScope { get; }
	public PassRandomMode RandomMode { get; }

	protected ChunkGenPass(
		string name,
		double weight = 1.0,
		PassCategory category = PassCategory.Foundation,
		PassReadScope readScope = PassReadScope.TargetChunkOnly,
		PassWriteScope writeScope = PassWriteScope.TargetChunkOnly,
		PassRandomMode randomMode = PassRandomMode.DeterministicHashApproximation)
	{
		Name = name;
		Weight = weight;
		Category = category;
		ExecutionStage = ChunkGenerationStages.CategoryToStage(category);
		ReadScope = readScope;
		WriteScope = writeScope;
		RandomMode = randomMode;
	}

	// 准备前态和正常投影使用同一条路径。准备时只发布计划，目标块由投影或后继首次读它时展开。
	private protected PassLayer? ApplyLayer(ChunkGenContext ctx, Action<PassLayer> build)
	{
		RegionalTerrain region = ctx.Region;
		PassLayer layer;
		lock (region.GenerationLock)
		{
			layer = ctx.GetPassInput(InputVersion);
			if (!layer.Published)
			{
				build(layer);
				if (!layer.Published)
					throw new InvalidOperationException($"Missing coordinate source for {Name} at {ctx.Coord}.");
			}
			if (!ctx.IsPreparingInput) layer.MaterializeTarget(ctx);
		}
		if (!ctx.IsPreparingInput) layer.Project(ctx);
		return ctx.IsPreparingInput ? null : layer;
	}

	public abstract void Apply(ChunkGenContext ctx);
}

// 正式生成直接写目标块。后继需要某个来源的前态时，对该来源复用同一计算，禁止读取其它块。
public abstract class MaterialPass : ChunkGenPass
{
	internal sealed override int InputVersion => 0;

	private protected MaterialPass(string name, double weight, PassReadScope scope = PassReadScope.TargetChunkOnly)
		: base(name, weight, PassCategory.TerrainShape,
			scope,
			PassWriteScope.TargetChunkOnly, PassRandomMode.CoordinateSeeded)
	{
	}

	public sealed override void Apply(ChunkGenContext ctx)
	{
		if (!ctx.IsPreparingInput)
		{
			RegionalTerrain region = ctx.Region;
			lock (region.GenerationLock)
			{
				// 首次直接投影也会作为后继的工作页，不能只在借页重放时登记矿脉等材料变化。
				// 一旦右侧阶段已发布，再投影旧材料不得回写较晚的候选索引。
				LateDecorationCandidates? candidates = null;
				if (region.CollectsMaterials)
				{
					foreach ((int before, MaterialPass pass) in ctx.Materials)
						if (pass == this && region[before] == null) candidates = region._decorationCandidates;
				}
				Evaluate(new MaterialInput(ctx, candidates));
			}
		}
	}

	[ThreadStatic] private static (MaterialPass Pass, RegionalTerrain Region, ChunkCoord Owner)? _active;
	internal static bool ReplayingIn(RegionalTerrain region) => _active?.Region == region;
	internal static ChunkCoord SandOwner(RegionalTerrain region)
	{
		if (_active is not { } current || current.Region != region || current.Pass is not (GemsPass or GravitatingSandPass))
			throw new InvalidOperationException("No active sand input.");
		return current.Owner;
	}

	internal void Evaluate(MaterialInput input)
	{
		(MaterialPass Pass, RegionalTerrain Region, ChunkCoord Owner)? parent = _active;
		_active = (this, input.Region, input.Owner);
		try
		{
			Apply(input);
		}
		finally
		{
			_active = parent;
		}
	}

	internal abstract void Apply(MaterialInput input);
}

// 投影块为行优先，借出的前态为列优先。只有推进前态时才维护后继索引。
internal readonly struct MaterialInput
{
	internal readonly RegionalTerrain Region;
	internal readonly ChunkCoord Owner;
	internal readonly ChunkGeometry Geometry;
	internal readonly int Left, Top;
	internal readonly Func<ChunkCoord, TileSnapshot[]>? SourceTiles;
	internal readonly ChunkData? Target;
	private readonly TileSnapshot[] _tiles;
	private readonly int _strideX, _strideY;
	private readonly LateDecorationCandidates? _candidates;
	private readonly LatePassIndex? _late;

	internal MaterialInput(ChunkGenContext ctx, LateDecorationCandidates? candidates)
	{
		Region = ctx.Region;
		Owner = ctx.RegionOwner;
		Geometry = ctx.Geometry;
		Left = ctx.RegionStartX;
		Top = ctx.ChunkStartY;
		_tiles = ctx.Chunk.GenerationTiles;
		SourceTiles = ctx.SourceTiles;
		Target = ctx.Chunk;
		(_strideX, _strideY) = (1, Geometry.Width);
		_candidates = candidates;
	}

	internal MaterialInput((RegionalTerrain Region, ChunkCoord Owner, ChunkGeometry Geometry) source,
		(TileSnapshot[] Tiles, LateDecorationCandidates? Candidates) data, LatePassIndex? late = null)
	{
		(Region, Owner, Geometry) = source;
		Left = checked((int)Geometry.GetChunkStartX(Owner));
		Top = Geometry.GetChunkStartY(Owner);
		(_tiles, _candidates) = data;
		_late = late;
		(_strideX, _strideY) = (Geometry.Height, 1);
	}

	internal ref TileSnapshot this[int x, int y] => ref _tiles[x * _strideX + y * _strideY];
	internal void Changed(int x, int y)
	{
		_candidates?.Observe(Left + x, Top + y, in this[x, y]);
		_late?.Coastal?.Observe(Left + x, Top + y, in this[x, y]);
		_late?.Final?.Observe(Left + x, Top + y, in this[x, y]);
	}
}

/// <summary>
/// 群系类Pass基类。用于所有与群系标记、替换、修饰相关的Pass。
/// 例如：IceBiomePass, JunglePass, FullDesertPass, CorruptionPass等。
///
/// 群系Pass的职责：
///   - 标记群系区域（写入BiomeMap）
///   - 替换群系内的图格/墙壁（查BiomeData替换表）
///   - 修改群系地形（通过BiomeData.Terrains修改SurfaceY）
///   - 生成群系特有装饰（树/蘑菇/草等，由对应装饰Pass处理）
///
/// 参考原版WorldGen.cs中的群系相关AddGenerationPass：
///   "Generate Ice Biome", "Grass", "JunglePass", "Full Desert",
///   "Mushroom Patches", "Marble", "Granite", "Corruption" 等
/// </summary>
public abstract class BiomePass : ChunkGenPass
{
	public BiomeType BiomeType { get; }

	protected BiomePass(
		string name,
		BiomeType biomeType,
		double weight = 1.0,
		PassCategory category = PassCategory.BiomeMaterial,
		PassReadScope readScope = PassReadScope.TargetChunkOnly,
		PassWriteScope writeScope = PassWriteScope.TargetChunkOnly,
		PassRandomMode randomMode = PassRandomMode.DeterministicHashApproximation)
		: base(name, weight, category, readScope, writeScope, randomMode)
	{
		BiomeType = biomeType;
	}
}

/// <summary>
/// 结构类Pass基类。用于所有自然结构/建筑的放置。
/// 例如：PyramidsPass, DungeonPass, JungleTemplePass, HivesPass等。
///
/// 结构Pass的职责：
///   - 确定结构位置（基于确定性哈希）
///   - 检查放置条件（空间/群系/深度）
///   - 放置结构图格（直接写入ChunkData）
///   - 向PassLayer登记包围盒；避让由下游Pass显式读取，基类不统一拦截
///
/// 参考原版WorldGen.cs中的结构相关AddGenerationPass：
///   "Pyramids", "Dungeon", "Jungle Temple", "Hives",
///   "Floating Islands", "Living Trees", "Spider Caves",
///   "Gem Caves", "Statues", "Traps" 等
///
/// 结构生成流程：
///   - 候选起点与包围盒由全局坐标和确定性规则推导
///   - 按相交范围裁剪到目标chunk
///   - 每个chunk只写自己拥有的部分
/// </summary>
public abstract class StructurePass : ChunkGenPass
{
	public StructureType StructureType { get; }

	/// <summary>结构的优先级（越大越先放置）。</summary>
	public int Priority { get; }

	protected StructurePass(
		string name,
		StructureType structureType,
		int priority,
		double weight = 1.0,
		PassCategory category = PassCategory.StructureAndMacro,
		PassReadScope readScope = PassReadScope.GlobalLogicalWorld,
		PassWriteScope writeScope = PassWriteScope.CrossChunkDirectWrite,
		PassRandomMode randomMode = PassRandomMode.CoordinateSeeded)
		: base(name, weight, category, readScope, writeScope, randomMode)
	{
		StructureType = structureType;
		Priority = priority;
	}
}
