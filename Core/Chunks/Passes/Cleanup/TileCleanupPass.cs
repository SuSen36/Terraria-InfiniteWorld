using System;
using System.Collections.Generic;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;

/// <summary>沿用海岸植物的有序候选列，逐格回写清理造成的邻格变化。</summary>
public sealed class TileCleanupPass : ChunkGenPass
{
    internal sealed class CoastalCandidates(int width, int height)
    {
        internal sealed class CoastalColumn(int height)
        {
            internal readonly ulong[] Sand = new ulong[(height + 63) / 64];
            internal readonly ulong[] Wet = new ulong[(height + 63) / 64];
            internal readonly ulong[] Active = new ulong[(height + 63) / 64];
            internal readonly ulong[] DryAir = new ulong[(height + 63) / 64];
            internal readonly ulong[] Cleanup = new ulong[(height + 63) / 64];
        }

        private readonly CoastalColumn?[] _coastalColumns = new CoastalColumn?[width];

        internal CoastalColumn CoastalAt(int x) => _coastalColumns[x] ?? throw new InvalidOperationException("Missing production owner input for coastal cleanup.");

        internal void Observe(int x, int y, in TileSnapshot tile)
        {
            CoastalColumn column = _coastalColumns[x] ??= new CoastalColumn(height);
            int word = y / 64;
            ulong bit = 1UL << (y & 63);
            bool sand = tile.HasTile && TileID.Sets.Conversion.Sand[tile.TileType];
            bool special = tile.HasTile && (tile.Slope is 1 or 2 || tile.LiquidAmount > 0 && TileID.Sets.SlowlyDiesInWater[tile.TileType]) ||
                tile.TileType is 137 or 162 or 31 or 12 or 639 or 28 or 26 or 237 || TileID.Sets.BasicChest[tile.TileType] || tile.WallType is 13 or 14 or 87 && tile.LiquidAmount > 0;
            column.Wet[word] = (column.Wet[word] & ~bit) | (tile.LiquidAmount > 0 ? bit : 0);
            column.Sand[word] = (column.Sand[word] & ~bit) | (sand ? bit : 0);
            column.Active[word] = (column.Active[word] & ~bit) | (tile.HasTile ? bit : 0);
            column.DryAir[word] = (column.DryAir[word] & ~bit) | (!tile.HasTile && tile.LiquidAmount == 0 ? bit : 0);
            column.Cleanup[word] = (column.Cleanup[word] & ~bit) | (special ? bit : 0);
        }
    }

    private const int DripRoll = 0x44524950;
    private const int DripDepth = 0x44525044;
    private const int DripSource = 0x44525053;
    private const int SandDrip = 0x44525041;
    private readonly int _regionalVersion;

    public TileCleanupPass() : this(ChunkGenerator.RegionalTileCleanupVersion)
    {
    }

    internal TileCleanupPass(int regionalVersion)
        : base("Tile Cleanup", 0.3f,
            category: PassCategory.CleanupAndFraming,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            RegionalTerrain region = layer.Region;
            layer.PrepareCoastalFraming();
            CoastalCandidates candidates = region.LateIndex.Coastal ?? throw new InvalidOperationException("Missing cleanup owner index.");
            Dictionary<(int, int), int> styles = new();
            ICleanupChestReader reader = (ICleanupChestReader)layer._settings.StructureRules;
            foreach (PassLayer prior in layer._region.PublishedLayers)
            {
                if (prior.ExistingChestData is not { } chests) continue;
                foreach (List<(int X, int Y, byte[][] Items)> owner in chests.StructureChests.Values)
                foreach ((int x, int y, byte[][] items) in owner)
                {
                    int style = reader.ReadVanillaItem(items[0]) switch { 1156 => 23, 1571 => 24, 1569 => 25, 1260 => 26, 1572 => 27, _ => -1 };
                    if (style >= 0) styles.TryAdd((x, y), style);
                }
            }
            // 刷帧可能新增后续候选；只在本次试画中补充被改格及其下方滴水位，不能改写108层的共享前态。
            layer.BindColumns((RegionalTerrain.FrameDepthLimit + 4, 0, layer._settings.Height), band =>
            {
                int left = Math.Max(40, band.Left), right = Math.Min(layer._settings.Width - 40, band.Left + layer.Geometry.Width);
                ulong[]?[] touched = new ulong[layer.Geometry.Width][];
                layer._cleanupTouched = new();
                for (int x = left; x < right; x++)
                {
                    CoastalCandidates.CoastalColumn column = candidates.CoastalAt(x);
                    ulong[]? changed = touched[x - left];
                    int y = 40, end = layer._settings.Height - 40;
                    while (y < end)
                    {
                        int word = y / 64, offset = y & 63, count = Math.Min(64 - offset, end - y);
                        ulong above = column.Active[word] << 1;
                        if (word > 0) above |= column.Active[word - 1] >> 63;
                        ulong eligible = (column.Cleanup[word] | column.DryAir[word] & above | (changed?[word] ?? 0)) >> offset;
                        int skip = Math.Min(count, BitOperations.TrailingZeroCount(eligible));
                        y += skip;
                        if (skip == count) continue;
                        CleanupAt(x, y++);
                        foreach ((int col, int row) in layer._cleanupTouched)
                        {
                            if (col < x || col >= right) continue;
                            ulong[] extra = touched[col - left] ??= new ulong[column.Active.Length];
                            extra[row >> 6] |= 1UL << (row & 63);
                            if (row + 1 < end) extra[(row + 1) >> 6] |= 1UL << ((row + 1) & 63);
                            if (col == x) changed = extra;
                        }
                        layer._cleanupTouched.Clear();
                    }
                }
                layer._cleanupTouched = null;
            });

            void CleanupAt(int x, int y)
            {
                ref TileSnapshot tile = ref layer.Cell(x, y);
                if (tile.HasTile && (tile.Slope == 2 && layer.Cell(x + 1, y).HalfBlock || tile.Slope == 1 && layer.Cell(x - 1, y).HalfBlock))
                {
                    tile = ref layer.Cell(x, y, true);
                    tile.Slope = 0;
                    tile.HalfBlock = true;
                }
                if (tile.HasTile && tile.LiquidAmount > 0 && TileID.Sets.SlowlyDiesInWater[tile.TileType]) layer.KillCoastalDecoration(x, y);
                if (!tile.HasTile && tile.LiquidAmount == 0 && layer.CoastalSolid(x, y - 1))
                {
                    ChunkRandomState column = new(region.Settings.Seed, layer.PlantGlobalX(x));
                    if (column.HashRange(y, DripRoll, 0, 3) != 0) PlaceCleanupDrip((x, y), column);
                }
                if (tile.TileType == 137 && tile.FrameY / 18 is <= 2 or 5)
                {
                    int side = x + (tile.FrameX >= 18 ? 1 : -1);
                    if (layer.Cell(side, y).HalfBlock || layer.Cell(side, y).Slope != 0) layer.Cell(side, y, true).HasTile = false;
                }
                else if (tile.TileType == 162 && layer.Cell(x, y + 1).LiquidAmount == 0 && layer.SmoothCanKill(x, y))
                {
                    TileSnapshot above = layer.Cell(x, y - 1);
                    if (!above.HasTile || !TileID.Sets.BasicChest[above.TileType] && !TileID.Sets.BasicDresser[above.TileType]) layer.Cell(x, y, true).HasTile = false;
                }
                if (tile.WallType is 13 or 14 && tile.LiquidAmount > 0) layer.Cell(x, y, true).LiquidAmount = 0;
                ushort type = tile.TileType;
                bool chest = TileID.Sets.BasicChest[type];
                if (chest || type is 31 or 12 or 639 or 28)
                {
                    int frameCol = tile.FrameX / 18, frameRow = tile.FrameY / 18;
                    int left = x - frameCol % 2, top = y - (chest ? frameRow : frameRow % 2);
                    int styleX = frameCol / 2, styleY = chest ? 0 : frameRow / 2;
                    if (type == 31 && !layer._settings.BothEvils) styleX = (layer._settings.Drunk ? tile.WallType == 83 : layer._settings.Crimson) ? 1 : 0;
                    else if (chest && styles.TryGetValue((left, top), out int style)) styleX = style;
                    for (int dx = 0; dx < 2; dx++)
                    {
                        for (int dy = 0; dy < 2; dy++)
                        {
                            ref TileSnapshot part = ref layer.Cell(left + dx, top + dy, true);
                            part.HasTile = true;
                            part.Slope = 0;
                            part.HalfBlock = false;
                            part.TileType = type;
                            part.FrameX = (short)(dx * 18 + styleX * 36);
                            part.FrameY = (short)(dy * 18 + styleY * 36);
                        }
                        if (type == 31) continue;
                        ref TileSnapshot support = ref layer.Cell((left + dx), (top + 2), true);
                        if (!support.HasTile)
                        {
                            support.HasTile = true;
                            if (!layer.LateSolid(support.TileType) || layer._settings.StructureRules.IsSolidTop(support.TileType)) support.TileType = 0;
                        }
                        support.HalfBlock = false;
                        support.Slope = 0;
                    }
                }
                if (tile.TileType == 26) CleanupEvilAltar(layer, x, y);
                if (tile.TileType == 237 && layer.Cell(x, y + 1).TileType == 232) layer.Cell(x, y + 1, true).TileType = 226;
                if (tile.WallType == 87 && tile.LiquidAmount > 0) layer.Cell(x, y, true).LiquidAmount = 0;
            }

            void PlaceCleanupDrip((int X, int Y) site, ChunkRandomState column)
            {
                (int x, int y) = site;
                ushort type = 0;
                int reach = column.HashRange(y, DripDepth, 15, 21);
                for (int d = 2; d <= reach; d++)
                {
                    TileSnapshot source = layer.Cell(x, y - d);
                    if (source.LiquidAmount < 128 || source.LiquidType == LiquidID.Shimmer || column.HashRange(y, DripSource + d, 0, d) > 1) continue;
                    type = layer.Cell(x, y).WallType == 86 || source.LiquidType == LiquidID.Honey ? (ushort)375 : source.LiquidType == LiquidID.Lava ? (ushort)374 : (ushort)373;
                    break;
                }
                if (type == 0)
                {
                    reach = column.HashRange(y, DripDepth + 1, 3, 11);
                    for (int d = 1; d <= reach; d++)
                    {
                        TileSnapshot source = layer.Cell(x, y + d);
                        if (source.LiquidAmount < 200 || source.LiquidType == LiquidID.Shimmer || column.HashRange(y, DripSource - d, 0, d * 3) > 1) continue;
                        type = source.LiquidType == LiquidID.Honey ? (ushort)375 : source.LiquidType == LiquidID.Lava ? (ushort)374 : (ushort)373;
                        break;
                    }
                }
                if (type == 0 && column.HashRange(y, SandDrip, 0, 4) == 0)
                {
                    ushort support = layer.Cell(x, y - 1).TileType;
                    if (TileID.Sets.Conversion.Sandstone[support] || TileID.Sets.Conversion.HardenedSand[support]) type = 461;
                }
                if (type > 0)
                {
                    ref TileSnapshot drip = ref layer.Cell(x, y, true);
                    drip.HasTile = true;
                    drip.TileType = type;
                    drip.FrameX = drip.FrameY = 0;
                }
            }
        });
    }

    private static void CleanupEvilAltar(PassLayer layer, int x, int y)
    {
        TileSnapshot altar = layer.Cell(x, y);
        int left = x - (altar.FrameX / 18 % 3), top = y - altar.FrameY / 18;
        int style = layer._settings.BothEvils ? altar.FrameX / 54 : (layer._settings.Drunk ? altar.WallType == 83 : layer._settings.Crimson) ? 1 : 0;
        for (int dx = 0; dx < 3; dx++)
        {
            for (int dy = 0; dy < 2; dy++)
            {
                ref TileSnapshot part = ref layer.Cell(left + dx, top + dy, true);
                part.HasTile = true;
                part.Slope = 0;
                part.HalfBlock = false;
                part.TileType = 26;
                part.FrameX = (short)(dx * 18 + 54 * style);
                part.FrameY = (short)(dy * 18);
            }
            ref TileSnapshot support = ref layer.Cell(left + dx, top + 2, true);
            bool unsuitable = !layer.LateSolid(support.TileType) || layer._settings.StructureRules.IsSolidTop(support.TileType);
            if (!support.HasTile || unsuitable)
            {
                support.HasTile = true;
                if (!layer._settings.StructureRules.IsPlatform(support.TileType))
                {
                    if (support.TileType == 484) support.TileType = 397;
                    else if (unsuitable || layer._settings.StructureRules.IsBoulder(support.TileType)) support.TileType = 0;
                }
            }
            support.Slope = 0;
            support.HalfBlock = false;
            if (layer.Cell(left + dx, top + 3).TileType == 28 && layer.Cell(left + dx, top + 3).FrameY % 36 >= 18)
            {
                ref TileSnapshot pot = ref layer.Cell(left + dx, top + 3, true);
                pot.TileType = 0;
                pot.HasTile = false;
            }
        }
        for (int row = top; row <= top + 2; row++)
        {
            ref TileSnapshot west = ref layer.Cell(left - 1, row);
            ref TileSnapshot east = ref layer.Cell(left + 3, row);
            if (west.TileType is 28 or 12 or 639 && west.FrameX % 36 < 18)
            {
                layer.Cell(left - 1, row, true).TileType = 0;
                west.HasTile = false;
            }
            if ((east.TileType is 28 or 12 || west.TileType == 639) && east.FrameX % 36 >= 18)
            {
                layer.Cell(left + 3, row, true).TileType = 0;
                east.HasTile = false;
            }
        }
    }
}

internal interface ICleanupChestReader
{
    int ReadVanillaItem(byte[] payload);
}
