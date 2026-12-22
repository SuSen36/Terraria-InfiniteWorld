using System.IO;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// Terraria.Tile ↔ TileSnapshot 双向转换适配器。
/// 保留液体原始 ID，修正人体模型容器帧。
/// </summary>
internal static class TileSnapshotAdapter
{
	internal static readonly int MaxLiquidType = DetectMaxLiquidType();

	private static int DetectMaxLiquidType()
	{
		// 只接受可连续往返、且不会占用任一更新标志的 ID。快照最多表示 ushort。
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
		tile.ClearEverything();
		tile.HasTile = snapshot.HasTile;
		tile.CheckingLiquid = snapshot.CheckingLiquid;
		tile.SkipLiquid = snapshot.SkipLiquid;
		tile.TileType = snapshot.TileType;
		tile.WallType = snapshot.WallType;
		tile.WallFrameNumber = snapshot.WallFrameBits & 3;
		tile.WallFrameX = ((snapshot.WallFrameBits >> 2) & 15) * 36;
		tile.WallFrameY = ((snapshot.WallFrameBits >> 6) & 7) * 36;
		tile.TileFrameNumber = snapshot.TileFrameNumber;
		tile.TileFrameX = snapshot.FrameX;
		tile.TileFrameY = snapshot.FrameY;
		tile.TileColor = snapshot.TileColor;
		tile.WallColor = snapshot.WallColor;
		tile.LiquidAmount = snapshot.LiquidAmount;
		tile.LiquidType = snapshot.LiquidType;
		tile.IsHalfBlock = snapshot.HalfBlock;
		tile.Slope = (SlopeType)snapshot.Slope;
		tile.RedWire = snapshot.WireRed;
		tile.BlueWire = snapshot.WireBlue;
		tile.GreenWire = snapshot.WireGreen;
		tile.YellowWire = snapshot.WireYellow;
		tile.HasActuator = snapshot.Actuator;
		tile.IsActuated = snapshot.Inactive;
		tile.IsTileInvisible = snapshot.InvisibleBlock;
		tile.IsWallInvisible = snapshot.InvisibleWall;
		tile.IsTileFullbright = snapshot.FullbrightBlock;
		tile.IsWallFullbright = snapshot.FullbrightWall;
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
