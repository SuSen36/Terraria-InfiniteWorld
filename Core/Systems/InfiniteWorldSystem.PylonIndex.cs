#nullable enable annotations
using System;
using System.Collections.Generic;
using System.IO;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

internal readonly record struct PylonMarker(GlobalTilePosition Tile, TeleportPylonType Type);

public sealed partial class InfiniteWorldSystem
{
	private const string PylonIndexKey = "globalPylons";
	private const int PylonsPerPacket = 512;
	private readonly Dictionary<GlobalTilePosition, TeleportPylonType> _pylonIndex = new();
	private readonly List<TagCompound> _unloadedPylons = new();
	private readonly HashSet<GlobalTilePosition> _removedPylons = new();
	private readonly List<PylonMarker> _incomingPylons = new();
	private volatile PylonMarker[] _mapPylons = Array.Empty<PylonMarker>();
	private bool _pylonsDirty;
	internal ReadOnlySpan<PylonMarker> MapPylons => _mapPylons;

	private void LoadPylonIndex(TagCompound tag)
	{
		// ModPylon的运行时编号取决于加载顺序，跨会话只认模组全名。
		foreach (TagCompound item in tag.GetList<TagCompound>(PylonIndexKey))
		{
			GlobalTilePosition tile = new(item.GetLong("x"), item.GetInt("y"));
			if (tile.Y < 0 || tile.Y >= Main.maxTilesY || tile.X < long.MinValue + Main.maxTilesX || tile.X > long.MaxValue - Main.maxTilesX)
				continue;
			if (item.TryGet("modPylon", out string name))
			{
				if (ModContent.TryFind(name, out ModPylon pylon))
					_pylonIndex[tile] = pylon.PylonType;
				else
					_unloadedPylons.Add(item);
			}
			else if (item.TryGet("type", out int type) && (uint)type < (uint)TeleportPylonType.Count)
				_pylonIndex[tile] = (TeleportPylonType)type;
		}
		_pylonsDirty = true;
	}

	private void SavePylonIndex(TagCompound tag)
	{
		List<TagCompound> entries = new(_unloadedPylons);
		foreach (PylonMarker marker in _mapPylons)
		{
			TagCompound item = new() { ["x"] = marker.Tile.X, ["y"] = marker.Tile.Y };
			if (PylonLoader.GetModPylon(marker.Type) is ModPylon pylon)
				item["modPylon"] = pylon.FullName;
			else
				item["type"] = (int)marker.Type;
			entries.Add(item);
		}
		if (entries.Count != 0)
			tag[PylonIndexKey] = entries;
	}

	// 只在原版刷新晶塔列表后对账。离窗不是拆除，绝不按旧local坐标在新布局内删点。
	private void RefreshPylonIndex()
	{
		ActiveWindow window = _window!;
		_removedPylons.Clear();
		foreach (GlobalTilePosition tile in _pylonIndex.Keys)
		{
			if (window.ContainsGlobal(tile.X, tile.Y))
				_removedPylons.Add(tile);
		}
		bool changed = _mapPylons.Length != _pylonIndex.Count;
		foreach (TeleportPylonInfo info in Main.PylonSystem.Pylons)
		{
			Point16 point = info.PositionInTiles;
			if (!window.ContainsLocal(point.X, point.Y))
				continue;
			GlobalTilePosition tile = new(window.ToGlobalX(point.X), point.Y);
			_removedPylons.Remove(tile);
			changed |= !_pylonIndex.TryGetValue(tile, out TeleportPylonType type) || type != info.TypeOfPylon;
			_pylonIndex[tile] = info.TypeOfPylon;
		}
		foreach (GlobalTilePosition tile in _removedPylons)
			_pylonIndex.Remove(tile);
		_pylonsDirty = false;
		if (changed || _removedPylons.Count != 0)
		{
			PylonMarker[] snapshot = new PylonMarker[_pylonIndex.Count];
			int index = 0;
			foreach ((GlobalTilePosition tile, TeleportPylonType type) in _pylonIndex)
				snapshot[index++] = new PylonMarker(tile, type);
			Array.Sort(snapshot, static (a, b) => a.Tile.X != b.Tile.X ? a.Tile.X.CompareTo(b.Tile.X) : a.Tile.Y.CompareTo(b.Tile.Y));
			_mapPylons = snapshot;
			if (Main.netMode == NetmodeID.Server)
				SendPylonIndex(-1);
		}
	}

	internal void SendPylonIndex(int recipient)
	{
		PylonMarker[] snapshot = _mapPylons;
		int offset = 0;
		do
		{
			int count = Math.Min(PylonsPerPacket, snapshot.Length - offset);
			ModPacket packet = Mod.GetPacket();
			packet.Write((byte)InfiniteWorldPacketType.PylonIndex);
			packet.Write(offset == 0);
			packet.Write(offset + count == snapshot.Length);
			packet.Write((ushort)count);
			foreach (PylonMarker marker in snapshot.AsSpan(offset, count))
			{
				packet.Write(marker.Tile.X);
				packet.Write(marker.Tile.Y);
				packet.Write((int)marker.Type);
			}
			packet.Send(recipient);
			offset += count;
		} while (offset < snapshot.Length);
		if (Mod.Logger.IsDebugEnabled)
			Mod.Logger.Debug($"PylonIndex send peer={recipient} count={snapshot.Length}");
	}

	internal void ReceivePylonIndex(BinaryReader reader)
	{
		if (reader.ReadBoolean())
			_incomingPylons.Clear();
		bool last = reader.ReadBoolean();
		int count = reader.ReadUInt16();
		if (count > PylonsPerPacket)
			throw new InvalidDataException("Invalid pylon index packet size.");
		for (int i = 0; i < count; i++)
		{
			GlobalTilePosition tile = new(reader.ReadInt64(), reader.ReadInt32());
			_incomingPylons.Add(new PylonMarker(tile, (TeleportPylonType)reader.ReadInt32()));
		}
		if (last)
		{
			_mapPylons = _incomingPylons.ToArray();
			if (Mod.Logger.IsDebugEnabled)
				Mod.Logger.Debug($"PylonIndex receive peer={Main.myPlayer} count={_mapPylons.Length}");
		}
	}
}
