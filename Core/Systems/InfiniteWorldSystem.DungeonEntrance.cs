using System.Collections.Generic;
using Terraria;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private const string DungeonEntrancesKey = "dungeonEntrances";
	private DungeonEntranceIndex? _dungeonEntrances;
	private void ReadDungeonEntrances(TagCompound tag)
	{
		_dungeonEntrances = new(Main.maxTilesX, Main.maxTilesY);
		_visitedDungeonEntrances.Clear();
		if (tag.ContainsKey(DungeonEntrancesKey))
		{
			foreach (TagCompound entry in tag.GetList<TagCompound>(DungeonEntrancesKey))
			{
				GlobalTilePosition position = new(entry.GetLong("x"), entry.GetInt("y"));
				if (!entry.ContainsKey("x") || !entry.ContainsKey("y") || !_dungeonEntrances.Restore(position))
					Mod.Logger.Warn($"Ignoring invalid or conflicting dungeon entrance {position}.");
				else if (entry.GetBool("visited"))
					_visitedDungeonEntrances.Add(position);
			}
		}
	}

	private int CollectVisibleDungeonEntrances(List<GlobalTilePosition> visible)
	{
		visible.Clear();
		if (_window is ActiveWindow window && _dungeonEntrances != null && !UsesRemoteWindowState)
		{
			long? previousRegion = null;
			foreach (long? column in window.Columns)
			{
				if (!column.HasValue) continue;
				ChunkCoord top = new(column.Value, 0);
				long columnStart = _geometry.GetChunkStartX(top);
				long region = ChunkGeometry.FloorDiv(columnStart, window.Width);
				if (region == previousRegion) continue;
				previousRegion = region;
				if (_dungeonEntrances.TryGet(columnStart, out GlobalTilePosition known))
				{
					if (window.ContainsGlobal(known.X, known.Y) && !visible.Contains(known) && IsChunkGenerated(_geometry.GetChunkCoord(known.X, known.Y)))
						visible.Add(known);
				}
			}
		}
		return visible.Count;
	}
}
