using System;
using System.Collections.Generic;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 基于 tModLoader 世界数据（.twld）的 chunk 持久化后端。
/// chunk 数据统一保存在 `.twld` 中。
/// </summary>
public sealed class TwldChunkStore : IChunkStore
{
    private const string ChunksKey = "chunks";
    private readonly object _sync = new();
    private Dictionary<ChunkCoord, ChunkData> _chunks = new();
    private HashSet<ChunkCoord> _npcOwners = new();

    // 仅缓存存储版本独占的平面标签。全量保存按固定次序扫描，满额时不驱逐，避免循环淘汰。
    private const int ExportBudgetBytes = 32 * 1024 * 1024;
    private const int ExportEntryOverhead = 2048;
    private readonly Dictionary<ChunkCoord, (TagCompound Tag, int Bytes)> _exports = new();
    private int _exportBytes;

    // 只保留一个已替换的数组。锁外复制和存档快照持有旧块期间禁止回收。
    private TileSnapshot[]? _spareTiles;
    private int _activeReaders;

    public bool Exists(ChunkCoord coord)
    {
        lock (_sync)
        {
            return _chunks.ContainsKey(coord);
        }
    }

    // 只复制一个值。不能把存储持有的区块或其可变对象交给读取方。
    internal TileSnapshot? ReadTile(GlobalTilePosition position, ChunkGeometry geometry)
    {
        ChunkCoord coord = geometry.GetChunkCoord(position.X, position.Y);
        TileSnapshot? result = null;
        lock (_sync)
        {
            if (_chunks.TryGetValue(coord, out ChunkData? chunk) && chunk.Generated &&
                chunk.Width == geometry.Width && chunk.Height == geometry.Height)
                result = chunk[geometry.GetLocalX(position.X), geometry.GetLocalY(position.Y)];
        }
        return result;
    }

    // 窗口边界和入场判定只关心生成进度，不能为一次布尔查询复制整块图格。
    internal bool IsGenerated(ChunkCoord coord)
    {
        bool generated;
        lock (_sync)
        {
            generated = _chunks.TryGetValue(coord, out ChunkData? chunk) && chunk.Generated;
        }
        return generated;
    }

    internal readonly record struct TownNpcSnapshot(string Mod, string Name, int NetId, GlobalTilePosition Home,
        GlobalTilePosition Position, float OffsetX, float OffsetY, bool Homeless, string GivenName, int Variation);

    // 晶塔按区块查询，住房名册只遍历已知含 NPC 的区块。锁内不克隆图格、不调用模组代码。
    internal void CopyStoredTownNpcs(ChunkCoord? coord, List<TownNpcSnapshot> destination)
    {
        lock (_sync)
        {
            if (coord is ChunkCoord key)
            {
                if (_chunks.TryGetValue(key, out ChunkData? chunk) && chunk.Generated) CopyTownNpcs(chunk, destination);
            }
            else foreach (ChunkCoord owner in _npcOwners)
            {
                ChunkData chunk = _chunks[owner];
                if (chunk.Generated) CopyTownNpcs(chunk, destination);
            }
        }
    }

    private static void CopyTownNpcs(ChunkData chunk, List<TownNpcSnapshot> destination)
    {
        foreach (TagCompound tag in chunk.Npcs)
        {
            if (!tag.ContainsKey("homeGlobalX") || !tag.ContainsKey("homeTileY") ||
                !tag.ContainsKey("globalTileX") || !tag.ContainsKey("tileY")) continue;
            GlobalTilePosition position = new(tag.GetLong("globalTileX"), tag.GetInt("tileY"));
            GlobalTilePosition home = new(tag.GetLong("homeGlobalX"), tag.GetInt("homeTileY"));
            int netId = tag.ContainsKey("netID") ? tag.GetInt("netID") : 0;
            destination.Add(new TownNpcSnapshot(tag.GetString("mod"), tag.GetString("name"), netId,
                home, position, tag.GetFloat("offsetX"), tag.GetFloat("offsetY"), tag.GetBool("homeless"),
                tag.GetString("displayName"), tag.GetInt("npcTownVariationIndex")));
        }
    }

    public ChunkData? Load(ChunkCoord coord)
    {
        ChunkData? source;
        TileSnapshot[]? spare = null;
        lock (_sync)
        {
            if (_chunks.TryGetValue(coord, out source))
            {
                _activeReaders++;
                spare = _spareTiles;
                _spareTiles = null;
            }
        }

        ChunkData? copy = null;
        if (source != null)
        {
            try
            {
                copy = new ChunkData(source, spare);
            }
            finally
            {
                lock (_sync) _activeReaders--;
            }
        }
        return copy;
    }

    public void Save(ChunkData chunk)
    {
        SaveOwnedChunk(chunk.CloneClean());
        chunk.Dirty = false;
    }

    // 提交后，调用方移交区块所有权。后续写入必须从 Load 取得独立副本。
    internal void SaveOwnedChunk(ChunkData chunk)
    {
        chunk.Dirty = false;
        lock (_sync)
        {
            if (_activeReaders == 0 && _spareTiles == null &&
                _chunks.TryGetValue(chunk.Coord, out ChunkData? previous) && !ReferenceEquals(previous, chunk) && !previous.HasStoragePalette)
            {
                _spareTiles = previous.GenerationTiles;
            }
            if (_exports.Remove(chunk.Coord, out (TagCompound Tag, int Bytes) cached))
                _exportBytes -= cached.Bytes;
            _chunks[chunk.Coord] = chunk;
            if (chunk.Npcs.Count == 0) _npcOwners.Remove(chunk.Coord);
            else _npcOwners.Add(chunk.Coord);
        }
    }

    public void Remove(IReadOnlySet<ChunkCoord> coords)
    {
        lock (_sync)
        {
            foreach (ChunkCoord coord in coords)
            {
                if (_exports.Remove(coord, out (TagCompound Tag, int Bytes) cached))
                    _exportBytes -= cached.Bytes;
                _chunks.Remove(coord);
                _npcOwners.Remove(coord);
            }
        }
    }

    public int LoadWorldData(TagCompound tag, out bool chunksContainerCorrupted)
    {
        Dictionary<ChunkCoord, ChunkData> loaded = new();
        HashSet<ChunkCoord> owners = new();
        ChunkData.StoragePalette? palette = null;
        chunksContainerCorrupted = false;
        IList<TagCompound> chunkTags = Array.Empty<TagCompound>();
        if (tag.ContainsKey(ChunksKey))
        {
            try
            {
                chunkTags = tag.GetList<TagCompound>(ChunksKey);
            }
            catch (Exception)
            {
                chunksContainerCorrupted = true;
            }
        }

        int skippedChunkCount = 0;
        foreach (TagCompound chunkTag in chunkTags)
        {
            try
            {
                ChunkData chunk = ChunkSerializer.LoadTag(chunkTag);
                chunk.Dirty = false;
                loaded[chunk.Coord] = (palette ??= new()).Compact(chunk);
                if (chunk.Npcs.Count != 0) owners.Add(chunk.Coord);
                else owners.Remove(chunk.Coord);
            }
            catch (Exception)
            {
                skippedChunkCount++;
            }
        }

        lock (_sync)
        {
            _exports.Clear();
            _exportBytes = 0;
            _chunks = loaded;
            _npcOwners = owners;
            _spareTiles = null;
        }
        return skippedChunkCount;
    }

    public void SaveWorldData(TagCompound tag)
    {
        SaveWorldData(tag, excludedCoords: null);
    }

    public void SaveWorldData(TagCompound tag, IReadOnlySet<ChunkCoord>? excludedCoords,
        IReadOnlyList<ChunkData>? completedChunks = null)
    {
        // 在存储快照中合并尚未提交的预取结果，以存储中的快照为准。
        List<ChunkData> snapshot;
        int storedCount;
        lock (_sync)
        {
            storedCount = _chunks.Count;
            snapshot = new List<ChunkData>(_chunks.Values);
            if (completedChunks != null)
            {
                foreach (ChunkData chunk in completedChunks)
                {
                    if (chunk.Generated && !_chunks.ContainsKey(chunk.Coord))
                        snapshot.Add(chunk);
                }
            }
            _activeReaders++;
        }

        try
        {
            List<TagCompound> chunks = new(snapshot.Count);
            ChunkData.StoragePalette? palette = null;
            for (int i = 0; i < snapshot.Count; i++)
            {
                ChunkData chunk = snapshot[i];
                snapshot[i] = null!;
                if (excludedCoords?.Contains(chunk.Coord) == true)
                {
                    continue;
                }

                if (i >= storedCount)
                {
                    chunks.Add(ChunkSerializer.SaveTag(chunk));
                    continue;
                }
                chunks.Add(ExportStoredChunk(chunk, ref palette));
            }

            if (chunks.Count != 0)
            {
                tag[ChunksKey] = chunks;
            }
        }
        finally
        {
            lock (_sync) _activeReaders--;
        }
    }

    private TagCompound ExportStoredChunk(ChunkData chunk, ref ChunkData.StoragePalette? palette)
    {
        TagCompound? cached = null;
        int remaining;
        lock (_sync)
        {
            remaining = ExportBudgetBytes - _exportBytes;
            if (_exports.TryGetValue(chunk.Coord, out (TagCompound Tag, int Bytes) entry) &&
                _chunks.TryGetValue(chunk.Coord, out ChunkData? current) && ReferenceEquals(chunk, current))
                cached = entry.Tag;
        }

        // TagCompound 和数组可被保存调用方修改，缓存和每次输出不能共享可写对象。
        TagCompound encoded = cached == null ? ChunkSerializer.SaveTag(chunk) : (TagCompound)cached.Clone();
        if (cached == null)
        {
            ChunkData compact = chunk.StorageEncodingChecked ? chunk : (palette ??= new()).Compact(chunk);
            int bytes = remaining >= ExportEntryOverhead ? EstimateExportBytes(encoded, chunk) : int.MaxValue;
            TagCompound? copy = bytes <= remaining ? (TagCompound)encoded.Clone() : null;
            lock (_sync)
            {
                bool matches = _chunks.TryGetValue(chunk.Coord, out ChunkData? current) && ReferenceEquals(current, chunk);
                if (matches && !ReferenceEquals(compact, chunk)) _chunks[chunk.Coord] = compact;
                if (matches && copy != null && bytes <= ExportBudgetBytes - _exportBytes && !_exports.ContainsKey(chunk.Coord))
                {
                    _exports.Add(chunk.Coord, (copy, bytes));
                    _exportBytes += bytes;
                }
            }
        }
        return encoded;
    }

    private static int EstimateExportBytes(TagCompound tag, ChunkData chunk)
    {
        // Load 的副本可能共享嵌套模组标签；即使外层版本没变也必须重新读取这些载荷。
        long bytes = ExportEntryOverhead;
        if (chunk.TileEntities.Count != 0 || chunk.ModTiles.Count != 0 || chunk.ModContainers.Count != 0)
            bytes = int.MaxValue;
        foreach (KeyValuePair<string, object> pair in tag)
        {
            if (pair.Value is byte[] data) bytes += data.Length;
            else if (pair.Value is int[] plane) bytes += plane.LongLength * sizeof(int);
            else if (pair.Value is not (byte or short or int or long)) bytes = int.MaxValue;
            if (bytes > ExportBudgetBytes) break;
        }
        return (int)Math.Min(bytes, int.MaxValue);
    }
}
