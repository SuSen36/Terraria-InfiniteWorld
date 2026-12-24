using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using MagicStorage.Items;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.Systems;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Compat;

// PortableAccess、PortableCraftingAccess 等均继承 Locator。只给这些物品附加状态。
[ExtendsFromMod(MagicStorageCompat.ModName)]
public sealed class MagicStorageLocator : GlobalItem
{
	private Dictionary<int, GlobalTilePosition> _targets = new();
	private int? _projectedWorld;
	private Point16 _lastPoint = Point16.NegativeOne;

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "locationsByWorld")]
	private static extern ref Dictionary<string, Point16> Locations(Locator locator);

	public override bool InstancePerEntity => true;

	public override bool IsLoadingEnabled(Mod mod) => ModLoader.TryGetMod(MagicStorageCompat.ModName, out Mod storage)
		&& storage.Version == MagicStorageCompat.SupportedVersion;

	public override bool AppliesToEntity(Item entity, bool lateInstantiation) => lateInstantiation && entity.ModItem is Locator;

	public override GlobalItem Clone(Item from, Item to)
	{
		MagicStorageLocator copy = (MagicStorageLocator)base.Clone(from, to);
		copy._targets = new(_targets);
		// 原模组按引用克隆字典；投影副本时不能改写原物品在该世界的位置。
		if (from.ModItem is Locator source && to.ModItem is Locator destination && !ReferenceEquals(source, destination))
			Locations(destination) = new(Locations(source));
		return copy;
	}

	internal static void ProjectItem(Item item, (ActiveWindow Previous, ActiveWindow Next) move)
	{
		if (item?.ModItem is Locator locator && item.TryGetGlobalItem(out MagicStorageLocator state))
			state.Project(locator, move);
	}

	private void Project(Locator locator, (ActiveWindow Previous, ActiveWindow Next) move)
	{
		int world = Main.worldID;
		Point16 point = locator.Location;
		bool known = _targets.TryGetValue(world, out GlobalTilePosition target);
		// 自己投影出的 NegativeOne 表示暂时离窗，不等于玩家解除了链接。
		if (!known || (_projectedWorld == world && point != _lastPoint))
		{
			if (point.Y > 0 && move.Previous.ContainsLocal(point.X, point.Y))
			{
				target = new GlobalTilePosition(move.Previous.ToGlobalX(point.X), point.Y);
				_targets[world] = target;
				known = true;
			}
			else if (known)
			{
				_targets.Remove(world);
				known = false;
			}
		}
		Point16 projected = known && move.Next.ContainsGlobal(target.X, target.Y)
			? new Point16(move.Next.ToLocalX(target.X), target.Y) : Point16.NegativeOne;
		if (point != projected)
			locator.Location = projected;
		_projectedWorld = world;
		_lastPoint = projected;
	}

	public override void UpdateInventory(Item item, Player player)
	{
		if (ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window))
			Project((Locator)item.ModItem, (window, window));
	}

	public override void SaveData(Item item, TagCompound tag)
	{
		if (ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window))
			Project((Locator)item.ModItem, (window, window));
		List<TagCompound> entries = new(_targets.Count);
		foreach ((int world, GlobalTilePosition target) in _targets)
			entries.Add(new TagCompound { ["world"] = world, ["x"] = target.X, ["y"] = target.Y });
		if (entries.Count != 0)
			tag["targets"] = entries;
	}

	public override void LoadData(Item item, TagCompound tag)
	{
		_targets.Clear();
		_projectedWorld = null;
		foreach (TagCompound entry in tag.GetList<TagCompound>("targets"))
			_targets[entry.GetInt("world")] = new GlobalTilePosition(entry.GetLong("x"), entry.GetInt("y"));
	}

	public override void NetSend(Item item, BinaryWriter writer)
	{
		if (ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window))
			Project((Locator)item.ModItem, (window, window));
		bool linked = _targets.TryGetValue(Main.worldID, out GlobalTilePosition target);
		writer.Write(linked);
		if (linked)
		{
			writer.Write(target.X);
			writer.Write(target.Y);
		}
	}

	public override void NetReceive(Item item, BinaryReader reader)
	{
		_projectedWorld = null;
		if (reader.ReadBoolean())
		{
			_targets[Main.worldID] = new GlobalTilePosition(reader.ReadInt64(), reader.ReadInt32());
			if (ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window))
				Project((Locator)item.ModItem, (window, window));
		}
		else
			_targets.Remove(Main.worldID);
	}
}
