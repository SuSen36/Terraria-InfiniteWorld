#nullable enable annotations

using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private readonly record struct RandomTeleport(Player Player, GlobalRange Target, uint Started);
	private readonly List<RandomTeleport> _randomTeleports = new();

	// 等宽全球列不按历史窗口重复计权。只淘汰未生成完的列，不为落点触发预取。
	private GlobalRange? PickTeleportColumn(TwldChunkStore store)
	{
		ActiveWindow window = _window!;
		List<long> columns = store.GetGeneratedColumnCandidates(window);
		int width = _geometry.Width;
		GlobalRange? target = null;
		for (int count = columns.Count; count > 0; count--)
		{
			int index = Main.rand.Next(count);
			long column = columns[index];
			columns[index] = columns[count - 1];
			if (column < long.MinValue / width || column > (long.MaxValue - (width - 1)) / width) continue;
			long left = _geometry.GetChunkStartX(new ChunkCoord(column, 0));
			if (!window.ContainsGlobal(left, 0) && !TryEnsureRecenterColumnsReady(column, 1, generateMissing: false, out _)) continue;
			target = new GlobalRange(left, left + (width - 1));
			break;
		}
		return target;
	}

	private void StartRandomTeleport(Player player)
	{
		bool valid = !UsesRemoteWindowState && IsInfiniteWorld && CanOverridePlayerTeleport(player) &&
			(uint)player.whoAmI < Main.maxPlayers && Main.player[player.whoAmI] == player;
		if (valid && Main.netMode == NetmodeID.Server)
			valid = Netplay.Clients[player.whoAmI] is { State: PlayingState, PendingTermination: false };
		foreach (RandomTeleport pending in _randomTeleports)
			if (pending.Player == player) valid = false;

		if (valid && _store is TwldChunkStore store && PickTeleportColumn(store) is GlobalRange target)
		{
			RandomTeleport trip = new(player, target, Main.GameUpdateCount);
			if (!TryCompleteRandomTeleport(trip)) _randomTeleports.Add(trip);
		}
		else if (valid) TeleportPlayer(player, player.position, TeleportationStyleID.TeleportationPotion, true);
	}

	private void AdvanceRandomTeleports()
	{
		for (int i = _randomTeleports.Count - 1; i >= 0; i--)
		{
			RandomTeleport trip = _randomTeleports[i];
			Player player = trip.Player;
			if (!CanOverridePlayerTeleport(player) || Main.player[player.whoAmI] != player ||
				Main.netMode == NetmodeID.Server && (Netplay.Clients[player.whoAmI].State != PlayingState || Netplay.Clients[player.whoAmI].PendingTermination))
			{
				_randomTeleports.RemoveAt(i);
				continue;
			}
			if (TryCompleteRandomTeleport(trip)) _randomTeleports.RemoveAt(i);
		}
	}

	private bool TryCompleteRandomTeleport(RandomTeleport trip)
	{
		Player player = trip.Player;
		GlobalRange target = trip.Target;
		uint elapsed = unchecked(Main.GameUpdateCount - trip.Started);
		bool finished = elapsed >= LayoutTimeoutTicks;
		bool found = false;
		Vector2 landing = default;
		InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
		if (!finished && !_pendingLayoutSections && !peer.AwaitingRestoreAck && !peer.Handoff.Published && _hardmodeWindow == null)
		{
			if (!_window!.ContainsGlobalRange(target.LeftInclusive, target.RightInclusive) && elapsed % TravelRetryTicks == 0)
			{
				// 选点失败时玩家必须仍在原地，规划时同时保留出发地和目的地。
				ActiveWindow? next = PlanSharedWindow(target, (null, ResidentOnly: true));
				if (next == null) finished = true;
				else ExecuteChunkAlignedWindowMove(next);
			}
			ActiveWindow window = _window!;
			if (!finished && !_pendingLayoutSections && peer.Handoff.Phase == LayoutPhase.Active &&
				window.ContainsGlobalRange(target.LeftInclusive, target.RightInclusive))
			{
				finished = true;
				int left = window.ToLocalX(target.LeftInclusive);
				window.TryGetLocalSegment(left, out int start, out int end);
				// 原版留100格；单列片段两侧都留100格会把整个候选列裁空。
				int margin = Math.Min(100, (end - start) / 4);
				int right = Math.Min(left + _geometry.Width, end - margin);
				left = Math.Max(left, start + margin);
				landing = player.CheckForGoodTeleportationSpot(ref found, left, right - left, 100, Main.UnderworldLayer,
					new Player.RandomTeleportationAttemptSettings
					{
						avoidLava = true,
						avoidHurtTiles = true,
						maximumFallDistanceFromOrignalPoint = 100,
						attemptsBeforeGivingUp = 1000
					});
			}
		}
		if (finished && !peer.Handoff.Suspended && !peer.AwaitingRestoreAck && !_pendingLayoutSections)
			TeleportPlayer(player, found ? landing : player.position, TeleportationStyleID.TeleportationPotion, !found);
		return finished;
	}
}
