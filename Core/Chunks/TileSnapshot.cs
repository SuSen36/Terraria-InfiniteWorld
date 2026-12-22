namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 图格（Tile）的轻量级值类型快照，用于在 chunk 中存储图格状态。
/// 包含图格类型、墙壁、液体、电线、制动器、可见性等所有原版属性。
/// </summary>
public struct TileSnapshot
{
    public bool HasTile { get; set; }

    public bool CheckingLiquid { get; set; }

    public ushort TileType { get; set; }

    public ushort WallType { get; set; }

    public short FrameX { get; set; }

    public short FrameY { get; set; }

    public byte TileFrameNumber { get; set; }

    public byte TileColor { get; set; }

    public byte WallColor { get; set; }

    public byte LiquidAmount { get; set; }

    // 与 Tile.LiquidType 同值。是否有液体只由 LiquidAmount 决定，干格也可能保留类型。
    public ushort LiquidType { get; set; }

    public byte Slope { get; set; }

    public bool SkipLiquid { get; set; }

    public bool HalfBlock { get; set; }

    public bool WireRed { get; set; }

    public bool WireBlue { get; set; }

    public bool WireGreen { get; set; }

    public bool WireYellow { get; set; }

    public bool Actuator { get; set; }

    public bool Inactive { get; set; }

    public bool InvisibleBlock { get; set; }

    public bool InvisibleWall { get; set; }

    public bool FullbrightBlock { get; set; }

    public bool FullbrightWall { get; set; }

    // 与原版相同，墙帧坐标以36像素为单位。清墙后仍保留帧。
    public ushort WallFrameBits { get; set; }

    public bool IsAir => !HasTile && WallType == 0 && LiquidAmount == 0 && !WireRed && !WireBlue && !WireGreen && !WireYellow;
}