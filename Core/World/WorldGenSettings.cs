using TerrariaInfiniteWorld.Core.Chunks;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 集中管理所有世界生成所需参数，替代分散在ChunkGenerator构造函数中的参数。
///
/// </summary>
public sealed class WorldGenSettings
{
	public int Seed { get; }

	public double WorldSurface { get; }

	public double RockLayer { get; }

	public int MaxTilesY { get; }

	public int WaterLine { get; }

	public int LavaLine { get; }

	public bool Crimson { get; }

	public int GeneratorVersion { get; }
	public TerrainRegionSettings? Regions { get; init; }
	public DungeonEntranceIndex? DungeonEntrances { get; init; }

	public WorldGenSettings(
		int seed, double worldSurface, double rockLayer, int maxTilesY,
		bool crimson = false, int generatorVersion = ChunkGenerator.DefaultWorldVersion)
	{
		Seed = seed;
		WorldSurface = worldSurface;
		RockLayer = rockLayer;
		MaxTilesY = maxTilesY;
		WaterLine = (int)((rockLayer + maxTilesY) / 2.0);
		LavaLine = WaterLine + 65;
		Crimson = crimson;
		GeneratorVersion = generatorVersion;
	}
}