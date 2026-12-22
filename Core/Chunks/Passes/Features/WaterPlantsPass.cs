using System;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

// 水面和海草使用独立坐标域，候选之间不消耗彼此的生长与刷帧随机数。
public sealed class WaterPlantsPass : ChunkGenPass
{
    private const ushort LilyPadTile = 518;
    private const ushort CattailTile = 201;
    private const ushort SeaweedTile = 549;
    private const ushort SandTile = 53;

    private const int SaltRoll = 9501;
    private const int SaltKind = 9502;
    private const int SaltWeed = 9503;

    private readonly int _regionalVersion;

    public WaterPlantsPass() : this(ChunkGenerator.RegionalWaterPlantsVersion)
    {
    }

    internal WaterPlantsPass(int regionalVersion)
        : base("Water Plants", 0.6f,
            category: PassCategory.SurfaceDecoration,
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
            int end = layer._settings.Remix ? layer._settings.Height - 200 : layer._region._worldSurface;
            FinalPassIndex index = region.LateIndex.Final!;
            layer.BindColumns((RegionalTerrain.FrameDepthLimit + 16, 0, layer._settings.Height), band =>
            {
                int right = Math.Min(layer._settings.Width - 20, band.Left + layer.Geometry.Width);
                for (int x = Math.Max(20, band.Left); x < right; x++)
                {
                    ChunkRandomState column = new(region.Settings.Seed, layer.PlantGlobalX(x));
                    foreach (int y in index.Rows(FinalMask.Water, x, 1, end))
                    {
                        if (column.HashRange(y, SaltRoll, 0, 5) != 0) continue;
                        ref TileSnapshot site = ref layer.Cell(x, y);
                        if (site.LiquidAmount == 0) continue;
                        layer.FrameSeed = column.HashRange(y, SaltKind, 0, int.MaxValue);
                        if (!site.HasTile)
                        {
                            if (layer.FrameRandom.Next(2) == 0) PlaceLilyPad(layer, x, y);
                            else
                            {
                                Point stem = CatTail.PlaceCatTail(layer, (x, y));
                                if (layer.InsideDecorationRegion(stem.X, stem.Y))
                                {
                                    int growth = layer.FrameRandom.Next(14);
                                    for (int k = 0; k < growth; k++) CatTail.GrowCatTail(layer, stem);
                                    layer.FrameDecorationSquare(stem.X, stem.Y);
                                }
                            }
                        }
                        if ((!site.HasTile || site.TileType is 61 or 74) && PlaceBamboo(layer, x, y))
                        {
                            int height = layer.FrameRandom.Next(10, 20);
                            for (int k = 0; k < height; k++)
                                if (!PlaceBamboo(layer, x, y - k)) break;
                        }
                    }
                    int done = layer._settings.Height - 199;
                    foreach (int seed in index.Rows(FinalMask.Seaweed, x, layer._region._worldSurface + 1, done, true))
                    {
                        if (seed >= done) continue;
                        int y = seed;
                        do
                        {
                            ushort type = layer.Cell(x, y).TileType;
                            if (type == SandTile && column.HashRange(y, SaltWeed, 0, 3) != 0 || type == SeaweedTile)
                            {
                                layer.FrameSeed = column.HashRange(y, SaltWeed + 1, 0, int.MaxValue);
                                GrowCheckSeaweed(layer, x, y);
                            }
                            done = y--;
                        } while (y > layer._region._worldSurface && layer.Cell(x, y).TileType == 549);
                    }
                }
                layer.FrameSeed = null;
            });
        });
    }

    private const ushort BambooTile = 571;
    private const ushort CattailStem = 519;
    private const int WaterPlantMargin = 50;

    internal static void CheckBamboo(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        TileSnapshot below = layer.Cell(x, y + 1);
        if (!below.HasTile || below.TileType is not (60 or BambooTile))
        {
            layer.KillDecorationTile(x, y);
            layer.FrameDecorationSquare(x, y);
        }
        else
        {
            bool upper = layer.Cell(x, y - 1) is { HasTile: true, TileType: BambooTile };
            bool lower = below.TileType == BambooTile;
            ref TileSnapshot stem = ref layer.Cell(x, y, true);
            int frame = stem.FrameX / 18;
            stem.FrameY = 0;
            if (upper && lower && frame is < 5 or > 14) stem.FrameX = (short)(layer.FrameRandom.Next(5, 15) * 18);
            else if (upper && !lower && frame is < 1 or > 4) stem.FrameX = (short)(layer.FrameRandom.Next(1, 5) * 18);
            else if (!upper && lower && frame is < 15 or > 19) stem.FrameX = (short)(layer.FrameRandom.Next(15, 20) * 18);
            else if (!upper && !lower && frame != 0) stem.FrameX = 0;
        }
    }

    private static bool CanUnderwaterPlantGrowHere(PassLayer layer, (int X, int Y, bool IgnoreSelf) site)
    {
        (int x, int y, bool ignoreSelf) = site;
        bool valid = layer.InsideDecorationRegion(x, y, WaterPlantMargin);
        if (valid)
        {
            ref TileSnapshot origin = ref layer.Cell(x, y);
            valid = ignoreSelf || !origin.HasTile;
            for (int offset = 0; offset < 3 && valid; offset++)
            {
                ref TileSnapshot water = ref (offset == 0 ? ref origin : ref layer.Cell(x, y - offset));
                valid = water.LiquidAmount > 0 && water.LiquidType is not ((ushort)LiquidID.Lava or (ushort)LiquidID.Honey or (ushort)LiquidID.Shimmer);
            }
            if (valid)
            {
                ref TileSnapshot below = ref layer.Cell(x, y + 1);
                valid = below.HasTile && !below.Inactive && (layer._settings.DecorationRules.Sand[below.TileType] || below.TileType == SeaweedTile);
                ushort wall = origin.WallType;
                valid &= wall is 0 or >= 63 and <= 69 or 80 or 81;
            }
        }
        return valid;
    }

    internal static void CheckUnderwaterPlant(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        if (!CanUnderwaterPlantGrowHere(layer, (x, y, true)))
        {
            layer.KillDecorationTile(x, y);
            layer.FrameDecorationSquare(x, y);
        }
        else
        {
            bool upper = layer.Cell(x, y - 1) is { HasTile: true, TileType: SeaweedTile };
            bool lower = layer.Cell(x, y + 1) is { HasTile: true, TileType: SeaweedTile };
            ref TileSnapshot stem = ref layer.Cell(x, y, true);
            int frame = stem.FrameX / 18;
            stem.FrameY = 0;
            if (upper && frame is < 1 or > 7) stem.FrameX = (short)(layer.FrameRandom.Next(1, 8) * 18);
            else if (!upper && lower && frame is < 7 or > 12) stem.FrameX = (short)(layer.FrameRandom.Next(7, 13) * 18);
            else if (!upper && !lower && frame != 0) stem.FrameX = 0;
        }
    }

    internal static void CheckCatTail(PassLayer layer, (int X, int Y) position)
    {
        (int x, int floor) = position;
        bool invalid = false;
        ref TileSnapshot ground = ref layer.Cell(x, floor);
        while (ground.HasTile && (!layer.LateSolid(ground.TileType) || layer._settings.DecorationRules.SolidTops[ground.TileType]) &&
            floor < layer._settings.Height - WaterPlantMargin)
        {
            if (ground.TileType != CattailStem) invalid = true;
            floor++;
            ground = ref layer.Cell(x, floor);
        }
        int surface = floor - 1;
        while (true)
        {
            ref TileSnapshot water = ref layer.Cell(x, surface);
            if (water.LiquidAmount == 0 || surface <= WaterPlantMargin) break;
            if (water.HasTile && water.TileType != CattailStem || water.LiquidType is (ushort)LiquidID.Lava or (ushort)LiquidID.Honey or (ushort)LiquidID.Shimmer)
                invalid = true;
            surface--;
        }
        surface++;
        int frameY = ground.TileType switch
        {
            2 or 477 => 0,
            SandTile => 18,
            199 or 234 or 662 => 54,
            23 or 112 or 661 => 72,
            70 => 90,
            _ => -1
        };
        invalid |= floor - surface > 8 || !ground.HasTile || ground.Inactive || frameY < 0;
        int top = floor - 1;
        TileSnapshot bottom = layer.Cell(x, top);
        if (!bottom.HasTile)
        {
            for (int row = top - 1; row >= surface; row--)
            {
                if (layer.Cell(x, row) is not { HasTile: true, TileType: CattailStem }) continue;
                top = row;
                break;
            }
        }
        while (layer.Cell(x, top) is { HasTile: true, TileType: CattailStem }) top--;
        top++;

        // 即使前面已判定无效，母本仍按底节、顶节的顺序抽取随机数。
        if (bottom.LiquidAmount < 127 && layer.FrameRandom.Next(4) == 0) invalid = true;
        TileSnapshot tip = layer.Cell(x, top);
        if (tip.FrameX >= 180 && tip.LiquidAmount > 127 && layer.FrameRandom.Next(4) == 0) invalid = true;
        if (tip.FrameX > 18)
        {
            if (bottom.FrameX is < 36 or > 72 || tip.FrameX < 90) invalid = true;
            else if (tip.FrameX is >= 108 and <= 162) layer.Cell(x, top, true).FrameX = 90;
        }
        if (floor > top + 4 && layer.Cell(x, top + 4).LiquidAmount == 0 && layer.Cell(x, top + 3).TileType == CattailStem)
            invalid = true;
        if (invalid)
        {
            for (int row = Math.Min(surface, top) - 4; row <= floor; row++)
            {
                if (layer.Cell(x, row) is not { HasTile: true, TileType: CattailStem }) continue;
                layer.KillDecorationTile(x, row);
                layer.FrameDecorationSquare(x, row);
            }
        }
        else if (frameY != tip.FrameY)
        {
            for (int row = top; row < floor; row++)
            {
                if (layer.Cell(x, row) is not { HasTile: true, TileType: CattailStem }) continue;
                layer.Cell(x, row, true).FrameY = (short)frameY;
            }
        }
    }

    internal static bool TryFrameLilyPad(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        ref TileSnapshot pad = ref layer.Cell(x, y);
        int frameY = -1;
        if (pad.LiquidType is not ((ushort)LiquidID.Lava or (ushort)LiquidID.Honey or (ushort)LiquidID.Shimmer))
        {
            int floor = y;
            ref TileSnapshot ground = ref pad;
            while ((!ground.HasTile || !layer.LateSolid(ground.TileType) || layer._settings.DecorationRules.SolidTops[ground.TileType]) &&
                floor < layer._settings.Height - WaterPlantMargin)
            {
                floor++;
                ground = ref layer.Cell(x, floor);
            }
            frameY = ground.TileType switch { 2 or 477 => 0, 109 or 116 => 18, 60 => 36, _ => -1 };
        }
        bool valid = frameY >= 0;
        if (valid && pad.FrameY != frameY) layer.Cell(x, y, true).FrameY = (short)frameY;
        int targetY = y;
        if (valid && layer.Cell(x, y - 1) is { LiquidAmount: > 0, HasTile: false }) targetY--;
        else if (valid && pad.LiquidAmount == 0)
        {
            ref TileSnapshot below = ref layer.Cell(x, y + 1);
            if (!below.HasTile) targetY++;
            else valid = layer._settings.DecorationRules.Platforms[below.TileType] ||
                layer.LateSolid(below.TileType) && !layer._settings.DecorationRules.SolidTops[below.TileType];
        }
        if (targetY != y)
        {
            ref TileSnapshot target = ref layer.Cell(x, targetY, true);
            target.HasTile = true;
            target.TileType = LilyPadTile;
            target.FrameX = pad.FrameX;
            target.FrameY = pad.FrameY;
            target.HalfBlock = false;
            target.Slope = 0;
            ref TileSnapshot source = ref layer.Cell(x, y, true);
            source.HasTile = false;
            source.TileType = 0;
            layer.FrameDecorationSquare(x, targetY, resetFrame: false);
        }
        return valid;
    }

    private static int GetWaterDepth(PassLayer layer, int x, int y)
    {
        int num = y;
        while (!layer.CoastalSolid(x, num))
        {
            num++;
            if (num > layer._settings.Height - 1)
            {
                return 0;
            }
        }
        num--;
        int num2 = num;
        while (layer.Cell(x, num2).LiquidAmount > 0 && !layer.CoastalSolid(x, num2))
        {
            num2--;
        }
        return num - num2;
    }

    private static int CountGrowingPlantTiles(PassLayer layer, int x, int y, int range, int type)
    {
        int num = 0;
        for (int i = x - range; i <= x + range; i++)
        {
            for (int j = y - range * 3; j <= y + range * 3; j++)
            {
                ref TileSnapshot plant = ref layer.Cell(i, j);
                if (plant.HasTile && plant.TileType == type)
                {
                    num++;
                }
            }
        }
        return num;
    }

    private static bool PlaceBamboo(PassLayer layer, int x, int y)
    {
        int num = 2;
        int num2 = 5;
        int num3 = layer.FrameRandom.Next(1, 21);
        ref TileSnapshot site = ref layer.Cell(x, y);
        if (site.WallType > 0 && (double)y <= layer._region._worldSurface)
        {
            return false;
        }
        if (site.HasTile && site.TileType == 314)
        {
            return false;
        }
        ushort support = layer.Cell(x, y + 1).TileType;
        if (support is BambooTile or 60)
        {
            int waterDepth = GetWaterDepth(layer, x, y);
            if (waterDepth < num || waterDepth > num2)
            {
                return false;
            }
            int num4 = CountGrowingPlantTiles(layer, x, y, 5, BambooTile);
            int i = 1;
            if (support == BambooTile)
            {
                for (; !layer.CoastalSolid(x, y + i); i++)
                {
                }
                if (i + num4 / layer.FrameRandom.Next(1, 21) > num3)
                {
                    return false;
                }
            }
            else
            {
                num4 += 25;
            }
            num4 += i * 2;
            if (num4 > layer.FrameRandom.Next(40, 61))
            {
                return false;
            }
            ref TileSnapshot bamboo = ref layer.Cell(x, y, true);
            bamboo.HasTile = true;
            bamboo.TileType = BambooTile;
            bamboo.FrameX = 0;
            bamboo.FrameY = 0;
            bamboo.Slope = 0;
            bamboo.HalfBlock = false;
            layer.FrameDecorationSquare(x, y);
            return true;
        }
        return false;
    }

    private static void PlaceUnderwaterPlant(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        if (CanUnderwaterPlantGrowHere(layer, (x, y, false)))
        {
            ref TileSnapshot support = ref layer.Cell(x, y + 1, true);
            support.Slope = 0;
            support.HalfBlock = false;
            ref TileSnapshot plant = ref layer.Cell(x, y, true);
            plant.HasTile = true;
            plant.TileType = SeaweedTile;
            plant.FrameX = 0;
            plant.FrameY = 0;
            plant.Slope = 0;
            plant.HalfBlock = false;
            layer.FrameDecorationSquare(x, y);
        }
    }

    private static void GrowCheckSeaweed(PassLayer layer, int x, int y)
    {
        int maxValue = 1;
        if ((layer.Cell(x, y).TileType == 549 && layer.Cell(x, y).LiquidAmount < 200) || layer.Cell(x, y - 1).LiquidAmount < 200)
        {
            if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType == 549 && layer.FrameRandom.Next(2) == 0)
            {
                layer.KillDecorationTile(x, y);
            }
        }
        else
        {
            if (layer.Cell(x, y - 1).HasTile || layer.Cell(x, y - 2).HasTile || layer.FrameRandom.Next(maxValue) != 0 || layer.Cell(x, y - 2).LiquidAmount != byte.MaxValue || layer.Cell(x, y - 3).LiquidAmount != byte.MaxValue)
            {
                return;
            }
            int num = 17;
            int num2 = 4;
            int num3 = 30;
            int num4 = 0;
            for (int i = x - num2; i <= x + num2; i++)
            {
                for (int j = y; j <= y + num2 * 3; j++)
                {
                    if (layer.Cell(i, j) is { HasTile: true, TileType: SeaweedTile })
                    {
                        num4++;
                        if (num4 > num3)
                        {
                            return;
                        }
                    }
                }
            }
            int k;
            for (k = y; !layer.CoastalSolid(x, k) && k < layer._settings.Height - 50; k++)
            {
            }
            if (k - y < num - layer.FrameRandom.Next(20))
            {
                if (layer.PreparePlantPlacement((x, y - 1), 549))
                {
                    PlaceUnderwaterPlant(layer, (x, y - 1));
                    if (layer.Cell(x, y - 1).HasTile)
                    {
                        if (layer._settings.StructureRules.BlocksWaterDrawing(layer.Cell(x, y - 1).TileType)) layer.SquareWallFrame(x, y - 1);
                        layer.FrameDecorationSquare(x, y - 1);
                    }
                }
            }
        }
    }

    private static bool PlaceLilyPad(PassLayer layer, int x, int j)
    {
        int num = j;
        if (x < 50 || x > layer._settings.Width - 50 || num < 50 || num > layer._settings.Height - 50)
        {
            return false;
        }
        if (layer.Cell(x, num).HasTile || layer.Cell(x, num).LiquidAmount == 0 || layer.Cell(x, num).LiquidType is (ushort)LiquidID.Lava or (ushort)LiquidID.Honey or (ushort)LiquidID.Shimmer)
        {
            return false;
        }
        while (layer.Cell(x, num).LiquidAmount > 0 && num > 50)
        {
            num--;
        }
        num++;
        if (layer.Cell(x, num).HasTile || layer.Cell(x, num - 1).HasTile || layer.Cell(x, num).LiquidAmount == 0 || layer.Cell(x, num).LiquidType is (ushort)LiquidID.Lava or (ushort)LiquidID.Honey or (ushort)LiquidID.Shimmer)
        {
            return false;
        }
        if (layer.Cell(x, num).WallType != 0 && layer.Cell(x, num).WallType != 15 && layer.Cell(x, num).WallType != 70 && (layer.Cell(x, num).WallType < 63 || layer.Cell(x, num).WallType > 68))
        {
            return false;
        }
        int num2 = 5;
        int num3 = 0;
        for (int i = x - num2; i <= x + num2; i++)
        {
            for (int k = num - num2; k <= num + num2; k++)
            {
                if (layer.Cell(i, k) is { HasTile: true, TileType: LilyPadTile })
                {
                    num3++;
                }
            }
        }
        if (num3 > 3)
        {
            return false;
        }
        // 母本在两次沉降后量到池底的距离。连续模式中未沉降的孤立水格不能计入水深。
        const int minimumDepth = 3, maximumDepth = 12;
        int l = num;
        while (l < layer._settings.Height - WaterPlantMargin)
        {
            ref readonly TileSnapshot column = ref layer.Cell(x, l);
            if (column.HasTile && layer.LateSolid(column.TileType) && !layer._settings.DecorationRules.SolidTops[column.TileType]) break;
            if (column.HasTile && column.TileType == CattailStem || l - num >= maximumDepth) return false;
            if ((column.LiquidAmount == 0 || column.LiquidType is (ushort)LiquidID.Lava or (ushort)LiquidID.Honey or (ushort)LiquidID.Shimmer)) return false;
            l++;
        }
        if (l - num < minimumDepth) return false;
        int type = layer.Cell(x, l).TileType;
        int num5 = -1;
        if (type == 2 || type == 477)
        {
            num5 = 0;
        }
        if (type == 109 || type == 116)
        {
            num5 = 18;
        }
        if (type == 60)
        {
            num5 = 36;
        }
        if (num5 < 0)
        {
            return false;
        }
        ref TileSnapshot pad = ref layer.Cell(x, num, true);
        pad.HasTile = true;
        pad.TileType = LilyPadTile;
        if (layer.FrameRandom.Next(2) == 0)
        {
            pad.FrameX = (short)(18 * layer.FrameRandom.Next(3));
        }
        else if (layer.FrameRandom.Next(15) == 0)
        {
            pad.FrameX = (short)(18 * layer.FrameRandom.Next(18));
        }
        else
        {
            int num6 = layer._settings.Width / 5;
            if (x < num6)
            {
                pad.FrameX = (short)(18 * layer.FrameRandom.Next(6, 9));
            }
            else if (x < num6 * 2)
            {
                pad.FrameX = (short)(18 * layer.FrameRandom.Next(9, 12));
            }
            else if (x < num6 * 3)
            {
                pad.FrameX = (short)(18 * layer.FrameRandom.Next(3, 6));
            }
            else if (x < num6 * 4)
            {
                pad.FrameX = (short)(18 * layer.FrameRandom.Next(15, 18));
            }
            else
            {
                pad.FrameX = (short)(18 * layer.FrameRandom.Next(12, 15));
            }
        }
        pad.FrameY = (short)num5;
        pad.HalfBlock = false;
        pad.Slope = 0;
        layer.FrameDecorationSquare(x, num);
        return true;
    }
}
