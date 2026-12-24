using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.GameContent.Tile_Entities;
using Terraria.GameInput;
using Terraria.Localization;
using Terraria.Map;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldMapSystem
{
	private const int PylonPitch = 40;
	private const int PylonIconSheet = 182;
	private readonly List<PylonMarker> _westPylons = new();
	private readonly List<PylonMarker> _eastPylons = new();
	private readonly List<EdgePylon> _edgePylons = new();
	private readonly HashSet<Point16> _redirectedPylons = new();
	private int _westPage;
	private int _eastPage;
	private bool _canUsePylons;
	private long _pylonPlayerX;
	private readonly record struct EdgePylon(PylonMarker Marker, Vector2 Center, bool West, int Pages, bool Hovered);

	// 另一连续段在原版地图上可能离本机很近。只屏蔽本帧已交给边缘列表的原版图标和命中框。
	public sealed class EdgePylonLayer : GlobalPylon
	{
		public override bool PreDrawMapIcon(ref MapOverlayDrawContext context, ref string mouseOverText, ref TeleportPylonInfo pylonInfo,
			ref bool isNearPylon, ref Color drawColor, ref float deselectedScale, ref float selectedScale)
		{
			InfiniteWorldMapSystem map = ModContent.GetInstance<InfiniteWorldMapSystem>();
			bool fullscreen = Main.mapFullscreen && map._followFullscreenPlayer;
			if (fullscreen && !map._canUsePylons && isNearPylon)
			{
				isNearPylon = false;
				drawColor = Color.Gray * 0.5f;
			}
			return !fullscreen || !map._redirectedPylons.Contains(pylonInfo.PositionInTiles);
		}
	}

	private void DrawPylonLayer(On_TeleportPylonsMapLayer.orig_Draw orig, TeleportPylonsMapLayer self,
		ref MapOverlayDrawContext context, ref string text)
	{
		// 原版即使画成灰色也会先关闭地图再请求传送。只在晶塔图层屏蔽这次按下，不影响拖拽和其他图标。
		bool suppress = _followFullscreenPlayer && Main.mouseLeft && Main.mouseLeftRelease &&
			(!_canUsePylons || !ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow current) ||
			 !ReferenceEquals(current, _fullscreenWindow));
		if (suppress)
			Main.mouseLeft = false;
		try
		{
			orig(self, ref context, ref text);
		}
		finally
		{
			if (suppress)
				Main.mouseLeft = true;
		}
	}

	private bool PrepareEdgePylons(bool left, bool right)
	{
		_edgePylons.Clear();
		_redirectedPylons.Clear();
		_westPylons.Clear();
		_eastPylons.Clear();
		InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
		ActiveWindow window = _fullscreenWindow!;
		Player player = Main.LocalPlayer;
		int localX = (int)MathF.Floor(player.Center.X / TileSize);
		bool claimed = false;
		_canUsePylons = !world.WaitingForPylon && world.CanUseMapPylons(player);
		if (_teamMapBounds.Width >= 2 * PylonPitch && _teamMapBounds.Height >= 2 * PylonPitch &&
			world.TryGetCurrentLayout(out ActiveWindow current) && ReferenceEquals(current, window) &&
			window.TryGetLocalSegment(localX, out int start, out int end))
		{
			_pylonPlayerX = window.ToGlobalX(localX);
			CollectEdgePylons(world.MapPylons, (start, end));
			_westPage = PlacePylonColumn(_westPylons, _westPage);
			_eastPage = PlacePylonColumn(_eastPylons, _eastPage);
			claimed = HandlePylonClick(left, right);
		}
		return claimed;
	}

	private void CollectEdgePylons(ReadOnlySpan<PylonMarker> markers, (int Start, int End) segment)
	{
		ActiveWindow window = _fullscreenWindow!;
		foreach (PylonMarker marker in markers)
		{
			GlobalTilePosition tile = marker.Tile;
			if (window.ContainsGlobal(tile.X, tile.Y))
			{
				// 原版图标中心偏移 (1.5, 2)。只有本段内可见的晶塔继续由原版绘制和点击。
				int x = window.ToLocalX(tile.X);
				Vector2 offset = new(x + 1.5f - MapDrawStart, tile.Y + 2f - MapDrawStart);
				Vector2 center = (_fullscreenDrawOrigin + offset * Main.mapFullscreenScale) / Main.UIScale;
				if (x >= segment.Start && x < segment.End && center.X >= _mapMarkerBounds.Left && center.X <= _mapMarkerBounds.Right &&
					center.Y >= _mapMarkerBounds.Top && center.Y <= _mapMarkerBounds.Bottom)
					continue;
				_redirectedPylons.Add(new Point16(x, tile.Y));
			}
			List<PylonMarker> side = tile.X < _pylonPlayerX ? _westPylons : _eastPylons;
			side.Add(marker);
		}
	}

	private bool OverlapsEdgePylon(Vector2 head)
	{
		bool overlaps = false;
		foreach (EdgePylon edge in _edgePylons)
		{
			// 头像两侧只需让出命中框，上下还要给名字和距离留位。
			if (Math.Abs(edge.Center.X - head.X) >= 2 * MapMarkerRadius || Math.Abs(edge.Center.Y - head.Y) >= MapMarkerRadius + MarkerSpacing / 2)
				continue;
			overlaps = true;
			break;
		}
		return overlaps;
	}

	private int PlacePylonColumn(List<PylonMarker> side, int page)
	{
		bool west = side == _westPylons;
		int capacity = _teamMapBounds.Height / PylonPitch - 1;
		int pages = Math.Max(1, (side.Count + capacity - 1) / capacity);
		page = Math.Clamp(page, 0, pages - 1);
		int first = page * capacity;
		int count = Math.Min(capacity, side.Count - first);
		int x = west ? _mapMarkerBounds.Left : _mapMarkerBounds.Right;
		int y = _mapMarkerBounds.Center.Y - (count - 1) * PylonPitch / 2;
		Vector2 mouse = Main.MouseScreen / Main.UIScale;
		for (int i = 0; i < count; i++)
		{
			// 全局索引按 X 排序，两侧都从距离玩家最近的晶塔开始。
			PylonMarker marker = side[west ? side.Count - 1 - first - i : first + i];
			Vector2 center = new(x, y + i * PylonPitch);
			bool hovered = Vector2.DistanceSquared(mouse, center) < MapMarkerRadius * MapMarkerRadius;
			_edgePylons.Add(new EdgePylon(marker, center, west, pages, hovered));
		}
		return page;
	}

	private bool HandlePylonClick(bool left, bool right)
	{
		bool claimed = false;
		foreach (EdgePylon edge in _edgePylons)
		{
			if (!edge.Hovered)
				continue;
			claimed = true;
			Main.cancelWormHole = true;
			if (left && Main.mouseLeftRelease)
			{
				Main.mouseLeftRelease = false;
				PlayerInput.LockGamepadButtons("MouseLeft");
				if (_canUsePylons)
					ModContent.GetInstance<InfiniteWorldSystem>().RequestMapPylon(edge.Marker);
			}
			else if (right && edge.Pages > 1 && edge.West)
				_westPage = (_westPage + 1) % edge.Pages;
			else if (right && edge.Pages > 1)
				_eastPage = (_eastPage + 1) % edge.Pages;
			break;
		}
		return claimed;
	}

	private void DrawEdgePylons(ref string mouseText)
	{
		foreach (EdgePylon edge in _edgePylons)
		{
			TeleportPylonType type = edge.Marker.Type;
			ModPylon pylon = PylonLoader.GetModPylon(type);
			int item = pylon == null ? TETeleportationPylon.GetPylonItemTypeFromTileStyle((int)type) : TileLoader.GetItemDropFromTypeAndStyle(pylon.Type);
			Texture2D texture = TextureAssets.Extra[PylonIconSheet].Value;
			int style = pylon == null ? (int)type : (int)TeleportPylonType.Victory;
			Rectangle frame = texture.Frame((int)TeleportPylonType.Count, 1, style, 0);
			if (pylon != null && item > 0)
			{
				Main.instance.LoadItem(item);
				texture = TextureAssets.Item[item].Value;
				frame = Main.itemAnimations[item]?.GetFrame(texture) ?? texture.Bounds;
			}
			Color tint = _canUsePylons ? Color.White : Color.Gray * 0.5f;
			float scale = (edge.Hovered ? 34f : 26f) / Math.Max(frame.Width, frame.Height);
			scale = Math.Min(scale, 2f * MapMarkerRadius / frame.Width);
			Main.spriteBatch.Draw(texture, edge.Center, frame, tint, 0f, frame.Size() * 0.5f, scale, SpriteEffects.None, 0f);
			if (!edge.Hovered)
				continue;
			string name = item > 0 ? Lang.GetItemNameValue(item) : pylon?.Name ?? type.ToString();
			Int128 feet = Int128.Abs((Int128)edge.Marker.Tile.X - _pylonPlayerX) * (int)(TileSize / PixelsPerFoot);
			mouseText = name + " " + Language.GetTextValue("GameUI.PlayerDistance", feet);
			if (ModContent.GetInstance<InfiniteWorldSystem>().WaitingForPylon)
				mouseText += "\n" + Language.GetTextValue("tModLoader.ALLoading");
			else if (!_canUsePylons && !TeleportPylonsSystem.IsPlayerNearAPylon(Main.LocalPlayer))
				mouseText += "\n" + Language.GetTextValue("Net.CannotTeleportToPylonBecausePlayerIsNotNearAPylon");
			if (edge.Pages > 1)
				mouseText += "\n" + Language.GetTextValue("Controls.RightClick") + $" ({1 + (edge.West ? _westPage : _eastPage)}/{edge.Pages})";
		}
	}
}
