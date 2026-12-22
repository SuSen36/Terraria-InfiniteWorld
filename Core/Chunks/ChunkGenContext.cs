using System;
using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 区块生成上下文。在管线执行期间传递给每个 ChunkGenPass。
/// 包含 chunk 数据、几何参数、群系映射、地表/岩层高度和确定性哈希工具。
/// </summary>
public sealed class ChunkGenContext
{
	public ChunkCoord Coord { get; }
	public ChunkGeometry Geometry { get; }
	public ChunkData Chunk { get; }
	public int Seed { get; }

	public long ChunkStartX { get; }
	public int ChunkStartY { get; }

	public BiomeStream BiomeStream { get; }

	/// <summary>
	/// 可选的地表后处理修正器链。
	/// 在 TerrainPass 计算完基础地表高度后，按顺序应用此链中的每个修正器。
	/// 其他 Mod 可通过此属性注入自定义地形修正。
	/// </summary>
	public ITerrainModifier? SurfaceModifier { get; set; }

	/// <summary>chunk 内每个 Tile 的群系标记。索引: [x, y]，x∈[0,Width), y∈[0,Height)。
	/// 直接转发自 Chunk.BiomeMap，是 Chunk 持久化数据的一部分（BIOMES 阶段物化）。
	/// </summary>
	public BiomeType[,] BiomeMap => Chunk.BiomeMap;

	/// <summary>精确地表边界数组（全局 Y 坐标，double）。索引: [x]，x∈[0,Width)。</summary>
	public double[] SurfaceY { get; }

	/// <summary>取整后的地表边界数组（全局 Y 坐标，int）。索引: [x]，x∈[0,Width)。</summary>
	public int[] SurfaceYInt { get; }

	/// <summary>岩层边界数组（全局 Y 坐标，int）。索引: [x]，x∈[0,Width)。</summary>
	public int[] RockLayerY { get; }

	// --- 列高度图（Chunk 持久化数据，Context 只做转发）---
	/// <summary>
	/// 当前 Tile 事实中的最高非空气 global Y。索引: [x]，x∈[0,Width)。
	/// 直接转发自 Chunk.HeightTopNonAir，是 Chunk 持久化数据的一部分。
	/// </summary>
	public int[] TopNonAirY => Chunk.HeightTopNonAir;

	/// <summary>
	/// 当前 Tile 事实中的最高可承载实心 global Y（玩家可站立的）。索引: [x]，x∈[0,Width)。
	/// 直接转发自 Chunk.HeightTopSolid，是 Chunk 持久化数据的一部分。
	/// </summary>
	public int[] TopSolidY => Chunk.HeightTopSolid;

	/// <summary>世界总高度（Tile 数），用于比例计算。</summary>
	public int MaxTilesY { get; }

	/// <summary>地表基准 Y（对应原版 WorldGen.worldSurface）。</summary>
	public double WorldSurfaceBase { get; }

	/// <summary>岩层基准 Y（对应原版 WorldGen.rockLayer）。</summary>
	public double RockLayerBase { get; }

	/// <summary>水面线 Y（对应原版 WorldGen.waterLine）。</summary>
	public int WaterLine { get; }

	/// <summary>岩浆线 Y（对应原版 WorldGen.lavaLine）。</summary>
	public int LavaLine { get; }

	public TerrainProfile TerrainProfile { get; }

	// 区域宽度按整块对齐，同一上下文的所有候选都属于同一区域。
	private RegionalTerrain? _region;
	internal (int Before, MaterialPass Pass)[] Materials { get; set; } = [];
	internal CleanUpDirtPass.WallPlan? DirtWalls { get; set; }
	internal bool IsPreparingInput { get; set; }
	internal TileSnapshot[]? SpawnInput { get; init; }
	internal Action<int>? InitialPassStarting { get; init; }
	internal RegionalTerrain Region => _region ??= TerrainProfile.RegionAt(ChunkStartX);

	// null 为区域计划，(0,0) 是只读本块的来源。两者不能共享工作缓冲。
	internal PassLayer GetPassInput(int version)
	{
		RegionalTerrain region = Region;
		if (version < ChunkGenerator.RegionalFloatingIslandsVersion || version > ChunkGenerator.GeneratorVersion)
			throw new ArgumentOutOfRangeException(nameof(version));
		ChunkGenPipeline.InputContract contract = ChunkGenPipeline.RequireInput(this, version).Contract;
		PassLayer? layer = region[version];
		if (layer == null)
		{
			RegionalTileField? previous = region._desert;
			if (previous == null)
				throw new InvalidOperationException($"Missing input for terrain layer {version} at {Coord}.");
			layer = version switch
			{
				ChunkGenerator.RegionalFloatingIslandsVersion => new FloatingIslandsPass.IslandField(previous, this) { Materials = Materials },
				ChunkGenerator.RegionalMushroomVersion => new MushroomPatchesPass.MushroomField(previous, this) { Materials = Materials },
				_ => new PassLayer(previous, version, Chunk.GeneratorVersion, contract) { Materials = Materials }
			};
		}
		if (layer.Contract != contract)
			throw new InvalidOperationException($"Inconsistent source range for terrain layer {version} at {Coord}.");
		return layer;
	}

	internal int RegionStartX => ChunkGeometry.FloorMod(ChunkStartX, Region.Settings.Width);
	internal ChunkCoord RegionOwner => Geometry.GetChunkCoord(RegionStartX, ChunkStartY);

	public BiomeBlender BiomeBlender { get; }

	/// <summary>每区块确定性随机状态。</summary>
	public ChunkRandomState RandomState { get; }

	public ChunkGenContext(
		ChunkCoord coord,
		ChunkGeometry geometry,
		ChunkData chunk,
		int seed,
		BiomeStream biomeStream,
		int maxTilesY,
		double worldSurfaceBase,
		double rockLayerBase,
		int waterLine,
		int lavaLine,
		TerrainProfile terrainProfile,
		BiomeBlender biomeBlender)
	{
		Coord = coord;
		Geometry = geometry;
		Chunk = chunk;
		Seed = seed;
		ChunkStartX = geometry.GetChunkStartX(coord);
		ChunkStartY = geometry.GetChunkStartY(coord);
		BiomeStream = biomeStream;
		SurfaceY = new double[geometry.Width];
		SurfaceYInt = new int[geometry.Width];
		RockLayerY = new int[geometry.Width];
		MaxTilesY = maxTilesY;
		WorldSurfaceBase = worldSurfaceBase;
		RockLayerBase = rockLayerBase;
		WaterLine = waterLine;
		LavaLine = lavaLine;
		TerrainProfile = terrainProfile;
		BiomeBlender = biomeBlender;
		RandomState = new ChunkRandomState(seed, coord.X);
	}

	/// <summary>将 chunk 内局部 X 转换为全局 X。</summary>
	public long GlobalX(int localX) => ChunkStartX + localX;

	/// <summary>将 chunk 内局部 Y 转换为全局 Y。</summary>
	public int GlobalY(int localY) => ChunkStartY + localY;

	/// <summary>将全局 X 坐标转换为 chunk 内局部 X 坐标（不做边界检查）。</summary>
	public int LocalX(long globalX) => (int)(globalX - ChunkStartX);

	/// <summary>将全局 Y 坐标转换为 chunk 内局部 Y 坐标（不做边界检查）。</summary>
	public int LocalY(int globalY) => globalY - ChunkStartY;

	/// <summary>判断全局 X 是否在当前 chunk 的 X 范围内。</summary>
	public bool IsInChunkX(long globalX) => globalX >= ChunkStartX && globalX < ChunkStartX + Geometry.Width;

	/// <summary>判断全局 Y 是否在当前 chunk 的 Y 范围内。</summary>
	public bool IsInChunkY(int globalY) => globalY >= ChunkStartY && globalY < ChunkStartY + Geometry.Height;

	/// <summary>判断全局坐标是否在当前 chunk 范围内。</summary>
	public bool IsInChunk(long globalX, int globalY) => IsInChunkX(globalX) && IsInChunkY(globalY);

	/// <summary>
	/// 枚举所有可能影响当前 chunk 的来源 Chunk 坐标。
	/// 用于来源锚点模型：枚举来源 Chunk，用来源坐标派生随机，裁剪写入目标 Chunk。
	/// </summary>
	/// <param name="radiusInChunks">影响半径（单位：chunk）。默认为 3（3 个 chunk 的距离）。</param>
	public IEnumerable<long> EnumerateSourceChunks(int radiusInChunks)
	{
		long centerChunkX = Coord.X;
		for (int dx = -radiusInChunks; dx <= radiusInChunks; dx++)
		{
			yield return centerChunkX + dx;
		}
	}

	/// <summary>
	/// 确定性哈希，返回 [0, int.MaxValue) 范围内的值。
	/// 用于替代原版 genRand 的顺序随机，实现 chunk-local 确定性生成。
	/// </summary>
	public int Hash(long value, int salt)
	{
		unchecked
		{
			long v = value;
			v ^= (long)salt * 1103515245L;
			v ^= Seed * 2147483647L;
			v = (v ^ (v >> 30)) * -4658895280553007687L;
			v = (v ^ (v >> 27)) * -7723592293110705685L;
			v ^= v >> 31;
			return (int)(v & int.MaxValue);
		}
	}

	/// <summary>
	/// 确定性范围哈希，返回 [min, max) 范围内的值。
	/// </summary>
	public int HashRange(long value, int salt, int min, int max)
	{
		return min + Hash(value, salt) % (max - min);
	}

	/// <summary>
	/// 确定性噪声哈希，返回 [-1, 1] 范围内的 double 值。
	/// </summary>
	public double HashNoise(long value, int salt)
	{
		return (Hash(value, salt) / (double)int.MaxValue) * 2.0 - 1.0;
	}

	/// <summary>
	/// 在目标 chunk 的局部坐标写入 tile，带边界检查。
	/// 越界会抛 ArgumentOutOfRangeException，用于在开发阶段发现意外的越界写入。
	/// 写入范围裁剪守卫，避免跨出本 Chunk 的写入半径。
	/// </summary>
	public void SetTile(int localX, int localY, TileSnapshot tile)
	{
		if (localX < 0 || localX >= Geometry.Width)
		{
			throw new ArgumentOutOfRangeException(nameof(localX),
				$"SetTile: localX={localX} 超出目标 chunk 范围 [0, {Geometry.Width})");
		}
		if (localY < 0 || localY >= Geometry.Height)
		{
			throw new ArgumentOutOfRangeException(nameof(localY),
				$"SetTile: localY={localY} 超出目标 chunk 范围 [0, {Geometry.Height})");
		}
		Chunk[localX, localY] = tile;
	}

	/// <summary>
	/// 使用全局坐标写入 tile，检查是否落在目标 chunk 内。
	/// 越界会抛 ArgumentOutOfRangeException。
	/// </summary>
	public void SetTileGlobal(long globalX, int globalY, TileSnapshot tile)
	{
		int localX = LocalX(globalX);
		int localY = LocalY(globalY);
		SetTile(localX, localY, tile);
	}

	/// <summary>
	/// 尝试在局部坐标写入 tile，越界返回 false 而不抛异常。
	/// 用于来源事件裁剪模式：计算来源 Chunk 的事件，只写落在目标 Chunk 内的部分。
	/// 在有效掩码范围内雕刻，不越界写入。
	/// </summary>
	public bool TrySetTile(int localX, int localY, TileSnapshot tile)
	{
		if (localX < 0 || localX >= Geometry.Width || localY < 0 || localY >= Geometry.Height)
		{
			return false;
		}
		Chunk[localX, localY] = tile;
		return true;
	}

	/// <summary>
	/// 尝试在全局坐标写入 tile，不在目标 chunk 内则返回 false。
	/// 用于跨 chunk 特征（洞穴、结构）的写入裁剪。
	/// </summary>
	public bool TrySetTileGlobal(long globalX, int globalY, TileSnapshot tile)
	{
		if (!IsInChunk(globalX, globalY))
		{
			return false;
		}
		int localX = LocalX(globalX);
		int localY = LocalY(globalY);
		Chunk[localX, localY] = tile;
		return true;
	}

	/// <summary>
	/// 从 Chunk 的 Tile 数据扫描重建高度图（TopNonAirY / TopSolidY）。
	/// 委托给 Chunk.RefreshHeightmap，高度图是 Chunk 的持久化数据。
	/// solid 判断使用 HasTile + 非空气近似。
	/// </summary>
	public void UpdateColumnHeightCache()
	{
		Chunk.RefreshHeightmap(ChunkStartY);
	}

	// --- 统一群系查询入口（权威 selector）---

	/// <summary>
	/// 查询指定局部坐标处的群系类型。
	/// 这是唯一权威的 biome 查询入口，所有 Pass 应优先使用此方法以保证一致性。
	///
	/// - 若坐标在当前 chunk 内：直接返回 Chunk.BiomeMap 的值（BIOMES 阶段物化结果）
	/// - 若坐标在当前 chunk 外：通过 BiomeStream.GetBiomeAt 带扰动边界查询
	///
	/// 按全局坐标查询群系。
	/// </summary>
	public BiomeType GetBiomeAt(int localX, int localY)
	{
		if (localX >= 0 && localX < Geometry.Width && localY >= 0 && localY < Geometry.Height)
		{
			return Chunk.BiomeMap[localX, localY];
		}

		long globalX = GlobalX(localX);
		int depthFromSurface = GlobalY(localY) - TerrainProfile.GetSurfaceYInt(globalX);
		return BiomeStream.GetBiomeAt(globalX, depthFromSurface);
	}

	/// <summary>
	/// 查询指定全局坐标处的群系类型（全局坐标版本）。
	/// </summary>
	public BiomeType GetBiomeAtGlobal(long globalX, int globalY)
	{
		if (IsInChunk(globalX, globalY))
		{
			return GetBiomeAt(LocalX(globalX), LocalY(globalY));
		}
		int surfaceRef = TerrainProfile.GetSurfaceYInt(globalX);
		int depth = globalY - surfaceRef;
		return BiomeStream.GetBiomeAt(globalX, depth);
	}

	/// <summary>优先使用高度图，其次使用 SurfaceYInt。</summary>
	public int GetDepthFromSurface(int localX, int localY)
	{
		int globalY = GlobalY(localY);
		int lx = ClampLocalX(localX);
		int surfaceY = TopNonAirY[lx];
		if (surfaceY < 0)
		{
			surfaceY = SurfaceYInt[lx];
		}
		int depth = globalY - surfaceY;
		return depth < 0 ? 0 : depth;
	}

	private int ClampLocalX(int localX)
	{
		if (localX < 0) return 0;
		if (localX >= Geometry.Width) return Geometry.Width - 1;
		return localX;
	}
}
