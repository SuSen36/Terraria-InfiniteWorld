using System.IO;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// Terraria.Tile ↔ TileSnapshot双向转换适配器。
/// 保留液体原始ID，修正人体模型容器帧。
/// </summary>
internal static class TileSnapshotAdapter
{
	internal static readonly int MaxLiquidType = DetectMaxLiquidType();

	private static int DetectMaxLiquidType()
	{
		// 只接受可连续往返、且不会占用任一更新标志的ID。快照最多表示ushort。
		int type = 0;
		for (; type <= ushort.MaxValue; type++)
		{
			LiquidData clear = new() { LiquidType = type };
			LiquidData skip = new() { SkipLiquid = true, LiquidType = type };
			LiquidData checking = new() { CheckingLiquid = true, LiquidType = type };
			LiquidData both = new() { SkipLiquid = true, CheckingLiquid = true, LiquidType = type };
			if (clear.LiquidType != type || clear.SkipLiquid || clear.CheckingLiquid ||
				skip.LiquidType != type || !skip.SkipLiquid || skip.CheckingLiquid ||
				checking.LiquidType != type || checking.SkipLiquid || !checking.CheckingLiquid ||
				both.LiquidType != type || !both.SkipLiquid || !both.CheckingLiquid)
				break;
		}
		if (type <= LiquidID.Shimmer)
			throw new InvalidDataException("LiquidData cannot represent all vanilla liquid IDs independently of update flags.");
		return type - 1;
	}

	public static TileSnapshot Capture(Tile tile)
	{
		short frameX = tile.TileFrameX;
		if (ShouldUseVanillaContainerFrame(tile))
		{
			frameX %= 100;
		}

		return new TileSnapshot
		{
			HasTile = tile.HasTile,
			CheckingLiquid = tile.CheckingLiquid,
			SkipLiquid = tile.SkipLiquid,
			TileType = tile.TileType,
			WallType = tile.WallType,
			WallFrameBits = (ushort)(tile.WallFrameNumber | (tile.WallFrameX / 36 << 2) | (tile.WallFrameY / 36 << 6)),
			FrameX = frameX,
			TileFrameNumber = (byte)tile.TileFrameNumber,
			FrameY = tile.TileFrameY,
			TileColor = tile.TileColor,
			WallColor = tile.WallColor,
			LiquidAmount = tile.LiquidAmount,
			LiquidType = checked((ushort)tile.LiquidType),
			Slope = (byte)tile.Slope,
			HalfBlock = tile.IsHalfBlock,
			WireRed = tile.RedWire,
			WireBlue = tile.BlueWire,
			WireGreen = tile.GreenWire,
			WireYellow = tile.YellowWire,
			Actuator = tile.HasActuator,
			Inactive = tile.IsActuated,
			InvisibleBlock = tile.IsTileInvisible,
			InvisibleWall = tile.IsWallInvisible,
			FullbrightBlock = tile.IsTileFullbright,
			FullbrightWall = tile.IsWallFullbright
		};
	}

	public static void Apply(Tile tile, TileSnapshot snapshot)
	{
		// 越界写入可能截断，必须在清格前拒绝。
		if (snapshot.LiquidType > MaxLiquidType)
			throw new InvalidDataException($"Liquid ID {snapshot.LiquidType} exceeds this engine's tile capacity.");
		// 保留tML对所有已注册TileData的清理；原版五个平面在局部组装后各写一次。
		tile.ClearEverything();
		tile.Get<LiquidData>() = new LiquidData
		{
			CheckingLiquid = snapshot.CheckingLiquid,
			SkipLiquid = snapshot.SkipLiquid,
			Amount = snapshot.LiquidAmount,
			LiquidType = snapshot.LiquidType
		};
		tile.Get<WallTypeData>() = new WallTypeData { Type = snapshot.WallType };
		tile.Get<TileTypeData>() = new TileTypeData { Type = snapshot.TileType };
		tile.Get<TileWallWireStateData>() = new TileWallWireStateData
		{
			HasTile = snapshot.HasTile,
			WallFrameNumber = snapshot.WallFrameBits & 3,
			WallFrameX = ((snapshot.WallFrameBits >> 2) & 15) * 36,
			WallFrameY = ((snapshot.WallFrameBits >> 6) & 7) * 36,
			TileFrameNumber = snapshot.TileFrameNumber,
			TileFrameX = snapshot.FrameX,
			TileFrameY = snapshot.FrameY,
			TileColor = snapshot.TileColor,
			WallColor = snapshot.WallColor,
			IsHalfBlock = snapshot.HalfBlock,
			Slope = (SlopeType)snapshot.Slope,
			RedWire = snapshot.WireRed,
			BlueWire = snapshot.WireBlue,
			GreenWire = snapshot.WireGreen,
			YellowWire = snapshot.WireYellow,
			HasActuator = snapshot.Actuator,
			IsActuated = snapshot.Inactive
		};
		tile.Get<TileWallBrightnessInvisibilityData>() = new TileWallBrightnessInvisibilityData
		{
			IsTileInvisible = snapshot.InvisibleBlock,
			IsWallInvisible = snapshot.InvisibleWall,
			IsTileFullbright = snapshot.FullbrightBlock,
			IsWallFullbright = snapshot.FullbrightWall
		};
	}

	private static bool ShouldUseVanillaContainerFrame(Tile tile)
	{
		if (!tile.HasTile || (tile.TileType != TileID.Mannequin && tile.TileType != TileID.Womannequin))
		{
			return false;
		}

		int slot = tile.TileFrameX / 100;
		int position = tile.TileFrameY / 18;
		return HasModArmor(slot, position);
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
}
