using System;
using System.Runtime.CompilerServices;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

// 已发布的地牢改动包含挖开的空格。只索引改过的列，不读取图格前态或结构外接矩形。
internal sealed class DungeonFootprint
{
    private static readonly ConditionalWeakTable<PassLayer, DungeonFootprint> Cache = new();
    private readonly ulong[]?[] _columns;

    private DungeonFootprint(PassLayer dungeon)
    {
        ChunkGeometry geometry = dungeon.Geometry;
        int words = (dungeon.Region.Settings.Height + 63) >> 6;
        _columns = new ulong[]?[dungeon.Region.Settings.Width];
        foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] edits) in dungeon.Changes)
        {
            int left = checked((int)geometry.GetChunkStartX(owner));
            int top = geometry.GetChunkStartY(owner);
            foreach (ref readonly (int Index, TileSnapshot Tile) edit in edits.AsSpan())
            {
                int dx = edit.Index / geometry.Height;
                int y = top + edit.Index - dx * geometry.Height;
                ulong[] rows = _columns[left + dx] ??= new ulong[words];
                rows[y >> 6] |= 1UL << (y & 63);
            }
        }
    }

    internal static DungeonFootprint? For(RegionalTerrain region) => Cache.GetValue(region.RequireLayer(ChunkGenerator.RegionalDungeonVersion), static dungeon => new DungeonFootprint(dungeon));

    internal ReadOnlySpan<ulong> this[int x] => _columns[x];

    internal bool this[int x, int y]
    {
        get
        {
            ulong[]? rows = _columns[x];
            return rows != null && (rows[y >> 6] & (1UL << (y & 63))) != 0;
        }
    }
}
