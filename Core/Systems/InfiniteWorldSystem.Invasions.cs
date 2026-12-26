#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Terraria;
using Terraria.ID;
using Terraria.GameContent.ItemDropRules;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private delegate bool PirateMapCanDropOrig(Conditions.PirateMap condition, DropAttemptInfo info);
	private delegate bool PirateMapCanDropHook(PirateMapCanDropOrig orig, Conditions.PirateMap condition, DropAttemptInfo info);
	// NPC.SpawnNPC使用玩家左端的像素坐标和严格小于3000的判定。
	private const int BattleRadiusPixels = 3000;
	private const int BattleSpacingTiles = 3 * ChunkGeometry.DefaultWidth;
	private readonly List<Invasion> _invasions = new();
	private Invasion? _projectedInvasion;
	internal int PendingInvasionItem { get; private set; }

	private sealed class Invasion(long target, int type)
	{
		internal readonly long Target = target;
		internal readonly int Type = type;
		internal double Front;
		internal bool Arrived => Front == Main.maxTilesX / 2;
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
	}

	// 读包、刷怪与击杀结算只更新战场。界面一次选定本地目标，不能继承另一场的图标或淡出计时。
	private readonly record struct BattleProgress(long Target, int Icon, int Current, int Maximum, int Wave);
	private BattleProgress? _displayedBattle;

	private BattleProgress? LocalBattleProgress()
	{
		BattleProgress? progress = null;
		if (_initialized && !LayoutInputSuspended && Main.LocalPlayer is { active: true, dead: false } player)
		{
			Invasion? battle = BattleAt(player.position.X);
			if (battle is { Remaining: > 0, Arrived: true })
				progress = new(battle.Target, battle.Type + ArmyIcon, battle.Initial - battle.Remaining, battle.Initial, 0);
			else if (ArmyAt(player.Center.X) is { Running: true, Paused: false } army)
				progress = army.Progress;
		}
		return progress;
	}

	private void DrawLocalInvasion(On_Main.orig_DrawInvasionProgress orig)
	{
		if (!IsInfiniteWorld || Main.invasionProgressIcon > 7 || Main.invasionProgressIcon is 1 or 2 && (Main.snowMoon || Main.pumpkinMoon))
			orig();
		else if (LocalBattleProgress() is BattleProgress progress)
		{
			if (_displayedBattle?.Target != progress.Target) Main.invasionProgressAlpha = 0f;
			if (_displayedBattle != progress || Main.invasionProgressIcon != progress.Icon ||
				Main.invasionProgress != progress.Current || Main.invasionProgressWave != progress.Wave || Main.invasionProgressMax != progress.Maximum)
				Main.ReportInvasionProgress(progress.Current, progress.Maximum, progress.Icon, progress.Wave);
			_displayedBattle = progress;
			orig();
		}
		else if (_displayedBattle.HasValue || Main.invasionProgressIcon is >= ArmyIcon and <= 7)
		{
			_displayedBattle = null;
			Main.invasionProgress = -1;
			Main.invasionProgressIcon = 0;
			Main.invasionProgressDisplayLeft = 0;
			Main.invasionProgressAlpha = 0f;
			Main.invasionProgressNearInvasion = false;
		}
	}

	private bool BattleSpaceFree(long target)
	{
		// 间距独立于刷怪半径，避免调整战场密度时扩大原版刷怪或晶塔禁用范围。
		bool free = true;
		foreach (Invasion battle in _invasions)
		{
			if (Int128.Abs((Int128)battle.Target - target) >= BattleSpacingTiles) continue;
			free = false;
			break;
		}
		foreach (Army army in _armies)
		{
			if (Int128.Abs((Int128)army.Target - target) >= BattleSpacingTiles) continue;
			free = false;
			break;
		}
		return free;
	}

	private Invasion? BattleAt(float pixelX, int radiusPixels = BattleRadiusPixels)
	{
		Invasion? match = null;
		int tile = (int)Math.Floor(pixelX / EntityTilePixels);
		if (_window != null && _window.ContainsLocal(tile, 0))
		{
			long global = _window.ToGlobalX(tile);
			foreach (Invasion battle in _invasions)
			{
				double distance = (double)((Int128)global - battle.Target) * EntityTilePixels + (pixelX - tile * EntityTilePixels);
				if (Math.Abs(distance) >= radiusPixels) continue;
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
			bool arrived = false;
			for (int i = 0; i < count; i++)
			{
				Invasion battle = _invasions[i];
				ProjectInvasion(battle);
				orig();
				arrived |= !battle.Arrived && Main.invasionX == Main.maxTilesX / 2;
				battle.Front = Main.invasionX;
				battle.Warning = Main.invasionWarn;
				battle.Remaining = Main.invasionSize;
			}
			_invasions.RemoveAll(static battle => battle.Remaining <= 0);
			Invasion? local = Main.netMode == NetmodeID.SinglePlayer ? BattleAt(Main.LocalPlayer.position.X) : null;
			ProjectInvasion(local ?? (_invasions.Count != 0 ? _invasions[0] : null));
			if ((arrived || count != _invasions.Count) && Main.netMode == NetmodeID.Server) NetMessage.SendData(MessageID.WorldData);
		}
	}

	private void CreditInvasionKill(On_NPC.orig_checkDead orig, NPC npc)
	{
		using ArmyScope scope = new(this, ArmyFor(npc));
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

	private void RegisterPirateMapDropHook()
	{
		Func<DropAttemptInfo, bool> canDrop = new Conditions.PirateMap().CanDrop;
		MonoModHooks.Add(canDrop.Method, new PirateMapCanDropHook(PirateMapCanDrop));
	}

	private bool PirateMapCanDrop(PirateMapCanDropOrig orig, Conditions.PirateMap condition, DropAttemptInfo info)
	{
		if (!IsInfiniteWorld)
			return orig(condition, info);

		NPC npc = info.npc;
		return !info.IsInSimulation && npc.value > 0f && Main.hardMode &&
			(double)(npc.position.Y / EntityTilePixels) < Main.worldSurface + 10.0 &&
			IsCoastColumn((int)Math.Floor(npc.Center.X / EntityTilePixels));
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
			if (battle == _projectedInvasion) Main.invasionSize = remaining;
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
			if (started && !Main.LocalPlayer.ConsumeItem(itemType, reverseOrder: itemType == ItemID.DD2ElderCrystal))
				Mod.Logger.Warn($"Could not consume confirmed invasion item {itemType}.");
		}
	}
}
