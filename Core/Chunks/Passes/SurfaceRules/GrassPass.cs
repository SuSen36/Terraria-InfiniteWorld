using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.WavyCavesPass;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.SurfaceCavesPass;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>正式草种按全局来源列选点，母本保留尝试顺序。</summary>
public sealed class GrassPass : ChunkGenPass
{
    private const double GrassSeedDensity = 0.002;

    public GrassPass(bool earlyTerrain = false)
        : base("Grass", 0.8f,
            category: earlyTerrain ? PassCategory.TerrainShape : PassCategory.BiomeMaterial,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        int start = ctx.RegionStartX;
        foreach ((int column, int row) in ctx.Region._grass.Value[ctx.RegionOwner])
        {
            int x = column - start;
            int y = ctx.LocalY(row);
            TileSnapshot tile = ctx.Chunk[x, y];
            tile.HasTile = true;
            tile.TileType = TileID.Grass;
            ctx.Chunk[x, y] = tile;
        }
    }

    internal sealed class GrassSources : TrajectoryColumns<HashSet<(int X, int Y)>>, ILookup<ChunkCoord, (int X, int Y)>
    {
        private const int GrassSalt = 0x475253;
        private const int CandidateXSalt = GrassSalt + 1, CandidateYSalt = GrassSalt + 2;
        private const int BandCount = 2;
        private readonly ChunkGeometry _geometry = new();
        private HashSet<(int X, int Y)>? _seeds;
        private readonly List<(int X, int Y)> _wallSeeds = new();
        private readonly ILookup<ChunkCoord, (int X, int Y)>[] _pages;
        protected override (int Radius, int Id, int Salt) Domain => (1, ChunkGenerator.RegionalGrassVersion, GrassSalt);
        protected override Action<(int Left, int Right)> OnReady { get; }

        internal GrassSources(RegionalTerrain region) : base(region)
        {
            _pages = new ILookup<ChunkCoord, (int X, int Y)>[region.Settings.Width / SourceWidth];
            OnReady = Resolve;
        }

        protected override HashSet<(int X, int Y)> GenerateSource(Source source)
        {
            HashSet<(int X, int Y)> seeds = new();
            Int128 start = (Int128)Region.RegionIndex * Region.Settings.Width + source.Offset;
            long sourceColumn = _geometry.GetChunkCoord((long)start, 0).X;
            ChunkRandomState state = new(Region.Settings.Seed, sourceColumn);
            int attempts = SourceDensity.Count(source.Seed, 0, source.Width * Region.Settings.Height * GrassSeedDensity);
            for (int i = 0; i < attempts; i++)
            for (int band = 0; band < BandCount; band++)
            {
                long candidate = (long)i * BandCount + band;
                int x = source.Offset + state.HashRange(candidate, CandidateXSalt, 0, source.Width);
                int y = band == 0
                    ? state.HashRange(candidate, CandidateYSalt, source.SurfaceLow, source.SurfaceHigh)
                    : state.HashRange(candidate, CandidateYSalt, 0, source.SurfaceLow);
                if (y > 0 && y < Region.Settings.Height - 1) seeds.Add((x, y));
            }
            return seeds;
        }

        protected override void Merge(int owner, HashSet<(int X, int Y)> writes)
        {
            int left = owner * SourceWidth;
            HashSet<(int X, int Y)> seeds = _seeds ??= new();
            foreach ((int x, int y) in writes)
            {
                if (x >= left && x < left + SourceWidth) seeds.Add((x, y));
                // 偶棋盘格先落草，奇格只受相邻偶格影响。边界只需一格候选和两格泥土。
                else if ((x == left - 1 || x == left + SourceWidth) && ((x ^ y) & 1) == 0)
                    seeds.Add((x, y));
            }
        }

        private void Resolve((int Left, int Right) range)
        {
            HashSet<(int X, int Y)> seeds = _seeds ?? new();
            _seeds = null;
            HashSet<(int X, int Y)> neighbors = new();
            foreach ((int x, int y) in seeds)
            {
                neighbors.Add((x - 1, y));
                neighbors.Add((x + 1, y));
                neighbors.Add((x, y - 1));
                neighbors.Add((x, y + 1));
            }
            HashSet<(int X, int Y)> dirt = new();
            foreach (IGrouping<ChunkCoord, (int X, int Y)> points in neighbors.GroupBy(p => _geometry.GetChunkCoord(p.X, p.Y)))
                CollectGrassDirt(Region, (points, dirt));
            List<(int X, int Y)> result = new();
            HashSet<(int X, int Y)> acceptedEven = new();
            for (int phase = 0; phase <= 1; phase++)
            foreach ((int x, int y) in seeds)
            {
                if (((x ^ y) & 1) != phase || !dirt.Contains((x - 1, y)) || !dirt.Contains((x + 1, y)) ||
                    !dirt.Contains((x, y - 1)) || !dirt.Contains((x, y + 1))) continue;
                if (phase == 0) acceptedEven.Add((x, y));
                else if (acceptedEven.Contains((x - 1, y)) || acceptedEven.Contains((x + 1, y)) ||
                         acceptedEven.Contains((x, y - 1)) || acceptedEven.Contains((x, y + 1))) continue;
                if (x < range.Left || x >= range.Right) continue;
                result.Add((x, y));
                if (Region.GrassWalls?.AcceptsSource(x, y) == true) _wallSeeds.Add((x, y));
            }
            _pages[range.Left / SourceWidth] = result.ToLookup(p => _geometry.GetChunkCoord(p.X, p.Y));
        }

        internal void IncludeWallSources(GrassWallPass.Candidates candidates)
        {
            // 只消费草种实际落点。未求值列走同一来源入口，不以访问历史作为候选。
            for (int owner = 0; owner < _pages.Length; owner++)
                PrepareColumn(owner);
            foreach ((int x, int y) in _wallSeeds)
                candidates.Sources.Add((x, y));
            _wallSeeds.Clear();
            _wallSeeds.TrimExcess();
        }

        public IEnumerable<(int X, int Y)> this[ChunkCoord owner]
        {
            get
            {
                if ((ulong)owner.X >= (ulong)_pages.Length) return Array.Empty<(int, int)>();
                PrepareColumn((int)owner.X);
                return _pages[owner.X][owner];
            }
        }
        public int Count => Enumerable.Count(this);
        public bool Contains(ChunkCoord owner) => this[owner].Any();
        public IEnumerator<IGrouping<ChunkCoord, (int X, int Y)>> GetEnumerator()
        {
            for (int page = 0; page < _pages.Length; page++)
            {
                PrepareColumn(page);
                foreach (IGrouping<ChunkCoord, (int X, int Y)> group in _pages[page]) yield return group;
            }
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void CollectGrassDirt(RegionalTerrain region,
        (IGrouping<ChunkCoord, (int X, int Y)> Points, HashSet<(int X, int Y)> Dirt) query)
    {
        ChunkCoord owner = query.Points.Key;
        int width = region.Settings.Width;
        int shift = owner.X < 0 ? -width : owner.X >= width / ChunkGeometry.DefaultWidth ? width : 0;
        if (shift != 0)
        {
            Int128 global = (Int128)region.RegionIndex * width + query.Points.First().X;
            if (global < long.MinValue || global > long.MaxValue) return;
            region = region.Profile.RegionAt((long)global);
            owner = new ChunkCoord(owner.X - shift / ChunkGeometry.DefaultWidth, owner.Y);
        }
        SurfaceInput input = new(region, owner, Array.Empty<TileSnapshot>());
        if (region.Settings.DontStarve)
        {
            foreach (WaveEdit edit in region._waveEffects.Value.Tiles[owner])
                if (edit.Killed) input.Flags[SurfaceCellIndex(edit.X, edit.Y)] |= WaveLayer.Killed;
        }
        foreach ((int column, int y) in query.Points)
        {
            int x = column - shift;
            WaveLayer layers = input.Flags[SurfaceCellIndex(x, y)];
            if ((layers & WaveLayer.Killed) != 0 || region.Snow.WritesMaterial(x, y)) continue;
            TileSnapshot tile = default;
            input.Decode(ref tile, (x, y, layers));
            if (tile.HasTile && tile.TileType == TileID.Dirt) query.Dirt.Add((column, y));
        }
    }
}
