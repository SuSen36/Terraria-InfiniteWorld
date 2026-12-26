#nullable enable annotations
using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.GameContent.Tile_Entities;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.Default;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private enum PylonAction : byte { Request, CheckSections, Ready, Cancel, Arrived, Rejected, Unavailable, NotNearby, AreaNotReady }
	private sealed record PylonTrip(Player Player, PylonMarker Marker, uint Id, uint Started)
	{
		internal long Revision = -1;
		internal bool Confirmed;
	}

	private readonly List<PylonTrip> _pylonTrips = new();
	private PylonTrip? _localPylonTrip;
	private uint _pylonSequence;
	internal bool WaitingForPylon => _localPylonTrip != null;
	private int PylonTargetMargin => Math.Max(Main.buffScanAreaWidth / 2 + RespawnWindowPaddingTiles, _geometry.Width);

	// 原版先找范围内的晶塔图格，结算时还要能从晶塔列表找到可交互的出发点。
	internal bool CanUseMapPylons(Player player)
	{
		bool nearby = false;
		int x = (int)MathF.Floor(player.Center.X / EntityTilePixels);
		if (CanOverridePlayerTeleport(player) && _window is ActiveWindow window && window.TryGetLocalSegment(x, out int start, out int end) &&
			(Main.netMode == NetmodeID.Server || (!LayoutInputSuspended && Main.DroneCameraTracker?.IsInUse() != true)) &&
			TeleportPylonsSystem.IsPlayerNearAPylon(player))
		{
			IReadOnlyList<TeleportPylonInfo> pylons = Main.PylonSystem.Pylons;
			for (int i = 0; i < pylons.Count && !nearby; i++)
			{
				Point16 point = pylons[i].PositionInTiles;
				nearby = point.X >= start && point.X < end && (uint)point.Y < window.Height &&
					player.InInteractionRange(point.X, point.Y, TileReachCheckSettings.Pylons);
			}
		}
		return nearby;
	}

	internal void RequestMapPylon(PylonMarker marker)
	{
		Player player = Main.LocalPlayer;
		if (_localPylonTrip == null && CanUseMapPylons(player))
		{
			PylonTrip trip = new(player, marker, ++_pylonSequence, Main.GameUpdateCount);
			_localPylonTrip = trip;
			if (UsesRemoteWindowState)
				SendPylonAction(trip, PylonAction.Request);
			else
				_pylonTrips.Add(trip);
		}
	}

	private void SendPylonAction(PylonTrip trip, PylonAction action)
	{
		ModPacket packet = Mod.GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.MapPylon);
		packet.Write((byte)action);
		packet.Write(trip.Id);
		if (action == PylonAction.Request)
		{
			packet.Write(trip.Marker.Tile.X);
			packet.Write(trip.Marker.Tile.Y);
			packet.Write((int)trip.Marker.Type);
		}
		else if (action is PylonAction.CheckSections or PylonAction.Ready)
			packet.Write(trip.Revision);
		packet.Send(UsesRemoteWindowState ? -1 : trip.Player.whoAmI);
	}

	internal void ReceivePylonAction(BinaryReader reader, int sender)
	{
		PylonAction action = (PylonAction)reader.ReadByte();
		uint id = reader.ReadUInt32();
		if (Main.netMode == NetmodeID.Server && (uint)sender < Main.maxPlayers && action is PylonAction.Request or PylonAction.Ready or PylonAction.Cancel)
		{
			Player player = Main.player[sender];
			PylonMarker marker = action == PylonAction.Request ? new(new GlobalTilePosition(reader.ReadInt64(), reader.ReadInt32()), (TeleportPylonType)reader.ReadInt32()) : default;
			long revision = action == PylonAction.Ready ? reader.ReadInt64() : -1;
			Main.QueueMainThreadAction(() => HandlePylonAction(player, (action, id, marker, revision)));
		}
		else if (UsesRemoteWindowState && action is PylonAction.CheckSections or PylonAction.Arrived or PylonAction.Rejected or PylonAction.Unavailable or PylonAction.NotNearby or PylonAction.AreaNotReady)
		{
			long revision = action == PylonAction.CheckSections ? reader.ReadInt64() : -1;
			Main.QueueMainThreadAction(() =>
			{
				if (_localPylonTrip is PylonTrip trip && trip.Id == id)
					CompletePylonAction(action, revision);
			});
		}
	}

	private void HandlePylonAction(Player player, (PylonAction Action, uint Id, PylonMarker Marker, long Revision) message)
	{
		PylonTrip? current = _pylonTrips.Find(t => t.Player == player);
		if (message.Action == PylonAction.Request && IsInfiniteWorld && Main.player[player.whoAmI] == player &&
			Netplay.Clients[player.whoAmI].State == PlayingState)
		{
			PylonTrip trip = new(player, message.Marker, message.Id, Main.GameUpdateCount);
			InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
			PylonAction? failure = current != null || peer.Handoff.Phase != LayoutPhase.Active
				? PylonAction.AreaNotReady : CheckPylonRequest(trip, peer);
			if (failure.HasValue)
				SendPylonAction(trip, failure.Value);
			else
				_pylonTrips.Add(trip);
		}
		else if (current != null && current.Id == message.Id)
		{
			if (message.Action == PylonAction.Cancel)
				_pylonTrips.Remove(current);
			else if (message.Action == PylonAction.Ready && current.Revision == _layoutRevision && message.Revision == current.Revision)
				current.Confirmed = true;
		}
	}

	private void CompletePylonAction(PylonAction action, long revision)
	{
		if (action == PylonAction.CheckSections)
		{
			_localPylonTrip!.Revision = revision;
			_localPylonTrip.Confirmed = false;
		}
		else
		{
			_localPylonTrip = null;
			if (action == PylonAction.Arrived)
			{
				if (UsesRemoteWindowState)
				{
					Main.mapFullscreen = false;
					SoundEngine.PlaySound(SoundID.MenuClose);
				}
				Main.SetCameraLerp(0f, 0);
			}
			else
			{
				string? reason = action switch
				{
					PylonAction.NotNearby => "Net.CannotTeleportToPylonBecausePlayerIsNotNearAPylon",
					PylonAction.Unavailable => "Mods.TerrariaInfiniteWorld.UI.PylonUnavailable",
					PylonAction.AreaNotReady => "Mods.TerrariaInfiniteWorld.UI.PylonAreaNotReady",
					_ => null
				};
				if (reason != null) Main.NewText(Language.GetTextValue(reason), Color.Gold);
			}
		}
	}

	private void CheckLocalPylonTrip(PylonTrip trip)
	{
		GlobalTilePosition tile = trip.Marker.Tile;
		bool timeout = unchecked(Main.GameUpdateCount - trip.Started) >= LayoutTimeoutTicks;
		if (!Main.mapFullscreen || trip.Player.dead || timeout)
		{
			if (UsesRemoteWindowState)
				SendPylonAction(trip, PylonAction.Cancel);
			else
				_pylonTrips.Remove(trip);
			CompletePylonAction(timeout ? PylonAction.AreaNotReady : PylonAction.Cancel, -1);
		}
		else if (UsesRemoteWindowState && !trip.Confirmed && !LayoutInputSuspended && trip.Revision >= 0 &&
			trip.Revision == _receivedLayoutRevision && _window != null && _window.ContainsGlobal(tile.X, tile.Y) &&
			AreSpawnSectionsLoaded(_window.ToLocalX(tile.X), tile.Y))
		{
			trip.Confirmed = true;
			SendPylonAction(trip, PylonAction.Ready);
		}
	}

	// 不把传送者排除在占用范围之外：原版必须能同时检查出发晶塔和目标晶塔。
	private PylonAction? PreparePylonArea(GlobalRange target, Player player)
	{
		PylonAction? result = null;
		bool ready = true;
		long first = ChunkGeometry.FloorDiv(target.LeftInclusive, _geometry.Width);
		long last = ChunkGeometry.FloorDiv(target.RightInclusive, _geometry.Width);
		for (long column = first; column <= last; column++)
		{
			if (_window!.ContainsGlobal(_geometry.GetChunkStartX(new ChunkCoord(column, 0)), 0))
				continue;
			ready &= TryEnsureRecenterColumnsReady(column, 1, generateMissing: true, out ChunkCoord? failure);
			if (failure is ChunkCoord failed)
			{
				ReportGenerationFailure(player, (failed, true));
				result = PylonAction.AreaNotReady;
				break;
			}
		}
		if (ready)
		{
			ActiveWindow? planned = PlanSharedWindow(target, (null, ResidentOnly: true));
			if (planned == null)
				result = PylonAction.AreaNotReady;
			else
				ExecuteChunkAlignedWindowMove(planned);
		}
		return result;
	}

	private void AdvancePylonTrips()
	{
		for (int i = _pylonTrips.Count - 1; i >= 0; i--)
		{
			PylonTrip trip = _pylonTrips[i];
			Player player = trip.Player;
			if (!player.active || Main.player[player.whoAmI] != player || (Main.netMode == NetmodeID.Server &&
				(Netplay.Clients[player.whoAmI].State != PlayingState || Netplay.Clients[player.whoAmI].PendingTermination)))
			{
				_pylonTrips.RemoveAt(i);
				continue;
			}
			PylonAction? result = AdvancePylonTrip(trip);
			if (!result.HasValue)
				continue;
			_pylonTrips.RemoveAt(i);
			if (Main.netMode == NetmodeID.Server)
				SendPylonAction(trip, result.Value);
			else
				CompletePylonAction(result.Value, -1);
		}
	}

	private PylonAction? CheckPylonRequest(PylonTrip trip, InfiniteWorldPlayer peer)
	{
		PylonAction? failure = null;
		if (peer.AwaitingRestoreAck || unchecked(Main.GameUpdateCount - trip.Started) >= LayoutTimeoutTicks || !CanOverridePlayerTeleport(trip.Player))
			failure = PylonAction.AreaNotReady;
		else if (!_pylonIndex.TryGetValue(trip.Marker.Tile, out TeleportPylonType type) || type != trip.Marker.Type)
			failure = PylonAction.Unavailable;
		else if (Main.netMode != NetmodeID.Server && (LayoutInputSuspended || Main.DroneCameraTracker?.IsInUse() == true))
			failure = PylonAction.Rejected;
		else if (!CanUseMapPylons(trip.Player))
			failure = PylonAction.NotNearby;
		return failure;
	}

	private PylonAction? AdvancePylonTrip(PylonTrip trip)
	{
		Player player = trip.Player;
		GlobalTilePosition tile = trip.Marker.Tile;
		int margin = PylonTargetMargin;
		InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
		PylonAction? result = CheckPylonRequest(trip, peer);
		ActiveWindow before = _window!;
		if (result == null && !before.ContainsGlobalRange(tile.X - margin, tile.X + margin))
		{
			// 索引不是生成许可：既不在活动窗口、又没有已保存区块时，不为陈旧图标生成新地形。
			if (!before.ContainsGlobal(tile.X, tile.Y) && _store?.Exists(_geometry.GetChunkCoord(tile.X, tile.Y)) != true)
				result = PylonAction.Unavailable;
			else if (!_pendingLayoutSections && unchecked(Main.GameUpdateCount - trip.Started) % TravelRetryTicks == 0)
				result = PreparePylonArea(new GlobalRange(tile.X - margin, tile.X + margin), player);
		}

		// 换窗已刷新晶塔索引。自动回中前按新投影复核出发点，不能让旧位置把目标再移出窗口。
		if (result == null && before != _window)
			result = CheckPylonRequest(trip, peer);
		if (result == null && !_pendingLayoutSections && peer.Handoff.Phase == LayoutPhase.Active && _hardmodeWindow == null &&
			_window!.ContainsGlobalRange(tile.X - margin, tile.X + margin))
			result = CheckPylonDestination(trip);
		return result;
	}

	private PylonAction? CheckPylonDestination(PylonTrip trip)
	{
		Player player = trip.Player;
		GlobalTilePosition tile = trip.Marker.Tile;
		Point16 point = new(_window!.ToLocalX(tile.X), tile.Y);
		TeleportPylonInfo info = new() { PositionInTiles = point, TypeOfPylon = trip.Marker.Type };
		PylonAction? result = null;
		bool present = TileEntity.ByPosition.TryGetValue(point, out TileEntity entity) && entity is IPylonTileEntity &&
			(entity is TETeleportationPylon vanilla ? vanilla.TryGetPylonType(out TeleportPylonType type) && type == info.TypeOfPylon :
			TEModdedPylon.GetModPylonFromCoords(point.X, point.Y, out ModPylon modded) && modded.PylonType == info.TypeOfPylon);
		if (!present)
			result = PylonAction.Unavailable;
		else if (Main.netMode == NetmodeID.Server && trip.Revision != _layoutRevision)
		{
			trip.Revision = _layoutRevision;
			trip.Confirmed = false;
			RemoteClient.CheckSection(player.whoAmI, point.ToWorldCoordinates());
			SendPylonAction(trip, PylonAction.CheckSections);
		}
		else if (Main.netMode == NetmodeID.SinglePlayer || trip.Confirmed)
		{
			// 单人按原版地图顺序关图并同步回环；联机请求已由客户端送达，不能再发一次。
			Vector2 before = player.position;
			if (Main.netMode == NetmodeID.SinglePlayer)
			{
				Main.mapFullscreen = false;
				Main.PylonSystem.RequestTeleportation(info, player);
				SoundEngine.PlaySound(SoundID.MenuClose);
			}
			else
				Main.PylonSystem.HandleTeleportRequest(info, player.whoAmI);
			result = player.position != before ? PylonAction.Arrived : PylonAction.Rejected;
		}
		return result;
	}
}
