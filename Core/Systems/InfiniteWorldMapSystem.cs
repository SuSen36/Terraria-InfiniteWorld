using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>复用原版地图绘制，全屏地图在可绘世界范围内跟随本机玩家。</summary>
public sealed partial class InfiniteWorldMapSystem : ModSystem
{
	private const int MinimapStyle = 1;
	private const int OverlayStyle = 2;
	private const float TileSize = 16f;

	private int _mapStyleBeforePlayers;
	private bool _overlayWithMinimap;
	private bool _followFullscreenPlayer;

	public override void Unload()
	{
		_fullscreenRasterizer?.Dispose();
		_fullscreenRasterizer = null;
	}

	public override void ClearWorld()
	{
		_screenMarkers.Clear();
		_mapMarkers.Clear();
		_edgePylons.Clear();
		_westPage = 0;
		_eastPage = 0;
		_clickWindow = null;
		_mapLeft.Pending = false;
		_mapRight.Pending = false;
		_overlayWithMinimap = false;
		_followFullscreenPlayer = false;
		_fullscreenWindow = null;
		_fullscreenPanX = 0f;
	}

	public override void PreUpdatePlayers()
	{
		if (!Main.mapFullscreen)
		{
			_fullscreenWindow = null;
			_clickWindow = null;
		}
		_mapStyleBeforePlayers = Main.mapStyle;
		if (_mapStyleBeforePlayers != MinimapStyle)
			_overlayWithMinimap = false;
	}

	public override void PostUpdatePlayers()
	{
		// Player.Update 读取本帧输入并切换样式。只扩展小地图到覆盖层这一步。
		if (!Main.dedServ && Main.mapEnabled && _mapStyleBeforePlayers == MinimapStyle && Main.mapStyle == OverlayStyle &&
			Main.LocalPlayer is { active: true, dead: false, mapStyle: true, releaseMapStyle: false } &&
			ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out _))
		{
			_overlayWithMinimap = !_overlayWithMinimap;
			if (_overlayWithMinimap)
				Main.mapStyle = MinimapStyle;
		}
	}

	private void DrawMapDetour(On_Main.orig_DrawMap orig, Main self, GameTime gameTime)
	{
		_followFullscreenPlayer = false;
		if (!Main.mapFullscreen && _overlayWithMinimap && Main.mapStyle == MinimapStyle && Main.mapEnabled && Main.mapReady &&
			ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out _))
		{
			Main.mapStyle = OverlayStyle;
			try
			{
				orig(self, gameTime);
			}
			finally
			{
				Main.mapStyle = MinimapStyle;
			}
		}

		Player player = Main.LocalPlayer;
		Vector2 playerTile = player.Center / TileSize;
		ActiveWindow? currentWindow = null;
		if (_fullscreenPatchReady && Main.mapFullscreen && Main.mapEnabled && Main.mapReady && player.active &&
			ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window) &&
			window.ContainsLocal((int)MathF.Floor(playerTile.X), (int)MathF.Floor(playerTile.Y)))
			currentWindow = window;
		_followFullscreenPlayer = currentWindow != null;
		if (_followFullscreenPlayer)
		{
			if (_fullscreenWindow == null || Main.resetMapFull)
				_fullscreenPanX = 0f;
			// 原版拖拽从本帧玩家的位置起算，不能把玩家自身移动误计为拖拽。
			Main.mapFullscreenPos.X = Math.Clamp(playerTile.X + _fullscreenPanX, MapDrawStart, Main.maxTilesX - MapDrawStart);
		}
		_fullscreenWindow = currentWindow;
		try
		{
			orig(self, gameTime);
		}
		finally
		{
			_mapLeft.Restore(false);
			_mapRight.Restore(true);
			_leftPressForControls = false;
			_fullscreenClickActive = false;
			_followFullscreenPlayer = false;
			RestoreFullscreenContent();
		}
	}
}
