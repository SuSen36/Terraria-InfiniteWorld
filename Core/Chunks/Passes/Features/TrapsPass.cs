using System;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 陷阱保留母本的机关、导线、诊断与邻格更新；正式模式按全局来源密度取有界候选。
/// </summary>
public sealed class TrapsPass : StructurePass
{
    private const int TrapMargin = 100;
    private const int SearchDepth = 120;
    private const int BottomMargin = 210;
    private const int SaltColumn = 11301;
    private const int SaltType = 11303;

    private readonly int _regionalVersion;

    public TrapsPass() : this(0)
    {
    }

    internal TrapsPass(int regionalVersion)
        : base("Traps", StructureType.Custom, 15, 1.0f,
        readScope: PassReadScope.TargetPlusLocalNeighbor, randomMode: PassRandomMode.CoordinateSeeded,
        writeScope: regionalVersion > 0 ? PassWriteScope.TargetChunkOnly : PassWriteScope.CrossChunkDirectWrite)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            layer._caveCrackedBrick = layer._lateInput.CrackedBrick;
            double starMultiplier = layer._lateInput.StarMultiplier;
            int[,] diagnostics = layer.TrapDiagnostics ??= new int[4, 2];
            // 机关与导线作为同一来源提交，跨页的横向射程至多50格，另留刷帧边界。
            if (layer._settings.NoTraps) layer._lateSolid[138] = true;
            layer.BindColumns((50 + RegionalTerrain.FrameDepthLimit, 0, layer._settings.Height), band =>
            {
                if (layer._settings.NotTheBees && !layer._settings.NoTraps && !layer._settings.Remix) return;
                // 同一物理槽在不同试画带对应的前态和写入序列不同，不能复用上一带的排除结果。
                if (layer.Evil._mushroomFree != null) Array.Clear(layer.Evil._mushroomFree);
                double trapDensity = 0.05 * starMultiplier * (layer._settings.NoTraps ?
                    (!layer._settings.Anniversary && !layer._settings.NotTheBees ? 100 : 5) : layer._settings.Good ? 1.5 : 1);
                foreach (PlantPlacement.Trial candidate in layer.Trials((SaltColumn, trapDensity, 0), band))
                {
                    if ((candidate.X < TrapMargin || candidate.X >= layer._settings.Width - TrapMargin)) continue;
                    Random random = candidate.RandomForShape();
                    int attemptLimit = JungleChestPlacement.CandidateAttempts;
                    for (int j = 0; j < attemptLimit; j++)
                    {
                        if (layer._settings.NoTraps)
                        {
                            int num2 = candidate.X;
                            int num3 = random.Next(50, layer._settings.Height - 50);
                            if (layer._settings.Remix)
                            {
                                num3 = random.Next(50, layer._settings.Height - 210);
                            }
                            if (((double)num3 > layer._region._worldSurface || layer.Cell(num2, num3).WallType > 0) && PlaceRegionalTrap(layer, num2, num3, diagnostics))
                            {
                                break;
                            }
                        }
                        else
                        {
                            int num4 = candidate.X;
                            // 与母本 Traps 一致，普通机关从地下分界抽样，不能用单列地面高度。
                            int num5 = random.Next(layer._region._worldSurface, layer._settings.Height - BottomMargin);
                            if (layer.OceanDepths(num4, num5)) continue;
                            if (layer.Cell(num4, num5).WallType == 0 && PlaceRegionalTrap(layer, num4, num5, diagnostics))
                            {
                                break;
                            }
                        }
                    }
                }
                if (layer._settings.NoTraps)
                {
                    foreach (PlantPlacement.Trial candidate in layer.Trials((SaltColumn + 1,
                        (layer._settings.Remix ? 1.0 / 3 : 3) * starMultiplier, 0), band))
                    {
                        if ((candidate.X < TrapMargin || candidate.X >= layer._settings.Width - TrapMargin)) continue;
                        Random random = candidate.RandomForShape();
                        int x = candidate.X;
                        int surface = (int)layer._region.Surface[x];
                        int rock = (int)layer._region.Rock[x];
                        int y = layer._settings.Remix ? random.Next(surface, (layer._settings.Height - 350 + rock) / 2) : random.Next(rock, layer._settings.Height - 200);
                        int searchBottom = Math.Min(layer._settings.Height - 350, y + SearchDepth);
                        if (!layer.Cell(x, y).HasTile)
                        {
                            do { y++; } while (y <= searchBottom && !layer.Cell(x, y).HasTile);
                            if (y > searchBottom) continue;
                        }
                        if (layer.Cell(x, y - 1).LiquidType != LiquidID.Shimmer) layer.PlaceTrapObject(x, y - 1, 654, 0);
                    }
                }
                foreach (PlantPlacement.Trial candidate in layer.Trials((SaltColumn + 2,
                    0.003 * (layer._settings.NoTraps ? 5 : layer._settings.Good ? 1.5 : 1), 0), band))
                {
                    if ((candidate.X < TrapMargin || candidate.X >= layer._settings.Width - TrapMargin)) continue;
                    Random random = candidate.RandomForShape();
                    int attemptLimit = JungleChestPlacement.CandidateAttempts;
                    for (int m = 0; m < attemptLimit; m++)
                    {
                        int num6 = candidate.X;
                        int num7 = random.Next(((int)layer._region.Surface[num6]) + 20, layer._settings.Height - 210);
                        if (layer.Cell(num6, num7).WallType == 187 && PlaceSandTrap(layer, num6, num7))
                        {
                            break;
                        }
                    }
                }
                if (layer._settings.NoTraps) layer._lateSolid[138] = true;
            });
        })?.ProjectStructures(ctx);
    }

    private static bool PlaceRegionalTrap(PassLayer layer, int x2, int y2, int[,] diagnostics)
    {
        Random random = layer.FeatureRandom((x2, y2, SaltType));
        int type = -1;
        int num = y2;
        Point shimmer = layer._lateInput.Shimmer;
        int dx = x2 - shimmer.X, dy = y2 - shimmer.Y;
        if ((double)dx * dx + (double)dy * dy < 10000.0)
        {
            return false;
        }
        bool nearBottom = false;
        if (layer._settings.NoTraps)
        {
            layer._lateSolid[138] = false;
        }
        while (!layer.LateSolidTile(x2, num))
        {
            num++;
            if (num > layer._settings.Height - 10 || (num - y2 > SearchDepth))
            {
                if (layer._settings.NoTraps) layer._lateSolid[138] = true;
                return false;
            }
            if (num >= layer._settings.Height - 300)
            {
                nearBottom = true;
            }
        }
        if (layer._settings.NoTraps)
        {
            layer._lateSolid[138] = true;
        }
        num--;
        if (!layer._settings.NoTraps && layer.IsTileNearby(x2, num, 70, 20))
        {
            return false;
        }
        ref readonly TileSnapshot anchor = ref layer.Cell(x2, num);
        if (anchor.WallType == 87)
        {
            return false;
        }
        bool inLava = anchor.LiquidAmount > 0 && anchor.LiquidType == LiquidID.Lava;
        if (layer._settings.Remix)
        {
            if (type == -1 && random.Next(20) == 0)
            {
                type = 2;
            }
            else if (type == -1 && (double)num < layer._region._rockLayer - 30.0 && random.Next(3) != 0)
            {
                type = 3;
            }
            else if (type == -1)
            {
                type = random.Next(2);
            }
        }
        else if (type == -1 && random.Next(20) == 0)
        {
            type = 2;
        }
        else if (type == -1 && num > layer._lateInput.LavaLine + 30 && random.Next(6) != 0)
        {
            type = 3;
        }
        else if (type == -1)
        {
            type = random.Next(2);
        }
        if (!(x2 >= 3 && x2 < layer._settings.Width-3 && num >= 3 && num < layer._settings.Height-3))
        {
            return false;
        }
        if ((inLava || nearBottom) && type != 3)
        {
            return false;
        }
        if (anchor is { HasTile: true, Inactive: false } ||
            layer.Cell(x2 - 1, num) is { HasTile: true, Inactive: false } ||
            layer.Cell(x2 + 1, num) is { HasTile: true, Inactive: false } ||
            layer.Cell(x2, num - 1) is { HasTile: true, Inactive: false } ||
            layer.Cell(x2 - 1, num - 1) is { HasTile: true, Inactive: false } ||
            layer.Cell(x2 + 1, num - 1) is { HasTile: true, Inactive: false } ||
            layer.Cell(x2, num - 2) is { HasTile: true, Inactive: false } ||
            layer.Cell(x2 - 1, num - 2) is { HasTile: true, Inactive: false } ||
            layer.Cell(x2 + 1, num - 2) is { HasTile: true, Inactive: false } ||
            layer.Cell(x2, num + 1).TileType is 48 or 232)
        {
            return false;
        }
        if (type == 1)
        {
            // 仍读完整个候选矩形，保留跨块的首次读取顺序。
            for (int i = x2 - 3; i <= x2 + 3; i++)
            for (int j = num - 3; j <= num + 3; j++)
                if (layer.Cell(i, j).TileType is 147 or 161) type = 0;
        }
        if (layer._settings.NoTraps)
        {
            layer._lateSolid[138] = false;
        }
        switch (type)
        {
            case 0:
            {
                int trapX = x2;
                int trapY = num - random.Next(3);
                while (((x2 - trapX < 50)) && !layer.LateSolidTile(trapX, trapY))
                {
                    if (layer.Cell(trapX, trapY).TileType == layer._caveCrackedBrick)
                    {
                        break;
                    }
                    trapX--;
                    if (trapX < 0)
                    {
                        return false;
                    }
                }
                int left = trapX;
                trapX = x2;
                while (((trapX - x2 < 50)) && !layer.LateSolidTile(trapX, trapY))
                {
                    if (layer.Cell(trapX, trapY).TileType == layer._caveCrackedBrick)
                    {
                        break;
                    }
                    trapX++;
                    if (trapX >= layer._settings.Width)
                    {
                        return false;
                    }
                }
                int right = trapX;
                int leftDistance = x2 - left;
                int rightDistance = right - x2;
                bool canUseLeft = leftDistance is > 5 and < 50 && layer.LateSolidTile(left, trapY + 1);
                bool canUseRight = rightDistance is > 5 and < 50 && layer.LateSolidTile(right, trapY + 1);
                if (canUseLeft && (layer.Cell(left, trapY).TileType is 10 or 48 || layer.Cell(left, trapY + 1).TileType is 10 or 48))
                    canUseLeft = false;
                if (canUseRight && (layer.Cell(right, trapY).TileType is 10 or 48 || layer.Cell(right, trapY + 1).TileType is 10 or 48))
                    canUseRight = false;
                int direction;
                if (canUseLeft && canUseRight)
                {
                    direction = 1;
                    trapX = left;
                    if (random.Next(2) == 0)
                    {
                        trapX = right;
                        direction = -1;
                    }
                }
                else if (canUseRight)
                {
                    trapX = right;
                    direction = -1;
                }
                else
                {
                    if (!canUseLeft)
                    {
                        diagnostics[type, 0]++;
                        return false;
                    }
                    trapX = left;
                    direction = 1;
                }
                if (layer.Cell(trapX, trapY).TileType == 190)
                {
                    diagnostics[type, 0]++;
                    return false;
                }
                if (anchor.WallType > 0)
                {
                    layer.PlaceTrapObject(x2, num, 135, 2);
                }
                else
                {
                    layer.PlaceTrapObject(x2, num, 135, random.Next(2, 4));
                }
                layer.KillTrapTile(trapX, trapY);
                layer.PlaceTrapObject(trapX, trapY, 137, 0);
                if (direction == 1)
                {
                    layer.Cell(trapX, trapY, true).FrameX += 18;
                }
                int wireX = x2;
                int wireY = num;
                while (wireX != trapX || wireY != trapY)
                {
                    layer.Cell(wireX, wireY, true).WireRed = true;
                    if (wireX > trapX)
                    {
                        wireX--;
                    }
                    if (wireX < trapX)
                    {
                        wireX++;
                    }
                    layer.Cell(wireX, wireY, true).WireRed = true;
                    if (wireY > trapY)
                    {
                        wireY--;
                    }
                    if (wireY < trapY)
                    {
                        wireY++;
                    }
                    layer.Cell(wireX, wireY, true).WireRed = true;
                }
                diagnostics[type, 1]++;
                return true;
            }
            case 1:
            {
                if (layer._settings.NoTraps)
                {
                    layer._lateSolid[138] = true;
                }
                int boulderX = x2 + random.Next(-1, 2);
                int boulderY = num - 8;
                if (layer._settings.NoTraps)
                {
                    if (layer.IsTileNearby(boulderX, boulderY, 138, 6))
                    {
                        return false;
                    }
                    if (layer.IsTileNearby(boulderX, boulderY, 664, 6))
                    {
                        return false;
                    }
                }
                else
                {
                    if (layer.IsTileNearby(boulderX, boulderY, 138, 10))
                    {
                        return false;
                    }
                    if (layer.IsTileNearby(boulderX, boulderY, 664, 10))
                    {
                        return false;
                    }
                    if (layer.IsTileNearby(boulderX, boulderY, 665, 10))
                    {
                        return false;
                    }
                }
                // 搜索期间没有写格。首轮按列读完6×4，之后仅补新顶行，保留先减行再判地表的时序。
                const int rows = 4;
                const int columns = 6;
                Span<(int Solid, int Material)> counts = stackalloc (int, int)[rows];
                counts.Clear();
                int solid = 0, material = 0;
                int lastRow = boulderY + rows - 1;
                while (true)
                {
                    for (int col = boulderX - 2; col < boulderX - 2 + columns; col++)
                    for (int row = boulderY; row <= lastRow; row++)
                    {
                        ref (int Solid, int Material) count = ref counts[row & (rows - 1)];
                        if (layer.LateSolidTile(col, row))
                        {
                            count.Solid++;
                            solid++;
                        }
                        ref readonly TileSnapshot part = ref layer.Cell(col, row);
                        if (!part.HasTile) continue;
                        if (part.TileType == 226)
                        {
                            diagnostics[type, 0]++;
                            return false;
                        }
                        if (part.TileType is 0 or 1 or 59)
                        {
                            count.Material++;
                            material++;
                        }
                    }
                    boulderY--;
                    if ((double)boulderY < layer._region._worldSurface)
                    {
                        diagnostics[type, 0]++;
                        return false;
                    }
                    if (solid == columns * rows && material > 2) break;
                    lastRow = boulderY;
                    int slot = boulderY & (rows - 1);
                    solid -= counts[slot].Solid;
                    material -= counts[slot].Material;
                    counts[slot] = default;
                }
                if (num - boulderY <= 5 || num - boulderY >= 40)
                {
                    diagnostics[type, 0]++;
                    return false;
                }
                for (int num16 = boulderX; num16 <= boulderX + 1; num16++)
                {
                    for (int num17 = boulderY; num17 <= num; num17++)
                    {
                        layer.KillTrapTile(num16, num17);
                    }
                }
                for (int num18 = boulderX - 2; num18 <= boulderX + 3; num18++)
                {
                    for (int num19 = boulderY - 2; num19 <= boulderY + 3; num19++)
                    {
                        if (layer.LateSolidTile(num18, num19))
                        {
                            layer.Cell(num18, num19, true).TileType = 1;
                        }
                    }
                }
                if (layer.IsTileNearby(boulderX, boulderY, 21, 4) || layer.IsTileNearby(boulderX, boulderY, 467, 4))
                {
                    diagnostics[type, 0]++;
                    return false;
                }
                layer.PlaceTrapObject(x2, num, 135, 7);
                layer.PlaceTrapObject(boulderX, boulderY + 2, 130, 0);
                layer.PlaceTrapObject(boulderX + 1, boulderY + 2, 130, 0);
                if ((layer._settings.Anniversary || layer._settings.NoTraps) && random.Next(3) == 0)
                {
                    layer.PlaceTrapObject(boulderX + 1, boulderY + 1, 664, 0);
                }
                else
                {
                    layer.PlaceTrapObject(boulderX + 1, boulderY + 1, 138, 0);
                }
                boulderY += 2;
                layer.Cell(boulderX, boulderY, true).WireRed = true;
                layer.Cell(boulderX + 1, boulderY, true).WireRed = true;
                boulderY++;
                layer.PlaceTrapObject(boulderX, boulderY, 130, 0);
                layer.PlaceTrapObject(boulderX + 1, boulderY, 130, 0);
                layer.Cell(boulderX, boulderY, true).WireRed = true;
                layer.Cell(boulderX + 1, boulderY, true).WireRed = true;
                layer.PlaceTrapObject(boulderX, boulderY + 1, 130, 0);
                layer.PlaceTrapObject(boulderX + 1, boulderY + 1, 130, 0);
                layer.Cell(boulderX, boulderY + 1, true).WireRed = true;
                layer.Cell(boulderX + 1, boulderY + 1, true).WireRed = true;
                int wireX = x2;
                int wireY = num;
                while (wireX != boulderX || wireY != boulderY)
                {
                    layer.Cell(wireX, wireY, true).WireRed = true;
                    if (wireX > boulderX)
                    {
                        wireX--;
                    }
                    if (wireX < boulderX)
                    {
                        wireX++;
                    }
                    layer.Cell(wireX, wireY, true).WireRed = true;
                    if (wireY > boulderY)
                    {
                        wireY--;
                    }
                    if (wireY < boulderY)
                    {
                        wireY++;
                    }
                    layer.Cell(wireX, wireY, true).WireRed = true;
                }
                diagnostics[type, 1]++;
                return true;
            }
            case 2:
            {
                int num3 = random.Next(4, 7);
                int num4 = x2;
                num4 += random.Next(-1, 2);
                int num5 = num;
                for (int m = 0; m < num3; m++)
                {
                    num5++;
                    if (!layer.LateSolidTile(num4, num5))
                    {
                        diagnostics[type, 0]++;
                        return false;
                    }
                }
                for (int n = num4 - 2; n <= num4 + 2; n++)
                {
                    for (int num6 = num5 - 2; num6 <= num5 + 2; num6++)
                    {
                        if (!layer.LateSolidTile(n, num6))
                        {
                            return false;
                        }
                    }
                }
                layer.KillTrapTile(num4, num5);
                ref TileSnapshot trap = ref layer.Cell(num4, num5, true);
                trap.HasTile = true;
                trap.TileType = 141;
                trap.FrameX = 0;
                trap.FrameY = (short)(18 * random.Next(2));
                layer.PlaceTrapObject(x2, num, 135, random.Next(2, 4));
                int num7 = x2;
                int num8 = num;
                while (num7 != num4 || num8 != num5)
                {
                    layer.Cell(num7, num8, true).WireRed = true;
                    if (num7 > num4)
                    {
                        num7--;
                    }
                    if (num7 < num4)
                    {
                        num7++;
                    }
                    layer.Cell(num7, num8, true).WireRed = true;
                    if (num8 > num5)
                    {
                        num8--;
                    }
                    if (num8 < num5)
                    {
                        num8++;
                    }
                    layer.Cell(num7, num8, true).WireRed = true;
                }
                diagnostics[type, 1]++;
                break;
            }
            case 3:
            {
                if (layer.Cell(x2 + 1, num).HasTile || anchor.LiquidAmount > 0 && !inLava)
                {
                    return false;
                }
                if (layer._settings.NoTraps && (layer._settings.Anniversary || layer._settings.NotTheBees))
                {
                    if (random.Next(3) != 0)
                    {
                        return false;
                    }
                    if (layer.IsTileNearby(x2, num, 443, 30))
                    {
                        return false;
                    }
                }
                for (int k = x2; k <= x2 + 1; k++)
                {
                    int j2 = num + 1;
                    if (!layer.LateSolidTile(k, j2))
                    {
                        return false;
                    }
                }
                int num2 = random.Next(2);
                for (int l = 0; l < 2; l++)
                {
                    ref TileSnapshot geyser = ref layer.Cell(x2 + l, num, true);
                    geyser.HasTile = true;
                    geyser.TileType = 443;
                    geyser.FrameX = (short)(18 * l + 36 * num2);
                    geyser.FrameY = 0;
                }
                return true;
            }
        }
        // 类型2写入后仍走失败重试，影响后续候选及随机流。
        if (layer._settings.NoTraps)
        {
            layer._lateSolid[138] = true;
        }
        return false;
    }

    private static bool PlaceSandTrap(PassLayer layer, int i, int j)
    {
        Random random = layer.FeatureRandom((i, j, SaltType + 1));
        int num = 6;
        int num2 = 4;
        int num3 = 25;
        int k = j;
        int searchBottom = Math.Min(layer._settings.Height - 200, j + SearchDepth);
        while (!layer.Cell(i, k).HasTile && k < searchBottom) k++;
        if ((k == searchBottom)) return false;
        ref readonly TileSnapshot floor = ref layer.Cell(i, k);
        if (!layer.LateSolid(floor.TileType) || floor.HalfBlock || floor.Slope is 1 or 2 ||
            floor.TileType is not (53 or 397 or 396) || floor.WallType is not (216 or 187))
        {
            return false;
        }
        k--;
        int num4 = -1;
        int num5 = random.Next(6, 12);
        int num6 = random.Next(6, 14);
        // 右边界包含，底边界不包含。按块切列，命中时不请求后续块。
        for (int col = i - num3; col <= i + num3; col++)
        {
            int row = k - num3;
            while (row < k + num3)
            {
                ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(col, row, k + num3 - row);
                foreach (ref readonly TileSnapshot tile in column)
                {
                    if (tile.WireRed || layer._lateInput.BasicChest[tile.TileType] || layer._lateInput.Paintings[tile.TileType] ||
                        tile.TileType is 10 or 19 or 15 or 219)
                        return false;
                }
                row += column.Length;
            }
        }
        for (int n = i - 2; n <= i + 2; n++)
        {
            for (int num7 = k + 1; num7 <= k + 3; num7++)
            {
                if (!layer.Cell(n, num7).HasTile || !layer.LateSolid(layer.Cell(n, num7).TileType))
                {
                    return false;
                }
            }
        }
        if (layer.Cell(i, k + 1).TileType == 162)
        {
            return false;
        }
        for (int num8 = k; num8 > k - 30; num8--)
        {
            if (layer.Cell(i, num8).HasTile)
            {
                if (layer.Cell(i, num8).TileType == 396)
                {
                    num4 = num8;
                    break;
                }
                return false;
            }
        }
        if (num4 <= -1)
        {
            return false;
        }
        if (k - num4 < num6 + num2)
        {
            return false;
        }
        int num9 = 0;
        int y = (k + num4) / 2;
        for (int num10 = i - num5; num10 <= i + num5; num10++)
        {
            if (layer.Cell(num10, y).HasTile && layer.LateSolid(layer.Cell(num10, y).TileType))
            {
                return false;
            }
            for (int num11 = num4 - num6; num11 <= num4; num11++)
            {
                if (layer.Cell(num10, num11).HasTile)
                {
                    if (layer._settings.StructureRules.IsOre(layer.Cell(num10, num11).TileType) || layer.Cell(num10, num11).TileType == 404)
                    {
                        return false;
                    }
                    if (layer.LateSolid(layer.Cell(num10, num11).TileType))
                    {
                        num9++;
                    }
                }
            }
        }
        double num12 = (double)((num5 * 2 + 1) * (num6 + 1)) * 0.75;
        if ((double)num9 < num12)
        {
            return false;
        }
        for (int num13 = i - num5 - 1; num13 <= i + num5 + 1; num13++)
        {
            for (int num14 = num4 - num6; num14 <= num4; num14++)
            {
                bool flag = false;
                if (layer.Cell(num13, num14).HasTile && layer.LateSolid(layer.Cell(num13, num14).TileType))
                {
                    flag = true;
                }
                if (num14 == num4)
                {
                    layer.Cell(num13, num14, true).Slope = 0;
                    layer.Cell(num13, num14, true).HalfBlock = false;
                    if (!flag)
                    {
                        layer.Cell(num13, num14, true).HasTile = true;
                        layer.Cell(num13, num14, true).TileType = 396;
                    }
                }
                else if (num14 == num4 - num6)
                {
                    layer.ClearTrapTile(num13, num14);
                    layer.Cell(num13, num14, true).HasTile = true;
                    if (flag && layer.Cell(num13, num14 - 1).HasTile && layer.LateSolid(layer.Cell(num13, num14 - 1).TileType))
                    {
                        layer.Cell(num13, num14, true).TileType = 397;
                    }
                    else
                    {
                        layer.Cell(num13, num14, true).TileType = 396;
                    }
                }
                else if (num13 == i - num5 - 1 || num13 == i + num5 + 1)
                {
                    if (!flag)
                    {
                        layer.ClearTrapTile(num13, num14);
                        layer.Cell(num13, num14, true).HasTile = true;
                        layer.Cell(num13, num14, true).TileType = 396;
                    }
                    else
                    {
                        layer.Cell(num13, num14, true).Slope = 0;
                        layer.Cell(num13, num14, true).HalfBlock = false;
                    }
                }
                else
                {
                    layer.ClearTrapTile(num13, num14);
                    layer.Cell(num13, num14, true).HasTile = true;
                    layer.Cell(num13, num14, true).TileType = 53;
                }
            }
        }
        for (int num15 = (int)((double)num4 - (double)num6 * 0.666); (double)num15 <= (double)num4 - (double)num6 * 0.333; num15++)
        {
            if ((double)num15 < (double)num4 - (double)num6 * 0.4)
            {
                if (layer.Cell(i - num5 - 2, num15).Slope is 3 or 4)
                {
                    layer.Cell(i - num5 - 2, num15, true).Slope = 0;
                }
            }
            else if ((double)num15 > (double)num4 - (double)num6 * 0.6)
            {
                if (layer.Cell(i - num5 - 2, num15).Slope is 1 or 2)
                {
                    layer.Cell(i - num5 - 2, num15, true).Slope = 0;
                }
                layer.Cell(i - num5 - 2, num15, true).HalfBlock = false;
            }
            else
            {
                layer.Cell(i - num5 - 2, num15, true).HalfBlock = false;
                layer.Cell(i - num5 - 2, num15, true).Slope = 0;
            }
            if (!layer.Cell(i - num5 - 2, num15).HasTile || !layer.LateSolid(layer.Cell(i - num5 - 2, num15).TileType))
            {
                layer.Cell(i - num5 - 2, num15, true).HasTile = true;
                layer.Cell(i - num5 - 2, num15, true).TileType = 396;
            }
            if (!layer.Cell(i + num5 + 2, num15).HasTile || !layer.LateSolid(layer.Cell(i + num5 + 2, num15).TileType))
            {
                layer.Cell(i + num5 + 2, num15, true).HasTile = true;
                layer.Cell(i + num5 + 2, num15, true).TileType = 396;
            }
        }
        for (int num16 = num4 - num6; num16 <= num4; num16++)
        {
            layer.Cell(i - num5 - 2, num16, true).Slope = 0;
            layer.Cell(i - num5 - 2, num16, true).HalfBlock = false;
            layer.Cell(i - num5 - 1, num16, true).Slope = 0;
            layer.Cell(i - num5 - 1, num16, true).HalfBlock = false;
            layer.Cell(i - num5 + 1, num16, true).Slope = 0;
            layer.Cell(i - num5 + 1, num16, true).HalfBlock = false;
            layer.Cell(i - num5 + 2, num16, true).Slope = 0;
            layer.Cell(i - num5 + 2, num16, true).HalfBlock = false;
        }
        for (int num17 = i - num5 - 1; num17 < i + num5 + 1; num17++)
        {
            int y2 = k - num6 - 1;
            if (layer.Cell(num17, y2).Slope is 3 or 4)
            {
                layer.Cell(num17, y2, true).Slope = 0;
            }
            layer.Cell(num17, y2, true).HalfBlock = false;
        }
        layer.KillTrapTile(i - 2, k);
        layer.KillTrapTile(i - 1, k);
        layer.KillTrapTile(i + 1, k);
        layer.KillTrapTile(i + 2, k);
        layer.PlaceTrapObject(i,k,135,7);
        for (int num18 = i - num5; num18 <= i + num5; num18++)
        {
            int num19 = k;
            if ((double)num18 < (double)i - (double)num5 * 0.8 || (double)num18 > (double)i + (double)num5 * 0.8)
            {
                num19 = k - 3;
            }
            else if ((double)num18 < (double)i - (double)num5 * 0.6 || (double)num18 > (double)i + (double)num5 * 0.6)
            {
                num19 = k - 2;
            }
            else if ((double)num18 < (double)i - (double)num5 * 0.4 || (double)num18 > (double)i + (double)num5 * 0.4)
            {
                num19 = k - 1;
            }
            for (int num20 = num4; num20 <= k; num20++)
            {
                if (num18 == i && num20 <= k)
                {
                    layer.Cell(i, num20,true).WireRed = true;
                }
                if (layer.Cell(num18, num20).HasTile && layer.LateSolid(layer.Cell(num18, num20).TileType))
                {
                    if (num20 < num4 + num - 4)
                    {
                        layer.Cell(num18, num20,true).Actuator = true;
                        layer.Cell(num18, num20,true).WireRed = true;
                    }
                    else if (num20 < num19)
                    {
                        layer.KillTrapTile(num18, num20);
                    }
                }
            }
        }
        return true;
    }
}
