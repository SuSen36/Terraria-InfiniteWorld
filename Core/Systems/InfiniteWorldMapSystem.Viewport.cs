using System;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldMapSystem
{
	private const int MapDrawStart = 10;
	private const int MapDrawEndInset = 11;

	private bool _fullscreenPatchReady;
	private ActiveWindow? _fullscreenWindow;
	private float _fullscreenPanX;
	private Vector2 _fullscreenDrawOrigin;
	private Vector2 _fullscreenPlayerScreen;
	private Point _fullscreenScreenSize;

	internal bool TryGetFullscreenMapTile(Vector2 screen, out Point tile)
	{
		bool mapped = TryGetFullscreenMapPosition(screen, out Vector2 position);
		tile = mapped ? new Point((int)MathF.Floor(position.X), (int)MathF.Floor(position.Y)) : default;
		return mapped;
	}

	internal bool TryGetFullscreenMapPosition(Vector2 screen, out Vector2 position)
	{
		position = default;
		float zoom = Main.mapFullscreenScale;
		bool mapped = _followFullscreenPlayer && Main.mapFullscreen && zoom > 0f &&
			screen.X >= _fullscreenContent.Left && screen.X < _fullscreenContent.Right &&
			screen.Y >= _fullscreenContent.Top && screen.Y < _fullscreenContent.Bottom;
		if (mapped)
		{
			position = (screen - _fullscreenDrawOrigin) / zoom + new Vector2(MapDrawStart);
			Point tile = new((int)MathF.Floor(position.X), (int)MathF.Floor(position.Y));
			mapped = tile.X >= MapDrawStart && tile.X < Main.maxTilesX - MapDrawEndInset &&
				tile.Y >= MapDrawStart && tile.Y < Main.maxTilesY - MapDrawEndInset &&
				ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window) &&
				window.ContainsLocal(tile.X, tile.Y);
		}
		return mapped;
	}

	private void UpdateFullscreenCamera()
	{
		if (_followFullscreenPlayer)
		{
			_fullscreenScreenSize = new Point(Main.screenWidth, Main.screenHeight);
			float playerX = Main.LocalPlayer.Center.X / TileSize;
			float dragStart = Math.Clamp(playerX + _fullscreenPanX, MapDrawStart, Main.maxTilesX - MapDrawStart);
			if (Main.resetMapFull)
				Main.mapFullscreenPos.Y = (Main.screenPosition.Y + Main.screenHeight / 2) / TileSize;
			else if (Main.mouseLeft && !Main.mouseLeftRelease && Main.mapFullscreenPos.X != dragStart)
				_fullscreenPanX = Main.mapFullscreenPos.X - playerX;

			// 保存相对玩家的图格偏移，而非上帧的窗口坐标；平移窗口和传送都不需要补差。
			Main.mapFullscreenPos.X = playerX + _fullscreenPanX;
			Main.resetMapFull = false;
		}
	}

	private delegate void PositionFullscreenHead(ref float x, ref float y, int playerIndex);

	private void PatchFullscreenHead(ILContext il)
	{
		ILCursor cursor = new(il);
		int playerIndex = 0, headX = 0, headY = 0;
		// DrawMap also builds this hitbox for the minimap, before the fullscreen player loop.
		cursor.Index = il.Instrs.Count;
		bool found = cursor.TryGotoPrev(MoveType.Before,
			i => i.MatchLdloc(out headX), i => i.MatchLdcR4(4f), i => i.MatchAdd(),
			i => i.MatchLdcR4(14f), i => i.MatchLdloc(out _), i => i.MatchMul(), i => i.MatchSub(), i => i.MatchStloc(out _),
			i => i.MatchLdloc(out headY), i => i.MatchLdcR4(2f), i => i.MatchAdd(),
			i => i.MatchLdcR4(14f), i => i.MatchLdloc(out _), i => i.MatchMul(), i => i.MatchSub(), i => i.MatchStloc(out _));
		Instruction? anchor = cursor.Next;
		if (found && cursor.TryGotoNext(MoveType.After,
			i => i.MatchLdsfld<Main>(nameof(Main.player)), i => i.MatchLdloc(out playerIndex),
			i => i.MatchLdelemRef(), i => i.MatchLdfld<Player>(nameof(Player.dead))))
		{
			cursor.EmitDelegate<Func<bool, bool>>(dead => dead || _hideTeamHead);
			// 原版此处已命中队友且拥有药水。若头像下方是布局空隙，仅在此恢复被地图图格过滤的首次左击。
			bool wormhole = cursor.TryGotoNext(MoveType.After, i => i.MatchCallvirt<Player>(nameof(Player.HasUnityPotion))) &&
				cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.cancelWormHole)));
			if (wormhole)
			{
				cursor.EmitDelegate<Func<bool, bool>>(cancel =>
				{
					if (!cancel && !_blockWormhole && _followFullscreenPlayer && _leftPressForControls && Main.mouseLeftRelease)
					{
						_mapLeft.Restore(false);
						_leftPressForControls = false;
						_fullscreenClickActive = true;
					}
					return cancel || _blockWormhole;
				});
			}
			else
				Mod.Logger.Warn("Could not locate the vanilla wormhole check; teammate map projection is disabled.");
			cursor.Goto(anchor, MoveType.AfterLabel);
			cursor.Emit(OpCodes.Ldloca, il.Body.Variables[headX]);
			cursor.Emit(OpCodes.Ldloca, il.Body.Variables[headY]);
			cursor.Emit(OpCodes.Ldloc, il.Body.Variables[playerIndex]);
			cursor.EmitDelegate<PositionFullscreenHead>((ref float x, ref float y, int index) =>
			{
				_hideTeamHead = false;
				_blockWormhole = false;
				if (_followFullscreenPlayer && index == Main.myPlayer)
				{
					x = _fullscreenPlayerScreen.X;
					y = _fullscreenPlayerScreen.Y;
				}
				else if (wormhole && _followFullscreenPlayer && Main.netMode == NetmodeID.MultiplayerClient && Main.LocalPlayer.team != 0)
				{
					Vector2 head = PositionTeamHead(Main.player[index], new Vector2(x, y));
					x = head.X;
					y = head.Y;
				}
			});
		}
		else
			Mod.Logger.Warn("Could not locate the local fullscreen map marker. Its vanilla offset will be used.");
	}

	private void PatchFullscreenViewport(ILContext il)
	{
		ILCursor cursor = new(il);
		if (cursor.TryGotoNext(MoveType.AfterLabel,
			i => i.MatchLdsflda<Main>(nameof(Main.mapFullscreenPos)),
			i => i.MatchLdfld<Vector2>(nameof(Vector2.X)), i => i.MatchStloc(out _),
			i => i.MatchLdsflda<Main>(nameof(Main.mapFullscreenPos)),
			i => i.MatchLdfld<Vector2>(nameof(Vector2.Y)), i => i.MatchStloc(out _),
			i => i.MatchLdsfld<Main>(nameof(Main.resetMapFull))) && PatchFullscreenParchment(il))
		{
			cursor.EmitDelegate<Action>(UpdateFullscreenCamera);
			PatchFullscreenHead(il);
			_fullscreenPatchReady = true;
		}
		else
			Mod.Logger.Warn("Could not locate the fullscreen map camera in Main.DrawMap. The vanilla map camera will be used.");
	}
}
