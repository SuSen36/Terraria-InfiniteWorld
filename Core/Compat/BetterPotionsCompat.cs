using System;
using System.Diagnostics;
using BetterPotions.Content.Potions.Grave;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.Systems;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Compat;

[ExtendsFromMod(ModName)]
internal sealed class BetterPotionsCompat : ILoadable
{
	private const string ModName = "BetterPotions";
	private static readonly CompatVersion Compatibility = new(ModName, new(1, 3, 2), new(1, 4));
	private delegate void Kill(GravePotionPlayer self, double damage, int direction, bool pvp, PlayerDeathReason reason);
	private delegate void KillHook(Kill orig, GravePotionPlayer self, double damage, int direction, bool pvp, PlayerDeathReason reason);
	private delegate bool CanUse(GravePotion self, Player player);
	private delegate bool CanUseHook(CanUse orig, GravePotion self, Player player);
	private delegate void UseStyle(GravePotion self, Player player, Rectangle frame);
	private delegate void UseStyleHook(UseStyle orig, GravePotion self, Player player, Rectangle frame);

	public void Load(Mod mod)
	{
		if (Compatibility.Resolve(mod) is Mod other && InfiniteWorldSystem.GravePotionType == 0 &&
			other.TryFind(nameof(GravePotion), out ModItem item) && item is GravePotion potion)
		{
			// 配置关闭时不注册物品。三个覆写均无On_入口，只挂已加载实例的强类型委托。
			Action<double, int, bool, PlayerDeathReason> kill = ModContent.GetInstance<GravePotionPlayer>().Kill;
			Func<Player, bool> canUse = potion.CanUseItem;
			Action<Player, Rectangle> useStyle = potion.UseStyle;
			MonoModHooks.Add(kill.Method, new KillHook(CaptureDeath));
			MonoModHooks.Add(canUse.Method, new CanUseHook((orig, self, player) =>
				ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld
					? player.GetModPlayer<InfiniteWorldPlayer>().GravePoint.HasValue && !player.dead
					: orig(self, player)));
			MonoModHooks.Add(useStyle.Method, new UseStyleHook(Drink));
			InfiniteWorldSystem.GravePotionType = potion.Type;
		}
	}

	public void Unload() => InfiniteWorldSystem.GravePotionType = 0;

	private static void CaptureDeath(Kill orig, GravePotionPlayer self, double damage, int direction, bool pvp, PlayerDeathReason reason)
	{
		orig(self, damage, direction, pvp, reason);
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (system.IsInfiniteWorld)
		{
			InfiniteWorldPlayer peer = self.Player.GetModPlayer<InfiniteWorldPlayer>();
			// 母本记录左上角，不是回程门的Bottom。局部坐标不能跨移窗保留。
			peer.GravePoint = system.TryGetCurrentLayout(out ActiveWindow window) ? ReturnPoint.Capture(window, self.gravePotionPos) : null;
			peer.GraveTransfer = null;
			self.gravePotionPos = Vector2.Zero;
		}
	}

	private static void Drink(UseStyle orig, GravePotion self, Player player, Rectangle frame)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.IsInfiniteWorld || player.itemTime == 0 || player.itemTime != player.itemTimeMax / 2)
			orig(self, player, frame);
		else if (player.whoAmI == Main.myPlayer && !Main.dedServ)
		{
			InfiniteWorldPlayer peer = player.GetModPlayer<InfiniteWorldPlayer>();
			Vector2? destination = system.PrepareGraveDestination(peer);
			if (destination is Vector2 position)
			{
				GraveTrip trip = peer.GraveTransfer;
				GravePotionPlayer grave = player.GetModPlayer<GravePotionPlayer>();
				grave.gravePotionPos = position;
				orig(self, player, frame);
				bool arrived = grave.gravePotionPos == Vector2.Zero && player.position == position;
				grave.gravePotionPos = Vector2.Zero;
				peer.GravePoint = arrived ? null : peer.GravePoint;
				peer.GraveTransfer = null;
				if (trip != null)
					system.Mod.Logger.Info($"GravePotion {trip.Id} origin={trip.OriginX} arrived={arrived} " +
						$"total={Stopwatch.GetElapsedTime(trip.Started).TotalMilliseconds:F1}ms");
			}
			else if (peer.GraveTransfer != null)
			{
				// 下一次ItemCheck先递减再调用UseStyle。等待期间不重复触发半程的清钩、传送和清零。
				player.itemTime++;
				player.itemAnimation++;
			}
		}
	}
}
