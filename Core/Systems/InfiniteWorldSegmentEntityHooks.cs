using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;
using static TerrariaInfiniteWorld.Core.Systems.InfiniteWorldSystem;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed class InfiniteWorldSegmentProjectile : GlobalProjectile
{
	public override void OnSpawn(Projectile projectile, IEntitySource source) => ModContent.GetInstance<InfiniteWorldSystem>().ConstrainUpdatingEntity(projectile, source);

	public override void PostAI(Projectile projectile) => ModContent.GetInstance<InfiniteWorldSystem>().ConstrainUpdatingEntity(projectile);

	// AI 和碰撞回调也能直接调用 Damage，此时移动钩子可能还没有返回。
	public override bool? CanDamage(Projectile projectile) => CanInteractInSegment(projectile, projectile) ? null : false;

	public override bool? CanHitNPC(Projectile projectile, NPC target) => CanInteractInSegment(projectile, target) ? null : false;

	public override bool CanHitPlayer(Projectile projectile, Player target) => CanInteractInSegment(projectile, target);

	public override bool CanHitPvp(Projectile projectile, Player target) => CanInteractInSegment(projectile, target);
}

public sealed class InfiniteWorldSegmentNpc : GlobalNPC
{
	public override bool InstancePerEntity => true;
	internal long? ArmyTarget { get; set; }
	internal NPC SpawnParent { get; private set; }
	internal bool Suspended { get; set; }

	public override void OnSpawn(NPC npc, IEntitySource source)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (system.IsInfiniteWorld && npc.ModNPC != null && source is EntitySource_Parent { Entity: NPC parent })
			SpawnParent = parent;
		system.ConstrainUpdatingEntity(npc, source);
		system.BindArmyNpc(npc);
	}

	public override void PostAI(NPC npc) => ModContent.GetInstance<InfiniteWorldSystem>().ConstrainUpdatingEntity(npc);

	public override bool CanHitPlayer(NPC npc, Player target, ref int cooldownSlot) => CanInteractInSegment(npc, target);

	public override bool CanHitNPC(NPC npc, NPC target) => CanInteractInSegment(npc, target);

	public override bool? CanBeHitByItem(NPC npc, Player player, Item item) => CanInteractInSegment(player, npc) ? null : false;
}

public sealed class InfiniteWorldSegmentItem : GlobalItem
{
	public override void OnSpawn(Item item, IEntitySource source) => ModContent.GetInstance<InfiniteWorldSystem>().ConstrainUpdatingEntity(item, source);

	// 同帧的两个客户端都可能通过本地检查，服务端确认获准后才经原版 ConsumeItem 扣除。
	public override bool ConsumeItem(Item item, Player player) => item.type != ModContent.GetInstance<InfiniteWorldSystem>().PendingInvasionItem;

	public override bool CanPickup(Item item, Player player) => CanInteractInSegment(item, player);

	public override bool CanStackInWorld(Item destination, Item source) => CanInteractInSegment(destination, source);

	public override bool CanHitPvp(Item item, Player player, Player target) => CanInteractInSegment(player, target);
}
