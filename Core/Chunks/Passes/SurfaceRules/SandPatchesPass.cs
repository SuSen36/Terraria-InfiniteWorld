using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>地下沙团按来源列选点，按目标块展开轨迹。</summary>
public sealed class SandPatchesPass : ChunkGenPass
{
    public SandPatchesPass()
        : base("Sand Patches", 0.8f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        int start = ctx.RegionStartX;
        // 母本 Ocean Sand 先于洞穴。直接写入和后续按页重建共用同一份海沙列段。
        if (ctx.Region._ocean.Value.Owners.TryGetValue(ctx.RegionOwner, out OceanSandPlan.OceanOwner? ocean))
        {
            TileSnapshot[] tiles = ctx.Chunk.GenerationTiles;
            foreach ((int column, int top, int end) in ocean.Columns)
            {
                int index = ctx.LocalY(top) * ctx.Geometry.Width + column - start;
                for (int y = top; y < end; y++, index += ctx.Geometry.Width) tiles[index].TileType = TileID.Sand;
            }
        }
        foreach ((int column, int row) in ctx.Region.SandPatches[ctx.RegionOwner])
        {
            int x = column - start;
            int y = ctx.LocalY(row);
            TileSnapshot tile = ctx.Chunk[x, y];
            // addTile=false 也会修改空气格的底层类型。
            tile.TileType = TileID.Sand;
            ctx.Chunk[x, y] = tile;
        }
    }

    internal static SandPatchPlan BuildPlan(RegionalTerrain region, int seed)
    {
        SandPatchPlan plan = new(region);
        return plan;
    }

    internal sealed class SandPatchPlan : TrajectoryColumns<Dictionary<int, List<SandPatchPlan.Step>>>
    {
        internal const double Density = 0.013;
        private const int SourceSalt = 0x53414E44;
        private const int MaxStrength = 69, MaxSteps = 129;
        private readonly Column?[] _columns;
        protected override (int Radius, int Id, int Salt) Domain { get; }

        // GenerateSource 在来源锁内同步调用 Record。发布后只读取各步独立的随机快照。
        private RegionalTileRunner.TrajectoryRandom _random = null!;
        private int _offset;
        private (int Start, int End) _owned;
        private Dictionary<int, List<Step>> _writes = null!;

        internal SandPatchPlan(RegionalTerrain region) : base(region)
        {
            TerrainRegionSettings settings = region.Settings;
            // 大笔刷的额外推进也扣步数。三次推进的最大总位移为 1 + 1 + 1.5，醉酒另有每步至多5格的偏移。
            int reach = settings.Drunk ? (int)(MaxSteps * 1.8) * 6 + (int)Math.Ceiling(MaxStrength * 0.9)
                : settings.Remix ? MaxSteps + (int)Math.Ceiling(MaxStrength * 0.75)
                : settings.Good ? (int)Math.Ceiling((MaxSteps + 2) * 1.5 + MaxStrength * 1.1)
                : MaxSteps + (MaxStrength + 1) / 2;
            Domain = ((reach + SourceWidth - 1) / SourceWidth, ChunkGenerator.RegionalSandPatchesVersion, SourceSalt);
            _columns = new Column[(settings.Width / SourceWidth)];
        }

        protected override Dictionary<int, List<Step>> GenerateSource(Source source)
        {
            _offset = source.Offset;
            _owned = OwnedColumns(source);
            _writes = new();
            double expected = source.Width * Density * (Region.Settings.Remix ? 0.25 : 1.0);
            int count = SourceDensity.Count(source.Seed, 0, expected);
            Draw(new RegionalTileRunner.TrajectoryRandom(source.Seed), (source.Width, count));
            return _writes;
        }

        internal void Draw(RegionalTileRunner.TrajectoryRandom random, (int Width, int Count) batch)
        {
            TerrainRegionSettings settings = Region.Settings;
            (int surface, int rock) = Region.WorldLayers;
            _random = random;
            RegionalTileRunner runner = new(settings, random, sand: this, continuousEdge: true);
            for (int patch = 0; patch < batch.Count; patch++)
            {
                int x = random.Next(batch.Width);
                int y = random.Next(surface, rock);
                if (settings.Remix) y = random.Next(rock - 100, settings.Height - 350);
                double strength = random.Next(15, MaxStrength + 1);
                int steps = random.Next(20, MaxSteps + 1);
                runner.Run((x, y), (strength, steps, 0, 0));
            }
        }

        protected override void Merge(int owner, Dictionary<int, List<Step>> writes)
        {
            if (writes.Remove(owner, out List<Step>? steps))
            {
                Column column = _columns[owner] ??= new Column();
                foreach (Step step in steps) column.Add(step);
            }
        }

        internal sealed record Step(int Left, int Top, int Right, int Bottom, int Offset, double X, double Y, double Radius, RegionalTileRunner.TrajectoryRandom Start)
        {
            // 落沙只读取每列的首末命中行。半径流仍按列推进，两端找到命中即停止判格。
            internal void IncludeLimits((int Top, int Bottom)[] rows, Action<int, (int Top, int Bottom)> include)
            {
                RegionalTileRunner.TrajectoryRandom? cursor = null;
                int height = Bottom - Top;
                int first = Left / rows.Length * rows.Length;
                int pending = 0;
                Span<int> noise = height <= 256 ? stackalloc int[height] : new int[height];
                for (int x = Left; x < Right; x++)
                {
                    ref (int Top, int Bottom) range = ref rows[x - first];
                    // 与已命中段分离时先交出旧段，避免把不同沙团间的空隙并入落沙候选。
                    if (range.Bottom >= 0 && (Top > range.Bottom + 1 || Bottom < range.Top))
                    {
                        include(x, range);
                        range = (int.MaxValue, -1);
                    }
                    if (Top >= range.Top && Bottom - 1 <= range.Bottom)
                    {
                        pending += height;
                        continue;
                    }
                    // Start 是该步独立的随机快照，末尾已覆盖的列无需恢复或推进游标。
                    cursor ??= Start.Copy();
                    if (pending != 0)
                    {
                        cursor.Advance(pending);
                        pending = 0;
                    }
                    for (int i = 0; i < noise.Length; i++) noise[i] = cursor.Next(-10, 11);
                    double dx = Math.Abs(x - Offset - X);
                    for (int y = Top; y < Bottom && y < range.Top; y++)
                        if (dx + Math.Abs(y - Y) < Radius * (1.0 + noise[y - Top] * 0.015)) { range.Top = y; break; }
                    for (int y = Bottom - 1; y >= Top && y > range.Bottom; y--)
                        if (dx + Math.Abs(y - Y) < Radius * (1.0 + noise[y - Top] * 0.015)) { range.Bottom = y; break; }
                }
            }
        }

        private sealed class Column
        {
            private readonly Dictionary<ChunkCoord, List<Step>> _steps = new();
            internal readonly Dictionary<ChunkCoord, Lazy<List<(int X, int Y)>>> Owners = new();
            internal readonly List<Step> Ordered = new();

            internal void Add(Step step)
            {
                Ordered.Add(step);
                for (int x = step.Left / ChunkGeometry.DefaultWidth; x <= (step.Right - 1) / ChunkGeometry.DefaultWidth; x++)
                for (int y = step.Top / ChunkGeometry.DefaultHeight; y <= (step.Bottom - 1) / ChunkGeometry.DefaultHeight; y++)
                {
                    ChunkCoord owner = new(x, y);
                    if (!_steps.TryGetValue(owner, out List<Step>? steps))
                    {
                        _steps.Add(owner, steps = new List<Step>());
                        Owners.Add(owner, new(() => Materialize(owner, steps)));
                    }
                    steps.Add(step);
                }
            }
        }

        internal IEnumerable<(int X, int Y)> InRange((int Left, int Top, int Right, int Bottom) box)
        {
            int left = Math.Max(0, box.Left), right = Math.Min(Region.Settings.Width, box.Right);
            if (left >= right || box.Top >= box.Bottom || box.Bottom <= 0 || box.Top >= Region.Settings.Height) yield break;
            int first = (left / SourceWidth);
            int last = ((right - 1) / SourceWidth);
            for (int i = first; i <= last; i++)
            {
                PrepareColumn(i);
                if (_columns[i] is not Column column) continue;
                foreach ((ChunkCoord owner, Lazy<List<(int X, int Y)>> values) in column.Owners)
                {
                    if (owner.X * SourceWidth >= right || (owner.X + 1) * SourceWidth <= left ||
                        owner.Y * ChunkGeometry.DefaultHeight >= box.Bottom || (owner.Y + 1) * ChunkGeometry.DefaultHeight <= box.Top) continue;
                    foreach ((int x, int y) in values.Value)
                        if (x >= left && x < right && y >= box.Top && y < box.Bottom) yield return (x, y);
                }
            }
        }

        internal void IncludeColumnLimits((int First, int Last) pages, Action<int, (int Top, int Bottom)> include)
        {
            (int Top, int Bottom)[] rows = new (int, int)[SourceWidth];
            int first = pages.First;
            int last = pages.Last;
            for (int i = first; i <= last; i++)
            {
                PrepareColumn(i);
                if (_columns[i] is not Column column) continue;
                Array.Fill(rows, (int.MaxValue, -1));
                foreach (Step step in column.Ordered) step.IncludeLimits(rows, include);
                for (int x = 0; x < rows.Length; x++)
                    if (rows[x].Bottom >= 0) include(i * SourceWidth + x, rows[x]);
            }
        }

        internal IReadOnlyList<(int X, int Y)> this[ChunkCoord owner]
        {
            get
            {
                IReadOnlyList<(int X, int Y)> result = Array.Empty<(int, int)>();
                if (((ulong)owner.X < (ulong)_columns.Length))
                {
                    int index = (int)owner.X;
                    PrepareColumn(index);
                    if (_columns[index] is Column column && column.Owners.TryGetValue(owner, out Lazy<List<(int X, int Y)>>? values))
                        result = values.Value;
                }
                return result;
            }
        }

        internal void Record((int Left, int Top, int Right, int Bottom) bounds, (double X, double Y, double Strength) brush)
        {
            int height = bounds.Bottom - bounds.Top;
            if (height > 0 && bounds.Right > bounds.Left && false)
            {
                Step step = new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, 0, brush.X, brush.Y, brush.Strength * 0.5, _random.Copy());
                _random.Advance((bounds.Right - bounds.Left) * height);
                _columns[0]!.Add(step);
            }
            else if (height > 0 && bounds.Right > bounds.Left)
            {
                // 裁剪只影响发布。前缀、各目标列、后缀合计消耗整个笔刷，距离始终在来源局部坐标下计算。
                int first = Math.Clamp(_owned.Start, bounds.Left, bounds.Right);
                int stop = Math.Clamp(_owned.End, first, bounds.Right);
                _random.Advance((first - bounds.Left) * height);
                for (int x = first + _offset; x < stop + _offset;)
                {
                    int owner = x / SourceWidth;
                    int end = Math.Min(stop + _offset, (owner + 1) * SourceWidth);
                    if (!_writes.TryGetValue(owner, out List<Step>? steps))
                    {
                        steps = new();
                        _writes.Add(owner, steps);
                    }
                    steps.Add(new Step(x, bounds.Top, end, bounds.Bottom, _offset, brush.X, brush.Y, brush.Strength * 0.5, _random.Copy()));
                    _random.Advance((end - x) * height);
                    x = end;
                }
                _random.Advance((bounds.Right - stop) * height);
            }
        }

        private static List<(int X, int Y)> Materialize(ChunkCoord owner, List<Step> steps)
        {
            const int width = ChunkGeometry.DefaultWidth, height = ChunkGeometry.DefaultHeight;
            int left = checked((int)owner.X * width), top = owner.Y * height;
            bool[] seen = new bool[width * height];
            List<(int X, int Y)> result = new();
            foreach (Step step in steps)
            {
                int firstY = Math.Max(top, step.Top), endY = Math.Min(top + height, step.Bottom);
                int previous = 0;
                RegionalTileRunner.TrajectoryRandom cursor = step.Start.Copy();
                for (int x = Math.Max(left, step.Left); x < Math.Min(left + width, step.Right); x++)
                {
                    int offset = (x - step.Left) * (step.Bottom - step.Top) + firstY - step.Top;
                    cursor.Advance(offset - previous);
                    previous = offset + endY - firstY;
                    double dx = Math.Abs(x - step.Offset - step.X);
                    for (int y = firstY; y < endY; y++)
                    {
                        double limit = step.Radius * (1.0 + cursor.Next(-10, 11) * 0.015);
                        int index = (x - left) * height + y - top;
                        if (seen[index] || dx + Math.Abs(y - step.Y) >= limit) continue;
                        seen[index] = true;
                        result.Add((x, y));
                    }
                }
            }
            return result;
        }
    }
}
