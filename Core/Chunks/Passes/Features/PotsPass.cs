using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 陶罐。对应原版 "Pots" 生成段。
///
/// 原版参数：
///   num3 = maxTilesX * maxTilesY * 0.0008；星星世界另乘倍率。
///   每个罐子：y = genRand.Next((int)GenVars.worldSurfaceHigh, maxTilesY - 10)
///             x = genRand.Next(20, maxTilesX - 20)
///   沿该列向下，先找第一个"实心且上方不是岩浆/微光"的格作为地面；再继续向下，
///   对每行l调PlacePot(x, l, 28, style)：
///     x..x+1两列、l-1..l两行必须没有图格；l+1两列必须nactive、非halfBrick、slope 0、
///     tileSolid —— 满足才写2x2的28号图格。
///   样式先取genRand.Next(0, 4)，再按"罐底图格/墙"覆盖成对应材质的样式段：
///     147/161/162 → 4..6；60（丛林草）→ 7..9；地牢墙 → 10..12；
///     41/43/44/481/482/483 → 10..12；22/23/25 → 16..18；199/200/203/204 → 22..24；
///     367 → 31..33；226 → 28..30；墙187/216 → 34..36；低于地狱层 → 13..15。
///   此阶段把137、130标成实心，允许陶罐落在这些图格上。
///
/// 每个全球候选独立重抽位置，失败次数跨重抽累计。整条落点轨迹只试画一次，按相交块提交。
/// </summary>
public sealed class PotsPass : ChunkGenPass
{
    /// <summary>面积密度：每格期望罐子数0.0008。</summary>
    private const double VanillaDensityPerTile = 0.0008;

    private const int FailureLimit = 10_000;
    private const int BoundaryHalfWidth = 16;
    private readonly int _regionalVersion;

    public PotsPass() : this(0)
    {
    }

    internal PotsPass(int regionalVersion)
        : base("Pots", 1.0f,
            category: PassCategory.ResourceAndObject,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            input._lateSolid[130] = input._lateSolid[137] = true;
            if (input._settings.NoTraps) input._lateSolid[138] = false;
            // 交界先试画，左右来源都能看见交界的占位，不会各自覆盖同一只罐子。
            // 普通陶罐只多读写右侧一列；三连机关还会刷邻帧，仍使用完整页。
            if (!input._settings.NoTraps) input.BoundaryColumns = (BoundaryHalfWidth, 1);
            input.DrawBoundary = edge => Draw(input, (edge, true));
            input.BindColumns((0, input.Region.SurfaceLow - 1, input._settings.Height - 20), band => Draw(input, (band, false)));
        })?.ProjectStructures(ctx);
    }

    private static void Draw(PassLayer layer, (PassLayer.SourceBand Band, bool Boundary) source)
    {
        TerrainRegionSettings settings = layer._settings;
        int start = source.Band.Left + (source.Boundary ? -BoundaryHalfWidth : BoundaryHalfWidth);
        int width = source.Boundary ? BoundaryHalfWidth * 2 : layer.Geometry.Width - BoundaryHalfWidth * 2;
        ChunkRandomState domain = new(settings.Seed, source.Band.Index);
        int seed = domain.HashRange(layer._version, source.Boundary ? 1 : 0, 0, int.MaxValue);
        double area = (double)width * settings.Height;
        if (settings.NoTraps)
        {
            layer._lateSolid[138] = true;
            int traps = SourceDensity.Count(seed, 1, area * 0.0004 / (settings.Remix ? 2 : 1));
            for (int i = 0; i < traps; i++)
            {
                ChunkRandomState trial = new(seed, ~i);
                int x = start + trial.HashRange(0, 1, 0, width);
                if (x < 50 || x >= settings.Width - 50) continue;
                Random random = new(trial.HashRange(0, 2, 0, int.MaxValue));
                layer.DecorationRandom = random;
                layer.FrameSeed = trial.HashRange(0, 3, 0, int.MaxValue);
                int bottom = settings.Height - 250;
                int y = random.Next(layer.Region.WorldLayers.Surface, bottom);
                while (y < bottom && !layer.Cell(x, y).HasTile) y++;
                y--;
                if (layer.Cell(x, y).LiquidType == LiquidID.Shimmer) continue;
                layer.PlaceTrapObject(x, y, 138, 0);
                layer.PlaceTrapObject(x + 2, y, 138, 0);
                layer.PlaceTrapObject(x + 1, y - 2, 138, 0);
            }
            layer.FrameSeed = null;
            layer._lateSolid[138] = false;
        }

        int count = SourceDensity.Count(seed, 0, area * VanillaDensityPerTile * settings.StarGameMultiplier);
        int left = Math.Max(0, start), right = Math.Min(settings.Width - 1, start + width);
        for (int i = 0; i < count; i++)
        {
            ChunkRandomState trial = new(seed, i);
            int x = start + trial.HashRange(0, 1, 0, width);
            if (x < left || x >= right) continue;
            Random random = new(trial.HashRange(0, 2, 0, int.MaxValue));
            double progress = (double)i / count;
            int failures = 0;
            // 空列没有可计数的落点；独立的空探上限避免全空来源永不结束。
            int emptyAttempts = 0;
            while (failures < FailureLimit && emptyAttempts < FailureLimit)
            {
                int y = random.Next(layer.Region._surfaceHigh, settings.Height - 10);
                if (progress > 0.93) y = settings.Height - 150;
                else if (progress > 0.75) y = layer.Region.SurfaceLow;
                if (failures != 0 || emptyAttempts != 0) x = random.Next(left, right);
                (bool placed, int rejected) = TryColumn(layer, (x, y, random, FailureLimit - failures));
                if (placed) break;
                failures += rejected;
                emptyAttempts = rejected == 0 ? emptyAttempts + 1 : 0;
            }
        }
    }

    private static (bool Placed, int Rejected) TryColumn(PassLayer layer, (int X, int Y, Random Random, int Budget) site)
    {
        int x = site.X, end = layer._settings.Height - 20;
        Random random = site.Random;
        int rejected = 0;
        int surface = layer._region._worldSurface;
        int underworld = layer._settings.Height - 200;
        IRegionalStructureAdapter rules = layer._settings.StructureRules;
        bool placed = false;
        bool foundGround = false;
        ReadOnlySpan<TileSnapshot> page = default;
        int start = site.Y;
        for (int y = start; y < end && rejected < site.Budget; y++)
        {
            if (y >= start + page.Length)
            {
                start = y;
                page = layer.ReadStoneColumn(x, y, end - y + 1);
            }
            int row = y - start;
            ref readonly TileSnapshot current = ref page[row];
            if (!foundGround)
            {
                foundGround = current.HasTile && layer.LateSolid(current.TileType) &&
                    (int)(row > 0 ? page[row - 1].LiquidType : layer.Cell(x, y - 1).LiquidType) is not (LiquidID.Lava or LiquidID.Shimmer);
                continue;
            }
            ushort wall = current.WallType;
            if (y < surface && wall == 0) continue;

            ref readonly TileSnapshot support = ref (row + 1 < page.Length ? ref page[row + 1] : ref layer.Cell(x, y + 1));
            ushort floor = support.TileType;
            // 同一列的失败行也要按母本顺序消耗样式随机数。材质互斥，墙和深度仍可逐次覆盖。
            int style = random.Next(4);
            if (floor is 147 or 161 or 162) style = random.Next(4, 7);
            else if (floor == 60) style = random.Next(7, 10);
            if (wall != 0 && rules.IsDungeonWall(wall)) style = random.Next(10, 13);
            style = floor switch
            {
                41 or 43 or 44 or 481 or 482 or 483 => random.Next(10, 13),
                22 or 23 or 25 => random.Next(16, 19),
                199 or 200 or 203 or 204 => random.Next(22, 25),
                367 => random.Next(31, 34),
                226 => random.Next(28, 31),
                _ => style
            };
            if (wall is 187 or 216) style = random.Next(34, 37);
            if (y > underworld) style = random.Next(13, 16);
            if (!current.HasTile && current.LiquidType != LiquidID.Shimmer && support.HasTile && !support.Inactive &&
                !support.HalfBlock && support.Slope == 0 && layer.LateSolid(floor) &&
                !(row > 0 ? page[row - 1].HasTile : layer.Cell(x, y - 1).HasTile))
                placed = TryLatePot(layer, (x, y, style, random));
            if (placed) break;
            rejected++;
        }
        return (placed, rejected);
    }

    private static bool TryLatePot(PassLayer layer, (int X, int Y, int Style, Random Random) at)
    {
        (int x, int y, int style, Random random) = at;
        bool valid = !(layer._settings.Remix && x > layer._settings.Width * 0.48 && x < layer._settings.Width * 0.52 && y > layer._settings.Height - 220);
        // 首列已在列页内通过，才需要借右邻页。
        ref readonly TileSnapshot floor = ref layer.Cell(x + 1, y + 1);
        valid = valid && floor.HasTile && !floor.Inactive && !floor.HalfBlock && floor.Slope == 0 && layer.LateSolid(floor.TileType) &&
            !layer.Cell(x + 1, y - 1).HasTile && !layer.Cell(x + 1, y).HasTile;
        if (valid) valid = !layer.OceanDepths(x, y);
        if (valid)
        {
            int frame = random.Next(3) * 36;
            for (int dx = 0; dx < 2; dx++)
            for (int dy = 0; dy < 2; dy++)
            {
                ref TileSnapshot tile = ref layer.Cell(x + dx, y - 1 + dy, true);
                tile.HasTile = true;
                tile.TileType = 28;
                tile.FrameX = (short)(frame + dx * 18);
                tile.FrameY = (short)(style * 36 + dy * 18);
                tile.HalfBlock = false;
            }
        }
        return valid;
    }
}
