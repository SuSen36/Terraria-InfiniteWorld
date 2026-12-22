using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

public sealed class OasisPass : BiomePass
{
    internal const int OasisHeight = 20;
    private const int MaxOases = 20;
    // 母本8400列有4或5个机会，来源与重试范围不随活动窗口改变。
    private const int SourceSpan = 16800;
    private const int Opportunities = 9;
    private const int SearchRadius = 350;
    private const int BankReach = 3 * 60;
    private const int SearchTop = 100;
    private const int SurfaceClearance = 10;
    private const int ScanPadding = 50;
    private const int MaxDrop = 20;
    private const int BankDepth = 5;
    private const int SupportReach = 50;
    private const double HorizontalScale = 0.7;
    private const double VerticalScale = 1.35;

    public OasisPass()
        : base("Oasis", BiomeType.Desert, 0.5f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalOasisVersion;

    private static IEnumerable<(Rectangle Bounds, int Seed)> Sources(PassLayer input)
    {
        TerrainRegionSettings settings = input.Region.Settings;
        int surface = input.Region.WorldLayers.Surface;
        if (settings.NotTheBees || surface <= SearchTop) yield break;
        long first = ChunkGeometry.FloorDiv(input.RegionOriginX, SourceSpan);
        long last = ChunkGeometry.FloorDiv(checked(input.RegionOriginX + settings.Width - 1), SourceSpan);
        for (long cell = first; cell <= last; cell++)
        for (int ordinal = 0; ordinal < Opportunities; ordinal++)
        {
            int left = checked((int)((Int128)cell * SourceSpan - input.RegionOriginX));
            int start = left + ordinal * SourceSpan / Opportunities;
            int end = left + (ordinal + 1) * SourceSpan / Opportunities;
            // 客观最小间隔由两端各留180格保证，失败不向相邻来源补位。
            long order = checked(cell * Opportunities + ordinal);
            ChunkRandomState domain = new(settings.Seed, order);
            int anchor = domain.HashRange(ChunkGenerator.RegionalOasisVersion, 0, start + BankReach, end - BankReach);
            int lo = Math.Max(start + BankReach, anchor - SearchRadius);
            int hi = Math.Min(end - BankReach, anchor + SearchRadius + 1);
            // 跨区的搜索带归全球锚点所在区，不能在两侧各自重试出一个中心。
            if ((uint)anchor >= settings.Width) continue;
            Rectangle bounds = new(lo - BankReach, SearchTop - OasisHeight * 4, hi - lo + 2 * BankReach,
                surface + MaxDrop + 1 + 3 * OasisHeight - (SearchTop - OasisHeight * 4));
            yield return (bounds, domain.HashRange(ChunkGenerator.RegionalOasisVersion, 1, 0, int.MaxValue));
        }
    }

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            RegionalTerrain region = input.Region;
            TerrainRegionSettings settings = region.Settings;
            List<(GlobalTilePosition Center, int Width)> positions = input.OasisPositions = new(MaxOases);
            int surface = region.WorldLayers.Surface;
            int lastY = surface - SurfaceClearance;
            int pageHeight = input.Geometry.Height;
            List<PassLayer.Site> sites = new();
            foreach ((Rectangle bounds, int seed) in Sources(input))
            {
                int lo = bounds.Left + BankReach, hi = bounds.Right - BankReach;
                sites.Add(new(bounds, seed, () =>
                {
                    Random random = input.Random;
                    for (int attempt = 0; attempt < (hi - lo) * 2; attempt++)
                    {
                        int x = random.Next(lo, hi);
                        if (x < BankReach || x >= settings.Width - BankReach) continue;
                        int startY = random.Next(SearchTop, surface);
                        int y = input.SkipOpenSky(x, startY);
                        // 只下探到允许落点的最后一行。起点本身必须无块且无墙。
                        while (y <= lastY)
                        {
                            int endY = Math.Min(lastY + 1, y + pageHeight - input.Geometry.GetLocalY(y));
                            // 在选址成功前本来源尚未写入，已观测的支撑带可以直接给出首个障碍。
                            if (input._blocks[input.BufferSlot(x / input.Geometry.Width * input._rows + y / pageHeight)] == null &&
                                region._decorationCandidates!.FirstSurfaceObstacle(x, (y, endY)) is int obstacle)
                            {
                                y = obstacle;
                                if (y < endY) break;
                                continue;
                            }
                            ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(x, y, endY - y);
                            int offset = 0;
                            while (offset < column.Length && !column[offset].HasTile && column[offset].WallType == 0) offset++;
                            y += offset;
                            if (offset < column.Length) break;
                        }
                        if (y == startY || y > lastY || input.Cell(x, y).TileType != TileID.Sand) continue;

                        bool blocked = false;
                        int width = random.Next(45, 61);
                        for (int col = x - width - ScanPadding; col <= x + width + ScanPadding && !blocked; col++)
                        {
                            int row = y - OasisHeight;
                            int end = y + OasisHeight + 4;
                            bool inner = Math.Abs(col - x) < width;
                            while (row <= end && !blocked)
                            {
                                ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(col, row, end - row + 1);
                                foreach (ref readonly TileSnapshot tile in column)
                                {
                                    blocked = tile.HasTile
                                        ? tile.TileType != TileID.Sand && IsOasisSolid(tile.TileType)
                                        : inner && Math.Abs(row - y) < OasisHeight / 2 && (tile.LiquidAmount > 0 || tile.WallType > 0);
                                    if (blocked) break;
                                    row++;
                                }
                            }
                        }
                        if (blocked) continue;

                        // 母本在下移后才判断是否超过上限，因此两岸始终悬空时可下移21格。
                        int originalY = y;
                        while (y - originalY <= MaxDrop && (!input.Cell(x - width, y + BankDepth).HasTile ||
                            input.Cell(x - width, y + BankDepth).WallType != 0 || !input.Cell(x + width, y + BankDepth).HasTile ||
                            input.Cell(x + width, y + BankDepth).WallType != 0)) y++;
                        CarveOasis((x, y), width);
                        GlobalTilePosition at = new(input.PlantGlobalX(x), y);
                        int index = positions.Count;
                        while (index > 0 && positions[index - 1].Center.X > at.X) index--;
                        positions.Insert(index, (at, width));
                        break;
                    }
                }));
            }
            input.BindSites(sites);
            input.VisitSources = visit =>
            {
                for (int id = 0; id < sites.Count; id++)
                {
                    if (input.HasProjection(id)) continue;
                    Rectangle area = sites[id].Bounds;
                    visit(Math.Clamp(area.Left + area.Width / 2, 0, settings.Width - 1), surface);
                }
            };
            void CarveOasis((int X, int Y) center, int width)
            {
                Random random = input.Random;
                int radius = width / 2;
                int right = Math.Min(settings.Width, center.X + width * 3);
                int top = Math.Max(0, center.Y - OasisHeight * 4);
                int bottom = Math.Min(settings.Height, center.Y + OasisHeight * 3);
                for (int x = Math.Max(0, center.X - width * 3); x < right; x++)
                {
                    double dx = Math.Abs(x - center.X) * HorizontalScale;
                    double factor = (1.0 - (double)Math.Abs(x - center.X) / (right - center.X)) * 2.3;
                    factor *= factor;
                    factor *= factor;
                    ReadOnlySpan<TileSnapshot> column = default;
                    int pageStart = top;
                    for (int y = top; y < bottom; y++)
                    {
                        double dy = Math.Abs(y - center.Y) * VerticalScale;
                        // 包围盒中的每格都抽一次半径，包括完全不写入的格子。
                        double limit = radius * (0.53 + random.NextDouble() * 0.04);
                        if (y - pageStart == column.Length)
                        {
                            pageStart = y;
                            column = input.ReadStoneColumn(x, y, bottom - y);
                        }
                        TileSnapshot tile = column[y - pageStart];
                        if (dx * dx + dy * dy < limit * limit)
                        {
                            if (y == center.Y + 1) tile.LiquidAmount = 127;
                            else if (y > center.Y + 1) tile.LiquidAmount = byte.MaxValue;
                            if (tile.LiquidType == LiquidID.Lava) tile.LiquidType = (ushort)LiquidID.Water;
                            tile.HasTile = false;
                        }
                        else if (y < center.Y && dx < limit + Math.Abs(y - center.Y) * 3 * factor && tile.TileType == TileID.Sand)
                            tile.HasTile = false;
                        else if (y >= center.Y && dx < limit + Math.Abs(y - center.Y) * factor && tile.WallType == 0)
                        {
                            if (!tile.HasTile || tile.TileType == TileID.Traps || !SolidGenerationMaterial(tile.TileType))
                                tile.TileType = TileID.Sand;
                            tile.HasTile = true;
                            tile.Slope = 0;
                            tile.HalfBlock = false;
                        }
                        else continue;
                        input.Cell(x, y, true) = tile;
                    }
                }

                double outerLimit = radius * 0.5700000000000001;
                for (int x = center.X - width * 2; x < center.X + width * 2; x++)
                {
                    double dx = Math.Abs(x - center.X) * HorizontalScale;
                    for (int y = center.Y + OasisHeight * 2; y >= center.Y; y--)
                    {
                        double dy = Math.Abs(y - center.Y) * VerticalScale;
                        if (dx * dx + dy * dy <= outerLimit * outerLimit) continue;
                        ref readonly TileSnapshot gap = ref input.Cell(x, y);
                        if (gap.HasTile || gap.WallType != 0) continue;
                        int rightEdge = SupportEdge((x, y), 1);
                        if (rightEdge < 0) continue;
                        int leftEdge = SupportEdge((x, y), -1);
                        if (leftEdge < 0) continue;
                        int lift = 0;
                        for (int col = leftEdge + 1; col < rightEdge; col++)
                        {
                            if (rightEdge - leftEdge > 5 && random.Next(5) == 0) lift = random.Next(5, 10);
                            ref TileSnapshot baseTile = ref input.Cell(col, y, true);
                            baseTile.HasTile = true;
                            baseTile.TileType = TileID.Sand;
                            if (lift <= 0) continue;
                            lift--;
                            ref TileSnapshot cap = ref input.Cell(col, y - 1, true);
                            cap.HasTile = true;
                            cap.TileType = TileID.Sand;
                        }
                    }
                }
            }

            int SupportEdge((int X, int Y) start, int direction)
            {
                int edge = -1;
                for (int step = 0; step <= SupportReach; step++)
                {
                    int x = start.X + step * direction;
                    ref readonly TileSnapshot ground = ref input.Cell(x, start.Y + 1);
                    if (!ground.HasTile || !IsOasisSolid(ground.TileType)) break;
                    ref readonly TileSnapshot tile = ref input.Cell(x, start.Y);
                    if (tile.WallType != 0) break;
                    if (!tile.HasTile) continue;
                    if (IsOasisSolid(tile.TileType)) edge = x;
                    break;
                }
                return edge;
            }
        });
    }

    private static bool IsOasisSolid(ushort type)
    {
        // 丛林宝箱阶段关闭了机关砖。遮挡和支撑还要计入仅顶部实心的图格。
        return type switch
        {
            TileID.Traps => false,
            TileID.Platforms or TileID.MetalBars or TileID.PlanterBox => true,
            TileID.TeamBlockRedPlatform => true,
            >= TileID.TeamBlockGreenPlatform and <= TileID.TeamBlockWhitePlatform => true,
            _ => SolidGenerationMaterial(type)
        };
    }
}
