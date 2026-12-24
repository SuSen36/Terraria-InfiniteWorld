using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.GameContent.Tile_Entities;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Default;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Compat;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>NPC 持久化唯一键，用于识别跨 chunk 移动的城镇 NPC。</summary>
internal readonly record struct NpcPersistenceKey(string Mod, string Name, int NetId, long GlobalTileX, int TileY);

/// <summary>
/// 原版持久化适配器。在 chunk 加载/卸载时，在原版数据结构（Main.chest、
/// Main.sign、TileEntity 等）和 chunk 持久化列表之间进行双向同步。
/// </summary>
internal static class VanillaPersistenceAdapter
{
	private const int LiquidUpdatePadding = 5;
	private const BindingFlags WiringFields = BindingFlags.NonPublic | BindingFlags.Static;
	private static readonly FieldInfo? MechanismCount = typeof(Wiring).GetField("_numMechs", WiringFields);
	private static readonly FieldInfo? MechanismX = typeof(Wiring).GetField("_mechX", WiringFields);
	private static readonly FieldInfo? MechanismY = typeof(Wiring).GetField("_mechY", WiringFields);
	private static readonly FieldInfo? MechanismTime = typeof(Wiring).GetField("_mechTime", WiringFields);
	internal static readonly Dictionary<GlobalTilePosition, int> SuspendedMechanisms = new();
	// 只记录有待交给脏块跟踪器的快照归属，不依赖会被复用的 NPC 槽位。
	internal static readonly HashSet<ChunkCoord> NpcSnapshotOwners = new();
	private static readonly Dictionary<ushort, string> UnloadedTilePlaceholderFullNames = new();
	private static HashSet<int>? RoomNeedTileIds;
	private static string? UnloadedWallFullName;
	private const ushort MissingModSentinel = ushort.MaxValue;
	private static BlockLookup<ModTile>? _tileLookup;
	private static BlockLookup<ModWall>? _wallLookup;

	internal static void ResetWorldState()
	{
		SuspendedMechanisms.Clear();
		lock (NpcSnapshotOwners)
			NpcSnapshotOwners.Clear();
		_tileLookup = null;
		_wallLookup = null;
		UnloadedTilePlaceholderFullNames.Clear();
		UnloadedWallFullName = null;
		RoomNeedTileIds = null;
	}

	public static void Capture(ChunkData chunk, ChunkGeometry geometry, ActiveWindow window)
	{
		List<StoredLiquid> deferredLiquids = GetDeferredLiquidUpdates(chunk.Liquids);
		chunk.Chests.Clear();
		chunk.Signs.Clear();
		chunk.TileEntities.Clear();
		chunk.PressurePlates.Clear();
		chunk.Npcs.Clear();
		chunk.ModContainers.Clear();
		chunk.Liquids.Clear();
		chunk.LiquidBuffers.Clear();

		long chunkLeft = geometry.GetChunkStartX(chunk.Coord);
		long chunkRight = chunkLeft + geometry.Width - 1L;
		int chunkTop = geometry.GetChunkStartY(chunk.Coord);
		int chunkBottom = chunkTop + geometry.Height - 1;
		CaptureChests(chunk, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		CaptureSigns(chunk, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		CaptureTileEntities(chunk, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		CapturePressurePlates(chunk, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		CaptureNpcs(chunk, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		CaptureModTiles(chunk, window);
		CaptureModContainers(chunk, geometry, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		CaptureLiquids(chunk, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		foreach (StoredLiquid deferredLiquid in deferredLiquids)
		{
			if (!ContainsLiquidUpdate(chunk.Liquids, deferredLiquid.GlobalX, deferredLiquid.Y))
			{
				chunk.Liquids.Add(deferredLiquid);
			}
		}
		CaptureLiquidBuffers(chunk, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
	}

	public static void ClearLocalRange(ChunkData chunk, ChunkGeometry geometry, ActiveWindow window, IReadOnlySet<NpcPersistenceKey>? carriedNpcs = null)
	{
		long chunkLeft = geometry.GetChunkStartX(chunk.Coord);
		long chunkRight = chunkLeft + geometry.Width - 1L;
		int chunkTop = geometry.GetChunkStartY(chunk.Coord);
		int chunkBottom = chunkTop + geometry.Height - 1;
		ClearChests(window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		ClearSigns(window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		ClearTileEntities(window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		ClearPressurePlates(window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		ClearNpcs(window, chunkLeft, chunkRight, chunkTop, chunkBottom, carriedNpcs);
		ClearModTiles(chunk, geometry, window, chunkLeft, chunkRight);
		ClearLiquids(window, chunkLeft, chunkRight, chunkTop, chunkBottom);
		ClearLiquidBuffers(window, chunkLeft, chunkRight, chunkTop, chunkBottom);
	}

	public static void Restore(ChunkData chunk, ActiveWindow window, IReadOnlySet<NpcPersistenceKey>? carriedNpcs = null)
	{
		// 实体 LoadData 可能按坐标查询图格，不能让它看到上一次注册表的数字 ID。
		if (chunk.ModTiles.Count != 0) RestoreModTiles(chunk, window);
		RestoreChests(chunk.Chests, window);
		RestoreSigns(chunk, window);
		RestoreTileEntities(chunk, window);
		RestorePressurePlates(chunk, window);
		RestoreNpcs(chunk, window, carriedNpcs);
		RestoreModContainers(chunk, window);
		RestoreLiquids(chunk, window);
		RestoreLiquidBuffers(chunk, window);
	}

	// 分块投影后，还原同一区域内 KillTile 的入队时序。只移动波形产生的队列槽。
	internal sealed class InitialWaveQueueOrder(ActiveWindow window, int regionWidth)
	{
		private readonly Dictionary<(int X, int Y), (long Region, int Order)> _positions = new();

		internal void Include(ChunkData chunk)
		{
			foreach (StoredLiquid liquid in chunk.Liquids)
			{
				if (liquid.InitialWaveOrder is int order && window.ContainsGlobal(liquid.GlobalX, liquid.Y))
					_positions[(window.ToLocalX(liquid.GlobalX), liquid.Y)] = (ChunkGeometry.FloorDiv(liquid.GlobalX, regionWidth), order);
			}
			foreach (StoredLiquidBuffer liquid in chunk.LiquidBuffers)
			{
				if (liquid.InitialWaveOrder is int order && window.ContainsGlobal(liquid.GlobalX, liquid.Y))
					_positions[(window.ToLocalX(liquid.GlobalX), liquid.Y)] = (ChunkGeometry.FloorDiv(liquid.GlobalX, regionWidth), order);
			}
		}

		internal void Apply()
		{
			if (_positions.Count > 0)
			{
				Reorder(Main.liquid, Liquid.numLiquid, item => (item.x, item.y));
				Reorder(Main.liquidBuffer, LiquidBuffer.numLiquidBuffer, item => (item.x, item.y));
			}

			void Reorder<T>(T[] queue, int count, Func<T, (int, int)> position)
			{
				List<int> slots = new();
				List<((long Region, int Order) Key, T Item)> entries = new();
				for (int i = 0; i < count; i++)
				{
					if (!_positions.TryGetValue(position(queue[i]), out (long, int) key)) continue;
					slots.Add(i);
					entries.Add((key, queue[i]));
				}
				// 不同裁片允许相同的局部序号，不能用投影先后决定平局。
				entries.Sort((left, right) =>
				{
					int comparison = left.Key.CompareTo(right.Key);
					if (comparison == 0)
					{
						(int x, int y) = position(left.Item);
						(int otherX, int otherY) = position(right.Item);
						comparison = (window.ToGlobalX(x), y).CompareTo((window.ToGlobalX(otherX), otherY));
					}
					return comparison;
				});
				for (int i = 0; i < slots.Count; i++) queue[slots[i]] = entries[i].Item;
			}
		}
	}

	private static void RemapMechanisms(ActiveWindow previous, ActiveWindow next)
	{
		// Wiring.Initialize 会重建数组。原版没有公开枚举或移除倒计时的接口。
		if (MechanismCount?.GetValue(null) is not int count || MechanismX?.GetValue(null) is not int[] xs ||
			MechanismY?.GetValue(null) is not int[] ys || MechanismTime?.GetValue(null) is not int[] times ||
			(uint)count >= xs.Length || xs.Length != ys.Length || xs.Length != times.Length)
			throw new InvalidOperationException("Unsupported Terraria Wiring mechanism queue.");

		int retained = 0;
		for (int i = 0; i < count; i++)
		{
			if (!previous.ContainsLocal(xs[i], ys[i]))
				continue;
			GlobalTilePosition position = new(previous.ToGlobalX(xs[i]), ys[i]);
			if (!next.ContainsGlobal(position.X, position.Y))
			{
				SuspendedMechanisms[position] = times[i];
				continue;
			}
			xs[retained] = next.ToLocalX(position.X);
			ys[retained] = position.Y;
			times[retained++] = times[i];
		}
		MechanismCount.SetValue(null, retained);

		// 原版给 UpdateMech 的移位留一个尾槽。满队列暂缓恢复，避免覆盖其他段的定时器。
		foreach ((GlobalTilePosition position, int ticks) in SuspendedMechanisms)
		{
			if (retained >= xs.Length - 1)
				break;
			if (!next.ContainsGlobal(position.X, position.Y))
				continue;
			if (Wiring.CheckMech(next.ToLocalX(position.X), position.Y, ticks))
				retained++;
			SuspendedMechanisms.Remove(position);
		}
	}

	internal static void RemapWindowObjects(ActiveWindow previous, ActiveWindow next)
	{
		int ProjectX(int x)
		{
			int projected = -1;
			if (previous.ContainsLocal(x, 0))
			{
				long global = previous.ToGlobalX(x);
				if (next.ContainsGlobal(global, 0))
					projected = next.ToLocalX(global);
			}
			return projected;
		}

		if (Main.netMode != NetmodeID.MultiplayerClient)
			RemapMechanisms(previous, next);

		for (int i = 0; i < Main.chest.Length; i++)
		{
			Chest chest = Main.chest[i];
			if (chest == null)
				continue;
			int x = ProjectX(chest.x);
			if (x < 0)
				Main.chest[i] = null;
			else
				chest.x = x;
		}

		for (int i = 0; i < Main.sign.Length; i++)
		{
			Sign sign = Main.sign[i];
			if (sign == null)
				continue;
			int x = ProjectX(sign.x);
			if (x < 0)
				Main.sign[i] = null;
			else
				sign.x = x;
		}

		lock (TileEntity.EntityCreationLock)
		{
			List<int> removed = new();
			MagicStorageCompat.Instance?.BeforeMove(previous, next);
			TileEntity.ByPosition.Clear();
			foreach (TileEntity entity in TileEntity.ByID.Values)
			{
				int x = ProjectX(entity.Position.X);
				if (x < 0)
					removed.Add(entity.ID);
				else
				{
					entity.Position = new Point16(x, entity.Position.Y);
					TileEntity.ByPosition.Add(entity.Position, entity);
					MagicStorageCompat.Instance?.Remap(entity, (previous, next));
				}
			}
			foreach (int id in removed)
				TileEntity.ByID.Remove(id);
		}

		lock (PressurePlateHelper.EntityCreationLock)
		{
			Dictionary<Point, bool[]> plates = PressurePlateHelper.PressurePlatesPressed;
			List<KeyValuePair<Point, bool[]>> previousPlates = new(plates);
			plates.Clear();
			foreach (KeyValuePair<Point, bool[]> plate in previousPlates)
			{
				int x = ProjectX(plate.Key.X);
				if (x >= 0)
					plates.Add(new Point(x, plate.Key.Y), plate.Value);
			}
		}

		// 先移除离开列的队列槽，再随 TileData 搬运保留列的 CheckingLiquid 标志。
		for (int i = Liquid.numLiquid - 1; i >= 0; i--)
		{
			Liquid liquid = Main.liquid[i];
			if (liquid == null || ProjectX(liquid.x) < 0)
				RemoveLiquidAt(i);
		}
		for (int i = 0; i < Liquid.numLiquid; i++)
			Main.liquid[i].x = ProjectX(Main.liquid[i].x);

		for (int i = LiquidBuffer.numLiquidBuffer - 1; i >= 0; i--)
		{
			LiquidBuffer liquid = Main.liquidBuffer[i];
			if (liquid == null || ProjectX(liquid.x) < 0)
				RemoveLiquidBufferAt(i);
		}
		for (int i = 0; i < LiquidBuffer.numLiquidBuffer; i++)
			Main.liquidBuffer[i].x = ProjectX(Main.liquidBuffer[i].x);
	}

	public static void RemoveUnsafeLiquidUpdates(ActiveWindow? window)
	{
		for (int i = Liquid.numLiquid - 1; i >= 0; i--)
		{
			Liquid liquid = Main.liquid[i];
			if (liquid == null || !IsSafeLiquidUpdateLocation(liquid.x, liquid.y) || window?.ContainsLocal(liquid.x, liquid.y) == false)
			{
				RemoveLiquidAt(i);
			}
		}

		for (int i = LiquidBuffer.numLiquidBuffer - 1; i >= 0; i--)
		{
			LiquidBuffer liquidBuffer = Main.liquidBuffer[i];
			if (liquidBuffer == null || !IsSafeLiquidUpdateLocation(liquidBuffer.x, liquidBuffer.y) || window?.ContainsLocal(liquidBuffer.x, liquidBuffer.y) == false)
			{
				RemoveLiquidBufferAt(i);
			}
		}
	}

	public static HashSet<NpcPersistenceKey> CaptureActiveNpcKeys(ActiveWindow window)
	{
		HashSet<NpcPersistenceKey> keys = new();
		for (int i = 0; i < Main.npc.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || !NPCLoader.SavesAndLoads(npc))
			{
				continue;
			}

			int tileX = (int)(npc.position.X / 16f);
			int tileY = (int)(npc.position.Y / 16f);
			if (!window.ContainsLocal(tileX, tileY))
			{
				continue;
			}

			keys.Add(CreateNpcKey(npc, window.ToGlobalX(tileX), tileY));
		}

		return keys;
	}

	private static void CaptureChests(ChunkData chunk, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = 0; i < Main.chest.Length; i++)
		{
			Chest chest = Main.chest[i];
			if (chest == null || !window.ContainsLocal(chest.x, chest.y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(chest.x);
			if (!IsWithinChunkBounds(globalX, chest.y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				continue;
			}

			chunk.Chests.Add(new StoredChest
			{
				GlobalX = globalX,
				Y = chest.y,
				Name = chest.name ?? string.Empty,
				Items = CaptureItems(chest.item)
			});
		}
	}

	private static void CaptureSigns(ChunkData chunk, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = 0; i < Main.sign.Length; i++)
		{
			Sign sign = Main.sign[i];
			if (sign == null || sign.text == null || !window.ContainsLocal(sign.x, sign.y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(sign.x);
			if (!IsWithinChunkBounds(globalX, sign.y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				continue;
			}

			chunk.Signs.Add(new StoredSign
			{
				GlobalX = globalX,
				Y = sign.y,
				Text = sign.text
			});
		}
	}

	private static void CaptureTileEntities(ChunkData chunk, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		lock (TileEntity.EntityCreationLock)
		{
			foreach (TileEntity tileEntity in TileEntity.ByID.Values)
			{
				if (!window.ContainsLocal(tileEntity.Position.X, tileEntity.Position.Y))
				{
					continue;
				}

				long globalX = window.ToGlobalX(tileEntity.Position.X);
				if (!IsWithinChunkBounds(globalX, tileEntity.Position.Y, chunkLeft, chunkRight, chunkTop, chunkBottom))
				{
					continue;
				}

				TagCompound tag = SaveTileEntity(tileEntity);
				MagicStorageCompat.Instance?.SaveEntity(tileEntity, (tag, window));
				chunk.TileEntities.Add(new StoredTileData(globalX, tileEntity.Position.Y, tag));
			}
		}
	}

	private static void CapturePressurePlates(ChunkData chunk, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		lock (PressurePlateHelper.EntityCreationLock)
		{
			foreach (Point point in PressurePlateHelper.PressurePlatesPressed.Keys)
			{
				if (!window.ContainsLocal(point.X, point.Y))
				{
					continue;
				}

				long globalX = window.ToGlobalX(point.X);
				if (!IsWithinChunkBounds(globalX, point.Y, chunkLeft, chunkRight, chunkTop, chunkBottom))
				{
					continue;
				}

				chunk.PressurePlates.Add(new GlobalTilePosition(globalX, point.Y));
			}
		}
	}

	private static void CaptureNpcs(ChunkData chunk, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = 0; i < Main.npc.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || !NPCLoader.SavesAndLoads(npc))
			{
				continue;
			}

			int tileX = (int)(npc.position.X / 16f);
			int tileY = (int)(npc.position.Y / 16f);
			if (!window.ContainsLocal(tileX, tileY))
			{
				continue;
			}

			long globalX = window.ToGlobalX(tileX);
			if (!IsWithinChunkBounds(globalX, tileY, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				continue;
			}

			chunk.Npcs.Add(SaveNpc(npc, window));
		}

		if (chunk.Npcs.Count != 0)
		{
			lock (NpcSnapshotOwners)
				NpcSnapshotOwners.Add(chunk.Coord);
		}
	}

	private static void CaptureModTiles(ChunkData chunk, ActiveWindow window)
	{
		// 图格已由 Capture 写入快照。只在旧前缀中查占位身份，追加完成后一次移除前缀。
		int previousCount = chunk.ModTiles.Count;
		int cursor = 0;
		long left = chunk.Coord.X * chunk.Width;
		int top = chunk.Coord.Y * chunk.Height;
		for (int x = 0; x < chunk.Width; x++)
		{
			long globalX = left + x;
			for (int y = 0; y < chunk.Height; y++)
			{
				TileSnapshot tile = chunk[x, y];
				if ((!tile.HasTile || tile.TileType < TileID.Count) && tile.WallType < WallID.Count) continue;
				int localY = top + y;
				if (!window.ContainsGlobal(globalX, localY)) continue;
				TagCompound? previous = null;
				while (cursor < previousCount)
				{
					StoredTileData entry = chunk.ModTiles[cursor];
					if (entry.GlobalX > globalX || entry.GlobalX == globalX && entry.Y > localY) break;
					cursor++;
					if (entry.GlobalX == globalX && entry.Y == localY) previous = entry.Tag;
				}
				TagCompound tag = SaveModTile(tile, previous);
				chunk.ModTiles.Add(new StoredTileData(globalX, localY, tag));
			}
		}
		chunk.ModTiles.RemoveRange(0, previousCount);
	}

	private static void CaptureModContainers(ChunkData chunk, ChunkGeometry geometry, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		CaptureMannequinEquipment(chunk, geometry, window, chunkLeft, chunkRight);
		CaptureItemFrames(chunk, window, chunkLeft, chunkRight, chunkTop, chunkBottom);
	}

	private static void CaptureMannequinEquipment(ChunkData chunk, ChunkGeometry geometry, ActiveWindow window, long chunkLeft, long chunkRight)
	{
		int left = window.ToLocalX(chunkLeft);
		int right = window.ToLocalX(chunkRight);
		for (int x = left; x <= right; x++)
		{
			if (x < 0 || x >= Main.maxTilesX)
			{
				continue;
			}

			long globalX = window.ToGlobalX(x);
			for (int y = 0; y < geometry.Height; y++)
			{
				int localY = geometry.GetChunkStartY(chunk.Coord) + y;
				if (!window.ContainsLocal(x, localY))
				{
					continue;
				}

				TagCompound tag = SaveMannequinEquipment(Main.tile[x, localY], globalX, localY);
				if (tag.Count == 0)
				{
					continue;
				}

				chunk.ModContainers.Add(new StoredTileData(globalX, localY, tag));
			}
		}
	}

	private static void CaptureItemFrames(ChunkData chunk, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		foreach (TileEntity tileEntity in TileEntity.ByID.Values)
		{
			if (tileEntity is not TEItemFrame itemFrame || !window.ContainsLocal(itemFrame.Position.X, itemFrame.Position.Y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(itemFrame.Position.X);
			if (!IsWithinChunkBounds(globalX, itemFrame.Position.Y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				continue;
			}

			TagCompound itemTag = ItemIO.Save(itemFrame.item);
			if (itemTag.Count == 0)
			{
				continue;
			}

			TagCompound tag = new()
			{
				["kind"] = "itemFrame",
				["item"] = itemTag
			};
			chunk.ModContainers.Add(new StoredTileData(globalX, itemFrame.Position.Y, tag));
		}
	}

	private static void CaptureLiquids(ChunkData chunk, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = 0; i < Liquid.numLiquid; i++)
		{
			Liquid liquid = Main.liquid[i];
			if (liquid == null || !window.ContainsLocal(liquid.x, liquid.y) || !IsSafeLiquidUpdateLocation(liquid.x, liquid.y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(liquid.x);
			if (!IsWithinChunkBounds(globalX, liquid.y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				continue;
			}

			chunk.Liquids.Add(new StoredLiquid
			{
				GlobalX = globalX,
				Y = liquid.y,
				Kill = liquid.kill,
				Delay = liquid.delay,
				Deferred = false
			});
		}
	}

	private static void CaptureLiquidBuffers(ChunkData chunk, ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = 0; i < LiquidBuffer.numLiquidBuffer; i++)
		{
			LiquidBuffer liquidBuffer = Main.liquidBuffer[i];
			if (liquidBuffer == null || !window.ContainsLocal(liquidBuffer.x, liquidBuffer.y) || !IsSafeLiquidUpdateLocation(liquidBuffer.x, liquidBuffer.y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(liquidBuffer.x);
			if (!IsWithinChunkBounds(globalX, liquidBuffer.y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				continue;
			}

			chunk.LiquidBuffers.Add(new StoredLiquidBuffer
			{
				GlobalX = globalX,
				Y = liquidBuffer.y
			});
		}
	}

	private static bool ContainsLiquidUpdate(List<StoredLiquid> liquids, long globalX, int y)
	{
		foreach (StoredLiquid liquid in liquids)
		{
			if (liquid.GlobalX == globalX && liquid.Y == y)
			{
				return true;
			}
		}

		return false;
	}

	private static List<StoredLiquid> GetDeferredLiquidUpdates(List<StoredLiquid> liquids)
	{
		List<StoredLiquid> deferredLiquids = new();
		foreach (StoredLiquid liquid in liquids)
		{
			if (liquid.Deferred)
			{
				deferredLiquids.Add(liquid);
			}
		}

		return deferredLiquids;
	}

	private static TagCompound?[] CaptureItems(Item[] items)
	{
		int count = Math.Min(items.Length, Chest.maxItems);
		while (count > 0 && (items[count - 1] == null || items[count - 1].IsAir)) count--;
		TagCompound?[] slots = count == 0 ? Array.Empty<TagCompound?>() : new TagCompound?[count];
		for (int i = 0; i < count; i++)
		{
			Item item = items[i];
			if (item == null || item.IsAir) continue;
			slots[i] = ItemIO.Save(item);
		}
		return slots;
	}

	private static TagCompound SaveTileEntity(TileEntity tileEntity)
	{
		TagCompound tag = new()
		{
			["mod"] = "Terraria",
			["name"] = tileEntity.GetType().Name
		};

		if (tileEntity is ModTileEntity modTileEntity)
		{
			tag["mod"] = modTileEntity.Mod.Name;
			tag["name"] = modTileEntity.Name;
		}
		else
		{
			tag["type"] = tileEntity.type;
			tag["binary"] = CaptureTileEntityBinary(tileEntity);
		}

		TagCompound data = new();
		tileEntity.SaveData(data);
		if (data.Count != 0)
		{
			tag["data"] = data;
		}

		return tag;
	}

	private static TagCompound SaveNpc(NPC npc, ActiveWindow window)
	{
		TagCompound tag = new()
		{
			["mod"] = "Terraria",
			["name"] = NPCID.Search.GetName(npc.type),
			["globalTileX"] = window.ToGlobalX((int)(npc.position.X / 16f)),
			["tileY"] = (int)(npc.position.Y / 16f),
			["offsetX"] = npc.position.X - (float)((int)(npc.position.X / 16f) * 16),
			["offsetY"] = npc.position.Y - (float)((int)(npc.position.Y / 16f) * 16)
		};

		if (npc.ModNPC != null)
		{
			tag["mod"] = npc.ModNPC.Mod.Name;
			tag["name"] = npc.ModNPC.Name;
			TagCompound data = new();
			npc.ModNPC.SaveData(data);
			if (data.Count != 0)
			{
				tag["data"] = data;
			}
		}
		else
		{
			tag["netID"] = npc.netID;
		}

		if (npc.townNPC)
		{
			int homeTileY = npc.homeTileY;
			bool homeless = npc.homeless || !window.ContainsLocal(npc.homeTileX, homeTileY);
			long homeGlobalX = homeless ? -1L : window.ToGlobalX(npc.homeTileX);
			if (npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome home) && home.TryGetTruth(out bool truthHomeless, out long truthHomeGlobalX, out int truthHomeTileY))
			{
				homeless = truthHomeless;
				homeGlobalX = truthHomeGlobalX;
				homeTileY = truthHomeTileY;
			}

			tag["displayName"] = npc.GivenName;
			tag["homeless"] = homeless;
			tag["homeGlobalX"] = homeGlobalX;
			tag["homeTileY"] = homeTileY;
			tag["isShimmered"] = npc.type >= NPCID.None && npc.type < NPC.ShimmeredTownNPCs.Length && NPC.ShimmeredTownNPCs[npc.type];
			tag["npcTownVariationIndex"] = npc.townNpcVariationIndex;
		}

		List<TagCompound> globalData = SaveNpcGlobals(npc);
		if (globalData.Count != 0)
		{
			tag["globalData"] = globalData;
		}

		return tag;
	}

	private static NpcPersistenceKey CreateNpcKey(NPC npc, long globalTileX, int tileY)
	{
		if (npc.ModNPC != null)
		{
			return new NpcPersistenceKey(npc.ModNPC.Mod.Name, npc.ModNPC.Name, 0, globalTileX, tileY);
		}

		return new NpcPersistenceKey("Terraria", NPCID.Search.GetName(npc.type), npc.netID, globalTileX, tileY);
	}

	private static NpcPersistenceKey CreateNpcKey(TagCompound tag)
	{
		string mod = tag.GetString("mod");
		int netId = mod == "Terraria" && tag.ContainsKey("netID") ? tag.GetInt("netID") : 0;
		return new NpcPersistenceKey(mod, tag.GetString("name"), netId, tag.GetLong("globalTileX"), tag.GetInt("tileY"));
	}

	private static List<TagCompound> SaveNpcGlobals(NPC npc)
	{
		List<TagCompound> globalData = new();
		TagCompound data = new();
		foreach (GlobalNPC globalNPC in npc.Globals)
		{
			if (globalNPC is UnloadedGlobalNPC)
			{
				continue;
			}

			globalNPC.SaveData(npc, data);
			if (data.Count == 0)
			{
				continue;
			}

			globalData.Add(new TagCompound
			{
				["mod"] = globalNPC.Mod.Name,
				["name"] = globalNPC.Name,
				["data"] = data
			});
			data = new TagCompound();
		}

		return globalData;
	}

	internal static TagCompound SaveModTile(TileSnapshot tile, TagCompound? previous)
	{
		TagCompound tag = new();
		if (tile.HasTile && tile.TileType >= TileID.Count)
		{
			ModTile modTile = TileLoader.GetTile(tile.TileType) ?? throw new InvalidDataException($"Unknown tile type {tile.TileType}.");
			TagCompound entry = SaveBlockEntry(modTile, previous);
			entry["color"] = tile.TileColor;
			if (entry.GetBool("frameImportant"))
			{
				entry["frameX"] = tile.FrameX;
				entry["frameY"] = tile.FrameY;
			}
			tag["tile"] = entry;
		}
		if (tile.WallType >= WallID.Count)
		{
			ModWall modWall = WallLoader.GetWall(tile.WallType) ?? throw new InvalidDataException($"Unknown wall type {tile.WallType}.");
			TagCompound entry = SaveBlockEntry(modWall, previous);
			entry["color"] = tile.WallColor;
			tag["wall"] = entry;
		}
		return tag;
	}

	internal static TagCompound SaveBlockEntry(ModBlockType block, TagCompound? previous)
	{
		bool isTile = block is ModTile;
		TagCompound entry;
		// 与 TileIO 一样，只有占位层沿用原身份；颜色和帧始终来自当前图格。快照可能与存储缓存共享。
		if (block is UnloadedTile or UnloadedWall && previous != null && previous.TryGet(isTile ? "tile" : "wall", out TagCompound saved))
			entry = (TagCompound)saved.Clone();
		else
		{
			entry = new TagCompound
			{
				["mod"] = block.Mod.Name,
				["name"] = block.Name,
				["type"] = (int)block.Type,
				["fallbackID"] = (int)block.VanillaFallbackOnModDeletion,
				["unloadedType"] = isTile ? GetUnloadedTilePlaceholderFullName(block.Type) : GetUnloadedWallFullName()
			};
			if (isTile) entry["frameImportant"] = IsTileSetEnabled(Main.tileFrameImportant, block.Type);
		}
		return entry;
	}

	private static TagCompound SaveMannequinEquipment(Tile tile, long globalX, int y)
	{
		if (tile == null || !tile.HasTile || (tile.TileType != TileID.Mannequin && tile.TileType != TileID.Womannequin) || tile.TileFrameX % 100 % 36 != 0)
		{
			return new TagCompound();
		}

		int slot = tile.TileFrameX / 100;
		int position = tile.TileFrameY / 18;
		EquipType equipType = GetArmorEquipType(position);
		if (!HasModArmor(slot, position))
		{
			return new TagCompound();
		}

		EquipTexture texture = EquipLoader.GetEquipTexture(equipType, slot);
		if (texture?.Item == null)
		{
			return new TagCompound();
		}

		return new TagCompound
		{
			["kind"] = "mannequin",
			["position"] = position,
			["mod"] = texture.Item.Mod.Name,
			["name"] = texture.Item.Name
		};
	}

	private static byte[] CaptureTileEntityBinary(TileEntity tileEntity)
	{
		using MemoryStream stream = new();
		using BinaryWriter writer = new(stream);
		TileEntity.Write(writer, tileEntity);
		return stream.ToArray();
	}

	private static void ClearChests(ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = 0; i < Main.chest.Length; i++)
		{
			Chest chest = Main.chest[i];
			if (chest == null || !window.ContainsLocal(chest.x, chest.y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(chest.x);
			if (IsWithinChunkBounds(globalX, chest.y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				Main.chest[i] = null;
			}
		}
	}

	private static void ClearSigns(ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = 0; i < Main.sign.Length; i++)
		{
			Sign sign = Main.sign[i];
			if (sign == null || !window.ContainsLocal(sign.x, sign.y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(sign.x);
			if (IsWithinChunkBounds(globalX, sign.y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				Main.sign[i] = null;
			}
		}
	}

	private static void ClearTileEntities(ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		lock (TileEntity.EntityCreationLock)
		{
			List<int> ids = new();
			foreach (KeyValuePair<int, TileEntity> pair in TileEntity.ByID)
			{
				if (!window.ContainsLocal(pair.Value.Position.X, pair.Value.Position.Y))
				{
					continue;
				}

				long globalX = window.ToGlobalX(pair.Value.Position.X);
				if (IsWithinChunkBounds(globalX, pair.Value.Position.Y, chunkLeft, chunkRight, chunkTop, chunkBottom))
				{
					ids.Add(pair.Key);
				}
			}

			foreach (int id in ids)
			{
				if (TileEntity.ByID.TryGetValue(id, out TileEntity tileEntity))
				{
					TileEntity.ByPosition.Remove(tileEntity.Position);
					TileEntity.ByID.Remove(id);
				}
			}
		}
	}

	private static void ClearPressurePlates(ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		lock (PressurePlateHelper.EntityCreationLock)
		{
			List<Point> points = new();
			foreach (Point point in PressurePlateHelper.PressurePlatesPressed.Keys)
			{
				if (!window.ContainsLocal(point.X, point.Y))
				{
					continue;
				}

				long globalX = window.ToGlobalX(point.X);
				if (IsWithinChunkBounds(globalX, point.Y, chunkLeft, chunkRight, chunkTop, chunkBottom))
				{
					points.Add(point);
				}
			}

			foreach (Point point in points)
			{
				PressurePlateHelper.PressurePlatesPressed.Remove(point);
			}
		}
	}

	private static void ClearNpcs(ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom, IReadOnlySet<NpcPersistenceKey>? carriedNpcs)
	{
		for (int i = 0; i < Main.npc.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || !NPCLoader.SavesAndLoads(npc))
			{
				continue;
			}

			int tileX = (int)(npc.position.X / 16f);
			int tileY = (int)(npc.position.Y / 16f);
			if (!window.ContainsLocal(tileX, tileY))
			{
				continue;
			}

			long globalX = window.ToGlobalX(tileX);
			if (IsWithinChunkBounds(globalX, tileY, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				if (carriedNpcs?.Contains(CreateNpcKey(npc, globalX, tileY)) == true)
				{
					continue;
				}

				npc.active = false;
			}
		}
	}

	private static void ClearModTiles(ChunkData chunk, ChunkGeometry geometry, ActiveWindow window, long chunkLeft, long chunkRight)
	{
		int left = window.ToLocalX(chunkLeft);
		int right = window.ToLocalX(chunkRight);
		for (int x = left; x <= right; x++)
		{
			if (x < 0 || x >= Main.maxTilesX)
			{
				continue;
			}

			for (int y = 0; y < geometry.Height; y++)
			{
				int localY = geometry.GetChunkStartY(chunk.Coord) + y;
				if (!window.ContainsLocal(x, localY))
				{
					continue;
				}

				Tile tile = Main.tile[x, localY];
				if (tile == null)
				{
					continue;
				}

				if (IsModTile(tile))
				{
					tile.HasTile = false;
				}

				if (IsModWall(tile))
				{
					tile.WallType = WallID.None;
				}
			}
		}
	}

	private static void ClearLiquids(ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = Liquid.numLiquid - 1; i >= 0; i--)
		{
			Liquid liquid = Main.liquid[i];
			if (liquid == null || !window.ContainsLocal(liquid.x, liquid.y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(liquid.x);
			if (IsWithinChunkBounds(globalX, liquid.y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				RemoveLiquidAt(i);
			}
		}
	}

	private static void ClearLiquidBuffers(ActiveWindow window, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		for (int i = LiquidBuffer.numLiquidBuffer - 1; i >= 0; i--)
		{
			LiquidBuffer liquidBuffer = Main.liquidBuffer[i];
			if (liquidBuffer == null || !window.ContainsLocal(liquidBuffer.x, liquidBuffer.y))
			{
				continue;
			}

			long globalX = window.ToGlobalX(liquidBuffer.x);
			if (IsWithinChunkBounds(globalX, liquidBuffer.y, chunkLeft, chunkRight, chunkTop, chunkBottom))
			{
				RemoveLiquidBufferAt(i);
			}
		}
	}

	internal static void RestoreInitialChests(Dictionary<(long, int), StoredChest> owners, RegionalTerrain region, ActiveWindow window)
	{
		// 初窗先按 owner 投影过早期箱子。用母本插槽次序发布最终内容，保留外部注册的槽位。
		for (int i = 0; i < Main.chest.Length; i++)
		{
			Chest chest = Main.chest[i];
			if (chest != null && window.ContainsLocal(chest.x, chest.y) && owners.ContainsKey((window.ToGlobalX(chest.x), chest.y)))
				Main.chest[i] = null;
		}
		List<StoredChest> ordered = new(owners.Count);
		foreach ((long x, int y) in StructureChestPlacement.ReadInitialChestOrder(region))
			if (owners.Remove((x, y), out StoredChest? chest)) ordered.Add(chest);
		ordered.AddRange(owners.Values);
		RestoreChests(ordered, window);
	}

	private static void RestoreChests(IEnumerable<StoredChest> chests, ActiveWindow window)
	{
		foreach (StoredChest storedChest in chests)
		{
			if (!window.ContainsGlobal(storedChest.GlobalX, storedChest.Y))
			{
				continue;
			}
			int localX = window.ToLocalX(storedChest.GlobalX);

			int index = Chest.FindChest(localX, storedChest.Y);
			if (index == -1)
			{
				index = FindFreeChestIndex();
			}

			if (index == -1)
			{
				continue;
			}

			Chest chest = new()
			{
				x = localX,
				y = storedChest.Y,
				name = storedChest.Name ?? string.Empty
			};
			for (int i = 0; i < Chest.maxItems; i++)
			{
				TagCompound? item = i < storedChest.Items.Length ? storedChest.Items[i] : null;
				chest.item[i] = item is { Count: > 0 } ? ItemIO.Load(item) : new Item();
			}

			Main.chest[index] = chest;
		}
	}

	private static void RestoreSigns(ChunkData chunk, ActiveWindow window)
	{
		foreach (StoredSign storedSign in chunk.Signs)
		{
			if (!window.ContainsGlobal(storedSign.GlobalX, storedSign.Y))
			{
				continue;
			}
			int localX = window.ToLocalX(storedSign.GlobalX);

			int index = Sign.ReadSign(localX, storedSign.Y, CreateIfMissing: false);
			if (index == -1)
			{
				index = FindFreeSignIndex();
			}

			if (index == -1)
			{
				continue;
			}

			Main.sign[index] = new Sign
			{
				x = localX,
				y = storedSign.Y,
				text = storedSign.Text ?? string.Empty
			};
		}
	}

	private static void RestoreTileEntities(ChunkData chunk, ActiveWindow window)
	{
		lock (TileEntity.EntityCreationLock)
		{
			foreach (StoredTileData entry in chunk.TileEntities)
			{
				if (!window.ContainsGlobal(entry.GlobalX, entry.Y)) continue;
				int localX = window.ToLocalX(entry.GlobalX);
				TileEntity tileEntity = RestoreTileEntity(entry.Tag, (new Point16(localX, entry.Y), window));
				if (tileEntity == null)
				{
					continue;
				}

				if (TileEntity.ByPosition.TryGetValue(tileEntity.Position, out TileEntity existing))
				{
					TileEntity.ByID.Remove(existing.ID);
				}

				tileEntity.ID = TileEntity.AssignNewID();
				TileEntity.ByID[tileEntity.ID] = tileEntity;
				TileEntity.ByPosition[tileEntity.Position] = tileEntity;
			}
		}
	}

	private static void RestorePressurePlates(ChunkData chunk, ActiveWindow window)
	{
		lock (PressurePlateHelper.EntityCreationLock)
		{
			foreach (GlobalTilePosition plate in chunk.PressurePlates)
			{
				if (!window.ContainsGlobal(plate.X, plate.Y))
				{
					continue;
				}
				int localX = window.ToLocalX(plate.X);

				PressurePlateHelper.PressurePlatesPressed[new Point(localX, plate.Y)] = new bool[255];
				PressurePlateHelper.NeedsFirstUpdate = true;
			}
		}
	}

	private static void RestoreNpcs(ChunkData chunk, ActiveWindow window, IReadOnlySet<NpcPersistenceKey>? carriedNpcs)
	{
		bool projected = false;
		foreach (TagCompound tag in chunk.Npcs)
		{
			long globalTileX = tag.GetLong("globalTileX");
			int tileY = tag.GetInt("tileY");
			if (!window.ContainsGlobal(globalTileX, tileY))
			{
				continue;
			}
			int localTileX = window.ToLocalX(globalTileX);

			if (carriedNpcs?.Contains(CreateNpcKey(tag)) == true)
			{
				projected = true;
				continue;
			}

			NPC npc = RestoreNpc(tag, localTileX, tileY, window);
			if (npc == null)
			{
				continue;
			}

			LoadNpcGlobals(npc, tag.GetList<TagCompound>("globalData"));
			InfiniteWorldSystem.AssignNpcCurrentView(npc);
			projected = true;
		}

		// 入窗时已有的快照也可能在下次捕获前因迁移或死亡过期。
		if (projected)
		{
			lock (NpcSnapshotOwners)
				NpcSnapshotOwners.Add(chunk.Coord);
		}
	}

	// RLE 解码和活动窗口投影必须使用同一份按名称解析的当前注册表。
	internal static ushort ResolveBlock(TagCompound entry, bool isTile)
	{
		ushort type;
		if (isTile)
		{
			if (_tileLookup == null || _tileLookup.RegistrySize != TileLoader.TileCount)
				_tileLookup = new(TileLoader.TileCount, ModContent.GetInstance<UnloadedSolidTile>());
			type = _tileLookup.Resolve(entry);
		}
		else
		{
			if (_wallLookup == null || _wallLookup.RegistrySize != WallLoader.WallCount)
				_wallLookup = new(WallLoader.WallCount, ModContent.GetInstance<UnloadedWall>());
			type = _wallLookup.Resolve(entry);
		}
		return type;
	}

	internal static TileSnapshot RestoreModTile(TileSnapshot tile, TagCompound tag)
	{
		if (tag.TryGet("tile", out TagCompound tileEntry))
		{
			tile.TileType = ResolveBlock(tileEntry, isTile: true);
			tile.HasTile = true;
			tile.TileColor = tileEntry.GetByte("color");
			if (tileEntry.GetBool("frameImportant"))
			{
				tile.FrameX = tileEntry.Get<short>("frameX");
				tile.FrameY = tileEntry.Get<short>("frameY");
			}
		}
		if (tag.TryGet("wall", out TagCompound wallEntry))
		{
			tile.WallType = ResolveBlock(wallEntry, isTile: false);
			tile.WallColor = wallEntry.GetByte("color");
		}
		return tile;
	}

	private static void RestoreModTiles(ChunkData chunk, ActiveWindow window)
	{
		foreach (StoredTileData stored in chunk.ModTiles)
		{
			if (!window.ContainsGlobal(stored.GlobalX, stored.Y)) continue;
			Tile tile = Main.tile[window.ToLocalX(stored.GlobalX), stored.Y];
			// 窗口可能只恢复持久对象，不可清空其他层或覆盖非重要帧。
			TileSnapshot layer = RestoreModTile(new() { FrameX = tile.TileFrameX, FrameY = tile.TileFrameY }, stored.Tag);
			if (layer.HasTile)
			{
				tile.TileType = layer.TileType;
				tile.HasTile = true;
				tile.TileColor = layer.TileColor;
				tile.TileFrameX = layer.FrameX;
				tile.TileFrameY = layer.FrameY;
			}
			if (layer.WallType != 0)
			{
				tile.WallType = layer.WallType;
				tile.WallColor = layer.WallColor;
			}
		}
	}

	private sealed class BlockLookup<TBlock>(int registrySize, TBlock defaultPlaceholder) where TBlock : ModBlockType
	{
		internal readonly int RegistrySize = registrySize;
		private readonly Dictionary<(string Mod, string Name), ushort> _types = new();
		private readonly Dictionary<string, ushort> _placeholders = new(StringComparer.Ordinal);

		internal ushort Resolve(TagCompound entry)
		{
			(string Mod, string Name) key = (entry.GetString("mod"), entry.GetString("name"));
			if (!_types.TryGetValue(key, out ushort type))
			{
				type = ModContent.TryFind(key.Mod, key.Name, out TBlock block) ? block.Type : MissingModSentinel;
				_types.Add(key, type);
			}
			if (type == MissingModSentinel)
			{
				// 与 TileIO.LoadEntries 一致，优先采用存档指定的占位类型。哨兵只存在于身份表。
				string name = entry.GetString("unloadedType");
				if (!_placeholders.TryGetValue(name, out type))
				{
					type = ModContent.TryFind(name, out TBlock placeholder) ? placeholder.Type : defaultPlaceholder.Type;
					_placeholders.Add(name, type);
				}
			}
			return type;
		}
	}

	private static void RestoreModContainers(ChunkData chunk, ActiveWindow window)
	{
		foreach (StoredTileData entry in chunk.ModContainers)
		{
			if (!window.ContainsGlobal(entry.GlobalX, entry.Y)) continue;
			Point16 position = new(window.ToLocalX(entry.GlobalX), entry.Y);
			string kind = entry.Tag.GetString("kind");
			if (kind == "mannequin")
				RestoreMannequinEquipment(entry.Tag, position);
			else if (kind == "itemFrame" && TileEntity.ByPosition.TryGetValue(position, out TileEntity entity) && entity is TEItemFrame frame)
				ItemIO.Load(frame.item, entry.Tag.GetCompound("item"));
		}
	}

	internal static void RestoreLiquids(ChunkData chunk, ActiveWindow window, int start = 0)
	{
		List<StoredLiquid> liquids = chunk.Liquids;
		int removed = 0;
		int index = start;
		for (; index < liquids.Count && Liquid.numLiquid < Main.liquid.Length; index++)
		{
			StoredLiquid storedLiquid = liquids[index];
			// 按原槽位压紧已处理段，避免误删 start 之前或尚未入队的同值记录。
			if (removed > 0) liquids[index - removed] = storedLiquid;
			if (!window.ContainsGlobal(storedLiquid.GlobalX, storedLiquid.Y))
			{
				continue;
			}

			int localX = window.ToLocalX(storedLiquid.GlobalX);
			if (!IsSafeLiquidUpdateLocation(localX, storedLiquid.Y))
			{
				continue;
			}

			Tile tile = Main.tile[localX, storedLiquid.Y];
			if (tile == null) continue;
			if (!storedLiquid.InitialWaveOrder.HasValue)
			{
				if (tile.LiquidAmount == 0) continue;
				tile.CheckingLiquid = true;
			}
			Liquid liquid = Main.liquid[Liquid.numLiquid];
			liquid.x = localX;
			liquid.y = storedLiquid.Y;
			liquid.kill = storedLiquid.Kill;
			liquid.delay = storedLiquid.Delay;
			Liquid.numLiquid++;
			if (storedLiquid.Deferred) removed++;
		}

		if (removed > 0)
		{
			liquids.RemoveRange(index - removed, removed);
			chunk.Dirty = true;
		}
	}

	internal static void RestoreLiquidBuffers(ChunkData chunk, ActiveWindow window, int start = 0)
	{
		for (int index = start; index < chunk.LiquidBuffers.Count && LiquidBuffer.numLiquidBuffer < Main.liquidBuffer.Length; index++)
		{
			StoredLiquidBuffer storedLiquidBuffer = chunk.LiquidBuffers[index];
			if (!window.ContainsGlobal(storedLiquidBuffer.GlobalX, storedLiquidBuffer.Y))
				continue;
			int localX = window.ToLocalX(storedLiquidBuffer.GlobalX);
			if (!IsSafeLiquidUpdateLocation(localX, storedLiquidBuffer.Y))
			{
				continue;
			}

			Tile tile = Main.tile[localX, storedLiquidBuffer.Y];
			if (tile == null) continue;
			if (!storedLiquidBuffer.InitialWaveOrder.HasValue)
			{
				if (tile.LiquidAmount == 0) continue;
				tile.CheckingLiquid = true;
			}
			LiquidBuffer liquidBuffer = Main.liquidBuffer[LiquidBuffer.numLiquidBuffer];
			liquidBuffer.x = localX;
			liquidBuffer.y = storedLiquidBuffer.Y;
			LiquidBuffer.numLiquidBuffer++;
		}
	}

	private static bool IsWithinChunkBounds(long globalX, int y, long chunkLeft, long chunkRight, int chunkTop, int chunkBottom)
	{
		return globalX >= chunkLeft
			&& globalX <= chunkRight
			&& y >= chunkTop
			&& y <= chunkBottom;
	}

	private static TileEntity? RestoreTileEntity(TagCompound tag, (Point16 Position, ActiveWindow Window) target)
	{
		TileEntity? tileEntity;
		if (tag.GetString("mod") == "Terraria")
		{
			if (tag.ContainsKey("binary"))
			{
				tileEntity = RestoreTileEntityBinary(tag.GetByteArray("binary"));
			}
			else
			{
				int type = tag.GetInt("type");
				tileEntity = TileEntity.manager.GenerateInstance(type);
				if (tileEntity != null) tileEntity.type = (byte)type;
			}
		}
		else
		{
			// 占位实体把原模组身份保存在 data 中。旧存档可能经过多次缺模组读写。
			ModTileEntity found;
			while (ModContent.TryFind(tag.GetString("mod"), tag.GetString("name"), out found)
				&& found is UnloadedTileEntity && tag.ContainsKey("data"))
			{
				tag = tag.GetCompound("data");
			}
			ModTileEntity prototype = found ?? ModContent.GetInstance<UnloadedTileEntity>();
			tileEntity = ModTileEntity.ConstructFromBase(prototype);
			tileEntity.type = (byte)prototype.Type;
		}

		if (tileEntity != null)
		{
			tileEntity.Position = target.Position;
			if (tileEntity is UnloadedTileEntity)
				tileEntity.LoadData((TagCompound)tag.Clone());
			else if (tag.ContainsKey("data"))
			{
				TagCompound data = (TagCompound)tag.GetCompound("data").Clone();
				MagicStorageCompat.Instance?.PrepareLoad(tileEntity, data);
				tileEntity.LoadData(data);
				MagicStorageCompat.Instance?.RestoreEntity(tileEntity, (tag, target.Window));
			}
		}

		return tileEntity;
	}

	private static NPC? RestoreNpc(TagCompound tag, int localTileX, int tileY, ActiveWindow window)
	{
		int index = FindFreeNpcIndex();
		if (index == -1)
		{
			return null;
		}

		NPC npc = Main.npc[index];
		if (tag.GetString("mod") == "Terraria")
		{
			int type = tag.ContainsKey("netID") ? tag.GetInt("netID") : NPCID.Search.GetId(tag.GetString("name"));
			npc.SetDefaults(type);
		}
		else if (ModContent.TryFind<ModNPC>(tag.GetString("mod"), tag.GetString("name"), out ModNPC modNPC))
		{
			npc.SetDefaults(modNPC.Type);
			if (tag.ContainsKey("data"))
			{
				npc.ModNPC.LoadData(tag.GetCompound("data"));
			}
		}
		else
		{
			return null;
		}

		npc.active = true;
		npc.position.X = localTileX * 16f + tag.GetFloat("offsetX");
		npc.position.Y = tileY * 16f + tag.GetFloat("offsetY");
		if (npc.townNPC)
		{
			npc.GivenName = tag.GetString("displayName");
			bool homeless = tag.GetBool("homeless");
			long homeGlobalX = tag.ContainsKey("homeGlobalX") ? tag.GetLong("homeGlobalX") : -1L;
			int homeTileY = tag.ContainsKey("homeTileY") ? tag.GetInt("homeTileY") : -1;
			if (!homeless && (!tag.ContainsKey("homeGlobalX") || homeTileY <= 0 || homeTileY >= window.Height))
			{
				homeless = true;
				homeGlobalX = -1L;
				homeTileY = -1;
			}
			if (npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome home))
			{
				home.SetTruth(homeless, homeGlobalX, homeTileY);
				home.ApplyProjectedHome(npc, window);
			}
			else
			{
				npc.homeless = homeless;
				npc.homeTileX = localTileX;
				npc.homeTileY = homeTileY >= 0 ? homeTileY : tileY;
			}
			if (npc.type >= NPCID.None && npc.type < NPC.ShimmeredTownNPCs.Length)
			{
				NPC.ShimmeredTownNPCs[npc.type] = tag.GetBool("isShimmered");
			}

			npc.townNpcVariationIndex = tag.GetInt("npcTownVariationIndex");
		}

		return npc;
	}

	private static void LoadNpcGlobals(NPC npc, IList<TagCompound> globalData)
	{
		foreach (TagCompound tag in globalData)
		{
			if (ModContent.TryFind<GlobalNPC>(tag.GetString("mod"), tag.GetString("name"), out GlobalNPC globalNPC) &&
				npc.TryGetGlobalNPC(globalNPC, out GlobalNPC result))
			{
				result.LoadData(npc, tag.GetCompound("data"));
				continue;
			}

		}
	}

	private static void RestoreMannequinEquipment(TagCompound tag, Point16 location)
	{
		int localX = location.X;
		int y = location.Y;
		Tile left = Main.tile[localX, y];
		if (!left.HasTile || (left.TileType != TileID.Mannequin && left.TileType != TileID.Womannequin))
		{
			return;
		}

		if (localX + 1 >= Main.maxTilesX)
		{
			return;
		}

		Tile right = Main.tile[localX + 1, y];
		if (!right.HasTile || right.TileType != left.TileType || right.TileFrameX != left.TileFrameX + 18 || right.TileFrameY != left.TileFrameY)
		{
			return;
		}

		int position = tag.GetInt("position");
		if ((left.TileFrameX != 0 && left.TileFrameX != 36) || left.TileFrameY / 18 != position)
		{
			return;
		}

		if (!ModContent.TryFind(tag.GetString("mod"), tag.GetString("name"), out ModItem item))
		{
			return;
		}

		int slot = GetArmorSlot(item.Item, position);
		if (slot >= 0)
		{
			left.TileFrameX += (short)(100 * slot);
		}
	}

	private static TileEntity RestoreTileEntityBinary(byte[] data)
	{
		using MemoryStream stream = new(data);
		using BinaryReader reader = new(stream);
		return TileEntity.Read(reader);
	}

	private static int FindFreeChestIndex()
	{
		for (int i = 0; i < Main.chest.Length; i++)
		{
			if (Main.chest[i] == null)
			{
				return i;
			}
		}

		return -1;
	}

	private static int FindFreeSignIndex()
	{
		for (int i = 0; i < Main.sign.Length; i++)
		{
			if (Main.sign[i] == null)
			{
				return i;
			}
		}

		return -1;
	}

	private static int FindFreeNpcIndex()
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		for (int i = 0; i < Main.maxNPCs; i++)
		{
			if (!Main.npc[i].active && !system.ReservedNpcSlots.Contains(i))
			{
				return i;
			}
		}

		return -1;
	}

	private static void RemoveLiquidAt(int index)
	{
		Liquid.numLiquid--;
		Liquid liquid = Main.liquid[index];
		ClearLiquidCheck(liquid?.x ?? -1, liquid?.y ?? -1);

		if (index != Liquid.numLiquid)
		{
			Liquid replacement = Main.liquid[Liquid.numLiquid];
			liquid ??= Main.liquid[index] = new Liquid();
			liquid.x = replacement.x;
			liquid.y = replacement.y;
			liquid.kill = replacement.kill;
			liquid.delay = replacement.delay;
		}
	}

	private static void RemoveLiquidBufferAt(int index)
	{
		LiquidBuffer.numLiquidBuffer--;
		LiquidBuffer liquidBuffer = Main.liquidBuffer[index];
		ClearLiquidCheck(liquidBuffer?.x ?? -1, liquidBuffer?.y ?? -1);

		if (index != LiquidBuffer.numLiquidBuffer)
		{
			LiquidBuffer replacement = Main.liquidBuffer[LiquidBuffer.numLiquidBuffer];
			liquidBuffer ??= Main.liquidBuffer[index] = new LiquidBuffer();
			liquidBuffer.x = replacement.x;
			liquidBuffer.y = replacement.y;
		}
	}

	private static bool IsSafeLiquidUpdateLocation(int x, int y)
	{
		return x >= LiquidUpdatePadding
			&& x < Main.maxTilesX - LiquidUpdatePadding
			&& y >= LiquidUpdatePadding
			&& y < Main.maxTilesY - LiquidUpdatePadding;
	}

	private static void ClearLiquidCheck(int x, int y)
	{
		if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
		{
			return;
		}

		Tile tile = Main.tile[x, y];
		if (tile != null)
		{
			tile.CheckingLiquid = false;
		}
	}

	private static string GetUnloadedTilePlaceholderFullName(ushort type)
	{
		if (UnloadedTilePlaceholderFullNames.TryGetValue(type, out string fullName))
		{
			return fullName;
		}

		if (IsTileSetEnabled(TileID.Sets.BasicChest, type))
		{
			fullName = ModContent.GetInstance<UnloadedChest>().FullName;
		}
		else if (IsTileSetEnabled(TileID.Sets.BasicDresser, type))
		{
			fullName = ModContent.GetInstance<UnloadedDresser>().FullName;
		}
		else if (IsRoomNeedTile(type))
		{
			fullName = ModContent.GetInstance<UnloadedSupremeFurniture>().FullName;
		}
		else if (IsTileSetEnabled(Main.tileSolidTop, type))
		{
			fullName = ModContent.GetInstance<UnloadedSemiSolidTile>().FullName;
		}
		else if (!IsTileSetEnabled(Main.tileSolid, type))
		{
			fullName = ModContent.GetInstance<UnloadedNonSolidTile>().FullName;
		}
		else
		{
			fullName = ModContent.GetInstance<UnloadedSolidTile>().FullName;
		}

		UnloadedTilePlaceholderFullNames[type] = fullName;
		return fullName;
	}

	private static string GetUnloadedWallFullName()
	{
		return UnloadedWallFullName ??= ModContent.GetInstance<UnloadedWall>().FullName;
	}

	private static EquipType GetArmorEquipType(int position)
	{
		return position switch
		{
			0 => EquipType.Head,
			1 => EquipType.Body,
			_ => EquipType.Legs
		};
	}

	private static bool HasModArmor(int slot, int position)
	{
		return position switch
		{
			0 => slot >= ArmorIDs.Head.Count,
			1 => slot >= ArmorIDs.Body.Count,
			2 => slot >= ArmorIDs.Legs.Count,
			_ => false
		};
	}

	private static int GetArmorSlot(Item item, int position)
	{
		return position switch
		{
			0 => item.headSlot,
			1 => item.bodySlot,
			2 => item.legSlot,
			_ => -1
		};
	}

	private static bool IsRoomNeedTile(ushort type)
	{
		return GetRoomNeedTileIds().Contains(type);
	}

	private static HashSet<int> GetRoomNeedTileIds()
	{
		if (RoomNeedTileIds != null)
		{
			return RoomNeedTileIds;
		}

		HashSet<int> types = new();
		AddTileIds(types, TileID.Sets.RoomNeeds.CountsAsChair);
		AddTileIds(types, TileID.Sets.RoomNeeds.CountsAsDoor);
		AddTileIds(types, TileID.Sets.RoomNeeds.CountsAsTable);
		AddTileIds(types, TileID.Sets.RoomNeeds.CountsAsTorch);
		RoomNeedTileIds = types;
		return types;
	}

	private static void AddTileIds(HashSet<int> target, IReadOnlyList<int> source)
	{
		for (int i = 0; i < source.Count; i++)
		{
			target.Add(source[i]);
		}
	}

	private static bool IsTileSetEnabled(IReadOnlyList<bool> values, ushort type)
	{
		return type < values.Count && values[type];
	}

	private static bool IsModTile(Tile tile)
	{
		return TryGetModTile(tile, out _);
	}

	private static bool IsModWall(Tile tile)
	{
		return TryGetModWall(tile, out _);
	}

	private static bool TryGetModTile(Tile tile, out ModTile modTile)
	{
		modTile = null;
		if (!tile.HasTile || tile.TileType < TileID.Count)
		{
			return false;
		}

		modTile = TileLoader.GetTile(tile.TileType);
		return modTile != null;
	}

	private static bool TryGetModWall(Tile tile, out ModWall modWall)
	{
		modWall = null;
		if (tile.WallType < WallID.Count)
		{
			return false;
		}

		modWall = WallLoader.GetWall(tile.WallType);
		return modWall != null;
	}
}
