using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

public sealed class FullDesertPass : BiomePass
{
    private const int SurfaceScanTop = 50;
    private const int SurfaceMargin = 5;
    private const int UnderworldDepth = 200;
    private const double ClusterReach = 10.0;
    private static readonly Point[] OutlineSteps = { new(1,0), new(-1,0), new(0,1), new(0,-1), new(1,1), new(1,-1), new(-1,1), new(-1,-1) };


    public FullDesertPass() : base("Full Desert", BiomeType.Desert, 2.0,
        PassCategory.TerrainShape,
        PassReadScope.TargetPlusLocalNeighbor, PassWriteScope.TargetChunkOnly,
        PassRandomMode.CoordinateSeeded)
    {

    }

    internal override int InputVersion => ChunkGenerator.RegionalFullDesertVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        RegionalTerrain region = ctx.Region;
        DesertField published;
        lock (region.GenerationLock)
        {
            if (region._desert is DesertField cached)
            {
                published = cached;
            }
            else
            {
                DesertField field = new(ctx);
                TerrainRegionSettings settings = field._settings;
                Random random = field._random;
                int[] surfaceByColumn = new int[settings.Width];
                int surfaceLimit = SurfaceScanTop + settings.Height / 2;
                MountCavesPass.SurfaceTileReader? surfaceReader = !settings.NotTheBees && !settings.DontStarve &&
                                                                  field._geometry.Width == ChunkGeometry.DefaultWidth && field._geometry.Height == ChunkGeometry.DefaultHeight
                    ? region.Jungle._surface : null;
                int mapStart = 0, mapBottom = 0;
                double mapAverage = 0;
                int half = settings.Width / 2, side = settings.DungeonSide;
                BiomeLayout layout = region.Layout;
                int center = layout.Desert;
                int tries = 0;
                double scale = (double)settings.Width / WorldGen.WorldSizeSmallX;
                // 混合尺寸窗口沿纵轴采用母本同高度的世界规格，横轴仍按区域宽度计算。
                int verticalWidth = settings.Width;
                {
                    int widthForHeight = settings.Height switch
                    {
                        <= WorldGen.WorldSizeSmallY => WorldGen.WorldSizeSmallX,
                        <= WorldGen.WorldSizeMediumY => WorldGen.WorldSizeMediumX,
                        _ => WorldGen.WorldSizeLargeX
                    };
                    verticalWidth = Math.Min(verticalWidth, widthForHeight);
                }
                double verticalScale = (double)verticalWidth / WorldGen.WorldSizeSmallX;
                int clusterColumns = (int)(80.0 * scale);
                int width = clusterColumns * 4;
                int[] heights = new int[width + SurfaceMargin * 2];
                int clusterRows;
                Rectangle sand;
                while (true)
                {
                    clusterRows = (int)((random.NextDouble() * 0.5 + 1.5) * 170.0 * verticalScale);
                    if (settings.Remix) clusterRows = (int)(340.0 * verticalScale);
                    int left = center - width / 2;
                    field.SelectEventColumn(center);
                    ReadSurface(left - SurfaceMargin);
                    bool valid = true;
                    for (int x = left; !field.SkipTileCheck && x < left + width; x++)
                    {
                        if (field.Cell(x, mapBottom).TileType is 59 or 60 or 147 or 161) { valid = false; break; }
                    }
                    if (valid)
                    {
                        int top = (int)(mapAverage + mapBottom) / 2, hiveTop = top + random.Next(40, 60);
                        // 地狱上沿之上保留蜂巢外圈和装饰刷新的邻格，簇布局与写入使用同一行数。
                        clusterRows = Math.Min(clusterRows, (settings.Height - UnderworldDepth - DesertField.HiveMargin - 3 - hiveTop) / 2);
                        int height = clusterRows * 2, shift = settings.Anniversary ? (int)(20 * verticalScale) : 0;
                        field.Combined = new Rectangle(left, top, width, hiveTop + height - top);
                        field.Hive = new Rectangle(left, hiveTop + shift, width, height - shift);
                        sand = new Rectangle(left, top, width, hiveTop + height / 2 - top + shift);
                        break;
                    }
                    {
                        // 重试只在已预留的蜂巢走廊内进行，不能从另一侧穿回雪带。
                        tries++;
                        int delta = (tries + 1) / 2;
                        field.SkipTileCheck = delta > layout.DesertTravel;
                        center = field.SkipTileCheck ? layout.Desert : layout.Desert + (tries % 2 == 1 ? delta : -delta);
                        continue;
                    }
                }

                PlaceMound();
                // 保留铺沙后从左到右的首次读块顺序，只查被挖空后可能露出的部分。
                for (int column = 0; column < heights.Length; column++)
                {
                    int y = heights[column];
                    while (y < surfaceLimit && !field.Cell(mapStart + column, y).HasTile) y++;
                    heights[column] = y;
                }
                PlaceEntrance(field, (heights, mapStart, sand.Top));
                List<Point> sandstone = PlaceClusters(field, (clusterColumns, clusterRows));
                field.LiquidCount = region.Jungle.LiquidCount;
                AddTileVariance(field, sandstone);
                Rectangle area = Rectangle.Inflate(field.Hive, DesertField.HiveMargin, DesertField.HiveMargin);
                int firstX = Math.Max(1, area.Left), firstY = Math.Max(1, area.Top);
                field.InteriorColumns = new int[settings.Height * DesertField.FrameColumns];
                int[] wallMasks = new int[area.Height];
                Array.Fill(wallMasks, -1);
                for (int x = firstX; x < Math.Min(settings.Width - 1, area.Right); x++)
                {
                    int centerMask = -1;
                    for (int y = firstY; y < Math.Min(settings.Height - 1, area.Bottom); y++)
                    {
                        // 此段不改墙类型。左列和上一行已覆盖其余七格，中心仍按原时序抽样。
                        if (x == firstX || y == firstY) field.SquareWallFrame(x, y);
                        else
                        {
                            FrameWall((x, y), true, centerMask);
                            // 上一列同一行的右下格就是本列下一行的中心。先取旧值再覆盖。
                            int row = y - firstY;
                            centerMask = wallMasks[row];
                            wallMasks[row] = FrameWall((x + 1, y + 1), false);
                        }
                        field.FrameHive(x, y);
                        field.FrameHive(x + 1, y);
                        field.FrameHive(x - 1, y);
                        field.FrameHive(x, y + 1);
                        field.FrameHive(x, y - 1);
                    }
                }
                field.InteriorColumns = null;
                if (settings.Remix) ConvertExposedRemixSand(field);
                field.FinishEdits();
                Rectangle structure = new(field.Combined.X, 50, field.Combined.Width, field.Combined.Bottom - 20);
                field.Result = (Rectangle.Inflate(field.Combined, 10, 10), field.Hive, field.HiveBounds, structure, field.SkipTileCheck);
                region._desert = field;
                published = field;

                int FrameWall((int X, int Y) at, bool reset, int mask = -1)
                {
                    (int x, int y) = at;
                    ref TileSnapshot tile = ref field.Cell(x, y);
                    if (tile.WallType != 0)
                    {
                        if (mask < 0)
                            mask = (field.Cell(x, y - 1).WallType != 0 ? 1 : 0) | (field.Cell(x - 1, y).WallType != 0 ? 2 : 0) |
                                (field.Cell(x + 1, y).WallType != 0 ? 4 : 0) | (field.Cell(x, y + 1).WallType != 0 ? 8 : 0);
                        int variant = reset ? random.Next(3) : tile.WallFrameBits & 3;
                        ushort frame = DecorationFraming.DesertWallFrame(mask, x, y, variant);
                        if (tile.WallFrameBits != frame) field.Cell(x, y, true).WallFrameBits = frame;
                    }
                    return mask;
                }

                void ReadSurface(int start)
                {
                    mapStart = start;
                    int total = 0, bottom = 0;
                    for (int x = start; x < start + heights.Length; x++)
                    {
                        ref int surface = ref surfaceByColumn[x];
                        if (surface == 0)
                        {
                            surface = surfaceLimit;
                            // 草地补格要求同列上方已有泥土，之后丛林和泥草只改材质或清块。
                            // 选址只查 HasTile，跳过空段无需装入整块泥草前态。验材仍读实际图格。
                            int first = surfaceReader == null ? SurfaceScanTop : Math.Max(SurfaceScanTop, surfaceReader.FirstPossibleRow(x, surfaceLimit));
                            (int colSlot, int colCell) = field._columnIndex[x];
                            for (int y = first; y < surfaceLimit && surface == surfaceLimit;)
                            {
                                (int rowSlot, int rowCell) = field._rowIndex[y];
                                JungleBlock block = field._blocks[field.BufferSlot(colSlot + rowSlot)] ??= field.LoadInput(field._geometry.GetChunkCoord(x, y));
                                int end = Math.Min(surfaceLimit, y + field._geometry.Height - rowCell);
                                for (int index = colCell + rowCell; y < end; y++, index++)
                                {
                                    if (!block.Tiles[index].HasTile) continue;
                                    surface = y;
                                    break;
                                }
                            }
                        }
                        heights[x - start] = surface;
                        total += surface;
                        bottom = Math.Max(surface, bottom);
                    }
                    mapBottom = Math.Min(bottom, region._worldSurface - 10);
                    mapAverage = (double)total / heights.Length;
                }

                void PlaceMound()
                {
                    int height = Math.Min(sand.Height, field.Hive.Height / 2);
                    int drift = 0, surfaceDrift = 0;
                    for (int i = -SurfaceMargin; i < sand.Width + SurfaceMargin; i++)
                    {
                        int x = sand.X + i;
                        double t = (double)(i + SurfaceMargin) / (sand.Width + SurfaceMargin * 2) * 2.0 - 1.0;
                        if (i % 3 == 0) drift = Math.Clamp(drift + random.Next(-1, 2), -10, 10);
                        surfaceDrift = Math.Clamp(surfaceDrift + random.Next(-1, 2), -10, 10);
                        int top = sand.Top + height - (int)(Math.Sqrt(1.0 - t * t * t * t) * height) + drift;
                        ref int surface = ref heights[x - mapStart];
                        if (Math.Abs(t) < 1)
                        {
                            double smooth = (Math.Abs(t) - 0.5) / (0.8 - 0.5);
                            int clear = Math.Min(top, 10 + (int)(sand.Top - smooth * smooth * smooth * 20) + surfaceDrift);
                            for (int y = surface - 1; y < clear; y++)
                            {
                                ref TileSnapshot tile = ref field.Cell(x, y, true);
                                tile.HasTile = false;
                                tile.WallType = 0;
                            }
                            surface = Math.Max(surface, clear);
                        }
                        // 清空区间在 clear 前结束，铺沙从 top 开始。墙帧不改变相邻列的 HasTile。
                        surface = Math.Clamp(Math.Min(surface, top), SurfaceScanTop, surfaceLimit);
                        int centerMask = -1;
                        for (int y = sand.Bottom - 1; y >= top; y--)
                        {
                            ref TileSnapshot tile = ref field.Cell(x, y, true);
                            if (!settings.Remix) tile.LiquidAmount = 0;
                            tile.HasTile = true;
                            tile.TileType = 53;
                            tile.HalfBlock = false;
                            tile.Slope = 0;
                            // 清墙只在列首发生。向上铺沙时只有新的顶行和中心需要刷墙帧。
                            if (y == sand.Bottom - 1) field.SquareWallFrame(x, y);
                            else
                            {
                                FrameWall((x - 1, y - 1), false);
                                int nextMask = FrameWall((x, y - 1), false);
                                FrameWall((x, y), true, centerMask);
                                centerMask = nextMask;
                                FrameWall((x + 1, y - 1), false);
                            }
                        }
                    }
                }
            }
        }
        if (!ctx.IsPreparingInput)
        {
            ChunkCoord owner = ctx.RegionOwner;
            if (published.Changes.TryGetValue(owner, out (int Index, TileSnapshot Tile)[]? changes))
            {
                foreach ((int index, TileSnapshot tile) in changes)
                {
                    int x = index / ctx.Geometry.Height, y = index % ctx.Geometry.Height;
                    ctx.Chunk.SetTileWithoutDirty(x, y, tile);
                    if (published.Combined.Contains(ctx.RegionStartX + x, ctx.GlobalY(y)))
                        ctx.BiomeMap[x, y] = BiomeType.Desert;
                }
            }
            if (published.Water.TryGetValue(owner, out List<(int X, int Y, int Order)>? queue))
            {
                int start = ctx.RegionStartX;
                foreach ((int x, int y, int order) in queue)
                {
                    long global = ctx.GlobalX(x - start);
                    if (order < ActiveLiquidLimit) ctx.Chunk.Liquids.Add(new StoredLiquid { GlobalX = global, Y = y, InitialWaveOrder = order });
                    else ctx.Chunk.LiquidBuffers.Add(new StoredLiquidBuffer { GlobalX = global, Y = y, InitialWaveOrder = order });
                }
            }
        }
    }

    private static void PlaceEntrance(DesertField field, (int[] Heights, int Start, int SandTop) map)
    {
        (int[] heights, int mapStart, int sandTop) = map;
        if (!field._settings.Anniversary && field._random.NextDouble() <= field._settings.DesertEntranceChance)
        {
            int style = field._random.Next(4);
            if (style == 0) ChambersEntrance();
            else if (style == 3) PitEntrance();
            else
            {
                int count = field._random.Next(2, 4);
                for (int i = 1; i <= count; i++)
                {
                    int radius = style == 2 ? field._random.Next(13, 16) : field._random.Next(15, 18);
                    int x = field.Combined.Left + (int)((double)i / (count + 1) * heights.Length);
                    TunnelEntrance(new Point(x, heights[x - mapStart]), radius, style == 1);
                }
            }
        }

        void SetEntranceTile(int x, int y, ushort type)
        {
            ref TileSnapshot tile = ref field.Cell(x, y, true);
            // Actions.SetTile 保留导线、制动器及随机帧号，只重置帧坐标。
            tile.HasTile = true;
            tile.TileType = type;
            tile.WallType = 0;
            tile.WallFrameBits &= 3;
            tile.FrameX = 0;
            tile.FrameY = 0;
            tile.TileColor = tile.WallColor = tile.LiquidAmount = tile.Slope = 0;
            tile.HalfBlock = tile.CheckingLiquid = false;
            tile.InvisibleBlock = tile.InvisibleWall = tile.FullbrightBlock = tile.FullbrightWall = false;
            tile.LiquidType = (ushort)LiquidID.Water;
        }

        void PlaceEntranceWall(int x, int y, ushort wall)
        {
            field.Cell(x, y, true).WallType = wall;
            field.SquareWallFrame(x, y);
            field.SquareWallFrame(x + 1, y);
            field.SquareWallFrame(x - 1, y);
            field.SquareWallFrame(x, y - 1);
            field.SquareWallFrame(x, y + 1);
        }

        void Blotches(int x, int y, Action<int,int> action)
        {
            field._random.NextDouble();
            if (field._random.NextDouble() < 0.3)
            {
                int left = field._random.Next(-1, 1), right = field._random.Next(2);
                int top = field._random.Next(-1, 1), bottom = field._random.Next(2);
                for (int i = left; i <= right; i++)
                    for (int j = top; j <= bottom; j++) action(x + i, y + j);
            }
            else action(x, y);
        }

        static void Circle(Point center, Size radius, Action<int,int> action)
        {
            int extent = (radius.Width + 1) * (radius.Width + 1);
            for (int y = -radius.Height; y <= radius.Height; y++)
            {
                double scaled = (double)radius.Width / radius.Height * y;
                int half = Math.Min(radius.Width, (int)Math.Sqrt(extent - scaled * scaled));
                for (int x = -half; x <= half; x++) action(center.X + x, center.Y + y);
            }
        }

        void TunnelEntrance(Point origin, int radius, bool anthill)
        {
            HashSet<Point> shape = new();
            int direction = anthill ? -1 : 1, tailY = origin.Y + (anthill ? 6 : 0);
            if (!anthill)
            {
                for (int x = origin.X - radius; x < origin.X + radius; x++)
                    for (int y = origin.Y - 2 * radius; y < origin.Y; y++) TailCell(x, y);
            }
            int end = ((int)((tailY + direction * 1.5 * radius) * 16)) >> 4;
            int last = Math.Abs(end - tailY) - 1;
            for (int i = 0; i <= last; i++)
            {
                double width = radius * (1.0 - (double)i / last);
                int left = (int)((origin.X + direction * width) * 16) >> 4;
                int right = (int)((origin.X - direction * width) * 16) >> 4;
                if (left == right) TailCell(left, tailY + i * direction);
                else for (int x = left; x != right; x -= direction) TailCell(x, tailY + i * direction);
            }
            if (!anthill)
            {
                foreach (Point p in shape)
                    for (int x = p.X - 1; x <= p.X + 1; x++)
                        for (int y = p.Y; y <= p.Y + 2; y++)
                        {
                            if (!field.Cell(x, y).HasTile) continue;
                            Smooth(field, (x + 1, y)); Smooth(field, (x - 1, y)); Smooth(field, (x, y + 1)); Smooth(field, (x, y - 1)); Smooth(field, (x, y));
                        }
            }
            int column = origin.X;
            int first = anthill ? origin.Y - radius - 3 : origin.Y + (int)(radius * 1.5);
            for (int y = first; y < field.Hive.Top + (origin.Y - sandTop) * 2 + 12; y++)
            {
                if (anthill && y < origin.Y) Carve(column, y);
                else Blotches(column, y, Carve);
                Circle(new Point(column, y), new Size(2, 3), Harden);
                if (y % 3 != 0 || anthill && y < origin.Y) continue;
                column += field._random.Next(-1, 2);
                Blotches(column, y, Carve);
                if (anthill && y >= origin.Y + 5)
                {
                    Circle(new Point(column, y), new Size(radius, 3), (x, row) => { if (field.Cell(x, row).WallType != 187) SetEntranceTile(x, row, 53); });
                    Circle(new Point(column, y), new Size(radius - 2, 3), (x, row) => PlaceEntranceWall(x, row, 187));
                }
                Circle(new Point(column, y), new Size(2, 3), Harden);
            }
            if (anthill)
            {
                Circle(new Point(origin.X, tailY - (int)(radius * 1.5) + 3), new Size(radius / 2, radius / 3), (x, y) =>
                {
                    ref TileSnapshot tile = ref field.Cell(x, y, true);
                    tile.HasTile = tile.Inactive = tile.HalfBlock = false;
                    tile.Slope = 0;
                    for (int i = x - 1; i <= x + 1; i++)
                        for (int j = y - 1; j <= y + 1; j++) PlaceEntranceWall(i, j, 0);
                });
                foreach (Point p in shape) Smooth(field, (p.X, p.Y));
            }
            else foreach (Point p in shape) PlaceEntranceWall(p.X, p.Y + 2, 0);

            void TailCell(int x, int y)
            {
                if (anthill) SetEntranceTile(x, y, 53);
                else field.Cell(x, y, true) = default;
                shape.Add(new Point(x, y));
            }
            void Carve(int x, int y)
            {
                if (field.Cell(x, y).HasTile) { field.Cell(x, y, true) = default; PlaceEntranceWall(x, y, 187); }
            }
            void Harden(int x, int y)
            {
                if (field.Cell(x, y).HasTile) { SetEntranceTile(x, y, 397); PlaceEntranceWall(x, y, 187); }
            }
        }

        void PitEntrance()
        {
            int radius = field._random.Next(6, 9), center = field.Combined.Left + field.Combined.Width / 2;
            for (int dx = -radius - 3; dx < radius + 3; dx++)
            {
                int x = center + dx, top = heights[x - mapStart];
                for (int y = top; y <= field.Hive.Top + 10; y++)
                {
                    double t = Math.Clamp((double)(y - top) / (field.Hive.Top - sandTop), 0, 1);
                    double k = Math.Clamp((t - 0.6) / 0.4, 0, 1);
                    double smooth = 1.0 - Math.Cos(k * 3.1415927410125732) * 0.5 - 0.5;
                    int width = (int)(radius * (t < 0.6 ? 1 : (1 - smooth) * 0.5 + 0.5));
                    if (Math.Abs(dx) < width) field.Cell(x, y, true) = default;
                    else if (Math.Abs(dx) < width + 3 && t > 0.35)
                        field.Cell(x, y, true) = new TileSnapshot { HasTile = true, TileType = 397, WallType = field.Cell(x, y).WallType };
                    double offset = Math.Abs((double)dx / radius);
                    if (Math.Abs(dx) < width + 3 && y - heights[center - mapStart] > 15 - 3 * (offset * offset))
                    {
                        field.Cell(x, y, true).WallType = 187;
                        field.SquareWallFrame(x, y - 1); field.SquareWallFrame(x, y);
                    }
                }
            }
            radius += 4;
            for (int dx = -radius; dx < radius; dx++)
                for (int y = 0; y < Math.Min(10, (radius - Math.Abs(dx)) * (radius - Math.Abs(dx))); y++)
                    field.Cell(center + dx, y + heights[center + dx - mapStart], true) = default;
        }

        void ChambersEntrance()
        {
            int cx = field.Combined.Left + field.Combined.Width / 2 + field._random.Next(-40, 41), cy = heights[cx - mapStart];
            HashSet<Point> mound = new(), chambers = new();
            Circle(new Point(cx, cy + 2), new Size(24, 12), (x, y) => Blotches(x, y, (i, j) => { SetEntranceTile(i, j, 53); mound.Add(new(i, j)); }));
            int dir = field._random.Next(2) != 0 ? 1 : -1, count = field._random.Next(2, 4);
            List<(Point P, int Direction)> path = new() { (new Point(cx - dir * 26, cy - 8), dir) };
            for (int i = 1; i <= count; i++)
            {
                int y = cy + (int)((double)i / count * (field.Hive.Top - cy)) + field._random.Next(-8, 9);
                int x = cx + dir * field._random.Next(20, 41), half = field._random.Next(18, 29) / 2;
                Circle(new Point(x, y), new Size(half, 3), (col, row) => Blotches(col, row, (u, v) =>
                { field.Cell(u, v, true) = default; chambers.Add(new(u, v)); PlaceEntranceWall(u, v, 187); }));
                path.Add((new Point(x - dir * half, y), -dir));
                dir = -dir;
            }
            foreach (Point p in chambers)
                foreach (Point step in OutlineSteps)
                {
                    Point q = new(p.X + step.X, p.Y + step.Y);
                    if (chambers.Contains(q)) continue;
                    for (int x = q.X - 1; x <= q.X + 1; x++)
                        for (int y = q.Y - 1; y <= q.Y + 1; y++)
                        {
                            ref TileSnapshot neighbor = ref field.Cell(x, y);
                            if (!neighbor.HasTile || neighbor.TileType != 53) continue;
                            SetEntranceTile(x, y, 397); PlaceEntranceWall(x, y, 187);
                        }
                }
            for (int i = 1; i < path.Count; i++)
            {
                (Point a, int left) = path[i - 1]; (Point b, int right) = path[i];
                double width = Math.Abs(b.X - a.X) * 1.5;
                for (double t = 0; t <= 1; t += 0.02)
                {
                    double mx = Lerp(a.X, b.X, t), my = Lerp(a.Y, b.Y, t);
                    int cxPath = (int)Lerp(Lerp(a.X + left * width * t, mx, t), Lerp(mx, b.X + right * width * (1 - t), t), t);
                    int cyPath = (int)Lerp(Lerp(a.Y, my, t), Lerp(my, b.Y, t), t);
                    for (int x = cxPath; x < cxPath + 2; x++)
                        for (int y = cyPath; y < cyPath + 4; y++)
                            if (field.Cell(x, y).HasTile) Blotches(x, y, Tunnel);
                }
            }
            for (int x = cx - 29; x < cx + 29; x++)
                for (int y = cy - 10; y < cy + 2; y++)
                {
                    if (mound.Contains(new Point(x, y))) continue;
                    for (int u = x - 1; u <= x + 1; u++)
                        for (int v = y - 1; v <= y + 1; v++) PlaceEntranceWall(u, v, 0);
                }

            static double Lerp(double a, double b, double t) => a + (b - a) * t;
            void Tunnel(int x, int y)
            {
                field.Cell(x, y, true) = default;
                for (int u = x - 1; u <= x + 1; u++)
                    for (int v = y - 1; v <= y + 1; v++)
                    {
                        PlaceEntranceWall(u, v, 187);
                        ref TileSnapshot neighbor = ref field.Cell(u, v);
                        if (neighbor.HasTile && neighbor.TileType == 53) SetEntranceTile(u, v, 397);
                    }
            }
        }
    }

    private static List<(double X, double Y)[]> BuildClusters(DesertField field, (int Columns, int Rows) size)
    {
        (int clusterColumns, int clusterRows) = size;
        int rx = clusterColumns / 2 - 1, ry = clusterRows / 2 - 1;
        bool[,] occupied = new bool[clusterColumns, clusterRows];
        for (int y = 0; y <= ry * 2; y++)
        {
            double t = (double)rx / ry * (y - ry);
            int radius = Math.Min(rx, (int)Math.Sqrt((rx + 1) * (rx + 1) - t * t));
            for (int x = rx - radius; x <= rx + radius; x++) occupied[x, y] = field._random.Next(2) == 0;
        }
        List<List<Point>> groups = new();
        int[,] indices = new int[clusterColumns, clusterRows];
        for (int x = 0; x < clusterColumns; x++)
        {
            for (int y = 0; y < clusterRows; y++)
            {
                indices[x, y] = -1;
                if (!occupied[x, y] || field._random.Next(2) != 0) continue;
                List<Point> group = new();
                Search(x, y, 2, group);
                if (group.Count > 2) groups.Add(group);
            }
        }
        for (int i = 0; i < groups.Count; i++)
            foreach (Point p in groups[i]) indices[p.X, p.Y] = i;
        foreach (List<Point> group in groups)
        {
            foreach (Point p in group)
            {
                int id = indices[p.X, p.Y];
                if (id == -1) break;
                if (p.X > 0) Claim(p.X - 1, p.Y, id);
                if (p.X + 1 < clusterColumns) Claim(p.X + 1, p.Y, id);
                if (p.Y > 0) Claim(p.X, p.Y - 1, id);
                if (p.Y + 1 < clusterRows) Claim(p.X, p.Y + 1, id);
            }
        }
        foreach (List<Point> group in groups) group.Clear();
        for (int x = 0; x < clusterColumns; x++)
            for (int y = 0; y < clusterRows; y++)
                if (indices[x, y] >= 0) groups[indices[x, y]].Add(new Point(x, y));
        List<(double X, double Y)[]> clusters = new();
        foreach (List<Point> group in groups)
        {
            if (group.Count < 4) continue;
            (double, double)[] cluster = new (double, double)[group.Count];
            for (int i = 0; i < group.Count; i++)
                cluster[i] = (group[i].X + (field._random.NextDouble() - 0.5) * 0.5, group[i].Y + (field._random.NextDouble() - 0.5) * 0.5);
            clusters.Add(cluster);
        }
        return clusters;

        void Search(int x, int y, int depth, List<Point> cells)
        {
            cells.Add(new Point(x, y));
            occupied[x, y] = false;
            if (depth > 0)
            {
                if (x > 0 && occupied[x - 1, y]) Search(x - 1, y, depth - 1, cells);
                if (x + 1 < clusterColumns && occupied[x + 1, y]) Search(x + 1, y, depth - 1, cells);
                if (y > 0 && occupied[x, y - 1]) Search(x, y - 1, depth - 1, cells);
                if (y + 1 < clusterRows && occupied[x, y + 1]) Search(x, y + 1, depth - 1, cells);
            }
        }
        void Claim(int x, int y, int id)
        {
            int old = indices[x, y];
            if (old >= 0 && old != id)
            {
                int owner = field._random.Next(2) == 0 ? -1 : id;
                foreach (Point p in groups[old]) indices[p.X, p.Y] = owner;
            }
        }
    }

    private static List<Point> PlaceClusters(DesertField field, (int Columns, int Rows) size)
    {
        (int clusterColumns, int clusterRows) = size;
        List<(double X, double Y)[]> clusters = BuildClusters(field, size);
        Rectangle area = Rectangle.Inflate(field.Hive, DesertField.HiveMargin, DesertField.HiveMargin);
        ulong fast = unchecked((ulong)field._fileSeed) ^ RegionalTileField.FastSeed(57005);
        // 每簇满足纵向距离条件的行连续。沿用逐行的浮点判定，避免反算端点时改变边界取舍。
        double[] gridY = new double[area.Height];
        double[] normalizedYSquared = new double[area.Height];
        for (int row = 0; row < area.Height; row++)
        {
            double vertical = (area.Top + row - field.Hive.Y - 1.0) / field.Hive.Height;
            gridY[row] = vertical * clusterRows;
            double ny = vertical * 2 - 1;
            normalizedYSquared[row] = ny * ny;
        }
        (int Start, int End, int Offset)[] ranges = new (int, int, int)[clusters.Count];
        int maxPoints = 0, rowCount = 0;
        for (int i = 0; i < clusters.Count; i++)
        {
            double centerY = clusters[i][0].Y;
            int start = 0, stop = field.Hive.Height > 0 ? gridY.Length : 0;
            while (start < stop)
            {
                int mid = (start + stop) >> 1;
                if (centerY - gridY[mid] > ClusterReach) start = mid + 1;
                else stop = mid;
            }
            while (start < gridY.Length && !(Math.Abs(centerY - gridY[start]) <= ClusterReach)) start++;
            int end = start;
            while (end < gridY.Length && Math.Abs(centerY - gridY[end]) <= ClusterReach) end++;
            ranges[i] = (start, end, rowCount);
            rowCount += end - start;
            maxPoints = Math.Max(maxPoints, clusters[i].Length);
        }
        // 每簇只存有效行的纵向最小平方差。横纵最小值可以来自不同点，和仍是每个分母的下界。
        double[] nearestYSquared = new double[rowCount];
        for (int i = 0; i < clusters.Count; i++)
        {
            (double X, double Y)[] cluster = clusters[i];
            (int start, int end, int offset) = ranges[i];
            for (int row = start; row < end; row++)
            {
                double gy = gridY[row], nearest = double.PositiveInfinity;
                for (int point = 0; point < cluster.Length; point++)
                {
                    double delta = cluster[point].Y - gy;
                    nearest = Math.Min(nearest, delta * delta);
                }
                nearestYSquared[offset++] = nearest;
            }
        }
        // 首点两轴均在 ClusterReach 内。下界向下取整，按原加法次序累加上界，不能改为点数乘倒数。
        const int DistanceCount = (int)(2 * ClusterReach * ClusterReach) + 1;
        double[] upperBounds = new double[(maxPoints + 1) * DistanceCount];
        for (int distance = 0; distance < DistanceCount; distance++)
        {
            double term = distance == 0 ? double.PositiveInfinity : 1.0 / distance;
            double sum = 0;
            for (int count = 1; count <= maxPoints; count++)
            {
                sum += term;
                upperBounds[count * DistanceCount + distance] = sum;
            }
        }
        const int BandWidth = 16;
        int[] candidates = new int[clusters.Count];
        int candidateCount = 0, nextBand = area.Left;
        double[] squares = new double[maxPoints];
        (double First, double Second, int Strongest)[] scores = new (double, double, int)[area.Height];
        List<Point> smooth = new();
        int left = field._settings.Width, right = 0, high = field._settings.Height, low = 0;
        for (int x = area.Left; x < area.Right; x++)
        {
            int dx = x - field.Hive.X;
            double horizontal = (dx - 2.0) / field.Hive.Width;
            double gx = horizontal * clusterColumns;
            double nx = horizontal * 2 - 1;
            double nxSquared = nx * nx;
            // gx 单调递增。用原式计算列带两端，按簇序筛选，逐列仍用原距离判定。
            if (x == nextBand)
            {
                nextBand = Math.Min(x + BandWidth, area.Right);
                double lastGx = (nextBand - 1 - field.Hive.X - 2.0) / field.Hive.Width * clusterColumns;
                candidateCount = 0;
                for (int i = 0; i < clusters.Count; i++)
                {
                    double centerX = clusters[i][0].X;
                    if (centerX - gx < -ClusterReach || centerX - lastGx > ClusterReach) continue;
                    candidates[candidateCount++] = i;
                }
            }
            Array.Fill(scores, (0.0, 0.0, -1));
            for (int candidate = 0; candidate < candidateCount; candidate++)
            {
                int i = candidates[candidate];
                (double X, double Y)[] cluster = clusters[i];
                if (Math.Abs(cluster[0].X - gx) > ClusterReach) continue;
                double nearestXSquared = double.PositiveInfinity;
                for (int point = 0; point < cluster.Length; point++)
                {
                    double delta = cluster[point].X - gx;
                    double square = delta * delta;
                    squares[point] = square;
                    nearestXSquared = Math.Min(nearestXSquared, square);
                }
                int boundOffset = cluster.Length * DistanceCount;
                (int start, int end, int offset) = ranges[i];
                for (int row = start; row < end; row++)
                {
                    ref (double First, double Second, int Strongest) score = ref scores[row];
                    int distance = (int)(nearestXSquared + nearestYSquared[offset++]);
                    if (upperBounds[boundOffset + distance] <= score.Second) continue;
                    double gy = gridY[row], sum = 0;
                    for (int point = 0; point < cluster.Length; point++)
                    {
                        double delta = cluster[point].Y - gy;
                        sum += 1.0 / (squares[point] + delta * delta);
                    }
                    if (sum > score.First)
                    {
                        score.Second = score.First;
                        score.First = sum;
                        score.Strongest = i;
                    }
                    else if (sum > score.Second) score.Second = sum;
                }
            }
            for (int y = area.Top; y < area.Bottom; y++)
            {
                if (x < 1 || x >= field._settings.Width - 1 || y < 1 || y >= field._settings.Height - 1) continue;
                int bits, roll;
                do { fast = RegionalTileField.FastSeed(fast); bits = (int)(fast >> 17); roll = bits % 3; } while (unchecked(bits - roll + 2) < 0);
                ushort sand = roll == 0 ? (ushort)397 : (ushort)53;
                int dy = y - field.Hive.Y;
                (double first, double second, int strongest) = scores[y - area.Top];
                double total = first + second;
                bool fringe = total <= 3.5 && Math.Sqrt(nxSquared + normalizedYSquared[y - area.Top]) >= 0.8;
                if (total <= 0.25 && fringe) continue;
                left = Math.Min(left, x); right = Math.Max(right, x);
                high = Math.Min(high, y); low = Math.Max(low, y);
                if (total <= 0.7 && fringe)
                {
                    ulong modifier = unchecked((ulong)(dx + 2654435769u + ((long)dy << 6)) + ((ulong)dy >> 2));
                    int draw = unchecked((int)(RegionalTileField.FastSeed(fast ^ RegionalTileField.FastSeed(modifier)) >> 16));
                    if ((float)draw * 4.656613E-10f >= (total - 0.25) / 0.45) continue;
                }
                ref TileSnapshot tile = ref field.Cell(x, y, true);
                byte liquid = tile.LiquidAmount;
                bool dry = !field._settings.Remix || y <= field._region._rockLayer + field._random.Next(-1, 2);
                if (total > 3.5)
                {
                    tile = default;
                    if (dry)
                    {
                        tile.WallType = 187;
                        if (strongest % 15 == 2)
                        {
                            tile.HasTile = true;
                            tile.TileType = 404;
                            smooth.Add(new Point(x, y));
                        }
                    }
                }
                else
                {
                    bool sandstone = total > 1.8;
                    bool unsafeWall = sandstone || fringe && total <= 0.7;
                    if (dry) tile.WallType = unsafeWall ? (ushort)187 : (ushort)216;
                    if (unsafeWall && y < field._region._worldSurface || !unsafeWall && dry) tile.LiquidAmount = 0;
                    else if (unsafeWall && !field._settings.Remix) tile.LiquidType = (ushort)LiquidID.Lava;
                    if (!fringe || tile.HasTile)
                    {
                        tile = new TileSnapshot { HasTile = true, TileType = sandstone ? (ushort)396 : sand, WallType = tile.WallType };
                        smooth.Add(new Point(x, y));
                    }
                }
                if (field._settings.Remix) tile.LiquidAmount = liquid;
            }
        }
        field.HiveBounds = Rectangle.FromLTRB(left, high, right + 1, low + 1);
        foreach (Point p in smooth) Smooth(field, (p.X, p.Y));
        // 装饰只占空格或替换其他装饰，不增删砂岩。复用平滑列表，空隙仍在放置时读取。
        List<Point> sandstoneTiles = smooth;
        sandstoneTiles.Clear();
        int scanTop = Math.Max(1, area.Top), scanBottom = Math.Min(area.Bottom, field._settings.Height - 2);
        for (int x = area.Left; x < area.Right; x++)
        {
            // 同列块内索引连续。只合并读取寻址，支撑检查和改格仍逐行按原序执行。
            for (int y = scanTop; y < scanBottom;)
            {
                (int colSlot, int colCell) = field._columnIndex[x];
                (int rowSlot, int rowCell) = field._rowIndex[y];
                JungleBlock block = field._blocks[field.BufferSlot(colSlot + rowSlot)] ??= field.LoadInput(field._geometry.GetChunkCoord(x, y));
                int end = Math.Min(scanBottom, y + field._geometry.Height - rowCell);
                for (int index = colCell + rowCell; y < end; y++, index++)
                {
                    ref TileSnapshot tile = ref block.Tiles[index];
                    if (tile.TileType == 53 && (!Solid(field, (x, y + 1)) || !Solid(field, (x, y + 2)))) field.Cell(x, y, true).TileType = 397;
                    else if (tile.HasTile && tile.TileType == 396 && x >= 1 && x < field._settings.Width - 1 && y < field._settings.Height - 3)
                        sandstoneTiles.Add(new Point(x, y));
                }
            }
        }
        return sandstoneTiles;
    }

    private static bool Solid(DesertField field, (int X, int Y) at)
    {
        (int x, int y) = at;
        ref TileSnapshot tile = ref field.Cell(x, y);
        return tile.HasTile && tile.TileType is not (484 or 485 or 165 or 187) && !tile.HalfBlock && tile.Slope == 0;
    }

    private static void Smooth(DesertField field, (int X, int Y) at)
    {
        (int x, int y) = at;
        (int colSlot, int colCell) = field._columnIndex[x];
        (int rowSlot, int rowCell) = field._rowIndex[y];
        JungleBlock block = field._blocks[field.BufferSlot(colSlot + rowSlot)] ??= field.LoadInput(field._geometry.GetChunkCoord(x, y));
        TileSnapshot[] tiles = block.Tiles;
        int index = colCell + rowCell;
        ref readonly TileSnapshot tile = ref tiles[index];
        if (tile.HasTile && tile.TileType is not (484 or 485 or 165 or 187))
        {
            int stride = field._geometry.Height;
            int mask;
            // 块边仍按上、下、左、右的顺序首次读取邻块。
            if (rowCell > 0 && rowCell < stride - 1 && colCell > 0 && colCell < (field._geometry.Width - 1) * stride)
                mask = (tiles[index - 1].HasTile ? 8 : 0) | (tiles[index + 1].HasTile ? 4 : 0) |
                    (tiles[index - stride].HasTile ? 2 : 0) | (tiles[index + stride].HasTile ? 1 : 0);
            else
                mask = (field.Cell(x, y - 1).HasTile ? 8 : 0) | (field.Cell(x, y + 1).HasTile ? 4 : 0) |
                    (field.Cell(x - 1, y).HasTile ? 2 : 0) | (field.Cell(x + 1, y).HasTile ? 1 : 0);
            ref TileSnapshot changed = ref field.Cell(x, y, true);
            changed.HalfBlock = mask == 4;
            changed.Slope = mask switch { 10 => 3, 9 => 4, 6 => 1, 5 => 2, _ => 0 };
        }
    }

    private static void AddTileVariance(DesertField field, List<Point> sandstone)
    {
        foreach (Point point in sandstone)
        {
            int x = point.X, y = point.Y;
            bool above = !field.Cell(x,y-1).HasTile && !field.Cell(x,y-2).HasTile && !field.Cell(x,y-3).HasTile;
            bool below = !field.Cell(x,y+1).HasTile && !field.Cell(x,y+2).HasTile && !field.Cell(x,y+3).HasTile;
            if (field._settings.Remix && y > field._region._rockLayer + field._random.Next(-1,2)) continue;
            if (above && field._random.Next(20) == 0) PlaceDecoration(x,y-1,485,field._random.Next(4));
            else if (above && field._random.Next(5) == 0) PlaceDecoration(x,y-1,484,0);
            else if ((above ^ below) && field._random.Next(5) == 0) PlaceDecoration(x,y + (above ? -1 : 1),165,0);
            else if (above && field._random.Next(5) == 0) PlaceDecoration(x,y-1,187,29+field._random.Next(6));
        }

        void PlaceDecoration(int x,int y,ushort type,int style)
        {
            ref TileSnapshot target = ref field.Cell(x, y, true);
            target.HalfBlock = false;
            target.FrameX = target.FrameY = 0;
            if (type == 165)
            {
                if (target.LiquidType != LiquidID.Shimmer)
                {
                    bool small = field._random.Next(2) == 0;
                    int variant = field._random.Next(3);
                    bool ceiling = Solid(field, (x,y-1)) && !target.HasTile && !field.Cell(x,y+1).HasTile;
                    bool floor = Solid(field, (x,y+1)) && !target.HasTile && !field.Cell(x,y-1).HasTile;
                    int support = ceiling ? field.Cell(x,y-1).TileType : field.Cell(x,y+1).TileType;
                    int baseX = support switch { 396 or 397 => 378, 1 => 54, 225 when ceiling => 162, 147 or 161 when ceiling => 0, _ => -1 };
                    if (baseX >= 0 && (ceiling || floor))
                    {
                        int fx = baseX + variant * 18;
                        small |= support == 225;
                        if (small) Set(x, y, fx, ceiling ? 72 : 90);
                        else
                        {
                            int top = ceiling ? y : y-1;
                            Set(x, top, fx, ceiling ? 0 : 36);
                            Set(x, top+1, fx, ceiling ? 18 : 54);
                        }
                    }
                }
                SquareFrame();
            }
            else
            {
                int left = type == 485 ? x : x-1, width = type == 187 ? 3 : 2;
                bool valid = true;
                for (int i = left; i < left+width; i++)
                {
                    if (!Solid(field, (i,y+1))) valid = false;
                    for (int j = y-1; j <= y; j++)
                    {
                        ref TileSnapshot tile = ref field.Cell(i,j);
                        if (tile.HasTile && (type != 485 || tile.TileType is not (165 or 187 or 485))) valid = false;
                        if (type == 485 && tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava) valid = false;
                    }
                }
                if (valid)
                {
                    int baseX = (type == 187 ? 54 : 36) * style;
                    for (int i = left; i < left+width; i++)
                        for (int j = y-1; j <= y; j++) Set(i,j,baseX+(i-left)*18,(j-y+1)*18);
                }
                if (type == 187 || type == 485 && valid) SquareFrame();
            }
            if (target.HasTile) SquareFrame();

            void Set(int col,int row,int fx,int fy)
            {
                ref TileSnapshot tile = ref field.Cell(col,row,true);
                tile.HasTile = true;
                tile.TileType = type;
                tile.FrameX = (short)fx;
                tile.FrameY = (short)fy;
            }
            void SquareFrame()
            {
                for (int col=x-1; col<=x+1; col++)
                    for (int row=y-1; row<=y+1; row++) field.Frame(col,row,col==x && row==y);
            }
        }
    }

    private static void ConvertExposedRemixSand(DesertField field)
    {
        // 只有本阶段产生砂岩与硬沙。更早的沙格也会消耗随机数，所以保留其有序候选。
        int left = 50, right = Math.Min(field._settings.Width - 50, field.Hive.Right + DesertField.HiveMargin);
        int minY = field._region._rockLayer - 1, maxY = field._settings.Height - 50;
        SortedSet<int>?[] columns = new SortedSet<int>?[right];
        foreach ((int x, int y) in field._region._sandPatches.Value.InRange((left, minY, right, maxY))) Include(x, y);
        foreach (IGrouping<ChunkCoord,(int X,int Y)> group in field._region._ocean.Value)
            foreach ((int x,int y) in group) Include(x,y);
        foreach (IGrouping<ChunkCoord,KeyValuePair<(int X,int Y),TileSnapshot>> group in field._region._dunes.Value)
            foreach (((int x,int y), TileSnapshot tile) in group) if (tile.TileType == 53) Include(x,y);
        foreach (int slot in field.LoadedSlots)
        {
            JungleBlock block = field._region.OwnerInputs[new ChunkCoord(slot / field._rows, slot % field._rows)].Block!;
            int x0 = slot / field._rows * field._geometry.Width, y0 = slot % field._rows * field._geometry.Height;
            foreach (int index in block.Modified)
                if (block.Tiles[index].TileType is 53 or 396 or 397) Include(x0 + index / field._geometry.Height,y0 + index % field._geometry.Height);
        }
        for (int x = left; x < right; x++)
        {
            int start = field._region._rockLayer + field._random.Next(-1,2);
            if (columns[x] is not SortedSet<int> candidates) continue;
            field.SelectEventColumn(x);
            foreach (int y in candidates)
            {
                if (y < start || field.Cell(x,y).TileType is not (396 or 397 or 53) || Solid(field, (x,y-1))) continue;
                for (int k=y; k < y + field._random.Next(4,7) && field.Cell(x,k+1).HasTile && field.Cell(x,k).TileType is 396 or 397; k++)
                    field.Cell(x,k,true).TileType = 53;
            }
        }
        void Include(int x,int y)
        {
            if (x >= left && x < right && y >= minY && y < maxY) (columns[x] ??= new SortedSet<int>()).Add(y);
        }
    }

    internal sealed class DesertField(ChunkGenContext ctx) : RegionalTileField(ctx, ChunkGenerator.RegionalFullDesertVersion)
    {
        internal const int HiveMargin = BiomeLayout.HiveMargin;
        internal (Rectangle Underground, Rectangle Hive, Rectangle Bounds, Rectangle Structure, bool Skip) Result { get; set; }
        internal Rectangle Combined { get; set; }
        internal Rectangle Hive { get; set; }
        internal Rectangle HiveBounds { get; set; }
        internal bool SkipTileCheck { get; set; }
        internal const int FrameColumns = 3;
        internal int[]? InteriorColumns;

        // 十字重帧只在三列内重叠。满同材质九宫格不含可被拆掉的堆饰，重抽后只可能换横帧。
        internal void FrameHive(int x, int y)
        {
            if (x > 5 && InteriorColumns![y * FrameColumns + x % FrameColumns] == x)
            {
                ref TileSnapshot tile = ref Cell(x, y);
                tile.TileFrameNumber = (byte)FrameRandom.Next(3);
                tile.FrameX = (short)(18 + 18 * tile.TileFrameNumber);
                _mergeEdges = Edge.None;
            }
            else this.Frame(x, y, true);
        }
    }
}
