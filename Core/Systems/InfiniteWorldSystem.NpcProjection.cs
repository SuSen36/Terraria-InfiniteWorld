#nullable enable

using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	// 实例始终归Main.npc原槽。这里只保留跨布局投影所需的锚点，不克隆NPC或重建ModNPC。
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
	private readonly List<(int Slot, int Type, bool Restore)> _npcProjections = new();
	private readonly HashSet<int> _traceNpcSync = new();
	private long _receivedNpcRevision = -1;

	private void ClearNpcProjections()
	{
		// 换世界时Main.npc可能已经重建，只清理本系统持有的运行时引用。
		_suspendedNpcGroups.Clear();
		ReservedNpcSlots.Clear();
		_incomingNpcSlots.Clear();
		_traceNpcSync.Clear();
		_receivedNpcRevision = -1;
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
		// ai是无类型浮点数组，只读原版明确用作父槽位的字段，不把计时器和坐标猜成索引。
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
		// 新生成的主体第一次AI前，原版全局索引还可能是 -1。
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
			// 已由tML持久化的NPC仍走区块路径，避免同一实体同时拥有两个恢复来源。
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
				// 客户端预测可能让一个部件先越过边界，整组仍以本次服务端投影为准。
				foreach (NpcAnchor member in group.Members)
				{
					SetNpcIndex(member.Entity, true);
					if (Main.netMode == NetmodeID.Server)
						_npcProjections.Add((member.Slot, member.Type, true));
				}
				continue;
			}
			_suspendedNpcGroups.Add(group);
			foreach (NpcAnchor member in group.Members)
			{
				ReservedNpcSlots.Add(member.Slot);
				member.Entity.active = false;
				SetNpcIndex(member.Entity, false);
				if (Main.netMode == NetmodeID.Server)
					_npcProjections.Add((member.Slot, member.Type, false));
			}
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
				if (Main.netMode == NetmodeID.Server)
					_npcProjections.Add((member.Slot, member.Type, true));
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
			// 允许同类型模组Boss共存，但不能用旧战斗覆盖新战斗的原版单例索引。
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

	private NpcProjection[] CaptureNpcProjection()
	{
		// ShiftEntities和挂起组回投均已完成，直接取新帧真值，不再另算一次偏移。
		NpcProjection[] batch = new NpcProjection[_npcProjections.Count];
		for (int i = 0; i < batch.Length; i++)
		{
			(int slot, int type, bool restore) = _npcProjections[i];
			NPC npc = Main.npc[slot];
			bool present = restore && npc.active && npc.type == type && npc.life > 0;
			batch[i] = new((byte)slot, type, present ? new NpcRestore(npc) : null);
			if (npc.boss && Mod.Logger.IsDebugEnabled)
				Mod.Logger.Debug($"NpcProjection capture revision={_layoutRevision} slot={slot} type={type} restore={present} x={npc.position.X}");
		}
		return batch;
	}

	private void ReceiveNpcProjection(InfiniteWorldWindowSyncState state)
	{
		// WorldData可能先应用同一版列映射，但不携带一次性的NPC批次。
		if (state.Revision != _receivedLayoutRevision || state.Revision <= _receivedNpcRevision || state.Npcs.IsEmpty)
			return;

		_receivedNpcRevision = state.Revision;
		_traceNpcSync.Clear();
		foreach (NpcProjection change in state.Npcs.Span)
			_incomingNpcSlots.Add(change.Slot);
		try
		{
			foreach (NpcProjection change in state.Npcs.Span)
			{
				NPC npc = Main.npc[change.Slot];
				if (change.Restore is not NpcRestore snapshot)
				{
					if (npc.type == change.Type && npc.life > 0 && npc.TryGetGlobalNPC(out InfiniteWorldSegmentNpc link))
						link.Suspended = true;
					npc.active = false;
					SetNpcIndex(npc, false);
					continue;
				}
				RestoreProjectedNpc(npc, snapshot);
				if (Mod.Logger.IsDebugEnabled)
					_traceNpcSync.Add(change.Slot);
			}
			// ExtraAI可能按realLife或Boss索引查找其他部件，先把全组放回原槽。
			foreach (NpcProjection change in state.Npcs.Span)
			{
				if (change.Restore is { ExtraAI.Length: > 0 } snapshot)
					NPCLoader.ReceiveExtraAI(Main.npc[change.Slot], snapshot.ExtraAI);
			}
			Mod.Logger.Debug($"NpcProjection receive peer={Main.myPlayer} packetRevision={state.Revision} layoutRevision={_receivedLayoutRevision} count={state.Npcs.Length}");
		}
		finally
		{
			_incomingNpcSlots.Clear();
		}
	}

	private static void RestoreProjectedNpc(NPC npc, NpcRestore snapshot)
	{
		bool suspended = npc.TryGetGlobalNPC(out InfiniteWorldSegmentNpc link) && link.Suspended && npc.life > 0;
		int oldType = npc.active ? npc.type : -1;
		if (npc.netID == snapshot.NetId && (npc.active || suspended))
		{
			if (suspended) link.Suspended = false;
			MoveNpcProjection(npc, snapshot.Position.X - npc.position.X);
			npc.active = true;
		}
		else
		{
			// 中途加入或预测出窗的客户端可能没有原实例，沿用SyncNPC的缩放参数。
			SetNpcIndex(npc, false);
			npc.active = true;
			npc.SetDefaults(snapshot.NetId, new NPCSpawnParams
			{
				playerCountForMultiplayerDifficultyOverride = snapshot.PlayerCount,
				strengthMultiplierOverride = snapshot.Strength
			});
		}
		npc.netOffset = Vector2.Zero;
		npc.position = snapshot.Position;
		npc.velocity = snapshot.Velocity;
		npc.target = snapshot.Target == ushort.MaxValue ? 0 : snapshot.Target;
		npc.direction = snapshot.Flags[0] ? 1 : -1;
		npc.directionY = snapshot.Flags[1] ? 1 : -1;
		npc.spriteDirection = snapshot.Flags[2] ? 1 : -1;
		npc.SpawnedFromStatue = snapshot.Flags[3];
		if (npc.SpawnedFromStatue) npc.value = 0f;
		npc.life = snapshot.Flags[5] ? npc.lifeMax : snapshot.Life;
		snapshot.AI.CopyTo(npc.ai, 0);
		if (oldType >= 0 && oldType != npc.type) npc.TransformVisuals(oldType, npc.type);
		if (Main.npcCatchable[npc.type]) npc.releaseOwner = snapshot.ReleaseOwner;
		npc.realLife = snapshot.RealLife;
		SetNpcIndex(npc, true);
		if (snapshot.Flags[4]) NPC.mechQueen = npc.whoAmI;
	}

	private void SyncUnprojectedNpcs()
	{
		Span<bool> projected = stackalloc bool[Main.maxNPCs];
		projected.Clear();
		foreach ((int slot, int type, bool restore) in _npcProjections)
			projected[slot] = restore && Main.npc[slot].type == type;
		for (int slot = 0; slot < Main.maxNPCs; slot++)
		{
			if (Main.npc[slot].active && !projected[slot])
				NetMessage.SendData(MessageID.SyncNPC, number: slot);
		}
		_npcProjections.Clear();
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
