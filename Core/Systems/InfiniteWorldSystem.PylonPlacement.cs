using System;
using System.Runtime.CompilerServices;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.GameContent.Tile_Entities;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private const int MinimumPylonSpacing = 169;

	public sealed class VanillaPylonPlacement : GlobalPylon
	{
		public override bool? PreCanPlacePylon(int x, int y, int tileType, TeleportPylonType pylonType)
		{
			InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
			bool? allowed = null;
			if (tileType == TileID.TeleportationPylon && world.IsInfiniteWorld)
			{
				// TileObject.CanPlace传物品锚点；服务端NetPlaceEntityAttempt传已铺图格的实体左上角。
				Point16 topLeft = new(x, y);
				if (Main.netMode != NetmodeID.Server || Main.tile[x, y] is not { HasTile: true, TileType: TileID.TeleportationPylon })
					TileObjectData.OriginToTopLeft(tileType, (int)pylonType, ref topLeft);
				allowed = world.CanPlaceVanillaPylon(topLeft, pylonType);
			}
			return allowed;
		}
	}

	private bool CanPlaceVanillaPylon(Point16 position, TeleportPylonType type)
	{
		TileObjectData data = TileObjectData.GetTileData(TileID.TeleportationPylon, (int)type);
		bool allowed = false;
		if (_initialized && _window is ActiveWindow window && window.ContainsLocal(position.X, position.Y) &&
			window.ContainsLocal(position.X + data.Width - 1, position.Y + data.Height - 1))
		{
			// 同帧拆放或连续收到两个放置包时，不能等下一次世界更新才对账。
			if (!UsesRemoteWindowState && _pylonsDirty)
				RefreshPylonIndex();
			allowed = !HasNearbyPylon(window.ToGlobalX(position.X), type);
		}
		return allowed;
	}

	private bool HasNearbyPylon(long globalX, TeleportPylonType type)
	{
		// 双端共用全局索引的有序快照。只找开区间内的同型塔，端点相距恰好169格时可放。
		ReadOnlySpan<PylonMarker> markers = MapPylons;
		Int128 left = (Int128)globalX - MinimumPylonSpacing;
		Int128 right = (Int128)globalX + MinimumPylonSpacing;
		int low = 0;
		int high = markers.Length;
		while (low < high)
		{
			int mid = low + (high - low) / 2;
			if (markers[mid].Tile.X <= left)
				low = mid + 1;
			else
				high = mid;
		}
		bool found = false;
		for (int i = low; i < markers.Length && markers[i].Tile.X < right; i++)
		{
			if (markers[i].Type != type) continue;
			found = true;
			break;
		}
		return found;
	}

	[UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "RejectPlacementFromNet")]
	private static extern void RejectPylonPlacement(TETeleportationPylon owner, int x, int y);

	private int PlaceVanillaPylon(On_TETeleportationPylon.orig_Place orig, int x, int y)
	{
		int id;
		// 常规网络拒绝在PreCanPlacePylon完成，否则原版会把Place返回值当成有效实体ID广播。
		if (!UsesRemoteWindowState && IsInfiniteWorld && _initialized &&
			Main.tile[x, y] is { HasTile: true, TileType: TileID.TeleportationPylon } tile && TileObjectData.IsTopLeft(tile) &&
			!CanPlaceVanillaPylon(new Point16(x, y), (TeleportPylonType)TETeleportationPylon.GetPylonStyleFromTile(tile)))
		{
			// 直接调用Place的入口也不能绕过间距；重入时不能拆掉已经存在的实体。
			id = TETeleportationPylon.Find(x, y);
			if (id == -1)
				RejectPylonPlacement(null, x, y);
		}
		else
			id = orig(x, y);
		return id;
	}
}
