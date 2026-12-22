using System.Collections.Generic;
using Terraria.ID;

namespace TerrariaInfiniteWorld.Core.Biomes;

/// <summary>
/// 群系注册表。管理所有 BiomeData 实例。
/// </summary>
public static class BiomeRegistry
{
	private static readonly Dictionary<BiomeType, BiomeData> _biomes = new();

	public static IReadOnlyDictionary<BiomeType, BiomeData> All => _biomes;

	public static void Register(BiomeData biome)
	{
		_biomes[biome.Type] = biome;
	}

	public static BiomeData Get(BiomeType type)
	{
		return _biomes[type];
	}

	public static bool TryGet(BiomeType type, out BiomeData biome)
	{
		return _biomes.TryGetValue(type, out biome);
	}

	/// <summary>
	/// 注册所有内置群系。在 ModSystem.Load 中调用。
	/// 顺序：地表群系 → 地下群系 → 地狱群系。
	/// </summary>
	public static void RegisterVanillaBiomes()
	{
		Register(CreateForestBiome());
		Register(CreateSnowBiome());
		Register(CreateJungleBiome());
		Register(CreateDesertBiome());
		Register(CreateBeachBiome());
		Register(CreateOceanBiome());
		Register(CreateCorruptionBiome());
		Register(CreateCrimsonBiome());
		Register(CreateMushroomBiome());

		Register(CreateGraniteBiome());
		Register(CreateMarbleBiome());

		Register(CreateUnderworldBiome());
	}

	// ============================================================
	// ============================================================

	private static BiomeData CreateForestBiome()
	{
		return new BiomeData(BiomeType.Forest, "Forest")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.5,
			Humidity = 0.5,
			Continentalness = 0.5,
			BaseHeightOffset = 0.0,
			TerrainAmplitude = 1.0,
			RockLayerDepthOffset = 0.0,
			PlateauWeight = 20,
			HillWeight = 25,
			DaleWeight = 20,
			MountainWeight = 15,
			ValleyWeight = 20,
			TreeInfo = new BiomeTreeInfo
			{
				Styles = { TileID.LivingWood }, // 原版普通树
				Density = 0.18,
			},
			GrassDensity = 0.5,
			FlowerDensity = 0.2,
			VineDensity = 0.1,
			HasGrassCover = true,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 1, MaxDepth = 500 },
			Buildings =
			{
				new BiomeBuildingInfo { StructureType = StructureType.MiniHouse, Density = 0.5 },
			},
			Terrains =
			{
				new BiomeTerrainInfo { Name = "HillTerrain", Times = 3, Size = 200, Height = 15 },
				new BiomeTerrainInfo { Name = "MountainTerrain", Times = 0.5, Size = 300, Height = 25 },
				new BiomeTerrainInfo { Name = "BasinTerrain", Times = 1, Size = 150, Height = 10 },
			}
		};
	}

	private static BiomeData CreateSnowBiome()
	{
		var biome = new BiomeData(BiomeType.Snow, "Snow")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.15,
			Humidity = 0.5,
			Continentalness = 0.7,
			BaseHeightOffset = 8.0,
			TerrainAmplitude = 1.3,
			RockLayerDepthOffset = -5.0,
			PlateauWeight = 15,
			HillWeight = 25,
			DaleWeight = 15,
			MountainWeight = 30,
			ValleyWeight = 15,
			TreeInfo = new BiomeTreeInfo
			{
				Styles = { TileID.LivingWood }, // 针叶树
				Density = 0.22,
			},
			GrassDensity = 0.3,
			FlowerDensity = 0.1,
			VineDensity = 0.05,
			HasGrassCover = true,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 1, MaxDepth = 500 },
			Terrains =
			{
				new BiomeTerrainInfo { Name = "HillTerrain", Times = 2, Size = 200, Height = 12 },
				new BiomeTerrainInfo { Name = "MountainTerrain", Times = 0.3, Size = 250, Height = 20 },
			}
		};

		biome.SurfaceTileReplacements[TileID.Grass] = TileID.SnowBlock;

		biome.DirtLayerTileReplacements[TileID.Dirt] = TileID.SnowBlock;
		biome.DirtLayerTileReplacements[TileID.Grass] = TileID.SnowBlock;
		biome.DirtLayerTileReplacements[TileID.ClayBlock] = TileID.SnowBlock;
		biome.DirtLayerTileReplacements[TileID.Sand] = TileID.SnowBlock;
		biome.DirtLayerWallReplacements[WallID.DirtUnsafe] = WallID.SnowWallUnsafe;
		biome.DirtLayerWallReplacements[WallID.CaveUnsafe] = WallID.SnowWallUnsafe;

		biome.RockLayerTileReplacements[TileID.Stone] = TileID.IceBlock;
		biome.RockLayerWallReplacements[WallID.DirtUnsafe] = WallID.SnowWallUnsafe;
		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.IceUnsafe;

		return biome;
	}

	private static BiomeData CreateJungleBiome()
	{
		var biome = new BiomeData(BiomeType.Jungle, "Jungle")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.85,
			Humidity = 0.9,
			Continentalness = 0.6,
			BaseHeightOffset = -5.0,
			TerrainAmplitude = 0.8,
			RockLayerDepthOffset = 10.0,
			PlateauWeight = 10,
			HillWeight = 20,
			DaleWeight = 30,
			MountainWeight = 5,
			ValleyWeight = 35,
			TreeInfo = new BiomeTreeInfo
			{
				Styles = { TileID.LivingWood }, // 丛林树
				Density = 0.88,
			},
			MushroomInfo = new BiomeMushroomInfo
			{
				Density = 0.1,
			},
			GrassDensity = 0.6,
			FlowerDensity = 0.3,
			VineDensity = 0.3,
			HasGrassCover = true,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 1, MaxDepth = 500 },
			Buildings =
			{
				new BiomeBuildingInfo { StructureType = StructureType.JungleTemple, Density = 1.0 },
				new BiomeBuildingInfo { StructureType = StructureType.Hives, Density = 1.0 },
				new BiomeBuildingInfo { StructureType = StructureType.ChestJungle, Density = 1.0 },
			},
			SubBiomes =
			{
				new BiomeSubBiomeInfo { BiomeType = BiomeType.Desert, MinSize = 100, MaxSize = 300, MinX = 100, MaxX = 300, Depth = 150 },
			},
			Terrains =
			{
				new BiomeTerrainInfo { Name = "HillTerrain", Times = 4, Size = 200, Height = 18 },
				new BiomeTerrainInfo { Name = "BasinTerrain", Times = 2, Size = 150, Height = 8 },
			}
		};

		biome.SurfaceTileReplacements[TileID.Grass] = TileID.JungleGrass;

		biome.DirtLayerTileReplacements[TileID.Dirt] = TileID.Mud;
		biome.DirtLayerTileReplacements[TileID.Grass] = TileID.JungleGrass;
		biome.DirtLayerWallReplacements[WallID.DirtUnsafe] = WallID.JungleUnsafe;
		biome.DirtLayerWallReplacements[WallID.CaveUnsafe] = WallID.JungleUnsafe;

		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.JungleUnsafe;

		return biome;
	}

	private static BiomeData CreateDesertBiome()
	{
		var biome = new BiomeData(BiomeType.Desert, "Desert")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.9,
			Humidity = 0.15,
			Continentalness = 0.65,
			BaseHeightOffset = 3.0,
			TerrainAmplitude = 0.5,
			RockLayerDepthOffset = 20.0,
			PlateauWeight = 40,
			HillWeight = 15,
			DaleWeight = 15,
			MountainWeight = 5,
			ValleyWeight = 25,
			TreeInfo = new BiomeTreeInfo
			{
				Styles = { TileID.LivingWood }, // 仙人掌（由 CactusPass 处理）
				Density = 0.28,
			},
			GrassDensity = 0.0,
			FlowerDensity = 0.0,
			VineDensity = 0.0,
			HasGrassCover = false,
			OreGroupName = "default",
			Buildings =
			{
				new BiomeBuildingInfo { StructureType = StructureType.Pyramid, Density = 0.5 },
			},
			Terrains =
			{
				new BiomeTerrainInfo { Name = "FlatTerrain", Times = 1, Size = 400, Height = 0 },
				new BiomeTerrainInfo { Name = "HillTerrain", Times = 0.3, Size = 200, Height = 8 },
			}
		};

		biome.SurfaceTileReplacements[TileID.Grass] = TileID.Sand;

		biome.DirtLayerTileReplacements[TileID.Dirt] = TileID.Sand;
		biome.DirtLayerTileReplacements[TileID.Grass] = TileID.Sand;
		biome.DirtLayerTileReplacements[TileID.Stone] = TileID.Sandstone;
		biome.DirtLayerWallReplacements[WallID.DirtUnsafe] = WallID.Sandstone;
		biome.DirtLayerWallReplacements[WallID.CaveUnsafe] = WallID.HardenedSand;

		biome.RockLayerTileReplacements[TileID.Stone] = TileID.HardenedSand;
		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.HardenedSand;
		biome.RockLayerWallReplacements[WallID.DirtUnsafe] = WallID.Sandstone;

		return biome;
	}

	private static BiomeData CreateBeachBiome()
	{
		var biome = new BiomeData(BiomeType.Beach, "Beach")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.6,
			Humidity = 0.5,
			Continentalness = 0.2,
			BaseHeightOffset = -10.0,
			TerrainAmplitude = 0.3,
			RockLayerDepthOffset = 15.0,
			PlateauWeight = 60,
			HillWeight = 10,
			DaleWeight = 10,
			MountainWeight = 5,
			ValleyWeight = 15,
			TreeInfo = new BiomeTreeInfo
			{
				Styles = { TileID.LivingWood }, // 棕榈树
				Density = 0.08,
			},
			GrassDensity = 0.0,
			FlowerDensity = 0.0,
			VineDensity = 0.0,
			HasGrassCover = false,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 1, MaxDepth = 500 },
			Terrains =
			{
				new BiomeTerrainInfo { Name = "BasinTerrain", Times = 1, Size = 300, Height = 15 },
			}
		};

		biome.SurfaceTileReplacements[TileID.Grass] = TileID.Sand;

		biome.DirtLayerTileReplacements[TileID.Dirt] = TileID.Sand;
		biome.DirtLayerTileReplacements[TileID.Grass] = TileID.Sand;
		biome.DirtLayerTileReplacements[TileID.ClayBlock] = TileID.Sand;
		biome.DirtLayerWallReplacements[WallID.DirtUnsafe] = WallID.Sandstone;
		biome.DirtLayerWallReplacements[WallID.CaveUnsafe] = WallID.HardenedSand;

		biome.RockLayerTileReplacements[TileID.Stone] = TileID.HardenedSand;
		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.HardenedSand;

		return biome;
	}

	private static BiomeData CreateOceanBiome()
	{
		var biome = new BiomeData(BiomeType.Ocean, "Ocean")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.4,
			Humidity = 0.7,
			Continentalness = 0.05,
			BaseHeightOffset = -25.0,
			TerrainAmplitude = 0.4,
			RockLayerDepthOffset = 30.0,
			PlateauWeight = 50,
			HillWeight = 10,
			DaleWeight = 15,
			MountainWeight = 5,
			ValleyWeight = 20,
			TreeInfo = new BiomeTreeInfo
			{
				Styles = { TileID.LivingWood }, // 棕榈树
				Density = 0.05,
			},
			GrassDensity = 0.0,
			FlowerDensity = 0.0,
			VineDensity = 0.0,
			HasGrassCover = false,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 1, MaxDepth = 500 },
			Buildings =
			{
				new BiomeBuildingInfo { StructureType = StructureType.MonumentOcean, Density = 0.3 },
			},
			Terrains =
			{
				new BiomeTerrainInfo { Name = "BasinTerrain", Times = 1, Size = 400, Height = 30 },
			}
		};

		biome.SurfaceTileReplacements[TileID.Grass] = TileID.Sand;
		biome.DirtLayerTileReplacements[TileID.Dirt] = TileID.Sand;
		biome.DirtLayerTileReplacements[TileID.Grass] = TileID.Sand;
		biome.DirtLayerWallReplacements[WallID.DirtUnsafe] = WallID.Sandstone;
		biome.RockLayerTileReplacements[TileID.Stone] = TileID.HardenedSand;

		return biome;
	}

	private static BiomeData CreateCorruptionBiome()
	{
		var biome = new BiomeData(BiomeType.Corruption, "Corruption")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.4,
			Humidity = 0.4,
			Continentalness = 0.5,
			BaseHeightOffset = -3.0,
			TerrainAmplitude = 1.1,
			RockLayerDepthOffset = 5.0,
			PlateauWeight = 10,
			HillWeight = 20,
			DaleWeight = 20,
			MountainWeight = 15,
			ValleyWeight = 35,
			TreeInfo = new BiomeTreeInfo
			{
				Styles = { TileID.LivingWood }, // 腐化树
				Density = 0.1,
			},
			GrassDensity = 0.3,
			FlowerDensity = 0.1,
			VineDensity = 0.1,
			HasGrassCover = true,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 1, MaxDepth = 500 },
			Buildings =
			{
				new BiomeBuildingInfo { StructureType = StructureType.AltarDemon, Density = 1.0 },
				new BiomeBuildingInfo { StructureType = StructureType.ChestBuried, Density = 1.0 },
			},
			Terrains =
			{
				new BiomeTerrainInfo { Name = "BasinTerrain", Times = 2, Size = 200, Height = 20 },
				new BiomeTerrainInfo { Name = "HillTerrain", Times = 1, Size = 150, Height = 10 },
			}
		};

		biome.SurfaceTileReplacements[TileID.Grass] = TileID.CorruptGrass;
		biome.SurfaceTileReplacements[TileID.JungleGrass] = TileID.CorruptJungleGrass;

		biome.DirtLayerTileReplacements[TileID.Grass] = TileID.CorruptGrass;
		biome.DirtLayerTileReplacements[TileID.JungleGrass] = TileID.CorruptJungleGrass;
		biome.DirtLayerWallReplacements[WallID.DirtUnsafe] = WallID.CorruptGrassUnsafe;

		biome.RockLayerTileReplacements[TileID.Stone] = TileID.Ebonstone;
		biome.RockLayerTileReplacements[TileID.Sand] = TileID.Ebonsand;
		biome.RockLayerTileReplacements[TileID.IceBlock] = TileID.CorruptIce;
		biome.RockLayerTileReplacements[TileID.HardenedSand] = TileID.CorruptHardenedSand;
		biome.RockLayerTileReplacements[TileID.Sandstone] = TileID.CorruptSandstone;
		biome.RockLayerWallReplacements[WallID.DirtUnsafe] = WallID.CorruptGrassUnsafe;
		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.CorruptGrassUnsafe;
		biome.RockLayerWallReplacements[WallID.Sandstone] = WallID.CorruptSandstone;
		biome.RockLayerWallReplacements[WallID.HardenedSand] = WallID.CorruptHardenedSand;

		return biome;
	}

	private static BiomeData CreateCrimsonBiome()
	{
		var biome = new BiomeData(BiomeType.Crimson, "Crimson")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.6,
			Humidity = 0.6,
			Continentalness = 0.5,
			BaseHeightOffset = -2.0,
			TerrainAmplitude = 1.15,
			RockLayerDepthOffset = 8.0,
			PlateauWeight = 10,
			HillWeight = 20,
			DaleWeight = 20,
			MountainWeight = 15,
			ValleyWeight = 35,
			TreeInfo = new BiomeTreeInfo
			{
				Styles = { TileID.LivingWood },
				Density = 0.1,
			},
			GrassDensity = 0.3,
			FlowerDensity = 0.1,
			VineDensity = 0.1,
			HasGrassCover = true,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 1, MaxDepth = 500 },
			Buildings =
			{
				new BiomeBuildingInfo { StructureType = StructureType.AltarCrimson, Density = 1.0 },
				new BiomeBuildingInfo { StructureType = StructureType.ChestBuried, Density = 1.0 },
			},
			Terrains =
			{
				new BiomeTerrainInfo { Name = "BasinTerrain", Times = 2, Size = 200, Height = 20 },
				new BiomeTerrainInfo { Name = "HillTerrain", Times = 1, Size = 150, Height = 10 },
			}
		};

		biome.SurfaceTileReplacements[TileID.Grass] = TileID.CrimsonGrass;
		biome.SurfaceTileReplacements[TileID.JungleGrass] = TileID.CrimsonJungleGrass;

		biome.DirtLayerTileReplacements[TileID.Grass] = TileID.CrimsonGrass;
		biome.DirtLayerTileReplacements[TileID.JungleGrass] = TileID.CrimsonJungleGrass;
		biome.DirtLayerWallReplacements[WallID.DirtUnsafe] = WallID.CrimsonGrassUnsafe;

		biome.RockLayerTileReplacements[TileID.Stone] = TileID.Crimstone;
		biome.RockLayerTileReplacements[TileID.Sand] = TileID.Crimsand;
		biome.RockLayerTileReplacements[TileID.IceBlock] = TileID.FleshIce;
		biome.RockLayerTileReplacements[TileID.HardenedSand] = TileID.CrimsonHardenedSand;
		biome.RockLayerTileReplacements[TileID.Sandstone] = TileID.CrimsonSandstone;
		biome.RockLayerWallReplacements[WallID.DirtUnsafe] = WallID.CrimsonGrassUnsafe;
		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.CrimsonGrassUnsafe;
		biome.RockLayerWallReplacements[WallID.Sandstone] = WallID.CrimsonSandstone;
		biome.RockLayerWallReplacements[WallID.HardenedSand] = WallID.CrimsonHardenedSand;

		return biome;
	}

	private static BiomeData CreateMushroomBiome()
	{
		var biome = new BiomeData(BiomeType.Mushroom, "Mushroom")
		{
			Category = BiomeCategory.Surface,
			Temperature = 0.3,
			Humidity = 0.8,
			Continentalness = 0.5,
			BaseHeightOffset = 5.0,
			TerrainAmplitude = 0.9,
			RockLayerDepthOffset = 3.0,
			PlateauWeight = 15,
			HillWeight = 35,
			DaleWeight = 20,
			MountainWeight = 10,
			ValleyWeight = 20,
			TreeInfo = new BiomeTreeInfo
			{
				Density = 0.0, // 蘑菇群落没有普通树
			},
			MushroomInfo = new BiomeMushroomInfo
			{
				CapStyles = { TileID.MushroomBlock },
				StemStyle = TileID.MushroomBlock,
				Density = 0.6,
			},
			GrassDensity = 0.0,
			FlowerDensity = 0.0,
			VineDensity = 0.0,
			HasGrassCover = true,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 1, MaxDepth = 500 },
			Terrains =
			{
				new BiomeTerrainInfo { Name = "HillTerrain", Times = 1, Size = 200, Height = 10 },
			}
		};

		biome.SurfaceTileReplacements[TileID.Grass] = TileID.MushroomGrass;

		biome.DirtLayerTileReplacements[TileID.Dirt] = TileID.Mud;
		biome.DirtLayerTileReplacements[TileID.Grass] = TileID.MushroomGrass;
		biome.DirtLayerWallReplacements[WallID.DirtUnsafe] = WallID.MushroomUnsafe;
		biome.DirtLayerWallReplacements[WallID.CaveUnsafe] = WallID.MushroomUnsafe;

		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.MushroomUnsafe;

		return biome;
	}

	// ============================================================
	// ============================================================

	private static BiomeData CreateGraniteBiome()
	{
		var biome = new BiomeData(BiomeType.Granite, "Granite")
		{
			Category = BiomeCategory.Underground,
			Temperature = 0.5,
			Humidity = 0.3,
			Continentalness = 0.5,
			BaseHeightOffset = 0.0,
			TerrainAmplitude = 1.0,
			RockLayerDepthOffset = 0.0,
			PlateauWeight = 20,
			HillWeight = 25,
			DaleWeight = 20,
			MountainWeight = 15,
			ValleyWeight = 20,
			TreeInfo = new BiomeTreeInfo { Density = 0.0 },
			GrassDensity = 0.0,
			FlowerDensity = 0.0,
			VineDensity = 0.0,
			HasGrassCover = false,
			OreGroupName = "default",
		};

		// 花岗岩只替换岩石层
		biome.RockLayerTileReplacements[TileID.Stone] = TileID.Granite;
		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.GraniteUnsafe;

		return biome;
	}

	private static BiomeData CreateMarbleBiome()
	{
		var biome = new BiomeData(BiomeType.Marble, "Marble")
		{
			Category = BiomeCategory.Underground,
			Temperature = 0.5,
			Humidity = 0.7,
			Continentalness = 0.5,
			BaseHeightOffset = 0.0,
			TerrainAmplitude = 1.0,
			RockLayerDepthOffset = 0.0,
			PlateauWeight = 20,
			HillWeight = 25,
			DaleWeight = 20,
			MountainWeight = 15,
			ValleyWeight = 20,
			TreeInfo = new BiomeTreeInfo { Density = 0.0 },
			GrassDensity = 0.0,
			FlowerDensity = 0.0,
			VineDensity = 0.0,
			HasGrassCover = false,
			OreGroupName = "default",
		};

		// 大理石只替换岩石层
		biome.RockLayerTileReplacements[TileID.Stone] = TileID.Marble;
		biome.RockLayerWallReplacements[WallID.CaveUnsafe] = WallID.MarbleUnsafe;

		return biome;
	}

	// ============================================================
	// ============================================================

	private static BiomeData CreateUnderworldBiome()
	{
		return new BiomeData(BiomeType.Underworld, "Underworld")
		{
			Category = BiomeCategory.Underworld,
			Temperature = 1.0,
			Humidity = 0.0,
			Continentalness = 0.5,
			BaseHeightOffset = 0.0,
			TerrainAmplitude = 1.0,
			RockLayerDepthOffset = 0.0,
			PlateauWeight = 20,
			HillWeight = 25,
			DaleWeight = 20,
			MountainWeight = 15,
			ValleyWeight = 20,
			TreeInfo = new BiomeTreeInfo { Density = 0.0 },
			GrassDensity = 0.0,
			FlowerDensity = 0.0,
			VineDensity = 0.0,
			HasGrassCover = false,
			OreGroupName = "default",
			LiquidInfo = new BiomeLiquidInfo { LiquidType = 2, MaxDepth = 100 }, // 岩浆
			Buildings =
			{
				new BiomeBuildingInfo { StructureType = StructureType.Hellforge, Density = 0.5 },
				new BiomeBuildingInfo { StructureType = StructureType.NetherFortress, Density = 0.3 },
			},
		};
	}
}