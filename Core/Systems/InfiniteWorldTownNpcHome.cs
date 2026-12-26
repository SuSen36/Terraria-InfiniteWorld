using Terraria;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed class InfiniteWorldTownNpcHome : GlobalNPC
{
	private bool _truthInitialized;
	private bool _homelessTruth;
	private bool _hasHomeTruth;
	private long _homeGlobalX;
	private int _homeTileY;

	public override bool InstancePerEntity => true;

	public override bool AppliesToEntity(NPC entity, bool lateInstantiation)
	{
		return entity.townNPC;
	}

	public void SetTruth(bool homeless, long homeGlobalX, int homeTileY)
	{
		_truthInitialized = true;
		_homelessTruth = homeless;
		if (homeless || homeTileY < 0)
		{
			_hasHomeTruth = false;
			_homeGlobalX = -1L;
			_homeTileY = -1;
			return;
		}

		_hasHomeTruth = true;
		_homeGlobalX = homeGlobalX;
		_homeTileY = homeTileY;
	}

	public bool TryGetTruth(out bool homeless, out long homeGlobalX, out int homeTileY)
	{
		homeless = _homelessTruth;
		homeGlobalX = _hasHomeTruth ? _homeGlobalX : -1L;
		homeTileY = _hasHomeTruth ? _homeTileY : -1;
		return _truthInitialized;
	}

	internal void EnsureInitializedFromCurrentLocal(NPC npc, ActiveWindow window)
	{
		if (!_truthInitialized)
		{
			bool hasHome = !npc.homeless && window.ContainsLocal(npc.homeTileX, npc.homeTileY);
			SetTruth(!hasHome, hasHome ? window.ToGlobalX(npc.homeTileX) : -1L, npc.homeTileY);
		}
	}

	internal void SyncTruthFromCurrentLocalIfNeeded(NPC npc, InfiniteWorldWindowSyncState state)
	{
		EnsureInitializedFromCurrentLocal(npc, state.Layout!);
		if (npc.homeless)
		{
			// 出窗时ApplyProjectedHome写入的是投影哨兵，局部房间表不能据此撤销全局住房。
			bool projected = npc.homeTileY == -1 && _hasHomeTruth && !state.Layout!.ContainsGlobal(_homeGlobalX, _homeTileY);
			if (!projected && !WorldGen.TownManager.HasRoomQuick(npc.type))
			{
				SetTruth(homeless: true, -1L, -1);
			}

			return;
		}

		if (state.Layout!.ContainsLocal(npc.homeTileX, npc.homeTileY))
		{
			SetTruth(homeless: false, state.Layout!.ToGlobalX(npc.homeTileX), npc.homeTileY);
		}
	}

	internal void ApplyCurrentProjection(NPC npc, InfiniteWorldWindowSyncState state)
	{
		EnsureInitializedFromCurrentLocal(npc, state.Layout!);
		ApplyProjectedHome(npc, state.Layout!);
	}

	internal void ApplyProjectedHome(NPC npc, ActiveWindow window)
	{
		if (_hasHomeTruth && !_homelessTruth && window.ContainsGlobal(_homeGlobalX, _homeTileY))
		{
			npc.homeless = false;
			npc.homeTileX = window.ToLocalX(_homeGlobalX);
			npc.homeTileY = _homeTileY;
			return;
		}

		npc.homeless = true;
		npc.homeTileX = Utils.Clamp((int)((npc.position.X + npc.width * 0.5f) / 16f), 0, window.Width - 1);
		npc.homeTileY = -1;
	}

	public override bool PreAI(NPC npc)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.IsInfiniteWorld || !system.TryGetWindowState(out InfiniteWorldWindowSyncState state, refreshBoundaryCoverage: false))
		{
			return true;
		}

		SyncTruthFromCurrentLocalIfNeeded(npc, state);
		ApplyCurrentProjection(npc, state);
		return true;
	}
}
