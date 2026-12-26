using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.WavyCavesPass;

namespace TerrariaInfiniteWorld.Core.World;


public sealed record WorldDepthLevels(int Surface, int Rock, int Water, int Lava);

public readonly record struct OceanEdge(int WaterY, int SandY);

public readonly record struct UnderworldChestOrder(int First, int Second, int Third, int Fourth, int Fifth);

public sealed partial record TerrainRegionSettings(int Seed, int Width, int Height, int LeftBeach, int RightBeach, int Padding,
    int Jungle, int SnowLeft, int SnowRight, int MinDunes, int MaxDunes, double PyramidChance,
    int MinDuneWidth, int MaxDuneWidth, double DuneHeight, bool Drunk, bool Remix, bool Good, bool Anniversary = false, int TunnelCapacity = 0, bool DontStarve = false, int DungeonSide = 0, bool NotTheBees = false, double DesertEntranceChance = 0.5, bool Crimson = false, bool CrimsonLeft = false,
    int MarbleMin = -1, int MarbleMax = -1, int GraniteMin = -1, int GraniteMax = -1,
    ushort Copper = 7, ushort Iron = 6, ushort Silver = 9, ushort Gold = 8)
{
    public bool BothEvils { get; init; }

    private const int EvilClimateSalt = 0x45C9E1A0;

    // 气候段可以跨越旧区边界，不能用区域编号或局部列作为随机域。
    internal bool IsCrimsonAt(long globalX) => BothEvils
        ? new ChunkRandomState(Seed, ChunkGeometry.FloorDiv(globalX, BiomeStream.RegionWidth)).HashBool(0, EvilClimateSalt)
        : Crimson;

    // 旧世界缺少该字段时仍按原来的矿种推进区域随机流。
    public bool AllOreVariants { get; init; }

    public WorldDepthLevels? PublishedLevels { get; init; }
    public int BastCount { get; init; }
    public int BastLimit { get; init; }
    public int DungeonLocation { get; init; }
    public int[] StatueTiles { get; init; } = Array.Empty<int>();
    // 建图注册号只用于查找身份，机关下标属于另一套独立的候选序列。
    public Dictionary<ushort, string>? TileNames { get; init; }
    public int VanillaTileCount { get; init; }
    public int[] TrappedStatues { get; init; } = Array.Empty<int>();
    public int JungleItemCount { get; init; }
    public ushort JungleHut { get; init; }
    public bool NoTraps { get; init; }
    public UnderworldChestOrder? UnderworldChests { get; init; }
    public int UnderworldChestIndex { get; init; }
    public bool LiquidServerMode { get; init; }
    public bool WorldGenActive { get; init; } = true;
    public bool GeneratingWorld { get; init; }
    public bool ReducedMaxLiquids { get; init; }
    public double StarGameMultiplier { get; init; } = 1.0;
    public bool GeneratedShadowKey { get; init; }
}

// 每个区域只保留列剖面和局部特征。世界坐标始终由调用方按相同的整除规则寻址。
internal sealed class RegionalTerrain
{
    internal LatePassIndex? _latePassIndex;
    internal (long Min, long Max)? InitialLateJungleBounds { get; set; }
    internal LatePassIndex LateIndex => _latePassIndex ?? throw new InvalidOperationException("Missing late pass index.");

    internal volatile JunglePass.JungleField? _jungle;
    internal JunglePass.JungleField Jungle => _jungle ?? throw new InvalidOperationException("Jungle has not published its input.");
    internal int JungleExit => Jungle.Exit;
    internal object GenerationLock { get; } = new();
    internal FullDesertPass.DesertField? _desert;

    internal (Rectangle Underground, Rectangle Hive, Rectangle Bounds, Rectangle Structure, bool Skip) DesertState =>
        _desert?.Result ?? throw new InvalidOperationException("Desert stage has not run.");

    internal const int BeachDistance = 380;
    internal const int ActiveLiquidLimit = 24999;
    internal const int BufferedLiquidLimit = 49998;
    internal const int FrameDepthLimit = 25;
    [Flags]
    internal enum Edge : byte { None = 0, Up = 1, Down = 2, Left = 4, Right = 8 }
    internal readonly Lazy<IReadOnlyList<WaveSlice>> _waveSlices;
    internal readonly Lazy<WaveEffects> _waveEffects;
    internal readonly Lazy<HoleReplay> _smallHoles, _dirtLayerCaves, _rockLayerCaves;
    internal readonly int _holeWaterLine, _holeLavaLine;
    internal readonly double _holeSurfaceHigh;
    internal HoleReplay SmallHoleColumns => _smallHoles.Value;
    internal HoleReplay DirtLayerCaveColumns => _dirtLayerCaves.Value;
    internal HoleReplay RockLayerCaveColumns => _rockLayerCaves.Value;

    internal enum SurfaceCut : byte { Runner, Tunnel, WetTunnel }
    internal readonly Lazy<ILookup<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>>> _surfaceCaves;
    internal ILookup<ChunkCoord, KeyValuePair<(int X, int Y), SurfaceCut>> SurfaceCaves => _surfaceCaves.Value;

    internal readonly TerrainRegionSettings Settings;
    internal readonly long RegionIndex;
    internal readonly BiomeLayout Layout;
    internal readonly TerrainColumns Surface;
    internal readonly TerrainColumns Rock;
    internal readonly double _decorationSurfaceLow, _decorationRockLow;
    internal readonly int _regionSeed;
    internal readonly StructureChestPlacement.LootProgress ChestLoot;
    internal readonly int _surfaceLow, _surfaceHigh, _rockHigh;
    internal int SurfaceLow => _surfaceLow;
    internal IReadOnlyList<int> TunnelCenters => _tunnels.Value.Centers;
    internal IReadOnlyList<long> LakeXs { get; set; } = Array.Empty<long>();
    internal readonly Lazy<byte[]> DirtWallDepths;
    internal readonly Dictionary<long, (int Start, int Limit)[]> DirtWallColumns = new();
    internal readonly Lazy<MaterialFootprint> RocksInDirt;
    internal readonly Lazy<(MaterialFootprint Footprint, int[] RemixStart)> DirtInRocks;
    internal readonly Lazy<(MaterialFootprint Footprint, int[] FirstActive)> Clay;
    internal FeatureSources.Footprints<sbyte>? MudSources;
    internal FeatureSources.Footprints<byte>? SiltSources;
    internal readonly Lazy<ShiniesPass.OrePlan> Ores;
    internal GemsPass.Deposits? Gems;
    internal const ushort Sand = 53;
    internal readonly Lazy<DunesPass.DuneLayout> _dunes;
    internal readonly Lazy<OceanSandPlan.OceanLayout> _ocean;
    private readonly Lazy<IceBiomePass.SnowLayout> _snow;
    internal IceBiomePass.SnowLayout Snow => _snow.Value;
    internal readonly Lazy<GrassPass.GrassSources> _grass;
    internal readonly Lazy<SandPatchesPass.SandPatchPlan> _sandPatches;
    private readonly Lazy<TunnelsPass.TunnelPlan> _tunnels;
    internal ILookup<ChunkCoord, (int X, int Y)> Tunnels => _tunnels.Value.Tiles;
    private readonly Lazy<MountCavesPass.MountainPlan> _mountains;
    internal SandPatchesPass.SandPatchPlan SandPatches => _sandPatches.Value;
    internal MountCavesPass.MountainPlan MountainSurface => _mountains.Value;
    internal ILookup<ChunkCoord, (int X, int Y)> Mountains => MountainSurface.Tiles;
    internal IReadOnlyList<(int X, int Y)> WebAnchors => _mountains.Value.Anchors;
    internal readonly TerrainProfile Profile;
    internal readonly int _worldSurface;
    internal readonly int _rockLayer;
    internal (int Surface, int Rock) WorldLayers => (_worldSurface, _rockLayer);
    internal (double Surface, double SurfaceLow, double SurfaceHigh, double Rock, double RockLow, double RockHigh, int Water, int Lava) TerrainPassLayers { get; }
    internal readonly int _lastSurface, _lastRock;

    internal (int Count, int Limit, int Rock, int Ice, int Sand, int Lava, int Shroom) CaveCounts { get; set; }
    internal (bool Up, bool Down, bool Left, bool Right)? InitialMerge { get; set; }
    internal PassLayer? this[int version] => _inputs.GetValueOrDefault(version);

    internal PassLayer RequireLayer(int version)
    {
        return this[version] ?? throw new InvalidOperationException($"Terrain version {version} has not been published.");
    }

    internal int InitialBastCount => RequireLayer(ChunkGenerator.RegionalBuriedChestsVersion).HouseBastStatues;
    internal IReadOnlyList<Rectangle> InitialCaveRooms => RequireLayer(ChunkGenerator.RegionalBuriedChestsVersion).Structures;
    internal int InitialJungleLootIndex => this[ChunkGenerator.RegionalMicroBiomesVersion]?.JungleLootIndex ?? RequireLayer(ChunkGenerator.RegionalJungleChestsPlacementVersion).JungleLootIndex;
    internal int InitialFurnishedIslandCount => RequireLayer(ChunkGenerator.RegionalFloatingIslandHousesVersion).SkyIslandHouseCount;
    internal IReadOnlyList<int> InitialOrePatches => RequireLayer(ChunkGenerator.RegionalSurfaceOreAndStoneVersion).OrePatches;
    internal (int Count, int Limit)? GrassWallCount => this[ChunkGenerator.RegionalGrassWallVersion]?.GrassWallCount;
    internal (int X, int Y) InitialFallenLog
    {
        get
        {
            SortedSet<(int X, int Y)> logs = RequireLayer(ChunkGenerator.RegionalPlaceFallenLogVersion).FlowerLogs;
            (int x, int y) = logs.Count == 0 ? (-1, -1) : logs.Max;
            return (this[ChunkGenerator.RegionalFlowersVersion] == null ? x : -1, y);
        }
    }
    internal LateDecorationCandidates? _decorationCandidates;
    internal FloatingIslandsPass.IslandField? _islands => this[ChunkGenerator.RegionalFloatingIslandsVersion] as FloatingIslandsPass.IslandField;
    internal MushroomPatchesPass.MushroomField? _mushrooms => this[ChunkGenerator.RegionalMushroomVersion] as MushroomPatchesPass.MushroomField;
    internal int NextFoundationInput => _jungle == null ? ChunkGenerator.RegionalJungleVersion :
        _desert == null ? ChunkGenerator.RegionalFullDesertVersion : ChunkGenerator.RegionalFloatingIslandsVersion;
    internal bool AcceptsOwnerInputs => !_inputs.ContainsKey(ChunkGenerator.GeneratorVersion);
    internal bool CollectsMaterials => !_inputs.ContainsKey(ChunkGenerator.RegionalSpreadingGrassVersion);
    internal IReadOnlyList<int> InputOrder { get; private set; } = Array.Empty<int>();
    private readonly Dictionary<int, int> _positions = new();

    internal void BindInputOrder(IReadOnlyList<int> order)
    {
        if (InputOrder.Count != 0) throw new InvalidOperationException("Terrain input order already bound.");
        for (int i = 0; i < order.Count; i++) _positions.Add(order[i], i);
        InputOrder = order;
    }

    internal bool IsEarlierSource(PassLayer producer, PassLayer consumer) => producer.Published &&
        this[producer._version] == producer && ((_positions[producer._version] < _positions[consumer._version]));



    // 正式生成的消费者按注册表查看已存在的副作用，不通过版本链建立缺失来源。
    internal IEnumerable<PassLayer> PublishedLayers
    {
        get
        {
            {
                foreach (int version in InputOrder)
                    if (this[version] is PassLayer layer) yield return layer;
            }
        }
    }
    private readonly Dictionary<int, PassLayer> _inputs = new();
    internal int? PublishedLiquidCount { get; private set; }

    private readonly List<PassLayer> _coordinateSources = new();
    internal IReadOnlyList<PassLayer> CoordinateSources => _coordinateSources;

    internal void RegisterSource(PassLayer layer, bool ordered = false)
    {
        ChunkGenPipeline.RequirePlan(this, layer._version);
        if (!layer.SourceRadius.HasValue)
            throw new InvalidOperationException($"Coordinate source {layer._version} requires a bounded input contract.");
        if (!_inputs.TryAdd(layer._version, layer))
            throw new InvalidOperationException($"Duplicate coordinate source {layer._version}.");
        _coordinateSources.Add(layer);
        if (ordered)
            PublishedLiquidCount = layer.LiquidCount;
        if (layer._version == ChunkGenerator.RegionalCorruptionVersion)
        {
            foreach ((ChunkCoord key, (int Index, TileSnapshot Tile)[] edits) in layer.Evil.SurfaceChanges)
            {
                if (!OwnerInputs.TryGetValue(key, out OwnerInput? input)) OwnerInputs.Add(key, input = new());
                (input.Writes ??= new()).Add(new OwnerWrite(layer._version, edits));
            }
        }
    }

    internal IEnumerable<Rectangle> StoneStructures
    {
        get
        {
            for (int i = 0; i <= ChunkGenerator.RegionalGraniteVersion - ChunkGenerator.RegionalMarbleVersion; i++)
                if (this[ChunkGenerator.RegionalMarbleVersion + i] is PassLayer passLayer)
                    foreach (Rectangle area in passLayer.Structures) yield return area;
        }
    }

    internal LivingTreesPass.WallCandidates? TreeWalls;
    internal GrassWallPass.Candidates? GrassWalls;
    // 邻块试写只在当前区域的同步生成期借用，最多复用一圈。发布末层后释放。
    internal readonly Stack<JungleBlock> TrialBlocks = new();
    internal readonly JungleBlock.Encoder SnapshotEncoder = new();

    // 仅在GenerationLock内借出，索引与生成层的列优先块位一致。
    internal sealed class OwnerInput
    {
        internal int Version;
        internal JungleBlock? Block;
        internal List<OwnerWrite>? Writes;
    }
    internal readonly Dictionary<ChunkCoord, OwnerInput> OwnerInputs = new();
    // 只保存本块实际改格的引用。坐标来源按注册顺序共享，不按世界宽度展开。
    internal readonly record struct OwnerWrite(int Version, (int Index, TileSnapshot Tile)[] Edits);

    internal Action<int, ChunkCoord>? BatchInputRead { get; set; }
    internal Action<int, ChunkCoord>? BatchInputRebuilt { get; set; }

    internal RegionalTerrain(TerrainRegionSettings settings, long region, TerrainProfile profile)
    {
        {
            Layout = BiomeLayout.At(settings, region);
            int dungeon = profile.Regions == null ? settings.DungeonLocation : DungeonPass.ResolveLocation(profile, region);
            settings = settings with { Jungle = Layout.Jungle, DungeonLocation = dungeon };
        }
        Settings = settings;
        RegionIndex = region;
        Profile = profile;
        ChestLoot = new(settings);
        ulong hash = unchecked((ulong)region);
        hash = unchecked((hash ^ (hash >> 30)) * 0xbf58476d1ce4e5b9UL);
        hash = unchecked((hash ^ (hash >> 27)) * 0x94d049bb133111ebUL);
        _regionSeed = settings.Seed ^ unchecked((int)(hash ^ (hash >> 31)));
        _dunes = new(() => DunesPass.BuildPlan(this, _regionSeed));
        _ocean = new(() => BeachesPass.OceanBasin.BuildPlan(this));
        Ores = new(() => new ShiniesPass.OrePlan(this));
        _sandPatches = new(() => SandPatchesPass.BuildPlan(this, _regionSeed));
        _tunnels = new(() => TunnelsPass.BuildPlan(this, _regionSeed));
        _mountains = new(() => MountCavesPass.BuildPlan(this, _regionSeed));
        DirtWallDepths = new(() => DirtWallBackgroundsPass.BuildDepths(settings.Width, _regionSeed));
        RocksInDirt = new(() => RocksInDirtPass.BuildPlan(this));
        DirtInRocks = new(() => DirtInRocksPass.BuildPlan(this));
        Clay = new(() => ClayPass.BuildPlan(this));
        _smallHoles = new(() => new HoleReplay(this, RegionalCave.SmallHoles).Build(_regionSeed));
        _dirtLayerCaves = new(() => new HoleReplay(this, RegionalCave.DirtLayer).Build(_regionSeed));
        _rockLayerCaves = new(() => new HoleReplay(this, RegionalCave.RockLayer).Build(_regionSeed));
        _surfaceCaves = new(() => SurfaceCavesPass.BuildPlan(this, _regionSeed));
        _snow = new(() => new IceBiomePass.SnowLayout(this));
        _grass = new(() => new GrassPass.GrassSources(this));
        _waveSlices = new(() => BuildPlan(this, _regionSeed));
        _waveEffects = new(() => BuildEffects(this));
        (Surface, Rock, _worldSurface, _rockLayer, TerrainPassLayers) = TerrainPass.BuildColumns(this);
        GrassWalls = new(this);
        _lastSurface = (int)TerrainPassLayers.Surface;
        _lastRock = (int)TerrainPassLayers.Rock;
        _holeWaterLine = TerrainPassLayers.Water;
        _holeLavaLine = TerrainPassLayers.Lava;
        _decorationSurfaceLow = TerrainPassLayers.SurfaceLow;
        _decorationRockLow = TerrainPassLayers.RockLow;
        _surfaceLow = (int)TerrainPassLayers.SurfaceLow;
        _surfaceHigh = (int)TerrainPassLayers.SurfaceHigh;
        _holeSurfaceHigh = TerrainPassLayers.SurfaceHigh;
        _rockHigh = (int)TerrainPassLayers.RockHigh;
    }
}
