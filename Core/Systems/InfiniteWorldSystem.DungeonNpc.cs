using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private readonly HashSet<GlobalTilePosition> _visitedDungeonEntrances = new();
	private readonly List<GlobalTilePosition> _visibleDungeonEntrances = new();
	private ActiveWindow? _dungeonNpcEntranceWindow;

	private readonly record struct DungeonOldManSlot(int Index, int Rank, bool HasHome, bool Relocate);

	private Point? GetDungeonOldManHome(NPC npc)
	{
		Point? point = null;
		if (!IsInfiniteWorld)
			point = new Point(Main.dungeonX, Main.dungeonY);
		else if (_window is ActiveWindow window && window == _dungeonNpcEntranceWindow)
		{
			(int index, _) = FindDungeonOldManEntrance(npc, window);
			if (index >= 0)
			{
				GlobalTilePosition entrance = _visibleDungeonEntrances[index];
				point = new Point(window.ToLocalX(entrance.X), entrance.Y);
				// 原版同步 NPCHome 时会读取全局家坐标。
				if (npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome home))
					home.SetTruth(false, entrance.X, entrance.Y);
			}
		}
		return point;
	}

	private (int Index, bool InArea) FindDungeonOldManEntrance(NPC npc, ActiveWindow window)
	{
		GlobalTilePosition? home = null;
		if (npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome global) && global.TryGetTruth(out bool homeless, out long homeX, out int homeY) && !homeless)
			home = new GlobalTilePosition(homeX, homeY);
		else if (!npc.homeless && window.ContainsLocal(npc.homeTileX, npc.homeTileY))
			home = new GlobalTilePosition(window.ToGlobalX(npc.homeTileX), npc.homeTileY);

		int tileX = (int)MathF.Floor(npc.Center.X / 16f);
		bool positionMapped = window.TryGetLocalSegment(tileX, out int start, out int end);
		long region = positionMapped ? ChunkGeometry.FloorDiv(window.ToGlobalX(tileX), Main.maxTilesX) : 0;
		int homeIndex = -1;
		int positionIndex = -1;
		for (int i = 0; i < _visibleDungeonEntrances.Count; i++)
		{
			GlobalTilePosition entrance = _visibleDungeonEntrances[i];
			if (home == entrance)
				homeIndex = i;
			int entranceX = window.ToLocalX(entrance.X);
			if (positionMapped && entranceX >= start && entranceX < end && ChunkGeometry.FloorDiv(entrance.X, Main.maxTilesX) == region)
				positionIndex = i;
		}
		// 旧 AI 可能把另一个区的老人错误地登记到默认入口。
		return positionIndex >= 0 ? (positionIndex, true) : (homeIndex, false);
	}

	private void ReconcileDungeonOldMan()
	{
		if (IsInfiniteWorld && _window is ActiveWindow window && Main.netMode != NetmodeID.MultiplayerClient && !NPC.downedBoss3)
			RefreshDungeonOldMen(window, reconcile: true);
	}

	private void RefreshDungeonOldMen(ActiveWindow window, bool reconcile)
	{
		CollectVisibleDungeonEntrances(_visibleDungeonEntrances);
		_dungeonNpcEntranceWindow = window;
		DungeonOldManSlot?[] occupants = new DungeonOldManSlot?[_visibleDungeonEntrances.Count];
		float wanderRange = Math.Max(NPC.sWidth / 2 + NPC.safeRangeX, NPC.sHeight / 2 + NPC.safeRangeY);
		for (int i = 0; i < Main.maxNPCs; i++)
		{
			NPC npc = Main.npc[i];
			if (npc == null || !npc.active || npc.type != NPCID.OldMan)
				continue;

			(int index, bool inArea) = FindDungeonOldManEntrance(npc, window);
			if (index < 0)
			{
				if (reconcile)
					RemoveIdleOldMan(i);
				continue;
			}

			GlobalTilePosition entrance = _visibleDungeonEntrances[index];
			int localX = window.ToLocalX(entrance.X);
			bool hasHome = !npc.homeless && npc.homeTileX == localX && npc.homeTileY == entrance.Y;
			Vector2 feet = new(localX * 16 + 8, entrance.Y * 16);
			bool relocate = !inArea || (!hasHome && Vector2.DistanceSquared(npc.Center, feet) > wanderRange * wanderRange);
			int rank = npc.ai[3] == 1f ? 3 : relocate ? 0 : hasHome ? 2 : 1;
			DungeonOldManSlot? previous = occupants[index];
			if (previous is null || rank > previous.Value.Rank)
				occupants[index] = new DungeonOldManSlot(i, rank, hasHome, relocate);

			if (reconcile && previous is DungeonOldManSlot duplicate)
				RemoveIdleOldMan(rank > duplicate.Rank ? duplicate.Index : i);
		}

		bool canSpawn = _visibleDungeonEntrances.Count > 0 && !NPC.AnyNPCs(NPCID.SkeletronHead);
		for (int i = 0; i < _visibleDungeonEntrances.Count; i++)
		{
			GlobalTilePosition entrance = _visibleDungeonEntrances[i];
			if (occupants[i] is DungeonOldManSlot occupant)
			{
				_visitedDungeonEntrances.Add(entrance);
				if (reconcile && occupant.Rank != 3 && (!occupant.HasHome || occupant.Relocate))
				{
					if (occupant.Relocate)
					{
						NPC npc = Main.npc[occupant.Index];
						MarkDungeonOldManPositionDirty(npc);
						npc.position = new Vector2(window.ToLocalX(entrance.X) * 16 + 8 - npc.width / 2, entrance.Y * 16 - npc.height);
						npc.oldPosition = npc.position;
						npc.velocity = Vector2.Zero;
					}
					SetDungeonOldManHome(occupant.Index, entrance);
				}
			}
			else if (canSpawn && (!reconcile || !_visitedDungeonEntrances.Contains(entrance)))
			{
				int slot = NPC.NewNPC(Entity.GetSource_TownSpawn(), window.ToLocalX(entrance.X) * 16 + 8, entrance.Y * 16, NPCID.OldMan);
				if (slot < Main.maxNPCs)
				{
					_visitedDungeonEntrances.Add(entrance);
					SetDungeonOldManHome(slot, entrance);
				}
			}
		}
	}

	private void RemoveIdleOldMan(int slot)
	{
		NPC npc = Main.npc[slot];
		if (npc.ai[3] != 1f)
		{
			MarkDungeonOldManPositionDirty(npc);
			npc.active = false;
			if (Main.netMode == NetmodeID.Server)
				NetMessage.SendData(MessageID.SyncNPC, number: slot);
		}
	}

	private void MarkDungeonOldManPositionDirty(NPC npc)
	{
		// 持久化按 NPC 左上角归属区块，迁移还要清理原区块内的旧记录。
		int tileX = (int)(npc.position.X / 16f);
		int tileY = (int)(npc.position.Y / 16f);
		if (_window is ActiveWindow window && window.ContainsLocal(tileX, tileY))
		{
			ChunkCoord chunk = _geometry.GetChunkCoord(window.ToGlobalX(tileX), tileY);
			_dirtyChunks.MarkDirty(chunk);
		}
	}

	private void SetDungeonOldManHome(int slot, GlobalTilePosition entrance)
	{
		NPC npc = Main.npc[slot];
		npc.homeless = false;
		npc.homeTileX = _window!.ToLocalX(entrance.X);
		npc.homeTileY = entrance.Y;
		MarkDungeonOldManPositionDirty(npc);
		npc.netUpdate = true;
		if (npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome home))
		{
			home.SetTruth(false, entrance.X, entrance.Y);
			if (Main.netMode == NetmodeID.Server)
			{
				// SyncNPC 不传家坐标。布局发给客户端后再发送全局 home。
				Main.QueueMainThreadAction(() =>
				{
					if (Main.netMode == NetmodeID.Server && npc.active && npc.type == NPCID.OldMan && Main.npc[slot] == npc &&
						npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome currentHome) && currentHome == home &&
						currentHome.TryGetTruth(out bool homeless, out long x, out int y) && !homeless)
					{
						NetMessage.SendData(MessageID.SyncNPC, number: slot);
						InfiniteWorldNet.SendTownNpcHomeTruth(slot, false, x, y);
					}
				});
			}
		}
	}

	private int FindDungeonSkeletronSummoner(int target)
	{
		int selected = -1;
		if (IsInfiniteWorld && !NPC.downedBoss3 && Main.netMode != NetmodeID.MultiplayerClient && (uint)target < Main.maxPlayers && Main.player[target] is Player player)
		{
			float nearest = float.PositiveInfinity;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (npc == null || !npc.active || npc.type != NPCID.OldMan)
					continue;
				if (i == player.talkNPC)
				{
					selected = i;
					break;
				}
				float distance = Vector2.DistanceSquared(npc.Center, player.Center);
				if (distance < nearest)
				{
					selected = i;
					nearest = distance;
				}
			}
		}
		return selected;
	}
}
