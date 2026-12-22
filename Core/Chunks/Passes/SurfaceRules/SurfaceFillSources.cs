using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

// 两种填充各自持有来源缓存。中心按实际落点归属，与越过接缝的填格一起发布。
internal sealed class SurfaceFillSources : TrajectoryColumns<SurfaceFillSources.Stamp>, ILookup<ChunkCoord, (int X, int Y)>
{
    internal sealed class Stamp
    {
        internal readonly HashSet<(int X, int Y)> Tiles = new();
        internal readonly List<(int X, int Y)> Centers = new();
    }

    private const int FillSalt = 0x46494C;
    private readonly ILookup<ChunkCoord, (int X, int Y)>[] _columns;
    private readonly List<(int X, int Y)>[] _centers;
    private readonly HashSet<(int X, int Y)> _merged = new();
    private readonly Dictionary<int, Stamp> _mountains = new();
    protected override (int Radius, int Id, int Salt) Domain { get; }
    protected override Action<(int Left, int Right)> OnReady { get; }

    internal SurfaceFillSources(RegionalTerrain region, int version) : base(region)
    {
        // 山体最多81步，首步横移1格，其后每步至多0.5格，半径小于60格。
        // 隧道最后一批最远采到起点右侧289格，醉酒笔刷最远再走14×6+1+7格。
        Domain = (version == ChunkGenerator.RegionalTunnelsVersion ? 2 : 1, version, FillSalt);
        int count = region.Settings.Width / SourceWidth;
        _columns = new ILookup<ChunkCoord, (int X, int Y)>[count];
        _centers = new List<(int X, int Y)>[count];
        ChunkGeometry geometry = new();
        OnReady = range =>
        {
            _columns[range.Left / SourceWidth] = _merged.ToLookup(point => geometry.GetChunkCoord(point.X, point.Y));
            _merged.Clear();
        };
    }

    protected override Stamp GenerateSource(Source source)
    {
        Stamp result;
        if (Domain.Id == ChunkGenerator.RegionalTunnelsVersion)
            result = TunnelsPass.Draw(Region, (source.Offset, source.Seed));
        else result = MountainSource(source.Offset);
        return result;
    }

    internal (long Index, int Seed, int Count) MountainDraw(int offset)
    {
        long index = checked(Region.RegionIndex * (Region.Settings.Width / SourceWidth) + offset / SourceWidth);
        ChunkRandomState state = new(Region.Settings.Seed, index);
        int seed = state.HashRange(Domain.Id, Domain.Salt, 0, int.MaxValue);
        int count = SourceDensity.Count(seed, 0, SourceWidth * MountCavesPass.MountainDensity * (Region.Settings.Remix ? 1.5 : 1.0));
        return (index, seed, count);
    }

    // #35只读起点归属列。避免为了枚举锚点而合并整列山体，或发布邻区的同一阶段。
    internal Stamp MountainSource(int offset)
    {
        Stamp? result;
        lock (_mountains)
        {
            if (!_mountains.TryGetValue(offset, out result))
            {
                (long index, int seed, int count) = MountainDraw(offset);
                List<(int X, int Y)>? neighbors = null;
                // 间距只涉及相邻来源。全局偶列优先，奇列只查两侧已经独立裁决的中心，依赖到此为止。
                if (count != 0 && (index & 1) != 0)
                {
                    neighbors = new();
                    if (index > long.MinValue / SourceWidth)
                        neighbors.AddRange(MountainSource(offset - SourceWidth).Centers);
                    if (index < (long.MaxValue - SourceWidth + 1) / SourceWidth)
                        neighbors.AddRange(MountainSource(offset + SourceWidth).Centers);
                }
                result = count == 0 ? new Stamp() : MountCavesPass.Draw(Region, (offset, seed, count, neighbors));
                _mountains.Add(offset, result);
            }
        }
        return result;
    }

    protected override void Merge(int owner, Stamp writes)
    {
        int left = owner * SourceWidth;
        foreach ((int x, int y) in writes.Tiles)
        {
            if ((uint)(x - left) < SourceWidth) _merged.Add((x, y));
        }
        foreach ((int x, int y) in writes.Centers)
        {
            if ((uint)(x - left) < SourceWidth) (_centers[owner] ??= new()).Add((x, y));
        }
    }

    internal bool HasCenterNear(int x, int distance)
    {
        int first = Math.Max(0, x - distance + 1) / SourceWidth;
        int last = Math.Min(Region.Settings.Width - 1, x + distance - 1) / SourceWidth;
        bool found = false;
        for (int owner = first; !found && owner <= last; owner++)
        {
            PrepareColumn(owner);
            if (_centers[owner] == null) continue;
            foreach ((int center, int _) in _centers[owner])
            {
                found = Math.Abs(center - x) < distance;
                if (found) break;
            }
        }
        return found;
    }

    internal IEnumerable<(int X, int Y)> Centers
    {
        get
        {
            for (int owner = 0; owner < _columns.Length; owner++)
            {
                if (Domain.Id == ChunkGenerator.RegionalMountCavesVersion)
                {
                    foreach ((int x, int y) in MountainSource(owner * SourceWidth).Centers) yield return (x, y);
                    continue;
                }
                PrepareColumn(owner);
                if (_centers[owner] == null) continue;
                foreach ((int x, int y) in _centers[owner]) yield return (x, y);
            }
        }
    }

    public IEnumerable<(int X, int Y)> this[ChunkCoord key]
    {
        get
        {
            IEnumerable<(int X, int Y)> result = Array.Empty<(int, int)>();
            if ((ulong)key.X < (ulong)_columns.Length)
            {
                int owner = (int)key.X;
                PrepareColumn(owner);
                result = _columns[owner][key];
            }
            return result;
        }
    }

    public bool Contains(ChunkCoord key) => this[key].Any();
    public int Count => Enumerable.Count(this);

    public IEnumerator<IGrouping<ChunkCoord, (int X, int Y)>> GetEnumerator()
    {
        for (int owner = 0; owner < _columns.Length; owner++)
        {
            PrepareColumn(owner);
            foreach (IGrouping<ChunkCoord, (int X, int Y)> group in _columns[owner]) yield return group;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
