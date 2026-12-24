using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	internal const int JoiningState = 3;
	internal const int PlayingState = 10;

	private void PrepareServerJoinSpawn(Player player)
	{
		// MessageBuffer 在状态 3 直接把客户端的局部 SpawnX/Y 交给 Spawn，此时还不能移窗。
		if (Main.netMode == NetmodeID.Server && Netplay.Clients[player.whoAmI].State == JoiningState && _window != null)
		{
			int x = Main.spawnTileX;
			int y = Main.spawnTileY;
			if (!_window.TryGetLocalSegment(x, out int start, out int end) || x <= start || x >= end - 1)
			{
				int slot = 0;
				while (!_window.Columns[slot].HasValue)
					slot++;
				x = slot * _window.ChunkWidth + _window.ChunkWidth / 2;
			}
			y = Math.Clamp(y, MinimumSpawnFloor, _window.Height - 1);
			int floor = FindClearWorldSpawnFloor(x, y);
			player.SpawnX = x;
			player.SpawnY = floor >= 0 ? floor : y;
		}
	}

	private readonly List<(InfiniteWorldPlayer Peer, GlobalRange Range)> _joinRequests = new();
	private readonly HashSet<ChunkCoord> _joinChunks = new();

	private GlobalRange GetJoinRange(InfiniteWorldPlayer peer)
	{
		InfiniteWorldPlayerSyncState target = peer.JoinTarget.GetValueOrDefault();
		GlobalRange range = new(_worldSpawnGlobalX - RespawnWindowPaddingTiles, _worldSpawnGlobalX + RespawnWindowPaddingTiles);
		if (target.HasPosition)
		{
			long left = (long)Math.Floor(target.GlobalPixelX / 16d);
			long right = (long)Math.Ceiling((target.GlobalPixelX + peer.Player.width) / 16d) - 1;
			range = new GlobalRange(left, Math.Max(left, right));
		}
		return range;
	}

	private void AdvanceServerPlacements()
	{
		_joinRequests.Clear();
		_joinChunks.Clear();
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (!player.active)
				continue;
			InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
			if (player.dead)
			{
				if (peer.PendingRespawn.HasValue)
					AdvanceServerRespawn(peer);
				continue;
			}
			RemoteClient client = Netplay.Clients[i];
			if (peer.AwaitingRestoreAck && !peer.JoinPlaced && peer.JoinTarget.HasValue &&
				client.State == PlayingState && !client.PendingTermination && client.IsConnected())
				_joinRequests.Add((peer, GetJoinRange(peer)));
		}

		if (_joinRequests.Count > 0 && !_pendingLayoutSections)
		{
			// 一轮只准备一份共享布局。已经被移动或传送带入窗口的目标不必等待其他远区。
			PrepareJoinLayout();
			foreach ((InfiniteWorldPlayer peer, GlobalRange range) in _joinRequests)
			{
				if (!_window!.ContainsGlobalRange(range.LeftInclusive, range.RightInclusive))
					continue;
				(bool placed, long revision, InfiniteWorldPlayerSyncState actual) = RestoreServerJoin(peer, peer.JoinTarget.GetValueOrDefault());
				if (placed)
					InfiniteWorldNet.SendRestoreResult(peer, (revision, actual, true));
			}
		}
	}

	private void PrepareJoinLayout()
	{
		ActiveWindow window = _window!;
		_joinRequests.Sort(static (a, b) =>
		{
			int age = (Main.GameUpdateCount - b.Peer.JoinStarted).CompareTo(Main.GameUpdateCount - a.Peer.JoinStarted);
			return age != 0 ? age : a.Peer.Player.whoAmI.CompareTo(b.Peer.Player.whoAmI);
		});
		Player? relocating = _joinRequests.Count == 1 ? _joinRequests[0].Peer.Player : null;
		List<GlobalRange> required = new();
		CollectOccupiedRanges(required, relocating);
		SharedWindowLayoutPlanner.Capacity capacity = new(window);
		bool fits = true;
		foreach (GlobalRange occupied in required)
			fits &= capacity.TryReserve(occupied);

		long? center = null;
		foreach ((InfiniteWorldPlayer peer, GlobalRange range) in _joinRequests)
		{
			if (!fits || !capacity.TryReserve(range))
				continue;
			required.Add(range);
			if (!window.ContainsGlobalRange(range.LeftInclusive, range.RightInclusive))
				center ??= range.LeftInclusive;
		}
		if (center is long x)
		{
			GlobalRange preferred = _geometry.GetPreloadColumns(x, window.Width);
			ActiveWindow? next = new SharedWindowLayoutPlanner(window).Plan(required, preferred);
			if (next != null && CanApplySharedLayout(next, relocating) && CollectJoinChunks(next))
				ExecuteChunkAlignedWindowMove(next, relocating);
		}
	}

	private bool CollectJoinChunks(ActiveWindow next)
	{
		int rows = ChunkGeometry.FloorDiv(next.Height - 1, _geometry.Height) + 1;
		bool ready = true;
		foreach (long? column in next.Columns)
		{
			if (column is not long entering || _window!.ContainsGlobal(_geometry.GetChunkStartX(new ChunkCoord(entering, 0)), 0))
				continue;
			for (int row = 0; row < rows; row++)
			{
				ChunkCoord coord = new(entering, row);
				if (IsChunkGenerated(coord))
					continue;
				ready = false;
				if (!_store!.Exists(coord))
					_joinChunks.Add(coord);
			}
		}
		return ready;
	}

	internal (bool Placed, long Revision, InfiniteWorldPlayerSyncState Position) RestoreServerJoin(InfiniteWorldPlayer joining, InfiniteWorldPlayerSyncState requested)
	{
		Player player = joining.Player;
		InfiniteWorldPlayerSyncState actual = default;
		if (Main.netMode == NetmodeID.Server && IsInfiniteWorld && _initialized && _window != null && joining.AwaitingRestoreAck
			&& player.active && !player.dead && Netplay.Clients[player.whoAmI].State == PlayingState)
		{
			// 同一次入场只接受一个目标。回复延迟时重发当前真值，不再执行传送。
			joining.JoinTarget ??= requested.HasPosition && double.IsFinite(requested.GlobalPixelX) && float.IsFinite(requested.PixelY)
				&& requested.GlobalPixelX / 16d > long.MinValue && (requested.GlobalPixelX + player.width) / 16d < long.MaxValue
				? requested : default(InfiniteWorldPlayerSyncState);
			InfiniteWorldPlayerSyncState target = joining.JoinTarget.Value;
			GlobalRange range = GetJoinRange(joining);
			bool covered = _window.ContainsGlobalRange(range.LeftInclusive, range.RightInclusive);
			if (!joining.JoinPlaced && covered && !target.HasPosition && PrepareWorldSpawn(player) is GlobalTilePosition spawn)
				target = new(true, spawn.X * 16d + 8 - player.width / 2, spawn.Y * 16 - player.height);
			if (!joining.JoinPlaced && covered && target.HasPosition)
			{
				joining.JoinPlaced = TryRestorePlayerPosition(player, target.GlobalPixelX, target.PixelY);
				if (joining.JoinPlaced)
					joining.JoinStarted = Main.GameUpdateCount;
			}
			if (joining.JoinPlaced && TryCapturePlayerPosition(player, out double globalX, out float y))
				actual = new(true, globalX, y);
		}
		return (actual.HasPosition, _layoutRevision, actual);
	}

	internal bool TryApplyJoinResult(InfiniteWorldPlayer joining, (InfiniteWorldPlayerSyncState Position, long Revision) result)
	{
		Player player = joining.Player;
		double globalX = result.Position.GlobalPixelX;
		float y = result.Position.PixelY;
		bool applied = false;
		if (UsesRemoteWindowState && _initialized && _window != null && _receivedLayoutRevision >= result.Revision
			&& double.IsFinite(globalX) && float.IsFinite(y) && y >= 0 && y <= _window.Height * 16f - player.height)
		{
			long left = (long)Math.Floor(globalX / 16d);
			long right = (long)Math.Ceiling((globalX + player.width) / 16d) - 1;
			// CheckSection 以 Player.Center 为中心，跨 section 站立时左上角可能属于另一列或行。
			long center = (long)Math.Floor((globalX + player.width / 2) / 16d);
			int row = (int)((y + player.height / 2) / 16f);
			if (_window.ContainsGlobalRange(left, right) && _window.ContainsGlobal(center, row)
				&& AreSpawnSectionsLoaded(_window.ToLocalX(center), row))
				applied = TryRestorePlayerPosition(player, globalX, y);
		}
		return applied;
	}
}
