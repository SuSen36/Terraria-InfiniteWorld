using System;
using System.Collections.Generic;
using System.Numerics;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal sealed class LatePassIndex(TerrainRegionSettings settings, int surface, int target)
{
    internal readonly TileCleanupPass.CoastalCandidates? Coastal = target >= ChunkGenerator.RegionalCactusPalmCoralVersion
        ? new(settings.Width, settings.Height) : null;
    internal ulong[][]? LiquidRows = null;
    internal FinalPassIndex? Final;
    // 邻域密度只需要草药和染料类型。只追加候选，刷帧后的实际类型在查询时复核。
    internal ulong[]?[]? PlantRows = new ulong[settings.Width][];
    internal ulong[]?[]? HerbRows = new ulong[settings.Width][];
    internal readonly HashSet<ChunkCoord> Owners = new();
    internal readonly SortedDictionary<long, ulong[]?[]> Columns = new();

    internal const int JungleWallSurfaceDepth = 20;
    internal const int JungleGrassGroup = 1;
    internal const int MossGroup = 6;
    internal const int MudGroup = 7;
    private const int GroupCount = 8;

    private readonly int _stride = (settings.Height + 63) / 64;
    private readonly (ulong[]?[]? Groups, ulong[]? Kinds)[] _columns = new (ulong[]?[]?, ulong[]?)[settings.Width];
    private IReadOnlyList<bool>? _moss;
    private static readonly sbyte[] VineGroups = new sbyte[634];

    static LatePassIndex()
    {
        Array.Fill(VineGroups, (sbyte)-1);
        VineGroups[2] = VineGroups[192] = 0;
        VineGroups[60] = JungleGrassGroup;
        VineGroups[70] = 2;
        VineGroups[23] = 3;
        VineGroups[199] = 4;
        VineGroups[633] = 5;
    }

    internal void Observe(long globalX, int x, int y, in TileSnapshot tile)
    {
        int kind = -1;
        if (tile.HasTile)
        {
            int type = tile.TileType;
            if (type < VineGroups.Length) kind = VineGroups[type];
            if (kind < 0 && (_moss ??= settings.DecorationRules.Moss)[type]) kind = MossGroup;
        }
        bool mud = y < surface + JungleWallSurfaceDepth && tile.WallType is 2 or 59;
        ref (ulong[]?[]? Groups, ulong[]? Kinds) column = ref _columns[x];
        ulong[]?[]? groups = column.Groups;
        if (groups == null && (kind >= 0 || mud))
        {
            groups = new ulong[GroupCount][];
            Columns.Add(globalX, groups);
            column.Groups = groups;
        }
        if (groups == null) return;

        int word = y >> 6;
        ulong bit = 1UL << (y & 63);
        // 前七组互斥，泥墙可与任意一组共存。换组只撤销原来命中的那一位。
        bool hadKind = column.Kinds is { } kinds && (kinds[word] & bit) != 0;
        if (hadKind && (kind < 0 || groups[kind] is not { } current || (current[word] & bit) == 0))
        {
            for (int group = 0; group < MudGroup; group++)
            {
                if (groups[group] is not { } words || (words[word] & bit) == 0) continue;
                words[word] &= ~bit;
                break;
            }
            if (kind < 0) column.Kinds![word] &= ~bit;
            else (groups[kind] ??= new ulong[_stride])[word] |= bit;
        }
        else if (!hadKind && kind >= 0)
        {
            (column.Kinds ??= new ulong[_stride])[word] |= bit;
            (groups[kind] ??= new ulong[_stride])[word] |= bit;
        }
        bool hadMud = groups[MudGroup] is { } walls && (walls[word] & bit) != 0;
        if (hadMud != mud) (groups[MudGroup] ??= new ulong[_stride])[word] ^= bit;
    }

    // 每个阶段只复制命中的列位图，延迟来源不能持有会继续变动或被末层释放的索引。
    internal GrowthSnapshot FreezeGrowth(int mask)
    {
        GrowthSnapshot snapshot = new(settings.Width, settings.Height);
        foreach ((long globalX, ulong[]?[] groups) in Columns)
        {
            int x = ChunkGeometry.FloorMod(globalX, settings.Width);
            ulong[]?[]? saved = null;
            for (int bits = mask; bits != 0; bits &= bits - 1)
            {
                int group = BitOperations.TrailingZeroCount((uint)bits);
                if (groups[group] is not { } words) continue;
                (saved ??= new ulong[GroupCount][])[group] = (ulong[])words.Clone();
            }
            if (saved == null) continue;
            snapshot.Columns[x] = saved;
            if (mask == 1 << JungleGrassGroup && Final is { TracksActive: true })
                snapshot.Support.Add(x, Final.Column(FinalMask.Active, x).ToArray());
        }
        return snapshot;
    }

    internal sealed class GrowthSnapshot(int width, int height)
    {
        internal readonly ulong[]?[]?[] Columns = new ulong[width][][];
        internal readonly Dictionary<int, ulong[]> Support = new();

        // 按块裁剪已有的列位图。只查相交字，避免每个目标重复遍历整区的地表和洞壁。
        internal IEnumerable<(int X, ulong[]?[] Groups)> GrowthColumns((int Left, int Right) range, (int Top, int End, int Mask) rows)
        {
            int top = Math.Max(0, rows.Top), end = Math.Min(height, rows.End);
            if (top >= end) yield break;
            int first = top >> 6, last = (end - 1) >> 6;
            ulong startMask = ulong.MaxValue << (top & 63), endMask = ulong.MaxValue >> (-end & 63);
            for (int x = Math.Max(0, range.Left); x < Math.Min(range.Right, Columns.Length); x++)
            {
                if (Columns[x] is not { } groups) continue;
                bool found = false;
                for (int mask = rows.Mask; !found && mask != 0; mask &= mask - 1)
                {
                    if (groups[BitOperations.TrailingZeroCount((uint)mask)] is not { } words) continue;
                    ulong head = words[first] & startMask;
                    found = first == last ? (head & endMask) != 0 : head != 0 || (words[last] & endMask) != 0;
                    for (int word = first + 1; word < last && !found; word++) found = words[word] != 0;
                }
                if (found) yield return (x, groups);
            }
        }
    }

    internal static IEnumerable<int> Rows(ulong[]? words)
    {
        if (words != null)
            for (int i = 0; i < words.Length; i++)
                for (ulong bits = words[i]; bits != 0; bits &= bits - 1)
                    yield return i * 64 + BitOperations.TrailingZeroCount(bits);
    }
}
