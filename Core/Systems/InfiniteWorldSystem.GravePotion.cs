using System.Diagnostics;
using System.IO;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaInfiniteWorld.Core.Systems;

internal sealed record GraveTrip(uint Id)
{
	internal readonly long Started = Stopwatch.GetTimestamp();
	internal long? OriginX { get; init; }
	internal uint LastSent;
	internal ReturnPoint? Confirmed;
	internal long Revision;
}

public sealed partial class InfiniteWorldSystem
{
	internal static int GravePotionType { get; set; }

	internal Vector2? PrepareGraveDestination(InfiniteWorldPlayer peer)
	{
		Player player = peer.Player;
		Vector2? position = null;
		uint now = Main.GameUpdateCount;
		if (!CanOverridePlayerTeleport(player) || peer.GravePoint == null || peer.AwaitingRestoreAck ||
			peer.GraveTransfer is GraveTrip previous && unchecked(now - previous.Id) >= LayoutTimeoutTicks)
		{
			peer.GraveTransfer = null;
			Mod.Logger.Warn("Cancelled grave potion before the destination was ready.");
		}
		else
		{
			GraveTrip trip = peer.GraveTransfer ??= new GraveTrip(now)
			{
				OriginX = _window == null ? null : ReturnPoint.Capture(_window, player.position)?.X
			};
			ReturnPoint point = trip.Confirmed ?? peer.GravePoint.Value;
			int y = (int)(point.Y / EntityTilePixels);
			bool ready = UsesRemoteWindowState
				? trip.Confirmed.HasValue && trip.Revision == _receivedLayoutRevision && !LayoutInputSuspended &&
					_window!.ContainsGlobal(point.X, y) && AreSpawnSectionsLoaded(_window.ToLocalX(point.X), y)
				: _hardmodeWindow == null && TryPrepareRespawnWindow(point.X, player);
			if (ready && point.TryProject(_window!, out Vector2 local))
				position = local;
			else if (UsesRemoteWindowState && (now == trip.Id || unchecked(now - trip.LastSent) >= RespawnRetryTicks))
			{
				ModPacket packet = Mod.GetPacket();
				packet.Write((byte)InfiniteWorldPacketType.GravePotion);
				packet.Write(trip.Id);
				packet.Send();
				trip.LastSent = now;
			}
		}
		return position;
	}

	internal void ReceiveGravePotion(BinaryReader reader, int sender)
	{
		uint id = reader.ReadUInt32();
		if (Main.netMode == NetmodeID.Server && (uint)sender < Main.maxPlayers)
		{
			Player player = Main.player[sender];
			Main.QueueMainThreadAction(() => PrepareServerGrave(player, id));
		}
		else if (UsesRemoteWindowState)
		{
			ReturnPoint point = new(reader.ReadInt64(), reader.ReadSingle(), reader.ReadSingle());
			long revision = reader.ReadInt64();
			Main.QueueMainThreadAction(() =>
			{
				if (Main.LocalPlayer.GetModPlayer<InfiniteWorldPlayer>().GraveTransfer is GraveTrip trip && trip.Id == id)
				{
					trip.Confirmed = point;
					trip.Revision = revision;
				}
			});
		}
	}

	private void PrepareServerGrave(Player player, uint id)
	{
		InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
		bool valid = GravePotionType != 0 && IsInfiniteWorld && CanOverridePlayerTeleport(player) && !peer.AwaitingRestoreAck &&
			Main.player[player.whoAmI] == player && Netplay.Clients[player.whoAmI].State == PlayingState &&
			Netplay.Clients[player.whoAmI].IsConnected() && _hardmodeWindow == null;
		// 请求不携带坐标。只有服务端记录的死亡点能触发移窗，重发只补发section和同次落点。
		if (valid && player.HeldItem.type == GravePotionType && peer.GravePoint is ReturnPoint point &&
			TryPrepareRespawnWindow(point.X, player) && point.TryProject(_window!, out Vector2 position))
		{
			player.Teleport(position);
			if (player.position == position)
			{
				peer.GravePoint = null;
				peer.GraveTransfer = new GraveTrip(id) { Confirmed = point };
				// 本人等布局版本和section就绪后由药水传送，其他客户端只接收一次原版广播。
				NetMessage.SendData(MessageID.TeleportEntity, -1, player.whoAmI, null, 0, player.whoAmI, position.X, position.Y);
			}
		}
		if (valid && peer.GraveTransfer is { Confirmed: ReturnPoint target } trip && trip.Id == id &&
			_window!.ContainsGlobal(target.X, (int)(target.Y / EntityTilePixels)))
		{
			RemoteClient.CheckSection(player.whoAmI, player.Center);
			ModPacket result = Mod.GetPacket();
			result.Write((byte)InfiniteWorldPacketType.GravePotion);
			result.Write(id);
			result.Write(target.X);
			result.Write(target.Offset);
			result.Write(target.Y);
			result.Write(_layoutRevision);
			result.Send(player.whoAmI);
		}
	}
}
