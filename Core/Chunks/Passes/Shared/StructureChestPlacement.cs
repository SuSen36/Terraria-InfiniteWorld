using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class StructureChestPlacement
{
    // 重置时确定的地狱箱顺序与暗影钥匙进度由同一区域内所有放箱步骤接续。
    internal sealed class LootProgress(TerrainRegionSettings settings)
    {
        internal readonly int[] HellItems = settings.UnderworldChests is UnderworldChestOrder order
            ? [order.First, order.Second, order.Third, order.Fourth, order.Fifth] : [];
        internal int HellIndex = settings.UnderworldChestIndex;
        internal bool ShadowKeyGenerated = settings.GeneratedShadowKey;
    }

    internal sealed class State
    {
        internal readonly Dictionary<ChunkCoord, List<(int X, int Y, byte[][] Items)>> StructureChests = new();
        internal readonly List<(int X, int Y, byte[][] Items)> StructureChestOrder = new();
        internal Dictionary<byte[][], long>? Sources;
    }

    internal static void ProjectStructures(this PassLayer field, ChunkGenContext ctx)
    {
        // 结构边界和箱子键属于来源页，不属于请求块所在的区域。相交裁片必须按来源的首列定位。
        ChunkCoord key = new(checked(ctx.Coord.X - field._firstChunk), ctx.Coord.Y);
        int left = checked((int)ctx.Geometry.GetChunkStartX(key));
        foreach ((StructureType type, int x, int y, Rectangle bounds) in field.PlacedStructures)
        {
            if (bounds.Right <= left || bounds.Left >= left + ctx.Geometry.Width || bounds.Bottom <= ctx.ChunkStartY || bounds.Top >= ctx.ChunkStartY + ctx.Geometry.Height) continue;
            long globalX = ctx.GlobalX(x - left);
            ChunkCoord owner = ctx.Geometry.GetChunkCoord(globalX, y);
            if (owner == ctx.Coord)
            {
                if (ctx.Chunk.StructureOrigins.Exists(origin => origin.Type == type && origin.OriginX == globalX && origin.OriginY == y)) continue;
                int width = 2 * Math.Max(x - bounds.Left, bounds.Right - x);
                int height = 2 * Math.Max(y - bounds.Top, bounds.Bottom - y);
                int seed = type == StructureType.MahoganyTree
                    ? new ChunkRandomState(field._settings.Seed, globalX).HashRange(y, ChunkGenerator.RegionalMicroBiomesVersion, 0, int.MaxValue)
                    : field.Region._regionSeed;
                StructureOrigin origin = new(type, globalX, y, width, height, seed);
                ctx.Chunk.StructureOrigins.Add(origin);
            }
            else if (!ctx.Chunk.StructureReferences.Exists(reference => reference.Type == type && reference.OriginX == globalX))
                ctx.Chunk.StructureReferences.Add(new StructureReference(type, owner.X, globalX));
        }
        if (field.ExistingChestData is { } chests && chests.StructureChests.TryGetValue(key, out List<(int X, int Y, byte[][] Items)>? entries))
            foreach ((int x, int y, byte[][] items) in entries)
            {
                long globalX = ctx.GlobalX(x - left);
                int existing = field._version is ChunkGenerator.RegionalMicroBiomesVersion or ChunkGenerator.RegionalFinalCleanupVersion && field.Micro.MicroUpdatedChests.Contains(new Point(x, y))
                    ? ctx.Chunk.Chests.FindIndex(chest => chest.GlobalX == globalX && chest.Y == y) : -1;
                if (existing >= 0)
                {
                    // 仅替换同一槽位的内容，保持原箱子的名称、坐标与后续遍历顺序。
                    string name = ctx.Chunk.Chests[existing].Name;
                    ctx.Chunk.Chests.RemoveAt(existing);
                    field._settings.StructureRules.StoreChest(ctx.Chunk, (globalX, y), items);
                    StoredChest replacement = ctx.Chunk.Chests[^1];
                    replacement.Name = name;
                    ctx.Chunk.Chests.RemoveAt(ctx.Chunk.Chests.Count - 1);
                    ctx.Chunk.Chests.Insert(existing, replacement);
                }
                else field._settings.StructureRules.StoreChest(ctx.Chunk, (globalX, y), items);
            }
    }

    internal static IEnumerable<(long X, int Y)> ReadInitialChestOrder(RegionalTerrain region)
    {
        for (int version = ChunkGenerator.RegionalMarbleVersion; version <= ChunkGenerator.GeneratorVersion; version++)
        {
            if (region[version]?.ExistingChestData is not { } data) continue;
            foreach ((int x, int y, _) in data.StructureChestOrder)
                yield return (x, y);
        }
    }

    internal const int FeatureSearchDepth = 120;

    internal static bool PlaceStructureChest(this PassLayer inputLayer, int i, int j, int contain, int requestedStyle, ushort chestTileType = 21, bool nearCheck = false, bool trySlope = false, int searchDepth = int.MaxValue)
    {
        LootProgress loot = inputLayer.Region.ChestLoot;
        int k = j;
        int leftSlope = -1, rightSlope = -1;
        int bottom = (int)Math.Min(inputLayer._settings.Height - 10, (long)j + searchDepth);
        for (; k < bottom; k++)
        {
            if (inputLayer.Cell(i, k).LiquidType == LiquidID.Shimmer) return false;
            leftSlope = rightSlope = -1;
            if (trySlope && inputLayer.Cell(i, k).HasTile && SolidGenerationMaterial(inputLayer.Cell(i, k).TileType))
            {
                if (requestedStyle == 17)
                {
                    // 海岸箱先查半径30内的其他箱，拒绝必须发生在削坡前。
                    const int radius = 30, margin = radius + 5;
                    if (i < margin || k < margin || i >= inputLayer._settings.Width - margin || k >= inputLayer._settings.Height - margin) return false;
                    for (int x = i - radius; x <= i + radius; x++)
                    for (int row = k - radius; row <= k + radius;)
                    {
                        ReadOnlySpan<TileSnapshot> column = inputLayer.ReadStoneColumn(x, row, k + radius + 1 - row);
                        foreach (ref readonly TileSnapshot tile in column)
                            if (tile.HasTile && tile.TileType is 21 or 467) return false;
                        row += column.Length;
                    }
                }
                if (inputLayer.Cell(i - 1, k).Slope is 1 or 2) { leftSlope = inputLayer.Cell(i - 1, k).Slope; inputLayer.Cell(i - 1, k, true).Slope = 0; }
                if (inputLayer.Cell(i, k).Slope is 1 or 2) { rightSlope = inputLayer.Cell(i, k).Slope; inputLayer.Cell(i, k, true).Slope = 0; }
            }
            if (inputLayer._settings.Remix && i > inputLayer._settings.Width * 0.37 && i < inputLayer._settings.Width * 0.63 && k > inputLayer._settings.Height - 250) return false;
            // 下移一格只多出底行。此前可能压平斜坡，但不改变巨石、祭坛和神庙砖的占用或类型。
            int firstRow = k == j ? k - 2 : k + 2;
            for (int x = i - 2; x <= i + 2; x++)
                for (int y = firstRow; y <= k + 2; y++)
                {
                    ref TileSnapshot tile = ref inputLayer.Cell(x, y);
                    if (tile.HasTile && (inputLayer._settings.StructureRules.IsBoulder(tile.TileType) || tile.TileType is 26 or 237)) return false;
                }
            if (inputLayer.TreeSolid(i, k)) break;
        }
        if (k >= bottom) return false;
        int style = requestedStyle >= 0 ? requestedStyle : contain > 0 || (inputLayer._settings.Remix ? k < inputLayer._settings.Height - 400 : k >= inputLayer._region._worldSurface + 25) ? 1 : 0;
        if (chestTileType == 0) chestTileType = 21;
        bool desert = chestTileType == 467 && style == 10, snow = false, underworld = false;
        if (contain == 0 && k <= inputLayer._settings.Height - 205 && k >= inputLayer._region._worldSurface && i >= inputLayer._settings.Width * 0.15 && i <= inputLayer._settings.Width * 0.85 && (!inputLayer._settings.Remix || k <= inputLayer._region._rockLayer))
            for (int x = i - 15; x <= i + 15 && !desert; x++)
                for (int y = k - 15; y <= k + 15; y++)
                {
                    if (inputLayer.Cell(x, y).WallType is not (187 or 216)) continue;
                    desert = true;
                    break;
                }
        int goodChance = inputLayer._settings.Anniversary ? 45 : 15;
        if (desert)
        {
            chestTileType = 467;
            style = 10;
            if (k <= (inputLayer._region.DesertState.Bounds.Top * 3 + (inputLayer._region.DesertState.Bounds.Bottom - 1) * 4) / 7)
                contain = inputLayer._random.Next(4) switch { 0 => 4056, 1 => 4055, 2 => 4262, _ => 4263 };
            else contain = inputLayer._random.Next(3) switch { 0 => 4061, 1 => 4062, _ => 4276 };
            if (inputLayer._settings.Good && inputLayer._random.Next(goodChance) == 0) contain = 52;
        }
        if (chestTileType == 21 && (style == 11 || contain == 0 && k >= inputLayer._region._worldSurface + 25 && k <= inputLayer._settings.Height - 205 && inputLayer.Cell(i, k).TileType is 147 or 161 or 162))
        {
            style = 11;
            snow = true;
            contain = inputLayer._random.Next(6) switch { 0 => 670, 1 => 724, 2 => 950, 3 => inputLayer._settings.Remix ? 725 : 1319, 4 => 987, _ => 1579 };
            if (inputLayer._random.Next(20) == 0) contain = 997;
            if (inputLayer._random.Next(50) == 0) contain = 669;
            if (inputLayer._settings.Good && inputLayer._random.Next(goodChance) == 0) contain = 52;
        }
        bool jungle = chestTileType == 21 && (requestedStyle == 10 || contain is 211 or 212 or 213 or 753);
        if (jungle)
        {
            style = 10;
            if (inputLayer._settings.Good && inputLayer._random.Next(goodChance) == 0) contain = 52;
        }
        if (chestTileType == 21 && contain == 0 && k > inputLayer._settings.Height - 205)
        {
            underworld = true;
            style = 4;
            if (loot.HellItems.Length == 0) throw new InvalidOperationException("Missing Reset underworld chest sequence.");
            contain = loot.HellItems[loot.HellIndex];
            if (inputLayer._settings.Good && inputLayer._random.Next(goodChance) == 0) contain = 52;
        }
        bool water = chestTileType == 21 && style == 17;
        if (water && inputLayer._settings.Good && inputLayer._random.Next(goodChance) == 0) contain = 52;
        bool livingWood = chestTileType == 21 && style == 12;
        if (livingWood && inputLayer._settings.Good && inputLayer._random.Next(goodChance) == 0) contain = 52;
        bool mushroom = chestTileType == 21 && style == 32;
        if (mushroom && inputLayer._settings.Good && inputLayer._random.Next(goodChance) == 0) contain = 52;
        bool dungeon = chestTileType == 21 && style != 0 && k >= inputLayer._region._worldSurface && inputLayer._settings.StructureRules.IsDungeonWall(inputLayer.Cell(i, k).WallType);
        bool pyramid = chestTileType == 21 && style != 0 && contain is 848 or 857 or 934;
        bool sky = chestTileType == 21 && (style == 13 || contain is 159 or 65 or 158 or 2219);
        if (sky && inputLayer._settings.Remix && !inputLayer._settings.Good)
        {
            if (inputLayer._settings.Crimson) style = 43;
            else
            {
                chestTileType = 467;
                style = 3;
            }
        }
        if (inputLayer._settings.NoTraps && style == 1 && chestTileType == 21 && (!inputLayer._settings.Remix || inputLayer._random.Next(3) == 0))
        {
            style = 4;
            chestTileType = 467;
        }
        bool allowed = true;
        for (int x = i - 1; x <= i; x++)
        {
            if (!inputLayer.StructureSupport(x, k) || inputLayer._settings.StructureRules.IsBoulder(inputLayer.Cell(x, k).TileType)) allowed = false;
            for (int y = k - 2; y < k; y++)
                if (inputLayer.Cell(x, y).HasTile && !LateChestPlacement.BreaksForChest(inputLayer.Cell(x, y).TileType) || inputLayer.Cell(x, y).LiquidAmount != 0 && inputLayer.Cell(x, y).LiquidType == LiquidID.Lava) allowed = false;
        }
        if (allowed && nearCheck)
            for (int x = Math.Max(0, i - 27); x < Math.Min(inputLayer._settings.Width, i + 23) && allowed; x++)
                for (int y = Math.Max(0, k - 10); y < Math.Min(inputLayer._settings.Height, k + 6); y++)
                    if (inputLayer.Cell(x, y).HasTile && inputLayer.Cell(x, y).TileType is 21 or 467) { allowed = false; break; }
        if (!allowed)
        {
            if (leftSlope >= 0) inputLayer.Cell(i - 1, k, true).Slope = (byte)leftSlope;
            if (rightSlope >= 0) inputLayer.Cell(i, k, true).Slope = (byte)rightSlope;
            return false;
        }
        for (int x = i - 1; x <= i; x++)
            for (int y = k - 2; y < k; y++)
                if (inputLayer.Cell(x, y).HasTile) inputLayer.ClearChestTile(x, y);
        for (int dx = 0; dx < 2; dx++)
            for (int dy = 0; dy < 2; dy++)
            {
                ref TileSnapshot tile = ref inputLayer.Cell(i - 1 + dx, k - 2 + dy, true);
                tile.HasTile = true;
                tile.TileType = chestTileType;
                tile.FrameX = (short)((style * 2 + dx) * 18);
                tile.FrameY = (short)(dy * 18);
            }
        if (underworld) loot.HellIndex = (loot.HellIndex + 1) % loot.HellItems.Length;
        IRegionalChestInventory items = inputLayer._settings.StructureRules.CreateChestInventory(inputLayer._random);
        int slot = 0;
        while (slot == 0)
        {
            bool shallow = (double)k < inputLayer._region._worldSurface + 25.0;
            if (inputLayer._settings.Remix)
            {
                shallow = (double)k >= (inputLayer._region._rockLayer + (double)((inputLayer._settings.Height - 350) * 2)) / 3.0;
            }
            if ((style == 0 && shallow) || pyramid)
            {
                if (contain > 0)
                {
                    items[slot] = new RegionalChestItem(contain);
                    items.RollPrefix(slot);
                    slot++;
                    switch (contain)
                    {
                    case 848:
                        items[slot] = new RegionalChestItem(866);
                        slot++;
                        break;
                    case 832:
                        items[slot] = new RegionalChestItem(933);
                        slot++;
                        if (inputLayer._random.Next(6) == 0)
                        {
                            int num11 = inputLayer._random.Next(2);
                            switch (num11)
                            {
                            case 0:
                                num11 = 4429;
                                break;
                            case 1:
                                num11 = 4427;
                                break;
                            }
                            items[slot] = new RegionalChestItem(num11);
                            slot++;
                        }
                        break;
                    }
                    if (inputLayer._settings.Anniversary && pyramid)
                    {
                        items[slot++] = new RegionalChestItem(848);
                        items[slot++] = new RegionalChestItem(866);
                    }
                }
                else
                {
                    int num12 = inputLayer._random.Next(10);
                    if (num12 == 0)
                    {
                        items[slot] = new RegionalChestItem(280);
                        items.RollPrefix(slot);
                    }
                    if (num12 == 1)
                    {
                        items[slot] = new RegionalChestItem(281);
                        items.RollPrefix(slot);
                    }
                    if (num12 == 2)
                    {
                        items[slot] = new RegionalChestItem(284);
                        items.RollPrefix(slot);
                    }
                    if (num12 == 3)
                    {
                        items[slot] = new RegionalChestItem(285);
                        items.RollPrefix(slot);
                    }
                    if (num12 == 4)
                    {
                        items[slot] = new RegionalChestItem(953);
                        items.RollPrefix(slot);
                    }
                    if (num12 == 5)
                    {
                        items[slot] = new RegionalChestItem(946);
                        items.RollPrefix(slot);
                    }
                    if (num12 == 6)
                    {
                        items[slot] = new RegionalChestItem(3068);
                        items.RollPrefix(slot);
                    }
                    if (num12 == 7)
                    {
                        if (inputLayer._settings.Remix)
                        {
                            items[slot] = new RegionalChestItem(517);
                            items.RollPrefix(slot);
                        }
                        else
                        {
                            items[slot] = new RegionalChestItem(3069);
                            items.RollPrefix(slot);
                        }
                    }
                    if (num12 == 8)
                    {
                        items[slot] = new RegionalChestItem(3084);
                        items.RollPrefix(slot);
                    }
                    if (num12 == 9)
                    {
                        items[slot] = new RegionalChestItem(4341);
                        items.RollPrefix(slot);
                    }
                    slot++;
                }
                if (inputLayer._random.Next(6) == 0)
                {
                    int stack = inputLayer._random.Next(40, 76);
                    items[slot] = new RegionalChestItem(282);
                    items.Stack(slot) = stack;
                    slot++;
                }
                if (inputLayer._random.Next(6) == 0)
                {
                    int stack2 = inputLayer._random.Next(150, 301);
                    items[slot] = new RegionalChestItem(279);
                    items.Stack(slot) = stack2;
                    slot++;
                }
                if (inputLayer._random.Next(6) == 0)
                {
                    items[slot] = new RegionalChestItem(3093);
                    items.Stack(slot) = 1;
                    if (inputLayer._random.Next(5) == 0)
                    {
                        items.Stack(slot) += inputLayer._random.Next(2);
                    }
                    if (inputLayer._random.Next(10) == 0)
                    {
                        items.Stack(slot) += inputLayer._random.Next(3);
                    }
                    slot++;
                }
                if (inputLayer._random.Next(6) == 0)
                {
                    items[slot] = new RegionalChestItem(4345);
                    items.Stack(slot) = 1;
                    if (inputLayer._random.Next(5) == 0)
                    {
                        items.Stack(slot) += inputLayer._random.Next(2);
                    }
                    if (inputLayer._random.Next(10) == 0)
                    {
                        items.Stack(slot) += inputLayer._random.Next(3);
                    }
                    slot++;
                }
                if (inputLayer._random.Next(3) == 0)
                {
                    items[slot] = new RegionalChestItem(168);
                    items.Stack(slot) = inputLayer._random.Next(3, 6);
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num13 = inputLayer._random.Next(2);
                    int stack3 = inputLayer._random.Next(8) + 3;
                    if (num13 == 0)
                    {
                        items[slot] = new RegionalChestItem((inputLayer._settings.Copper == 7 ? 20 : 703));
                    }
                    if (num13 == 1)
                    {
                        items[slot] = new RegionalChestItem((inputLayer._settings.Iron == 6 ? 22 : 704));
                    }
                    items.Stack(slot) = stack3;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int stack4 = inputLayer._random.Next(50, 101);
                    items[slot] = new RegionalChestItem(965);
                    items.Stack(slot) = stack4;
                    slot++;
                }
                if (inputLayer._random.Next(3) != 0)
                {
                    int num14 = inputLayer._random.Next(2);
                    int stack5 = inputLayer._random.Next(26) + 25;
                    if (num14 == 0)
                    {
                        items[slot] = new RegionalChestItem(40);
                    }
                    if (num14 == 1)
                    {
                        items[slot] = new RegionalChestItem(42);
                    }
                    items.Stack(slot) = stack5;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int stack6 = inputLayer._random.Next(3) + 3;
                    items[slot] = new RegionalChestItem(28);
                    items.Stack(slot) = stack6;
                    slot++;
                }
                if (inputLayer._random.Next(3) != 0)
                {
                    items[slot] = new RegionalChestItem(2350);
                    items.Stack(slot) = inputLayer._random.Next(3, 6);
                    slot++;
                }
                if (inputLayer._random.Next(3) > 0)
                {
                    int num15 = inputLayer._random.Next(6);
                    int stack7 = inputLayer._random.Next(1, 3);
                    if (num15 == 0)
                    {
                        items[slot] = new RegionalChestItem(292);
                    }
                    if (num15 == 1)
                    {
                        items[slot] = new RegionalChestItem(298);
                    }
                    if (num15 == 2)
                    {
                        items[slot] = new RegionalChestItem(299);
                    }
                    if (num15 == 3)
                    {
                        items[slot] = new RegionalChestItem(290);
                    }
                    if (num15 == 4)
                    {
                        items[slot] = new RegionalChestItem(2322);
                    }
                    if (num15 == 5)
                    {
                        items[slot] = new RegionalChestItem(2325);
                    }
                    items.Stack(slot) = stack7;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num16 = inputLayer._random.Next(2);
                    int stack8 = inputLayer._random.Next(11) + 10;
                    if (num16 == 0)
                    {
                        items[slot] = new RegionalChestItem(8);
                    }
                    if (num16 == 1)
                    {
                        items[slot] = new RegionalChestItem(31);
                    }
                    items.Stack(slot) = stack8;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    items[slot] = new RegionalChestItem(72);
                    items.Stack(slot) = inputLayer._random.Next(10, 30);
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    items[slot] = new RegionalChestItem(9);
                    items.Stack(slot) = inputLayer._random.Next(50, 100);
                    slot++;
                }
            }
            else if ((!inputLayer._settings.Remix && (double)k < inputLayer._region._rockLayer) || (inputLayer._settings.Remix && (double)k > inputLayer._region._rockLayer && k < inputLayer._settings.Height - 250))
            {
                if (contain > 0)
                {
                    if (contain == 832)
                    {
                        items[slot] = new RegionalChestItem(933);
                        slot++;
                    }
                    items[slot] = new RegionalChestItem(contain);
                    items.RollPrefix(slot);
                    slot++;
                    if (water)
                    {
                        if (inputLayer._random.Next(2) == 0) items[slot++] = new RegionalChestItem(4425);
                        if (inputLayer._random.Next(2) == 0) items[slot++] = new RegionalChestItem(4460);
                    }
                    if (sky && inputLayer._random.Next(40) == 0)
                    {
                        items[slot++] = new RegionalChestItem(4978);
                    }
                    if (livingWood && inputLayer._random.Next(10) == 0)
                    {
                        int num17 = inputLayer._random.Next(2);
                        switch (num17)
                        {
                        case 0:
                            num17 = 4429;
                            break;
                        case 1:
                            num17 = 4427;
                            break;
                        }
                        items[slot] = new RegionalChestItem(num17);
                        slot++;
                    }
                    if (dungeon && (!loot.ShadowKeyGenerated || inputLayer._random.Next(3) == 0))
                    {
                        loot.ShadowKeyGenerated = true;
                        items[slot] = new RegionalChestItem(329);
                        slot++;
                    }
                }
                else
                {
                    switch (inputLayer._random.Next(6))
                    {
                    case 0:
                        items[slot] = new RegionalChestItem(49);
                        items.RollPrefix(slot);
                        break;
                    case 1:
                        items[slot] = new RegionalChestItem(50);
                        items.RollPrefix(slot);
                        break;
                    case 2:
                        items[slot] = new RegionalChestItem(53);
                        items.RollPrefix(slot);
                        break;
                    case 3:
                        items[slot] = new RegionalChestItem(54);
                        items.RollPrefix(slot);
                        break;
                    case 4:
                        items[slot] = new RegionalChestItem(5011);
                        items.RollPrefix(slot);
                        break;
                    default:
                        items[slot] = new RegionalChestItem(975);
                        items.RollPrefix(slot);
                        break;
                    }
                    slot++;
                    if (inputLayer._random.Next(20) == 0)
                    {
                        items[slot] = new RegionalChestItem(997);
                        items.RollPrefix(slot);
                        slot++;
                    }
                    else if (inputLayer._random.Next(20) == 0)
                    {
                        items[slot] = new RegionalChestItem(930);
                        items.RollPrefix(slot);
                        slot++;
                        items[slot] = new RegionalChestItem(931);
                        items.Stack(slot) = inputLayer._random.Next(26) + 25;
                        slot++;
                    }
                    if (mushroom && inputLayer._random.Next(2) == 0) items[slot++] = new RegionalChestItem(4450);
                    if (mushroom && inputLayer._random.Next(3) == 0)
                    {
                        items[slot++] = new RegionalChestItem(4779);
                        items[slot++] = new RegionalChestItem(4780);
                        items[slot++] = new RegionalChestItem(4781);
                    }
                }
                if (desert)
                {
                    if (inputLayer._random.Next(3) == 0)
                    {
                        items[slot] = new RegionalChestItem(4423);
                        items.Stack(slot) = inputLayer._random.Next(10, 20);
                        slot++;
                    }
                }
                else if (inputLayer._random.Next(3) == 0)
                {
                    items[slot] = new RegionalChestItem(166);
                    items.Stack(slot) = inputLayer._random.Next(10, 20);
                    slot++;
                }
                if (inputLayer._random.Next(5) == 0)
                {
                    items[slot] = new RegionalChestItem(52);
                    slot++;
                }
                if (inputLayer._random.Next(3) == 0)
                {
                    int stack9 = inputLayer._random.Next(50, 101);
                    items[slot] = new RegionalChestItem(965);
                    items.Stack(slot) = stack9;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num18 = inputLayer._random.Next(2);
                    int stack10 = inputLayer._random.Next(10) + 5;
                    if (num18 == 0)
                    {
                        items[slot] = new RegionalChestItem((inputLayer._settings.Iron == 6 ? 22 : 704));
                    }
                    if (num18 == 1)
                    {
                        items[slot] = new RegionalChestItem((inputLayer._settings.Silver == 9 ? 21 : 705));
                    }
                    items.Stack(slot) = stack10;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num19 = inputLayer._random.Next(2);
                    int stack11 = inputLayer._random.Next(25) + 25;
                    if (num19 == 0)
                    {
                        items[slot] = new RegionalChestItem(40);
                    }
                    if (num19 == 1)
                    {
                        items[slot] = new RegionalChestItem(42);
                    }
                    items.Stack(slot) = stack11;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int stack12 = inputLayer._random.Next(3) + 3;
                    items[slot] = new RegionalChestItem(28);
                    items.Stack(slot) = stack12;
                    slot++;
                }
                if (inputLayer._random.Next(3) > 0)
                {
                    int num20 = inputLayer._random.Next(9);
                    int stack13 = inputLayer._random.Next(1, 3);
                    if (num20 == 0)
                    {
                        items[slot] = new RegionalChestItem(289);
                    }
                    if (num20 == 1)
                    {
                        items[slot] = new RegionalChestItem(298);
                    }
                    if (num20 == 2)
                    {
                        items[slot] = new RegionalChestItem(299);
                    }
                    if (num20 == 3)
                    {
                        items[slot] = new RegionalChestItem(290);
                    }
                    if (num20 == 4)
                    {
                        items[slot] = new RegionalChestItem(303);
                    }
                    if (num20 == 5)
                    {
                        items[slot] = new RegionalChestItem(291);
                    }
                    if (num20 == 6)
                    {
                        items[slot] = new RegionalChestItem(304);
                    }
                    if (num20 == 7)
                    {
                        items[slot] = new RegionalChestItem(2322);
                    }
                    if (num20 == 8)
                    {
                        items[slot] = new RegionalChestItem(2329);
                    }
                    items.Stack(slot) = stack13;
                    slot++;
                }
                if (inputLayer._random.Next(3) != 0)
                {
                    int stack14 = inputLayer._random.Next(2, 5);
                    items[slot] = new RegionalChestItem(2350);
                    items.Stack(slot) = stack14;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int stack15 = inputLayer._random.Next(11) + 10;
                    if (style == 11)
                    {
                        items[slot] = new RegionalChestItem(974);
                    }
                    else
                    {
                        items[slot] = new RegionalChestItem(8);
                    }
                    items.Stack(slot) = stack15;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    items[slot] = new RegionalChestItem(72);
                    items.Stack(slot) = inputLayer._random.Next(50, 90);
                    slot++;
                }
            }
            else if (k < inputLayer._settings.Height - 250 || (inputLayer._settings.Remix && (requestedStyle == 7 || requestedStyle == 14)))
            {
                if (contain > 0)
                {
                    items[slot] = new RegionalChestItem(contain);
                    items.RollPrefix(slot);
                    slot++;
                    if (snow && inputLayer._random.Next(5) == 0)
                    {
                        items[slot] = new RegionalChestItem(3199);
                        slot++;
                    }
                    if (desert)
                    {
                        if (inputLayer._random.Next(7) == 0)
                        {
                            items[slot] = new RegionalChestItem(4346);
                            slot++;
                        }
                        if (inputLayer._random.Next(15) == 0)
                        {
                            items[slot] = new RegionalChestItem(4066);
                            slot++;
                        }
                    }
                    if (jungle && inputLayer._random.Next(6) == 0)
                    {
                        items[slot++] = new RegionalChestItem(3360);
                        items[slot++] = new RegionalChestItem(3361);
                    }
                    if (jungle && inputLayer._random.Next(10) == 0) items[slot++] = new RegionalChestItem(4426);
                    if (water)
                    {
                        if (inputLayer._random.Next(2) == 0) items[slot++] = new RegionalChestItem(4425);
                        if (inputLayer._random.Next(2) == 0) items[slot++] = new RegionalChestItem(4460);
                    }
                    if (dungeon && (!loot.ShadowKeyGenerated || inputLayer._random.Next(3) == 0))
                    {
                        loot.ShadowKeyGenerated = true;
                        items[slot] = new RegionalChestItem(329);
                        slot++;
                    }
                }
                else
                {
                    int num21 = inputLayer._random.Next(7);
                    bool flag14 = k > inputLayer._region._holeLavaLine;
                    if (inputLayer._settings.Remix)
                    {
                        flag14 = (double)k > inputLayer._region._worldSurface && (double)k < inputLayer._region._rockLayer;
                    }
                    int maxValue = 20;
                    if (inputLayer._settings.Anniversary)
                    {
                        maxValue = 15;
                    }
                    if (inputLayer._random.Next(maxValue) == 0 && flag14)
                    {
                        items[slot] = new RegionalChestItem(906);
                        items.RollPrefix(slot);
                    }
                    else if (inputLayer._random.Next(15) == 0)
                    {
                        items[slot] = new RegionalChestItem(997);
                        items.RollPrefix(slot);
                    }
                    else
                    {
                        if (num21 == 0)
                        {
                            items[slot] = new RegionalChestItem(49);
                            items.RollPrefix(slot);
                        }
                        if (num21 == 1)
                        {
                            items[slot] = new RegionalChestItem(50);
                            items.RollPrefix(slot);
                        }
                        if (num21 == 2)
                        {
                            items[slot] = new RegionalChestItem(53);
                            items.RollPrefix(slot);
                        }
                        if (num21 == 3)
                        {
                            items[slot] = new RegionalChestItem(54);
                            items.RollPrefix(slot);
                        }
                        if (num21 == 4)
                        {
                            items[slot] = new RegionalChestItem(5011);
                            items.RollPrefix(slot);
                        }
                        if (num21 == 5)
                        {
                            items[slot] = new RegionalChestItem(975);
                            items.RollPrefix(slot);
                        }
                        if (num21 == 6)
                        {
                            items[slot] = new RegionalChestItem(930);
                            items.RollPrefix(slot);
                            slot++;
                            items[slot] = new RegionalChestItem(931);
                            items.Stack(slot) = inputLayer._random.Next(26) + 25;
                        }
                    }
                    slot++;
                    if (mushroom && inputLayer._random.Next(2) == 0) items[slot++] = new RegionalChestItem(4450);
                    else if (mushroom)
                    {
                        items[slot++] = new RegionalChestItem(4779);
                        items[slot++] = new RegionalChestItem(4780);
                        items[slot++] = new RegionalChestItem(4781);
                    }
                }
                if (inputLayer._random.Next(5) == 0)
                {
                    items[slot] = new RegionalChestItem(43);
                    slot++;
                }
                if (inputLayer._random.Next(3) == 0)
                {
                    items[slot] = new RegionalChestItem(167);
                    slot++;
                }
                if (inputLayer._random.Next(4) == 0)
                {
                    items[slot] = new RegionalChestItem(51);
                    items.Stack(slot) = inputLayer._random.Next(26) + 25;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num22 = inputLayer._random.Next(2);
                    int stack16 = inputLayer._random.Next(8) + 3;
                    if (num22 == 0)
                    {
                        items[slot] = new RegionalChestItem((inputLayer._settings.Gold == 8 ? 19 : 706));
                    }
                    if (num22 == 1)
                    {
                        items[slot] = new RegionalChestItem((inputLayer._settings.Silver == 9 ? 21 : 705));
                    }
                    items.Stack(slot) = stack16;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num23 = inputLayer._random.Next(2);
                    int stack17 = inputLayer._random.Next(26) + 25;
                    if (num23 == 0)
                    {
                        items[slot] = new RegionalChestItem(41);
                    }
                    if (num23 == 1)
                    {
                        items[slot] = new RegionalChestItem(279);
                    }
                    items.Stack(slot) = stack17;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int stack18 = inputLayer._random.Next(3) + 3;
                    items[slot] = new RegionalChestItem(188);
                    items.Stack(slot) = stack18;
                    slot++;
                }
                if (inputLayer._random.Next(3) > 0)
                {
                    int num24 = inputLayer._random.Next(6);
                    int stack19 = inputLayer._random.Next(1, 3);
                    if (num24 == 0)
                    {
                        items[slot] = new RegionalChestItem(296);
                    }
                    if (num24 == 1)
                    {
                        items[slot] = new RegionalChestItem(295);
                    }
                    if (num24 == 2)
                    {
                        items[slot] = new RegionalChestItem(299);
                    }
                    if (num24 == 3)
                    {
                        items[slot] = new RegionalChestItem(302);
                    }
                    if (num24 == 4)
                    {
                        items[slot] = new RegionalChestItem(303);
                    }
                    if (num24 == 5)
                    {
                        items[slot] = new RegionalChestItem(305);
                    }
                    items.Stack(slot) = stack19;
                    slot++;
                }
                if (inputLayer._random.Next(3) > 1)
                {
                    int num25 = inputLayer._random.Next(6);
                    int stack20 = inputLayer._random.Next(1, 3);
                    if (num25 == 0)
                    {
                        items[slot] = new RegionalChestItem(301);
                    }
                    if (num25 == 1)
                    {
                        items[slot] = new RegionalChestItem(297);
                    }
                    if (num25 == 2)
                    {
                        items[slot] = new RegionalChestItem(304);
                    }
                    if (num25 == 3)
                    {
                        items[slot] = new RegionalChestItem(2329);
                    }
                    if (num25 == 4)
                    {
                        items[slot] = new RegionalChestItem(2351);
                    }
                    if (num25 == 5)
                    {
                        items[slot] = new RegionalChestItem(2326);
                    }
                    items.Stack(slot) = stack20;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int stack21 = inputLayer._random.Next(2, 5);
                    items[slot] = new RegionalChestItem(2350);
                    items.Stack(slot) = stack21;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num26 = inputLayer._random.Next(2);
                    int stack22 = inputLayer._random.Next(15) + 15;
                    if (num26 == 0)
                    {
                        if (style == 11)
                        {
                            items[slot] = new RegionalChestItem(974);
                        }
                        else
                        {
                            items[slot] = new RegionalChestItem(8);
                        }
                    }
                    if (num26 == 1)
                    {
                        items[slot] = new RegionalChestItem(282);
                    }
                    items.Stack(slot) = stack22;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    items[slot] = new RegionalChestItem(73);
                    items.Stack(slot) = inputLayer._random.Next(1, 3);
                    slot++;
                }
            }
            else
            {
                if (contain > 0)
                {
                    items[slot] = new RegionalChestItem(contain);
                    items.RollPrefix(slot);
                    slot++;
                    if (underworld && inputLayer._random.Next(5) == 0)
                    {
                        items[slot] = new RegionalChestItem(5010);
                        slot++;
                    }
                    if (underworld && inputLayer._random.Next(10) == 0)
                    {
                        items[slot] = new RegionalChestItem(4443);
                        slot++;
                    }
                    if (underworld && inputLayer._random.Next(10) == 0)
                    {
                        items[slot] = new RegionalChestItem(4737);
                        slot++;
                    }
                    if (underworld && inputLayer._random.Next(10) == 0)
                    {
                        items[slot] = new RegionalChestItem(4551);
                        slot++;
                    }
                }
                else
                {
                    int num27 = inputLayer._random.Next(4);
                    if (num27 == 0)
                    {
                        items[slot] = new RegionalChestItem(49);
                        items.RollPrefix(slot);
                    }
                    if (num27 == 1)
                    {
                        items[slot] = new RegionalChestItem(50);
                        items.RollPrefix(slot);
                    }
                    if (num27 == 2)
                    {
                        items[slot] = new RegionalChestItem(53);
                        items.RollPrefix(slot);
                    }
                    if (num27 == 3)
                    {
                        items[slot] = new RegionalChestItem(54);
                        items.RollPrefix(slot);
                    }
                    slot++;
                }
                if (inputLayer._random.Next(3) == 0)
                {
                    items[slot] = new RegionalChestItem(167);
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num28 = inputLayer._random.Next(2);
                    int stack23 = inputLayer._random.Next(15) + 15;
                    if (num28 == 0)
                    {
                        items[slot] = new RegionalChestItem(117);
                    }
                    if (num28 == 1)
                    {
                        items[slot] = new RegionalChestItem((inputLayer._settings.Gold == 8 ? 19 : 706));
                    }
                    items.Stack(slot) = stack23;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num29 = inputLayer._random.Next(2);
                    int stack24 = inputLayer._random.Next(25) + 50;
                    if (num29 == 0)
                    {
                        items[slot] = new RegionalChestItem(265);
                    }
                    if (num29 == 1)
                    {
                        if (inputLayer._settings.Silver == 168)
                        {
                            items[slot] = new RegionalChestItem(4915);
                        }
                        else
                        {
                            items[slot] = new RegionalChestItem(278);
                        }
                    }
                    items.Stack(slot) = stack24;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int stack25 = inputLayer._random.Next(6) + 15;
                    items[slot] = new RegionalChestItem(227);
                    items.Stack(slot) = stack25;
                    slot++;
                }
                if (inputLayer._random.Next(4) > 0)
                {
                    int num30 = inputLayer._random.Next(8);
                    int stack26 = inputLayer._random.Next(1, 3);
                    if (num30 == 0)
                    {
                        items[slot] = new RegionalChestItem(296);
                    }
                    if (num30 == 1)
                    {
                        items[slot] = new RegionalChestItem(295);
                    }
                    if (num30 == 2)
                    {
                        items[slot] = new RegionalChestItem(293);
                    }
                    if (num30 == 3)
                    {
                        items[slot] = new RegionalChestItem(288);
                    }
                    if (num30 == 4)
                    {
                        items[slot] = new RegionalChestItem(294);
                    }
                    if (num30 == 5)
                    {
                        items[slot] = new RegionalChestItem(297);
                    }
                    if (num30 == 6)
                    {
                        items[slot] = new RegionalChestItem(304);
                    }
                    if (num30 == 7)
                    {
                        items[slot] = new RegionalChestItem(2323);
                    }
                    items.Stack(slot) = stack26;
                    slot++;
                }
                if (inputLayer._random.Next(3) > 0)
                {
                    int num31 = inputLayer._random.Next(8);
                    int stack27 = inputLayer._random.Next(1, 3);
                    if (num31 == 0)
                    {
                        items[slot] = new RegionalChestItem(305);
                    }
                    if (num31 == 1)
                    {
                        items[slot] = new RegionalChestItem(301);
                    }
                    if (num31 == 2)
                    {
                        items[slot] = new RegionalChestItem(302);
                    }
                    if (num31 == 3)
                    {
                        items[slot] = new RegionalChestItem(288);
                    }
                    if (num31 == 4)
                    {
                        items[slot] = new RegionalChestItem(300);
                    }
                    if (num31 == 5)
                    {
                        items[slot] = new RegionalChestItem(2351);
                    }
                    if (num31 == 6)
                    {
                        items[slot] = new RegionalChestItem(2348);
                    }
                    if (num31 == 7)
                    {
                        items[slot] = new RegionalChestItem(2345);
                    }
                    items.Stack(slot) = stack27;
                    slot++;
                }
                if (inputLayer._random.Next(3) == 0)
                {
                    int stack28 = inputLayer._random.Next(1, 3);
                    if (inputLayer._random.Next(2) == 0)
                    {
                        items[slot] = new RegionalChestItem(2350);
                    }
                    else
                    {
                        items[slot] = new RegionalChestItem(4870);
                    }
                    items.Stack(slot) = stack28;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    int num32 = inputLayer._random.Next(2);
                    int stack29 = inputLayer._random.Next(15) + 15;
                    if (num32 == 0)
                    {
                        items[slot] = new RegionalChestItem(8);
                    }
                    if (num32 == 1)
                    {
                        items[slot] = new RegionalChestItem(282);
                    }
                    items.Stack(slot) = stack29;
                    slot++;
                }
                if (inputLayer._random.Next(2) == 0)
                {
                    items[slot] = new RegionalChestItem(73);
                    items.Stack(slot) = inputLayer._random.Next(2, 5);
                    slot++;
                }
            }
            if (slot > 0 && chestTileType == 21)
            {
                if (style == 10 && inputLayer._random.Next(4) == 0)
                {
                    items[slot] = new RegionalChestItem(2204);
                    slot++;
                }
                if (style == 11 && inputLayer._random.Next(7) == 0)
                {
                    items[slot] = new RegionalChestItem(2198);
                    slot++;
                }
                if (sky && inputLayer._random.Next(3) == 0)
                {
                    items[slot] = new RegionalChestItem(2197);
                    slot++;
                }
                if (sky)
                {
                    int num33 = inputLayer._random.Next(6);
                    if (num33 == 0)
                    {
                        items[slot] = new RegionalChestItem(5258);
                    }
                    if (num33 == 1)
                    {
                        items[slot] = new RegionalChestItem(5226);
                    }
                    if (num33 == 2)
                    {
                        items[slot] = new RegionalChestItem(5254);
                    }
                    if (num33 == 3)
                    {
                        items[slot] = new RegionalChestItem(5238);
                    }
                    if (num33 == 4)
                    {
                        items[slot] = new RegionalChestItem(5255);
                    }
                    if (num33 == 5)
                    {
                        items[slot] = new RegionalChestItem(5388);
                    }
                    slot++;
                }
                if (sky)
                {
                    items[slot] = new RegionalChestItem(751);
                    items.Stack(slot) = inputLayer._random.Next(50, 101);
                    slot++;
                }
                if (style == 16) items[slot++] = new RegionalChestItem(2195);
                if (inputLayer._settings.StructureRules.IsDungeonWall(inputLayer.Cell(i, k).WallType) && inputLayer._random.Next(8) == 0)
                {
                    items[slot] = new RegionalChestItem(2192);
                    slot++;
                }
                if (style is >= 23 and <= 27 && inputLayer._random.Next(2) == 0)
                {
                    items[slot] = new RegionalChestItem(5234);
                    slot++;
                }
                if (style == 16)
                {
                    if (inputLayer._random.Next(5) == 0) items[slot++] = new RegionalChestItem(2767);
                    else
                    {
                        items[slot] = new RegionalChestItem(2766);
                        items.Stack(slot++) = inputLayer._random.Next(3, 8);
                    }
                }
            }
            if (slot <= 0 || chestTileType != 467)
            {
                continue;
            }
            if (sky && inputLayer._random.Next(3) == 0)
            {
                items[slot] = new RegionalChestItem(2197);
                slot++;
            }
            if (sky)
            {
                int num34 = inputLayer._random.Next(5);
                if (num34 == 0)
                {
                    items[slot] = new RegionalChestItem(5258);
                }
                if (num34 == 1)
                {
                    items[slot] = new RegionalChestItem(5226);
                }
                if (num34 == 2)
                {
                    items[slot] = new RegionalChestItem(5254);
                }
                if (num34 == 3)
                {
                    items[slot] = new RegionalChestItem(5238);
                }
                if (num34 == 4)
                {
                    items[slot] = new RegionalChestItem(5255);
                }
                slot++;
            }
            if (sky)
            {
                items[slot] = new RegionalChestItem(751);
                items.Stack(slot) = inputLayer._random.Next(50, 101);
                slot++;
            }
            if (style == 13 && inputLayer._random.Next(2) == 0)
            {
                items[slot] = new RegionalChestItem(5234);
                slot++;
            }
        }
        inputLayer.StoreStructureChest((i - 1, k - 2, items.CaptureItems()));
        return true;
    }

    internal static void StoreStructureChest(this PassLayer inputLayer, (int X, int Y, byte[][] Items) chest)
    {
        ChunkCoord owner = inputLayer._geometry.GetChunkCoord(chest.X, chest.Y);
        if (!inputLayer.ChestData.StructureChests.TryGetValue(owner, out List<(int X, int Y, byte[][] Items)>? chests)) inputLayer.ChestData.StructureChests.Add(owner, chests = new());
        List<(int X, int Y, byte[][] Items)> order = inputLayer.ChestData.StructureChestOrder;
        int localIndex = chests.Count, index = order.Count;
        if (inputLayer._version is ChunkGenerator.RegionalPyramidsVersion or ChunkGenerator.RegionalSurfaceChestsVersion or ChunkGenerator.RegionalJungleChestsPlacementVersion or
            ChunkGenerator.RegionalWaterChestsVersion or ChunkGenerator.RegionalSpiderCavesVersion or ChunkGenerator.RegionalTempleVersion or ChunkGenerator.RegionalFloatingIslandHousesVersion)
        {
            // 按父结构或来源带的稳定次序插入，同一来源内保留母本的放置先后。
            Dictionary<byte[][], long> sources = inputLayer.ChestData.Sources ??= new();
            long source = inputLayer.TrialId;
            sources.Add(chest.Items, source);
            while (localIndex > 0 && sources[chests[localIndex - 1].Items] > source) localIndex--;
            while (index > 0 && sources[order[index - 1].Items] > source) index--;
        }
        chests.Insert(localIndex, chest);
        order.Insert(index, chest);
    }
}
