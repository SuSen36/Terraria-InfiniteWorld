using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using ReLogic.Utilities;
using Terraria;
using Terraria.GameContent;
using Terraria.GameContent.UI;
using Terraria.ID;
using Terraria.IO;
using Terraria.Localization;
using Terraria.Map;
using Terraria.ModLoader;
using Terraria.UI;
using Terraria.Utilities;
using Terraria.WorldBuilding;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using SavedOreTiers = Terraria.WorldGen.SavedOreTiers;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private bool _gameplayCompatibilityHooksRegistered;
	private const string InvasionsKey = "invasions";
	private long? _invasionTargetX;
	private int _invasionSender = -1;
	private const string StripeRangesKey = "hardmodeStripeRanges";
	private readonly List<GlobalRange> _stripeRanges = new();
	[ThreadStatic] private static (int Left, int Right)? _stripeBounds;
	private readonly (long Axis, GlobalRange? Range)[] _spreadSources = new (long, GlobalRange?)[64];
	private ActiveWindow? _hardmodeWindow;
	private volatile ActiveWindow? _completedHardmodeWindow;

	// 矿石框在主线程，V形带在困难模式生成线程，不得临时切换世界的全局邪恶类型。
	[ThreadStatic] private static bool? _boxCrimson;
	[ThreadStatic] private static bool? _stripeCrimson;

	private void RegisterGameplayCompatibilityHooks()
	{
		if (!_gameplayCompatibilityHooksRegistered)
		{
			_gameplayCompatibilityHooksRegistered = true;
			IL_Main.UpdateTime_SpawnTownNPCs += PatchDungeonNpcRespawn;
			IL_NPC.AI_007_TownEntities += PatchDungeonNpcHome;
			On_TeleportPylonsSystem.DoesPositionHaveEnoughNPCs += CheckPylonHousing;
			On_TeleportPylonsSystem.RequestImmediateUpdate += (orig, system) =>
			{
				orig(system);
				if (!UsesRemoteWindowState && system == Main.PylonSystem && IsInfiniteWorld)
					_pylonsDirty = true;
			};
			PylonBiomeOrig checkBiome = PylonLoader.ValidTeleportCheck_PreBiomeRequirements;
			MonoModHooks.Add(checkBiome.Method, new PylonBiomeHook(CheckPylonBiome));
			IL_NPC.AI_007_TownEntities += PatchAnglerSwimming;
			IL_NPC.SpawnNPC += PatchCoastalSpawns;
			On_WorldGen.oceanDepths += OceanDepths;
			On_WorldGen.RandomizeBackgroundBasedOnPlayer += RandomizeBiomeBackground;
			On_TreeTopsInfo.RandomizeTreeStyleBasedOnWorldPosition += RandomizeBiomeTree;
			On_TreeTopsInfo.RandomizeTreeStyle += RandomizeBiomeTreeArea;
			On_WorldFile.InternalSaveWorld += SaveWithStableLayout;
			On_FileUtilities.Write += static (orig, path, data, length, cloud) =>
				orig(!cloud && _savingWorld?.Files is WorldSavePair files ? files.Resolve(path, writing: true) : path, data, length, cloud);
			On_FileUtilities.ReadAllBytes += static (orig, path, cloud) =>
				orig(!cloud && _savingWorld?.Files is WorldSavePair files ? files.Resolve(path, writing: false) : path, cloud);
			On_WorldFile.SaveWorldHeader += SaveUnprojectedHeader;
			On_BackgroundChangeFlashInfo.ValueChanged += FlashBiomeBackground;
			if (!Main.dedServ)
			{
				On_Main.DrawNPCHousesInUI += DrawTownRoster;
				On_Main.DrawBG += DrawBiomeSurface;
				On_Main.DrawBackground += DrawBiomeUnderground;
				On_WorldGen.GetCommonTreeFoliageData += GetBiomeTreeFoliage;
				On_MapHelper.GetTileBaseOption += GetSeaOatsMapOption;
				IL_Main.DrawMapFullscreenBackground += PatchFullscreenMapCoast;
				IL_Player.UpdateBiomes += PatchCoastalDistortion;
			}
			IL_Projectile.FishingCheck += PatchFishingCoast;
			IL_Projectile.FishingCheck_RollItemDrop += PatchFishingCoast;
			IL_NPC.SpawnNPC += PatchRemixSpawnRegions;
			IL_NPC.SpawnSkeletron += PatchDungeonBossSource;

			RegisterArmyHooks();
			On_Main.DrawInvasionProgress += DrawLocalInvasion;
			On_Main.StartInvasion += StartGlobalInvasion;
			IL_Main.StartInvasion += PatchInvasionTarget;
			IL_Main.UpdateInvasion_Inner += PatchInvasionTarget;
			IL_Main.InvasionWarning += PatchInvasionTarget;
			IL_NPC.SpawnNPC += PatchInvasionDistance;
			On_Main.UpdateInvasion_Inner += AdvanceInvasions;
			On_Player.ItemCheck_UseEventItems += UseInvasionItem;
			On_NPC.checkDead += CreditInvasionKill;
			On_NPC.CreateBrickBoxForWallOfFlesh += CreateWallOfFleshBox;
			On_WorldGen.StartHardmode += StartWindowHardmode;
			On_WorldGen.smCallBack += FinishWindowHardmode;
			IL_WorldGen.smCallBack += ProjectHardmodeDungeon;
			On_WorldGen.GERunner += RunHardmodeStripe;
			IL_NPC.CreateBrickBoxForWallOfFlesh += PatchEvilChoice;
			IL_WorldGen.GERunner += PatchEvilChoice;
			IL_WorldGen.GERunner += CaptureStripeBounds;
			IL_WorldGen.SpreadInfectionToNearbyTile += LimitNaturalSpread;
			IL_WorldGen.UpdateWorld_GrassGrowth += LimitNaturalSpread;
			IL_WorldGen.UpdateWorld_OvergroundTile += LimitNaturalSpread;
			IL_WorldGen.UpdateWorld_UndergroundTile += LimitNaturalSpread;

			On_Player.DoPotionOfReturnTeleportationAndSetTheComebackPoint += DrinkReturnPotion;
			On_Player.DoPotionOfReturnReturnToOriginalUsePosition += EnterReturnGate;
			IL_Player.DoPotionOfReturnTeleportationAndSetTheComebackPoint += PatchReturnGateCreation;
			IL_Main.DrawMapIcons_PotionOfReturnAppearAfterUsePosition += PatchReturnMapIcon;
			IL_Main.DrawMapIcons_PotionOfReturnHomePosition += PatchReturnMapIcon;

			On_WorldGen.SmashAltar += OnSmashAltar;
			On_WorldGen.OreRunner += OnOreRunner;

			On_TeleportHelpers.RequestMagicConchTeleportPosition += ConchPositionDetour;
			On_Player.TeleportationPotion += TeleportationPotionDetour;
			On_Player.Spawn_GetPositionAtWorldSpawn += SpawnGetPositionAtWorldSpawnDetour;
			On_Player.FindSpawn += FindSpawnDetour;
			On_Player.Spawn += SpawnDetour;
			On_Player.ChangeSpawn += ChangeSpawnDetour;
			On_Player.RemoveSpawn += RemoveSpawnDetour;
			On_SpawnMapLayer.Draw += SpawnMapLayerDrawDetour;
			On_NPC.SpawnNPC += SpawnNPCDetour;
			On_Player.WOFTongue += WOFTongueDetour;
		}
	}

	private static long? FindInvasionTarget(ActiveWindow window, int preferred)
	{
		long? target = null;
		for (int i = -1; i < (preferred < 0 ? Main.maxPlayers : 0); i++)
		{
			int index = i < 0 ? preferred : i;
			if ((uint)index >= Main.maxPlayers || Main.player[index] is not { active: true, dead: false } player)
				continue;
			int x = (int)Math.Floor(player.Center.X / EntityTilePixels);
			if (!window.ContainsLocal(x, 0))
				continue;
			target = window.ToGlobalX(x);
			break;
		}
		return target;
	}

	private void PatchInvasionTarget(ILContext il)
	{
		// 原版存档中的 invasionX 只记录相对行程，避免远端 long 坐标转 double 后丢失每帧增量。
		ILCursor cursor = new(il);
		int sites = 0;
		while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.spawnTileX))))
		{
			cursor.EmitDelegate<Func<int, int>>(spawn => IsInfiniteWorld && _invasionTargetX.HasValue ? Main.maxTilesX / 2 : spawn);
			sites++;
		}
		if (sites == 0)
			Mod.Logger.Warn($"Could not locate invasion destination in {il.Method.FullName}.");
	}

	private void PatchInvasionDistance(ILContext il)
	{
		ILCursor cursor = new(il);
		// 只在原版逐玩家循环切换战场，不能为每场入侵重复执行普通刷怪。
		int playerIndex = -1;
		if (!cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.player)), i => i.MatchLdloc(out playerIndex),
			i => i.OpCode == OpCodes.Ldelem_Ref, i => i.MatchLdfld<Entity>(nameof(Entity.active)), i => i.MatchBrfalse(out _),
			i => i.MatchLdsfld<Main>(nameof(Main.invasionType))))
			throw new InvalidOperationException("Missing per-player invasion check in NPC.SpawnNPC.");
		cursor.Index--;
		cursor.Emit(OpCodes.Ldloc, il.Body.Variables[playerIndex]);
		cursor.EmitDelegate<Action<int>>(index =>
		{
			if (_invasions.Count != 0)
				ProjectInvasion(BattleAt(Main.player[index].position.X));
		});
		int[] sites = new int[2];
		int count = 0;
		while (cursor.TryGotoNext(MoveType.Before, i => i.MatchLdfld<Vector2>(nameof(Vector2.X)), i => i.MatchConvR8(),
			i => i.MatchLdsfld<Main>(nameof(Main.invasionX)), i => i.MatchLdcR8(EntityTilePixels), i => i.OpCode == OpCodes.Mul))
		{
			cursor.Index += 2;
			if (count < sites.Length)
				sites[count] = cursor.Index;
			count++;
		}
		if (count != sites.Length)
			Mod.Logger.Warn($"Found {count} invasion distance checks in NPC.SpawnNPC; expected two. Skipped both patches.");
		else for (int index = sites.Length - 1; index >= 0; index--)
		{
			cursor.Index = sites[index];
			cursor.EmitDelegate<Func<double, double>>(pixelX =>
			{
				double result = pixelX;
				int x = (int)Math.Floor(pixelX / EntityTilePixels);
				if (_invasionTargetX is long target && TryGetCurrentLayout(out ActiveWindow window))
					result = window.ContainsLocal(x, 0)
						? ((double)((decimal)window.ToGlobalX(x) - target) + window.Width / 2) * EntityTilePixels + (pixelX - x * EntityTilePixels)
						: double.PositiveInfinity;
				return result;
			});
		}
	}

	private void CreateWallOfFleshBox(On_NPC.orig_CreateBrickBoxForWallOfFlesh orig, NPC wall)
	{
		bool? previous = _boxCrimson;
		bool active = IsInfiniteWorld && !UsesRemoteWindowState;
		_boxCrimson = active && _regionSettings?.BothEvils == true ? WorldGen.genRand.Next(2) == 0 : null;
		try
		{
			orig(wall);
		}
		finally
		{
			_boxCrimson = previous;
			if (active)
			{
				Point center = wall.Center.ToTileCoordinates();
				int radius = wall.width / 2 / EntityTilePixels + 2;
				MarkLocalAreaDirty(center.X - radius, center.Y - radius, center.X + radius, center.Y + radius);
			}
		}
	}

	private void StartWindowHardmode(On_WorldGen.orig_StartHardmode orig)
	{
		// 在原版安排后台任务之前固定视图，不等待生成线程设置 IsGeneratingHardMode。
		bool starting = !Main.hardMode && !UsesRemoteWindowState && IsInfiniteWorld && _hardmodeWindow == null;
		if (starting)
			_hardmodeWindow = _window;
		try
		{
			orig();
		}
		finally
		{
			if (starting && !Main.hardMode)
				_hardmodeWindow = null;
		}
	}

	// GenVars 不随存档保留。只改原版决定 V 带哪侧向外偏移的读点，不在生成线程改全局地牢位置。
	private void ProjectHardmodeDungeon(ILContext il)
	{
		ILCursor cursor = new(il);
		if (!cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld(typeof(GenVars), nameof(GenVars.dungeonX))))
			throw new InvalidOperationException("Missing hardmode dungeon-side check.");
		cursor.EmitDelegate<Func<int, int>>(original =>
		{
			int result = original;
			if (_hardmodeWindow is ActiveWindow window && _dungeonEntrances != null)
			{
				int distance = int.MaxValue;
				for (int x = 0; x < window.Width; x += _geometry.Width)
				{
					if (!window.ContainsLocal(x, 0) || !_dungeonEntrances.TryGet(window.ToGlobalX(x), out GlobalTilePosition entrance) ||
						!window.ContainsGlobal(entrance.X, entrance.Y)) continue;
					int local = window.ToLocalX(entrance.X);
					int delta = Math.Abs(local - window.Width / 2);
					if (delta >= distance) continue;
					result = local;
					distance = delta;
				}
				Mod.Logger.Info($"Hardmode dungeon side: saved generator X={original}, projected X={result}, mapped={distance != int.MaxValue}.");
			}
			return result;
		});
	}

	private void FinishWindowHardmode(On_WorldGen.orig_smCallBack orig, object state)
	{
		ActiveWindow? window = _hardmodeWindow;
		try
		{
			orig(state);
		}
		finally
		{
			if (window != null && _hardmodeWindow == window)
				_completedHardmodeWindow = window;
		}
	}

	private void RunHardmodeStripe(On_WorldGen.orig_GERunner orig, int x, int y, double speedX, double speedY, bool good)
	{
		bool? previous = _stripeCrimson;
		ActiveWindow? window = WorldGen.IsGeneratingHardMode ? _hardmodeWindow : null;
		(int Left, int Right)? previousBounds = _stripeBounds;
		_stripeBounds = window == null ? null : (window.Width, 0);
		bool choose = !good && _hardmodeWindow != null && WorldGen.IsGeneratingHardMode && _regionSettings?.BothEvils == true;
		_stripeCrimson = choose ? WorldGen.genRand.Next(2) == 0 : null;
		try
		{
			orig(x, y, speedX, speedY, good);
			// 每段单独投影，不能把复合窗口里相隔很远的两段合成一个全球区间。
			(int left, int right) = _stripeBounds.GetValueOrDefault();
			for (int i = left; window != null && i < right; i++)
			{
				if (!window.TryGetLocalSegment(i, out _, out int end)) continue;
				int last = Math.Min(end, right) - 1;
				lock (_stripeRanges)
					_stripeRanges.Add(new GlobalRange(window.ToGlobalX(i), window.ToGlobalX(last)));
				i = last;
			}
		}
		finally
		{
			_stripeBounds = previousBounds;
			_stripeCrimson = previous;
		}
	}

	// GERunner 每步计算左右扫描界。只取横向包围区间，不扫描图格，也不另抽一次随机宽度。
	private void CaptureStripeBounds(ILContext il)
	{
		ILCursor cursor = new(il);
		int left = -1, right = -1;
		if (!cursor.TryGotoNext(MoveType.After, i => i.MatchLdcR8(0.5), i => i.MatchMul(), i => i.MatchSub(),
			i => i.MatchConvI4(), i => i.MatchStloc(out left), i => i.MatchLdloc(out _),
			i => i.MatchLdfld<Vector2D>(nameof(Vector2D.X)), i => i.MatchLdloc(out _),
			i => i.MatchLdcR8(0.5), i => i.MatchMul(), i => i.MatchAdd(), i => i.MatchConvI4(), i => i.MatchStloc(out right)))
			throw new InvalidOperationException("Missing GERunner horizontal bounds.");
		cursor.Emit(OpCodes.Ldloc, il.Body.Variables[left]);
		cursor.Emit(OpCodes.Ldloc, il.Body.Variables[right]);
		cursor.EmitDelegate<Action<int, int>>(static (start, end) =>
		{
			if (_stripeBounds is { } bounds)
				_stripeBounds = (Math.Max(0, Math.Min(bounds.Left, start)), Math.Min(Main.maxTilesX, Math.Max(bounds.Right, end)));
		});
	}

	private void LimitNaturalSpread(ILContext il)
	{
		// 只收紧母本自然感染许可。腐化、猩红、神圣共用同一许可入口，按位置判定，不区分图格类型。
		// 保留旅途模式开关、普通草木生长、矿石更新和主动转换。
		ILCursor cursor = new(il);
		int sites = 0;
		while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<WorldGen>(nameof(WorldGen.AllowedToSpreadInfections))))
		{
			cursor.EmitLdarg0();
			cursor.EmitDelegate<Func<bool, int, bool>>(CanSpreadAt);
			sites++;
		}
		if (sites == 0)
			throw new InvalidOperationException($"Missing natural infection check in {il.Method.FullName}.");
	}

	private bool CanSpreadAt(bool allowed, int localX)
	{
		if (allowed && !UsesRemoteWindowState && _initialized && _window is ActiveWindow window &&
			_generator is ChunkGenerator generator)
		{
			allowed = false;
			if (window.ContainsLocal(localX, 0) && _hardmodeWindow == null && !WorldGen.IsGeneratingHardMode)
			{
				long x = window.ToGlobalX(localX);
				foreach (GlobalRange stripe in _stripeRanges)
					allowed |= (Int128)x >= (Int128)stripe.LeftInclusive - stripe.Width && (Int128)x <= (Int128)stripe.RightInclusive + stripe.Width;
				if (!allowed) allowed = InEvilSpreadRange(generator.RuntimeProfile, x);
			}
		}
		return allowed;
	}

	private bool InEvilSpreadRange(TerrainProfile profile, long x)
	{
		// 只放行邪恶气候来源。神圣没有来源格，条带外扩范围之外一律不放行。
		const int step = BiomeStream.RegionWidth;
		long key = ChunkGeometry.FloorDiv(x, step);
		bool allowed = false;
		// 来源在气候格中心，单侧小于半格。左右各扩一个原宽后最多触及紧邻的两个来源格。
		for (long i = key - 1; !allowed && i <= key + 1; i++)
		{
			Int128 center = (Int128)i * step + step / 2;
			if (center < long.MinValue || center > long.MaxValue) continue;
			long axis = (long)center;
			ref (long Axis, GlobalRange? Range) entry = ref _spreadSources[(int)(i & (_spreadSources.Length - 1))];
			if (entry.Axis != axis)
			{
				entry = (axis, null);
				if (profile.ClimateAt(axis).Type is not (BiomeType.Corruption or BiomeType.Crimson)) continue;
				(int left, int right, _) = CorruptionPass.SourceBounds(profile, axis);
				if (right <= left) continue;
				int width = right - left;
				entry.Range = new GlobalRange((long)Int128.Max(long.MinValue, center + left - width),
					(long)Int128.Min(long.MaxValue, center + right - 1 + width));
			}
			allowed = entry.Range?.Contains(x) == true;
		}
		return allowed;
	}

	private void PatchEvilChoice(ILContext il)
	{
		ILCursor cursor = new(il);
		Func<bool, bool> select = il.Method.DeclaringType.Name == nameof(WorldGen)
			? static original => _stripeCrimson ?? original
			: static original => _boxCrimson ?? original;
		int sites = 0;
		while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<WorldGen>(nameof(WorldGen.crimson))))
		{
			cursor.EmitDelegate(select);
			sites++;
		}
		if (sites == 0)
			Mod.Logger.Warn($"Could not locate world evil in {il.Method.FullName}.");
	}

	private void PatchReturnMapIcon(ILContext il)
	{
		ILCursor cursor = new(il);
		if (cursor.TryGotoNext(MoveType.After, i => i.MatchLdfld<Player>(nameof(Player.PotionOfReturnOriginalUsePosition))
			|| i.MatchLdfld<Player>(nameof(Player.PotionOfReturnHomePosition))))
		{
			cursor.EmitDelegate<Func<Vector2?, Vector2?>>(point => IsInfiniteWorld && point == ReturnPortal.Hidden ? null : point);
		}
		else
			Mod.Logger.Warn($"Could not locate return gate icon in {il.Method.FullName}.");
	}

	private void PatchReturnGateCreation(ILContext il)
	{
		ILCursor cursor = new(il);
		if (cursor.TryGotoNext(MoveType.After, i => i.MatchStfld<Player>(nameof(Player.PotionOfReturnHomePosition))))
		{
			// Spawn 可能已移窗。必须在原版发送 PlayerControls 之前改投影，而不是下一帧纠正。
			cursor.EmitLdarg0();
			cursor.EmitDelegate<Action<Player>>(player =>
			{
				if (_drinkingAt is PotionRequest request && _window != null && player.PotionOfReturnHomePosition is Vector2 bottom
					&& ReturnPoint.Capture(_window, bottom) is ReturnPoint home)
				{
					ReturnPortal portal = new(request.ConfirmedOrigin ?? request.Origin, home, request.DepartureLeft);
					player.GetModPlayer<InfiniteWorldPlayer>().Portal = portal;
					portal.Project(player, _window);
				}
			});
		}
		else
			Mod.Logger.Warn("Could not locate the return potion home assignment.");
	}

	private void DrinkReturnPotion(On_Player.orig_DoPotionOfReturnTeleportationAndSetTheComebackPoint orig, Player player)
	{
		if (!TryGetCurrentLayout(out ActiveWindow window) || player.whoAmI != Main.myPlayer)
			orig(player);
		else if (_potionRequest == null && CanOverridePlayerTeleport(player) && ReturnPoint.Capture(window, player.Bottom) is ReturnPoint origin)
		{
			_potionRequest = new PotionRequest(Main.GameUpdateCount, false, origin, () => orig(player))
			{
				DepartureLeft = Main.netMode == NetmodeID.SinglePlayer && window.IsContiguous ? window.ToGlobalX(0) : null
			};
			AdvanceReturnPotion(player);
		}
	}

	private void EnterReturnGate(On_Player.orig_DoPotionOfReturnReturnToOriginalUsePosition orig, Player player)
	{
		if (!IsInfiniteWorld || player.whoAmI != Main.myPlayer || player.GetModPlayer<InfiniteWorldPlayer>().Portal is not ReturnPortal portal)
			orig(player);
		else if (_potionRequest == null && CanOverridePlayerTeleport(player) && _window!.ContainsGlobal(portal.Home.X, 0))
		{
			_potionRequest = new PotionRequest(Main.GameUpdateCount, true, portal.Origin, () => orig(player));
			AdvanceReturnPotion(player);
		}
	}

	private bool CanOverridePlayerTeleport(Player player)
	{
		return _initialized && _window != null && !Main.gameMenu && player.active && !player.dead;
	}

	public bool TryTeleportationPotionWithinLoadedView(Player player)
	{
		if (!IsInfiniteWorld)
		{
			return false;
		}

		if (!CanOverridePlayerTeleport(player))
		{
			return false;
		}

		if (UsesRemoteWindowState)
		{
			return true;
		}

		int playerX = (int)Math.Floor(player.Center.X / 16d);
		if (!_window!.TryGetLocalSegment(playerX, out int segmentStart, out int segmentEnd))
			return false;

		int safePadding = Math.Clamp(RecenterThresholdTiles + 16, 100, Math.Max(100, (segmentEnd - segmentStart) / 4));
		if (_window.IsContiguous)
			safePadding = Math.Max(100, RecenterThresholdTiles + 16);
		int startX = segmentStart + safePadding;
		int endExclusive = segmentEnd - safePadding;
		if (endExclusive <= startX)
		{
			return false;
		}

		int rangeX = endExclusive - startX;
		int rangeY = Math.Max(1, Main.UnderworldLayer - 100);
		bool canSpawn = false;
		Vector2 target = player.CheckForGoodTeleportationSpot(ref canSpawn, startX, rangeX, 100, rangeY, new Player.RandomTeleportationAttemptSettings
		{
			avoidLava = true,
			avoidHurtTiles = true,
			maximumFallDistanceFromOrignalPoint = 100,
			attemptsBeforeGivingUp = 1000
		});
		TeleportPlayer(player, canSpawn ? target : player.position, TeleportationStyleID.TeleportationPotion, !canSpawn);
		return true;
	}

	private static void TeleportPlayer(Player player, Vector2 position, int style, bool failed)
	{
		player.Teleport(position, style);
		player.velocity = Vector2.Zero;
		if (Main.netMode == NetmodeID.Server)
		{
			RemoteClient.CheckSection(player.whoAmI, player.position);
			NetMessage.SendData(MessageID.TeleportEntity, -1, -1, null, 0, player.whoAmI, position.X, position.Y, style, failed ? 1 : 0);
		}
	}

	private static bool ConchPositionDetour(On_TeleportHelpers.orig_RequestMagicConchTeleportPosition orig, Player player, int crawlOffsetX, int startX, out Point landingPoint)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		landingPoint = default;
		bool found = false;
		if (!system.IsInfiniteWorld)
			found = orig(player, crawlOffsetX, startX, out landingPoint);
		else if (!UsesRemoteWindowState && system.CanOverridePlayerTeleport(player) && system._generator is ChunkGenerator generator)
		{
			ActiveWindow previous = system._window!;
			int playerX = (int)(player.Center.X / 16f);
			// 原版从海中向内陆找岸，失败时由 Player.MagicConch 自行尝试反方向。
			if (previous.ContainsLocal(playerX, 0) && generator.FindConchOcean(previous.ToGlobalX(playerX), -crawlOffsetX) is { } sea)
			{
				const int crawlLimit = 400, margin = 40;
				int extent = Math.Max(sea.Radius, crawlLimit + margin);
				GlobalRange target = new(sea.Center - extent, sea.Center + extent);
				if (system.TryCoverRelocationRange(target, player))
				{
					ActiveWindow window = system._window!;
					int center = window.ToLocalX(sea.Center);
					Tile water = Main.tile[center, sea.Level + 1];
					found = water.LiquidAmount > 0 && water.LiquidType == LiquidID.Water &&
						orig(player, crawlOffsetX, center, out landingPoint) && Math.Abs(landingPoint.X - center) < sea.Radius;
					if (!found && window != previous && !system.ExecuteChunkAlignedWindowMove(previous, player))
						system.Mod.Logger.Error("Failed to restore the shared window after a failed Magic Conch landing.");
				}
			}
		}
		return found;
	}

	private static void TeleportationPotionDetour(On_Player.orig_TeleportationPotion orig, Player self)
	{
		if (!ModContent.GetInstance<InfiniteWorldSystem>().TryTeleportationPotionWithinLoadedView(self))
		{
			orig(self);
		}
	}

	private static bool SpawnGetPositionAtWorldSpawnDetour(On_Player.orig_Spawn_GetPositionAtWorldSpawn orig, Player self, ref int floorX, ref int floorY)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		RespawnDestination? prepared = _spawnContextDepth > 0 && _currentSpawnContext == PlayerSpawnContext.ReviveFromDeath
			&& _currentSpawningPlayer == self.whoAmI ? self.GetModPlayer<InfiniteWorldPlayer>().PreparedRespawn : null;
		if (self.whoAmI == Main.myPlayer && system._potionSpawn.HasValue)
			prepared = system._potionSpawn;
		bool projected = system.IsInfiniteWorld && system._initialized && !Main.gameMenu && system._hasWorldSpawn
			&& (system._window!.ContainsGlobal(system._worldSpawnGlobalX, system._worldSpawnTileY)
				|| (Main.netMode == NetmodeID.SinglePlayer && system.MoveWindowToContain(system._worldSpawnGlobalX, self)));
		bool foundSafeSpawn = false;
		if (prepared is { IsBed: false } destination && system._window != null && system._window.ContainsGlobal(destination.Tile.X, destination.Tile.Y))
		{
			floorX = system._window!.ToLocalX(destination.Tile.X);
			floorY = destination.Tile.Y;
		}
		else if (projected)
		{
			int previousX = Main.spawnTileX;
			int previousY = Main.spawnTileY;
			try
			{
				// 原版从 Main 取搜索起点。找不到净空时，原版继续用传入的地板坐标。
				floorX = Main.spawnTileX = system._window!.ToLocalX(system._worldSpawnGlobalX);
				floorY = Main.spawnTileY = system._worldSpawnTileY;
				if (floorX > 0 && floorX < Main.maxTilesX - 1 && floorY >= WorldSpawnSearchUp + WorldSpawnClearance
					&& floorY <= Main.maxTilesY - WorldSpawnSearchDown)
					foundSafeSpawn = orig(self, ref floorX, ref floorY);
			}
			finally
			{
				Main.spawnTileX = previousX;
				Main.spawnTileY = previousY;
			}

			int clearFloor = floorX > 0 && floorX < Main.maxTilesX - 1 ? FindClearWorldSpawnFloor(floorX, floorY) : -1;
			if (clearFloor < 0 && system._window!.TryGetLocalSegment(floorX, out int start, out int end))
			{
				for (int offset = 1; offset < RespawnWindowPaddingTiles && clearFloor < 0; offset++)
				{
					int candidate = floorX - offset;
					if (candidate > start)
						clearFloor = FindClearWorldSpawnFloor(candidate, floorY);
					if (clearFloor < 0 && floorX + offset < end - 1)
					{
						candidate = floorX + offset;
						clearFloor = FindClearWorldSpawnFloor(candidate, floorY);
					}
					if (clearFloor >= 0)
						floorX = candidate;
				}
			}
			if (clearFloor >= 0 && clearFloor != floorY)
			{
				floorY = clearFloor;
				foundSafeSpawn = true;
			}
		}
		else
		{
			foundSafeSpawn = orig(self, ref floorX, ref floorY);
		}
		return foundSafeSpawn;
	}

	private static void FindSpawnDetour(On_Player.orig_FindSpawn orig, Player self)
	{
		orig(self);

		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.IsInfiniteWorld)
		{
			return;
		}

		RespawnDestination? prepared = self.whoAmI == Main.myPlayer ? system._potionSpawn : null;
		if (_spawnContextDepth > 0 && _currentSpawningPlayer == self.whoAmI && _currentSpawnContext == PlayerSpawnContext.ReviveFromDeath)
			prepared = self.GetModPlayer<InfiniteWorldPlayer>().PreparedRespawn;
		if (prepared is RespawnDestination destination)
		{
			self.SpawnX = destination.IsBed ? system._window!.ToLocalX(destination.Tile.X) : -1;
			self.SpawnY = destination.IsBed ? destination.Tile.Y : -1;
			return;
		}

		if (IsPlayerSpawningIntoWorld(self) && system.TryProjectSavedPlayerSpawnIntoWindow(self, out int savedLocalTileX, out int savedLocalTileY))
		{
			self.SpawnX = savedLocalTileX;
			self.SpawnY = savedLocalTileY;
			return;
		}

		system.MigrateLegacyBedSpawn(self);
		if (!system.TryProjectInfiniteBedSpawnIntoWindow(self, out int localTileX, out int localTileY))
		{
			return;
		}

		self.SpawnX = localTileX;
		self.SpawnY = localTileY;
	}

	private static void SpawnDetour(On_Player.orig_Spawn orig, Player self, PlayerSpawnContext context)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.IsInfiniteWorld)
		{
			orig(self, context);
			return;
		}

		InfiniteWorldPlayer infinitePlayer = self.GetModPlayer<InfiniteWorldPlayer>();
		if (context == PlayerSpawnContext.SpawningIntoWorld)
			system.PrepareServerJoinSpawn(self);
		bool reviving = context == PlayerSpawnContext.ReviveFromDeath;
		if (reviving && UsesRemoteWindowState && self.whoAmI == Main.myPlayer && !system.CanReviveClient(infinitePlayer))
			return;

		// 单机没有网络应答。需要换窗时必须在进入原版 Spawn 之前完成，不能把保存期间的推迟当成床失效。
		if (reviving && Main.netMode == NetmodeID.SinglePlayer && system._hasWorldSpawn && system._window != null)
		{
			GlobalTilePosition? bed = infinitePlayer.TryGetInfiniteBedSpawn(out long bedX, out int bedY) ? new(bedX, bedY) : null;
			if (!system._window.ContainsGlobal(system._worldSpawnGlobalX, system._worldSpawnTileY) ||
				bed.HasValue && !system._window.ContainsGlobal(bedX, bedY))
			{
				infinitePlayer.PreparedRespawn = system.PrepareHomeDestination(self, bed);
				if (!infinitePlayer.PreparedRespawn.HasValue)
					return;
			}
		}
		else if (reviving && Main.netMode == NetmodeID.Server && self.dead)
		{
			if (infinitePlayer.PreparedRespawn is not RespawnDestination destination || system._window == null ||
				!system._window.ContainsGlobal(destination.Tile.X, destination.Tile.Y))
				return;
			self.SpawnX = system._window!.ToLocalX(destination.Tile.X);
			self.SpawnY = destination.Tile.Y;
		}

		int previousDepth = _spawnContextDepth;
		PlayerSpawnContext previousContext = _currentSpawnContext;
		int previousPlayer = _currentSpawningPlayer;
		_spawnContextDepth++;
		_currentSpawnContext = context;
		_currentSpawningPlayer = self.whoAmI;
		try
		{
			using MapLightTransition mapLightTransition = !Main.dedServ && self.whoAmI == Main.myPlayer
				? new(system, waitForLocalPlayer: true) : default;
			orig(self, context);
			if (reviving)
			{
				infinitePlayer.PreparedRespawn = null;
				infinitePlayer.PendingRespawn = null;
				infinitePlayer.LastRespawnSectionRequest = null;
			}
			if (context == PlayerSpawnContext.SpawningIntoWorld)
			{
				self.GetModPlayer<InfiniteWorldPlayer>().TryRestoreSavedSpawnPlacement(system);
			}
		}
		finally
		{
			_spawnContextDepth = previousDepth;
			_currentSpawnContext = previousContext;
			_currentSpawningPlayer = previousPlayer;
		}
	}

	private static void ChangeSpawnDetour(On_Player.orig_ChangeSpawn orig, Player self, int x, int y)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (system.IsInfiniteWorld)
		{
			system.TrySetInfiniteBedSpawn(self, x, y);
		}

		orig(self, x, y);
	}

	private static void RemoveSpawnDetour(On_Player.orig_RemoveSpawn orig, Player self)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (system.IsInfiniteWorld)
		{
			self.GetModPlayer<InfiniteWorldPlayer>().ClearInfiniteBedSpawn();
		}

		orig(self);
	}

	private static void SpawnMapLayerDrawDetour(On_SpawnMapLayer.orig_Draw orig, SpawnMapLayer self, ref MapOverlayDrawContext context, ref string text)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.IsInfiniteWorld)
		{
			orig(self, ref context, ref text);
			return;
		}

		if (!system._hasWorldSpawn)
		{
			system.TryCaptureWorldSpawnTruthFromMain();
		}

		if (system._hasWorldSpawn
			&& system.TryProjectGlobalTileIntoCurrentWindow(system._worldSpawnGlobalX, system._worldSpawnTileY, out int worldSpawnX, out int worldSpawnY)
			&& context.Draw(TextureAssets.SpawnPoint.Value, new Vector2(worldSpawnX, worldSpawnY), Alignment.Bottom).IsMouseOver)
		{
			text = Language.GetTextValue("UI.SpawnPoint");
		}

		Player localPlayer = Main.LocalPlayer;
		system.MigrateLegacyBedSpawn(localPlayer);
		InfiniteWorldPlayer infinitePlayer = localPlayer.GetModPlayer<InfiniteWorldPlayer>();
		if (infinitePlayer.TryGetInfiniteBedSpawn(out long bedGlobalTileX, out int bedTileY)
			&& system.TryProjectGlobalTileIntoCurrentWindow(bedGlobalTileX, bedTileY, out int bedSpawnX, out int bedSpawnY)
			&& context.Draw(TextureAssets.SpawnBed.Value, new Vector2(bedSpawnX, bedSpawnY), Alignment.Bottom).IsMouseOver)
		{
			text = Language.GetTextValue("UI.SpawnBed");
		}
	}

	private static void SpawnNPCDetour(On_NPC.orig_SpawnNPC orig)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.IsInfiniteWorld)
		{
			orig();
			return;
		}

		bool counts = system.TryApplyPerViewNearbyNpcCounts(out float[] originalNearbyNpcCounts, out bool[] activeBeforeSpawn);
		Invasion? previous = system._projectedInvasion;

		try
		{
			orig();
		}
		finally
		{
			if (system._projectedInvasion != previous) system.ProjectInvasion(previous);
			if (counts)
			{
				system.AssignNewNpcSpawnLimitViews(activeBeforeSpawn);
				RestoreNearbyNpcCounts(originalNearbyNpcCounts);
			}
		}
	}

	private static void WOFTongueDetour(On_Player.orig_WOFTongue orig, Player self)
	{
		InfiniteWorldSystem? system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (system == null || !system.IsInfiniteWorld || system._window == null)
		{
			orig(self);
			return;
		}

		if (Main.wofNPCIndex < 0 || !Main.npc[Main.wofNPCIndex].active)
		{
			return;
		}

		NPC wof = Main.npc[Main.wofNPCIndex];
		int playerX = (int)Math.Floor(self.Center.X / 16d);
		int wofX = (int)Math.Floor(wof.Center.X / 16d);
		if (!system._window.TryGetLocalSegment(playerX, out int start, out int end) || wofX < start || wofX >= end)
			return;

		float savedX = wof.position.X;
		float safeMin = start * 16f + 700f;
		float safeMax = (end - 40) * 16f;

		if (wof.position.X < safeMin)
		{
			wof.position.X = safeMin;
		}
		else if (wof.position.X > safeMax)
		{
			wof.position.X = safeMax;
		}

		try
		{
			orig(self);
		}
		finally
		{
			wof.position.X = savedX;
		}
	}

	private void OnSmashAltar(On_WorldGen.orig_SmashAltar orig, int i, int j)
	{
		if (!UsesRemoteWindowState && Main.hardMode && !WorldGen.noTileActions && !WorldGen.gen && !Main.drunkWorld && IsInfiniteWorld)
		{
			// 对齐醉酒世界的存档时序：每次换精金档，第二次换秘银档，第三次为下一轮换钴档。
			// 未解锁的档位保留 -1，由原版首次抽取并同步。
			const int tiersPerCycle = 3;
			int tier = WorldGen.altarCount % tiersPerCycle;
			SavedOreTiers.Adamantite = SavedOreTiers.Adamantite switch
			{
				TileID.Adamantite => TileID.Titanium,
				TileID.Titanium => TileID.Adamantite,
				_ => SavedOreTiers.Adamantite
			};
			if (tier == 1)
			{
				SavedOreTiers.Mythril = SavedOreTiers.Mythril switch
				{
					TileID.Mythril => TileID.Orichalcum,
					TileID.Orichalcum => TileID.Mythril,
					_ => SavedOreTiers.Mythril
				};
			}
			else if (tier == 2)
			{
				SavedOreTiers.Cobalt = SavedOreTiers.Cobalt switch
				{
					TileID.Cobalt => TileID.Palladium,
					TileID.Palladium => TileID.Cobalt,
					_ => SavedOreTiers.Cobalt
				};
			}
		}
		orig(i, j);
	}

	private void OnOreRunner(On_WorldGen.orig_OreRunner orig, int i, int j, double strength, int steps, ushort type)
	{
		orig(i, j, strength, steps, type);
		if (_window != null && !UsesRemoteWindowState && Main.hardMode && !WorldGen.gen && strength > 0 && steps > 0
			&& type is TileID.Cobalt or TileID.Palladium or TileID.Mythril or TileID.Orichalcum or TileID.Adamantite or TileID.Titanium)
		{
			// OreRunner 直接写图格，不触发放置回调。中心最多移动 steps - 1 格，另计一格刷帧边界。
			int radius = steps + (int)Math.Ceiling(strength * 0.5);
			MarkLocalAreaDirty(i - radius, j - radius, i + radius, j + radius);
		}
	}

	private void PatchDungeonNpcRespawn(ILContext il)
	{
		ILCursor cursor = new(il);
		ILLabel afterOldMan = null!;
		if (cursor.TryGotoNext(MoveType.AfterLabel,
			i => i.MatchLdsfld<NPC>(nameof(NPC.downedBoss3)), i => i.MatchBrtrue(out afterOldMan),
			i => i.MatchLdloc(out _), i => i.MatchBrtrue(out ILLabel existingOldMan) && existingOldMan.Target == afterOldMan.Target,
			i => i.MatchCall<NPC>("GetSpawnSourceForTownSpawn"),
			i => i.MatchLdsfld<Main>(nameof(Main.dungeonX)), i => i.MatchLdcI4(16), i => i.MatchMul(),
			i => i.MatchLdcI4(8), i => i.MatchAdd(),
			i => i.MatchLdsfld<Main>(nameof(Main.dungeonY)), i => i.MatchLdcI4(16), i => i.MatchMul(),
			i => i.MatchLdcI4(NPCID.OldMan)))
		{
			// 此处仍受原版城镇刷新计时控制，但每个入口独立判断是否已有老人。
			cursor.EmitDelegate<Func<bool>>(() =>
			{
				bool infinite = IsInfiniteWorld;
				if (infinite && _window is ActiveWindow window && Main.netMode != NetmodeID.MultiplayerClient && !NPC.downedBoss3)
					RefreshDungeonOldMen(window, reconcile: false);
				return infinite;
			});
			cursor.Emit(OpCodes.Brtrue, afterOldMan);
		}
		else
			Mod.Logger.Warn("Could not locate the Old Man respawn branch in Main.UpdateTime_SpawnTownNPCs.");
	}

	private void PatchCoastalSpawns(ILContext il)
	{
		// 同一候选点共用一次气候查询。只匹配成对的左右边缘比较，不改以世界宽度为尺度的距离。
		ILCursor depth = new(il);
		int x = -1;
		bool found = depth.TryGotoNext(MoveType.After, i => i.MatchLdloc(out x), i => i.MatchLdloc(out _),
			i => i.MatchCall<WorldGen>(nameof(WorldGen.oceanDepths)));
		ILCursor cursor = new(il);
		List<(Instruction Start, SpawnArea Mask, ILLabel Yes, ILLabel No)> sites = new();
		int oceans = 0, beaches = 0;
		ILLabel near = null!, far = null!;
		while (found && cursor.TryGotoNext(MoveType.Before, i => i.MatchLdloc(x),
			i => i.MatchLdsfld<WorldGen>(nameof(WorldGen.oceanDistance)) || i.MatchLdsfld<WorldGen>(nameof(WorldGen.beachDistance)),
			i => i.MatchBlt(out near) || i.MatchBle(out near), i => i.MatchLdloc(x),
			i => i.MatchLdsfld<Main>(nameof(Main.maxTilesX)), i => i.MatchLdsfld(out _), i => i.MatchSub()))
		{
			Instruction start = cursor.Next;
			bool ocean = start.Next.MatchLdsfld<WorldGen>(nameof(WorldGen.oceanDistance));
			bool inverse = start.Next.Next.MatchBle(out _);
			cursor.Index += 7;
			if (!cursor.Prev.Previous.MatchLdsfld<WorldGen>(ocean ? nameof(WorldGen.oceanDistance) : nameof(WorldGen.beachDistance)))
			{
				found = false;
				break;
			}

			// 沙地内陆条件两次比较都跳到失败分支；地表海滩标志则与高度判断共用 false 出口。
			if (inverse && cursor.Next.MatchBge(out ILLabel outside) && outside.Target == near.Target)
				far = il.DefineLabel(cursor.Next.Next);
			else if (!inverse && cursor.Next.MatchCgt() && start.Previous.MatchBgtUn(out ILLabel belowSurface) &&
				belowSurface.Target.MatchLdcI4(0))
				far = belowSurface;
			else
				found = inverse ? cursor.Next.MatchBlt(out far) : cursor.Next.MatchBle(out far);
			SpawnArea mask = ocean ? SpawnArea.Ocean : SpawnArea.Coast;
			sites.Add(inverse ? (start, SpawnArea.Mapped & ~mask, far, near) : (start, mask, near, far));
			if (ocean) oceans++;
			else beaches++;
		}

		// 不能只迁一侧或只改正向条件，否则同一格可能既是海滩又是内陆。
		if (!found || oceans != 2 || beaches != 8 || il.IndexOf(sites[0].Start) >= depth.Index)
			Mod.Logger.Warn($"Could not verify NPC.SpawnNPC coastal checks ({oceans} ocean, {beaches} beach). Kept vanilla spawning.");
		else
		{
			VariableDefinition area = new(il.Import(typeof(SpawnArea)));
			il.Body.Variables.Add(area);
			foreach ((Instruction start, SpawnArea mask, ILLabel yes, ILLabel no) in sites)
			{
				cursor.Goto(start, MoveType.AfterLabel);
				ILLabel original = il.DefineLabel(start);
				if (start == sites[0].Start)
				{
					cursor.Emit(OpCodes.Ldloc, il.Body.Variables[x]);
					cursor.EmitDelegate<Func<int, SpawnArea>>(localX => GetSpawnCoast(localX).Area);
					cursor.Emit(OpCodes.Stloc, area);
				}
				cursor.Emit(OpCodes.Ldloc, area);
				cursor.Emit(OpCodes.Brfalse, original);
				cursor.Emit(OpCodes.Ldloc, area);
				cursor.Emit(OpCodes.Ldc_I4, (int)mask);
				cursor.Emit(OpCodes.And);
				cursor.Emit(OpCodes.Brtrue, yes);
				cursor.Emit(OpCodes.Br, no);
			}
		}
	}

	private void PatchRemixSpawnRegions(ILContext il)
	{
		// 颠倒世界的地下中心带属于生成区，不是海滩气候。只换比较左值，保留原版比例、偏移和短路顺序。
		ILCursor cursor = new(il);
		int candidate = -1;
		bool found = cursor.TryGotoNext(MoveType.Before, i => i.MatchLdloc(out candidate),
			i => i.MatchStfld<NPCSpawnInfo>(nameof(NPCSpawnInfo.SpawnTileX)));
		List<Instruction> sites = new();
		foreach ((double left, double right, int pairs, bool player) in new[]
		{
			(0.43, 0.57, 1, false), (0.38, 0.62, 2, false), (0.39, 0.61, 2, true)
		})
		{
			cursor.Index = 0;
			int count = 0;
			double ratio = 0;
			while (found && cursor.TryGotoNext(MoveType.Before, i => i.MatchConvR8(),
				i => i.MatchLdsfld<Main>(nameof(Main.maxTilesX)), i => i.MatchConvR8(),
				i => i.MatchLdcR8(out ratio) && (ratio == left || ratio == right), i => i.MatchMul()))
			{
				Instruction source = cursor.Prev;
				if (player)
				{
					Instruction component = source.Previous.Previous;
					found = source.MatchDiv() && source.Previous.MatchLdcR4(EntityTilePixels) &&
						component.MatchLdfld<Vector2>(nameof(Vector2.X)) && component.Previous.MatchCallOrCallvirt(typeof(Entity), "get_Center");
				}
				else
					found = source.MatchLdloc(candidate);
				found &= ratio == (count % 2 == 0 ? left : right);
				cursor.Index++;
				sites.Add(cursor.Next);
				count++;
			}
			found &= count == pairs * 2;
		}
		if (!found)
			Mod.Logger.Warn("Could not verify Remix region bounds in NPC.SpawnNPC. Kept vanilla Remix bounds.");
		else foreach (Instruction site in sites)
		{
			cursor.Goto(site, MoveType.Before);
			cursor.EmitDelegate<Func<double, double>>(RemixSpawnRegionX);
		}
	}

	private double RemixSpawnRegionX(double localX)
	{
		double x = localX;
		if (Main.remixWorld && IsInfiniteWorld && !UsesRemoteWindowState)
		{
			int tileX = (int)Math.Floor(localX);
			// 与 ChunkGenContext.RegionStartX 同一分区；玩家中心保留亚图格精度，未映射列不参与区间比较。
			x = _initialized && _window is ActiveWindow window && window.ContainsLocal(tileX, 0) && _regionSettings is { } settings
				? ChunkGeometry.FloorMod(window.ToGlobalX(tileX), settings.Width) + (localX - tileX)
				: double.NaN;
		}
		return x;
	}

	private void PatchAnglerSwimming(ILContext il)
	{
		ILCursor cursor = new(il);
		ILLabel end = null!, home = null!, turn = null!;
		bool found = cursor.TryGotoNext(MoveType.After, i => i.MatchLdarg(0), i => i.MatchLdfld<NPC>(nameof(NPC.type)),
			i => i.MatchLdcI4(NPCID.Angler), i => i.MatchBneUn(out end), i => i.MatchLdarg(0),
			i => i.MatchLdfld<NPC>(nameof(NPC.homeless)), i => i.MatchBrfalse(out ILLabel target) && target.Target == end.Target,
			i => i.MatchLdarg(0), i => i.MatchLdfld<Entity>(nameof(Entity.wet)),
			i => i.MatchBrfalse(out ILLabel target) && target.Target == end.Target);
		ILCursor direction = cursor.Clone();
		if (found && direction.TryGotoNext(MoveType.After, i => i.MatchBlt(out home)) &&
			direction.TryGotoNext(MoveType.After, i => i.MatchBleUn(out turn), i => i == home.Target && i.MatchLdarg(0),
				i => i.MatchLdarg(0), i => i.MatchLdfld<NPC>(nameof(NPC.homeless)), i => i.MatchLdsfld<Main>(nameof(Main.spawnTileX)),
				i => i.MatchLdsfld<Main>(nameof(Main.spawnTileY)), i => i.MatchCall<NPC>(nameof(NPC.UpdateHomeTileState))) &&
			direction.Index < il.IndexOf(turn.Target) && il.IndexOf(turn.Target) < il.IndexOf(end.Target))
		{
			// 复用原版的家坐标更新和 ai 状态写入，只跳过后面的窗口边缘转向。
			direction.Goto(turn.Target, MoveType.Before);
			direction.EmitDelegate<Func<bool>>(() => IsInfiniteWorld);
			direction.Emit(OpCodes.Brtrue, end);
			ILLabel original = il.DefineLabel(cursor.Next);
			cursor.EmitDelegate<Func<bool>>(() => IsInfiniteWorld);
			cursor.Emit(OpCodes.Brfalse, original);
			cursor.Emit(OpCodes.Ldarg_0);
			cursor.EmitDelegate<Func<NPC, bool>>(TurnAnglerToShore);
			cursor.Emit(OpCodes.Brtrue, home);
			cursor.Emit(OpCodes.Br, end);
		}
		else
			Mod.Logger.Warn("Could not locate the Angler swimming branch in NPC.AI_007_TownEntities.");
	}

	private void PatchDungeonNpcHome(ILContext il)
	{
		ILCursor cursor = new(il);
		if (cursor.TryGotoNext(MoveType.AfterLabel,
			i => i.MatchLdarg(0), i => i.MatchLdfld<NPC>(nameof(NPC.type)), i => i.MatchLdcI4(NPCID.OldMan), i => i.MatchBneUn(out _),
			i => i.MatchLdsfld<Main>(nameof(Main.netMode)), i => i.MatchLdcI4(NetmodeID.MultiplayerClient), i => i.MatchBeq(out _),
			i => i.MatchLdarg(0), i => i.MatchLdcI4(0),
			i => i.MatchLdsfld<Main>(nameof(Main.dungeonX)), i => i.MatchLdsfld<Main>(nameof(Main.dungeonY)),
			i => i.MatchCall<NPC>("UpdateHomeTileState"), i => i.MatchLdsfld<NPC>(nameof(NPC.downedBoss3))))
		{
			cursor.Index += 7;
			Instruction update = cursor.Next.Next.Next.Next.Next;
			MethodReference updateHome = (MethodReference)update.Operand;
			ILLabel checkBoss = il.DefineLabel(update.Next);
			VariableDefinition maybeHome = new(il.Import(typeof(Point?)));
			VariableDefinition localHome = new(il.Import(typeof(Point)));
			il.Body.Variables.Add(maybeHome);
			il.Body.Variables.Add(localHome);
			cursor.RemoveRange(5);
			cursor.Emit(OpCodes.Ldarg_0);
			cursor.EmitDelegate<Func<NPC, Point?>>(GetDungeonOldManHome);
			cursor.Emit(OpCodes.Stloc, maybeHome);
			cursor.Emit(OpCodes.Ldloca, maybeHome);
			cursor.Emit(OpCodes.Call, typeof(Point?).GetProperty(nameof(Nullable<Point>.HasValue))!.GetMethod!);
			cursor.Emit(OpCodes.Brfalse, checkBoss);
			cursor.Emit(OpCodes.Ldloca, maybeHome);
			cursor.Emit(OpCodes.Call, typeof(Point?).GetMethod(nameof(Nullable<Point>.GetValueOrDefault), Type.EmptyTypes)!);
			cursor.Emit(OpCodes.Stloc, localHome);
			cursor.Emit(OpCodes.Ldarg_0);
			cursor.Emit(OpCodes.Ldc_I4_0);
			cursor.Emit(OpCodes.Ldloca, localHome);
			cursor.Emit(OpCodes.Ldfld, typeof(Point).GetField(nameof(Point.X))!);
			cursor.Emit(OpCodes.Ldloca, localHome);
			cursor.Emit(OpCodes.Ldfld, typeof(Point).GetField(nameof(Point.Y))!);
			cursor.Emit(OpCodes.Call, updateHome);
		}
		else
			Mod.Logger.Warn("Could not locate the Old Man home update in NPC.AI_007_TownEntities.");
	}

	private void PatchDungeonBossSource(ILContext il)
	{
		ILCursor cursor = new(il);
		int slot = 0;
		ILLabel nextNpc = null!;
		if (cursor.TryGotoNext(MoveType.AfterLabel,
			i => i.MatchLdsfld<Main>(nameof(Main.npc)), i => i.MatchLdloc(out slot), i => i.OpCode == OpCodes.Ldelem_Ref,
			i => i.MatchLdfld<Entity>(nameof(Entity.active)), i => i.MatchBrfalse(out nextNpc),
			i => i.MatchLdsfld<Main>(nameof(Main.npc)), i => i.MatchLdloc(slot), i => i.OpCode == OpCodes.Ldelem_Ref,
			i => i.MatchLdfld<NPC>(nameof(NPC.type)), i => i.MatchLdcI4(NPCID.OldMan), i => i.MatchBneUn(out _)))
		{
			VariableDefinition summoner = new(il.Import(typeof(int)));
			il.Body.Variables.Add(summoner);
			cursor.Index += 5;
			cursor.Emit(OpCodes.Ldloc, summoner);
			cursor.Emit(OpCodes.Ldloc, il.Body.Variables[slot]);
			cursor.EmitDelegate<Func<int, int, bool>>(static (selected, candidate) => selected >= 0 && selected != candidate);
			cursor.Emit(OpCodes.Brtrue, nextNpc);
			cursor.Index = 0;
			cursor.Emit(OpCodes.Ldarg_0);
			cursor.EmitDelegate<Func<int, int>>(FindDungeonSkeletronSummoner);
			cursor.Emit(OpCodes.Stloc, summoner);
		}
		else
			Mod.Logger.Warn("Could not locate the Old Man source in NPC.SpawnSkeletron.");
	}
}

// 地图钩子由地图系统实例持有，避免依赖两个 ModSystem 的加载先后。
public sealed partial class InfiniteWorldMapSystem
{
	private bool _mapHooksRegistered;
	private bool _teleportHooksRegistered;

	public override void Load()
	{
		if (!Main.dedServ && !_mapHooksRegistered)
		{
			_mapHooksRegistered = true;
			On_Main.DrawMap += DrawMapDetour;
			On_TeleportPylonsMapLayer.Draw += DrawPylonLayer;
			IL_Main.DrawMap += PatchFullscreenViewport;
			IL_NewMultiplayerClosePlayersOverlay.Draw += PatchTeamNames;
			IL_LegacyMultiplayerClosePlayersOverlay.Draw += PatchTeamNames;
		}
	}

	public override void PostSetupContent()
	{
		if (!Main.dedServ && !_teleportHooksRegistered)
		{
			_teleportHooksRegistered = true;
			On_Player.Teleport += OnPlayerTeleport;
			On_TeleportPylonsSystem.RequestTeleportation += OnPylonRequest;
			On_Player.UnityTeleport += OnWormholeRequest;
			IL_MessageBuffer.GetData += PatchMapTeleportResponse;
		}
	}
}
