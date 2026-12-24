using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.UI;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldMapSystem
{
	private const int PixelsPerFoot = 8;
	private const int TeamLimitPixels = 100_000 * PixelsPerFoot;
	private const int TeamDetailPixels = 8_400 * (int)TileSize;
	private const int MarkerSpacing = 68;
	private const int NamePlateInset = 48;
	private static readonly Vector2 HeadHitOffset = new(4f, 2f);
	private readonly List<TeamMarker> _screenMarkers = new();
	private readonly List<TeamMarker> _mapMarkers = new();
	private LegacyGameInterfaceLayer? _teamNamesLayer;
	private bool _hideTeamHead;
	private bool _blockWormhole;
	private Rectangle _teamMapBounds;

	private readonly record struct TeamOffset(double X, double Y, bool SameSegment, bool Projected)
	{
		internal double Squared => X * X + Y * Y;
		internal bool Visible => Squared <= (double)TeamLimitPixels * TeamLimitPixels;
		internal bool Detailed => Squared <= (double)TeamDetailPixels * TeamDetailPixels;

		internal static TeamOffset? Resolve(ActiveWindow window, Player target)
		{
			Player local = Main.LocalPlayer;
			int localX = (int)Math.Floor(local.Center.X / TileSize);
			if (target == local || !target.active || target.dead || local.team == 0 || target.team != local.team ||
				!window.TryGetLocalSegment(localX, out int start, out int end))
				return null;

			// 全局同步比原版移动包稀疏。只用它确认目标所在段，段内的实际位置和虫洞落点均沿用原版。
			double origin = window.ToGlobalX(localX) * (double)TileSize + (local.Center.X - localX * TileSize);
			InfiniteWorldPlayerSyncState remote = target.GetModPlayer<InfiniteWorldPlayer>().RemotePosition;
			long tile = (long)Math.Floor((remote.GlobalPixelX + target.width * 0.5) / TileSize);
			int synced = remote.HasPosition && window.ContainsGlobal(tile, 0) ? window.ToLocalX(tile) : -1;
			int x = (int)Math.Floor(target.Center.X / TileSize);
			TeamOffset? offset = null;
			if (window.TryGetLocalSegment(x, out int left, out int right) && (!remote.HasPosition || synced >= left && synced < right))
			{
				double center = window.ToGlobalX(x) * (double)TileSize + (target.Center.X - x * TileSize);
				bool inside = target.position.X >= left * TileSize && target.position.X + local.width <= right * TileSize &&
					target.position.Y >= 0 && target.position.Y + local.height <= window.Height * TileSize;
				offset = new TeamOffset(center - origin, target.Center.Y - local.Center.Y, x >= start && x < end, inside);
			}
			else if (remote.HasPosition)
				offset = new TeamOffset(remote.GlobalPixelX + target.width * 0.5 - origin, remote.PixelY + target.height * 0.5 - local.Center.Y, false, false);
			return offset;
		}
	}

	private readonly record struct TeamMarker(Player Target, TeamOffset Offset, Vector2 Center)
	{
		internal Vector2 Place(InfiniteWorldMapSystem map, Rectangle bounds)
		{
			List<TeamMarker> markers = map._followFullscreenPlayer ? map._mapMarkers : map._screenMarkers;
			int pylons = map._followFullscreenPlayer ? map._edgePylons.Count : 0;
			Vector2 extent = new Vector2(bounds.Width, bounds.Height) * 0.5f;
			Vector2 middle = new Vector2(bounds.X, bounds.Y) + extent;
			Vector2 ray = Center - middle;
			Vector2 ratio = new Vector2(Math.Abs(ray.X), Math.Abs(ray.Y)) / Vector2.Max(extent, Vector2.One);
			float scale = Math.Max(ratio.X, ratio.Y);
			Vector2 edge = scale > 0f ? middle + Vector2.Clamp(ray / scale, -extent, extent) : middle;
			// 同方向的队友沿边缘错开，头像和命中框始终共用最终位置。
			bool vertical = ratio.X >= ratio.Y;
			Vector2 step = vertical ? Vector2.UnitY : Vector2.UnitX;
			// 晶塔先于头像接收点击。优先沿同一条边错开，整列占满时才让头像向内退一格。
			int slots = 2 * (markers.Count + pylons) + 1;
			float inward = Math.Clamp(middle.X - edge.X, -PylonPitch, PylonPitch);
			int attempts = pylons == 0 ? slots : slots * 2;
			for (int attempt = 0; attempt < attempts; attempt++)
			{
				int index = attempt % slots;
				int slot = (index + 1) / 2 * (index % 2 == 0 ? -1 : 1);
				Vector2 point = edge + step * (slot * MarkerSpacing);
				if (attempt >= slots)
					point.X += inward;
				if (Math.Abs(point.X - middle.X) > extent.X || Math.Abs(point.Y - middle.Y) > extent.Y)
					continue;
				bool taken = false;
				foreach (TeamMarker other in markers)
					taken |= Vector2.DistanceSquared(other.Center, point) < MarkerSpacing * MarkerSpacing;
				if (taken || pylons != 0 && map.OverlapsEdgePylon(point))
					continue;
				edge = point;
				break;
			}
			markers.Add(this with { Center = edge });
			return edge;
		}

		internal void DrawLabels(Rectangle bounds)
		{
			if (bounds.Height >= 2 * NamePlateInset && bounds.Width >= 2 * MapMarkerRadius + 4)
			{
				int feet = (int)(Math.Sqrt(Offset.Squared) / PixelsPerFoot);
				string distance = Language.GetTextValue("GameUI.PlayerDistance", feet);
				float width = FontAssets.MouseText.Value.MeasureString(distance).X * 0.8f;
				if (Offset.Detailed)
					width = Math.Max(width, FontAssets.MouseText.Value.MeasureString(Target.name).X * 0.85f);
				float scale = Math.Min(1f, (bounds.Width - 4f) / Math.Max(1f, width));
				float inset = width * scale * 0.5f + 2f;
				float textX = MathHelper.Clamp(Center.X, bounds.Left + inset, bounds.Right - inset);
				Color color = Main.teamColor[Target.team] * (Main.mouseTextColor / 255f);
				float nameY = Center.Y - 34f;
				float distanceY = Center.Y + 18f;
				if (nameY < bounds.Top + 2f)
					nameY = distanceY + 20f;
				else if (distanceY + 22f > bounds.Bottom)
					distanceY = Offset.Detailed ? nameY - 20f : nameY;
				Utils.DrawBorderString(Main.spriteBatch, distance, new Vector2(textX, distanceY), color, 0.8f * scale, 0.5f);
				if (Offset.Detailed)
					Utils.DrawBorderString(Main.spriteBatch, Target.name, new Vector2(textX, nameY), color, 0.85f * scale, 0.5f);
				if (Offset.Detailed && Target.statLife < Target.statLifeMax2)
				{
					float barX = MathHelper.Clamp(Center.X, bounds.Left + 16f, bounds.Right - 16f);
					float barY = Math.Min(Center.Y + 11f, bounds.Bottom - 6f);
					Main.instance.DrawHealthBar(Main.screenPosition.X + barX, Main.screenPosition.Y + barY, Target.statLife, Target.statLifeMax2, 1f, 0.85f, noFlip: true);
				}
			}
		}
	}

	// 两种原版覆盖层都在 Draw 内部筛选玩家。只过滤跨段名牌，不临时改动 Player.team、位置或死亡状态。
	private void PatchTeamNames(ILContext il)
	{
		ILCursor cursor = new(il);
		if (cursor.TryGotoNext(MoveType.Before, i => i.MatchLdfld<Player>(nameof(Player.dead))))
		{
			cursor.Emit(OpCodes.Dup);
			cursor.Index++;
			cursor.EmitDelegate<Func<Player, bool, bool>>((player, dead) =>
			{
				bool replaced = !dead && Main.netMode == NetmodeID.MultiplayerClient && Main.LocalPlayer.team != 0 && player.team == Main.LocalPlayer.team &&
					ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window) &&
					TeamOffset.Resolve(window, player) is { SameSegment: false };
				return dead || replaced;
			});
		}
		else
			Mod.Logger.Warn($"Could not locate the teammate filter in {il.Method.FullName}.");
	}

	public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
	{
		if (Main.netMode != NetmodeID.MultiplayerClient || Main.teamNamePlateDistance <= 0 || Main.LocalPlayer.team == 0 ||
			!ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window))
			return;

		int index = layers.FindIndex(layer => layer.Name == "Vanilla: MP Player Names");
		if (index >= 0)
		{
			_screenMarkers.Clear();
			// DrawInterface 在 ModifyInterfaceLayers 之前已切换为 UI 坐标。
			Rectangle screen = new(0, 0, Main.screenWidth, Main.screenHeight);
			screen.Inflate(-NamePlateInset, -NamePlateInset);
			foreach (Player target in Main.ActivePlayers)
			{
				if (TeamOffset.Resolve(window, target) is not { SameSegment: false, Visible: true } offset) continue;
				Vector2 direction = new((float)offset.X, (float)offset.Y * Main.LocalPlayer.gravDir);
				new TeamMarker(target, offset, Main.ScreenSize.ToVector2() * 0.5f + direction).Place(this, screen);
			}
			if (_screenMarkers.Count != 0)
				layers.Insert(index + 1, _teamNamesLayer ??= new LegacyGameInterfaceLayer("TerrariaInfiniteWorld: Remote teammates", () =>
				{
					Rectangle bounds = new(0, 0, Main.screenWidth, Main.screenHeight);
					foreach (TeamMarker marker in _screenMarkers)
					{
						marker.DrawLabels(bounds);
						Main.MapPlayerRenderer.DrawPlayerHead(Main.Camera, marker.Target, marker.Center, 1f, 0.8f, Main.GetPlayerHeadBordersColor(marker.Target));
					}
					return true;
				}, InterfaceScaleType.UI));
		}
	}

	// 只替换原版命中框计算前的绘制坐标，头像、悬停、音效和虫洞交互仍由 DrawMap 处理。
	private Vector2 PositionTeamHead(Player target, Vector2 head)
	{
		if (_fullscreenWindow != null && TeamOffset.Resolve(_fullscreenWindow, target) is TeamOffset offset)
		{
			_blockWormhole = !offset.Projected || Main.LocalPlayer.dead || ModContent.GetInstance<InfiniteWorldSystem>().LayoutInputSuspended;
			// DrawMap 的命中框中心相对绘制原点偏移固定屏幕像素，只有半径随 UI 缩放。
			Rectangle bounds = _mapMarkerBounds;
			Vector2 center = (head + HeadHitOffset) / Main.UIScale;
			bool inside = center.X >= bounds.Left && center.X <= bounds.Right && center.Y >= bounds.Top && center.Y <= bounds.Bottom;
			_hideTeamHead = !offset.Visible || bounds.Width < 0 || bounds.Height < 0;
			if (!_hideTeamHead && (!offset.SameSegment || !inside || OverlapsEdgePylon(center)))
			{
				Vector2 ray = offset.SameSegment ? center : bounds.Center.ToVector2() + new Vector2((float)offset.X, (float)offset.Y);
				head = new TeamMarker(target, offset, ray).Place(this, bounds) * Main.UIScale - HeadHitOffset;
			}
		}
		return head;
	}

	public override void PostDrawFullscreenMap(ref string mouseText)
	{
		if (_followFullscreenPlayer && Main.mapFullscreen)
		{
			foreach (TeamMarker marker in _mapMarkers)
				marker.DrawLabels(_teamMapBounds);
			DrawEdgePylons(ref mouseText);
		}
	}
}
