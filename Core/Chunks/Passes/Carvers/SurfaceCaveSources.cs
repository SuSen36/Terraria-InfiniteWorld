using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

internal sealed class SurfaceCaveSources : TrajectoryColumns<Dictionary<int, List<(int X, int Y, SurfaceCut Cut)>>>,
    ILookup<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>>
{
    private const int SourceSalt = 0x534356;
    private readonly ILookup<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>>[] _columns;
    private readonly Dictionary<(int X, int Y), SurfaceCut> _merged = new();
    protected override (int Radius, int Id, int Salt) Domain { get; }
    protected override Action<(int Left, int Right)> OnReady { get; }

    internal SurfaceCaveSources(RegionalTerrain region) : base(region)
    {
        // 湿隧道每步最多 (1.5 + 1) × 0.6 格。干隧道只从主干分叉，末端笔刷不推进主干。
        const int wetReach = 29 * 14 * 3 / 2 + 10;
        const int dryTrunk = 8 * 19 * 3 / 2;
        const int dryBranch = 59; // ceil(49 × (0.99 + 1) × 0.6)
        // 酒醉每步最多再跳5格。普通/颠倒/好世界用最大步数增量和最大半径的并集。
        int runnerReach = region.Settings.Drunk ? (int)(499 * 1.8) * 6 + 22 : 499 + 2 + 27;
        int branchReach = region.Settings.Drunk ? (int)(9 * 1.8) * 6 + 18 : 9 + 2 + 21;
        int reach = Math.Max(wetReach, Math.Max(runnerReach, dryTrunk + dryBranch + 1 + branchReach));
        Domain = ((reach + SourceWidth - 1) / SourceWidth, ChunkGenerator.RegionalSurfaceCavesVersion, SourceSalt);
        ChunkGeometry geometry = new();
        _columns = new ILookup<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>>[(region.Settings.Width + SourceWidth - 1) / SourceWidth];
        // PrepareColumn 在同一把锁内按来源顺序合并并发布，读者只能看到完整的一列。
        OnReady = range =>
        {
            _columns[range.Left / SourceWidth] = _merged.ToLookup(edit => geometry.GetChunkCoord(edit.Key.X, edit.Key.Y));
            _merged.Clear();
        };
    }

    protected override Dictionary<int, List<(int X, int Y, SurfaceCut Cut)>> GenerateSource(Source source)
    {
        (int start, int end) = OwnedColumns(source);
        Dictionary<(int X, int Y), SurfaceCut> cuts = SurfaceCavesPass.Replay(Region, (source.Seed, source.Offset, source.SurfaceHigh, (start, end)));
        Dictionary<int, List<(int X, int Y, SurfaceCut Cut)>> writes = new();
        foreach (((int x, int y), SurfaceCut cut) in cuts)
        {
            if (x < start || x >= end) continue;
            int column = x + source.Offset;
            int owner = column / SourceWidth;
            if (!writes.TryGetValue(owner, out List<(int X, int Y, SurfaceCut Cut)>? hits))
            {
                hits = new();
                writes.Add(owner, hits);
            }
            hits.Add((column, y, cut));
        }
        return writes;
    }

    protected override void Merge(int owner, Dictionary<int, List<(int X, int Y, SurfaceCut Cut)>> writes)
    {
        if (writes.Remove(owner, out List<(int X, int Y, SurfaceCut Cut)>? hits))
        {
            foreach ((int x, int y, SurfaceCut cut) in hits)
            {
                ref SurfaceCut prior = ref CollectionsMarshal.GetValueRefOrAddDefault(_merged, (x, y), out _);
                // 干隧道能挖沙，湿隧道另加液体。后续命中不会撤销其中任何一种效果。
                if (prior == SurfaceCut.Runner || cut == SurfaceCut.WetTunnel) prior = cut;
            }
        }
    }

    public IEnumerable<KeyValuePair<(int X, int Y), SurfaceCut>> this[ChunkCoord key]
    {
        get
        {
            IEnumerable<KeyValuePair<(int X, int Y), SurfaceCut>> result = Array.Empty<KeyValuePair<(int X, int Y), SurfaceCut>>();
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

    public IEnumerator<IGrouping<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>>> GetEnumerator()
    {
        for (int owner = 0; owner < _columns.Length; owner++)
        {
            PrepareColumn(owner);
            foreach (IGrouping<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>> group in _columns[owner])
                yield return group;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
