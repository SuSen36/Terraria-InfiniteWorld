using System;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// 肉山（Wall of Flesh）全局 NPC 钩子。
/// 在无限世界中限制肉山移动距离，防止其超出可加载范围。
/// 超过 <see cref="MaxMovementTiles"/> 图格后强制击杀。
/// </summary>
public sealed class InfiniteWorldWallOfFlesh : GlobalNPC
{
	/// <summary>肉山允许移动的最大图格距离。</summary>
	public const int MaxMovementTiles = 6000;

	private bool _hasSpawnPosition;
	private long _spawnGlobalTileX;
	private bool _wasActiveBeforeAi;

	public override bool InstancePerEntity => true;

	public override bool AppliesToEntity(NPC entity, bool lateInstantiation)
	{
		return entity.type == NPCID.WallofFlesh;
	}

	public override bool PreAI(NPC npc)
	{
		InfiniteWorldSystem? system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (system == null || !system.TryGetCurrentLayout(out ActiveWindow window))
		{
			return true;
		}

		int localTileX = (int)(npc.Center.X / 16f);
		if (!window.ContainsLocal(localTileX, 0))
			return true;
		long globalTileX = window.ToGlobalX(localTileX);

		if (!_hasSpawnPosition)
		{
			_spawnGlobalTileX = globalTileX;
			_hasSpawnPosition = true;
		}

		_wasActiveBeforeAi = npc.active;

		decimal distanceTiles = Math.Abs((decimal)globalTileX - _spawnGlobalTileX);
		if (distanceTiles >= MaxMovementTiles)
		{
			KillWallOfFlesh(npc);
			return false;
		}

		return true;
	}

	public override void PostAI(NPC npc)
	{
		if (!_hasSpawnPosition)
		{
			return;
		}

		if (_wasActiveBeforeAi && !npc.active)
		{
			npc.active = true;
		}
	}

	private static void KillWallOfFlesh(NPC npc)
	{
		npc.life = 0;

		if (Main.netMode != NetmodeID.MultiplayerClient)
		{
			npc.checkDead();
		}

		for (int i = 0; i < Main.maxPlayers; i++)
		{
			Player player = Main.player[i];
			if (player.active && !player.dead && player.gross)
			{
				player.KillMe(PlayerDeathReason.ByOther(12), 1000.0, 0);
			}
		}

		npc.active = false;

		if (Main.netMode != NetmodeID.MultiplayerClient)
		{
			NetMessage.SendData(MessageID.DamageNPC, -1, -1, null, npc.whoAmI, -1f);
		}
	}
}
