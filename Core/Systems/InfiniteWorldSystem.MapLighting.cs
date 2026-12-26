using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using ReLogic.Threading;
using Terraria;
using Terraria.Graphics.Light;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private const int MapLightRecoveryPasses = 4;
	private const int MapLightJumpTiles = 16;
	private const int LegacyMapLightJumpTiles = 5;
	private const int MapLightSectionPadding = 40;
	[ThreadStatic]
	private static bool _inlineLightBlur;
	private readonly object _mapLightingLock = new();
	private readonly List<Point> _mapLightMissingSections = new();
	private Rectangle _mapLightCurrentArea;
	private Vector2? _mapLightLastPlayer;
	private LightMode? _mapLightMode;
	private int _mapLightPassesRemaining;
	private bool _mapLightNeedsClear;
	private bool _mapLightWaitForPlayer;
	private bool _mapLightClipsExport;
	private int _mapLightTransitionDepth;

	private readonly struct MapLightTransition : IDisposable
	{
		private readonly InfiniteWorldSystem? _system;
		private readonly ActiveWindow? _previous;

		public MapLightTransition(InfiniteWorldSystem system, bool waitForLocalPlayer)
		{
			_system = system;
			Interlocked.Increment(ref system._mapLightTransitionDepth);
			Monitor.Enter(system._mapLightingLock);
			if (Program.IsMainThread && system._initialized && !system._mapLightNeedsClear && !system._mapLightWaitForPlayer &&
				system._mapLightMissingSections.Count == 0 && system._mapLightMode == Lighting.Mode)
				_previous = system._window;
			system._mapLightNeedsClear = true;
			system._mapLightWaitForPlayer = waitForLocalPlayer;
			system._mapLightMissingSections.Clear();
		}

		public void CompleteMove(ActiveWindow next)
		{
			if (_previous != null && _system != null && _system._initialized && _system.TryShiftLighting(_previous, next))
			{
				_system._mapLightNeedsClear = false;
				_system._mapLightWaitForPlayer = false;
				// 原版预绘制可能仍传入旧窗口的矩形。只延迟地图导出，不打断光照轮转。
				_system._mapLightPassesRemaining = MapLightRecoveryPasses;
			}
		}

		public void Dispose()
		{
			if (_system != null)
			{
				Monitor.Exit(_system._mapLightingLock);
				Interlocked.Decrement(ref _system._mapLightTransitionDepth);
			}
		}
	}

	private const BindingFlags LightFields = BindingFlags.Instance | BindingFlags.NonPublic;
	private static readonly FieldInfo? ModernLights = typeof(LightingEngine).GetField("_perFrameLights", LightFields);
	private static readonly FieldInfo? LegacyLights = typeof(LegacyLighting).GetField("_tempLights", LightFields);

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "NewEngine")]
	private static extern ref LightingEngine ModernEngine(Lighting? owner);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_activeProcessedArea")]
	private static extern ref Rectangle ActiveLightArea(LightingEngine engine);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_workingProcessedArea")]
	private static extern ref Rectangle WorkingLightArea(LightingEngine engine);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_requestedRectLeft")]
	private static extern ref int LegacyLightLeft(LegacyLighting engine);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_requestedRectRight")]
	private static extern ref int LegacyLightRight(LegacyLighting engine);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_scrX")]
	private static extern ref int LegacyScanX(LegacyLighting engine);

	private bool TryShiftLighting(ActiveWindow previous, ActiveWindow next)
	{
		// 两张光照图分别对应上次提交与正在扫描的区域。只有整个采样范围都保留在同一段时才能共用偏移。
		Rectangle bounds = _mapLightCurrentArea;
		bounds.Inflate(MapLightSectionPadding, 0);
		LightingEngine? modern = Lighting.UsingNewLighting ? ModernEngine(null) : null;
		if (modern != null)
		{
			bounds = Rectangle.Union(bounds, ActiveLightArea(modern));
			if (!WorkingLightArea(modern).IsEmpty)
				bounds = Rectangle.Union(bounds, WorkingLightArea(modern));
		}

		bool shifted = false;
		if (!_mapLightCurrentArea.IsEmpty && _mapLightLastPlayer is Vector2 player &&
			previous.TryGetLocalSegment(bounds.Left, out _, out int end) && bounds.Right <= end &&
			next.ContainsGlobalRange(previous.ToGlobalX(bounds.Left), previous.ToGlobalX(bounds.Right - 1)))
		{
			int dx = next.ToLocalX(previous.ToGlobalX(bounds.Left)) - bounds.Left;
			int pixels = dx * EntityTilePixels;
			if (dx == 0)
				shifted = true;
			else if (modern != null && !ActiveLightArea(modern).IsEmpty && ModernLights?.GetValue(modern) is IList lights)
			{
				// 瞬时光源按旧局部坐标排队，不能写入新槽。已计算的亮度与传播阶段保持不变。
				lights.Clear();
				ActiveLightArea(modern).X += dx;
				if (!WorkingLightArea(modern).IsEmpty)
					WorkingLightArea(modern).X += dx;
				shifted = true;
			}
			else if (modern == null && LegacyLights?.GetValue(Lighting.LegacyEngine) is IDictionary pending)
			{
				pending.Clear();
				LegacyLightLeft(Lighting.LegacyEngine) += dx;
				LegacyLightRight(Lighting.LegacyEngine) += dx;
				LegacyScanX(Lighting.LegacyEngine) += dx;
				shifted = true;
			}

			if (shifted && dx != 0)
			{
				_mapLightCurrentArea.X += dx;
				_mapLightLastPlayer = new Vector2(player.X + pixels, player.Y);
				Main.screenLastPosition.X += pixels;
				Main.sceneTilePos.X += pixels;
				Main.sceneTile2Pos.X += pixels;
				Main.sceneWallPos.X += pixels;
				Main.sceneWaterPos.X += pixels;
				Main.sceneBackgroundPos.X += pixels;
			}
		}
		return shifted;
	}

	private void LoadMapLighting()
	{
		if (!Main.dedServ)
		{
			On_Lighting.LightTiles += LightTilesForWindow;
			IL_LightMap.BlurPass += RouteLightBlur;
			IL_WaterfallManager.FindWaterfalls += GuardWindowWaterfalls;
			IL_LightingEngine.ExportToMiniMap += ClipModernMapLighting;
			IL_LegacyLighting.TryUpdatingMapWithLight += ClipLegacyMapLighting;
		}
	}

	public override void Unload()
	{
		ChunkGenTasks.Unload();
		On_Sign.TextSign -= OnSignTextChanged;
		On_WorldGen.SmashAltar -= OnSmashAltar;
		On_WorldGen.OreRunner -= OnOreRunner;
		if (!Main.dedServ)
		{
			On_Lighting.LightTiles -= LightTilesForWindow;
			IL_LightMap.BlurPass -= RouteLightBlur;
			IL_WaterfallManager.FindWaterfalls -= GuardWindowWaterfalls;
			IL_LightingEngine.ExportToMiniMap -= ClipModernMapLighting;
			IL_LegacyLighting.TryUpdatingMapWithLight -= ClipLegacyMapLighting;
		}
	}

	private void LightTilesForWindow(On_Lighting.orig_LightTiles orig, int left, int right, int top, int bottom)
	{
		if (!IsInfiniteWorld || Main.gameMenu)
		{
			orig(left, right, top, bottom);
		}
		else if (!Main.mapEnabled)
		{
			_mapLightNeedsClear = true;
			ProcessWindowLighting(orig, new Rectangle(left, top, right - left, bottom - top));
		}
		// 网络线程可能正在重投影。跳过这一次光照，绘制线程不等窗口切换。
		else if (Volatile.Read(ref _mapLightTransitionDepth) == 0 && Monitor.TryEnter(_mapLightingLock))
		{
			bool insertedDelay = false;
			bool completed = false;
			try
			{
				if (Volatile.Read(ref _mapLightTransitionDepth) == 0)
				{
					Rectangle requested = new(left, top, right - left, bottom - top);
					Rectangle area = PrepareMapLighting(requested);
					bool delayExport = !_initialized || _mapLightWaitForPlayer || _mapLightPassesRemaining > 0;
					insertedDelay = delayExport && Main.mapDelay == 0;
					if (insertedDelay)
						Main.mapDelay = 1;
					_mapLightClipsExport = _initialized && !delayExport;
					int previousPhase = Main.renderCount;
					ProcessWindowLighting(orig, area);
					if (_mapLightPassesRemaining > 0 && _initialized && !_mapLightWaitForPlayer && Main.renderCount != previousPhase)
						_mapLightPassesRemaining--;
					if (!delayExport && _potionLighting is { } potion)
					{
						Mod.Logger.Info($"ReturnPotion {potion.Id} firstNormalLightingMs={Stopwatch.GetElapsedTime(potion.Started).TotalMilliseconds:F1}");
						_potionLighting = null;
					}
				}
				completed = true;
			}
			finally
			{
				_mapLightClipsExport = false;
				if (insertedDelay && Main.mapDelay == 1)
					Main.mapDelay = 0;
				_mapLightNeedsClear |= !completed;
				Monitor.Exit(_mapLightingLock);
			}
		}
	}

	private void ProcessWindowLighting(On_Lighting.orig_LightTiles orig, Rectangle area)
	{
		// 每轮横纵传播都要等待共享池。只在当前光照调用内借用调用线程，避免改动进程级开关。
		bool previous = _inlineLightBlur;
		_inlineLightBlur = _chunkPump?.HasGenerationInFlight == true;
		try
		{
			orig(area.Left, area.Right, area.Top, area.Bottom);
		}
		finally
		{
			_inlineLightBlur = previous;
		}
	}

	private void GuardWindowWaterfalls(ILContext il)
	{
		ILCursor cursor = new(il);
		ILLabel? skip = null;
		int column = -1;
		if (cursor.TryGotoNext(MoveType.Before, i => i.MatchCall<Tile>("halfBrick"), i => i.MatchBrfalse(out skip),
			i => i.MatchLdsflda<Main>(nameof(Main.tile)), i => i.MatchLdloc(out column)))
		{
			// 滑窗能把半砖投影到最外列。沿用原版非半砖分支，保留同格雨云和雪云检测。
			cursor.Index += 2;
			cursor.Emit(OpCodes.Ldloc, il.Body.Variables[column]);
			cursor.EmitDelegate<Func<int, bool>>(x => (x > 0 && x < Main.maxTilesX - 1) || !IsInfiniteWorld);
			cursor.Emit(OpCodes.Brfalse, skip!);
		}
		else Mod.Logger.Warn("Waterfall half-brick check not found. Window edges are unguarded.");
	}

	private void RouteLightBlur(ILContext il)
	{
		ILCursor cursor = new(il);
		int calls = il.Instrs.Count(instruction => instruction.MatchCall(typeof(FastParallel), nameof(FastParallel.For)));
		if (calls != 2)
			Mod.Logger.Warn($"Expected two lighting blur ranges, found {calls}. Keeping original lighting.");
		while (calls == 2 && cursor.TryGotoNext(instruction => instruction.MatchCall(typeof(FastParallel), nameof(FastParallel.For))))
		{
			cursor.Remove();
			cursor.EmitDelegate<Action<int, int, ParallelForAction, object?>>(static (start, end, action, context) =>
			{
				if (!_inlineLightBlur)
					FastParallel.For(start, end, action, context);
				else if (start < end)
					action(start, end, context);
			});
		}
	}

	private Rectangle PrepareMapLighting(Rectangle requested)
	{
		Main.GetAreaToLight(out int left, out int right, out int top, out int bottom);
		Rectangle current = new(left, top, right - left, bottom - top);
		Rectangle previous = _mapLightCurrentArea;
		_mapLightCurrentArea = current;
		Player player = Main.LocalPlayer;
		const int PlayerJumpPixels = MapLightJumpTiles * 16;
		bool playerJumped = _mapLightLastPlayer is Vector2 previousPlayer &&
			Vector2.DistanceSquared(player.Center, previousPlayer) > PlayerJumpPixels * PlayerJumpPixels;
		int cameraStep = Lighting.UsingNewLighting ? MapLightJumpTiles : LegacyMapLightJumpTiles;
		bool cameraJumped = !previous.IsEmpty &&
			(Math.Abs(current.Left - previous.Left) > cameraStep || Math.Abs(current.Top - previous.Top) > cameraStep ||
			Math.Abs(current.Width - previous.Width) > 2 || Math.Abs(current.Height - previous.Height) > 2);
		_mapLightWaitForPlayer |= playerJumped;
		_mapLightLastPlayer = player.Center;
		if (_mapLightWaitForPlayer && player.active && !player.dead && current.Contains((player.Center / 16f).ToPoint()))
			_mapLightWaitForPlayer = false;

		bool sectionsArrived = TrackMapLightSections(current);
		if (_mapLightNeedsClear || playerJumped || cameraJumped || sectionsArrived || _mapLightMode != Lighting.Mode)
		{
			Lighting.Clear();
			if (!Lighting.UsingNewLighting)
				Main.renderCount = LegacyLighting.RenderPhases;
			_mapLightMode = Lighting.Mode;
			_mapLightNeedsClear = false;
			_mapLightPassesRemaining = MapLightRecoveryPasses;
		}

		// 现代引擎的Clear保留处理矩形和阶段。经过一轮才允许用新矩形导出。
		// renderNow和闪电的预跑可能还持有上一帧的firstTile/lastTile。
		return _mapLightPassesRemaining > 0 ? current : requested;
	}

	private bool TrackMapLightSections(Rectangle area)
	{
		bool arrived = false;
		if (UsesRemoteWindowState && _window is ActiveWindow window && Main.sectionManager is WorldSections sections)
		{
			foreach (Point missing in _mapLightMissingSections)
				arrived |= sections.SectionLoaded(missing.X, missing.Y);
			_mapLightMissingSections.Clear();

			area.Inflate(MapLightSectionPadding, MapLightSectionPadding);
			area = Rectangle.Intersect(area, new Rectangle(0, 0, window.Width, window.Height));
			if (area.Width > 0 && area.Height > 0)
			{
				for (int x = area.Left / _geometry.Width; x <= (area.Right - 1) / _geometry.Width; x++)
				for (int y = area.Top / _geometry.Height; y <= (area.Bottom - 1) / _geometry.Height; y++)
				{
					if (window.ContainsLocal(x * _geometry.Width, y * _geometry.Height) && !sections.SectionLoaded(x, y))
						_mapLightMissingSections.Add(new Point(x, y));
				}
			}
		}
		return arrived;
	}

	private void ClipModernMapLighting(ILContext il)
	{
		ILCursor cursor = new(il);
		if (cursor.TryGotoNext(MoveType.After, instruction => instruction.MatchCall(typeof(Rectangle), nameof(Rectangle.Intersect))))
			cursor.EmitDelegate<Func<Rectangle, Rectangle>>(ClipMapLightArea);
		else
			Mod.Logger.Warn("Could not clip the modern lighting export at unloaded sections. Lighting recovery remains active.");
	}

	private void ClipLegacyMapLighting(ILContext il)
	{
		ILCursor cursor = new(il);
		if (cursor.TryGotoNext(MoveType.After, instruction => instruction.MatchStsfld<Main>(nameof(Main.mapMaxY))) &&
			cursor.TryGotoNext(MoveType.After, instruction => instruction.MatchStsfld<Main>(nameof(Main.mapMaxY))))
		{
			cursor.EmitDelegate<Action>(() =>
			{
				Rectangle area = ClipMapLightArea(new Rectangle(Main.mapMinX, Main.mapMinY,
					Main.mapMaxX - Main.mapMinX, Main.mapMaxY - Main.mapMinY));
				Main.mapMinX = area.Left;
				Main.mapMaxX = area.Right;
				Main.mapMinY = area.Top;
				Main.mapMaxY = area.Bottom;
			});
		}
		else
		{
			Mod.Logger.Warn("Could not clip the legacy lighting export at unloaded sections. Lighting recovery remains active.");
		}
	}

	private Rectangle ClipMapLightArea(Rectangle area)
	{
		Rectangle clipped = area;
		if (_mapLightClipsExport && area.Width > 0 && area.Height > 0 && !area.Intersects(_mapLightCurrentArea))
		{
			clipped = Rectangle.Empty;
		}
		else if (_mapLightClipsExport && area.Width > 0 && area.Height > 0 && _window is ActiveWindow window &&
			(!window.IsContiguous || UsesRemoteWindowState))
		{
			int width = _geometry.Width;
			int height = _geometry.Height;
			int left = area.Left / width;
			int right = (area.Right - 1) / width;
			int top = area.Top / height;
			int bottom = (area.Bottom - 1) / height;
			WorldSections? sections = Main.sectionManager;
			bool Ready(int x, int y) => window.ContainsLocal(x * width, y * height) &&
				(!UsesRemoteWindowState || (sections?.SectionLoaded(x, y) == true && !_mapLightMissingSections.Contains(new Point(x, y))));

			// 原版只接收一个矩形。边界未就绪时，从离导出中心最近的可用section向外扩张。
			Point center = new(area.Center.X / width, area.Center.Y / height);
			Point nearest = default;
			int nearestDistance = int.MaxValue;
			bool allReady = true;
			for (int x = left; x <= right; x++)
			for (int y = top; y <= bottom; y++)
			{
				bool ready = Ready(x, y);
				allReady &= ready;
				int distance = (x - center.X) * (x - center.X) + (y - center.Y) * (y - center.Y);
				if (ready && distance < nearestDistance)
				{
					nearest = new Point(x, y);
					nearestDistance = distance;
				}
			}
			if (!allReady && nearestDistance == int.MaxValue)
			{
				clipped = Rectangle.Empty;
			}
			else if (!allReady)
			{
				int x0 = nearest.X;
				int y0 = nearest.Y;
				int x1 = x0;
				int y1 = y0;
				bool RowReady(int y)
				{
					int x = x0;
					while (x <= x1 && Ready(x, y))
						x++;
					return x > x1;
				}
				while (x0 > left && Ready(x0 - 1, y0))
					x0--;
				while (x1 < right && Ready(x1 + 1, y0))
					x1++;
				while (y0 > top && RowReady(y0 - 1))
					y0--;
				while (y1 < bottom && RowReady(y1 + 1))
					y1++;
				clipped = Rectangle.Intersect(area, new Rectangle(x0 * width, y0 * height, (x1 - x0 + 1) * width, (y1 - y0 + 1) * height));
			}
		}
		return clipped;
	}
}
