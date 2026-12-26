using System;
using System.Collections.Generic;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

internal enum RegionalCave { SmallHoles, DirtLayer, RockLayer }
internal enum HoleHit : byte { Untouched, Dry, Water, Lava }

// 轨迹顺序决定首次命中的液体。每条轨迹只交给相交列，接缝两侧共享来源与起始随机状态。
internal sealed class HoleReplay : TrajectoryColumns<Dictionary<int, byte[]>>
{
    private const int SourceSalt = 0x484F4C;
    internal const int SmallStepLimit = 30;
    internal const int DirtStepLimit = 200;
    internal const int RockStepLimit = 300;
    internal const int RemixRockSpeedBound = 22;

    internal const int BeachAvoidance = 340;

    private readonly RegionalCave _cave;
    private readonly byte[][] _columns;
    protected override (int Radius, int Id, int Salt) Domain => ((_reach + SourceWidth - 1) / SourceWidth, (int)_cave, SourceSalt);
    private Dictionary<int, byte[]>? _writing;
    private byte[]? _lastColumn;
    private int _lastX = -1;
    internal int Length => _columns.Length;

    internal (int Top, int Bottom)? MergeCuts(int x, Span<ulong> target)
    {
        (int Top, int Bottom)? range = null;
        byte[]? column = this[x];
        int first = column.AsSpan().IndexOfAnyExcept((byte)0);
        if (first >= 0 && column != null)
        {
            int last = column.AsSpan().LastIndexOfAnyExcept((byte)0);
            for (int i = first; i <= last; i++)
            {
                int hit = column[i];
                if (hit == 0) continue;
                // 每字节四格，每格两位；四格必在同一个64位字内。
                int pairs = (hit | hit >> 1) & 0x55;
                int bits = (pairs | pairs >> 1) & 0x33;
                target[i >> 4] |= (ulong)((bits | bits >> 2) & 15) << ((i & 15) * 4);
            }
            range = (first * 4, last * 4 + 3);
        }
        return range;
    }

    internal byte[]? this[int x]
    {
        get
        {
            PrepareColumn(x / SourceWidth);
            return _columns[x];
        }
    }

    private readonly int _reach;
    private readonly double _oceanLevel;
    private RegionalTileRunner _runner = null!;
    private bool _flood;
    private int _edgeColumn;

    internal Random Random { get; private set; } = null!;
    internal int SourceSeed { get; private set; }
    internal int MinX { get; private set; }
    internal int MaxX { get; private set; }
    internal (int SurfaceLow, int SurfaceHigh, int RockHigh) Layers { get; private set; }
    internal double HoleSurfaceHigh => Region.TerrainPassLayers.SurfaceHigh;
    internal bool RockHighInBounds => true;
    internal double Area => (double)(MaxX - MinX) * Region.Settings.Height;

    internal HoleReplay(RegionalTerrain region, RegionalCave cave) : base(region)
    {
        _cave = cave;
        TerrainRegionSettings settings = region.Settings;
        _columns = new byte[settings.Width][];
        _reach = GetSourceReach(cave);
        _oceanLevel = (region.WorldLayers.Surface + region.WorldLayers.Rock) / 2.0 + 40.0;
        MaxX = settings.Width;
        Layers = ((int)region.TerrainPassLayers.SurfaceLow, (int)region.TerrainPassLayers.SurfaceHigh, (int)region.TerrainPassLayers.RockHigh);
    }

    internal HoleReplay Build(int seed)
    {
        MaxX = SourceWidth;
        return this;
    }

    // 来源列每次只走一遍轨迹。按全局来源顺序合并两位命中值，每格仅保留首次结果。
    protected override void Merge(int owner, Dictionary<int, byte[]> columns)
    {
        int first = owner * SourceWidth;
        int end = Math.Min(_columns.Length, first + SourceWidth);
        for (int x = first; x < end; x++)
        {
            if (!columns.Remove(x, out byte[]? hits)) continue;
            if (_columns[x] is not byte[] target)
            {
                _columns[x] = hits;
                continue;
            }
            for (int i = 0; i < hits.Length; i++)
            {
                int used = (target[i] | target[i] >> 1) & 0x55;
                target[i] |= (byte)(hits[i] & ~(used * 3));
            }
        }
    }

    protected override Dictionary<int, byte[]> GenerateSource(Source source)
    {
        SourceSeed = source.Seed;
        _edgeColumn = source.Offset;
        Dictionary<int, byte[]> columns = new();
        _writing = columns;
        _lastX = -1;
        Random = new RegionalTileRunner.TrajectoryRandom(source.Seed);
        _runner = new RegionalTileRunner(Region.Settings, Random, Carve, continuousEdge: true)
        {
            OwnedColumns = OwnedColumns(source)
        };
        Layers = (source.SurfaceLow, source.SurfaceHigh, source.RockHigh);
        PlaceCaves();
        _writing = null;
        _lastColumn = null;
        return columns;
    }

    private void PlaceCaves()
    {
        switch (_cave)
        {
            case RegionalCave.SmallHoles: SmallHolesPass.PlaceCaves(this); break;
            case RegionalCave.DirtLayer: DirtLayerCavesPass.PlaceCaves(this); break;
            case RegionalCave.RockLayer: RockLayerCavesPass.PlaceCaves(this); break;
            default: throw new ArgumentOutOfRangeException(nameof(_cave));
        }
    }

    internal void Run((int X, int Y, bool Flood) origin, (double Strength, int Steps, double SpeedX, double SpeedY, bool Bidirectional) path)
    {
        _flood = origin.Flood;
        (int, int) point = (origin.X, origin.Y);
        _runner.Run(point, (path.Strength, path.Steps, path.SpeedX, path.SpeedY), noYChange: path.Bidirectional);
        if (path.Bidirectional)
            _runner.Run(point, (path.Strength, path.Steps, -path.SpeedX, -path.SpeedY), noYChange: true);
    }

    private void Carve(int x, int y, bool lava)
    {
        TerrainRegionSettings settings = Region.Settings;
        int columnX = x + _edgeColumn;
        if (columnX != _lastX)
        {
            _lastX = columnX;
            if (_writing == null) _lastColumn = _columns[columnX] ??= new byte[(settings.Height + 3) / 4];
            else if (!_writing.TryGetValue(columnX, out _lastColumn)) _writing.Add(columnX, _lastColumn = new byte[(settings.Height + 3) / 4]);
        }
        byte[] column = _lastColumn!;

        int shift = (y & 3) * 2;
        // 首次命中已挖空格子，后续命中不会再给这个格子灌液。
        if (((column[y / 4] >> shift) & 3) == (int)HoleHit.Untouched)
        {
            HoleHit effect = HoleHit.Dry;
            if (_flood && (y < Region.TerrainPassLayers.Water || y > Region.TerrainPassLayers.Lava))
            {
                bool ocean = y <= _oceanLevel && false;
                bool deepLava = y > Region.TerrainPassLayers.Lava && (!settings.Remix || (!ocean && (y < Region.WorldLayers.Rock - 80 || y > settings.Height - 350)));
                effect = lava || deepLava ? HoleHit.Lava : HoleHit.Water;
            }
            column[y / 4] |= (byte)((int)effect << shift);
        }
    }

    private int GetSourceReach(RegionalCave cave)
    {
        int reach = 0;
        {
            int steps = cave switch
            {
                RegionalCave.SmallHoles => SmallStepLimit - 1,
                RegionalCave.DirtLayer => Region.Settings.Remix ? (int)((DirtStepLimit - 1) * 1.9) : DirtStepLimit - 1,
                _ => Region.Settings.Remix ? Math.Max((int)((RockStepLimit - 1) * 0.7), DirtStepLimit - 1) : RockStepLimit - 1
            };
            double strength = cave == RegionalCave.RockLayer && Region.Settings.Remix ? 25 : cave == RegionalCave.RockLayer ? 19 : 14;
            if (cave == RegionalCave.DirtLayer && Region.Settings.Remix) strength *= 1.1;
            // 覆盖游走和笔刷的最远落点，以起点划分候选，保留每条轨迹的完整形状。
            if (Region.Settings.Drunk) steps = (int)(steps * 1.8) * 6;
            else if (Region.Settings.Good && !Region.Settings.Remix) steps += 2;
            strength *= Region.Settings.Drunk ? 1.8 : Region.Settings.Remix ? 1.5 : Region.Settings.Good ? 2.2 : 1.0;
            reach = steps + (int)Math.Ceiling(strength * 0.5);
            if (cave == RegionalCave.RockLayer && Region.Settings.Remix) reach += RemixRockSpeedBound - 1;
        }
        return reach;
    }

    internal static void Apply(ChunkGenContext ctx, HoleReplay columns)
    {
        int start = ctx.RegionStartX;
        int top = Math.Max(0, ctx.ChunkStartY);
        int bottom = (int)Math.Min(ctx.Region.Settings.Height, (long)ctx.ChunkStartY + ctx.Geometry.Height);
        for (int x = 0; x < ctx.Geometry.Width && top < bottom; x++)
        {
            if (columns[start + x] is not byte[] column) continue;
            int group = top / 4;
            ReadOnlySpan<byte> groups = column.AsSpan(group, (bottom - 1) / 4 - group + 1);
            while (!groups.IsEmpty)
            {
                int offset = groups.IndexOfAnyExcept((byte)0);
                if (offset < 0) break;
                group += offset;
                uint packed = groups[offset];
                while (packed != 0)
                {
                    int shift = BitOperations.TrailingZeroCount(packed) & ~1;
                    HoleHit effect = (HoleHit)((packed >> shift) & 3);
                    packed &= ~(3u << shift);
                    int row = group * 4 + shift / 2;
                    if (row < top || row >= bottom) continue;
                    int y = ctx.LocalY(row);
                    TileSnapshot tile = ctx.Chunk[x, y];
                    if (!tile.HasTile || tile.TileType == TileID.Sand) continue;
                    if (effect == HoleHit.Water || effect == HoleHit.Lava)
                    {
                        tile.LiquidAmount = byte.MaxValue;
                        tile.LiquidType = (ushort)(effect == HoleHit.Lava ? LiquidID.Lava : LiquidID.Water);
                    }
                    tile.HasTile = false;
                    ctx.Chunk[x, y] = tile;
                }
                group++;
                groups = groups[(offset + 1)..];
            }
        }
    }
}
