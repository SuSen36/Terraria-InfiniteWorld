using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using BiomeType = TerrariaInfiniteWorld.Core.Biomes.BiomeType;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// Chunk 生成阶段。粗粒度检查点。
/// 仅用于可恢复的生成进度跟踪，不改变 Pass 执行顺序。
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
/// 大型结构类型。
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
/// 结构起源。以某个 Chunk 为起源的结构实例。
/// 结构起源实例，存放在起源 Chunk 中。
/// 结构的事实（类型、位置、参数、随机种子）由起源 Chunk 唯一决定。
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

    /// <summary>结构的全局 X 范围（含左，不含右）。</summary>
    public long GlobalXStart => OriginX - Width / 2;
    public long GlobalXEnd => OriginX + Width / 2;

    /// <summary>判断结构是否与给定 chunk 的 X 范围相交。</summary>
    public bool IntersectsX(long chunkStartX, int chunkWidth)
    {
        return GlobalXStart < chunkStartX + chunkWidth && GlobalXEnd > chunkStartX;
    }
}

/// <summary>
/// 结构引用。某个 Chunk 被哪些起源 Chunk 的结构覆盖。
/// 结构引用，存放在受影响的 Chunk 中。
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
/// 单个 chunk 的内存数据模型。
/// 每个 chunk 由一个 200×150 的图格快照数组和多组原版持久化对象组成。
/// </summary>
public sealed class ChunkData
{
    // 常规图格按 y * Width + x 平铺。存储快照可用同序索引引用本块调色板。
    private TileSnapshot[] _tiles;
    private ushort[]? _storageIndices;
    internal bool HasStoragePalette => _storageIndices != null;
    internal bool StorageEncodingChecked { get; private set; }

    // 每批快照复用一张小表。只压缩存储私有的图格，按位比较也保留不写入存档的运行时标志。
    internal sealed class StoragePalette
    {
        private const int SlotBits = 13;
        private const int Capacity = 1 << (SlotBits - 1);
        private const int Mask = (1 << SlotBits) - 1;
        private const int MaxProbes = 32;
        private const ulong FibonacciMultiplier = 11400714819323198485UL;
        private readonly ushort[] _slots = new ushort[Mask + 1];
        private readonly Vector256<byte>[] _entries = new Vector256<byte>[Capacity + 1];

        public ChunkData Compact(ChunkData source)
        {
            ChunkData result = (ChunkData)source.MemberwiseClone();
            result.StorageEncodingChecked = true;
            if (!source.HasStoragePalette && Unsafe.SizeOf<TileSnapshot>() == Vector256<byte>.Count && source._tiles.Length > Capacity)
            {
                ReadOnlySpan<Vector256<byte>> values = MemoryMarshal.Cast<TileSnapshot, Vector256<byte>>(source._tiles);
                ushort[] indices = new ushort[values.Length];
                int count = Encode(values, indices);
                if (count <= Capacity)
                {
                    result._storageIndices = indices;
                    result._tiles = new TileSnapshot[count + 1];
                    _entries.AsSpan(0, count + 1).CopyTo(MemoryMarshal.Cast<TileSnapshot, Vector256<byte>>(result._tiles.AsSpan()));
                }
            }
            return result;
        }

        // 哈希只决定探测起点。高熵或碰撞过多时保留原数组，本次写入版本不再重试。
        private int Encode(ReadOnlySpan<Vector256<byte>> values, Span<ushort> indices)
        {
            Array.Clear(_slots);
            ushort count = 0;
            for (int i = 0; i < values.Length; i++)
            {
                Vector256<byte> value = values[i];
                if (i > 0 && value == values[i - 1])
                {
                    indices[i] = indices[i - 1];
                    continue;
                }
                Vector256<ulong> words = value.AsUInt64();
                ulong hash = unchecked((words[0] ^ words[1] * 31 ^ words[2] * 131 ^ words[3] * 521) * FibonacciMultiplier);
                int slot = (int)(hash >> (64 - SlotBits));
                int probes = 0;
                while (_slots[slot] != 0 && _entries[_slots[slot]] != value && probes < MaxProbes)
                {
                    slot = (slot + 1) & Mask;
                    probes++;
                }
                if (probes == MaxProbes || _slots[slot] == 0 && count == Capacity)
                {
                    count = Capacity + 1;
                    break;
                }
                if (_slots[slot] == 0)
                {
                    _slots[slot] = ++count;
                    _entries[count] = value;
                }
                indices[i] = _slots[slot];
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
        BiomeMap = new BiomeType[width, height];
        Array.Fill(HeightTopNonAir, -1);
        Array.Fill(HeightTopSolid, -1);
    }

    /// <summary>chunk 在全局坐标系中的坐标 (X 为 long，Y 为 int)。</summary>
    public ChunkCoord Coord { get; }

    /// <summary>chunk 宽度（图格数），默认 200，与 Terraria 网络 section 对齐。</summary>
    public int Width { get; }

    /// <summary>chunk 高度（图格数），默认 150。</summary>
    public int Height { get; }

    /// <summary>标记该 chunk 是否已被生成器填充。</summary>
    public bool Generated { get; set; }

    /// <summary>标记该 chunk 是否有未保存的修改。</summary>
    public bool Dirty { get; set; }

    /// <summary>当前生成进度阶段。对应 ChunkGenerationStage 枚举的粗粒度检查点。</summary>
    public ChunkGenerationStage GenerationStage { get; set; } = ChunkGenerationStage.Uninitialized;

    /// <summary>生成该 Chunk 使用的生成器版本号。用于检测算法变更后是否需要重生。</summary>
    public int GeneratorVersion { get; set; } = 0;

    /// <summary>
    /// 每列最顶部非空气块的全局 Y 坐标（World Surface 高度图）。
    /// 长度 = Width，值为 -1 表示整列都是空气。
    /// 由生成管线在阶段边界刷新。
    /// </summary>
    public int[] HeightTopNonAir { get; private set; }

    /// <summary>
    /// 每列最顶部实心块的全局 Y 坐标（Motion Blocking 高度图）。
    /// 长度 = Width，值为 -1 表示整列都没有实心块。
    /// 由生成管线在阶段边界刷新。
    /// </summary>
    public int[] HeightTopSolid { get; private set; }

    /// <summary>
    /// 每个 tile 位置的群系类型标记。索引: [x, y]，x∈[0,Width), y∈[0,Height)。
    /// 由群系填充 Pass 在生成早期写入，后续所有 Pass 统一消费。
    /// </summary>
    public BiomeType[,] BiomeMap { get; }

    /// <summary>通过局部坐标 (x, y) 访问图格快照；setter 会自动标记 Dirty。</summary>
    public TileSnapshot this[int x, int y]
    {
        get
        {
            int index = GetIndex(x, y);
            return _tiles[_storageIndices == null ? index : _storageIndices[index]];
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
            if (_storageIndices != null)
            {
                TileSnapshot[] dense = new TileSnapshot[_storageIndices.Length];
                for (int i = 0; i < dense.Length; i++)
                    dense[i] = _tiles[_storageIndices[i]];
                _tiles = dense;
                _storageIndices = null;
            }
            return _tiles;
        }
    }

    // ----- 原版持久化对象列表 -----

    /// <summary>该 chunk 范围内的箱子。</summary>
    public List<StoredChest> Chests { get; } = new();

    /// <summary>该 chunk 范围内的告示牌。</summary>
    public List<StoredSign> Signs { get; } = new();

    /// <summary>该 chunk 范围内的图格实体（如传感器、训练假人等）。</summary>
    public List<StoredTileData> TileEntities { get; } = new();

    /// <summary>该 chunk 范围内的加权压力板。</summary>
    public List<GlobalTilePosition> PressurePlates { get; } = new();

    /// <summary>该 chunk 范围内保存的 NPC（城镇 NPC 等）。</summary>
    public List<TagCompound> Npcs { get; } = new();

    /// <summary>该 chunk 范围内模组图格/墙的身份数据。</summary>
    public List<StoredTileData> ModTiles { get; } = new();

    /// <summary>该 chunk 范围内 tModLoader 容器扩展数据（人体模型装备等）。</summary>
    public List<StoredTileData> ModContainers { get; } = new();

    /// <summary>该 chunk 范围内的液体更新队列。</summary>
    public List<StoredLiquid> Liquids { get; } = new();

    /// <summary>该 chunk 范围内的液体缓冲区条目。</summary>
    public List<StoredLiquidBuffer> LiquidBuffers { get; } = new();

    /// <summary>
    /// 以本 Chunk 为起源的结构列表。
    /// 结构的事实（类型、位置、参数）由起源 Chunk 唯一决定。
    /// </summary>
    public List<StructureOrigin> StructureOrigins { get; } = new();

    /// <summary>
    /// 影响本 Chunk 的结构引用列表。
    /// 每个引用指向一个起源 Chunk 中的结构实例。
    /// </summary>
    public List<StructureReference> StructureReferences { get; } = new();

    /// <summary>设置图格快照但不标记 Dirty，用于批量加载/生成。</summary>
    public void SetTileWithoutDirty(int x, int y, TileSnapshot value)
    {
        GenerationTiles[GetIndex(x, y)] = value;
    }

    /// <summary>
    /// 从 tile 数据重新计算所有列的高度图。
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
    /// 创建一份 Dirty=false 的浅拷贝。
    /// 图格数组按值复制，持久化对象列表做浅拷贝；副本与原对象共享这些对象，
    /// 修改其中一方会影响另一方。
    /// </summary>
    public ChunkData CloneClean() => new(this, null);

    internal ChunkData(ChunkData source, TileSnapshot[]? spareTiles)
    {
        Coord = source.Coord;
        Width = source.Width;
        Height = source.Height;
        Generated = source.Generated;
        GenerationStage = source.GenerationStage;
        GeneratorVersion = source.GeneratorVersion;
        int count = source._storageIndices?.Length ?? source._tiles.Length;
        _tiles = spareTiles?.Length == count ? spareTiles : new TileSnapshot[count];
        if (source._storageIndices == null)
            Array.Copy(source._tiles, _tiles, count);
        else
        {
            for (int i = 0; i < count; i++)
                _tiles[i] = source._tiles[source._storageIndices[i]];
        }
        HeightTopNonAir = (int[])source.HeightTopNonAir.Clone();
        HeightTopSolid = (int[])source.HeightTopSolid.Clone();
        BiomeMap = (BiomeType[,])source.BiomeMap.Clone();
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