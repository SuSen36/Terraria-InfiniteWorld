using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 海洞宝藏跟随洞穴来源；通用箱按全球分带各抽浅、深两轮，不在其他带补足失败次数。
/// </summary>
public sealed class WaterChestsPass : ChunkGenPass
{
    private const int UnderworldLayerOffset = 200;
    private const int FullLiquidAmount = 250;
    private const int SaltWaterChestSource = 0x57434854;
    private const int SaltGenericColumn = 10501;
    private const int SaltWaterSearch = 10502;
    private static readonly short[] WaterTreasureItems = [863, 186, 277, 187, 4404];

    private readonly int _regionalVersion;

    public WaterChestsPass() : this(0)
    {
    }

    internal WaterChestsPass(int regionalVersion)
        : base("Water Chests", 12.5981f,
            category: PassCategory.ResourceAndObject,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: regionalVersion > 0 ? PassRandomMode.SourceEventSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            int width = layer._settings.Width;
            int height = layer._settings.Height;
            bool allowAnyDeepLiquid = layer._settings.NotTheBees;
            bool allowAnyLiquid = allowAnyDeepLiquid || layer._settings.Remix;
            IReadOnlyList<(int X, int Y)> treasures = layer._region.RequireLayer(ChunkGenerator.RegionalOceanCavesVersion).OceanCaveTreasure;
            List<PassLayer.Site> sites = new();
            foreach ((int treasureX, int treasureY) in treasures)
            {
                const int reach = 50 + 25 + 2;
                Rectangle area = new(treasureX - reach, 0, reach * 2 + 1, height);
                int seed = new ChunkRandomState(layer._settings.Seed, layer.PlantGlobalX(treasureX)).HashRange(treasureY, SaltWaterChestSource, 0, int.MaxValue);
                sites.Add(new(area, seed, () =>
                {
                    Random random = layer.DecorationRandom((treasureX, treasureY, SaltWaterChestSource));
                    int contain = WaterTreasureItems[random.Next(WaterTreasureItems.Length)];
                    bool flag = false;
                    double num = 2.0;
                    while (!flag && num < 50.0)
                    {
                        num += 0.1;
                        int num2 = random.Next(treasureX - (int)num, treasureX + (int)num + 1);
                        int num3 = random.Next(treasureY - (int)num / 2, treasureY + (int)num / 2 + 1);
                        num2 = ((num2 >= width) ? ((int)((double)num2 + num / 2.0)) : ((int)((double)num2 - num / 2.0)));
                        // 放箱会检查起点周围两格。接缝处跳过越界候选，不向邻区取格。
                        if ((num2 < 2 || num2 >= width - 2 || num3 < 2 || num3 >= height)) continue;
                        ref readonly TileSnapshot tile = ref layer.Cell(num2, num3);
                        if (tile.LiquidAmount > FullLiquidAmount && (tile.LiquidType == LiquidID.Water || allowAnyLiquid))
                        {
                            flag = layer.PlaceStructureChest(num2, num3, contain, 17, trySlope: true);
                        }
                    }
                }));
            }
            // 母本每4200列九组，每组普通水域和深水各一次。整数分割保留精确期望，负坐标同样向下取整。
            const int span = 4200, pairs = 9, maxAttempts = 10000;
            long first = ChunkGeometry.FloorDiv(layer.RegionOriginX, span);
            long last = ChunkGeometry.FloorDiv(checked(layer.RegionOriginX + width - 1), span);
            for (long cell = first; cell <= last; cell++)
            for (int pair = 0; pair < pairs; pair++)
            {
                int start = checked((int)((Int128)cell * span - layer.RegionOriginX));
                int left = start + pair * span / pairs, end = start + (pair + 1) * span / pairs;
                if (left >= width || end <= 0) continue;
                long order = checked(cell * pairs + pair);
                int seed = new ChunkRandomState(layer._settings.Seed, order).HashRange(layer._version, SaltGenericColumn, 0, int.MaxValue);
                Rectangle area = new(left - 2, 0, end - left + 4, height);
                sites.Add(new(area, seed, () =>
                {
                    Random random = layer.Random;
                    int contain = random.Next(layer._settings.Anniversary ? 7 : 10) == 0 ? 863 :
                        ChunkGeometry.FloorMod(order, 4) switch { 0 => 186, 1 => 4404, 2 => 277, _ => 187 };
                    int bottom = height - UnderworldLayerOffset;
                    for (int depth = 0; depth < 2; depth++)
                    {
                        // 浅、深两轮共用物品，但不让浅水区的干格重试和战利品改变深水选址。
                        ChunkRandomState domain = new(layer._settings.Seed, order);
                        Random search = new(domain.HashRange(depth, SaltWaterSearch, 0, int.MaxValue));
                        bool any = depth == 0 ? allowAnyLiquid : allowAnyDeepLiquid;
                        int top = depth == 0 ? 1 : layer._region._worldSurface;
                        // 干带不向别处借水；没有合格液体的来源必须能终止。
                        for (int attempt = 0; attempt <= maxAttempts; attempt++)
                        {
                            int x = search.Next(left, end);
                            int y = search.Next(top, bottom);
                            if (x < 2 || x >= width - 2 || y < 2 || y < layer.Geometry.Height && layer.SkipOpenSky(x, y) != y) continue;
                            ref readonly TileSnapshot tile = ref layer.Cell(x, y);
                            if (tile.LiquidAmount < FullLiquidAmount || !any && tile.LiquidType != LiquidID.Water) continue;
                            bool shore = layer._region.Profile.ClimateAt(layer.PlantGlobalX(x)).Type == BiomeType.Ocean;
                            if (layer.PlaceStructureChest(x, y, contain, 17, trySlope: shore)) break;
                        }
                    }
                }));
            }
            layer.BindSites(sites);
        })?.ProjectStructures(ctx);
    }
}
