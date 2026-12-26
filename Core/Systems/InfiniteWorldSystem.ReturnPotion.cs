using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private sealed record PotionRequest(uint Id, bool Returning, ReturnPoint Origin, Action Perform)
	{
		internal long? DepartureLeft { get; init; }
		internal long? StartX { get; init; }
		internal readonly long Started = Stopwatch.GetTimestamp();
		internal ulong RetryAt;
		internal ReturnPoint? ConfirmedOrigin;
		internal RespawnDestination? Ready;
	}

	private PotionRequest? _potionRequest;
	private (uint Id, long Started)? _potionLighting;
	private PotionRequest? _drinkingAt;
	private RespawnDestination? _potionSpawn;

	private void AdvanceReturnPotion(Player player)
	{
		PotionRequest request = _potionRequest!;
		InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
		bool ready = false;
		if (!CanOverridePlayerTeleport(player) || Main.GameUpdateCount - request.Id >= LayoutTimeoutTicks)
		{
			_potionRequest = null;
			Mod.Logger.Warn("Cancelled return potion while waiting for the destination window.");
		}
		else if (UsesRemoteWindowState)
		{
			if (request.Ready is RespawnDestination target && target.Revision == _receivedLayoutRevision && _outgoingLayout == null
				&& _window!.ContainsGlobal(target.Tile.X, target.Tile.Y))
				ready = AreSpawnSectionsLoaded(_window.ToLocalX(target.Tile.X), target.Tile.Y);
			// Prepared阶段仍要重试，服务端才能在布局确认后提交移窗。
			if (!ready && Main.GameUpdateCount >= request.RetryAt)
				SendPotionRequest(peer, request);
		}
		else if (_hardmodeWindow == null)
		{
			// 先确定有效床或安全出生点。移窗失败时保留原请求，不能让Spawn在错误的窗口继续落地。
			if (request.Returning)
			{
				// 原点是已访问过的位置。按出发时的列范围返回，避免重新居中引入未探索列。
				long x = request.Origin.X;
				if (Main.netMode == NetmodeID.SinglePlayer && peer.Portal?.DepartureLeft is long left && _window is { } current &&
					!current.ContainsGlobalRange(x - RespawnWindowPaddingTiles, x + RespawnWindowPaddingTiles))
				{
					ActiveWindow departure = CreateActiveWindow(left, current.Width, current.Height);
					ready = departure.ContainsGlobalRange(x - RespawnWindowPaddingTiles, x + RespawnWindowPaddingTiles)
						? ExecuteChunkAlignedWindowMove(departure, player) : TryPrepareRespawnWindow(x, player);
				}
				else ready = TryPrepareRespawnWindow(x, player);
			}
			else
			{
				MigrateLegacyBedSpawn(player);
				GlobalTilePosition? bed = peer.TryGetInfiniteBedSpawn(out long x, out int y) ? new GlobalTilePosition(x, y) : null;
				request.Ready = PrepareHomeDestination(player, bed);
				ready = request.Ready.HasValue;
			}
		}

		long performStart = Stopwatch.GetTimestamp();
		if (ready && request.Returning && peer.Portal is ReturnPortal gate && _window!.ContainsGlobal(gate.Origin.X, 0)
			&& (!UsesRemoteWindowState || request.ConfirmedOrigin == gate.Origin))
		{
			_potionRequest = null;
			gate.Project(player, _window);
			using MapLightTransition transition = new(this, waitForLocalPlayer: true);
			request.Perform();
			peer.Portal = null;
			Main.SetCameraLerp(0f, 0);
		}
		else if (ready && !request.Returning)
		{
			_potionRequest = null;
			_drinkingAt = request;
			_potionSpawn = request.Ready;
			try
			{
				request.Perform();
			}
			finally
			{
				_drinkingAt = null;
				_potionSpawn = null;
			}
		}
		long performEnd = Stopwatch.GetTimestamp();
		if (ready && _potionRequest == null)
		{
			_potionLighting = (request.Id, request.Started);
			long revision = UsesRemoteWindowState ? _receivedLayoutRevision : _layoutRevision;
			Mod.Logger.Info($"ReturnPotion {request.Id} return={request.Returning} origin={request.StartX} target={request.Ready?.Tile.X ?? request.Origin.X} " +
				$"bed={request.Ready?.IsBed} revision={revision} readyMs={Stopwatch.GetElapsedTime(request.Started, performStart).TotalMilliseconds:F1} " +
				$"performMs={Stopwatch.GetElapsedTime(performStart, performEnd).TotalMilliseconds:F1}");
		}
	}

	private void SendPotionRequest(InfiniteWorldPlayer peer, PotionRequest request)
	{
		ModPacket packet = Mod.GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.ReturnPotion);
		packet.Write(request.Id);
		packet.Write(request.Returning);
		bool hasBed = peer.TryGetInfiniteBedSpawn(out long x, out int y) && !request.Returning;
		packet.Write(hasBed);
		if (hasBed)
		{
			packet.Write(x);
			packet.Write(y);
		}
		request.RetryAt = Main.GameUpdateCount + RespawnRetryTicks;
		packet.Send();
	}

	internal void ReceiveReturnPotion(BinaryReader reader, int sender)
	{
		uint id = reader.ReadUInt32();
		if (Main.netMode == NetmodeID.Server && (uint)sender < Main.maxPlayers)
		{
			bool returning = reader.ReadBoolean();
			GlobalTilePosition? bed = reader.ReadBoolean() ? new GlobalTilePosition(reader.ReadInt64(), reader.ReadInt32()) : null;
			Player player = Main.player[sender];
			Main.QueueMainThreadAction(() => PrepareReturnPotion(player, (id, returning, bed)));
		}
		else if (UsesRemoteWindowState)
		{
			ReturnPoint origin = new(reader.ReadInt64(), reader.ReadSingle(), reader.ReadSingle());
			RespawnDestination target = new(new GlobalTilePosition(reader.ReadInt64(), reader.ReadInt32()), reader.ReadBoolean(), reader.ReadInt64());
			Main.QueueMainThreadAction(() =>
			{
				if (_potionRequest?.Id == id)
				{
					_potionRequest.ConfirmedOrigin = origin;
					_potionRequest.Ready = target;
				}
			});
		}
	}

	private void PrepareReturnPotion(Player player, (uint Id, bool Returning, GlobalTilePosition? Bed) request)
	{
		bool valid = IsInfiniteWorld && CanOverridePlayerTeleport(player) && Main.player[player.whoAmI] == player &&
			Netplay.Clients[player.whoAmI].State == PlayingState && Netplay.Clients[player.whoAmI].IsConnected();
		InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
		if (valid && peer.PotionTransfer?.Id != request.Id && ReturnPoint.Capture(_window!, player.Bottom) is ReturnPoint source)
		{
			// 回程目标只取自本连接的已登记门，客户端不上传回程坐标。
			if (!request.Returning)
				peer.PotionTransfer = (request.Id, source, null);
			else if (peer.Portal is ReturnPortal portal && _window!.ContainsGlobal(portal.Home.X, 0))
				peer.PotionTransfer = (request.Id, portal.Origin, null);
		}

		if (valid && peer.PotionTransfer is { Result: null } pending && pending.Id == request.Id)
		{
			RespawnDestination? destination = null;
			ReturnPoint point = pending.Origin;
			if (request.Returning && peer.Portal?.Origin == point && TryPrepareRespawnWindow(point.X, player))
				destination = new RespawnDestination(new GlobalTilePosition(point.X, (int)(point.Y / EntityTilePixels)), false, _layoutRevision);
			else if (!request.Returning && PrepareHomeDestination(player, request.Bed) is RespawnDestination home)
			{
				destination = home;
				point = new ReturnPoint(home.Tile.X, EntityTilePixels / 2, home.Tile.Y * EntityTilePixels);
			}
			if (destination.HasValue)
			{
				peer.PotionTransfer = (request.Id, pending.Origin, destination);
				peer.Portal = request.Returning ? null : new ReturnPortal(pending.Origin, point);
				player.PotionOfReturnOriginalUsePosition = null;
				player.PotionOfReturnHomePosition = null;
				peer.Portal?.Project(player, _window!);
				player.Bottom = new Vector2(_window!.ToLocalX(point.X) * EntityTilePixels + point.Offset, point.Y);
				player.oldPosition = player.position + player.BlehOldPositionFixer;
				player.velocity = Vector2.Zero;
				player.fallStart = (int)(player.position.Y / EntityTilePixels);
				player.fallStart2 = player.fallStart;
			}
		}

		// 预热和布局确认期间可能收到同一请求；已落地时只补发坐标和section。
		if (valid && peer.PotionTransfer is { Result: RespawnDestination ready } transfer && transfer.Id == request.Id &&
			_window!.ContainsGlobal(ready.Tile.X, ready.Tile.Y))
		{
			RemoteClient.CheckSection(player.whoAmI, player.Center);
			ModPacket result = Mod.GetPacket();
			result.Write((byte)InfiniteWorldPacketType.ReturnPotion);
			result.Write(request.Id);
			result.Write(transfer.Origin.X);
			result.Write(transfer.Origin.Offset);
			result.Write(transfer.Origin.Y);
			result.Write(ready.Tile.X);
			result.Write(ready.Tile.Y);
			result.Write(ready.IsBed);
			result.Write(_layoutRevision);
			result.Send(player.whoAmI);
		}
	}
}
