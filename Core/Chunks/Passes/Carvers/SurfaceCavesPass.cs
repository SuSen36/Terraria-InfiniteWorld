using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

/// <summary>按来源重放地表洞穴与地下分支，只写本区块的命中。</summary>
public sealed class SurfaceCavesPass : ChunkGenPass
{
    private const int BeachPadding = 20;
    private const int TunnelBottomPadding = 400;
    private const double ReferenceWidth = 4200.0;
    private const double TunnelsPerReferenceWidth = 5.0;

    private static readonly (double Density, double Left, double Right)[] SurfaceStages =
    [
        (0.002, 0.45, 0.55), (0.0007, 0.43, 0.5700000000000001),
        (0.0003, 0.4, 0.6), (0.0004, 0.4, 0.6)
    ];

    public SurfaceCavesPass(bool earlyTerrain = false)
        : base("Surface Caves", 1.5f,
            category: earlyTerrain ? PassCategory.TerrainShape : PassCategory.CaveAndCarving,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        int start = ctx.RegionStartX;
        ChunkCoord owner = ctx.RegionOwner;
        ChunkData chunk = ctx.Chunk;
        TileSnapshot[] tiles = chunk.GenerationTiles;
        int stride = chunk.Width;
        foreach (((int column, int row), SurfaceCut cut) in ctx.Region.SurfaceCaves[owner])
        {
            int index = ctx.LocalY(row) * stride + column - start;
            ref TileSnapshot tile = ref tiles[index];
            if (cut == SurfaceCut.Runner && tile.TileType == TileID.Sand) continue;
            tile.HasTile = false;
            if (cut == SurfaceCut.WetTunnel) tile.LiquidAmount = byte.MaxValue;
            chunk.Dirty = true;
        }
    }

    internal static ILookup<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>> BuildPlan(RegionalTerrain region, int seed)
    {
        ILookup<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>> plan;
        plan = new SurfaceCaveSources(region);
        return plan;
    }

    internal static Dictionary<(int X, int Y), SurfaceCut> Replay(RegionalTerrain region,
        (int Seed, int Offset, double SurfaceHigh, (int Start, int End) Owned) source)
    {
        TerrainRegionSettings settings = region.Settings;
        int width = ChunkGeometry.DefaultWidth, height = settings.Height;
        int leftBeach = settings.LeftBeach + BeachPadding, rightBeach = settings.RightBeach - BeachPadding;
        RegionalTileRunner.TrajectoryRandom random = new(source.Seed);
        int sourceLeft = ChunkGeometry.FloorMod(source.Offset, settings.Width);
        MountCavesPass.SurfaceTileReader? terrain = null;
        Dictionary<(int X, int Y), SurfaceCut> cuts = new();
        RegionalTileRunner runner = new(settings, random, (x, y, _) => cuts.TryAdd((x, y), SurfaceCut.Runner), continuousEdge: true);
        // 区外来源也须保留自身起点列的先前切口，否则下次尝试的起点和后续随机流会在接缝两侧分歧。
        runner.OwnedColumns = (Math.Min(0, source.Owned.Start), Math.Max(width, source.Owned.End));
        for (int stage = 0; stage < SurfaceStages.Length; stage++)
        {
            (double density, double left, double right) = SurfaceStages[stage];
            int multiplier = settings.Remix && stage < 3 ? 3 : 1;
            int attempts = SourceDensity.Count(source.Seed, stage, width * density * multiplier);
            double excludedLeft = width * left, excludedRight = width * right;
            for (int i = 0; i < attempts; i++) RunFromSurface(stage, (excludedLeft, excludedRight));
        }

        int bottom = height - TunnelBottomPadding;
        int top = Math.Min(region.WorldLayers.Rock, bottom - 1);
        double tunnelCount = TunnelsPerReferenceWidth * (width / ReferenceWidth);
        {
            runner.OwnedColumns = source.Owned;
            tunnelCount = SourceDensity.Count(source.Seed, SurfaceStages.Length, tunnelCount);
        }
        for (int i = 0; i < tunnelCount; i++)
        {
            int x = random.Next(width);
            int y = random.Next(top, bottom);
            Caverer((x, y));
        }
        return cuts;

        void RunFromSurface(int stage, (double Left, double Right) excluded)
        {
            int x;
            do x = random.Next(width);
            while (false);

            // 前态用来源所在区的列，轨迹和本轮切口始终用来源内坐标。
            if (terrain == null)
            {
                if ((uint)source.Offset >= settings.Width)
                {
                    long global = checked((long)((Int128)region.RegionIndex * settings.Width + source.Offset));
                    region = region.Profile.RegionAt(global);
                }
                terrain = new MountCavesPass.SurfaceTileReader(region, includeMountains: true);
            }
            int column = sourceLeft + x;
            byte[]? small = region.SmallHoleColumns[column], dirt = region.DirtLayerCaveColumns[column], rock = region.RockLayerCaveColumns[column];
            for (int y = 0; y < source.SurfaceHigh; y++)
            {
                (bool active, bool sand) = terrain.Read(column, y);
                if (!active) continue;
                int index = y / 4, mask = 3 << ((y & 3) * 2);
                int hit = (small?[index] ?? 0) | (dirt?[index] ?? 0) | (rock?[index] ?? 0);
                bool carved = (hit & mask) != 0 || cuts.ContainsKey((x, y));
                if (carved && !sand) continue;
                // 远区候选可能低于已发布的地表线。只有被泥石轨迹改写的沙才会被先前的洞穴挖掉。
                if (carved && y >= region.WorldLayers.Surface)
                {
                    ChunkCoord owner = new(column / ChunkGeometry.DefaultWidth, y / ChunkGeometry.DefaultHeight);
                    if (region.RocksInDirt.Value[owner].Contains((column, y)) ||
                        region.DirtInRocks.Value.Footprint[owner].Contains((column, y))) continue;
                }
                switch (stage)
                {
                    case 0:
                        runner.Run((x, y), (random.Next(3, 6), random.Next(5, 50), random.Next(-10, 11) * 0.1, 1.0));
                        break;
                    case 1:
                        runner.Run((x, y), (random.Next(10, 15), random.Next(50, 130), random.Next(-10, 11) * 0.1, 2.0));
                        break;
                    case 2:
                        runner.Run((x, y), (random.Next(12, 25), random.Next(150, 500), random.Next(-10, 11) * 0.1, 4.0));
                        runner.Run((x, y), (random.Next(8, 17), random.Next(60, 200), random.Next(-10, 11) * 0.1, 2.0));
                        runner.Run((x, y), (random.Next(5, 13), random.Next(40, 170), random.Next(-10, 11) * 0.1, 2.0));
                        break;
                    case 3:
                        runner.Run((x, y), (random.Next(7, 12), random.Next(150, 250), 0.0, 1.0), noYChange: true);
                        break;
                }
                break;
            }
        }

        void Caverer((double X, double Y) center)
        {
            bool wet = random.Next(2) == 1;
            int count = wet ? random.Next(15, 30) : random.Next(7, 9);
            double vx = random.Next(100) * 0.01, vy = 1.0 - vx;
            if (random.Next(2) == 0) vx = -vx;
            if (random.Next(2) == 0) vy = -vy;
            for (int i = 0; i < count; i++)
            {
                int steps = wet ? random.Next(5, 15) : random.Next(6, 20);
                int size = wet ? random.Next(2, 6) : random.Next(4, 9);
                center = DigTunnel(center, (vx, vy, steps, size, wet));
                vx = Math.Clamp(vx + random.Next(-20, 21) * 0.1, -1.5, 1.5);
                vy = Math.Clamp(vy + random.Next(-20, 21) * 0.1, -1.5, 1.5);
                if (wet) continue;
                double branchX = random.Next(100) * 0.01, branchY = 1.0 - branchX;
                if (random.Next(2) == 0) branchX = -branchX;
                if (random.Next(2) == 0) branchY = -branchY;
                (double x, double y) = DigTunnel(center, (branchX, branchY, random.Next(30, 50), random.Next(3, 6), false));
                runner.Run(((int)Math.Floor(x), (int)y), (random.Next(10, 20), random.Next(5, 10), 0, 0));
            }
        }

        (double X, double Y) DigTunnel((double X, double Y) origin, (double Vx, double Vy, int Steps, int Size, bool Wet) path)
        {
            double radius = path.Size;
            double x = origin.X;
            double y = Math.Clamp(origin.Y, radius + 1, height - radius - 1);
            double driftX = 0, driftY = 0;
            double minRadius = path.Size * 0.6, maxRadius = path.Size * 2.0;
            SurfaceCut kind = path.Wet ? SurfaceCut.WetTunnel : SurfaceCut.Tunnel;
            for (int step = 0; step < path.Steps; step++)
            {
                double endX = x + radius, endY = y + radius;
                int firstRow = (int)(y - radius);
                int firstColumn = (int)Math.Floor(x - radius);
                for (int col = firstColumn; col <= endX; col++)
                {
                    double distanceX = Math.Abs(col - x);
                    bool inBoundsX = col >= source.Owned.Start && col < source.Owned.End;
                    for (int row = firstRow; row <= endY; row++)
                    {
                        // 越界格也消耗一次抽样，否则会改变同一隧道和后续洞穴的轨迹。
                        int jitter = random.Next(-10, 11);
                        if (!inBoundsX || (uint)row >= (uint)height) continue;
                        double limit = radius * (1.0 + jitter * 0.005);
                        if (distanceX + Math.Abs(row - y) >= limit) continue;
                        // 干隧道也可挖沙，但不会清除先前灌入的液体。
                        ref SurfaceCut cut = ref CollectionsMarshal.GetValueRefOrAddDefault(cuts, (col, row), out _);
                        if (cut != SurfaceCut.WetTunnel) cut = kind;
                    }
                }
                radius = Math.Clamp(radius + random.Next(-50, 51) * 0.03, minRadius, maxRadius);
                driftX = Math.Clamp(driftX + random.Next(-20, 21) * 0.01, -1.0, 1.0);
                driftY = Math.Clamp(driftY + random.Next(-20, 21) * 0.01, -1.0, 1.0);
                x += (path.Vx + driftX) * 0.6;
                y += (path.Vy + driftY) * 0.6;
            }
            return (x, y);
        }
    }

    [Flags]
    internal enum WaveLayer : ushort { Dune = 1, SandPatch = 2, Tunnel = 4, Mountain = 8, Stone = 16, Dirt = 32, Clay = 64, SurfaceRunner = 128, SurfaceTunnel = 256, WetTunnel = 512, Decoded = 1024, Changed = 2048, Killed = 4096 }

    // 地表材料按格叠加。丛林直接解码到自己的目标块，波形重帧只解码实际读取的格。
    internal sealed class SurfaceInput
    {
        private readonly RegionalTerrain _region;
        internal readonly WaveLayer[] Flags = new WaveLayer[ChunkGeometry.DefaultWidth * ChunkGeometry.DefaultHeight];
        internal readonly TileSnapshot[] Tiles;
        private readonly Dictionary<int, TileSnapshot>? _duneSeeds;
        private readonly int[]? _remixStarts;
        private readonly int[] _clayTops;
        private int _column = -1, _surface, _rock, _remixStart;
        private HoleReplay? _smallHoles, _dirtCaves, _rockCaves;
        private byte[]? _smallColumn, _dirtColumn, _rockColumn;
        private int _holeGroup = -1, _hits;

        internal SurfaceInput(RegionalTerrain region, ChunkCoord key, TileSnapshot[] destination)
        {
            _region = region;
            Tiles = destination;
            foreach (((int col, int row), TileSnapshot value) in _region._dunes.Value[key])
            {
                int index = SurfaceCellIndex(col, row);
                if (Tiles.Length != 0) Tiles[index] = value;
                else (_duneSeeds ??= new())[index] = value;
                Flags[index] = WaveLayer.Dune;
            }
            Stamp(_region._ocean.Value[key], WaveLayer.SandPatch);
            Stamp(_region._sandPatches.Value[key], WaveLayer.SandPatch);
            Stamp(_region.Tunnels[key], WaveLayer.Tunnel);
            Stamp(_region.Mountains[key], WaveLayer.Mountain);
            Stamp(_region.RocksInDirt.Value[key], WaveLayer.Stone);
            Stamp(_region.DirtInRocks.Value.Footprint[key], WaveLayer.Dirt);
            if (region.Settings.Remix) _remixStarts = region.DirtInRocks.Value.RemixStart;
            Stamp(_region.Clay.Value.Footprint[key], WaveLayer.Clay);
            _clayTops = region.Clay.Value.FirstActive;
            foreach (((int col, int row), SurfaceCut cut) in _region._surfaceCaves.Value[key])
                Flags[SurfaceCellIndex(col, row)] |= cut == SurfaceCut.Runner ? WaveLayer.SurfaceRunner : cut == SurfaceCut.WetTunnel ? WaveLayer.WetTunnel : WaveLayer.SurfaceTunnel;
            void Stamp(IEnumerable<(int X, int Y)> points, WaveLayer layer)
            {
                foreach ((int col, int row) in points) Flags[SurfaceCellIndex(col, row)] |= layer;
            }
        }

        internal ref TileSnapshot Read(int x, int y)
        {
            int index = SurfaceCellIndex(x, y);
            if ((Flags[index] & WaveLayer.Decoded) == 0)
            {
                Decode(ref Tiles[index], (x, y, Flags[index]));
                Flags[index] |= WaveLayer.Decoded;
            }
            return ref Tiles[index];
        }

        internal void Decode(ref TileSnapshot t, (int X, int Y, WaveLayer Layers) point)
        {
            (int x, int y, WaveLayer layers) = point;
            if (_column != x)
            {
                _column = x;
                _surface = (int)_region.Surface[x];
                _rock = (int)Math.Ceiling(_region.Rock[x]);
                _remixStart = _remixStarts?[x] ?? int.MaxValue;
                _smallColumn = _smallHoles?[x];
                _dirtColumn = _dirtCaves?[x];
                _rockColumn = _rockCaves?[x];
                _holeGroup = -1;
            }
            if ((layers & WaveLayer.Dune) == 0)
            {
                t.HasTile = y >= _surface;
                t.TileType = t.HasTile && y >= _rock ? (ushort)1 : (ushort)0;
                t.FrameX = t.FrameY = -1;
            }
            else if (_duneSeeds != null) t = _duneSeeds[SurfaceCellIndex(x, y)];
            if (layers != 0 || y >= _remixStart)
            {
                if ((layers & WaveLayer.SandPatch) != 0) t.TileType = Sand;
                if ((layers & WaveLayer.Tunnel) != 0)
                {
                    if (t.TileType != Sand || y >= _region._worldSurface) t.TileType = 0;
                    t.HasTile = true;
                    t.LiquidAmount = 0;
                    t.LiquidType = (ushort)LiquidID.Water;
                }
                if ((layers & WaveLayer.Mountain) != 0 && !t.HasTile) { t.TileType = 0; t.HasTile = true; }
                if ((layers & WaveLayer.Stone) != 0 && (t.TileType == 0 || t.TileType == Sand && y >= _region._worldSurface)) t.TileType = 1;
                if ((layers & WaveLayer.Dirt) != 0 && (t.TileType == 1 || t.TileType == Sand && y >= _region._worldSurface)) t.TileType = 0;
                if (y >= _remixStart && t.HasTile && t.TileType <= 1) t.TileType = (ushort)(1 - t.TileType);
                if ((layers & WaveLayer.Clay) != 0 && t.TileType <= 1)
                {
                    int top = _clayTops[x];
                    t.TileType = y >= top && y < top + ClayPass.SurfaceDepth ? (ushort)0 : (ushort)40;
                }
            }
            if (t.HasTile && t.TileType != Sand)
            {
                int group = y >> 2, shift = (y & 3) * 2;
                int hit;
                if (_rockCaves == null)
                {
                    // 首次访问按当前格逐层短路，不能为同组其他三格提前生成洞穴。
                    if (_smallHoles == null) _smallColumn = (_smallHoles = _region.SmallHoleColumns)[x];
                    hit = ((_smallColumn?[group] ?? 0) >> shift) & 3;
                    if (hit == 0)
                    {
                        if (_dirtCaves == null) _dirtColumn = (_dirtCaves = _region.DirtLayerCaveColumns)[x];
                        hit = ((_dirtColumn?[group] ?? 0) >> shift) & 3;
                    }
                    if (hit == 0)
                    {
                        _rockColumn = (_rockCaves = _region.RockLayerCaveColumns)[x];
                        hit = ((_rockColumn?[group] ?? 0) >> shift) & 3;
                    }
                }
                else
                {
                    if (_holeGroup != group)
                    {
                        // 每两位表示一格，低位标出非零命中，扩为两位后屏蔽后续层。
                        const int lowBits = 0x55;
                        int small = _smallColumn?[group] ?? 0, dirt = _dirtColumn?[group] ?? 0, rock = _rockColumn?[group] ?? 0;
                        int occupied = ((small | (small >> 1)) & lowBits) * 3;
                        int first = small | (dirt & ~occupied);
                        occupied = ((first | (first >> 1)) & lowBits) * 3;
                        _hits = first | (rock & ~occupied);
                        _holeGroup = group;
                    }
                    hit = (_hits >> shift) & 3;
                }
                if (hit != 0) t.HasTile = false;
                if (hit >= (int)HoleHit.Water)
                {
                    t.LiquidAmount = byte.MaxValue;
                    t.LiquidType = (ushort)(hit == (int)HoleHit.Lava ? LiquidID.Lava : LiquidID.Water);
                }
            }
            if ((layers & (WaveLayer.SurfaceTunnel | WaveLayer.WetTunnel)) != 0 || (layers & WaveLayer.SurfaceRunner) != 0 && t.TileType != Sand) t.HasTile = false;
            if ((layers & WaveLayer.WetTunnel) != 0)
            {
                t.LiquidAmount = byte.MaxValue;
            }
        }
    }

    internal static int SurfaceCellIndex(int x, int y) => (x % ChunkGeometry.DefaultWidth) * ChunkGeometry.DefaultHeight + y % ChunkGeometry.DefaultHeight;
}
