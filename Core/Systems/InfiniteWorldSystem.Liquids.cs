using System;
using System.Collections.Generic;
using System.IO;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private const string ActiveLiquidsKey = "activeLiquidTypes";
	private const string CellsKey = "cells";
	private const string WideCellsKey = "wideCells";
	private const string TypeHighKey = "typeHigh";
	private const int LiquidSpreadRadius = 3;
	// 只索引原版存不下的格子，不缓存液体真值。随投影和脏区捕获更新，离窗即丢弃。
	private readonly Dictionary<ChunkCoord, List<ushort>> _activeLiquidOffsets = new();

	private void SaveActiveLiquidTypes(TagCompound tag)
	{
		ActiveWindow window = _window!;
		List<TagCompound> groups = new(_activeLiquidOffsets.Count);
		foreach ((ChunkCoord coord, List<ushort> offsets) in _activeLiquidOffsets)
		{
			long startX = _geometry.GetChunkStartX(coord);
			int startY = _geometry.GetChunkStartY(coord);
			if (!window.ContainsGlobal(startX, startY)) continue;
			int[] cells = new int[offsets.Count];
			byte[]? typeHigh = null;
			int count = 0;
			foreach (ushort offset in offsets)
			{
				int x = window.ToLocalX(startX + offset / _geometry.Height);
				Tile tile = Main.tile[x, startY + offset % _geometry.Height];
				int type = tile.LiquidType;
				if (type == LiquidID.Water || type <= LiquidID.Shimmer && tile.LiquidAmount != 0) continue;
				// 偏移、ID 低字节、液量仍占 16、8、8 位。只有宽 ID 区块需要额外平面。
				if (type > byte.MaxValue)
					(typeHigh ??= new byte[offsets.Count])[count] = checked((byte)(type >> 8));
				cells[count++] = offset << 16 | (type & byte.MaxValue) << 8 | tile.LiquidAmount;
			}
			if (count == 0) continue;
			if (count != cells.Length) Array.Resize(ref cells, count);
			// 宽记录使用独立键，避免旧读取器把低字节误当成完整 ID。
			TagCompound group = new() { ["x"] = coord.X, ["y"] = coord.Y };
			if (typeHigh == null)
				group[CellsKey] = cells;
			else
			{
				if (count != typeHigh.Length) Array.Resize(ref typeHigh, count);
				group[WideCellsKey] = cells;
				group[TypeHighKey] = typeHigh;
			}
			groups.Add(group);
		}
		if (groups.Count != 0) tag[ActiveLiquidsKey] = groups;
	}

	private void RestoreActiveLiquidTypes(TagCompound tag)
	{
		ActiveWindow window = _window!;
		_activeLiquidOffsets.Clear();
		IList<TagCompound> groups = tag.ContainsKey(ActiveLiquidsKey) ? tag.GetList<TagCompound>(ActiveLiquidsKey) : Array.Empty<TagCompound>();
		foreach (TagCompound group in groups)
		{
			bool wide = group.ContainsKey(WideCellsKey);
			if (!group.ContainsKey("x") || !group.ContainsKey("y") || group.ContainsKey(CellsKey) == wide || group.ContainsKey(TypeHighKey) != wide)
				throw new InvalidDataException("Incomplete active liquid record.");
			ChunkCoord coord = new(group.GetLong("x"), group.GetInt("y"));
			long startX = _geometry.GetChunkStartX(coord);
			int startY = _geometry.GetChunkStartY(coord);
			int[] cells = group.GetIntArray(wide ? WideCellsKey : CellsKey);
			byte[]? typeHigh = wide ? group.GetByteArray(TypeHighKey) : null;
			if (typeHigh != null && typeHigh.Length != cells.Length)
				throw new InvalidDataException($"Invalid liquid ID plane length at {coord}.");
			if (!window.ContainsGlobal(startX, startY) || _geometry.GetChunkCoord(startX, startY) != coord ||
				cells.Length == 0 || cells.Length > _geometry.Width * _geometry.Height || _activeLiquidOffsets.ContainsKey(coord))
				throw new InvalidDataException($"Invalid active liquid group at {coord}.");
			List<ushort> offsets = new(cells.Length);
			int previous = -1;
			for (int i = 0; i < cells.Length; i++)
			{
				int cell = cells[i];
				int offset = cell >>> 16;
				int type = (cell >> 8 & byte.MaxValue) | (typeHigh?[i] ?? 0) << 8;
				byte amount = (byte)cell;
				int y = startY + offset % _geometry.Height;
				if (offset <= previous || offset >= _geometry.Width * _geometry.Height || y >= window.Height ||
					type == LiquidID.Water || type > TileSnapshotAdapter.MaxLiquidType || type <= LiquidID.Shimmer && amount != 0)
					throw new InvalidDataException($"Invalid active liquid cell in {coord} at offset {offset}.");
				Tile tile = Main.tile[window.ToLocalX(startX + offset / _geometry.Height), y];
				tile.LiquidType = type;
				tile.LiquidAmount = amount;
				offsets.Add((ushort)offset);
				previous = offset;
			}
			_activeLiquidOffsets.Add(coord, offsets);
		}
	}
}
