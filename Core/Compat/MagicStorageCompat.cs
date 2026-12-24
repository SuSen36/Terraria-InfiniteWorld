#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MagicStorage;
using MagicStorage.Components;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.World;
using ComponentManager = MagicStorage.Components.TEStorageCenter.ConnectedComponentManager;

namespace TerrariaInfiniteWorld.Core.Compat;

/// <summary>只保存组件指向中心的边。反向索引由 Magic Storage 自己分类、去重并重建。</summary>
[ExtendsFromMod(ModName)]
internal sealed class MagicStorageCompat : ILoadable
{
	internal const string ModName = "MagicStorage";
	internal static readonly Version SupportedVersion = new(0, 7, 0, 11);
	internal static MagicStorageCompat? Instance { get; private set; }
	private const string LinkKey = "infiniteStorageCenter";
	private const string WorldLinksKey = "infiniteStorageLinks";
	private sealed record Link(long X, int Y);
	private readonly ConditionalWeakTable<TileEntity, Link> _outside = new();
	private readonly List<TileEntity> _projected = new();
	private readonly HashSet<Point16> _restoredCenters = new();
	private readonly List<TileEntity> _legacyComponents = new();
	private readonly List<(TileEntity Center, Point16 Location)> _clientDeferred = new();
	private IList<TagCompound>? _worldLinks;
	private bool _moving;

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "storageAccess")]
	private static extern ref Point16 Access(StoragePlayer player);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Reset")]
	private static extern void Reset(ComponentManager manager);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "DeferLinking")]
	private static extern void DeferLinking(ComponentManager manager, Point16 location);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_foundHeart")]
	private static extern ref Point16 FoundHeart(ComponentManager manager);

	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Obsolete_storageUnits")]
	private static extern List<Point16> LegacyUnits(TEStorageCenter center);

	[ThreadStatic] private static bool _reindexing;
	private delegate void SendUpdate(int id, Point16 position);
	private delegate void SendUpdateHook(SendUpdate original, int id, Point16 position);

	public void Load(Mod mod)
	{
		if (!ModLoader.TryGetMod(ModName, out Mod storage) || storage.Version != SupportedVersion)
			mod.Logger.Warn($"Magic Storage compatibility disabled: expected {SupportedVersion}, found {storage?.Version}.");
		else if (Instance == null)
		{
			// Link 会立即发包。布局提交前不能向客户端发送新坐标，也不应重发整个存储网络。
			if (Main.dedServ)
			{
				SendUpdate send = NetHelper.SendTEUpdate;
				MonoModHooks.Add(send.Method, new SendUpdateHook(SendUnlessReindexing));
			}
			Instance = this;
		}

		static void SendUnlessReindexing(SendUpdate original, int id, Point16 position)
		{
			if (!_reindexing)
				original(id, position);
		}
	}

	public void Unload() => Instance = null;

	internal void ClearWorld()
	{
		_outside.Clear();
		_projected.Clear();
		_legacyComponents.Clear();
		_clientDeferred.Clear();
		_restoredCenters.Clear();
		_moving = false;
		_worldLinks = null;
	}

	internal void BeforeMove(ActiveWindow previous, ActiveWindow next)
	{
		_projected.Clear();
		_legacyComponents.Clear();
		_clientDeferred.Clear();
		_restoredCenters.Clear();
		_moving = true;
		if (!Main.dedServ && Main.LocalPlayer.TryGetModPlayer(out StoragePlayer player)
			&& player.ViewingStorage() is { Y: > 0 } access && previous.ContainsLocal(access.X, access.Y))
		{
			long x = previous.ToGlobalX(access.X);
			if (next.ContainsGlobal(x, access.Y))
				Access(player) = new Point16(next.ToLocalX(x), access.Y);
			else
				player.CloseStorage(); // 仍能用旧布局释放心脏上的访问锁。
		}
		foreach (Player playerWithItems in Main.ActivePlayers)
			foreach (Item item in playerWithItems.inventory)
				MagicStorageLocator.ProjectItem(item, (previous, next));
		if (!Main.dedServ)
			MagicStorageLocator.ProjectItem(Main.mouseItem, (previous, next));
	}

	private Link? ReadLink(TEStorageComponent component, ActiveWindow window)
	{
		Point16 point = component.StorageCenter;
		Link? link = null;
		if (point.Y > 0 && window.ContainsLocal(point.X, point.Y))
		{
			_outside.Remove(component);
			link = new Link(window.ToGlobalX(point.X), point.Y);
		}
		else if (point == Point16.NegativeOne)
			_outside.TryGetValue(component, out link);
		return link;
	}

	internal void Remap(TileEntity entity, (ActiveWindow Previous, ActiveWindow Next) move)
	{
		if (entity is TEStorageComponent component)
		{
			if (component is not TEStorageHeart)
			{
				Link? link = ReadLink(component, move.Previous);
				Project(component, (link, move.Next));
			}
			if (Main.netMode == NetmodeID.MultiplayerClient && component is TEStorageCenter center && center.ComponentManager.Count != 0)
				CaptureDeferred(center, move);
			_projected.Add(component);
		}
	}

	private void CaptureDeferred(TEStorageCenter center, (ActiveWindow Previous, ActiveWindow Next) move)
	{
		// 客户端可能只收到中心，组件所在的 section 尚未到达。Save 不会像 GetAllComponents 那样触发即时解析。
		TagCompound network = new();
		center.ComponentManager.Save(network);
		foreach (Point16 point in network.GetCompound("components").GetList<Point16>("locations"))
		{
			if (point.Y <= 0 || !move.Previous.ContainsLocal(point.X, point.Y))
				continue;
			long x = move.Previous.ToGlobalX(point.X);
			if (move.Next.ContainsGlobal(x, point.Y))
				_clientDeferred.Add((center, new Point16(move.Next.ToLocalX(x), point.Y)));
		}
	}

	private void Project(TEStorageComponent component, (Link? Link, ActiveWindow Window) target)
	{
		_outside.Remove(component);
		Point16 position = Point16.NegativeOne;
		if (target.Link is Link link)
		{
			if (target.Window.ContainsGlobal(link.X, link.Y))
				position = new Point16(target.Window.ToLocalX(link.X), link.Y);
			else
				_outside.Add(component, link);
		}
		component.StorageCenter = position;
	}

	internal void SaveEntity(TileEntity entity, (TagCompound Tag, ActiveWindow Window) snapshot)
	{
		if (entity is TEStorageComponent component and not TEStorageHeart)
		{
			Link? link = ReadLink(component, snapshot.Window);
			if (link != null)
				snapshot.Tag[LinkKey] = new TagCompound { ["x"] = link.X, ["y"] = link.Y };
		}
	}

	internal void PrepareLoad(TileEntity entity, TagCompound data)
	{
		// 原生 LoadData 会按旧 local 坐标立即查 ByPosition 并反向改写其它实体。
		// 只剥离克隆中的派生索引；物品、权限、合成站等仍由原模组读取。
		if (entity is TEStorageCenter)
		{
			data.Remove("networkMeta");
			data.Remove("StorageUnits");
			data.Remove("RemoteAccesses");
			data.Remove("EnvironmentAccesses");
			if (entity is TERemoteAccess)
				data["Locator"] = new TagCompound { ["X"] = (short)-1, ["Y"] = (short)-1 };
		}
	}

	internal void RestoreEntity(TileEntity entity, (TagCompound Tag, ActiveWindow Window) snapshot)
	{
		if (entity is TEStorageComponent component)
		{
			if (component is not TEStorageHeart && snapshot.Tag.TryGet(LinkKey, out TagCompound saved))
				Project(component, (new Link(saved.GetLong("x"), saved.GetInt("y")), snapshot.Window));
			else if (component is not TEStorageCenter && component.StorageCenter.Y > 0)
				_legacyComponents.Add(component);
			if (_moving && Main.netMode == NetmodeID.Server && component is not TEStorageHeart && component.StorageCenter.Y > 0)
				_restoredCenters.Add(component.StorageCenter);
			_projected.Add(component);
		}
	}

	// 活动区由 tML 自己保存，不经过 chunk 的 RestoreEntity。补记离窗边和依赖加载顺序的远程访问点。
	internal void SaveWorld(TagCompound tag, ActiveWindow window)
	{
		List<TagCompound> links = new();
		foreach (TileEntity entity in TileEntity.ByID.Values)
		{
			if (entity is not TEStorageComponent component || (component is not TERemoteAccess && !_outside.TryGetValue(component, out _)))
				continue;
			Point16 source = component.Position;
			if (window.ContainsLocal(source.X, source.Y) && ReadLink(component, window) is Link link)
				links.Add(new TagCompound { ["sourceX"] = window.ToGlobalX(source.X), ["sourceY"] = source.Y, ["x"] = link.X, ["y"] = link.Y });
		}
		if (links.Count != 0)
			tag[WorldLinksKey] = links;
	}

	internal void LoadWorld(TagCompound tag) => _worldLinks = tag.GetList<TagCompound>(WorldLinksKey);

	internal void FinishWorldLoad(ActiveWindow window)
	{
		if (_worldLinks != null)
		{
			foreach (TagCompound saved in _worldLinks)
			{
				long x = saved.GetLong("sourceX");
				int y = saved.GetShort("sourceY");
				if (!window.ContainsGlobal(x, y))
					continue;
				Point16 source = new(window.ToLocalX(x), y);
				if (!TileEntity.ByPosition.TryGetValue(source, out TileEntity entity) || entity is not TEStorageComponent component || component is TEStorageHeart)
					continue;
				Project(component, (new Link(saved.GetLong("x"), saved.GetInt("y")), window));
			}
			// 远程访问点自身也是中心；重建时必须连同它已有的下游单元一起处理。
			foreach (TileEntity entity in TileEntity.ByID.Values)
				if (entity is TEStorageComponent)
					_projected.Add(entity);
			_worldLinks = null;
			RebuildLinks();
		}
	}

	internal void RebuildLinks()
	{
		// 旧 chunk 未记录原布局，不能用旧 local 绑定同坐标的另一座仓库。只沿原模组的实际连接器查找。
		foreach (TEStorageComponent component in _legacyComponents)
			component.StorageCenter = TEStorageComponent.FindStorageCenter(component.Position);
		_legacyComponents.Clear();
		// 所有 Position 已注册后再接线，避免先加载中心或先加载单元产生不同结果。
		foreach (TileEntity entity in _projected)
		{
			if (entity is not TEStorageCenter center)
				continue;
			Reset(center.ComponentManager);
			LegacyUnits(center).Clear();
			FoundHeart(center.ComponentManager) = center.StorageCenter;
		}
		foreach ((TileEntity center, Point16 location) in _clientDeferred)
		{
			if (!TileEntity.ByPosition.ContainsKey(location))
				DeferLinking(((TEStorageCenter)center).ComponentManager, location);
		}
		_clientDeferred.Clear();
		_reindexing = true;
		try
		{
			foreach (TileEntity entity in _projected)
			{
				if (entity is not TEStorageComponent component || component is TEStorageHeart || component.StorageCenter == Point16.NegativeOne)
					continue;
				if (component.GetLocalCenter() is TEStorageCenter center && center != component && (component is not TERemoteAccess || center is TEStorageHeart))
					center.ComponentManager.LinkIfNotExists(component);
			}
		}
		finally
		{
			_reindexing = false;
			_moving = false;
			_projected.Clear();
		}
	}

	internal void SyncRestoredCenters()
	{
		// 回窗的子组件由 section 发送；已留在客户端的中心则需要补发新索引。
		foreach (Point16 position in _restoredCenters)
		{
			if (TileEntity.ByPosition.TryGetValue(position, out TileEntity entity) && entity is TEStorageCenter)
				NetHelper.SendTEUpdate(entity.ID, position);
		}
		_restoredCenters.Clear();
	}
}
