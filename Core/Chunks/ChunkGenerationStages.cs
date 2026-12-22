using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 生成阶段工具类，维护 parent 依赖链并提供阶段枚举工具方法。
///
/// 阶段依赖链：
///   Uninitialized (parent=self)
///     → Foundation
///       → TerrainShape
///         → BiomeMaterial
///           → CaveAndCarving
///             → StructureAndMacro
///               → ResourceAndObject
///                 → LiquidAndPhysics
///                   → SurfaceDecoration
///                     → CleanupAndFraming
///                       → WorldInitialization
///                         → Complete
///
/// </summary>
public static class ChunkGenerationStages
{
	/// <summary>获取阶段的父阶段。Uninitialized 的 parent 是自身。</summary>
	public static ChunkGenerationStage GetParent(ChunkGenerationStage stage)
	{
		return stage switch
		{
			ChunkGenerationStage.Uninitialized => ChunkGenerationStage.Uninitialized,
			ChunkGenerationStage.Foundation => ChunkGenerationStage.Uninitialized,
			ChunkGenerationStage.TerrainShape => ChunkGenerationStage.Foundation,
			ChunkGenerationStage.BiomeMaterial => ChunkGenerationStage.TerrainShape,
			ChunkGenerationStage.CaveAndCarving => ChunkGenerationStage.BiomeMaterial,
			ChunkGenerationStage.StructureAndMacro => ChunkGenerationStage.CaveAndCarving,
			ChunkGenerationStage.ResourceAndObject => ChunkGenerationStage.StructureAndMacro,
			ChunkGenerationStage.LiquidAndPhysics => ChunkGenerationStage.ResourceAndObject,
			ChunkGenerationStage.SurfaceDecoration => ChunkGenerationStage.LiquidAndPhysics,
			ChunkGenerationStage.CleanupAndFraming => ChunkGenerationStage.SurfaceDecoration,
			ChunkGenerationStage.WorldInitialization => ChunkGenerationStage.CleanupAndFraming,
			ChunkGenerationStage.Complete => ChunkGenerationStage.WorldInitialization,
			_ => ChunkGenerationStage.Uninitialized
		};
	}

	public static IReadOnlyList<ChunkGenerationStage> GetStageList()
	{
		var list = new List<ChunkGenerationStage>();
		ChunkGenerationStage current = ChunkGenerationStage.Complete;
		while (true)
		{
			list.Add(current);
			ChunkGenerationStage parent = GetParent(current);
			if (parent == current)
				break;
			current = parent;
		}
		list.Reverse();
		return list;
	}

	/// <summary>判断当前阶段是否已达到或超过目标阶段。</summary>
	public static bool IsOrAfter(ChunkGenerationStage current, ChunkGenerationStage target)
		=> (int)current >= (int)target;

	/// <summary>判断当前阶段是否在目标阶段之前。</summary>
	public static bool IsBefore(ChunkGenerationStage current, ChunkGenerationStage target)
		=> (int)current < (int)target;

	public static IEnumerable<ChunkGenerationStage> GetStagesBetween(
		ChunkGenerationStage fromStage, ChunkGenerationStage toStage)
	{
		if (fromStage >= toStage)
			yield break;

		for (int i = (int)fromStage + 1; i <= (int)toStage; i++)
		{
			yield return (ChunkGenerationStage)i;
		}
	}

	/// <summary>将 PassCategory 映射到对应的 ChunkGenerationStage。</summary>
	public static ChunkGenerationStage CategoryToStage(PassCategory category)
	{
		return category switch
		{
			PassCategory.Foundation => ChunkGenerationStage.Foundation,
			PassCategory.TerrainShape => ChunkGenerationStage.TerrainShape,
			PassCategory.BiomeMaterial => ChunkGenerationStage.BiomeMaterial,
			PassCategory.CaveAndCarving => ChunkGenerationStage.CaveAndCarving,
			PassCategory.StructureAndMacro => ChunkGenerationStage.StructureAndMacro,
			PassCategory.ResourceAndObject => ChunkGenerationStage.ResourceAndObject,
			PassCategory.LiquidAndPhysics => ChunkGenerationStage.LiquidAndPhysics,
			PassCategory.SurfaceDecoration => ChunkGenerationStage.SurfaceDecoration,
			PassCategory.CleanupAndFraming => ChunkGenerationStage.CleanupAndFraming,
			PassCategory.WorldInitialization => ChunkGenerationStage.WorldInitialization,
			_ => ChunkGenerationStage.Complete
		};
	}

	/// <summary>判断是否需要在指定阶段之后刷新高度图。</summary>
	public static bool ShouldRefreshHeightmapAfter(ChunkGenerationStage stage)
	{
		return stage switch
		{
			ChunkGenerationStage.TerrainShape => true,
			ChunkGenerationStage.CaveAndCarving => true,
			ChunkGenerationStage.StructureAndMacro => true,
			ChunkGenerationStage.Complete => true,
			_ => false
		};
	}
}