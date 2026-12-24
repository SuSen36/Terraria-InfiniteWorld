#nullable enable
using System.Collections.Generic;
using System.IO;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Compat;

// 已揭示的单点与生成时的候选是两种状态。离窗只撤销投影，不撤销发现。
internal enum GlobeKind : byte
{
	Aether, Temple, Dungeon, Pyramid, House, Lake, Marble, Granite,
	RevealedMarble, RevealedGranite, Bulb, Sword, Count
}

internal sealed class GlobeIndex
{
	private const string SaveKey = "improveGameGlobes";
	internal const int AetherOffset = 8;
	private const int IslandOffset = 6;
	private const int PyramidOffset = 50;
	private readonly record struct Mark(GlobeKind Kind, long X, int Y);
	private readonly Dictionary<long, HashSet<Mark>> _columns = new();
	private readonly ChunkGeometry _geometry = new();

	// 只索引活动图格，不把可破坏的候选当作已揭示标记写入存档。
	internal readonly HashSet<GlobalTilePosition> Objects = new();
	internal readonly HashSet<GlobalTilePosition> ShimmerSamples = new();
	internal const int SampleStep = 8;
	private const int FrameStep = 18;
	private const int SwordFrame = 918;

	internal static bool IsCandidate(in TileSnapshot tile) =>
		tile.HasTile && tile.TileType is TileID.PlanteraBulb or TileID.LargePiles2 ||
		tile.LiquidAmount != 0 && tile.LiquidType == LiquidID.Shimmer;

	internal static GlobeKind ObjectKind(Tile tile)
	{
		GlobeKind kind = GlobeKind.Count;
		if (tile.HasTile && tile.TileType == TileID.PlanteraBulb && tile.TileFrameX == FrameStep && tile.TileFrameY == FrameStep)
			kind = GlobeKind.Bulb;
		else if (tile.HasTile && tile.TileType == TileID.LargePiles2 && tile.TileFrameX == SwordFrame && tile.TileFrameY == 0)
			kind = GlobeKind.Sword;
		return kind;
	}

	internal void Observe(GlobalTilePosition position, Tile tile)
	{
		if (ObjectKind(tile) != GlobeKind.Count)
			Objects.Add(position);
		// 水平稀疏取样，旧档即使没有结构记录也不必在投掷时搜图。
		if (tile.LiquidAmount != 0 && tile.LiquidType == LiquidID.Shimmer && position.X % SampleStep == 0 && position.Y > 0)
			ShimmerSamples.Add(position);
	}

	private void Add(Mark mark)
	{
		long column = _geometry.GetChunkCoord(mark.X, mark.Y).X;
		if (!_columns.TryGetValue(column, out HashSet<Mark>? marks))
		{
			marks = new();
			_columns.Add(column, marks);
		}
		marks.Add(mark);
	}

	internal void Record(ChunkData chunk)
	{
		foreach (StructureOrigin origin in chunk.StructureOrigins)
		{
			(GlobeKind kind, int offset) = origin.Type switch
			{
				StructureType.Shimmer => (GlobeKind.Aether, -AetherOffset),
				StructureType.JungleTemple => (GlobeKind.Temple, 0),
				StructureType.Pyramid => (GlobeKind.Pyramid, PyramidOffset),
				StructureType.FloatingIsland => (origin.IsSkyLake ? GlobeKind.Lake : GlobeKind.House, -IslandOffset),
				StructureType.MarbleCave => (GlobeKind.Marble, 0),
				StructureType.GraniteCave => (GlobeKind.Granite, 0),
				_ => (GlobeKind.Count, 0)
			};
			if (kind != GlobeKind.Count) Add(new Mark(kind, origin.OriginX, origin.OriginY + offset));
		}
	}

	internal void Capture(ActiveWindow window, List<Point16>[] projected)
	{
		// 花苞、剑冢可能被破坏，只以当前列中 ImproveGame 校验后的列表为准。
		foreach (long? column in window.Columns)
		{
			if (column.HasValue && _columns.TryGetValue(column.Value, out HashSet<Mark>? marks))
				marks.RemoveWhere(static mark => mark.Kind >= GlobeKind.RevealedMarble);
		}
		for (GlobeKind kind = GlobeKind.RevealedMarble; kind < GlobeKind.Count; kind++)
			Import(window, (kind, projected[(int)kind]));
	}

	internal void Import(ActiveWindow window, (GlobeKind Kind, List<Point16> Points) source)
	{
		foreach (Point16 point in source.Points)
		{
			if (point.Y <= 0 || !window.ContainsLocal(point.X, point.Y)) continue;
			long x = window.ToGlobalX(point.X);
			Add(new Mark(source.Kind, x, point.Y));
		}
	}

	internal void Project(ActiveWindow window, List<Point16>[] projected)
	{
		Objects.RemoveWhere(p => !window.ContainsGlobal(p.X, p.Y));
		ShimmerSamples.RemoveWhere(p => !window.ContainsGlobal(p.X, p.Y));
		foreach (List<Point16> points in projected) points.Clear();
		foreach (long? column in window.Columns)
		{
			if (!column.HasValue || !_columns.TryGetValue(column.Value, out HashSet<Mark>? marks)) continue;
			foreach (Mark mark in marks)
			{
				if (mark.Y <= 0 || !window.ContainsGlobal(mark.X, mark.Y)) continue;
				projected[(int)mark.Kind].Add(new Point16(window.ToLocalX(mark.X), mark.Y));
			}
		}
	}

	internal bool Read(TagCompound tag, int height)
	{
		bool present = tag.ContainsKey(SaveKey);
		if (present)
		{
			foreach (TagCompound entry in tag.GetList<TagCompound>(SaveKey))
			{
				if (!entry.TryGet("kind", out byte kind) || kind >= (byte)GlobeKind.Count || !entry.TryGet("x", out long x) ||
					!entry.TryGet("y", out int y) || y <= 0 || y >= height)
					throw new InvalidDataException("Invalid ImproveGame globe location.");
				Add(new Mark((GlobeKind)kind, x, y));
			}
		}
		return present;
	}

	internal void Write(TagCompound tag)
	{
		List<TagCompound> entries = new();
		foreach (HashSet<Mark> marks in _columns.Values)
		{
			foreach (Mark mark in marks)
				entries.Add(new TagCompound { ["kind"] = (byte)mark.Kind, ["x"] = mark.X, ["y"] = mark.Y });
		}
		tag[SaveKey] = entries;
	}
}
