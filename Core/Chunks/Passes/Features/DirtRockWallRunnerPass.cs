using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class DirtRockWallRunnerPass : ChunkGenPass
{
    private const int Margin = 10;
    private const ushort RockWall = 59;

    public DirtRockWallRunnerPass()
        : base("Dirt Rock Wall Runner", 0.5f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalDirtRockWallRunnerVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            int surface = input.Region.WorldLayers.Surface;
            Dictionary<ChunkCoord, HashSet<ushort>>? hits = new();
            ChunkGeometry geometry = input.Geometry;
            foreach ((int? candidateX, Random random) in FeatureSources.Attempts(input, (0, 1.0, settings.Width)))
            {
                int x = candidateX ?? random.Next(Margin, settings.Width - Margin);
                int y = random.Next(Margin, surface);
                if (hits != null)
                {
                    ChunkCoord owner = geometry.GetChunkCoord(x, y);
                    int index = geometry.GetLocalX(x) * geometry.Height + geometry.GetLocalY(y);
                    if (hits.TryGetValue(owner, out HashSet<ushort>? earlier) && earlier.Contains((ushort)index)) continue;
                    bool? dirt = input.Region._decorationCandidates!.IsDirtWall(x, y);
                    if (!dirt.HasValue)
                    {
                        (int start, int limit) = DirtWallBackgroundsPass.ReadContinuous(input.Region, owner)[geometry.GetLocalX(x)];
                        if (y < start || y >= limit) continue;
                        dirt = input.ReadCandidateWall(x, y);
                    }
                    if (!dirt.Value) continue;
                }
                else if (input.Cell(x, y).WallType != WallID.DirtUnsafe) continue;

                double halfStrength = random.Next(2, 6) * 0.5;
                double steps = random.Next(5, 50);
                double cx = x, cy = y;
                double vx = random.Next(-10, 11) * 0.1, vy = random.Next(-10, 11) * 0.1;
                for (double remaining = steps; remaining > 0; remaining--)
                {
                    double radius = halfStrength * (remaining / steps);
                    int right = Math.Min(settings.Width, (int)(cx + radius));
                    int top = Math.Max(0, (int)(cy - radius));
                    int bottom = Math.Min(settings.Height, (int)(cy + radius));
                    for (int col = Math.Max(0, (int)(cx - radius)); col < right; col++)
                    {
                        double dx = Math.Abs(col - cx);
                        for (int row = top; row < bottom; row++)
                        {
                            double limit = halfStrength * (1.0 + random.Next(-10, 11) * 0.015);
                            if (dx + Math.Abs(row - cy) >= limit) continue;
                            if (hits != null)
                            {
                                ChunkCoord owner = geometry.GetChunkCoord(col, row);
                                if (!hits.TryGetValue(owner, out HashSet<ushort>? page)) hits.Add(owner, page = new());
                                page.Add(checked((ushort)(geometry.GetLocalX(col) * geometry.Height + geometry.GetLocalY(row))));
                            }
                            else if (input.Cell(col, row).WallType == WallID.DirtUnsafe) input.Cell(col, row, true).WallType = RockWall;
                        }
                    }
                    cx += vx;
                    cy += vy;
                    vx = Math.Clamp(vx + random.Next(-10, 11) * 0.05, -1, 1);
                    vy = Math.Clamp(vy + random.Next(-10, 11) * 0.05, -1, 1);
                }
            }
            if (hits != null)
            {
                // 顺序只决定后续起点是否被遮挡。墙体转换不改实心或液体，按命中块交付。
                input.BindSource(new HashSet<ChunkCoord>(hits.Keys), (context, owner) =>
                {
                    int left = checked((int)geometry.GetChunkStartX(owner)), top = geometry.GetChunkStartY(owner);
                    foreach (ushort index in hits[owner])
                    {
                        int x = left + index / geometry.Height, y = top + index % geometry.Height;
                        if (context.Cell(x, y).WallType == WallID.DirtUnsafe) context.Cell(x, y, true).WallType = RockWall;
                    }
                });
            }
        });
    }

}

// 候选数按全球固定距离独立抽样；失败不从同一视图补足，参考路径继续借用母本随机流。
internal sealed class FeatureSources
{
    private const int SourceWidth = ChunkGeometry.DefaultWidth;
    private const int SourceSalt = 0x464541;
    private const int CandidateSalt = 0x43414E;

    private FeatureSources() { }

    internal static (int SurfaceLow, int SurfaceHigh, int RockLow, int RockHigh) Bounds(RegionalTerrain region, int localX)
    {
        long globalX = checked((long)((Int128)region.RegionIndex * region.Settings.Width + localX));
        long column = ChunkGeometry.FloorDiv(globalX, SourceWidth);
        Int128 center = (Int128)column * SourceWidth + SourceWidth / 2;
        double surfaceLow = double.MaxValue, surfaceHigh = double.MinValue;
        double rockLow = double.MaxValue, rockHigh = double.MinValue;
        for (int delta = -SourceWidth; delta <= SourceWidth; delta += SourceWidth)
        {
            long x = (long)Int128.Clamp(center + delta, long.MinValue, long.MaxValue);
            (double surface, double rock) = region.Profile.SampleContinuousLayers(x);
            surfaceLow = Math.Min(surfaceLow, surface);
            surfaceHigh = Math.Max(surfaceHigh, surface);
            rockLow = Math.Min(rockLow, rock);
            rockHigh = Math.Max(rockHigh, rock);
        }
        return ((int)surfaceLow, (int)surfaceHigh, (int)rockLow, (int)rockHigh);
    }

    // 同一全球来源列的尝试按原序只生成一次，按可能写到的目标块分桶。查询邻页只计算种子，不读取图格。
    internal readonly record struct GemSite(int X, int Y, int Band, int Seed);

    internal static void BindGems(PassLayer layer, Action<PassLayer, GemSite> place)
    {
        RegionalTerrain region = layer.Region;
        TerrainRegionSettings settings = region.Settings;
        bool ice = layer._version == ChunkGenerator.RegionalGemsInIceBiomeVersion;
        ChunkGeometry geometry = layer.Geometry;
        const int reach = 3 + RegionalTerrain.FrameDepthLimit;
        Dictionary<ChunkCoord, List<GemSite>> sites = new();
        HashSet<long> built = new();
        layer.HasCandidates = owner =>
        {
            for (long source = Math.Max(0, owner.X - 1); source <= Math.Min(settings.Width / geometry.Width - 1, owner.X + 1); source++)
            {
                if (!built.Add(source)) continue;
                long global = checked(layer._firstChunk + source);
                int left = checked((int)geometry.GetChunkStartX(new ChunkCoord(source, 0)));
                ChunkRandomState state = new(settings.Seed, global);
                (int surface, _, int rock, _) = Bounds(region, left);
                for (int band = 0; band < (ice ? 1 : 2); band++)
                {
                    int seed = state.HashRange(layer._version, SourceSalt + band, 0, int.MaxValue);
                    int count = SourceDensity.Count(seed, band, SourceWidth * (ice ? 0.25 : 1.0));
                    ChunkRandomState candidates = new(seed, layer._version);
                    int top = ice ? (settings.Remix ? region.Snow.Top : (region.Snow.Top + rock) / 2) : band == 0 ? rock : surface;
                    int bottom = ice && !settings.Remix ? region._holeLavaLine : settings.Height - 300;
                    for (int attempt = 0; attempt < count; attempt++)
                    {
                        int x = left + candidates.HashRange(attempt, CandidateSalt, 0, SourceWidth);
                        int siteSeed = candidates.HashRange(attempt, SourceSalt, 0, int.MaxValue);
                        int y = new Random(siteSeed).Next(top, bottom);
                        if (ice && !region.Snow.Contains(x, y)) continue;
                        ChunkCoord first = geometry.GetChunkCoord(Math.Max(0, x - reach), Math.Max(0, y - reach));
                        ChunkCoord last = geometry.GetChunkCoord(Math.Min(settings.Width - 1, x + reach), Math.Min(settings.Height - 1, y + reach));
                        for (long col = first.X; col <= last.X; col++)
                        for (int row = first.Y; row <= last.Y; row++)
                        {
                            ChunkCoord target = new(col, row);
                            if (!sites.TryGetValue(target, out List<GemSite>? entries)) sites.Add(target, entries = new());
                            entries.Add(new GemSite(x, y, band, siteSeed));
                        }
                    }
                }
            }
            return sites.ContainsKey(owner);
        };
        layer.BindSource(null, (_, owner) =>
        {
            List<GemSite> entries = sites[owner];
            // 字典的首次访问次序不参与冲突裁决。先普通宝石，再琥珀，来源列内沿用候选序号。
            for (int band = 0; band < (ice ? 1 : 2); band++)
            for (long source = owner.X - 1; source <= owner.X + 1; source++)
            foreach (GemSite site in entries)
            {
                if (site.Band != band || site.X / geometry.Width != source) continue;
                layer.FrameSeed = site.Seed;
                place(layer, site);
            }
            layer.FrameSeed = null;
            sites.Remove(owner);
        });
    }

    internal static IEnumerable<(int? X, Random Random)> Attempts(PassLayer input, (int Band, double Density, int ReferenceCount) domain, PassLayer.SourceBand? column = null)
    {
        RegionalTerrain region = input.Region;
        TerrainRegionSettings settings = region.Settings;
        {
            Int128 origin = (Int128)region.RegionIndex * settings.Width;
            long firstX = (long)Int128.Max(origin, long.MinValue);
            long lastX = (long)Int128.Min(origin + settings.Width - 1, long.MaxValue);
            long first = column?.Index ?? ChunkGeometry.FloorDiv(firstX, SourceWidth);
            long last = column.HasValue ? first : ChunkGeometry.FloorDiv(lastX, SourceWidth);
            for (Int128 source = first; source <= last; source++)
            {
                ChunkRandomState state = new(settings.Seed, (long)source);
                int seed = state.HashRange(input._version, SourceSalt + domain.Band, 0, int.MaxValue);
                int count = SourceDensity.Count(seed, domain.Band, SourceWidth * domain.Density);
                ChunkRandomState candidates = new(seed, input._version);
                for (int attempt = 0; attempt < count; attempt++)
                {
                    Int128 candidate = (column.HasValue ? origin + column.Value.Left : source * SourceWidth) + candidates.HashRange(attempt, CandidateSalt, 0, SourceWidth);
                    if (candidate < firstX || candidate > lastX) continue;
                    long globalX = (long)candidate;
                    int x = checked((int)(globalX - origin));
                    Random random = new(candidates.HashRange(attempt, SourceSalt, 0, int.MaxValue));
                    yield return (x, random);
                }
            }
        }
    }

    internal readonly record struct Column(int Offset, long Index, int Seed, int SurfaceLow, int RockLow, int RockHigh)
    {
        internal IEnumerable<(int X, ChunkRandomState State)> Attempts((int Band, double Density) domain)
        {
            int count = SourceDensity.Count(Seed, domain.Band, SourceWidth * domain.Density);
            ChunkRandomState columns = new(Seed, domain.Band);
            for (int attempt = 0; attempt < count; attempt++)
            {
                int x = columns.HashRange(attempt, CandidateSalt, 0, SourceWidth);
                long globalX = checked((long)((Int128)Index * SourceWidth + x));
                int seed = columns.HashRange(attempt, SourceSalt, 0, int.MaxValue);
                yield return (x, new ChunkRandomState(seed, globalX));
            }
        }
    }

    internal readonly record struct Hit<T>(ushort Offset, T Value);

    // 数据只有相交笔刷的足迹；生成来源时不得读取或重放邻块图格。
    internal sealed class Footprints<T> : TrajectoryColumns<Dictionary<ChunkCoord, List<Hit<T>>>>
    {
        private readonly ChunkGeometry _geometry;
        private readonly Action<Column, Action<int, int, T>> _draw;
        private readonly Dictionary<ChunkCoord, List<List<Hit<T>>>> _owners = new();
        protected override (int Radius, int Id, int Salt) Domain { get; }

        internal Footprints((RegionalTerrain Region, ChunkGeometry Geometry, int Id) source,
            (int Radius, Action<Column, Action<int, int, T>> Draw) plan) : base(source.Region)
        {
            _geometry = source.Geometry;
            _draw = plan.Draw;
            Domain = (plan.Radius, source.Id, SourceSalt);
        }

        protected override Dictionary<ChunkCoord, List<Hit<T>>> GenerateSource(Source source)
        {
            Dictionary<ChunkCoord, List<Hit<T>>> hits = new();
            (int first, int end) = OwnedColumns(source);
            Int128 global = (Int128)Region.RegionIndex * Region.Settings.Width + source.Offset;
            Column column = new(source.Offset, ChunkGeometry.FloorDiv(checked((long)global), SourceWidth), source.Seed,
                source.SurfaceLow, source.RockLow, source.RockHigh);
            _draw(column, (x, y, value) =>
            {
                if (x < first || x >= end) return;
                int local = x + source.Offset;
                ChunkCoord owner = _geometry.GetChunkCoord(local, y);
                if (!hits.TryGetValue(owner, out List<Hit<T>>? list)) hits.Add(owner, list = new());
                int offset = _geometry.GetLocalX(local) * _geometry.Height + _geometry.GetLocalY(y);
                list.Add(new Hit<T>(checked((ushort)offset), value));
            });
            return hits;
        }

        protected override void Merge(int owner, Dictionary<ChunkCoord, List<Hit<T>>> writes)
        {
            foreach ((ChunkCoord key, List<Hit<T>> hits) in writes)
            {
                if (key.X != owner) continue;
                if (!_owners.TryGetValue(key, out List<List<Hit<T>>>? sources)) _owners.Add(key, sources = new());
                sources.Add(hits);
            }
        }

        internal IEnumerable<Hit<T>> ForOwner(ChunkCoord owner)
        {
            PrepareColumn(checked((int)owner.X));
            if (_owners.TryGetValue(owner, out List<List<Hit<T>>>? sources))
                foreach (List<Hit<T>> hits in sources)
                    foreach (Hit<T> hit in hits) yield return hit;
        }

        internal void Visit(ChunkCoord owner, Action<int, int> visit)
        {
            int left = checked((int)_geometry.GetChunkStartX(owner));
            int top = _geometry.GetChunkStartY(owner);
            foreach (Hit<T> hit in ForOwner(owner))
            {
                int x = left + hit.Offset / _geometry.Height;
                int y = top + hit.Offset % _geometry.Height;
                visit(x, y);
            }
        }
    }

}
