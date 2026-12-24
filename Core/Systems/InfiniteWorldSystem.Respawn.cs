using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

internal readonly record struct RespawnRequest(GlobalTilePosition? Bed, uint Started);
internal readonly record struct RespawnDestination(GlobalTilePosition Tile, bool IsBed, long Revision);

public sealed partial class InfiniteWorldSystem
{
	internal const int RespawnRetryTicks = 60;
	private const int SpawnSectionDiameter = 3;
	private const int WorldSpawnSearchUp = 30;
	private const int WorldSpawnSearchDown = 50;
	private const int WorldSpawnClearance = 3;
	private const int MinimumSpawnFloor = 10;

	private static int FindClearWorldSpawnFloor(int x, int y)
	{
		int floor = -1;
		int clearRows = 0;
		for (int row = Math.Min(y, Main.maxTilesY) - 1; row >= MinimumSpawnFloor - WorldSpawnClearance && clearRows < WorldSpawnClearance; row--)
		{
			bool clear = true;
			for (int column = x - 1; column <= x + 1 && clear; column++)
			{
				Tile tile = Main.tile[column, row];
				clear = tile.LiquidAmount == 0 && (!tile.HasUnactuatedTile || !Main.tileSolid[tile.TileType] || Main.tileSolidTop[tile.TileType]);
			}
			clearRows = clear ? clearRows + 1 : 0;
			if (clearRows == WorldSpawnClearance)
				floor = row + WorldSpawnClearance;
		}
		return floor;
	}

	internal bool TryGetPendingRespawnTarget(Player player, out long globalTileX)
	{
		RespawnDestination? destination = player.active && player.dead ? player.GetModPlayer<InfiniteWorldPlayer>().PreparedRespawn : null;
		globalTileX = destination?.Tile.X ?? 0L;
		return destination.HasValue;
	}

	// 出生区和床来自已存在的世界。活动列由 Main.tile 持有，离窗列由 FlushWindowChunks 保存。
	private bool EnsureSpawnArea(long x, bool preload)
	{
		long first = ChunkGeometry.FloorDiv(x - RespawnWindowPaddingTiles, _geometry.Width);
		long last = ChunkGeometry.FloorDiv(x + RespawnWindowPaddingTiles, _geometry.Width);
		bool resident = true;
		for (long column = first; column <= last; column++)
		{
			long start = _geometry.GetChunkStartX(new ChunkCoord(column, 0));
			if (!_window!.ContainsGlobal(start, 0))
				resident &= TryEnsureRecenterColumnsReady(column, 1, preload, out _);
		}
		return resident;
	}

	private GlobalTilePosition? PrepareWorldSpawn(Player player)
	{
		GlobalTilePosition? spawn = null;
		if (_hasWorldSpawn && _window != null && TryPrepareRespawnWindow(_worldSpawnGlobalX, player))
		{
			int x = _window.ToLocalX(_worldSpawnGlobalX);
			int y = _worldSpawnTileY;
			player.Spawn_GetPositionAtWorldSpawn(ref x, ref y);
			if (_window.TryGetLocalSegment(x, out int start, out int end) && x > start && x < end - 1
				&& y >= MinimumSpawnFloor && y < _window.Height && FindClearWorldSpawnFloor(x, y) == y)
				spawn = new GlobalTilePosition(_window.ToGlobalX(x), y);
			else if (ShouldLogLayoutWait(LayoutWait.Respawn, player.whoAmI))
				Mod.Logger.Warn($"No clear world spawn near {_worldSpawnGlobalX}, {_worldSpawnTileY} for player {player.whoAmI}.");
		}
		return spawn;
	}

	private RespawnDestination? PrepareHomeDestination(Player player, GlobalTilePosition? requestedBed)
	{
		RespawnDestination? destination = null;
		bool waitingForBed = false;
		if (requestedBed is GlobalTilePosition bed && bed.Y >= MinimumSpawnFloor && bed.Y < _window!.Height - 1
			&& bed.X >= long.MinValue + _window.Width && bed.X <= long.MaxValue - _window.Width
			&& (_window.ContainsGlobal(bed.X, bed.Y) || _store?.Exists(_geometry.GetChunkCoord(bed.X, bed.Y)) == true)
			&& (Main.netMode != NetmodeID.Server || !player.dead || EnsureSpawnArea(bed.X, preload: false)))
		{
			// 预热期间还无法验证床，不能在同一次请求中改为预热世界出生点。
			waitingForBed = !TryPrepareRespawnWindow(bed.X, player);
			if (!waitingForBed && Player.CheckSpawn(_window.ToLocalX(bed.X), bed.Y))
				destination = new RespawnDestination(bed, true, _layoutRevision);
		}
		if (!waitingForBed && !destination.HasValue)
		{
			// 床失效后只切换一次目标，防止在两个窗口之间来回切换。
			if (player.dead && player.GetModPlayer<InfiniteWorldPlayer>() is { PendingRespawn: RespawnRequest pending } peer)
				peer.PendingRespawn = pending with { Bed = null };
			if (PrepareWorldSpawn(player) is GlobalTilePosition spawn)
				destination = new RespawnDestination(spawn, false, _layoutRevision);
		}
		return destination;
	}

	internal void PrepareNetworkRespawn(Player player, GlobalTilePosition? requestedBed)
	{
		// 收包只登记意图。换列和图格校验必须在世界更新线程与入场、平移共用同一个提交点。
		RemoteClient client = Netplay.Clients[player.whoAmI];
		if (IsInfiniteWorld && player.active && player.dead && player.difficulty != PlayerDifficultyID.Hardcore &&
			client.State == PlayingState && client.IsConnected() && !client.PendingTermination)
		{
			InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
			// 连接按序传输；新请求意味着客户端已放弃旧落点，不再发送对应的原版复活包。
			peer.PreparedRespawn = null;
			peer.PendingRespawn ??= new RespawnRequest(requestedBed, Main.GameUpdateCount);
			_preloadCountdown = 0;
		}
		else
		{
			ModPacket reply = Mod.GetPacket();
			reply.Write((byte)InfiniteWorldPacketType.RespawnPrepared);
			reply.Write(false);
			reply.Send(player.whoAmI);
		}
	}

	private void AdvanceServerRespawn(InfiniteWorldPlayer peer)
	{
		Player player = peer.Player;
		RemoteClient client = Netplay.Clients[player.whoAmI];
		if (!_pendingLayoutSections && _initialized && _hasWorldSpawn && peer.PendingRespawn is RespawnRequest request &&
			client.State == PlayingState && !client.PendingTermination && client.IsConnected())
		{
			RespawnDestination? destination = PrepareHomeDestination(player, request.Bed);
			if (destination is RespawnDestination ready)
			{
				peer.PendingRespawn = null;
				peer.PreparedRespawn = ready;
				if (!_pendingLayoutSections)
					PublishRespawn(peer);
			}
			else if (unchecked(Main.GameUpdateCount - request.Started) >= DiagnosticIntervalTicks)
			{
				Mod.Logger.Warn($"Player {player.whoAmI} waiting for respawn at global X {request.Bed?.X ?? _worldSpawnGlobalX}, layout {_layoutRevision}, handoff {peer.Handoff.Phase}, generation failures {_failedGeneration.Count}.");
				peer.PendingRespawn = peer.PendingRespawn!.Value with { Started = Main.GameUpdateCount };
			}
		}
	}

	private void PublishRespawn(InfiniteWorldPlayer peer)
	{
		RespawnDestination spawn = peer.PreparedRespawn!.Value with { Revision = _layoutRevision };
		peer.PreparedRespawn = spawn;
		int slot = peer.Player.whoAmI;
		int x = _window!.ToLocalX(spawn.Tile.X);
		int y = spawn.Tile.Y;
		RemoteClient.CheckSection(slot, new Vector2(x * EntityTilePixels, y * EntityTilePixels));
		ModPacket reply = Mod.GetPacket();
		reply.Write((byte)InfiniteWorldPacketType.RespawnPrepared);
		reply.Write(true);
		reply.Write(spawn.Tile.X);
		reply.Write(spawn.Tile.Y);
		reply.Write(spawn.IsBed);
		reply.Write(spawn.Revision);
		reply.Send(slot);
	}

	private bool AreSpawnSectionsLoaded(int x, int y)
	{
		int column = Netplay.GetSectionX(x);
		int row = Netplay.GetSectionY(y);
		int top = Math.Max(0, row - 1) * _geometry.Height;
		int bottom = Math.Min(Main.maxTilesY, (row + 2) * _geometry.Height) - 1;
		bool loaded = Main.sectionManager != null;
		for (int slot = Math.Max(0, column - 1); slot <= Math.Min(column + 1, _window!.Columns.Length - 1) && loaded; slot++)
		{
			int left = slot * _geometry.Width;
			int right = left + _geometry.Width - 1;
			loaded = !_window.Columns[slot].HasValue || Main.sectionManager.TilesLoaded(left, top, right, bottom);
		}
		return loaded;
	}

	internal void RequestRespawn(InfiniteWorldPlayer peer, bool useBed)
	{
		uint now = Main.GameUpdateCount;
		GlobalTilePosition? bed = useBed && peer.TryGetInfiniteBedSpawn(out long globalX, out int tileY)
			? new GlobalTilePosition(globalX, tileY) : null;
		ModPacket packet = Mod.GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.PrepareRespawn);
		packet.Write(bed.HasValue);
		if (bed is GlobalTilePosition target)
		{
			packet.Write(target.X);
			packet.Write(target.Y);
		}
		peer.PendingRespawn = new RespawnRequest(bed, now);
		peer.PreparedRespawn = null;
		packet.Send();
	}

	// 原版在发送前就置位。按已发布落点的相对位置补缺，不重选目标，也不清空整圈已发标记。
	internal void SyncRespawnSections(InfiniteWorldPlayer peer, (long Revision, ushort Mask) request)
	{
		bool server = Main.netMode == NetmodeID.Server;
		if (!IsInfiniteWorld || !peer.Player.active || !peer.Player.dead || _window == null ||
			(peer.LastRespawnSectionRequest is uint previous && unchecked(Main.GameUpdateCount - previous) < RespawnRetryTicks) ||
			request.Revision != (server ? _layoutRevision : _receivedLayoutRevision) ||
			peer.PreparedRespawn is not RespawnDestination spawn || spawn.Revision != request.Revision ||
			!_window.ContainsGlobal(spawn.Tile.X, spawn.Tile.Y))
			return;

		peer.LastRespawnSectionRequest = Main.GameUpdateCount;
		int slot = peer.Player.whoAmI;
		int left = Netplay.GetSectionX(_window.ToLocalX(spawn.Tile.X)) - 1;
		int top = Netplay.GetSectionY(spawn.Tile.Y) - 1;
		ushort missing = 0;
		for (int bit = 0; bit < SpawnSectionDiameter * SpawnSectionDiameter; bit++)
		{
			int x = left + bit % SpawnSectionDiameter;
			int y = top + bit / SpawnSectionDiameter;
			if ((uint)x >= Main.maxSectionsX || (uint)y >= Main.maxSectionsY || !_window.Columns[x].HasValue)
				continue;
			if (server && (request.Mask & (1 << bit)) != 0)
			{
				Netplay.Clients[slot].TileSections[x, y] = false;
				NetMessage.SendSection(slot, x, y);
			}
			else if (!server && Main.sectionManager?.SectionLoaded(x, y) == false)
				missing |= (ushort)(1 << bit);
		}
		if (missing != 0)
		{
			ModPacket packet = Mod.GetPacket();
			packet.Write((byte)InfiniteWorldPacketType.RespawnSections);
			packet.Write(request.Revision);
			packet.Write(missing);
			packet.Send();
		}
	}

	internal bool CanReviveClient(InfiniteWorldPlayer peer)
	{
		bool ready = false;
		if (peer.PreparedRespawn is RespawnDestination spawn && _window != null &&
			_receivedLayoutRevision == spawn.Revision && _window.ContainsGlobal(spawn.Tile.X, spawn.Tile.Y))
		{
			int x = _window.ToLocalX(spawn.Tile.X);
			int y = spawn.Tile.Y;
			bool loaded = spawn.IsBed ? AreSpawnSectionsLoaded(x, y) :
				Main.sectionManager?.TilesLoaded(x - 1, y - WorldSpawnClearance, x + 1, y) == true;
			if (loaded)
			{
				// 世界出生点的净空由发布落点的服务端判定；客户端只校验原版 Spawn 会再次校验的床。
				ready = !spawn.IsBed || Player.CheckSpawn(x, y);
				if (!ready)
					RequestRespawn(peer, useBed: false);
			}
			else
				SyncRespawnSections(peer, (spawn.Revision, 0));
		}
		else if (!peer.PendingRespawn.HasValue && !peer.PreparedRespawn.HasValue)
			RequestRespawn(peer, useBed: true);
		return ready;
	}
}
