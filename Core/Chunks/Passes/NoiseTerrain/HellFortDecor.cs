using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;

internal static class HellFortDecor
{
    private static readonly (int HalfWidth, int Height)[] HellFurnitureClearance =
        [(5, 4), (4, 3), (3, 5), (4, 6), (3, 3), (5, 3), (5, 4), (5, 4), (5, 4), (3, 5), (5, 3), (2, 4), (3, 3)];

    internal static void PlaceHellFortDoor(this PassLayer inputLayer, (int X, int Y) anchor, int style)
    {
        (int x, int y) = anchor;
        ref TileSnapshot target = ref inputLayer.Cell(x, y);
        // HellFort 的四处调用均已清空锚点；PlaceTile 在选择门的朝向前重置该格。
        if (!target.HasTile && TileID.Sets.ResetsHalfBrickPlacementAttempt[TileID.ClosedDoor] &&
            (target.HalfBlock || target.FrameX != 0 || target.FrameY != 0))
        {
            inputLayer.Cell(x, y, true);
            target.HalfBlock = false;
            target.FrameX = target.FrameY = 0;
        }

        bool extendsUp = !inputLayer.Cell(x, y - 1).HasTile && !inputLayer.Cell(x, y - 2).HasTile &&
            inputLayer.Cell(x, y - 3).HasTile && HellPlatformSolid(inputLayer.Cell(x, y - 3).TileType);
        if (!target.HasTile && (extendsUp || (!inputLayer.Cell(x, y + 1).HasTile && !inputLayer.Cell(x, y + 2).HasTile &&
            inputLayer.Cell(x, y + 3).HasTile && HellPlatformSolid(inputLayer.Cell(x, y + 3).TileType))))
        {
            // PlaceTile 优先尝试向上；进入 PlaceDoor 后即使支撑检查失败，也不再尝试向下。
            int top = extendsUp ? y - 2 : y;
            TileSnapshot ceiling = inputLayer.Cell(x, top - 1);
            if (ceiling.HasTile && !ceiling.Inactive && HellPlatformSolid(ceiling.TileType) && inputLayer.SolidCell(x, top + 3))
            {
                int baseX = 54 * (style / 36), baseY = 54 * (style % 36);
                for (int row = 0; row < 3; row++)
                {
                    ref TileSnapshot door = ref inputLayer.Cell(x, top + row, true);
                    door.HasTile = true;
                    door.TileType = 10;
                    door.FrameY = (short)(baseY + 18 * row);
                    door.FrameX = (short)(baseX + inputLayer._random.Next(3) * 18);
                }
            }
            inputLayer.FrameHellSquare(x, y);
            if (target.HasTile)
            {
                if (inputLayer._settings.StructureRules.BlocksWaterDrawing(target.TileType)) inputLayer.SquareWallFrame(x, y);
                inputLayer.FrameHellSquare(x, y);
            }
        }
    }

    // HellFort 的 array5 已完成裁剪，矩形包含四周的堡砖。
    internal static void RegisterHellFortRoom(this PassLayer inputLayer, Rectangle room)
    {
        inputLayer._hellFortRooms ??= new();
        int top = inputLayer._settings.Height - 200;
        for (int x = Math.Max(10, room.Left); x < Math.Min(inputLayer._settings.Width - 9, room.Right); x++)
        {
            if (!inputLayer._hellFortRooms.TryGetValue(x, out BitArray? rows)) inputLayer._hellFortRooms.Add(x, rows = new BitArray(200));
            for (int y = room.Top; y < room.Bottom; y++) rows[y - top] = true;
        }
    }

    internal static bool InHellFort(this PassLayer inputLayer, int x, int y) => (uint)(y - (inputLayer._settings.Height - 200)) < 200 &&
        inputLayer._hellFortRooms != null && inputLayer._hellFortRooms.TryGetValue(x, out BitArray? rows) && rows[y - (inputLayer._settings.Height - 200)];

    internal static void DecorateHellForts(this PassLayer inputLayer)
    {
        int width = inputLayer._settings.Width, height = inputLayer._settings.Height;
        for (int torch = 0; torch < 200 * (width / 4200); torch++)
        {
            for (int attempt = 0; attempt <= 1000; attempt++)
            {
                int x = inputLayer._random.Next((int)(width * 0.2), (int)(width * 0.8));
                int y = inputLayer._random.Next(height - 300, height - 20);
                if (!inputLayer.InHellFort(x, y)) continue;
                inputLayer.SelectEventColumn(x);
                if (!inputLayer.Cell(x, y).HasTile || inputLayer.Cell(x, y).TileType is not (75 or 76)) continue;
                int target = inputLayer.Cell(x - 1, y).WallType != 0 ? x - 1 : inputLayer.Cell(x + 1, y).WallType != 0 ? x + 1 : x;
                if (inputLayer.Cell(target, y).HasTile || inputLayer.Cell(target, y + 1).HasTile) continue;
                bool near = false;
                for (int col = x - 8; col < x + 8 && !near; col++)
                    for (int row = y - 8; row < y + 8 && !near; row++) near = inputLayer.Cell(col, row).HasTile && TileID.Sets.Torch[inputLayer.Cell(col, row).TileType];
                if (near) continue;
                inputLayer.PlaceHellDecor((target, y), (4, 7, 0));
                break;
            }
        }
        for (int i = 0; i < 4200000.0 / width; i++)
        {
            if (inputLayer.TryHellDecorSite(false, out Point site)) inputLayer.FurnishHellRoom(site);
        }
        for (int i = 0; i < 420000.0 / width; i++)
        {
            if (inputLayer.TryHellDecorSite(false, out Point site)) inputLayer.HangHellPicture(site);
        }
        int[] styles = [inputLayer._random.Next(16, 22), inputLayer._random.Next(16, 22), inputLayer._random.Next(16, 22)];
        while (styles[1] == styles[0]) styles[1] = inputLayer._random.Next(16, 22);
        while (styles[2] == styles[0] || styles[2] == styles[1]) styles[2] = inputLayer._random.Next(16, 22);
        for (int i = 0; i < 420000.0 / width; i++)
        {
            if (!inputLayer.TryHellDecorSite(true, out Point site)) continue;
            int x = site.X, y = site.Y;
            while (y > 10 && !inputLayer.SolidCell(x, y)) y--;
            y++;
            if (inputLayer.Cell(x, y).WallType is not (13 or 14)) continue;
            int choice = inputLayer._random.Next(3);
            // 母本的净空双循环一直读取同一个锚点，锚点有块时三种结果都会被拒绝。
            if (inputLayer.Cell(x, y).HasTile) continue;
            if (choice == 0) inputLayer.PlaceHellDecor((x, y), (91, styles[inputLayer._random.Next(3)], 0));
            else inputLayer.PlaceHellDecor((x, y), (choice == 1 ? 34 : 42, 32, 0));
        }
    }

    internal static bool TryHellDecorSite(this PassLayer inputLayer, bool hanging, out Point site)
    {
        int width = inputLayer._settings.Width, edge = (int)(width * 0.25);
        bool found = false;
        site = default;
        // 家具和画的第一次在中段抽取，最后一次失败后还要抽一个未检查的点。
        // 吊饰从第一次起就做特殊种子重抽，第100001个点不再检查。
        int lastDraw = hanging ? 100000 : 100001;
        for (int attempt = 0; attempt <= lastDraw; attempt++)
        {
            int x = inputLayer._random.Next(edge, width - edge), y = inputLayer._random.Next(inputLayer._settings.Height-250, inputLayer._settings.Height-20);
            if ((hanging || attempt != 0) && (inputLayer._settings.Drunk || inputLayer._settings.Remix))
                x = inputLayer._random.Next(2) == 0 ? inputLayer._random.Next(50, edge) : inputLayer._random.Next(width - edge, width - 50);
            if (attempt == lastDraw || !inputLayer.InHellFort(x, y)) continue;
            inputLayer.SelectEventColumn(x);
            TileSnapshot tile = inputLayer.Cell(x, y);
            if (tile.HasTile || tile.WallType is not (13 or 14)) continue;
            site = new Point(x, y);
            found = true;
            break;
        }
        return found;
    }

    internal static void FurnishHellRoom(this PassLayer inputLayer, Point site)
    {
        int x = site.X, y = site.Y;
        while (y < inputLayer._settings.Height-20 && !inputLayer.SolidCell(x, y)) y++;
        y--;
        int left = x, right = x;
        while (left > 0 && !inputLayer.Cell(left, y).HasTile && inputLayer.SolidCell(left, y + 1)) left--;
        while (right < inputLayer._settings.Width-1 && !inputLayer.Cell(right, y).HasTile && inputLayer.SolidCell(right, y + 1)) right++;
        left++; right--;
        x = (left + right) / 2;
        if (!inputLayer.InHellFort(x, y) || inputLayer.Cell(x, y).HasTile || inputLayer.Cell(x, y).WallType is not (13 or 14) || !inputLayer.SolidCell(x, y + 1)) return;
        int choice = inputLayer._random.Next(13);
        (int halfWidth, int clearance) = HellFurnitureClearance[choice];
        if (right - left < halfWidth * 1.75) return;
        for (int col = x - halfWidth; col<=x + halfWidth; col++)
            for (int row = y - clearance; row<=y; row++) if (inputLayer.Cell(col, row).HasTile) return;
        switch (choice)
        {
            case 0:
                inputLayer.PlaceHellDecor((x, y), (14, 13, 0));
                int candle = inputLayer._random.Next(6);
                if (candle < 3) inputLayer.PlaceHellDecor((x + candle, y - 2), (33, 25, 0));
                if (inputLayer.Cell(x, y).HasTile)
                {
                    if (!inputLayer.Cell(x - 2, y).HasTile) inputLayer.PlaceHellDecor((x - 2, y), (15, 16, 1));
                    if (!inputLayer.Cell(x + 2, y).HasTile) inputLayer.PlaceHellDecor((x + 2, y), (15, 16, 0));
                }
                break;
            case 1:
                inputLayer.PlaceHellDecor((x, y), (18, 14, 0));
                int offset = inputLayer._random.Next(4);
                if (offset < 2) inputLayer.PlaceHellDecor((x + offset, y - 1), (33, 25, 0));
                if (inputLayer.Cell(x, y).HasTile)
                {
                    bool leftChair = inputLayer._random.Next(2) == 0;
                    int seat = leftChair ? x - 1 : x + 2;
                    if (!inputLayer.Cell(seat, y).HasTile) inputLayer.PlaceHellDecor((seat, y), (15, 16, leftChair ? 1 : 0));
                }
                break;
            case 2: inputLayer.PlaceHellDecor((x, y), (105, 49, 0)); break;
            case 3: inputLayer.PlaceHellDecor((x, y), (101, 4, 0)); break;
            case 4: inputLayer.PlaceHellDecor((x, y), (15, 16, inputLayer._random.Next(2) == 0 ? 2 : 0)); break;
            case 5: inputLayer.PlaceHellDecor((x, y), (79, 8, inputLayer._random.Next(2) == 0 ? 1 : -1)); break;
            case 6: inputLayer.PlaceHellDecor((x, y), (87, 15, 0)); break;
            case 7: inputLayer.PlaceHellDecor((x, y), (88, 9, 0)); break;
            case 8: inputLayer.PlaceHellDecor((x, y), (89, 10, 0)); break;
            case 9: inputLayer.PlaceHellDecor((x, y), (104, 17, 0)); break;
            case 10: inputLayer.PlaceHellDecor((x, y), (90, 25, inputLayer._random.Next(2) == 0 ? 1 : -1)); break;
            case 11: inputLayer.PlaceHellDecor((x, y), (93, 23, 0)); break;
            case 12: inputLayer.PlaceHellDecor((x, y), (100, 25, 0)); break;
        }
    }

    internal static void HangHellPicture(this PassLayer inputLayer, Point site)
    {
        int x = site.X, y = site.Y;
        int left, right, top, bottom;
        for (int i = 0; i < 2; i++)
        {
            left = right = x;
            while (left >= 0 && IsOpenWall(left, y)) left--;
            while (right < inputLayer._settings.Width && IsOpenWall(right, y)) right++;
            x = (left + right) / 2;
            top = bottom = y;
            while (top >= 0 && IsOpenWall(x, top)) top--;
            while (bottom < inputLayer._settings.Height && IsOpenWall(x, bottom)) bottom++;
            y = (top + bottom) / 2;
        }
        left = right = x;
        top = bottom = y;
        while (left > 0 && OpenColumn(left)) left--;
        while (right < inputLayer._settings.Width - 1 && OpenColumn(right)) right++;
        while (top > 0 && OpenRow(top)) top--;
        while (bottom < inputLayer._settings.Height - 1 && OpenRow(bottom)) bottom++;
        x = (left + right) / 2;
        y = (top + bottom) / 2;
        if (right - left - 2 <= 7 || bottom - top - 2 <= 5 || !inputLayer.InHellFort(x, y)) return;
        bool dungeon = inputLayer.Cell(x, y).WallType is 7 or 8 or 9;
        int dx = dungeon ? 15 : 8, dy = dungeon ? 10 : 5;
        for (int col = Math.Max(0, x - dx); col <= Math.Min(inputLayer._settings.Width - 1, x + dx); col++)
            for (int row = y - dy; row <= y + dy; row++)
                if (inputLayer.Cell(col, row).HasTile && inputLayer.Cell(col, row).TileType is 240 or 241 or 242) return;

        int choice = inputLayer._random.Next(4);
        if (choice == 1) choice = inputLayer._random.Next(4);
        (int type, int style) = choice switch
        {
            0 => (240, inputLayer._random.Next(5) switch { 0 => 27, int i => 28 + i }),
            1 => (242, 14),
            2 => (245, inputLayer._random.Next(3) switch { 0 => 1, 1 => 2, _ => 4 }),
            _ => (246, inputLayer._random.Next(3) switch { 0 => 0, 1 => 16, _ => 17 })
        };
        for (int col = x - 4; col <= x + 3; col++)
            for (int row = y - 3; row <= y + 2; row++)
                if (inputLayer.Cell(col, row).HasTile) return;
        inputLayer.PlaceHellDecor((x, y), (type, style, 0));

        bool IsOpenWall(int col, int row) => !inputLayer.Cell(col, row).HasTile && inputLayer.Cell(col, row).WallType is 13 or 14;
        bool OpenColumn(int col) => !inputLayer.Cell(col, y).HasTile && !inputLayer.Cell(col, y - 1).HasTile && !inputLayer.Cell(col, y + 1).HasTile;
        bool OpenRow(int row) => !inputLayer.Cell(x, row).HasTile && !inputLayer.Cell(x - 1, row).HasTile && !inputLayer.Cell(x + 1, row).HasTile;
    }

    internal static void PlaceHellDecor(this PassLayer inputLayer, (int X, int Y) anchor, (int Type, int Style, int Direction) decor, bool caveHouse = false)
    {
        (int x, int y) = anchor;
        (int type, int style, int direction) = decor;
        bool direct = type is 79 or 90;
        bool picture = type is 240 or 242 or 245 or 246;
        bool hanging = type is 34 or 42 or 91;
        ref TileSnapshot center = ref inputLayer.Cell(x, y);
        // 地狱堡火把可以挂在堡砖外侧已有背景墙的一格。
        if ((!caveHouse && type != 4 && !inputLayer.InHellFort(x, y)) || (type == 4 && (center.LiquidAmount > 0 || center.CheckingLiquid))) return;
        if (!direct && TileID.Sets.ResetsHalfBrickPlacementAttempt[type] &&
            (!center.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(center.TileType)) &&
            (center.HalfBlock || center.FrameX != 0 || center.FrameY != 0))
        {
            inputLayer.Cell(x, y, true);
            center.HalfBlock = false;
            center.FrameX = center.FrameY = 0;
        }

        (int left, int top, int width, int height, int frameX, int frameY) = type switch
        {
            4 => (x, y, 1, 1, 0, 22 * style),
            14 or 469 or 86 or 87 or 88 or 89 or 186 or 377 => (x - 1, y - 1, 3, 2, 54 * style, 0),
            15 => (x, y - 1, 1, 2, 0, 40 * style),
            16 or 18 => (x, y, 2, 1, 36 * style, 0),
            33 => (x, y, 1, 1, 0, 22 * style),
            34 => (x - 1, y, 3, 3, 0, 54 * style),
            42 => (x, y, 1, 2, 0, 36 * style),
            79 or 90 => (x - 1, y - 1, 4, 2, direction == 1 ? 72 : 0, 36 * style),
            91 => (x, y, 1, 3, 18 * style, 0),
            93 => (x, y - 2, 1, 3, 0, 54 * style),
            94 or 100 => (x - 1, y - 1, 2, 2, 0, 36 * style),
            101 => (x - 1, y - 3, 3, 4, 54 * style, 0),
            104 => (x, y - 4, 2, 5, 36 * style, 0),
            506 => (x, y - 2, 2, 3, 0, 0),
            219 => (x - 1, y - 2, 3, 3, 0, 0),
            105 => (x, y - 2, 2, 3, 36 * style, 0),
            240 => (x - 1, y - 1, 3, 3, 54 * (style % 36), 54 * (style / 36)),
            242 => (x - 2, y - 2, 6, 4, 108 * (style / 27), 72 * (style % 27)),
            245 => (x, y - 1, 2, 3, 36 * style, 0),
            246 => (x - 1, y, 3, 2, 0, 36 * style),
            _ => throw new ArgumentOutOfRangeException(nameof(decor))
        };
        bool valid = true;
        for (int col = left; col < left + width; col++)
        {
            for (int row = top; row < top + height; row++)
            {
                if (!caveHouse && type != 4 && !inputLayer.InHellFort(col, row)) return;
                TileSnapshot tile = inputLayer.Cell(col, row);
                valid &= !tile.HasTile && (!picture || tile.WallType != 0) && (type != 93 || tile.LiquidAmount == 0);
            }
            if (hanging || picture || type == 4) continue;
            TileSnapshot floor = inputLayer.Cell(col, y + 1);
            bool platform = inputLayer._settings.StructureRules.IsPlatform(floor.TileType);
            bool solid = (!caveHouse || !inputLayer.NonSolidAtCaveStage(floor.TileType)) && (SolidGenerationMaterial(floor.TileType) || platform) && !floor.HalfBlock &&
                (floor.Slope == 0 || (type != 100 && platform && floor.Slope is 1 or 2));
            // 火烛只在同一布局刚尝试放置的桌面上生成，此前通过了该布局的整块净空检查。
            bool table = floor.TileType is 14 or 18;
            valid &= floor.HasTile && !floor.Inactive && (type == 33 ? table : solid || (type == 100 && table));
        }
        if (hanging)
        {
            TileSnapshot ceiling = inputLayer.Cell(x, y - 1);
            valid &= ceiling.HasTile && !ceiling.Inactive && (!caveHouse || !inputLayer.NonSolidAtCaveStage(ceiling.TileType)) && SolidGenerationMaterial(ceiling.TileType);
        }
        if (type == 88) valid &= inputLayer.ReserveHellDresser(left, top);
        if (valid)
        {
            for (int col = left; col < left + width; col++)
                for (int row = top; row < top + height; row++)
                {
                    ref TileSnapshot tile = ref inputLayer.Cell(col, row, true);
                    tile.HasTile = true;
                    tile.TileType = (ushort)type;
                    tile.FrameX = (short)(frameX + 18 * (col - left));
                    tile.FrameY = (short)(frameY + 18 * (row - top));
                }
        }
        if (!direct && !picture && type != 100 && (type != 4 || valid))
        {
            if (caveHouse) inputLayer.FrameStructureNeighbors(x, y);
            else inputLayer.FrameHellSquare(x, y);
        }
        if (!direct && center.HasTile)
        {
            if (inputLayer._settings.StructureRules.BlocksWaterDrawing(center.TileType)) inputLayer.SquareWallFrame(x, y);
            if (caveHouse) inputLayer.FrameStructureNeighbors(x, y);
            else inputLayer.FrameHellSquare(x, y);
        }
        if (type == 15 && (direction == 2 || (direction == 1 && center.HasTile)))
        {
            inputLayer.Cell(x, y, true).FrameX += 18;
            inputLayer.Cell(x, y - 1, true).FrameX += 18;
        }
    }

    internal static bool ReserveHellDresser(this PassLayer inputLayer, int left, int top)
    {
        ChunkCoord owner = inputLayer._geometry.GetChunkCoord(left, top);
        int count = 0;
        bool exists = false;
        foreach (PassLayer layer in inputLayer._region.PublishedLayers)
        {
            if (layer.ExistingChestData is not { } data) continue;
            foreach (List<(int X, int Y, byte[][] Items)> entries in data.StructureChests.Values) count += entries.Count;
            if (data.StructureChests.TryGetValue(owner, out List<(int X, int Y, byte[][] Items)>? entriesAtOwner))
                exists |= entriesAtOwner.Exists(entry => entry.X == left && entry.Y == top);
        }
        if (inputLayer.ExistingChestData is { } current)
        {
            foreach (List<(int X, int Y, byte[][] Items)> entries in current.StructureChests.Values) count += entries.Count;
            if (current.StructureChests.TryGetValue(owner, out List<(int X, int Y, byte[][] Items)>? entriesAtOwner))
                exists |= entriesAtOwner.Exists(entry => entry.X == left && entry.Y == top);
        }
        bool reserved = !exists && count < 8000;
        if (reserved)
        {
            if (!inputLayer.ChestData.StructureChests.TryGetValue(owner, out List<(int X, int Y, byte[][] Items)>? chests))
                inputLayer.ChestData.StructureChests.Add(owner, chests = new());
            chests.Add((left, top, inputLayer._settings.StructureRules.CreateChestInventory(inputLayer._random).CaptureItems()));
            inputLayer.ChestData.StructureChestOrder.Add(chests[^1]);
        }
        return reserved;
    }

    internal static bool HellTorchSolid(ushort type) => SolidGenerationMaterial(type) && type is not (10 or 232 or 387 or 388);

    internal static bool HellPlatformSolid(ushort type) => SolidGenerationMaterial(type) || TileID.Sets.Platforms[type];

    internal static void FrameHellSquare(this PassLayer inputLayer, int x, int y)
    {
        for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
                UnderworldPass.FrameHellNeighbor(inputLayer, col, row, 0, col == x && row == y, underworld: true);
    }
}
