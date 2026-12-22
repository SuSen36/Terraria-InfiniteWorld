using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class VinesPass : ChunkGenPass
{
    private const int Margin = 5;
    private const int GrowthMargin = 30;
    private const int RemixBottom = 200;
    private const int SurfaceGroup = 0;
    private const int MushroomGroup = 2;
    private const int HiveRadius = 20;
    private const int FrameSize = 18;
    private const int ReachX = 4;
    private const int ReachUp = 6;
    private const int ReachDown = 10;
    private const int DensityLimit = 60;
    private const int CandidateSalt = 0x564E;

    // 顺序与 LatePassIndex.Observe 的前六组一致，每个支撑按组、全局列和行派生随机数。
    private static readonly ushort[] VineTypes =
    {
        TileID.Vines, TileID.JungleVines, TileID.MushroomVines,
        TileID.CorruptVines, TileID.CrimsonVines, TileID.AshVines
    };

    public VinesPass()
        : base("Vines", 0.6f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalVinesVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            int mask = (1 << VineTypes.Length) - 1;
            LatePassIndex.GrowthSnapshot index = input.Region.LateIndex.FreezeGrowth(mask);
            Dictionary<ChunkCoord, List<(int X, ulong[]?[] Groups)>> columns = new();
            input.HasCandidates = owner => GetColumns(owner).Count != 0;
            input.BindSource(null, (_, owner) => Grow(owner));

            List<(int X, ulong[]?[] Groups)> GetColumns(ChunkCoord owner)
            {
                if (columns.TryGetValue(owner, out List<(int X, ulong[]?[] Groups)>? cached)) return cached;
                int left = checked((int)input.Geometry.GetChunkStartX(owner));
                int top = input.Geometry.GetChunkStartY(owner);
                List<(int X, ulong[]?[] Groups)> entries = new();
                foreach ((int x, ulong[]?[] groups) in index.GrowthColumns((left - HiveRadius, left + input.Geometry.Width + HiveRadius),
                    (top - ReachDown, top + input.Geometry.Height + ReachUp, mask))) entries.Add((x, groups));
                columns.Add(owner, entries);
                return entries;
            }

            void Grow(ChunkCoord owner)
            {
                RegionalTerrain region = input.Region;
                TerrainRegionSettings settings = region.Settings;
                int surfaceEnd = settings.Remix ? settings.Height - RemixBottom : region.WorldLayers.Surface;
                int top = input.Geometry.GetChunkStartY(owner);
                List<(int X, ulong[]?[] Groups)> entries = GetColumns(owner);
                foreach ((int x, ulong[]?[] groups) in entries)
                {
                    long globalX = input.PlantGlobalX(x);
                    ChunkRandomState domain = new(settings.Seed, globalX);
                    for (int group = 0; group < VineTypes.Length; group++)
                    {
                        if (groups[group] is not { } words) continue;
                        int end = group switch
                        {
                            SurfaceGroup => !settings.Remix ? (int)region.Surface[x] + 1 : surfaceEnd,
                            LatePassIndex.JungleGrassGroup => settings.Height - Margin,
                            _ => settings.Height
                        };
                        foreach (int y in LatePassIndex.Rows(words))
                        {
                            if (y >= end || y >= top + input.Geometry.Height + ReachUp) break;
                            if (y < top - ReachDown) continue;
                            if (group == LatePassIndex.JungleGrassGroup && y < Margin) continue;
                            ref readonly TileSnapshot source = ref input.Cell(x, y);
                            if (!source.HasTile || source.Slope is 3 or 4 || y < GrowthMargin || y >= settings.Height - GrowthMargin) continue;
                            // 本株随机域独立。下方已占用时只有丛林蜂巢可能替换可切割植物。
                            ref readonly TileSnapshot below = ref input.Cell(x, y + 1);
                            if (below.HasTile && (group != LatePassIndex.JungleGrassGroup || below.TileType == TileID.BeeHive ||
                                !settings.DecorationRules.CuttableTiles[below.TileType])) continue;
                            Random random = new(domain.HashRange(y, CandidateSalt + group, 0, int.MaxValue));
                            if (group == MushroomGroup && random.Next(5) != 0) continue;
                            if (group == SurfaceGroup && source.TileType == TileID.LeafBlock && random.Next(4) != 0) continue;
                            if (!AllowsMoreVines(input, (x, y), random)) continue;

                            ushort vine = VineTypes[group];
                            if (group == SurfaceGroup)
                            {
                                if (source.WallType is WallID.Flower or WallID.FlowerUnsafe or WallID.Grass or WallID.GrassUnsafe ||
                                    input.Cell(x, y + 1).WallType is WallID.Flower or WallID.FlowerUnsafe or WallID.Grass or WallID.GrassUnsafe)
                                    vine = TileID.VineFlowers;
                                if (settings.Remix && random.Next(5) == 0) vine = TileID.VineFlowers;
                            }
                            else if (group == LatePassIndex.JungleGrassGroup && TryJungleHive(input, (x, y), random)) continue;
                            if (random.Next(5) >= 3) continue;
                            int last = Math.Min(y + random.Next(1, 10), end - 1);
                            for (int row = y + 1; row <= last && !input.Cell(x, row).HasTile; row++)
                            {
                                ref TileSnapshot growth = ref input.Cell(x, row, true);
                                growth.HasTile = true;
                                growth.TileType = vine;
                                if (group == SurfaceGroup) LateGrowth.CopyAshTreeColor(ref growth, input.Cell(x, row - 1));
                            }
                        }
                    }
                }
                columns.Remove(owner);
            }
        });
    }

    internal static bool FrameVineSupport(PassLayer input, (int X, int Y) at)
    {
        (int x, int y) = at;
        ushort vine = input.Cell(x, y).TileType;
        ref readonly TileSnapshot above = ref input.Cell(x, y - 1);
        int support = above.HasTile && !above.Inactive && above.Slope is not (3 or 4) ? above.TileType : -1;
        bool converted = false;
        if (support != vine)
        {
            ushort next = support switch
            {
                TileID.JungleGrass or TileID.JungleVines => TileID.JungleVines,
                TileID.HallowedGrass or TileID.HallowedVines => TileID.HallowedVines,
                TileID.CorruptGrass or TileID.CorruptVines or TileID.CorruptJungleGrass => TileID.CorruptVines,
                TileID.CrimsonGrass or TileID.CrimsonVines or TileID.CrimsonJungleGrass => TileID.CrimsonVines,
                TileID.Grass or TileID.Vines when vine != TileID.VineFlowers => TileID.Vines,
                TileID.VineFlowers => TileID.VineFlowers,
                TileID.MushroomGrass or TileID.MushroomVines => TileID.MushroomVines,
                TileID.AshGrass or TileID.AshVines => TileID.AshVines,
                _ => 0
            };
            converted = next != 0 && next != vine;
            if (converted)
            {
                input.Cell(x, y, true).TileType = next;
                input.FrameDecorationSquare(x, y);
            }
            else if (next == 0 && !(vine is TileID.Vines or TileID.VineFlowers && support is TileID.Grass or TileID.LeafBlock))
                input.KillDecorationTile(x, y);
        }
        return converted;
    }

    private static bool TryJungleHive(PassLayer input, (int X, int Y) anchor, Random random)
    {
        (int x, int y) = anchor;
        if (x + 1 >= input._settings.Width) return false;
        TerrainRegionSettings settings = input.Region.Settings;
        bool bee = settings.NotTheBees && y < settings.Height - 10 &&
            input.Cell(x, y - 1) is { HasTile: true, Slope: not (3 or 4), TileType: TileID.JungleGrass or TileID.BeeHive or TileID.CrispyHoneyBlock } &&
            input.Cell(x + 1, y - 1) is { HasTile: true, Slope: not (3 or 4) };
        bool valid = bee || input.Cell(x + 1, y) is { HasTile: true, TileType: TileID.JungleGrass, Slope: not (3 or 4) } && random.Next(40) == 0;
        for (int col = x; valid && col <= x + 1; col++)
        for (int row = y + 1; valid && row <= y + 2; row++)
        {
            ref readonly TileSnapshot tile = ref input.Cell(col, row);
            if (tile.HasTile && (!settings.DecorationRules.CuttableTiles[tile.TileType] || tile.TileType == TileID.BeeHive) ||
                tile.LiquidAmount != 0 || settings.DecorationRules.HousingWalls[tile.WallType]) valid = false;
        }
        if (valid)
        {
            int radius = bee ? random.Next(3, 10) : HiveRadius;
            int bottom = y + radius;
            int left = Math.Max(0, x - radius);
            int right = Math.Min(settings.Width - 1, x + radius);
            for (int col = left; valid && col <= right; col++)
            for (int row = y - radius; valid && row <= bottom;)
            {
                ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(col, row, bottom - row + 1);
                for (int offset = 0; valid && offset < column.Length; offset++)
                    valid = column[offset] is not { HasTile: true, TileType: TileID.BeeHive };
                row += column.Length;
            }
        }
        if (valid)
        {
            for (int col = x; col <= x + 1; col++)
            for (int row = y + 1; row <= y + 2; row++) input.KillDecorationTile(col, row);
            for (int col = x; col <= x + 1; col++)
            for (int row = y + 1; row <= y + 2; row++)
            {
                ref TileSnapshot hive = ref input.Cell(col, row, true);
                hive.HasTile = true;
                hive.TileType = TileID.BeeHive;
                hive.FrameX = (short)((col - x) * FrameSize);
                hive.FrameY = (short)((row - y - 1) * FrameSize);
            }
        }
        return valid;
    }

    private static bool AllowsMoreVines(PassLayer input, (int X, int Y) origin, Random candidate)
    {
        (int x, int y) = origin;
        TerrainRegionSettings settings = input.Region.Settings;
        bool obstructedOrigin = Obstructs(x, y);
        double pressure = 0;
        int bottom = y + ReachDown;
        for (int col = Math.Max(0, x - ReachX); col <= Math.Min(settings.Width - 1, x + ReachX); col++)
        for (int row = y - ReachUp; row <= bottom;)
        {
            ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(col, row, bottom - row + 1);
            for (int offset = 0; offset < column.Length; offset++)
            {
                // 母本按底层类型计数，未激活的藤蔓也占密度。
                ushort type = column[offset].TileType;
                if (!TileID.Sets.IsVine[type]) continue;
                int targetY = row + offset;
                int weight = 1;
                if (!obstructedOrigin && targetY > y && Visible(col, targetY))
                    weight += (targetY - y) * (type == TileID.MushroomVines ? 20 : 2);
                {
                    int dx = col - x, dy = targetY - y;
                    pressure += weight / (1.0 + (dx * dx + dy * dy) / (double)(ReachDown * ReachDown));
                }
            }
            row += column.Length;
        }
        return candidate.NextDouble() * (DensityLimit + pressure) < DensityLimit;

        bool Obstructs(int col, int row) => (uint)col < (uint)settings.Width && input.Cell(col, row) is { HasTile: true, Inactive: false } tile && input.DecorationMaterialSolid(tile.TileType);

        bool Visible(int targetX, int targetY)
        {
            int dx = Math.Abs(targetX - x), dy = targetY - y, col = x, row = y;
            float xRate = dx == 0 ? 0f : Math.Max(1f, (float)dx / dy);
            float yRate = dx == 0 ? 1f : Math.Max(1f, (float)dy / dx);
            float xRemainder = 0, yRemainder = 0;
            bool horizontal = true, done = false, clear = true;
            while (!done && clear)
            {
                ref float remainder = ref (horizontal ? ref xRemainder : ref yRemainder);
                remainder += horizontal ? xRate : yRate;
                int steps = (int)remainder;
                remainder %= 1f;
                for (int i = 0; i < steps && clear && !done; i++)
                {
                    clear = !Obstructs(col, row) && (horizontal ? !Obstructs(col, row - 1) && !Obstructs(col, row + 1) : !Obstructs(col - 1, row) && !Obstructs(col + 1, row));
                    if (dx == 0 && dy == 0) done = true;
                    else if (horizontal) { col += Math.Sign(targetX - x); dx--; }
                    else { row++; dy--; }
                    if (dx == 0 && dy == 0 && steps == 1) done = true;
                }
                if (Obstructs(col, row)) clear = false;
                if (horizontal && dy > 0 || !horizontal && dx > 0) horizontal = !horizontal;
            }
            return clear;
        }
    }
}
