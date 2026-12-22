using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.JungleTileRules;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal sealed class JungleBlock(bool trial = false)
{
    private const int Capacity = ChunkGeometry.DefaultWidth * ChunkGeometry.DefaultHeight;
    // 试写页在借出前必定先完整复制或解码，普通构造的地形页仍须从空白开始。
    internal readonly TileSnapshot[] Tiles = trial ? GC.AllocateUninitializedArray<TileSnapshot>(Capacity) : new TileSnapshot[Capacity];
    internal readonly BitArray Dirty = new(ChunkGeometry.DefaultWidth * ChunkGeometry.DefaultHeight);
    internal bool IsTrial = trial;
    internal int MaterialsBefore;
    internal readonly List<int> Modified = new();

    internal readonly record struct Snapshot(TileSnapshot[] Palette, (ushort End, ushort Entry)[] Runs);

    // 只在连续段首比较完整图格。查找表碰撞仅多存一个条目，不可合并不同的帧、液体或导线。
    internal sealed class Encoder
    {
        private const int Slots = 1024;
        private readonly ushort[] _slots = new ushort[Slots];
        private readonly List<TileSnapshot> _palette = new();
        private readonly List<(ushort End, ushort Entry)> _runs = new();

        internal Snapshot Freeze(TileSnapshot[] tiles)
        {
            int size = Unsafe.SizeOf<TileSnapshot>();
            if (size != Vector256<byte>.Count || tiles.Length > ushort.MaxValue)
                throw new InvalidOperationException("Invalid terrain snapshot layout.");
            _palette.Clear();
            _runs.Clear();
            int start = 0;
            while (start < tiles.Length)
            {
                ref TileSnapshot tile = ref tiles[start];
                Vector256<byte> value = Unsafe.As<TileSnapshot, Vector256<byte>>(ref tile);
                int end = start + 1;
                while (end < tiles.Length && value == Unsafe.As<TileSnapshot, Vector256<byte>>(ref tiles[end])) end++;
                Vector128<uint> pair = (value.GetLower() ^ value.GetUpper()).AsUInt32();
                uint hash = unchecked((pair[0] ^ pair[1] ^ pair[2] ^ pair[3]) * 2654435761U);
                ref ushort entry = ref _slots[hash >> 22];
                if (entry >= _palette.Count || value != Unsafe.As<TileSnapshot, Vector256<byte>>(ref CollectionsMarshal.AsSpan(_palette)[entry]))
                {
                    entry = (ushort)_palette.Count;
                    _palette.Add(tile);
                }
                _runs.Add(((ushort)end, entry));
                start = end;
            }
            return new Snapshot(_palette.ToArray(), _runs.ToArray());
        }
    }

    internal void Restore(Snapshot source)
    {
        int start = 0;
        foreach ((ushort end, ushort entry) in source.Runs)
        {
            TileSnapshot tile = source.Palette[entry];
            if (end - start <= 4)
            {
                while (start < end) Tiles[start++] = tile;
            }
            else Tiles.AsSpan(start, end - start).Fill(tile);
            start = end;
        }
        if (start != Tiles.Length) throw new InvalidOperationException("Incomplete terrain snapshot.");
    }
}

internal abstract class RegionalTileField
{
    internal readonly Dictionary<ChunkCoord, List<(int X, int Y, int Order)>> Water = new();
    internal int LiquidCount { get; set; }
    internal int _reframeDepth;
    protected internal Edge? LastMaterialMerge;
    private Edge _frameMerge;
    internal Edge _mergeEdges
    {
        get => _frameMerge;
        set { _frameMerge = value; LastMaterialMerge = value; }
    }
    protected internal bool _destroyObject;
    public bool FramingStructureObjects { get; set; }
    protected internal bool LateCaveFraming;
    public bool HasLiquidCapacity => LiquidCount < ActiveLiquidLimit + BufferedLiquidLimit;
    protected internal static ulong FastSeed(ulong seed) => unchecked(seed * 25214903917UL + 11) & 0xffffffffffffUL;
    protected internal readonly RegionalTerrain _region;
    protected internal readonly TerrainRegionSettings _settings;
    protected internal Random _random { get; private protected set; }
    // 相交候选会在不同目标块重放。帧变体独立取样，避免消耗放置随机或继承上一块的帧序列。
    private int? _frameSeed;
    internal int? FrameSeed
    {
        set
        {
            _frameSeed = value;
            _frameRandom = null;
        }
    }
    private Random? _frameRandom;
    internal Random FrameRandom
    {
        get
        {
            if (_frameSeed is int seed)
            {
                _frameRandom = new Random(seed);
                _frameSeed = null;
            }
            return _frameRandom ?? _random;
        }
    }
    protected internal readonly ChunkGeometry _geometry;
    protected internal readonly int _rows;
    protected internal readonly (int Slot,int Cell)[] _columnIndex, _rowIndex;
    protected internal JungleBlock?[] _blocks;
    // 首次取块时登记，后续发布和结构边界只遍历本层实际打开的槽位。
    internal readonly List<int> LoadedSlots = new();
    internal int TargetSlot { get; private protected set; } = -1;
    internal (int X, int Y)? SourceRadius { get; }
    // 有序事件的锚点固定在首行，纵向恰好覆盖全部合法行，带内槽号连续。
    protected int? EventFirstSlot;
    internal bool PlanningEvents => EventFirstSlot.HasValue;

    internal void SelectEventColumn(int x)
    {
        int center = _columnIndex[x].Slot;
        if (TargetSlot != center)
        {
            if (!PlanningEvents)
            {
                int version = this is PassLayer layer ? layer._version : _foundation.Version;
                ChunkGenPipeline.RequirePlan(_region, version);
                if (this is PassLayer { Published: true } || version is not (ChunkGenerator.RegionalFullDesertVersion or
                    ChunkGenerator.RegionalUnderworldVersion or ChunkGenerator.RegionalCorruptionVersion or ChunkGenerator.RegionalDungeonVersion or
                    ChunkGenerator.RegionalMicroBiomesVersion or ChunkGenerator.RegionalFinalCleanupVersion or
                    ChunkGenerator.RegionalMossVersion or ChunkGenerator.RegionalSmoothWorldVersion or
                    ChunkGenerator.RegionalBuriedChestsVersion or ChunkGenerator.RegionalSpreadingGrassVersion or ChunkGenerator.RegionalGrassWallVersion))
                    throw new InvalidOperationException($"Invalid ordered source {version}.");
                (int rx, int ry) = SourceRadius!.Value;
                if (ry != _rows - 1) throw new InvalidOperationException($"Incomplete event column for {version}.");
                _blocks = new JungleBlock?[(2 * rx + 1) * _rows];
                EventFirstSlot = center - rx * _rows;
            }
            // 若带宽已容纳全部槽号，页引用可以原位保留，读取仍受当前锚点半径限制。
            else if (_blocks.Length >= _slotCount) EventFirstSlot += center - TargetSlot;
            else MoveEventWindow(center);
            TargetSlot = center;
        }
    }

    private void MoveEventWindow(int center)
    {
        int shift = center - TargetSlot;
        EventFirstSlot += shift;
        int count = Math.Min(Math.Abs(shift), _blocks.Length);
        int keep = _blocks.Length - count;
        Array.Copy(_blocks, shift > 0 ? count : 0, _blocks, shift > 0 ? 0 : count, keep);
        Array.Clear(_blocks, shift > 0 ? keep : 0, count);
    }

    private readonly ChunkGenPipeline.InputWindow _foundation;
    [ThreadStatic] private static ChunkCoord? _foundationOwner;
    internal static ChunkCoord? FoundationOwner => _foundationOwner;

    // 仅在已核准的底层重建或支撑读取期间开放。缓存命中不授予额外的底层读取权。
    private protected readonly ref struct FoundationScope
    {
        public FoundationScope(ChunkCoord owner)
        {
            if (_foundationOwner.HasValue) throw new InvalidOperationException($"Nested foundation input at {owner}.");
            _foundationOwner = owner;
        }

        public void Dispose() => _foundationOwner = null;
    }

    // 区内索引只用于共享前态和改格归属。局部计算的可写工作集严格限制在声明的邻域内。
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int BufferSlot(int slot)
    {
        int index = slot;
        if (EventFirstSlot is int first)
        {
            index = slot - first;
            if ((uint)index >= (uint)_blocks.Length)
                throw new InvalidOperationException($"Source slot {slot} outside {SourceRadius} of target {TargetSlot}.");
            if (_blocks.Length >= _slotCount) index = slot;
        }
        else if (SourceRadius is { } range)
        {
            // 中心槽只由声明半径决定。本块读写不需要将两个槽号拆回块坐标。
            index = slot == TargetSlot && slot >= 0 ? _blocks.Length >> 1 : NeighborBufferSlot(slot, range);
        }
        return index;
    }

    private int NeighborBufferSlot(int slot, (int X, int Y) range)
    {
        int col = slot / _rows;
        int targetCol = TargetSlot / _rows;
        int dx = col - targetCol;
        int dy = slot - TargetSlot - dx * _rows;
        if (TargetSlot < 0 || Math.Abs(dx) > range.X || Math.Abs(dy) > range.Y)
            throw new InvalidOperationException($"Source slot {slot} outside {SourceRadius} of target {TargetSlot}.");
        int stride = 2 * range.Y + 1;
        return (dx + range.X) * stride + dy + range.Y;
    }
    protected readonly int _slotCount;
    protected internal readonly long _firstChunk;
    internal HashSet<(int X, int Y)>? _cleanupTouched;
    internal LateDecoration.Inputs? LateFrameRules;
    protected internal readonly int _fileSeed;
    internal readonly Dictionary<ChunkCoord, (int Index, TileSnapshot Tile)[]> Changes = new();

    // 层间交接沿用上一层的区域坐标和所有者，无需从某个请求块重新推断。
    protected RegionalTileField(RegionalTileField previous, Random? preparedRandom, (int X, int Y)? radius = null)
    {
        _region = previous._region;
        _settings = previous._settings;
        _random = preparedRandom ?? new Random(_region._regionSeed);
        _fileSeed = previous._fileSeed;
        _geometry = previous._geometry;
        _rows = previous._rows;
        _columnIndex = previous._columnIndex;
        _rowIndex = previous._rowIndex;
        SourceRadius = radius;
        _blocks = radius.HasValue ? Array.Empty<JungleBlock?>() : new JungleBlock?[previous._slotCount];
        _slotCount = previous._slotCount;
        _firstChunk = previous._firstChunk;
        LiquidCount = (previous is PassLayer)
            ? previous.LiquidCount : _region.PublishedLiquidCount ?? previous.LiquidCount;
    }

    protected RegionalTileField(ChunkGenContext ctx, int version)
    {
        RegionalTerrain region = ctx.Region;
        _foundation = ChunkGenPipeline.RequireInput(ctx, version);
        _region = region;
        _settings = region.Settings;
        _random = new Random(region._regionSeed);
        _fileSeed = ctx.Seed ^ _settings.Seed ^ region._regionSeed;
        _geometry = ctx.Geometry;
        _rows = (_settings.Height + _geometry.Height - 1) / _geometry.Height;
        _columnIndex = new (int,int)[_settings.Width];
        _rowIndex = new (int,int)[_settings.Height];
        for (int x=0; x<_columnIndex.Length; x++)
            _columnIndex[x] = ((int)_geometry.GetChunkCoord(x,0).X * _rows,_geometry.GetLocalX(x)*_geometry.Height);
        for (int y=0; y<_rowIndex.Length; y++)
            _rowIndex[y] = (_geometry.GetChunkCoord(0,y).Y,_geometry.GetLocalY(y));
        SourceRadius = _foundation.Contract.Tiles;
        _slotCount = _foundation.Columns * _rows;
        _blocks = [];
        _firstChunk = ctx.Coord.X - ChunkGeometry.FloorMod(ctx.ChunkStartX, _settings.Width) / _geometry.Width;
    }

    // 沙漠选址重试和混合种子的露砂候选可以离开当前带。只冻结实际触达的页，按原槽序交接。
    protected internal void FinishEdits()
    {
        LoadedSlots.Sort();
        foreach (int slot in LoadedSlots)
        {
            ChunkCoord key = new(slot / _rows, slot % _rows);
            OwnerInput input = _region.OwnerInputs[key];
            JungleBlock block = input.Block!;
            if (block.Modified.Count == 0) continue;
            (int Index, TileSnapshot Tile)[] edits = FreezeEdits(key, block);
            Changes.Add(key, edits);
            (input.Writes ??= new()).Add(new OwnerWrite(_foundation.Version, edits));
        }
        LoadedSlots.Clear();
        _blocks = [];
        TargetSlot = -1;
        EventFirstSlot = null;
    }

    protected (int Index, TileSnapshot Tile)[]? FinishOwnerEdits(ChunkCoord key)
    {
        long rawSlot = key.X * _rows + key.Y;
        if (rawSlot < 0 || rawSlot >= _slotCount)
            throw new ArgumentOutOfRangeException(nameof(key));
        int slot = (int)rawSlot;
        int buffer = BufferSlot(slot);
        JungleBlock? block = _blocks[buffer];
        _blocks[buffer] = null;
        return block != null && block.Modified.Count != 0 ? FreezeEdits(key, block) : null;
    }

    protected (int Index, TileSnapshot Tile)[] FreezeEdits(ChunkCoord key, JungleBlock block)
    {
        int slot = checked((int)key.X * _rows + key.Y);
        ReadOnlySpan<int> modified = CollectionsMarshal.AsSpan(block.Modified);
        (int, TileSnapshot)[] entries = GC.AllocateUninitializedArray<(int, TileSnapshot)>(modified.Length);
        // 按原有 owner 和改格顺序同步维护候选，避免发布后再读一遍快照数组。
        PassLayer? layer = this as PassLayer;
        byte[]? support = null;
        if (layer == null || layer._version <= ChunkGenerator.RegionalGraniteVersion)
        {
            lock (_region.Jungle._clumpInputs) _region.Jungle._clumpInputs.TryGetValue(key, out support);
            // 空中目标页会跳过泥团处理。浮岛首次写入时仍须从丛林前态建立支撑，不能用岛体反推。
            if (support == null)
            {
                using FoundationScope scope = new(key);
                support = MudCavesToGrassPass.ClumpInput((_region.Jungle, key));
            }
        }
        LateDecorationCandidates? early = layer?._version < ChunkGenerator.RegionalSpreadingGrassVersion ? _region._decorationCandidates : null;
        LatePassIndex? late = layer is { _version: >= ChunkGenerator.RegionalLivingTreesVersion } && (!layer.Published || TargetSlot == slot)
            ? _region._latePassIndex : null;
        LivingTreesPass.WallCandidates? walls = layer?._version == ChunkGenerator.RegionalDungeonVersion
            ? _region.TreeWalls ??= new(_settings.Width, _region._worldSurface) : null;
        int left = checked((int)_geometry.GetChunkStartX(key)), top = _geometry.GetChunkStartY(key);
        long globalLeft = late == null ? 0 : _geometry.GetChunkStartX(new ChunkCoord(checked(_firstChunk + key.X), key.Y));
        IReadOnlyList<bool>? moss = layer is { _version: >= ChunkGenerator.RegionalMarbleVersion and < ChunkGenerator.RegionalMossVersion } &&
            _region[ChunkGenerator.RegionalMossVersion] == null && _settings.StructureRules is IRegionalDecorationRules rules
            ? rules.Moss : null;
        GrassWallPass.Candidates? grass = _region.GrassWalls;
        if (grass != null && top > grass.Bottom) grass = null;
        int height = _geometry.Height;
        for (int i = 0; i < entries.Length; i++)
        {
            int index = modified[i];
            ref readonly TileSnapshot tile = ref block.Tiles[index];
            entries[i] = (index, tile);
            if (support != null)
                support[index] = (byte)((support[index] & ~(MudCavesToGrassPass.Support | MudCavesToGrassPass.BackWall)) |
                    (tile.HasTile ? MudCavesToGrassPass.Support : 0) | (tile.WallType != 0 ? MudCavesToGrassPass.BackWall : 0));
            bool grassSite = grass != null && (tile.TileType == TileID.Grass || tile.WallType is 63 or 65);
            bool mossSite = moss != null && tile.HasTile && moss[tile.TileType];
            if (early == null && late == null && walls == null && !grassSite && !mossSite) continue;
            // 常规块用常量除数，余数由同一次列定位得到。
            int dx = height == ChunkGeometry.DefaultHeight ? index / ChunkGeometry.DefaultHeight : index / height;
            int y = top + (index - dx * height);
            if (grassSite) grass!.Observe((left + dx, y), in tile);
            if (mossSite) (layer!.MossSources ??= new()).Add((left + dx, y));
            early?.Observe(left + dx, y, in tile, layer!._version < ChunkGenerator.RegionalQuickCleanupVersion);
            if (walls != null && tile.TileType == TileID.LivingWood) walls.Observe((left + dx, y), _geometry);
            if (late != null) layer!.ObserveLatePass(late, checked(globalLeft + dx), y, in tile);
        }
        return entries;
    }

    // 同一目标的连续来源共用未写入的邻页。写时保存借入的前态，裁片完成后归还原槽。
    internal JungleBlock?[]? BorrowedInputs;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref TileSnapshot Cell(int x, int y, bool write = false)
    {
        (int colSlot, int colCell) = _columnIndex[x];
        (int rowSlot, int rowCell) = _rowIndex[y];
        int slot = colSlot + rowSlot;
        // 窄带由数组检查带界；原位槽也要检查相对锚点，不能借用曾经打开的远页。
        int buffer = EventFirstSlot is int first && _blocks.Length < _slotCount ? slot - first : BufferSlot(slot);
        JungleBlock block = _blocks[buffer] ??= LoadInput(_geometry.GetChunkCoord(x, y));
        int index = colCell + rowCell;
        // 邻块只借用前态。试写前隔离，不能污染下一块或同版本的输入。
        if (write && TargetSlot >= 0 && !block.IsTrial && slot != TargetSlot && !EventFirstSlot.HasValue)
        {
            JungleBlock isolated = _region.TrialBlocks.TryPop(out JungleBlock? trial) ? trial : new(trial: true);
            block.Tiles.CopyTo(isolated.Tiles, 0);
            if (BorrowedInputs != null) BorrowedInputs[buffer] = block;
            _blocks[buffer] = block = isolated;
        }
        if (write)
        {
            _cleanupTouched?.Add((x, y));
            if (!block.Dirty[index])
            {
                block.Dirty[index] = true;
                block.Modified.Add(index);
            }
        }
        return ref block.Tiles[index];
    }

    protected internal virtual JungleBlock LoadInput(ChunkCoord key)
    {
        JungleBlock block;
        OwnerInput? entry = null;
        if (this is not PassLayer)
        {
            ChunkGenPipeline.RequirePlan(_region, _foundation.Version);
            (_foundation with { Center = new ChunkCoord(TargetSlot / _rows, 0) }).Check(key);
            if (!_region.OwnerInputs.TryGetValue(key, out entry)) _region.OwnerInputs.Add(key, entry = new());
        }
        if (entry?.Block is JungleBlock cached) block = cached;
        else
        {
            if (entry != null)
            {
                LoadedSlots.Add(checked((int)key.X * _rows + key.Y));
                _region.Profile.SourceOwnerObserved?.Invoke(_foundation.Version, new ChunkCoord(checked(_firstChunk + key.X), key.Y), false);
            }
            using FoundationScope scope = new(key);
            block = _region.Jungle.TakeDesertInput(key);
            MudCavesToGrassPass.Apply((_region, _geometry, key), (block.Tiles, _geometry.Height, 1));
            if (entry != null) (entry.Version, entry.Block) = (_foundation.Version, block);
            // 前置群系和结构直接按块登记写入。回读只合并本块的前置记录，不再逐个查找区域结果。
            if (this is PassLayer && _region.OwnerInputs[key].Writes is { } writes)
            {
                foreach (OwnerWrite write in writes)
                {
                    if (write.Version >= ChunkGenerator.RegionalFloatingIslandsVersion) break;
                    foreach ((int index, TileSnapshot tile) in write.Edits) block.Tiles[index] = tile;
                }
            }
        }
        return block;
    }

    protected internal void SquareWallFrame(int x, int y)
    {
        // 只有整个十字邻域都在同页时才复用槽位。试写可能替换页，下一格重新取当前数组。
        (int colSlot, int colCell) = _columnIndex[x];
        (int rowSlot, int rowCell) = _rowIndex[y];
        int stride = _geometry.Height;
        int buffer = colCell >= 2 * stride && colCell < (_geometry.Width - 2) * stride && rowCell >= 2 && rowCell < stride - 2
            ? BufferSlot(colSlot + rowSlot) : -1;
        for (int col = x - 1; col <= x + 1; col++)
        {
            int start = colCell + rowCell + (col - x) * stride;
            for (int row = y - 1; row <= y + 1; row++)
            {
                TileSnapshot[]? page = buffer < 0 ? null : _blocks[buffer]?.Tiles;
                int index = start + row - y;
                ref TileSnapshot tile = ref (page != null ? ref page[index] : ref Cell(col, row));
                if (tile.WallType == 0) continue;
                int mask = page != null
                    ? (page[index - 1].WallType != 0 ? 1 : 0) | (page[index - stride].WallType != 0 ? 2 : 0) |
                      (page[index + stride].WallType != 0 ? 4 : 0) | (page[index + 1].WallType != 0 ? 8 : 0)
                    : (Cell(col, row - 1).WallType != 0 ? 1 : 0) | (Cell(col - 1, row).WallType != 0 ? 2 : 0) |
                      (Cell(col + 1, row).WallType != 0 ? 4 : 0) | (Cell(col, row + 1).WallType != 0 ? 8 : 0);
                int variant = col == x && row == y ? FrameRandom.Next(3) : tile.WallFrameBits & 3;
                ushort frame = DecorationFraming.DesertWallFrame(mask, col, row, variant);
                if (tile.WallFrameBits != frame) Cell(col, row, true).WallFrameBits = frame;
            }
        }
    }

    protected internal void FrameJungleTile(int x, int y, bool reset = false)
    {
        if (x > 5 && y > 5 && x < _settings.Width - 5 && y < _settings.Height - 5)
        {
            TileSnapshot before = Cell(x, y);
            if (before.HasTile && IsJungleFrameImportant(before.TileType) && before.LiquidAmount > 0 &&
                !before.CheckingLiquid && !UnderworldTerrain.BlocksQuickWater(before) && LiquidCount < ActiveLiquidLimit + BufferedLiquidLimit)
                this.QueueFrameLiquid(x, y);
            if (this is PassLayer { IsSettlingLiquids: true } && before.HasTile && (before.TileType == 4 || _settings.StructureRules.IsPlatform(before.TileType)))
                UnderworldPass.FrameHellNeighbor(this, x, y, 0);
            else if (before.HasTile && before.TileType == 26)
            {
                if (!_destroyObject) CheckJungleAltar(x, y);
            }
            else if (before.HasTile && before.TileType is 165 or 187 or 484 or 485)
            {
                this.Frame(x, y, reset);
            }
            else if (!before.HasTile || !IsJungleFrameImportant(before.TileType))
            {
                // 通用地形刷帧的递归会把门或火把的物件帧覆盖。每个邻格都须重新按类型分派。
                int depth = _reframeDepth;
                Edge merged = before.HasTile && !before.Inactive && before.TileType is 45 or 119 or 120 or 158 or 175 or 226
                    ? FrameJungleBrick(new Point(x, y), reset)
                    : before.HasTile && before.TileType is 57 or 58 or 633 or 75 or 76 ? UnderworldPass.FrameHellBrick(this, x, y, reset)
                    : this.Frame(x, y, reset, frameLiquidReaction: true, callerReframes: true);
                _reframeDepth = depth;
                ref readonly TileSnapshot after = ref Cell(x, y);
                if (before.HasTile && depth + 1 < FrameDepthLimit && before.FrameX >= 0 && before.FrameY >= 0 &&
                    before.FrameX != after.FrameX && before.FrameY != after.FrameY)
                {
                    _reframeDepth++;
                    FrameJungleTile(x - 1, y);
                    FrameJungleTile(x + 1, y);
                    FrameJungleTile(x, y - 1);
                    FrameJungleTile(x, y + 1);
                    _reframeDepth = depth;
                    _mergeEdges = merged;
                }
            }
        }
    }
    private Edge FrameJungleBrick(Point position, bool reset)
    {
        int x = position.X, y = position.Y;
        TileSnapshot tile = Cell(x, y);
        int material = tile.TileType;
        Span<int> neighbors = stackalloc int[8];
        for (int i = 0; i < neighbors.Length; i++)
        {
            Point step = MaterialFraming.Neighbors[i];
            ref readonly TileSnapshot other = ref Cell(x + step.X, y + step.Y);
            int id = other.TileType switch { (>= 63 and <= 68) or 130 or 131 or 566 => 1, 668 => 0, _ => other.TileType };
            bool cut = i switch
            {
                0 => other.Slope is 3 or 4 || tile.Slope is 1 or 2,
                1 => other.Slope is 1 or 2 || tile.Slope is 3 or 4,
                2 => other.Slope is 1 or 3 || tile.Slope is 2 or 4,
                3 => other.Slope is 2 or 4 || tile.Slope is 1 or 3,
                _ => false
            };
            int merged = !other.HasTile || cut ? -1 : Brick(id) ? material : id;
            if (merged >= 0 && merged is not (19 or 427 or (>= 435 and <= 439)) && (i == 0 && (other.HalfBlock || other.Slope is 1 or 2 || tile.Slope is 3 or 4) ||
                i == 1 && (other.Slope is 3 or 4 || tile.Slope is 1 or 2))) merged = material;
            if (merged >= 0 && i is 2 or 3 && other.HalfBlock) merged = tile.HalfBlock ? material : other.TileType == material ? merged : -1;
            if ((i == 1 && other.HalfBlock) || tile.HalfBlock && (i == 0 || i is 2 or 3 && merged != material)) merged = -1;
            if (merged == 0) merged = material == 226 ? material : -2;
            neighbors[i] = merged;
        }
        byte variant = tile.TileFrameNumber;
        if (reset) Cell(x, y, true).TileFrameNumber = variant = (byte)FrameRandom.Next(0, 3);
        (int fx, int fy, Edge edges) = MaterialFraming.SelectFrame(neighbors, material, variant, ((x + y) & 1) != 0);
        if (fx != tile.FrameX || fy != tile.FrameY)
        {
            ref TileSnapshot framed = ref Cell(x, y, true);
            framed.FrameX = (short)fx;
            framed.FrameY = (short)fy;
        }
        return _mergeEdges = edges;

        // Initialize_TileAndNPCData 的 tileBrick 成员，母本先将这些邻块折成当前砖种再选帧。
        static bool Brick(int id) => id is 1 or 2 or 23 or 25 or 30 or (>= 37 and <= 39) or 41 or (>= 43 and <= 47) or
            53 or 54 or 57 or 59 or 60 or 70 or 75 or 76 or 109 or 112 or (>= 116 and <= 122) or 140 or 147 or 148 or
            (>= 150 and <= 164) or (>= 175 and <= 177) or (>= 179 and <= 183) or 188 or 190 or 191 or (>= 193 and <= 195) or
            (>= 198 and <= 200) or 202 or 203 or 206 or 208 or 225 or 226 or 229 or 234 or (>= 248 and <= 250) or 252 or 253 or
            (>= 255 and <= 268) or 273 or 274 or 311 or 315 or 321 or 322 or (>= 326 and <= 329) or (>= 345 and <= 348) or
            350 or 357 or 369 or 370 or 381 or 383 or 385 or 408 or 409 or (>= 415 and <= 418) or 458 or 459 or
            (>= 472 and <= 474) or (>= 477 and <= 479) or (>= 481 and <= 483) or 492 or 495 or 496 or 498 or
            (>= 500 and <= 503) or 507 or 508 or (>= 512 and <= 517) or (>= 534 and <= 537) or 539 or 540 or 562 or 563 or
            (>= 625 and <= 628) or 633 or 635 or 641 or 659 or 661 or 662 or 666 or 667 or (>= 669 and <= 692);
    }

    private void CheckJungleAltar(int x, int y)
    {
        TileSnapshot part = Cell(x, y);
        int left = x - part.FrameX / 18 % 3;
        int top = y - part.FrameY % 36 / 18;
        int styleX = part.FrameX / 54 * 54;
        int styleY = part.FrameY / 36 * 36;
        bool invalid = false;
        for (int col = left; col < left + 3; col++)
        {
            for (int row = top; row < top + 2; row++)
            {
                TileSnapshot tile = Cell(col, row);
                invalid |= !tile.HasTile || tile.TileType != 26 || tile.FrameX != styleX + (col - left) * 18 || tile.FrameY != styleY + (row - top) * 18;
            }
            TileSnapshot floor = Cell(col, top + 2);
            int frame = floor.FrameX / 18;
            bool platform = floor.TileType is 19 or 427 or (>= 435 and <= 439);
            bool solidTop = floor.TileType is 14 or 16 or 18 or 87 or 88 or 101 or 114 or 134 or (>= 275 and <= 281) or
                285 or 286 or (>= 296 and <= 299) or 309 or 310 or 339 or 358 or 359 or (>= 361 and <= 364) or 376 or
                (>= 391 and <= 394) or 405 or 413 or 414 or 469 or 532 or 533 or 538 or 542 or 544 or 550 or 551 or
                (>= 553 and <= 556) or 558 or 559 or 582 or (>= 599 and <= 612) or 619 or 629 or 632 or 640 or (>= 643 and <= 645);
            invalid |= !floor.HasTile || floor.Inactive || floor.HalfBlock || floor.TileType is 138 or 484 or 664 or 665 ||
                !(IsJunglePassSolid(floor.TileType) || solidTop) ||
                floor.Slope is 1 or 2 && !(platform && frame is (>= 0 and <= 7) or (>= 12 and <= 16) or 25 or 26);
        }
        if (invalid)
        {
            _destroyObject = true;
            // Check3x2 的拆除循环包含支撑行，每次 KillTile 单独刷新九格。
            for (int col = left; col < left + 3; col++)
                for (int row = top; row < top + 3; row++)
                {
                    if (!Cell(col, row).HasTile || Cell(col, row).TileType != 26) continue;
                    ref TileSnapshot tile = ref Cell(col, row, true);
                    tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
                    tile.TileType = tile.TileColor = tile.TileFrameNumber = 0;
                    tile.FrameX = tile.FrameY = -1;
                    for (int i = col - 1; i <= col + 1; i++)
                        for (int j = row - 1; j <= row + 1; j++) FrameJungleTile(i, j, i == col && j == row);
                }
            _destroyObject = false;
            for (int col = left - 1; col < left + 4; col++)
                for (int row = top - 1; row < top + 4; row++) FrameJungleTile(col, row);
        }
    }
}
