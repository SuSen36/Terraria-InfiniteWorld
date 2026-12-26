using System;
using System.IO;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

internal enum InfiniteWorldPacketType : byte
{
	WindowState,
	PlayerGlobalPosition,
	PlayerRestorePosition,
	TownNpcHomeTruth,
	GlobalPingRequest,
	GlobalPingBroadcast,
	PrepareRespawn,
	RespawnPrepared,
	LayoutAcknowledged,
	PlayerRestoreResult,
	PlayerRestoreApplied,
	PrepareLayout,
	LayoutPrepared,
	CancelLayout,
	LayoutProjected,
	LayoutReady,
	ReturnPotion,
	InvasionItemResult,
	InvasionProgress,
	RespawnSections,
	PylonIndex,
	MapPylon,
	WindowStateFragment,
	GlobePositions,
	CrystalStand,
	ArmyProgress,
	TownRoster,
	GravePotion
}

/// <summary>玩家全局位置同步状态。</summary>
internal readonly record struct InfiniteWorldPlayerSyncState(bool HasPosition, double GlobalPixelX, float PixelY);

/// <summary>
/// 无限世界网络通信工具类。处理窗口状态同步、玩家全局位置同步和位置恢复。
/// </summary>
internal static class InfiniteWorldNet
{
	private const float YTolerance = 8f;
	internal const int LayoutFragmentBytes = 60 * 1024;

	public static void SendWindowState(InfiniteWorldWindowSyncState state, int toClient = -1)
	{
		if (Main.netMode != NetmodeID.Server)
		{
			return;
		}

		TerrariaInfiniteWorld mod = ModContent.GetInstance<TerrariaInfiniteWorld>();
		using ModPacket packet = mod.GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.WindowState);
		int start = (int)packet.BaseStream.Position;
		state.Write(packet);
		if (packet.BaseStream.Length <= ushort.MaxValue)
			packet.Send(toClient);
		else
		{
			// 多个模组的ExtraAI合计可能超过ModPacket上限。只有完整布局可进接收器。
			byte[] bytes = ((MemoryStream)packet.BaseStream).GetBuffer();
			int length = (int)packet.BaseStream.Length - start;
			for (int offset = 0; offset < length; offset += LayoutFragmentBytes)
			{
				ModPacket fragment = mod.GetPacket();
				fragment.Write((byte)InfiniteWorldPacketType.WindowStateFragment);
				fragment.Write(state.Revision);
				fragment.Write(length);
				fragment.Write(offset);
				fragment.Write(bytes, start + offset, Math.Min(LayoutFragmentBytes, length - offset));
				fragment.Send(toClient);
			}
		}
		if (!state.Npcs.IsEmpty && mod.Logger.IsDebugEnabled)
		{
			for (int peer = 0; peer < Main.maxPlayers; peer++)
			{
				if (peer == toClient || (toClient == -1 && NetMessage.buffer[peer].broadcast && Netplay.Clients[peer].IsConnected()))
					mod.Logger.Debug($"NpcProjection send peer={peer} revision={state.Revision} count={state.Npcs.Length}");
			}
		}
	}

	public static void SendPlayerPosition(int playerId, InfiniteWorldPlayerSyncState state, int toClient = -1, int ignoreClient = -1)
	{
		if (Main.netMode == NetmodeID.SinglePlayer)
		{
			return;
		}

		ModPacket packet = ModContent.GetInstance<TerrariaInfiniteWorld>().GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.PlayerGlobalPosition);
		packet.Write((byte)playerId);
		packet.Write(state.HasPosition);
		if (state.HasPosition)
		{
			packet.Write(state.GlobalPixelX);
			packet.Write(state.PixelY);
		}

		packet.Send(toClient, ignoreClient);
	}

	public static void SendPlayerRestorePosition(int playerId, InfiniteWorldPlayerSyncState state)
	{
		if (Main.netMode != NetmodeID.MultiplayerClient)
		{
			return;
		}

		ModPacket packet = ModContent.GetInstance<TerrariaInfiniteWorld>().GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.PlayerRestorePosition);
		packet.Write((byte)playerId);
		packet.Write(state.HasPosition);
		if (state.HasPosition)
		{
			packet.Write(state.GlobalPixelX);
			packet.Write(state.PixelY);
		}
		packet.Send();
	}

	public static void SendTownNpcHomeTruth(int npcId, bool homeless, long homeGlobalX, int homeTileY, int toClient = -1, int ignoreClient = -1)
	{
		if (Main.netMode != NetmodeID.Server || npcId < 0 || npcId >= Main.maxNPCs)
		{
			return;
		}

		ModPacket packet = ModContent.GetInstance<TerrariaInfiniteWorld>().GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.TownNpcHomeTruth);
		packet.Write((short)npcId);
		packet.Write(homeless);
		packet.Write(homeGlobalX);
		packet.Write(homeTileY);
		packet.Send(toClient, ignoreClient);
	}

	public static void SendGlobalPingRequest(double globalTileX, float tileY)
	{
		ModPacket packet = ModContent.GetInstance<TerrariaInfiniteWorld>().GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.GlobalPingRequest);
		packet.Write(globalTileX);
		packet.Write(tileY);
		packet.Send();
	}

	private static void SendGlobalPingBroadcast(double globalTileX, float tileY, int ignoreClient)
	{
		ModPacket packet = ModContent.GetInstance<TerrariaInfiniteWorld>().GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.GlobalPingBroadcast);
		packet.Write(globalTileX);
		packet.Write(tileY);
		packet.Send(ignoreClient: ignoreClient);
	}

	public static bool NeedsPlayerPositionSync(InfiniteWorldPlayerSyncState current, InfiniteWorldPlayerSyncState previous, double pixelTolerance)
	{
		if (current.HasPosition != previous.HasPosition)
		{
			return true;
		}

		if (!current.HasPosition)
		{
			return false;
		}

		return Math.Abs(current.GlobalPixelX - previous.GlobalPixelX) > pixelTolerance
			|| Math.Abs(current.PixelY - previous.PixelY) > YTolerance;
	}

	public static void HandlePacket(BinaryReader reader, int whoAmI)
	{
		InfiniteWorldPacketType type = (InfiniteWorldPacketType)reader.ReadByte();
		switch (type)
		{
			case InfiniteWorldPacketType.TownRoster when Main.netMode == NetmodeID.MultiplayerClient:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceiveTownRoster(reader);
				break;
			case InfiniteWorldPacketType.CrystalStand when Main.netMode == NetmodeID.Server && (uint)whoAmI < Main.maxPlayers:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceiveStandRequest(reader, whoAmI);
				break;
			case InfiniteWorldPacketType.ArmyProgress when Main.netMode == NetmodeID.MultiplayerClient:
				ModContent.GetInstance<InfiniteWorldSystem>().ReadArmies(reader);
				break;
			case InfiniteWorldPacketType.GlobePositions when Main.netMode == NetmodeID.MultiplayerClient:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceiveGlobePositions(reader);
				break;
			case InfiniteWorldPacketType.MapPylon:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceivePylonAction(reader, whoAmI);
				break;
			case InfiniteWorldPacketType.PylonIndex when Main.netMode == NetmodeID.MultiplayerClient:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceivePylonIndex(reader);
				break;
			case InfiniteWorldPacketType.InvasionProgress when Main.netMode == NetmodeID.MultiplayerClient:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceiveInvasionProgress(reader);
				break;
			case InfiniteWorldPacketType.InvasionItemResult when Main.netMode == NetmodeID.MultiplayerClient:
				ModContent.GetInstance<InfiniteWorldSystem>().ConfirmInvasionItem(reader);
				break;
			case InfiniteWorldPacketType.GravePotion:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceiveGravePotion(reader, whoAmI);
				break;
			case InfiniteWorldPacketType.ReturnPotion:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceiveReturnPotion(reader, whoAmI);
				break;
			case InfiniteWorldPacketType.RespawnSections when Main.netMode == NetmodeID.Server && (uint)whoAmI < Main.maxPlayers:
				ModContent.GetInstance<InfiniteWorldSystem>().SyncRespawnSections(Main.player[whoAmI].GetModPlayer<InfiniteWorldPlayer>(), (reader.ReadInt64(), reader.ReadUInt16()));
				break;
			case InfiniteWorldPacketType.PrepareRespawn when Main.netMode == NetmodeID.Server && (uint)whoAmI < Main.maxPlayers:
				GlobalTilePosition? bed = reader.ReadBoolean() ? new GlobalTilePosition(reader.ReadInt64(), reader.ReadInt32()) : null;
				ModContent.GetInstance<InfiniteWorldSystem>().PrepareNetworkRespawn(Main.player[whoAmI], bed);
				break;
			case InfiniteWorldPacketType.RespawnPrepared when Main.netMode == NetmodeID.MultiplayerClient:
				InfiniteWorldPlayer player = Main.LocalPlayer.GetModPlayer<InfiniteWorldPlayer>();
				RespawnDestination? destination = reader.ReadBoolean() ? new RespawnDestination(new GlobalTilePosition(reader.ReadInt64(), reader.ReadInt32()), reader.ReadBoolean(), reader.ReadInt64()) : null;
				// 后续移窗会重新发布同一全局落点，不能只接收第一次应答。
				if (Main.LocalPlayer.dead && (player.PendingRespawn.HasValue || player.PreparedRespawn.HasValue))
				{
					player.PendingRespawn = null;
					player.PreparedRespawn = destination;
					player.LastRespawnSectionRequest = null;
				}
				break;
			case InfiniteWorldPacketType.LayoutPrepared or InfiniteWorldPacketType.LayoutProjected or InfiniteWorldPacketType.LayoutAcknowledged
				when Main.netMode == NetmodeID.Server && (uint)whoAmI < Main.maxPlayers:
				long token = type == InfiniteWorldPacketType.LayoutPrepared ? reader.ReadUInt32() : reader.ReadInt64();
				InfiniteWorldPlayer sender = Main.player[whoAmI].GetModPlayer<InfiniteWorldPlayer>();
				if (Netplay.Clients[whoAmI].State == InfiniteWorldSystem.PlayingState && Netplay.Clients[whoAmI].IsConnected() &&
					ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld)
					sender.Handoff = sender.Handoff.Confirm(type, token);
				break;
			case InfiniteWorldPacketType.PrepareLayout when Main.netMode == NetmodeID.MultiplayerClient:
				ModContent.GetInstance<InfiniteWorldSystem>().PrepareClientLayout(reader.ReadInt64(),
					(reader.ReadUInt32(), reader.ReadInt32(), reader.ReadInt32()));
				break;
			case InfiniteWorldPacketType.CancelLayout or InfiniteWorldPacketType.LayoutReady when Main.netMode == NetmodeID.MultiplayerClient:
				ModContent.GetInstance<InfiniteWorldSystem>().ReceiveLayoutSignal(type, reader.ReadInt64());
				break;
			case InfiniteWorldPacketType.WindowStateFragment or InfiniteWorldPacketType.WindowState when Main.netMode == NetmodeID.MultiplayerClient:
				InfiniteWorldSystem receiver = ModContent.GetInstance<InfiniteWorldSystem>();
				InfiniteWorldWindowSyncState? layout = type == InfiniteWorldPacketType.WindowStateFragment
					? receiver.ReadWindowFragment(reader)
					: InfiniteWorldWindowSyncState.Read(reader, (Main.maxTilesX, Main.maxTilesY));
				if (layout is InfiniteWorldWindowSyncState windowState)
				{
					receiver.ReceiveWindowState(windowState);
					if (windowState.IsInfiniteWorld && windowState.Initialized)
						receiver.ReceiveLayoutSignal(InfiniteWorldPacketType.WindowState, windowState.Revision);
				}
				break;
			case InfiniteWorldPacketType.PlayerGlobalPosition:
				ReceivePlayerGlobalPosition(reader, whoAmI);
				break;
			case InfiniteWorldPacketType.PlayerRestorePosition:
				ReceivePlayerRestorePosition(reader, whoAmI);
				break;
			case InfiniteWorldPacketType.PlayerRestoreResult when Main.netMode == NetmodeID.MultiplayerClient:
				bool placed = reader.ReadBoolean();
				long restoreRevision = placed ? reader.ReadInt64() : -1;
				InfiniteWorldPlayerSyncState result = placed ? new(true, reader.ReadDouble(), reader.ReadSingle()) : default;
				Main.LocalPlayer.GetModPlayer<InfiniteWorldPlayer>().ReceiveRestoreResult(result, restoreRevision);
				break;
			case InfiniteWorldPacketType.PlayerRestoreApplied when Main.netMode == NetmodeID.Server && (uint)whoAmI < Main.maxPlayers:
				InfiniteWorldPlayer joining = Main.player[whoAmI].GetModPlayer<InfiniteWorldPlayer>();
				if (joining.AwaitingRestoreAck && joining.JoinPlaced)
				{
					joining.AwaitingRestoreAck = false;
					joining.JoinPlaced = false;
					joining.JoinTarget = null;
				}
				break;
			case InfiniteWorldPacketType.TownNpcHomeTruth:
				ReceiveTownNpcHomeTruth(reader);
				break;
			case InfiniteWorldPacketType.GlobalPingRequest:
				ReceiveGlobalPingRequest(reader, whoAmI);
				break;
			case InfiniteWorldPacketType.GlobalPingBroadcast:
				ReceiveGlobalPingBroadcast(reader);
				break;
		}
	}

	private static void ReceivePlayerGlobalPosition(BinaryReader reader, int whoAmI)
	{
		int playerId = reader.ReadByte();
		bool hasPosition = reader.ReadBoolean();
		InfiniteWorldPlayerSyncState state = hasPosition
			? new InfiniteWorldPlayerSyncState(true, reader.ReadDouble(), reader.ReadSingle())
			: default;

		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (playerId >= Main.maxPlayers || !system.IsInfiniteWorld)
			return;

		Player player = Main.player[playerId];
		InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
		if (Main.netMode == NetmodeID.Server && playerId == whoAmI && Netplay.Clients[whoAmI].State == InfiniteWorldSystem.PlayingState
			&& !peer.Handoff.Suspended && !peer.AwaitingRestoreAck)
		{
			// 客户端的位置变化只触发广播。坐标由服务端已接受的移动和当前映射共同确定。
			InfiniteWorldPlayerSyncState position = system.TryCapturePlayerPosition(player, out double globalX, out float pixelY)
				? new InfiniteWorldPlayerSyncState(true, globalX, pixelY) : default;
			SendPlayerPosition(playerId, position, ignoreClient: whoAmI);
		}
		else if (Main.netMode == NetmodeID.MultiplayerClient && (!hasPosition || (double.IsFinite(state.GlobalPixelX) && float.IsFinite(state.PixelY))))
		{
			peer.ReceiveNetPosition(state);
		}
	}

	private static void ReceivePlayerRestorePosition(BinaryReader reader, int whoAmI)
	{
		int playerId = reader.ReadByte();
		InfiniteWorldPlayerSyncState requested = reader.ReadBoolean() ? new(true, reader.ReadDouble(), reader.ReadSingle()) : default;
		if (Main.netMode == NetmodeID.Server && (uint)whoAmI < Main.maxPlayers && playerId == whoAmI)
		{
			InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
			InfiniteWorldPlayer joining = Main.player[whoAmI].GetModPlayer<InfiniteWorldPlayer>();
			bool previouslyPlaced = joining.JoinPlaced;
			(bool placed, long revision, InfiniteWorldPlayerSyncState actual) = system.RestoreServerJoin(joining, requested);
			SendRestoreResult(joining, (revision, actual, placed && !previouslyPlaced));
		}
	}

	internal static void SendRestoreResult(InfiniteWorldPlayer joining, (long Revision, InfiniteWorldPlayerSyncState Position, bool Broadcast) result)
	{
		int playerId = joining.Player.whoAmI;
		ModPacket reply = ModContent.GetInstance<TerrariaInfiniteWorld>().GetPacket();
		reply.Write((byte)InfiniteWorldPacketType.PlayerRestoreResult);
		reply.Write(result.Position.HasPosition);
		if (result.Position.HasPosition)
		{
			reply.Write(result.Revision);
			reply.Write(result.Position.GlobalPixelX);
			reply.Write(result.Position.PixelY);
		}
		if (result.Broadcast)
		{
			SendPlayerPosition(playerId, result.Position, ignoreClient: playerId);
			NetMessage.SendData(MessageID.PlayerControls, remoteClient: -1, ignoreClient: playerId, number: playerId);
		}
		reply.Send(playerId);
	}

	private static void ReceiveGlobalPingRequest(BinaryReader reader, int whoAmI)
	{
		double globalTileX = reader.ReadDouble();
		float tileY = reader.ReadSingle();
		if (Main.netMode == NetmodeID.Server)
		{
			SendGlobalPingBroadcast(globalTileX, tileY, whoAmI);
		}
	}

	private static void ReceiveGlobalPingBroadcast(BinaryReader reader)
	{
		double globalTileX = reader.ReadDouble();
		float tileY = reader.ReadSingle();
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			ModContent.GetInstance<InfiniteWorldPingSystem>().ReceiveGlobalPing(globalTileX, tileY);
		}
	}

	private static void ReceiveTownNpcHomeTruth(BinaryReader reader)
	{
		if (Main.netMode != NetmodeID.MultiplayerClient)
		{
			return;
		}

		int npcId = reader.ReadInt16();
		bool homeless = reader.ReadBoolean();
		long homeGlobalX = reader.ReadInt64();
		int homeTileY = reader.ReadInt32();
		if (npcId < 0 || npcId >= Main.maxNPCs)
		{
			return;
		}

		NPC npc = Main.npc[npcId];
		if (npc == null || !npc.active || !npc.townNPC || !npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome home))
		{
			return;
		}

		home.SetTruth(homeless, homeGlobalX, homeTileY);
		if (ModContent.GetInstance<InfiniteWorldSystem>().TryGetWindowState(out InfiniteWorldWindowSyncState state, refreshBoundaryCoverage: false))
		{
			home.ApplyCurrentProjection(npc, state);
		}
	}

	public static void ApplyPlayerState(Player player, InfiniteWorldPlayerSyncState state, ActiveWindow window)
	{
		if (!state.HasPosition || player.dead)
		{
			return;
		}

		long tileX = (long)Math.Floor(state.GlobalPixelX / 16d);
		if (!window.ContainsGlobal(tileX, 0))
			return;
		float localPixelX = (float)(window.ToLocalX(tileX) * 16d + (state.GlobalPixelX - tileX * 16d));
		if (localPixelX < 0f || localPixelX > window.Width * 16f - player.width)
		{
			return;
		}

		float maxPixelY = Math.Max(0f, window.Height * 16f - player.height);
		player.position = new Vector2(localPixelX, Math.Clamp(state.PixelY, 0f, maxPixelY));
		player.oldPosition = player.position + player.BlehOldPositionFixer;
		player.fallStart = (int)(player.position.Y / 16f);
		player.fallStart2 = player.fallStart;
		if (player.whoAmI == Main.myPlayer)
		{
			Main.screenPosition = player.Center - new Vector2(Main.screenWidth / 2f, Main.screenHeight / 2f);
		}
	}
}
