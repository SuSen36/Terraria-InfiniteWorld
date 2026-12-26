using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

// 只保存当层的稀疏改动。跨层交接的是同一块前态，不能在已发布的层继续写入。
internal partial class PassLayer : RegionalTileField, IRegionalPassContext
{
    public RegionalTerrain Region => _region;
    public Random Random { get => _random; internal set => _random = value; }
    public long RegionOriginX => _geometry.GetChunkStartX(new ChunkCoord(_firstChunk, 0));
    public ChunkGeometry Geometry => _geometry;


    private List<Rectangle>? _structures;
    internal List<Rectangle> Structures => _structures ??= new();
    internal IReadOnlyList<Rectangle> ExistingStructures => _structures ?? (IReadOnlyList<Rectangle>)Array.Empty<Rectangle>();

    internal readonly int _version;
    internal readonly bool _isFinalLayer;

    private StructureChestPlacement.State? _chestData;
    internal StructureChestPlacement.State? ExistingChestData => _chestData;
    internal StructureChestPlacement.State ChestData => _chestData ??= new();

    private UnderworldTerrain.State? _liquidSources;
    internal UnderworldTerrain.State LiquidSources => _liquidSources ??= new();

    private LiquidSettlement.State? _liquidQueue;
    internal LiquidSettlement.State LiquidQueue => _liquidQueue ??= new();

    private MicroBiomesPass.State? _micro;
    internal bool HasMicroRules => _micro?._microTiles != null;
    internal MicroBiomesPass.State Micro => _micro ??= new();

    private List<Point>? _larvaPositions;
    internal List<Point> LarvaPositions => _larvaPositions ??= new();

    private EvilSpread.State? _evil;
    internal EvilSpread.State Evil => _evil ??= new();

    private CaveWallSpread.State? _caves;
    internal CaveWallSpread.State Caves => _caves ??= new();

    internal int HouseBastStatues;
    internal bool _placingCaveHouses;
    internal bool FramingCaveHouses => _placingCaveHouses;
    internal bool _coastalFrameEnabled, _breakingCoastalObject;
    internal ushort _caveCrackedBrick;
    internal bool _caveIceSolid, _caveTempleSolid, _caveHiveSolid, _caveWoodSolid;
    internal int _grassSpread;
    internal bool[]? _latePassSolid;
    internal bool DestroyingPile { get => _destroyingPile; set => _destroyingPile = value; }
    internal ReadOnlySpan<bool> GrowthSolidity => _latePassSolid;
    internal bool _checkingDecoration;
    internal DungeonPass.Result? Dungeon;
    internal ushort _crackedType;
    internal Dictionary<int, BitArray>? _hellFortRooms;
    private List<Point>? _jungleChestCenters;
    internal bool HasJungleChestCenters => _jungleChestCenters is { Count: > 0 };
    internal List<Point> JungleChestCenters => _jungleChestCenters ??= new();
    internal JungleTemplePass.Result? Temple { get; set; }
    internal bool FrameCaveGems { get; set; }
    internal (int X, int Y) LeftShellStart { get; set; }
    internal (int X, int Y) RightShellStart { get; set; }
    private List<(int X, int Y)>? _oceanCaveTreasure;
    internal List<(int X, int Y)> OceanCaveTreasure => _oceanCaveTreasure ??= new();
    internal int JungleLootIndex { get; set; }
    private SortedSet<(int X, int Y)>? _flowerLogs;
    internal SortedSet<(int X, int Y)> FlowerLogs => _flowerLogs ??= new();
    internal (int Count, int Limit)? GrassWallCount;
    internal List<(int X, int Y)>? MossSources;
    internal int SkyIslandHouseCount;
    internal List<(GlobalTilePosition Center, int Width)>? OasisPositions;
    internal (int Before, MaterialPass Pass)[] Materials { get; init; } = [];
    internal LateDecoration.Inputs _lateInput = null!;
    internal bool[] _lateSolid = Array.Empty<bool>();
    internal IReadOnlyList<int> OrePatches { get; set; } = Array.Empty<int>();
    internal bool FramingPiles { get; set; }
    internal bool _destroyingPile;
    internal int[,]? TrapDiagnostics;
    internal bool _breakingTrapObject;
    internal bool _treePassageOpen;
    internal int LivingRoomMinX { get; set; }
    internal int LivingRoomMaxX { get; set; }
    private List<(StructureType Type, int X, int Y, Rectangle Bounds)>? _placedStructures;
    internal List<(StructureType Type, int X, int Y, Rectangle Bounds)> PlacedStructures => _placedStructures ??= new();
    internal Rectangle _structureBounds;
    internal MicroBiomesPass.TileActions MicroActions => new(this);
    internal bool IsSettlingLiquids => _liquidQueue is { _settleCapacity: not 0 };
    internal bool IsSecondLiquidSettlement => _version == ChunkGenerator.RegionalSettleLiquidsAgainVersion && IsSettlingLiquids;
    internal bool UsesSettleQueue => IsSecondLiquidSettlement && _liquidQueue?._settleActive != null;
    internal Point? ShimmerCenter { get; set; }
    internal SmoothWorldPass.BrickEvents? BrickEvents;
    internal SmoothFrameMaterials? _smoothFrameTables;
    internal Edge _smoothFrameMerge;
    internal int _smoothDepth;
    internal bool _breakingUnderworldDecoration;

    [ThreadStatic] private static PassLayer? _evaluating;
    internal static bool EvaluatingIn(RegionalTerrain region) => _evaluating?._region == region;

    internal PassLayer(RegionalTileField previous, int version, int targetVersion, ChunkGenPipeline.InputContract contract, Random? sourceRandom = null) : base(previous,
        version >= ChunkGenerator.RegionalVinesVersion && version == targetVersion
            ? new FinalCleanupPass.FinalGenerationRandom(previous._region._regionSeed) : sourceRandom, contract.Tiles)
    {
        Contract = contract;
        // 结构试写与主层共用前态缓存，归还的块必须已执行同一组材料Pass。
        if (previous is PassLayer parent) Materials = parent.Materials;
        _version = version;
        _isFinalLayer = version == targetVersion;
        // 活动树读取的前态已完成材料替换，后续结构与装饰只登记改格。
        int startIndex = ChunkGenerator.RegionalLivingTreesVersion;
        if (version == startIndex && targetVersion >= ChunkGenerator.RegionalWeedsVersion)
        {
            _region._latePassIndex = new LatePassIndex(_settings, _region.WorldLayers.Surface, targetVersion)
            {
                Final = targetVersion >= ChunkGenerator.RegionalWaterPlantsVersion ? new FinalPassIndex(_settings, targetVersion) : null
            };
        }
        if (version <= ChunkGenerator.RegionalSpreadingGrassVersion)
            _region._decorationCandidates ??= new LateDecorationCandidates(_settings, _region._worldSurface, _region._holeSurfaceHigh);
        if (version >= ChunkGenerator.RegionalVinesVersion && version is not (ChunkGenerator.RegionalMushroomsVersion or ChunkGenerator.RegionalJungleMudWallsVersion))
        {
            _latePassSolid = (bool[])_settings.ResetSolidity.Clone();
            _latePassSolid[484] = _latePassSolid[659] = false;
            for (int earlier = ChunkGenerator.RegionalJungleChestsVersion; earlier < version; earlier++)
                foreach ((ushort type, bool solid) in _region.SolidityChanges(earlier)) _latePassSolid[type] = solid;
            if (version == ChunkGenerator.RegionalLarvaVersion) _latePassSolid[229] = true;
            if (version == ChunkGenerator.RegionalSettleLiquidsAgainVersion && _settings.Good) _latePassSolid[56] = true;
        }
        if (version >= ChunkGenerator.RegionalGemCavesVersion && version <= ChunkGenerator.RegionalCaveWallsVersion)
            (Caves._caveCount, Caves._caveLimit, Caves._caveRock, Caves._caveIce, Caves._caveSand, Caves._caveLava, Caves._caveShroom) = _region.CaveCounts;
        if (version is >= ChunkGenerator.RegionalJungleTreesVersion and <= ChunkGenerator.RegionalPilesVersion)
            this.PrepareLateDecoration(version);
    }

    internal bool TryGetEdit((int X, int Y) point, out TileSnapshot tile)
    {
        (int colSlot, int colCell) = _columnIndex[point.X];
        (int rowSlot, int rowCell) = _rowIndex[point.Y];
        JungleBlock? block = _blocks[BufferSlot(colSlot + rowSlot)];
        int index = colCell + rowCell;
        bool edited = block != null && block.Dirty[index];
        tile = edited ? block!.At(index) : default;
        return edited;
    }

    // 已打开的块可能经过本轮放置和递归刷帧。没有完整登记的块仍需查询真实前态。
    internal bool? IsOccupied(int x, int y)
    {
        (int colSlot, int colCell) = _columnIndex[x];
        (int rowSlot, int rowCell) = _rowIndex[y];
        bool? active = null;
        if (_blocks[BufferSlot(colSlot + rowSlot)] is JungleBlock block)
            active = block.At(colCell + rowCell).HasTile;
        else if (_region._latePassIndex is { Final: { TracksActive: true } final } late && late.Owners.Contains(_geometry.GetChunkCoord(x, y)))
            active = final.Has(FinalMask.Active, x, y);
        else if (SkipOpenSky(x, y) != y) active = false;
        return active;
    }

    private Dictionary<ChunkCoord, bool>? _emptyPages;
    private Dictionary<ChunkCoord, bool>? _rootlessPages;

    // 查询本层入口。已打开的页可能已被本轮改写，局部来源的槽位与区内编号不同。
    internal int SkipOpenSky(int x, int y, bool treeGround = false)
    {
        int start = y;
        if (y < _geometry.Height)
        {
            ChunkCoord key = _geometry.GetChunkCoord(x, y);
            int slot = checked((int)key.X * _rows + key.Y);
            if (_blocks[BufferSlot(slot)] == null)
            {
                Dictionary<ChunkCoord, bool> pages = treeGround ? _rootlessPages ??= new() : _emptyPages ??= new();
                if (!pages.TryGetValue(key, out bool clear)) pages.Add(key, clear = IsOpenSky(key, treeGround));
                if (clear) start = _geometry.Height;
            }
        }
        return start;
    }

    // 固定在各自的入口版本。后续刷帧和生长会更新共享位图，不能拿较晚的活跃位判断早期支撑。
    internal (int X, int Y) SurfaceReach;
    private bool[]?[]? _surfaceSupport;

    private void RecordSurfaceSupport(long column, JungleBlock input)
    {
        _surfaceSupport ??= new bool[_slotCount / _rows][];
        if (_surfaceSupport[column] == null && SurfaceReach.Y <= _geometry.Height)
        {
            bool[] support = new bool[_geometry.Width];
            for (int x = 0; x < support.Length; x++)
            {
                int offset = x * _geometry.Height;
                for (int y = 0; y < SurfaceReach.Y; y++)
                {
                    if (!input.Tiles[offset + y].HasTile) continue;
                    support[x] = true;
                    break;
                }
            }
            _surfaceSupport[column] = support;
        }
    }

    internal bool HasSurfaceSupport(ChunkCoord key, (int Left, int Right) roots)
    {
        int origin = checked((int)_geometry.GetChunkStartX(key));
        int start = Math.Max(Math.Max(0, origin - SurfaceReach.X), roots.Left);
        int end = Math.Min(Math.Min(_settings.Width, origin + _geometry.Width + SurfaceReach.X), roots.Right);
        bool possible = key.Y != 0 || _surfaceSupport == null;
        for (int x = start; !possible && x < end;)
        {
            ChunkCoord sky = _geometry.GetChunkCoord(x, 0);
            int local = _geometry.GetLocalX(x);
            int count = Math.Min(end - x, _geometry.Width - local);
            // 缺少该版本的真实前态时不能判空，也不能为查询去构造邻页。
            possible = _surfaceSupport![sky.X] is not { } support || support.AsSpan(local, count).Contains(true) || !IsOpenSky(sky);
            x += count;
        }
        return possible;
    }

    // 只保证没有实块、墙和液体。矿脉、雪泥可能改变空格的底层类型，材质查询仍须读块。
    internal bool IsOpenSky(ChunkCoord owner, bool treeGround = false)
    {
        int height = _geometry.Height;
        bool clear = owner.Y == 0 && height == ChunkGeometry.DefaultHeight && _geometry.Width == ChunkGeometry.DefaultWidth &&
            !_settings.NotTheBees && !_settings.DontStarve &&
            _region._dunes.Value[owner].Count == 0 && !_region._surfaceCaves.Value.Contains(owner) &&
            !_region.Jungle.Frozen.ContainsKey(owner) && !_region._grass.Value.Contains(owner) &&
            !_region._desert!.Changes.ContainsKey(owner) && !_region._islands!.Changes.ContainsKey(owner) &&
            !_region._mushrooms!.Changes.ContainsKey(owner);
        if (clear)
        {
            int left = checked((int)_geometry.GetChunkStartX(owner));
            for (int x = left; clear && x < left + _geometry.Width; x++)
                clear = _region.Jungle._surface.FirstPossibleRow(x, height) == height;
        }
        if (clear)
        {
            foreach (PassLayer prior in _region.PublishedLayers)
            {
                if (prior._version >= _version) break;
                if (prior._version is ChunkGenerator.RegionalShiniesVersion or ChunkGenerator.RegionalSlushVersion or
                    ChunkGenerator.RegionalJungleMudWallsVersion) continue;
                if ((prior._version is
                    ChunkGenerator.RegionalSiltVersion or ChunkGenerator.RegionalRemoveWaterFromSandVersion or
                    ChunkGenerator.RegionalDirtRockWallRunnerVersion)) continue;
                // 只对树根寻地忽略非实体装饰。树冠净空、递归刷帧和实际投影仍用完整前态。
                if (treeGround && prior._version is ChunkGenerator.RegionalPilesVersion or ChunkGenerator.RegionalSunflowersVersion) continue;
                // 水下箱只在这一步筛水。地表箱不注水，开口排液也不能向已经证空的顶页输水。
                if (_version == ChunkGenerator.RegionalWaterChestsVersion && prior._version == ChunkGenerator.RegionalSurfaceChestsVersion &&
                    !prior.Changes.ContainsKey(owner)) continue;
                // 湖口只挖不填。水位不高于寻地起行，封边必须在水面下；已证无实体的天空页也不能传播泥草。
                if (prior._version == ChunkGenerator.RegionalLakesVersion && _region.SurfaceLow - LakesPass.SurfaceOffset >= height) continue;
                clear = !prior.NeedsInput(owner) && !prior.Changes.ContainsKey(owner) && (prior._version != ChunkGenerator.RegionalCorruptionVersion ||
                    !prior.Evil.SurfaceChanges.ContainsKey(owner));
                if (!clear) break;
            }
        }
        return clear;
    }

    public ReadOnlySpan<TileSnapshot> ReadStoneColumn(int x, int y, int count)
    {
        (int colSlot, int colCell) = _columnIndex[x];
        (int rowSlot, int rowCell) = _rowIndex[y];
        JungleBlock block = _blocks[BufferSlot(colSlot + rowSlot)] ??= LoadInput(_geometry.GetChunkCoord(x, y));
        return block.Tiles.AsSpan(colCell + rowCell, Math.Min(count, _geometry.Height - rowCell));
    }

    internal double PlantPressure((int X, int Y, int Radius) center, bool anyStyle)
    {
        (int x, int y, int radius) = center;
        bool herbs = _version == ChunkGenerator.RegionalHerbsVersion;
        int left = Math.Max(herbs ? 0 : 1, x - radius);
        int right = herbs ? Math.Min(_settings.Width, x + radius + 1) : Math.Min(_settings.Width - 2, x + radius);
        int top = Math.Max(herbs ? 4 : 1, y - radius);
        int end = Math.Min(_settings.Height - (herbs ? 4 : 2), y + radius) + (herbs ? 1 : 0);
        LatePassIndex? late = _region._latePassIndex;
        ulong[]?[]? plants = late?.PlantRows;
        double pressure = 0;
        for (int col = left; col < right; col++)
        for (int row = top; row < end;)
        {
            int limit = Math.Min(end, row + _geometry.Height - _rowIndex[row].Cell);
            // 只有完整登记过的页才允许用空位图排除。首次访问按原来的列、行顺序读取真实前态。
            bool indexed = plants != null && late!.Owners.Contains(_geometry.GetChunkCoord(col, row));
            ReadOnlySpan<TileSnapshot> column = indexed ? default : ReadStoneColumn(col, row, limit - row);
            ulong[]? words = plants?[col];
            int start = row;
            while (row < limit && (!indexed || words != null))
            {
                if (indexed)
                {
                    ulong bits = words![row >> 6] & (ulong.MaxValue << (row & 63));
                    row = (row & ~63) + BitOperations.TrailingZeroCount(bits);
                    if (bits == 0 || row >= limit) continue;
                }
                ref readonly TileSnapshot tile = ref (indexed ? ref Cell(col, row) : ref column[row - start]);
                if (herbs ? tile.TileType is >= 82 and <= 84 : tile.TileType == 227 && tile.HasTile && (anyStyle || tile.FrameX < 272))
                {
                    int dx = col - x, dy = row - y;
                    pressure += Math.Max(0, 1 - (dx * dx + dy * dy) / (double)(radius * radius));
                }
                row++;
            }
            row = limit;
        }
        return pressure;
    }

    internal void Project(ChunkGenContext ctx)
    {
        foreach ((int index, TileSnapshot tile) in ChangesFor(ctx.RegionOwner))
        {
            int x = index / ctx.Geometry.Height, y = index % ctx.Geometry.Height;
            ctx.Chunk.SetTileWithoutDirty(x, y, tile);
            if (_version == ChunkGenerator.RegionalMushroomVersion && (tile.TileType == TileID.MushroomGrass || tile.WallType == 80))
                ctx.BiomeMap[x, y] = BiomeType.Mushroom;
            if (_version is < ChunkGenerator.RegionalMarbleVersion or > ChunkGenerator.RegionalGraniteVersion) continue;
            if (tile.TileType == 367 || tile.WallType == 178) ctx.BiomeMap[x, y] = BiomeType.Marble;
            else if (tile.TileType == 368 || tile.WallType == 180) ctx.BiomeMap[x, y] = BiomeType.Granite;
        }
        ProjectWater(ctx);
    }

    public void ProjectWater(ChunkGenContext ctx)
    {
        if (Water.TryGetValue(ctx.RegionOwner, out List<(int X, int Y, int Order)>? queue))
        {
            int left = ctx.RegionStartX;
            foreach ((int x, int y, int order) in queue)
            {
                long global = ctx.GlobalX(x - left);
                if (order < ActiveLiquidLimit) ctx.Chunk.Liquids.Add(new StoredLiquid { GlobalX = global, Y = y, InitialWaveOrder = order });
                else ctx.Chunk.LiquidBuffers.Add(new StoredLiquidBuffer { GlobalX = global, Y = y, InitialWaveOrder = order });
            }
        }
    }

    // 只索引实际命中的候选和已经执行过的来源。坐标规则不创建覆盖整区的待办表。
    private HashSet<ChunkCoord>? _candidates;
    private readonly HashSet<ChunkCoord> _evaluated = new();
    private Action<IRegionalPassContext, ChunkCoord>? _applyOwner;
    internal Dictionary<ChunkCoord, ulong[]>? SlushBorders;
    internal Action<ChunkCoord, Action<int, int>>? VisitFootprint;
    // 锚点只触发尚未试画的结构。试画后按实际裁片交接，不把寻址范围当成改格。
    internal Action<Action<int, int>>? VisitAnchors;
    internal Action<Action<int, int>>? VisitSources;
    internal Rectangle PendingLiquidBounds { get; private set; }

    internal ChunkGenPipeline.InputContract Contract { get; }
    internal Predicate<ChunkCoord>? HasCandidates;
    // 仅纯裁片层提供：候选全已试画的读者只提交自己的裁片，不再取任何邻页。
    internal Predicate<ChunkCoord>? NeedsDraw;
    internal bool HasProjection(long id) => _slices.ContainsKey(id);
    internal bool NeedsProjection(long id, ChunkCoord owner) => !_slices.TryGetValue(id, out Dictionary<ChunkCoord, CandidateSlice>? slices) || slices.ContainsKey(owner);

    internal ReadOnlyMemory<byte> ReadSupport(ChunkCoord key)
    {
        (int dx, int dy) = Contract.Support;
        if (_evaluating != this || TargetSlot < 0 || Contract.Support == default || key.X < 0 || key.X >= _slotCount / _rows ||
            (uint)key.Y >= _rows || Math.Abs(key.X - TargetSlot / _rows) > dx ||
            Math.Abs(key.Y - TargetSlot % _rows) > dy)
            throw new InvalidOperationException($"Undeclared support input {key} for layer {_version}, target {TargetSlot}.");
        ChunkCoord global = new(checked(_firstChunk + key.X), key.Y);
        _region.Profile.SourceOwnerObserved?.Invoke(ChunkGenerator.RegionalGraniteVersion, global, false);
        using FoundationScope scope = new(key);
        return MudCavesToGrassPass.ReadSupport((_region, _geometry), key);
    }
    internal bool NeedsInput(ChunkCoord owner) => _applyOwner != null && !_evaluated.Contains(owner) &&
        (_candidates == null || _candidates.Contains(owner)) && (HasCandidates == null || HasCandidates(owner));

    // 只登记候选实际可能借用的有向边。同层读取和前态快照寿命共用这份声明。
    private sealed class OwnerInputs
    {
        internal readonly List<int> Sources = new();
        internal int RemainingReaders;
    }

    private Dictionary<int, OwnerInputs>? _neighbors;

    internal void DeclareNeighbor(ChunkCoord reader, ChunkCoord source)
    {
        if (Published || !Contract.ExactNeighbors || (ulong)reader.X >= (ulong)(_slotCount / _rows) ||
            (ulong)source.X >= (ulong)(_slotCount / _rows) || (uint)reader.Y >= _rows || (uint)source.Y >= _rows)
            throw new InvalidOperationException($"Invalid neighbor {reader} -> {source} for layer {_version}.");
        Contract.Check(reader, source);
        if (reader != source)
        {
            int target = checked((int)reader.X * _rows + reader.Y);
            int slot = checked((int)source.X * _rows + source.Y);
            _neighbors ??= new();
            if (!_neighbors.TryGetValue(target, out OwnerInputs? inputs)) _neighbors.Add(target, inputs = new());
            if (!inputs.Sources.Contains(slot))
            {
                inputs.Sources.Add(slot);
                if (!_neighbors.TryGetValue(slot, out OwnerInputs? borrowed)) _neighbors.Add(slot, borrowed = new());
                borrowed.RemainingReaders++;
            }
        }
    }

    // 候选只做坐标计算。HasCandidates在设置TargetSlot前也会被前态快照的读者计数调用。
    internal IEnumerable<(int X, long Band, int Seed)> IntersectingBands(ChunkCoord owner, (int Spacing, int Separation, int Reach) bounds)
    {
        int start = checked((int)_geometry.GetChunkStartX(owner));
        long left = checked(RegionOriginX + start);
        long first = ChunkGeometry.FloorDiv(left - bounds.Reach, bounds.Spacing);
        long last = ChunkGeometry.FloorDiv(left + _geometry.Width - 1 + bounds.Reach, bounds.Spacing);
        for (long band = first; band <= last; band++)
        {
            ChunkRandomState key = new(_settings.Seed, band);
            int offset = key.HashRange(_version, 0, 0, bounds.Spacing - bounds.Separation + 1) + bounds.Separation / 2;
            Int128 x = (Int128)band * bounds.Spacing + offset - RegionOriginX;
            if (x < 0 || x >= _settings.Width) continue;
            long delta = (long)x - start;
            if (delta >= -bounds.Reach && delta < _geometry.Width + bounds.Reach)
                yield return ((int)x, band, key.HashRange(_version, 1, 0, int.MaxValue));
        }
    }

    // 同一候选只试画一次。保存未投影的稀疏裁片，不把邻块工作页发布为本层输出。
    private readonly record struct CandidateSlice((int Index, TileSnapshot Tile)[] Edits, List<(int X, int Y)>? Water);
    private readonly Dictionary<long, Dictionary<ChunkCoord, CandidateSlice>> _slices = new();
    internal Dictionary<ChunkCoord, List<(int X, int Y)>>? TrialWater { get; private protected set; }

    // 带中心对齐全球区块边界。旧区两侧重建同一带的完整泊松序列，再按锚点归属裁剪，不能各自补足。
    internal readonly record struct SourceBand(long Index, int Left);

    internal Action<SourceBand>? DrawBoundary;
    internal (int HalfWidth, int RightOverhang)? BoundaryColumns;
    private int _cleanupLiquidEvents;

    // 草化只继承清理的入队数。缺失的试画止于清理层，不能用草化的 Cell 连带生成陶罐和熔炉。
    internal int ReadCleanupLiquidEvents()
    {
        if (_version != ChunkGenerator.RegionalSpreadingGrassVersion || Published)
            throw new InvalidOperationException($"Invalid cleanup consumer {_version}.");
        ChunkGenPipeline.RequirePlan(_region, _version);
        PassLayer cleanup = _region.RequireLayer(ChunkGenerator.RegionalQuickCleanupVersion);
        int last = _slotCount / _rows;
        int row = _geometry.GetChunkCoord(0, _region.WorldLayers.Surface).Y;
        for (int band = 0; !cleanup._drawsComplete && band <= last; band++)
        {
            if (cleanup.HasProjection(band)) continue;
            ChunkCoord owner = new(Math.Min(band, last - 1), row);
            JungleBlock block = cleanup.ReadOwnerInputBefore(owner, (cleanup._version, owner));
            cleanup.MaterializeOwner(owner, (block, null));
            OwnerInput cached = _region.OwnerInputs[owner];
            if (cached.Block == null && _region.AcceptsOwnerInputs)
                (cached.Version, cached.Block) = (cleanup._version, block);
        }
        return cleanup._cleanupLiquidEvents;
    }

    // 只登记稀疏起点与其可能写入的矩形。一个起点只试画一次，邻块按同一顺序消费裁片。
    internal readonly record struct Site(Rectangle Bounds, int Seed, Action Draw);

    // 有序候选限于当前锚点的读写带。工作页沿用唯一的owner缓存，不另外复制图格。
    private readonly List<ChunkCoord> _eventOwners = new();
    internal IReadOnlyList<ChunkCoord> EventOwners => _eventOwners;

    internal void BindEvents()
    {
        // 地狱、双邪恶和地牢只保留母本本层的液体副作用，不提前执行后续开口排液。
        if (_version is not (ChunkGenerator.RegionalUnderworldVersion or ChunkGenerator.RegionalCorruptionVersion or
            ChunkGenerator.RegionalDungeonVersion or ChunkGenerator.RegionalFinalCleanupVersion)) this.ReleaseUnsupportedLiquids();
        // 队列与早晚索引都依赖实际改格。一次冻结，后继只重放自己拥有的裁片。
        foreach (ChunkCoord owner in _eventOwners)
        {
            JungleBlock block = _region.OwnerInputs[owner].Block!;
            if (block.Modified.Count == 0) continue;
            Changes.Add(owner, FreezeEdits(owner, block));
        }
        _eventOwners.Clear();
        _blocks = [];
        TargetSlot = -1;
        EventFirstSlot = null;
        FinishPlanState();
        _region.RegisterSource(this, ordered: true);
        Published = true;
    }

    private void FinishPlanState()
    {
        if ((_version is >= ChunkGenerator.RegionalBuriedChestsVersion and <= ChunkGenerator.RegionalPilesVersion || _version >= ChunkGenerator.RegionalVinesVersion) && LastMaterialMerge is Edge merged)
            _region.InitialMerge = ((merged & Edge.Up) != 0, (merged & Edge.Down) != 0, (merged & Edge.Left) != 0, (merged & Edge.Right) != 0);
        if (_version >= ChunkGenerator.RegionalSpiderCavesVersion && _version <= ChunkGenerator.RegionalCaveWallsVersion)
            _region.CaveCounts = (Caves._caveCount, Caves._caveLimit, Caves._caveRock, Caves._caveIce, Caves._caveSand, Caves._caveLava, Caves._caveShroom);
        if (_isFinalLayer)
        {
            _region.TrialBlocks.Clear();
            if (_version == ChunkGenerator.GeneratorVersion)
            {
                lock (_region.Jungle._clumpInputs)
                {
                    foreach (ChunkCoord owner in _region.Jungle.Frozen.Keys) _region.Jungle._blocks.Remove(owner);
                }
            }
            foreach (OwnerInput input in _region.OwnerInputs.Values) input.Block = null;
            if (_region[ChunkGenerator.RegionalUnderworldVersion] is { } underworld)
                underworld.LiquidSources.PendingSettleRows = null;
        }
    }

    internal void BindSites(List<Site> sites, bool resolveAnchors = false)
    {
        // 开口排液可沿竖井落到底部，并向两侧各走一页；须把落点也登记给目标块。
        bool release = _version is ChunkGenerator.RegionalIceVersion or ChunkGenerator.RegionalJungleChestsPlacementVersion or ChunkGenerator.RegionalWaterChestsVersion
            or ChunkGenerator.RegionalTempleVersion or ChunkGenerator.RegionalFloatingIslandHousesVersion;
        if (_version is ChunkGenerator.RegionalShimmerVersion or ChunkGenerator.RegionalHivesVersion)
            foreach (Site site in sites)
                PendingLiquidBounds = PendingLiquidBounds.IsEmpty ? site.Bounds : Rectangle.Union(PendingLiquidBounds, site.Bounds);
        Dictionary<ChunkCoord, List<int>> byOwner = new();
        Rectangle limits = new(0, 0, _settings.Width, _settings.Height);
        for (int id = 0; id < sites.Count; id++)
        {
            Rectangle area = sites[id].Bounds;
            if (release) area = new Rectangle(area.X - _geometry.Width, 0, area.Width + 2 * _geometry.Width, limits.Height);
            area = Rectangle.Intersect(limits, area);
            if (area.IsEmpty) continue;
            ChunkCoord first = _geometry.GetChunkCoord(area.Left, area.Top);
            ChunkCoord last = _geometry.GetChunkCoord(area.Right - 1, area.Bottom - 1);
            for (long x = first.X; x <= last.X; x++)
            for (int y = first.Y; y <= last.Y; y++)
            {
                ChunkCoord owner = new(x, y);
                if (!byOwner.TryGetValue(owner, out List<int>? ids)) byOwner.Add(owner, ids = new());
                ids.Add(id);
            }
        }
        if (resolveAnchors)
        {
            VisitAnchors = visit =>
            {
                for (int id = 0; id < sites.Count; id++)
                {
                    if (HasProjection(id)) continue;
                    Rectangle bounds = Rectangle.Intersect(limits, sites[id].Bounds);
                    if (!bounds.IsEmpty) visit(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                }
            };
        }
        HasCandidates = owner =>
        {
            bool needed = false;
            foreach (int id in byOwner[owner]) needed |= NeedsProjection(id, owner);
            return needed;
        };
        NeedsDraw = owner =>
        {
            bool pending = false;
            foreach (int id in byOwner[owner]) pending |= !HasProjection(id);
            return pending;
        };
        VisitFootprint = (owner, visit) =>
        {
            Rectangle page = new(checked((int)_geometry.GetChunkStartX(owner)), _geometry.GetChunkStartY(owner), _geometry.Width, _geometry.Height);
            foreach (int id in byOwner[owner])
            {
                if (HasProjection(id)) continue;
                Rectangle part = Rectangle.Intersect(page, sites[id].Bounds);
                for (int x = part.Left; x < part.Right; x++)
                for (int y = part.Top; y < part.Bottom; y++) visit(x, y);
            }
        };
        BindSource(new HashSet<ChunkCoord>(byOwner.Keys), (_, owner) =>
        {
            foreach (int id in byOwner[owner])
            {
                if (HasProjection(id)) continue;
                Site site = sites[id];
                _random = new Random(site.Seed);
                _mergeEdges = default;
                PrepareCandidate(id, () =>
                {
                    site.Draw();
                    if (release) this.ReleaseUnsupportedLiquids();
                });
                foreach (ChunkCoord target in _slices[id].Keys)
                    if (!byOwner.TryGetValue(target, out List<int>? ids) || !ids.Contains(id))
                        throw new InvalidOperationException($"Layer {_version} site {id} exceeded its footprint at {target}.");
            }
            if (!_drawsComplete && _slices.Count == sites.Count)
            {
                PendingLiquidBounds = default;
                VisitAnchors = null;
                _drawsComplete = true;
                _sources.Clear();
            }
            foreach (int id in byOwner[owner]) CommitCandidate(id, owner);
        });
    }

    internal void BindColumns((int Reach, int Top, int Bottom) bounds, Action<SourceBand> draw)
    {
        Action<SourceBand>? remaining = draw;
        int half = _geometry.Width / 2;
        // 海岸、清理及末段装饰在试画内结算开口。水平探查沿用一块上限，竖向可落到底部。
        bool release = _version is ChunkGenerator.RegionalSurfaceChestsVersion or ChunkGenerator.RegionalSpiderCavesVersion
            or ChunkGenerator.RegionalCaveWallsVersion or ChunkGenerator.RegionalQuickCleanupVersion or ChunkGenerator.RegionalTrapsVersion
            or >= ChunkGenerator.RegionalCactusPalmCoralVersion;
        int reach = bounds.Reach + (release ? _geometry.Width : 0);
        int extra = (reach + half - 1) / _geometry.Width;
        int last = _slotCount / _rows;
        // 交界位于一页中部，边带裁片须完全落在这一列。两侧都试画后才能取走它。
        bool sharedBoundary = DrawBoundary != null;
        if (sharedBoundary && (extra != 0 || release)) throw new InvalidOperationException($"Invalid shared boundary in {_version}.");
        // 已试画且没有本块裁片的带不再借入前态。未试画时保守地保留读者，不能按先访问的目标裁掉候选。
        HasCandidates = owner =>
        {
            int top = _geometry.GetChunkStartY(owner);
            bool needed = false;
            if (release || top < bounds.Bottom && top + _geometry.Height > bounds.Top)
            {
                needed = sharedBoundary && NeedsProjection(~owner.X, owner);
                for (long col = Math.Max(0, owner.X - extra); col <= Math.Min(last, owner.X + 1 + extra); col++)
                {
                    if (!NeedsProjection(col, owner)) continue;
                    needed = true;
                    break;
                }
            }
            return needed;
        };
        NeedsDraw = owner =>
        {
            for (long col = Math.Max(0, owner.X - extra); col <= Math.Min(last, owner.X + 1 + extra); col++)
                if (!_slices.ContainsKey(col)) return true;
            return false;
        };
        BindSource(null, (_, owner) =>
        {
            // 先按同一前态试画全部相交来源，再按全局带序提交，防止首个目标的本层编辑污染下一带。
            int first = Math.Max(0, (int)owner.X - extra), end = Math.Min(last, (int)owner.X + 1 + extra);
            for (int col = first; col <= end; col++)
            {
                if (_slices.ContainsKey(col)) continue;
                SourceBand band = new(checked(_firstChunk + col), checked((int)_geometry.GetChunkStartX(new ChunkCoord(col, 0))) - half);
                if (sharedBoundary)
                {
                    for (int edge = Math.Max(0, col - 1); edge <= Math.Min(last - 1, col); edge++)
                    {
                        if (_slices.ContainsKey(~edge)) continue;
                        SourceBand boundary = new(checked(_firstChunk + edge), checked((int)_geometry.GetChunkStartX(new ChunkCoord(edge, 0))) + half);
                        ChunkRandomState edgeDomain = new(_settings.Seed, boundary.Index);
                        _random = new Random(edgeDomain.HashRange(_version, 1, 0, int.MaxValue));
                        _mergeEdges = default;
                        PrepareCandidate(~edge, () => DrawBoundary!(boundary));
                    }
                }
                ChunkRandomState domain = new(_settings.Seed, band.Index);
                _random = new Random(domain.HashRange(_version, 0, 0, int.MaxValue));
                _mergeEdges = default;
                PrepareCandidate(col, () =>
                {
                    if (sharedBoundary)
                    {
                        if (col > 0) BorrowBoundary(col - 1);
                        if (col < last) BorrowBoundary(col);
                    }
                    remaining!(band);
                    if (release)
                    {
                        LiquidSources.SpillBounds = (band.Left - reach, band.Left + _geometry.Width - 1 + reach);
                        this.ReleaseUnsupportedLiquids();
                        LiquidSources.SpillBounds = null;
                    }
                });
                // 仅剩裁片待提交时不再持有试画闭包及其索引。此时任何目标都不需要读本层前态。
                if (_slices.Count == last + 1 + (sharedBoundary ? last : 0))
                {
                    _drawsComplete = true;
                    remaining = null;
                    DrawBoundary = null;
                    _sources.Clear();
                }
            }
            if (sharedBoundary) CommitCandidate(~owner.X, owner);
            for (int col = first; col <= end; col++) CommitCandidate(col, owner);
        });
    }

    // 声明了只读写带内列的来源，试画页只需复制相交列。裁片仍只收集实际写入的格子。
    private JungleBlock RentTrialPage(JungleBlock source, long column)
    {
        JungleBlock page = _region.TrialBlocks.TryPop(out JungleBlock? spare) ? spare : new(trial: true);
        int width = _geometry.Width;
        int first = 0, end = width;
        if (BoundaryColumns is { } band)
        {
            bool edge = TrialId < 0;
            int center = checked((int)((edge ? ~TrialId : TrialId) - column) * width) + (edge ? width / 2 : 0);
            int radius = edge ? band.HalfWidth : width / 2 - band.HalfWidth;
            first = Math.Clamp(center - radius, 0, width);
            end = Math.Clamp(center + radius + band.RightOverhang, 0, width);
        }
        int index = first * _geometry.Height;
        source.Tiles.AsSpan(index, (end - first) * _geometry.Height).CopyTo(page.Tiles.AsSpan(index));
        return page;
    }

    // 仅在空白试画页上叠加交界的前态。图格、刷帧和入队仍由原裁片提交一次。
    private void BorrowBoundary(int column)
    {
        foreach ((ChunkCoord owner, CandidateSlice slice) in _slices[~column])
        {
            if (owner.X != column) throw new InvalidOperationException($"Boundary {column} escaped to {owner} in {_version}.");
            int buffer = BufferSlot(column * _rows + owner.Y);
            JungleBlock block = _blocks[buffer] ??= LoadInput(owner);
            if (!block.IsTrial)
            {
                if (BorrowedInputs != null) BorrowedInputs[buffer] = block;
                _blocks[buffer] = block = RentTrialPage(block, column);
            }
            foreach ((int index, TileSnapshot tile) in slice.Edits) block.Tiles[index] = tile;
        }
    }

    internal void ProjectCandidate(long id, Action draw)
    {
        if (!_slices.ContainsKey(id)) PrepareCandidate(id, draw);
        CommitCandidate(id, new ChunkCoord(TargetSlot / _rows, TargetSlot % _rows));
    }

    internal long TrialId { get; private set; }

    private void PrepareCandidate(long id, Action draw)
    {
        ChunkCoord owner = new(TargetSlot / _rows, TargetSlot % _rows);
        Dictionary<ChunkCoord, CandidateSlice> slices = new();
        int middle = _blocks.Length >> 1;
        JungleBlock target = _blocks[middle]!;
        if (_version is ChunkGenerator.RegionalCaveWallsVersion or ChunkGenerator.RegionalSpiderCavesVersion or ChunkGenerator.RegionalQuickCleanupVersion or ChunkGenerator.RegionalPotsVersion)
            BorrowedInputs ??= new JungleBlock?[_blocks.Length];
        TrialId = id;
        _blocks[middle] = RentTrialPage(target, owner.X);
        // 邻页的CheckingLiquid和入队事件必须随同一裁片交接，不能由首个试画者决定归属。
        TrialWater = new();
        draw();
        (int rx, int ry) = SourceRadius!.Value;
        int stride = 2 * ry + 1;
        for (int slot = 0; slot < _blocks.Length; slot++)
        {
            if (_blocks[slot] is not { IsTrial: true } block) continue;
            // 只读历史页可留给下一个来源，生命周期仍由本次MaterializeOwner的NeighborSlots截止。
            if (BorrowedInputs != null && BorrowedInputs[slot] == null && slot != middle && block.Modified.Count == 0) continue;
            if (block.Modified.Count > 0)
            {
                ChunkCoord destination = new(owner.X + slot / stride - rx, owner.Y + slot % stride - ry);
                (int, TileSnapshot)[] entries = GC.AllocateUninitializedArray<(int, TileSnapshot)>(block.Modified.Count);
                for (int i = 0; i < entries.Length; i++)
                {
                    int index = block.Modified[i];
                    entries[i] = (index, block.At(index));
                }
                slices.Add(destination, new CandidateSlice(entries, TrialWater.GetValueOrDefault(destination)));
            }
            _blocks[slot] = BorrowedInputs?[slot];
            if (BorrowedInputs != null) BorrowedInputs[slot] = null;
            block.ResetTrial();
            if (_region.TrialBlocks.Count < MaxTrialBlocks) _region.TrialBlocks.Push(block);
        }
        // 刷帧可仅入队而未改格，仍要按事件所在页提交一次。
        foreach ((ChunkCoord destination, List<(int X, int Y)> events) in TrialWater)
        {
            if (events.Count == 0) continue;
            slices.TryAdd(destination, new CandidateSlice([], events));
            // 试画一次即确定事件数；裁片交给哪个目标、何时提交都不再改变总量。
            if (_version == ChunkGenerator.RegionalQuickCleanupVersion) _cleanupLiquidEvents += events.Count;
        }
        TrialWater = null;
        _blocks[middle] = target;
        _slices.Add(id, slices);
    }

    private void CommitCandidate(long id, ChunkCoord owner)
    {
        Dictionary<ChunkCoord, CandidateSlice> slices = _slices[id];
        if (slices.Remove(owner, out CandidateSlice slice))
        {
            if (slice.Water is { } water)
            {
                if (!Water.TryGetValue(owner, out List<(int X, int Y, int Order)>? queue)) Water.Add(owner, queue = new());
                foreach ((int x, int y) in water) queue.Add((x, y, LiquidCount++));
            }
            JungleBlock block = _blocks[_blocks.Length >> 1]!;
            foreach ((int index, TileSnapshot tile) in slice.Edits)
            {
                block.Tiles[index] = tile;
                if (block.Dirty[index]) continue;
                block.Dirty[index] = true;
                block.Modified.Add(index);
            }
        }
    }

    internal void BindSource(HashSet<ChunkCoord>? candidates, Action<IRegionalPassContext, ChunkCoord> applyOwner)
    {
        if (Published || _applyOwner != null) throw new InvalidOperationException($"Duplicate terrain source {_version}.");
        if (LoadedSlots.Count != 0) throw new InvalidOperationException($"Unreleased input in source {_version}.");
        if (Contract.ExactNeighbors)
        {
            // 发布时必须能确定全部读者。只消除已有候选的层不重复登记足迹。
            if (candidates == null || HasCandidates != null || (VisitFootprint == null) != Contract.ExistingCandidatesOnly)
                throw new InvalidOperationException($"Missing owner footprints for layer {_version}.");
            if (_neighbors != null)
            {
                foreach ((int reader, OwnerInputs inputs) in _neighbors)
                    if (inputs.Sources.Count != 0 && !candidates.Contains(new ChunkCoord(reader / _rows, reader % _rows)))
                        throw new InvalidOperationException($"Undeclared reader {reader} for layer {_version}.");
            }
        }
        _candidates = candidates;
        _applyOwner = applyOwner;
        _region.RegisterSource(this);
        Published = true;
    }

    // 已求值的来源由Changes提供准确改格，其余仅向索引提交候选，不取图格前态。
    internal void VisitCandidates(Action<int, int>? visit, Action<int, int>? wet = null)
    {
        // 试画完但尚未提交的格子也属于候选；仅提交坐标，最终材料由消费者按版本读取。
        foreach (Dictionary<ChunkCoord, CandidateSlice> pending in _slices.Values)
        foreach ((ChunkCoord owner, CandidateSlice slice) in pending)
        {
            if (_evaluated.Contains(owner)) continue;
            int left = checked((int)_geometry.GetChunkStartX(owner)), top = _geometry.GetChunkStartY(owner);
            foreach ((int index, TileSnapshot tile) in slice.Edits)
            {
                int x = left + index / _geometry.Height, y = top + index % _geometry.Height;
                visit?.Invoke(x, y);
                if (tile.LiquidAmount != 0) wet?.Invoke(x, y);
            }
        }
        // 湿列只取实际含液格；尚未试画时仍保留可能的落点，由读者按前态复核。
        if (_candidates != null && VisitFootprint != null)
        {
            foreach (ChunkCoord owner in _candidates)
            {
                if (_evaluated.Contains(owner)) continue;
                if (visit != null) VisitFootprint(owner, visit);
                if (!_drawsComplete && wet != null) VisitFootprint(owner, wet);
            }
        }
        else if (visit != null && VisitSources != null)
        {
            VisitSources((x, y) =>
            {
                if (!_evaluated.Contains(_geometry.GetChunkCoord(x, y))) visit(x, y);
            });
        }
    }

    // 顺序推进时请求块已包含全部前置写入，无需回到丛林输入重新生成。
    internal void MaterializeTarget(ChunkGenContext context)
    {
        ChunkGenPipeline.RequireInput(context, _version);
        if (context.Region != _region) throw new InvalidOperationException($"Foreign region for layer {_version}.");
        ChunkCoord owner = context.RegionOwner;
        if (NeedsInput(owner))
        {
            if (!_region.OwnerInputs.TryGetValue(owner, out OwnerInput? cached)) _region.OwnerInputs.Add(owner, cached = new());
            JungleBlock block = cached.Block != null && cached.Version < _version ? cached.Block : new JungleBlock();
            if (block.Modified.Count != 0)
            {
                block.Dirty.SetAll(false);
                block.Modified.Clear();
            }
            block.MaterialsBefore = _version;
            TileSnapshot[] tiles = context.Chunk.GenerationTiles;
            for (int x = 0; x < _geometry.Width; x++)
            for (int y = 0; y < _geometry.Height; y++)
                block.Tiles[x * _geometry.Height + y] = tiles[y * _geometry.Width + x];
            MaterializeOwner(owner, (block, null));
            if ((cached.Block == null || cached.Version < _version) && _region.AcceptsOwnerInputs)
                (cached.Version, cached.Block) = (_version, block);
        }
    }

    // 只在仍有相邻消费者时保留本层写入前的连续段。后继可以立即独占并改写工作块。
    private readonly Dictionary<int, (JungleBlock.Snapshot Snapshot, int Readers)> _sources = new();
    private readonly List<int> _expiredSources = new();
    private bool _drawsComplete;
    // 跨页试画与嵌套的前态生产者共用页池。回收上限至少容纳一条来源带覆盖的两列，
    // 否则生产者归还时会丢掉外层刚复用的页，下一条带又得逐页分配。
    private int MaxTrialBlocks => Math.Max(3 * 3 - 1, 2 * _rows);

    private JungleBlock.Snapshot? MaterializeOwner(ChunkCoord owner, (JungleBlock Block, JungleBlock.Snapshot? Frozen) page)
    {
        (JungleBlock input, JungleBlock.Snapshot? frozen) = page;
        if (TargetSlot >= 0 || !Published)
            throw new InvalidOperationException($"Cannot reenter terrain source {_version} at {owner}.");
        if (NeedsInput(owner))
        {
            int slot = checked((int)owner.X * _rows + owner.Y);
            _evaluated.Add(owner);
            ChunkCoord global = new(checked(_firstChunk + owner.X), owner.Y);
            _region.BatchInputRead?.Invoke(_version, global);
            _region.Profile.SourceOwnerObserved?.Invoke(_version, global, false);
            ObserveOwnerInput(owner, input);
            if (owner.Y == 1 && SurfaceReach.Y > 0) RecordSurfaceSupport(owner.X, input);
            if (SourceRadius is { } extent)
            {
                TargetSlot = slot;
                if (_blocks.Length == 0) _blocks = new JungleBlock?[(2 * extent.X + 1) * (2 * extent.Y + 1)];
            }
            _blocks[BufferSlot(slot)] = input;
            // 同一工作页连续穿过无改格的坐标层时只编码一次；读者数和归还时机仍逐层独立。
            int readers = !_drawsComplete && SourceRadius is { } radius && radius != default ? AdvanceSources(owner) : 0;
            if (readers > 0)
            {
                frozen ??= _region.SnapshotEncoder.Freeze(input.Tiles);
                _sources.Add(TargetSlot, (frozen.Value, readers));
            }
            // 延迟裁片只继承发布时的队列起点。当前块的入队和容量消耗不能推进另一块或下一层。
            int inheritedLiquidCount = LiquidCount;
            PassLayer? consumer = _evaluating;
            _evaluating = this;
            try
            {
                _applyOwner!(this, owner);
            }
            finally
            {
                _evaluating = consumer;
                LiquidCount = inheritedLiquidCount;
            }
            foreach (int neighbor in NeighborSlots)
            {
                if (_blocks[neighbor] is { IsTrial: true } trial && _region.AcceptsOwnerInputs && _region.TrialBlocks.Count < MaxTrialBlocks)
                {
                    trial.ResetTrial();
                    _region.TrialBlocks.Push(trial);
                }
                _blocks[neighbor] = null;
            }
            NeighborSlots.Clear();
            foreach (int expired in _expiredSources) _sources.Remove(expired);
            _expiredSources.Clear();
            if (FinishOwnerEdits(owner) is { } edits)
            {
                Changes.Add(owner, edits);
                frozen = null;
            }
            TargetSlot = -1;
            input.Dirty.SetAll(false);
            input.Modified.Clear();
            if (_evaluated.Count == (_candidates?.Count ?? _slotCount))
            {
                _evaluated.Clear();
                _candidates = null;
                _neighbors = null;
                HasCandidates = null;
                NeedsDraw = null;
                VisitAnchors = null;
                VisitSources = null;
                _applyOwner = null;
                VisitFootprint = null;
                _blocks = Array.Empty<JungleBlock?>();
            }
        }
        return frozen;
    }

    private int AdvanceSources(ChunkCoord owner)
    {
        (int X, int Y) range = SourceRadius!.Value;
        int readers = 0;
        if (Contract.ExactNeighbors)
        {
            if (_neighbors != null && _neighbors.TryGetValue(TargetSlot, out OwnerInputs? inputs))
            {
                readers = inputs.RemainingReaders;
                foreach (int slot in inputs.Sources)
                {
                    _neighbors[slot].RemainingReaders--;
                    Consume(slot);
                }
            }
        }
        else
        {
            int left = Math.Max(0, (int)owner.X - range.X), right = Math.Min(_slotCount / _rows - 1, (int)owner.X + range.X);
            int top = Math.Max(0, owner.Y - range.Y), bottom = Math.Min(_rows - 1, owner.Y + range.Y);
            bool mayRead = NeedsDraw == null;
            for (int x = left; x <= right; x++)
            for (int y = top; y <= bottom; y++)
            {
                ChunkCoord neighbor = new(x, y);
                if (!NeedsInput(neighbor))
                {
                    Consume(x * _rows + y);
                    continue;
                }
                readers++;
                if (!mayRead) mayRead = NeedsDraw!(neighbor);
            }
            // 若仍可能试画，保留完整读者计数；已投影的邻块也会按原次序归还读者。
            if (!mayRead) readers = 0;
        }

        void Consume(int slot)
        {
            if (_sources.TryGetValue(slot, out (JungleBlock.Snapshot Snapshot, int Readers) source))
            {
                if (source.Readers == 1) _expiredSources.Add(slot);
                else _sources[slot] = (source.Snapshot, source.Readers - 1);
            }
        }
        return readers;
    }

    public bool Published { get; private set; }
    public ReadOnlySpan<(int Index, TileSnapshot Tile)> ChangesFor(ChunkCoord owner) => Changes.GetValueOrDefault(owner);

    internal Random? DecorationRandom;
    internal readonly List<int> NeighborSlots = new();

    protected internal override JungleBlock LoadInput(ChunkCoord key)
    {
        JungleBlock block;
        if (PlanningEvents)
        {
            // 同一生成锁内只有当前计划能取回自己的工作页；较早层回读不可借走未发布的结果。
            ChunkCoord center = new(TargetSlot / _rows, 0);
            if (_region.OwnerInputs.TryGetValue(key, out OwnerInput? active) && active.Version == _version && active.Block != null)
            {
                Contract.Check(center, key);
                block = active.Block;
            }
            else
            {
                block = ReadOwnerInputBefore(key, (_version, center));
                ObserveOwnerInput(key, block);
                OwnerInput cached = _region.OwnerInputs[key];
                (cached.Version, cached.Block) = (_version, block);
                _eventOwners.Add(key);
            }
        }
        else block = ReadOwnerInputBefore(key, (_version, null));
        if (!PlanningEvents && TargetSlot >= 0)
        {
            int slot = checked((int)key.X * _rows + key.Y);
            NeighborSlots.Add(BufferSlot(slot));
            OwnerInput input = _region.OwnerInputs[key];
            if (input.Block == null && _region.AcceptsOwnerInputs && !block.IsTrial)
                (input.Version, input.Block) = (_version - 1, block);
        }
        return block;
    }

    private void ObserveOwnerInput(ChunkCoord key, JungleBlock block)
    {
        if (_region._decorationCandidates is { } candidates && _version <= ChunkGenerator.RegionalSpreadingGrassVersion)
            candidates.ObserveInput(key, block);
        // 回读更早的层不能把历史材料登记成当前候选。
        if (_version >= ChunkGenerator.RegionalLivingTreesVersion && _region._latePassIndex is { } latePass && latePass.Owners.Add(key))
            WeedsPass.ObserveOwner(this, (key, block));
    }

    // 候选只允许询问对应格的泥墙位，不向建计划阶段交出整块图格。
    internal bool ReadCandidateWall(int x, int y)
    {
        ChunkGenPipeline.RequirePlan(_region, _version);
        if (!Contract.DirtWallCandidates || Published ||
            (uint)x >= _settings.Width || (uint)y >= _region.WorldLayers.Surface)
            throw new InvalidOperationException($"Invalid wall candidate ({x},{y}) for layer {_version}.");
        ChunkCoord key = _geometry.GetChunkCoord(x, y);
        // 同一页的后续候选可以直接读已推进到本层入口的工作页，不能借历史版本的装饰位。
        _region.OwnerInputs.TryGetValue(key, out OwnerInput? input);
        JungleBlock? block = input?.Block;
        if (input == null || block == null || input.Version != _version - 1 || block.MaterialsBefore != _version)
        {
            block = ReadOwnerInputBefore(key, (_version, null), wallCandidate: true);
            ObserveOwnerInput(key, block);
            input = _region.OwnerInputs[key];
            if (_region.AcceptsOwnerInputs && input.Block == null) (input.Version, input.Block) = (_version - 1, block);
        }
        return block.Tiles[_geometry.GetLocalX(x) * _geometry.Height + _geometry.GetLocalY(y)].WallType == WallID.DirtUnsafe;
    }

    internal ReadOnlySpan<TileSnapshot> BorrowOwnerInput(ChunkCoord key, ChunkGenContext target)
    {
        if (target.Region != _region || !Published || _version != ChunkGenerator.RegionalSlushVersion)
            throw new InvalidOperationException($"Invalid projection borrow for layer {_version} at {key}.");
        ChunkGenPipeline.RequireInput(target, _version).Check(key);
        JungleBlock block = ReadOwnerInputBefore(key, (_version, target.RegionOwner));
        if (_region.AcceptsOwnerInputs)
        {
            OwnerInput input = _region.OwnerInputs[key];
            if (input.Block == null) (input.Version, input.Block) = (_version - 1, block);
        }
        return block.Tiles;
    }

    // 神庙的房间和祭坛位置必须先于陈设发布。选址和取样都绑定布局锚点，不能借用当前视图的中心。
    internal ReadOnlySpan<TileSnapshot> ReadTempleInput(ChunkCoord center, ChunkCoord key)
    {
        if (Published || _version != ChunkGenerator.RegionalJungleTempleVersion)
            throw new InvalidOperationException($"Invalid temple input for layer {_version} at {key}.");
        ChunkGenPipeline.RequirePlan(_region, _version);
        JungleBlock block = ReadOwnerInputBefore(key, (_version, center));
        if (_region.AcceptsOwnerInputs)
        {
            // 回读早期版本时不能覆盖已经推进的输入块。
            OwnerInput input = _region.OwnerInputs[key];
            if (input.Block == null) (input.Version, input.Block) = (_version - 1, block);
        }
        return block.Tiles;
    }

    // 落沙只借已发布的海岸输出。中心由管线正在执行的材料块决定，借出的可写块不离开本层。
    internal sealed class SandColumn
    {
        private readonly PassLayer _coast;
        private readonly long _column;
        private readonly Dictionary<ChunkCoord, JungleBlock> _sources = new();
        // 两遍滑沙只交替读当前列与落点列，连续行在同一借页内直接寻址。
        private readonly (int X, int Top, int Offset, TileSnapshot[]? Tiles)[] _columns = new (int, int, int, TileSnapshot[]?)[2];
        private bool _finished;

        internal SandColumn(PassLayer coast)
        {
            _column = MaterialPass.SandOwner(coast._region).X;
            if (!coast.Published || coast._version != ChunkGenerator.RegionalBeachesVersion ||
                coast._region[coast._version] != coast)
                throw new InvalidOperationException($"Invalid sand input after {coast._version}.");
            _coast = coast;
        }

        internal TileSnapshot Read(int x, int y)
        {
            ChunkGeometry geometry = _coast._geometry;
            ref (int X, int Top, int Offset, TileSnapshot[]? Tiles) cached = ref _columns[x & 1];
            if (cached.X == x && (uint)(y - cached.Top) < geometry.Height && cached.Tiles != null &&
                (uint)y < _coast._settings.Height && MaterialPass.SandOwner(_coast._region).X == _column)
                return cached.Tiles[cached.Offset + y];
            ChunkCoord key = geometry.GetChunkCoord(x, y);
            if (_finished || MaterialPass.SandOwner(_coast._region).X != _column || Math.Abs(key.X - _column) > 1 ||
                (uint)x >= _coast._settings.Width || (uint)y >= _coast._settings.Height)
                throw new InvalidOperationException($"Invalid sand source {key} for column {_column}.");
            if (!_sources.TryGetValue(key, out JungleBlock? block))
            {
                block = _coast.ReadOwnerInputBefore(key, (ChunkGenerator.RegionalGemsVersion, null));
                _sources.Add(key, block);
            }
            int top = geometry.GetChunkStartY(key);
            cached = (x, top, geometry.GetLocalX(x) * geometry.Height - top, block.Tiles);
            return cached.Tiles[cached.Offset + y];
        }

        internal void Finish()
        {
            RegionalTerrain region = _coast._region;
            if (_finished || MaterialPass.SandOwner(region).X != _column)
                throw new InvalidOperationException($"Invalid return of sand column {_column}.");
            foreach ((ChunkCoord owner, JungleBlock block) in _sources)
            {
                OwnerInput input = region.OwnerInputs[owner];
                if (input.Block == null && region.AcceptsOwnerInputs)
                    (input.Version, input.Block) = (_coast._version, block);
            }
            _sources.Clear();
            Array.Clear(_columns);
            _finished = true;
        }
    }

    // 只借上一已发布层的结果。当前材料及后继永远不能进入自己的邻域前态。
    internal TileSnapshot[] ReadMaterialSource(ChunkCoord key, ChunkTerrainPass.Bound consumer)
    {
        if (!Published || consumer.Previous != _version || consumer.Before <= _version || consumer.Radius == 0)
            throw new InvalidOperationException($"Invalid material input {consumer.Name} after {_version}.");
        return ReadOwnerInputBefore(key, (consumer.Before, null), until: consumer).Tiles;
    }

    private JungleBlock ReadOwnerInputBefore(ChunkCoord key, (int Version, ChunkCoord? Center) request, bool wallCandidate = false,
        ChunkTerrainPass.Bound? until = null)
    {
        int version = request.Version;
        if (until == null && version != _version && !(Published && _version == ChunkGenerator.RegionalBeachesVersion && version == ChunkGenerator.RegionalGemsVersion))
            throw new ArgumentOutOfRangeException(nameof(request));
        // 借用、历史回读和普通Cell共用检查。检查早于缓存、来源游标和材料登记。
        if (key.X < 0 || key.X >= _slotCount / _rows || (uint)key.Y >= _rows)
            throw new InvalidOperationException($"Invalid input before {version} at {key} for layer {_version}.");
        if (version == _version && !wallCandidate)
        {
            if (PlanningEvents) ChunkGenPipeline.RequirePlan(_region, _version);
            if (request.Center == null && _evaluating != this)
                throw new InvalidOperationException($"Inactive source {_version} at {key}.");
            if (request.Center is ChunkCoord center)
            {
                Contract.Check(center, key);
                if (Contract.ExactNeighbors && center != key)
                    throw new InvalidOperationException($"Unbound neighbor {center} -> {key} for layer {_version}.");
            }
            else
            {
                int sourceSlot = checked((int)key.X * _rows + key.Y);
                BufferSlot(sourceSlot);
                if (Contract.ExactNeighbors && sourceSlot != TargetSlot && _neighbors?.GetValueOrDefault(TargetSlot)?.Sources.Contains(sourceSlot) != true)
                    throw new InvalidOperationException($"Undeclared neighbor {TargetSlot} -> {key} for layer {_version}.");
            }
        }
        _region.BatchInputRead?.Invoke(version, new ChunkCoord(checked(_firstChunk + key.X), key.Y));
        JungleBlock block;
        int next = ChunkGenerator.RegionalFloatingIslandsVersion;
        int slot = checked((int)key.X * _rows + key.Y);
        if (!_region.OwnerInputs.TryGetValue(key, out OwnerInput? cached)) _region.OwnerInputs.Add(key, cached = new());
        List<OwnerWrite>? writes = cached.Writes;
        // 来源按注册顺序直接交接，只向实际提供坐标求值的阶段询问本块。
        IReadOnlyList<PassLayer> sources = _region.CoordinateSources;
        // 邻块仅作试读。若越过的层未改过它，已有快照就是所需前态，试写仍由Cell隔离。
        bool unchanged = until == null && TargetSlot >= 0 && cached.Block != null && cached.Version >= version && _region[cached.Version] != null;
        if (unchanged)
        {
            foreach ((int before, _) in Materials)
                if (version < before && cached.Version >= before - 1) unchanged = false;
            for (int i = (writes?.Count ?? 0) - 1; i >= 0 && unchanged; i--)
            {
                int written = writes![i].Version;
                if (written < version) break;
                unchanged = written > cached.Version;
            }
            for (int i = sources.Count - 1; i >= 0 && unchanged; i--)
            {
                PassLayer sourceLayer = sources[i];
                if (sourceLayer._version < version) break;
                if (sourceLayer._version > cached.Version) continue;
                unchanged = !sourceLayer.NeedsInput(key) && !sourceLayer.Changes.ContainsKey(key);
            }
        }
        // 候选登记结束前，独占借出的块仍须沿原材料路径推进，不能由试写副本归还。
        bool historical = until != null || !unchanged && (cached.Block == null || cached.Version >= version);
        (JungleBlock.Snapshot Snapshot, int Readers) source = default;
        // 精确读者只持有已在MaterializeOwner登记过材料的前态。外层借出工作块时仍读快照，
        // 避免重放旧材料，把坡面等较晚写入的候选从当前索引中抹去。
        bool frozen = until == null && historical && TargetSlot >= 0 && (Contract.ExactNeighbors || cached.Block != null || !_region.CollectsMaterials) &&
            _sources.TryGetValue(slot, out source);
        _region.Profile.SourceOwnerObserved?.Invoke(version, new ChunkCoord(checked(_firstChunk + key.X), key.Y), historical && !frozen);
        if (unchanged)
        {
            block = cached.Block!;
            next = version;
        }
        else if (frozen)
        {
            block = _region.TrialBlocks.TryPop(out JungleBlock? trial) ? trial : new JungleBlock(trial: true);
            block.Restore(source.Snapshot);
            next = version;
        }
        else if (until == null && cached.Block != null && cached.Version < version)
        {
            // 独占借出已完成的块。上一层已写入其中，不能再次重放它的Changes。
            block = cached.Block;
            next = cached.Version + 1;
            cached.Block = null;
            if (block.Modified.Count != 0)
            {
                block.Dirty.SetAll(false);
                block.Modified.Clear();
            }
        }
        else
        {
            _region.BatchInputRebuilt?.Invoke(version, new ChunkCoord(checked(_firstChunk + key.X), key.Y));
            block = base.LoadInput(key);
        }
        // 材料位于声明的右开界之前。同一块的实际写入与坐标来源各向前消费一次。
        JungleBlock.Snapshot? carried = null;
        int writeIndex = writes?.Count ?? 0;
        while (writeIndex > 0 && writes![writeIndex - 1].Version >= next) writeIndex--;
        int sourceIndex = sources.Count;
        while (sourceIndex > 0 && sources[sourceIndex - 1]._version >= next) sourceIndex--;
        foreach ((int before, MaterialPass pass) in Materials)
        {
            if (pass == until) break;
            // 缓存版本为上次已完成的层。停在上一层时仍须执行材料，借过右界前态则无需重放。
            if (next > before || version < before || unchanged || frozen || block.MaterialsBefore >= before) continue;
            AdvanceTo(before);
            bool advancing = until == null && cached.Block == null && _region.CollectsMaterials;
            // 已登记的晚期块只在首次向前推进时同步蜂蜜改格。投影和历史回放不能重写当前候选。
            LatePassIndex? late = before == ChunkGenerator.RegionalCactusPalmCoralVersion && pass is BeeMaterialPass &&
                !historical && (TargetSlot < 0 || PlanningEvents) && !Published && _region._latePassIndex is { } index && index.Owners.Contains(key) ? index : null;
            MaterialInput input = new((_region, key, _geometry), (block.Tiles, advancing ? _region._decorationCandidates : null), late);
            pass.Evaluate(input);
            carried = null;
        }
        AdvanceTo(version);
        if (!unchanged) block.MaterialsBefore = version;
        return block;

        void AdvanceTo(int limit)
        {
            while (true)
            {
                int written = writes != null && writeIndex < writes.Count ? writes[writeIndex].Version : int.MaxValue;
                int generated = sourceIndex < sources.Count ? sources[sourceIndex]._version : int.MaxValue;
                if (written >= limit && generated >= limit) break;
                if (written <= generated)
                {
                    carried = null;
                    foreach ((int index, TileSnapshot tile) in writes![writeIndex++].Edits) block.Tiles[index] = tile;
                    continue;
                }
                PassLayer producer = sources[sourceIndex++];
                // 落沙消费的正是已发布的海岸本层，其余来源必须在注册表中严格早于消费者。
                if (!((until != null || version == ChunkGenerator.RegionalGemsVersion) && producer == this && Published) &&
                    !_region.IsEarlierSource(producer, this))
                    throw new InvalidOperationException($"Invalid producer {producer._version} before {version} for {key}.");
                // 本列即使没有花丛候选，也可能为相邻列的双格花头提供支撑。
                if (key.Y == 1 && producer.SurfaceReach.Y > 0) producer.RecordSurfaceSupport(key.X, block);
                if (producer.NeedsInput(key)) carried = producer.MaterializeOwner(key, (block, carried));
                else if (producer.Changes.TryGetValue(key, out (int Index, TileSnapshot Tile)[]? edits))
                {
                    carried = null;
                    foreach ((int index, TileSnapshot tile) in edits) block.Tiles[index] = tile;
                }
            }
        }
    }

    private long _lateGlobalX;
    private int _lateX;

    internal void ObserveLatePass(LatePassIndex index, long globalX, int y, in TileSnapshot tile, bool initial = false)
    {
        if (globalX != _lateGlobalX)
        {
            _lateX = ChunkGeometry.FloorMod(globalX, _settings.Width);
            _lateGlobalX = globalX;
        }
        int x = _lateX;
        // 未激活格仍可能保留草药或郁金香类型。泥土和泥块只提交上方一格，成熟时再核对支撑和液体。
        if (index.HerbRows is { } herbs)
        {
            if (tile.TileType is (>= 82 and <= 84) or 227 && index.PlantRows is { } plants)
                (plants[x] ??= new ulong[(_settings.Height + 63) >> 6])[y >> 6] |= 1UL << (y & 63);
            int row = tile.TileType is 82 or 656 ? y : tile.HasTile && tile.TileType is 0 or 59 ? y - 1 : -1;
            if (row >= 0 && (row == y || row > _region.Rock[x]))
                (herbs[x] ??= new ulong[(_settings.Height + 63) >> 6])[row >> 6] |= 1UL << (row & 63);
        }
        // 首读由Owners去重，当前格尚无旧位。发布时干格和空气仍需撤销先前的命中。
        if (_version < ChunkGenerator.RegionalSettleLiquidsAgainVersion && index.LiquidRows is { } rows &&
            (!initial || tile.LiquidAmount != 0 || tile.CheckingLiquid))
        {
            int word = x >> 6;
            ulong bit = 1UL << (x & 63);
            ulong[]? row = rows[y];
            bool wet = tile.LiquidAmount != 0 || tile.CheckingLiquid;
            bool wasWet = row != null && (row[word] & bit) != 0;
            if (wet != wasWet) (rows[y] ??= new ulong[(_settings.Width + 63) / 64])[word] ^= bit;
        }
        if (_version < ChunkGenerator.RegionalJungleMudWallsVersion && (!initial || tile.HasTile || tile.WallType is 2 or 59))
            index.Observe(globalX, x, y, in tile);
        if (_version < ChunkGenerator.RegionalTileCleanupVersion) index.Coastal?.Observe(x, y, in tile);
        if (!initial) index.Final?.Observe(x, y, in tile);
    }

    public void FrameJungleNeighbors(int x, int y)
    {
        for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
                FrameJungleTile(col, row, col == x && row == y);
    }
}
