#nullable enable

using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	// 实例始终归 Main.npc 原槽。这里只保留跨布局投影所需的锚点，不克隆 NPC 或重建 ModNPC。
	private readonly record struct NpcAnchor(NPC Entity, ModNPC? Instance, int Slot, int Type, long X, int LocalX, bool MechQueen);

	private sealed class NpcGroup
	{
		internal readonly List<NpcAnchor> Members = new();
		internal long Left = long.MaxValue;
		internal long Right = long.MinValue;
		internal readonly uint Started = Main.GameUpdateCount;
		internal int Lifetime = int.MaxValue;
		internal bool Mapped = true;
	}

	private readonly List<NpcGroup> _suspendedNpcGroups = new();
	internal readonly HashSet<int> ReservedNpcSlots = new();
	private readonly HashSet<int> _incomingNpcSlots = new();
	private readonly List<NpcProjection> _npcProjections = new();

	private void ClearNpcProjections()
	{
		// 换世界时 Main.npc 可能已经重建，只清理本系统持有的运行时引用。
		_suspendedNpcGroups.Clear();
		ReservedNpcSlots.Clear();
		_incomingNpcSlots.Clear();
		_npcProjections.Clear();
	}

	private int SelectUnreservedNpcSlot(On_NPC.orig_GetAvailableNPCSlot orig, int type, int start)
	{
		int slot = orig(type, start);
		if (ReservedNpcSlots.Contains(slot))
		{
			// 与原版保持相同的扫描方向、下界和空槽优先级。仅当原版选中挂起槽时回退。
			bool reverse = type >= 0 && NPCID.Sets.SpawnFromLastEmptySlot[type];
			int end = reverse ? start : Main.maxNPCs;
			int replaceable = -1;
			slot = -1;
			for (int i = reverse ? Main.maxNPCs - 1 : start; i != end; i += reverse ? -1 : 1)
			{
				if (ReservedNpcSlots.Contains(i))
					continue;
				if (!Main.npc[i].active)
				{
					slot = i;
					break;
				}
				if (replaceable < 0 && Main.npc[i].CanBeReplacedByOtherNPCs)
					replaceable = i;
			}
			if (slot < 0)
				slot = replaceable;
		}
		return slot;
	}

	private static int LinkedNpcSlot(NPC npc)
	{
		// ai 是无类型浮点数组，只读原版明确用作父槽位的字段，不把计时器和坐标猜成索引。
		int parentType = npc.type switch
		{
			NPCID.GolemHead or NPCID.GolemHeadFree or NPCID.GolemFistLeft or NPCID.GolemFistRight => NPCID.Golem,
			NPCID.PlanterasHook or NPCID.PlanterasTentacle => NPCID.Plantera,
			NPCID.Creeper => NPCID.BrainofCthulhu,
			NPCID.WallofFleshEye or NPCID.TheHungry => NPCID.WallofFlesh,
			NPCID.SkeletronHand => NPCID.SkeletronHead,
			NPCID.PrimeCannon or NPCID.PrimeSaw or NPCID.PrimeVice or NPCID.PrimeLaser => NPCID.SkeletronPrime,
			NPCID.MoonLordHead or NPCID.MoonLordHand or NPCID.MoonLordFreeEye => NPCID.MoonLordCore,
			_ => -1
		};
		int parent = parentType switch
		{
			NPCID.Golem => NPC.golemBoss,
			NPCID.Plantera => NPC.plantBoss,
			NPCID.BrainofCthulhu => NPC.crimsonBoss,
			NPCID.WallofFlesh => Main.wofNPCIndex,
			NPCID.SkeletronHead or NPCID.SkeletronPrime => (int)npc.ai[1],
			NPCID.MoonLordCore => (int)npc.ai[3],
			_ => npc.realLife
		};
		// 新生成的主体第一次 AI 前，原版全局索引还可能是 -1。
		if (parentType >= 0 && ((uint)parent >= Main.maxNPCs || !Main.npc[parent].active || Main.npc[parent].type != parentType))
			parent = NPC.FindFirstNPC(parentType);
		if (npc.type is NPCID.EaterofWorldsBody or NPCID.EaterofWorldsTail)
		{
			int previous = (int)npc.ai[1];
			if ((uint)previous < Main.maxNPCs && Main.npc[previous].type is NPCID.EaterofWorldsHead or NPCID.EaterofWorldsBody)
				parent = previous;
		}
		if (parent < 0 && npc.ModNPC != null && npc.TryGetGlobalNPC(out InfiniteWorldSegmentNpc link) &&
			link.SpawnParent is NPC source && (uint)source.whoAmI < Main.maxNPCs && Main.npc[source.whoAmI] == source)
			parent = source.whoAmI;
		return parent;
	}

	private void ProjectNpcGroups(ActiveWindow previous, ActiveWindow next)
	{
		_npcProjections.Clear();
		Span<int> roots = stackalloc int[Main.maxNPCs];
		roots.Fill(-1);
		for (int i = 0; i < Main.maxNPCs; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || npc.life <= 0)
				continue;
			Army? army = ArmyFor(npc);
			int parent = army?.Crystal ?? LinkedNpcSlot(npc);
			if ((uint)parent >= Main.maxNPCs || !Main.npc[parent].active || Main.npc[parent].life <= 0)
				parent = i;
			if (army == null && parent == i && !npc.boss && npc.type != NPCID.EaterofWorldsHead)
				continue;
			if (roots[i] < 0) roots[i] = i;
			if (roots[parent] < 0) roots[parent] = parent;
			int child = i;
			while (roots[child] != child) child = roots[child];
			while (roots[parent] != parent) parent = roots[parent];
			roots[child] = parent;
		}

		Dictionary<int, NpcGroup> groups = new();
		for (int i = 0; i < roots.Length; i++)
		{
			if (roots[i] < 0)
				continue;
			int root = roots[i];
			while (roots[root] != root) root = roots[root];
			if (!groups.TryGetValue(root, out NpcGroup? group))
				groups.Add(root, group = new());
			NPC npc = Main.npc[i];
			int x = (int)Math.Floor((double)npc.position.X / EntityTilePixels);
			// 已由 tML 持久化的 NPC 仍走区块路径，避免同一实体同时拥有两个恢复来源。
			if (!previous.TryGetLocalSegment(x, out _, out int end) || NPCLoader.SavesAndLoads(npc))
			{
				group.Mapped = false;
				continue;
			}
			int right = (int)Math.Ceiling(((double)npc.position.X + npc.width) / EntityTilePixels) - 1;
			long globalX = previous.ToGlobalX(x);
			group.Left = Math.Min(group.Left, globalX);
			group.Right = Math.Max(group.Right, previous.ToGlobalX(Math.Clamp(right, x, end - 1)));
			group.Members.Add(new(npc, npc.ModNPC, i, npc.type, globalX, x, NPC.mechQueen == i));
			if (npc.type == NPCID.DD2EterniaCrystal && ArmyFor(npc) is Army arena)
			{
				// 水晶首帧尚未生成两端的传送门，也必须确保寻路不会跨过复合窗口的断点。
				group.Left = Math.Min(group.Left, arena.Target - LaneReach);
				group.Right = Math.Max(group.Right, arena.Target + LaneReach);
			}
			if (i == root || npc.boss)
				group.Lifetime = Math.Min(group.Lifetime, Math.Max(1, npc.timeLeft));
		}

		foreach (NpcGroup group in groups.Values)
		{
			if (!group.Mapped)
				continue;
			if (next.ContainsGlobalRange(group.Left, group.Right))
			{
				foreach (NpcAnchor member in group.Members)
					SetNpcIndex(member.Entity, true);
				// 客户端预测可能让一个部件先越过边界，整组仍以本次服务端投影为准。
				if (Main.netMode == NetmodeID.Server)
					QueueNpcProjection(group, next);
				continue;
			}
			_suspendedNpcGroups.Add(group);
			foreach (NpcAnchor member in group.Members)
			{
				ReservedNpcSlots.Add(member.Slot);
				member.Entity.active = false;
				SetNpcIndex(member.Entity, false);
			}
			if (Main.netMode == NetmodeID.Server)
				QueueNpcProjection(group, null);
		}
	}

	private void QueueNpcProjection(NpcGroup group, ActiveWindow? destination)
	{
		foreach (NpcAnchor member in group.Members)
		{
			NPC npc = member.Entity;
			float x = 0f;
			if (destination != null)
				x = npc.position.X + (destination.ToLocalX(member.X) - member.LocalX) * EntityTilePixels;
			_npcProjections.Add(new((byte)member.Slot, member.Type, destination != null, member.MechQueen, x, npc.realLife));
		}
	}

	private void UpdateSuspendedNpcs(ActiveWindow? next)
	{
		for (int i = _suspendedNpcGroups.Count - 1; i >= 0; i--)
		{
			NpcGroup group = _suspendedNpcGroups[i];
			uint elapsed = unchecked(Main.GameUpdateCount - group.Started);
			bool expired = elapsed >= group.Lifetime;
			if (!expired && (next == null || !next.ContainsGlobalRange(group.Left, group.Right)))
				continue;

			// 先验证整个批次。若第三方绕开原版分配器重用槽位，不覆盖新实例，也不恢复半个身体。
			bool restore = !expired && CanRestoreNpcGroup(group);
			if (restore && Main.netMode == NetmodeID.Server)
				QueueNpcProjection(group, next);
			foreach (NpcAnchor member in group.Members)
			{
				ReservedNpcSlots.Remove(member.Slot);
				if (!restore)
					continue;
				NPC npc = member.Entity;
				MoveNpcProjection(npc, (next!.ToLocalX(member.X) - member.LocalX) * EntityTilePixels);
				npc.timeLeft = Math.Max(1, npc.timeLeft - (int)elapsed);
				npc.active = true;
				SetNpcIndex(npc, true);
				if (member.MechQueen) NPC.mechQueen = member.Slot;
			}
			_suspendedNpcGroups.RemoveAt(i);
		}
	}

	private bool CanRestoreNpcGroup(NpcGroup group)
	{
		bool valid = true;
		foreach (NpcAnchor member in group.Members)
		{
			NPC npc = Main.npc[member.Slot];
			if (npc != member.Entity || npc.ModNPC != member.Instance || npc.active || npc.type != member.Type ||
				npc.whoAmI != member.Slot || npc.life <= 0)
			{
				Mod.Logger.Warn($"NPC slot {member.Slot} changed while suspended. Discarding its projection group.");
				valid = false;
				break;
			}
			// 允许同类型模组 Boss 共存，但不能用旧战斗覆盖新战斗的原版单例索引。
			if ((npc.type is NPCID.Golem or NPCID.Plantera or NPCID.BrainofCthulhu or NPCID.WallofFlesh or NPCID.Deerclops
				|| member.MechQueen) && NPC.AnyNPCs(npc.type))
			{
				valid = false;
				break;
			}
		}
		return valid;
	}

	private static void SetNpcIndex(NPC npc, bool active)
	{
		int slot = npc.whoAmI;
		int index = active ? slot : -1;
		if (npc.type == NPCID.Golem && (active || NPC.golemBoss == slot)) NPC.golemBoss = index;
		else if (npc.type == NPCID.Plantera && (active || NPC.plantBoss == slot)) NPC.plantBoss = index;
		else if (npc.type == NPCID.BrainofCthulhu && (active || NPC.crimsonBoss == slot)) NPC.crimsonBoss = index;
		else if (npc.type == NPCID.WallofFlesh && (active || Main.wofNPCIndex == slot)) Main.wofNPCIndex = index;
		else if (npc.type == NPCID.Deerclops && (active || NPC.deerclopsBoss == slot)) NPC.deerclopsBoss = index;
		else if (!active && NPC.mechQueen == slot) NPC.mechQueen = -1;
	}

	private void ReceiveNpcProjection(ReadOnlySpan<NpcProjection> changes)
	{
		_npcProjections.Clear();
		_incomingNpcSlots.Clear();
		foreach (NpcProjection change in changes)
		{
			NPC npc = Main.npc[change.Slot];
			if (!change.Restore)
			{
				if (npc.type == change.Type && npc.life > 0 && npc.TryGetGlobalNPC(out InfiniteWorldSegmentNpc link))
					link.Suspended = true;
				npc.active = false;
				SetNpcIndex(npc, false);
				continue;
			}

			// 中途加入的客户端没有原实例，交给接下来的原版 SyncNPC 创建并接收 ExtraAI。
			_incomingNpcSlots.Add(change.Slot);
			_npcProjections.Add(change);
			if (!npc.active && npc.type == change.Type && npc.life > 0 &&
				npc.TryGetGlobalNPC(out InfiniteWorldSegmentNpc state) && state.Suspended)
			{
				state.Suspended = false;
				MoveNpcProjection(npc, change.PixelX - npc.position.X);
				npc.active = true;
			}
		}
	}

	internal void CompleteNpcProjection(long revision)
	{
		if (UsesRemoteWindowState && revision == _receivedLayoutRevision)
		{
			foreach (NpcProjection change in _npcProjections)
			{
				NPC npc = Main.npc[change.Slot];
				if (!npc.active || npc.type != change.Type)
					continue;
				npc.realLife = change.RealLife;
				SetNpcIndex(npc, true);
				if (change.MechQueen) NPC.mechQueen = change.Slot;
			}
			_incomingNpcSlots.Clear();
			_npcProjections.Clear();
		}
	}

	private void SyncProjectedNpcs()
	{
		// 原版广播会按距离和 netSkip 过滤普通部件。恢复批次逐连接发送原版包，保留 tML ExtraAI。
		Span<bool> restoring = stackalloc bool[Main.maxNPCs];
		restoring.Clear();
		foreach (NpcProjection change in _npcProjections)
			restoring[change.Slot] = change.Restore;
		for (int slot = 0; slot < Main.maxNPCs; slot++)
		{
			if (!Main.npc[slot].active && !restoring[slot])
				continue;
			if (!restoring[slot])
			{
				NetMessage.SendData(MessageID.SyncNPC, number: slot);
				continue;
			}
			for (int peer = 0; peer < Main.maxPlayers; peer++)
			{
				if (NetMessage.buffer[peer].broadcast && Netplay.Clients[peer].IsConnected())
					NetMessage.SendData(MessageID.SyncNPC, peer, number: slot);
			}
		}
	}

	private static void MoveNpcProjection(NPC npc, float pixels)
	{
		npc.position.X += pixels;
		npc.oldPosition.X += pixels;
		// 零向量是未初始化的残影槽，不应随窗口变成可见轨迹。
		for (int i = 0; i < npc.oldPos.Length; i++)
		{
			if (npc.oldPos[i].X != 0 || npc.oldPos[i].Y != 0)
				npc.oldPos[i].X += pixels;
		}
	}
}
