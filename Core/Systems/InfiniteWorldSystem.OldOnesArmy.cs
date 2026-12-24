#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using MonoMod.Cil;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.Events;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.Utilities;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	// CheckArenaScore 向左右各走至多120格，FindArenaHitbox 在实体边界外再留50格。
	private const int LaneReach = 120;
	private const int ArenaPadding = 50 * EntityTilePixels;
	private const int ArmyIcon = 3;
	private const float StandRadiusPixels = 36f;
	private readonly List<Army> _armies = new();
	private Army? _activeArmy;
	private bool _armySyncPending;

	private sealed class Army(long target, int standY)
	{
		internal readonly long Target = target;
		internal readonly int StandY = standY;
		internal int Crystal = -1;
		internal BattleProgress Progress = new(target, ArmyIcon, 0, 1, 1);
		internal bool Paused, Running, Won, Lost;
		internal int Wave, Wait, Difficulty;
		internal float Kills;
		private float _points;
		private int _lastWave, _due, _dropped, _localX = -1;
		private bool _mage, _ogre, _betsy;
		private List<Vector2> _spots = new();

		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_downedDarkMageT1")]
		private static extern ref bool Mage(DD2Event? owner);
		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_downedOgreT2")]
		private static extern ref bool Ogre(DD2Event? owner);
		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_spawnedBetsyT3")]
		private static extern ref bool Betsy(DD2Event? owner);
		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_crystalsDropping_lastWave")]
		private static extern ref int LastWave(DD2Event? owner);
		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_crystalsDropping_toDrop")]
		private static extern ref int Due(DD2Event? owner);
		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_crystalsDropping_alreadyDropped")]
		private static extern ref int Dropped(DD2Event? owner);
		[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "_deadGoblinSpots")]
		private static extern ref List<Vector2> Spots(DD2Event? owner);

		// 同一操作进出各交换一次。世界首杀标记不随战场交换，仍由原版保存。
		internal void Exchange()
		{
			(Running, DD2Event.Ongoing) = (DD2Event.Ongoing, Running);
			(Won, DD2Event.WonThisRun) = (DD2Event.WonThisRun, Won);
			(Lost, DD2Event.LostThisRun) = (DD2Event.LostThisRun, Lost);
			(Difficulty, DD2Event.OngoingDifficulty) = (DD2Event.OngoingDifficulty, Difficulty);
			(Wait, DD2Event.TimeLeftBetweenWaves) = (DD2Event.TimeLeftBetweenWaves, Wait);
			(Wave, NPC.waveNumber) = (NPC.waveNumber, Wave);
			(Kills, NPC.waveKills) = (NPC.waveKills, Kills);
			(_points, NPC.totalInvasionPoints) = (NPC.totalInvasionPoints, _points);
			(_mage, Mage(null)) = (Mage(null), _mage);
			(_ogre, Ogre(null)) = (Ogre(null), _ogre);
			(_betsy, Betsy(null)) = (Betsy(null), _betsy);
			(_lastWave, LastWave(null)) = (LastWave(null), _lastWave);
			(_due, Due(null)) = (Due(null), _due);
			(_dropped, Dropped(null)) = (Dropped(null), _dropped);
			(_spots, Spots(null)) = (Spots(null), _spots);
		}

		internal void ProjectSpots(ActiveWindow? window)
		{
			if (window != null && window.ContainsGlobal(Target, StandY))
			{
				int x = window.ToLocalX(Target);
				if (_localX >= 0 && x != _localX)
				{
					Vector2 shift = new((x - _localX) * EntityTilePixels, 0);
					for (int i = 0; i < _spots.Count; i++) _spots[i] += shift;
				}
				_localX = x;
			}
		}
	}

	private readonly struct ArmyScope : IDisposable
	{
		private readonly InfiniteWorldSystem? _world;
		private readonly Army? _previous;
		private readonly (int Wave, int Wait, float Kills, bool Lost, bool Won) _before;

		internal ArmyScope(InfiniteWorldSystem world, Army? army)
		{
			if (army != null && world._activeArmy != army)
			{
				_world = world;
				_previous = world._activeArmy;
				_previous?.Exchange();
				_before = (army.Wave, army.Wait, army.Kills, army.Lost, army.Won);
				army.ProjectSpots(world._window);
				world._activeArmy = army;
				army.Exchange();
			}
		}

		public void Dispose()
		{
			if (_world != null)
			{
				Army army = _world._activeArmy!;
				army.Exchange();
				_world._activeArmy = _previous;
				_previous?.Exchange();
				if (Main.netMode == NetmodeID.Server && (_before.Wave != army.Wave || _before.Kills != army.Kills ||
					_before.Lost != army.Lost || _before.Won != army.Won || army.Wait > _before.Wait || army.Wait < _before.Wait - 1))
					_world._armySyncPending = true;
			}
		}
	}

	private Army? ArmyAt(float pixelX)
	{
		Army? match = null;
		int x = (int)Math.Floor(pixelX / EntityTilePixels);
		if (_armies.Count != 0 && _window != null && _window.ContainsLocal(x, 0))
		{
			long global = _window.ToGlobalX(x);
			foreach (Army army in _armies)
			{
				double distance = (double)((Int128)global - army.Target) * EntityTilePixels + (pixelX - x * EntityTilePixels) - EntityTilePixels / 2;
				if (Math.Abs(distance) >= BattleRadiusPixels) continue;
				match = army;
				break;
			}
		}
		return match;
	}

	private static bool IsArmyType(int type) => (uint)type < NPCID.Sets.BelongsToInvasionOldOnesArmy.Length && NPCID.Sets.BelongsToInvasionOldOnesArmy[type];

	internal void BindArmyNpc(NPC npc)
	{
		if (_activeArmy != null && IsArmyType(npc.type))
		{
			npc.GetGlobalNPC<InfiniteWorldSegmentNpc>().ArmyTarget = _activeArmy.Target;
			if (npc.type == NPCID.DD2EterniaCrystal) _activeArmy.Crystal = npc.whoAmI;
		}
	}

	private Army? ArmyFor(NPC npc)
	{
		Army? match = null;
		if (_armies.Count > 0 && IsArmyType(npc.type))
		{
			long? target = npc.GetGlobalNPC<InfiniteWorldSegmentNpc>().ArmyTarget;
			if (target == null) match = ArmyAt(npc.Center.X);
			else foreach (Army army in _armies)
			{
				if (army.Target != target) continue;
				match = army;
				break;
			}
		}
		return match;
	}

	private int ArmyNpcCount(int type, out int first)
	{
		int count = 0;
		first = -1;
		for (int i = 0; i < Main.maxNPCs; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || npc.type != type || ArmyFor(npc) != _activeArmy) continue;
			if (first < 0) first = i;
			count++;
		}
		return count;
	}

	private void RegisterArmyHooks()
	{
		On_Player.TileInteractionsUse += UseCrystalStand;
		On_DD2Event.SummonCrystalDirect += (orig, x, y, sender) =>
		{
			if (!IsInfiniteWorld || _activeArmy != null) orig(x, y, sender);
		};
		On_DD2Event.UpdateTime += UpdateArmies;
		On_DD2Event.IsStandActive += (orig, x, y) =>
		{
			Vector2 point = new Point(x, y).ToWorldCoordinates();
			return _armies.Count == 0 ? orig(x, y) : ArmyAt(point.X) is { Running: true, Paused: false, Crystal: >= 0 } army &&
				Main.npc[army.Crystal] is { active: true, type: NPCID.DD2EterniaCrystal } crystal &&
				Vector2.DistanceSquared(crystal.Bottom, point) < StandRadiusPixels * StandRadiusPixels;
		};
		On_DD2Event.CheckProgress += (orig, type) =>
		{
			if (_armies.Count == 0 || _activeArmy != null && IsArmyType(type)) orig(type);
		};
		On_NPC.VanillaHitEffect += (orig, npc, direction, damage, instant) =>
		{
			using ArmyScope scope = new(this, npc.type == NPCID.DD2Betsy ? ArmyFor(npc) : null);
			orig(npc, direction, damage, instant);
		};
		On_NPCUtils.SearchFilters.OnlyCrystal += (orig, npc) => orig(npc) && (_activeArmy == null || ArmyFor(npc) == _activeArmy);
		On_NPC.AnyNPCs += (orig, type) => _activeArmy != null && IsArmyType(type) ? ArmyNpcCount(type, out _) > 0 : orig(type);
		On_NPC.CountNPCS += (orig, type) => _activeArmy != null && IsArmyType(type) ? ArmyNpcCount(type, out _) : orig(type);
		On_NPC.FindFirstNPC += (orig, type) =>
		{
			int first;
			if (_activeArmy != null && IsArmyType(type)) ArmyNpcCount(type, out first);
			else first = orig(type);
			return first;
		};
		On_DD2Event.FindArenaHitbox += orig => { if (_armies.Count == 0) orig(); };
		On_DD2Event.ShouldBlockBuilding += BlockArmyBuilding;
		On_DD2Event.ClearAllTowersInGame += ClearArmyTowers;
		On_DD2Event.WipeEntities += WipeArmy;
		On_DD2Event.ReportEventProgress += orig => { if (_armies.Count == 0) orig(); };
		// GetInvasionStatus 在部分波次还会清理复活点，界面只能读取原版已结算的进度。
		On_Main.ReportInvasionProgress += (orig, current, maximum, icon, wave) =>
		{
			if (icon == ArmyIcon && _activeArmy != null)
			{
				BattleProgress progress = new(_activeArmy.Target, icon, current, maximum, wave);
				_armySyncPending |= progress != _activeArmy.Progress;
				_activeArmy.Progress = progress;
			}
			else orig(current, maximum, icon, wave);
		};
		// 原版这几处直接枚举 Main.npc，不经 AnyNPCs/FindFirstNPC。仅过滤其水晶、传送门比较，绝不暂时释放 NPC 槽。
		IL_NPC.VanillaAI_Inner += FilterArmyReferences;
		IL_NPC.AI_110_Betsy += FilterArmyReferences;
		IL_DD2Event.StartVictoryScene += FilterArmyReferences;
		IL_DD2Event.DropStarterCrystals += FilterArmyReferences;
		IL_DD2Event.DropMedals += FilterArmyReferences;
	}

	private void FilterArmyReferences(ILContext il)
	{
		ILCursor cursor = new(il);
		int count = 0;
		while (cursor.TryGotoNext(MoveType.Before, i => i.MatchLdfld<NPC>(nameof(NPC.type)),
			i => i.MatchLdcI4(NPCID.DD2LanePortal) || i.MatchLdcI4(NPCID.DD2EterniaCrystal)))
		{
			cursor.EmitDup();
			cursor.Index++;
			cursor.EmitDelegate<Func<NPC, int, int>>((npc, type) => _activeArmy == null || ArmyFor(npc) == _activeArmy ? type : -1);
			count++;
		}
		if (count < (il.Method.Name == "VanillaAI_Inner" ? 2 : 1))
			throw new InvalidOperationException($"Missing Old One's Army entity check in {il.Method.Name}.");
	}

	private void UseCrystalStand(On_Player.orig_TileInteractionsUse orig, Player player, int x, int y)
	{
		if (!WorldGen.InWorld(x, y) || Main.tile[x, y].TileType != TileID.ElderCrystalStand || !IsInfiniteWorld)
			orig(player, x, y);
		else if (_initialized && player.whoAmI == Main.myPlayer && PendingInvasionItem == 0 &&
			_window is ActiveWindow window && window.ContainsLocal(x, y))
		{
			player.GamepadEnableGrappleCooldown();
			if (UsesRemoteWindowState)
			{
				ModPacket request = Mod.GetPacket();
				request.Write((byte)InfiniteWorldPacketType.CrystalStand);
				request.Write(_receivedLayoutRevision);
				request.Write(window.ToGlobalX(x));
				request.Write(y);
				PendingInvasionItem = ItemID.DD2ElderCrystal;
				request.Send();
			}
			else if (TryUseStand(player, new Point(x, y)))
				player.ConsumeItem(ItemID.DD2ElderCrystal, reverseOrder: true);
		}
	}

	internal void ReceiveStandRequest(BinaryReader reader, int sender)
	{
		long revision = reader.ReadInt64();
		long global = reader.ReadInt64();
		int y = reader.ReadInt32();
		InfiniteWorldPlayer peer = Main.player[sender].GetModPlayer<InfiniteWorldPlayer>();
		bool started = IsInfiniteWorld && _initialized && _window != null && revision == _layoutRevision &&
			!peer.Handoff.Suspended && !peer.Handoff.Preparing && !peer.AwaitingRestoreAck && _window.ContainsGlobal(global, y) &&
			TryUseStand(peer.Player, new Point(_window.ToLocalX(global), y));
		ModPacket reply = Mod.GetPacket();
		reply.Write((byte)InfiniteWorldPacketType.InvasionItemResult);
		reply.Write((int)ItemID.DD2ElderCrystal);
		reply.Write(started);
		reply.Send(sender);
	}

	private bool TryUseStand(Player player, Point point)
	{
		bool started = false;
		Tile tile = Framing.GetTileSafely(point.X, point.Y);
		int x = point.X - tile.TileFrameX / 18 + 2;
		int y = point.Y - tile.TileFrameY / 18 + 3;
		if (player.active && !player.dead && tile.HasTile && tile.TileType == TileID.ElderCrystalStand &&
			player.IsInTileInteractionRange(point.X, point.Y, TileReachCheckSettings.Simple) &&
			_window != null && _window.ContainsLocal(x, y) && _window.TryGetLocalSegment(x, out int left, out int right) &&
			player.Center.ToTileCoordinates().X >= left && player.Center.ToTileCoordinates().X < right)
		{
			long target = _window.ToGlobalX(x);
			Army? existing = ArmyAt(x * EntityTilePixels);
			if (existing != null && existing.Target == target && existing.StandY == y && existing.Running && !existing.Paused)
			{
				using ArmyScope scope = new(this, existing);
				DD2Event.AttemptToSkipWaitTime();
			}
			else if (!Main.snowMoon && !Main.pumpkinMoon && player.HasItem(ItemID.DD2ElderCrystal))
				started = StartArmy(player, (target, x, y, left, right));
		}
		return started;
	}

	private bool StartArmy(Player player, (long Target, int X, int Y, int Left, int Right) stand)
	{
		int free = 0;
		for (int i = 0; i < Main.maxNPCs && free < 3; i++)
		{
			if (!Main.npc[i].active && !ReservedNpcSlots.Contains(i)) free++;
		}
		bool started = false;
		if (free < 3 || !BattleSpaceFree(stand.Target) || stand.X - LaneReach < stand.Left || stand.X + LaneReach >= stand.Right ||
			DD2Event.WouldFailSpawningHere(stand.X, stand.Y))
			DD2Event.FailureMessage(player.whoAmI);
		else
		{
			Army army = new(stand.Target, stand.Y);
			_armies.Add(army);
			using (ArmyScope scope = new(this, army))
				DD2Event.SummonCrystalDirect(stand.X, stand.Y, player.whoAmI);
			started = army.Running && army.Crystal >= 0;
			if (!started) _armies.Remove(army);
			DD2Event.Ongoing = _armies.Count != 0;
			if (started && Main.netMode == NetmodeID.Server) NetMessage.SendData(MessageID.WorldData);
		}
		return started;
	}

	private void UpdateArmies(On_DD2Event.orig_UpdateTime orig)
	{
		if (_armies.Count == 0) orig();
		else if (UsesRemoteWindowState)
		{
			foreach (Army army in _armies)
			{
				if (!army.Paused && army.Wait > 0) army.Wait--;
			}
		}
		else
		{
			int before = _armies.Count;
			foreach (Army army in _armies)
			{
				if (!army.Running) continue;
				bool paused = ReservedNpcSlots.Contains(army.Crystal);
				_armySyncPending |= paused != army.Paused;
				army.Paused = paused;
				if (paused) continue;
				using ArmyScope scope = new(this, army);
				orig();
			}
			_armies.RemoveAll(static army => !army.Running);
			DD2Event.Ongoing = _armies.Count > 0;
			if (Main.netMode == NetmodeID.Server) SyncArmyChanges(before);
		}
		if (!Main.dedServ && IsInfiniteWorld && _activeArmy == null)
		{
			Army? local = LayoutInputSuspended ? null : ArmyAt(Main.LocalPlayer.Center.X);
			DD2Event.TimeLeftBetweenWaves = local is { Paused: false } ? local.Wait : 0;
		}
	}

	private bool BlockArmyBuilding(On_DD2Event.orig_ShouldBlockBuilding orig, Vector2 position)
	{
		bool blocked = false;
		Army? army = ArmyAt(position.X);
		if (_armies.Count == 0) blocked = orig(position);
		else if (army != null && !army.Paused && army.Crystal >= 0)
		{
			Rectangle bounds = Main.npc[army.Crystal].Hitbox;
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (!npc.active || npc.type != NPCID.DD2LanePortal || ArmyFor(npc) != army) continue;
				bounds = Rectangle.Union(bounds, npc.Hitbox);
			}
			bounds.Inflate(ArenaPadding, ArenaPadding);
			blocked = bounds.Contains(position.ToPoint());
		}
		return blocked;
	}

	private void ClearArmyTowers(On_DD2Event.orig_ClearAllTowersInGame orig)
	{
		if (_activeArmy == null) orig();
		else for (int i = 0; i < Main.maxProjectiles; i++)
		{
			Projectile tower = Main.projectile[i];
			if (!tower.active || !ProjectileID.Sets.IsADD2Turret[tower.type] || ArmyAt(tower.Center.X) != _activeArmy) continue;
			tower.Kill();
		}
	}

	private void WipeArmy(On_DD2Event.orig_WipeEntities orig)
	{
		if (_armies.Count == 0) orig();
		else if (_activeArmy != null && !UsesRemoteWindowState)
		{
			// 原版114号包会让所有客户端清空所有战场。只同步本战场实际移除的实体和物品。
			DD2Event.ClearAllTowersInGame();
			for (int i = 0; i < Main.maxNPCs; i++)
			{
				NPC npc = Main.npc[i];
				if (!npc.active || !NPCID.Sets.BelongsToInvasionOldOnesArmy[npc.type] || ArmyFor(npc) != _activeArmy) continue;
				npc.active = false;
				if (Main.netMode == NetmodeID.Server) NetMessage.SendData(MessageID.SyncNPC, number: i);
			}
			foreach (int index in Chest.GetCurrentlyOpenChests())
			{
				if ((uint)index >= Main.maxChests || Main.chest[index] is not Chest chest || ArmyAt(chest.x * EntityTilePixels) != _activeArmy) continue;
				for (int j = 0; j < chest.item.Length; j++)
				{
					if (chest.item[j].type != ItemID.DD2EnergyCrystal) continue;
					chest.item[j].TurnToAir();
					if (Main.netMode == NetmodeID.Server) NetMessage.SendData(MessageID.SyncChestItem, number: index, number2: j);
				}
			}
		}
	}

	public override bool HijackSendData(int whoAmI, int msgType, int remoteClient, int ignoreClient, NetworkText? text,
		int number, float number2, float number3, float number4, int number5, int number6, int number7) =>
		_activeArmy != null && msgType is MessageID.WorldData or MessageID.CrystalInvasionSendWaitTime ||
		_armies.Count != 0 && msgType == MessageID.InvasionProgressReport && number3 == ArmyIcon;

	private void SyncArmyChanges(int before)
	{
		if (_armies.Count != before) NetMessage.SendData(MessageID.WorldData);
		else if (_armySyncPending)
		{
			ModPacket packet = Mod.GetPacket();
			packet.Write((byte)InfiniteWorldPacketType.ArmyProgress);
			WriteArmies(packet);
			packet.Send();
		}
		_armySyncPending = false;
	}

	private void WriteArmies(BinaryWriter writer)
	{
		writer.Write((byte)_armies.Count);
		foreach (Army army in _armies)
		{
			writer.Write(army.Target);
			writer.Write(army.StandY);
			writer.Write((byte)army.Crystal);
			writer.Write(army.Paused);
			writer.Write(army.Difficulty);
			writer.Write(army.Wave);
			writer.Write(army.Kills);
			writer.Write(army.Progress.Current);
			writer.Write(army.Progress.Maximum);
			writer.Write(army.Progress.Wave);
			writer.Write(army.Wait);
			writer.Write(army.Won);
			writer.Write(army.Lost);
		}
	}

	internal void ReadArmies(BinaryReader reader)
	{
		int count = reader.ReadByte();
		for (int i = 0; i < count; i++)
		{
			long target = reader.ReadInt64();
			int y = reader.ReadInt32();
			if (i == _armies.Count) _armies.Add(new Army(target, y));
			else if (_armies[i].Target != target || _armies[i].StandY != y) _armies[i] = new Army(target, y);
			Army army = _armies[i];
			army.Crystal = reader.ReadByte();
			army.Paused = reader.ReadBoolean();
			army.Difficulty = reader.ReadInt32();
			army.Wave = reader.ReadInt32();
			army.Kills = reader.ReadSingle();
			army.Progress = new(target, ArmyIcon, reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
			army.Wait = reader.ReadInt32();
			army.Won = reader.ReadBoolean();
			army.Lost = reader.ReadBoolean();
			army.Running = true;
			if (army.Crystal >= Main.maxNPCs || (uint)y >= Main.maxTilesY || army.Difficulty is < 1 or > 3 || !float.IsFinite(army.Kills))
				throw new InvalidDataException("Invalid Old One's Army state.");
		}
		if (count < _armies.Count) _armies.RemoveRange(count, _armies.Count - count);
		DD2Event.Ongoing = count != 0;
	}
}
