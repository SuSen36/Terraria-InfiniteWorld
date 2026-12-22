using System;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 沙漠仙人掌与海洋棕榈。对应原版 "Cactus, Palm Trees, & Coral"（AddGenPasses 第 96 项）。
///
/// 绿洲中心由Oasis发布，海岸按全球气候段识别，海岸段共用母本3～12的分母，内陆为8或Remix的2。
/// </summary>
public sealed class CactusPalmCoralPass : ChunkGenPass
{
    private const ushort CactusTile = TileID.Cactus;
    private const int SandRoll = 10001;
    private const int CoastalRoll = 10002;
    private const int BeachWaterRadius = 65;
    private const int CactusScanRadius = 6;

    private readonly int _regionalVersion;

    public CactusPalmCoralPass() : this(0)
    {
    }

    internal CactusPalmCoralPass(int regionalVersion)
        : base("Cactus, Palm Trees, & Coral", 0.6f,
            category: PassCategory.SurfaceDecoration,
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
            layer.PrepareCoastalFraming();
            TileCleanupPass.CoastalCandidates candidates = layer._region.LateIndex.Coastal ?? throw new InvalidOperationException("Missing coastal owner index.");
            int endY = layer._settings.Remix ? layer._settings.Height - 50 : (int)Math.Ceiling(layer._region._worldSurface - 1.0);
            // 绿洲和沙地共用来源带，先种棕榈再判断邻近植株。空列不推进其他列的选择概率。
            layer.BindColumns((BeachWaterRadius + FrameDepthLimit, 0, layer._settings.Height), band =>
            {
                int left = Math.Max(0, band.Left), right = Math.Min(layer._settings.Width, band.Left + layer.Geometry.Width);
                foreach ((GlobalTilePosition center, int width) in layer._region.RequireLayer(ChunkGenerator.RegionalOasisVersion).OasisPositions!)
                {
                    int local = ChunkGeometry.FloorMod(center.X, layer._settings.Width), radius = (int)(width * 1.5);
                    for (int x = Math.Max(left, local - radius); x < right && x <= local + radius; x++)
                    for (int y = center.Y - OasisPass.OasisHeight; y <= center.Y + OasisPass.OasisHeight; y++)
                    {
                        bool palm = false;
                        for (int col = Math.Max(0, x - 8); col <= Math.Min(layer._settings.Width - 1, x + 8) && !palm; col++)
                        for (int row = Math.Max(0, y - 8); row <= Math.Min(layer._settings.Height - 1, y + 8); row++)
                        {
                            if (!layer.Cell(col, row).HasTile || layer.Cell(col, row).TileType != 323) continue;
                            palm = true;
                            break;
                        }
                        if (layer._random.NextDouble() < (palm ? 0.13 : 1.0)) layer.GrowPalmTree(x, y);
                        PlaceCoastalPlants(layer, x, y);
                    }
                }
                for (int x = Math.Max(5, left); x < Math.Min(layer._settings.Width - 5, right); x++)
                {
                    ulong[] sand = candidates.CoastalAt(x).Sand;
                    if (sand.AsSpan(0, Math.Min(sand.Length, (endY >> 6) + 1)).IndexOfAnyExcept(0UL) < 0) continue;
                    long globalX = layer.PlantGlobalX(x);
                    BiomeSegment climate = layer.Region.Profile.ClimateAt(globalX);
                    bool inland = climate.Type is not (BiomeType.Ocean or BiomeType.Beach);
                    int chance = inland ? (layer._settings.Remix ? 2 : 8) :
                        new ChunkRandomState(layer._settings.Seed, climate.SegmentIndex).HashRange(layer._version, CoastalRoll, 3, 13);
                    ChunkRandomState column = new(layer._settings.Seed, globalX);
                    bool selectSand = column.HashRange(layer._version, SandRoll, 0, chance) == 0;
                    bool stop = false;
                    for (int word = 0; word < sand.Length && word * 64 <= endY && !stop; word++)
                    {
                        ulong belowSand = sand[word] << 1;
                        if (word > 0) belowSand |= sand[word - 1] >> 63;
                        for (ulong bits = sand[word] & ~belowSand; bits != 0; bits &= bits - 1)
                        {
                            int ground = word * 64 + BitOperations.TrailingZeroCount(bits);
                            if (ground < 1 || ground > endY) continue;
                            if (selectSand)
                            {
                                if (ground >= endY || layer.Cell(x, ground).TileType is not (53 or 112 or 234) || layer.Cell(x, ground - 1).HasTile || layer.Cell(x, ground - 1).WallType != 0) continue;
                                if (inland) GrowInlandPlant(layer, x, ground);
                                else if (PlaceBeachObject(layer, x, ground)) { stop = true; break; }
                            }
                            else
                            {
                                PlaceCoastalPlants(layer, x, ground - 1);
                            }
                        }
                    }
                }
            });
        });
    }

    internal static bool FrameCoastalObject(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        ref TileSnapshot tile = ref layer.Cell(x, y);
        switch (tile.TileType)
        {
            case CactusTile:
                FrameCoastalCactus(layer, position);
                break;
            case 81:
                TileSnapshot baseTile = layer.Cell(x, y + 1);
                if (layer.Cell(x, y - 1).HasTile || !baseTile.HasTile || !layer.LateSolid(baseTile.TileType) || baseTile.HalfBlock || baseTile.Slope is 1 or 2)
                    layer.KillCoastalDecoration(x, y);
                break;
            case 324:
            case 529:
                if (!layer.CoastalSupport(x, y + 1) || tile.TileType == 529 && !TileID.Sets.Conversion.Sand[layer.Cell(x, y + 1).TileType])
                    layer.KillCoastalDecoration(x, y);
                break;
            case 27:
            case 237:
            case 530:
                if (!layer._breakingCoastalObject) CheckCoastalFootprint(layer, position);
                break;
            case 20:
            case 590:
            case 595:
            case 615:
                if (!layer._breakingCoastalObject) CheckCoastalSapling(layer, position);
                break;
            case 3: case 24: case 61: case 71: case 73: case 74: case 110: case 113: case 201: case 637:
                CheckCoastalGroundPlant(layer, position);
                break;
            case 227:
                bool anchored = (tile.FrameX / 34) switch
                {
                    7 => layer.CoastalSolid(x, y - 1),
                    6 => layer.Cell(x, y + 1) is { HasTile: true, Inactive: false, TileType: CactusTile },
                    _ => layer.CoastalSolid(x, y + 1)
                };
                if (!anchored) layer.KillCoastalDecoration(x, y);
                break;
            default:
                return false;
        }
        return true;
    }

    private static (int X, int Y) FindCactusFloor(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        int root = x;
        bool onCactus = layer.Cell(root, y) is { HasTile: true, TileType: CactusTile };
        while (onCactus)
        {
            y++;
            onCactus = layer.Cell(root, y) is { HasTile: true, TileType: CactusTile };
            if (onCactus) continue;
            if (root >= x && layer.Cell(root - 1, y) is { HasTile: true, TileType: CactusTile } &&
                layer.Cell(root - 1, y - 1) is { HasTile: true, TileType: CactusTile })
            {
                root--;
                onCactus = true;
            }
            else if (root <= x && layer.Cell(root + 1, y) is { HasTile: true, TileType: CactusTile } &&
                layer.Cell(root + 1, y - 1) is { HasTile: true, TileType: CactusTile })
            {
                root++;
                onCactus = true;
            }
        }
        return (root, y);
    }

    private static void FrameCoastalCactus(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        (int root, int floor) = FindCactusFloor(layer, position);
        TileSnapshot ground = layer.Cell(root, floor);
        int side = x - root;
        int left = ActiveType(x - 1, y), right = ActiveType(x + 1, y), up = ActiveType(x, y - 1), down = ActiveType(x, y + 1);
        bool supported = ground.HasTile && !ground.Inactive && !ground.HalfBlock && ground.Slope == 0 && IsCactusGround(ground.TileType);
        supported &= side != 0 ? down == CactusTile || left == CactusTile || right == CactusTile : down == CactusTile || down >= 0 && IsCactusGround((ushort)down);
        if (!supported) layer.KillCoastalDecoration(x, y);
        else
        {
            TileSnapshot tile = layer.Cell(x, y);
            int fx = tile.FrameX, fy = tile.FrameY;
            if (up == 227) up = CactusTile;
            if (side == 0)
            {
                bool west = left == CactusTile && ActiveType(x - 1, y + 1) != CactusTile && layer.Cell(x - 2, y).TileType != CactusTile;
                bool east = right == CactusTile && ActiveType(x + 1, y + 1) != CactusTile;
                fx = west ? (east ? 90 : 72) : (east ? 18 : 0);
                fy = up != CactusTile ? 0 : west || east || down >= 0 && layer.LateSolid((ushort)down) ? 36 : 18;
            }
            else if (side is -1 or 1)
            {
                bool joined = (side == -1 ? right : left) == CactusTile;
                fx = side == -1 ? 54 : 36;
                fy = up == CactusTile ? 18 : 0;
                bool corner = joined && down != CactusTile;
                if (corner && up != CactusTile) fx = 108;
                if (corner) fy = up != CactusTile && side == 1 ? 18 : 36;
            }
            if (tile.FrameX != fx || tile.FrameY != fy)
            {
                ref TileSnapshot target = ref layer.Cell(x, y, true);
                target.FrameX = (short)fx;
                target.FrameY = (short)fy;
                layer.FrameDecorationTile(x - 1, y);
                layer.FrameDecorationTile(x, y - 1);
                layer.FrameDecorationTile(x, y + 1);
                layer.FrameDecorationTile(x + 1, y);
            }
        }

        int ActiveType(int col, int row)
        {
            ref TileSnapshot neighbor = ref layer.Cell(col, row);
            return neighbor.HasTile ? neighbor.TileType : -1;
        }
        bool IsCactusGround(ushort type) => type is 53 or 112 or 116 or 234 || ((ICoastalPlantRules)layer._settings.StructureRules).CanGrowCactus(type);
    }

    private static void CheckCoastalFootprint(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        TileSnapshot tile = layer.Cell(x, y);
        bool flower = tile.TileType == 27, altar = tile.TileType == 237;
        int width = flower ? 2 : 3, height = flower ? 4 : 2;
        int left = x - tile.FrameX / 18 % width, top = y - tile.FrameY / 18 % height;
        int startX = tile.FrameX / (18 * width) * (18 * width);
        int startY = altar ? tile.FrameY / 36 * 36 : 0;
        bool intact = true;
        for (int col = left; col < left + width; col++)
        {
            for (int row = top; row < top + height; row++)
            {
                TileSnapshot part = layer.Cell(col, row);
                bool validX = flower ? part.FrameX / 18 % 2 == col - left : part.FrameX == startX + 18 * (col - left);
                intact &= part.HasTile && (!flower || !part.Inactive) && part.TileType == tile.TileType && validX && part.FrameY == startY + 18 * (row - top);
            }
            ushort ground = layer.Cell(col, top + height).TileType;
            intact &= altar ? layer.CoastalSupport(col, top + height) : layer.CoastalSolid(col, top + height) && (flower ? layer._settings.DecorationRules.SupportsPumpkin(27, ground) : TileID.Sets.Conversion.Sand[ground]);
        }
        if (!intact)
        {
            layer._breakingCoastalObject = true;
            for (int col = left; col < left + width; col++)
            for (int row = top; row < top + height + (altar ? 1 : 0); row++)
                if (layer.Cell(col, row) is { HasTile: true } cell && cell.TileType == tile.TileType) layer.KillCoastalDecoration(col, row);
            layer._breakingCoastalObject = false;
            if (!flower)
            {
                for (int col = left - 1; col <= left + width; col++)
                for (int row = top - 1; row <= top + height + (altar ? 1 : 0); row++) layer.FrameDecorationTile(col, row);
            }
        }
    }

    private static void CheckCoastalSapling(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        TileSnapshot part = layer.Cell(x, y);
        int top = part.FrameY % 40 == 18 ? y - 1 : y, styleY = part.FrameY / 40;
        TileSnapshot upper = top == y ? part : layer.Cell(x, top);
        TileSnapshot lower = top == y ? layer.Cell(x, top + 1) : part;
        TileSnapshot floor = layer.Cell(x, top + 2);
        bool intact = upper.TileType == part.TileType && lower.TileType == part.TileType && upper.FrameY == 40 * styleY && lower.FrameY == 40 * styleY + 18;
        intact &= layer.CoastalSupport(x, top + 2) || layer._settings.StructureRules.IsPlatform(floor.TileType);
        if (layer._settings.DecorationRules.TreeSaplings[upper.TileType])
        {
            int sapling = 20;
            int style = floor.TileType switch { 2 or 477 => 0, 147 => 1, 60 => 2, 23 or 661 => 3, 199 or 662 => 4, 109 or 492 => 5, 53 => 6, 116 => 7, 234 => 8, 112 => 9, 633 => 10, _ => -1 };
            if (style < 0 && !((ICoastalPlantRules)layer._settings.StructureRules).SaplingStyle(floor.TileType, ref sapling, ref style)) intact = false;
            if (intact && (upper.TileType != sapling || upper.FrameX / 54 != style))
            {
                short frame = (short)(style * 54 + layer._random.Next(3) * 18);
                for (int row = top; row <= top + 1; row++)
                {
                    ref TileSnapshot tile = ref layer.Cell(x, row, true);
                    tile.TileType = (ushort)sapling;
                    tile.FrameX = frame;
                }
            }
        }
        if (!intact)
        {
            layer._breakingCoastalObject = true;
            for (int row = top; row <= top + 1; row++)
                if (layer.Cell(x, row) is { HasTile: true } cell && cell.TileType == part.TileType) layer.KillCoastalDecoration(x, row);
            layer._breakingCoastalObject = false;
        }
    }

    private static void CheckCoastalGroundPlant(PassLayer layer, (int X, int Y) position)
    {
        (int x, int y) = position;
        TileSnapshot tile = layer.Cell(x, y), below = layer.Cell(x, y + 1);
        int ground = below.HasTile && !below.Inactive && !below.HalfBlock && below.Slope == 0 ? below.TileType : -1;
        bool valid = tile.TileType switch
        {
            3 or 73 => ground is 2 or 477 or 78 or 380 or 579,
            24 => ground is 23 or 661,
            61 or 74 => ground == 60,
            71 => ground == 70,
            110 or 113 => ground is 109 or 492,
            201 => ground is 199 or 662,
            _ => ground == 633
        };
        if (!valid)
        {
            bool special = tile.TileType is 3 or 110 or 24 && tile.FrameX == 144 || tile.TileType == 201 && tile.FrameX == 270;
            ref TileSnapshot plant = ref layer.Cell(x, y, true);
            if (tile.TileType is 3 or 73 or 74 && plant.FrameX >= 162) plant.FrameX = 126;
            int replacement = ground switch { 23 or 661 => 24, 2 or 477 => tile.TileType == 113 ? 73 : 3, 109 or 492 => tile.TileType == 73 ? 113 : 110, 199 or 662 => 201, 60 => 61, 70 => 71, _ => tile.TileType };
            if (ground is 23 or 661 && plant.FrameX >= 162) plant.FrameX = 126;
            if (ground == 60) while (plant.FrameX > 126) plant.FrameX -= 126;
            if (ground == 70) while (plant.FrameX > 72) plant.FrameX -= 72;
            if (replacement == tile.TileType) layer.KillCoastalDecoration(x, y);
            else
            {
                plant.TileType = (ushort)replacement;
                if (special) plant.FrameX = (short)(replacement == 201 ? 270 : 144);
            }
        }
    }

    private static void GrowCoastalCactus(PassLayer layer, int x, int y)
    {
        TileSnapshot tile = layer.Cell(x, y);
        bool eligible = tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.TileType is 53 or 80 or 112 or 116 or 234 && layer.Cell(x, y - 1).LiquidAmount == 0;
        if (eligible && (layer._settings.Remix && y > layer._region._worldSurface || !HasCoastalWater(layer, (x, y), CoastalWaterCheck.Cactus)))
        {
            if (tile.TileType == 80) GrowArm(x, y);
            else if (!layer.Cell(x, y - 1).HasTile && !layer.Cell(x - 1, y - 1).HasTile && !layer.Cell(x + 1, y - 1).HasTile)
            {
                int cacti = 0, sand = 0;
                for (int col = x - CactusScanRadius; col <= x + CactusScanRadius; col++)
                for (int row = y - 3; row <= y + 1; row++)
                {
                    TileSnapshot nearby = layer.Cell(col, row);
                    if (!nearby.HasTile) continue;
                    if (nearby.TileType == 80) cacti++;
                    if (nearby.TileType is 53 or 112 or 116 or 234 || ((ICoastalPlantRules)layer._settings.StructureRules).CanGrowCactus(nearby.TileType)) sand++;
                }
                if (cacti < 4 && sand > 10)
                {
                    if (layer._random.Next(2) == 0) layer.Cell(x, y, true).Slope = 0;
                    AddSegment(x, y - 1);
                }
            }
        }

        void AddSegment(int col, int row)
        {
            ref TileSnapshot segment = ref layer.Cell(col, row, true);
            segment.HasTile = true;
            segment.TileType = 80;
            layer.FrameDecorationSquare(col, row);
        }

        void GrowArm(int col, int row)
        {
            (int root, int floor) = FindCactusFloor(layer, (col, row));
            int height = floor - 1 - row, side = col - root, size = 0;
            for (int cx = root - 2; cx <= root + 2; cx++)
            for (int cy = floor - 12; cy < floor; cy++)
                if (layer.Cell(cx, cy) is { HasTile: true, TileType: CactusTile }) size++;
            if (size < layer._random.Next(11, layer._settings.Drunk ? 20 : 13))
            {
                if (side == 0 && height == 0)
                {
                    if (!layer.Cell(col, row - 1).HasTile) AddSegment(col, row - 1);
                }
                else if (side == 0)
                {
                    int direction = layer._random.Next(3) - 1;
                    bool growSide = direction != 1 && layer.Cell(col, row - 1) is { HasTile: true, TileType: CactusTile };
                    int dx = direction == -1 ? -1 : 1;
                    if (growSide && !layer.Cell(col + dx, row).HasTile && !layer.Cell(col + 2 * dx, row + 1).HasTile && !layer.Cell(col + dx, row - 1).HasTile && !layer.Cell(col + dx, row + 1).HasTile && !layer.Cell(col + 2 * dx, row).HasTile) AddSegment(col + dx, row);
                    else if (height < layer._random.Next(2, 8) && !(layer.Cell(col + 1, row - 1) is { HasTile: true, TileType: CactusTile }) && !layer.Cell(col, row - 1).HasTile) AddSegment(col, row - 1);
                }
                else if (!layer.Cell(col, row - 1).HasTile && !layer.Cell(col, row - 2).HasTile && !layer.Cell(col + side, row - 1).HasTile && layer.Cell(col - side, row - 1) is { HasTile: true, TileType: CactusTile }) AddSegment(col, row - 1);
            }
        }
    }

    private static void GrowInlandPlant(PassLayer layer, int x, int y)
    {
        bool cactus = false;
        if (layer._settings.Remix && y > layer._region._worldSurface)
        {
            if (layer.CoastalSolid(x, y) && layer.Cell(x, y + 1).TileType == 53 && layer.Cell(x, y + 2).TileType == 53)
            {
                layer.GrowPalmTree(x, y);
                cactus = !layer.Cell(x, y - 1).HasTile && layer._random.Next(3) == 0;
            }
        }
        else if (HasCoastalWater(layer, (x, y), CoastalWaterCheck.Cactus))
        {
            if (layer._random.Next(4) == 0) layer.GrowPalmTree(x, y);
        }
        else cactus = true;
        // 海岸不再与旧区两端重合。初始点和150次偏移都要容纳完整的沙量检测盒。
        if (cactus && layer.InsideDecorationRegion(x, y, CactusScanRadius + 1) && y >= 22)
        {
            GrowCoastalCactus(layer, x, y);
            for (int n = 0; n < 150; n++) GrowCoastalCactus(layer, layer._random.Next(x - 1, x + 2), layer._random.Next(y - 10, y + 2));
        }
    }

    private static bool PlaceBeachObject(PassLayer layer, int x, int ground)
    {
        bool submerged = ground >= 4 && layer.Cell(x, ground - 2).LiquidAmount == 255 && layer.Cell(x, ground - 3).LiquidAmount == 255 && layer.Cell(x, ground - 4).LiquidAmount == 255;
        bool selected = submerged || ground >= 2 && layer.Cell(x, ground - 2).LiquidAmount == 0 && ground < layer._region._worldSurface;
        if (selected)
        {
            int y = ground - 1;
            ushort type = submerged && layer._random.Next(2) == 0 ? (ushort)81 : (ushort)324;
            int style = 0;
            if (type == 324)
            {
                style = layer._random.Next(2);
                if (layer._random.Next(10) == 0) style = 2;
                if (layer._random.Next(10) == 0) style = 3;
                if (layer._random.Next(50) == 0) style = 4;
            }
            TileSnapshot floor = layer.Cell(x, ground);
            bool coralSupported = !layer.Cell(x, y - 1).HasTile && floor.HasTile && layer.LateSolid(floor.TileType) && !floor.HalfBlock && floor.Slope == 0;
            if ((type != 81 || coralSupported) && layer.PreparePlantPlacement((x, y), type))
            {
                if (type == 81)
                {
                    ref TileSnapshot coral = ref layer.Cell(x, y, true);
                    coral.FrameX = (short)(26 * layer._random.Next(6));
                    coral.HasTile = true;
                    coral.TileType = type;
                }
                else
                {
                    if (layer.CoastalSolid(x, ground))
                    {
                        ref TileSnapshot shell = ref layer.Cell(x, y, true);
                        shell.HasTile = true;
                        shell.TileType = type;
                        shell.FrameX = (short)(22 * layer._random.Next(3));
                        shell.FrameY = (short)(22 * style);
                    }
                    layer.FrameDecorationSquare(x, y);
                }
                if (layer.Cell(x, y).HasTile)
                {
                    if (layer._settings.StructureRules.BlocksWaterDrawing(type)) layer.SquareWallFrame(x, y);
                    layer.FrameDecorationSquare(x, y);
                }
            }
        }
        return selected;
    }

    private static void PlaceCoastalPlants(PassLayer layer, int x, int y)
    {
        TileSnapshot air = layer.Cell(x, y), floor = layer.Cell(x, y + 1);
        bool sand = TileID.Sets.Conversion.Sand[floor.TileType];
        bool shore = sand && layer.Region.Profile.ClimateAt(layer.PlantGlobalX(x)).Type is BiomeType.Ocean or BiomeType.Beach;
        if (!air.HasTile && air.WallType == 0 && air.LiquidAmount == 0 && floor.HasTile && !floor.Inactive && !floor.HalfBlock && floor.Slope is not (1 or 2) && sand && layer.LateSolid(floor.TileType))
        {
            bool watered = HasCoastalWater(layer, (x, y), shore ? CoastalWaterCheck.Beach : CoastalWaterCheck.Oasis);
            if (watered != shore)
            {
                ref TileSnapshot oat = ref layer.Cell(x, y, true);
                oat.HasTile = true;
                oat.Slope = 0;
                oat.HalfBlock = false;
                oat.TileType = 529;
                oat.FrameX = (short)(layer._random.Next(5) * 18);
                oat.FrameY = 0;
                if (layer._random.Next(2) == 0) oat.FrameX += 90;
                if (layer._random.Next(2) == 0) oat.FrameX += 90;
            }
        }
        int style = layer._random.Next(9);
        bool allowed = !shore && y >= 5 && y <= layer._settings.Height - 5 && sand;
        for (int col = x - 1; col <= x + 1 && allowed; col++)
        {
            allowed = layer.CoastalSolid(col, y + 1) && TileID.Sets.Conversion.Sand[layer.Cell(col, y + 1).TileType];
            for (int row = y - 1; row <= y && allowed; row++)
            {
                TileSnapshot tile = layer.Cell(col, row);
                allowed = (!tile.HasTile || tile.TileType == 529) && tile.LiquidAmount == 0;
            }
        }
        if (allowed && HasCoastalWater(layer, (x, y), CoastalWaterCheck.Oasis))
        {
            for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y; row++)
            {
                ref TileSnapshot tile = ref layer.Cell(col, row, true);
                tile.HasTile = true;
                tile.FrameX = (short)(54 * style + 18 * (col - x + 1));
                tile.FrameY = (short)(18 * (row - y + 1));
                tile.TileType = 530;
            }
        }
    }

    private enum CoastalWaterCheck { Cactus, Beach, Oasis }

    private static bool HasCoastalWater(PassLayer layer, (int X, int Y) center, CoastalWaterCheck check)
    {
        bool cactus = check == CoastalWaterCheck.Cactus;
        int radiusX = cactus ? 50 : check == CoastalWaterCheck.Beach ? BeachWaterRadius : 45;
        int radiusY = check == CoastalWaterCheck.Oasis ? 20 : 25;
        int first = Math.Max(0, center.Y - radiusY), last = Math.Min(layer._settings.Height - 1, center.Y + radiusY - (cactus ? 1 : 0));
        int right = Math.Min(layer._settings.Width - 1, center.X + radiusX - (cactus ? 1 : 0));
        int amount = 0, threshold = (cactus ? 26 : 20) * 255;
        TileCleanupPass.CoastalCandidates? candidates = layer._region._latePassIndex?.Coastal;
        for (int x = Math.Max(0, center.X - radiusX); x <= right && amount < threshold; x++)
        {
            // 末段已释放索引时回到相同范围的真实前态，不把未知列当作无水。
            ulong[]? wet = candidates?.CoastalAt(x).Wet;
            for (int word = first / 64; word <= last / 64; word++)
            {
                ulong bits = wet?[word] ?? ulong.MaxValue;
                if (word == first / 64) bits &= ulong.MaxValue << (first & 63);
                if (word == last / 64) bits &= ulong.MaxValue >> (63 - (last & 63));
                for (; bits != 0; bits &= bits - 1)
                {
                    int y = word * 64 + BitOperations.TrailingZeroCount(bits);
                    if (cactus || !layer.CoastalSolid(x, y)) amount += layer.Cell(x, y).LiquidAmount;
                }
            }
        }
        return amount >= threshold;
    }
}

internal interface ICoastalPlantRules
{
    bool CanGrowCactus(ushort type);
    bool SaplingStyle(int soil, ref int type, ref int style);
}
