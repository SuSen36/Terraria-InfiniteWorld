using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.GameContent.Events;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;
using Terraria.ObjectData;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private delegate bool? PylonBiomeOrig(TeleportPylonInfo info, SceneMetrics scene);
	private delegate bool? PylonBiomeHook(PylonBiomeOrig orig, TeleportPylonInfo info, SceneMetrics scene);

	private const int PylonHomeDistance = 100;
	private const int VanillaPylonCoastWidth = 380;
	private Point? _townNpcCenterPadding;

	public sealed class LocalPylonDanger : GlobalPylon
	{
		public override bool? ValidTeleportCheck_PreAnyDanger(TeleportPylonInfo pylonInfo) =>
			CanUseEndpoint(pylonInfo, pylonInfo.PositionInTiles);

		public override void PostValidTeleportCheck(TeleportPylonInfo destinationPylonInfo, TeleportPylonInfo nearbyPylonInfo,
			ref bool destinationPylonValid, ref bool validNearbyPylonFound, ref string errorKey)
		{
			// 只有原版完成住房与群系筛选后，才知道实际选中了哪座出发晶塔。
			if (destinationPylonValid && validNearbyPylonFound && CanUseEndpoint(destinationPylonInfo, nearbyPylonInfo.PositionInTiles) == false)
			{
				validNearbyPylonFound = false;
				errorKey = "Net.CannotTeleportToPylonBecauseThereIsDanger";
			}
		}

		private static bool? CanUseEndpoint(TeleportPylonInfo destination, Point16 point)
		{
			InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
			bool? allowed = null;
			// 返回非空值会跳过 ModPylon 自己的判定，只替换继承原版默认规则的晶塔。
			if (!UsesRemoteWindowState && world.IsInfiniteWorld &&
				(destination.ModPylon is not ModPylon modded || !LoaderUtils.HasOverride(modded, p => p.ValidTeleportCheck_AnyDanger)))
			{
				allowed = false;
				if (world._initialized && world._window is ActiveWindow window && window.ContainsLocal(point.X, point.Y))
				{
					TileObjectData data = TileObjectData.GetTileData(Main.tile[point.X, point.Y]);
					Rectangle tower = new(point.X, point.Y, data?.Width ?? 1, data?.Height ?? 1);
					allowed = !world.HasPylonDanger(window, tower);
				}
			}
			return allowed;
		}
	}

	private bool HasPylonDanger(ActiveWindow window, Rectangle tower)
	{
		// 原版地图检查 IsTileTypeInInteractionRange：按实体占地与晶塔任一格相交，纵向上界少一格。
		TileReachCheckSettings reach = TileReachCheckSettings.Pylons;
		int x = reach.OverrideXReach.Value;
		int y = reach.OverrideYReach.Value;
		int halfSpan = (tower.Width - 1) * EntityTilePixels / 2;
		bool danger = Main.snowMoon || Main.pumpkinMoon ||
			(Main.invasionType > 0 && Main.invasionType != _projectedInvasion?.Type) ||
			BattleAt(tower.X * EntityTilePixels + halfSpan, x * EntityTilePixels + halfSpan) is { Remaining: > 0 };
		long anchor = window.ToGlobalX(tower.X);
		for (int i = 0; i < Main.maxNPCs && !danger; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active) continue;
			bool invasionTarget = DD2Event.Ongoing && npc.type is NPCID.DD2EterniaCrystal or NPCID.DD2LanePortal;
			if ((!invasionTarget && !npc.boss && !NPCID.Sets.DangerThatPreventsOtherDangers[npc.type]) ||
				npc.type is NPCID.LunarTowerSolar or NPCID.LunarTowerVortex or NPCID.LunarTowerNebula or NPCID.LunarTowerStardust) continue;

			Point topLeft = npc.position.ToTileCoordinates();
			Point bottomRight = npc.BottomRight.ToTileCoordinates();
			if (bottomRight.Y + y - 2 < tower.Top || topLeft.Y - y + 1 >= tower.Bottom) continue;
			Point center = npc.Center.ToTileCoordinates();
			if (!window.ContainsLocal(center.X, center.Y)) continue;
			Int128 offset = (Int128)window.ToGlobalX(center.X) - anchor;
			danger = offset + (bottomRight.X - center.X) + x - 1 >= 0 && offset + (topLeft.X - center.X) - x + 1 < tower.Width;
		}
		return danger;
	}

	private bool? CheckPylonBiome(PylonBiomeOrig orig, TeleportPylonInfo info, SceneMetrics scene)
	{
		// 先让所有 GlobalPylon 看到真实位置。只有原版横向判断会误判时才接管默认分支。
		bool? result = orig(info, scene);
		int x = info.PositionInTiles.X;
		int y = info.PositionInTiles.Y;
		if (!result.HasValue && info.TypeOfPylon is TeleportPylonType.Beach or TeleportPylonType.SurfacePurity &&
			_initialized && !UsesRemoteWindowState && UseRuntimeCoast && _window is ActiveWindow window && window.ContainsLocal(x, y))
		{
			bool coast = IsCoastColumn(x);
			bool vanillaCoast = x <= VanillaPylonCoastWidth || x >= Main.maxTilesX - VanillaPylonCoastWidth;
			bool remixSurface = Main.remixWorld && y > Main.rockLayer && y < Main.maxTilesY - 350;
			if (Main.remixWorld && info.TypeOfPylon == TeleportPylonType.Beach && _regionSettings is { } settings)
			{
				double regionX = RemixSpawnRegionX(x);
				coast |= regionX < settings.Width * 0.43 || regionX > settings.Width * 0.57;
				vanillaCoast |= x < Main.maxTilesX * 0.43 || x > Main.maxTilesX * 0.57;
			}

			if (_coastWindow == window && coast != vanillaCoast && info.TypeOfPylon == TeleportPylonType.Beach)
				result = coast && (remixSurface || (y <= Main.worldSurface && y > Main.worldSurface * 0.35f));
			else if (_coastWindow == window && coast != vanillaCoast)
				result = !coast && (Main.remixWorld ? remixSurface : y <= Main.worldSurface) &&
					!scene.EnoughTilesForJungle && !scene.EnoughTilesForSnow && !scene.EnoughTilesForDesert &&
					!scene.EnoughTilesForGlowingMushroom && !scene.EnoughTilesForHallow && !scene.EnoughTilesForCrimson && !scene.EnoughTilesForCorruption;
		}
		return result;
	}

	// 横向先算整数格差再加中心偏移，远端坐标不能先转成浮点数。
	private readonly record struct PylonArea(long X, Rectangle Homes, Rectangle Owners)
	{
		public bool Includes(GlobalTilePosition home, (long X, double Offset, double Y) center)
		{
			Int128 relative = (Int128)home.X - X;
			bool inside = relative >= Homes.Left && relative < Homes.Right && home.Y >= Homes.Top && home.Y < Homes.Bottom;
			if (inside)
			{
				double dx = (double)((Int128)center.X - home.X) + center.Offset;
				double dy = center.Y - home.Y;
				inside = dx * dx + dy * dy < PylonHomeDistance * PylonHomeDistance;
			}
			return inside;
		}
	}

	// 快照以左上角归块。中心偏移即使不足一格，也可能让左上角落到前一块。
	private Point TownNpcCenterPadding
	{
		get
		{
			if (!_townNpcCenterPadding.HasValue)
			{
				Point padding = default;
				foreach (NPC sample in ContentSamples.NpcsByNetId.Values)
				{
					if (!sample.isLikeATownNPC) continue;
					padding.X = Math.Max(padding.X, sample.width / 2);
					padding.Y = Math.Max(padding.Y, sample.height / 2);
				}
				_townNpcCenterPadding = new Point((padding.X + EntityTilePixels - 1) / EntityTilePixels,
					(padding.Y + EntityTilePixels - 1) / EntityTilePixels);
			}
			return _townNpcCenterPadding.Value;
		}
	}

	private bool CheckPylonHousing(On_TeleportPylonsSystem.orig_DoesPositionHaveEnoughNPCs orig, int necessaryNPCCount, Point16 centerPoint)
	{
		// 仅补原版局部扫描看不到的镇民，原版与其它模组仍负责同段计数和最终判定。
		if (necessaryNPCCount > 0 && _initialized && _window is ActiveWindow window && IsInfiniteWorld &&
			!Main.gameMenu && !WorldGen.gen && !WorldGen.generatingWorld && window.ContainsLocal(centerPoint.X, centerPoint.Y) &&
			window.TryGetLocalSegment(centerPoint.X, out int start, out int end))
		{
			int width = Main.buffScanAreaWidth;
			int height = Main.buffScanAreaHeight;
			Rectangle homes = new(-width / 2, centerPoint.Y - height / 2, width, height);
			Point padding = TownNpcCenterPadding;
			Rectangle owners = new(homes.Left - PylonHomeDistance - padding.X, homes.Top - PylonHomeDistance - padding.Y,
				width + 2 * PylonHomeDistance + padding.X, height + 2 * PylonHomeDistance + padding.Y);
			if (centerPoint.X + owners.Left < start || centerPoint.X + owners.Right > end)
			{
				PylonArea area = new(window.ToGlobalX(centerPoint.X), homes, owners);
				necessaryNPCCount -= CountUnprojectedResidents(area, (start, end));
				if (necessaryNPCCount > 0 && !UsesRemoteWindowState && _store is TwldChunkStore store)
					necessaryNPCCount -= CountStoredResidents(area, store);
				necessaryNPCCount = Math.Max(0, necessaryNPCCount);
			}
		}
		return orig(necessaryNPCCount, centerPoint);
	}

	private int CountUnprojectedResidents(PylonArea area, (int Start, int End) segment)
	{
		ActiveWindow window = _window!;
		int count = 0;
		for (int i = 0; i < Main.maxNPCs; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || !npc.isLikeATownNPC) continue;
			int x = (int)Math.Floor(npc.position.X / EntityTilePixels);
			if (!window.ContainsLocal(x, 0)) continue;

			GlobalTilePosition home;
			if (npc.homeless)
			{
				// 仅认出窗投影。刚退房时上一帧的住房真值可能还在，不能覆盖原版 homeless。
				if (npc.homeTileY != -1 || !npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome truth) ||
					!truth.TryGetTruth(out bool homeless, out long homeX, out int homeY) || homeless ||
					(uint)homeY >= window.Height || window.ContainsGlobal(homeX, homeY)) continue;
				home = new GlobalTilePosition(homeX, homeY);
			}
			else
			{
				// 不同段之间至少隔一个空列，原版无法按局部距离识别全局相邻的两段。
				if (x >= segment.Start && x < segment.End && npc.homeTileX >= segment.Start && npc.homeTileX < segment.End) continue;
				if (!window.ContainsLocal(npc.homeTileX, npc.homeTileY)) continue;
				home = new GlobalTilePosition(window.ToGlobalX(npc.homeTileX), npc.homeTileY);
			}
			Vector2 center = npc.Center / EntityTilePixels;
			if (area.Includes(home, (window.ToGlobalX(x), center.X - x, center.Y))) count++;
		}
		return count;
	}

	private int CountStoredResidents(PylonArea area, TwldChunkStore store)
	{
		ActiveWindow window = _window!;
		long left = long.CreateSaturating((Int128)area.X + area.Owners.Left);
		long right = long.CreateSaturating((Int128)area.X + area.Owners.Right - 1);
		ChunkCoord first = _geometry.GetChunkCoord(left, Math.Max(0, area.Owners.Top));
		ChunkCoord last = _geometry.GetChunkCoord(right, Math.Min(window.Height, area.Owners.Bottom) - 1);
		List<TwldChunkStore.TownNpcSnapshot> residents = new();
		long firstColumn = Math.Max(first.X, long.MinValue / _geometry.Width);
		long lastColumn = Math.Min(last.X, (long.MaxValue - (_geometry.Width - 1)) / _geometry.Width);
		for (long column = firstColumn; column <= lastColumn; column++)
		{
			// 入窗后只信任活体。旧快照可能已经搬家或死亡，不能拿名字或住址作身份键。
			if (window.ContainsGlobal(_geometry.GetChunkStartX(new ChunkCoord(column, 0)), 0)) continue;
			for (int row = first.Y; row <= last.Y; row++)
				store.CopyStoredTownNpcs(new ChunkCoord(column, row), residents);
		}

		int count = 0;
		foreach (TwldChunkStore.TownNpcSnapshot npc in residents)
		{
			// 与 RestoreNpc 一致：无效住房不会在回窗时恢复为有房状态。
			if (npc.Homeless || npc.Home.Y <= 0 || npc.Home.Y >= window.Height || npc.Position.Y < 0 || npc.Position.Y >= window.Height) continue;
			if (ResidentSample(npc) is not { isLikeATownNPC: true } sample) continue;
			double offset = ((double)npc.OffsetX + sample.width / 2) / EntityTilePixels;
			double y = npc.Position.Y + ((double)npc.OffsetY + sample.height / 2) / EntityTilePixels;
			if (area.Includes(npc.Home, (npc.Position.X, offset, y))) count++;
		}
		return count;
	}
}
