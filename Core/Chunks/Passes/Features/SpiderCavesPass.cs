using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 蜘蛛洞保留母本的洞穴计数、蛛网、罐子、箱子及装饰副作用。
/// 正式模式使用全局来源密度，并限制候选尝试次数和扩散范围。
/// </summary>
public sealed class SpiderCavesPass : StructurePass
{
    private const int MinimumCaveSize = 500;
    private const int CaveSizeLimit = 3500;
    private const int MaxVisitedCells = 2500;
    private const int CaveRadius = 96;
    private const int Diameter = 2 * CaveRadius + 1;
    private const int SaltColumn = 10801;
    private const int SaltLoot = 10802;
    private const int SaltWeb = 10803;

    private readonly int _regionalVersion;

    public SpiderCavesPass() : this(0)
    {
    }

    internal SpiderCavesPass(int regionalVersion)
        : base("Spider Caves", StructureType.Custom, 30, 475.4143f,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            ushort crackedBrick = layer._region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
            layer.LateCaveFraming = true;
            layer._caveCrackedBrick = crackedBrick;
            layer._caveWoodSolid = true;
            layer.Caves._caveLimit = CaveSizeLimit;
            layer._caveHiveSolid = layer._settings.NotTheBees;
            // 只记录半径内的相对格；每轮仅复位命中过的字，不分配世界宽度的行。
            ulong[] visited = new ulong[(Diameter * Diameter + 63) / 64];
            int[] usedWords = new int[visited.Length];
            int used = 0;
            const int reach = CaveRadius + RegionalTerrain.FrameDepthLimit + 3;
            double density = 0.005 * (layer._settings.Good ? 3 : 1);
            layer.BindColumns((reach, 0, layer._settings.Height), column =>
            {
                List<(int X, int Y)>? west = null;
                foreach (PlantPlacement.Trial candidate in layer.Trials((SaltColumn, density, 0), column))
                {
                    Random random = candidate.RandomForShape();
                    int x = candidate.X;
                    for (int attempt = 0; attempt < JungleChestPlacement.CandidateAttempts; attempt++)
                    {
                        int y = ChooseRow(x, (random, attempt));
                        (int count, int left) = CountSpiderCave(x, y);
                        bool valid = count is >= MinimumCaveSize and < CaveSizeLimit && (attempt == 0 || layer.Caves._caveShroom <= 1);
                        if (valid && left < column.Left)
                        {
                            // 母本先画的墙会拒绝同洞的第二个起点。洞径小于带宽，只需核对西侧带
                            // 的坐标提案；仅跨界而没有竞争来源的洞不能因中心归属被丢弃。
                            west ??= WestProposals(column);
                            foreach ((int col, int row) in west)
                            {
                                int dx = col - x, dy = row - y;
                                if (dx * dx + dy * dy > CaveRadius * CaveRadius) continue;
                                int index = (dy + CaveRadius) * Diameter + dx + CaveRadius;
                                if ((visited[index >> 6] & (1UL << (index & 63))) == 0) continue;
                                valid = false;
                                break;
                            }
                        }
                        for (int j = 0; j < used; j++) visited[usedWords[j]] = 0;
                        used = 0;
                        if (!valid) continue;
                        layer.Random = new Random(candidate.State.HashRange(0, SaltLoot, 0, int.MaxValue));
                        SpreadSpiderCave(layer, x, y);
                        break;
                    }
                }
            });

            int ChooseRow(int x, (Random Random, int Attempt) source)
            {
                int rock = (int)layer._region.Rock[x];
                int top = source.Attempt == 0 ? (int)(layer._region.Surface[x] + layer._region.Rock[x]) / 2 : rock + 30;
                int y = source.Random.Next(top, layer._settings.Height - 230);
                if (layer._settings.Remix)
                {
                    y = source.Random.Next((int)layer._region.Surface[x], rock);
                }
                return y;
            }

            List<(int X, int Y)> WestProposals(PassLayer.SourceBand column)
            {
                List<(int X, int Y)> points = new();
                PassLayer.SourceBand previous = new(checked(column.Index - 1), column.Left - layer.Geometry.Width);
                foreach (PlantPlacement.Trial source in layer.Trials((SaltColumn, density, 0), previous))
                {
                    if (source.X < column.Left - CaveRadius) continue;
                    Random random = source.RandomForShape();
                    for (int i = 0; i < JungleChestPlacement.CandidateAttempts; i++)
                        points.Add((source.X, ChooseRow(source.X, (random, i))));
                }
                return points;
            }

            (int Count, int Left) CountSpiderCave(int x, int y)
            {
                layer.Caves._caveCount = layer.Caves._caveRock = layer.Caves._caveIce = layer.Caves._caveSand = layer.Caves._caveLava = layer.Caves._caveShroom = 0;
                int startX = x, startY = y, left = x;
                layer.Caves._caveFrontier.Clear();
                layer.Caves._caveFrontier.Push(new Point(x, y));
                while (layer.Caves._caveCount < layer.Caves._caveLimit && layer.Caves._caveFrontier.TryPop(out Point point))
                {
                    x = point.X;
                    y = point.Y;
                    if (x <= 1 || x >= layer._settings.Width - 1 || y <= 1 || y >= layer._settings.Height - 1)
                    {
                        layer.Caves._caveCount = layer.Caves._caveLimit;
                        break;
                    }
                    if (((long)(x - startX) * (x - startX) + (long)(y - startY) * (y - startY) > CaveRadius * CaveRadius))
                    {
                        layer.Caves._caveCount = layer.Caves._caveLimit;
                        break;
                    }
                    int index = (y - startY + CaveRadius) * Diameter + x - startX + CaveRadius;
                    int word = index >> 6;
                    ulong bit = 1UL << (index & 63);
                    if ((visited[word] & bit) != 0) continue;
                    ref TileSnapshot tile = ref layer.Cell(x, y);
                    if (tile.WallType != 0 || tile.LiquidType == LiquidID.Shimmer && tile.LiquidAmount > 0)
                    {
                        layer.Caves._caveCount = layer.Caves._caveLimit;
                        break;
                    }
                    if (tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava) layer.Caves._caveLava++;
                    if (tile.HasTile)
                    {
                        switch (tile.TileType)
                        {
                            case 70: layer.Caves._caveShroom++; break;
                            case 1: layer.Caves._caveRock++; break;
                            case 147 or 161: layer.Caves._caveIce++; break;
                            case 53 or 396 or 397: layer.Caves._caveSand++; break;
                        }
                        if (!tile.Inactive && !tile.HalfBlock && tile.Slope == 0 && layer.IsCaveFrameSupport(tile.TileType)) continue;
                    }
                    // 只标记可通行格。同一块岩壁从不同方向触及时仍逐次计数。
                    if (visited[word] == 0) usedWords[used++] = word;
                    visited[word] |= bit;
                    left = Math.Min(left, x);
                    layer.Caves._caveCount++;
                    layer.Caves._caveFrontier.Push(new Point(x, y + 1));
                    layer.Caves._caveFrontier.Push(new Point(x, y - 1));
                    layer.Caves._caveFrontier.Push(new Point(x + 1, y));
                    layer.Caves._caveFrontier.Push(new Point(x - 1, y));
                }
                return (layer.Caves._caveCount, left);
            }
        })?.ProjectStructures(ctx);
    }

    private static void SpreadSpiderCave(PassLayer layer, int startX, int startY)
    {
        Random random = layer.FeatureRandom((startX, startY, SaltWeb));
        Span<ulong> visited = stackalloc ulong[(Diameter * Diameter + 63) / 64];
        visited.Clear();
        int count = 0;
        Queue<Point> queue = new();
        queue.Enqueue(new Point(startX, startY));
        while (count < MaxVisitedCells && queue.TryDequeue(out Point point))
        {
            int x = point.X, y = point.Y;
            if (x < 1 || y < 1 || x >= layer._settings.Width - 1 || y >= layer._settings.Height - 1) continue;
            int dx = x - startX, dy = y - startY;
            if (dx * dx + dy * dy > CaveRadius * CaveRadius) continue;
            int index = (dy + CaveRadius) * Diameter + dx + CaveRadius;
            ulong bit = 1UL << (index & 63);
            if ((visited[index >> 6] & bit) != 0) continue;
            visited[index >> 6] |= bit;
            count++;
            ref TileSnapshot tile = ref layer.Cell(x, y);
            if (tile.WallType != 0) continue;
            bool solid = layer.CaveSolid(x, y);
            if (!solid || tile.HasTile) layer.Cell(x, y, true).WallType = 62;
            if (solid) continue;
            layer.SquareWallFrame(x, y);
            if (!tile.HasTile)
            {
                tile.LiquidAmount = 0;
                if (tile.LiquidType == LiquidID.Lava) tile.LiquidType = (ushort)LiquidID.Water;
                if (layer.CaveSolid(x, y + 1) && random.Next(3) == 0)
                {
                    if (random.Next(15) == 0) PlaceSpiderChest(layer, x, y);
                    else
                    {
                        int style = random.Next(19, 21);
                        // 蜘蛛洞阶段尚未恢复冰等材料的实心标志；通用物件支撑表不含该阶段状态。
                        if (!layer.NonSolidAtCaveStage(layer.Cell(x + 1, y + 1).TileType)) layer.PlaceStructurePot(x, y, 28, style);
                    }
                }
                if (!tile.HasTile) PlaceSpiderDecoration(layer, x, y);
            }
            foreach (Point offset in CaveWallSpread.CaveNeighbors) queue.Enqueue(new Point(x + offset.X, y + offset.Y));
        }
    }

    private static void PlaceSpiderChest(PassLayer layer, int x, int y)
    {
        if (layer.PlaceStructureChest(x, y, 939, 15, nearCheck: true, searchDepth: StructureChestPlacement.FeatureSearchDepth))
        {
            // 箱体占去罐子的一部分时，母本 CheckPot 也会拆除箱体外的剩余部件。
            Rectangle chest = new(x - 1, y - 1, 2, 2);
            Rectangle border = Rectangle.Inflate(chest, 1, 1);
            for (int col = border.Left; col < border.Right; col++)
                for (int row = border.Top; row < border.Bottom; row++)
                {
                    ref readonly TileSnapshot part = ref layer.Cell(col, row);
                    if (!part.HasTile || part.TileType != TileID.Pots) continue;
                    Rectangle pot = new(col - part.FrameX / 18 % 2, row - part.FrameY / 18 % 2, 2, 2);
                    if (pot.IntersectsWith(chest)) layer.ClearChestTile(col, row);
                }
        }
    }

    private static void PlaceSpiderDecoration(PassLayer layer, int x, int y)
    {
        Random random = layer.FeatureRandom((x, y, SaltWeb + 1));
        if (layer.CaveSolid(x, y - 1) && random.Next(3) == 0)
        {
            if (layer.Cell(x, y).LiquidType != LiquidID.Shimmer)
            {
                random.Next(2);
                short frame = (short)(108 + random.Next(3) * 18);
                if (!layer.Cell(x, y + 1).HasTile)
                    for (int dy = 0; dy < 2; dy++)
                    {
                        ref TileSnapshot tile = ref layer.Cell(x, y + dy, true);
                        tile.HasTile = true;
                        tile.TileType = 165;
                        tile.FrameX = frame;
                        tile.FrameY = (short)(dy * 18);
                    }
                if (layer.Cell(x, y).TileType == 165) layer.CheckStoneDecoration(x, y);
            }
        }
        else if (layer.CaveSolid(x, y + 1))
        {
            PlaceLargeSpiderPile(layer, x, y);
            if (random.Next(3) == 0 && !layer.Cell(x, y).HasTile)
            {
                int pileStyle = 34 + random.Next(4);
                if (!layer.NonSolidAtCaveStage(layer.Cell(x + 1, y + 1).TileType)) layer.PlaceStructurePile(x, y, pileStyle, 1, 185);
                if (!layer.Cell(x, y).HasTile) layer.PlaceStructurePile(x, y, 48 + random.Next(6), 0, 185);
            }
        }
    }

    private static void PlaceLargeSpiderPile(PassLayer layer, int x, int y)
    {
        Random random = layer.FeatureRandom((x, y, SaltWeb + 2));
        int style = 9 + random.Next(5);
        if (TileID.Sets.ResetsHalfBrickPlacementAttempt[TileID.LargePiles2])
        {
            ref TileSnapshot anchor = ref layer.Cell(x, y, true);
            anchor.HalfBlock = false;
            anchor.FrameX = anchor.FrameY = 0;
        }
        bool valid = true;
        for (int col = x - 1; col <= x + 1; col++)
        {
            valid &= !layer.Cell(col, y - 1).HasTile && !layer.Cell(col, y).HasTile &&
                layer.StructureSupport(col, y + 1) && !layer.NonSolidAtCaveStage(layer.Cell(col, y + 1).TileType);
        }
        if (valid)
        {
            for (int col = x - 1; col <= x + 1; col++)
                for (int row = y - 1; row <= y; row++)
                {
                    ref TileSnapshot part = ref layer.StructureTile(col, row);
                    part.HasTile = true;
                    part.TileType = TileID.LargePiles2;
                    part.FrameX = (short)(style * 54 + (col - x + 1) * 18);
                    part.FrameY = (short)((row - y + 1) * 18);
                }
        }
        FramePileNeighbors();
        if (layer.Cell(x, y).HasTile)
        {
            if (layer._settings.StructureRules.BlocksWaterDrawing(TileID.LargePiles2)) layer.SquareWallFrame(x, y);
            FramePileNeighbors();
        }

        void FramePileNeighbors()
        {
            layer.FramingStructureObjects = true;
            for (int col = x - 1; col <= x + 1; col++)
                for (int row = y - 1; row <= y + 1; row++)
                {
                    ref readonly TileSnapshot tile = ref layer.Cell(col, row);
                    if (tile.HasTile && tile.TileType == TileID.AshGrass) UnderworldPass.FrameHellNeighbor(layer, col, row, 0);
                    else layer.Frame(col, row, col == x && row == y);
                }
            layer.FramingStructureObjects = false;
        }
    }
}
