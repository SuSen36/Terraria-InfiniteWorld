using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

/// <summary>
/// 2D 噪声洞穴：按全局坐标求值的纯函数，天然跨 chunk 连续、无需随机流重放。
/// 通道取 value-noise 零等值线（abs(field) 低值带是连通隧道），空腔取低频 fbm 高阈值。
/// </summary>
public sealed class NoiseCavesPass : ChunkGenPass
{
	private const int SurfaceMargin = 4;
	private const int HellMargin = 200;

	public NoiseCavesPass() : base("Noise Caves", 1.0,
			category: PassCategory.CaveAndCarving,
			readScope: PassReadScope.TargetChunkOnly,
			writeScope: PassWriteScope.TargetChunkOnly,
			randomMode: PassRandomMode.CoordinateSeeded)
	{
	}

	public override void Apply(ChunkGenContext ctx)
	{
		CaveNoise noise = new(ctx.Seed);
		int bottomY = ctx.MaxTilesY - HellMargin;
		int worldDepth = Math.Max(1, bottomY - (int)ctx.WorldSurfaceBase);

		for (int localX = 0; localX < ctx.Geometry.Width; localX++)
		{
			long globalX = ctx.GlobalX(localX);
			BiomeType biome = ctx.BiomeStream.GetBiome(globalX);
			if (biome == BiomeType.Beach || biome == BiomeType.Ocean)
			{
				continue;
			}

			int surfaceY = ctx.SurfaceYInt[localX];
			int startY = Math.Max(ctx.ChunkStartY, surfaceY + SurfaceMargin);
			int endY = Math.Min(ctx.ChunkStartY + ctx.Geometry.Height, bottomY);
			for (int globalY = startY; globalY < endY; globalY++)
			{
				int localY = globalY - ctx.ChunkStartY;
				TileSnapshot tile = ctx.Chunk[localX, localY];
				if (!tile.HasTile || tile.TileType == TileID.Sand || !TileID.Sets.CanBeClearedDuringGeneration[tile.TileType])
				{
					continue;
				}

				double depth = Math.Clamp((double)(globalY - surfaceY) / worldDepth, 0.0, 1.0);
				double wormA = Math.Abs(noise.WormField(globalX, globalY, 1.0 / 16.0, 1.0 / 14.0, 2, 701));
				double wormB = Math.Abs(noise.WormField(globalX, globalY, 1.0 / 7.0, 1.0 / 6.0, 2, 911));
				double worm = Math.Min(wormA, wormB);
				double wormWidth = 0.03 + 0.05 * depth;
				double cavern = noise.CavernField(globalX, globalY, depth);
				if (worm >= wormWidth && cavern <= 0.0)
				{
					continue;
				}

				tile.HasTile = false;
				ctx.Chunk.SetTileWithoutDirty(localX, localY, tile);
			}
		}
	}

	private sealed class CaveNoise
	{
		private readonly int _seed;

		public CaveNoise(int seed)
		{
			_seed = seed;
		}

		public double WormField(long x, int y, double scaleX, double scaleY, int octaves, int salt)
		{
			return Fbm(x * scaleX, y * scaleY, octaves, salt);
		}

		public double CavernField(long x, int y, double depth)
		{
			double field = Fbm(x * (1.0 / 52.0), y * (1.0 / 44.0), 3, 401);
			double field2 = Fbm(x * (1.0 / 24.0), y * (1.0 / 20.0), 2, 501);
			double combined = field * 0.7 + field2 * 0.3;
			double threshold = 0.74 - 0.18 * depth;
			return combined - threshold;
		}

		private double Fbm(double x, double y, int octaves, int salt)
		{
			double sum = 0.0;
			double amplitude = 0.5;
			double frequency = 1.0;
			double norm = 0.0;
			for (int octave = 0; octave < octaves; octave++)
			{
				sum += amplitude * ValueNoise(x * frequency, y * frequency, salt + octave * 101);
				norm += amplitude;
				amplitude *= 0.5;
				frequency *= 2.0;
			}

			return sum / norm;
		}

		private double ValueNoise(double x, double y, int salt)
		{
			long x0 = (long)Math.Floor(x);
			int y0 = (int)Math.Floor(y);
			double tx = Smooth(x - x0);
			double ty = Smooth(y - y0);
			double n00 = GradientHash(x0, y0, salt);
			double n10 = GradientHash(x0 + 1, y0, salt);
			double n01 = GradientHash(x0, y0 + 1, salt);
			double n11 = GradientHash(x0 + 1, y0 + 1, salt);
			return Lerp(Lerp(n00, n10, tx), Lerp(n01, n11, tx), ty);
		}

		private static double Smooth(double t) => t * t * (3.0 - 2.0 * t);

		private static double Lerp(double a, double b, double t) => a + (b - a) * t;

		private double GradientHash(long x, int y, int salt)
		{
			unchecked
			{
				ulong h = (ulong)(x * 6364136223846793005L + y * 1442695040888963407L + (long)salt * 22695477L + _seed * 97531L);
				h += 0x9E3779B97F4A7C15UL;
				h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9UL;
				h = (h ^ (h >> 27)) * 0x94D049BB133111EBUL;
				h ^= h >> 31;
				return (double)h / ulong.MaxValue * 2.0 - 1.0;
			}
		}
	}
}
