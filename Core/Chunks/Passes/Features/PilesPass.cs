using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 地面的堆叠物（骨堆、石块堆）。对应原版 "Piles"（AddGenPasses）。
///
/// 原版两段抽样，都不是 TileRunner 的团状挖掘，而是"找地面、按地面材质选外观"的物件摆放：
///   主段：数量 = maxTilesX * 0.06（8400 宽约 504 个）。抽样点 y ∈ [worldSurface, maxTilesY-300)，
///         必须是空气，向下走到地面；外观 num4 = rand(22)（落在 16..22 再抽一次），
///         再按脚下材质改判：
///           土(0)/石(1)/苔藓石 且 1/5 概率 → 187 LargePiles2、样式 23..28
///           深度越过 maxTilesY-300 / 地牢墙 / 脚下是 30 木块、19 平台、25 魔石、203 猩红石 → 样式 0..6
///           雪/冰/薄冰 → 样式 26..31
///           丛林草(60) → 187、样式 0..5
///           灰烬(57)/狱石(58) 且 2/3 概率 → 187、样式 6..8
///           丛林蜥蜴砖 → 187、样式 18..22
///           蘑菇草(70) → 样式 32..34
///           沙岩/硬化沙/沙漠化石 → 187、样式 29..34
///           花岗岩 → 187、样式 35..40；大理石 → 187、样式 41..46
///           仍是 186 且样式 7..15 时 1/75 概率改判 187、样式 17
///         放成 186 且样式 ≤ 7 时，再在附近撒 1..4 个 185 SmallPiles（偏移 −10..10、上移 0..4 格）。
///   深段：数量 = maxTilesX * 0.01（约 84 个），y ∈ [maxTilesY-300, maxTilesY-10)，规则同上但少了材质细分。
///
/// 为什么不用 TileRunnerChunk：这一 Pass 写的 186/187/185 是"物件"（带 style 的贴图），
/// 用 TileRunner 的椭圆团会把一片地形成片染成堆叠物，和原版"贴着地面放一个"完全不是一回事。
///
/// 无限世界适配：
///   - 数量与世界宽度成正比（0.06、0.01 每列），折算成每 chunk 团数后按全局 X 分带：
///     主段每 17 列一个候选（200×0.06≈12 个/chunk），深段每 100 列一个（200×0.01=2 个/chunk）；
///   - 原版"抽到空点再重试"换成"带内定列 + 向下找地面"，命中不了就放弃这一带；
///   - 物件是多格贴图，frame 需要 TileObjectData 才能算全；本工程没有物件放置器，
///     这里按 AltarsPass 的既有做法只写单格 + style 进 FrameY/FrameX，
///     多格拼接交给运行时 SectionTileFrame 重算；
///   - 收尾的 Main.tileSolid[...] 开关是全局静态表，不是 chunk 数据，不移植。
/// </summary>
public sealed class PilesPass : ChunkGenPass
{
    /// <summary>主段密度 0.06 个/列 → 每 chunk（200 列）12 个 → 带间距 17 列。</summary>
    private const int MainBandSpacing = 17;

    /// <summary>深段密度 0.01 个/列 → 每 chunk 2 个 → 带间距 100 列。</summary>
    private const int DeepBandSpacing = 100;

    /// <summary>原版主段 y 上界：maxTilesY-300；深段也从这里开始，到 maxTilesY-10。</summary>
    private const int DeepTopSlack = 300;
    private const int DeepBottomSlack = 10;

    /// <summary>地面搜索上限：原版靠重试，这里给一个上界避免整列扫到地狱底。</summary>
    private const int MaxGroundSearchDepth = 120;

    private const ushort LargePiles = TileID.LargePiles;
    private const ushort LargePiles2 = TileID.LargePiles2;
    private const ushort SmallPiles = TileID.SmallPiles;

    private const int SaltColumn = 15201;
    private const int SaltRow = 15202;
    private const int SaltStyle = 15203;
    private const int SaltReroll = 15204;
    private const int SaltMossReroll = 15205;
    private const int SaltRare = 15206;
    private const int SaltSmallCount = 15207;
    private const int SaltSmallOffsetX = 15208;
    private const int SaltSmallOffsetY = 15209;
    private const int SaltSmallStyle = 15210;
    private const int TempleWallRerollRadius = 16;

    private readonly int _regionalVersion;

    public PilesPass() : this(0)
    {
    }

    internal PilesPass(int regionalVersion)
        : base("Piles", 288.3675f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.ClippedFromSourceEvents,
            randomMode: regionalVersion > 0 ? PassRandomMode.SourceEventSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        {
            UndergroundDecoration.Apply(ctx, new UndergroundDecoration.Work(InputVersion, static settings =>
            {
                int height = settings.Height;
                return
            [
                new(0, 0.06, -1, height - 300), new(1, 0.01, height - 300, height - 10),
                new(2, 0.003, 10, -1), new(3, 0.0035, 10, -1),
                new(4, 0.6, -1, height - 20), new(5, 0.02, 15, -1), new(6, 0.15, 15, -1)
            ];
            }, PlacePiles, static layer =>
            {
                layer._lateSolid[229] = layer._lateSolid[484] = false;
                layer._lateSolid[190] = layer._lateSolid[192] = layer._lateSolid[196] = layer._lateSolid[189] = true;
                layer._lateSolid[202] = layer._lateSolid[225] = layer._lateSolid[460] = layer._lateSolid[138] = true;
            }, BeginPiles, EndPiles));
        }
    }

    private static void BeginPiles(PassLayer layer)
    {
        // 同一所有者内的候选共用放置期材质，出口标志只在全部候选结束后设置。
        layer._lateSolid[229] = false;
        layer._lateSolid[190] = false;
        layer._lateSolid[196] = false;
        layer._lateSolid[189] = false;
        layer._lateSolid[202] = false;
        layer._lateSolid[460] = false;
        layer._lateSolid[484] = false;
        if (layer._settings.NoTraps)
        {
            layer._lateSolid[138] = false;
        }
        SmoothFrameMaterials materials = SmoothFraming.CreateSmoothFrameMaterials(layer._settings);
        Array.Copy(layer._lateSolid, materials.Solid, materials.Solid.Length);
        layer._smoothFrameTables = materials;
        layer.FramingPiles = true;
    }

    private static void EndPiles(PassLayer layer)
    {
        layer.FramingPiles = false;
        layer._smoothFrameTables = null;
        layer._lateSolid[190] = true;
        layer._lateSolid[192] = true;
        layer._lateSolid[196] = true;
        layer._lateSolid[189] = true;
        layer._lateSolid[202] = true;
        layer._lateSolid[225] = true;
        layer._lateSolid[460] = true;
        layer._lateSolid[138] = true;
    }

    private static void PlacePiles(PassLayer layer, UndergroundDecoration.Candidate? candidate)
    {
        Random random = candidate?.Random ?? layer.Random;
            IReadOnlyList<bool> LateMoss = layer._lateInput.Moss;
            for (int i = 0; i < (candidate.HasValue ? (candidate.Value.Band == 0 ? 1 : 0) : layer._settings.Width * 0.06); i++)
            {
                int num = candidate.HasValue ? 1 : layer._settings.Width / 2;
                bool flag = false;
                while (!flag && num > 0)
                {
                    num--;
                    int num2 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                    int j = candidate?.Y ?? random.Next((int)layer._region._worldSurface, layer._settings.Height - 300);
                    while (!candidate.HasValue && layer.OceanDepths(num2, j))
                    {
                        num2 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                        j = random.Next((int)layer._region._worldSurface, layer._settings.Height - 300);
                    }
                    if (!layer.Cell(num2, j).HasTile)
                    {
                        int num3 = 186;
                        ref readonly TileSnapshot support = ref layer.Cell(num2, j + 1);
                        while (!support.HasTile && j < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5))
                        {
                            j++;
                            support = ref layer.Cell(num2, j + 1);
                        }
                        ushort supportType = support.TileType;
                        int num4 = random.Next(22);
                        if (num4 >= 16 && num4 <= 22)
                        {
                            num4 = random.Next(22);
                        }
                        if ((supportType == 0 || supportType == 1 || LateMoss[supportType]) && random.Next(5) == 0)
                        {
                            num4 = random.Next(23, 29);
                            num3 = 187;
                        }
                        if (j > layer._settings.Height - 300 || layer._settings.StructureRules.IsDungeonWall(layer.Cell(num2, j).WallType) || supportType == 30 || supportType == 19 || supportType == 25 || supportType == 203)
                        {
                            num4 = random.Next(7);
                            num3 = 186;
                        }
                        if (supportType == 147 || supportType == 161 || supportType == 162)
                        {
                            num4 = random.Next(26, 32);
                            num3 = 186;
                        }
                        if (supportType == 60)
                        {
                            num3 = 187;
                            num4 = random.Next(6);
                        }
                        if ((supportType == 57 || supportType == 58) && random.Next(3) < 2)
                        {
                            num3 = 187;
                            num4 = random.Next(6, 9);
                        }
                        if (supportType == 226)
                        {
                            num3 = 187;
                            num4 = random.Next(18, 23);
                        }
                        if (supportType == 70)
                        {
                            num4 = random.Next(32, 35);
                            num3 = 186;
                        }
                        if (supportType == 396 || supportType == 397 || supportType == 404)
                        {
                            num4 = random.Next(29, 35);
                            num3 = 187;
                        }
                        if (supportType == 368)
                        {
                            num4 = random.Next(35, 41);
                            num3 = 187;
                        }
                        if (supportType == 367)
                        {
                            num4 = random.Next(41, 47);
                            num3 = 187;
                        }
                        if (num3 == 186 && num4 >= 7 && num4 <= 15 && random.Next(75) == 0)
                        {
                            num3 = 187;
                            num4 = 17;
                        }
                        if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(num2, j).WallType) && random.Next(3) != 0)
                        {
                            flag = true;
                        }
                        else
                        {
                            if (layer.Cell(num2, j).LiquidType != LiquidID.Shimmer)
                            {
                                layer.PlaceLateObject(num2,j,(ushort)num3,num4);
                            }
                            if (layer.Cell(num2, j).TileType == 186 || layer.Cell(num2, j).TileType == 187)
                            {
                                flag = true;
                            }
                            if (flag && num3 == 186 && num4 <= 7)
                            {
                                int num5 = random.Next(1, 5);
                                for (int k = 0; k < num5; k++)
                                {
                                    int num6 = num2 + random.Next(-10, 11);
                                    int l = j - random.Next(5);
                                    if (!layer.Cell(num6, l).HasTile)
                                    {
                                        for (; !layer.Cell(num6, l + 1).HasTile && l < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5); l++)
                                        {
                                        }
                                        int x = random.Next(12, 36);
                                        PlaceLatePile(layer, num6, l, x, 0, 185);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            for (int m = 0; m < (candidate.HasValue ? (candidate.Value.Band == 1 ? 1 : 0) : layer._settings.Width * 0.01); m++)
            {
                int num7 = candidate.HasValue ? 1 : layer._settings.Width / 2;
                bool flag2 = false;
                while (!flag2 && num7 > 0)
                {
                    num7--;
                    int num8 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                    int n = candidate?.Y ?? random.Next(layer._settings.Height - 300, layer._settings.Height - 10);
                    if (!layer.Cell(num8, n).HasTile)
                    {
                        int num9 = 186;
                        ref readonly TileSnapshot support = ref layer.Cell(num8, n + 1);
                        while (!support.HasTile && n < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5))
                        {
                            n++;
                            support = ref layer.Cell(num8, n + 1);
                        }
                        ushort supportType = support.TileType;
                        int num10 = random.Next(22);
                        if (num10 >= 16 && num10 <= 22)
                        {
                            num10 = random.Next(22);
                        }
                        if (n > layer._settings.Height - 300 || layer._settings.StructureRules.IsDungeonWall(layer.Cell(num8, n).WallType) || supportType == 30 || supportType == 19)
                        {
                            num10 = random.Next(7);
                        }
                        if ((supportType == 57 || supportType == 58) && random.Next(3) < 2)
                        {
                            num9 = 187;
                            num10 = random.Next(6, 9);
                        }
                        if (supportType == 147 || supportType == 161 || supportType == 162)
                        {
                            num10 = random.Next(26, 32);
                        }
                        layer.PlaceLateObject(num8,n,(ushort)num9,num10);
                        if (layer.Cell(num8, n).TileType == 186 || layer.Cell(num8, n).TileType == 187)
                        {
                            flag2 = true;
                        }
                        if (flag2 && num9 == 186 && num10 <= 7)
                        {
                            int num11 = random.Next(1, 5);
                            for (int num12 = 0; num12 < num11; num12++)
                            {
                                int num13 = num8 + random.Next(-10, 11);
                                int num14 = n - random.Next(5);
                                if (!layer.Cell(num13, num14).HasTile)
                                {
                                    for (; !layer.Cell(num13, num14 + 1).HasTile && num14 < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5); num14++)
                                    {
                                    }
                                    int x2 = random.Next(12, 36);
                                    PlaceLatePile(layer, num13, num14, x2, 0, 185);
                                }
                            }
                        }
                    }
                }
            }
            for (int num15 = 0; num15 < (candidate.HasValue ? (candidate.Value.Band == 2 ? 1 : 0) : layer._settings.Width * 0.003); num15++)
            {
                int num16 = candidate.HasValue ? 1 : layer._settings.Width / 2;
                bool flag3 = false;
                while (!flag3 && num16 > 0)
                {
                    num16--;
                    int num17 = 186;
                    int num18 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                    int num19 = candidate?.Y ?? random.Next(10, (int)layer._region._worldSurface);
                    while (!candidate.HasValue && layer.OceanDepths(num18, num19))
                    {
                        num18 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                        num19 = random.Next(10, (int)layer._region._worldSurface);
                    }
                    bool open = candidate.HasValue && layer.SkipOpenSky(num18, num19) != num19;
                    if (open) num19 = layer.Geometry.Height - 1;
                    if (open || !layer.Cell(num18, num19).HasTile)
                    {
                        ref readonly TileSnapshot support = ref layer.Cell(num18, num19 + 1);
                        while (!support.HasTile && num19 < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5))
                        {
                            num19++;
                            support = ref layer.Cell(num18, num19 + 1);
                        }
                        ushort supportType = support.TileType;
                        int num20 = random.Next(7, 13);
                        if (num19 > layer._settings.Height - 300 || layer._settings.StructureRules.IsDungeonWall(layer.Cell(num18, num19).WallType) || supportType == 30 || supportType == 19 || supportType == 25 || supportType == 203 || supportType == 234 || supportType == 112)
                        {
                            num20 = -1;
                        }
                        if (supportType == 147 || supportType == 161 || supportType == 162)
                        {
                            num20 = random.Next(26, 32);
                        }
                        if (supportType == 53)
                        {
                            num17 = 187;
                            num20 = random.Next(52, 55);
                        }
                        if (supportType == 2 || layer.Cell(num18 - 1, num19 + 1).TileType == 2 || layer.Cell(num18 + 1, num19 + 1).TileType == 2)
                        {
                            num17 = 187;
                            num20 = random.Next(14, 17);
                        }
                        if (supportType == 151 || supportType == 274)
                        {
                            num17 = 186;
                            num20 = random.Next(7);
                        }
                        if (num20 >= 0)
                        {
                            layer.PlaceLateObject(num18,num19,(ushort)num17,num20);
                        }
                        if (layer.Cell(num18, num19).TileType == num17)
                        {
                            flag3 = true;
                        }
                    }
                }
            }
            for (int num21 = 0; num21 < (candidate.HasValue ? (candidate.Value.Band == 3 ? 1 : 0) : layer._settings.Width * 0.0035); num21++)
            {
                int num22 = candidate.HasValue ? 1 : layer._settings.Width / 2;
                bool flag4 = false;
                while (!flag4 && num22 > 0)
                {
                    num22--;
                    int num23 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                    int num24 = candidate?.Y ?? random.Next(10, (int)layer._region._worldSurface);
                    ref readonly TileSnapshot origin = ref layer.Cell(num23, num24);
                    if (!origin.HasTile && origin.WallType > 0)
                    {
                        int num25 = 186;
                        ref readonly TileSnapshot support = ref layer.Cell(num23, num24 + 1);
                        while (!support.HasTile && num24 < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5))
                        {
                            num24++;
                            support = ref layer.Cell(num23, num24 + 1);
                        }
                        ushort supportType = support.TileType;
                        int num26 = random.Next(7, 13);
                        if (num24 > layer._settings.Height - 300 || layer._settings.StructureRules.IsDungeonWall(layer.Cell(num23, num24).WallType) || supportType == 30 || supportType == 19)
                        {
                            num26 = -1;
                        }
                        if (supportType == 25)
                        {
                            num26 = random.Next(7);
                        }
                        if (supportType == 147 || supportType == 161 || supportType == 162)
                        {
                            num26 = random.Next(26, 32);
                        }
                        if (supportType == 2 || layer.Cell(num23 - 1, num24 + 1).TileType == 2 || layer.Cell(num23 + 1, num24 + 1).TileType == 2)
                        {
                            num25 = 187;
                            num26 = random.Next(14, 17);
                        }
                        if (supportType == 151 || supportType == 274)
                        {
                            num25 = 186;
                            num26 = random.Next(7);
                        }
                        if (num26 >= 0)
                        {
                            layer.PlaceLateObject(num23,num24,(ushort)num25,num26);
                        }
                        if (layer.Cell(num23, num24).TileType == num25)
                        {
                            flag4 = true;
                        }
                        if (flag4 && num26 <= 7)
                        {
                            int num27 = random.Next(1, 5);
                            for (int num28 = 0; num28 < num27; num28++)
                            {
                                int num29 = num23 + random.Next(-10, 11);
                                int num30 = num24 - random.Next(5);
                                if (!layer.Cell(num29, num30).HasTile)
                                {
                                    for (; !layer.Cell(num29, num30 + 1).HasTile && num30 < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5); num30++)
                                    {
                                    }
                                    int x3 = random.Next(12, 36);
                                    PlaceLatePile(layer, num29, num30, x3, 0, 185);
                                }
                            }
                        }
                    }
                }
            }
            for (int num31 = 0; num31 < (candidate.HasValue ? (candidate.Value.Band == 4 ? 1 : 0) : layer._settings.Width * 0.6); num31++)
            {
                int num32 = candidate.HasValue ? 1 : layer._settings.Width / 2;
                bool flag5 = false;
                while (!flag5 && num32 > 0)
                {
                    num32--;
                    int num33 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                    int num34 = candidate?.Y ?? random.Next((int)layer._region._worldSurface, layer._settings.Height - 20);
                    if (layer.Cell(num33, num34).WallType == WallID.LihzahrdBrickUnsafe && random.Next(2) == 0)
                    {
                        if (candidate.HasValue)
                        {
                            // 正式重抽留在原候选的固定邻域，不以请求块的上下边界裁剪。
                            int surface = (int)layer.Region.Profile.SampleContinuousLayers(layer.PlantGlobalX(num33)).Surface;
                            int rerollTop = Math.Max(Math.Max(5, surface), num34 - TempleWallRerollRadius);
                            int rerollBottom = Math.Min(layer._settings.Height - 20, num34 + TempleWallRerollRadius + 1);
                            num34 = random.Next(rerollTop, rerollBottom);
                        }
                        else
                        {
                            num33 = random.Next(25, layer._settings.Width - 25);
                            num34 = random.Next((int)layer._region._worldSurface, layer._settings.Height - 20);
                        }
                    }
                    while (!candidate.HasValue && layer.OceanDepths(num33, num34))
                    {
                        num33 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                        num34 = random.Next((int)layer._region._worldSurface, layer._settings.Height - 20);
                    }
                    if (!layer.Cell(num33, num34).HasTile)
                    {
                        int searchEnd = candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5;
                        ref readonly TileSnapshot support = ref layer.Cell(num33, num34 + 1);
                        while (!support.HasTile && num34 < searchEnd)
                        {
                            num34++;
                            support = ref layer.Cell(num33, num34 + 1);
                        }
                        ushort supportType = support.TileType;
                        int num35 = random.Next(2);
                        int num36 = random.Next(36);
                        if (num36 >= 28 && num36 <= 35)
                        {
                            num36 = random.Next(36);
                        }
                        if (num35 == 1)
                        {
                            num36 = random.Next(25);
                            if (num36 >= 16 && num36 <= 24)
                            {
                                num36 = random.Next(25);
                            }
                        }
                        if (num34 > layer._settings.Height - 300)
                        {
                            if (num35 == 0)
                            {
                                num36 = random.Next(12, 28);
                            }
                            if (num35 == 1)
                            {
                                num36 = random.Next(6, 16);
                            }
                        }
                        ref readonly TileSnapshot landing = ref layer.Cell(num33, num34);
                        if (layer._settings.StructureRules.IsDungeonWall(landing.WallType) || supportType == 30 || supportType == 19 || supportType == 25 || supportType == 203 || landing.WallType == WallID.LihzahrdBrickUnsafe)
                        {
                            if (num35 == 0 && num36 < 12)
                            {
                                num36 += 12;
                            }
                            if (num35 == 1 && num36 < 6)
                            {
                                num36 += 6;
                            }
                            if (num35 == 1 && num36 >= 17)
                            {
                                num36 -= 10;
                            }
                        }
                        if (supportType == 147 || supportType == 161 || supportType == 162)
                        {
                            if (num35 == 0 && num36 < 12)
                            {
                                num36 += 36;
                            }
                            if (num35 == 1 && num36 >= 20)
                            {
                                num36 += 6;
                            }
                            if (num35 == 1 && num36 < 6)
                            {
                                num36 += 25;
                            }
                        }
                        if (supportType == 151 || supportType == 274)
                        {
                            if (num35 == 0)
                            {
                                num36 = random.Next(12, 28);
                            }
                            if (num35 == 1)
                            {
                                num36 = random.Next(12, 19);
                            }
                        }
                        if (supportType == 368)
                        {
                            if (num35 == 0)
                            {
                                num36 = random.Next(60, 66);
                            }
                            if (num35 == 1)
                            {
                                num36 = random.Next(47, 53);
                            }
                        }
                        if (supportType == 367)
                        {
                            if (num35 == 0)
                            {
                                num36 = random.Next(66, 72);
                            }
                            if (num35 == 1)
                            {
                                num36 = random.Next(53, 59);
                            }
                        }
                        if (layer._settings.StructureRules.IsDungeonWall(landing.WallType) && random.Next(3) != 0)
                        {
                            flag5 = true;
                        }
                        else if (landing.LiquidType != LiquidID.Shimmer)
                        {
                            flag5 = PlaceLatePile(layer, num33, num34, num36, num35, 185);
                        }
                        if (flag5 && num35 == 1 && num36 >= 6 && num36 <= 15)
                        {
                            int num37 = random.Next(1, 5);
                            for (int num38 = 0; num38 < num37; num38++)
                            {
                                int num39 = num33 + random.Next(-10, 11);
                                int num40 = num34 - random.Next(5);
                                if (!layer.Cell(num39, num40).HasTile)
                                {
                                    for (; !layer.Cell(num39, num40 + 1).HasTile && num40 < searchEnd; num40++)
                                    {
                                    }
                                    int x4 = random.Next(12, 36);
                                    PlaceLatePile(layer, num39, num40, x4, 0, 185);
                                }
                            }
                        }
                    }
                }
            }
            for (int num41 = 0; num41 < (candidate.HasValue ? (candidate.Value.Band == 5 ? 1 : 0) : layer._settings.Width * 0.02); num41++)
            {
                int num42 = candidate.HasValue ? 1 : layer._settings.Width / 2;
                bool flag6 = false;
                while (!flag6 && num42 > 0)
                {
                    num42--;
                    int num43 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                    int num44 = candidate?.Y ?? random.Next(15, (int)layer._region._worldSurface);
                    while (!candidate.HasValue && layer.OceanDepths(num43, num44))
                    {
                        num43 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                        num44 = random.Next(15, (int)layer._region._worldSurface);
                    }
                    bool open = candidate.HasValue && layer.SkipOpenSky(num43, num44) != num44;
                    if (open) num44 = layer.Geometry.Height - 1;
                    if (open || !layer.Cell(num43, num44).HasTile)
                    {
                        ref readonly TileSnapshot support = ref layer.Cell(num43, num44 + 1);
                        while (!support.HasTile && num44 < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5))
                        {
                            num44++;
                            support = ref layer.Cell(num43, num44 + 1);
                        }
                        ushort supportType = support.TileType;
                        int num45 = random.Next(2);
                        int num46 = random.Next(11);
                        if (num45 == 1)
                        {
                            num46 = random.Next(5);
                        }
                        if (supportType == 147 || supportType == 161 || supportType == 162)
                        {
                            if (num45 == 0 && num46 < 12)
                            {
                                num46 += 36;
                            }
                            if (num45 == 1 && num46 >= 20)
                            {
                                num46 += 6;
                            }
                            if (num45 == 1 && num46 < 6)
                            {
                                num46 += 25;
                            }
                        }
                        if (supportType == 2 && num45 == 1)
                        {
                            num46 = random.Next(38, 41);
                        }
                        if (supportType == 151 || supportType == 274)
                        {
                            if (num45 == 0)
                            {
                                num46 = random.Next(12, 28);
                            }
                            if (num45 == 1)
                            {
                                num46 = random.Next(12, 19);
                            }
                        }
                        if (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(num43, num44).WallType) && supportType != 30 && supportType != 19 && supportType != 41 && supportType != 43 && supportType != 44 && supportType != 481 && supportType != 482 && supportType != 483 && supportType != 45 && supportType != 46 && supportType != 47 && supportType != 175 && supportType != 176 && supportType != 177 && supportType != 53 && supportType != 25 && supportType != 203)
                        {
                            flag6 = PlaceLatePile(layer, num43, num44, num46, num45, 185);
                        }
                    }
                }
            }
            for (int num47 = 0; num47 < (candidate.HasValue ? (candidate.Value.Band == 6 ? 1 : 0) : layer._settings.Width * 0.15); num47++)
            {
                int num48 = candidate.HasValue ? 1 : layer._settings.Width / 2;
                bool flag7 = false;
                while (!flag7 && num48 > 0)
                {
                    num48--;
                    int num49 = (candidate?.X ?? random.Next(25, layer._settings.Width - 25));
                    int num50 = candidate?.Y ?? random.Next(15, (int)layer._region._worldSurface);
                    ref readonly TileSnapshot origin = ref layer.Cell(num49, num50);
                    if (!origin.HasTile && (origin.WallType == 2 || origin.WallType == 40))
                    {
                        ref readonly TileSnapshot support = ref layer.Cell(num49, num50 + 1);
                        while (!support.HasTile && num50 < (candidate.HasValue ? Math.Min(layer._settings.Height - 5, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 5))
                        {
                            num50++;
                            support = ref layer.Cell(num49, num50 + 1);
                        }
                        ushort supportType = support.TileType;
                        int num51 = random.Next(2);
                        int num52 = random.Next(11);
                        if (num51 == 1)
                        {
                            num52 = random.Next(5);
                        }
                        if (supportType == 147 || supportType == 161 || supportType == 162)
                        {
                            if (num51 == 0 && num52 < 12)
                            {
                                num52 += 36;
                            }
                            if (num51 == 1 && num52 >= 20)
                            {
                                num52 += 6;
                            }
                            if (num51 == 1 && num52 < 6)
                            {
                                num52 += 25;
                            }
                        }
                        if (supportType == 2 && num51 == 1)
                        {
                            num52 = random.Next(38, 41);
                        }
                        if (supportType == 151 || supportType == 274)
                        {
                            if (num51 == 0)
                            {
                                num52 = random.Next(12, 28);
                            }
                            if (num51 == 1)
                            {
                                num52 = random.Next(12, 19);
                            }
                        }
                        ref readonly TileSnapshot landing = ref layer.Cell(num49, num50);
                        if ((landing.LiquidAmount != byte.MaxValue || supportType != 53 || landing.WallType != 0) && !layer._settings.StructureRules.IsDungeonWall(landing.WallType) && supportType != 30 && supportType != 19 && supportType != 41 && supportType != 43 && supportType != 44 && supportType != 481 && supportType != 482 && supportType != 483 && supportType != 45 && supportType != 46 && supportType != 47 && supportType != 175 && supportType != 176 && supportType != 177 && supportType != 25 && supportType != 203)
                        {
                            flag7 = PlaceLatePile(layer, num49, num50, num52, num51, 185);
                        }
                    }
                }
            }
    }

    /// <summary>
    /// 一个密度段：按 bandSpacing 铺候选列，每带只放一个堆。
    /// 两段的参数同源，只有 y 区间与"是否走深段规则"不同。
    /// </summary>
    private static void PlaceBand(
        ChunkGenContext ctx,
        int bandSpacing,
        int minY,
        int maxY,
        bool deepSection)
    {
        if (maxY <= minY)
        {
            return;
        }

        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;
        long firstBand = ChunkGeometry.FloorDiv(chunkStartX, bandSpacing);
        long lastBand = ChunkGeometry.FloorDiv(chunkEndX - 1, bandSpacing);

        for (long band = firstBand; band <= lastBand; band++)
        {
            long globalX = band * bandSpacing + ctx.HashRange(band, SaltColumn + (deepSection ? 64 : 0), 0, bandSpacing);
            if (!ctx.IsInChunkX(globalX))
            {
                continue;
            }

            int startY = ctx.HashRange(band, SaltRow + (deepSection ? 64 : 0), minY, maxY);
            int localX = ctx.LocalX(globalX);

            // 原版只在空格上落堆，再向下贴地。
            if (!ctx.IsInChunkY(startY))
            {
                continue;
            }

            if (ctx.Chunk[localX, ctx.LocalY(startY)].HasTile)
            {
                continue;
            }

            int groundY = FindGround(ctx, localX, startY);
            if (groundY < 0)
            {
                continue;
            }

            int pileY = groundY - 1;
            if (!ctx.IsInChunkY(pileY))
            {
                continue;
            }

            TileSnapshot target = ctx.Chunk[localX, ctx.LocalY(pileY)];
            if (target.HasTile)
            {
                continue;
            }

            ResolvePile(ctx, band, deepSection, localX, pileY, groundY, out ushort pileType, out int style);
            PlacePile(ctx, localX, ctx.LocalY(pileY), pileType, style);

            // 原版：放成 186 且样式 ≤ 7 时，再在附近撒 1..4 个 185 小堆。
            if (pileType == LargePiles && style <= 7)
            {
                PlaceSmallPiles(ctx, band, localX, pileY);
            }
        }
    }

    /// <summary>
    /// 从起点向下找第一块实心地面。原版 `while (!active) j++;` 没有上限（世界底为止），
    /// 这里给 MaxGroundSearchDepth 上界：超过它还没地面，说明落点在竖井或大洞里，放弃这一带。
    /// 地面落在 chunk 外时同样放弃：看不到地面就没法选外观。
    /// </summary>
    private static int FindGround(ChunkGenContext ctx, int localX, int startY)
    {
        int limit = Math.Min(ctx.MaxTilesY - 1, startY + MaxGroundSearchDepth);
        for (int globalY = startY; globalY <= limit; globalY++)
        {
            if (!ctx.IsInChunkY(globalY))
            {
                return -1;
            }

            TileSnapshot tile = ctx.Chunk[localX, ctx.LocalY(globalY)];
            // 原版的落地面判据是 active()（任何图格都算地面），不是 SolidTile。
            if (tile.HasTile)
            {
                return globalY;
            }
        }

        return -1;
    }

    /// <summary>
    /// 原版的材质分派表，逐条照抄顺序与概率。深段少了苔藓/丛林草/蘑菇草/沙漠几支，
    /// 因为原版那段循环里本来就没有它们。
    /// </summary>
    private static void ResolvePile(
        ChunkGenContext ctx,
        long band,
        bool deepSection,
        int localX,
        int pileY,
        int groundY,
        out ushort pileType,
        out int style)
    {
        pileType = LargePiles;
        style = ctx.HashRange(band, SaltStyle, 0, 22);
        if (style >= 16)
        {
            style = ctx.HashRange(band, SaltReroll, 0, 22);
        }

        TileSnapshot ground = ctx.Chunk[localX, ctx.LocalY(groundY)];
        ushort groundType = ground.TileType;
        TileSnapshot anchor = ctx.Chunk[localX, ctx.LocalY(pileY)];
        int wall = anchor.WallType;

        if (!deepSection
            && (groundType == TileID.Dirt || groundType == TileID.Stone || IsMoss(groundType))
            && ctx.Hash(band, SaltMossReroll) % 5 == 0)
        {
            style = ctx.HashRange(band, SaltMossReroll, 23, 29);
            pileType = LargePiles2;
        }

        if (groundY > ctx.MaxTilesY - DeepTopSlack
            || IsDungeonWall(wall)
            || groundType == TileID.WoodBlock
            || groundType == TileID.Platforms
            || groundType == TileID.Ebonstone
            || groundType == TileID.Crimstone)
        {
            style = ctx.HashRange(band, SaltRare, 0, 7);
            pileType = LargePiles;
        }

        if (groundType == TileID.SnowBlock || groundType == TileID.IceBlock || groundType == TileID.BreakableIce)
        {
            style = ctx.HashRange(band, SaltRare + 1, 26, 32);
            pileType = LargePiles;
        }

        if (!deepSection && groundType == TileID.JungleGrass)
        {
            pileType = LargePiles2;
            style = ctx.HashRange(band, SaltRare + 2, 0, 6);
        }

        if ((groundType == TileID.Ash || groundType == TileID.Hellstone) && ctx.Hash(band, SaltRare + 3) % 3 < 2)
        {
            pileType = LargePiles2;
            style = ctx.HashRange(band, SaltRare + 4, 6, 9);
        }

        if (!deepSection && groundType == TileID.LihzahrdBrick)
        {
            pileType = LargePiles2;
            style = ctx.HashRange(band, SaltRare + 5, 18, 23);
        }

        if (!deepSection && groundType == TileID.MushroomGrass)
        {
            style = ctx.HashRange(band, SaltRare + 6, 32, 35);
            pileType = LargePiles;
        }

        if (!deepSection
            && (groundType == TileID.Sandstone || groundType == TileID.HardenedSand || groundType == TileID.DesertFossil))
        {
            style = ctx.HashRange(band, SaltRare + 7, 29, 35);
            pileType = LargePiles2;
        }

        if (!deepSection && groundType == TileID.Granite)
        {
            style = ctx.HashRange(band, SaltRare + 8, 35, 41);
            pileType = LargePiles2;
        }

        if (!deepSection && groundType == TileID.Marble)
        {
            style = ctx.HashRange(band, SaltRare + 9, 41, 47);
            pileType = LargePiles2;
        }

        if (!deepSection
            && pileType == LargePiles
            && style >= 7
            && style <= 15
            && ctx.Hash(band, SaltRare + 10) % 75 == 0)
        {
            pileType = LargePiles2;
            style = 17;
        }
    }

    /// <summary>
    /// 原版 PlaceSmallPile 的 1..4 个伴随小堆：偏移 −10..10 格、上移 0..4 格，
    /// 落点必须空，再向下贴地。
    /// </summary>
    private static void PlaceSmallPiles(ChunkGenContext ctx, long band, int localX, int pileY)
    {
        int count = ctx.HashRange(band, SaltSmallCount, 1, 5);
        long globalX = ctx.GlobalX(localX);

        for (int i = 0; i < count; i++)
        {
            int offsetX = ctx.HashRange(band * 7 + i, SaltSmallOffsetX, -10, 11);
            int offsetY = ctx.HashRange(band * 7 + i, SaltSmallOffsetY, 0, 5);
            long smallX = globalX + offsetX;
            int smallY = pileY - offsetY;

            if (!ctx.IsInChunk(smallX, smallY))
            {
                continue;
            }

            int lx = ctx.LocalX(smallX);
            if (ctx.Chunk[lx, ctx.LocalY(smallY)].HasTile)
            {
                continue;
            }

            int groundY = FindGround(ctx, lx, smallY);
            if (groundY < 0 || !ctx.IsInChunkY(groundY - 1))
            {
                continue;
            }

            int style = ctx.HashRange(band * 7 + i, SaltSmallStyle, 12, 36);
            PlacePile(ctx, lx, ctx.LocalY(groundY - 1), SmallPiles, style);
        }
    }

    /// <summary>
    /// 原版 PlaceTile / PlaceSmallPile：把一个物件格写上。多格物件的 frame 需要 TileObjectData，
    /// 这里只把 style 写进 frame，其余交给运行时重算（与 AltarsPass 的祭坛占位同一处理）。
    /// </summary>
    private static void PlacePile(ChunkGenContext ctx, int localX, int localY, ushort pileType, int style)
    {
        TileSnapshot tile = ctx.Chunk[localX, localY];
        tile.HasTile = true;
        tile.TileType = pileType;
        tile.FrameX = 0;
        tile.FrameY = (short)(style * 18);
        tile.Slope = 0;
        tile.HalfBlock = false;
        tile.LiquidAmount = 0;
        tile.LiquidType = (ushort)LiquidID.Water;
        ctx.Chunk.SetTileWithoutDirty(localX, localY, tile);
    }

    private static bool IsMoss(ushort tileType)
    {
        return tileType < Main.tileMoss.Length && Main.tileMoss[tileType];
    }

    private static bool IsDungeonWall(int wall)
    {
        return wall >= 0 && wall < Main.wallDungeon.Length && Main.wallDungeon[wall];
    }

    private static bool PlaceLatePile(PassLayer layer, int x, int y, int style, int rowStyle, ushort type)
            {
                int width = rowStyle == 1 ? 2 : 1;
                bool valid = layer.Cell(x, y).LiquidType != LiquidID.Lava;
                for (int col = x; col < x + width; col++) valid &= !layer.Cell(col, y).HasTile && layer.LateSupport(col,y+1);
                if (valid)
                    for (int offset = 0; offset < width; offset++)
                    {
                        ref TileSnapshot tile = ref layer.StructureTile(x + offset, y);
                        tile.HasTile = true;
                        tile.TileType = type;
                        tile.FrameX = (short)((style * width + offset) * 18);
                        tile.FrameY = (short)(rowStyle * 18);
                    }
             return valid;
    }
}
