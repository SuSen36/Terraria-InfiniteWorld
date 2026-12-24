using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

/// <summary>
/// 先放洞穴箱、地狱箱，再建普通、沙漠小屋。每类共用母本的失败预算，
/// 每个名额的重试、战利品和房屋随机只影响该名额，不推进下一处选址。
/// </summary>
public sealed class BuriedChestsPass : StructurePass
{
    private const int FailureBudget = 10000;
    private const int ChestMargin = 20;
    private const int HouseMargin = 80;
    private const int CaveBottomMargin = 230;
    private const int UnderworldBottomMargin = 50;
    private const int UnderworldLayerOffset = 200;
    private const int SaltCaveChest = 10301;
    private const int SaltUnderworldChest = 10303;
    private const int SaltCaveHouse = 10305;
    private const int SaltDesertHouse = 10307;

    private readonly int _regionalVersion;

    public BuriedChestsPass() : this(0)
    {
    }

    internal BuriedChestsPass(int regionalVersion)
        : base("Buried Chests", StructureType.CaveHouse, priority: 10, weight: 1102.5532f,
            category: PassCategory.StructureAndMacro,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    private const int CaveHouseOriginMargin = 10;

    private const int CaveHouseScanRadius = 25;

    private enum CaveHouseMaterial { Wood, Jungle, Mushroom, Ice, Desert, Granite, Marble }

    private readonly record struct HouseStyle(ushort Tile, ushort Wall, ushort Beam, int Platform, int Door, int Table, int Bench, int Piano, int Bookcase, int Chest);

    private static readonly HouseStyle[] HouseStyles = [new(30, 27, 124, 0, 0, 0, 0, 0, 0, 1),
        new(158, 42, 575, 2, 2, 2, 2, 2, 12, 8),
        new(190, 74, 578, 18, 6, 27, 7, 22, 24, 32),
        new(321, 149, 574, 19, 30, 28, 23, 23, 25, 11),
        new(396, 187, 577, 42, 43, 7, 39, 38, 39, 10),
        new(369, 181, 576, 28, 34, 33, 29, 28, 30, 50),
        new(357, 179, 561, 29, 35, 34, 30, 29, 31, 51)];

    private static readonly int[] SmallHousePictures = [26, 28, 20, 21, 22, 24, 25, 33, 34, 35, 76, 77, 78, 79, 82];

    private static readonly int[] TallHousePictures = [0, 3, 5, 6, 14, 15, 19, 20, 21];

    private static readonly int[] WideHousePictures = [1, 30, 31, 32, 33, 34, 35, 36];

    public override void Apply(ChunkGenContext ctx)
    {
        RegionalTerrain region = ctx.Region;
        int version = InputVersion;
        PassLayer input;
        lock (region.GenerationLock)
        {
            input = ctx.GetPassInput(version);
            if (!input.Published)
            {
                PassLayer layer = input;
                TerrainRegionSettings settings = layer._settings;
                List<Rectangle> occupied = new();
                occupied.AddRange(region.RequireLayer(ChunkGenerator.RegionalShimmerVersion).Structures);
                occupied.AddRange(region.RequireLayer(ChunkGenerator.RegionalHivesVersion).Structures);
                occupied.AddRange(region.RequireLayer(ChunkGenerator.RegionalJungleChestsVersion).Structures);
                Rectangle hive = region.DesertState.Hive;
                ushort crackedBrick = region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
                int houseSharpeners = 0, houseExtractinators = 0;

                // 四次范围抽样在任何尝试之前完成。上下限相同的沙漠房屋数也消耗一次抽样。
                layer._placingCaveHouses = true;
                layer.LateCaveFraming = true;
                layer._caveCrackedBrick = crackedBrick;
                layer._caveIceSolid = layer._caveTempleSolid = layer._caveHiveSolid = layer._caveWoodSolid = true;
                layer.HouseBastStatues = settings.BastCount;
                double areaScale = (double)settings.Width * settings.Height / 5040000.0;
                double widthScale = settings.Width / 4200.0;
                int houses = layer._random.Next((int)(35 * areaScale), (int)(40 * areaScale) + 1);
                int hell = layer._random.Next((int)(10 * widthScale), (int)(15 * widthScale) + 1);
                int caves = layer._random.Next((int)(35 * areaScale), (int)(40 * areaScale) + 1);
                int desertHouses = layer._random.Next((int)(2 * areaScale), (int)(2 * areaScale) + 1);
                caves = (int)(caves * settings.StarGameMultiplier);
                // 以全局列标识名额，拒绝后仍在母本允许的整段内重投，不将矿洞或地狱箱钉死在单块内。
                int caveTop = settings.Remix ? region._worldSurface : (int)((region._surfaceHigh + 20.0 + region._rockLayer) / 2);
                int caveBottom = settings.Height - (settings.Remix ? 400 : CaveBottomMargin);
                for (int band = 0; band < 2; band++)
                {
                    int count = band == 0 ? caves : hell;
                    int top = band == 0 ? caveTop : settings.Height - UnderworldLayerOffset;
                    int bottom = band == 0 ? caveBottom : settings.Height - UnderworldBottomMargin;
                    int salt = band == 0 ? SaltCaveChest : SaltUnderworldChest;
                    int failures = 0, retry = 0;
                    for (int slot = 0; slot < count && failures < FailureBudget;)
                    {
                        (int x, int y, int seed) = Candidate((slot, count, retry, salt), (ChestMargin, settings.Width - ChestMargin, top, bottom));
                        layer.SelectEventColumn(x);
                        ushort wall = layer.Cell(x, y).WallType;
                        bool allowed = !settings.StructureRules.IsDungeonWall(wall) && (band == 1 || wall != 87 && !layer.OceanDepths(x, y));
                        if (allowed) layer.Random = new Random(seed);
                        if (!allowed || !layer.PlaceStructureChest(x, y, 0, -1))
                        {
                            failures++;
                            retry++;
                            continue;
                        }
                        slot++;
                        retry = 0;
                    }
                }

                hive = Rectangle.FromLTRB(hive.Left, Math.Max(hive.Top, region._worldSurface + 26), hive.Right, hive.Bottom);
                for (int band = 0; band < 2; band++)
                {
                    int count = band == 0 ? houses : desertHouses;
                    int salt = band == 0 ? SaltCaveHouse : SaltDesertHouse;
                    int houseTop = settings.Remix ? region._worldSurface : (int)(region._surfaceHigh + 20);
                    (int Left, int Right, int Top, int Bottom) range = band == 0
                        ? (HouseMargin, settings.Width - HouseMargin, houseTop, caveBottom)
                        : (hive.Left, hive.Right, hive.Top, hive.Bottom);
                    int failures = 0, retry = 0;
                    for (int slot = 0; slot < count && failures < FailureBudget;)
                    {
                        (int x, int y, int seed) = Candidate((slot, count, retry, salt), range);
                        layer.SelectEventColumn(x);
                        // 母本 CaveHouseBiome.Place 在扫描前以 InWorld(origin, 10) 拒绝候选；hive 本身不裁剪。
                        bool free = (band != 0 || !layer.OceanDepths(x, y)) &&
                            x >= CaveHouseOriginMargin && x < settings.Width - CaveHouseOriginMargin &&
                            y >= CaveHouseOriginMargin && y < settings.Height - CaveHouseOriginMargin;
                        // 世界外的只读光环为空。逐页读取当前层，保留清空后仍带箱类型的格和红线判定。
                        int lastCol = Math.Min(settings.Width - 1, x + CaveHouseScanRadius);
                        int end = Math.Min(settings.Height, y + CaveHouseScanRadius + 1);
                        for (int col = Math.Max(0, x - CaveHouseScanRadius); free && col <= lastCol; col++)
                        for (int row = Math.Max(0, y - CaveHouseScanRadius); free && row < end;)
                        {
                            ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(col, row, end - row);
                            foreach (ref readonly TileSnapshot tile in column)
                            {
                                if (!tile.WireRed && !tile.WireBlue && !tile.WireGreen && !tile.WireYellow && tile.TileType is not (21 or 467)) continue;
                                free = false;
                                break;
                            }
                            row += column.Length;
                        }
                        if (!free) { failures++; retry++; continue; }
                        layer.Random = new Random(seed);
                        List<Rectangle> rooms = FindCaveHouseRooms(new(x, y));
                        CaveHouseMaterial material = SelectCaveHouseMaterial(rooms);
                        if (!CaveHouseFits(rooms, material)) { failures++; retry++; continue; }
                        rooms.Sort((a, b) => a.Top.CompareTo(b.Top));
                        HouseStyle style = HouseStyles[(int)material];
                        if (material == CaveHouseMaterial.Wood && settings.Anniversary && layer._random.Next(settings.Good ? 7 : 2) == 0) style = style with { Tile = 160, Wall = 44 };
                        BuildCaveHouseShell(rooms, style);
                        Rectangle bounds = rooms[0];
                        foreach (Rectangle room in rooms)
                        {
                            occupied.Add(Rectangle.Inflate(room, 8, 8));
                            bounds = Rectangle.Union(bounds, room);
                        }
                        layer.PlacedStructures.Add((StructureType.CaveHouse, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2, bounds));
                        FurnishCaveHouse(rooms, (material, style));
                        if (material == CaveHouseMaterial.Wood && settings.Anniversary && (style.Tile != 160 || layer._random.Next(2) != 0))
                            foreach (Rectangle room in rooms)
                                for (int col = room.Left; col < room.Right; col++)
                                    for (int row = room.Top; row < room.Bottom; row++)
                                    {
                                        int color = (col % 52 + row % 52) % 26;
                                        ref TileSnapshot tile = ref layer.Cell(col, row, true);
                                        tile.TileColor = tile.WallColor = (byte)(12 + Math.Clamp(color > 12 ? 24 - color : color, 1, 12));
                                    }
                        slot++;
                        retry = 0;
                    }
                }
                layer.BindEvents();

                (int X, int Y, int Seed) Candidate((int Slot, int Count, int Retry, int Salt) source,
                    (int Left, int Right, int Top, int Bottom) range)
                {
                    int anchor = (int)((long)source.Slot * settings.Width / source.Count);
                    ChunkRandomState domain = new(settings.Seed, layer.PlantGlobalX(anchor));
                    long attempt = ((long)source.Slot << 32) | (uint)source.Retry;
                    int seed = domain.HashRange(attempt, source.Salt, 0, int.MaxValue);
                    ChunkRandomState candidate = new(seed, version);
                    int x = candidate.HashRange(attempt, 1, range.Left, range.Right);
                    int y = candidate.HashRange(attempt, 2, range.Top, range.Bottom);
                    return (x, y, candidate.HashRange(attempt, 3, 0, int.MaxValue));
                }

                void AgeCaveHouseRoom(Rectangle room, (CaveHouseMaterial Material, HouseStyle Style) house)
                {
                    (CaveHouseMaterial material, HouseStyle style) = house;
                    if (material == CaveHouseMaterial.Wood)
                    {
                        for (int i = 0; i < room.Width * room.Height / 16; i++)
                        {
                            int x = room.X + layer._random.Next(1, room.Width - 1);
                            int y = room.Y + layer._random.Next(1, room.Height - 1);
                            Visit(new(x, y, 2, 2), 0.5, 0.3, (col, row) =>
                            {
                                if (layer.Cell(col, row).HasTile) return;
                                layer.Cell(col, row, true).WallType = 0;
                                SetHouseTile(new(col, row), 51);
                            });
                        }
                        Visit(room, 0.85, 0.3, (x, y) =>
                        {
                            TileSnapshot tile = layer.Cell(x, y);
                            if (tile.WallType == style.Wall && !(tile.HasTile && tile.TileType is 245 or 246 or 240 or 241 or 242)) WearWall(x, y, 2);
                        });
                        Visit(room, 0.95, -1, (x, y) =>
                        {
                            ref TileSnapshot tile = ref layer.Cell(x, y);
                            if (tile.HasTile && tile.TileType is 30 or 321 or 158) ClearHouseBlock(x, y);
                        });
                    }
                    else
                    {
                        ushort first = material switch { CaveHouseMaterial.Jungle => 60, CaveHouseMaterial.Ice => 161, CaveHouseMaterial.Mushroom => 70, CaveHouseMaterial.Desert => 396, CaveHouseMaterial.Granite => 368, _ => 367 };
                        double skip = material switch { CaveHouseMaterial.Mushroom => 0.7, CaveHouseMaterial.Desert => 0.8, _ => 0.6 };
                        double blotch = material switch { CaveHouseMaterial.Mushroom => 0.5, CaveHouseMaterial.Desert => 0.2, _ => 0.6 };
                        Visit(room, skip, blotch, (x, y) =>
                        {
                            ref TileSnapshot tile = ref layer.Cell(x, y);
                            if (!tile.HasTile || tile.TileType != style.Tile) return;
                            SetHouseTile(new(x, y), first);
                            if (material is CaveHouseMaterial.Ice or CaveHouseMaterial.Jungle or CaveHouseMaterial.Desert && layer._random.NextDouble() >= (material == CaveHouseMaterial.Desert ? 0.5 : 0.8))
                                SetHouseTile(new(x, y), material == CaveHouseMaterial.Desert ? (ushort)397 : material == CaveHouseMaterial.Ice ? (ushort)147 : (ushort)59);
                        });
                        for (int edgeIndex = 0; edgeIndex < 2; edgeIndex++)
                        {
                            int row = edgeIndex == 0 ? room.Top : room.Bottom - 1;
                            Visit(new(room.Left + 1, row, room.Width - 2, 1), material is CaveHouseMaterial.Desert or CaveHouseMaterial.Jungle or CaveHouseMaterial.Ice ? 0.5 : material == CaveHouseMaterial.Mushroom ? 0.6 : 0.8, -1, (x, y) =>
                            {
                                TileSnapshot support = layer.Cell(x, y);
                                if (!support.HasTile || support.TileType != first && !(material == CaveHouseMaterial.Desert && support.TileType == 397)) return;
                                y += material == CaveHouseMaterial.Mushroom ? -1 : 1;
                                if (material == CaveHouseMaterial.Jungle && !layer.Cell(x, y).HasTile)
                                {
                                    int length = layer._random.Next(3, room.Height + 1);
                                    for (int j = 0; j < length && !layer.Cell(x, y + j).HasTile; j++)
                                    {
                                        ref TileSnapshot vine = ref layer.Cell(x, y + j, true);
                                        vine.TileType = 62;
                                        vine.HasTile = true;
                                    }
                                }
                                else if (material == CaveHouseMaterial.Mushroom && !layer.Cell(x, y).HasTile)
                                {
                                    ref TileSnapshot mushroom = ref layer.Cell(x, y, true);
                                    mushroom.WallType = 0;
                                    mushroom.WallFrameBits &= 3;
                                    mushroom.TileType = 71;
                                    mushroom.HasTile = true;
                                    mushroom.FrameX = mushroom.FrameY = 0;
                                    mushroom.TileColor = mushroom.WallColor = mushroom.Slope = mushroom.LiquidAmount = 0;
                                    mushroom.HalfBlock = mushroom.CheckingLiquid = mushroom.InvisibleBlock = mushroom.InvisibleWall = mushroom.FullbrightBlock = mushroom.FullbrightWall = false;
                                    mushroom.LiquidType = (ushort)LiquidID.Water;
                                }
                                else if (material is not (CaveHouseMaterial.Mushroom or CaveHouseMaterial.Jungle) && layer.Cell(x, y).LiquidType != LiquidID.Shimmer)
                                {
                                    layer.PlaceStoneDecoration(x, y, layer._random.Next(2) == 0, layer._random.Next(3));
                                    if (layer.Cell(x, y).TileType == 165) layer.CheckStoneDecoration(x, y);
                                }
                            });
                        }
                        Visit(room, material == CaveHouseMaterial.Desert ? 0.8 : 0.85, material == CaveHouseMaterial.Ice ? 0.8 : 0.3, (x, y) =>
                        {
                            TileSnapshot tile = layer.Cell(x, y);
                            if (material == CaveHouseMaterial.Mushroom) layer.Cell(x, y, true).WallType = 0;
                            else if (material == CaveHouseMaterial.Ice) { if (!(tile.HasTile && tile.TileType is 245 or 246 or 240 or 241 or 242)) WearWall(x, y, 40); }
                            else if (material != CaveHouseMaterial.Desert || tile.WallType == style.Wall)
                                PlaceHouseWall(new(x, y), material switch { CaveHouseMaterial.Desert => (ushort)216, CaveHouseMaterial.Granite => (ushort)180, CaveHouseMaterial.Jungle => (ushort)64, _ => (ushort)178 });
                        });
                    }

                    void WearWall(int x, int y, ushort surfaceWall)
                    {
                        if (room.Y > region._worldSurface)
                        {
                            layer.Cell(x, y, true).WallType = 0;
                            layer.SquareWallFrame(x + 1, y);
                            layer.SquareWallFrame(x - 1, y);
                            layer.SquareWallFrame(x, y + 1);
                            layer.SquareWallFrame(x, y - 1);
                        }
                        else PlaceHouseWall(new(x, y), surfaceWall);
                    }

                    void Visit(Rectangle area, double failureChance, double blotchChance, Action<int, int> apply)
                    {
                        for (int x = area.Left; x < area.Right; x++)
                            for (int y = area.Top; y < area.Bottom; y++)
                            {
                                if (layer._random.NextDouble() < failureChance) continue;
                                int left = 0, right = 0, top = 0, bottom = 0;
                                if (blotchChance >= 0)
                                {
                                    layer._random.NextDouble();
                                    if (layer._random.NextDouble() < blotchChance)
                                    {
                                        left = layer._random.Next(-1, 1);
                                        right = layer._random.Next(2);
                                        top = layer._random.Next(-1, 1);
                                        bottom = layer._random.Next(2);
                                    }
                                }
                                for (int col = left; col <= right; col++)
                                    for (int row = top; row <= bottom; row++) apply(x + col, y + row);
                            }
                    }
                }

                void BuildCaveHouseShell(List<Rectangle> rooms, HouseStyle style)
                {
                    foreach (Rectangle room in rooms)
                    {
                        for (int x = room.Left; x < room.Right; x++)
                            for (int y = room.Top; y < room.Bottom; y++) SetHouseTile(new(x, y), style.Tile);
                        for (int x = room.Left + 1; x < room.Right - 1; x++)
                            for (int y = room.Top + 1; y < room.Bottom - 1; y++)
                            {
                                ClearHouseBlock(x, y);
                                PlaceHouseWall(new(x, y), style.Wall);
                            }
                    }
                    foreach (Rectangle room in rooms) layer.Structures.Add(Rectangle.Inflate(room, 8, 8));
                    for (int i = 1; i < rooms.Count; i++)
                    {
                        Rectangle lower = rooms[i], upper = rooms[i - 1];
                        int direction = upper.Left - lower.Left > lower.Right - upper.Right ? -1 : 1;
                        int x = direction > 0 ? lower.Left : lower.Right - 1;
                        for (int dy = 0; dy < lower.Height - 2; dy++)
                        {
                            int col = x + direction * (dy + 1), row = lower.Top + 1 + dy;
                            layer.PlaceStructureObject(col, row, 19, style.Platform);
                            layer.Cell(col, row, true).Slope = (byte)(direction > 0 ? 1 : 2);
                            FrameHouseBlock(col, row);
                        }
                        int landing = x + (direction > 0 ? 1 : -4);
                        for (int col = landing; col < landing + 4; col++)
                        {
                            layer.Cell(col, lower.Top, true) = default;
                            PlaceHouseWall(new(col, lower.Top), style.Wall);
                            layer.PlaceStructureObject(col, lower.Top, 19, style.Platform);
                            FrameHouseBlock(col, lower.Top);
                        }
                    }
                    List<Point> exits = new();
                    foreach (Rectangle room in rooms)
                        for (int sideIndex = 0; sideIndex < 2; sideIndex++)
                        {
                            bool left = sideIndex == 1;
                            for (int y = room.Bottom - 4; y > room.Top + 1; y--)
                            {
                                if (!ExitClear(new Rectangle(left ? room.Left - 4 : room.Right, y, 4, 3))) continue;
                                exits.Add(new(left ? room.Left : room.Right - 1, y));
                                break;
                            }
                        }
                    foreach (Point door in exits)
                    {
                        for (int y = door.Y; y < door.Y + 3; y++) ClearHouseBlock(door.X, y);
                        layer.PlaceStructureObject(door.X, door.Y, 10, style.Door);
                    }
                    exits.Clear();
                    for (int exitIndex = 0; exitIndex < 2; exitIndex++)
                    {
                        bool upper = exitIndex == 0;
                        Rectangle room = upper ? rooms[0] : rooms[^1];
                        int y = upper ? room.Top : room.Bottom - 1;
                        for (int x = room.Right - 5; x > room.Left + 2; x--)
                        {
                            if (!ExitClear(new Rectangle(x, upper ? y - 5 : y, 3, 5))) continue;
                            exits.Add(new(x, y));
                            break;
                        }
                    }
                    foreach (Point exit in exits)
                        for (int x = exit.X; x < exit.X + 3; x++)
                        {
                            ref TileSnapshot cell = ref layer.Cell(x, exit.Y, true);
                            cell = new TileSnapshot { TileType = cell.TileType, WallType = cell.WallType };
                            layer.PlaceStructureObject(x, exit.Y, 19, style.Platform);
                            FrameHouseBlock(x, exit.Y);
                        }
                    List<Rectangle> beams = new();
                    int first = rooms[0].Left, last = rooms[0].Right - 1;
                    foreach (Rectangle room in rooms) { first = Math.Min(first, room.Left); last = Math.Max(last, room.Right - 1); }
                    int spacing = 6;
                    while (spacing > 4 && (last - first) % spacing != 0) spacing--;
                    for (int x = first; x <= last; x += spacing)
                        for (int index = 0; index < rooms.Count; index++)
                        {
                            Rectangle room = rooms[index];
                            if (x < room.Left || x >= room.Right) continue;
                            int depth = 50;
                            for (int j = index + 1; j < rooms.Count; j++)
                                if (x >= rooms[j].Left && x < rooms[j].Right) depth = Math.Min(depth, rooms[j].Top - room.Bottom);
                            if (depth == 50)
                            {
                                int offset = 0;
                                while (offset < depth && !HouseSearchSolid(x, room.Bottom + offset)) offset++;
                                if (offset == depth) continue;
                                depth = offset;
                            }
                            if (depth > 1) beams.Add(new(x, room.Bottom, 1, depth));
                        }
                    foreach (Rectangle beam in beams)
                    {
                        if (layer.Cell(beam.X, beam.Top - 1).TileType == 19) continue;
                        for (int y = beam.Top; y < beam.Bottom; y++) SetHouseTile(new(beam.X, y), style.Beam);
                        ref TileSnapshot foot = ref layer.Cell(beam.X, beam.Bottom, true);
                        foot.Slope = 0;
                        foot.HalfBlock = false;
                    }

                    bool ExitClear(Rectangle area)
                    {
                        bool clear = true;
                        for (int x = area.Left; clear && x < area.Right; x++)
                            for (int y = area.Top; y < area.Bottom; y++)
                                if (HouseSearchSolid(x, y)) { clear = false; break; }
                        return clear;
                    }
                }

                void SetHouseTile(Point at, ushort type)
                {
                    ref TileSnapshot tile = ref layer.Cell(at.X, at.Y, true);
                    tile.HasTile = true;
                    tile.TileType = type;
                    tile.FrameX = tile.FrameY = 0;
                    tile.LiquidAmount = tile.TileColor = tile.WallColor = tile.Slope = 0;
                    tile.HalfBlock = tile.CheckingLiquid = tile.InvisibleBlock = tile.InvisibleWall = tile.FullbrightBlock = tile.FullbrightWall = false;
                    tile.LiquidType = (ushort)LiquidID.Water;
                    if (tile.WallType == 0) tile.WallFrameBits &= 3;
                    FrameHouseBlock(at.X, at.Y);
                }

                void FrameHouseBlock(int x, int y)
                {
                    layer.Frame(x, y, true);
                    layer.Frame(x + 1, y, true);
                    layer.Frame(x - 1, y, true);
                    layer.Frame(x, y + 1, true);
                    layer.Frame(x, y - 1, true);
                }

                void ClearHouseBlock(int x, int y)
                {
                    ref TileSnapshot tile = ref layer.Cell(x, y, true);
                    tile.HasTile = tile.Inactive = tile.HalfBlock = false;
                    tile.Slope = 0;
                    layer.Frame(x + 1, y);
                    layer.Frame(x - 1, y);
                    layer.Frame(x, y + 1);
                    layer.Frame(x, y - 1);
                }

                void PlaceHouseWall(Point at, ushort wall)
                {
                    layer.Cell(at.X, at.Y, true).WallType = wall;
                    layer.FrameGenerationWall(at.X, at.Y);
                    layer.FrameGenerationWall(at.X + 1, at.Y);
                    layer.FrameGenerationWall(at.X - 1, at.Y);
                    layer.FrameGenerationWall(at.X, at.Y - 1);
                    layer.FrameGenerationWall(at.X, at.Y + 1);
                }

                void FurnishCaveHouse(List<Rectangle> rooms, (CaveHouseMaterial Material, HouseStyle Style) house)
                {
                    (CaveHouseMaterial material, HouseStyle style) = house;
                    bool desert = material == CaveHouseMaterial.Desert;
                    if (desert && layer.HouseBastStatues < settings.BastLimit && PlaceTool(506, true)) layer.HouseBastStatues++;
                    Point[] choices = [new(desert ? 469 : 14, style.Table), new(16, 0), new(18, style.Bench), new(86, 0), new(87, style.Piano), new(94, 0), new(101, style.Bookcase)];
                    foreach (Rectangle room in rooms)
                    {
                        int divisions = room.Width / 8, spacing = room.Width / (divisions + 1), phase = layer._random.Next(2);
                        for (int i = 0; i < divisions; i++)
                        {
                            int x = room.Left + (i + 1) * spacing;
                            if (i + phase == 0)
                            {
                                int group = layer._random.Next(4);
                                if (!desert && group == 3 && layer._random.Next(2) != 0) group = layer._random.Next(3);
                                int picture, variation;
                                if (group < 2) { picture = 240; variation = desert ? 63 + layer._random.Next(6) : SmallHousePictures[layer._random.Next(15)]; }
                                else if (group == 2)
                                {
                                    picture = 245;
                                    if (desert) variation = 7 + layer._random.Next(2);
                                    else
                                    {
                                        int index = layer._random.Next(9);
                                        if (index == 0 && layer._random.Next(3) != 0) index = layer._random.Next(9);
                                        variation = TallHousePictures[index] + (index == 5 ? layer._random.Next(4) : 0);
                                    }
                                }
                                else { picture = desert ? 242 : 246; variation = desert ? 37 + layer._random.Next(6) : WideHousePictures[layer._random.Next(8)]; }
                                UnderworldPass.PlaceHellDecor(layer, (x, room.Y + Math.Min(room.Height / 2, room.Height - 5)), (picture, variation, 0), true);
                            }
                            else if (i + phase == 1)
                            {
                                UnderworldPass.PlaceHellDecor(layer, (x, room.Y + 1), (34, layer._random.Next(6), 0), true);
                                for (int dx = -1; dx <= 1; dx++)
                                    for (int dy = 1; dy <= 3; dy++) layer.Cell(x + dx, room.Y + dy, true).FrameX += 54;
                            }
                        }
                        for (int i = 0; i < divisions + 3; i++)
                        {
                            int x = room.X + 1 + layer._random.Next(room.Width - 3), y = room.Bottom - 2;
                            switch (layer._random.Next(4))
                            {
                                case 0: layer.PlaceStructurePile(x, y, layer._random.Next(31, 34), 1, 185); break;
                                case 1: UnderworldPass.PlaceHellDecor(layer, (x, y), (186, layer._random.Next(22, 26), 0), true); break;
                                case 2:
                                    ReadOnlySpan<RegionalStatue?> statues = settings.Statues.Span;
                                    if (statues.Length > 2 && statues[layer._random.Next(2, statues.Length)] is RegionalStatue statue)
                                    {
                                        layer.PlaceRegionalStatue(new(x, y), statue);
                                        if (statue.Trapped) layer.PlaceStatuePlate(x, y);
                                    }
                                    break;
                                case 3:
                                    Point item = choices[layer._random.Next(choices.Length)];
                                    UnderworldPass.PlaceHellDecor(layer, (x, y), (item.X, item.Y, 0), true);
                                    break;
                            }
                        }
                    }
                    foreach (Rectangle room in rooms) AgeCaveHouseRoom(room, house);
                    layer._random.NextDouble();
                    bool placed = false;
                    for (int chestBand = 0; chestBand < 2; chestBand++)
                    {
                        bool above = chestBand == 1;
                        foreach (Rectangle room in rooms)
                        {
                            int y = above ? room.Top - 1 : room.Bottom - 1;
                            for (int i = 0; i < 10 && !placed; i++) placed = Chest(room.X + layer._random.Next(2, room.Width - 2), y);
                            for (int x = room.Left + 2; x <= room.Right - 2 && !placed; x++) placed = Chest(x, y);
                            if (placed) break;
                        }
                        if (placed) break;
                    }
                    for (int i = 0; i < 1000 && !placed; i++) placed = Chest(layer._random.Next(rooms[0].X - 30, rooms[0].X + 30), layer._random.Next(rooms[0].Y - 30, rooms[0].Y + 30));
                    if (material == CaveHouseMaterial.Jungle && houseSharpeners < layer._random.Next(2, 5) && PlaceTool(377, false)) houseSharpeners++;
                    if (desert && houseExtractinators < layer._random.Next(2, 5) && PlaceTool(219, false)) houseExtractinators++;

                    bool Chest(int x, int y) => layer.PlaceStructureChest(x, y, 0, y > region._worldSurface ? style.Chest : 0, (ushort)(desert && y > region._worldSurface ? 467 : 21));
                    bool PlaceTool(int type, bool tryAbove)
                    {
                        bool placedTool = false;
                        for (int band = 0; band <= (tryAbove ? 1 : 0) && !placedTool; band++)
                            foreach (Rectangle room in rooms)
                            {
                                int y = band == 1 ? room.Top - 1 : room.Bottom - 2;
                                if (type == 506 && band == 0 && settings.Remix && y > region._rockLayer) return false;
                                for (int attempt = 0; attempt < 10 + room.Width - 3 && !placedTool; attempt++)
                                {
                                    int x = room.X + (attempt < 10 ? layer._random.Next(2, room.Width - 2) : attempt - 8);
                                    UnderworldPass.PlaceHellDecor(layer, (x, y), (type, 0, 0), true);
                                    ref TileSnapshot toolTile = ref layer.Cell(x, y);
                                    placedTool = toolTile.HasTile && (attempt >= 10 || toolTile.TileType == type);
                                }
                                if (placedTool) break;
                            }
                        return placedTool;
                    }
                }

                List<Rectangle> FindCaveHouseRooms(Point origin)
                {
                    List<Rectangle> rooms = new(3);
                    int floor = origin.Y;
                    while (floor < origin.Y + 200 && floor < settings.Height && !HouseSearchSolid(origin.X, floor)) floor++;
                    if (floor > origin.Y && floor < origin.Y + 200 && floor < settings.Height)
                    {
                        Rectangle main = MeasureRoom(origin.X, floor);
                        Rectangle upper = MeasureRoom(main.X + main.Width / 2, main.Y + 1);
                        Rectangle lower = MeasureRoom(main.X + main.Width / 2, main.Bottom + 10);
                        lower.Y = main.Bottom - 1;
                        double upperFill = SolidFraction(upper), lowerFill = SolidFraction(lower);
                        main.Y += 3;
                        upper.Y += 3;
                        lower.Y += 3;
                        if (layer._random.NextDouble() > upperFill + 0.2) rooms.Add(upper);
                        rooms.Add(main);
                        if (layer._random.NextDouble() > lowerFill + 0.2) rooms.Add(lower);
                        if (rooms.Exists(room => room.Bottom > settings.Height - 220)) rooms.Clear();
                    }
                    return rooms;

                    Rectangle MeasureRoom(int x, int y)
                    {
                        int left = x, right = x;
                        while (left > x - 25 && !HouseSearchSolid(left, y)) left--;
                        while (right < x + 25 && !HouseSearchSolid(right, y)) right++;
                        int width = Math.Clamp(right - left, 15, 30);
                        int topLeft = y, topRight = y;
                        while (topLeft > y - 10 && !HouseSearchSolid(left, topLeft)) topLeft--;
                        while (topRight > y - 10 && !HouseSearchSolid(right, topRight)) topRight--;
                        int height = Math.Clamp(y - Math.Min(topLeft, topRight), 8, 12);
                        return new Rectangle(x - left > right - x ? left : right - width, y - height, width, height);
                    }

                    double SolidFraction(Rectangle area)
                    {
                        int count = 0;
                        for (int x = area.Left; x < area.Right; x++)
                            for (int y = area.Top; y < area.Bottom; y++)
                            {
                                TileSnapshot tile = layer.Cell(x, y);
                                if (tile.HasTile && !tile.Inactive && SolidGenerationMaterial(tile.TileType) && tile.TileType != layer._caveCrackedBrick && tile.TileType is not (190 or 192)) count++;
                            }
                        return (double)count / (area.Width * area.Height);
                    }
                }

                bool HouseSearchSolid(int x, int y)
                {
                    bool solid = false;
                    if (x >= 10 && x < settings.Width - 10 && y >= 10 && y < settings.Height - 10)
                    {
                        TileSnapshot tile = layer.Cell(x, y);
                        solid = tile.HasTile && tile.TileType != layer._caveCrackedBrick && tile.TileType is not (190 or 192) &&
                            (SolidGenerationMaterial(tile.TileType) || settings.StructureRules.IsPlatform(tile.TileType) || tile.TileType is 239 or 380 or 427);
                    }
                    return solid;
                }

                CaveHouseMaterial SelectCaveHouseMaterial(List<Rectangle> rooms)
                {
                    Span<int> scores = stackalloc int[7];
                    foreach (Rectangle room in rooms)
                        for (int x = room.Left - 10; x < room.Right + 10; x++)
                            for (int y = room.Top - 10; y < room.Bottom + 10; y++)
                            {
                                TileSnapshot tile = layer.Cell(x, y);
                                if (!tile.HasTile) continue;
                                switch (tile.TileType)
                                {
                                    case 0: case 1: scores[0]++; break;
                                    case 59: scores[1]++; scores[2]++; break;
                                    case 60: scores[1] += 10; break;
                                    case 70: scores[2] += 10; break;
                                    case 147: case 161: scores[3]++; break;
                                    case 397: case 396: case 53: scores[4]++; break;
                                    case 368: scores[5]++; break;
                                    case 367: scores[6]++; break;
                                }
                            }
                    int best = 0;
                    for (int i = 1; i < scores.Length; i++) if (scores[i] > scores[best]) best = i;
                    return (CaveHouseMaterial)best;
                }

                bool CaveHouseFits(List<Rectangle> rooms, CaveHouseMaterial material)
                {
                    bool allowed = rooms.Count != 0;
                    foreach (Rectangle room in rooms)
                    {
                        Rectangle padded = Rectangle.Inflate(room, 5, 5);
                        if (padded.Left < 0 || padded.Top < 0 || padded.Right > settings.Width || padded.Bottom > settings.Height) { allowed = false; break; }
                        if ((layer.OceanDepths(padded.Left, padded.Top) || layer.OceanDepths(padded.Right - 1, padded.Top)))
                        {
                            allowed = false;
                            break;
                        }
                        foreach (Rectangle area in occupied) if (padded.IntersectsWith(area)) { allowed = false; break; }
                        for (int x = padded.Left; allowed && x < padded.Right; x++)
                            for (int y = padded.Top; y < padded.Bottom; y++)
                            {
                                TileSnapshot tile = layer.Cell(x, y);
                                if (material != CaveHouseMaterial.Granite && x >= room.Left - 2 && x < room.Right + 2 && y >= room.Top - 2 && y < room.Bottom + 2 && tile.LiquidType == LiquidID.Lava && tile.LiquidAmount != 0) { allowed = false; break; }
                                if (tile.HasTile && (tile.TileType is 41 or 43 or 44 or 226 or 203 or 112 or 25 or 151 or 21 or 467 || !settings.NotTheBees && tile.TileType == 225)) { allowed = false; break; }
                            }
                        if (!allowed) break;
                    }
                    return allowed;
                }
            }
        }
        if (!ctx.IsPreparingInput)
        {
            input.Project(ctx);
            input.ProjectStructures(ctx);
        }
    }

    internal static void FrameHouseFurniture(PassLayer house, (int X, int Y) at)
    {
        (int x, int y) = at;
        TileSnapshot part = house.Cell(x, y);
        bool statue = part.TileType is 105 or 506;
        bool hanging = part.TileType == 34;
        bool workbench = part.TileType == TileID.WorkBenches;
        bool twoByOneFurniture = workbench || part.TileType == TileID.Anvils;
        bool door = part.TileType == 10, pile = part.TileType == 185;
        (int width, int height) = part.TileType switch
        {
            10 => (1, 3), 34 => (3, 3), 101 => (3, 4), 105 or 506 => (2, 3), TileID.Anvils or TileID.WorkBenches or 185 => (2, 1), _ => (3, 2)
        };
        int baseX = part.FrameX / (width * 18) * width * 18;
        int baseY = part.FrameY / (height * 18) * height * 18;
        int left = x - (part.FrameX - baseX) / 18, top = y - (part.FrameY - baseY) / 18;
        TileSnapshot ceiling = house.Cell(hanging ? left + 1 : x, top - 1);
        bool valid = !door || ceiling.HasTile && !ceiling.Inactive && !ceiling.HalfBlock && ceiling.Slope == 0 && house.IsCaveFrameSupport(ceiling.TileType);
        if (hanging) valid = ceiling.HasTile && !ceiling.Inactive && house.IsCaveFrameSupport(ceiling.TileType);
        for (int col = left; col < left + width; col++)
        {
            TileSnapshot floor = house.Cell(col, top + height);
            bool platform = house._settings.StructureRules.IsPlatform(floor.TileType);
            if (door) valid &= floor.Slope == 0 && house.IsCaveFrameSupport(floor.TileType);
            valid &= hanging || floor.HasTile && !floor.Inactive && !floor.HalfBlock &&
                (house.IsCaveFrameSupport(floor.TileType) || platform || workbench && house._settings.StructureRules.IsSolidTop(floor.TileType) ||
                    !twoByOneFurniture && floor.TileType is 14 or 16 or 18 or 87 or 88 or 101 or 469) &&
                (floor.Slope is not (1 or 2) || platform && floor.FrameX / 18 is (>= 0 and <= 7) or (>= 12 and <= 16) or 25 or 26);
            for (int row = top; row < top + height; row++)
            {
                TileSnapshot tile = house.Cell(col, row);
                valid &= twoByOneFurniture
                    ? tile.TileType == part.TileType && tile.FrameX == house.Cell(left, y).FrameX + (col - left) * 18
                    : tile.HasTile && tile.TileType == part.TileType && (door || tile.FrameX == baseX + (col - left) * 18 && tile.FrameY == baseY + (row - top) * 18);
            }
        }
        if (!valid)
        {
            house._destroyObject = true;
            // Check3x2 的移除遍历包含地基行。Check2xX 按行遍历，其余类型按列遍历。
            int rows = width == 3 && height == 2 ? 3 : height;
            for (int index = 0; index < width * rows; index++)
            {
                int col = left + (statue ? index % width : index / rows);
                int row = top + (statue ? index / width : index % rows);
                ref TileSnapshot tile = ref house.Cell(col, row);
                if (!tile.HasTile || tile.TileType != part.TileType) continue;
                // KillTile_MakeTileDust 在专服上也为吊灯的十次碎屑选择各抽一次 genRand。
                if (hanging)
                    for (int dust = 0; dust < 10; dust++) house._random.Next(2);
                house.Cell(col, row, true);
                tile.HasTile = tile.Inactive = tile.HalfBlock = tile.InvisibleBlock = tile.FullbrightBlock = false;
                tile.TileType = tile.TileFrameNumber = tile.TileColor = 0;
                tile.FrameX = tile.FrameY = -1;
                if (house._settings.StructureRules.BlocksWaterDrawing(part.TileType)) house.FrameGenerationWall(col, row);
                for (int i = col - 1; i <= col + 1; i++)
                    for (int j = row - 1; j <= row + 1; j++) house.Frame(i, j, i == col && j == row);
            }
            house._destroyObject = false;
            if (pile || twoByOneFurniture)
                for (int col = left; col < left + 2; col++)
                    for (int i = col - 1; i <= col + 1; i++)
                        for (int j = y - 1; j <= y + 1; j++) house.Frame(i, j, i == col && j == y);
            if (!statue && !pile && !door && !twoByOneFurniture)
                for (int i = left - 1; i < left + 4; i++)
                    for (int j = top - 1; j < top + 4; j++) house.Frame(i, j);
        }
    }
}
