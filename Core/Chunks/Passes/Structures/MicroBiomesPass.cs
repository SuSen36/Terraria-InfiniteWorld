using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

/// <summary>
/// 第103项「Micro Biomes」。红木树按全球来源列合并候选；两批矿车轨道共用通道高度与邻轨索引。
/// </summary>
public sealed class MicroBiomesPass : StructurePass
{
    internal readonly record struct MicroProjectile(GlobalTilePosition Tile, bool Wet, ushort Liquid, bool Hive = false);

    internal sealed class State
    {
        internal readonly HashSet<Point> MicroUpdatedChests = new();
        internal readonly List<(Rectangle Bounds, bool Protected)> MicroStructures = new();
        internal readonly List<MicroProjectile> MicroProjectiles = new();
        internal int PublishedMicroProjectiles;
        internal bool CaveCountChanged;
        internal IMicroBiomeTileRules _microTiles = null!;
        internal bool _microBreakingFossil;
    }

    private readonly int _regionalVersion;

    public MicroBiomesPass() : this(0)
    {
    }

    internal MicroBiomesPass(int regionalVersion)
        : base("Micro Biomes", StructureType.Custom, priority: 10, weight: 0.2,
            category: PassCategory.StructureAndMacro,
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
            Placement placement = new(layer);
            placement.PlaceBeforeMahogany();
            placement.PlaceMahoganyTrees();
            MicroBiomeSettings config = layer._settings.MicroBiomes;
            int surface = layer._region._worldSurface;

            // 两批共用一个生成器，首批成功路径留下的通道高度会影响次批。
            Placement.MicroTracks tracks = new(layer);
            for (int batch = 0; batch < 2; batch++)
            {
                int count = placement.Quota(batch == 0 ? config.LongTrackCount : config.StandardTrackCount);
                (int minLength, int maxLength) = (batch == 0 ? config.LongTrackLength : config.StandardTrackLength).Bounds(layer._settings);
                for (int path = 0; path < count; path++)
                    for (int attempt = 0; attempt <= layer._settings.Width; attempt++)
                        if (tracks.Place(placement.Sample(surface, 10, 200, 10), minLength, maxLength)) break;
            }

            if (!layer._settings.NotTheBees)
            {
                for (int trap = 0; trap < layer._settings.Width * 0.02; trap++)
                    for (int attempt = 0; attempt < 10150; attempt++)
                    {
                        int x = layer._random.Next(200, layer._settings.Width - 200);
                        int y = layer._random.Next(layer._region._holeLavaLine - 100, layer._settings.Height - 210);
                        layer.SelectEventColumn(x);
                        if (placement.PlaceMicroLavaTrap(x, y)) break;
                    }
            }
            layer.BindEvents();
        })?.ProjectStructures(ctx);
    }

    internal const int TrackCapacity = 4096;

    private const int MahoganyAttempts = 20000;
    private const int MahoganyFloorOffset = 3;
    private const int MahoganyFloorWidth = 6;
    private const int MahoganyFloorDepth = 200;
    private const int MahoganyCeilingOffset = 5;
    private const int MahoganyCeilingDepth = 60;
    private const int MahoganyClearance = 30;
    private const int MahoganyTopInset = 50;
    private const int MahoganyBottomInset = 500;
    private const int MahoganyProtectionHalfWidth = 30;
    private const int MahoganySalt = 0x4D4148;
    private const int MahoganyQuotaSalt = 0x4D4151;

    // 母本两侧50格是有限世界的边距，不是来源间距。按完整参考宽度平铺，
    // 每带共用一次配额和20000次尝试；裁剪只筛坐标，不改变尝试序号。
    internal readonly record struct MahoganySource(ChunkRandomState Domain, int Left, int Span)
    {
        internal int Quota((int Min, int Max) bounds) => Domain.HashRange(ChunkGenerator.RegionalMicroBiomesVersion,
            MahoganyQuotaSalt, bounds.Min, bounds.Max + 1);

        internal IEnumerable<PlantPlacement.Trial> Trials(int width, int first = 0)
        {
            int start = Math.Max(0, first - Left);
            int length = Math.Min(Span, first + width - Left) - start;
            if (length <= 0) yield break;
            for (int attempt = 0; attempt < MahoganyAttempts; attempt++)
            {
                long id = ((long)ChunkGenerator.RegionalMicroBiomesVersion << 32) | (uint)attempt;
                int offset = Domain.HashRange(id, MahoganySalt, 0, Span);
                if ((uint)(offset - start) >= (uint)length) continue;
                int seed = Domain.HashRange(id, PlantPlacement.ShapeSalt, 0, int.MaxValue);
                yield return new PlantPlacement.Trial(Left + offset, new ChunkRandomState(seed, id));
            }
        }
    }

    internal static IEnumerable<MahoganySource> MahoganySources((int Seed, int Width) plan, (long Start, int Width) range)
    {
        long index = ChunkGeometry.FloorDiv(range.Start, plan.Width);
        int left = -ChunkGeometry.FloorMod(range.Start, plan.Width);
        for (; left < range.Width; left += plan.Width, index++)
            yield return new MahoganySource(new ChunkRandomState(plan.Seed, index), left, plan.Width);
    }

    // 随机点仅是向下搜索的起点。树干中心和宝箱由六格地基决定，不能把搜索路径算作树体。
    private readonly record struct MahoganySite(Point Floor, Point Ceiling)
    {
        internal Point Anchor => new(Floor.X + MahoganyFloorOffset, Floor.Y);
    }

    // 根最长51步，树冠和递归刷帧也不超过相邻一列。只隔离实际触达的前态页，
    // 在完整树形通过检查后一次性交给事件层，避免边缘试画和正式落笔消耗两次刷帧随机。
    private sealed class MahoganyField : PassLayer
    {
        internal const int FrameBorder = 7;
        private readonly PassLayer _source;

        internal MahoganyField(PassLayer source, MahoganySite site)
            : base(source, source._version, -1, new((1, (source._settings.Height - 1) / source.Geometry.Height)), source.Random)
        {
            _source = source;
            TargetSlot = _columnIndex[site.Anchor.X].Slot;
            EventFirstSlot = TargetSlot - _rows;
            _blocks = new JungleBlock[3 * _rows];
            _lateInput = source._lateInput;
            _lateSolid = source._lateSolid;
            _smoothFrameTables = source._smoothFrameTables;
            _coastalFrameEnabled = source._coastalFrameEnabled;
            FramingPiles = source.FramingPiles;
            Micro._microTiles = source.Micro._microTiles;
        }

        protected internal override JungleBlock LoadInput(ChunkCoord key)
        {
            int slot = checked((int)key.X * _rows + key.Y);
            int buffer = _source.BufferSlot(slot);
            JungleBlock source = _source._blocks[buffer] ??= _source.LoadInput(key);
            JungleBlock page = _region.TrialBlocks.TryPop(out JungleBlock spare) ? spare : new(trial: true);
            source.Tiles.CopyTo(page.Tiles, 0);
            LoadedSlots.Add(slot);
            return page;
        }

        internal void Finish(bool commit)
        {
            foreach (int slot in LoadedSlots)
            {
                JungleBlock page = _blocks[BufferSlot(slot)]!;
                if (commit && page.Modified.Count != 0)
                {
                    int left = slot / _rows * _geometry.Width, top = slot % _rows * _geometry.Height;
                    foreach (int index in page.Modified)
                    {
                        int x = left + index / _geometry.Height, y = top + index % _geometry.Height;
                        _source.Cell(x, y, true) = page.Tiles[index];
                    }
                }
                page.Dirty.SetAll(false);
                page.Modified.Clear();
                page.MaterialsBefore = 0;
                if (_region.TrialBlocks.Count < 8) _region.TrialBlocks.Push(page);
            }
            if (commit)
            {
                _source._structureBounds = _structureBounds;
                if (LastMaterialMerge.HasValue) _source._mergeEdges = LastMaterialMerge.Value;
                _source.Micro.MicroProjectiles.AddRange(Micro.MicroProjectiles);
                foreach ((ChunkCoord key, List<(int X, int Y, int Order)> events) in Water)
                {
                    if (!_source.Water.TryGetValue(key, out List<(int X, int Y, int Order)> queue)) _source.Water.Add(key, queue = new());
                    queue.AddRange(events);
                }
                _source.LiquidCount = LiquidCount;
            }
        }
    }

    private sealed class Placement(PassLayer layer)
    {
        internal readonly List<Rectangle> Protected = new();

        internal void PlaceBeforeMahogany()
        {
            layer._lateInput = layer._region.RequireLayer(ChunkGenerator.RegionalPilesVersion)._lateInput;
            layer._lateSolid = layer._latePassSolid;
            layer._smoothFrameTables = SmoothFraming.CreateSmoothFrameMaterials(layer._settings);
            Array.Copy(layer._lateSolid, layer._smoothFrameTables.Solid, layer._smoothFrameTables.Solid.Length);
            layer._coastalFrameEnabled = true;
            layer.Micro._microTiles = (IMicroBiomeTileRules)layer._settings.StructureRules;
            layer.FramingPiles = true;
            foreach (int stage in new[] { ChunkGenerator.RegionalShimmerVersion, ChunkGenerator.RegionalHivesVersion, ChunkGenerator.RegionalJungleChestsVersion, ChunkGenerator.RegionalBuriedChestsVersion })
                Protected.AddRange(layer._region.RequireLayer(stage).Structures);
            layer.JungleLootIndex = layer._region.RequireLayer(ChunkGenerator.RegionalJungleChestsPlacementVersion).JungleLootIndex;
            MicroBiomeSettings config = layer._settings.MicroBiomes;
            int surface = (int)layer._region._worldSurface;
            int rock = (int)layer._region.Rock[^1];

            // 资格预检本身会抽机关数量，必须在死亡宝箱配额之前完成。
            List<Point> candidates = FindMicroChestCandidates();
            int chestQuota = Quota(config.DeadManChests);
            for (int attempt = 0; attempt < chestQuota && attempt < 2999 && candidates.Count > 0; attempt++)
            {
                int index = layer._random.Next(candidates.Count);
                PlaceDeadManChest(candidates[index]);
                candidates.RemoveAt(index);
            }

            bool undergroundPatches = !layer._settings.NotTheBees || layer._settings.Remix;
            if (undergroundPatches)
            {
                int quota = Quota(config.ThinIcePatchCount);
                for (int patch = 0; patch < quota; patch++)
                    for (int attempt = 0; attempt <= 1000; attempt++)
                        if (PlaceMicroThinIce(Sample(surface + 20, 50, 200, 50))) break;
            }

            int shrineAttempts = Quota(config.SwordShrineAttempts) * (layer._settings.Anniversary ? 2 : 1);
            double shrineChance = config.SwordShrinePlacementChance / (layer._settings.Anniversary ? 2.0 : 1.0);
            for (int shrine = 0; shrine < shrineAttempts; shrine++)
            {
                if (!(shrine == 0 && layer._settings.Anniversary) && layer._random.NextDouble() > shrineChance) continue;
                for (int attempt = 0; attempt <= layer._settings.Width; attempt++)
                {
                    int y = (int)layer._region.Surface[^1] + layer._random.Next(50, 100);
                    int x = layer._random.Next(2) == 0 ? layer._random.Next(50, (int)(layer._settings.Width * 0.3)) : layer._random.Next((int)(layer._settings.Width * 0.7), layer._settings.Width - 50);
                    layer.SelectEventColumn(x);
                    if (PlaceMicroEnchantedSword(new Point(x, y))) break;
                }
            }

            if (undergroundPatches)
            {
                int campsites = Quota(config.CampsiteCount);
                for (int attempt = 1; attempt < 1000 && campsites > 0; attempt++)
                    if (PlaceMicroCampsite(Sample(surface, BeachDistance, 200, BeachDistance))) campsites--;

                int explosives = Quota(config.ExplosiveTrapCount);
                if ((layer._settings.Good || layer._settings.NoTraps) && !layer._settings.NotTheBees) explosives = (int)(explosives * 1.5);
                int top = layer._settings.Remix ? surface : rock;
                int bottom = layer._settings.Remix ? rock : 200;
                for (int attempt = 1; attempt < 3000 && explosives > 0; attempt++)
                    if (PlaceMicroMiningExplosives(Sample(top, BeachDistance, bottom, BeachDistance))) explosives--;
            }
        }

        internal Point Sample(int top, int right, int bottom, int left)
        {
            Point origin = new(layer._random.Next(left, layer._settings.Width - right), layer._random.Next(top, layer._settings.Height - bottom));
            layer.SelectEventColumn(origin.X);
            return origin;
        }
        internal int Quota(MicroBiomeRange range)
        {
            (int min, int max) = range.Bounds(layer._settings);
            return layer._random.Next(min, max + 1);
        }

        internal bool PlaceMicroCampsite(Point origin)
        {
            int obj = 0;
            int obj2 = 0;
            MicroDisk(origin, 10, (x, y) =>
            {
                obj2++;
                if (!layer.MicroActions.MicroSolidOrSloped(in layer.Cell(x, y))) return;
                obj++;
            });
            if (obj < obj2 - 5)
            {
                return false;
            }
            int num = layer._random.Next(6, 10);
            int num2 = layer._random.Next(1, 5);
            if (!CanPlaceMicro(new Rectangle(origin.X - num, origin.Y - num, num * 2, num * 2)))
            {
                return false;
            }
            ushort type = (byte)(196 + layer._random.Next(4));
            TileSnapshot tile;
            for (int i = origin.X - num; i <= origin.X + num; i++)
            {
                for (int j = origin.Y - num; j <= origin.Y + num; j++)
                {
                    tile = layer.Cell(i, j);
                    if (tile.HasTile)
                    {
                        int type2 = tile.TileType;
                        if (type2 == 53 || type2 == 396 || type2 == 397 || type2 == 404)
                        {
                            type = 171;
                        }
                        if (type2 == 161 || type2 == 147)
                        {
                            type = 40;
                        }
                        if (type2 == 60)
                        {
                            type = (byte)(204 + layer._random.Next(4));
                        }
                        if (type2 == 367)
                        {
                            type = 178;
                        }
                        if (type2 == 368)
                        {
                            type = 180;
                        }
                    }
                }
            }
            layer._structureBounds = new Rectangle(origin.X, origin.Y, 1, 1);
            HashSet<Point> data = new();
            MicroDisk(origin, num, (x, y) =>
            {
                MicroBlotches(x, y, num2, num2, num2, 1, 1.0, (col, row) =>
                {
                    data.Add(new Point(col, row));
                    row += -2;
                    if (!layer.Cell(col, row).HasTile || layer.Cell(col, row).TileType is not (53)) return;
                    MicroSetTile(col, row, 397, true);
                    if (layer.Cell(col, row).WallType != 0) return;
                    MicroWall(col, row, type);
                });
            }, true, 1.0);
            VisitMicroCells(data, (x, y) =>
            {
                MicroClearTile(x, y, false);
                layer.Cell(x, y, true).LiquidType = (ushort)LiquidID.Water;
                layer.Cell(x, y, true).LiquidAmount = 0;
                layer.MicroActions.MicroFrames(x, y, true);
                if (layer.Cell(x, y).WallType != 0) return;
                MicroWall(x, y, type);
            });
            if (!FindMicro(origin, 0, 1, 10, MicroSearch.Solid, out Point result))
            {
                return false;
            }
            int num3 = result.Y - 1;
            bool flag = layer._random.Next() % 2 == 0;
            if (layer._random.Next() % 10 != 0)
            {
                int num4 = layer._random.Next(1, 4);
                int num5 = (flag ? 4 : (-(num >> 1)));
                for (int k = 0; k < num4; k++)
                {
                    int num6 = layer._random.Next(1, 3);
                    for (int l = 0; l < num6; l++)
                    {
                        PlaceMicroObject(origin.X + num5 - k, num3 - l, 332);
                    }
                }
            }
            int num7 = (num - 3) * ((!flag) ? 1 : (-1));
            if (layer._random.Next() % 10 != 0)
            {
                PlaceMicroObject(origin.X + num7, num3, 186);
            }
            if (layer._random.Next() % 10 != 0)
            {
                PlaceMicroObject(origin.X, num3, 215);
                tile = layer.Cell(origin.X, num3);
                if (tile.HasTile)
                {
                    tile = layer.Cell(origin.X, num3);
                    if (tile.TileType == 215)
                    {
                        layer.Cell(origin.X, num3, true).FrameY += 36;
                        layer.Cell(origin.X - 1, num3, true).FrameY += 36;
                        layer.Cell(origin.X + 1, num3, true).FrameY += 36;
                        layer.Cell(origin.X, num3 - 1, true).FrameY += 36;
                        layer.Cell(origin.X - 1, num3 - 1, true).FrameY += 36;
                        layer.Cell(origin.X + 1, num3 - 1, true).FrameY += 36;
                    }
                }
            }
            RegisterMicroArea(origin, new Rectangle(origin.X - num, origin.Y - num, num * 2, num * 2), 4, true);
            return true;
        }

        private sealed record DartTrapPlacementAttempt(Point position, int directionX, int x, int y, int xPush);

        private sealed record BoulderPlacementAttempt(Point position, int yPush, int requiredHeight, int bestType);

        private sealed record WirePlacementAttempt(Point position, int dirX, int dirY, int steps);

        private sealed record ExplosivePlacementAttempt(Point position);

        private List<DartTrapPlacementAttempt> _dartTrapPlacementSpots = null!;

        private List<WirePlacementAttempt> _wirePlacementSpots = null!;

        private List<BoulderPlacementAttempt> _boulderPlacementSpots = null!;

        private List<ExplosivePlacementAttempt> _explosivePlacementAttempt = null!;

        private Dictionary<Point, byte[][]> _microChestItems = null!;

        internal List<Point> FindMicroChestCandidates()
        {
            _dartTrapPlacementSpots = new();
            _wirePlacementSpots = new();
            _boulderPlacementSpots = new();
            _explosivePlacementAttempt = new();
            _microChestItems = new();
            List<Point> candidates = new();
            int slots = 0;
            foreach (PassLayer prior in layer._region.PublishedLayers)
            {
                if (prior.ExistingChestData is not { } chests) continue;
                foreach ((int x, int y, byte[][] items) in chests.StructureChestOrder)
                {
                    if (slots == 8000) break;
                    slots++;
                    Point anchor = new(x, y);
                    if (!IsGoodMicroChest(anchor)) continue;
                    _microChestItems[anchor] = items;
                    ClearMicroChestCaches();
                    FindBoulderTrapSpots(new Point(x, y + 1));
                    FindDartTrapSpots(new Point(x, y + 1));
                    if (!AreThereEnoughTraps() || !CanPlaceMicro(new Rectangle(x, y, 1, 1), 10, true)) continue;
                    candidates.Add(anchor);
                }
            }
            return candidates;
        }

        private bool IsGoodMicroChest(Point p)
        {
            if (p.X < 50 || p.Y < 50 || p.X >= layer._settings.Width - 50 || p.Y >= layer._settings.Height - 50 || layer.OceanDepths(p.X, p.Y)) return false;
            layer.SelectEventColumn(p.X);
            ref readonly TileSnapshot chest = ref layer.Cell(p.X, p.Y);
            if (chest.TileType != 21 || chest.FrameX / 36 != 1 || !layer._lateInput.Clearable[layer.Cell(p.X, p.Y + 2).TileType]) return false;
            const int wireRadius = 20;
            int bottom = p.Y + wireRadius + 1;
            for (int x = p.X - wireRadius; x <= p.X + wireRadius; x++)
            for (int y = p.Y - wireRadius; y < bottom;)
            {
                ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(x, y, bottom - y);
                foreach (ref readonly TileSnapshot tile in column)
                    if (tile.WireRed || tile.WireBlue || tile.WireGreen || tile.WireYellow) return false;
                y += column.Length;
            }
            int limit = layer._region.GrassWallCount?.Limit ?? GrassWallPass.DirtCountLimit;
            layer.Caves._caveCount = layer.Caves._caveRock = layer.Caves._caveIce = layer.Caves._caveSand = layer.Caves._caveLava = layer.Caves._caveShroom = 0;
            layer.Caves._countedCave.Clear();
            layer.Caves._caveFrontier.Clear();
            layer.Caves._caveFrontier.Push(p);
            while (layer.Caves._caveCount < limit && layer.Caves._caveFrontier.TryPop(out Point current))
            {
                int x = current.X, y = current.Y;
                if (layer.Caves._countedCave.Contains(current)) continue;
                if (x <= 1 || y <= 1 || x >= layer._settings.Width - 1 || y >= layer._settings.Height - 1) { layer.Caves._caveCount = limit; break; }
                ref readonly TileSnapshot tile = ref layer.Cell(x, y);
                if (tile.WallType != 0 || tile.LiquidType == LiquidID.Shimmer && tile.LiquidAmount > 0) { layer.Caves._caveCount = limit; break; }
                if (tile.LiquidType == LiquidID.Lava && tile.LiquidAmount > 0) layer.Caves._caveLava++;
                if (tile.HasTile)
                {
                    if (tile.TileType == 70) layer.Caves._caveShroom++;
                    if (tile.TileType == 1) layer.Caves._caveRock++;
                    if (tile.TileType is 147 or 161) layer.Caves._caveIce++;
                    if (tile.TileType is 53 or 396 or 397) layer.Caves._caveSand++;
                }
                if (layer.MicroActions.MicroSolidOrSloped(in tile) && !tile.HalfBlock && tile.Slope == 0) continue;
                layer.Caves._countedCave.Add(current);
                layer.Caves._caveCount++;
                layer.Caves._caveFrontier.Push(new Point(x, y + 1)); layer.Caves._caveFrontier.Push(new Point(x, y - 1));
                layer.Caves._caveFrontier.Push(new Point(x + 1, y)); layer.Caves._caveFrontier.Push(new Point(x - 1, y));
            }
            layer.Micro.CaveCountChanged = true;
            layer._region.CaveCounts = (layer.Caves._caveCount, limit, layer.Caves._caveRock, layer.Caves._caveIce, layer.Caves._caveSand, layer.Caves._caveLava, layer.Caves._caveShroom);
            return layer.Caves._caveCount >= 40;
        }

        private void TurnGoldChestIntoDeadMansChest(Point position)
        {
            for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                {
                    ref TileSnapshot tile = ref layer.Cell(position.X + dx, position.Y + dy, true);
                    tile.TileType = 467;
                    tile.FrameX = (short)(144 + dx * 18);
                    tile.FrameY = (short)(dy * 18);
                }
            if (layer._random.Next(3) == 0 && _microChestItems.TryGetValue(position, out byte[][]? original))
            {
                byte[][] items = (byte[][])original.Clone();
                for (int slot = items.Length - 2; slot > 0; slot--)
                    if (original[slot].Length != 0) items[slot + 1] = original[slot];
                IRegionalChestInventory addition = layer._settings.StructureRules.CreateChestInventory(layer._random);
                addition[1] = new RegionalChestItem(5007);
                items[1] = addition.CaptureItems()[1];
                ChunkCoord owner = layer._geometry.GetChunkCoord(position.X, position.Y);
                if (!layer.ChestData.StructureChests.TryGetValue(owner, out List<(int X, int Y, byte[][] Items)>? chests)) layer.ChestData.StructureChests.Add(owner, chests = new());
                chests.Add((position.X, position.Y, items));
                layer.Micro.MicroUpdatedChests.Add(position);
            }
        }

        internal bool PlaceDeadManChest(Point origin)
        {
            if (!IsGoodMicroChest(origin))
            {
                return false;
            }
            ClearMicroChestCaches();
            Point position = default(Point);
            position = new Point(origin.X, origin.Y + 1);
            FindBoulderTrapSpots(position);
            FindDartTrapSpots(position);
            FindExplosiveTrapSpots(position);
            if (!AreThereEnoughTraps())
            {
                return false;
            }
            TurnGoldChestIntoDeadMansChest(origin);
            foreach (DartTrapPlacementAttempt dartTrapPlacementSpot in _dartTrapPlacementSpots)
            {
                ActuallyPlaceDartTrap(dartTrapPlacementSpot.position, dartTrapPlacementSpot.directionX, dartTrapPlacementSpot.x, dartTrapPlacementSpot.y, dartTrapPlacementSpot.xPush);
            }
            foreach (WirePlacementAttempt wirePlacementSpot in _wirePlacementSpots)
            {
                PlaceWireLine(wirePlacementSpot.position, wirePlacementSpot.dirX, wirePlacementSpot.dirY, wirePlacementSpot.steps);
            }
            foreach (BoulderPlacementAttempt boulderPlacementSpot in _boulderPlacementSpots)
            {
                ActuallyPlaceBoulderTrap(boulderPlacementSpot.position, boulderPlacementSpot.yPush, boulderPlacementSpot.requiredHeight, boulderPlacementSpot.bestType);
            }
            foreach (ExplosivePlacementAttempt item in _explosivePlacementAttempt)
            {
                ActuallyPlaceExplosive(item.position);
            }
            PlaceWiresForExplosives(origin);
            return true;
        }

        private void PlaceWiresForExplosives(Point origin)
        {
            if (_explosivePlacementAttempt.Count <= 0)
            {
                return;
            }
            PlaceWireLine(origin, 0, 1, _explosivePlacementAttempt[0].position.Y - origin.Y);
            int num = _explosivePlacementAttempt[0].position.X;
            int num2 = _explosivePlacementAttempt[0].position.X;
            int y = _explosivePlacementAttempt[0].position.Y;
            for (int i = 1; i < _explosivePlacementAttempt.Count; i++)
            {
                int x = _explosivePlacementAttempt[i].position.X;
                if (num > x)
                {
                    num = x;
                }
                if (num2 < x)
                {
                    num2 = x;
                }
            }
            PlaceWireLine(new Point(num, y), 1, 0, num2 - num);
        }

        private bool AreThereEnoughTraps()
        {
            if (_boulderPlacementSpots.Count >= 1 || _explosivePlacementAttempt.Count >= 1)
            {
                return _dartTrapPlacementSpots.Count >= 1;
            }
            return false;
        }

        private void ClearMicroChestCaches()
        {
            _dartTrapPlacementSpots.Clear();
            _wirePlacementSpots.Clear();
            _boulderPlacementSpots.Clear();
            _explosivePlacementAttempt.Clear();
        }

        private void FindBoulderTrapSpots(Point position)
        {
            int x = position.X;
            int num = layer._random.Next(layer._settings.MicroBiomes.NumberOfBoulderTraps.Minimum, layer._settings.MicroBiomes.NumberOfBoulderTraps.Maximum + 1);
            int num2 = layer._random.Next(layer._settings.MicroBiomes.NumberOfStepsBetweenBoulderTraps.Minimum, layer._settings.MicroBiomes.NumberOfStepsBetweenBoulderTraps.Maximum + 1);
            x -= num / 2 * num2;
            int num3 = position.Y - 6;
            for (int i = 0; i <= num; i++)
            {
                FindBoulderTrapSpot(new Point(x, num3));
                x += num2;
            }
            if (_boulderPlacementSpots.Count <= 0)
            {
                return;
            }
            int num4 = _boulderPlacementSpots[0].position.X;
            int num5 = _boulderPlacementSpots[0].position.X;
            for (int j = 1; j < _boulderPlacementSpots.Count; j++)
            {
                int x2 = _boulderPlacementSpots[j].position.X;
                if (num4 > x2)
                {
                    num4 = x2;
                }
                if (num5 < x2)
                {
                    num5 = x2;
                }
            }
            if (num4 > position.X)
            {
                num4 = position.X;
            }
            if (num5 < position.X)
            {
                num5 = position.X;
            }
            _wirePlacementSpots.Add(new WirePlacementAttempt(new Point(num4, num3 - 1), 1, 0, num5 - num4));
            _wirePlacementSpots.Add(new WirePlacementAttempt(position, 0, -1, 7));
        }

        private void FindBoulderTrapSpot(Point position)
        {
            int x = position.X;
            int y = position.Y;
            for (int i = 0; i < 50; i++)
            {
                if (layer.Cell(x, y - i).HasTile)
                {
                    PlaceBoulderTrapSpot(new Point(x, y - i), i);
                    break;
                }
            }
        }

        private void PlaceBoulderTrapSpot(Point position, int yPush)
        {
            int[] array = new int[layer._lateSolid.Length];
            for (int i = position.X; i < position.X + 2; i++)
            {
                for (int j = position.Y - 4; j <= position.Y; j++)
                {
                    TileSnapshot tile = layer.Cell(i, j);
                    if (tile.HasTile && !layer._settings.StructureRules.IsFrameImportant(tile.TileType) && layer._lateSolid[tile.TileType])
                    {
                        array[tile.TileType]++;
                    }
                    if ((tile.HasTile && !layer._lateInput.Clearable[tile.TileType]) || (tile.HasTile && layer.Micro._microTiles.ContainerTiles[tile.TileType]))
                    {
                        return;
                    }
                }
            }
            for (int k = position.X - 1; k < position.X + 2 + 1; k++)
            {
                for (int l = position.Y - 4 - 1; l <= position.Y - 4 + 2; l++)
                {
                    TileSnapshot tile2 = layer.Cell(k, l);
                    if (!tile2.HasTile || layer.Micro._microTiles.ContainerTiles[tile2.TileType])
                    {
                        return;
                    }
                }
            }
            int num = 2;
            int num2 = position.X - num;
            int num3 = position.Y - 4 - num;
            int num4 = position.X + num + 1;
            int num5 = position.Y - 4 + num + 1;
            for (int m = num2; m <= num4; m++)
            {
                for (int n = num3; n <= num5; n++)
                {
                    TileSnapshot tile3 = layer.Cell(m, n);
                    if (tile3.HasTile && layer.Micro._microTiles.ContainerTiles[tile3.TileType])
                    {
                        return;
                    }
                }
            }
            int num6 = -1;
            for (int num7 = 0; num7 < array.Length; num7++)
            {
                if (num6 == -1 || array[num6] < array[num7])
                {
                    num6 = num7;
                }
            }
            _boulderPlacementSpots.Add(new BoulderPlacementAttempt(position, yPush - 1, 4, num6));
        }

        private void FindDartTrapSpots(Point position)
        {
            int num = layer._random.Next(layer._settings.MicroBiomes.NumberOfDartTraps.Minimum, layer._settings.MicroBiomes.NumberOfDartTraps.Maximum + 1);
            int num2 = ((layer._random.Next(2) != 0) ? 1 : (-1));
            int steps = -1;
            for (int i = 0; i < num; i++)
            {
                bool num3 = FindDartTrapSpotSingle(position, num2);
                num2 *= -1;
                position.Y--;
                if (num3)
                {
                    steps = i;
                }
            }
            _wirePlacementSpots.Add(new WirePlacementAttempt(new Point(position.X, position.Y + num), 0, -1, steps));
        }

        private bool FindDartTrapSpotSingle(Point position, int directionX)
        {
            int x = position.X;
            int y = position.Y;
            for (int i = 0; i < 20; i++)
            {
                TileSnapshot t = layer.Cell(x + i * directionX, y);
                if ((!t.HasTile || !layer.Micro._microTiles.ContainerTiles[t.TileType]) && t.HasTile && layer._lateSolid[t.TileType])
                {
                    if (i >= 5 && !t.Actuator && !layer._settings.StructureRules.IsFrameImportant(t.TileType) && layer._lateInput.Clearable[t.TileType])
                    {
                        _dartTrapPlacementSpots.Add(new DartTrapPlacementAttempt(position, directionX, x, y, i));
                        return true;
                    }
                    return false;
                }
            }
            return false;
        }

        private void FindExplosiveTrapSpots(Point position)
        {
            int x = position.X;
            int num = position.Y + 3;
            List<int> list = new List<int>();
            if (IsGoodSpotsForExplosive(x, num))
            {
                list.Add(x);
            }
            x++;
            if (IsGoodSpotsForExplosive(x, num))
            {
                list.Add(x);
            }
            int num2 = -1;
            if (list.Count > 0)
            {
                num2 = list[layer._random.Next(list.Count)];
            }
            list.Clear();
            x += layer._random.Next(2, 6);
            int num3 = 4;
            for (int i = x; i < x + num3; i++)
            {
                if (IsGoodSpotsForExplosive(i, num))
                {
                    list.Add(i);
                }
            }
            int num4 = -1;
            if (list.Count > 0)
            {
                num4 = list[layer._random.Next(list.Count)];
            }
            x = position.X - num3 - layer._random.Next(2, 6);
            for (int j = x; j < x + num3; j++)
            {
                if (IsGoodSpotsForExplosive(j, num))
                {
                    list.Add(j);
                }
            }
            int num5 = -1;
            if (list.Count > 0)
            {
                num5 = list[layer._random.Next(list.Count)];
            }
            if (num5 != -1)
            {
                _explosivePlacementAttempt.Add(new ExplosivePlacementAttempt(new Point(num5, num)));
            }
            if (num2 != -1)
            {
                _explosivePlacementAttempt.Add(new ExplosivePlacementAttempt(new Point(num2, num)));
            }
            if (num4 != -1)
            {
                _explosivePlacementAttempt.Add(new ExplosivePlacementAttempt(new Point(num4, num)));
            }
        }

        private bool IsGoodSpotsForExplosive(int x, int y)
        {
            TileSnapshot tile = layer.Cell(x, y);
            if (tile.HasTile && layer.Micro._microTiles.ContainerTiles[tile.TileType])
            {
                return false;
            }
            if (tile.HasTile && layer._lateSolid[tile.TileType] && !layer._settings.StructureRules.IsFrameImportant(tile.TileType) && !layer._settings.StructureRules.IsSolidTop(tile.TileType))
            {
                return true;
            }
            return false;
        }

        private void ActuallyPlaceDartTrap(Point position, int directionX, int x, int y, int xPush)
        {
            ref TileSnapshot t = ref layer.Cell(x + xPush * directionX, y, true);
            t.TileType = 137;
            t.FrameY = 0;
            if (directionX == -1)
            {
                t.FrameX = 18;
            }
            else
            {
                t.FrameX = 0;
            }
            t.Slope = 0;
            t.HalfBlock = false;
            layer.SmoothFrame(x, y, true);
            PlaceWireLine(position, directionX, 0, xPush);
        }

        private void PlaceWireLine(Point start, int offsetX, int offsetY, int steps)
        {
            for (int i = 0; i <= steps; i++)
            {
                layer.Cell(start.X + offsetX * i, start.Y + offsetY * i, true).WireRed = true;
            }
        }

        private void ActuallyPlaceBoulderTrap(Point position, int yPush, int requiredHeight, int bestType)
        {
            for (int i = position.X; i < position.X + 2; i++)
            {
                for (int j = position.Y - requiredHeight; j <= position.Y + 2; j++)
                {
                    ref TileSnapshot tile = ref layer.Cell(i, j, true);
                    if (j < position.Y - requiredHeight + 2)
                    {
                        layer.ClearTrapTile(i, j);
                    }
                    else if (j <= position.Y)
                    {
                        if (!tile.HasTile)
                        {
                            tile.HasTile = true;
                            tile.TileType = (ushort)bestType;
                        }
                        tile.Slope = 0;
                        tile.HalfBlock = false;
                        tile.Actuator = true;
                        tile.WireRed = true;
                        layer.SmoothFrame(i, j, true);
                    }
                    else
                    {
                        layer.ClearTrapTile(i, j);
                    }
                }
            }
            int num = position.X + 1;
            int num2 = position.Y - requiredHeight + 1;
            int num3 = 3;
            int num4 = num - num3;
            int num5 = num2 - num3;
            int num6 = num + num3 - 1;
            int num7 = num2 + num3 - 1;
            for (int k = num4; k <= num6; k++)
            {
                for (int l = num5; l <= num7; l++)
                {
                    if (layer.Cell(k, l).TileType != 138)
                    {
                        layer.Cell(k, l, true).TileType = 1;
                    }
                }
            }
            PlaceMicroObject(num, num2, 138);
            PlaceWireLine(position, 0, 1, yPush);
        }

        private void ActuallyPlaceExplosive(Point position)
        {
            ref TileSnapshot tile = ref layer.Cell(position.X, position.Y, true);
            tile.TileType = 141;
            tile.FrameX = (tile.FrameY = 0);
            tile.Slope = 0;
            tile.HalfBlock = false;
            layer.SmoothFrame(position.X, position.Y, true);
            if (tile.HasTile && !layer.CoastalSupport(position.X, position.Y + 1))
                layer.KillPileNeighbor(position.X, position.Y);
        }

        internal bool PlaceMicroEnchantedSword(Point origin)
        {
            if (ScanMicroMaterials(origin).DirtAndStone < 1250)
            {
                return false;
            }
            Point result;
            bool flag = FindMicro(origin, 0, -1, 1000, MicroSearch.AirColumn, out result);
            if (FindMicro(origin, 0, -1, origin.Y - result.Y, MicroSearch.Sand, out _))
            {
                return false;
            }
            if (!flag)
            {
                return false;
            }
            result.Y += 50;
            HashSet<Point> shapeData = new();
            HashSet<Point> shapeData2 = new();
            Point val = default;
            val = new Point(origin.X, origin.Y + 20);
            Point val2 = default;
            val2 = new Point(origin.X, origin.Y + 30);
            double num = 0.8 + layer._random.NextDouble() * 0.5;
            if (!CanPlaceMicro(new Rectangle(val.X - (int)(20.0 * num), val.Y - 20, (int)(40.0 * num), 40), chestOverride: false))
            {
                return false;
            }
            if (!CanPlaceMicro(new Rectangle(origin.X, result.Y + 10, 1, origin.Y - result.Y - 9), 2, false))
            {
                return false;
            }
            layer._structureBounds = new Rectangle(origin.X, origin.Y, 1, 1);
            MicroDisk(val, 20, (x, y) =>
            {
                MicroBlotches(x, y, 2, 2, 2, 2, 0.4, (col, row) =>
                {
                    MicroClearTile(col, row, true);
                    shapeData.Add(new Point(col, row));
                });
            }, true, num);
            MicroMound(val2, 14, 14, (x, y) =>
            {
                MicroBlotches(x, y, 2, 1, 2, 1, 0.8, (col, row) =>
                {
                    MicroSetTile(col, row, 0, false);
                    layer.MicroActions.MicroFrames(col, row, true);
                    shapeData2.Add(new Point(col, row));
                });
            });
            shapeData.ExceptWith(shapeData2);
            VisitMicroCells(shapeData, (x, y) =>
            {
                MicroSetTile(x, y, 2, false);
                layer.MicroActions.MicroFrames(x, y, true);
            }, true);
            VisitMicroCells(shapeData, (x, y) =>
            {
                if (x < val.X - 40 || x > val.X + 40 || y < val.Y || y > val.Y + 40) return;
                if (layer.Cell(x, y).HasTile) return;
                layer.Cell(x, y, true).LiquidType = (ushort)LiquidID.Water;
                layer.Cell(x, y, true).LiquidAmount = byte.MaxValue;
            });
            VisitMicroCells(shapeData, (x, y) =>
            {
                MicroWall(x, y, 68);
                if (!layer.Cell(x, y).HasTile || layer.Cell(x, y).TileType is not (2)) return;
                y += 1;
                int length = layer._random.Next(3, 6);
                for (int i = 0; i < length && !layer.Cell(x, y + i).HasTile; i++)
                {
                    ref TileSnapshot vine = ref layer.Cell(x, y + i, true);
                    vine.TileType = 382;
                    vine.HasTile = true;
                }
            });
            if (layer._random.NextDouble() <= layer._settings.MicroBiomes.ChanceOfEntrance || layer._settings.Anniversary)
            {
                HashSet<Point> data = new();
                MicroRectangle(new Point(origin.X, result.Y + 10), 1, origin.Y - result.Y - 9, (x, y) =>
                {
                    MicroBlotches(x, y, 2, 2, 2, 2, 0.2, (col, row) =>
                    {
                        if (layer.Cell(col, row).HasTile && layer.Cell(col, row).TileType is (191 or 192)) return;
                        MicroClearTile(col, row, false);
                        data.Add(new Point(col, row));
                        for (int dx = -1; dx <= 1; dx++)
                            for (int dy = -1; dy <= 1; dy++)
                                if (layer.Cell(col + dx, row + dy).HasTile && layer.Cell(col + dx, row + dy).TileType == 53)
                                {
                                    MicroSetTile(col + dx, row + dy, 397, false);
                                    data.Add(new Point(col + dx, row + dy));
                                }
                    });
                });
                VisitMicroCells(data, (x, y) =>
                {
                    layer.MicroActions.MicroFrames(x, y, true);
                });
            }
            if (layer._random.NextDouble() <= layer._settings.MicroBiomes.ChanceOfRealSword)
            {
                PlaceMicroObject(val2.X, val2.Y - 15, 187, 17);
            }
            else
            {
                PlaceMicroObject(val2.X, val2.Y - 15, 186, 15);
            }
            VisitMicroCells(shapeData2, (x, y) =>
            {
                y += -1;
                if (!layer.Cell(x, y).HasTile || layer.Cell(x, y).TileType is not (2)) return;
                y += -1;
                if (!layer.Cell(x, y).HasTile && !layer.Cell(x, y - 1).HasTile)
                {
                    if (layer._random.Next(2) == 0) layer.PlaceGroundPlant((x, y), 3);
                    else PlaceMicroObject(x, y, 73);
                }
            });
            RegisterMicroArea(origin, new Rectangle(val.X - (int)(20.0 * num), val.Y - 20, (int)(40.0 * num), 40), 10, true);
            return true;
        }

        internal bool PlaceMicroLavaTrap(int x, int y)
        {
            const int LavaRadius = 5, RequiredLava = 50, LavaWidth = 2 * LavaRadius + 1;
            const int WireRadius = 20, MaxDrop = 40, MinClearance = 4;
            ref readonly TileSnapshot origin = ref layer.Cell(x, y);
            if (origin.HasTile || origin.LiquidAmount < byte.MaxValue || origin.LiquidType != LiquidID.Lava)
            {
                return false;
            }

            int lava = 0, remaining = LavaWidth * LavaWidth;
            for (int col = x - LavaRadius; col <= x + LavaRadius; col++)
            {
                int row = y - LavaRadius;
                while (row <= y + LavaRadius)
                {
                    ReadOnlySpan<TileSnapshot> cells = layer.ReadStoneColumn(col, row, y + LavaRadius - row + 1);
                    // 结果已确定时仍按原顺序取得后续列段，保留首次读块的候选登记。
                    if (lava < RequiredLava && lava + remaining >= RequiredLava)
                    {
                        foreach (ref readonly TileSnapshot cell in cells)
                            if (cell.LiquidType == LiquidID.Lava && !cell.HasTile && cell.LiquidAmount == byte.MaxValue) lava++;
                    }
                    remaining -= cells.Length;
                    row += cells.Length;
                }
            }
            if (lava < RequiredLava)
            {
                return false;
            }

            int bottom = layer._settings.Height - 200;
            int probeY = y;
            ref readonly TileSnapshot probe = ref origin;
            while (!probe.HasTile)
            {
                probeY++;
                if (probeY > bottom) return false;
                probe = ref layer.Cell(x, probeY);
            }
            if (!layer.LateSolid(probe.TileType) || layer._settings.StructureRules.IsSolidTop(probe.TileType))
            {
                return false;
            }
            int ceilingTop = probeY;
            for (int col = x - WireRadius; col <= x + WireRadius; col++)
            {
                int row = ceilingTop - WireRadius;
                while (row <= ceilingTop + WireRadius)
                {
                    ReadOnlySpan<TileSnapshot> cells = layer.ReadStoneColumn(col, row, ceilingTop + WireRadius - row + 1);
                    foreach (ref readonly TileSnapshot cell in cells)
                        if (cell.WireRed) return false;
                    row += cells.Length;
                }
            }

            ushort ceilingType;
            do
            {
                ceilingType = probe.TileType;
                probeY++;
                if (probeY > bottom) return false;
                probe = ref layer.Cell(x, probeY);
            }
            while (probe.HasTile && layer.LateSolid(probe.TileType) && !layer._settings.StructureRules.IsSolidTop(probe.TileType));
            if (layer.Micro._microTiles.DungeonTiles[ceilingType] || ceilingType is 225 or 226)
            {
                return false;
            }
            // 母本从空隙第二格起检查液量，包含最终支撑格。
            int gapTop = probeY;
            while (!probe.HasTile)
            {
                probeY++;
                if (probeY > bottom) return false;
                probe = ref layer.Cell(x, probeY);
                if (probe.LiquidAmount > 0) return false;
            }
            if (!layer.LateSolid(probe.TileType) || layer._settings.StructureRules.IsSolidTop(probe.TileType) || probe.TileType == 162)
            {
                return false;
            }
            int plateY = probeY - 1;
            if (plateY - ceilingTop > MaxDrop || plateY - gapTop < MinClearance)
            {
                return false;
            }
            ref TileSnapshot floor = ref layer.Cell(x, probeY, true);
            floor.Slope = 0;
            floor.HalfBlock = false;
            PlaceMicroObject(x, plateY, 135, 7);
            for (int row = ceilingTop; row <= plateY; row++)
            {
                ref TileSnapshot wired = ref layer.Cell(x, row, true);
                wired.WireRed = true;
                if (row >= gapTop) continue;
                wired.Slope = 0;
                wired.HalfBlock = false;
                wired.Actuator = true;
            }
            return true;
        }

        internal void PlaceMahoganyTrees()
        {
            TerrainRegionSettings settings = layer._settings;
            (int Min, int Max) quota = settings.MicroBiomes.LivingTreeCount.Bounds(settings);
            int top = layer._region._worldSurface + MahoganyTopInset;
            int bottom = settings.Height - MahoganyBottomInset;
            // 保护框以地面左端而非采样点为中心，先裁掉不可能通过 CanPlace 的范围。
            const int first = MahoganyFloorOffset + MahoganyProtectionHalfWidth;
            int width = settings.Width - 2 * MahoganyProtectionHalfWidth;
            Random previous = layer.Random;
            try
            {
                foreach (MahoganySource source in MahoganySources((settings.Seed, settings.Width), (layer.RegionOriginX, settings.Width)))
                {
                    int remaining = source.Quota(quota);
                    if (remaining == 0) continue;
                    foreach (PlantPlacement.Trial trial in source.Trials(width, first))
                    {
                        layer.SelectEventColumn(trial.X);
                        int y = trial.Row(top, bottom);
                        if (!PlaceMicroMahoganyTree(new Point(trial.X, y), trial)) continue;
                        remaining--;
                        if (remaining == 0) break;
                    }
                }
            }
            finally
            {
                layer.Random = previous;
            }
        }

        internal bool PlaceMicroMahoganyTree(Point origin, PlantPlacement.Trial? proposal = null)
        {
            if (!FindMahoganySite(origin, out MahoganySite site)) return false;
            Point result = site.Floor;
            if (!CanPlaceMicro(new Rectangle(result.X - MahoganyProtectionHalfWidth, result.Y - 60, 2 * MahoganyProtectionHalfWidth, 90)))
            {
                return false;
            }
            // 普通世界在材料判定后才需要随机流；醉酒世界的豁免抽取必须先于扫描。
            bool drunk = layer._settings.Drunk;
            if (drunk && proposal.HasValue) layer.Random = proposal.Value.RandomForShape();
            if (!drunk || layer._random.Next(50) > 0)
            {
                MicroMaterials materials = ScanMicroMaterials(result);
                int jungle = materials.Mud + materials.JungleGrass;
                if (materials.Snow > jungle || materials.DirtAndStone > jungle || jungle < 50) return false;
            }
            if (!drunk && proposal is { } candidate) layer.Random = candidate.RandomForShape();
            // 根最多走51步，笔刷向右最多再扩3格。内部树不会因越界回滚，直接走母本写入路径。
            const int reach = 51 + 3 + MahoganyField.FrameBorder;
            if (proposal.HasValue && (result.X < reach || result.X >= layer._settings.Width - reach))
            {
                MahoganyField field = new(layer, site);
                bool placed = new Placement(field).GrowMahogany(site);
                field.Finish(placed);
                if (!placed) return false;
            }
            else GrowMahogany(site);
            Point anchor = site.Anchor;
            layer.PlaceStructureChest(anchor.X, anchor.Y - 1, layer._random.Next(4) != 0 ? MicroJungleItem() : 0, 10);
            RegisterMicroArea(anchor, new Rectangle(result.X - MahoganyProtectionHalfWidth, result.Y - 30, 2 * MahoganyProtectionHalfWidth, 60), 0, true, StructureType.MahoganyTree);
            return true;
        }

        private bool GrowMahogany(MahoganySite site)
        {
            (Point result, Point result2) = site;
            const int border = MahoganyField.FrameBorder;
            bool fits = true;
            layer._structureBounds = new Rectangle(site.Anchor, new Size(1, 1));
            int num3 = (result.Y - result2.Y - 9) / 5;
            int num4 = num3 * 5;
            int num5 = 0;
            double num6 = layer._random.NextDouble() + 1.0;
            double num7 = layer._random.NextDouble() + 2.0;
            if (layer._random.Next(2) == 0)
            {
                num7 = 0.0 - num7;
            }
            for (int i = 0; i < num3; i++)
            {
                int num8 = (int)(Math.Sin((double)(i + 1) / 12.0 * num6 * 3.1415927410125732) * num7);
                int num9 = ((num8 < num5) ? (num8 - num5) : 0);
                MicroRectangle(new Point(result.X + num5 + num9, result.Y - (i + 1) * 5), 6 + Math.Abs(num8 - num5), 7, (x, y) =>
                {
                    if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType is (21 or 467 or 226 or 237)) return;
                    if (layer.Cell(x, y).WallType is 87) return;
                    layer.Cell(x, y, true).WallType = 0;
                    MicroSetTile(x, y, 383, false);
                    layer.MicroActions.MicroFrames(x, y, false);
                });
                MicroRectangle(new Point(result.X + num5 + num9 + 2, result.Y - (i + 1) * 5), 2 + Math.Abs(num8 - num5), 5, (x, y) =>
                {
                    if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType is (21 or 467 or 226 or 237)) return;
                    if (layer.Cell(x, y).WallType is 87) return;
                    MicroClearTile(x, y, true);
                    MicroWall(x, y, 78);
                });
                MicroRectangle(new Point(result.X + num5 + 2, result.Y - i * 5), 2, 2, (x, y) =>
                {
                    if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType is (21 or 467 or 226 or 237)) return;
                    if (layer.Cell(x, y).WallType is 87) return;
                    MicroClearTile(x, y, true);
                    MicroWall(x, y, 78);
                });
                num5 = num8;
            }
            int num10 = 6;
            if (num7 < 0.0)
            {
                num10 = 0;
            }
            List<Point> list = new List<Point>();
            for (int j = 0; j < 2; j++)
            {
                double num11 = ((double)j + 1.0) / 3.0;
                int num12 = num10 + (int)(Math.Sin((double)num3 * num11 / 12.0 * num6 * 3.1415927410125732) * num7);
                double num13 = layer._random.NextDouble() * 0.7853981852531433 - 0.7853981852531433 - 0.2;
                if (num10 == 0)
                {
                    num13 -= 1.5707963705062866;
                }
                MicroBranch(new Point(result.X + num12, result.Y - (int)((double)(num3 * 5) * num11)), num13, layer._random.Next(12, 16), list, (x, y) =>
                {
                    if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType is (21 or 467 or 226 or 237)) return;
                    if (layer.Cell(x, y).WallType is 87) return;
                    MicroSetTile(x, y, 383, false);
                    layer.MicroActions.MicroFrames(x, y, true);
                });
                num10 = 6 - num10;
            }
            int num14 = (int)(Math.Sin((double)num3 / 12.0 * num6 * 3.1415927410125732) * num7);
            MicroBranch(new Point(result.X + 6 + num14, result.Y - num4), -0.6853981852531433, layer._random.Next(16, 22), list, (x, y) =>
            {
                if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType is (21 or 467 or 226 or 237)) return;
                if (layer.Cell(x, y).WallType is 87) return;
                MicroSetTile(x, y, 383, false);
                layer.MicroActions.MicroFrames(x, y, true);
            });
            MicroBranch(new Point(result.X + num14, result.Y - num4), -2.45619455575943, layer._random.Next(16, 22), list, (x, y) =>
            {
                if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType is (21 or 467 or 226 or 237)) return;
                if (layer.Cell(x, y).WallType is 87) return;
                MicroSetTile(x, y, 383, false);
                layer.MicroActions.MicroFrames(x, y, true);
            });
            foreach (Point item in list)
            {
                MicroDisk(item, 4, (x, y) =>
                {
                    MicroBlotches(x, y, 4, 2, 4, 2, 0.3, (col, row) =>
                    {
                        if (layer is MahoganyField && (col < border || col >= layer._settings.Width - border))
                        {
                            fits = false;
                            return;
                        }
                        if (layer.Cell(col, row).HasTile && layer.Cell(col, row).TileType is (383 or 21 or 467 or 226 or 237)) return;
                        if (layer.Cell(col, row).WallType is 78 or 87) return;
                        MicroSetTile(col, row, 384, false);
                        layer.MicroActions.MicroFrames(col, row, true);
                    });
                });
            }
            for (int k = 0; k < 4; k++)
            {
                double angle = (double)k / 3.0 * 2.0 + 0.57075;
                MicroRoot(result, angle, layer._random.Next(40, 60), (x, y) =>
                {
                    if (layer is MahoganyField && (x < border || x >= layer._settings.Width - border))
                    {
                        fits = false;
                        return;
                    }
                    if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType is (21 or 467 or 226 or 237)) return;
                    if (layer.Cell(x, y).WallType is 87) return;
                    MicroSetTile(x, y, 383, true);
                });
            }
            return fits;
        }

        internal bool PlaceMicroMiningExplosives(Point origin)
        {
            Point candidate = origin;
            if (layer.MicroActions.MicroSolidTile(origin.X, origin.Y))
            {
                return false;
            }
            if (layer.Cell(origin.X, origin.Y).WallType == 216 || layer.Cell(origin.X, origin.Y).WallType == 187)
            {
                return false;
            }
            ushort type = (ushort)(layer._random.Next(4) switch { 0 => layer._settings.Gold, 1 => layer._settings.Silver, 2 => layer._settings.Iron, _ => layer._settings.Copper });
            double num = layer._random.NextDouble() * 2.0 - 1.0;
            if (!FindMicro(origin, num > 0.0 ? 1 : -1, 0, 40, MicroSearch.Solid, out origin))
            {
                return false;
            }
            if (!FindMicro(origin, 0, 1, 80, MicroSearch.Solid, out origin))
            {
                return false;
            }
            HashSet<Point> shapeData = new();
            int obj = 0;
            int obj2 = 0;
            MicroOreRunner(origin, num, shapeData, (x, y) =>
            {
                MicroBlotches(x, y, 2, 2, 2, 2, 0.3, (col, row) =>
                {
                    obj++;
                    if (!layer.MicroActions.MicroSolidOrSloped(in layer.Cell(col, row))) return;
                    obj2++;
                });
            });
            if (obj2 < obj / 2)
            {
                return false;
            }
            Rectangle area = default;
            area = new Rectangle(origin.X - 15, origin.Y - 10, 30, 20);
            if (!CanPlaceMicro(area))
            {
                return false;
            }
            layer._structureBounds = new Rectangle(candidate.X, candidate.Y, 1, 1);
            VisitMicroCells(shapeData, (x, y) =>
            {
                MicroSetTile(x, y, type, true);
            });
            MicroDisk(new Point(origin.X - (int)(num * -5.0), origin.Y - 5), 5, (x, y) =>
            {
                MicroBlotches(x, y, 2, 2, 2, 2, 0.3, (col, row) =>
                {
                    MicroClearTile(col, row, true);
                });
            });
            Point result;
            int num2 = 1 & (FindMicro(new Point(origin.X - ((num > 0.0) ? 3 : (-3)), origin.Y - 3), 0, 1, 10, MicroSearch.Solid, out result) ? 1 : 0);
            int num3 = ((layer._random.Next(4) == 0) ? 3 : 7);
            if (((uint)num2 & (FindMicro(new Point(origin.X - ((num > 0.0) ? (-num3) : num3), origin.Y - 3), 0, 1, 10, MicroSearch.Solid, out Point result2) ? 1u : 0u)) == 0)
            {
                return false;
            }
            result.Y--;
            result2.Y--;
            ref TileSnapshot tile = ref layer.Cell(result.X, result.Y + 1, true);
            tile.Slope = 0;
            tile.HalfBlock = false;
            for (int i = -1; i <= 1; i++)
            {
                MicroClearTile(result2.X + i, result2.Y);
                ref TileSnapshot tile2 = ref layer.Cell(result2.X + i, result2.Y + 1, true);
                if (!layer.MicroActions.MicroSolidOrSloped(in layer.Cell(result2.X + i, result2.Y + 1)))
                {
                    tile2 = new TileSnapshot { HasTile = true, TileType = 1, WallType = tile2.WallType };
                }
                tile2.Slope = 0;
                tile2.HalfBlock = false;
                layer.MicroActions.MicroFrames(result2.X + i, result2.Y + 1, true);
            }
            PlaceMicroObject(result.X, result.Y, 141);
            PlaceMicroObject(result2.X, result2.Y, 411);
            for (int x = Math.Min(result.X, result2.X); x <= Math.Max(result.X, result2.X); x++) layer.Cell(x, result.Y, true).WireRed = true;
            for (int y = Math.Min(result.Y, result2.Y); y <= Math.Max(result.Y, result2.Y); y++) layer.Cell(result2.X, y, true).WireRed = true;
            RegisterMicroArea(candidate, area, 5, true);
            return true;
        }

        // 地面需要六列同时为实。任一列断开时，直到该列下次命中之前的行都不可能落地。
        private bool FindMahoganySite(Point origin, out MahoganySite site)
        {
            const int margin = 10;
            int x = origin.X - MahoganyFloorOffset;
            int y = Math.Max(margin, origin.Y);
            int bottom = Math.Min(layer._settings.Height - margin, origin.Y + MahoganyFloorDepth);
            int floor = -1;
            int right = x + MahoganyFloorWidth;
            int col = x;
            if (x < margin || right > layer._settings.Width - margin) bottom = y;
            while (y < bottom)
            {
                ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(col, y, bottom - y);
                int skip = 0;
                foreach (ref readonly TileSnapshot tile in column)
                {
                    if (tile.HasTile && layer.LateSolid(tile.TileType)) break;
                    skip++;
                }
                y += skip;
                if (skip == column.Length) continue;
                int knownSolid = col;
                for (col = x; col < right; col++)
                {
                    if (col == knownSolid) continue;
                    ref readonly TileSnapshot next = ref layer.Cell(col, y);
                    if (!next.HasTile || !layer.LateSolid(next.TileType)) break;
                }
                if (col < right)
                {
                    // 失败列在本行必空，下一页段从下一行开始，不重复探测同一格。
                    y++;
                    continue;
                }
                floor = y;
                break;
            }

            // 逐页向上，只找比当前顶面更近的实格。净高不足不能越过它继续找。
            int ceiling = -1;
            int start = floor - MahoganyCeilingOffset;
            int end = Math.Max(margin, start - MahoganyCeilingDepth);
            while (start >= end && ceiling < 0)
            {
                int top = Math.Max(end, start - layer._rowIndex[start].Cell);
                for (col = x; col < right && floor - ceiling >= MahoganyClearance; col++)
                {
                    int first = Math.Max(top, ceiling + 1);
                    if (first > start) break;
                    ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(col, first, start - first + 1);
                    for (int i = column.Length - 1; i >= 0; i--)
                    {
                        ref readonly TileSnapshot tile = ref column[i];
                        if (!tile.HasTile || !layer.LateSolid(tile.TileType)) continue;
                        ceiling = first + i;
                        break;
                    }
                }
                start = top - 1;
            }
            site = new MahoganySite(new Point(x, floor), new Point(x, ceiling));
            return ceiling >= 0 && floor - ceiling >= MahoganyClearance;
        }

        private enum MicroSearch { Solid, Sand, AirColumn }

        private bool FindMicro(Point origin, int dx, int dy, int distance, MicroSearch condition, out Point result)
        {
            result = new Point(int.MaxValue, int.MaxValue);
            bool air = condition == MicroSearch.AirColumn;
            bool sand = condition == MicroSearch.Sand;
            int margin = sand ? 0 : 10;
            int right = layer._settings.Width - margin, bottom = layer._settings.Height - margin;
            int length = air ? 50 : 1;
            for (int step = 0; step < distance; step++)
            {
                int x = origin.X + step * dx, y = origin.Y + step * dy;
                bool hit = false;
                for (int offset = 0; offset < length; offset++)
                {
                    int col = air ? x : x + offset, row = air ? y + offset : y;
                    hit = col >= margin && row >= margin && col < right && row < bottom;
                    if (hit)
                    {
                        ref readonly TileSnapshot tile = ref layer.Cell(col, row);
                        hit = tile.HasTile && (sand ? tile.TileType == TileID.Sand : layer.LateSolid(tile.TileType));
                    }
                    if (hit) break;
                }
                if (hit != air)
                {
                    result = new Point(x, y);
                    break;
                }
            }
            return result.X != int.MaxValue;
        }

        private static void MicroRectangle(Point start, int width, int height, Action<int, int> visit)
        {
            for (int x = start.X; x < start.X + width; x++)
                for (int y = start.Y; y < start.Y + height; y++) visit(x, y);
        }

        private static void MicroDisk(Point center, int radius, Action<int, int> visit, bool slime = false, double scale = 1.0)
        {
            int square = (radius + 1) * (radius + 1);
            int bottom = slime ? (int)(radius * 0.5) - 1 : radius;
            for (int dy = -radius; dy <= bottom; dy++)
            {
                double offset = slime && dy > 0 ? dy * 2.0 : dy;
                int half = (int)Math.Min(radius * scale, scale * Math.Sqrt(square - offset * offset));
                for (int x = center.X - half; x <= center.X + half; x++) visit(x, center.Y + dy);
            }
        }

        private static void MicroMound(Point origin, int width, int height, Action<int, int> visit)
        {
            for (int dx = -width; dx <= width; dx++)
            {
                int column = Math.Min(height, (int)(-(height + 1.0) / (width * width) * (dx + width) * (dx - width)));
                for (int dy = 0; dy < column; dy++) visit(origin.X + dx, origin.Y - dy);
            }
        }

        private void MicroBlotches(int x, int y, int left, int up, int right, int down, double chance, Action<int, int> visit)
        {
            layer._random.NextDouble();
            if (layer._random.NextDouble() < chance)
            {
                int x0 = layer._random.Next(1 - left, 1), x1 = layer._random.Next(right);
                int y0 = layer._random.Next(1 - up, 1), y1 = layer._random.Next(down);
                for (int dx = x0; dx <= x1; dx++)
                    for (int dy = y0; dy <= y1; dy++) visit(x + dx, y + dy);
            }
            else visit(x, y);
        }

        private static void VisitMicroCells(HashSet<Point> cells, Action<int, int> visit, bool outline = false)
        {
            foreach (Point point in cells)
            {
                bool edge = !outline;
                for (int x = point.X - 1; !edge && x <= point.X + 1; x++)
                    for (int y = point.Y - 1; !edge && y <= point.Y + 1; y++) edge = !cells.Contains(new Point(x, y));
                if (edge) visit(point.X, point.Y);
            }
        }

        private struct MicroMaterials
        {
            internal int DirtAndStone, Mud, JungleGrass, Snow, Hive;
        }

        private MicroMaterials ScanMicroMaterials(Point center)
        {
            const int radius = 25;
            MicroMaterials counts = default;
            int bottom = center.Y + radius;
            for (int x = center.X - radius; x < center.X + radius; x++)
            for (int y = center.Y - radius; y < bottom;)
            {
                ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(x, y, bottom - y);
                y += column.Length;
                foreach (ref readonly TileSnapshot tile in column)
                {
                    if (!tile.HasTile) continue;
                    switch (tile.TileType)
                    {
                        case TileID.Dirt or TileID.Stone: counts.DirtAndStone++; break;
                        case TileID.Mud: counts.Mud++; break;
                        case TileID.JungleGrass: counts.JungleGrass++; break;
                        case TileID.SnowBlock: counts.Snow++; break;
                        case TileID.Hive: counts.Hive++; break;
                    }
                }
            }
            return counts;
        }

        private void MicroOreRunner(Point origin, double vx, HashSet<Point> output, Action<int, int> visit)
        {
            double x = origin.X, y = origin.Y, vy = 1, steps = 20;
            while (steps > 0)
            {
                double strength = 10 * (steps / 20);
                steps--;
                int left = Math.Max(1, (int)(x - strength * 0.5));
                int top = Math.Max(1, (int)(y - strength * 0.5));
                int right = Math.Min(layer._settings.Width, (int)(x + strength * 0.5));
                int bottom = Math.Min(layer._settings.Height, (int)(y + strength * 0.5));
                for (int col = left; col < right; col++)
                    for (int row = top; row < bottom; row++)
                        if (Math.Abs(col - x) + Math.Abs(row - y) < strength * 0.5 * (1.0 + layer._random.Next(-10, 11) * 0.015))
                        {
                            output.Add(new Point(col, row));
                            visit(col, row);
                        }
                steps--;
                x += vx; y += vy;
                x += vx; y += vy;
                vx += layer._random.NextDouble() - 0.5; vy += layer._random.NextDouble() - 0.5;
                vx = Math.Clamp(vx + (layer._random.NextDouble() - 0.5), -1, 1);
                vy = Math.Clamp(vy + (layer._random.NextDouble() - 0.5), -1, 1);
            }
        }

        private void MicroRoot(Point origin, double initial, int distance, Action<int, int> visit)
        {
            double x = origin.X, y = origin.Y, angle = initial;
            const double vertical = 1.5707963705062866;
            for (int step = 0; step < distance * 0.85; step++)
            {
                double t = (double)step / distance;
                int size = (int)(4.0 - 3.0 * t);
                x += Math.Cos(angle); y += Math.Sin(angle);
                angle += (double)(float)layer._random.NextDouble() - 0.5 + (float)layer._random.NextDouble() * (initial - vertical) * 0.1 * (1 - t);
                double spread = 2 * (1 - 0.5 * t);
                angle = angle * 0.4 + 0.45 * Math.Clamp(angle, initial - spread, initial + spread) + (initial + (vertical - initial) * t) * 0.15;
                for (int dx = 0; dx < size; dx++)
                    for (int dy = 0; dy < size; dy++) visit((int)x + dx, (int)y + dy);
            }
        }

        private void MicroBranch(Point origin, double angle, int distance, List<Point> ends, Action<int, int> visit)
        {
            int dx = (int)(Math.Cos(angle) * distance), dy = (int)(Math.Sin(angle) * distance);
            double length = Math.Sqrt(dx * dx + dy * dy);
            int size = (int)(length / 6.0), forks = (int)(length / 8.0);
            Point tip = new(origin.X + dx, origin.Y + dy);
            ends.Add(tip);
            Segment(origin, tip, size);
            for (int i = 0; i < forks; i++)
            {
                double t = (i + 1.0) / (forks + 1.0);
                int x = (int)(t * dx), y = (int)(t * dy);
                double rotation = (layer._random.NextDouble() * 0.5 + 1) * (layer._random.Next(2) != 0 ? 1 : -1);
                double c = Math.Cos(rotation), s = Math.Sin(rotation);
                Point end = new(origin.X + x + (int)(((dx - x) * c - (dy - y) * s) * 0.75), origin.Y + y + (int)(((dx - x) * s + (dy - y) * c) * 0.75));
                ends.Add(end);
                Segment(new Point(origin.X + x, origin.Y + y), end, size - 1);
            }
            void Segment(Point start, Point end, int width)
            {
                width = Math.Max(1, width);
                for (int x = -(width >> 1); x < width - (width >> 1); x++)
                    for (int y = -(width >> 1); y < width - (width >> 1); y++) Plot(start.X + x, start.Y + y, end.X, end.Y);
            }
            void Plot(int x0, int y0, int x1, int y1)
            {
                if (x0 == x1 && y0 == y1) visit(x0, y0);
                bool steep = Math.Abs(y1 - y0) > Math.Abs(x1 - x0);
                if (steep) { (x0, y0) = (y0, x0); (x1, y1) = (y1, x1); }
                int span = Math.Abs(x1 - x0), rise = Math.Abs(y1 - y0), error = span / 2, y = y0;
                int sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1;
                for (int x = x0; x != x1; x += sx)
                {
                    visit(steep ? y : x, steep ? x : y);
                    error -= rise;
                    if (error < 0)
                    {
                        y += sy;
                        visit(steep ? y : x, steep ? x : y);
                        error += span;
                    }
                }
            }
        }

        internal bool PlaceMicroThinIce(Point origin)
        {
            MicroMaterials materials = ScanMicroMaterials(origin);
            if (materials.Hive > 0 || materials.Snow <= materials.Mud || materials.Snow <= materials.DirtAndStone)
                return false;
            layer._structureBounds = new Rectangle(origin.X, origin.Y, 1, 1);
            int num4 = 0;
            for (int num5 = layer._random.Next(10, 15); num5 > 5; num5--)
            {
                int num6 = layer._random.Next(-5, 5);
                MicroDisk(new Point(origin.X + num6, origin.Y + num4), num5, (x, y) =>
                {
                    MicroBlotches(x, y, 4, 4, 4, 4, 0.3, (col, row) =>
                    {
                        if (!layer.Cell(col, row).HasTile || layer.Cell(col, row).TileType is not (147 or 161 or 224 or 0 or 1)) return;
                        MicroSetTile(col, row, 162, true);
                    });
                });
                MicroDisk(new Point(origin.X + num6, origin.Y + num4), num5, (x, y) =>
                {
                    MicroBlotches(x, y, 4, 4, 4, 4, 0.3, (col, row) =>
                    {
                        if (layer.Cell(col, row).LiquidAmount == 0) return;
                        if (layer.Cell(col, row).HasTile && layer.Cell(col, row).TileType is (21 or 467 or 226 or 237)) return;
                        MicroSetTile(col, row, 162, true);
                        layer.Cell(col, row, true).LiquidType = (ushort)LiquidID.Water;
                        layer.Cell(col, row, true).LiquidAmount = 0;
                    });
                });
                num4 += num5 - 2;
            }
            RegisterMicroArea(origin, new Rectangle(origin.X - 25, origin.Y - 25, 50, 50), 8, false);
            return true;
        }

        private bool CanPlaceMicro(Rectangle area, int padding = 0, bool? chestOverride = null)
        {
            Rectangle search = Rectangle.Inflate(area, padding, padding);
            bool valid = area.Left >= 0 && area.Top >= 0 && area.Right < layer._settings.Width && area.Bottom < layer._settings.Height && search.Left >= 0 && search.Top >= 0 && search.Right <= layer._settings.Width && search.Bottom <= layer._settings.Height;
            foreach (Rectangle occupied in Protected)
                if (occupied.IntersectsWith(search)) { valid = false; break; }
            ReadOnlySpan<bool> allowed = layer.Micro._microTiles.PlacementTiles;
            for (int x = search.Left; valid && x < search.Right; x++)
            for (int y = search.Top; valid && y < search.Bottom;)
            {
                ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(x, y, search.Bottom - y);
                y += column.Length;
                foreach (ref readonly TileSnapshot tile in column)
                {
                    if (!tile.HasTile) continue;
                    valid = tile.TileType is 21 or 467 && chestOverride.HasValue ? chestOverride.Value : allowed[tile.TileType];
                    if (!valid) break;
                }
            }
            return valid;
        }

        private void RegisterMicroArea(Point origin, Rectangle area, int padding, bool protect, StructureType type = StructureType.Custom)
        {
            Rectangle bounds = Rectangle.Inflate(area, padding, padding);
            layer.Structures.Add(bounds);
            layer.Micro.MicroStructures.Add((bounds, protect));
            if (protect) Protected.Add(bounds);
            Rectangle footprint = Rectangle.Union(bounds, Rectangle.Inflate(layer._structureBounds, 1, 1));
            layer.PlacedStructures.Add((type, origin.X, origin.Y, footprint));
        }

        private int MicroJungleItem()
        {
            int item = (layer.JungleLootIndex % 4) switch { 0 => 211, 1 => 212, 2 => 213, _ => 964 };
            if (layer._random.Next(50) == 0) item = 753;
            else if (layer._random.Next(15) == 0) item = 2292;
            else if (layer._random.Next(20) == 0) item = 3017;
            layer.JungleLootIndex++;
            return item;
        }

        private void MicroSetTile(int x, int y, ushort type, bool frame)
        {
            ref TileSnapshot tile = ref layer.StructureTile(x, y);
            // Actions.SetTile保留线、制动器和两种帧变体；液体的SkipLiquid位亦未列入Clear的掩码处理。
            tile = new TileSnapshot
            {
                HasTile = true,
                TileType = type,
                WireRed = tile.WireRed,
                WireGreen = tile.WireGreen,
                WireYellow = tile.WireYellow,
                WireBlue = tile.WireBlue,
                Actuator = tile.Actuator,
                Inactive = tile.Inactive,
                TileFrameNumber = tile.TileFrameNumber,
                WallFrameBits = (ushort)(tile.WallFrameBits & 3),
                SkipLiquid = tile.SkipLiquid
            };
            if (frame) layer.MicroActions.MicroFrames(x, y, true);
        }

        private void MicroClearTile(int x, int y, bool neighbors = false)
        {
            ref TileSnapshot tile = ref layer.StructureTile(x, y);
            tile.Slope = 0;
            tile.HasTile = tile.HalfBlock = tile.Inactive = false;
            if (neighbors)
            {
                layer.MicroActions.MicroFrame(x + 1, y, false);
                layer.MicroActions.MicroFrame(x - 1, y, false);
                layer.MicroActions.MicroFrame(x, y + 1, false);
                layer.MicroActions.MicroFrame(x, y - 1, false);
            }
        }

        private void MicroWall(int x, int y, ushort wall)
        {
            layer.StructureTile(x, y).WallType = wall;
            layer.SquareWallFrame(x, y);
            layer.SquareWallFrame(x + 1, y);
            layer.SquareWallFrame(x - 1, y);
            layer.SquareWallFrame(x, y - 1);
            layer.SquareWallFrame(x, y + 1);
        }

        private void PlaceMicroObject(int x, int y, ushort type, int style = 0)
        {
            TileSnapshot before = layer.Cell(x, y);
            if (before.HasTile && (before.TileType == 488 || type != 411 && layer.LateSolid(type))) return;
            if (layer._lateInput.ResetFrame[type] && (!before.HasTile || !layer._settings.StructureRules.IsFrameImportant(before.TileType)))
            {
                ref TileSnapshot anchor = ref layer.Cell(x, y, true);
                anchor.HalfBlock = false;
                anchor.FrameX = anchor.FrameY = 0;
            }
            int width = type switch { 186 or 187 or 215 => 3, 138 or 411 => 2, _ => 1 };
            int left = width == 1 ? x : x - 1;
            int height = width == 1 ? 1 : 2;
            bool fits = true;
            for (int col = left; col < left + width; col++)
            {
                TileSnapshot ground = layer.Cell(col, y + 1);
                if (type is not (332 or 73)) fits &= ground.HasTile && !ground.Inactive && (layer.LateSolid(ground.TileType) && ground.Slope == 0 && !ground.HalfBlock || type is (138 or 411) && layer._settings.DecorationRules.Tables[ground.TileType]);
                for (int row = y - height + 1; row <= y; row++) fits &= !layer.Cell(col, row).HasTile && (type != 215 || layer.Cell(col, row).LiquidAmount == 0);
            }
            if (fits)
                for (int col = left; col < left + width; col++)
                    for (int row = y - height + 1; row <= y; row++)
                    {
                        ref TileSnapshot part = ref layer.Cell(col, row, true);
                        part.HasTile = true;
                        part.TileType = type;
                        if (width > 1) part.FrameX = (short)(style * width * 18 + (col - left) * 18);
                        if (type is not (332 or 73)) part.FrameY = (short)((type == 135 ? style : row - y + height - 1) * 18);
                    }
            if (type is 135 or 186 or 187 or 215 or 141) layer.FramePileSquare(x, y);
            if (layer.Cell(x, y).HasTile)
            {
                if (layer._settings.StructureRules.BlocksWaterDrawing(layer.Cell(x, y).TileType)) layer.SquareWallFrame(x, y);
                layer.FramePileSquare(x, y);
            }
        }

        internal sealed class MicroTracks(PassLayer field)
        {
            private const int TrackRadius = 30, BinSize = 32;
            private readonly List<Point>?[,] _trackCells = new List<Point>?[
                (field._settings.Width + BinSize - 1) / BinSize, (field._settings.Height + BinSize - 1) / BinSize];

            private bool TrackNearby(int x, int y)
            {
                int lastX = Math.Min(field._settings.Width - 1, x + TrackRadius) / BinSize;
                int lastY = Math.Min(field._settings.Height - 1, y + TrackRadius) / BinSize;
                for (int cx = Math.Max(0, x - TrackRadius) / BinSize; cx <= lastX; cx++)
                {
                    for (int cy = Math.Max(0, y - TrackRadius) / BinSize; cy <= lastY; cy++)
                    {
                        List<Point>? tracks = _trackCells[cx, cy];
                        if (tracks == null)
                        {
                            _trackCells[cx, cy] = tracks = new();
                            int bottom = Math.Min((cy + 1) * BinSize, field._settings.Height);
                            for (int col = cx * BinSize; col < Math.Min((cx + 1) * BinSize, field._settings.Width); col++)
                            for (int row = cy * BinSize; row < bottom;)
                            {
                                ReadOnlySpan<TileSnapshot> cells = field.ReadStoneColumn(col, row, bottom - row);
                                foreach (ref readonly TileSnapshot tile in cells)
                                {
                                    if (tile.HasTile && tile.TileType == TileID.MinecartTrack) tracks.Add(new Point(col, row));
                                    row++;
                                }
                            }
                        }
                        foreach (Point track in tracks)
                            if (Math.Abs(track.X - x) <= TrackRadius && Math.Abs(track.Y - y) <= TrackRadius && IsMinecartTrack(track.X, track.Y)) return true;
                    }
                }
                return false;
            }

            private enum TrackPlacementState
            {
                Available,
                Obstructed,
                Invalid
            }

            private enum TrackSlope : sbyte
            {
                Up = -1,
                Straight,
                Down
            }

            private enum TrackMode : byte
            {
                Normal,
                Tunnel
            }
            private struct TrackHistory(int x, int y, TrackSlope slope)
            {
                public int X = x;

                public int Y = y;

                public TrackSlope Slope = slope;

                public TrackMode Mode = TrackMode.Normal;
            }

            private readonly TrackHistory[] _history = new TrackHistory[TrackCapacity];

            private readonly TrackHistory[] _rewriteHistory = new TrackHistory[25];

            private int _xDirection;

            private int _length;

            private int playerHeight = 6;

            public bool Place(Point origin, int minLength, int maxLength)
            {
                if (!FindSuitableOrigin(ref origin))
                {
                    return false;
                }
                CreateTrackStart(origin);
                if (!FindPath(minLength, maxLength))
                {
                    return false;
                }
                PlacePath();
                return true;
            }

            private void PlacePath()
            {
                bool[] array = new bool[_length];
                for (int i = 0; i < _length; i++)
                {
                    if (field._random.Next(7) == 0)
                    {
                        playerHeight = field._random.Next(5, 9);
                    }
                    for (int j = 0; j < playerHeight; j++)
                    {
                        if (field.Cell(_history[i].X, _history[i].Y - j - 1).WallType == 244)
                        {
                            field.Cell(_history[i].X, _history[i].Y - j - 1, true).WallType = 0;
                        }
                        if (field.Cell(_history[i].X, _history[i].Y - j).WallType == 244)
                        {
                            field.Cell(_history[i].X, _history[i].Y - j, true).WallType = 0;
                        }
                        if (field.Cell(_history[i].X, _history[i].Y - j + 1).WallType == 244)
                        {
                            field.Cell(_history[i].X, _history[i].Y - j + 1, true).WallType = 0;
                        }
                        if (field.Cell(_history[i].X, _history[i].Y - j).TileType == 135)
                        {
                            array[i] = true;
                        }
                        field.MicroActions.ExcavateMicroTrack(_history[i].X, _history[i].Y - j);
                    }
                }
                for (int k = 0; k < _length; k++)
                {
                    if (field._random.Next(7) == 0)
                    {
                        playerHeight = field._random.Next(5, 9);
                    }
                    TrackHistory trackHistory = _history[k];
                    field.MicroActions.SmoothMicroTrackGround(trackHistory.X, trackHistory.Y + 1);
                    field.MicroActions.SmoothMicroTrackGround(trackHistory.X, trackHistory.Y - playerHeight);
                    bool wire = field.Cell(trackHistory.X, trackHistory.Y).WireRed;
                    if (array[k] && k < _length && k > 0 && _history[k - 1].Y == trackHistory.Y && _history[k + 1].Y == trackHistory.Y)
                    {
                        field.Cell(trackHistory.X, trackHistory.Y, true) = new TileSnapshot { HasTile = true, TileType = 314, FrameX = 20, FrameY = -1 };
                        for (int col = trackHistory.X - 1; col <= trackHistory.X + 1; col++)
                            for (int row = trackHistory.Y - 1; row <= trackHistory.Y + 1; row++) field.MicroActions.MicroFrame(col, row, col == trackHistory.X && row == trackHistory.Y);
                    }
                    else
                    {
                        field.Cell(trackHistory.X, trackHistory.Y, true) = new TileSnapshot { HasTile = true, TileType = 314, WallType = field.Cell(trackHistory.X, trackHistory.Y).WallType };
                    }
                    field.Cell(trackHistory.X, trackHistory.Y, true).WireRed = wire;
                    _trackCells[trackHistory.X / BinSize, trackHistory.Y / BinSize]?.Add(new Point(trackHistory.X, trackHistory.Y));
                    if (k == 0)
                    {
                        continue;
                    }
                    for (int l = 0; l < 8; l++)
                    {
                        field.MicroActions.MicroFrames(_history[k - 1].X, _history[k - 1].Y - l, true);
                    }
                    if (k == _length - 1)
                    {
                        for (int m = 0; m < playerHeight; m++)
                        {
                            field.MicroActions.MicroFrames(trackHistory.X, trackHistory.Y - m, true);
                        }
                    }
                }
            }

            private void CreateTrackStart(Point origin)
            {
                _xDirection = ((origin.X <= field._settings.Width / 2) ? 1 : (-1));
                _length = 1;
                for (int i = 0; i < _history.Length; i++)
                {
                    _history[i] = new TrackHistory(origin.X + i * _xDirection, origin.Y + i, TrackSlope.Down);
                }
            }

            private bool FindPath(int minLength, int maxLength)
            {
                int length = _length;
                while (_length < _history.Length - 100)
                {
                    TrackSlope slope = ((_history[_length - 1].Slope != TrackSlope.Up) ? TrackSlope.Down : TrackSlope.Straight);
                    AppendToHistory(slope);
                    TrackPlacementState trackPlacementState = TryRewriteHistoryToAvoidTiles();
                    if (trackPlacementState == TrackPlacementState.Invalid)
                    {
                        break;
                    }
                    length = _length;
                    TrackPlacementState trackPlacementState2 = trackPlacementState;
                    while (trackPlacementState2 != TrackPlacementState.Available)
                    {
                        trackPlacementState2 = CreateTunnel();
                        if (trackPlacementState2 == TrackPlacementState.Invalid)
                        {
                            break;
                        }
                        length = _length;
                    }
                    if (_length >= maxLength)
                    {
                        break;
                    }
                }
                _length = Math.Min(maxLength, length);
                if (_length < minLength)
                {
                    return false;
                }
                SmoothTrack();
                return GetHistorySegmentPlacementState(0, _length) != TrackPlacementState.Invalid;
            }

            private TrackPlacementState CreateTunnel()
            {
                TrackSlope trackSlope = TrackSlope.Straight;
                int num = 10;
                TrackPlacementState trackPlacementState = TrackPlacementState.Invalid;
                int x = _history[_length - 1].X;
                int y = _history[_length - 1].Y;
                for (TrackSlope trackSlope2 = TrackSlope.Up; trackSlope2 <= TrackSlope.Down; trackSlope2++)
                {
                    TrackPlacementState trackPlacementState2 = TrackPlacementState.Invalid;
                    for (int i = 1; i < num; i++)
                    {
                        trackPlacementState2 = CalculateStateForLocation(x + i * _xDirection, y + i * (int)trackSlope2);
                        switch (trackPlacementState2)
                        {
                            default:
                                trackSlope = trackSlope2;
                                num = i;
                                trackPlacementState = trackPlacementState2;
                                break;
                            case TrackPlacementState.Obstructed:
                                continue;
                            case TrackPlacementState.Invalid:
                                break;
                        }
                        break;
                    }
                    if (trackPlacementState != TrackPlacementState.Available && trackPlacementState2 == TrackPlacementState.Obstructed && (trackPlacementState != TrackPlacementState.Obstructed || trackSlope != TrackSlope.Straight))
                    {
                        trackSlope = trackSlope2;
                        num = 10;
                        trackPlacementState = trackPlacementState2;
                    }
                }
                if (_length == 0 || !CanSlopesTouch(_history[_length - 1].Slope, trackSlope))
                {
                    RewriteSlopeDirection(_length - 1, TrackSlope.Straight);
                }
                _history[_length - 1].Mode = TrackMode.Tunnel;
                for (int j = 1; j < num; j++)
                {
                    AppendToHistory(trackSlope, TrackMode.Tunnel);
                }
                return trackPlacementState;
            }

            private void AppendToHistory(TrackSlope slope, TrackMode mode = TrackMode.Normal)
            {
                _history[_length] = new TrackHistory(_history[_length - 1].X + _xDirection, (int)_history[_length - 1].Y + (int)slope, slope);
                _history[_length].Mode = mode;
                _length++;
            }

            private TrackPlacementState TryRewriteHistoryToAvoidTiles()
            {
                int num = _length - 1;
                int num2 = Math.Min(_length, _rewriteHistory.Length);
                for (int i = 0; i < num2; i++)
                {
                    _rewriteHistory[i] = _history[num - i];
                }
                while (num >= _length - num2)
                {
                    if (_history[num].Slope == TrackSlope.Down)
                    {
                        TrackPlacementState historySegmentPlacementState = GetHistorySegmentPlacementState(num, _length - num);
                        if (historySegmentPlacementState == TrackPlacementState.Available)
                        {
                            return historySegmentPlacementState;
                        }
                        RewriteSlopeDirection(num, TrackSlope.Straight);
                    }
                    num--;
                }
                if (GetHistorySegmentPlacementState(num + 1, _length - (num + 1)) == TrackPlacementState.Available)
                {
                    return TrackPlacementState.Available;
                }
                for (num = _length - 1; num >= _length - num2 + 1; num--)
                {
                    if (_history[num].Slope == TrackSlope.Straight)
                    {
                        TrackPlacementState historySegmentPlacementState2 = GetHistorySegmentPlacementState(_length - num2, num2);
                        if (historySegmentPlacementState2 == TrackPlacementState.Available)
                        {
                            return historySegmentPlacementState2;
                        }
                        RewriteSlopeDirection(num, TrackSlope.Up);
                    }
                }
                for (int j = 0; j < num2; j++)
                {
                    _history[_length - 1 - j] = _rewriteHistory[j];
                }
                RewriteSlopeDirection(_length - 1, TrackSlope.Straight);
                return GetHistorySegmentPlacementState(num + 1, _length - (num + 1));
            }

            private void RewriteSlopeDirection(int index, TrackSlope slope)
            {
                int num = slope - _history[index].Slope;
                _history[index].Slope = slope;
                for (int i = index; i < _length; i++)
                {
                    _history[i].Y += num;
                }
            }

            private TrackPlacementState GetHistorySegmentPlacementState(int startIndex, int length)
            {
                TrackPlacementState result = TrackPlacementState.Available;
                for (int i = startIndex; i < startIndex + length; i++)
                {
                    TrackPlacementState trackPlacementState = CalculateStateForLocation(_history[i].X, _history[i].Y);
                    switch (trackPlacementState)
                    {
                        case TrackPlacementState.Invalid:
                            return trackPlacementState;
                        case TrackPlacementState.Obstructed:
                            if (_history[i].Mode != TrackMode.Tunnel)
                            {
                                result = trackPlacementState;
                            }
                            break;
                    }
                }
                return result;
            }

            private void SmoothTrack()
            {
                int num = _length - 1;
                bool flag = false;
                for (int num2 = _length - 1; num2 >= 0; num2--)
                {
                    if (flag)
                    {
                        num = Math.Min(num2 + 15, num);
                        if (_history[num2].Y >= _history[num].Y)
                        {
                            for (int i = num2 + 1; _history[i].Y > _history[num2].Y; i++)
                            {
                                _history[i].Y = _history[num2].Y;
                                _history[i].Slope = TrackSlope.Straight;
                            }
                            if (_history[num2].Y == _history[num].Y)
                            {
                                flag = false;
                            }
                        }
                    }
                    else if (_history[num2].Y > _history[num].Y)
                    {
                        flag = true;
                    }
                    else
                    {
                        num = num2;
                    }
                }
            }

            private static bool CanSlopesTouch(TrackSlope leftSlope, TrackSlope rightSlope)
            {
                if (leftSlope != rightSlope && leftSlope != TrackSlope.Straight)
                {
                    return rightSlope == TrackSlope.Straight;
                }
                return true;
            }

            private bool FindSuitableOrigin(ref Point origin)
            {
                int start = origin.Y;
                TrackPlacementState state = CalculateStateForLocation(origin.X, origin.Y);
                // 同列只下移一格且尚未铺轨。两个六格窗口各有五格已经通过，仅读新进入的一端。
                while (state == TrackPlacementState.Available)
                {
                    origin.Y++;
                    if (IsLocationInvalid(origin.X, origin.Y) || IsMinecartTrack(origin.X, origin.Y + 5))
                        state = TrackPlacementState.Invalid;
                    else if (field.MicroActions.MicroSolidTile(origin.X, origin.Y)) state = TrackPlacementState.Obstructed;
                    else if (TrackNearby(origin.X, origin.Y)) state = TrackPlacementState.Invalid;
                }
                bool found = state == TrackPlacementState.Obstructed;
                if (found)
                {
                    origin.Y--;
                    found = origin.Y >= start || CalculateStateForLocation(origin.X, origin.Y) == TrackPlacementState.Available;
                }
                return found;
            }

            private TrackPlacementState CalculateStateForLocation(int x, int y)
            {
                TrackPlacementState state = TrackPlacementState.Available;
                for (int i = 0; i < 6 && state == TrackPlacementState.Available; i++)
                    if (IsLocationInvalid(x, y - i)) state = TrackPlacementState.Invalid;
                for (int j = 0; j < 6 && state == TrackPlacementState.Available; j++)
                    if (IsMinecartTrack(x, y + j)) state = TrackPlacementState.Invalid;
                for (int k = 0; k < 6 && state == TrackPlacementState.Available; k++)
                    if (field.MicroActions.MicroSolidTile(x, y - k)) state = TrackPlacementState.Obstructed;
                if (state == TrackPlacementState.Available && TrackNearby(x, y)) state = TrackPlacementState.Invalid;
                return state;
            }

            private bool IsMinecartTrack(int x, int y)
            {
                ref TileSnapshot tile = ref field.Cell(x, y);
                return tile.HasTile && tile.TileType == 314;
            }

            private bool IsLocationInvalid(int x, int y)
            {
                bool invalid = y > field._settings.Height - 200 || x < 5 || y < (int)field._region._worldSurface || x > field._settings.Width - 5 ||
                    Math.Abs((double)x - field._lateInput.Shimmer.X) < (double)(150 / 2) && Math.Abs((double)y - field._lateInput.Shimmer.Y) < (double)(150 / 2) ||
                    field.OceanDepths(x, y);
                if (!invalid)
                {
                    ref TileSnapshot center = ref field.Cell(x, y);
                    invalid = center.WallType is 3 or 7 or 8 or 9 or 27 or 42 or 62 or 68 or 74 or 78 or 83 or 86 or 87 or 94 or 95 or 96 or 97 or 98 or 99 or 149 ||
                        center.TileType is 10 or 15 or 16 or 19 or 30 or 34 or 86 or 94 or 158 or 190 or 219 or 240 or 241 or 242 or 245 or 246 or 304 or 321 or 377 or 383 or 384 or 484 or 664 or 665;
                }
                for (int k = -1; !invalid && k <= 1; k++)
                {
                    ref TileSnapshot tile = ref field.Cell(x + k, y);
                    invalid = tile.HasTile && (tile.TileType == 314 || !field.Micro._microTiles.PlacementTiles[tile.TileType]) &&
                        (!field._settings.NotTheBees || tile.TileType != 225);
                }
                return invalid;
            }
        }
    }

    internal readonly struct TileActions(PassLayer layer)
    {
        internal bool MicroSolidOrSloped(in TileSnapshot tile)
        {
            return tile.HasTile && !tile.Inactive && layer.LateSolid(tile.TileType) && !layer._settings.StructureRules.IsSolidTop(tile.TileType);
        }

        internal bool MicroSolidTile(int x, int y)
        {
            ref TileSnapshot tile = ref layer.Cell(x, y);
            return MicroSolidOrSloped(in tile) && !tile.HalfBlock && tile.Slope == 0;
        }

        private bool SmoothCanPound(int x, int y)
        {
            TileSnapshot tile = layer.Cell(x, y), above = layer.Cell(x, y - 1);
            return !layer._settings.DecorationRules.IsClosedDoor(tile.TileType) && tile.TileType is not (48 or 137 or 138 or 232 or 380 or 387 or 388 or 476 or 484 or 664 or 665 or 190 or 30) &&
                (!above.HasTile || !layer._lateInput.BasicChest[above.TileType] && !layer.Micro._microTiles.HammerProtected[above.TileType] && above.TileType != 88) && layer.SmoothCanKill(x, y);
        }

        internal void MicroFrames(int x, int y, bool neighbors)
        {
            MicroFrame(x, y, true);
            if (neighbors)
            {
                MicroFrame(x + 1, y, true);
                MicroFrame(x - 1, y, true);
                MicroFrame(x, y + 1, true);
                MicroFrame(x, y - 1, true);
            }
        }

        internal void MicroFrame(int x, int y, bool reset)
        {
            layer.SmoothFrame(x, y, reset);
            ref TileSnapshot tile = ref layer.Cell(x, y);
            if (tile.HasTile && tile.TileType == 314) FrameMicroRail(x, y);
        }

        internal bool FrameMicroDecoration(int x, int y, int material)
        {
            bool handled = true;
            switch (material)
            {
                case 28: handled = layer.FrameSettlePot(x, y); break;
                case 373 or 374 or 375 or 461:
                    TileSnapshot roof = layer.Cell(x, y - 1);
                    if (!roof.HasTile || roof.Slope is 3 or 4 || !layer.LateSolid(roof.TileType) || layer._settings.StructureRules.IsSolidTop(roof.TileType)) ExcavateMicroTrack(x, y);
                    break;
                case 82 or 83 or 84: layer.FrameMicroHerb(x, y); break;
                case 12 or 639:
                    if (!layer.DestroyingPile) FrameMicroCrystal(x, y);
                    break;
                case TileID.Boulder:
                    if (!layer.DestroyingPile) FrameMicroBoulder(x, y);
                    break;
                case 233 or 444 or TileID.Campfire:
                    if (!layer.DestroyingPile) FrameMicroFootprint(x, y);
                    break;
                case 185 when layer.Cell(x, y).FrameY == 18:
                    if (!layer.DestroyingPile) FrameMicroGemPile(x, y);
                    break;
                case 141:
                    if (!layer.CoastalSupport(x, y + 1)) ExcavateMicroTrack(x, y);
                    break;
                default: handled = false; break;
            }
            return handled;
        }

        private void FrameMicroGemPile(int x, int y)
        {
            int left = x - layer.Cell(x, y).FrameX / 18 % 2;
            TileSnapshot first = layer.Cell(left, y), last = layer.Cell(left + 1, y);
            bool valid = first.TileType == 185 && last.TileType == 185 && last.FrameX == first.FrameX + 18;
            if (first.FrameX is >= 1368 and <= 1458 && layer.Cell(left, y + 1).TileType is not (2 or 477 or 492) && layer.Cell(left + 1, y + 1).TileType is not (2 or 477 or 492))
            {
                layer.Cell(left, y, true).FrameX -= 1368;
                layer.Cell(left + 1, y, true).FrameX -= 1368;
            }
            int style = layer.Cell(left, y).FrameX / 36 + (layer.Cell(left, y).FrameY / 18 - 1) * 52;
            for (int col = left; col <= left + 1; col++)
            {
                TileSnapshot floor = layer.Cell(col, y + 1);
                ushort type = floor.TileType;
                valid &= floor.HasTile && !floor.Inactive && !floor.HalfBlock && (layer.LateSolid(type) || layer._settings.StructureRules.IsSolidTop(type)) &&
                    (floor.Slope is not (1 or 2) || TileID.Sets.Platforms[type] && floor.FrameX / 18 is (>= 0 and <= 7) or (>= 12 and <= 16) or 25 or 26);
                if (style is >= 25 and <= 30) valid &= TileID.Sets.Snow[type] || TileID.Sets.Conversion.Ice[type] || type is 162 or 224;
                if (style is (>= 41 and <= 46) or (>= 62 and <= 64)) valid &= TileID.Sets.Conversion.Sand[type] || TileID.Sets.Conversion.HardenedSand[type] || TileID.Sets.Conversion.Sandstone[type];
            }
            if (!valid)
            {
                int frame = layer.Cell(left, y).HasTile ? layer.Cell(left, y).FrameX : layer.Cell(left + 1, y).FrameX;
                layer.DestroyingPile = true;
                for (int col = left; col <= left + 1; col++)
                    if (layer.Cell(col, y).TileType == 185) ExcavateMicroTrack(col, y);
                layer.DestroyingPile = false;

                // 建图抑制掉落实体时，双格宝石堆仍会抽取掉落数量。
                if (frame is >= 684 and <= 898 && (frame - 684) % 36 <= 34) layer._random.Next(1, 4);
                // Check2x1分别刷新两个中心，重叠两列的第二次访问不能合并。
                layer.FramePileSquare(left, y);
                layer.FramePileSquare(left + 1, y);
            }
        }

        private void FrameMicroCrystal(int x, int y)
        {
            TileSnapshot crystal = layer.Cell(x, y);
            int left = crystal.FrameX is 0 or 36 ? x : x - 1;
            int top = crystal.FrameY == 0 ? y : y - 1;
            bool valid = true;
            for (int col = left; col < left + 2; col++)
            {
                valid &= layer.CoastalSupport(col, top + 2);
                for (int row = top; row < top + 2; row++)
                {
                    TileSnapshot part = layer.Cell(col, row);
                    valid &= part.HasTile && !part.Inactive && part.TileType == crystal.TileType;
                }
            }
            if (!valid)
            {
                layer.DestroyingPile = true;
                for (int col = left; col < left + 2; col++)
                    for (int row = top; row < top + 2; row++)
                        if (layer.Cell(col, row).TileType == crystal.TileType) ExcavateMicroTrack(col, row);
                layer.DestroyingPile = false;
            }
        }

        private void FrameMicroBoulder(int x, int y)
        {
            TileSnapshot boulder = layer.Cell(x, y);
            int frameOffset = boulder.FrameX / 18;
            int styleX = frameOffset > 1 ? 36 : 0;
            int left = x - frameOffset + styleX / 18;
            int top = y - boulder.FrameY % 36 / 18;
            int styleY = boulder.FrameY / 36 * 36;
            bool intact = true, supported = false;
            for (int col = left; col < left + 2; col++)
            {
                ushort above = layer.Cell(col, top - 1).TileType;
                supported |= layer.CoastalSupport(col, top + 2) || layer._lateInput.BasicChest[above] ||
                    TileID.Sets.BasicDresser[above] || TileID.Sets.BasicChestFake[above] || above is 470 or 475;
                for (int row = top; row < top + 2; row++)
                {
                    TileSnapshot part = layer.Cell(col, row);
                    intact &= part.HasTile && part.TileType == TileID.Boulder &&
                        part.FrameX == styleX + (col - left) * 18 && part.FrameY == styleY + (row - top) * 18;
                }
            }
            if (!intact || !supported)
            {
                layer.DestroyingPile = true;
                for (int col = left; col < left + 2; col++)
                    for (int row = top; row < top + 2; row++)
                        if (layer.Cell(col, row).TileType == TileID.Boulder) ExcavateMicroTrack(col, row);
                layer.DestroyingPile = false;
                for (int col = left - 1; col < left + 3; col++)
                    for (int row = top - 1; row < top + 3; row++) MicroFrame(col, row, false);
            }
        }

        private void FrameMicroFootprint(int x, int y)
        {
            TileSnapshot tile = layer.Cell(x, y);
            bool hive = tile.TileType == 444;
            bool campfire = tile.TileType == TileID.Campfire;
            int width = hive || !campfire && tile.FrameY >= 36 ? 2 : 3;
            int left = x - tile.FrameX / 18 % width, top = y - tile.FrameY / 18 % 2;
            int startX = tile.FrameX / (width * 18) * width * 18, startY = tile.FrameY / 36 * 36;
            bool valid = true, flooded = false;
            for (int col = left; col < left + width; col++)
            {
                valid &= campfire ? layer.CoastalSupport(col, top + 2) : hive ? MicroSolidTile(col, top - 1) && layer._settings.StructureRules.AllowsAttachment(layer.Cell(col, top - 1).TileType) :
                    MicroSolidTile(col, top + 2) && layer.Cell(col, top + 2).TileType == 60;
                for (int row = top; row < top + 2; row++)
                {
                    TileSnapshot part = layer.Cell(col, row);
                    flooded |= part.LiquidAmount > 0;
                    valid &= part.HasTile && part.TileType == tile.TileType && part.FrameX == startX + (col - left) * 18 && part.FrameY == startY + (row - top) * 18;
                }
            }
            if (!valid || hive && flooded)
            {
                layer.DestroyingPile = true;
                for (int col = left; col < left + width; col++)
                    for (int row = top; row < top + (width == 3 ? 3 : 2); row++)
                        if (layer.Cell(col, row).HasTile && layer.Cell(col, row).TileType == tile.TileType) ExcavateMicroTrack(col, row);
                layer.DestroyingPile = false;
                if (campfire)
                    for (int col = left - 1; col < left + 4; col++)
                        for (int row = top - 1; row < top + 4; row++) MicroFrame(col, row, false);
                if (hive && !flooded)
                {
                    long globalX = checked(layer._geometry.GetChunkStartX(new ChunkCoord(layer._firstChunk, 0)) + left);
                    // 31×31蜂巢在两列两行内测湿，下一行的液面需高于格内第7.5像素。
                    bool wet = false;
                    ushort liquid = default;
                    for (int col = left; !wet && col < left + 2; col++)
                    for (int row = top; !wet && row < top + 2; row++)
                    {
                        TileSnapshot source = layer.Cell(col, row);
                        if (source.LiquidAmount == 0 && source.HasTile && source.Slope != 0)
                        {
                            source = layer.Cell(col, row - 1);
                            wet = source.LiquidAmount > 0;
                        }
                        else wet = source.LiquidAmount > (row == top ? 0 : 136);
                        liquid = source.LiquidType;
                    }
                    layer.Micro.MicroProjectiles.Add(new(new GlobalTilePosition(globalX, top), wet, liquid, true));
                }
                // CheckSuper在掉落及投射物处理后刷新整个蜂巢和一格外沿，淹没破坏也要刷新。
                if (hive)
                    for (int col = left - 1; col <= left + width; col++)
                        for (int row = top - 1; row <= top + 2; row++) layer.SmoothFrame(col, row);
            }
        }

        internal void ExcavateMicroTrack(int x, int y)
        {
            ref TileSnapshot tile = ref layer.Cell(x, y);
            if (!tile.HasTile) return;
            if (tile.TileType == 57 ? layer.Micro._microTiles.BlocksAshRemoval(layer.Cell(x, y - 1)) : !layer.SmoothCanKill(x, y)) return;
            TileSnapshot below = layer.Cell(x, y + 1);
            if (below.HasTile && below.TileType == 10 && below.FrameY is >= 594 and <= 646 && below.FrameX < 54) return;
            ushort type = tile.TileType;
            // 仅重放KillTile_MakeTileDust中使用genRand的材质判定。其他碎屑属性由客户端随机源产生。
            int choices = type switch
            {
                >= 583 and <= 589 or 634 => 10,
                633 => 6,
                641 or 370 or 171 or 2 or 477 or 204 or 478 or 243 or 244 or 109 or 492 or 58 or 76 or 77 or 684 or 37 or 32 or 23 or 24 or 661 or 25 or 27 or 34 or 42 => 2,
                31 or 35 when tile.FrameX < 36 => 2,
                231 or 238 or 352 or 385 => 3,
                254 when tile.FrameX >= 72 => tile.FrameX < 108 ? 3 : tile.FrameX < 144 ? 2 : 4,
                >= 275 and <= 282 or 285 or 286 or >= 288 and <= 299 or 309 or 310 or >= 316 and <= 318 or 339 or
                >= 358 and <= 364 or >= 391 and <= 394 or 413 or 414 or 505 or >= 521 and <= 527 or 532 or 533 or
                538 or >= 542 and <= 544 or 550 or 551 or >= 553 and <= 556 or 558 or 559 or >= 568 and <= 570 or
                580 or 582 or >= 598 and <= 612 or 619 or 620 or 629 or 632 or 640 or >= 643 and <= 645 => 3,
                _ => 0
            };
            if (choices != 0)
                for (int particle = 0; particle < (type == 231 ? 6 : 10); particle++)
                {
                    layer._random.Next(choices);
                    if (type == 634) layer._random.Next(12);
                }
            if (type == 404 && !layer.Micro._microBreakingFossil)
            {
                layer.Micro._microBreakingFossil = true;
                for (int col = x - 1; col <= x + 1; col++)
                    for (int row = y - 1; row <= y + 1; row++)
                    {
                        if (col == x && row == y || !layer.Cell(col, row).HasTile || layer.Cell(col, row).TileType != 404) continue;
                        int chance = !MicroSolidTile(col, row + 1) || col == x && row == y - 1 ? 4 : 15;
                        if (layer._random.Next(chance) == 0) ExcavateMicroTrack(col, row);
                    }
                layer.Micro._microBreakingFossil = false;
            }
            if (layer._settings.Good && type == 57)
            {
                ReadOnlySpan<(int X, int Y)> offsets = [(-1,0), (1,0), (0,-1), (0,1), (-1,-1), (1,-1), (-1,1), (1,1)];
                foreach ((int dx, int dy) in offsets)
                {
                    int col = x + dx, row = y + dy;
                    if (!layer.Cell(col, row).HasTile || layer._random.Next(2) != 0 || layer.Cell(col, row).TileType != 57 || MicroSolidTile(col, row + 1)) continue;
                    ExcavateMicroTrack(col, row);
                    // 10×10灰烬弹的湿碰撞盒只覆盖源格，底边位于格内第11像素。
                    TileSnapshot source = layer.Cell(col, row);
                    bool wet = source.LiquidAmount > 80;
                    if (source.LiquidAmount == 0 && source.HasTile && source.Slope != 0)
                    {
                        source = layer.Cell(col, row - 1);
                        wet = source.LiquidAmount > 0;
                    }
                    long globalX = checked(layer._geometry.GetChunkStartX(new ChunkCoord(layer._firstChunk, 0)) + col);
                    layer.Micro.MicroProjectiles.Add(new(new GlobalTilePosition(globalX, row), wet, source.LiquidType));
                }
            }
            if (type == 51 && tile.WallType == 62) layer._random.Next(4);
            layer.Cell(x, y, true);
            tile.HasTile = tile.HalfBlock = tile.InvisibleBlock = tile.FullbrightBlock = false;
            tile.FrameX = tile.FrameY = -1;
            tile.TileColor = tile.TileFrameNumber = 0;
            if (type == 58 && y > layer._settings.Height - 200 || type == 230 && layer._settings.Good && layer._random.Next(2) == 0)
            {
                tile.LiquidType = (ushort)LiquidID.Lava;
                tile.LiquidAmount = 128;
            }
            if (layer._settings.StructureRules.BlocksWaterDrawing(type)) layer.SquareWallFrame(x, y);
            tile.TileType = 0;
            tile.Inactive = false;
            for (int col = x - 1; col <= x + 1; col++)
                for (int row = y - 1; row <= y + 1; row++) MicroFrame(col, row, col == x && row == y);
        }

        private static readonly (int Left, int Right, int Type)[] MicroRailFrames = [
            (-1, -1, 0), (1, 1, 0), (-1, 1, 0), (1, -1, 0), (2, 1, 0), (1, 2, 0), (1, 0, 0), (0, 1, 0), (0, 2, 0), (2, 0, 0), (2, -1, 0), (-1, 2, 0), (0, -1, 0), (-1, 0, 0), (-1, 1, 0), (1, -1, 0), (2, -1, 0), (-1, 2, 0), (0, -1, 0), (-1, 0, 0), (-1, -1, 1), (1, 1, 1), (-1, 1, 1), (1, -1, 1), (-1, 1, 0), (1, -1, 0), (2, -1, 0), (-1, 2, 0), (0, -1, 0), (-1, 0, 0), (1, 1, 2), (1, 1, 2), (0, 2, 2), (2, 0, 2), (0, 2, 2), (2, 0, 2)
        ];

        private void FrameMicroRail(int x, int y)
        {
            ref TileSnapshot rail = ref layer.Cell(x, y);
            int mask = 0;
            for (int offset = -1; offset <= 1; offset++)
            {
                if (layer.Cell(x - 1, y + offset).TileType == 314) mask |= 1 << (offset + 1);
                if (layer.Cell(x + 1, y + offset).TileType == 314) mask |= 1 << (offset + 4);
            }
            int type = (uint)rail.FrameX < MicroRailFrames.Length ? MicroRailFrames[rail.FrameX].Type : 0;
            int end = -1, through = -1, back = -1;
            for (int frame = 0; frame < MicroRailFrames.Length; frame++)
            {
                (int left, int right, int kind) = MicroRailFrames[frame];
                int required = (left < 0 ? 0 : 1 << left) | (right < 0 ? 0 : 8 << right);
                if ((mask & (mask - 1)) == 0 ? mask != required : required == 0 || (mask & required) != required) continue;
                if (frame == rail.FrameY) back = frame;
                if (kind != type) continue;
                if (left >= 0 && right >= 0) { if (through < 0 || rail.FrameX == frame) through = frame; }
                else if (end < 0 || rail.FrameX == frame) end = frame;
            }
            if (through < 0 && type != 0 && end != rail.FrameX) return;
            layer.Cell(x, y, true);
            rail.FrameX = (short)(through >= 0 ? through : Math.Max(0, end));
            rail.FrameY = (short)(through >= 0 ? back : -1);
        }

        internal void SmoothMicroTrackGround(int x, int y)
        {
            Smooth(x + 1, y); Smooth(x - 1, y); Smooth(x, y + 1); Smooth(x, y - 1); Smooth(x, y);
        }

        private void Smooth(int col, int row)
        {
            ref TileSnapshot tile = ref layer.Cell(col, row);
            if (MicroSolidOrSloped(in tile) && SmoothCanPound(col, row))
            {
                ref TileSnapshot roof = ref layer.Cell(col, row - 1);
                bool above = roof.HasTile && !roof.Inactive;
                int mask = (above ? 8 : 0) | (MicroSolidOrSloped(in layer.Cell(col, row + 1)) ? 4 : 0) |
                    (MicroSolidOrSloped(in layer.Cell(col - 1, row)) ? 2 : 0) | (MicroSolidOrSloped(in layer.Cell(col + 1, row)) ? 1 : 0);
                byte slope = mask switch { 10 => 3, 9 => 4, 6 => 1, 5 => 2, _ => 0 };
                if ((mask is not (10 or 9) || MicroSolidOrSloped(in roof)) && (tile.Slope != slope || tile.HalfBlock != (mask == 4)))
                {
                    layer.Cell(col, row, true);
                    tile.Slope = slope;
                    tile.HalfBlock = mask == 4;
                }
            }
        }
    }
}
