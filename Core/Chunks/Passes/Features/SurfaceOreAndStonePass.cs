using System;
using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 地表矿斑与石斑。对应原版 "Surface Ore and Stone"（AddGenPasses 第 71 项）。
///
/// 原版两段：
///   矿斑：数量 = rand(5 × maxTilesX/4200, 10 × maxTilesX/4200)，
///         每个在 [beachDistance, maxTilesX - beachDistance) 内取 x（避开中央 48%-52%）、
///         y ∈ [worldSurfaceLow, worldSurface)，与已有矿斑距离 ≥200，
///         然后 OrePatch(x, y)：向下找草层，按 1/3 概率选铁、否则铜，在草层下撒矿团；
///   石斑：数量 = rand(1, 7 × maxTilesX/4200)，避中央 47%-53%、距离 ≥100，
///         然后 StonePatch(x, y)：同样先定位草层，再撒石团。
///
/// 正式模式按全球固定距离抽取有界候选，保留草层检查、原有间距及矿石/石斑放置副作用。
/// </summary>
public sealed class SurfaceOreAndStonePass : ChunkGenPass
{
    // Next 的上界不包含在内：8400 列母本的数量均值为 14.5 和 7。
    private const double OreDensity = 14.5 / GenDensity.VanillaLargeMaxTilesX;
    private const double StoneDensity = 7.0 / GenDensity.VanillaLargeMaxTilesX;
    private const int SourceProbeLimit = GenDensity.VanillaLargeMaxTilesX / 420;
    private const int GroundProbeReach = 10;
    private const int OreSpacing = 200;
    private const int StoneOreSpacing = 100;

    private const int SaltOre = 9101;
    private const int SaltStone = 9102;
    private const int SaltOreKind = 9103;

    private readonly int _regionalVersion;

    public SurfaceOreAndStonePass() : this(0)
    {
    }

    internal SurfaceOreAndStonePass(int regionalVersion)
        : base("Surface Ore and Stone", 0.6f,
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
        ApplyLayer(ctx, static layer =>
        {
            List<int> patches = new();
            layer.OrePatches = patches;
            Dictionary<long, List<OreSite>> sites = new();
            // 重试只重抽 Y。先缓存合格的草层与抽样位置，邻带排斥不能依赖已生成块。
            List<OreSite> Sites(PassLayer.SourceBand source)
            {
                if (!sites.TryGetValue(source.Index, out List<OreSite>? entries))
                {
                    sites.Add(source.Index, entries = new());
                    foreach ((int? candidateX, Random random) in FeatureSources.Attempts(layer, (SaltOre, OreDensity, 0), source))
                    {
                        int x = candidateX!.Value;
                        if (x < GroundProbeReach || x >= layer._settings.Width - GroundProbeReach) continue;
                        (int low, int high, _, _) = FeatureSources.Bounds(layer.Region, x);
                        for (int attempt = 0; attempt < SourceProbeLimit; attempt++)
                        {
                            if (FindOre((layer, random), (x, random.Next(low, high), high)) is not OreSite site) continue;
                            entries.Add(site);
                            break;
                        }
                    }
                }
                return entries;
            }

            int bottom = (int)layer.Region.TerrainPassLayers.SurfaceHigh + 128;
            layer.BindColumns((80 + RegionalTerrain.FrameDepthLimit, 0, bottom), band =>
            {
                int width = layer.Geometry.Width;
                List<OreSite> accepted = new();
                for (int offset = -1; offset <= 1; offset++)
                {
                    PassLayer.SourceBand current = new(band.Index + offset, band.Left + offset * width);
                    List<OreSite> previous = Sites(new PassLayer.SourceBand(current.Index - 1, current.Left - width));
                    List<OreSite> candidates = Sites(current);
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        OreSite site = candidates[i];
                        bool blocked = previous.Exists(other => site.X - other.X < OreSpacing);
                        for (int earlier = 0; !blocked && earlier < i; earlier++)
                            blocked = Math.Abs(site.X - candidates[earlier].X) < OreSpacing;
                        if (blocked) continue;
                        accepted.Add(site);

                    }
                }
                foreach (OreSite site in accepted)
                {
                    if (site.X < band.Left || site.X >= band.Left + width) continue;
                    patches.Insert(~patches.BinarySearch(site.X), site.X);
                    OrePatch(layer, site);
                }
                foreach ((int? candidateX, Random random) in FeatureSources.Attempts(layer, (SaltStone, StoneDensity, 0), band))
                {
                    int x = candidateX!.Value;
                    if (x < GroundProbeReach || x >= layer._settings.Width - GroundProbeReach ||
                        accepted.Exists(site => Math.Abs(x - site.X) < StoneOreSpacing)) continue;
                    (int low, int high, _, _) = FeatureSources.Bounds(layer.Region, x);
                    for (int attempt = 0; attempt < SourceProbeLimit; attempt++)
                        if (StonePatch((layer, random), (x, random.Next(low, high), high))) break;
                }
            });
        });
    }

    private readonly record struct OreSite(int X, int Y, ushort Type, Random Shape);

    private static OreSite? FindOre((PassLayer Layer, Random Random) source, (int X, int Y, int High) at)
    {
        (PassLayer layer, Random random) = source;
        ushort num = (ushort)layer._lateInput.Copper;
        if (random.Next(3) == 0)
        {
            num = (ushort)layer._lateInput.Iron;
        }
        int num2 = at.X;
        int num3 = at.Y;
        while (!layer.LateSolidTile(num2, num3))
        {
            num3++;
            if ((double)num3 > at.High)
            {
                return null;
            }
        }
        if (!layer._lateInput.Grass[layer.Cell(num2, num3).TileType] || !layer._lateInput.Grass[layer.Cell(num2 - 1, num3).TileType] || !layer._lateInput.Grass[layer.Cell(num2 + 1, num3).TileType])
        {
            return null;
        }
        if (layer.Cell(num2, num3).WallType > 0)
        {
            return null;
        }
        for (int i = num2 - 10; i <= num2 + 10; i++)
        {
            for (int j = num3 + 7; j <= num3 + 30; j++)
            {
                ref readonly TileSnapshot ground = ref layer.Cell(i, j);
                if (!ground.HasTile || (ground.TileType is 41 or 43 or 44) || layer._lateInput.Clouds[ground.TileType] || layer._lateInput.Sand[ground.TileType] || ground.WallType == 0)
                {
                    return null;
                }
            }
        }
        return new OreSite(num2, num3, num, random);
    }

    private static void OrePatch(PassLayer layer, OreSite site)
    {
        (int num2, int num3, ushort num, Random random) = site;
        num3 += random.Next(2);
        ref TileSnapshot firstOre = ref layer.Cell(num2, num3, true);
        firstOre.TileType = num;
        firstOre.HasTile = true;
        OreHelper(layer, num2, num3);
        int num4 = num3;
        while (num3 < num4 + random.Next(8, 13))
        {
            num2 += random.Next(-1, 2);
            num3 += random.Next(1, 3);
            if (random.Next(3) == 0)
            {
                num3++;
            }
            if ((num2 > 0 && num2 < layer._settings.Width - 1))
            {
                ref TileSnapshot ore = ref layer.Cell(num2, num3, true);
                ore.TileType = num;
                ore.HasTile = true;
                OreHelper(layer, num2, num3);
            }
            if (random.Next(4) == 0)
            {
                int num5 = num2 + random.Next(-2, 3);
                int num6 = num3 + random.Next(2);
                if ((num5 > 0 && num5 < layer._settings.Width - 1))
                {
                    ref TileSnapshot sideOre = ref layer.Cell(num5, num6, true);
                    sideOre.TileType = num;
                    sideOre.HasTile = true;
                    OreHelper(layer, num5, num6);
                }
            }
        }
        double centerX=num2, centerY=num3;
        double velocityX = random.NextDouble() * 0.6 - 0.3;
        double velocityY = random.NextDouble() * 0.5 + 0.5
        ;
        double num7 = random.Next(5, 9);
        int num8 = random.Next(9, 14);
        if (random.Next(3) == 0)
        {
            num7 += (double)random.Next(2);
        }
        if (random.Next(3) == 0)
        {
            num8 += random.Next(2);
        }
        while (num8 > 0)
        {
            num8--;
            for (int k = num2 - (int)num7 * 4; (double)k <= (double)num2 + num7 * 4.0; k++)
            {
                for (int l = num3 - (int)num7 * 4; (double)l <= (double)num3 + num7 * 4.0; l++)
                {
                    if ((k <= 0 || k >= layer._settings.Width - 1)) continue;
                    double num9 = num7 * (0.5 + random.NextDouble() * 0.5) * 0.1;
                    double num10 = num7 * (0.7 + random.NextDouble() * 0.6) * 0.3;
                    if (random.Next(8) == 0)
                    {
                        num10 *= 2.0;
                    }
                    double dx=centerX-k, dy=centerY-l;
                    double distance=Math.Sqrt(dx*dx+dy*dy);
                    if (distance < num9)
                    {
                        layer.Cell(k, l, true).HasTile = false;
                    }
                    else if (distance < num10)
                    {
                        ref TileSnapshot patchOre = ref layer.Cell(k, l, true);
                        patchOre.TileType = num;
                        if (random.Next(4) == 0)
                        {
                            patchOre.HasTile = true;
                        }
                        OreHelper(layer, k, l);
                    }
                }
            }
            centerX += velocityX;
            centerY += velocityY;
            velocityX += random.NextDouble() * 0.2 - 0.1;
            velocityY += random.NextDouble() * 0.2 - 0.1;

        }
    }

    private static bool StonePatch((PassLayer Layer, Random Random) source, (int X, int Y, int SurfaceHigh) at)
    {
        (PassLayer layer, Random random) = source;
        (int X, int Y, int surfaceHigh) = at;

        int num = Y;
        while (!layer.LateSolidTile(X, num))
        {
            num++;
            if ((double)num > surfaceHigh)
            {
                return false;
            }
        }
        if (!layer._lateInput.Grass[layer.Cell(X, num).TileType] || !layer._lateInput.Grass[layer.Cell(X - 1, num).TileType] || !layer._lateInput.Grass[layer.Cell(X + 1, num).TileType])
        {
            return false;
        }
        if (layer.Cell(X, num).WallType > 0)
        {
            return false;
        }
        for (int i = X - 10; i <= X + 10; i++)
        {
            for (int j = num + 7; j <= num + 30; j++)
            {
                ref readonly TileSnapshot ground = ref layer.Cell(i, j);
                if (!ground.HasTile || (ground.TileType is 41 or 43 or 44) || layer._lateInput.Clouds[ground.TileType] || layer._lateInput.Sand[ground.TileType] || ground.WallType == 0 || ground.TileType == 199 || ground.TileType == 23)
                {
                    return false;
                }
            }
        }
        double centerX=X, centerY=num;
        double velocityX = random.NextDouble() * 0.6 - 0.3;
        double velocityY = random.NextDouble() * 0.5 + 0.5
        ;
        double num2 = random.Next(13, 18);
        int num3 = random.Next(13, 19);
        if (random.Next(3) == 0)
        {
            num2 += (double)random.Next(3);
        }
        if (random.Next(3) == 0)
        {
            num3 += random.Next(3);
        }
        while (num3 > 0)
        {
            num3--;
            for (int k = X - (int)num2 * 4; (double)k <= (double)X + num2 * 4.0; k++)
            {
                for (int l = num - (int)num2 * 4; (double)l <= (double)num + num2 * 4.0; l++)
                {
                    if ((k <= 0 || k >= layer._settings.Width - 1)) continue;
                    double num4 = num2 * (0.7 + random.NextDouble() * 0.6) * 0.3;
                    if (random.Next(8) == 0)
                    {
                        num4 *= 2.0;
                    }
                    double dx=centerX-k, dy=centerY-l;
                    double distance=Math.Sqrt(dx*dx+dy*dy);
                    if (((k >= 5 && k < layer._settings.Width - 5)) && distance < num4 * 2.0 && !layer.Cell(k, l).HasTile && layer.Cell(k, l + 1) is { HasTile: true, TileType: 1 } && random.Next(7) == 0 && layer.LateSolidTile(k - 1, l + 1) && layer.LateSolidTile(k + 1, l + 1))
                    {
                        if (random.Next(3) != 0)
                        {
                            layer.PlaceLateObject(k,l,186, random.Next(7, 13));
                        }
                        if (random.Next(3) != 0)
                        {
                            layer.PlaceStructurePile(k, l, random.Next(6), 1, 185);
                        }
                        layer.PlaceStructurePile(k, l, random.Next(6), 0, 185);
                    }
                    if (distance < num4)
                    {
                        if (layer.LateSolid(layer.Cell(k, l).TileType))
                        {
                            layer.Cell(k, l, true).TileType = 1;
                        }
                    }
                }
            }
            centerX += velocityX;
            centerY += velocityY;
            velocityX += random.NextDouble() * 0.2 - 0.1;
            velocityY += random.NextDouble() * 0.2 - 0.1;

        }
        return true;
    }

    private static void OreHelper(PassLayer layer, int X, int Y)
    {
        for (int i = X - 1; i <= X + 1; i++)
        {
            for (int j = Y - 1; j <= Y + 1; j++)
            {
                if (layer.Cell(i, j).TileType is 1 or 40)
                {
                    layer.Cell(i, j, true).TileType = 0;
                }
            }
        }
    }
}
