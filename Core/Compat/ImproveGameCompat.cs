#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImproveGame.Content;
using ImproveGame.Content.Items.Globes;
using ImproveGame.Content.Items.Globes.Core;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.Systems;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Compat;

[ExtendsFromMod(ModName)]
internal sealed class ImproveGameCompat : ILoadable
{
	private const string ModName = "ImproveGame";
	private static readonly Version SupportedVersion = new(1, 8, 3);
	internal static ImproveGameCompat? Instance { get; private set; }
	private readonly List<Point16>[] _points = new List<Point16>[(int)GlobeKind.Count];
	private ActiveWindow? _projected;
	private GlobeIndex? _authority;
	private readonly List<Point16>[] _sent = new List<Point16>[(int)GlobeKind.Count];
	private readonly List<Point16> _loaded = new();
	private byte _sentUnlocks;
	private byte _receivedUnlocks;
	private long _sentRevision = -1;
	private delegate bool Reveal(Projectile projectile, Globe item, bool onlyJudging);
	private delegate bool RevealHook(Reveal original, Projectile projectile, Globe item, bool onlyJudging);

	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "StructuresUnlocked")]
	private static extern ref BitsByte Unlocks(StructureDatas? owner);

	public ImproveGameCompat()
	{
		for (int i = 0; i < _points.Length; i++)
		{
			_points[i] = new();
			_sent[i] = new();
		}
	}

	public void Load(Mod mod)
	{
		if (!ModLoader.TryGetMod(ModName, out Mod other) || other.Version != SupportedVersion)
			mod.Logger.Warn($"ImproveGame globe compatibility disabled: expected {SupportedVersion}, found {other?.Version}.");
		else if (Instance == null)
		{
			// ImproveGame 的静态入口没有 On_ 包装。试投和实际揭示必须经过同一查询。
			Reveal[] operations = [GlobeRevealer.RevealOnceForAll, GlobeRevealer.RevealMarble, GlobeRevealer.RevealGranite,
				GlobeRevealer.RevealPlantera, GlobeRevealer.RevealEnchantedSword];
			foreach (Reveal operation in operations)
				MonoModHooks.Add(operation.Method, new RevealHook(RevealGlobe));
			IL_WorldFile.LoadWorldTiles += IndexLoadedObjects;
			On_WorldGen.PlaceJunglePlant += (orig, x, y, type, styleX, styleY) =>
			{
				orig(x, y, type, styleX, styleY);
				if (type == TileID.PlanteraBulb && _authority != null && _projected != null && _projected.ContainsLocal(x, y))
					_authority.Observe(new GlobalTilePosition(_projected.ToGlobalX(x), y), Main.tile[x, y]);
			};
			On_WorldGen.Place3x2 += (orig, x, y, type, style) =>
			{
				orig(x, y, type, style);
				if (type == TileID.LargePiles2 && _authority != null && _projected != null && _projected.ContainsLocal(x - 1, y - 1))
					_authority.Observe(new GlobalTilePosition(_projected.ToGlobalX(x - 1), y - 1), Main.tile[x - 1, y - 1]);
			};
			Instance = this;
		}
	}

	public void Unload() => Instance = null;

	// .wld 的活动图格不会再经 ApplyChunk。原版解码循环没有逐格 On 回调，只旁读帧和微光分支，
	// 等 .twld 恢复同代布局后才把局部点转换为全局坐标。
	private void IndexLoadedObjects(ILContext il)
	{
		ILCursor cursor = new(il);
		int x = -1, y = -1;
		if (cursor.TryGotoNext(MoveType.After, i => i.MatchLdloc(out x), i => i.MatchLdloc(out y), i => i.MatchCall<Tilemap>("get_Item")) &&
			cursor.TryGotoNext(MoveType.After, i => i.MatchCall<Tile>("get_frameY"), i => i.MatchLdarg(0),
				i => i.MatchCallvirt<BinaryReader>(nameof(BinaryReader.ReadInt16)), i => i.OpCode == OpCodes.Stind_I2))
		{
			cursor.Emit(OpCodes.Ldloc, il.Body.Variables[x]);
			cursor.Emit(OpCodes.Ldloc, il.Body.Variables[y]);
			cursor.EmitDelegate<Action<int, int>>((i, j) =>
			{
				if (GlobeIndex.ObjectKind(Main.tile[i, j]) != GlobeKind.Count) _loaded.Add(new Point16(i, j));
			});
			if (cursor.TryGotoNext(MoveType.After, i => i.MatchCall<Tile>("shimmer")))
			{
				cursor.Emit(OpCodes.Ldloc, il.Body.Variables[x]);
				cursor.Emit(OpCodes.Ldloc, il.Body.Variables[y]);
				cursor.EmitDelegate<Action<int, int>>((i, j) =>
				{
					if (i % GlobeIndex.SampleStep == 0) _loaded.Add(new Point16(i, j));
				});
			}
			else ModContent.GetInstance<TerrariaInfiniteWorld>().Logger.Warn("Missing shimmer decode site for ImproveGame globes.");
		}
		else ModContent.GetInstance<TerrariaInfiniteWorld>().Logger.Warn("Missing tile frame decode site for ImproveGame globes.");
	}

	private readonly struct GlobeQuery
	{
		private readonly ActiveWindow _window;
		private readonly int _start, _end, _y;
		private readonly long _x;

		internal GlobeQuery(ActiveWindow window, Player? owner)
		{
			_window = window;
			Point center = owner?.Center.ToTileCoordinates() ?? new Point(window.Width / 2, window.Height / 2);
			int x = center.X;
			_y = center.Y;
			if (window.TryGetLocalSegment(x, out _start, out _end))
				_x = window.ToGlobalX(x);
			else _end = _start;
		}

		internal Point16 Nearest(List<Point16> candidates, List<Point16>? known = null)
		{
			Point16 best = default;
			long distance = long.MaxValue;
			foreach (Point16 point in candidates)
			{
				if (point.X < _start || point.X >= _end || point.Y <= 0 || point.Y >= _window.Height || known?.Contains(point) == true) continue;
				// 同段内差值以窗口宽度为界，先做整数减法，不把远端全局 X 转成浮点数。
				long dx = _window.ToGlobalX(point.X) - _x;
				long dy = point.Y - _y;
				long squared = dx * dx + dy * dy;
				if (squared > distance || squared == distance && (point.X > best.X || point.X == best.X && point.Y >= best.Y)) continue;
				distance = squared;
				best = point;
			}
			return best;
		}
	}

	private bool RevealGlobe(Reveal original, Projectile projectile, Globe item, bool onlyJudging)
	{
		InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
		bool result = false;
		if (!world.IsInfiniteWorld)
			result = original(projectile, item, onlyJudging);
		else if (Main.netMode == NetmodeID.MultiplayerClient)
			result = projectile.ai[2] > 0;
		else if (_authority != null && world.TryGetCurrentLayout(out ActiveWindow window) && _projected == window &&
			(uint)projectile.owner < Main.maxPlayers && Main.player[projectile.owner] is { active: true } owner &&
			window.ContainsLocal(owner.Center.ToTileCoordinates().X, owner.Center.ToTileCoordinates().Y))
		{
			// 1.8.3 的一次性定位球由原方法负责解锁、广播及通知使用者。
			if (item is OnceForAllGlobe && PrepareStructure(item, (window, owner)))
				result = original(projectile, item, onlyJudging);
			else
			{
				result = item is not OnceForAllGlobe && RevealNearest(item, (new GlobeQuery(window, owner), onlyJudging));
				if (!onlyJudging) FinishReveal(item, (owner, result));
			}
		}
		return result;
	}

	private static void FinishReveal(Globe item, (Player Owner, bool Success) result)
	{
		int owner = result.Owner.whoAmI;
		if (result.Success)
			GlobeRevealer.RevealBroadcast(item, result.Owner.name, owner);
		else if (item is AetherGlobe || item is MarbleCaveGlobe && StructureDatas.MarbleCavePositions.Count == 0 ||
			item is GraniteCaveGlobe && StructureDatas.GraniteCavePositions.Count == 0)
			GlobeRevealer.NoDataNotification(item, owner);
		else
			GlobeRevealer.NotFoundNotification(item, owner);
	}

	private bool PrepareStructure(Globe item, (ActiveWindow Window, Player Owner) use)
	{
		ActiveWindow window = use.Window;
		GlobeQuery query = new(window, use.Owner);
		if (item is AetherGlobe)
		{
			_points[(int)GlobeKind.Aether].RemoveAll(point => !IsLake(window, point));
			StructureDatas.ShimmerPosition = query.Nearest(_points[(int)GlobeKind.Aether]);
			if (StructureDatas.ShimmerPosition == default) RecoverLake(window, use.Owner);
		}
		else SelectSingles(window, use.Owner);
		return item switch
		{
			AetherGlobe => StructureDatas.ShimmerPosition != default,
			TempleGlobe => StructureDatas.TemplePosition != default,
			DungeonGlobe => StructureDatas.DungeonPosition != default,
			PyramidGlobe => query.Nearest(_points[(int)GlobeKind.Pyramid]) != default,
			FloatingIslandGlobe => query.Nearest(_points[(int)GlobeKind.House]) != default || query.Nearest(_points[(int)GlobeKind.Lake]) != default,
			_ => true
		};
	}

	private bool RevealNearest(Globe item, (GlobeQuery Query, bool Judging) use)
	{
		GlobeKind kind = item switch
		{
			MarbleCaveGlobe => GlobeKind.Marble,
			GraniteCaveGlobe => GlobeKind.Granite,
			PlanteraGlobe => GlobeKind.Bulb,
			EnchantedSwordGlobe => GlobeKind.Sword,
			_ => throw new InvalidOperationException("Unsupported ImproveGame globe.")
		};
		GlobeKind revealed = kind switch
		{
			GlobeKind.Marble => GlobeKind.RevealedMarble,
			GlobeKind.Granite => GlobeKind.RevealedGranite,
			_ => kind
		};
		List<Point16> known = _points[(int)revealed];
		List<Point16> candidates = _points[(int)kind];
		if (kind is GlobeKind.Bulb or GlobeKind.Sword)
		{
			candidates = new();
			foreach (GlobalTilePosition tile in _authority!.Objects)
			{
				if (!_projected!.ContainsGlobal(tile.X, tile.Y)) continue;
				int x = _projected.ToLocalX(tile.X);
				if (WorldGen.InWorld(x, tile.Y, 10) && GlobeIndex.ObjectKind(Main.tile[x, tile.Y]) == kind)
					candidates.Add(new Point16(x, tile.Y));
			}
		}
		Point16 target = use.Query.Nearest(candidates, known);
		if (!use.Judging && target != default) known.Add(target);
		return target != default;
	}

	internal void ClearWorld()
	{
		if (_projected != null)
		{
			StructureDatas.ShimmerPosition = default;
			StructureDatas.TemplePosition = default;
			StructureDatas.DungeonPosition = default;
		}
		_projected = null;
		_authority = null;
		_loaded.Clear();
		_sentRevision = -1;
		foreach (List<Point16> points in _sent) points.Clear();
		foreach (List<Point16> points in _points) points.Clear();
	}

	private static bool IsLake(ActiveWindow window, Point16 point)
	{
		int y = point.Y + GlobeIndex.AetherOffset + 5;
		bool found = false;
		if (y < window.Height && window.TryGetLocalSegment(point.X, out int left, out int right) && point.X - 12 >= left && point.X + 12 < right)
		{
			found = Wet(point.X, y) && Wet(point.X - 12, y) && Wet(point.X + 12, y);
		}
		return found;
		static bool Wet(int x, int y) => Main.tile[x, y].LiquidAmount != 0 && Main.tile[x, y].LiquidType == LiquidID.Shimmer;
	}

	private void RecoverLake(ActiveWindow window, Player owner)
	{
		int playerX = owner.Center.ToTileCoordinates().X;
		int edgeBand = window.Width / 5;
		List<Point16> lakes = _points[(int)GlobeKind.Aether];
		if (!window.TryGetLocalSegment(playerX, out int start, out int end)) end = start;
		foreach (GlobalTilePosition sample in _authority!.ShimmerSamples)
		{
			if (!window.ContainsGlobal(sample.X, sample.Y)) continue;
			int column = ChunkGeometry.FloorMod(sample.X, window.Width);
			if (column > edgeBand && column < window.Width - edgeBand) continue;
			int x = window.ToLocalX(sample.X);
			int y = sample.Y;
			if (x < start || x >= end || y < 32 || y + 10 >= window.Height || !Wet(x, y) || Wet(x, y - 1)) continue;
			Point16 point = LakeSurface(x, y);
			if (point != default && IsLake(window, point) && !lakes.Contains(point)) lakes.Add(point);
		}
		_authority.Import(window, (GlobeKind.Aether, lakes));
		StructureDatas.ShimmerPosition = new GlobeQuery(window, owner).Nearest(lakes);

		Point16 LakeSurface(int x, int top)
		{
			// 自然湖的半径约为 28～39 格。沿液面找中心，拒绝干格、零散液滴和跨段拼出的假湖。
			int left = x, right = x;
			while (left > start && left > x - 80 && Wet(left - 1, top + 2)) left--;
			while (right + 1 < end && right < x + 80 && Wet(right + 1, top + 2)) right++;
			int mid = (left + right) / 2;
			bool lake = top > GlobeIndex.AetherOffset && right - left >= 40 && right - left <= 80 && Wet(mid, top + 10) &&
				Wet(mid - 12, top + 6) && Wet(mid + 12, top + 6) && !Wet(mid, top - 1);
			return lake ? new Point16(mid, top - GlobeIndex.AetherOffset) : default;
		}

		static bool Wet(int x, int y) => Main.tile[x, y].LiquidAmount != 0 && Main.tile[x, y].LiquidType == LiquidID.Shimmer;
	}

	internal void ImportLegacy(GlobeIndex index, ActiveWindow window)
	{
		// 移窗只移动整列。旧档的局部 X 可能已过期，保留列内偏移与 Y，并以真实湖面复核。
		Point16 hint = StructureDatas.ShimmerPosition;
		int y = hint.Y + GlobeIndex.AetherOffset;
		if (hint.X >= 0 && hint.Y > 0 && y + 5 < window.Height)
		{
			for (int x = hint.X % window.ChunkWidth; x < window.Width; x += window.ChunkWidth)
			{
				if (IsLake(window, new Point16(x, hint.Y)))
					index.Import(window, (GlobeKind.Aether, [new Point16(x, hint.Y)]));
			}
		}
		index.Import(window, (GlobeKind.Temple, [StructureDatas.TemplePosition]));
		index.Import(window, (GlobeKind.Pyramid, StructureDatas.PyramidPositions));
		index.Import(window, (GlobeKind.House, StructureDatas.SkyHousePositions));
		index.Import(window, (GlobeKind.Lake, StructureDatas.SkyLakePositions));
		index.Import(window, (GlobeKind.Marble, StructureDatas.AllMarbleCavePositions));
		index.Import(window, (GlobeKind.Granite, StructureDatas.AllGraniteCavePositions));
		Capture(index, window);
	}

	internal void Capture(GlobeIndex index, ActiveWindow window)
	{
		RefreshDiscoveries(window);
		index.Capture(window, _points);
	}

	private void RefreshDiscoveries(ActiveWindow window)
	{
		// 列表可能被整份替换；服务器持久化和同步前取同一份、同一布局的发现记录。
		_points[(int)GlobeKind.RevealedMarble] = StructureDatas.MarbleCavePositions;
		_points[(int)GlobeKind.RevealedGranite] = StructureDatas.GraniteCavePositions;
		_points[(int)GlobeKind.Bulb] = StructureDatas.PlanteraPositions;
		_points[(int)GlobeKind.Sword] = StructureDatas.EnchantedSwordPositions;
		for (GlobeKind kind = GlobeKind.RevealedMarble; kind < GlobeKind.Count; kind++)
		{
			List<Point16> points = _points[(int)kind];
			for (int i = points.Count - 1; i >= 0; i--)
			{
				Point16 point = points[i];
				if (point.Y <= 0 || !window.ContainsLocal(point.X, point.Y)) points.RemoveAt(i);
			}
		}
	}

	internal void Project(ActiveWindow window, (GlobeIndex Index, DungeonEntranceIndex? Dungeons) world)
	{
		_authority = world.Index;
		foreach (Point16 point in _loaded)
		{
			if (window.ContainsLocal(point.X, point.Y))
				world.Index.Observe(new GlobalTilePosition(window.ToGlobalX(point.X), point.Y), Main.tile[point.X, point.Y]);
		}
		_loaded.Clear();
		world.Index.Project(window, _points);
		_points[(int)GlobeKind.Aether].RemoveAll(point => !IsLake(window, point));
		List<Point16> entrances = _points[(int)GlobeKind.Dungeon];
		const int dungeonOffset = 6;
		for (int x = 0; world.Dungeons != null && x < window.Width; x += window.ChunkWidth)
		{
			if (!window.ContainsLocal(x, 0) || !world.Dungeons.TryGet(window.ToGlobalX(x), out GlobalTilePosition entrance)) continue;
			if (entrance.Y <= dungeonOffset || !window.ContainsGlobal(entrance.X, entrance.Y)) continue;
			int localX = window.ToLocalX(entrance.X);
			if (localX >= x && localX < x + window.ChunkWidth) entrances.Add(new Point16(localX, entrance.Y - dungeonOffset));
		}
		Publish(window);
	}

	private void Publish(ActiveWindow window)
	{
		_projected = window;
		StructureDatas.PyramidPositions = _points[(int)GlobeKind.Pyramid];
		StructureDatas.SkyHousePositions = _points[(int)GlobeKind.House];
		StructureDatas.SkyLakePositions = _points[(int)GlobeKind.Lake];
		StructureDatas.AllMarbleCavePositions = _points[(int)GlobeKind.Marble];
		StructureDatas.AllGraniteCavePositions = _points[(int)GlobeKind.Granite];
		StructureDatas.MarbleCavePositions = _points[(int)GlobeKind.RevealedMarble];
		StructureDatas.GraniteCavePositions = _points[(int)GlobeKind.RevealedGranite];
		StructureDatas.PlanteraPositions = _points[(int)GlobeKind.Bulb];
		StructureDatas.EnchantedSwordPositions = _points[(int)GlobeKind.Sword];
		SelectSingles(window, Main.dedServ ? null : Main.LocalPlayer);
	}

	// ImproveGame 对这三种结构各只提供一个点。只在同一连续段内选择最近的实例。
	private void SelectSingles(ActiveWindow window, Player? player)
	{
		GlobeQuery query = new(window, player);
		StructureDatas.ShimmerPosition = query.Nearest(_points[(int)GlobeKind.Aether]);
		StructureDatas.TemplePosition = query.Nearest(_points[(int)GlobeKind.Temple]);
		StructureDatas.DungeonPosition = query.Nearest(_points[(int)GlobeKind.Dungeon]);
	}

	internal void Update(ActiveWindow window, long revision)
	{
		// ImproveGame.NetReceive 会替换列表，客户端只发布同代快照，不采纳未标明布局的局部点。
		if (_projected == window && Main.netMode == NetmodeID.MultiplayerClient)
		{
			Unlocks(null) = _receivedUnlocks;
			Publish(window);
		}
		else if (_projected == window)
		{
			// StructureDatas.PostUpdateWorld 每帧都用 Main.dungeonX 重写入口。
			SelectSingles(window, Main.dedServ ? null : Main.LocalPlayer);
			if (Main.netMode == NetmodeID.Server && HasChanges(revision)) Send(revision, -1);
		}
	}

	private bool HasChanges(long revision)
	{
		RefreshDiscoveries(_projected!);
		bool changed = revision != _sentRevision || _sentUnlocks != (byte)Unlocks(null);
		for (int i = 0; i < _points.Length && !changed; i++)
		{
			ReadOnlySpan<Point16> current = CollectionsMarshal.AsSpan(_points[i]);
			ReadOnlySpan<Point16> sent = CollectionsMarshal.AsSpan(_sent[i]);
			changed = !current.SequenceEqual(sent);
		}
		return changed;
	}

	internal void Send(long revision, int recipient)
	{
		byte unlocked = Unlocks(null);
		ModPacket packet = ModContent.GetInstance<TerrariaInfiniteWorld>().GetPacket();
		packet.Write((byte)InfiniteWorldPacketType.GlobePositions);
		packet.Write(revision);
		packet.Write(unlocked);
		foreach (List<Point16> positions in _points)
		{
			packet.Write7BitEncodedInt(positions.Count);
			foreach (Point16 point in positions)
			{
				packet.Write(point.X);
				packet.Write(point.Y);
			}
		}
		packet.Send(recipient);
		if (recipient == -1)
		{
			_sentRevision = revision;
			_sentUnlocks = unlocked;
			for (int i = 0; i < _points.Length; i++)
			{
				_sent[i].Clear();
				_sent[i].AddRange(_points[i]);
			}
		}
	}

	internal void Receive(BinaryReader reader, ActiveWindow window)
	{
		byte unlocked = reader.ReadByte();
		List<Point16>[] snapshot = new List<Point16>[_points.Length];
		for (int i = 0; i < snapshot.Length; i++)
		{
			int count = reader.Read7BitEncodedInt();
			if ((uint)count > ushort.MaxValue / 4) throw new InvalidDataException("Invalid globe marker count.");
			snapshot[i] = new(count);
			for (int j = 0; j < count; j++)
			{
				Point16 point = new(reader.ReadInt16(), reader.ReadInt16());
				if (point.Y <= 0 || !window.ContainsLocal(point.X, point.Y)) throw new InvalidDataException("Unmapped globe position.");
				snapshot[i].Add(point);
			}
		}
		snapshot.CopyTo(_points, 0);
		_receivedUnlocks = unlocked;
		Unlocks(null) = unlocked;
		Publish(window);
	}
}
