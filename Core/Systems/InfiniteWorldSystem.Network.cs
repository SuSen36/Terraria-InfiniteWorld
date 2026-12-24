using System;
using System.IO;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.NetModules;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.Net;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private const int WorldDataSentState = 2;
	private const int LayoutTimeoutTicks = WindowSyncIntervalTicks * 6;
	private const int LayoutWaitLogDelayTicks = 30;
	private ActiveWindow? _outgoingLayout;

	private uint? _lastLayoutAttempt;
	internal bool LayoutInputSuspended => UsesRemoteWindowState && _outgoingLayout != null && IsInfiniteWorld;

	private void LogLayoutHandoff(InfiniteWorldPlayer peer, bool timedOut)
	{
		LayoutHandoff handoff = peer.Handoff;
		uint elapsed = unchecked(Main.GameUpdateCount - handoff.Started);
		LayoutWait reason = handoff.Phase switch
		{
			LayoutPhase.Preparing => LayoutWait.Preparing,
			LayoutPhase.Prepared => LayoutWait.Prepared,
			LayoutPhase.AwaitingProjection => LayoutWait.Projection,
			_ => LayoutWait.Acknowledgment
		};
		Player player = peer.Player;
		if (timedOut || (elapsed >= LayoutWaitLogDelayTicks && ShouldLogLayoutWait(reason, player.whoAmI)))
		{
			string detail = $"layout {handoff.Revision} ({handoff.Phase}, {elapsed} ticks, current layout {_layoutRevision})";
			if (handoff.Preparing)
				detail += $", chest {player.chest}, tile entity in use: {player.tileEntityAnchor.InUse}";
			if (timedOut)
				Mod.Logger.Warn($"Player {player.whoAmI} timed out synchronizing {detail}.");
			else
				Mod.Logger.Debug($"Waiting for player {player.whoAmI} to synchronize {detail}.");
		}
	}

	private bool CanCommitNetworkWindowMove(ActiveWindow next, Player? relocatingPlayer)
	{
		bool ready = !_pendingLayoutSections;
		if (!ready && ShouldLogLayoutWait(LayoutWait.Sections))
			Mod.Logger.Debug($"Waiting for sections of layout {_layoutRevision} to finish syncing.");
		for (int i = 0; ready && Main.netMode == NetmodeID.Server && i < Main.maxPlayers; i++)
		{
			RemoteClient client = Netplay.Clients[i];
			if (client == null || client.State < WorldDataSentState || !client.IsConnected() || client.PendingTermination)
				continue;
			InfiniteWorldPlayer connection = Main.player[i].GetModPlayer<InfiniteWorldPlayer>();
			if (connection.Handoff.Preparing && Main.GameUpdateCount - connection.Handoff.Started >= WindowSyncIntervalTicks)
			{
				LogLayoutHandoff(connection, timedOut: true);
				CancelLayoutPreparation();
				ready = false;
				break;
			}
			bool readyForLayout = client.State == PlayingState && NetMessage.buffer[i].broadcast && Main.player[i].active;
			if (!readyForLayout || (connection.Handoff.Published && (connection.Player == relocatingPlayer || connection.Player.dead ||
				!_window!.KeepsLocalSegment(next, (int)(connection.Player.Center.X / EntityTilePixels)))))
			{
				if (!readyForLayout && ShouldLogLayoutWait(LayoutWait.Connection, i))
					Mod.Logger.Debug($"Player {i} is not ready for a layout change (layout {_layoutRevision}, state {client.State}, broadcast: {NetMessage.buffer[i]?.broadcast}, active: {Main.player[i].active}).");
				else if (readyForLayout)
					LogLayoutHandoff(connection, timedOut: false);
				ready = false;
				break;
			}
		}

		if (Main.netMode == NetmodeID.Server && ready)
		{
			_lastLayoutAttempt = Main.GameUpdateCount;
			for (int i = 0; i < Main.maxPlayers; i++)
			{
				RemoteClient client = Netplay.Clients[i];
				if (client == null || client.State != PlayingState || !client.IsConnected() || client.PendingTermination)
					continue;
				Player player = Main.player[i];
				InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
				// 原段完全保留时，已打开的容器和在途输入仍使用相同的局部坐标。
				if (peer.Handoff.Published)
					continue;
				// 死亡包已在同一连接上先行结算。没有待关闭的交互时，只需参与发布后的投影确认。
				if (peer.Handoff.Phase == LayoutPhase.Active && player.dead && player.chest < 0 && !player.tileEntityAnchor.InUse && !peer.AwaitingRestoreAck)
					continue;
				if (peer.Handoff.Phase == LayoutPhase.Active && player != relocatingPlayer && !player.dead &&
					!peer.AwaitingRestoreAck && _window!.KeepsLocalSegment(next, (int)(player.Center.X / EntityTilePixels)))
					continue;
				if (peer.Handoff.Phase == LayoutPhase.Prepared && player.chest < 0 && !player.tileEntityAnchor.InUse)
					continue;

				// 在客户端停止交互之前，已经扣除材料的放置包和箱槽修改仍要在旧布局正常结算。
				ready = false;
				if (peer.Handoff.Preparing)
				{
					LogLayoutHandoff(peer, timedOut: false);
					continue;
				}
				peer.Handoff = new LayoutHandoff(LayoutPhase.Preparing, Main.GameUpdateCount, _layoutRevision);
				ModPacket prepare = Mod.GetPacket();
				prepare.Write((byte)InfiniteWorldPacketType.PrepareLayout);
				prepare.Write(_layoutRevision);
				prepare.Write(Main.GameUpdateCount);
				prepare.Write(player.chest);
				prepare.Write(player.tileEntityAnchor.interactEntityID);
				prepare.Send(i);
			}
		}
		return ready;
	}

	private void CancelLayoutPreparation()
	{
		_lastLayoutAttempt = null;
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			RemoteClient client = Netplay.Clients[i];
			if (client == null || client.State != PlayingState || !client.IsConnected() || client.PendingTermination)
				continue;
			InfiniteWorldPlayer peer = Main.player[i].GetModPlayer<InfiniteWorldPlayer>();
			if (!peer.Handoff.Preparing)
				continue;
			peer.Handoff = default;
			ModPacket cancel = Mod.GetPacket();
			cancel.Write((byte)InfiniteWorldPacketType.CancelLayout);
			cancel.Write(_layoutRevision);
			cancel.Send(i);
		}
	}

	internal void ReceiveLayoutSignal(InfiniteWorldPacketType type, long revision)
	{
		if (IsInfiniteWorld && _initialized && revision == _receivedLayoutRevision)
		{
			if (type != InfiniteWorldPacketType.CancelLayout)
			{
				// 投影完成只切换在途包的坐标系。section 和实体同步结束后才解除服务端拦截。
				ModPacket response = Mod.GetPacket();
				response.Write((byte)(type == InfiniteWorldPacketType.LayoutReady
					? InfiniteWorldPacketType.LayoutAcknowledged : InfiniteWorldPacketType.LayoutProjected));
				response.Write(revision);
				response.Send();
			}
			if (type != InfiniteWorldPacketType.WindowState)
				_outgoingLayout = null;
		}
	}

	internal void PrepareClientLayout(long revision, (uint Tick, int Chest, int Anchor) request)
	{
		if (IsInfiniteWorld && _initialized && revision == _receivedLayoutRevision)
		{
			_outgoingLayout = _window;
			Player player = Main.LocalPlayer;
			if (request.Chest >= 0)
			{
				// 原版按 clientPlayer 差量关箱，同一帧开关箱时差量可能为空。改名附在最后一次关箱包里。
				Chest chest = (uint)request.Chest < Main.chest.Length ? Main.chest[request.Chest] : null;
				bool rename = player.editedChestName && chest != null && player.chest == request.Chest;
				NetMessage.SendData(MessageID.SyncPlayerChest, text: rename ? NetworkText.FromLiteral(chest.name) : null,
					number: -1, number2: rename ? 1f : 0f);
				player.editedChestName = false;
				if (player.chest >= 0)
				{
					player.chest = -1;
					player.chestX = player.chestY = 0;
					Main.recBigList = false;
					Main.editChest = false;
				}
				Main.clientPlayer.chest = player.chest;
			}
			if (request.Anchor >= 0)
			{
				player.tileEntityAnchor.Clear();
				Main.clientPlayer.tileEntityAnchor.Clear();
				NetMessage.SendData(MessageID.RequestTileEntityInteraction, number: -1, number2: Main.myPlayer);
			}
			if (request.Chest >= 0 || request.Anchor >= 0)
				Recipe.FindRecipes(canDelayCheck: true);
			ModPacket prepared = Mod.GetPacket();
			prepared.Write((byte)InfiniteWorldPacketType.LayoutPrepared);
			prepared.Write(request.Tick);
			prepared.Send();
		}
	}

	private void FinishLayoutSync(long revision)
	{
		for (int i = 0; i < Main.maxPlayers; i++)
		{
			RemoteClient client = Netplay.Clients[i];
			if (client == null || client.State != PlayingState || !client.IsConnected() || client.PendingTermination)
				continue;
			InfiniteWorldPlayer peer = Main.player[i].GetModPlayer<InfiniteWorldPlayer>();
			// 生成远区期间不计入应答超时，从实际落位开始等待 section 确认。
			if (peer.AwaitingRestoreAck && (peer.JoinPlaced || !peer.JoinTarget.HasValue) &&
				Main.GameUpdateCount - peer.JoinStarted >= LayoutTimeoutTicks)
			{
				Mod.Logger.Warn($"Player {i} did not complete infinite world entry at layout {revision}.");
				NetMessage.BootPlayer(i, NetworkText.FromLiteral("Infinite world entry timed out. Check that both sides use the same mod build."));
				continue;
			}
			if (!peer.Handoff.Published)
				continue;
			if (Main.GameUpdateCount - peer.Handoff.Started >= LayoutTimeoutTicks)
			{
				LogLayoutHandoff(peer, timedOut: true);
				NetMessage.BootPlayer(i, NetworkText.FromLiteral("Infinite world layout synchronization timed out."));
				continue;
			}
			LogLayoutHandoff(peer, timedOut: false);
			if (peer.Handoff.Revision != revision)
				continue;
			ModPacket ready = Mod.GetPacket();
			ready.Write((byte)InfiniteWorldPacketType.LayoutReady);
			ready.Write(revision);
			ready.Send(i);
		}
	}

	private bool RejectWorldPacket(InfiniteWorldPlayer peer, (byte Type, BinaryReader Reader) packet)
	{
		BinaryReader reader = packet.Reader;
		Player player = peer.Player;
		bool pending = peer.Handoff.Suspended;
		bool preparing = peer.Handoff.Preparing;
		ActiveWindow? source = peer.Handoff.Phase == LayoutPhase.AwaitingProjection ? peer.Handoff.Source : _window;
		int x;
		int y;
		int width = 1;
		int height = 1;
		bool dirty = true;
		switch (packet.Type)
		{
			case MessageID.CrystalInvasionStart:
			case MessageID.CrystalInvasionRequestedToSkipWaitTime:
				// 原版请求没有布局代次，跳波包也不携带水晶位置。
				return true;
			case MessageID.SpawnBossUseLicenseStartEvent:
				int sender = reader.ReadInt16();
				int eventCode = reader.ReadInt16();
				if (eventCode is not (-1 or -2 or -3 or -7)) return false;
				int invasion = eventCode == -7 ? 4 : -eventCode;
				int itemType = invasion switch
				{
					1 => ItemID.GoblinBattleStandard, 2 => ItemID.SnowGlobe, 3 => ItemID.PirateMap, _ => 0
				};
				int before = _invasions.Count;
				if (!pending && !preparing && !peer.AwaitingRestoreAck && sender == player.whoAmI &&
					(itemType == 0 || player.HasItem(itemType)) && _window != null &&
					FindInvasionTarget(_window, sender) is long target && BattleSpaceFree(target))
				{
					_invasionSender = sender;
					Main.invasionDelay = 0;
					Main.StartInvasion(invasion);
				}
				if (itemType != 0)
				{
					ModPacket result = Mod.GetPacket();
					result.Write((byte)InfiniteWorldPacketType.InvasionItemResult);
					result.Write(itemType);
					result.Write(_invasions.Count > before);
					result.Send(player.whoAmI);
				}
				return true;
			case MessageID.PlayerControls:
				if (pending || peer.AwaitingRestoreAck)
					return true;
				if (source is not { IsContiguous: false })
					return false;
				// 普通移动不能越过隔离列，传送和重生有各自的原版消息。
				reader.ReadByte();
				reader.ReadUInt32();
				reader.ReadByte();
				float pixelX = reader.ReadSingle();
				float pixelY = reader.ReadSingle();
				return !float.IsFinite(pixelX) || !float.IsFinite(pixelY) ||
					!source.TryGetLocalSegment((int)(player.Center.X / EntityTilePixels), out int left, out int right) ||
					pixelX < left * EntityTilePixels || pixelX + player.width > right * EntityTilePixels;
			case MessageID.SyncPlayerChest:
			case MessageID.SyncChestItem:
				if (pending)
					return true;
				int index = reader.ReadInt16();
				bool closing = packet.Type == MessageID.SyncPlayerChest && index < 0;
				if (closing)
				{
					// 改名作用在关箱前的会话；普通关箱始终放行，避免阻塞换列。
					reader.ReadInt16();
					reader.ReadInt16();
					if (reader.ReadByte() == 0)
						return false;
					index = player.chest;
				}
				if ((uint)index >= Main.chest.Length || Main.chest[index] is not Chest chest || index != player.chest)
					return true;
				x = chest.x;
				y = chest.y;
				break;
			case MessageID.TEDisplayDollItemSync:
			case MessageID.TEHatRackItemSync:
			case MessageID.RequestTileEntityInteraction:
				if (pending)
					return true;
				bool request = packet.Type == MessageID.RequestTileEntityInteraction;
				if (!request)
					reader.ReadByte();
				int id = reader.ReadInt32();
				if (request && id < 0)
					return false;
				if ((request && preparing) || !TileEntity.ByID.TryGetValue(id, out TileEntity entity))
					return true;
				x = entity.Position.X;
				y = entity.Position.Y;
				break;
			case MessageID.MassWireOperation:
				if (pending)
					return true;
				int startX = reader.ReadInt16();
				int startY = reader.ReadInt16();
				int endX = reader.ReadInt16();
				int endY = reader.ReadInt16();
				x = Math.Min(startX, endX);
				y = Math.Min(startY, endY);
				width = Math.Abs(endX - startX) + 1;
				height = Math.Abs(endY - startY) + 1;
				break;
			case MessageID.RequestChestOpen:
			case MessageID.RequestReadSign:
			case MessageID.ChestName:
				if (pending || (preparing && packet.Type == MessageID.RequestChestOpen))
					return true;
				if (packet.Type == MessageID.ChestName)
					reader.ReadInt16();
				dirty = false;
				x = reader.ReadInt16();
				y = reader.ReadInt16();
				break;
			case MessageID.TileManipulation:
			case MessageID.ToggleDoorState:
			case MessageID.ChestUpdates:
			case MessageID.LockAndUnlock:
			case MessageID.SyncTilePicking:
			case MessageID.ReadSign:
			case MessageID.TileSquare:
			case MessageID.PlaceObject:
			case MessageID.LiquidUpdate:
			case MessageID.PaintTile:
			case MessageID.PaintWall:
			case MessageID.HitSwitch:
			case MessageID.GemLockToggle:
			case MessageID.TileEntityPlacement:
			case MessageID.ItemFrameTryPlacing:
			case MessageID.WeaponsRackTryPlacing:
			case MessageID.FoodPlatterTryPlacing:
				if (packet.Type == MessageID.ReadSign)
					reader.ReadInt16();
				else if (packet.Type is MessageID.TileManipulation or MessageID.ToggleDoorState or MessageID.ChestUpdates
					or MessageID.LockAndUnlock or MessageID.SyncTilePicking)
					reader.ReadByte();
				dirty = packet.Type != MessageID.SyncTilePicking;
				x = reader.ReadInt16();
				y = reader.ReadInt16();
				if (packet.Type == MessageID.TileSquare)
				{
					width = reader.ReadByte();
					height = reader.ReadByte();
				}
				break;
			default:
				return pending && RejectPendingLayoutPacket(peer, packet);
		}

		// 同一矩形只解码一次。同步阶段按发送时布局纠正，稳定阶段按玩家所在段校验全部目标。
		bool blocked = pending || source == null || width <= 0 || height <= 0 || y < 0 || y + height > source.Height ||
			!source.TryGetLocalSegment((int)(player.Center.X / EntityTilePixels), out int start, out int end) ||
			x < start || x + width > end;
		if (!blocked && dirty)
			MarkLocalAreaDirty(x - 1, y - 1, x + width, y + height);
		else if (pending && source != null && source.ContainsLocal(x, y) && width > 0 && height > 0)
		{
			int margin = packet.Type == MessageID.TileSquare ? 0 : 4;
			ResendRejectedTiles(source, (player.whoAmI, x - margin, y - margin, width + margin * 2, height + margin * 2));
		}
		return blocked;
	}

	private bool RejectPendingLayoutPacket(InfiniteWorldPlayer peer, (byte Type, BinaryReader Reader) packet)
	{
		BinaryReader reader = packet.Reader;
		int sender = peer.Player.whoAmI;
		switch (packet.Type)
		{
			// 交接期间默认关闭世界操作。只放行本模组的控制通道及不依赖局部坐标的同步。
			case MessageID.ModPacket:
				int mod = ModNet.NetModCount < 256 ? reader.ReadByte() : reader.ReadInt16();
				return mod != Mod.NetID;
			case MessageID.NetModules:
				return reader.ReadUInt16() != NetManager.Instance.GetId<NetTextModule>();
			case MessageID.SyncEquipment or MessageID.SyncLoadout or MessageID.SyncPlayer or MessageID.PlayerLifeMana
				or MessageID.PlayerMana or MessageID.PlayerBuffs or MessageID.PlayerTeam or MessageID.TogglePVP
				or MessageID.PlayerDeathV2 or MessageID.PlayerHurtV2 or MessageID.ItemOwner or MessageID.ReleaseItemOwnership
				or MessageID.KillProjectile or MessageID.SyncPlayerZone:
				return false;
			case MessageID.QuickStackChests:
				// 客户端先传 SyncEquipment，然后锁住背包或虚空袋槽位，直到收到同槽位的回包。
				int slot = reader.ReadInt16();
				if ((uint)(slot - PlayerItemSlotID.Inventory0) < peer.Player.inventory.Length ||
					(uint)(slot - PlayerItemSlotID.Bank4_0) < peer.Player.bank4.item.Length)
					NetMessage.TrySendData(MessageID.SyncEquipment, sender, number: sender, number2: slot);
				return true;
			case MessageID.SyncItem:
			case MessageID.SyncItemsWithShimmer:
			case MessageID.SyncItemCannotBeTakenByEnemies:
			case MessageID.InstancedItem:
				return !ProjectPendingItem(peer, reader);
			case MessageID.PlayerSpawn:
				// 复活钩子只在已准备目的地时覆盖包里的局部床坐标。
				reader.ReadByte();
				reader.ReadInt16();
				reader.ReadInt16();
				reader.ReadInt32();
				reader.ReadInt16();
				reader.ReadInt16();
				return peer.PreparedRespawn == null || (PlayerSpawnContext)reader.ReadByte() != PlayerSpawnContext.ReviveFromDeath;
			default:
				return true;
		}
	}

	private void ResendRejectedTiles(ActiveWindow source, (int Sender, int Left, int Top, int Width, int Height) area)
	{
		// 按旧列切开后分别投影。不能把旧 localX 当成新布局中刚复用的槽位。
		const int blockSize = 16;
		const int border = 3;
		int right = Math.Min(source.Width, area.Left + area.Width);
		int bottom = Math.Min(source.Height, area.Top + area.Height);
		int left = Math.Max(0, area.Left);
		while (left < right)
		{
			int start = left;
			left = Math.Min(right, start + source.ChunkWidth - start % source.ChunkWidth);
			if (!source.ContainsLocal(start, 0))
				continue;
			long globalX = source.ToGlobalX(start);
			if (!_window!.ContainsGlobal(globalX, 0))
				continue;
			int dest = _window.ToLocalX(globalX);
			int end = dest + left - start;
			for (int x = Math.Max(border, dest); x < end;)
			{
				// 原版写包时把左上角至少夹到矩形宽高，靠边时缩小分块以免错位。
				int width = Math.Min(Math.Min(x, blockSize), end - x);
				for (int y = Math.Max(border, area.Top); y < bottom;)
				{
					int height = Math.Min(Math.Min(y, blockSize), bottom - y);
					NetMessage.TrySendData(MessageID.TileSquare, area.Sender, number: x, number2: y, number3: width, number4: height);
					y += height;
				}
				x += width;
			}
		}
	}

	private bool ProjectPendingItem(InfiniteWorldPlayer peer, BinaryReader reader)
	{
		// 原版丢物品时背包已扣除。保留原版物品和模组 payload，只改 MessageBuffer 中的坐标字段。
		int index = reader.ReadInt16();
		long offset = reader.BaseStream.Position;
		float x = reader.ReadSingle();
		float y = reader.ReadSingle();
		bool valid = (uint)index <= Main.maxItems && float.IsFinite(x) && float.IsFinite(y);
		if (valid && peer.Handoff.Phase == LayoutPhase.AwaitingProjection)
		{
			int tileX = (int)Math.Floor(x / 16d);
			int tileY = (int)Math.Floor(y / 16d);
			if (peer.Handoff.Source is ActiveWindow source && source.ContainsLocal(tileX, tileY) &&
				_window!.ContainsGlobal(source.ToGlobalX(tileX), tileY))
				x += (_window.ToLocalX(source.ToGlobalX(tileX)) - tileX) * 16f;
			else if (index == Main.maxItems)
			{
				x = peer.Player.Center.X;
				y = peer.Player.Center.Y;
			}
			else
				valid = false;
		}
		if (valid && peer.Handoff.Phase == LayoutPhase.AwaitingProjection)
		{
			Span<byte> position = stackalloc byte[sizeof(float) * 2];
			BitConverter.TryWriteBytes(position, x);
			BitConverter.TryWriteBytes(position[sizeof(float)..], y);
			reader.BaseStream.Position = offset;
			reader.BaseStream.Write(position);
		}
		return valid;
	}
}
