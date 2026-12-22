using Terraria;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>
/// 表层规则 Pass，按群系规则确定表层方块。
///
/// 在已稳定的基础地形（NOISE / TerrainShape 阶段产物）上，按 biome + 深度条件替换表层材料。
///
/// 规则执行顺序（每列从上到下）：
///   1. 空气 above surface → 跳过
///   2. ON_FLOOR + 水下 → UnderwaterSurfaceTileReplacements
///   3. ON_FLOOR + 无水下 → SurfaceTileReplacements
///   4. 泥土层（地表以下、岩层以上）→ DirtLayer 替换
///   5. 岩层顶部（stone_depth &lt; SubSurfaceDepth）→ SubSurface 替换
///   6. 岩层深处（stone_depth &gt;= SubSurfaceDepth）→ RockLayer 替换
///   7. 深层渐变带（DeepGradientStart 到 DeepGradientEnd）→ 概率性 DeepLayer 替换
///
/// 其中第 7 步为深层垂直渐变。
/// </summary>
public sealed class BiomeSurfacePass : ChunkGenPass
{
	public BiomeSurfacePass()
		: base("Biome Surface", 1.0f,
			category: PassCategory.BiomeMaterial,
			readScope: PassReadScope.GlobalLogicalWorld,
			writeScope: PassWriteScope.TargetChunkOnly,
			randomMode: PassRandomMode.DeterministicHashApproximation)
	{
	}

	public override void Apply(ChunkGenContext ctx)
	{
		int width = ctx.Geometry.Width;
		long chunkStartX = ctx.ChunkStartX;
		int height = ctx.Geometry.Height;
		int chunkStartY = ctx.ChunkStartY;
		int waterLevel = (int)Main.worldSurface;
		long seed = ctx.Seed;
		RegionalTerrain? region = ctx.TerrainProfile.RegionAt(chunkStartX);
		int start = region == null ? 0 : ChunkGeometry.FloorMod(chunkStartX, region.Settings.Width);

		for (int x = 0; x < width; x++)
		{
			long globalX = chunkStartX + x;
			BiomeData biome = BiomeRegistry.Get(region == null ? ctx.BiomeStream.GetBiomeAt(globalX, 0) : ctx.BiomeStream.GetBackgroundBiomeAt(globalX, 0));

			if (biome.Type == BiomeType.Jungle) continue;

			int surfaceY = ctx.SurfaceYInt[x];
			int rockY = ctx.RockLayerY[x];
			int subSurfaceDepth = biome.SubSurfaceDepth;
			int deepStart = biome.DeepGradientStartDepth;
			int deepEnd = biome.DeepGradientEndDepth;
			bool hasDeepReplace = biome.DeepLayerTileReplacements.Count > 0;

			for (int y = 0; y < height; y++)
			{
				int globalY = chunkStartY + y;
				if (ctx.BiomeMap[x, y] == BiomeType.Jungle) continue;
				if (globalY < surfaceY || region?.Snow.WritesMaterial(start + x, globalY) == true)
					continue;

				TileSnapshot tile = ctx.Chunk[x, y];
				if (!tile.HasTile && tile.WallType == 0)
					continue;

				int stoneDepth = globalY >= rockY ? globalY - rockY : -1;
				bool isUnderwater = globalY < waterLevel && !tile.HasTile;

				if (globalY == surfaceY)
				{
					ApplySurfaceRule(biome, isUnderwater, ref tile);
				}
				else if (globalY < rockY)
				{
					ApplyDirtLayerRule(biome, ref tile);
				}
				else if (stoneDepth < subSurfaceDepth)
				{
					ApplySubSurfaceRule(biome, ref tile);
				}
				else
				{
					ApplyRockLayerRule(biome, ref tile);

					if (hasDeepReplace && stoneDepth >= deepStart)
					{
						double t = stoneDepth >= deepEnd
							? 1.0
							: (double)(stoneDepth - deepStart) / (deepEnd - deepStart);

						if (VerticalGradientRoll(seed, globalX, globalY, t))
						{
							ApplyDeepLayerRule(biome, ref tile);
						}
					}
				}

				ctx.Chunk[x, y] = tile;
			}
		}
	}

	private static void ApplySurfaceRule(BiomeData biome, bool isUnderwater, ref TileSnapshot tile)
	{
		if (!tile.HasTile) return;

		if (isUnderwater && biome.UnderwaterSurfaceTileReplacements.Count > 0)
		{
			if (biome.UnderwaterSurfaceTileReplacements.TryGetValue(tile.TileType, out ushort uwReplace))
				tile.TileType = uwReplace;
		}
		else
		{
			if (biome.SurfaceTileReplacements.TryGetValue(tile.TileType, out ushort surfaceReplace))
				tile.TileType = surfaceReplace;
		}
	}

	private static void ApplyDirtLayerRule(BiomeData biome, ref TileSnapshot tile)
	{
		if (tile.HasTile && biome.DirtLayerTileReplacements.TryGetValue(tile.TileType, out ushort dirtReplace))
			tile.TileType = dirtReplace;
		if (tile.WallType > 0 && biome.DirtLayerWallReplacements.TryGetValue(tile.WallType, out ushort dirtWallReplace))
			tile.WallType = dirtWallReplace;
	}

	private static void ApplySubSurfaceRule(BiomeData biome, ref TileSnapshot tile)
	{
		if (tile.HasTile && biome.SubSurfaceTileReplacements.TryGetValue(tile.TileType, out ushort subReplace))
			tile.TileType = subReplace;
		if (tile.WallType > 0 && biome.SubSurfaceWallReplacements.TryGetValue(tile.WallType, out ushort subWallReplace))
			tile.WallType = subWallReplace;
	}

	private static void ApplyRockLayerRule(BiomeData biome, ref TileSnapshot tile)
	{
		if (tile.HasTile && biome.RockLayerTileReplacements.TryGetValue(tile.TileType, out ushort rockReplace))
			tile.TileType = rockReplace;
		if (tile.WallType > 0 && biome.RockLayerWallReplacements.TryGetValue(tile.WallType, out ushort rockWallReplace))
			tile.WallType = rockWallReplace;
	}

	private static void ApplyDeepLayerRule(BiomeData biome, ref TileSnapshot tile)
	{
		if (tile.HasTile && biome.DeepLayerTileReplacements.TryGetValue(tile.TileType, out ushort deepReplace))
			tile.TileType = deepReplace;
	}

	/// <summary>
	/// 垂直渐变随机判定。
	/// t = 0 时概率为 0，t = 1 时概率为 1，中间线性增长。
	/// 确定性哈希，确保同一位置结果一致。
	/// 深层渐变与确定性扰动的条件组合。
	/// </summary>
	private static bool VerticalGradientRoll(long seed, long globalX, int globalY, double t)
	{
		if (t <= 0.0) return false;
		if (t >= 1.0) return true;

		unchecked
		{
			uint h = (uint)(globalX * 2654435761u ^ (uint)globalY * 40503u ^ (uint)(seed * 1597334677u));
			h ^= h >> 16;
			h *= 0x85ebca6b;
			h ^= h >> 13;
			h *= 0xc2b2ae35;
			h ^= h >> 16;
			double r = (double)h / uint.MaxValue;
			return r < t;
		}
	}
}
