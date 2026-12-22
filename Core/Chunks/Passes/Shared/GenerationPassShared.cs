using System;
using Terraria;
using TerrariaInfiniteWorld.Core.Biomes;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

public static class GenerationPassShared
{
	public const int TerrainLeftStreamSalt = 1009;
	public const int TerrainRightStreamSalt = 2003;

	private const double TerrainSurfaceMin = 0.17;
	private const double TerrainSurfaceMax = 0.26;
	private const double TerrainBeachClampMax = 0.23;
	private const int MaxTerrainRandomIterations = 64;

	public enum TerrainLandType
	{
		Plateau,
		Hill,
		Dale,
		Mountain,
		Valley
	}

	public struct TerrainState
	{
		public TerrainLandType LandType;
		public int SegmentRemaining;
		public double Surface;
		public double Rock;
	}

	public static TerrainState CreateInitialTerrainState(int maxTilesY, int streamSalt, Func<long, int, int, int, int> hashRange)
	{
		double surface = maxTilesY * 0.3;
		surface *= hashRange(streamSalt, 900, 90, 110) * 0.005;

		double rock = surface + maxTilesY * 0.2;
		rock *= hashRange(streamSalt, 901, 90, 110) * 0.01;
		if (WorldGen.remixWorldGen)
		{
			rock = maxTilesY * (maxTilesY > 2500 ? 0.6 : 0.5);
			rock *= hashRange(streamSalt, 902, 95, 106) * 0.01;
		}

		return new TerrainState
		{
			LandType = TerrainLandType.Plateau,
			SegmentRemaining = 0,
			Surface = surface,
			Rock = rock
		};
	}

	public static void StepTerrainColumn(
		ref TerrainState state,
		long globalX,
		long streamX,
		int streamSalt,
		int maxTilesY,
		Func<long, BiomeType> getBiome,
		Func<long, int, int, int, int> hashRange)
	{
		UpdateTerrainLand(ref state, streamX, streamSalt, hashRange);
		state.Surface += GenerateTerrainSurfaceOffset(state.LandType, streamX, streamSalt, hashRange);
		ClampTerrainSurface(ref state, globalX, maxTilesY, getBiome, hashRange);
		AdvanceTerrainRockLayer(ref state, streamX, streamSalt, maxTilesY, hashRange);
		state.SegmentRemaining--;
	}

	public static int HashRange(Func<long, int, int> hash, long value, int salt, int min, int max)
	{
		return max <= min ? min : min + hash(value, salt) % (max - min);
	}

	public static long MixStreamCoordinate(long streamX, int streamSalt, int callIndex)
	{
		unchecked
		{
			return streamX * 6364136223846793005L + streamSalt * 1442695040888963407L + callIndex * 22695477L;
		}
	}

	private static void UpdateTerrainLand(ref TerrainState state, long streamX, int streamSalt, Func<long, int, int, int, int> hashRange)
	{
		if (state.SegmentRemaining <= 0)
		{
			state.LandType = (TerrainLandType)Next(hashRange, streamX, streamSalt, 100, 0, 5);
			state.SegmentRemaining = Next(hashRange, streamX, streamSalt, 101, 5, 40);
			if (state.LandType == TerrainLandType.Plateau)
			{
				state.SegmentRemaining *= (int)(Next(hashRange, streamX, streamSalt, 102, 5, 30) * 0.2);
			}

			if (state.SegmentRemaining < 1)
			{
				state.SegmentRemaining = 1;
			}
		}
	}

	private static double GenerateTerrainSurfaceOffset(TerrainLandType landType, long streamX, int streamSalt, Func<long, int, int, int, int> hashRange)
	{
		bool specialWorld = WorldGen.drunkWorldGen || WorldGen.getGoodWorldGen || WorldGen.remixWorldGen;
		if (specialWorld && Next(hashRange, streamX, streamSalt, 250, 0, 2) == 0)
		{
			return landType switch
			{
				TerrainLandType.Plateau => SumPlateauOffset(hashRange, streamX, streamSalt, 200, 6),
				TerrainLandType.Hill => -CountWhileZero(hashRange, streamX, streamSalt, 210, 3) + CountWhileZero(hashRange, streamX, streamSalt, 220, 10),
				TerrainLandType.Dale => CountWhileZero(hashRange, streamX, streamSalt, 230, 3) - CountWhileZero(hashRange, streamX, streamSalt, 240, 10),
				TerrainLandType.Mountain => -CountWhileNotZero(hashRange, streamX, streamSalt, 250, 3) + CountWhileZero(hashRange, streamX, streamSalt, 260, 6),
				TerrainLandType.Valley => CountWhileNotZero(hashRange, streamX, streamSalt, 270, 3) - CountWhileZero(hashRange, streamX, streamSalt, 280, 5),
				_ => 0.0
			};
		}

		return landType switch
		{
			TerrainLandType.Plateau => SumPlateauOffset(hashRange, streamX, streamSalt, 300, 7),
			TerrainLandType.Hill => -CountWhileZero(hashRange, streamX, streamSalt, 310, 4) + CountWhileZero(hashRange, streamX, streamSalt, 320, 10),
			TerrainLandType.Dale => CountWhileZero(hashRange, streamX, streamSalt, 330, 4) - CountWhileZero(hashRange, streamX, streamSalt, 340, 10),
			TerrainLandType.Mountain => -CountWhileZero(hashRange, streamX, streamSalt, 350, 2) + CountWhileZero(hashRange, streamX, streamSalt, 360, 6),
			TerrainLandType.Valley => CountWhileZero(hashRange, streamX, streamSalt, 370, 2) - CountWhileZero(hashRange, streamX, streamSalt, 380, 5),
			_ => 0.0
		};
	}

	private static void ClampTerrainSurface(
		ref TerrainState state,
		long globalX,
		int maxTilesY,
		Func<long, BiomeType> getBiome,
		Func<long, int, int, int, int> hashRange)
	{
		double minY = maxTilesY * TerrainSurfaceMin;
		double maxY = maxTilesY * TerrainSurfaceMax;
		double beachMax = maxTilesY * TerrainBeachClampMax;
		if (WorldGen.drunkWorldGen)
		{
			minY = maxTilesY * 0.15;
			maxY = maxTilesY * 0.28;
		}

		BiomeType biome = getBiome(globalX);
		if (biome == BiomeType.Beach || biome == BiomeType.Ocean)
		{
			state.Surface = Math.Clamp(state.Surface, maxTilesY * TerrainSurfaceMin, beachMax);
			return;
		}

		if (state.Surface < minY)
		{
			state.Surface = minY;
			state.SegmentRemaining = 0;
			return;
		}

		if (state.Surface > maxY)
		{
			state.Surface = maxY;
			state.SegmentRemaining = 0;
		}
	}

	private static void AdvanceTerrainRockLayer(ref TerrainState state, long streamX, int streamSalt, int maxTilesY, Func<long, int, int, int, int> hashRange)
	{
		int iterations = CountWhileZero(hashRange, streamX, streamSalt, 500, 3);
		for (int i = 0; i < iterations; i++)
		{
			state.Rock += Next(hashRange, streamX, streamSalt, 510, i, -2, 3);
		}

		if (WorldGen.remixWorldGen)
		{
			double remixMax = maxTilesY * (maxTilesY > 2500 ? 0.7 : 0.6);
			if (state.Rock > remixMax)
			{
				state.Rock -= 1.0;
			}

			return;
		}

		if (state.Rock < state.Surface + maxTilesY * 0.06)
		{
			state.Rock += 1.0;
		}

		if (state.Rock > state.Surface + maxTilesY * 0.35)
		{
			state.Rock -= 1.0;
		}
	}

	private static double SumPlateauOffset(Func<long, int, int, int, int> hashRange, long streamX, int streamSalt, int salt, int chance)
	{
		double offset = 0.0;
		for (int i = 0; i < MaxTerrainRandomIterations; i++)
		{
			if (Next(hashRange, streamX, streamSalt, salt, i, 0, chance) != 0)
			{
				break;
			}

			offset += Next(hashRange, streamX, streamSalt, salt + 1, i, -1, 2);
		}

		return offset;
	}

	private static int CountWhileZero(Func<long, int, int, int, int> hashRange, long streamX, int streamSalt, int salt, int chance)
	{
		int count = 0;
		for (int i = 0; i < MaxTerrainRandomIterations; i++)
		{
			if (Next(hashRange, streamX, streamSalt, salt, i, 0, chance) != 0)
			{
				break;
			}

			count++;
		}

		return count;
	}

	private static int CountWhileNotZero(Func<long, int, int, int, int> hashRange, long streamX, int streamSalt, int salt, int chance)
	{
		int count = 0;
		for (int i = 0; i < MaxTerrainRandomIterations; i++)
		{
			if (Next(hashRange, streamX, streamSalt, salt, i, 0, chance) == 0)
			{
				break;
			}

			count++;
		}

		return count;
	}

	private static int Next(Func<long, int, int, int, int> hashRange, long streamX, int streamSalt, int salt, int min, int max)
	{
		return Next(hashRange, streamX, streamSalt, salt, 0, min, max);
	}

	private static int Next(Func<long, int, int, int, int> hashRange, long streamX, int streamSalt, int salt, int callIndex, int min, int max)
	{
		return hashRange(MixStreamCoordinate(streamX, streamSalt, callIndex), salt, min, max);
	}
}
