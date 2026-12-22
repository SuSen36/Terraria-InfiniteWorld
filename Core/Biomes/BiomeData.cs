using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.Biomes;

/// <summary>
/// 群系数据定义。
/// 定义群系的所有可配置属性，全部用代码定义而不是JSON。
/// 结算时遍历 chunk 中每个 Tile，按群系查表替换。
/// </summary>
public class BiomeData
{
	public BiomeType Type { get; }
	public string Name { get; }

	/// <summary>群系分类：Surface / Underground / Underworld。</summary>
	public BiomeCategory Category { get; set; } = BiomeCategory.Surface;

	public double Temperature { get; set; }
	public double Humidity { get; set; }
	public double Continentalness { get; set; }
	public double BaseHeightOffset { get; set; }
	public double TerrainAmplitude { get; set; }
	public double RockLayerDepthOffset { get; set; }
	public int PlateauWeight { get; set; }
	public int HillWeight { get; set; }

	/// <summary>地形类型权重：山谷的相对概率。</summary>
	public int DaleWeight { get; set; } = 20;

	/// <summary>地形类型权重：高山的相对概率。</summary>
	public int MountainWeight { get; set; } = 15;

	/// <summary>地形类型权重：峡谷的相对概率。</summary>
	public int ValleyWeight { get; set; } = 20;

	// 从上到下分层：ON_FLOOR → 泥土层 → 岩层顶部（sub-surface）→ 岩层深处
	// 每层有 tile 和 wall 两种替换

	/// <summary>地表最顶层方块替换（ON_FLOOR）。</summary>
	public Dictionary<ushort, ushort> SurfaceTileReplacements { get; } = new();

	/// <summary>水下表地表方块替换（water check + ON_FLOOR）。为空则回退到 SurfaceTileReplacements。</summary>
	public Dictionary<ushort, ushort> UnderwaterSurfaceTileReplacements { get; } = new();

	/// <summary>泥土层方块替换（地表以下、岩层以上）。</summary>
	public Dictionary<ushort, ushort> DirtLayerTileReplacements { get; } = new();

	/// <summary>岩层顶部过渡层厚度（石头深度）。</summary>
	public int SubSurfaceDepth { get; set; } = 5;

	/// <summary>岩层顶部过渡层方块替换（stone_depth &lt; SubSurfaceDepth）。</summary>
	public Dictionary<ushort, ushort> SubSurfaceTileReplacements { get; } = new();

	/// <summary>岩层深处方块替换（stone_depth &gt;= SubSurfaceDepth）。</summary>
	public Dictionary<ushort, ushort> RockLayerTileReplacements { get; } = new();

	/// <summary>
	/// 深层渐变起始深度（从岩层顶部往下多少格开始渐变）。
	/// </summary>
	public int DeepGradientStartDepth { get; set; } = 40;

	/// <summary>
	/// 深层渐变结束深度（从岩层顶部往下多少格完成渐变）。
	/// </summary>
	public int DeepGradientEndDepth { get; set; } = 80;

	/// <summary>
	/// 深层方块替换（在渐变带内按概率替换，越深概率越高）。
	/// </summary>
	public Dictionary<ushort, ushort> DeepLayerTileReplacements { get; } = new();

	public Dictionary<ushort, ushort> DirtLayerWallReplacements { get; } = new();
	public Dictionary<ushort, ushort> SubSurfaceWallReplacements { get; } = new();
	public Dictionary<ushort, ushort> RockLayerWallReplacements { get; } = new();

	public List<BiomeTerrainInfo> Terrains { get; } = new();

	public BiomeTreeInfo TreeInfo { get; set; } = new();

	public BiomeMushroomInfo MushroomInfo { get; set; } = new();

	public List<BiomeBuildingInfo> Buildings { get; } = new();

	public string OreGroupName { get; set; } = "default";

	public List<BiomeSubBiomeInfo> SubBiomes { get; } = new();

	public BiomeLiquidInfo LiquidInfo { get; set; } = new();

	// --- 装饰密度（兼容旧字段）---
	public double GrassDensity { get; set; }
	public double FlowerDensity { get; set; }
	public double VineDensity { get; set; }

	public bool HasGrassCover { get; set; } = true;

	public BiomeData(BiomeType type, string name)
	{
		Type = type;
		Name = name;
	}
}

public enum BiomeCategory
{
	Surface,
	Underground,
	Underworld,
}

/// <summary>
/// 地形修改信息。
/// </summary>
public class BiomeTerrainInfo
{
	public string Name { get; set; } = "FlatTerrain";
	public double Times { get; set; }
	public int Size { get; set; }
	public int Height { get; set; }
}

/// <summary>
/// 树木信息。
/// styles: 树干方块 ID 列表（如 oak, birch, jungle 等）。
/// density: 生成密度 [0, 1]。
/// </summary>
public class BiomeTreeInfo
{
	public List<ushort> Styles { get; } = new();
	public double Density { get; set; }
}

/// <summary>
/// 蘑菇信息。
/// capStyles: 蘑菇帽方块 ID 列表。
/// stemStyle: 蘑菇柄方块 ID。
/// density: 生成密度 [0, 1]。
/// </summary>
public class BiomeMushroomInfo
{
	public List<ushort> CapStyles { get; } = new();
	public ushort StemStyle { get; set; }
	public double Density { get; set; }
}

/// <summary>
/// 建筑信息。
/// 每个 BiomeBuildingInfo 描述一种建筑及其在该群系中的生成参数。
/// </summary>
public class BiomeBuildingInfo
{
	/// <summary>建筑类型标识（对应 StructureType 枚举）。</summary>
	public StructureType StructureType { get; set; }

	public double Density { get; set; }

	public bool FixSurfaceLine { get; set; } = true;

	/// <summary>建筑在 chunk 内的 X 起始范围（局部坐标）。</summary>
	public int GenBeginX { get; set; }

	/// <summary>建筑在 chunk 内的 X 结束范围（局部坐标）。</summary>
	public int GenEndX { get; set; } = 200;
}

/// <summary>
/// 子群系信息。
/// 在主群系内嵌入子群系区域（如丛林内的沙漠、雪地内的冰窟等）。
/// </summary>
public class BiomeSubBiomeInfo
{
	public BiomeType BiomeType { get; set; }

	public int MinSize { get; set; } = 100;

	public int MaxSize { get; set; } = 300;

	/// <summary>子群系 X 起始范围（局部坐标）。</summary>
	public int MinX { get; set; }

	/// <summary>子群系 X 结束范围（局部坐标）。</summary>
	public int MaxX { get; set; } = 200;

	/// <summary>最大深度（从地表向下）。</summary>
	public int Depth { get; set; } = 150;
}

/// <summary>
/// 液体信息。
/// </summary>
public class BiomeLiquidInfo
{
	/// <summary>液体类型：0=无, 1=水, 2=岩浆, 3=蜂蜜。</summary>
	public int LiquidType { get; set; }

	public int MaxDepth { get; set; } = 500;
}

/// <summary>
/// 自然结构类型枚举。对应原版 Terraria 的各类自然生成结构。
/// </summary>
public enum StructureType
{
	MiniHouse,
	Pyramid,
	LivingTree,
	FloatingIsland,
	FloatingIslandHouse,
	AuroraPalace,
	MonumentOcean,

	Dungeon,
	JungleTemple,
	Hives,
	Mineshaft,
	SpiderCave,
	GemCave,
	HeartCrystal,
	Fossils,
	CabinOak,
	CabinDarkOak,
	CabinJungle,
	CabinSpruce,
	CabinStone,
	CabinTainted,
	CabinDesert,

	NetherFortress,
	Hellforge,

	TrapDart,
	TrapBoulder,
	Statue,
	AltarDemon,
	AltarCrimson,
	ChestBuried,
	ChestSurface,
	ChestWater,
	ChestJungle,
}