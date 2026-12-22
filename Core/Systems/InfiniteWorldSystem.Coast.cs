using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.IO;
using Terraria.Map;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private const float WaveTransitionTiles = 100f;

	private (WorldFileData? File, uint Tick, bool Infinite) _coastCheck;
	private ActiveWindow? _coastWindow;
	private ReadOnlyMemory<(int Start, int End)> _coasts;

	// 按气候段跳到下一处边界。沙漠计数的逐格循环只查当前窗口的半开区间。
	private bool EnsureWindowClimate(ActiveWindow window)
	{
		if (_coastWindow != window && !UsesRemoteWindowState && _generator is ChunkGenerator generator &&
			generator.RuntimeProfile is { Regions: { } settings, PublishedLevels: not null } profile)
		{
			List<(int Start, int End)> ranges = new();
			List<BiomeVisualRange> visuals = new();
			Dictionary<long, BiomeVisuals> sources = new();
			int localX = 0;
			BiomeType previous = default;
			long key = 0;
			while (localX < window.Width)
			{
				if (!window.TryGetLocalSegment(localX, out int start, out int limit))
				{
					localX += window.ChunkWidth;
					continue;
				}

				long x = window.ToGlobalX(localX);
				BiomeSegment segment = profile.ClimateAt(x);
				int remaining = segment.Width - checked((int)(x - segment.StartX));
				if (remaining <= 0)
					throw new InvalidOperationException($"Climate segment does not cover global column {x}.");
				int end = Math.Min(limit, localX + remaining);
				bool coastal = segment.Type is BiomeType.Beach or BiomeType.Ocean;
				if (localX == start || segment.Type != previous)
				{
					// 两岸与海面已有共同来源。只有映射段从群系中间切入时，才需向左找真实起点。
					key = localX == start && !coastal ? FindVisualSource(profile, segment) : segment.ClimateSource;
				}
				previous = segment.Type;
				if (!sources.TryGetValue(key, out BiomeVisuals? styles))
				{
					styles = new BiomeVisuals(settings.Seed, key);
					if (_visualEdits.TryGetValue(key, out byte[]? saved)) styles.LoadEdits(saved);
					sources.Add(key, styles);
				}
				if (visuals.Count > 0 && visuals[^1].End == localX && visuals[^1].Styles == styles)
					visuals[^1] = visuals[^1] with { End = end };
				else
					visuals.Add(new(localX, end, styles));

				if (coastal && ranges.Count > 0 && ranges[^1].End == localX)
					ranges[^1] = (ranges[^1].Start, end);
				else if (coastal)
					ranges.Add((localX, end));
				localX = end;
			}
			_coasts = ranges.ToArray();
			_visualRanges = visuals.ToArray();
			_coastWindow = window;
		}
		return _coastWindow == window;
	}

	private static long FindVisualSource(TerrainProfile profile, BiomeSegment segment)
	{
		// 正式布局每区都有不同的丛林和沙漠来源。跨区时最多回看两个区宽，不按列或区块扫描。
		long start = segment.StartX;
		long reach = 2L * profile.Regions!.Width;
		while (segment.StartX > long.MinValue && start - segment.StartX < reach)
		{
			BiomeSegment left = profile.ClimateAt(segment.StartX - 1);
			if (left.Type != segment.Type) break;
			segment = left;
		}
		return segment.ClimateSource;
	}

	private bool IsCoastColumn(int localX)
	{
		bool coast = false;
		if (_initialized && _window is ActiveWindow window && EnsureWindowClimate(window))
		{
			foreach ((int start, int end) in _coasts.Span)
			{
				if (localX >= end) continue;
				coast = localX >= start;
				break;
			}
		}
		return coast;
	}

	private bool UseRuntimeCoast
	{
		get
		{
			// 建图重试也会调用 oceanDepths。只接管运行中的无限世界，未映射的列不算海岸。
			bool running = _window != null && !WorldGen.gen && !WorldGen.generatingWorld && !Main.gameMenu;
			bool active = false;
			if (running && !UsesRemoteWindowState && Main.ActiveWorldFileData is WorldFileData file)
			{
				// SceneMetrics 会逐格查沙块；同一帧不要反复拼接 tML 世界头的模组键。
				if (_coastCheck.File != file || _coastCheck.Tick != Main.GameUpdateCount)
					_coastCheck = (file, Main.GameUpdateCount, IsInfiniteWorld);
				active = _coastCheck.Infinite;
			}
			else if (running)
				active = IsInfiniteWorld;
			return active;
		}
	}

	private bool OceanDepths(On_WorldGen.orig_oceanDepths orig, int x, int y)
	{
		// 部分版本的 DrawBackground 用半屏高度计算横坐标；只校正绘制作用域内的镜头采样。
		if (_caveSample is { } sample && y == sample.Y && (x == sample.HeightX || x == sample.WidthX))
			x = sample.LocalX;
		return UseRuntimeCoast ? y <= WorldGen.oceanLevel && IsCoastColumn(x) : orig(x, y);
	}

	private float WaveInlandDistance(float vanilla, Point center)
	{
		float distance = vanilla;
		if (UseRuntimeCoast && _initialized && _window is ActiveWindow window)
		{
			distance = WaveTransitionTiles;
			ReadOnlySpan<(int Start, int End)> coasts = window.TryGetLocalSegment(center.X, out int left, out int right) && EnsureWindowClimate(window)
				? _coasts.Span : default;
			// 原版严格比较两侧边界，海岸 [start, end) 外的第一列是渐变的零点。
			foreach ((int start, int end) in coasts)
			{
				if (end <= left) continue;
				if (start >= right) break;
				distance = Math.Min(distance, Math.Max(start - 1 - center.X, center.X - end));
				if (start > center.X || distance <= 0) break;
			}
		}
		return distance;
	}

	private void PatchCoastalDistortion(ILContext il)
	{
		// 热浪开关与强度共用同一个布尔值。保留地表高度的短路和原来的两个赋值分支。
		ILCursor heat = new(il);
		ILLabel inland = null!, ocean = null!, store = null!;
		int center = -1;
		bool found = heat.TryGotoNext(MoveType.Before,
			i => i.MatchCall<Player>("get_" + nameof(Player.ZoneOverworldHeight)), i => i.MatchBrfalse(out inland),
			i => i.MatchLdloc(out center), i => i.MatchLdfld<Point>(nameof(Point.X)),
			i => i.MatchLdcI4(WorldGen.beachDistance), i => i.MatchBlt(out ocean),
			i => i.MatchLdloc(center), i => i.MatchLdfld<Point>(nameof(Point.X)),
			i => i.MatchLdsfld<Main>(nameof(Main.maxTilesX)), i => i.MatchLdcI4(WorldGen.beachDistance),
			i => i.MatchSub(), i => i.MatchCgt(), i => i.MatchBr(out store),
			i => i == ocean.Target && i.MatchLdcI4(1), i => i.MatchBr(out ILLabel done) && done.Target == store.Target,
			i => i == inland.Target && i.MatchLdcI4(0), i => i == store.Target && i.MatchStloc(out _));
		if (found)
		{
			heat.Index += 2;
			EmitCoastComparison(heat, (ocean, inland));
		}
		else
			Mod.Logger.Warn($"Could not verify the heat coast check in {il.Method.Name}. Kept vanilla heat distortion.");

		// 水波不受地表布尔值限制。只替换减去海滩宽度后的距离，保留原版渐变、风雨和深度系数。
		ILCursor wave = new(il);
		int edge = -1;
		found = wave.TryGotoNext(MoveType.After, i => i.MatchLdstr("WaterDistortion")) &&
			wave.TryGotoNext(MoveType.After,
				i => i.MatchLdloc(out center), i => i.MatchLdfld<Point>(nameof(Point.X)), i => i.MatchConvR4(),
				i => i.MatchLdsfld<Main>(nameof(Main.maxTilesX)), i => i.MatchConvR4(), i => i.MatchLdcR4(0.5f),
				i => i.MatchMul(), i => i.MatchSub(), i => i.MatchCall(typeof(Math), nameof(Math.Abs)),
				i => i.MatchSub(), i => i.MatchStloc(out edge)) &&
			wave.TryGotoNext(MoveType.Before, i => i.MatchLdloc(edge), i => i.MatchLdcR4(WorldGen.beachDistance),
				i => i.MatchSub(), i => i.MatchLdcR4(WaveTransitionTiles), i => i.MatchDiv());
		if (found)
		{
			wave.Index += 3;
			wave.Emit(OpCodes.Ldloc, il.Body.Variables[center]);
			wave.EmitDelegate<Func<float, Point, float>>(WaveInlandDistance);
		}
		else
			Mod.Logger.Warn($"Could not verify the water coast distance in {il.Method.Name}. Kept vanilla water distortion.");
	}

	private void GetSeaOatsMapOption(On_MapHelper.orig_GetTileBaseOption orig, int x, int y, int tileType, Tile tileCache, ref int baseOption)
	{
		orig(x, y, tileType, tileCache, ref baseOption);
		// 只接管原版的普通/海岸二选一。保留邪恶、神圣和其他模组已更改的配色。
		if (tileType == TileID.SeaOats && baseOption is 0 or 1 && UseRuntimeCoast && _initialized &&
			_window is ActiveWindow window && window.ContainsLocal(x, y))
		{
			int vanilla = x < WorldGen.beachDistance || x > Main.maxTilesX - WorldGen.beachDistance ? 1 : 0;
			if (baseOption == vanilla)
				baseOption = IsCoastColumn(x) ? 1 : 0;
		}
	}

	private void PatchFullscreenMapCoast(ILContext il)
	{
		// 全屏地图内联了两侧距离判断，不经过 oceanDepths。保留原来的相机高度和群系优先级。
		ILCursor cursor = new(il);
		ILLabel ocean = null!, inland = null!;
		int center = -1;
		bool found = cursor.TryGotoNext(MoveType.Before,
			i => i.MatchBgeUn(out inland), i => i.MatchLdloc(out center),
			i => i.MatchLdcI4(WorldGen.beachDistance), i => i.MatchBlt(out ocean),
			i => i.MatchLdloc(center), i => i.MatchLdsfld<Main>(nameof(Main.maxTilesX)),
			i => i.MatchLdcI4(WorldGen.beachDistance), i => i.MatchSub(),
			i => i.MatchBle(out ILLabel skip) && skip.Target == inland.Target,
			i => i == ocean.Target && i.MatchLdcI4(out _), i => i.MatchStloc(out _),
			i => i.MatchBr(out _), i => i == inland.Target);
		if (found)
			EmitCoastComparison(cursor, (ocean, inland));
		else
			Mod.Logger.Warn($"Could not verify the coast check in {il.Method.Name}. Kept vanilla map backgrounds.");
	}

	private void PatchFishingCoast(ILContext il)
	{
		// 松露虫和海洋鱼池都取浮标 X。只替换左右边缘比较，保留高度、池水量、任务和随机分支。
		ILCursor cursor = new(il);
		ILLabel water = null!, inland = null!;
		Instruction source = null!;
		bool found = cursor.TryGotoNext(MoveType.Before,
			i => (source = i).MatchLdarg(out _) || i.MatchLdloc(out _),
			i => i.MatchLdfld<FishingAttempt>(nameof(FishingAttempt.X)),
			i => i.MatchLdcI4(WorldGen.beachDistance), i => i.MatchBlt(out water),
			i => i.OpCode == source.OpCode && Equals(i.Operand, source.Operand),
			i => i.MatchLdfld<FishingAttempt>(nameof(FishingAttempt.X)),
			i => i.MatchLdsfld<Main>(nameof(Main.maxTilesX)), i => i.MatchLdcI4(WorldGen.beachDistance),
			i => i.MatchSub(), i => i.MatchBle(out inland),
			i => i == water.Target && i.OpCode == source.OpCode && Equals(i.Operand, source.Operand),
			i => i.MatchLdfld<FishingAttempt>(nameof(FishingAttempt.waterTilesCount)), i => i.MatchLdcI4(out _),
			i => i.MatchBle(out ILLabel fail) && fail.Target == inland.Target);
		if (!found || il.IndexOf(inland.Target) <= il.IndexOf(water.Target))
			Mod.Logger.Warn($"Could not verify the bobber coast check in {il.Method.Name}. Kept vanilla fishing.");
		else
			EmitCoastComparison(cursor, (water, inland));
	}

	private void EmitCoastComparison(ILCursor cursor, (ILLabel Ocean, ILLabel Inland) targets)
	{
		// 各调用点均在第三条指令前将局部 X 压栈。普通世界沿用原比较，不重新加载 X。
		cursor.Index += 2;
		ILLabel original = cursor.Context.DefineLabel(cursor.Next);
		cursor.EmitDelegate<Func<bool>>(() => UseRuntimeCoast);
		cursor.Emit(OpCodes.Brfalse, original);
		cursor.EmitDelegate<Func<int, bool>>(IsCoastColumn);
		cursor.Emit(OpCodes.Brtrue, targets.Ocean);
		cursor.Emit(OpCodes.Br, targets.Inland);
	}

	[Flags]
	private enum SpawnArea
	{
		Vanilla = 0,
		Unmapped = 1,
		Inland = 2,
		Beach = 4,
		Ocean = 8,
		Coast = Beach | Ocean,
		Mapped = Inland | Coast
	}

	// 方向指向陆地。客户端没有生成设置，沿用服务端同步的方向，不从本地窗口边缘推断。
	private (SpawnArea Area, int Direction) GetSpawnCoast(int localX)
	{
		(SpawnArea Area, int Direction) coast = (SpawnArea.Unmapped, 0);
		if (!IsInfiniteWorld)
			coast = (SpawnArea.Vanilla, 0);
		else if (!UsesRemoteWindowState && _initialized && _window is ActiveWindow window && window.ContainsLocal(localX, 0) &&
			_generator is ChunkGenerator generator && generator.RuntimeProfile is { PublishedLevels: not null } profile)
		{
			long x = window.ToGlobalX(localX);
			BiomeSegment segment = profile.ClimateAt(x);
			if (segment.Type == BiomeType.Ocean)
				coast = (SpawnArea.Ocean, x < segment.StartX + segment.Width / 2 ? -1 : 1);
			else if (segment.Type == BiomeType.Beach)
				// FindClimateSegment 对同一来源依次编号为左岸、水域、右岸，负坐标也使用向下取模。
				coast = (SpawnArea.Beach, ChunkGeometry.FloorMod(segment.SegmentIndex, 3) == 0 ? -1 : 1);
			else
				coast = (SpawnArea.Inland, 0);
		}
		return coast;
	}

	private bool TurnAnglerToShore(NPC npc)
	{
		int direction = GetSpawnCoast((int)Math.Floor(npc.Center.X / EntityTilePixels)).Direction;
		if (direction != 0 && npc.direction != direction)
		{
			npc.direction = direction;
			npc.netUpdate = true;
		}
		return direction != 0;
	}
}
