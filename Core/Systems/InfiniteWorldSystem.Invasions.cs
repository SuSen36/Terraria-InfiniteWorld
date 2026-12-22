using System;
using System.Collections.Generic;
using System.IO;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	// NPC.SpawnNPC 使用玩家左端的像素坐标和严格小于3000的判定。
	private const int BattleRadiusPixels = 3000;
	private readonly List<Invasion> _invasions = new();
	private Invasion? _projectedInvasion;
	internal int PendingInvasionItem { get; private set; }

	private sealed class Invasion(long target, int type)
	{
		internal readonly long Target = target;
		internal readonly int Type = type;
		internal double Front;
		internal int Remaining, Initial, Warning;

		internal void Write(BinaryWriter writer)
		{
			writer.Write(Target);
			writer.Write(Type);
			writer.Write(Front);
			writer.Write(Remaining);
			writer.Write(Initial);
			writer.Write(Warning);
		}
	}

	private void ReadInvasions(BinaryReader reader)
	{
		int count = reader.ReadInt32();
		_invasions.Clear();
		for (int i = 0; i < count; i++)
		{
			Invasion battle = new(reader.ReadInt64(), reader.ReadInt32())
			{
				Front = reader.ReadDouble(), Remaining = reader.ReadInt32(),
				Initial = reader.ReadInt32(), Warning = reader.ReadInt32()
			};
			if (battle.Type <= 0 || !double.IsFinite(battle.Front) || battle.Remaining < 0 || battle.Initial < battle.Remaining)
				throw new InvalidDataException("Invalid invasion state.");
			_invasions.Add(battle);
		}
		ProjectInvasion(count == 0 ? null : _invasions[0]);
	}

	private void ProjectInvasion(Invasion? battle)
	{
		_projectedInvasion = battle;
		_invasionTargetX = battle?.Target;
		Main.invasionType = battle?.Type ?? 0;
		Main.invasionSize = battle?.Remaining ?? 0;
		Main.invasionSizeStart = battle?.Initial ?? 0;
		Main.invasionWarn = battle?.Warning ?? 0;
		Main.invasionX = battle?.Front ?? 0;
		if (battle != null)
		{
			Main.invasionProgress = battle.Initial - battle.Remaining;
			Main.invasionProgressMax = battle.Initial;
			Main.invasionProgressIcon = battle.Type + 3;
			Main.invasionProgressWave = 0;
		}
	}

	private bool BattleSpaceFree(long target)
	{
		bool free = true;
		foreach (Invasion battle in _invasions)
		{
			Int128 delta = ((Int128)battle.Target - target) * EntityTilePixels;
			if (Int128.Abs(delta) >= 2 * BattleRadiusPixels) continue;
			free = false;
			break;
		}
		return free;
	}

	private Invasion? BattleAt(float pixelX)
	{
		Invasion? match = null;
		int tile = (int)Math.Floor(pixelX / EntityTilePixels);
		if (_window != null && _window.ContainsLocal(tile, 0))
		{
			long global = _window.ToGlobalX(tile);
			foreach (Invasion battle in _invasions)
			{
				double distance = (double)((Int128)global - battle.Target) * EntityTilePixels + (pixelX - tile * EntityTilePixels);
				if (Math.Abs(distance) >= BattleRadiusPixels) continue;
				match = battle;
				break;
			}
		}
		return match;
	}

	private void StartGlobalInvasion(On_Main.orig_StartInvasion orig, int type)
	{
		int sender = Main.netMode == NetmodeID.Server ? _invasionSender : Main.myPlayer;
		_invasionSender = -1;
		if (!IsInfiniteWorld || UsesRemoteWindowState || _window == null)
			orig(type);
		else if (FindInvasionTarget(_window, sender) is long target && BattleSpaceFree(target))
		{
			Invasion? previous = _projectedInvasion;
			Main.invasionType = 0;
			_invasionTargetX = target;
			orig(type);
			if (Main.invasionType > 0)
			{
				Invasion battle = new(target, Main.invasionType)
				{
					Initial = Main.invasionSizeStart, Remaining = Main.invasionSize,
					Front = Main.invasionX, Warning = Main.invasionWarn
				};
				_invasions.Add(battle);
				_projectedInvasion = battle;
				if (Main.netMode == NetmodeID.Server) NetMessage.SendData(MessageID.WorldData);
			}
			else ProjectInvasion(previous);
		}
	}

	private void AdvanceInvasions(On_Main.orig_UpdateInvasion_Inner orig)
	{
		if (_invasions.Count == 0) orig();
		else if (!UsesRemoteWindowState)
		{
			int count = _invasions.Count;
			for (int i = 0; i < count; i++)
			{
				Invasion battle = _invasions[i];
				ProjectInvasion(battle);
				orig();
				battle.Front = Main.invasionX;
				battle.Warning = Main.invasionWarn;
				battle.Remaining = Main.invasionSize;
			}
			_invasions.RemoveAll(static battle => battle.Remaining <= 0);
			Invasion? local = Main.netMode == NetmodeID.SinglePlayer ? BattleAt(Main.LocalPlayer.position.X) : null;
			ProjectInvasion(local ?? (_invasions.Count != 0 ? _invasions[0] : null));
			if (count != _invasions.Count && Main.netMode == NetmodeID.Server) NetMessage.SendData(MessageID.WorldData);
		}
	}

	private void CreditInvasionKill(On_NPC.orig_checkDead orig, NPC npc)
	{
		if (_invasions.Count == 0 || NPC.GetNPCInvasionGroup(npc.type) <= 0) orig(npc);
		else
		{
			Invasion? previous = _projectedInvasion;
			Invasion? battle = BattleAt(npc.Center.X);
			ProjectInvasion(battle);
			try
			{
				orig(npc);
			}
			finally
			{
				if (battle != null && !UsesRemoteWindowState && battle.Remaining != Main.invasionSize)
				{
					battle.Remaining = Main.invasionSize;
					if (Main.netMode == NetmodeID.Server)
					{
						ModPacket progress = Mod.GetPacket();
						progress.Write((byte)InfiniteWorldPacketType.InvasionProgress);
						progress.Write(battle.Target);
						progress.Write(battle.Remaining);
						progress.Send();
					}
				}
				ProjectInvasion(previous);
			}
		}
	}

	private void UseInvasionItem(On_Player.orig_ItemCheck_UseEventItems orig, Player player, Item item)
	{
		if (!IsInfiniteWorld || item.type is not (ItemID.GoblinBattleStandard or ItemID.SnowGlobe or ItemID.PirateMap))
			orig(player, item);
		else if (PendingInvasionItem == 0 && _window != null && FindInvasionTarget(_window, player.whoAmI) is long target && BattleSpaceFree(target))
		{
			// 仅在原版检查物品期间放开全局互斥，生命水晶、动画、时间和音效沿用原版。
			int previous = Main.invasionType;
			bool available = player.ItemTimeIsZero;
			Main.invasionType = 0;
			try
			{
				orig(player, item);
				if (UsesRemoteWindowState && available && !player.ItemTimeIsZero) PendingInvasionItem = item.type;
			}
			finally
			{
				if (Main.invasionType == 0) Main.invasionType = previous;
			}
		}
	}

	internal void ReceiveInvasionProgress(BinaryReader reader)
	{
		long target = reader.ReadInt64();
		int remaining = reader.ReadInt32();
		foreach (Invasion battle in _invasions)
		{
			if (battle.Target != target) continue;
			battle.Remaining = remaining;
			if (BattleAt(Main.LocalPlayer.position.X) == battle)
			{
				ProjectInvasion(battle);
				Main.ReportInvasionProgress(battle.Initial - remaining, battle.Initial, battle.Type + 3, 0);
			}
			break;
		}
	}

	internal void ConfirmInvasionItem(BinaryReader reader)
	{
		int itemType = reader.ReadInt32();
		bool started = reader.ReadBoolean();
		if (UsesRemoteWindowState && PendingInvasionItem == itemType && itemType > 0)
		{
			PendingInvasionItem = 0;
			if (started && !Main.LocalPlayer.ConsumeItem(itemType))
				Mod.Logger.Warn($"Could not consume confirmed invasion item {itemType}.");
		}
	}
}
