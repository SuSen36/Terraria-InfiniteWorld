using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private const int EntityTilePixels = 16;
	private bool _segmentEntityHooksRegistered;
	private EntitySegment _updatingSegment;

	private ActiveWindow? EntityWindow => _initialized && !Main.gameMenu && _window is { IsContiguous: false } && IsInfiniteWorld
		? _window : null;

	private readonly struct EntitySegment
	{
		public readonly Entity Anchor;
		public readonly ActiveWindow Window;
		private readonly float _left;
		private readonly float _right;

		public EntitySegment(Entity entity, ActiveWindow window)
		{
			Anchor = entity;
			Window = window;
			int x = (int)Math.Floor(entity.Center.X / EntityTilePixels);
			// 布局投影以左端为锚，边缘实体可能仍有映射而中心已经落在空槽。
			if (window.TryGetLocalSegment(x, out int start, out int end) ||
				window.TryGetLocalSegment((int)Math.Floor(entity.position.X / EntityTilePixels), out start, out end))
			{
				_left = start * EntityTilePixels;
				_right = end * EntityTilePixels;
			}
		}

		public bool Contains(Entity entity) => entity.position.X >= _left && entity.position.X < _right && entity.position.X + entity.width <= _right;

		public void Constrain(Entity entity)
		{
			bool outside = entity.active && !Contains(entity);
			if (outside && (_left >= _right || entity.width > _right - _left || !float.IsFinite(entity.position.X)))
				entity.active = false;
			else if (outside)
			{
				entity.position.X = Math.Clamp(entity.position.X, _left, _right - entity.width);
				entity.oldPosition.X = entity.position.X;
				// Kill会触发爆炸和子弹幕。新生投射物在原版首次同步前只修正出生点。
				if (entity is not Projectile)
					entity.velocity.X = 0f;
				else if (entity == Anchor)
					entity.active = false;
			}
		}
	}

	// 只在本次原版更新期间保留起点。AI可以改写oldPosition，掉落物也不会逐帧维护它。
	private readonly ref struct SegmentUpdate
	{
		private readonly InfiniteWorldSystem? _system;
		private readonly EntitySegment _previous;

		public SegmentUpdate(InfiniteWorldSystem system, Entity entity)
		{
			if (entity.active && system.EntityWindow is ActiveWindow window)
			{
				_system = system;
				_previous = system._updatingSegment;
				system._updatingSegment = new EntitySegment(entity, window);
				system._updatingSegment.Constrain(entity);
			}
		}

		public void Dispose()
		{
			if (_system != null)
			{
				EntitySegment segment = _system._updatingSegment;
				_system._updatingSegment = _previous;
				if (segment.Window == _system._window)
					segment.Constrain(segment.Anchor);
			}
		}
	}

	public override void PostSetupContent()
	{
		ChunkGenTasks.Load(ModContent.GetContent<ModSystem>());
		if (!_segmentEntityHooksRegistered)
		{
			_segmentEntityHooksRegistered = true;
			On_Projectile.Update += (orig, projectile, index) =>
			{
				using SegmentUpdate update = new(this, projectile);
				orig(projectile, index);
			};
			// 每次extraUpdates都先移动再结算伤害，不能等整帧结束。
			On_Projectile.HandleMovement += (On_Projectile.orig_HandleMovement orig, Projectile projectile, Vector2 wetVelocity, out int width, out int height) =>
			{
				orig(projectile, wetVelocity, out width, out height);
				ConstrainUpdatingEntity(projectile);
			};
			// 原版爆炸自伤分支绕过CanHitPlayer和CanHitPvp。
			On_Projectile.BombsHurtPlayers += (orig, projectile, hitbox, index) =>
			{
				if (CanInteractInSegment(projectile, Main.player[index]))
					orig(projectile, hitbox, index);
			};
			On_NPC.GetAvailableNPCSlot += SelectUnreservedNpcSlot;
			On_NPC.UpdateNPC += (orig, npc, index) =>
			{
				// 同批次的原版SyncNPC逐个到达。最后一个部件到达前不能运行自毁判定。
				if (!_incomingNpcSlots.Contains(index))
				{
					using SegmentUpdate update = new(this, npc);
					using ArmyScope army = new(this, ArmyFor(npc));
					orig(npc, index);
				}
			};
			// 两条碰撞路径在FindFrame前汇合，之后才更新轨迹和同步位置。
			On_NPC.FindFrame += (orig, npc) =>
			{
				ConstrainUpdatingEntity(npc);
				orig(npc);
			};
			// 原版在GlobalItem.PostUpdate之后才叠加湿地或常规速度。
			On_Item.UpdateItem += (orig, item, index) =>
			{
				using SegmentUpdate update = new(this, item);
				orig(item, index);
			};
		}
	}

	internal void ConstrainUpdatingEntity(Entity entity, IEntitySource? source = null)
	{
		EntitySegment segment = _updatingSegment;
		if (source == null && segment.Anchor == entity && segment.Window == _window)
			segment.Constrain(entity);
		else if (source is EntitySource_Parent { Entity: Player or NPC or Projectile } parent && EntityWindow is ActiveWindow window)
		{
			// 父实体可能在AI内先瞬移再生成子实体，仍应使用本次更新起点。
			if (segment.Anchor != parent.Entity || segment.Window != window)
				segment = new EntitySegment(parent.Entity, window);
			segment.Constrain(entity);
		}
	}

	internal static bool CanInteractInSegment(Entity source, Entity target)
	{
		InfiniteWorldSystem? system = ModContent.GetInstance<InfiniteWorldSystem>();
		bool allowed = true;
		if (system != null && system._updatingSegment.Window != null && system._updatingSegment.Window == system._window &&
			(system._updatingSegment.Anchor == source || system._updatingSegment.Anchor == target))
			allowed = system._updatingSegment.Contains(source) && system._updatingSegment.Contains(target);
		else if (system?.EntityWindow is ActiveWindow window)
		{
			EntitySegment segment = new(source, window);
			allowed = segment.Contains(source) && segment.Contains(target);
		}
		return allowed;
	}
}
