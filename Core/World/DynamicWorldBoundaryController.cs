using System;
using Terraria;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 动态世界边界控制器。根据当前窗口位置和边缘生成状态，
/// 调整原版 Main.leftWorld / Main.rightWorld 使玩家可以移动到新生成的区域。
/// </summary>
public sealed class DynamicWorldBoundaryController
{
	private const float TileSizeInPixels = 16f;
	// 原版 Player.BordersMovement 使用固定像素边距。
	private const float VanillaPlayerBorderPixels = 640f;
	/// <summary>边界预留像素余量，避免玩家精确到达边缘时触发重新居中。</summary>
	private const float PlayerBoundarySlackPixels = 96f;
	private readonly int _recenterThresholdTiles;

	public DynamicWorldBoundaryController(int recenterThresholdTiles)
	{
		_recenterThresholdTiles = recenterThresholdTiles;
	}

	public void Apply(ActiveWindow? window, bool generated, bool leftEdgeGenerated, bool rightEdgeGenerated)
	{
		if (!generated || window == null || Main.gameMenu)
		{
			RestoreFinite();
			return;
		}

		float lockedLeftWorld = Math.Max(0f, _recenterThresholdTiles * TileSizeInPixels - VanillaPlayerBorderPixels - PlayerBoundarySlackPixels);
		float lockedRightWorld = Math.Min(window.Width * TileSizeInPixels, (window.Width - _recenterThresholdTiles) * TileSizeInPixels + VanillaPlayerBorderPixels + PlayerBoundarySlackPixels);
		// 玩家碰撞与群系查询仍以当前 Main.tile 为界，加载完相邻块后由窗口平移开放新区域。
		Main.leftWorld = leftEdgeGenerated ? 0f : lockedLeftWorld;
		Main.rightWorld = rightEdgeGenerated ? window.Width * TileSizeInPixels : lockedRightWorld;
	}

	public void RestoreFinite()
	{
		Main.leftWorld = 0f;
		Main.rightWorld = Main.maxTilesX * TileSizeInPixels;
	}
}
