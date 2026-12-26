using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class DecorationFraming
{
    private const int MossFrameSalt = 0x4D47;
    private const int GemFrameSalt = 0x474D;
    private static readonly byte[,] WallPhlebasVariants = { { 1, 3, 1 }, { 0, 2, 0 }, { 1, 1, 3 }, { 0, 0, 2 } };

    internal static void FrameGenerationWall(this PassLayer inputLayer, int x, int y)
    {
        int width = inputLayer._settings.Width, height = inputLayer._settings.Height;
        int stride = inputLayer._geometry.Height;
        TileSnapshot[]? tiles = null;
        int center = 0;
        // 九格刷帧的四邻最远到中心外两格。只借用已加载的整块，不能提前读取中心或无墙格的邻居。
        if (x >= 2 && x < width - 2 && y >= 2 && y < height - 2)
        {
            (int colSlot, int colCell) = inputLayer._columnIndex[x];
            (int rowSlot, int rowCell) = inputLayer._rowIndex[y];
            if (colCell >= 2 * stride && colCell < (inputLayer._geometry.Width - 2) * stride && rowCell >= 2 && rowCell < stride - 2)
            {
                JungleBlock? page = inputLayer._blocks[inputLayer.BufferSlot(colSlot + rowSlot)];
                // 邻页第一次写入会切换到试画副本，不能继续用旧数组求后续墙帧。
                if (inputLayer.TargetSlot < 0 || page is { IsTrial: true }) tiles = page?.Tiles;
                center = colCell + rowCell;
            }
        }
        for (int col = x - 1; col <= x + 1; col++)
        {
            if (col <= 0 || col >= width - 1) continue;
            int column = center + (col - x) * stride;
            for (int row = y - 1; row <= y + 1; row++)
            {
                if (row <= 0 || row >= height - 1) continue;
                int index = column + (row - y);
                ref TileSnapshot t = ref (tiles != null ? ref tiles[index] : ref inputLayer.Cell(col, row));
                if (t.WallType == 0)
                {
                    if (t.WallColor == 0 && !t.FullbrightWall && !t.InvisibleWall) continue;
                    ref TileSnapshot cleared = ref inputLayer.Cell(col, row, true);
                    cleared.WallColor = 0;
                    cleared.FullbrightWall = cleared.InvisibleWall = false;
                    continue;
                }
                int mask = tiles != null
                    ? (Connects(in tiles[index - 1]) ? 1 : 0) | (Connects(in tiles[index - stride]) ? 2 : 0) |
                      (Connects(in tiles[index + stride]) ? 4 : 0) | (Connects(in tiles[index + 1]) ? 8 : 0)
                    : (Connects(in inputLayer.Cell(col, row - 1)) ? 1 : 0) | (Connects(in inputLayer.Cell(col - 1, row)) ? 2 : 0) |
                      (Connects(in inputLayer.Cell(col + 1, row)) ? 4 : 0) | (Connects(in inputLayer.Cell(col, row + 1)) ? 8 : 0);
                int variant = t.WallFrameBits & 3;
                if (t.WallType is 146 or 147 or 167 or 179) variant = WallPhlebasVariants[row % 4, ChunkGeometry.FloorMod(inputLayer.PlantGlobalX(col), 3)];
                else if (t.WallType is 185 or 224 or 274 or (>= 323 and <= 330)) variant = (col & 1) + 2 * (row & 1);
                else if (col == x && row == y)
                {
                    variant = inputLayer._random.Next(3);
                    if (t.WallType == 21 && inputLayer._random.Next(2) == 0) variant = 2;
                }
                ushort bits = DesertWallFrame(mask, mask == 15 ? inputLayer.PlantGlobalX(col) : col, row, variant);
                if (t.WallFrameBits != bits) inputLayer.Cell(col, row, true).WallFrameBits = bits;
            }
        }

        static bool Connects(in TileSnapshot near) =>
            !near.InvisibleWall && (near.WallType != 0 || near.HasTile && near.TileType == 54);
    }

    internal static void FrameLateDecoration(this PassLayer inputLayer, int x, int y, int material)
    {
        if (material == 165) inputLayer.CheckTight(x, y);
        else if (material == 178) inputLayer.FrameDecorationGem(x, y);
        else if (material == 184) inputLayer.FrameLateMoss(x, y);
        else if (material == 185) LateGrowth.FrameSmallPile(inputLayer, (x, y));
        else if (!inputLayer._destroyingPile) inputLayer.CheckLargePile(x, y);
    }

    internal static void FrameLateMoss(this PassLayer inputLayer, int x, int y)
    {
        for (int side = 0; side <= 4; side++)
        {
            if (side == 4) { inputLayer.KillDecorationTile(x, y); break; }
            TileSnapshot support = side switch { 0 => inputLayer.Cell(x, y + 1), 1 => inputLayer.Cell(x, y - 1), 2 => inputLayer.Cell(x - 1, y), _ => inputLayer.Cell(x + 1, y) };
            if (!support.HasTile || side == 0 && (support.HalfBlock || support.Slope is 1 or 2) || side == 1 && support.Slope is 3 or 4) continue;
            int color = support.TileType switch { 179 or 512 => 0, 180 or 513 => 1, 181 or 514 => 2, 182 or 515 => 3, 183 or 516 => 4, 381 or 517 => 5, 534 or 535 => 6, 536 or 537 => 7, 539 or 540 => 8, 625 or 626 => 9, 627 or 628 => 10, _ => -1 };
            if (color < 0) continue;
            ref TileSnapshot moss = ref inputLayer.Cell(x, y, true);
            moss.FrameX = (short)(22 * color);
            if (moss.FrameY < side * 54 || moss.FrameY > side * 54 + 36)
            {
                ChunkRandomState source = new(inputLayer.Region.Settings.Seed, inputLayer.PlantGlobalX(x));
                moss.FrameY = (short)(side * 54 + source.HashRange(y, MossFrameSalt, 0, 3) * 18);
            }
            break;
        }
    }

    internal static void FrameDecorationGem(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot above = inputLayer.Cell(x, y - 1), below = inputLayer.Cell(x, y + 1), left = inputLayer.Cell(x - 1, y), right = inputLayer.Cell(x + 1, y);
        int start = -1;
        if (Attached(below) && !below.HalfBlock && below.Slope is not (1 or 2)) start = 0;
        else if (Attached(left) && !left.HalfBlock && left.Slope is not (1 or 3) && !inputLayer._settings.DecorationRules.IsClosedDoor(left.TileType)) start = 108;
        else if (Attached(right) && !right.HalfBlock && right.Slope is not (2 or 4) && !inputLayer._settings.DecorationRules.IsClosedDoor(right.TileType)) start = 162;
        else if (Attached(above) && above.Slope is not (3 or 4)) start = 54;
        // 原版对裸露宝石先抽帧，再检查支撑和旧帧。微型群系的后续笔触共用本次放置的随机源。
        int variant = inputLayer._version == ChunkGenerator.RegionalMicroBiomesVersion ? inputLayer.FrameRandom.Next(3) : -1;
        int frame = inputLayer.Cell(x, y).FrameY;
        if (start < 0) inputLayer.KillDecorationTile(x, y);
        else if (frame < start || frame > start + 36)
        {
            if (variant < 0)
                variant = new ChunkRandomState(inputLayer.Region.Settings.Seed, inputLayer.PlantGlobalX(x)).HashRange(y, GemFrameSalt, 0, 3);
            inputLayer.Cell(x, y, true).FrameY = (short)(start + variant * 18);
        }

        bool Attached(TileSnapshot tile) => tile.HasTile && !tile.Inactive && inputLayer.DecorationMaterialSolid(tile.TileType);
    }

    internal static bool DecorationSolid(this PassLayer inputLayer, int x, int y)
    {
        ref readonly TileSnapshot tile = ref inputLayer.Cell(x, y);
        return inputLayer.DecorationMaterialSolid(tile.TileType) && tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0;
    }

    internal static bool DecorationMaterialSolid(this PassLayer inputLayer, ushort type)
    {
        if (inputLayer._latePassSolid != null) return inputLayer._latePassSolid[type] && !inputLayer._settings.StructureRules.IsSolidTop(type);
        bool solid = type switch
        {
            190 or 192 or 225 => true,
            162 or 229 or 232 => false,
            56 when inputLayer._settings.Good => false,
            _ => SolidGenerationMaterial(type)
        };
        return solid && (inputLayer._region[ChunkGenerator.RegionalDungeonVersion]?.Dungeon is not { } dungeon || type != dungeon.CrackedType);
    }

    internal static void FrameDecorationGeyser(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot part = inputLayer.Cell(x, y);
        int style = part.FrameX / 36;
        int left = x - part.FrameX / 18 % 2;
        bool intact = true, floor = true, ceiling = true;
        for (int col = left; col <= left + 1; col++)
        {
            TileSnapshot segment = inputLayer.Cell(col, y), lower = inputLayer.Cell(col, y + 1), upper = inputLayer.Cell(col, y - 1);
            intact &= segment.HasTile && segment.TileType == 443 && segment.FrameX == style * 36 + (col - left) * 18 && segment.FrameY == 0;
            floor &= lower.HasTile && !lower.Inactive && (inputLayer.DecorationMaterialSolid(lower.TileType) && (!lower.HalfBlock && lower.Slope == 0 && inputLayer._settings.StructureRules.AllowsAttachment(lower.TileType) || lower.Slope is 3 or 4) || inputLayer._settings.DecorationRules.Platforms[lower.TileType] && ((!lower.HalfBlock && lower.FrameX / 18 <= 7) || lower.FrameX / 18 is >= 12 and <= 16 or >= 25 and <= 26) || inputLayer._settings.DecorationRules.SolidTops[lower.TileType] && !inputLayer._settings.DecorationRules.Platforms[lower.TileType]);
            ceiling &= upper.HasTile && !upper.Inactive && upper.Slope is not (3 or 4) && !inputLayer._settings.DecorationRules.NotReallySolid[upper.TileType] && (inputLayer.DecorationMaterialSolid(upper.TileType) || upper.HalfBlock || upper.Slope is 1 or 2);
        }
        if (intact && (floor || ceiling))
        {
            int frame = floor ? style / 2 * 36 : (style - 2) / 2 * 36 + 72;
            for (int col = left; col <= left + 1; col++) inputLayer.Cell(col, y, true).FrameX = (short)(frame + (col - left) * 18);
        }
        else
        {
            for (int col = left; col <= left + 1; col++)
                if (inputLayer.Cell(col, y).HasTile && inputLayer.Cell(col, y).TileType == 443) inputLayer.KillDecorationTile(col, y);
        }
    }

    private static readonly ushort[] WallFrames =
    [
        228, 233, 238, 411,
        216, 221, 226, 403,
        48, 113, 178, 371,
        260, 269, 278, 399,
        36, 101, 166, 359,
        256, 265, 274, 395,
        280, 285, 290, 407,
        132, 137, 142, 335,
        24, 29, 34, 347,
        20, 85, 150, 343,
        196, 205, 214, 391,
        16, 81, 146, 339,
        192, 201, 210, 387,
        0, 65, 130, 323,
        4, 9, 14, 327,
        68, 73, 78, 331,
        88, 93, 98, 351,
        152, 157, 162, 355,
        40, 105, 170, 363,
        44, 109, 174, 367,
    ];
    private static readonly int[,] CenterFrames = { { 2, 0, 0 }, { 0, 1, 4 }, { 0, 3, 0 } };

    internal static ushort DesertWallFrame(int mask, long x, int y, int variant)
    {
        if (mask == 15) mask += CenterFrames[ChunkGeometry.FloorMod(x, 3), y % 3];
        return WallFrames[mask * 4 + variant];
    }
}
