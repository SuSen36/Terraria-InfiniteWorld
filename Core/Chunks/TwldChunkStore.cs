using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 基于tModLoader世界数据（.twld）的chunk持久化后端。
/// chunk数据统一保存在 `.twld` 中。
/// </summary>
public sealed class TwldChunkStore : IChunkStore
{
    private const string ChunksKey = "chunks";
    // 整个世界只有一笔图格缓存额度，不为每个区块或每次保存预分配。
    private const int MaxPlaneCacheBytes = 80 * 1024 * 1024;
    private int _cachedPlaneBytes;
    private readonly object _sync = new();
    private Dictionary<ChunkCoord, ChunkData> _chunks = new();
    private HashSet<ChunkCoord> _npcOwners = new();
    private HashSet<long> _columnStarts = new();

    // 只保留一组工作内存。旧块还被锁外读取或导出时，不能回收其图格数组。
    private TileSnapshot[]? _spareTiles;
    private ChunkData.StoragePalette? _sparePalette;
    private int _activeReaders;

    // 只索引首行。离窗存档与活动投影可能重叠，抽中后再核对其余行，不把预取中的半列当作目的地。
    internal List<long> GetGeneratedColumnCandidates(ActiveWindow window)
    {
        List<long> columns;
        lock (_sync)
        {
            columns = new List<long>(_columnStarts.Count + window.Columns.Length);
            columns.AddRange(_columnStarts);
            foreach (long? column in window.Columns)
                if (column is long active && !_columnStarts.Contains(active)) columns.Add(active);
        }
        return columns;
    }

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

    // 晶塔按区块查询，住房名册只遍历已知含NPC的区块。锁内不克隆图格、不调用模组代码。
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
        SaveOwnedChunk(chunk, transferOwnership: false);
        chunk.Dirty = false;
    }

    // 移交后只能通过Load取得独立副本。公共Save保留调用方所有权，直接编码而不借走其数组。
    internal void SaveOwnedChunk(ChunkData chunk, bool transferOwnership = true)
    {
        if (transferOwnership) chunk.Dirty = false;
        // 锁外编码，锁内一次发布。并发提交不能共用调色板的探测表。
        ChunkData.StoragePalette palette = Interlocked.Exchange(ref _sparePalette, null) ?? new();
        ChunkData stored = palette.Compact(chunk, transferOwnership);
        Interlocked.CompareExchange(ref _sparePalette, palette, null);
        lock (_sync)
        {
            _chunks.TryGetValue(chunk.Coord, out ChunkData? previous);
            if (previous?.StoredTilePlanes != null)
            {
                stored.InheritTilePlanes(previous);
                _cachedPlaneBytes += stored.StoredPlaneBytes - previous.StoredPlaneBytes;
            }
            if (transferOwnership && _spareTiles == null && stored.HasStoragePalette && !chunk.HasStoragePalette)
            {
                _spareTiles = chunk.GenerationTiles;
            }
            else if (_activeReaders == 0 && _spareTiles == null &&
                previous != null && !ReferenceEquals(previous, chunk) && !previous.HasStoragePalette)
            {
                _spareTiles = previous.GenerationTiles;
            }
            _chunks[chunk.Coord] = stored;
            if (chunk.Coord.Y == 0)
            {
                if (chunk.Generated) _columnStarts.Add(chunk.Coord.X);
                else _columnStarts.Remove(chunk.Coord.X);
            }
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
                if (_chunks.Remove(coord, out ChunkData? removed)) _cachedPlaneBytes -= removed.StoredPlaneBytes;
                if (coord.Y == 0) _columnStarts.Remove(coord.X);
                _npcOwners.Remove(coord);
            }
        }
    }

    public int LoadWorldData(TagCompound tag, out bool chunksContainerCorrupted)
    {
        Dictionary<ChunkCoord, ChunkData> loaded = new();
        HashSet<ChunkCoord> owners = new();
        HashSet<long> starts = new();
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
                if (chunk.Coord.Y == 0)
                {
                    if (chunk.Generated) starts.Add(chunk.Coord.X);
                    else starts.Remove(chunk.Coord.X);
                }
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
            _chunks = loaded;
            _cachedPlaneBytes = 0;
            _columnStarts = starts;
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
        ExportWorldData(tag, excludedCoords, completedChunks);
    }

    internal string ExportWorldData(TagCompound tag, IReadOnlySet<ChunkCoord>? excludedCoords,
        IReadOnlyList<ChunkData>? completedChunks)
    {
        // 在存储快照中合并尚未提交的预取结果，以存储中的快照为准。
        List<ChunkData> snapshot;
        lock (_sync)
        {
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
            long start = Stopwatch.GetTimestamp();
            ChunkSerializer.ExportBatch batch = new();
            int budget = 0;
            List<TagCompound> chunks = new(snapshot.Count);
            for (int i = 0; i < snapshot.Count; i++)
            {
                ChunkData chunk = snapshot[i];
                snapshot[i] = null!;
                budget = Math.Min(MaxPlaneCacheBytes, budget + chunk.TilePlaneBudget);
                if (excludedCoords?.Contains(chunk.Coord) == true)
                {
                    continue;
                }

                chunks.Add(ChunkSerializer.SaveTag(chunk, batch));
            }

            if (chunks.Count != 0)
            {
                tag[ChunksKey] = chunks;
            }
            long encoded = Stopwatch.GetTimestamp();
            AdmitTilePlanes(batch, budget);
            long finished = Stopwatch.GetTimestamp();
            double ms = 1000d / Stopwatch.Frequency;
            long other = encoded - start - batch.TileTicks - batch.ChecksumTicks;
            return $"planes={batch.TileTicks * ms:F1} checksum={batch.ChecksumTicks * ms:F1} " +
                $"otherTags={other * ms:F1} cache={(finished - encoded) * ms:F1} ms hits={batch.Hits}/{chunks.Count} " +
                $"cacheBytes={Volatile.Read(ref _cachedPlaneBytes)} admissionBudget={budget}";
        }
        finally
        {
            lock (_sync) _activeReaders--;
        }
    }

    private void AdmitTilePlanes(ChunkSerializer.ExportBatch batch, int budget)
    {
        // 每次命中省去相同大小区块的逐格扫描，优先保留占用较小的平面。输出顺序不变。
        batch.Candidates.Sort(static (a, b) => a.Bytes.CompareTo(b.Bytes));
        foreach (ChunkSerializer.PlaneCandidate candidate in batch.Candidates)
        {
            ChunkData chunk = candidate.Chunk;
            int available = budget - Volatile.Read(ref _cachedPlaneBytes) + Volatile.Read(ref chunk.StoredPlaneBytes);
            if (candidate.Previous == null && candidate.Bytes > available) continue;
            TagCompound? cache = candidate.Bytes <= available ? ChunkSerializer.CopyTilePlanes(candidate.Encoded, batch.BatchingKey) : null;
            lock (_sync)
            {
                // 锁外导出期间可能有替换、移除、重载或另一次保存。不能给旧版本记账。
                if (!_chunks.TryGetValue(chunk.Coord, out ChunkData? current) || !ReferenceEquals(current, chunk) ||
                    !ReferenceEquals(chunk.StoredTilePlanes, candidate.Previous)) continue;
                int remaining = _cachedPlaneBytes - chunk.StoredPlaneBytes;
                // 规则已变且新平面放不下时，退还失效缓存的额度。
                if (candidate.Bytes > budget - remaining) cache = null;
                chunk.StoredPlaneBytes = cache == null ? 0 : candidate.Bytes;
                _cachedPlaneBytes = remaining + chunk.StoredPlaneBytes;
                Volatile.Write(ref chunk.StoredTilePlanes, cache);
            }
        }
    }
}
