using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

/// <summary>从全局山体锚点分别推导洞口和长洞道，按相交块雕刻。</summary>
public sealed class MountainCavesPass : ChunkGenPass
{
    private const int OpenaterSteps = 100;
    private const double RockDepthMargin = 50.0;
    private const int VelocityRollMin = -10;
    private const int VelocityRollMax = 11;
    private const double VelocityScale = 0.05;

    public MountainCavesPass()
        : base("Mountain Caves", 0.5f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalMountainCavesVersion;

    private const int MouthSalt = 0x4D434F50, TunnelSalt = 0x4D43544E;
    private const int MaxSegments = 50, MaxLength = 39;
    // 每段结束按母本截断中心，最坏再偏一格。最后一步加上笔刷半径。
    private const int Reach = MaxSegments * ((MaxLength * 3 + 1) / 2 + 1) + 7;

    private readonly record struct Brush(double X, double Y, double Radius, int Left, int Right, int Top, int Bottom);

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            RegionalTerrain region = input.Region;
            TerrainRegionSettings settings = region.Settings;
            ChunkGeometry geometry = input.Geometry;
            int width = settings.Width, height = settings.Height;
            SurfaceFillSources mountains = (SurfaceFillSources)region.Mountains;
            Dictionary<ChunkCoord, List<Brush>> tunnels = new();
            Dictionary<ChunkCoord, List<List<Brush>>> mouths = new();
            HashSet<ChunkCoord> owners = new();
            int extent = (Reach + geometry.Width - 1) / geometry.Width * geometry.Width;
            Int128 origin = (Int128)region.RegionIndex * width;
            for (int offset = -extent; offset < width + extent; offset += geometry.Width)
            {
                if (origin + offset < long.MinValue || origin + offset + geometry.Width - 1 > long.MaxValue) continue;
                int shift = checked((int)ChunkGeometry.FloorDiv(offset, width) * width);
                RegionalTerrain source = region;
                SurfaceFillSources columns = mountains;
                if (shift != 0)
                {
                    // 单候选的首列可直接从山体种子取得。仅水平轨迹可能入区时才读来源地表、沙和间距。
                    (_, int seed, int count) = mountains.MountainDraw(offset);
                    if (count == 0) continue;
                    if (count == 1)
                    {
                        int site = offset + new Random(seed).Next(geometry.Width);
                        ChunkRandomState test = new(settings.Seed, (long)(origin + site));
                        Random preview = new(test.HashRange(0, TunnelSalt, 0, int.MaxValue));
                        if (!Trace((site - shift, 0, shift, preview.Next(40, MaxSegments) + 1), (preview, false, double.PositiveInfinity))) continue;
                    }
                    source = region.Profile.RegionAt((long)(origin + offset));
                    columns = (SurfaceFillSources)source.Mountains;
                }
                foreach ((int x, int y) in columns.MountainSource(offset - shift).Centers)
                {
                    if (x + shift < -Reach || x + shift >= width + Reach) continue;
                    ChunkRandomState anchor = new(settings.Seed, (long)(origin + shift + x));
                    if (shift == 0)
                    {
                        Random mouth = new(anchor.HashRange(y, MouthSalt, 0, int.MaxValue));
                        Trace((x, y, 0, 1), (mouth, true, 0));
                    }
                    Random tunnel = new(anchor.HashRange(0, TunnelSalt, 0, int.MaxValue));
                    Trace((x, y, shift, tunnel.Next(40, MaxSegments) + 1), (tunnel, false, source.WorldLayers.Rock + RockDepthMargin));
                }
            }
            foreach ((ChunkCoord owner, List<List<Brush>> paths) in mouths)
            {
                foreach (List<Brush> path in paths)
                {
                    ChunkCoord last = owner;
                    foreach (Brush brush in path)
                    {
                        ChunkCoord center = geometry.GetChunkCoord((int)brush.X, (int)brush.Y);
                        if (last != center && center != owner) input.DeclareNeighbor(owner, center);
                        last = center;
                    }
                }
            }
            input.VisitFootprint = (owner, visit) => Project(owner, visit);
            input.BindSource(owners, (_, owner) => Project(owner, null));

            bool Trace((int X, int Y, int Shift, int Segments) start, (Random Random, bool Mouth, double Limit) rule)
            {
                (Random random, bool mouth, double limit) = rule;
                List<Brush>? path = mouth ? new(OpenaterSteps) : null;
                bool horizontalOnly = double.IsPositiveInfinity(limit), intersects = false;
                int x = start.X, y = start.Y;
                for (int segment = 0; segment < start.Segments; segment++)
                {
                    double size = random.Next(7, mouth ? 12 : 15), half = size * 0.5;
                    int direction = random.Next(2) == 0 ? -1 : 1;
                    if (mouth && random.Next(10) != 0) direction = x < width / 2 ? 1 : -1;
                    int length = mouth ? OpenaterSteps : random.Next(20, MaxLength + 1);
                    double cx = x, cy = y, vx = direction, vy = mouth ? 0.0 : random.Next(10, 20) * 0.01;
                    for (int step = 0; step < length; step++)
                    {
                        if (mouth && (cx < 0 || cx >= width || cy < 0 || cy >= height)) break;
                        double radius = size * random.Next(80, 120) * 0.01 * 0.4;
                        // 截断始终在起点所在坐标系执行，负向越界时也只平移一次。
                        int left = Math.Max(0, (int)(cx - half) + start.Shift);
                        int right = Math.Min(width, (int)(cx + half) + start.Shift);
                        if (horizontalOnly && left < right)
                        {
                            intersects = true;
                            break;
                        }
                        int top = Math.Max(0, (int)(cy - half)), bottom = Math.Min(height, (int)(cy + half));
                        if (left < right && top < bottom)
                        {
                            Brush brush = new(cx + start.Shift, cy, radius, left, right, top, bottom);
                            path?.Add(brush);
                            for (int col = left; col < right; col += geometry.Width - geometry.GetLocalX(col))
                            for (int row = top; row < bottom; row += geometry.Height - geometry.GetLocalY(row))
                            {
                                ChunkCoord owner = geometry.GetChunkCoord(col, row);
                                owners.Add(owner);
                                if (path == null)
                                {
                                    if (!tunnels.TryGetValue(owner, out List<Brush>? list)) tunnels.Add(owner, list = new());
                                    list.Add(brush);
                                }
                                else
                                {
                                    if (!mouths.TryGetValue(owner, out List<List<Brush>>? list)) mouths.Add(owner, list = new());
                                    if (list.Count == 0 || list[^1] != path) list.Add(path);
                                }
                            }
                        }
                        cx += vx;
                        cy += vy;
                        vx = Math.Clamp(vx + random.Next(VelocityRollMin, VelocityRollMax) * VelocityScale, direction - 0.5, direction + 0.5);
                        vy = Math.Clamp(vy + random.Next(VelocityRollMin, VelocityRollMax) * VelocityScale, mouth ? -0.5 : 0.0, mouth ? 0.0 : 2.0);
                    }
                    x = (int)cx;
                    y = (int)cy;
                    if (intersects || y >= limit) break;
                }
                return intersects;
            }

            void Project(ChunkCoord owner, Action<int, int>? visit)
            {
                int left = checked((int)geometry.GetChunkStartX(owner)), top = geometry.GetChunkStartY(owner);
                int right = left + geometry.Width, bottom = top + geometry.Height;
                bool[] clearable = TileID.Sets.CanBeClearedDuringGeneration;
                if (mouths.TryGetValue(owner, out List<List<Brush>>? paths))
                {
                    foreach (List<Brush> path in paths)
                    {
                        foreach (Brush brush in path)
                        {
                            bool stop = false;
                            if (visit == null)
                            {
                                // 雕刻不改墙，也无法清除保护砖。各切片按相同的中心序列判停，最后一步仍挖。
                                ref readonly TileSnapshot center = ref input.Cell((int)brush.X, (int)brush.Y);
                                stop = center.WallType == 0 || center.HasTile && !clearable[center.TileType];
                            }
                            Carve(brush, false);
                            if (stop) break;
                        }
                    }
                }
                if (tunnels.TryGetValue(owner, out List<Brush>? pieces))
                    foreach (Brush brush in pieces) Carve(brush, true);

                void Carve(Brush brush, bool keepSand)
                {
                    int end = Math.Min(bottom, brush.Bottom), stop = Math.Min(right, brush.Right);
                    for (int col = Math.Max(left, brush.Left); col < stop; col++)
                    {
                        double dx = col - brush.X;
                        for (int row = Math.Max(top, brush.Top); row < end; row++)
                        {
                            double dy = row - brush.Y;
                            if (Math.Sqrt(dx * dx + dy * dy) >= brush.Radius) continue;
                            if (visit != null)
                            {
                                visit(col, row);
                                continue;
                            }
                            ref readonly TileSnapshot tile = ref input.Cell(col, row);
                            if (!tile.HasTile || !clearable[tile.TileType] || keepSand && tile.TileType == TileID.Sand ||
                                TileID.Sets.DungeonBiome[tile.TileType] != 0) continue;
                            input.Cell(col, row, true).HasTile = false;
                        }
                    }
                }
            }
        });
    }
}
