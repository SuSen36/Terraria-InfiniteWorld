using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;

/// <summary>在终层执行收尾规则，保留初窗发布所需的两条随机流抽数。</summary>
public sealed class FinalCleanupPass : ChunkGenPass
{
    // 母本每项重置两条流。记录最后一项的原始抽数，初窗发布时即可还原独立的引擎状态。
    internal sealed class FinalGenerationRandom(int seed) : Random(seed)
    {
        internal long Samples { get; private set; }
        internal int MainSamples;

        public override int Next()
        {
            int value = base.Next();
            Samples++;
            return value;
        }

        public override int Next(int maxValue)
        {
            int value = base.Next(maxValue);
            Samples++;
            return value;
        }

        public override int Next(int minValue, int maxValue)
        {
            int value = base.Next(minValue, maxValue);
            Samples += (long)maxValue - minValue > int.MaxValue ? 2 : 1;
            return value;
        }

        public override double NextDouble()
        {
            double value = base.NextDouble();
            Samples++;
            return value;
        }

        public override void NextBytes(byte[] buffer)
        {
            base.NextBytes(buffer);
            Samples += buffer.Length;
        }
    }

    private readonly int _regionalVersion;

    public FinalCleanupPass() : this(0)
    {
    }

    internal FinalCleanupPass(int regionalVersion)
        : base("Final Cleanup", 0.2f,
            category: PassCategory.CleanupAndFraming,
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
            RegionalTerrain region = layer.Region;
            layer.PrepareCoastalFraming();
            FinalPassIndex index = region.LateIndex.Final!;
            FillFinalWallHoles(layer, index);
            for (int x = 0; x < layer._settings.Width; x++)
            foreach (int y in index.Rows(FinalMask.Cleanup, x, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(x);
                TileSnapshot tile = layer.Cell(x, y);
                if (y + 1 < layer._settings.Height && tile.HasTile && tile.TileType is (53 or 112 or 234 or 224 or 123) && !layer.CoastalSolid(x, y + 1))
                {
                    int end = SettleFinalSand(layer, x, y);
                    for (int row = y + 1; row <= end; row++) index.Observe(x, row, layer.Cell(x, row));
                    if (y > 0 && layer.Cell(x, y - 1).TileType == 323) layer.FrameDecorationTile(x, y - 1);
                }
                if (tile.WallType is 187 or 216 && tile.LiquidAmount > 0 && !layer._settings.Remix)
                {
                    ref TileSnapshot liquid = ref layer.Cell(x, y, true);
                    liquid.LiquidAmount = 255;
                    liquid.LiquidType = (ushort)LiquidID.Lava;
                }
                ushort type = layer.Cell(x, y).TileType;
                if (type is 485 or 187 or 165 or 28 or 10 or 11 or 26 or 323 or 5 or 72 or >= 583 and <= 589 or 596 or 616 or 634)
                {
                    layer.FrameDecorationTile(x, y);
                    if (layer.Cell(x, y).HasTile && layer.InsideDecorationRegion(x, y, 6))
                    {
                        if (type == 11) FrameFinalOpenDoor(layer, x, y);
                        if (type is 187 or 28 or 10) layer.FramePileObject(x, y);
                        if (type is >= 583 and <= 589 or 634) layer.FrameFinalTree(x, y, type);
                    }
                }
                if (layer.Cell(x, y).TileType == 137)
                {
                    layer.Cell(x, y, true).Slope = 0;
                    layer.Cell(x, y, true).HalfBlock = false;
                }
                tile = layer.Cell(x, y);
                if (tile.HasTile && layer._settings.StructureRules.IsBoulder(tile.TileType))
                {
                    int bx = x - tile.FrameX / 18, by = y - tile.FrameY / 18;
                    if (bx >= 0 && bx + 1 < layer._settings.Width && by > 0 && by + 1 < layer._settings.Height)
                    {
                        bool altar = false;
                        for (int col = bx; col <= bx + 1; col++)
                        {
                            if (layer.Cell(col, by - 1).HasTile && layer.Cell(col, by - 1).TileType == 26) { altar = true; break; }
                            for (int row = by; row <= by + 1; row++) SetPart(col, row, tile.TileType, (short)((col - bx) * 18), (short)((row - by) * 18));
                        }
                        if (altar)
                            for (int col = bx; col <= bx + 1; col++)
                            for (int row = by; row <= by + 1; row++) SetPart(col, row, (ushort)(tile.TileType == 484 ? 397 : 0), 0, 0);
                    }
                }
                if (layer.Cell(x, y).TileType == 323 && layer.Cell(x, y).LiquidAmount != 0) layer.KillDecorationTile(x, y);
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(x, y).WallType))
                {
                    if (layer.Cell(x, y).LiquidType == LiquidID.Lava) layer.Cell(x, y, true).LiquidType = (ushort)LiquidID.Water;
                    if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType == 56)
                    {
                        layer.KillDecorationTile(x, y);
                        layer.Cell(x, y, true).LiquidType = (ushort)LiquidID.Water;
                        layer.Cell(x, y, true).LiquidAmount = 255;
                    }
                }
                if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType == 314)
                    for (int row = y; row >= Math.Max(0, y - 14); row--)
                    {
                        ref TileSnapshot track = ref layer.Cell(x, row, true);
                        track.LiquidAmount = 0;
                    }
                if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType == 332 && y + 1 < layer._settings.Height && !layer.Cell(x, y + 1).HasTile)
                {
                    ref TileSnapshot below = ref layer.Cell(x, y + 1, true);
                    below = new TileSnapshot { HasTile = true, TileType = 332 };
                    index.Observe(x, y + 1, below);
                }
                if (x > BeachDistance && x < layer._settings.Width - BeachDistance && y < layer._region._worldSurface && layer.Cell(x, y).LiquidAmount is > 0 and < 255)
                {
                    TileSnapshot west = layer.Cell(x - 1, y), east = layer.Cell(x + 1, y), below = layer.Cell(x, y + 1);
                    IReadOnlyList<bool> clouds = layer._settings.DecorationRules.Clouds;
                    // 正式模式不再有母本的第二轮结算，不能抽掉同一液柱的承托格。
                    bool supportsLiquid = (y > 0) && layer.Cell(x, y - 1).LiquidAmount != 0;
                    if (!supportsLiquid && west.LiquidAmount < 255 && east.LiquidAmount < 255 && below.LiquidAmount < 255 && !clouds[west.TileType] && !clouds[east.TileType] && !clouds[below.TileType])
                    {
                        layer.Cell(x, y, true).LiquidAmount = 0;
                    }
                }
            }
            int required = layer._settings.Width <= 4200 ? 3 : layer._settings.Width <= 6400 ? 6 : 9;
            if (layer._settings.Anniversary) required *= 5;
            for (int attempt = 1; attempt < 3000 && required > 0; attempt++)
            {
                int x = layer._random.Next(50, layer._settings.Width - 50), y = layer._random.Next(50, layer._settings.Height - 200);
                // 先消耗候选坐标。只有早期各层都已排除实体的天空页可以跳过，不能用未完成的末层索引判空。
                layer.SelectEventColumn(x);
                if (layer.SkipOpenSky(x, y) != y) continue;
                TileSnapshot tile = layer.Cell(x, y);
                if (!tile.HasTile || !(tile.TileType is 0 or 668 || layer._settings.NotTheBees && tile.TileType == 59)) continue;
                ref TileSnapshot dirtiest = ref layer.Cell(x, y, true);
                dirtiest.Slope = 0;
                dirtiest.HalfBlock = dirtiest.Inactive = false;
                dirtiest.TileType = 668;
                required--;
            }
            if (layer._settings.NoTraps || layer._settings.Anniversary || layer._settings.Drunk || layer._settings.NotTheBees || layer._settings.Good || layer._settings.Remix) RefreshFinalIndex(layer);
            if (layer._settings.NoTraps) { FinishNoTraps(layer); RefreshFinalIndex(layer); }
            if (layer._settings.Anniversary) { FinishTenthAnniversaryWorld(layer); RefreshFinalIndex(layer); }
            if (layer._settings.Drunk) { FinishDrunkGen(layer); RefreshFinalIndex(layer); }
            if (layer._settings.NotTheBees)
            {
                layer.ApplyBeeMaterials();
                RefreshFinalIndex(layer);
                FinishNotTheBees(layer);
                RefreshFinalIndex(layer);
            }
            if (layer._settings.Good) { FinishGetGoodWorld(layer); RefreshFinalIndex(layer); }
            if (layer._settings.Remix) { FinishRemixWorld(layer); RefreshFinalIndex(layer); }
            CleanFinalShimmer(layer);

            void SetPart(int x, int y, ushort type, short frameX, short frameY)
            {
                ref TileSnapshot part = ref layer.Cell(x, y, true);
                part.HasTile = true;
                part.Slope = 0;
                part.HalfBlock = false;
                part.TileType = type;
                part.FrameX = frameX;
                part.FrameY = frameY;
                index.Observe(x, y, part);
            }
            // 微光树是最后一个消费者，发布终层改动时不再回填候选。
            region._latePassIndex = null;
            layer.BindEvents();
        })?.ProjectStructures(ctx);
    }

    private static void FinishNotTheBees(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        if (!layer._settings.NotTheBees)
        {
            return;
        }
        int num = FinalCloudBottom(layer);
        for (int k = 25; k < layer._settings.Width - 25; k++)
        {
            layer.SelectEventColumn(k);
            for (int l = 25; l < layer._settings.Height - 25; l++)
            {
                bool candidate = index.Has(FinalMask.Special, k, l);
                bool wet = index.Has(FinalMask.AnyLiquid, k, l);
                if (!candidate && !wet)
                {
                    layer._random.Next(-2, 3);
                    _ = l > layer._region._rockLayer + 20.0 + layer._random.Next(-2, 3) && l <= layer._region._holeLavaLine - 18 - layer._random.Next(-2, 3) &&
                        (k < BeachDistance + 180 - layer._random.Next(-2, 3) || k > layer._settings.Width - BeachDistance - 180 + layer._random.Next(-2, 3));
                    if (l > num && layer._random.Next(layer._settings.Good ? 150 : 25) == 0) PlaceFinalLarva(layer, k, l);
                    continue;
                }
                if (layer.Cell(k, l).TileType == 571)
                {
                    layer.FrameDecorationTile(k, l);
                }
                int num2 = 20;
                if (layer._settings.Remix)
                {
                    num2 = 10;
                }
                if (layer.Cell(k, l).TileType == 25 || (layer._settings.Remix && layer.Cell(k, l).TileType == 23 && (double)l < layer._region._worldSurface))
                {
                    for (int m = k - num2; m <= k + num2; m++)
                    {
                        for (int n = l - num2; n <= l + num2; n++)
                        {
                            if (layer.Cell(m, n).TileType == 60)
                            {
                                if (layer.Cell(m, n + 1).TileType == 444)
                                {
                                    layer.KillDecorationTile(m, n + 1);
                                }
                                layer.Cell(m, n, true).TileType = 661;
                                if (layer.Cell(m, n - 1).TileType == 61 || layer.Cell(m, n - 1).TileType == 74)
                                {
                                    layer.Cell(m, n - 1, true).HasTile = false;
                                    layer.PlaceGroundPlant((m, n - 1), 24);
                                }
                            }
                            else if (layer.Cell(m, n - 1).TileType == 233 || layer.Cell(m, n - 1).TileType == 82)
                            {
                                layer.KillDecorationTile(m, n - 1);
                            }
                        }
                    }
                }
                else if (layer.Cell(k, l).TileType == 203 || (layer._settings.Remix && layer.Cell(k, l).TileType == 199 && (double)l < layer._region._worldSurface))
                {
                    for (int num3 = k - num2; num3 <= k + num2; num3++)
                    {
                        for (int num4 = l - num2; num4 <= l + num2; num4++)
                        {
                            if (layer.Cell(num3, num4).TileType == 60)
                            {
                                if (layer.Cell(num3, num4 + 1).TileType == 444)
                                {
                                    layer.KillDecorationTile(num3, num4 + 1);
                                }
                                layer.Cell(num3, num4, true).TileType = 662;
                                if (layer.Cell(num3, num4 - 1).TileType == 61 || layer.Cell(num3, num4 - 1).TileType == 74)
                                {
                                    layer.Cell(num3, num4 - 1, true).HasTile = false;
                                    layer.PlaceGroundPlant((num3, num4 - 1), 201);
                                }
                                else if (layer.Cell(num3, num4 - 1).TileType == 233 || layer.Cell(num3, num4 - 1).TileType == 82)
                                {
                                    layer.KillDecorationTile(num3, num4 - 1);
                                }
                            }
                        }
                    }
                }
                if (layer.Cell(k, l).TileType == 382 || layer.Cell(k, l).TileType == 52)
                {
                    layer.Cell(k, l, true).TileType = 62;
                }
                if (l > layer._region._holeLavaLine + layer._random.Next(-2, 3) + 2)
                {
                    if (!layer._settings.Remix)
                    {
                        layer.SpreadGrass(k, l, 59, 70);
                    }
                }
                else
                {
                    layer.SpreadGrass(k, l, 59, 60);
                }
                if ((double)l > layer._region._rockLayer + 20.0 + (double)layer._random.Next(-2, 3) && l <= layer._region._holeLavaLine + 2 - 20 - layer._random.Next(-2, 3) && (k < BeachDistance + 200 - 20 - layer._random.Next(-2, 3) || k > layer._settings.Width - BeachDistance - 200 + 20 + layer._random.Next(-2, 3)))
                {
                    if (layer.Cell(k, l).LiquidAmount > 0)
                    {
                        if (layer.Cell(k, l).LiquidType is (ushort)LiquidID.Honey or (ushort)LiquidID.Lava) layer.Cell(k, l, true).LiquidType = (ushort)LiquidID.Water;
                    }
                    if (layer.Cell(k, l).TileType == 59)
                    {
                        bool flag = false;
                        for (int num5 = k - 1; num5 <= k + 1; num5++)
                        {
                            for (int num6 = l - 1; num6 <= l + 1; num6++)
                            {
                                if (layer.Cell(num5, num6).TileType == 60)
                                {
                                    flag = true;
                                }
                            }
                        }
                        if (!flag)
                        {
                            if ((double)l < (layer._region._rockLayer + (double)layer._region._holeLavaLine) / 2.0)
                            {
                                layer.Cell(k, l, true).TileType = 161;
                            }
                            else
                            {
                                layer.Cell(k, l, true).TileType = 147;
                            }
                        }
                    }
                }
                if (!layer._settings.Remix)
                {
                    if ((layer.Cell(k, l).TileType == 7 || layer.Cell(k, l).TileType == 166 || layer.Cell(k, l).TileType == 6 || layer.Cell(k, l).TileType == 167) && (double)l > ((double)layer._region._holeLavaLine + layer._region._rockLayer * 2.0) / 3.0 + (double)layer._random.Next(-2, 3) + 2.0)
                    {
                        layer.Cell(k, l, true).TileType = 0;
                    }
                }
                else if (!layer._settings.Remix && (layer.Cell(k, l).TileType == 123 || layer.Cell(k, l).TileType == 40) && (double)l > ((double)layer._region._holeLavaLine + layer._region._rockLayer) / 2.0 + (double)layer._random.Next(-2, 3) + 2.0)
                {
                    layer.Cell(k, l, true).TileType = 1;
                }
                if (l <= num || (layer.Cell(k, l).LiquidAmount != 0 && (layer.Cell(k, l).LiquidType is (ushort)LiquidID.Lava or (ushort)LiquidID.Shimmer)))
                {
                    continue;
                }
                if (layer._settings.Good)
                {
                    if (layer._random.Next(150) == 0)
                    {
                        PlaceFinalLarva(layer, k, l);
                    }
                }
                else if (layer._random.Next(25) == 0)
                {
                    PlaceFinalLarva(layer, k, l);
                }
            }
        }
        RefreshFinalIndex(layer);
        for (int num7 = 20; num7 < num; num7++)
        {
            for (int num8 = 20; num8 <= layer._settings.Width - 20; num8++)
            {
                if (!index.Has(FinalMask.Special, num8, num7) && !index.Has(FinalMask.AnyLiquid, num8, num7) &&
                    !(layer._settings.Remix && index.Has(FinalMask.Active, num8, num7))) continue;
                layer.SelectEventColumn(num8);
                if (layer.Cell(num8, num7).LiquidType == LiquidID.Honey) layer.Cell(num8, num7, true).LiquidType = (ushort)LiquidID.Water;
                if (layer.Cell(num8, num7).TileType == 375)
                {
                    layer.Cell(num8, num7, true).TileType = 373;
                }
                if (!layer._settings.Remix)
                {
                    if (layer.Cell(num8, num7).TileType == 60)
                    {
                        layer.Cell(num8, num7, true).TileType = 2;
                        if (layer._random.Next(2) == 0)
                        {
                            layer.GrowTreeWithSettings(num8, num7, 616);
                        }
                        else
                        {
                            layer.GrowTreeWithSettings(num8, num7, 596);
                        }
                        if (!layer.Cell(num8, num7 - 1).HasTile)
                        {
                            layer.PlaceGroundPlant((num8, num7 - 1), 3);
                        }
                    }
                    if (layer.Cell(num8, num7).TileType == 59)
                    {
                        layer.Cell(num8, num7, true).TileType = 0;
                    }
                }
                else
                {
                    layer.GrowTree(num8, num7);
                }
            }
        }
    }

    private static void PlaceFinalLarva(PassLayer layer, int x, int y)
    {
        if (!layer.PreparePlantPlacement((x, y), 231)) return;
        bool fits = true;
        for (int col = x - 1; col <= x + 1; col++)
        {
            for (int row = y - 2; row <= y; row++) fits &= !layer.Cell(col, row).HasTile;
            fits &= layer.LateSupport(col, y + 1);
        }
        if (fits)
            for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 2; row <= y; row++)
            {
                ref TileSnapshot part = ref layer.Cell(col, row, true);
                part.HasTile = true;
                part.TileType = 231;
                part.FrameX = (short)((col - x + 1) * 18);
                part.FrameY = (short)((row - y + 2) * 18);
            }
        layer.FrameDecorationSquare(x, y);
        if (layer.Cell(x, y).HasTile) layer.FrameDecorationSquare(x, y);
    }

    private static void ChangeFinalChestItems(PassLayer layer, int variant)
    {
        List<Point> order = new();
        Dictionary<Point, byte[][]> contents = new();
        foreach (PassLayer stage in layer._region.PublishedLayers)
        {
            if (stage == layer) break;
            if (stage.ExistingChestData is not { } chests) continue;
            foreach ((int x, int y, byte[][] items) in chests.StructureChestOrder)
            {
                Point p = new(x, y);
                if (contents.TryAdd(p, items)) order.Add(p);
            }
            foreach (List<(int X, int Y, byte[][] Items)> entries in chests.StructureChests.Values)
                foreach ((int x, int y, byte[][] items) in entries) contents[new Point(x, y)] = items;
        }
        foreach (Point p in order)
        {
            ChunkCoord owner = layer._geometry.GetChunkCoord(p.X, p.Y);
            if (!layer.ChestData.StructureChests.TryGetValue(owner, out List<(int X, int Y, byte[][] Items)>? entries)) entries = new();
            int slot = entries.FindIndex(item => item.X == p.X && item.Y == p.Y);
            byte[][] original = slot >= 0 ? entries[slot].Items : contents[p];
            byte[][]? updated = null;
            switch (variant)
            {
                case 0: AddItem(20, 5346); break;
                case 1:
                    IFinalChestPrefixes adapter = (IFinalChestPrefixes)layer._settings.StructureRules;
                    for (int i = 0; i < original.Length; i++)
                    {
                        if (original[i].Length == 0) continue;
                        byte[] improved = adapter.ImproveWorldgenPrefixes(original[i], layer._random);
                        if (original[i].AsSpan().SequenceEqual(improved)) continue;
                        updated ??= (byte[][])original.Clone();
                        updated[i] = improved;
                    }
                    break;
                case 2: AddItem(15, 5001); AddItem(30, 678); break;
                case 3: AddItem(10, 678); break;
            }
            if (updated == null) continue;
            layer.ChestData.StructureChests[owner] = entries;
            if (slot >= 0) entries[slot] = (p.X, p.Y, updated);
            else entries.Add((p.X, p.Y, updated));
            layer.Micro.MicroUpdatedChests.Add(p);

            void AddItem(int chance, int type)
            {
                if (layer._random.Next(chance) != 0 || original.Length <= 1 || original[1].Length == 0) return;
                byte[][] slots = updated ?? original;
                int empty = Array.FindIndex(slots, 1, item => item.Length == 0);
                if (empty < 0) return;
                IRegionalChestInventory addition = layer._settings.StructureRules.CreateChestInventory(layer._random);
                addition[empty] = new RegionalChestItem(type);
                updated ??= (byte[][])original.Clone();
                updated[empty] = addition.CaptureItems()[empty];
            }
        }
    }

    private static void FillFinalWallHoles(PassLayer layer, FinalPassIndex index)
    {
        Queue<Point> pending = new();
        HashSet<Point> queued = new();
        HashSet<Point> visited = new();
        Dictionary<ushort, int> border = new();
        for (int column = 0; column < layer._settings.Width; column++)
        {
            int x = Math.Clamp(column, 2, layer._settings.Width - 3);
            foreach (int above in index.Rows(FinalMask.Wall, x, 2, layer._region._worldSurface - 1))
            {
                layer.SelectEventColumn(x);
                int y = above + 1;
                if (index.Has(FinalMask.Wall, x, y)) continue;
                pending.Clear();
                queued.Clear();
                visited.Clear();
                border.Clear();
                Point start = new(x, y);
                queued.Add(start);
                pending.Enqueue(start);
                while (visited.Count < 150 && pending.TryDequeue(out Point pos))
                {
                    if (!layer.InsideDecorationRegion(pos.X, pos.Y, 1) || !visited.Add(pos)) continue;
                    if (index.Has(FinalMask.Wall, pos.X, pos.Y))
                    {
                        ushort wall = layer.Cell(pos.X, pos.Y).WallType;
                        border[wall] = border.GetValueOrDefault(wall) + 1;
                        continue;
                    }
                    if (index.Has(FinalMask.Active, pos.X, pos.Y) && index.Has(FinalMask.Active, pos.X - 1, pos.Y) &&
                        index.Has(FinalMask.Active, pos.X + 1, pos.Y) && index.Has(FinalMask.Active, pos.X, pos.Y - 1) &&
                        index.Has(FinalMask.Active, pos.X, pos.Y + 1)) continue;
                    Enqueue(pos.X - 1, pos.Y);
                    Enqueue(pos.X + 1, pos.Y);
                    Enqueue(pos.X, pos.Y - 1);
                    Enqueue(pos.X, pos.Y + 1);
                }
                if (pending.Count != 0 || visited.Count == 1) continue;
                ushort fill = 2;
                int maximum = -1;
                foreach ((ushort wall, int count) in border)
                    if (count > maximum) { maximum = count; fill = wall; }
                foreach (Point pos in visited)
                {
                    if (index.Has(FinalMask.Wall, pos.X, pos.Y)) continue;
                    ref TileSnapshot tile = ref layer.Cell(pos.X, pos.Y, true);
                    tile.WallType = fill;
                    index.Observe(pos.X, pos.Y, tile);
                }
            }
        }
        void Enqueue(int x, int y)
        {
            Point pos = new(x, y);
            if (queued.Add(pos)) pending.Enqueue(pos);
        }
    }

    private static void FrameFinalOpenDoor(PassLayer layer, int x, int y)
    {
        TileSnapshot door = layer.Cell(x, y);
        int frame = door.FrameX % 72;
        int hinge = x + (frame == 18 ? -1 : frame == 36 ? 1 : 0);
        int left = frame is 36 or 54 ? hinge - 1 : hinge;
        int top = y - door.FrameY % 54 / 18;
        bool intact = layer.CoastalSolid(hinge, top - 1) && layer.CoastalSolid(hinge, top + 3);
        for (int col = left; intact && col < left + 2; col++)
            for (int row = top; row < top + 3; row++) intact &= layer.Cell(col, row).HasTile && layer.Cell(col, row).TileType == 11;
        if (!intact)
            for (int col = left; col < left + 2; col++)
                for (int row = top; row < top + 3; row++) layer.KillCoastalDecoration(col, row);
    }

    private static int SettleFinalSand(PassLayer layer, int x, int y)
    {
        ushort type = layer.Cell(x, y).TileType;
        ushort support = type switch { 53 => 397, 112 => 398, 234 => 399, 224 => 147, 123 => 1, _ => throw new InvalidOperationException() };
        int end = y + 1;
        TileSnapshot below = layer.Cell(x, end);
        if (y < layer._region._worldSurface + 10 && !below.HasTile && below.WallType != 191 && !layer.OceanDepths(x, y))
        {
            int count = 10;
            for (int row = end; row < Math.Min(end + 10, layer._settings.Height); row++)
            {
                TileSnapshot candidate = layer.Cell(x, row);
                if (candidate.HasTile && candidate.TileType == 314) { count = 0; break; }
            }
            while (!layer.Cell(x, end).HasTile && count > 0 && end < layer._settings.Height - 50)
            {
                ref TileSnapshot above = ref layer.Cell(x, end - 1, true);
                above.Slope = 0;
                above.HalfBlock = false;
                ref TileSnapshot fill = ref layer.Cell(x, end, true);
                fill.TileType = type;
                fill.HasTile = true;
                fill.Slope = 0;
                fill.HalfBlock = false;
                end++;
                count--;
            }
            TileSnapshot last = layer.Cell(x, end);
            if (count == 0 && !last.HasTile)
            {
                ref TileSnapshot foundation = ref layer.Cell(x, end, true);
                foundation.TileType = support;
                foundation.HasTile = true;
            }
            else if (last.HasTile && layer.LateSolid(last.TileType) && !layer._settings.DecorationRules.SolidTops[last.TileType])
            {
                ref TileSnapshot foundation = ref layer.Cell(x, end, true);
                foundation.Slope = 0;
                foundation.HalfBlock = false;
            }
        }
        else if (layer.LateSolid(below.TileType) && !layer._settings.DecorationRules.SolidTops[below.TileType] && (below.Slope is 1 or 2 || below.HalfBlock))
        {
            ref TileSnapshot foundation = ref layer.Cell(x, end, true);
            foundation.Slope = 0;
            foundation.HalfBlock = false;
        }
        else layer.Cell(x, y, true).TileType = support;
        return end;
    }

    private static void FinishRemixWorld(PassLayer layer)
    {
        TerrainRegionSettings settings = layer._settings;
        bool drunkMirror = !settings.BothEvils && settings.Drunk;
        int midpoint = settings.Width / 2;

        // 保留每次转换的原有抽数，避免改变后续墙体、树木等随机结果。
        bool ConversionCrimson(int x, bool columnCrimson)
        {
            if (settings.Drunk || settings.BothEvils)
            {
                int boundary = midpoint + layer._random.Next(-2, 3);
                if (drunkMirror) columnCrimson = (x < boundary) == settings.CrimsonLeft;
            }
            return columnCrimson;
        }

        FinalPassIndex index = layer.Region.LateIndex.Final!;
        for (int x = 25; x < layer._settings.Width - 25; x++)
        {
            bool columnCrimson = settings.IsCrimsonAt(layer.PlantGlobalX(x));
            for (int y = 25; y < layer._settings.Height - 25; y++)
            {
                layer.SelectEventColumn(x);
                bool candidate = index.Has(FinalMask.Special, x, y);
                if (layer._settings.NotTheBees && y < layer._region._worldSurface && (candidate || index.Has(FinalMask.AnyLiquid, x, y)))
                {
                    TileSnapshot tile = layer.Cell(x, y);
                    if (tile.LiquidType == LiquidID.Honey)
                    {
                        tile.LiquidType = (ushort)LiquidID.Lava;
                        if (layer._settings.StructureRules.DiesInLiquid(tile)) layer.KillDecorationTile(x, y);
                        layer.Cell(x, y, true).LiquidType = (ushort)LiquidID.Lava;
                    }
                    if (layer.Cell(x, y).TileType == 375) layer.Cell(x, y, true).TileType = 374;
                    if (layer.Cell(x, y).TileType is 230 or 229 or 659 or 56) layer.KillDecorationTile(x, y);
                    if (layer.Cell(x, y).TileType is 82 or 83 or 84) layer.FrameDecorationTile(x, y);
                }
                if (y < layer._region._worldSurface + layer._random.Next(3))
                {
                    bool crimson = ConversionCrimson(x, columnCrimson);
                    for (int col = x - 1; col <= x + 1; col++)
                    for (int row = y - 1; row <= y + 1; row++) if (index.Has(FinalMask.Convertible, col, row)) layer.ConvertRemixMaterial(col, row, crimson);
                }
                bool clearWall = y < layer._region._worldSurface - layer._random.Next(19, 22);
                if (candidate)
                {
                    if (clearWall && layer.Cell(x, y).WallType is 178 or 180) layer.Cell(x, y, true).WallType = 0;
                    if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType == 56) layer.KillDecorationTile(x, y);
                    if (layer.Cell(x, y).TileType is 189 or 196 or 202)
                    {
                        bool crimson = ConversionCrimson(x, columnCrimson);
                        layer.Cell(x, y, true).TileType = (ushort)(crimson ? 195 : 474);
                    }
                    if (layer.Cell(x, y).WallType is 73 or 82)
                    {
                        bool crimson = ConversionCrimson(x, columnCrimson);
                        layer.Cell(x, y, true).WallType = (ushort)(crimson ? 77 : 233);
                    }
                }
                if (y > layer._region._rockLayer && y < layer._settings.Height - 350 && index.Has(FinalMask.Dirt, x, y) && layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType == 0 &&
                    (!layer.Cell(x - 1, y - 1).HasTile || !layer.CoastalSolid(x, y - 1) || !layer.Cell(x + 1, y - 1).HasTile || !layer.Cell(x - 1, y).HasTile ||
                    !layer.Cell(x + 1, y).HasTile || !layer.Cell(x - 1, y + 1).HasTile || !layer.Cell(x, y + 1).HasTile || !layer.Cell(x + 1, y + 1).HasTile)) layer.Cell(x, y, true).TileType = 2;
            }
        }
        QuickFinalWater(layer);
        int num = (int)((double)layer._settings.Width * 0.38);
        int num2 = (int)((double)layer._settings.Width * 0.62);
        int num3 = layer._settings.Height - 135;
        for (int k = num; k < num2 + 15; k++)
        {
            layer.SelectEventColumn(k);
            for (int l = layer._settings.Height - 200; l < num3 + 10; l++)
            {
                if (!index.Has(FinalMask.Special, k, l) && !index.Has(FinalMask.AnyLiquid, k, l)) continue;
                layer.Cell(k, l, true).LiquidAmount = 0;
                if (layer.Cell(k, l).TileType == 58)
                {
                    layer.Cell(k, l, true).TileType = 57;
                }
            }
        }
        RefreshFinalIndex(layer);
        layer._random.NextDouble();
        layer._random.NextDouble();
        for (int x = 1; x < layer._settings.Width - 1; x++)
        foreach (int y in index.Rows(FinalMask.Special, x, layer._region._worldSurface, layer._settings.Height - 300))
        {
            layer.SelectEventColumn(x);
            ushort type = layer.Cell(x, y).TileType;
            if (type == 2 && (layer._settings.Anniversary || layer._random.Next(7) == 0)) layer.GrowTreeWithSettings(x, y, (ushort)(layer._random.Next(2) == 0 ? 616 : 596));
            else if (type == 20 || layer._settings.StructureRules.SupportsTree(type)) layer.GrowTree(x, y);
        }
        for (int m = 0; m < layer._settings.Width; m++)
        {
            bool crimson = drunkMirror ? (settings.CrimsonLeft ? m < midpoint : m > midpoint) : settings.IsCrimsonAt(layer.PlantGlobalX(m));
            byte color = (byte)(crimson ? 13 : 22);
            foreach (int n in index.Rows(FinalMask.Special, m, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(m);
                if (layer.Cell(m, n).HasTile && ((layer.Cell(m, n).TileType is 41 or 43 or 44) || (layer.Cell(m, n).TileType is 481 or 482 or 483)))
                {
                    layer.Cell(m, n, true).TileColor = color;
                }
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(m, n).WallType))
                {
                    layer.Cell(m, n, true).WallColor = 25;
                    if (layer.Cell(m, n).TileType == 19 && layer.Cell(m, n).FrameY != 180)
                    {
                        layer.Cell(m, n, true).TileColor = color;
                    }
                }
                if (layer.Cell(m, n).HasTile)
                {
                    bool flag = false;
                    if (layer._settings.Anniversary)
                    {
                        if (layer.Cell(m, n).TileType == 191)
                        {
                            flag = true;
                        }
                        if (layer.Cell(m, n).HasTile && layer.Cell(m, n).TileType == 151)
                        {
                            layer.Cell(m, n, true).TileColor = color;
                        }
                    }
                    if (layer.Cell(m, n).TileType == 226)
                    {
                        flag = true;
                    }
                    if (layer.Cell(m, n).TileType == 137)
                    {
                        int num4 = layer.Cell(m, n).FrameY / 18;
                        if (num4 >= 1 && num4 <= 4)
                        {
                            flag = true;
                        }
                    }
                    if (flag)
                    {
                        layer.Cell(m, n, true).TileColor = color;
                    }
                }
                if (layer.Cell(m, n).WallType == 244)
                {
                    layer.Cell(m, n, true).WallColor = 25;
                }
                if (layer.Cell(m, n).WallType == 34)
                {
                    layer.Cell(m, n, true).WallColor = 25;
                }
                if (layer.Cell(m, n).WallType == 87)
                {
                    layer.Cell(m, n, true).WallColor = 25;
                    layer.Cell(m, n, true).TileColor = color;
                }
            }
        }
        // WorldGenerator每项用同一颗种子分别重置Main.rand和genRand。
        Random plantFrames = new(layer._region._regionSeed);
        double num5 = (double)layer._settings.Width / 4200.0;
        num5 *= (double)layer._random.Next(2, 5);
        for (int num6 = 0; (double)num6 < num5; num6++)
        {
            int num7 = layer._random.Next((int)((double)layer._settings.Width * 0.39), (int)((double)layer._settings.Width * 0.61));
            int num8 = layer._random.Next(10, 31);
            for (int num9 = num7 - num8; num9 <= num7 + num8; num9++)
            {
                foreach (int num10 in index.Rows(FinalMask.Special, num9, layer._settings.Height - 250, layer._settings.Height - 25))
                {
                    layer.SelectEventColumn(num9);
                    if (layer.Cell(num9, num10).TileType == 637)
                    {
                        layer.Cell(num9, num10, true).FrameX = (short)(18 * plantFrames.Next(6, 11));
                        if (layer.Random is FinalGenerationRandom exit) exit.MainSamples++;
                    }
                }
            }
        }
        if (layer._settings.NotTheBees)
        {
            for (int num11 = 3; num11 < layer._settings.Width - 3; num11++)
            {
                layer.SelectEventColumn(num11);
                bool flag2 = true;
                for (int num12 = 0; (double)num12 < layer._region._worldSurface; num12++)
                {
                    if (flag2 && !index.Has(FinalMask.Active, num11, num12) && !index.Has(FinalMask.Special, num11, num12)) continue;
                    if (flag2)
                    {
                        if (layer.Cell(num11, num12).WallType == 86)
                        {
                            layer.Cell(num11, num12, true).WallType = 0;
                        }
                        if (layer.Cell(num11, num12).HasTile)
                        {
                            flag2 = false;
                        }
                    }
                    else if (layer.Cell(num11, num12).WallType == 0 && layer.Cell(num11, num12 + 1).WallType == 0 && layer.Cell(num11, num12 + 2).WallType == 0 && layer.Cell(num11, num12 + 3).WallType == 0 && layer.Cell(num11, num12 + 4).WallType == 0 && layer.Cell(num11 - 1, num12).WallType == 0 && layer.Cell(num11 + 1, num12).WallType == 0 && layer.Cell(num11 - 2, num12).WallType == 0 && layer.Cell(num11 + 2, num12).WallType == 0 && !layer.Cell(num11, num12).HasTile && !layer.Cell(num11, num12 + 1).HasTile && !layer.Cell(num11, num12 + 2).HasTile && !layer.Cell(num11, num12 + 3).HasTile)
                    {
                        flag2 = true;
                    }
                }
            }
        }
        QuickFinalWater(layer);
        for (int num13 = 0; num13 < layer._settings.Width; num13++)
        {
            foreach (int num14 in index.Rows(FinalMask.Special, num13, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(num13);
                if (layer.Cell(num13, num14).TileType == 518)
                {
                    layer.CheckLilyPad(num13, num14);
                }
            }
        }
    }

    private static void QuickFinalWater(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        RefreshFinalIndex(layer);
        layer.LiquidSources._underworldWetRows = new ulong[layer._settings.Height][];
        for (int x = 0; x < layer._settings.Width; x++)
            foreach (int y in index.Rows(FinalMask.Water, x, 0, layer._settings.Height)) layer.MarkUnderworldLiquid(x, y);
        if (layer._settings.GeneratingWorld) layer.ClearSettleShimmerWater(layer._lateInput.Shimmer);
        layer.SettleUnderworldLiquid();
        if (layer._settings.GeneratingWorld) layer.ClearSettleShimmerWater(layer._lateInput.Shimmer);
        RefreshFinalIndex(layer);
    }

    private static void CleanFinalShimmer(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        Point center = layer._region.RequireLayer(ChunkGenerator.RegionalShimmerVersion).ShimmerCenter!.Value;
        int left = Math.Max(0, center.X - 150), right = Math.Min(layer._settings.Width - 1, center.X + 150);
        if (layer._settings.GeneratingWorld)
        {
            for (int x = left; x <= right; x++)
                foreach (int y in index.Rows(FinalMask.Water, x, Math.Max(0, center.Y - 150), Math.Min(layer._settings.Height, center.Y + 76)))
            {
                layer.SelectEventColumn(x);
                int dx = x - center.X, dy = y - center.Y;
                if (dx * dx + dy * dy < 150 * 150 && layer.Cell(x, y).LiquidType != LiquidID.Shimmer)
                {
                    layer.Cell(x, y, true).LiquidAmount = 0;
                }
            }
        }
        layer.SelectEventColumn(center.X);
        for (int y = center.Y - 120; y <= center.Y + 120; y++)
        for (int x = center.X - 120; x <= center.X + 120; x++)
        {
            int dx = Math.Abs(x - center.X), dy = Math.Abs(y - center.Y);
            if (dx * dx + dy * dy < 120 * 120 && layer.InsideDecorationRegion(x, y))
            {
                ushort type = layer.Cell(x, y).TileType;
                if (type is 22 or 204 || layer._settings.DecorationRules.ConvertibleMoss[type]) layer.Cell(x, y, true).TileType = 1;
                else if (type is 51 or 56 or 229 or 230 or 659 or 184) layer.Cell(x, y, true).HasTile = false;
            }
            double sx = dx * (1.0 + layer._random.NextDouble() * 0.02);
            double sy = dy * (y > center.Y ? 1.2 : 1.4) * (1.0 + layer._random.NextDouble() * 0.02);
            if (sx * sx + sy * sy < 90 * 90) PurifyShimmerTiles(layer, x, y);
        }
        byte amount = 127;
        int row = center.Y;
        while (row < layer._settings.Height && (layer.Cell(center.X, row).LiquidAmount <= amount || layer.Cell(center.X, row).LiquidType != LiquidID.Shimmer))
        {
            for (int direction = -1; direction <= 1; direction += 2)
            for (int x = center.X; (uint)x < layer._settings.Width; x += direction)
            {
                layer.SelectEventColumn(x);
                if (layer.Cell(x, row).HasTile) break;
                Fill(x);
            }
            layer.SelectEventColumn(center.X);
            amount = 255;
            row++;
            if (row < layer._settings.Height && layer.Cell(center.X, row).HasTile) break;
        }
        if (layer._settings.Anniversary)
        {
            for (int x = Math.Max(0, center.X - 170); x <= Math.Min(layer._settings.Width - 1, center.X + 170); x++)
            for (int y = center.Y + 40; y < layer._settings.Height - 430; y++)
            {
                layer.SelectEventColumn(x);
                if (layer.Cell(x, y).TileType is 373 or 374 or 375) layer.Cell(x, y, true).HasTile = false;
                if (layer.Cell(x, y).LiquidAmount > 0 && layer.Cell(x, y).LiquidType != LiquidID.Shimmer) FloodFinalShimmer(layer, x, y);
            }
        }
        RefreshFinalIndex(layer);
        for (int x = 10; x < layer._settings.Width - 10; x++)
            foreach (int y in index.Rows(FinalMask.ShimmerTree, x, 10, layer._settings.Height - 10))
            {
                layer.SelectEventColumn(x);
                if (layer.Cell(x, y).LiquidAmount > 0 && layer.Cell(x, y).LiquidType == LiquidID.Shimmer && layer.Cell(x, y).TileType == 5) layer.KillDecorationTile(x, y);
            }

        void Fill(int x)
        {
            layer.Cell(x, row, true).LiquidAmount = amount;
            layer.Cell(x, row, true).LiquidType = (ushort)LiquidID.Shimmer;
        }
    }

    private static void PurifyShimmerTiles(PassLayer layer, int x, int y)
    {
        for (int col = x - 3; col <= x + 3; col++)
        for (int row = y - 3; row <= y + 3; row++)
        {
            if (!layer.InsideDecorationRegion(col, row, 1) || Math.Abs(col - x) + Math.Abs(row - y) >= 6) continue;
            TileSnapshot part = layer.Cell(col, row);
            ushort wall = part.WallType switch
            {
                69 or 70 or 81 => (ushort)(row < layer._region._worldSurface ? layer._random.Next(10) == 0 ? 65 : 63 : 64),
                3 or 28 or 83 or 246 or 248 or 269 => 1, 262 => 61, 274 => 185,
                188 or 192 or 200 or 204 or 276 or 280 or 288 or 292 or 300 => 212,
                189 or 193 or 201 or 205 or 277 or 281 or 289 or 293 or 301 => 213,
                190 or 194 or 202 or 206 or 278 or 282 or 290 or 294 or 302 => 214,
                191 or 195 or 203 or 207 or 279 or 283 or 291 or 295 or 303 => 215,
                80 => (ushort)(row < layer._region._worldSurface + 4.0 + layer._random.Next(3) || row > (layer._settings.Height + layer._region._rockLayer) / 2.0 - 3 + layer._random.Next(3) ? 15 : 64),
                217 or 218 or 219 or 304 or 305 or 306 or 307 => 216,
                220 or 221 or 222 or 275 or 308 or 309 or 310 => 187,
                _ => part.WallType
            };
            if (wall != part.WallType)
            {
                layer.Cell(col, row, true).WallType = wall;
                layer.SquareWallFrame(col, row);
            }
            if (!part.HasTile) continue;
            ushort type = part.TileType switch
            {
                492 => 477, 661 or 662 or 70 => 60, 23 or 199 or 109 => 2,
                25 or 117 or 203 => 1, 112 or 116 or 234 => 53,
                398 or 402 or 399 => 397, 400 or 403 or 401 => 396, 163 or 164 or 200 => 161,
                _ => part.TileType
            };
            if (type != part.TileType)
            {
                TileSnapshot above = layer.Cell(col, row - 1);
                if (type is not (397 or 396) && above.HasTile && above.TileType is (5 or 72 or 323 or >= 583 and <= 589 or 596 or 616 or 634))
                {
                    bool allowed = above.TileType switch { 323 => type == 53, 72 => type == 70, >= 583 and <= 589 or 634 => false, _ => type is 2 or 60 or 477 };
                    if (!allowed) layer.KillDecorationTile(col, row - 1);
                }
                layer.Cell(col, row, true).TileType = type;
                layer.FrameDecorationSquare(col, row);
            }
            else if (type is 32 or 352) layer.KillDecorationTile(col, row);
        }
    }

    private static void FloodFinalShimmer(PassLayer layer, int x, int y)
    {
        const int limit = 3500;
        HashSet<Point> connected = new();
        Stack<Point> work = new();
        work.Push(new Point(x, y));
        bool bounded = true;
        while (bounded && connected.Count < limit && work.TryPop(out Point p))
        {
            if (p.X <= 1 || p.X >= layer._settings.Width - 1 || p.Y <= 1 || p.Y >= layer._settings.Height - 1) { bounded = false; break; }
            layer.SelectEventColumn(p.X);
            TileSnapshot tile = layer.Cell(p.X, p.Y);
            if (!(tile.HasTile && tile.TileType == 56) && (layer.CoastalSolid(p.X, p.Y) || tile.LiquidType == LiquidID.Shimmer || tile.LiquidAmount == 0)) continue;
            if (!connected.Add(p)) continue;
            work.Push(new Point(p.X, p.Y + 1));
            work.Push(new Point(p.X, p.Y - 1));
            work.Push(new Point(p.X + 1, p.Y));
            work.Push(new Point(p.X - 1, p.Y));
        }
        if (bounded && connected.Count < limit)
            foreach (Point p in connected)
            {
                layer.SelectEventColumn(p.X);
                ref TileSnapshot tile = ref layer.Cell(p.X, p.Y, true);
                tile.LiquidType = (ushort)LiquidID.Shimmer;
                tile.LiquidAmount = 255;
                if (tile.TileType is 5 or 56 || tile.TileType != 28 && layer._settings.DecorationRules.CuttableTiles[tile.TileType]) layer.KillDecorationTile(p.X, p.Y);
            }
    }

    private static void FinishNoTraps(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        layer._lateSolid[138] = false;
        for (int i = 50; i < layer._settings.Width - 50; i++)
        {
            layer.SelectEventColumn(i);
            for (int j = 50; j < layer._settings.Height - 50; j++)
            {
                bool crystal = layer._random.Next(5) == 0;
                if (!index.Has(FinalMask.Special, i, j)) continue;
                if (crystal && layer.Cell(i, j).HasTile && layer.Cell(i, j).TileType == 12 && layer.Cell(i, j).FrameX == 0 && layer.Cell(i, j).FrameY == 0)
                {
                    layer.Cell(i, j, true).TileType = 665;
                    layer.Cell(i, j + 1, true).TileType = 665;
                    layer.Cell(i + 1, j, true).TileType = 665;
                    layer.Cell(i + 1, j + 1, true).TileType = 665;
                }
                if (i % 2 != 0 || j % 2 != 0 || !layer.Cell(i, j).HasTile || (layer.Cell(i, j).TileType != 105 && (layer.Cell(i, j).TileType != 467 || (layer.Cell(i, j).FrameX != 144 && layer.Cell(i, j).FrameX != 162))))
                {
                    continue;
                }
                bool flag = false;
                for (int k = i - 1; k <= i + 1; k++)
                {
                    for (int l = j - 1; l <= j + 1; l++)
                    {
                        if (layer.Cell(k, l).WireRed)
                        {
                            flag = true;
                        }
                    }
                }
                if (!flag)
                {
                    bool flag2 = false;
                    int num = 25;
                    int num2 = -1;
                    int num3 = -1;
                    for (int m = 0; m < num * num; m++)
                    {
                        num2 = layer._random.Next(i - num, i + num + 1);
                        num3 = layer._random.Next(j - num, j + num + 1);
                        if (layer.Cell(num2, num3).WireRed)
                        {
                            flag2 = true;
                            break;
                        }
                    }
                    if (flag2)
                    {
                        int num4 = i;
                        int num5 = j;
                        layer.Cell(num4, num5, true).WireRed = true;
                        while (num4 != num2)
                        {
                            if (num4 < num2)
                            {
                                num4++;
                            }
                            if (num4 > num2)
                            {
                                num4--;
                            }
                            layer.Cell(num4, num5, true).WireRed = true;
                        }
                        while (num5 != num3)
                        {
                            if (num5 < num3)
                            {
                                num5++;
                            }
                            if (num5 > num3)
                            {
                                num5--;
                            }
                            layer.Cell(num4, num5, true).WireRed = true;
                        }
                    }
                    else if (layer.Cell(i, j).TileType == 105)
                    {
                        num = 15;
                        bool flag3 = false;
                        for (int n = 0; n < num * num; n++)
                        {
                            num2 = i + layer._random.Next(-num, num + 1);
                            num3 = j + layer._random.Next(-num, num + 1);
                            layer.PlaceTrapObject(num2, num3, 135, layer._random.Next(2, 4));
                            if (layer.Cell(num2, num3).TileType == 135)
                            {
                                flag3 = true;
                                break;
                            }
                        }
                        if (flag3)
                        {
                            int num6 = i;
                            int num7 = j;
                            layer.Cell(num6, num7, true).WireRed = true;
                            while (num6 != num2)
                            {
                                if (num6 < num2)
                                {
                                    num6++;
                                }
                                if (num6 > num2)
                                {
                                    num6--;
                                }
                                layer.Cell(num6, num7, true).WireRed = true;
                            }
                            while (num7 != num3)
                            {
                                if (num7 < num3)
                                {
                                    num7++;
                                }
                                if (num7 > num3)
                                {
                                    num7--;
                                }
                                layer.Cell(num6, num7, true).WireRed = true;
                            }
                        }
                    }
                }
                if (layer.Cell(i, j).TileType == 467)
                {
                    int num8 = 8;
                    for (int num9 = 0; num9 < num8 * num8; num9++)
                    {
                        int num10 = i + layer._random.Next(-num8, num8 + 1);
                        int num11 = j + layer._random.Next(-num8, num8 + 1);
                        if (layer.Cell(num10, num11).TileType != 0 && layer.Cell(num10, num11).TileType != 1 && !layer._settings.StructureRules.IsOre(layer.Cell(num10, num11).TileType) && layer.Cell(num10, num11).TileType != 59 && layer.Cell(num10, num11).TileType != 151)
                        {
                            continue;
                        }
                        bool flag4 = true;
                        for (int num12 = num10 - 1; num12 <= num10 + 1; num12++)
                        {
                            for (int num13 = num11 - 1; num13 <= num11 + 1; num13++)
                            {
                                if (!layer.CoastalSolid(num12, num13))
                                {
                                    flag4 = false;
                                }
                            }
                        }
                        if (!flag4)
                        {
                            continue;
                        }
                        layer.Cell(num10, num11, true).TileType = 141;
                        layer.Cell(num10, num11, true).FrameX = (layer.Cell(num10, num11, true).FrameY = 0);
                        layer.Cell(num10, num11, true).Slope = 0;
                        layer.Cell(num10, num11, true).HalfBlock = false;
                        layer.FrameDecorationTile(num10, num11, true);
                        if (layer.Cell(num10, num11).TileType != 141)
                        {
                            continue;
                        }
                        int num14 = i;
                        int num15 = j;
                        layer.Cell(num14, num15, true).WireRed = true;
                        while (num14 != num10)
                        {
                            if (num14 < num10)
                            {
                                num14++;
                            }
                            if (num14 > num10)
                            {
                                num14--;
                            }
                            layer.Cell(num14, num15, true).WireRed = true;
                        }
                        while (num15 != num11)
                        {
                            if (num15 < num11)
                            {
                                num15++;
                            }
                            if (num15 > num11)
                            {
                                num15--;
                            }
                            layer.Cell(num14, num15, true).WireRed = true;
                        }
                        break;
                    }
                }
                else
                {
                    j++;
                }
            }
        }
        layer._lateSolid[138] = true;
        ChangeFinalChestItems(layer, 0);
    }

    private static void FinishTenthAnniversaryWorld(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        if (!layer._settings.Remix)
        {
            if (!layer._settings.Good && !layer._settings.Drunk)
            {
                HallowFinalIslands(layer);
                RefreshFinalIndex(layer);
            }
            PaintTheDungeon(layer, 24, 24);
            PaintTheLivingTrees(layer, 12, 12);
            PaintTheTemple(layer, 10, 5);
            PaintTheClouds(layer, 12, 12);
            PaintTheSand(layer, 7, 7);
            PaintThePyramids(layer, 12, 12);
        }
        PaintTheTrees(layer);
        PaintTheMushrooms(layer);
        if (!layer._settings.Good)
        {
            for (int i = 50; i < layer._settings.Width - 50; i++)
            {
                layer.SelectEventColumn(i);
                for (int j = 50; j < layer._settings.Height - 50; j++)
                {
                    if (layer._random.Next(4) == 0 && index.Has(FinalMask.Special, i, j) && layer.Cell(i, j).HasTile && layer.Cell(i, j).TileType == 138 && layer.Cell(i, j).FrameX == 0 && layer.Cell(i, j).FrameY == 0)
                    {
                        layer.Cell(i, j, true).TileType = 665;
                        layer.Cell(i, j + 1, true).TileType = 665;
                        layer.Cell(i + 1, j, true).TileType = 665;
                        layer.Cell(i + 1, j + 1, true).TileType = 665;
                    }
                }
            }
        }
        if (!layer._settings.Good)
        {
            ChangeFinalChestItems(layer, 1);
        }
    }

    private static void HallowFinalIslands(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        int bottom = FinalCloudBottom(layer);
        for (int x = 20; x <= layer._settings.Width - 20; x++)
        foreach (int y in index.Rows(FinalMask.Special, x, 20, bottom))
        {
            layer.SelectEventColumn(x);
            if (!layer.Cell(x, y).HasTile || layer.Cell(x, y).TileType != 2) continue;
            if (layer.Cell(x, y - 1).TileType is 596 or 616) layer.KillDecorationTile(x, y - 1);
            for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
            {
                TileSnapshot tile = layer.Cell(col, row);
                ushort wall = tile.WallType switch
                {
                        63 or 64 or 65 or 66 or 67 or 68 or 69 or 70 or 81 or 264 or 265 or 268 => 70,
                        1 or 61 or 185 or 3 or 28 or 83 or 262 or 274 or 246 or 248 or 269 => 28,
                        216 or 217 or 219 or 218 or 304 or 305 or 307 or 306 => 219,
                        187 or 220 or 222 or 221 or 275 or 308 or 310 or 309 => 222,
                        188 or 192 or 200 or 204 or 212 or 276 or 280 or 288 or 292 or 300 => 200,
                        189 or 193 or 201 or 205 or 213 or 277 or 281 or 289 or 293 or 301 => 201,
                        190 or 194 or 202 or 206 or 214 or 278 or 282 or 290 or 294 or 302 => 202,
                        191 or 195 or 203 or 207 or 215 or 279 or 283 or 291 or 295 or 303 => 203,
                        _ => tile.WallType
                };
                if (wall != tile.WallType) { layer.Cell(col, row, true).WallType = wall; layer.SquareWallFrame(col, row); }
                if (!tile.HasTile) continue;
                ushort type = tile.TileType switch { 2 or 23 or 199 => 109, 477 => 492, 1 or 25 or 203 => 117, 161 or 163 or 200 => 164,
                    53 or 112 or 234 => 116, 397 or 398 or 399 => 402, 396 or 400 or 401 => 403,
                    _ when layer._settings.DecorationRules.Moss[tile.TileType] => 117, _ => tile.TileType };
                if (type != tile.TileType)
                {
                    TileSnapshot tree = layer.Cell(col, row - 1);
                    if (type is not (402 or 403) && tree.HasTile && tree.TileType is (5 or 72 or 323 or >= 583 and <= 589 or 596 or 616 or 634))
                    {
                        bool valid = tree.TileType switch { 323 => type == 116, 5 or 596 or 616 => type is 109 or 492, _ => false };
                        if (!valid) layer.KillDecorationTile(col, row - 1);
                    }
                    layer.Cell(col, row, true).TileType = type;
                    layer.FrameDecorationSquare(col, row);
                }
                else if (type is 32 or 352 or 69 or 655) layer.KillDecorationTile(col, row);
                if (tile.TileType == 59 && (layer.Cell(col - 1, row).TileType == 109 || layer.Cell(col + 1, row).TileType == 109 || layer.Cell(col, row - 1).TileType == 109 || layer.Cell(col, row + 1).TileType == 109))
                { layer.Cell(col, row, true).TileType = 0; layer.FrameDecorationSquare(col, row); }
            }
            if (layer.Cell(x, y - 1).TileType is 82 or 83 or 185 or 186 or 187 or 227) layer.KillDecorationTile(x, y - 1);
            if (layer._random.Next(3) == 0) layer.GrowTree(x, y);
        }
    }

    private static void RefreshFinalIndex(PassLayer layer)
    {
        FinalPassIndex candidates = layer.Region.LateIndex.Final!;
        ChunkGeometry geometry = layer._geometry;
        foreach (ChunkCoord owner in layer.EventOwners)
        {
            JungleBlock block = layer.Region.OwnerInputs[owner].Block!;
            if (block.Modified.Count == 0) continue;
            int left = checked((int)geometry.GetChunkStartX(owner));
            int top = geometry.GetChunkStartY(owner);
            foreach (int index in block.Modified)
            {
                int dx = Math.DivRem(index, geometry.Height, out int dy);
                candidates.Observe(left + dx, top + dy, in block.Tiles[index]);
            }
        }
    }

    private static int FinalCloudBottom(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        int bottom = 0;
        for (int x = 20; x < layer._settings.Width - 20; x++)
            foreach (int y in index.Rows(FinalMask.Cloud, x, Math.Max(bottom,20), layer._region._worldSurface))
            {
                layer.SelectEventColumn(x);
                if (layer.Cell(x, y).HasTile && layer._settings.DecorationRules.Clouds[layer.Cell(x, y).TileType]) bottom = y;
            }
        return bottom;
    }

    private static void FinishDrunkGen(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        byte color = (byte)layer._random.Next(13, 25);
        byte b = 16;
        for (int i = 0; i < layer._settings.Width; i++)
        {
            foreach (int j in index.Rows(FinalMask.Special, i, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(i);
                if (!layer.Cell(i, j).HasTile || !(layer.Cell(i, j).TileType is 41 or 43 or 44))
                {
                    continue;
                }
                if (layer.Cell(i, j).TileType == 44)
                {
                    color = (byte)layer._random.Next(13, 15);
                    if (layer._random.Next(2) == 0)
                    {
                        color = (byte)layer._random.Next(23, 25);
                    }
                }
                if (layer.Cell(i, j).TileType == 43)
                {
                    color = (byte)layer._random.Next(15, 19);
                }
                if (layer.Cell(i, j).TileType == 41)
                {
                    color = (byte)layer._random.Next(19, 23);
                }
            }
        }
        for (int k = 10; k < layer._settings.Width - 10; k++)
        {
            foreach (int l in index.Rows(FinalMask.Special, k, 10, layer._settings.Height - 10))
            {
                layer.SelectEventColumn(k);
                if (layer.Cell(k, l).HasTile && ((layer.Cell(k, l).TileType is 41 or 43 or 44) || (layer.Cell(k, l).TileType is 481 or 482 or 483)))
                {
                    layer.Cell(k, l, true).TileColor = color;
                }
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(k, l).WallType))
                {
                    layer.Cell(k, l, true).WallColor = 25;
                }
                if (layer.Cell(k, l).HasTile)
                {
                    if (layer.Cell(k, l).TileType == 60)
                    {
                        int num = 1;
                        for (int m = k - num; m <= k + num; m++)
                        {
                            for (int n = l - num; n <= l + num; n++)
                            {
                                if (layer.Cell(m, n).TileType == 147 || layer.Cell(m, n).TileType == 161)
                                {
                                    layer.Cell(m, n, true).TileType = 59;
                                }
                            }
                        }
                    }
                    bool flag2 = false;
                    if (layer.Cell(k, l).TileType == 226)
                    {
                        flag2 = true;
                    }
                    if (layer.Cell(k, l).TileType == 137)
                    {
                        int num2 = layer.Cell(k, l).FrameY / 18;
                        if (num2 >= 1 && num2 <= 4)
                        {
                            flag2 = true;
                        }
                    }
                    if (flag2)
                    {
                        layer.Cell(k, l, true).TileColor = b;
                    }
                }
                if (layer.Cell(k, l).WallType == 87)
                {
                    layer.Cell(k, l, true).WallColor = b;
                }
            }
        }
        ChangeFinalChestItems(layer, 2);
    }

    private static void FinishGetGoodWorld(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        int num = FinalCloudBottom(layer);
        byte b = (byte)layer._random.Next(13, 25);
        for (int k = 0; k < layer._settings.Width; k++)
        {
            foreach (int l in index.Rows(FinalMask.Special, k, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(k);
                if (!layer.Cell(k, l).HasTile || !(layer.Cell(k, l).TileType is 41 or 43 or 44))
                {
                    continue;
                }
                if (layer.Cell(k, l).TileType == 44)
                {
                    b = (byte)layer._random.Next(13, 15);
                    if (layer._random.Next(2) == 0)
                    {
                        b = (byte)layer._random.Next(23, 25);
                    }
                }
                if (layer.Cell(k, l).TileType == 43)
                {
                    b = (byte)layer._random.Next(15, 19);
                }
                if (layer.Cell(k, l).TileType == 41)
                {
                    b = (byte)layer._random.Next(19, 23);
                }
            }
        }
        for (int m = 0; m < layer._settings.Width; m++)
        {
            foreach (int n in index.Rows(FinalMask.Special, m, 5, layer._settings.Height - 5))
            {
                layer.SelectEventColumn(m);
                if (layer.Cell(m, n).HasTile && ((layer.Cell(m, n).TileType is 41 or 43 or 44) || (layer.Cell(m, n).TileType is 481 or 482 or 483)))
                {
                    layer.Cell(m, n, true).TileColor = b;
                }
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(m, n).WallType))
                {
                    layer.Cell(m, n, true).WallColor = b;
                }
                if (layer.Cell(m, n).HasTile)
                {
                    bool flag2 = false;
                    if (layer.Cell(m, n).TileType == 226)
                    {
                        flag2 = true;
                    }
                    if (layer.Cell(m, n).TileType == 137)
                    {
                        int num2 = layer.Cell(m, n).FrameY / 18;
                        if (num2 >= 1 && num2 <= 4)
                        {
                            flag2 = true;
                        }
                    }
                    if (flag2)
                    {
                        layer.Cell(m, n, true).TileColor = 17;
                    }
                }
                if (layer.Cell(m, n).WallType == 87)
                {
                    layer.Cell(m, n, true).WallColor = 25;
                }
                if (!layer.Cell(m, n).HasTile)
                {
                    continue;
                }
                if (!layer._settings.Remix && layer.Cell(m, n).TileType == 57 && layer._random.Next(15) == 0)
                {
                    if (layer.Cell(m, n - 1).TileType == 57)
                    {
                        layer.Cell(m, n, true).HasTile = false;
                    }
                    layer.Cell(m, n, true).LiquidAmount = byte.MaxValue;
                    layer.Cell(m, n, true).LiquidType = (ushort)LiquidID.Lava;
                }
                if (n < num && layer.Cell(m, n).TileType == 2)
                {
                    if (layer._settings.Crimson)
                    {
                        layer.Cell(m, n, true).TileType = 199;
                    }
                    else
                    {
                        layer.Cell(m, n, true).TileType = 23;
                    }
                    if (layer.Cell(m, n - 1).TileType == 3)
                    {
                        layer.Cell(m, n - 1, true).HasTile = false;
                    }
                    if (layer.Cell(m, n - 1).TileType == 73)
                    {
                        layer.Cell(m, n - 1, true).HasTile = false;
                    }
                    if (layer.Cell(m, n - 1).TileType == 27)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                    if (layer.Cell(m, n - 1).TileType == 596)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                    if (layer.Cell(m, n - 1).TileType == 616)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                    if (layer.Cell(m, n - 1).TileType == 82)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                    if (layer.Cell(m, n - 1).TileType == 83)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                    if (layer.Cell(m, n - 1).TileType == 186)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                    if (layer.Cell(m, n - 1).TileType == 187)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                    if (layer.Cell(m, n - 1).TileType == 185)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                    if (layer.Cell(m, n - 1).TileType == 227)
                    {
                        layer.KillDecorationTile(m, n - 1);
                    }
                }
            }
        }
        ChangeFinalChestItems(layer, 3);
    }

    private static void PaintTheDungeon(PassLayer layer, byte tilePaintColor, byte wallPaintColor)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        for (int i = 0; i < layer._settings.Width; i++)
        {
            foreach (int j in index.Rows(FinalMask.Special, i, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(i);
                if (layer.Cell(i, j).HasTile)
                {
                    if ((layer.Cell(i, j).TileType is 41 or 43 or 44) || (layer.Cell(i, j).TileType is 481 or 482 or 483))
                    {
                        layer.Cell(i, j, true).TileColor = tilePaintColor;
                    }
                    if (layer.Cell(i, j).TileType == 19)
                    {
                        int num = layer.Cell(i, j).FrameY / 18;
                        if (num >= 6 && num <= 12)
                        {
                            layer.Cell(i, j, true).TileColor = tilePaintColor;
                        }
                    }
                }
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(i, j).WallType))
                {
                    layer.Cell(i, j, true).WallColor = wallPaintColor;
                }
            }
        }
    }

    private static void PaintTheLivingTrees(PassLayer layer, byte livingTreePaintColor, byte livingTreeWallPaintColor)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        for (int i = 0; i < layer._settings.Width; i++)
        {
            foreach (int j in index.Rows(FinalMask.Special, i, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(i);
                if (layer.Cell(i, j).HasTile)
                {
                    if (layer.Cell(i, j).WallType == 244)
                    {
                        layer.Cell(i, j, true).TileColor = livingTreePaintColor;
                    }
                    else if (layer.Cell(i, j).TileType == 192 || layer.Cell(i, j).TileType == 191)
                    {
                        layer.Cell(i, j, true).TileColor = livingTreePaintColor;
                    }
                    else if (layer.Cell(i, j).TileType == 52 || layer.Cell(i, j).TileType == 382)
                    {
                        int x = i;
                        int y = j;
                        while (y > 20 && layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType is (52 or 382 or 62 or 115 or 205 or 528 or 636 or 638)) y--;
                        if (layer.Cell(x, y).TileType == 192)
                        {
                            layer.Cell(i, j, true).TileColor = livingTreePaintColor;
                        }
                    }
                    else if (layer.Cell(i, j).TileType == 187)
                    {
                        int num = 0;
                        while (j + num < layer._settings.Height - 1 && layer.Cell(i, j + num).TileType == 187)
                        {
                            num++;
                        }
                        if (layer.Cell(i, j + num).TileType == 192)
                        {
                            layer.Cell(i, j, true).TileColor = livingTreePaintColor;
                        }
                    }
                }
                if (layer.Cell(i, j).WallType == 244)
                {
                    layer.Cell(i, j, true).WallColor = livingTreeWallPaintColor;
                }
            }
        }
    }

    private static void PaintTheTemple(PassLayer layer, byte tilePaintColor, byte wallPaintColor)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        for (int i = 0; i < layer._settings.Width; i++)
        {
            foreach (int j in index.Rows(FinalMask.Special, i, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(i);
                if (layer.Cell(i, j).HasTile)
                {
                    bool flag = false;
                    if (layer.Cell(i, j).TileType == 226)
                    {
                        flag = true;
                    }
                    if (layer.Cell(i, j).TileType == 137)
                    {
                        int num = layer.Cell(i, j).FrameY / 18;
                        if (num >= 1 && num <= 4)
                        {
                            flag = true;
                        }
                    }
                    if (flag)
                    {
                        layer.Cell(i, j, true).TileColor = tilePaintColor;
                    }
                }
                if (layer.Cell(i, j).WallType == 87)
                {
                    layer.Cell(i, j, true).WallColor = wallPaintColor;
                }
            }
        }
    }

    private static void PaintTheClouds(PassLayer layer, byte tilePaintColor, byte wallPaintColor)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        for (int i = 0; i < layer._settings.Width; i++)
        {
            foreach (int j in index.Rows(FinalMask.Special, i, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(i);
                if (layer.Cell(i, j).HasTile && (layer.Cell(i, j).TileType == 189 || layer.Cell(i, j).TileType == 196 || layer.Cell(i, j).TileType == 460))
                {
                    layer.Cell(i, j, true).TileColor = tilePaintColor;
                }
                if (layer.Cell(i, j).WallType == 73)
                {
                    layer.Cell(i, j, true).WallColor = wallPaintColor;
                }
            }
        }
    }

    private static void PaintTheSand(PassLayer layer, byte tilePaintColor, byte wallPaintColor)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        for (int i = 20; i < layer._settings.Width - 20; i++)
        {
            foreach (int j in index.Rows(FinalMask.Special, i, 20, layer._settings.Height - 20))
            {
                layer.SelectEventColumn(i);
                if (layer.Cell(i, j).HasTile && (layer.Cell(i, j).TileType == 53 || layer.Cell(i, j).TileType == 396 || layer.Cell(i, j).TileType == 397))
                {
                    layer.Cell(i, j, true).TileColor = tilePaintColor;
                    if ((double)j > layer._region._worldSurface)
                    {
                        if (layer.Cell(i, j - 1).TileType == 165 || layer.Cell(i, j - 1).TileType == 185 || layer.Cell(i, j - 1).TileType == 186 || layer.Cell(i, j - 1).TileType == 187)
                        {
                            layer.Cell(i, j - 1, true).TileColor = tilePaintColor;
                        }
                        if (layer.Cell(i, j - 2).TileType == 165 || layer.Cell(i, j - 2).TileType == 185 || layer.Cell(i, j - 2).TileType == 186 || layer.Cell(i, j - 2).TileType == 187)
                        {
                            layer.Cell(i, j - 2, true).TileColor = tilePaintColor;
                        }
                        if (layer.Cell(i, j + 1).TileType == 165)
                        {
                            layer.Cell(i, j + 1, true).TileColor = tilePaintColor;
                        }
                        if (layer.Cell(i, j + 2).TileType == 165)
                        {
                            layer.Cell(i, j + 2, true).TileColor = tilePaintColor;
                        }
                    }
                }
                if (layer.Cell(i, j).WallType == 187 || layer.Cell(i, j).WallType == 216)
                {
                    layer.Cell(i, j, true).WallColor = tilePaintColor;
                }
            }
        }
    }

    private static void PaintThePyramids(PassLayer layer, byte tilePaintColor, byte wallPaintColor)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        for (int i = 0; i < layer._settings.Width; i++)
        {
            foreach (int j in index.Rows(FinalMask.Special, i, 0, layer._settings.Height))
            {
                layer.SelectEventColumn(i);
                if (layer.Cell(i, j).HasTile && layer.Cell(i, j).TileType == 151)
                {
                    layer.Cell(i, j, true).TileColor = tilePaintColor;
                }
                if (layer.Cell(i, j).WallType == 34)
                {
                    layer.Cell(i, j, true).WallColor = wallPaintColor;
                }
            }
        }
    }

    private static void PaintTheTrees(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        int num = 20;
        if (layer._settings.Remix)
        {
            num = (int)layer._region._worldSurface;
        }
        byte b = (byte)layer._random.Next(1, 13);
        bool flag = false;
        for (int i = 20; i < layer._settings.Width - 20; i++)
        {
            bool flag2 = false;
            foreach (int j in index.Rows(FinalMask.Special, i, num, layer._settings.Height - 20))
            {
                layer.SelectEventColumn(i);
                if (layer.Cell(i, j).HasTile && (layer.Cell(i, j).TileType == 5 || layer.Cell(i, j).TileType == 323 || layer.Cell(i, j).TileType == 596 || layer.Cell(i, j).TileType == 616))
                {
                    layer.Cell(i, j, true).TileColor = b;
                    flag2 = true;
                    flag = true;
                }
            }
            if (flag && !flag2)
            {
                flag = false;
                b++;
                if (b > 12)
                {
                    b = 1;
                }
            }
        }
    }

    private static void PaintTheMushrooms(PassLayer layer)
    {
        FinalPassIndex index = layer.Region.LateIndex.Final!;
        int num = layer._settings.Height - 20;
        byte b = (byte)layer._random.Next(1, 13);
        if (layer._settings.Remix)
        {
            b = 2;
            num = layer._settings.Height - 500;
            int num2 = layer._random.Next(5, 31);
            if (layer._random.Next(2) == 0)
            {
                num2 = layer._random.Next(5, 16);
            }
            for (int i = 20; i < layer._settings.Width - 20; i++)
            {
                if (i % num2 == 0)
                {
                    b++;
                    if (b > 12)
                    {
                        b = 1;
                    }
                }
                foreach (int j in index.Rows(FinalMask.Special, i, layer._settings.Height - 450, layer._settings.Height - 20))
                {
                    layer.SelectEventColumn(i);
                    if (layer.Cell(i, j).HasTile && (layer.Cell(i, j).TileType == 70 || layer.Cell(i, j).TileType == 578 || layer.Cell(i, j).TileType == 190 || layer.Cell(i, j).TileType == 71 || layer.Cell(i, j).TileType == 528 || (layer.Cell(i, j).TileType == 519 && layer.Cell(i, j).FrameY == 90)))
                    {
                        layer.Cell(i, j, true).TileColor = b;
                    }
                    if (layer.Cell(i, j).WallType == 80 || layer.Cell(i, j).WallType == 74)
                    {
                        layer.Cell(i, j, true).WallColor = b;
                    }
                }
            }
        }
        b = (byte)layer._random.Next(1, 13);
        int num3 = 0;
        for (int k = 20; k < layer._settings.Width - 20; k++)
        {
            foreach (int l in index.Rows(FinalMask.Special, k, 20, num))
            {
                layer.SelectEventColumn(k);
                if (layer.Cell(k, l).HasTile && (layer.Cell(k, l).TileType == 70 || layer.Cell(k, l).TileType == 578 || layer.Cell(k, l).TileType == 190 || layer.Cell(k, l).TileType == 71 || layer.Cell(k, l).TileType == 528 || (layer.Cell(k, l).TileType == 519 && layer.Cell(k, l).FrameY == 90)))
                {
                    layer.Cell(k, l, true).TileColor = b;
                    num3 = 10;
                }
                if (layer.Cell(k, l).WallType == 80 || layer.Cell(k, l).WallType == 74)
                {
                    layer.Cell(k, l, true).WallColor = b;
                    num3 = 10;
                }
            }
            num3--;
            if (num3 == 0)
            {
                b += (byte)layer._random.Next(1, 3);
                if (b > 12)
                {
                    b = 1;
                }
            }
        }
    }
}
