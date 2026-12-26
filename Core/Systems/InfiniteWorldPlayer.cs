using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.Compat;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

internal readonly record struct ReturnPoint(long X, float Offset, float Y)
{
	private const int TilePixels = 16;

	internal static ReturnPoint? Capture(ActiveWindow window, Vector2 position)
	{
		int x = (int)MathF.Floor(position.X / TilePixels);
		int y = (int)MathF.Floor(position.Y / TilePixels);
		ReturnPoint? point = null;
		if (window.ContainsLocal(x, y))
		{
			float offset = position.X - x * TilePixels;
			point = new ReturnPoint(window.ToGlobalX(x), offset, position.Y);
		}
		return point;
	}

	internal bool TryProject(ActiveWindow window, out Vector2 position)
	{
		int tileY = (int)MathF.Floor(Y / TilePixels);
		bool visible = window.ContainsGlobal(X, tileY);
		position = default;
		if (visible)
		{
			int localX = window.ToLocalX(X);
			position = new Vector2(localX * TilePixels + Offset, Y);
		}
		return visible;
	}
}

internal readonly record struct ReturnPortal(ReturnPoint Origin, ReturnPoint Home, long? DepartureLeft = null)
{
	// 原版PlayerControls只用一个存在位发送两端，渲染器也用去程端判断是否绘制回程门。
	internal static readonly Vector2 Hidden = new(-4096f, -4096f);

	internal void Project(Player player, ActiveWindow window)
	{
		bool showOrigin = Origin.TryProject(window, out Vector2 origin);
		bool showHome = Home.TryProject(window, out Vector2 home);
		Vector2? hidden = showOrigin || showHome ? Hidden : null;
		player.PotionOfReturnOriginalUsePosition = showOrigin ? origin : hidden;
		player.PotionOfReturnHomePosition = showHome ? home : hidden;
	}
}

internal enum LayoutPhase : byte
{
	Active,
	Preparing,
	Prepared,
	AwaitingProjection,
	AwaitingAcknowledgment
}

// 同一条有序连接只允许一次换列。准备确认绑定发起tick，投影和完成确认绑定发布版本。
internal readonly record struct LayoutHandoff(LayoutPhase Phase, uint Started, long Revision)
{
	// 仅引用发布前的共享布局，其他段继续换列时仍可解释这个连接已经发出的旧坐标。
	internal ActiveWindow? Source { get; init; }
	internal bool Preparing => Phase is LayoutPhase.Preparing or LayoutPhase.Prepared;
	internal bool Published => Phase is LayoutPhase.AwaitingProjection or LayoutPhase.AwaitingAcknowledgment;
	internal bool Suspended => Phase == LayoutPhase.Prepared || Published;

	internal LayoutHandoff Confirm(InfiniteWorldPacketType signal, long value)
	{
		return (Phase, signal) switch
		{
			(LayoutPhase.Preparing, InfiniteWorldPacketType.LayoutPrepared) when value == Started
				=> this with { Phase = LayoutPhase.Prepared },
			(LayoutPhase.AwaitingProjection, InfiniteWorldPacketType.LayoutProjected) when value == Revision
				=> this with { Phase = LayoutPhase.AwaitingAcknowledgment, Source = null },
			(LayoutPhase.AwaitingAcknowledgment, InfiniteWorldPacketType.LayoutAcknowledged) when value == Revision
				=> default,
			_ => this
		};
	}
}

/// <summary>
/// 无限世界玩家扩展。管理玩家在全局坐标系中的位置保存/恢复，
/// 以及多人模式下的位置同步。
/// </summary>
public sealed class InfiniteWorldPlayer : ModPlayer
{
	private const double PositionSyncPixels = 64d;
	private const string HasPositionKey = "hasInfiniteWorldPosition";
	private const string GlobalPixelXKey = "infiniteWorldGlobalPixelX";
	private const string PixelYKey = "infiniteWorldPixelY";
	private const string WorldUniqueIdKey = "infiniteWorldPositionWorldUniqueId";
	private const string BedSpawnEntriesKey = "infiniteWorldBedSpawnEntries";
	private const string BedSpawnWorldUniqueIdKey = "worldUniqueId";
	private const string BedSpawnGlobalXKey = "globalTileX";
	private const string BedSpawnYKey = "tileY";
	private bool _hasSavedPosition;
	private double _savedGlobalPixelX;
	private float _savedPixelY;
	private string _savedWorldUniqueId = string.Empty;
	private bool _restoredPosition;
	private bool _enteredWorld;
	private bool _requestedServerRestore;
	private ulong _nextRestoreRequest;
	private InfiniteWorldPlayerSyncState _restoreResult;
	private long _restoreRevision;
	private ReturnPoint? _lastDeath;

	internal bool AwaitingRestoreAck { get; set; }
	internal InfiniteWorldPlayerSyncState? JoinTarget { get; set; }
	internal bool JoinPlaced { get; set; }
	private InfiniteWorldPlayerSyncState _netState;
	internal InfiniteWorldPlayerSyncState RemotePosition => _netState;
	private readonly Dictionary<string, (long GlobalX, int TileY)> _bedSpawnsByWorld = new();

	internal RespawnDestination? PreparedRespawn { get; set; }
	internal ReturnPortal? Portal { get; set; }
	internal ReturnPoint? GravePoint { get; set; }
	internal GraveTrip? GraveTransfer { get; set; }
	internal (uint Id, ReturnPoint Origin, RespawnDestination? Result)? PotionTransfer { get; set; }
	internal RespawnRequest? PendingRespawn { get; set; }
	internal LayoutHandoff Handoff { get; set; }
	internal uint JoinStarted { get; set; }
	internal uint? LastRespawnSectionRequest { get; set; }

	public override void Initialize()
	{
		AwaitingRestoreAck = false;
		JoinTarget = null;
		JoinPlaced = false;
		_enteredWorld = false;
		_lastDeath = null;
		PreparedRespawn = null;
		Handoff = default;
		JoinStarted = 0;
		PotionTransfer = null;
		GravePoint = null;
		GraveTransfer = null;
		Portal = null;
		PendingRespawn = null;
		LastRespawnSectionRequest = null;
		_hasSavedPosition = false;
		_savedGlobalPixelX = 0d;
		_savedPixelY = 0f;
		_savedWorldUniqueId = string.Empty;
		_restoredPosition = false;
		_requestedServerRestore = false;
		_netState = default;
		_bedSpawnsByWorld.Clear();
	}

	public override void SaveData(TagCompound tag)
	{
		if (Player.whoAmI != Main.myPlayer)
		{
			return;
		}

		if (TryUpdateSavedPosition())
		{
			tag[HasPositionKey] = true;
			tag[GlobalPixelXKey] = _savedGlobalPixelX;
			tag[PixelYKey] = _savedPixelY;
			tag[WorldUniqueIdKey] = _savedWorldUniqueId;
		}

		if (_bedSpawnsByWorld.Count > 0)
		{
			tag[BedSpawnEntriesKey] = _bedSpawnsByWorld.Select(entry => new TagCompound
			{
				[BedSpawnWorldUniqueIdKey] = entry.Key,
				[BedSpawnGlobalXKey] = entry.Value.GlobalX,
				[BedSpawnYKey] = entry.Value.TileY,
			}).ToList();
		}
	}

	public override void LoadData(TagCompound tag)
	{
		_hasSavedPosition = tag.ContainsKey(HasPositionKey) && tag.GetBool(HasPositionKey)
			&& tag.TryGet(GlobalPixelXKey, out _savedGlobalPixelX)
			&& tag.TryGet(PixelYKey, out _savedPixelY)
			&& double.IsFinite(_savedGlobalPixelX) && float.IsFinite(_savedPixelY);
		_savedWorldUniqueId = tag.ContainsKey(WorldUniqueIdKey) ? tag.GetString(WorldUniqueIdKey) : string.Empty;
		_enteredWorld = false;
		_restoredPosition = false;
		_requestedServerRestore = false;
		_bedSpawnsByWorld.Clear();
		if (tag.ContainsKey(BedSpawnEntriesKey))
		{
			foreach (TagCompound entry in tag.GetList<TagCompound>(BedSpawnEntriesKey))
			{
				if (!entry.ContainsKey(BedSpawnWorldUniqueIdKey)
					|| !entry.ContainsKey(BedSpawnGlobalXKey)
					|| !entry.ContainsKey(BedSpawnYKey))
				{
					continue;
				}

				_bedSpawnsByWorld[entry.GetString(BedSpawnWorldUniqueIdKey)] = (entry.GetLong(BedSpawnGlobalXKey), entry.GetInt(BedSpawnYKey));
			}
		}
	}

	public override void SyncPlayer(int toWho, int fromWho, bool newPlayer)
	{
		InfiniteWorldPlayerSyncState state = GetCurrentSyncState();
		if (state.HasPosition || Main.netMode == NetmodeID.Server)
		{
			InfiniteWorldNet.SendPlayerPosition(Player.whoAmI, state, toWho, fromWho);
		}

		// newPlayer只在加入方客户端为真。服务端首次广播该玩家时，fromWho才是被排除的加入者；反向补发老玩家不能重复发索引。
		if (Main.netMode == NetmodeID.Server && toWho == -1 && fromWho == Player.whoAmI &&
			(uint)fromWho < Main.maxPlayers && Netplay.Clients[fromWho].State == InfiniteWorldSystem.PlayingState)
		{
			InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
			if (world.IsInfiniteWorld)
				world.SendPylonIndex(fromWho);
		}

		if (Main.netMode == NetmodeID.Server && newPlayer && ModContent.GetInstance<InfiniteWorldSystem>().TryGetWindowState(out InfiniteWorldWindowSyncState windowState))
		{
			InfiniteWorldNet.SendWindowState(windowState, toWho);
			if (windowState.IsInfiniteWorld)
			{
				ModContent.GetInstance<InfiniteWorldSystem>().SendTownRoster(toWho);
				ImproveGameCompat.Instance?.Send(windowState.Revision, toWho);
			}
		}
	}

	public override void SetControls()
	{
		if (Main.netMode == NetmodeID.MultiplayerClient && Player.whoAmI == Main.myPlayer &&
			ModContent.GetInstance<InfiniteWorldSystem>().LayoutInputSuspended)
		{
			Player.controlUseItem = false;
			Player.controlUseTile = false;
		}
	}

	public override bool PreItemCheck()
	{
		// 暂停已开始的物品动画，避免客户端在布局交接期间继续消耗放置材料。
		return Main.netMode != NetmodeID.MultiplayerClient || Player.whoAmI != Main.myPlayer ||
			!ModContent.GetInstance<InfiniteWorldSystem>().LayoutInputSuspended;
	}

	public override void CopyClientState(ModPlayer targetCopy)
	{
		InfiniteWorldPlayer clone = (InfiniteWorldPlayer)targetCopy;
		// 每帧只走几像素的玩家也要在累计越过阈值后广播，不能只比较相邻两帧。
		clone._netState = _netState;
	}

	public override void SendClientChanges(ModPlayer clientPlayer)
	{
		if (Main.netMode != NetmodeID.MultiplayerClient || Player.whoAmI != Main.myPlayer)
		{
			return;
		}

		InfiniteWorldPlayer oldPlayer = (InfiniteWorldPlayer)clientPlayer;
		InfiniteWorldPlayerSyncState current = GetCurrentSyncState();
		if (InfiniteWorldNet.NeedsPlayerPositionSync(current, oldPlayer._netState, PositionSyncPixels))
		{
			InfiniteWorldNet.SendPlayerPosition(Player.whoAmI, current);
			_netState = current;
		}
	}

	public override void PlayerDisconnect()
	{
		_lastDeath = null;
		_netState = default;
		PendingRespawn = null;
		PreparedRespawn = null;
		LastRespawnSectionRequest = null;
	}

	public override void OnEnterWorld()
	{
		// tML在本机发出PlayerSpawn并完成临时落点后才调用这里。WorldData可能更早到达。
		_enteredWorld = true;
		if (_lastDeath.HasValue)
			Player.showLastDeath = false;
		_lastDeath = null;
		PotionTransfer = null;
		GravePoint = null;
		GraveTransfer = null;
		Portal = null;
		_restoredPosition = Player.dead;
		_requestedServerRestore = false;
		_nextRestoreRequest = 0;
		_restoreResult = default;
		PreparedRespawn = null;
		PendingRespawn = null;
		LastRespawnSectionRequest = null;
	}

	public override void Kill(double damage, int hitDirection, bool pvp, PlayerDeathReason damageSource)
	{
		// KillMe已记录死亡瞬间的中心；不能用重生后的玩家位置，也不能复用会被药水消耗的GravePoint。
		_lastDeath = null;
		if (Player.showLastDeath && ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window))
		{
			_lastDeath = ReturnPoint.Capture(window, Player.lastDeathPostion);
			Player.showLastDeath = _lastDeath.HasValue;
		}
	}

	internal void ProjectWorldPoints(ActiveWindow window)
	{
		Portal?.Project(Player, window);
		if (_lastDeath is ReturnPoint point)
		{
			// 离窗只隐藏原版标记，保留全局真值和原版死亡时间。
			Player.showLastDeath = point.TryProject(window, out Vector2 center);
			if (Player.showLastDeath)
				Player.lastDeathPostion = center;
		}
	}

	public override void UpdateDead()
	{
		if (AwaitingRestoreAck || (_enteredWorld && !_restoredPosition))
		{
			// 死亡后的落点由重生握手决定，迟到的入场回复不能覆盖它。
			AwaitingRestoreAck = false;
			JoinTarget = null;
			JoinPlaced = false;
			_restoredPosition = true;
			_requestedServerRestore = false;
			_restoreResult = default;
		}

		// tML在原版扣减计时器之前调用这里。提前预热，不修改计时器，也不替原版触发复活。
		if (_enteredWorld && Main.netMode == NetmodeID.MultiplayerClient && Player.whoAmI == Main.myPlayer &&
			Player.difficulty != PlayerDifficultyID.Hardcore && !Player.ghost)
		{
			InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
			if (system.IsInfiniteWorld && !PendingRespawn.HasValue && !PreparedRespawn.HasValue)
				system.RequestRespawn(this, useBed: true);
		}
	}

	public override void PostUpdate()
	{
		if (Player.whoAmI != Main.myPlayer)
		{
			return;
		}

		if (_enteredWorld && !_restoredPosition && Main.netMode == NetmodeID.MultiplayerClient
			&& (_restoreResult.HasPosition || Main.GameUpdateCount >= _nextRestoreRequest))
			TryRestoreSavedSpawnPlacement(ModContent.GetInstance<InfiniteWorldSystem>());
		TryUpdateSavedPosition();
	}

	internal void ReceiveNetPosition(InfiniteWorldPlayerSyncState state)
	{
		// 常规广播也可能携带入场临时坐标，不能作为本机恢复应答。
		if (Main.netMode == NetmodeID.MultiplayerClient && Player.whoAmI != Main.myPlayer)
		{
			_netState = state;
			InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
			if (system.TryGetWindowState(out InfiniteWorldWindowSyncState windowState) && windowState.Initialized)
				InfiniteWorldNet.ApplyPlayerState(Player, state, windowState.Layout!);
		}
	}

	internal void ReceiveRestoreResult(InfiniteWorldPlayerSyncState result, long revision)
	{
		if (_requestedServerRestore && !_restoredPosition && !Player.dead)
		{
			if (result.HasPosition)
			{
				_restoreResult = result;
				_restoreRevision = revision;
				TryRestoreSavedSpawnPlacement(ModContent.GetInstance<InfiniteWorldSystem>());
			}
			else
			{
				_nextRestoreRequest = Main.GameUpdateCount + InfiniteWorldSystem.RespawnRetryTicks;
			}
		}
	}

	internal bool TryGetInfiniteBedSpawn(out long globalTileX, out int tileY)
	{
		if (_bedSpawnsByWorld.TryGetValue(GetWorldUniqueId(), out (long GlobalX, int TileY) bedSpawn))
		{
			globalTileX = bedSpawn.GlobalX;
			tileY = bedSpawn.TileY;
			return true;
		}

		globalTileX = 0L;
		tileY = 0;
		return false;
	}

	internal bool TryGetSavedPositionForCurrentWorld(out double globalPixelX, out float pixelY)
	{
		if (_hasSavedPosition && _savedWorldUniqueId == GetWorldUniqueId())
		{
			globalPixelX = _savedGlobalPixelX;
			pixelY = _savedPixelY;
			return true;
		}

		globalPixelX = 0d;
		pixelY = 0f;
		return false;
	}

	internal void TryRestoreSavedSpawnPlacement(InfiniteWorldSystem system)
	{
		if (Main.netMode == NetmodeID.Server && Netplay.Clients[Player.whoAmI].State == InfiniteWorldSystem.JoiningState)
		{
			AwaitingRestoreAck = !Player.dead;
			JoinStarted = Main.GameUpdateCount;
			JoinTarget = null;
			JoinPlaced = false;
		}
		else if (Player.whoAmI == Main.myPlayer && _enteredWorld && !_restoredPosition && Player.active && !Player.dead && system.IsInfiniteWorld)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				RequestServerRestore(system);
			}
			else if (!TryGetSavedPositionForCurrentWorld(out double globalPixelX, out float pixelY)
				|| (system.TryCapturePlayerPosition(Player, out double currentX, out float currentY)
				&& Math.Abs(currentX - globalPixelX) <= 8d && Math.Abs(currentY - pixelY) <= 8f))
			{
				_restoredPosition = true;
			}
			else
			{
				_restoredPosition = system.TryRestorePlayerPosition(Player, globalPixelX, pixelY);
			}
		}
	}

	internal void SetInfiniteBedSpawn(long globalTileX, int tileY)
	{
		string worldUniqueId = GetWorldUniqueId();
		if (string.IsNullOrEmpty(worldUniqueId))
		{
			return;
		}

		_bedSpawnsByWorld[worldUniqueId] = (globalTileX, tileY);
	}

	internal void ClearInfiniteBedSpawn()
	{
		string worldUniqueId = GetWorldUniqueId();
		if (string.IsNullOrEmpty(worldUniqueId))
		{
			return;
		}

		_bedSpawnsByWorld.Remove(worldUniqueId);
	}

	private bool TryUpdateSavedPosition()
	{
		if (!_restoredPosition)
		{
			return _hasSavedPosition;
		}

		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.TryCapturePlayerPosition(Player, out double globalPixelX, out float pixelY))
		{
			return _hasSavedPosition;
		}

		_savedGlobalPixelX = globalPixelX;
		_savedPixelY = pixelY;
		_savedWorldUniqueId = GetWorldUniqueId();
		_hasSavedPosition = true;
		return true;
	}

	private InfiniteWorldPlayerSyncState GetCurrentSyncState()
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		return system.TryCapturePlayerPosition(Player, out double globalPixelX, out float pixelY)
			? new InfiniteWorldPlayerSyncState(true, globalPixelX, pixelY)
			: default;
	}

	private void RequestServerRestore(InfiniteWorldSystem system)
	{
		if (_restoreResult.HasPosition && system.TryApplyJoinResult(this, (_restoreResult, _restoreRevision)))
		{
			_restoredPosition = true;
			_requestedServerRestore = false;
			_restoreResult = default;
			TryUpdateSavedPosition();
			ModPacket ack = Mod.GetPacket();
			ack.Write((byte)InfiniteWorldPacketType.PlayerRestoreApplied);
			ack.Send();
		}
		else if (Main.GameUpdateCount >= _nextRestoreRequest && Netplay.Connection.State == InfiniteWorldSystem.PlayingState
			&& system.TryGetWindowState(out InfiniteWorldWindowSyncState window, refreshBoundaryCoverage: false) && window.Initialized)
		{
			bool saved = TryGetSavedPositionForCurrentWorld(out double globalX, out float y);
			_requestedServerRestore = true;
			_nextRestoreRequest = Main.GameUpdateCount + InfiniteWorldSystem.RespawnRetryTicks;
			InfiniteWorldNet.SendPlayerRestorePosition(Player.whoAmI, new InfiniteWorldPlayerSyncState(saved, globalX, y));
		}
	}

	private static string GetWorldUniqueId()
	{
		WorldFileData worldData = Main.ActiveWorldFileData;
		return worldData == null ? string.Empty : worldData.UniqueId.ToString();
	}
}
