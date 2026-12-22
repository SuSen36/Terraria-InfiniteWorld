using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class LateGrowth
{
    private const int FrameSalt = 0x4C475246;
    private const int FrameStride = 18;
    private const int AttachmentStride = 3 * FrameStride;
    internal static void CopyAshTreeColor(ref TileSnapshot target, TileSnapshot source)
    {
        target.TileColor = source.TileColor;
        target.FullbrightBlock = source.FullbrightBlock;
        target.InvisibleBlock = source.InvisibleBlock;
    }

    internal static void PlaceLateGrowth(this PassLayer input, (int X, int Y) at, ushort type, int style)
    {
        (int x, int y) = at;
        if (input.PreparePlantPlacement(at, type))
        {
            int variant = 0;
            {
                ChunkCoord owner = input.Geometry.GetChunkCoord(x, y);
                long globalPage = checked(input._firstChunk + owner.X);
                ChunkRandomState domain = new(input.Region.Settings.Seed, globalPage);
                long candidate = (long)input.Geometry.GetLocalX(x) * input.Region.Settings.Height + y;
                int salt = unchecked(FrameSalt ^ input._version * 397 ^ type * 31 ^ style);
                variant = domain.HashRange(candidate, salt, 0, 3);
            }
            int checks = type == 184 ? 2 : 1;
            for (int check = 0; check < checks; check++)
            {
                if (!Supports(x - 1, y, true, check) && !Supports(x + 1, y, true, check) && !Supports(x, y - 1, false, check) && !Supports(x, y + 1, false, check)) continue;
                ref TileSnapshot tile = ref input.Cell(x, y, true);
                tile.HasTile = true;
                tile.TileType = type;
                tile.FrameX = (short)(style * FrameStride);
                // 保留母本抽样及刷帧副作用；正式模式的样式由全局页和候选坐标确定。
                tile.FrameY = (short)((variant) * FrameStride);
                input.FrameDecorationSquare(x, y);
            }
            if (input.Cell(x, y).HasTile) input.FrameDecorationSquare(x, y);
            ref readonly TileSnapshot placed = ref input.Cell(x, y);
            if (placed.HasTile && placed.TileType == type && type is 178 or 184)
            {
                // 支撑方向沿用原刷帧结果，仅固定方向内的三个变体。
                short frame = (short)(placed.FrameY / AttachmentStride * AttachmentStride + variant * FrameStride);
                if (placed.FrameY != frame) input.Cell(x, y, true).FrameY = frame;
            }
        }

        bool Supports(int col, int row, bool side, int check)
        {
            if ((uint)col >= (uint)input.Region.Settings.Width) return false;
            ref readonly TileSnapshot support = ref input.Cell(col, row);
            bool material = type == 178 ? !side || !input.Region.Settings.DecorationRules.IsClosedDoor(support.TileType) : check == 0 ? input.Region.Settings.DecorationRules.Moss[support.TileType] : TileID.Sets.tileMossBrick[support.TileType];
            return support.HasTile && !support.Inactive && !support.HalfBlock && support.Slope == 0 && input.DecorationMaterialSolid(support.TileType) && material;
        }
    }

    internal static void FrameSmallPile(PassLayer input, (int X, int Y) at)
    {
        (int x, int y) = at;
        TileSnapshot part = input.Cell(x, y);
        bool wide = part.FrameY == 18;
        int left = wide ? x - part.FrameX / 18 % 2 : x;
        int right = wide ? left + 1 : left;
        if (!wide || !input.DestroyingPile)
        {
            TileSnapshot first = input.Cell(left, y), last = input.Cell(right, y);
            bool valid = !wide || first.TileType == 185 && last.TileType == 185 && last.FrameX == first.FrameX + 18;
            if (wide && first.FrameX is >= 1368 and <= 1458 && input.Cell(left, y + 1).TileType is not (2 or 477 or 492) && input.Cell(right, y + 1).TileType is not (2 or 477 or 492))
            {
                input.Cell(left, y, true).FrameX -= 1368;
                input.Cell(right, y, true).FrameX -= 1368;
            }
            int style = wide ? input.Cell(left, y).FrameX / 36 + (input.Cell(left, y).FrameY / 18 - 1) * 52 : first.FrameX / 18;
            bool snow = wide ? style is >= 25 and <= 30 : style is >= 36 and <= 47;
            bool sand = wide ? style is (>= 41 and <= 46) or (>= 62 and <= 64) : style is (>= 54 and <= 59) or (>= 73 and <= 76);
            for (int col = left; col <= right; col++)
            {
                TileSnapshot floor = input.Cell(col, y + 1);
                ushort type = floor.TileType;
                valid &= floor.HasTile && !floor.Inactive && !floor.HalfBlock && (input.GrowthSolidity[type] || input.Region.Settings.StructureRules.IsSolidTop(type)) &&
                    (floor.Slope is not (1 or 2) || TileID.Sets.Platforms[type] && floor.FrameX / 18 is (>= 0 and <= 7) or (>= 12 and <= 16) or 25 or 26);
                if (snow) valid &= TileID.Sets.Snow[type] || TileID.Sets.Conversion.Ice[type] || type is 162 or 224;
                if (sand) valid &= TileID.Sets.Conversion.Sand[type] || TileID.Sets.Conversion.HardenedSand[type] || TileID.Sets.Conversion.Sandstone[type];
            }
            if (!valid && wide)
            {
                input.DestroyingPile = true;
                for (int col = left; col <= right; col++)
                    if (input.Cell(col, y).TileType == 185) input.KillDecorationTile(col, y);
                input.DestroyingPile = false;
                input.FrameDecorationSquare(left, y);
                input.FrameDecorationSquare(right, y);
            }
            else if (!valid) input.KillDecorationTile(x, y);
        }
    }
}
