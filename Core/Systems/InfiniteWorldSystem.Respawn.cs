using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

internal readonly record struct RespawnDestination(GlobalTilePosition Tile, bool IsBed, long Revision);

public sealed partial class InfiniteWorldSystem
{
	internal const int RespawnRetryTicks = 60;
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
			else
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
			&& (_window.ContainsGlobal(bed.X, bed.Y) || _store?.Exists(_geometry.GetChunkCoord(bed.X, bed.Y)) == true))
		{
			// 预热期间还无法验证床，不能在同一次请求中改为预热世界出生点。
			waitingForBed = !TryPrepareRespawnWindow(bed.X, player);
			if (!waitingForBed && Player.CheckSpawn(_window.ToLocalX(bed.X), bed.Y))
				destination = new RespawnDestination(bed, true, _layoutRevision);
		}
		if (!waitingForBed && !destination.HasValue && PrepareWorldSpawn(player) is GlobalTilePosition spawn)
			destination = new RespawnDestination(spawn, false, _layoutRevision);
		return destination;
	}

	internal void PrepareNetworkRespawn(Player player, GlobalTilePosition? requestedBed)
	{
		RespawnDestination? destination = null;
		if (IsInfiniteWorld && _initialized && _window != null && _hasWorldSpawn && player.active && player.dead
			&& Netplay.Clients[player.whoAmI].State == PlayingState && Netplay.Clients[player.whoAmI].IsConnected())
		{
			InfiniteWorldPlayer infinitePlayer = player.GetModPlayer<InfiniteWorldPlayer>();
			infinitePlayer.PreparedRespawn = null;
			destination = PrepareHomeDestination(player, requestedBed);
			if (destination is RespawnDestination ready)
				RemoteClient.CheckSection(player.whoAmI, new Vector2(_window.ToLocalX(ready.Tile.X) * 16, ready.Tile.Y * 16));
			infinitePlayer.PreparedRespawn = destination;
		}

		ModPacket reply = Mod.GetPacket();
		reply.Write((byte)InfiniteWorldPacketType.RespawnPrepared);
		reply.Write(destination.HasValue);
		if (destination is RespawnDestination prepared)
		{
			reply.Write(prepared.Tile.X);
			reply.Write(prepared.Tile.Y);
			reply.Write(prepared.IsBed);
			reply.Write(prepared.Revision);
		}
		reply.Send(player.whoAmI);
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

	private bool IsClientRespawnReady(InfiniteWorldPlayer player)
	{
		bool ready = false;
		bool retryWithoutBed = false;
		if (player.PreparedRespawn is RespawnDestination prepared && _window != null && _receivedLayoutRevision == prepared.Revision
			&& _window.ContainsGlobal(prepared.Tile.X, prepared.Tile.Y))
		{
			int x = _window.ToLocalX(prepared.Tile.X);
			int y = prepared.Tile.Y;
			if (AreSpawnSectionsLoaded(x, y))
			{
				ready = prepared.IsBed ? Player.CheckSpawn(x, y) : FindClearWorldSpawnFloor(x, y) == y;
				retryWithoutBed = prepared.IsBed && !ready;
			}
		}

		if (!ready && (retryWithoutBed || Main.GameUpdateCount >= player.NextRespawnRequest))
		{
			ModPacket request = Mod.GetPacket();
			request.Write((byte)InfiniteWorldPacketType.PrepareRespawn);
			bool hasBed = player.TryGetInfiniteBedSpawn(out long globalX, out int tileY) && !retryWithoutBed;
			request.Write(hasBed);
			if (hasBed)
			{
				request.Write(globalX);
				request.Write(tileY);
			}
			player.PreparedRespawn = null;
			player.AwaitingRespawn = true;
			player.NextRespawnRequest = Main.GameUpdateCount + RespawnRetryTicks;
			request.Send();
		}
		return ready;
	}
}
