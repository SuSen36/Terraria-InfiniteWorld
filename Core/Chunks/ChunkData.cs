using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using BiomeType = TerrariaInfiniteWorld.Core.Biomes.BiomeType;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// Chunk生成阶段。粗粒度检查点。
/// 仅用于可恢复的生成进度跟踪，不改变Pass执行顺序。
/// </summary>
public enum ChunkGenerationStage
{
	Uninitialized = 0,
	Foundation = 1,
	TerrainShape = 2,
	BiomeMaterial = 3,
	CaveAndCarving = 4,
	StructureAndMacro = 5,
	ResourceAndObject = 6,
	LiquidAndPhysics = 7,
	SurfaceDecoration = 8,
	CleanupAndFraming = 9,
	WorldInitialization = 10,
	Complete = 11
}

/// <summary>
/// 用于结构起源/引用分离模型。
/// </summary>
public enum StructureType
{
    None = 0,
    Dungeon = 1,
    JungleTemple = 2,
    FloatingIsland = 3,
    Pyramid = 4,
    LivingTree = 5,
    Ruins = 6,
    Hive = 7,
	CaveHouse = 8,
	MahoganyTree = 9,
    Shimmer = 10,
    MarbleCave = 11,
    GraniteCave = 12,
    Custom = 255
}

/// <summary>
/// 结构起源。以某个Chunk为起源的结构实例。
/// 结构起源实例，存放在起源Chunk中。
/// 结构的事实（类型、位置、参数、随机种子）由起源Chunk唯一决定。
/// </summary>
public sealed class StructureOrigin
{
    public StructureType Type { get; }
    public long OriginX { get; }
    public int OriginY { get; }
    public int Width { get; }
    public int Height { get; }
    public int SeedHash { get; }
    public bool IsSkyLake { get; }
    public int IslandStyle { get; }
    internal int IslandOrder => (SeedHash >> 4) & 31;

    public StructureOrigin(StructureType type, long originX, int originY, int width, int height, int seedHash,
        bool isSkyLake = false, int islandStyle = 0)
    {
        Type = type;
        OriginX = originX;
        OriginY = originY;
        Width = width;
        Height = height;
        SeedHash = seedHash;
        IsSkyLake = isSkyLake;
        IslandStyle = islandStyle;
    }

    /// <summary>结构的全局X范围（含左，不含右）。</summary>
    public long GlobalXStart => OriginX - Width / 2;
    public long GlobalXEnd => OriginX + Width / 2;

    /// <summary>判断结构是否与给定chunk的X范围相交。</summary>
    public bool IntersectsX(long chunkStartX, int chunkWidth)
    {
        return GlobalXStart < chunkStartX + chunkWidth && GlobalXEnd > chunkStartX;
    }
}

/// <summary>
/// 结构引用。某个Chunk被哪些起源Chunk的结构覆盖。
/// 结构引用，存放在受影响的Chunk中。
/// </summary>
public sealed class StructureReference
{
    public StructureType Type { get; }
    public long OriginChunkX { get; }
    public long OriginX { get; }

    public StructureReference(StructureType type, long originChunkX, long originX)
    {
        Type = type;
        OriginChunkX = originChunkX;
        OriginX = originX;
    }
}

/// <summary>
/// 单个chunk的内存数据模型。
/// 每个chunk由一个200×150的图格快照数组和多组原版持久化对象组成。
/// </summary>
public sealed class ChunkData
{
    // 常规图格按y * Width + x平铺。存储快照可用同序索引引用本块调色板。
    private TileSnapshot[] _tiles;
    private ushort[]? _storageIndices;
    private byte[]? _narrowIndices;
    // Load副本只借用不可变平面做比对，不引用旧块的实体与导出缓存；发布时断开来源。
    private readonly record struct PaletteView(TileSnapshot[] Entries, ushort[]? Wide, byte[]? Narrow, int Appended);
    private PaletteView _paletteSource;
    private int _appendedEntries;
    private BiomeType[,]? _biomeMap;
    private byte[]? _storedBiomes;
    // 缓存只属于存储版本。群系与索引节省的字节计入世界共享额度。
    internal TagCompound? StoredTilePlanes;
    internal int StoredPlaneBytes;
    internal int TilePlaneBudget => _storedBiomes == null ? 0 :
        Width * Height * sizeof(int) - _storedBiomes.Length + (_narrowIndices == null ? 0 : Width * Height * sizeof(ushort) - _narrowIndices.Length);
    internal bool HasStoragePalette => _storageIndices != null || _narrowIndices != null;

    // 仅在存储锁内对当前版本移交缓存。局部改格也可能共用调色板，必须同时比较索引。
    internal void InheritTilePlanes(ChunkData previous)
    {
        if (HasStoragePalette && ModTiles.Count == 0 && previous.ModTiles.Count == 0 &&
            ReferenceEquals(_tiles, previous._tiles) && ReferenceEquals(_storageIndices, previous._storageIndices) &&
            ReferenceEquals(_narrowIndices, previous._narrowIndices) && TilePlaneBudget > 0)
        {
            StoredPlaneBytes = previous.StoredPlaneBytes;
            StoredTilePlanes = previous.StoredTilePlanes;
        }
    }

    // 每批快照复用一张小表。只压缩存储私有的图格，按位比较也保留不写入存档的运行时标志。
    internal sealed class StoragePalette
    {
        private const int SlotBits = 13;
        private const int Capacity = 1 << (SlotBits - 1);
        private const int Mask = (1 << SlotBits) - 1;
        private const int MaxProbes = 32;
        private const int MaxEdits = 32;
        private const ulong FibonacciMultiplier = 11400714819323198485UL;
        private readonly ushort[] _slots = new ushort[Mask + 1];
        private readonly Vector256<byte>[] _entries = new Vector256<byte>[Capacity + 1];

        private ushort[] _indices = [];

        public ChunkData Compact(ChunkData source, bool transferOwnership = true)
        {
            ChunkData result = transferOwnership ? (ChunkData)source.MemberwiseClone() : new ChunkData(source);
            result.StoredTilePlanes = null;
            result.StoredPlaneBytes = 0;
            result._paletteSource = default;
            // 仅存储独占的版本使用字节群系图。运行时有超出存档位宽的值时保留原数组。
            if (source._biomeMap is BiomeType[,] map)
            {
                ReadOnlySpan<BiomeType> cells = MemoryMarshal.CreateReadOnlySpan(ref map[0, 0], map.Length);
                ReadOnlySpan<int> ids = MemoryMarshal.Cast<BiomeType, int>(cells);
                bool uniform = (uint)ids[0] <= byte.MaxValue && !ids.ContainsAnyExcept(ids[0]);
                if (uniform || !ids.ContainsAnyExceptInRange(0, (int)byte.MaxValue))
                {
                    result._storedBiomes = uniform ? [(byte)ids[0]] : WriteBiomeMap(map);
                    result._biomeMap = null;
                }
            }
            if (!source.HasStoragePalette && Unsafe.SizeOf<TileSnapshot>() == Vector256<byte>.Count && source._tiles.Length > Capacity)
            {
                ReadOnlySpan<Vector256<byte>> values = MemoryMarshal.Cast<TileSnapshot, Vector256<byte>>(source._tiles);
                // Capture会重写全部格，Dirty也包括实体变化。只能逐位核实，不能靠脏标或存档字段推断。
                if (source._paletteSource.Entries == null || !TryReuse(source, result))
                {
                    if (_indices.Length < values.Length) _indices = new ushort[values.Length];
                    Span<ushort> indices = _indices.AsSpan(0, values.Length);
                    int count = Encode(values, indices);
                    if (count <= Capacity)
                    {
                        // 索引0保留给空槽。单值区块只保留调色板，不分配逐格索引。
                        if (count <= byte.MaxValue) result._narrowIndices = Narrow(indices, count);
                        else result._storageIndices = indices.ToArray();
                        result._tiles = new TileSnapshot[count + 1];
                        _entries.AsSpan(0, count + 1).CopyTo(MemoryMarshal.Cast<TileSnapshot, Vector256<byte>>(result._tiles.AsSpan()));
                    }
                }
            }
            // 非移交路径直接从源编码，只为无法压紧的平面分配完整副本。
            if (!transferOwnership)
            {
                if (!result.HasStoragePalette) result._tiles = source.CopyTiles(null);
                if (result._storedBiomes == null) result._biomeMap = source.CopyBiomes();
            }
            return result;
        }

        // 只改少量格时复制索引，不再为三万格逐一查哈希表。限制历次追加总数，避免失效条目积累。
        private bool TryReuse(ChunkData source, ChunkData result)
        {
            PaletteView previous = source._paletteSource;
            ReadOnlySpan<Vector256<byte>> entries = MemoryMarshal.Cast<TileSnapshot, Vector256<byte>>(previous.Entries);
            ReadOnlySpan<Vector256<byte>> values = MemoryMarshal.Cast<TileSnapshot, Vector256<byte>>(source._tiles);
            Span<int> edits = stackalloc int[MaxEdits];
            int changed = 0;
            int i = 0;
            while (i < values.Length)
            {
                if (previous.Wide is ushort[] wide)
                    while (i < values.Length && values[i] == entries[wide[i]]) i++;
                else if (previous.Narrow is { Length: > 0 } narrow)
                    while (i < values.Length && values[i] == entries[narrow[i]]) i++;
                else
                    while (i < values.Length && values[i] == entries[1]) i++;
                if (i == values.Length || changed == MaxEdits) break;
                edits[changed++] = i++;
            }

            bool reuse = i == values.Length;
            int count = entries.Length;
            if (reuse && changed != 0) entries.CopyTo(_entries);
            Span<ushort> replacements = stackalloc ushort[MaxEdits];
            int limit = Math.Min(previous.Wide == null ? byte.MaxValue : Capacity,
                entries.Length - 1 + MaxEdits - previous.Appended);
            for (int n = 0; reuse && n < changed; n++)
            {
                Vector256<byte> value = values[edits[n]];
                int index = 1;
                while (index < count && _entries[index] != value) index++;
                if (index == count)
                {
                    reuse = count <= limit;
                    if (!reuse) break;
                    _entries[count++] = value;
                }
                replacements[n] = (ushort)index;
            }
            if (reuse)
            {
                result._tiles = previous.Entries;
                result._appendedEntries = previous.Appended + count - entries.Length;
                if (count > entries.Length)
                {
                    result._tiles = new TileSnapshot[count];
                    _entries.AsSpan(0, count).CopyTo(MemoryMarshal.Cast<TileSnapshot, Vector256<byte>>(result._tiles));
                }
                result._storageIndices = previous.Wide;
                result._narrowIndices = previous.Narrow;
                if (changed != 0) result.PatchIndices(edits[..changed], replacements);
            }
            return reuse;
        }

        private static byte[] Narrow(ReadOnlySpan<ushort> indices, int count)
        {
            byte[] packed = [];
            if (count > 1)
            {
                packed = new byte[indices.Length];
                int i = 0;
                for (; i <= indices.Length - Vector256<byte>.Count; i += Vector256<byte>.Count)
                {
                    Vector256<ushort> low = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(indices[i..]));
                    Vector256<ushort> high = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(indices[(i + Vector256<ushort>.Count)..]));
                    Vector256.Narrow(low, high).CopyTo(packed.AsSpan(i));
                }
                for (; i < indices.Length; i++) packed[i] = (byte)indices[i];
            }
            return packed;
        }

        // 哈希只决定探测起点。高熵或碰撞过多时保留原数组，本次写入版本不再重试。
        private int Encode(ReadOnlySpan<Vector256<byte>> values, Span<ushort> indices)
        {
            Array.Clear(_slots);
            ushort count = 0;
            ushort index = 0;
            Vector256<byte> previous = ~values[0];
            for (int i = 0; i < values.Length; i++)
            {
                Vector256<byte> value = values[i];
                if (value == previous)
                {
                    indices[i] = index;
                    continue;
                }
                previous = value;
                Vector256<ulong> words = value.AsUInt64();
                ulong hash = unchecked((words[0] ^ words[1] * 31 ^ words[2] * 131 ^ words[3] * 521) * FibonacciMultiplier);
                int slot = (int)(hash >> (64 - SlotBits));
                index = _slots[slot];
                int probes = 0;
                while (index != 0 && _entries[index] != value && probes < MaxProbes)
                {
                    slot = (slot + 1) & Mask;
                    index = _slots[slot];
                    probes++;
                }
                if (probes == MaxProbes || index == 0 && count == Capacity)
                {
                    count = Capacity + 1;
                    break;
                }
                if (index == 0)
                {
                    index = ++count;
                    _slots[slot] = index;
                    _entries[index] = value;
                }
                indices[i] = index;
            }
            return count;
        }
    }

    public ChunkData(ChunkCoord coord, int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        Coord = coord;
        Width = width;
        Height = height;
        _tiles = new TileSnapshot[checked(width * height)];
        HeightTopNonAir = new int[width];
        HeightTopSolid = new int[width];
        _biomeMap = new BiomeType[width, height];
        Array.Fill(HeightTopNonAir, -1);
        Array.Fill(HeightTopSolid, -1);
    }

    /// <summary>chunk在全局坐标系中的坐标 (X为long，Y为int)。</summary>
    public ChunkCoord Coord { get; }

    /// <summary>chunk宽度（图格数），默认200，与Terraria网络section对齐。</summary>
    public int Width { get; }

    /// <summary>chunk高度（图格数），默认150。</summary>
    public int Height { get; }

    /// <summary>标记该chunk是否已被生成器填充。</summary>
    public bool Generated { get; set; }

    /// <summary>标记该chunk是否有未保存的修改。</summary>
    public bool Dirty { get; set; }

    /// <summary>当前生成进度阶段。对应ChunkGenerationStage枚举的粗粒度检查点。</summary>
    public ChunkGenerationStage GenerationStage { get; set; } = ChunkGenerationStage.Uninitialized;

    /// <summary>生成该Chunk使用的生成器版本号。用于检测算法变更后是否需要重生。</summary>
    public int GeneratorVersion { get; set; } = 0;

    /// <summary>
    /// 每列最顶部非空气块的全局Y坐标（World Surface高度图）。
    /// 长度 = Width，值为 -1表示整列都是空气。
    /// 由生成管线在阶段边界刷新。
    /// </summary>
    public int[] HeightTopNonAir { get; private set; }

    /// <summary>
    /// 每列最顶部实心块的全局Y坐标（Motion Blocking高度图）。
    /// 长度 = Width，值为 -1表示整列都没有实心块。
    /// 由生成管线在阶段边界刷新。
    /// </summary>
    public int[] HeightTopSolid { get; private set; }

    /// <summary>
    /// 每个tile位置的群系类型标记。索引: [x, y]，x∈[0,Width), y∈[0,Height)。
    /// 由群系填充Pass在生成早期写入，后续所有Pass统一消费。
    /// </summary>
    public BiomeType[,] BiomeMap => _biomeMap ??= CopyBiomes();

    private static byte[] WriteBiomeMap(BiomeType[,] map)
    {
        int width = map.GetLength(0);
        int height = map.GetLength(1);
        byte[] buffer = new byte[width * height];
        ReadOnlySpan<BiomeType> cells = MemoryMarshal.CreateReadOnlySpan(ref map[0, 0], map.Length);
        for (int x = 0; x < width; x++)
        {
            ReadOnlySpan<BiomeType> column = cells.Slice(x * height, height);
            for (int y = 0; y < column.Length; y++)
            {
                buffer[y * width + x] = (byte)column[y];
            }
        }
        return buffer;
    }

    internal static void ReadBiomeMap(byte[] data, BiomeType[,] map)
    {
        int width = map.GetLength(0);
        int height = map.GetLength(1);
        if (data.Length != width * height)
        {
            throw new InvalidDataException($"Biome map size mismatch: expected {width * height}, got {data.Length}");
        }
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                map[x, y] = (BiomeType)data[y * width + x];
            }
        }
    }

    private BiomeType[,] CopyBiomes()
    {
        BiomeType[,] copy;
        if (_biomeMap != null) copy = (BiomeType[,])_biomeMap.Clone();
        else
        {
            copy = new BiomeType[Width, Height];
            if (_storedBiomes!.Length == 1)
                MemoryMarshal.CreateSpan(ref copy[0, 0], copy.Length).Fill((BiomeType)_storedBiomes[0]);
            else ReadBiomeMap(_storedBiomes, copy);
        }
        return copy;
    }

    internal byte[] ExportBiomes()
    {
        byte[] data;
        if (_biomeMap != null) data = WriteBiomeMap(_biomeMap);
        else if (_storedBiomes!.Length == 1)
        {
            data = new byte[Width * Height];
            Array.Fill(data, _storedBiomes[0]);
        }
        else data = (byte[])_storedBiomes.Clone();
        return data;
    }

    /// <summary>通过局部坐标 (x, y) 访问图格快照；setter会自动标记Dirty。</summary>
    public TileSnapshot this[int x, int y]
    {
        get
        {
            int index = GetIndex(x, y);
            if (_narrowIndices != null) index = _narrowIndices.Length == 0 ? 1 : _narrowIndices[index];
            else if (_storageIndices != null) index = _storageIndices[index];
            return _tiles[index];
        }
        set
        {
            GenerationTiles[GetIndex(x, y)] = value;
            Dirty = true;
        }
    }

    /// <summary>只读视图：所有图格快照的平铺数组。</summary>
    public IReadOnlyList<TileSnapshot> Tiles => GenerationTiles;
    internal TileSnapshot[] GenerationTiles
    {
        get
        {
            if (HasStoragePalette)
            {
                _tiles = CopyTiles(null);
                _storageIndices = null;
                _narrowIndices = null;
            }
            return _tiles;
        }
    }

    /// <summary>该chunk范围内的箱子。</summary>
    public List<StoredChest> Chests { get; } = new();

    /// <summary>该chunk范围内的告示牌。</summary>
    public List<StoredSign> Signs { get; } = new();

    /// <summary>该chunk范围内的图格实体（如传感器、训练假人等）。</summary>
    public List<StoredTileData> TileEntities { get; } = new();

    /// <summary>该chunk范围内的加权压力板。</summary>
    public List<GlobalTilePosition> PressurePlates { get; } = new();

    /// <summary>该chunk范围内保存的NPC（城镇NPC等）。</summary>
    public List<TagCompound> Npcs { get; } = new();

    /// <summary>该chunk范围内模组图格/墙的身份数据。</summary>
    public List<StoredTileData> ModTiles { get; } = new();

    /// <summary>该chunk范围内tModLoader容器扩展数据（人体模型装备等）。</summary>
    public List<StoredTileData> ModContainers { get; } = new();

    /// <summary>该chunk范围内的液体更新队列。</summary>
    public List<StoredLiquid> Liquids { get; } = new();

    /// <summary>该chunk范围内的液体缓冲区条目。</summary>
    public List<StoredLiquidBuffer> LiquidBuffers { get; } = new();

    /// <summary>
    /// 结构的事实（类型、位置、参数）由起源Chunk唯一决定。
    /// </summary>
    public List<StructureOrigin> StructureOrigins { get; } = new();

    /// <summary>
    /// 影响本Chunk的结构引用列表。
    /// 每个引用指向一个起源Chunk中的结构实例。
    /// </summary>
    public List<StructureReference> StructureReferences { get; } = new();

    /// <summary>设置图格快照但不标记Dirty，用于批量加载/生成。</summary>
    public void SetTileWithoutDirty(int x, int y, TileSnapshot value)
    {
        GenerationTiles[GetIndex(x, y)] = value;
    }

    /// <summary>
    /// 从tile数据重新计算所有列的高度图。
    /// 调用方负责在合适的阶段边界（如地形生成后、洞穴生成后）调用。
    /// </summary>
    public void RefreshHeightmap(int chunkStartY)
    {
        for (int x = 0; x < Width; x++)
        {
            int topNonAir = -1;
            int topSolid = -1;

            for (int y = 0; y < Height; y++)
            {
                TileSnapshot tile = this[x, y];
                if (!tile.IsAir)
                {
                    topNonAir = y;
                    if (tile.HasTile)
                    {
                        topSolid = y;
                    }
                    break;
                }
            }

            HeightTopNonAir[x] = topNonAir >= 0 ? chunkStartY + topNonAir : -1;
            HeightTopSolid[x] = topSolid >= 0 ? chunkStartY + topSolid : -1;
        }
    }

    /// <summary>
    /// 创建一份Dirty=false的浅拷贝。
    /// 图格数组按值复制，持久化对象列表做浅拷贝；副本与原对象共享这些对象，
    /// 修改其中一方会影响另一方。
    /// </summary>
    public ChunkData CloneClean() => new(this, null);

    private void PatchIndices(ReadOnlySpan<int> edits, ReadOnlySpan<ushort> replacements)
    {
        if (_storageIndices != null)
        {
            _storageIndices = (ushort[])_storageIndices.Clone();
            for (int n = 0; n < edits.Length; n++) _storageIndices[edits[n]] = replacements[n];
        }
        else
        {
            if (_narrowIndices!.Length == 0)
            {
                _narrowIndices = new byte[Width * Height];
                Array.Fill(_narrowIndices, (byte)1);
            }
            else _narrowIndices = (byte[])_narrowIndices.Clone();
            for (int n = 0; n < edits.Length; n++) _narrowIndices[edits[n]] = (byte)replacements[n];
        }
    }

    private TileSnapshot[] CopyTiles(TileSnapshot[]? spareTiles)
    {
        int count = Width * Height;
        TileSnapshot[] dense = spareTiles?.Length == count ? spareTiles : new TileSnapshot[count];
        if (_narrowIndices is { Length: 0 }) Array.Fill(dense, _tiles[1]);
        else if (_narrowIndices != null)
        {
            for (int i = 0; i < count; i++) dense[i] = _tiles[_narrowIndices[i]];
        }
        else if (_storageIndices != null)
        {
            for (int i = 0; i < count; i++) dense[i] = _tiles[_storageIndices[i]];
        }
        else Array.Copy(_tiles, dense, count);
        return dense;
    }

    internal ChunkData(ChunkData source, TileSnapshot[]? spareTiles) : this(source)
    {
        if (source.HasStoragePalette)
            _paletteSource = new(source._tiles, source._storageIndices, source._narrowIndices, source._appendedEntries);
        _tiles = source.CopyTiles(spareTiles);
        _biomeMap = source.CopyBiomes();
    }

    // 只复制元数据。存储提交和可写副本分别选择紧凑或完整的图格与群系平面。
    private ChunkData(ChunkData source)
    {
        Coord = source.Coord;
        Width = source.Width;
        Height = source.Height;
        Generated = source.Generated;
        GenerationStage = source.GenerationStage;
        GeneratorVersion = source.GeneratorVersion;
        _tiles = [];
        HeightTopNonAir = (int[])source.HeightTopNonAir.Clone();
        HeightTopSolid = (int[])source.HeightTopSolid.Clone();
        Chests.AddRange(source.Chests);
        Signs.AddRange(source.Signs);
        TileEntities.AddRange(source.TileEntities);
        PressurePlates.AddRange(source.PressurePlates);
        Npcs.AddRange(source.Npcs);
        ModTiles.AddRange(source.ModTiles);
        ModContainers.AddRange(source.ModContainers);
        Liquids.AddRange(source.Liquids);
        LiquidBuffers.AddRange(source.LiquidBuffers);
        StructureOrigins.AddRange(source.StructureOrigins);
        StructureReferences.AddRange(source.StructureReferences);
    }

    /// <summary>将局部坐标 (x, y) 转换为一维数组索引，并做边界检查。</summary>
    private int GetIndex(int x, int y)
    {
        if (x < 0 || x >= Width)
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        if (y < 0 || y >= Height)
        {
            throw new ArgumentOutOfRangeException(nameof(y));
        }

        return y * Width + x;
    }
}