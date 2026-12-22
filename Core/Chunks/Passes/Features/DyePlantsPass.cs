using System;
using System.Collections.Generic;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>按来源列派生染料植物与郁金香候选，在两次放置之间按坐标成熟草药。</summary>
public sealed class DyePlantsPass : ChunkGenPass
{
    private const ushort DyePlantTile = 227;
    private const ushort GlowTulipTile = 656;
    private const int PlantMargin = 10;
    private const double DyeAttemptsPerColumn = 1;
    private const double TulipsPerColumn = 2.0 / 4200;
    private const int TulipTrials = 64;
    private const int CandidateSalt = 0x4450;
    private const int MatureSalt = 0x484D;
    private const int TulipSalt = 0x4754;

    /// <summary>原版统计邻域半径。</summary>
    private const int NearbyRadius = 90;

    public DyePlantsPass()
        : base("Dye Plants", 0.6f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalDyePlantsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            // 郁金香先偏移半带，五个探点再偏移10格；植被帧递归另计。
            int reach = ChunkGeometry.DefaultWidth / 2 + PlantMargin + RegionalTerrain.FrameDepthLimit + 2;
            layer.BindColumns((reach, 0, layer._settings.Height), band =>
            {
                foreach (PlantPlacement.Trial trial in layer.Trials((CandidateSalt, DyeAttemptsPerColumn, 0), band))
                {
                    int y = trial.Row(100, layer._settings.Height - 200);
                    // 未登记的天空不能借用活动位图；跳过已证明的空页，其他请求仍要合入待提交的草药。
                    if (layer.SkipOpenSky(trial.X, y) != y || !layer.Cell(trial.X, y).HasTile) continue;
                    PlantDye(layer, (trial.X, y), trial.RandomForShape());
                }
                List<(int X, int Y)> tulips = MatureTheHerbPlants(layer, band);
                foreach (PlantPlacement.Trial trial in layer.Trials((TulipSalt, TulipsPerColumn, 0), band))
                {
                    Random random = trial.RandomForShape();
                    int bottom = layer._settings.Height - (layer._settings.Remix ? 350 : 200);
                    for (int i = 0; i < TulipTrials; i++)
                    {
                        int x = trial.X + random.Next(-ChunkGeometry.DefaultWidth / 2, ChunkGeometry.DefaultWidth / 2);
                        if (x < PlantMargin || x >= layer._settings.Width - PlantMargin) continue;
                        int y = random.Next((int)layer.Region.Surface[x], bottom);
                        if (TryGrowingGlowTulip(layer, tulips, (x, y), random)) break;
                    }
                }
            });
        });
    }

    private static bool IsPlantLike(ushort tileType)
    {
        return tileType == 3 || tileType == 51 || tileType == 61 || tileType == 73 || tileType == 74 || tileType == 184;
    }

    private static void PlantDye(PassLayer layer, (int X, int Y) anchor, Random unifiedRandom)
    {
        (int i, int j) = anchor;
        int surface = (int)layer.Region.Surface[i];
        const int margin = 5;
        ref readonly TileSnapshot ground = ref layer.Cell(i, j);
        if (!ground.HasTile || i < margin || i > layer._settings.Width - margin || j < 95 || j > layer._settings.Height - 95)
        {
            return;
        }
        int radius = NearbyRadius;
        // Remix 的两次尝试之间可能刷帧，始终引用当前格。
        ref readonly TileSnapshot above = ref layer.Cell(i, j - 1);
        if ((j < surface || layer._settings.Remix) && (!above.HasTile || IsPlantLike(above.TileType)))
        {
            if (HasNearbyDye(false)) return;
            if (ground.TileType == 2 || ground.TileType == 109)
            {
                if (unifiedRandom.Next(4) == 0)
                {
                    PlaceDyeTile(j - 1, 4);
                }
                else
                {
                    PlaceDyeTile(j - 1, 3);
                }
            }
            else if (ground.TileType == 60)
            {
                if (unifiedRandom.Next(2) == 0)
                {
                    PlaceDyeTile(j - 1, 2);
                }
                else
                {
                    PlaceDyeTile(j - 1, 4);
                }
            }
            else if (ground.TileType == 53 && above.LiquidAmount == byte.MaxValue && layer.Cell(i, j - 2).LiquidAmount == byte.MaxValue)
            {
                PlaceDyeTile(j - 1, 2);
            }
            else if (ground.TileType == 80 && !layer.Cell(i - 1, j - 1).HasTile && !layer.Cell(i + 1, j - 1).HasTile)
            {
                bool valid = true;
                for (int x = i - 5; x <= i + 5; x++)
                for (int y = j - 5; y <= j + 15;)
                {
                    // 即使已排除该仙人掌，也要按原顺序读取余下的跨块列段。
                    ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(x, y, j + 16 - y);
                    foreach (ref readonly TileSnapshot tile in column)
                        if (tile.HasTile && tile.TileType is 112 or 234) valid = false;
                    y += column.Length;
                }
                if (valid)
                {
                    PlaceDyeTile(j - 1, 6);
                }
            }
        }
        if ((!(j >= surface) && !layer._settings.Remix) || j >= (layer._settings.Height - 200))
        {
            return;
        }
        if (!above.HasTile || IsPlantLike(above.TileType))
        {
            if (HasNearbyDye(false)) return;
            if (ground.TileType == 60)
            {
                if (unifiedRandom.Next(2) == 0)
                {
                    PlaceDyeTile(j - 1, 2);
                }
                else if (unifiedRandom.Next(2) == 0)
                {
                    PlaceDyeTile(j - 1, 0);
                }
                else
                {
                    PlaceDyeTile(j - 1, 1);
                }
            }
            else if (ground.TileType == 0 || ground.TileType == 1 || ground.TileType == 59)
            {
                if (unifiedRandom.Next(2) == 0)
                {
                    PlaceDyeTile(j - 1, 0);
                }
                else
                {
                    PlaceDyeTile(j - 1, 1);
                }
            }
            else if (above.LiquidAmount == byte.MaxValue && layer.Cell(i, j - 2).LiquidAmount == byte.MaxValue)
            {
                PlaceDyeTile(j - 1, 5);
            }
        }
        if (layer.Cell(i, j + 1).HasTile)
        {
            return;
        }
        if (!HasNearbyDye(true) && ground.TileType == 0)
        {
            PlaceDyeTile(j + 1, 7);
        }

        bool HasNearbyDye(bool anyStyle)
        {
            double pressure = layer.PlantPressure((i, j, radius), anyStyle);
            return pressure > 0 && unifiedRandom.NextDouble() * (1 + pressure) >= 1;
        }

        void PlaceDyeTile(int y, int style)
        {
            if (layer.PreparePlantPlacement((i, y), DyePlantTile))
            {
                // 只有放置锚点能新增 227，刷帧可移除植物或改变样式。
                PlaceDye(layer, i, y, style);
                if (layer.Cell(i, y).TileType == DyePlantTile && layer.Region._latePassIndex?.PlantRows is { } plants)
                    (plants[i] ??= new ulong[(layer._settings.Height + 63) >> 6])[y >> 6] |= 1UL << (y & 63);
                layer.FrameDecorationSquare(i, y);
                if (layer.Cell(i, y).HasTile) layer.FrameDecorationSquare(i, y);
            }
        }
    }

    private static void PlaceDye(PassLayer layer, int x, int y, int style)
    {
        bool flag = false;
        ref readonly TileSnapshot outer = ref layer.Cell(x, style == 7 ? y + 1 : y - 1);
        if (outer.HasTile && !IsPlantLike(outer.TileType)) return;
        if (style == 7)
        {
            flag = layer.DecorationSolid(x, y - 1) && !outer.HasTile;
        }
        else
        {
            if (style == 6)
            {
                ref readonly TileSnapshot cactus = ref layer.Cell(x, y + 1);
                if (cactus.HasTile && !cactus.Inactive && cactus.TileType == 80 && !layer.Cell(x - 1, y + 1).HasTile && !layer.Cell(x + 1, y + 1).HasTile)
                {
                    flag = true;
                }
            }
            else if (layer.DecorationSolid(x, y + 1) && !outer.HasTile)
            {
                switch (style)
                {
                case 5:
                    if (layer.Cell(x, y).LiquidAmount == byte.MaxValue && layer.Cell(x, y).LiquidType == LiquidID.Water)
                    {
                        flag = true;
                    }
                    break;
                default:
                    if (layer.Cell(x, y).LiquidAmount != 0)
                    {
                        break;
                    }
                    if (style == 3 || style == 4)
                    {
                        if (layer.Cell(x, y).WallType == 0)
                        {
                            flag = true;
                        }
                    }
                    else
                    {
                        flag = true;
                    }
                    break;
                }
            }
        }
        if (flag)
        {
            ref TileSnapshot target = ref layer.Cell(x, y, true);
            target.TileType = DyePlantTile;
            target.HasTile = true;
            target.HalfBlock = false;
            target.Slope = 0;
            target.FrameY = 0;
            target.FrameX = (short)(34 * style);
        }
    }

    private static List<(int X, int Y)> MatureTheHerbPlants(PassLayer layer, PassLayer.SourceBand band)
    {
        List<(int X, int Y)> tulips = new();
        int end = layer._settings.Height - PlantMargin;
        LatePassIndex? late = layer.Region._latePassIndex;
        ulong[]?[]? herbs = late?.HerbRows;
        PassLayer source = layer.Region.RequireLayer(ChunkGenerator.RegionalHerbsVersion);
        int right = Math.Min(layer._settings.Width, band.Left + layer.Geometry.Width);
        for (int x = Math.Max(0, band.Left); x < right; x++)
        {
            ChunkRandomState domain = new(layer._settings.Seed, layer.PlantGlobalX(x));
            double rock = layer.Region.Rock[x];
            // 岩层以上只查原有草药与郁金香。空页的初始材质、雪和矿脉均不产生这两种类型。
            int first = rock >= layer.Geometry.Height ? layer.SkipOpenSky(x, PlantMargin) : PlantMargin;
            for (int y = first; y < end;)
            {
                int limit = Math.Min(end, y + layer.Geometry.Height - layer._rowIndex[y].Cell);
                // 未观察的列段仍须按原顺序读入。跨块的最后一格必须同时有下方支撑的记录。
                ChunkCoord owner = layer.Geometry.GetChunkCoord(x, y);
                // Owners 只说明早期材料已登记，草药裁片可能尚未投影。
                bool indexed = herbs != null && !source.NeedsInput(owner) && late!.Owners.Contains(owner) &&
                    late.Owners.Contains(layer.Geometry.GetChunkCoord(x, limit));
                int start = y;
                ReadOnlySpan<TileSnapshot> column = indexed ? default : layer.ReadStoneColumn(x, y, limit - y);
                for (; y < limit; y++)
                {
                    if (indexed)
                    {
                        ulong bits = (herbs![x]?[y >> 6] ?? 0) & (ulong.MaxValue << (y & 63));
                        y = (y & ~63) + BitOperations.TrailingZeroCount(bits);
                        if (y >= limit) break;
                        if (bits == 0) { y--; continue; }
                    }
                    int offset = y - start;
                    ref readonly TileSnapshot tile = ref (indexed ? ref layer.Cell(x, y) : ref column[offset]);
                    if (y > rock && ((!tile.HasTile && tile.LiquidAmount == 0)))
                    {
                        // 列段末格仍在原行探查下方，不能提前装入下一块。
                        ref readonly TileSnapshot below = ref (offset + 1 < column.Length ? ref column[offset + 1] : ref layer.Cell(x, y + 1));
                        if (!tile.HasTile && tile.LiquidAmount == 0 && below.TileType is 59 or 0 && layer.DecorationSolid(x, y + 1) && (domain.HashRange(y, MatureSalt, 0, 25)) == 0)
                        {
                            ref TileSnapshot herb = ref layer.Cell(x, y, true);
                            herb.HasTile = true;
                            herb.TileType = 82;
                            herb.FrameX = 36;
                            herb.FrameY = 0;
                        }
                    }
                    // 先前为空的邻页在首次寻地后才有草药索引。新生草药也参与当行成熟抽样。
                    ushort type = layer.Cell(x, y).TileType;
                    if (type == GlowTulipTile) tulips.Add((x, y));
                    if (type != 82 || (domain.HashRange(y, MatureSalt + 1, 0, 3)) != 0) continue;
                    ref TileSnapshot mature = ref layer.Cell(x, y, true);
                    mature.TileType = 83;
                    if (mature.FrameX == 36 && (domain.HashRange(y, MatureSalt + 2, 0, 2)) == 0) mature.TileType = 84;
                    if (mature.FrameX == 108 && (domain.HashRange(y, MatureSalt + 3, 0, 3)) == 0) mature.TileType = 84;
                }
                y = limit;
            }
        }
        return tulips;
    }

    private static bool NoNearbyGlowTulips(PassLayer layer, List<(int X, int Y)> tulips, (int X, int Y) anchor, Random candidate)
    {
        (int i, int j) = anchor;
        const int radius = 120;
        double pressure = 0;
        int right = layer._settings.Width - 1 - PlantMargin, bottom = layer._settings.Height - 1 - PlantMargin;
        int minX = Math.Clamp(i - radius, PlantMargin, right), maxX = Math.Clamp(i + radius, PlantMargin, right);
        int minY = Math.Clamp(j - radius, PlantMargin, bottom), maxY = Math.Clamp(j + radius, PlantMargin, bottom);
        foreach ((int x, int y) in tulips)
        {
            if (x > maxX) break;
            if (x < minX || y < minY || y > maxY) continue;
            if (layer.Cell(x, y) is { HasTile: true, TileType: GlowTulipTile })
            {
                int dx = x - i, dy = y - j;
                pressure += Math.Max(0, 1 - (dx * dx + dy * dy) / (double)(radius * radius));
            }
        }
        return pressure == 0 || candidate.NextDouble() * (1 + pressure) < 1;
    }

    private static bool HasValidGroundForGlowTulipBelowSpot(PassLayer layer, int x, int y)
    {
        if (!layer.InsideDecorationRegion(x, y, 2))
        {
            return false;
        }
        TileSnapshot tile = layer.Cell(x, y + 1);
        if (!tile.HasTile)
        {
            return false;
        }
        ushort type = tile.TileType;
        if (type < 0)
        {
            return false;
        }
        if (type != 0 && type != 70 && type != 633 && type != 59 && type != 225 && !layer._settings.DecorationRules.ConvertibleGrass[type] && !layer._settings.DecorationRules.ConvertibleStone[type] && !layer._settings.DecorationRules.ConvertibleMoss[type])
        {
            return false;
        }
        return !tile.Inactive && !tile.HalfBlock && tile.Slope is not (1 or 2) && SolidGenerationMaterial(tile.TileType);
    }

    private static bool TryGrowingGlowTulip(PassLayer layer, List<(int X, int Y)> tulips, (int X, int Y) origin, Random random)
    {
        (int i, int j) = origin;
        int num = 5;
        for (int k = 0; k < num; k++)
        {
            int num2 = random.Next(Math.Max(10, i - 10), Math.Min(layer._settings.Width - 10, i + 10));
            int num3 = random.Next(Math.Max(10, j - 10), Math.Min(layer._settings.Height - 10, j + 10));
            if (!HasValidGroundForGlowTulipBelowSpot(layer, num2, num3) || !NoNearbyGlowTulips(layer, tulips, (num2, num3), random))
            {
                continue;
            }
            if (layer.PreparePlantPlacement((num2, num3), GlowTulipTile))
            {
                ref TileSnapshot target = ref layer.Cell(num2, num3, true);
                if (!target.HasTile || layer._settings.DecorationRules.CuttableTiles[target.TileType] || layer._settings.DecorationRules.BreakableWhenPlacing[target.TileType])
                {
                    target.HasTile = true;
                    target.TileType = GlowTulipTile;
                    target.Slope = 0;
                    target.HalfBlock = false;
                    target.FrameX = target.FrameY = 0;
                }
                if (target.HasTile) layer.FramePlantPlacementWithPots(num2, num3);
            }
            ref readonly TileSnapshot tile = ref layer.Cell(num2, num3);
            if (tile.HasTile && tile.TileType == GlowTulipTile)
            {
                // 只收录刷帧后仍存在的实格，沿用先列后行的命中顺序。
                int index = tulips.BinarySearch((num2, num3));
                if (index < 0) tulips.Insert(~index, (num2, num3));
                return true;
            }
        }
        return false;
    }
}
