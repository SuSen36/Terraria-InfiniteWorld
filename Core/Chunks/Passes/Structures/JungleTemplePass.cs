using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.JungleTileRules;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

/// <summary>
/// 神庙外壳、陈设和祭坛共用全局起点。祭坛按相交块恢复地基和物件。
/// </summary>
public sealed class JungleTemplePass : StructurePass
{
	internal sealed record Result(Rectangle Bounds, int Rooms, Point Altar)
	{
		internal Candidate Site { get; init; }
		internal Rectangle Footprint { get; init; }
		internal Result? Next { get; init; }
		internal bool CoordinateInput { get; init; }
		internal Dictionary<ChunkCoord, (int Index, TileSnapshot Tile)[]>? ShellEdits { get; init; }
		internal Dictionary<ChunkCoord, (int Index, TileSnapshot Tile)[]>? FurnishingEdits { get; set; }
	}

	internal enum Observation
	{
		Shell,
		Furnishing,
		Altars
	}

	// 226 = TileID.LihzahrdBrick；87 = WallID.LihzahrdBrickUnsafe；237 = TileID.LihzahrdAltar。
	private const ushort LihzahrdBrickTile = 226;
	private const ushort LihzahrdBrickWall = 87;
	private const ushort LihzahrdAltarTile = 237;

	// 以原版大世界一座神庙的宽度作为全局候选密度基准。
	private const int AnchorSpacingTiles = 8400;

	// 结构宽 112 < chunk 宽 200，最多跨进相邻一个 chunk；±3 足够覆盖注册表查询。
	private const int SearchRadiusChunks = 3;

	private const int TempleWidth = 112;
	private const int TempleHeight = 104;
	private const int HalfWidth = TempleWidth / 2;
	private const int ShellThickness = 6;
	private const int CorridorHalfWidth = 2;
	private const int FloorThickness = 2;

	private const int SaltAnchorX = 7100;
	private const int SaltAnchorY = 7101;
	private const int SaltLayout = 7102;
	private const int SaltFloor1 = 7103;
	private const int SaltFloor2 = 7104;
	private const int SaltCorridor = 7105;
	private const int SaltDoor = 7106;

	private readonly Observation _observation;
	private readonly int _regionalVersion;


	internal readonly record struct Candidate(GlobalTilePosition Anchor, int LayoutSeed, Rectangle RelativeFootprint)
	{
		internal Int128 Left => (Int128)Anchor.X + RelativeFootprint.Left;
		internal Int128 Right => (Int128)Anchor.X + RelativeFootprint.Right;
		internal int Top => Anchor.Y + RelativeFootprint.Top;
		internal int Bottom => Anchor.Y + RelativeFootprint.Bottom;
	}

	private sealed record SourceInput(TerrainProfile Profile, double Surface, long Left, int Seed, bool CoordinateInput, Result? Temple);

	// 这里的局部坐标仅用于母本工具函数，不是投影视图。只借用相交全局 owner 的前态。
	private sealed class SourceField(PassLayer layer, SourceInput input) : PassLayer(layer, layer._version, -1, layer.Contract, new Random(input.Seed))
	{
		internal double Surface => input.Surface;

		protected internal override JungleBlock LoadInput(ChunkCoord key)
		{
			long x = checked(input.Left + _geometry.GetChunkStartX(key));
			int y = _geometry.GetChunkStartY(key);
			JungleBlock isolated = new();
			if (input.CoordinateInput)
			{
				TerrainProfile profile = input.Profile;
				for (int dx = 0; dx < _geometry.Width; dx++)
				{
					long globalX = checked(x + dx);
					int surface = profile.GetSurfaceYInt(globalX);
					int rock = profile.GetRockLayerYInt(globalX);
					bool jungle = profile.ClimateAt(globalX).Type == BiomeType.Jungle;
					for (int dy = 0; dy < _geometry.Height; dy++)
					{
						int row = y + dy;
						ref TileSnapshot tile = ref isolated.Tiles[dx * _geometry.Height + dy];
						tile.HasTile = row >= surface && row < _settings.Height;
						tile.TileType = !tile.HasTile ? (ushort)0 : jungle ? (ushort)TileID.Mud : row < rock ? (ushort)TileID.Dirt : (ushort)TileID.Stone;
						tile.FrameX = tile.FrameY = -1;
					}
				}
				if (input.Temple?.ShellEdits?.TryGetValue(key, out (int Index, TileSnapshot Tile)[]? shell) == true)
					foreach ((int index, TileSnapshot tile) in shell) isolated.Tiles[index] = tile;
				if (input.Temple?.FurnishingEdits?.TryGetValue(key, out (int Index, TileSnapshot Tile)[]? furnishings) == true)
					foreach ((int index, TileSnapshot tile) in furnishings) isolated.Tiles[index] = tile;
			}
			else
			{
				int localX = ChunkGeometry.FloorMod(x, _settings.Width);
				if (_version == ChunkGenerator.RegionalJungleTempleVersion)
				{
					ChunkCoord center = new(TargetSlot / _rows + (input.Left - layer.RegionOriginX) / _geometry.Width, TargetSlot % _rows);
					layer.ReadTempleInput(center, _geometry.GetChunkCoord(localX, y)).CopyTo(isolated.Tiles);
				}
				else
				{
					for (int dx = 0; dx < _geometry.Width; dx++)
						layer.ReadStoneColumn(localX + dx, y, _geometry.Height).CopyTo(isolated.Tiles.AsSpan(dx * _geometry.Height));
				}
			}
			if (TargetSlot >= 0) isolated.IsTrial = true;
			LoadedSlots.Add(checked((int)key.X * _rows + key.Y));
			return isolated;
		}

		internal Dictionary<ChunkCoord, (int Index, TileSnapshot Tile)[]> CaptureEdits()
		{
			Dictionary<ChunkCoord, (int, TileSnapshot)[]> edits = new();
			LoadedSlots.Sort();
			foreach (int slot in LoadedSlots)
			{
				if (_blocks[BufferSlot(slot)] is not { Modified.Count: > 0 } block) continue;
				(int, TileSnapshot)[] owner = new (int, TileSnapshot)[block.Modified.Count];
				for (int i = 0; i < owner.Length; i++)
				{
					int index = block.Modified[i];
					owner[i] = (index, block.Tiles[index]);
				}
				edits.Add(new ChunkCoord(slot / _rows, slot % _rows), owner);
			}
			return edits;
		}

		internal void DrawShell(Point anchor, Rectangle footprint)
		{
			// 布局在来源坐标内重放，实际足迹另加刷帧余量，禁止读到其它布局的前态。
			ChunkCoord center = _geometry.GetChunkCoord(anchor.X, anchor.Y);
			TargetSlot = checked((int)center.X * _rows + center.Y);
			(int rx, int ry) = SourceRadius!.Value;
			int reach = Math.Max(-footprint.Left, footprint.Right) + FurnishingReadBorder;
			if (reach > rx * _geometry.Width) throw new InvalidOperationException("Temple shell exceeds its source contract.");
			_blocks = new JungleBlock?[(2 * rx + 1) * (2 * ry + 1)];
			TrialWater = new();
			MakeTemple(this, anchor.X, anchor.Y);
		}

		internal void ApplyFurnishings(Result temple, int shift)
		{
			(int dx, int dy) = SourceRadius!.Value;
			TargetSlot = checked(layer.TargetSlot - shift / _geometry.Width * _rows);
			_blocks = new JungleBlock?[(2 * dx + 1) * (2 * dy + 1)];
			Rectangle bounds = temple.Bounds;
			bounds.Offset(-shift, 0);
			Point altar = new(temple.Altar.X - shift, temple.Altar.Y);
			FurnishTemple(this, (new Result(bounds, temple.Rooms, altar), true));
			if (temple.CoordinateInput) temple.FurnishingEdits = CaptureEdits();
			Commit(layer);
		}

		internal void ApplyAltar(ChunkCoord owner, Point altar)
		{
			// 来源原点按块对齐。邻块只参与试写及刷帧，提交时只取本块。
			(int dx, int dy) = SourceRadius!.Value;
			long shift = checked(input.Left - layer.RegionOriginX);
			int localColumn = checked((int)(owner.X - shift / _geometry.Width));
			TargetSlot = checked(localColumn * _rows + owner.Y);
			_blocks = new JungleBlock?[(2 * dx + 1) * (2 * dy + 1)];
			RestoreAltar(this, altar);
			Commit(layer);
		}

		internal void Commit(PassLayer destination)
		{
			long left = destination.RegionOriginX;
			long shift = checked(input.Left - left);
			int height = _geometry.Height;
			LoadedSlots.Sort();
			foreach (int slot in LoadedSlots)
			{
				if (_version == ChunkGenerator.RegionalLihzahrdAltarsVersion && slot != TargetSlot) continue;
				if (_blocks[BufferSlot(slot)] is not { Modified.Count: > 0 } block) continue;
				ChunkCoord key = new(slot / _rows, slot % _rows);
				long x = checked(shift + _geometry.GetChunkStartX(key));
				if (x < 0 || x >= _settings.Width) continue;
				int y = _geometry.GetChunkStartY(key);
				foreach (int index in block.Modified)
					destination.Cell((int)x + index / height, y + index % height, true) = block.Tiles[index];
			}
			if (Water.Count != 0)
			{
				foreach ((ChunkCoord key, List<(int X, int Y, int Order)> queue) in Water)
				{
					if (_version == ChunkGenerator.RegionalLihzahrdAltarsVersion && key.X * _rows + key.Y != TargetSlot) continue;
					long x = checked(shift + _geometry.GetChunkStartX(key));
					if (x < 0 || x >= _settings.Width) continue;
					ChunkCoord owner = _geometry.GetChunkCoord(x, _geometry.GetChunkStartY(key));
					if (destination.TrialWater is { } trial)
					{
						if (!trial.TryGetValue(owner, out List<(int X, int Y)>? events)) trial.Add(owner, events = new());
						foreach ((int tileX, int y, _) in queue) events.Add((checked((int)(shift + tileX)), y));
						continue;
					}
					if (!destination.Water.TryGetValue(owner, out List<(int X, int Y, int Order)>? output))
						destination.Water.Add(owner, output = new());
					foreach ((int tileX, int y, int order) in queue)
						output.Add((checked((int)(shift + tileX)), y, order));
				}
			}
		}
	}

	private readonly record struct RoomLayout(Rectangle[] Rooms, int InitialDirection, int Direction);
	private const int SaltPhase = 0x54504853;
	private const int LayoutBorder = 64;
	internal const int FurnishingReadBorder = 80;
	private const int FurnishingAttempts = 10000;
	private const int RoomAttempts = 2048;
	private const int AnchorAttempts = 2048;
	private const int TempleAttempts = 16;

	public JungleTemplePass() : this(0)
	{
	}

	public JungleTemplePass(int regionalVersion)
		: this(regionalVersion == ChunkGenerator.RegionalTempleVersion ? Observation.Furnishing : Observation.Shell, regionalVersion)
	{
	}

	internal JungleTemplePass(Observation observation, int regionalVersion)
		: base(observation switch
		{
			Observation.Furnishing => "Temple",
			Observation.Altars => "Lihzahrd Altars",
			_ => "Jungle Temple"
		}, StructureType.JungleTemple,
		priority: observation == Observation.Furnishing && regionalVersion <= 0 ? 95 : 90,
		weight: observation == Observation.Altars || (observation == Observation.Furnishing && regionalVersion <= 0) ? 0.5 : 1.5,
		category: observation != Observation.Altars && regionalVersion > 0 ? PassCategory.TerrainShape : PassCategory.StructureAndMacro,
		readScope: PassReadScope.TargetPlusLocalNeighbor,
		writeScope: observation == Observation.Shell && regionalVersion <= 0 ? PassWriteScope.CrossChunkDirectWrite : PassWriteScope.TargetChunkOnly,
		randomMode: PassRandomMode.SourceEventSeeded)
	{
		_observation = observation;
		_regionalVersion = regionalVersion;

	}

	internal override int InputVersion => _regionalVersion;

	internal static (GlobalTilePosition TopLeft, GlobalTilePosition BottomRight, int Rooms, GlobalTilePosition Altar)? ReadTemple(RegionalTerrain region)
	{
		(GlobalTilePosition, GlobalTilePosition, int, GlobalTilePosition)? result = null;
		if (region[ChunkGenerator.RegionalJungleTempleVersion] is { Temple: { } temple } layer)
		{
			Rectangle bounds = temple.Bounds;
			long regionStart = layer.RegionOriginX;
			result = (new GlobalTilePosition(checked(regionStart + bounds.Left), bounds.Top),
				new GlobalTilePosition(checked(regionStart + bounds.Right), bounds.Bottom), temple.Rooms,
				new GlobalTilePosition(checked(regionStart + temple.Altar.X), temple.Altar.Y));
		}
		return result;
	}

	// 独立于活动视图和旧区域边界。每条采样带权重为 8400 / 8400；带内丛林段按有效列数分摊。
	internal static long CandidateBandAt(int seed, long globalX)
	{
		int phase = new ChunkRandomState(seed, 0).HashRange(0, SaltPhase, 0, AnchorSpacingTiles);
		long band = ChunkGeometry.FloorDiv(globalX, AnchorSpacingTiles);
		if (ChunkGeometry.FloorMod(globalX, AnchorSpacingTiles) < phase) band--;
		return band;
	}

	internal static Candidate? ResolveCandidate(TerrainProfile profile, long band)
	{
		TerrainRegionSettings settings = profile.Regions ?? throw new InvalidOperationException("Missing temple source settings.");
		int phase = new ChunkRandomState(settings.Seed, 0).HashRange(0, SaltPhase, 0, AnchorSpacingTiles);
		Int128 start = (Int128)band * AnchorSpacingTiles + phase;
		Int128 end = Int128.Min(start + AnchorSpacingTiles, (Int128)long.MaxValue + 1);
		List<(long Start, int Length)> jungleRuns = new();
		int jungleColumns = 0;
		Int128 scanStart = Int128.Max(start, long.MinValue);
		Int128 scanEnd = end;
		// 空带的权重转给附近的真实丛林，不因旧区或活动视图边界取消候选。
		for (int pass = 0; pass < 2 && jungleColumns == 0; pass++)
		{
			for (Int128 cursor = scanStart; cursor < scanEnd;)
			{
				BiomeSegment climate = profile.ClimateAt((long)cursor);
				int remaining = BiomeStream.RegionWidth - ChunkGeometry.FloorMod((long)cursor, BiomeStream.RegionWidth);
				Int128 cellEnd = Int128.Min(scanEnd, cursor + remaining);
				Int128 next = Int128.Min(cellEnd, (Int128)climate.StartX + climate.Width);
				if (next <= cursor) next = cellEnd;
				if (climate.Type == BiomeType.Jungle)
				{
					int length = checked((int)(next - cursor));
					jungleRuns.Add(((long)cursor, length));
					jungleColumns += length;
				}
				cursor = next;
			}
			int handoff = settings.Width + BiomeStream.RegionWidth;
			scanStart = Int128.Max(start - handoff, long.MinValue);
			scanEnd = Int128.Min(end + handoff, (Int128)long.MaxValue + 1);
		}
		Candidate? result = null;
		ChunkRandomState seeds = new(settings.Seed, band);
		for (int attempt = 0; attempt < TempleAttempts && jungleColumns != 0; attempt++)
		{
			int pick = seeds.HashRange(attempt, SaltAnchorX, 0, jungleColumns);
			long globalX = 0;
			foreach ((long first, int length) in jungleRuns)
			{
				if (pick < length)
				{
					globalX = checked(first + pick);
					break;
				}
				pick -= length;
			}

			int seed = new ChunkRandomState(settings.Seed, globalX).HashRange(attempt, SaltLayout, 0, int.MaxValue);
			RoomLayout layout = PlanRooms(new Random(seed), (Point.Empty, settings, true));
			if (layout.Rooms.Length == 0) continue;
			Rectangle bounds = new(0, 0, 1, 1);
			foreach (Rectangle room in layout.Rooms) bounds = Rectangle.Union(bounds, room);
			Rectangle footprint = Rectangle.Inflate(bounds, LayoutBorder, LayoutBorder);
			if ((Int128)globalX + footprint.Left < long.MinValue || (Int128)globalX + footprint.Right - 1 > long.MaxValue) continue;
			int requiredSide = Math.Max(-footprint.Left, footprint.Right) + FurnishingReadBorder + ChunkGeometry.DefaultWidth;
			if (requiredSide >= settings.Width / 2) continue;
			int rock = profile.GetRockLayerYInt(globalX);
			int top = Math.Max(rock, 5 - footprint.Top);
			int bottom = Math.Min(settings.Height - 501, settings.Height - LayoutBorder - footprint.Bottom);
			if (top > bottom) continue;
			int y = seeds.HashRange(attempt, SaltAnchorY, top, bottom + 1);
			result = new Candidate(new GlobalTilePosition(globalX, y), seed, footprint);
			break;
		}
		return result;
	}

	public override void Apply(ChunkGenContext ctx)
	{
		RegionalTerrain region = ctx.Region;
		int version = InputVersion;
		bool altars = _observation == Observation.Altars;
		PassLayer layer;
		lock (region.GenerationLock)
		{
			List<(Candidate Site, bool Crosses)>? sites = null;
			if ((_observation == Observation.Shell) && region[version] == null)
			{
				int width = region.Settings.Width;
				Int128 left = (Int128)ctx.ChunkStartX - ctx.RegionStartX;
				Int128 right = left + width;
				int reach = width / 2;
				int handoff = width + BiomeStream.RegionWidth;
				long first = CandidateBandAt(ctx.Seed, (long)Int128.Max(long.MinValue, left - 3 * reach - handoff));
				long last = CandidateBandAt(ctx.Seed, (long)Int128.Min(long.MaxValue, right - 1 + 3 * reach + handoff));
				sites = new();
				HashSet<Candidate> crossingCandidates = new();
				HashSet<Candidate> containedCandidates = new();
				List<Candidate> crossings = new();
				for (long band = first; band <= last; band++)
				{
					if (ResolveCandidate(ctx.TerrainProfile, band) is not { } candidate) continue;
					Int128 sourceStart = (Int128)ChunkGeometry.FloorDiv(candidate.Anchor.X, width) * width;
					bool crosses = candidate.Left - FurnishingReadBorder < sourceStart || candidate.Right + FurnishingReadBorder > sourceStart + width;
					if (crosses && crossingCandidates.Add(candidate)) crossings.Add(candidate);
					if (!crosses && candidate.Right > left && candidate.Left < right && containedCandidates.Add(candidate)) sites.Add((candidate, false));
				}
				sites.Sort(static (a, b) => (b.Site.LayoutSeed, b.Site.Anchor.X, b.Site.Anchor.Y).CompareTo((a.Site.LayoutSeed, a.Site.Anchor.X, a.Site.Anchor.Y)));
				// 跨界候选只和直接相交者比优先级，不沿冲突链向外推进；两侧使用同一判决。
				foreach (Candidate candidate in crossings)
				{
					if (candidate.Right <= left || candidate.Left >= right) continue;
					bool blocked = false;
					foreach (Candidate other in crossings)
					{
						if (other.Left >= candidate.Right || other.Right <= candidate.Left || other.Top >= candidate.Bottom || other.Bottom <= candidate.Top) continue;
						blocked = (other.LayoutSeed, other.Anchor.X, other.Anchor.Y).CompareTo((candidate.LayoutSeed, candidate.Anchor.X, candidate.Anchor.Y)) > 0;
						if (blocked) break;
					}
					if (!blocked) sites.Add((candidate, true));
				}
			}

			List<(Result Temple, SourceInput Source)>? replays = null;
			if ((_observation != Observation.Shell) && region[version] == null)
			{
				replays = new();
				for (Result? temple = region.RequireLayer(ChunkGenerator.RegionalJungleTempleVersion).Temple; temple != null; temple = temple.Next)
				{
					GlobalTilePosition site = temple.Site.Anchor;
					long sourceLeft = checked(ctx.Geometry.GetChunkStartX(ctx.Geometry.GetChunkCoord(site.X, 0)) -
						region.Settings.Width / (2 * ctx.Geometry.Width) * ctx.Geometry.Width);
					int seed = new ChunkRandomState(ctx.Seed, site.X).HashRange(site.Y, SaltLayout + version, 0, int.MaxValue);
					replays.Add((temple, new SourceInput(ctx.TerrainProfile, ctx.WorldSurfaceBase, sourceLeft, seed, temple.CoordinateInput, temple)));
				}
			}

			// 事件随机只在来源工作层消费；发布层不消费随机，且只取一次。
			layer = ctx.GetPassInput(version);
			if (!layer.Published && altars)
			{
				ChunkGeometry geometry = layer.Geometry;
				Dictionary<ChunkCoord, List<(SourceInput Input, Point Altar)>> byOwner = new();
				foreach ((Result temple, SourceInput input) in replays!)
				{
					// 3×2祭坛及一行地基。六次方框刷帧只向外扩一格。
					Point at = temple.Altar;
					int first = Math.Max(0, at.X - 1), last = Math.Min(region.Settings.Width - 1, at.X + 3);
					if (last < first) continue;
					ChunkCoord min = geometry.GetChunkCoord(first, at.Y - 1), max = geometry.GetChunkCoord(last, at.Y + 2);
					int shift = checked((int)(input.Left - layer.RegionOriginX));
					for (long col = min.X; col <= max.X; col++)
					for (int row = min.Y; row <= max.Y; row++)
					{
						ChunkCoord owner = new(col, row);
						if (!byOwner.TryGetValue(owner, out List<(SourceInput, Point)>? events)) byOwner.Add(owner, events = new());
						events.Add((input, new Point(at.X - shift, at.Y)));
					}
				}
				layer.BindSource(new HashSet<ChunkCoord>(byOwner.Keys), (_, owner) =>
				{
					foreach ((SourceInput input, Point altar) in byOwner[owner])
					{
						SourceField source = new(layer, input);
						source.ApplyAltar(owner, altar);
					}
					byOwner.Remove(owner);
				});
			}
			else if (!layer.Published)
			{
				long left = layer.RegionOriginX;
				if (sites != null)
				{
					Dictionary<ChunkCoord, List<(int Index, TileSnapshot Tile)[]>> shells = new();
					List<Rectangle> occupiedAreas = new();
					foreach (PassLayer prior in region.PublishedLayers)
					{
						if (prior._version >= version) break;
						if (prior.ExistingStructures.Count > 0) occupiedAreas.AddRange(prior.ExistingStructures);
					}
					foreach ((Candidate crossing, bool crosses) in sites)
					{
						if (!crosses) continue;
						Rectangle reserved = crossing.RelativeFootprint;
						reserved.Offset(checked((int)((Int128)crossing.Anchor.X - left)), crossing.Anchor.Y);
						occupiedAreas.Add(reserved);
					}
					foreach ((Candidate candidate, bool coordinateInput) in sites)
					{
						Candidate site = candidate;
						if (!coordinateInput)
						{
							// 保留同一布局和丛林来源，按尝试号选择未占用的丛林草落点。
							BiomeSegment segment = ctx.TerrainProfile.ClimateAt(site.Anchor.X);
							ChunkRandomState random = new(region.Settings.Seed, site.Anchor.X);
							int top = Math.Max((int)ctx.RockLayerBase, 5 - site.RelativeFootprint.Top);
							int bottom = Math.Min(region.Settings.Height - 500, region.Settings.Height - LayoutBorder - site.RelativeFootprint.Bottom + 1);
							Candidate? available = null;
							ChunkCoord center = ctx.Geometry.GetChunkCoord(checked(site.Anchor.X - left), site.Anchor.Y);
							ChunkCoord? prior = null;
							ReadOnlySpan<TileSnapshot> page = default;
							for (int trial = 0; trial < AnchorAttempts && top < bottom; trial++)
							{
								long x = trial == 0 ? site.Anchor.X : segment.StartX + random.HashRange(trial, SaltAnchorX, 0, segment.Width);
								int y = trial == 0 ? site.Anchor.Y : random.HashRange(trial, SaltAnchorY, top, bottom);
								Candidate attempt = site with { Anchor = new GlobalTilePosition(x, y) };
								if (attempt.Left - FurnishingReadBorder < left || attempt.Right + FurnishingReadBorder > (Int128)left + region.Settings.Width) continue;
								bool occupied = false;
								Rectangle boundsAtAnchor = attempt.RelativeFootprint;
								boundsAtAnchor.Offset(checked((int)(x - left)), y);
								foreach (Rectangle area in occupiedAreas)
								{
									occupied = boundsAtAnchor.IntersectsWith(area);
									if (occupied) break;
								}
								if (occupied) continue;
								available ??= attempt;
								ChunkCoord key = ctx.Geometry.GetChunkCoord(checked(x - left), y);
								if (prior != key)
								{
									page = layer.ReadTempleInput(center, key);
									prior = key;
								}
								TileSnapshot tile = page[ctx.Geometry.GetLocalX(x) * ctx.Geometry.Height + ctx.Geometry.GetLocalY(y)];
								if (!tile.HasTile || tile.TileType != TileID.JungleGrass) continue;
								available = attempt;
								break;
							}
							if (!available.HasValue) continue;
							site = available.Value;
							Rectangle reserved = site.RelativeFootprint;
							reserved.Offset(checked((int)(site.Anchor.X - left)), site.Anchor.Y);
							occupiedAreas.Add(reserved);
						}
						long sourceLeft = checked(ctx.Geometry.GetChunkStartX(ctx.Geometry.GetChunkCoord(site.Anchor.X, 0)) -
							layer._settings.Width / (2 * ctx.Geometry.Width) * ctx.Geometry.Width);
						SourceField source = new(layer, new SourceInput(ctx.TerrainProfile, ctx.WorldSurfaceBase, sourceLeft, site.LayoutSeed, coordinateInput, null));
						Point anchor = new(checked((int)(site.Anchor.X - sourceLeft)), site.Anchor.Y);
						source.DrawShell(anchor, site.RelativeFootprint);
						Result temple = source.Temple ?? throw new InvalidOperationException("Missing source temple layout.");
						Rectangle footprint = source.PlacedStructures[0].Bounds;
						Dictionary<ChunkCoord, (int Index, TileSnapshot Tile)[]> edits = source.CaptureEdits();
						long offset = (sourceLeft - left) / ctx.Geometry.Width;
						foreach ((ChunkCoord key, (int Index, TileSnapshot Tile)[] slice) in edits)
						{
							ChunkCoord owner = new(key.X + offset, key.Y);
							if ((ulong)owner.X >= (ulong)(region.Settings.Width / ctx.Geometry.Width)) continue;
							if (!shells.TryGetValue(owner, out List<(int, TileSnapshot)[]>? parts)) shells.Add(owner, parts = new());
							parts.Add(slice);
						}
						foreach ((ChunkCoord key, List<(int X, int Y)> events) in source.TrialWater!)
						{
							ChunkCoord owner = new(key.X + offset, key.Y);
							if ((ulong)owner.X >= (ulong)(region.Settings.Width / ctx.Geometry.Width)) continue;
							if (!layer.Water.TryGetValue(owner, out List<(int, int, int)>? queue)) layer.Water.Add(owner, queue = new());
							foreach ((int x, int y) in events) queue.Add((checked((int)(x + sourceLeft - left)), y, layer.LiquidCount++));
						}
						footprint = Rectangle.Union(footprint, new Rectangle(anchor.X, anchor.Y, 1, 1));
						int shift = checked((int)(sourceLeft - left));
						Rectangle bounds = temple.Bounds;
						bounds.Offset(shift, 0);
						footprint.Offset(shift, 0);
						layer.Temple = new Result(bounds, temple.Rooms, new Point(temple.Altar.X + shift, temple.Altar.Y))
						{
							Site = site, Footprint = footprint, Next = layer.Temple, CoordinateInput = coordinateInput,
							ShellEdits = coordinateInput ? edits : null
						};
						Rectangle areaInRegion = Rectangle.Intersect(Rectangle.Union(bounds, footprint), new Rectangle(0, 0, layer._settings.Width, layer._settings.Height));
						if (areaInRegion.Width > 0 && areaInRegion.Height > 0) layer.Structures.Add(areaInRegion);
					}
					layer.VisitFootprint = (owner, visit) =>
					{
						int x = checked((int)layer.Geometry.GetChunkStartX(owner)), y = layer.Geometry.GetChunkStartY(owner);
						foreach ((int Index, TileSnapshot Tile)[] part in shells[owner])
						foreach ((int index, _) in part) visit(x + index / layer.Geometry.Height, y + index % layer.Geometry.Height);
					};
					layer.BindSource(new HashSet<ChunkCoord>(shells.Keys), (_, owner) =>
					{
						int x = checked((int)layer.Geometry.GetChunkStartX(owner)), y = layer.Geometry.GetChunkStartY(owner);
						foreach ((int Index, TileSnapshot Tile)[] part in shells[owner])
						foreach ((int index, TileSnapshot tile) in part)
							layer.Cell(x + index / layer.Geometry.Height, y + index % layer.Geometry.Height, true) = tile;
						shells.Remove(owner);
					});
				}
				else if (replays != null)
				{
					List<PassLayer.Site> rooms = new(replays.Count);
					foreach ((Result temple, SourceInput input) in replays)
					{
						Rectangle area = Rectangle.Inflate(temple.Bounds, FurnishingReadBorder, FurnishingReadBorder);
						int shift = checked((int)(input.Left - left));
						rooms.Add(new(area, input.Seed, () =>
						{
							SourceField source = new(layer, input);
							source.ApplyFurnishings(temple, shift);
							if (source.ExistingChestData is not { } chestData) return;
							foreach ((int x, int y, byte[][] items) in chestData.StructureChestOrder)
							{
								int destinationX = x + shift;
								if ((uint)destinationX >= layer._settings.Width) continue;
								layer.StoreStructureChest((destinationX, y, items));
							}
						}));
					}
					layer.BindSites(rooms);
				}
				if (!layer.Published) throw new InvalidOperationException("Missing temple source.");
			}
			if (!ctx.IsPreparingInput) layer.MaterializeTarget(ctx);
		}
		if (!ctx.IsPreparingInput)
		{
			layer.Project(ctx);
			if (!altars)
			{
				if ((_observation == Observation.Shell))
				{
					Rectangle ownerBounds = new(ctx.RegionStartX, ctx.ChunkStartY, ctx.Geometry.Width, ctx.Geometry.Height);
					for (Result? temple = layer.Temple; temple != null; temple = temple.Next)
					{
						Rectangle footprint = temple.Footprint;
						if (!footprint.IntersectsWith(ownerBounds)) continue;
						GlobalTilePosition at = temple.Site.Anchor;
						ChunkCoord owner = ctx.Geometry.GetChunkCoord(at.X, at.Y);
						if (owner == ctx.Coord)
						{
							if (ctx.Chunk.StructureOrigins.Exists(entry => entry.Type == StructureType.JungleTemple && entry.OriginX == at.X && entry.OriginY == at.Y)) continue;
							int x = ctx.RegionStartX + ctx.Geometry.GetLocalX(at.X);
							int width = 2 * Math.Max(x - footprint.Left, footprint.Right - x);
							int height = 2 * Math.Max(at.Y - footprint.Top, footprint.Bottom - at.Y);
							StructureOrigin origin = new(StructureType.JungleTemple, at.X, at.Y, width, height, temple.Site.LayoutSeed);
							ctx.Chunk.StructureOrigins.Add(origin);
						}
						else if (!ctx.Chunk.StructureReferences.Exists(entry => entry.Type == StructureType.JungleTemple && entry.OriginX == at.X))
							ctx.Chunk.StructureReferences.Add(new StructureReference(StructureType.JungleTemple, owner.X, at.X));
					}
				}
				else layer.ProjectStructures(ctx);
			}
		}
	}

	private static void RestoreAltar(PassLayer layer, Point altar)
	{
		layer.PrepareCoastalFraming();
		int left = altar.X;
		for (int dx = 0; dx < 3; dx++)
		{
			for (int dy = 0; dy < 2; dy++)
			{
				ref TileSnapshot tile = ref layer.Cell(left + dx, altar.Y + dy, true);
				tile.HasTile = true;
				tile.TileType = LihzahrdAltarTile;
				tile.FrameX = (short)(dx * 18);
				tile.FrameY = (short)(dy * 18);
			}
			ref TileSnapshot support = ref layer.Cell(left + dx, altar.Y + 2, true);
			support.HasTile = true;
			support.Slope = 0;
			support.HalfBlock = false;
			support.TileType = LihzahrdBrickTile;
		}
		for (int dx = 0; dx < 3; dx++)
		for (int dy = 0; dy < 2; dy++) layer.FrameDecorationSquare(left + dx, altar.Y + dy);
	}

	private static void FurnishTemple(PassLayer layer, (Result Temple, bool Bounded) input)
	{
		(Result temple, bool bounded) = input;
		Rectangle bounds = temple.Bounds;
		int tRooms = temple.Rooms;
		layer._caveTempleSolid = layer._caveWoodSolid = true;
		int tLeft = bounds.Left;
		int tRight = bounds.Right;
		int tTop = bounds.Top;
		int tBottom = bounds.Bottom;

		double num = (double)tRooms * 1.9;
		num *= 1.0 + (double)layer._random.Next(-15, 16) * 0.01;
		int num2 = 0;
		while (num > 0.0)
		{
			int num3 = layer._random.Next(tLeft, tRight);
			int num4 = layer._random.Next(tTop, tBottom);
			if (layer.Cell(num3, num4).WallType == 87 && !layer.Cell(num3, num4).HasTile)
			{
				if (PlaceTempleTrap(layer, num3, num4))
				{
					num -= 1.0;
					num2 = 0;
				}
				else
				{
					num2++;
				}
			}
			else
			{
				num2++;
			}
			if (num2 > 100)
			{
				num2 = 0;
				num -= 1.0;
			}
		}
		layer._caveWoodSolid = false;
		double num5 = (double)tRooms * 0.35;
		num5 *= 1.0 + (double)layer._random.Next(-15, 16) * 0.01;
		int contain = 1293;
		num2 = 0;
		while (num5 > 0.0)
		{
			int num6 = layer._random.Next(tLeft, tRight);
			int num7 = layer._random.Next(tTop, tBottom);
			if (layer.Cell(num6, num7).WallType == 87 && !layer.Cell(num6, num7).HasTile && layer.PlaceStructureChest(num6, num7, contain, 16, nearCheck: true))
			{
				num5 -= 1.0;
				num2 = 0;
			}
			num2++;
			if (num2 > 10000)
			{
				break;
			}
		}
		double num8 = (double)tRooms * 1.25;
		num8 *= 1.0 + (double)layer._random.Next(-25, 36) * 0.01;
		num2 = 0;
		while (num8 > 0.0 && (!bounded || num2 < FurnishingAttempts))
		{
			num2++;
			int num9 = layer._random.Next(tLeft, tRight);
			int num10 = layer._random.Next(tTop, tBottom);
			if (layer.Cell(num9, num10).WallType != 87 || layer.Cell(num9, num10).HasTile)
			{
				continue;
			}
			int num11 = num9;
			int num12 = num10;
			while (!layer.Cell(num11, num12).HasTile)
			{
				num12++;
				if (num12 > tBottom)
				{
					break;
				}
			}
			num12--;
			if (num12 <= tBottom)
			{
				layer.PlaceRegionalStatue(new Point(num11, num12), new RegionalStatue(TileID.Statues, layer._random.Next(43, 46)));
				if (layer.Cell(num11, num12).TileType == 105)
				{
					num8 -= 1.0;
				}
			}
		}
		double num13 = (double)tRooms * 1.35;
		num13 *= 1.0 + (double)layer._random.Next(-15, 26) * 0.01;
		num2 = 0;
		while (num13 > 0.0)
		{
			num2++;
			int num14 = layer._random.Next(tLeft, tRight);
			int num15 = layer._random.Next(tTop, tBottom);
			if (layer.Cell(num14, num15).WallType == 87 && !layer.Cell(num14, num15).HasTile)
			{
				int num16 = num14;
				int num17 = num15;
				while (!layer.Cell(num16, num17).HasTile)
				{
					num17++;
					if (num17 > tBottom)
					{
						break;
					}
				}
				num17--;
				if (num17 <= tBottom)
				{
					switch (layer._random.Next(3))
					{
					case 0:
						PlaceTempleFurniture(layer, new Point(num16, num17), new Point(18, 10));
						if (layer.Cell(num16, num17).TileType == 18)
						{
							num13 -= 1.0;
						}
						break;
					case 1:
						PlaceTempleFurniture(layer, new Point(num16, num17), new Point(14, 9));
						if (layer.Cell(num16, num17).TileType == 14)
						{
							num13 -= 1.0;
						}
						break;
					case 2:
						PlaceTempleFurniture(layer, new Point(num16, num17), new Point(15, 12));
						if (layer.Cell(num16, num17).TileType == 15)
						{
							num13 -= 1.0;
						}
						break;
					}
				}
			}
			if (num2 > 10000)
			{
				break;
			}
		}
		int num18 = 1;
		if (layer._settings.Width > 4200)
		{
			num18++;
		}
		if (layer._settings.Width > 6400)
		{
			num18 += layer._random.Next(2);
		}
		num2 = 0;
		while (num18 > 0 && (!bounded || num2 < FurnishingAttempts))
		{
			num2++;
			int num19 = layer._random.Next(tLeft, tRight);
			int num20 = layer._random.Next(tTop, tBottom);
			if (layer.Cell(num19, num20).WallType == 87 && !layer.Cell(num19, num20).HasTile)
			{
				bool flag = false;
				for (int i = -70; i <= 70; i++)
				{
					for (int j = -70; j <= 70; j++)
					{
						int x = i + num19;
						int y = j + num20;
						if (x < 5 || y < 5 || x >= layer._settings.Width - 5 || y >= layer._settings.Height - 5)
						{
							continue;
						}
						TileSnapshot tile = layer.Cell(x, y);
						if (tile.HasTile)
						{
							if (tile.TileType == 240)
							{
								flag = true;
								break;
							}
							if (i >= -4 && i <= 4 && j >= -4 && j <= 4 && tile.TileType == 226)
							{
								flag = true;
								break;
							}
						}
					}
					if (flag)
					{
						break;
					}
				}
				if (flag)
				{
					continue;
				}
				if (PlaceTempleFurniture(layer, new Point(num19, num20), new Point(240, 88)))
				{
					num18--;
				}
			}
			if (num2 > 10000)
			{
				break;
			}
		}
		layer._caveWoodSolid = true;
	}

	/// <summary>
	/// 由锚点 chunk 索引推导这座神庙的起源。只读世界级服务（群系带 / 列剖面 / 哈希），
	/// 不读当前 chunk 的图格，因此在任何 chunk 里调用都得到同一组数值。
	/// </summary>
	private static bool TryResolveAnchor(ChunkGenContext ctx, long anchorChunkIndex,
		out long originX, out int originY, out int layoutSeed)
	{
		originX = 0;
		originY = 0;
		layoutSeed = 0;

		int w = ctx.Geometry.Width;
		int margin = HalfWidth + 8;
		if (w <= margin * 2)
			return false;

		long anchorChunkStartX = anchorChunkIndex * w;

		// 锚点列在锚点 chunk 内随机，但留半边宽度的边距，让"归属 chunk"和"结构主体所在 chunk"
		// 尽量重合；这样登记起源的 chunk 必然是真正承载结构的那个。
		originX = anchorChunkStartX + ctx.HashRange(anchorChunkStartX, SaltAnchorX, margin, w - margin);

		// 原版要求候选列是丛林草。无限世界没有已生成的图格可比，改用群系带判断：
		// 只有丛林锚点才长神庙，其余锚点作废——这就是"候选锚点，不保证有神庙"。
		if (ctx.BiomeStream.GetBiome(originX) != BiomeType.Jungle)
			return false;

		// 沿用原版埋深层次（岩层 → maxTilesY 上方），但用列剖面服务取岩层高度，
		// 这样脱离当前 chunk 也能算出同一个 Y。
		int minY = ctx.TerrainProfile.GetRockLayerYInt(originX) + 40;
		int maxY = ctx.MaxTilesY - 260;
		if (maxY - minY <= TempleHeight)
			return false;

		originY = ctx.HashRange(anchorChunkStartX, SaltAnchorY, minY, maxY - TempleHeight);
		layoutSeed = ctx.Hash(originX, SaltLayout);
		return true;
	}

	/// <summary>
	/// 结构本体：纯方块放置，只依赖 origin（起源坐标 + layoutSeed），
	/// 因此锚点 chunk 与邻 chunk 重放会得到逐格一致的神庙。
	/// </summary>
	private static void BuildTemple(ChunkGenContext ctx, StructureOrigin origin, long chunkMinX, long chunkMaxX)
	{
		long cx = origin.OriginX;
		int top = origin.OriginY;
		int seed = origin.SeedHash;

		long innerMinX = cx - HalfWidth + ShellThickness;
		long innerMaxX = cx + HalfWidth - ShellThickness - 1;
		int innerMinY = top + ShellThickness + 1;
		int innerMaxY = top + TempleHeight - ShellThickness - 2;

		int floor1 = innerMinY + 22 + ctx.HashRange(seed, SaltFloor1, 0, 6);
		int floor2 = floor1 + FloorThickness + 2 + 22 + ctx.HashRange(seed, SaltFloor2, 0, 6);
		long corridorCenter = innerMinX + 6 + ctx.HashRange(seed, SaltCorridor, 0, 12);

		// 外壳：先把整块打满砖再统一掏空。这样神庙不依赖周围地块是否实心，
		// 锚点正好落在洞穴、水袋或空腔里也还是一座完整的建筑。
		for (int dy = 0; dy < TempleHeight; dy++)
		{
			int gy = top + dy;
			for (long gx = cx - HalfWidth; gx <= cx + HalfWidth; gx++)
				PutBrick(ctx, gx, gy, chunkMinX, chunkMaxX);
		}

		// 内部：房间掏空并铺神庙背景墙。楼板行除走廊口外全部封死，形成天然的上下分层，
		// 也避免玩家一步穿层；走廊故意偏一侧，保留原版房间错位的走法。
		for (int gy = innerMinY; gy <= innerMaxY; gy++)
		{
			bool floorRow = gy >= floor1 && gy < floor1 + FloorThickness
				|| gy >= floor2 && gy < floor2 + FloorThickness;
			for (long gx = innerMinX; gx <= innerMaxX; gx++)
			{
				bool inCorridor = Math.Abs(gx - corridorCenter) <= CorridorHalfWidth;
				if (floorRow && !inCorridor)
					PutBrick(ctx, gx, gy, chunkMinX, chunkMaxX);
				else
					CarveRoomCell(ctx, gx, gy, chunkMinX, chunkMaxX);
			}
		}

		// 祭坛摆在最底层房间正中：原版也是最后才生成祭坛房，位置语义保持一致。
		PutAltar(ctx, cx, innerMaxY, chunkMinX, chunkMaxX);

		// legacy 路径未建地表竖井：门洞只凿穿顶层房间侧壁厚度，留 2 宽 4 高入口，不向外延伸通道。
		// 区域版本的 MakeTemple 已实现完整入口通道，不经此段。
		int doorSide = ctx.HashRange(seed, SaltDoor, 0, 2) == 0 ? -1 : 1;
		long doorEdge = doorSide < 0 ? cx - HalfWidth : cx + HalfWidth;
		for (int dy = 10; dy < 14; dy++)
		{
			for (int depth = 0; depth < ShellThickness; depth++)
				CarveRoomCell(ctx, doorEdge - doorSide * depth, top + dy, chunkMinX, chunkMaxX);
		}
	}

	/// <summary>
	/// 全局坐标 → 目标 chunk 局部坐标。越界即丢弃：越界那一格属于别的 chunk，
	/// 由那个 chunk 自己的重放写，这里只负责本 chunk 的切片。
	/// </summary>
	private static bool TryLocal(ChunkGenContext ctx, long globalX, int globalY,
		long chunkMinX, long chunkMaxX, out int localX, out int localY)
	{
		localX = 0;
		localY = 0;
		if (globalX < chunkMinX || globalX >= chunkMaxX)
			return false;
		int ly = ctx.LocalY(globalY);
		if (ly < 0 || ly >= ctx.Geometry.Height)
			return false;
		localX = ctx.LocalX(globalX);
		localY = ly;
		return true;
	}

	private static void PutBrick(ChunkGenContext ctx, long globalX, int globalY, long chunkMinX, long chunkMaxX)
	{
		if (!TryLocal(ctx, globalX, globalY, chunkMinX, chunkMaxX, out int lx, out int ly))
			return;
		var tile = ctx.Chunk[lx, ly];
		tile.HasTile = true;
		tile.TileType = LihzahrdBrickTile;
		tile.WallType = LihzahrdBrickWall;
		// 砖块自带墙：神庙嵌在地下时内侧不会露出泥土墙，省掉后面的补墙 Pass。
		tile.FrameX = 0;
		tile.FrameY = 0;
		tile.LiquidAmount = 0;
		tile.LiquidType = (ushort)LiquidID.Water;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	private static void CarveRoomCell(ChunkGenContext ctx, long globalX, int globalY, long chunkMinX, long chunkMaxX)
	{
		if (!TryLocal(ctx, globalX, globalY, chunkMinX, chunkMaxX, out int lx, out int ly))
			return;
		var tile = ctx.Chunk[lx, ly];
		tile.HasTile = false;
		tile.TileType = 0;
		tile.WallType = LihzahrdBrickWall;
		tile.FrameX = 0;
		tile.FrameY = 0;
		// 清空液体：不排掉的话挖到水袋会把整座神庙灌满，房间就失去可读的层次。
		tile.LiquidAmount = 0;
		tile.LiquidType = (ushort)LiquidID.Water;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	private static void PutAltar(ChunkGenContext ctx, long globalX, int globalY, long chunkMinX, long chunkMaxX)
	{
		if (!TryLocal(ctx, globalX, globalY, chunkMinX, chunkMaxX, out int lx, out int ly))
			return;
		var tile = ctx.Chunk[lx, ly];
		tile.HasTile = true;
		tile.TileType = LihzahrdAltarTile;
		tile.WallType = LihzahrdBrickWall;
		tile.FrameX = 0;
		tile.FrameY = 0;
		tile.LiquidAmount = 0;
		tile.LiquidType = (ushort)LiquidID.Water;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	/// <summary>
	/// 锚点间距换算成 chunk 数。用整数除法而不是常量 42，是为了 geometry 宽度被改过之后
	/// 间距仍然是"约 8400 格"而不是跟着缩水成 42 个 chunk。
	/// </summary>
	private static long SpacingChunks(int chunkWidth)
	{
		long spacing = AnchorSpacingTiles / Math.Max(1, chunkWidth);
		return spacing < 1 ? 1 : spacing;
	}

	/// <summary
	/// 向下取整除法。世界坐标 X 可为负，C# 的 / 向零截断，不修正会把 -1 号 chunk 归到 0 号锚点上。
	/// </summary>
	private static long FloorDiv(long value, long divisor)
	{
		long quotient = value / divisor;
		if (value % divisor != 0 && (value < 0) != (divisor < 0))
			quotient--;
		return quotient;
	}

    private static void CleanTempleBrick(PassLayer layer, int x, int y)
    {
        TileSnapshot right = layer.Cell(x + 1, y), left = layer.Cell(x - 1, y);
        TileSnapshot below = layer.Cell(x, y + 1), above = layer.Cell(x, y - 1);
        TileSnapshot center = layer.Cell(x, y);
        int num = 0;
        if (right.HasTile && right.TileType == 226)
        {
            num++;
        }
        if (left.HasTile && left.TileType == 226)
        {
            num++;
        }
        if (below.HasTile && below.TileType == 226)
        {
            num++;
        }
        if (above.HasTile && above.TileType == 226)
        {
            num++;
        }
        if (center.HasTile && center.TileType == 226)
        {
            if (num <= 1)
            {
                ref TileSnapshot editedTile = ref layer.Cell(x, y, true);
                editedTile.HasTile = false;
                editedTile.WallType = 87;
            }
        }
        else if (!center.HasTile && num == 3)
        {
            ref TileSnapshot editedTile = ref layer.Cell(x, y, true);
            editedTile.HasTile = true;
            editedTile.TileType = 226;
            editedTile.LiquidAmount = 0;
            editedTile.Slope = 0;
            editedTile.HalfBlock = false;
        }
    }

    private static (double X, double Y) CarveTemplePath(PassLayer layer, (double X, double Y) templePath, int destX, int destY)
    {

        int num = (int)templePath.X;
        int num2 = (int)templePath.Y;
        int num3 = layer._random.Next(5, 20);
        int num4 = layer._random.Next(2, 5);
        while (num3 > 0 && (num != destX || num2 != destY))
        {
            num3--;
            if (num > destX)
            {
                num--;
            }
            if (num < destX)
            {
                num++;
            }
            if (num2 > destY)
            {
                num2--;
            }
            if (num2 < destY)
            {
                num2++;
            }
            for (int i = num - num4; i < num + num4; i++)
            {
                for (int j = num2 - num4; j < num2 + num4; j++)
                {
                    ref TileSnapshot editedTile = ref layer.Cell(i, j, true);
                    editedTile.HasTile = false;
                    editedTile.WallType = 87;
                }
            }
        }
        return ((double)num, (double)num2);
    }

    private static void FillOuterTemple(PassLayer layer, int x, int y)
    {
        TileSnapshot center = layer.Cell(x, y);
        if ((center.HasTile & (center.TileType == 226)) || center.WallType == 87)
        {
            return;
        }
        int num = 6;
        for (int i = x - num; i <= x + num; i++)
        {
            for (int j = y - num; j <= y + num; j++)
            {
                TileSnapshot tile = layer.Cell(i, j);
                if (!tile.HasTile && tile.WallType == 87)
                {
                    i = x;
                    j = y;
                    {
                        ref TileSnapshot editedTile = ref layer.Cell(i, j, true);
                        editedTile.HasTile = true;
                        editedTile.TileType = 226;
                        editedTile.LiquidAmount = 0;
                        editedTile.Slope = 0;
                        editedTile.HalfBlock = false;
                    }
                    return;
                }
            }
        }
    }

    private static void PlaceTempleDoor(PassLayer layer, int x, int y)
    {
        if (!layer.Cell(x, y).HasTile)
        {
            TileSnapshot upper = layer.Cell(x, y - 3), lower = layer.Cell(x, y + 3);
            bool up = !layer.Cell(x, y - 1).HasTile && !layer.Cell(x, y - 2).HasTile && upper.HasTile && IsJunglePassSolid(upper.TileType);
            bool down = !layer.Cell(x, y + 1).HasTile && !layer.Cell(x, y + 2).HasTile && lower.HasTile && IsJunglePassSolid(lower.TileType);
            if (up || down)
            {
                int top = up ? y - 2 : y;
                TileSnapshot ceiling = layer.Cell(x, top - 1);
                if (ceiling.HasTile && !ceiling.Inactive && IsJunglePassSolid(ceiling.TileType) && layer.SolidJungleCell(x, top + 3))
                {
                    for (int dy = 0; dy < 3; dy++)
                    {
                        ref TileSnapshot door = ref layer.Cell(x, top + dy, true);
                        door.HasTile = true;
                        door.TileType = 10;
                        door.FrameY = (short)(11 * 54 + dy * 18);
                        door.FrameX = (short)(layer._random.Next(3) * 18);
                    }
                }
                layer.FrameJungleNeighbors(x, y);
                if (layer.Cell(x, y).HasTile) layer.FrameJungleNeighbors(x, y);
            }
        }
    }

    private static RoomLayout PlanRooms(Random random, (Point Start, TerrainRegionSettings Settings, bool Bounded) input)
    {
        double worldScale = input.Settings.Width / 4200.0;
        int roomCount = random.Next((int)(worldScale * 10.0), (int)(worldScale * 16.0));
        if (input.Settings.Drunk)
        {
            roomCount *= 3;
        }
        else if (input.Settings.Good)
        {
            roomCount *= 3;
        }
        else if (input.Settings.Remix)
        {
            roomCount *= 2;
        }
        Rectangle[] rooms = new Rectangle[roomCount];
        int direction = 1;
        if (random.Next(2) == 0)
        {
            direction = -1;
        }
        int initialDirection = direction;
        int lastX = input.Start.X;
        int lastY = input.Start.Y;
        int rowLength = random.Next(1, 3);
        int roomsOnRow = 0;
        Rectangle room = default;
        for (int i = 0; i < roomCount && rooms.Length > 0; i++)
        {
            roomsOnRow++;
            int nextDirection = direction;
            int roomX = lastX;
            int roomY = lastY;
            bool flag = true;
            int roomWidth = 0;
            int roomHeight = 0;
            int gap = -10;
            room = new Rectangle(roomX - roomWidth / 2, roomY - roomHeight / 2, roomWidth, roomHeight);
            int attempts = 0;
            while (flag && (!input.Bounded || attempts++ < RoomAttempts))
            {
                roomX = lastX;
                roomY = lastY;
                roomWidth = random.Next(25, 50);
                roomHeight = random.Next(20, 35);
                if (roomHeight > roomWidth)
                {
                    roomHeight = roomWidth;
                }
                if (i == roomCount - 1)
                {
                    roomWidth = random.Next(55, 65);
                    roomHeight = random.Next(45, 50);
                    if (roomHeight > roomWidth)
                    {
                        roomHeight = roomWidth;
                    }
                    roomWidth = (int)((double)roomWidth * 1.6);
                    roomHeight = (int)((double)roomHeight * 1.35);
                    roomY += random.Next(5, 10);
                }
                if (roomsOnRow > rowLength)
                {
                    roomY += random.Next(roomHeight + 1, roomHeight + 3) + gap;
                    roomX += random.Next(-5, 6);
                    nextDirection = direction * -1;
                }
                else
                {
                    roomX += (random.Next(roomWidth + 1, roomWidth + 3) + gap) * nextDirection;
                    roomY += random.Next(-5, 6);
                }
                flag = false;
                room = new Rectangle(roomX - roomWidth / 2, roomY - roomHeight / 2, roomWidth, roomHeight);
                for (int j = 0; j < i; j++)
                {
                    if (room.IntersectsWith(rooms[j]))
                    {
                        flag = true;
                    }
                    if (random.Next(100) == 0)
                    {
                        gap++;
                    }
                }
            }
            if (roomsOnRow > rowLength)
            {
                rowLength++;
                roomsOnRow = 1;
            }
            rooms[i] = room;
            if (flag) rooms = Array.Empty<Rectangle>();
            direction = nextDirection;
            lastX = roomX;
            lastY = roomY;
        }
        return new RoomLayout(rooms, initialDirection, direction);
    }

    private static void MakeTemple(PassLayer layer, int x, int y)
    {

        RoomLayout layout = PlanRooms(layer._random, (new Point(x, y), layer._settings, layer is SourceField));
        Rectangle[] rooms = layout.Rooms;
        int roomCount = rooms.Length;
        int initialDirection = layout.InitialDirection;
        int direction = layout.Direction;
        int startX = x;
        int startY = y;
        for (int k = 0; k < roomCount; k++)
        {
            for (int l = 0; l < 2; l++)
            {
                for (int m = 0; m < roomCount; m++)
                {
                    for (int n = 0; n < 2; n++)
                    {
                        int num17 = rooms[k].X;
                        if (l == 1)
                        {
                            num17 += rooms[k].Width - 1;
                        }
                        int num18 = rooms[k].Y;
                        int num19 = num18 + rooms[k].Height;
                        int num20 = rooms[m].X;
                        if (n == 1)
                        {
                            num20 += rooms[m].Width - 1;
                        }
                        int y2 = rooms[m].Y;
                        int num21 = y2 + rooms[m].Height;
                        while (num17 != num20 || num18 != y2 || num19 != num21)
                        {
                            if (num17 < num20)
                            {
                                num17++;
                            }
                            if (num17 > num20)
                            {
                                num17--;
                            }
                            if (num18 < y2)
                            {
                                num18++;
                            }
                            if (num18 > y2)
                            {
                                num18--;
                            }
                            if (num19 < num21)
                            {
                                num19++;
                            }
                            if (num19 > num21)
                            {
                                num19--;
                            }
                            int x2 = num17;
                            for (int num22 = num18; num22 < num19; num22++)
                            {
                                ref TileSnapshot editedTile = ref layer.Cell(x2, num22, true);
                                editedTile.HasTile = true;
                                editedTile.TileType = 226;
                                editedTile.LiquidAmount = 0;
                                editedTile.Slope = 0;
                                editedTile.HalfBlock = false;
                            }
                        }
                    }
                }
            }
        }
        for (int num23 = 0; num23 < roomCount; num23++)
        {
            for (int num24 = rooms[num23].X; num24 < rooms[num23].X + rooms[num23].Width; num24++)
            {
                for (int num25 = rooms[num23].Y; num25 < rooms[num23].Y + rooms[num23].Height; num25++)
                {
                    ref TileSnapshot editedTile = ref layer.Cell(num24, num25, true);
                    editedTile.HasTile = true;
                    editedTile.TileType = 226;
                    editedTile.LiquidAmount = 0;
                    editedTile.Slope = 0;
                    editedTile.HalfBlock = false;
                }
            }
            int x3 = rooms[num23].X;
            int num26 = x3 + rooms[num23].Width;
            int y3 = rooms[num23].Y;
            int num27 = y3 + rooms[num23].Height;
            x3 += layer._random.Next(3, 8);
            num26 -= layer._random.Next(3, 8);
            y3 += layer._random.Next(3, 8);
            num27 -= layer._random.Next(3, 8);
            int num28 = x3;
            int num29 = num26;
            int num30 = y3;
            int num31 = num27;
            int num32 = (x3 + num26) / 2;
            int num33 = (y3 + num27) / 2;
            for (int num34 = x3; num34 < num26; num34++)
            {
                for (int num35 = y3; num35 < num27; num35++)
                {
                    if (layer._random.Next(20) == 0)
                    {
                        num30 += layer._random.Next(-1, 2);
                    }
                    if (layer._random.Next(20) == 0)
                    {
                        num31 += layer._random.Next(-1, 2);
                    }
                    if (layer._random.Next(20) == 0)
                    {
                        num28 += layer._random.Next(-1, 2);
                    }
                    if (layer._random.Next(20) == 0)
                    {
                        num29 += layer._random.Next(-1, 2);
                    }
                    if (num28 < x3)
                    {
                        num28 = x3;
                    }
                    if (num29 > num26)
                    {
                        num29 = num26;
                    }
                    if (num30 < y3)
                    {
                        num30 = y3;
                    }
                    if (num31 > num27)
                    {
                        num31 = num27;
                    }
                    if (num28 > num32)
                    {
                        num28 = num32;
                    }
                    if (num29 < num32)
                    {
                        num29 = num32;
                    }
                    if (num30 > num33)
                    {
                        num30 = num33;
                    }
                    if (num31 < num33)
                    {
                        num31 = num33;
                    }
                    if (num34 >= num28 && num34 < num29 && num35 >= num30 && num35 <= num31)
                    {
                        ref TileSnapshot editedTile = ref layer.Cell(num34, num35, true);
                        editedTile.HasTile = false;
                        editedTile.WallType = 87;
                    }
                }
            }
            for (int num36 = num27; num36 > y3; num36--)
            {
                for (int num37 = num26; num37 > x3; num37--)
                {
                    if (layer._random.Next(20) == 0)
                    {
                        num30 += layer._random.Next(-1, 2);
                    }
                    if (layer._random.Next(20) == 0)
                    {
                        num31 += layer._random.Next(-1, 2);
                    }
                    if (layer._random.Next(20) == 0)
                    {
                        num28 += layer._random.Next(-1, 2);
                    }
                    if (layer._random.Next(20) == 0)
                    {
                        num29 += layer._random.Next(-1, 2);
                    }
                    if (num28 < x3)
                    {
                        num28 = x3;
                    }
                    if (num29 > num26)
                    {
                        num29 = num26;
                    }
                    if (num30 < y3)
                    {
                        num30 = y3;
                    }
                    if (num31 > num27)
                    {
                        num31 = num27;
                    }
                    if (num28 > num32)
                    {
                        num28 = num32;
                    }
                    if (num29 < num32)
                    {
                        num29 = num32;
                    }
                    if (num30 > num33)
                    {
                        num30 = num33;
                    }
                    if (num31 < num33)
                    {
                        num31 = num33;
                    }
                    if (num37 >= num28 && num37 < num29 && num36 >= num30 && num36 <= num31)
                    {
                        ref TileSnapshot editedTile = ref layer.Cell(num37, num36, true);
                        editedTile.HasTile = false;
                        editedTile.WallType = 87;
                    }
                }
            }
        }
        (double X, double Y) path;
        path = ((double)startX, (double)startY);
        for (int num38 = 0; num38 < roomCount; num38++)
        {
            Rectangle targetRoom = rooms[num38];
            targetRoom.X += 8;
            targetRoom.Y += 8;
            targetRoom.Width -= 16;
            targetRoom.Height -= 16;
            bool flag2 = true;
            while (flag2)
            {
                int num39 = layer._random.Next(targetRoom.X, targetRoom.X + targetRoom.Width);
                int num40 = layer._random.Next(targetRoom.Y, targetRoom.Y + targetRoom.Height);
                if (num38 == roomCount - 1)
                {
                    num39 = targetRoom.X + targetRoom.Width / 2 + layer._random.Next(-10, 10);
                    num40 = targetRoom.Y + targetRoom.Height / 2 + layer._random.Next(-10, 10);
                }
                path = CarveTemplePath(layer, path, num39, num40);
                if (path.X == (double)num39 && path.Y == (double)num40)
                {
                    flag2 = false;
                }
            }
            if (num38 >= roomCount - 1)
            {
                continue;
            }
            if (layer._random.Next(3) != 0)
            {
                int num41 = num38 + 1;
                if (rooms[num41].Y >= rooms[num38].Y + rooms[num38].Height)
                {
                    targetRoom.X = rooms[num41].X;
                    if (num38 == 0)
                    {
                        if (direction > 0)
                        {
                            targetRoom.X += (int)((double)rooms[num41].Width * 0.8);
                        }
                        else
                        {
                            targetRoom.X += (int)((double)rooms[num41].Width * 0.2);
                        }
                    }
                    else if (rooms[num41].X < rooms[num38].X)
                    {
                        targetRoom.X += (int)((double)rooms[num41].Width * 0.2);
                    }
                    else
                    {
                        targetRoom.X += (int)((double)rooms[num41].Width * 0.8);
                    }
                    targetRoom.Y = rooms[num41].Y;
                }
                else
                {
                    targetRoom.X = (rooms[num38].X + rooms[num38].Width / 2 + rooms[num41].X + rooms[num41].Width / 2) / 2;
                    targetRoom.Y = (int)((double)rooms[num41].Y + (double)rooms[num41].Height * 0.8);
                }
                int x4 = targetRoom.X;
                int y4 = targetRoom.Y;
                flag2 = true;
                while (flag2)
                {
                    int num42 = layer._random.Next(x4 - 6, x4 + 7);
                    int num43 = layer._random.Next(y4 - 6, y4 + 7);
                    path = CarveTemplePath(layer, path, num42, num43);
                    if (path.X == (double)num42 && path.Y == (double)num43)
                    {
                        flag2 = false;
                    }
                }
                continue;
            }
            int num44 = num38 + 1;
            int num45 = (rooms[num38].X + rooms[num38].Width / 2 + rooms[num44].X + rooms[num44].Width / 2) / 2;
            int num46 = (rooms[num38].Y + rooms[num38].Height / 2 + rooms[num44].Y + rooms[num44].Height / 2) / 2;
            flag2 = true;
            while (flag2)
            {
                int num47 = layer._random.Next(num45 - 6, num45 + 7);
                int num48 = layer._random.Next(num46 - 6, num46 + 7);
                path = CarveTemplePath(layer, path, num47, num48);
                if (path.X == (double)num47 && path.Y == (double)num48)
                {
                    flag2 = false;
                }
            }
        }
        int left = layer._settings.Width - 20;
        int right = 20;
        int top = layer._settings.Height - 20;
        int bottom = 20;
        for (int num53 = 0; num53 < roomCount; num53++)
        {
            if (rooms[num53].X < left)
            {
                left = rooms[num53].X;
            }
            if (rooms[num53].X + rooms[num53].Width > right)
            {
                right = rooms[num53].X + rooms[num53].Width;
            }
            if (rooms[num53].Y < top)
            {
                top = rooms[num53].Y;
            }
            if (rooms[num53].Y + rooms[num53].Height > bottom)
            {
                bottom = rooms[num53].Y + rooms[num53].Height;
            }
        }
        left -= 10;
        right += 10;
        top -= 10;
        bottom += 10;
        for (int num54 = left; num54 < right; num54++)
        {
            for (int num55 = top; num55 < bottom; num55++)
            {
                FillOuterTemple(layer, num54, num55);
            }
        }
        // 填砖只修改中心，且中心原本没有神庙墙，因此不会改变邻域中的空神庙墙格。
        // 重访的中心要么已经填砖，要么仍无法填砖。只需保留后续遍历首次覆盖的边缘。
        for (int row = top; row < bottom / 2; row++)
        {
            FillOuterTemple(layer, right, row);
        }
        for (int column = left; column < right; column++)
        {
            FillOuterTemple(layer, column, bottom);
        }
        int num62 = startY;
        direction = -initialDirection;
        (double X, double Y) entrance;
        entrance = ((double)startX, (double)startY);
        int num63 = layer._random.Next(2, 5);
        bool flag3 = true;
        int num64 = 0;
        int num65 = layer._random.Next(9, 14);
        while (flag3)
        {
            num64++;
            if (num64 >= num65)
            {
                num64 = 0;
                entrance.Y -= 1.0;
            }
            entrance.X += direction;
            int x5 = (int)entrance.X;
            flag3 = false;
            for (int num66 = (int)entrance.Y - num63; (double)num66 < entrance.Y + (double)num63; num66++)
            {
                TileSnapshot snapshot = layer.Cell(x5, num66);
                if (snapshot.WallType == 87 || (snapshot.HasTile && snapshot.TileType == 226))
                {
                    flag3 = true;
                }
                if (snapshot.HasTile && snapshot.TileType == 226)
                {
                    if (num66 > num62)
                    {
                        num62 = num66;
                    }
                    {
                        ref TileSnapshot editedTile = ref layer.Cell(x5, num66, true);
                        editedTile.HasTile = false;
                        editedTile.WallType = 87;
                    }
                }
            }
        }
        num62 += 2;
        int num67 = startX;
        int num68 = startY;
        while (!layer.Cell(num67, num68).HasTile)
        {
            num68++;
            if (num68 >= num62)
            {
                num68 = num62;
                layer.Cell(num67, num68, true) = default;
                {
                    ref TileSnapshot editedTile = ref layer.Cell(num67, num68, true);
                    editedTile.HasTile = true;
                    editedTile.TileType = 226;
                }
                break;
            }
        }
        num68 -= 4;
        int num69 = num68;
        TileSnapshot tile = layer.Cell(num67, num69);
        while ((tile.HasTile && tile.TileType == 226) || tile.WallType == 87)
        {
            num69--;
            tile = layer.Cell(num67, num69);
        }
        num69 += 2;
        for (int num70 = num67 - 1; num70 <= num67 + 1; num70++)
        {
            for (int num71 = num69; num71 <= num68; num71++)
            {
                ref TileSnapshot editedTile = ref layer.Cell(num70, num71, true);
                editedTile.HasTile = true;
                editedTile.TileType = 226;
                editedTile.LiquidAmount = 0;
                editedTile.Slope = 0;
                editedTile.HalfBlock = false;
            }
        }
        for (int num72 = num67 - 4; num72 <= num67 + 4; num72++)
        {
            for (int num73 = num68 - 1; num73 < num68 + 3; num73++)
            {
                ref TileSnapshot editedTile = ref layer.Cell(num72, num73, true);
                editedTile.HasTile = false;
                editedTile.WallType = 87;
            }
        }
        for (int num74 = num67 - 1; num74 <= num67 + 1; num74++)
        {
            for (int num75 = num68 - 5; num75 <= num68 + 8; num75++)
            {
                ref TileSnapshot editedTile = ref layer.Cell(num74, num75, true);
                editedTile.HasTile = true;
                editedTile.TileType = 226;
                editedTile.LiquidAmount = 0;
                editedTile.Slope = 0;
                editedTile.HalfBlock = false;
            }
        }
        for (int num76 = num67 - 3; num76 <= num67 + 3; num76++)
        {
            for (int num77 = num68 - 2; num77 < num68 + 3; num77++)
            {
                if (num77 >= num68 || num76 < startX - 1 || num76 > startX + 1)
                {
                    ref TileSnapshot editedTile = ref layer.Cell(num76, num77, true);
                    editedTile.HasTile = false;
                    editedTile.WallType = 87;
                }
            }
        }
        PlaceTempleDoor(layer, num67, num68);
        for (int num78 = left; num78 < right; num78++)
        {
            for (int num79 = top; num79 < bottom; num79++)
            {
                CleanTempleBrick(layer, num78, num79);
            }
        }
        for (int num80 = bottom; num80 >= top; num80--)
        {
            for (int num81 = right; num81 >= left; num81--)
            {
                CleanTempleBrick(layer, num81, num80);
            }
        }
        for (int num82 = left; num82 < right; num82++)
        {
            for (int num83 = top; num83 < bottom; num83++)
            {
                bool flag4 = true;
                for (int num84 = num82 - 1; num84 <= num82 + 1; num84++)
                {
                    for (int num85 = num83 - 1; num85 <= num83 + 1; num85++)
                    {
                        TileSnapshot snapshot = layer.Cell(num84, num85);
                        if ((!snapshot.HasTile || snapshot.TileType != 226) && snapshot.WallType != 87)
                        {
                            flag4 = false;
                            break;
                        }
                    }
                }
                if (flag4)
                {
                    layer.Cell(num82, num83, true).WallType = 87;
                }
            }
        }
        Point altar;
        int altarAttempts = 0;
        Rectangle altarRoom = rooms[roomCount - 1];
        int num87 = altarRoom.Width / 2;
        int num88 = altarRoom.Height / 2;
        while (true)
        {
            altarAttempts++;
            int num89 = altarRoom.X + num87 + 15 - layer._random.Next(30);
            int num90 = altarRoom.Y + num88 + 15 - layer._random.Next(30);
            ref TileSnapshot candidate = ref layer.Cell(num89, num90);
            // PlaceTile 在 Place3x2 检查支撑前就清除候选格半砖与帧，失败的尝试也留下该写入。
            if ((!candidate.HasTile || !IsJungleFrameImportant(candidate.TileType)) &&
                (candidate.HalfBlock || candidate.FrameX != 0 || candidate.FrameY != 0))
            {
                layer.Cell(num89, num90, true);
                candidate.HalfBlock = false;
                candidate.FrameX = candidate.FrameY = 0;
            }
            if (!candidate.HasTile)
            {
                AltarsPass.Place(layer, (num89, num90, -1));
            }
            if (layer.Cell(num89, num90).HasTile) layer.FrameJungleNeighbors(num89, num90);
            if (layer.Cell(num89, num90).TileType == 237)
            {
                altar = new Point(num89 - layer.Cell(num89, num90).FrameX / 18,
                    num90 - layer.Cell(num89, num90).FrameY / 18);
                break;
            }
            if (altarAttempts < 1000)
            {
                continue;
            }
            num89 = altarRoom.X + num87;
            num90 = altarRoom.Y + num88;
            num89 += layer._random.Next(-10, 11);
            for (num90 += layer._random.Next(-10, 11); !layer.Cell(num89, num90).HasTile; num90++)
            {
            }
            {
                ref TileSnapshot editedTile = ref layer.Cell(num89 - 1, num90, true);
                editedTile.HasTile = true;
                editedTile.Slope = 0;
                editedTile.HalfBlock = false;
                editedTile.TileType = 226;
            }
            {
                ref TileSnapshot editedTile = ref layer.Cell(num89, num90, true);
                editedTile.HasTile = true;
                editedTile.Slope = 0;
                editedTile.HalfBlock = false;
                editedTile.TileType = 226;
            }
            {
                ref TileSnapshot editedTile = ref layer.Cell(num89 + 1, num90, true);
                editedTile.HasTile = true;
                editedTile.Slope = 0;
                editedTile.HalfBlock = false;
                editedTile.TileType = 226;
            }
            num90 -= 2;
            num89--;
            for (int num91 = -1; num91 <= 3; num91++)
            {
                for (int num92 = -1; num92 <= 1; num92++)
                {
                    x = num89 + num91;
                    y = num90 + num92;
                    layer.Cell(x, y, true).HasTile = false;
                }
            }
            altar = new Point(num89, num90);
            for (int num93 = 0; num93 <= 2; num93++)
            {
                for (int num94 = 0; num94 <= 1; num94++)
                {
                    x = num89 + num93;
                    y = num90 + num94;
                    {
                        ref TileSnapshot editedTile = ref layer.Cell(x, y, true);
                        editedTile.HasTile = true;
                        editedTile.TileType = 237;
                        editedTile.FrameX = (short)(num93 * 18);
                        editedTile.FrameY = (short)(num94 * 18);
                    }
                }
            }
            for (int num95 = 0; num95 <= 2; num95++)
            {
                for (int num96 = 0; num96 <= 1; num96++)
                {
                    x = num89 + num95;
                    y = num90 + num96;
                    layer.FrameJungleNeighbors(x, y);
                }
            }
            break;
        }
        double spikeGroups = (double)roomCount * 1.1;
        spikeGroups *= 1.0 + (double)layer._random.Next(-25, 26) * 0.01;
        if (layer._settings.Drunk)
        {
            spikeGroups *= 1.5;
        }
        int num98 = 0;
        while (spikeGroups > 0.0)
        {
            num98++;
            int num99 = layer._random.Next(roomCount);
            int num100 = layer._random.Next(rooms[num99].X, rooms[num99].X + rooms[num99].Width);
            int num101 = layer._random.Next(rooms[num99].Y, rooms[num99].Y + rooms[num99].Height);
            if (layer.Cell(num100, num101).WallType == 87 && !layer.Cell(num100, num101).HasTile)
            {
                bool flag5 = false;
                if (layer._random.Next(2) == 0)
                {
                    int num102 = 1;
                    if (layer._random.Next(2) == 0)
                    {
                        num102 = -1;
                    }
                    for (; !layer.Cell(num100, num101).HasTile; num101 += num102)
                    {
                    }
                    num101 -= num102;
                    int num103 = layer._random.Next(2);
                    int num104 = layer._random.Next(3, 10);
                    bool flag6 = true;
                    for (int num105 = num100 - num104; num105 < num100 + num104; num105++)
                    {
                        for (int num106 = num101 - num104; num106 < num101 + num104; num106++)
                        {
                            TileSnapshot snapshot = layer.Cell(num105, num106);
                            if (snapshot.HasTile && (snapshot.TileType == 10 || snapshot.TileType == 237))
                            {
                                flag6 = false;
                                break;
                            }
                        }
                    }
                    if (flag6)
                    {
                        for (int num107 = num100 - num104; num107 < num100 + num104; num107++)
                        {
                            for (int num108 = num101 - num104; num108 < num101 + num104; num108++)
                            {
                                if (!layer.SolidJungleCell(num107, num108) || layer.Cell(num107, num108).TileType == 232 || layer.SolidJungleCell(num107, num108 - num102))
                                {
                                    continue;
                                }
                                layer.Cell(num107, num108, true).TileType = 232;
                                flag5 = true;
                                if (num103 == 0)
                                {
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num107, num108 - 1, true);
                                        editedTile.TileType = 232;
                                        editedTile.HasTile = true;
                                    }
                                    if (layer._settings.Drunk)
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num107, num108 - 2, true);
                                        editedTile.TileType = 232;
                                        editedTile.HasTile = true;
                                    }
                                }
                                else
                                {
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num107, num108 + 1, true);
                                        editedTile.TileType = 232;
                                        editedTile.HasTile = true;
                                    }
                                    if (layer._settings.Drunk)
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num107, num108 + 2, true);
                                        editedTile.TileType = 232;
                                        editedTile.HasTile = true;
                                    }
                                }
                                num103++;
                                if (num103 > 1)
                                {
                                    num103 = 0;
                                }
                            }
                        }
                    }
                    if (flag5)
                    {
                        num98 = 0;
                        spikeGroups -= 1.0;
                    }
                }
                else
                {
                    int num109 = 1;
                    if (layer._random.Next(2) == 0)
                    {
                        num109 = -1;
                    }
                    for (; !layer.Cell(num100, num101).HasTile; num100 += num109)
                    {
                    }
                    num100 -= num109;
                    int num110 = layer._random.Next(2);
                    int num111 = layer._random.Next(3, 10);
                    bool flag7 = true;
                    for (int num112 = num100 - num111; num112 < num100 + num111; num112++)
                    {
                        for (int num113 = num101 - num111; num113 < num101 + num111; num113++)
                        {
                            TileSnapshot snapshot = layer.Cell(num112, num113);
                            if (snapshot.HasTile && snapshot.TileType == 10)
                            {
                                flag7 = false;
                                break;
                            }
                        }
                    }
                    if (flag7)
                    {
                        for (int num114 = num100 - num111; num114 < num100 + num111; num114++)
                        {
                            for (int num115 = num101 - num111; num115 < num101 + num111; num115++)
                            {
                                if (!layer.SolidJungleCell(num114, num115) || layer.Cell(num114, num115).TileType == 232 || layer.SolidJungleCell(num114 - num109, num115))
                                {
                                    continue;
                                }
                                layer.Cell(num114, num115, true).TileType = 232;
                                flag5 = true;
                                if (num110 == 0)
                                {
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num114 - 1, num115, true);
                                        editedTile.TileType = 232;
                                        editedTile.HasTile = true;
                                    }
                                    if (layer._settings.Drunk)
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num114 - 2, num115, true);
                                        editedTile.TileType = 232;
                                        editedTile.HasTile = true;
                                    }
                                }
                                else
                                {
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num114 + 1, num115, true);
                                        editedTile.TileType = 232;
                                        editedTile.HasTile = true;
                                    }
                                    if (layer._settings.Drunk)
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num114 - 2, num115, true);
                                        editedTile.TileType = 232;
                                        editedTile.HasTile = true;
                                    }
                                }
                                num110++;
                                if (num110 > 1)
                                {
                                    num110 = 0;
                                }
                            }
                        }
                    }
                    if (flag5)
                    {
                        num98 = 0;
                        spikeGroups -= 1.0;
                    }
                }
            }
            if (num98 > 1000)
            {
                num98 = 0;
                spikeGroups -= 1.0;
            }
        }
        layer.Temple = new Result(Rectangle.FromLTRB(left, top, right, bottom), roomCount, altar);
        Rectangle writeBounds = layer.CollectJungleWriteBounds(null);
        layer.PlacedStructures.Add((StructureType.JungleTemple, startX, startY, writeBounds));
    }

    private static bool PlaceTempleFurniture(PassLayer layer, Point at, Point item)
    {
        int x = at.X, y = at.Y;
        ushort type = (ushort)item.X;
        int style = item.Y;

        {
            ref TileSnapshot anchor = ref layer.Cell(x, y, true);
            anchor.HalfBlock = false;
            anchor.FrameX = anchor.FrameY = 0;
            int width = type == 15 ? 1 : type == 18 ? 2 : 3, height = type == 18 ? 1 : type == 240 ? 3 : 2;
            int left = type is 15 or 18 ? x : x - 1, top = type == 18 ? y : y - 1;
            bool valid = true;
            for (int col = left; col < left + width; col++)
            {
                if (type != 240 && (!layer.StructureSupport(col, y + 1) || layer.Cell(col, y + 1).TileType == 232)) valid = false;
                for (int row = top; row < top + height; row++) valid &= !layer.Cell(col, row).HasTile && (type != 240 || layer.Cell(col, row).WallType != 0);
            }
            if (valid)
                for (int col = 0; col < width; col++)
                    for (int row = 0; row < height; row++)
                    {
                        ref TileSnapshot tile = ref layer.Cell(left + col, top + row, true);
                        tile.HasTile = true;
                        tile.TileType = type;
                        tile.FrameX = type == 15 ? (short)0 : (short)((type == 240 ? style % 36 : style) * width * 18 + col * 18);
                        tile.FrameY = (short)((type == 240 ? style / 36 * 54 : type == 15 ? style * 40 : 0) + row * 18);
                    }
            if (type != 240) layer.FrameStructureNeighbors(x, y);
            if (anchor.HasTile) layer.FrameStructureNeighbors(x, y);
        }
        return layer.Cell(x, y).HasTile;
    }

    private static bool PlaceTempleTrap(PassLayer layer, int x, int y)
    {
        bool ceiling = layer._random.Next(3) != 0;
        while (!TempleBlock(x, y)) { y++; if (y >= layer._settings.Height - 300) return false; }
        if (layer.Cell(x, y).TileType is 10 or 48 or 232) return false;
        y--;
        if (layer.Cell(x, y).LiquidAmount > 0 && layer.Cell(x, y).LiquidType == LiquidID.Lava) return false;
        for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 2; row <= y; row++)
                if (layer.Cell(col, row).HasTile && !layer.Cell(col, row).Inactive) return false;
        int trapX = x, trapY = y, facing = 0, style, wire;
        if (ceiling)
        {
            double surface = layer is SourceField source ? source.Surface : layer._region._worldSurface;
            while (!TempleBlock(x, trapY)) { trapY--; if (trapY < surface) return false; }
            int gap = y - trapY;
            if (gap < 3) return false;
            wire = WireColor();
            style = gap < 16 && layer._random.Next(3) != 0 ? 4 : 3;
            if (layer.Cell(x, trapY).TileType is 135 or 137 or 232 or 237 or 10 || layer.Cell(x, trapY).WallType != 87) return false;
            PlacePart(x, y, 135, 6);
            PlacePart(x, trapY, 137, style);
            for (int side = -1; side <= 1; side += 2)
            {
                int length = layer._random.Next(1, 5);
                for (int i = 1; i <= length; i++)
                {
                    int col = x + side * i;
                    if (!layer.CaveSolid(col, trapY - 1) || TempleBlock(col, trapY + 1)) break;
                    PlacePart(col, trapY, 137, style);
                    Wire(col, trapY);
                }
            }
        }
        else
        {
            trapY -= layer._random.Next(3);
            int left = x, right = x;
            int leftLimit = layer is SourceField ? x - 49 : 5;
            int rightLimit = layer is SourceField ? x + 50 : layer._settings.Width - 5;
            while (left >= leftLimit && !TempleBlock(left, trapY)) left--;
            while (right < rightLimit && !TempleBlock(right, trapY)) right++;
            bool leftOk = x - left is > 5 and < 50 && TempleBlock(left, trapY + 1) && layer.Cell(left, trapY).TileType is not (10 or 48) && layer.Cell(left, trapY + 1).TileType is not (10 or 48);
            bool rightOk = right - x is > 5 and < 50 && TempleBlock(right, trapY + 1) && layer.Cell(right, trapY).TileType is not (10 or 48) && layer.Cell(right, trapY + 1).TileType is not (10 or 48);
            if (!leftOk && !rightOk) return false;
            facing = leftOk && (!rightOk || layer._random.Next(2) != 0) ? 1 : -1;
            trapX = facing == 1 ? left : right;
            if (layer.Cell(trapX, trapY).WallType != 87 || layer.Cell(trapX, trapY).TileType is 190 or 135 or 137 or 232 or 237 or 10) return false;
            PlacePart(x, y, 135, 6);
            layer.ClearChestTile(trapX, trapY);
            wire = WireColor();
            style = Math.Abs(trapX - x) < 10 && layer._random.Next(3) != 0 ? 2 : 1;
            PlacePart(trapX, trapY, 137, style);
            if (facing == 1) layer.Cell(trapX, trapY, true).FrameX += 18;
            int length = layer._random.Next(5);
            for (int i = 1; i <= length; i++)
            {
                int row = trapY - i;
                if (!layer.CaveSolid(trapX, row) || !layer.CaveSolid(trapX - facing, row) || TempleBlock(trapX + facing, row)) break;
                PlacePart(trapX, row, 137, style);
                if (facing == 1) layer.Cell(trapX, row, true).FrameX += 18;
                Wire(trapX, row);
            }
        }
        while (x != trapX || y != trapY)
        {
            Wire(x, y);
            x += Math.Sign(trapX - x);
            Wire(x, y);
            y += Math.Sign(trapY - y);
            Wire(x, y);
        }
        return true;

        bool TempleBlock(int col, int row) => layer.Cell(col, row).HasTile && !layer.Cell(col, row).Inactive && (SolidGenerationMaterial(layer.Cell(col, row).TileType) && layer.Cell(col, row).TileType is not (162 or 190 or 192 or 225));
        int WireColor()
        {
            int color = layer._random.Next(3);
            TileSnapshot tile = layer.Cell(x, y);
            return tile.WireGreen ? 2 : tile.WireBlue ? 1 : tile.WireRed ? 0 : color;
        }
        void Wire(int col, int row)
        {
            ref TileSnapshot tile = ref layer.Cell(col, row, true);
            if (wire == 0) tile.WireRed = true;
            else if (wire == 1) tile.WireBlue = true;
            else tile.WireGreen = true;
        }
        void PlacePart(int col, int row, ushort type, int frame)
        {
            ref TileSnapshot tile = ref layer.Cell(col, row, true);
            if (!tile.HasTile || !layer._settings.StructureRules.IsFrameImportant(tile.TileType)) { tile.HalfBlock = false; tile.FrameX = tile.FrameY = 0; }
            if (type == 137 || !tile.HasTile && layer.StructureSupport(col, row + 1))
            {
                tile.HasTile = true;
                tile.TileType = type;
                tile.FrameY = (short)(18 * frame);
            }
            if (type == 135) layer.FrameStructureNeighbors(col, row);
            if (tile.HasTile) layer.FrameStructureNeighbors(col, row);
        }
    }

    /// <summary>原版祭坛是 3 宽 2 高。</summary>
    private const int AltarWidth = 3;
    private const int AltarHeight = 2;

    /// <summary>
    /// 找本 chunk 内的祭坛占位。按列优先、行次之的顺序取第一个，保证同一 chunk 无论跑几次都选同一格。
    /// </summary>
    private static bool TryFindAltarAnchor(ChunkGenContext ctx, int width, int height, out int localX, out int localY)
    {
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                TileSnapshot tile = ctx.Chunk[x, y];
                if (!tile.HasTile || tile.TileType != LihzahrdAltarTile)
                {
                    continue;
                }

                localX = x;
                localY = y;
                return true;
            }
        }

        localX = 0;
        localY = 0;
        return false;
    }

    /// <summary>
    /// 原版 templePart2 末尾的 lAltarX/Y 写块：3×2 的 237 加脚下 3 格 226。
    /// 越界格跳过；右侧格已有祭坛帧时视为已扩写。
    /// </summary>
    private static void ExpandAltar(ChunkGenContext ctx, int anchorX, int anchorY)
    {
        TileSnapshot anchor = ctx.Chunk[anchorX, anchorY];

        // 幂等判据看第二列：锚点自己扩写后 frame 仍是 (0,0)，只有右侧那一格会带 frameX=18。
        if (anchorX + 1 < ctx.Geometry.Width)
        {
            TileSnapshot second = ctx.Chunk[anchorX + 1, anchorY];
            if (second.HasTile && second.TileType == LihzahrdAltarTile && second.FrameX != 0)
            {
                return;
            }
        }

        for (int dx = 0; dx < AltarWidth; dx++)
        {
            int localX = anchorX + dx;
            if (localX < 0 || localX >= ctx.Geometry.Width)
            {
                continue;
            }

            for (int dy = 0; dy < AltarHeight; dy++)
            {
                int localY = anchorY + dy;
                if (localY < 0 || localY >= ctx.Geometry.Height)
                {
                    continue;
                }

                TileSnapshot tile = ctx.Chunk[localX, localY];
                tile.HasTile = true;
                tile.TileType = LihzahrdAltarTile;
                tile.FrameX = (short)(dx * 18);
                tile.FrameY = (short)(dy * 18);
                tile.Slope = 0;
                tile.HalfBlock = false;
                tile.LiquidAmount = 0;
                tile.LiquidType = (ushort)LiquidID.Water;
                ctx.Chunk.SetTileWithoutDirty(localX, localY, tile);
            }

            // 原版在祭坛正下方一行写 226 当基座（三格都写，且清斜坡/半砖）。
            int pedestalY = anchorY + AltarHeight;
            if (pedestalY >= 0 && pedestalY < ctx.Geometry.Height)
            {
                TileSnapshot pedestal = ctx.Chunk[localX, pedestalY];
                pedestal.HasTile = true;
                pedestal.TileType = LihzahrdBrickTile;
                pedestal.FrameX = 0;
                pedestal.FrameY = 0;
                pedestal.Slope = 0;
                pedestal.HalfBlock = false;
                ctx.Chunk.SetTileWithoutDirty(localX, pedestalY, pedestal);
            }
        }
    }

    private const ushort StatueTile = TileID.Statues;
    private const ushort WorkBenchTile = TileID.WorkBenches;
    private const ushort TableTile = TileID.Tables;
    private const ushort ChairTile = TileID.Chairs;
    private const ushort PaintingTile = TileID.Painting3X3;

    /// <summary>原版三个系数：雕像 1.25、家具 1.35、画 1..3；除以约 2 个 chunk 的神庙宽度。</summary>
    private const int StatuesPerChunk = 2;
    private const int FurniturePerChunk = 2;
    private const int PaintingsPerChunk = 1;

    /// <summary>每件摆件的尝试次数：替代原版的 10000 次重试，取一个够小、可确定的值。</summary>
    private const int AttemptsPerItem = 24;

    /// <summary>从候选格向下找地面的上限：神庙房间高度 20..35，留两倍余量。</summary>
    private const int FloorSearchDepth = 90;

    private const int SaltStatue = 15401;
    private const int SaltFurniture = 15402;
    private const int SaltPainting = 15403;
    private const int SaltStyle = 15404;

    /// <summary>原版 num8 组：105 Statues，样式 43..45，落在房间地面上一格。</summary>
    private static void PlaceStatues(ChunkGenContext ctx, int width, int height)
    {
        for (int i = 0; i < StatuesPerChunk; i++)
        {
            if (!TryFindTempleFloor(ctx, SaltStatue, i, width, height, out int localX, out int localY))
            {
                continue;
            }

            int style = ctx.HashRange(ctx.ChunkStartX + i, SaltStyle, 43, 46);
            PlaceObject(ctx, localX, localY, StatueTile, style);
        }
    }

    /// <summary>原版 num13 组：家具三选一（工作台 10 / 桌子 9 / 椅子 12）。</summary>
    private static void PlaceFurniture(ChunkGenContext ctx, int width, int height)
    {
        for (int i = 0; i < FurniturePerChunk; i++)
        {
            if (!TryFindTempleFloor(ctx, SaltFurniture, i, width, height, out int localX, out int localY))
            {
                continue;
            }

            int pick = ctx.HashRange(ctx.ChunkStartX + i, SaltFurniture + 1, 0, 3);
            switch (pick)
            {
                case 0:
                    PlaceObject(ctx, localX, localY, WorkBenchTile, 10);
                    break;
                case 1:
                    PlaceObject(ctx, localX, localY, TableTile, 9);
                    break;
                default:
                    PlaceObject(ctx, localX, localY, ChairTile, 12);
                    break;
            }
        }
    }

    /// <summary>原版 num18 组：240 Painting3X3，样式 88，附近 4 格内不能已有 226 或别的画。</summary>
    private static void PlacePainting(ChunkGenContext ctx, int width, int height)
    {
        for (int i = 0; i < PaintingsPerChunk; i++)
        {
            if (!TryFindTempleFloor(ctx, SaltPainting, i, width, height, out int localX, out int localY))
            {
                continue;
            }

            if (HasNearbyPaintingOrBrick(ctx, localX, localY))
            {
                continue;
            }

            PlaceObject(ctx, localX, localY, PaintingTile, 88);
        }
    }

    /// <summary>
    /// 找一个"神庙内部的地面落点"：候选格必须是墙 87 且无图格，向下找到第一块实心后退一格。
    /// 读不到地面（越过 chunk 底）就放弃这次尝试——看不到地面就没法保证摆件贴地。
    /// </summary>
    private static bool TryFindTempleFloor(
        ChunkGenContext ctx,
        int salt,
        int index,
        int width,
        int height,
        out int localX,
        out int localY)
    {
        localX = 0;
        localY = 0;

        for (int attempt = 0; attempt < AttemptsPerItem; attempt++)
        {
            int saltAttempt = salt + attempt * 2;
            int candidateX = ctx.HashRange(ctx.ChunkStartX + index, saltAttempt, 0, width);
            int candidateY = ctx.HashRange(ctx.ChunkStartX + index, saltAttempt + 1, 0, height);

            TileSnapshot candidate = ctx.Chunk[candidateX, candidateY];
            if (candidate.HasTile || candidate.WallType != LihzahrdBrickWall)
            {
                continue;
            }

            int limit = Math.Min(height - 1, candidateY + FloorSearchDepth);
            for (int probeY = candidateY + 1; probeY <= limit; probeY++)
            {
                if (!ctx.Chunk[candidateX, probeY].HasTile)
                {
                    continue;
                }

                int placeY = probeY - 1;
                if (placeY < 0 || placeY >= height || ctx.Chunk[candidateX, placeY].HasTile)
                {
                    return false;
                }

                localX = candidateX;
                localY = placeY;
                return true;
            }
        }

        return false;
    }

    /// <summary>原版画作的重叠检查：7 格内已有画、或 4 格内已有丛林蜥蜴砖，就换点。</summary>
    private static bool HasNearbyPaintingOrBrick(ChunkGenContext ctx, int localX, int localY)
    {
        for (int dx = -4; dx <= 4; dx++)
        {
            for (int dy = -4; dy <= 4; dy++)
            {
                int x = localX + dx;
                int y = localY + dy;
                if (x < 0 || x >= ctx.Geometry.Width || y < 0 || y >= ctx.Geometry.Height)
                {
                    continue;
                }

                TileSnapshot tile = ctx.Chunk[x, y];
                if (!tile.HasTile)
                {
                    continue;
                }

                if (tile.TileType == PaintingTile)
                {
                    return true;
                }

                if (Math.Abs(dx) <= 4 && Math.Abs(dy) <= 4 && tile.TileType == LihzahrdBrickTile)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>写一个摆件格：只落单格 + style 进 frameY，多格拼接到运行时重算。</summary>
    private static void PlaceObject(ChunkGenContext ctx, int localX, int localY, ushort tileType, int style)
    {
        if (localX < 0 || localX >= ctx.Geometry.Width || localY < 0 || localY >= ctx.Geometry.Height)
        {
            return;
        }

        TileSnapshot tile = ctx.Chunk[localX, localY];
        if (tile.HasTile)
        {
            return;
        }

        tile.HasTile = true;
        tile.TileType = tileType;
        tile.FrameX = 0;
        tile.FrameY = (short)(style * 18);
        tile.Slope = 0;
        tile.HalfBlock = false;
        tile.LiquidAmount = 0;
        tile.LiquidType = (ushort)LiquidID.Water;
        ctx.Chunk.SetTileWithoutDirty(localX, localY, tile);
    }
}
