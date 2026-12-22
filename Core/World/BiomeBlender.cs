using TerrariaInfiniteWorld.Core.Biomes;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 群系地形参数混合器。
///
/// 用 BiomeStream 的段边界混合系数，线性插值相邻群系的地形参数。
///
/// 使用方式：
///   var blender = new BiomeBlender(biomeStream);
///   double surfaceY = blender.BlendSurface(globalX, baseSurfaceY);
///   double rockY = blender.BlendRock(globalX, baseRockY);
///
/// </summary>
public sealed class BiomeBlender
{
	private readonly BiomeStream _biomes;
	private readonly int _blendWidth;

	/// <param name="biomes">群系流</param>
	/// <param name="blendWidth">过渡带半宽（格数），默认 40 格</param>
	public BiomeBlender(BiomeStream biomes, int blendWidth = 40)
	{
		_biomes = biomes;
		_blendWidth = blendWidth;
	}

	/// <summary>
	/// 混合地表高度。在群系边界处平滑过渡两个群系的地表偏移。
	/// </summary>
	/// <param name="globalX">全局 X 坐标</param>
	/// <param name="baseSurfaceY">当前地形流计算出的基础地表 Y</param>
	/// <returns>混合后的地表 Y</returns>
	public double BlendSurface(long globalX, double baseSurfaceY)
	{
		var blend = _biomes.GetTerrainParamsBlend(globalX, _blendWidth);
		if (blend.Left == blend.Right)
			return baseSurfaceY;

		BiomeData left = BiomeRegistry.Get(blend.Left);
		BiomeData right = BiomeRegistry.Get(blend.Right);

		double leftOffset = left.BaseHeightOffset;
		double rightOffset = right.BaseHeightOffset;

		return baseSurfaceY + Lerp(leftOffset, rightOffset, blend.T);
	}

	/// <summary>
	/// 混合岩层高度。在群系边界处平滑过渡两个群系的岩层偏移。
	/// </summary>
	public double BlendRock(long globalX, double baseRockY)
	{
		var blend = _biomes.GetTerrainParamsBlend(globalX, _blendWidth);
		if (blend.Left == blend.Right)
			return baseRockY;

		BiomeData left = BiomeRegistry.Get(blend.Left);
		BiomeData right = BiomeRegistry.Get(blend.Right);

		double leftOffset = left.RockLayerDepthOffset;
		double rightOffset = right.RockLayerDepthOffset;

		return baseRockY + Lerp(leftOffset, rightOffset, blend.T);
	}

	internal TerrainParamsBlended GetBlendedParams(long globalX, double baseSurfaceY, double baseRockY)
	{
		var blend = _biomes.GetTerrainParamsBlend(globalX, _blendWidth);
		BiomeData left = BiomeRegistry.Get(blend.Left);
		BiomeData right = BiomeRegistry.Get(blend.Right);

		double surfaceOffset = Lerp(left.BaseHeightOffset, right.BaseHeightOffset, blend.T);
		double rockOffset = Lerp(left.RockLayerDepthOffset, right.RockLayerDepthOffset, blend.T);

		return new TerrainParamsBlended
		{
			SurfaceY = baseSurfaceY + surfaceOffset,
			RockY = baseRockY + rockOffset,
			Biome = blend.T < 0.5 ? blend.Left : blend.Right,
			BlendT = blend.T,
			LeftBiome = blend.Left,
			RightBiome = blend.Right
		};
	}

	private static double Lerp(double a, double b, double t) => a + t * (b - a);
}

/// <summary>
/// 混合后的地形参数。
/// </summary>
internal struct TerrainParamsBlended
{
	public double SurfaceY;
	public double RockY;
	public BiomeType Biome;
	public double BlendT;
	public BiomeType LeftBiome;
	public BiomeType RightBiome;
}