using System;
using System.Collections.Generic;
using ReLogic.Utilities;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.BeachesPass;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

/// <summary>正式模式由气候来源选址，母本按已有丛林草和冰雪边界选址。</summary>
public sealed class CorruptionPass : BiomePass
{
	private const int CoastBuffer = BiomeStream.RegionWidth / 2;
	private const int EdgeInset = 32;
	private const int SourceSalt = 0x4556494C;


	public CorruptionPass() : base("Corruption", BiomeType.Corruption, 2.0,
		category: PassCategory.TerrainShape,
		readScope: PassReadScope.TargetPlusLocalNeighbor,
		randomMode: PassRandomMode.CoordinateSeeded)
	{

	}

	internal override int InputVersion => ChunkGenerator.RegionalCorruptionVersion;

	public override void Apply(ChunkGenContext ctx)
	{
		RegionalTerrain region = ctx.Region;
		int version = InputVersion;
		PassLayer layer;
		lock (region.GenerationLock)
		{
			layer = ctx.GetPassInput(version);
			if (!layer.Published)
			{
				if (layer._settings.DungeonLocation <= 0 || layer._settings.DungeonLocation >= layer._settings.Width)
					throw new InvalidOperationException("Corruption requires Reset dungeonLocation.");
				layer.Evil.SourceRandom = layer._random;
				(int num, int num2, int num3, int num4) = (0, 0, 0, 0);
				int desertLeft = 0;
				int desertRight = 0;
				int num5 = 10;
				num -= num5;
				num2 += num5;
				num3 -= num5;
				num4 += num5;
				int num6 = 500;
				int num7 = 100;
				bool both = layer._settings.Drunk || layer._settings.BothEvils;
				bool flag = layer._settings.Crimson;
				double num8 = (double)layer._settings.Width * 0.00045;
				if (layer._settings.Remix)
				{
					num8 *= 2.0;
				}
				else if (layer._settings.Anniversary)
				{
					num6 *= 2;
					num7 *= 2;
				}
				if (both)
				{
					flag = true;
					if (!layer._settings.BothEvils) num8 /= 2.0;
				}
				if (flag)
				{

					List<(int Center, long Axis)>? sources = BiomeLayout.SurfaceSources(region, BiomeType.Crimson);
					for (int k = 0; k < (sources?.Count ?? (int)Math.Ceiling(num8)); k++)
					{
						int num9 = num3;
						int num10 = num4;
						int num11 = num;
						int num12 = num2;

						bool flag2 = false;
						int num13 = 0;
						int num14 = 0;
						int num15 = 0;
						if (sources != null)
						{
							(num13, num14, num15) = SourceExtent(layer, sources[k]);
							if (num14 >= num15) continue;
							flag2 = true;
						}
						while (!flag2)
						{
							flag2 = true;
							int num16 = layer._settings.Width / 2;
							int num17 = 200;
							if (both)
							{
								num17 = 100;
								num13 = ((!layer._settings.CrimsonLeft) ? layer.Evil.SourceRandom.Next((int)((double)layer._settings.Width * 0.5), layer._settings.Width - num6) : layer.Evil.SourceRandom.Next(num6, (int)((double)layer._settings.Width * 0.5)));
							}
							else
							{
								num13 = layer.Evil.SourceRandom.Next(num6, layer._settings.Width - num6);
							}
							num14 = num13 - layer.Evil.SourceRandom.Next(200) - 100;
							num15 = num13 + layer.Evil.SourceRandom.Next(200) + 100;
							if (num14 < BeachDistance)
							{
								num14 = BeachDistance;
							}
							if (num15 > layer._settings.Width - BeachDistance)
							{
								num15 = layer._settings.Width - BeachDistance;
							}
							if (num13 < num14 + 50)
							{
								num13 = num14 + 50;
							}
							if (num13 > num15 - 50)
							{
								num13 = num15 - 50;
							}
							if (layer._settings.DungeonSide < 0 && num14 < 400)
							{
								num14 = 400;
							}
							else if (layer._settings.DungeonSide > 0 && num14 > layer._settings.Width - 400)
							{
								num14 = layer._settings.Width - 400;
							}
							if (num14 < layer._settings.DungeonLocation + num7 && num15 > layer._settings.DungeonLocation - num7)
							{
								flag2 = false;
							}
							if (!layer._settings.Remix)
							{
								if (!layer._settings.Anniversary)
								{
									if (num13 > num16 - num17 && num13 < num16 + num17)
									{
										flag2 = false;
									}
									if (num14 > num16 - num17 && num14 < num16 + num17)
									{
										flag2 = false;
									}
									if (num15 > num16 - num17 && num15 < num16 + num17)
									{
										flag2 = false;
									}
								}
								if (num13 > desertLeft && num13 < desertRight)
								{
									flag2 = false;
								}
								if (num14 > desertLeft && num14 < desertRight)
								{
									flag2 = false;
								}
								if (num15 > desertLeft && num15 < desertRight)
								{
									flag2 = false;
								}
								if (num14 < num10 && num15 > num9)
								{
									num9++;
									num10--;
									flag2 = false;
								}
								if (num14 < num12 && num15 > num11)
								{
									num11++;
									num12--;
									flag2 = false;
								}
							}
						}
						layer.SelectEventColumn(num13);
						CrimStart(layer, num13, (int)layer._region._surfaceLow - 10);
						layer.SelectEventColumn(num13);
						for (int l = num14; l < num15; l++)
						{
							for (int m = (int)layer._region._surfaceLow; (double)m < layer._region._worldSurface - 1.0; m++)
							{
								if (layer.Cell(l, m).HasTile)
								{
									int num18 = m + layer.Evil.SourceRandom.Next(10, 14);
									for (int n = m; n < num18; n++)
									{
										if (layer.Evil.SurfaceEdges is { } edges && (l < edges[n].Left || l >= edges[n].Right)) continue;
											if (layer.Cell(l, n).TileType == 60 && l >= num14 + layer.Evil.SourceRandom.Next(5) && l < num15 - layer.Evil.SourceRandom.Next(5))
										{
											layer.Cell(l, n, true).TileType = 662;
										}
									}
									break;
								}
							}
						}
						ConvertEvilSurface(layer, (num14, num15), true);
						int num22 = layer.Evil.SourceRandom.Next(10, 15);
						for (int num23 = 0; num23 < num22; num23++)
						{
							int num24 = 0;
							bool flag4 = false;
							int num25 = 0;
							while (!flag4)
							{
								num24++;
								int x = layer.Evil.SourceRandom.Next(num14 - num25, num15 + num25);
								int num26 = layer.Evil.SourceRandom.Next((int)(layer._region._worldSurface - (double)(num25 / 2)), (int)(layer._region._worldSurface + 100.0 + (double)num25));
								while (layer.OceanDepths(x, num26))
								{
									x = layer.Evil.SourceRandom.Next(num14 - num25, num15 + num25);
									num26 = layer.Evil.SourceRandom.Next((int)(layer._region._worldSurface - (double)(num25 / 2)), (int)(layer._region._worldSurface + 100.0 + (double)num25));
								}
								if (num24 > 100)
								{
									num25++;
									num24 = 0;
								}
								layer.SelectEventColumn(x);
								if (!layer.Cell(x, num26).HasTile)
								{
									for (; !layer.Cell(x, num26).HasTile; num26++)
									{
									}
									num26--;
								}
								else
								{
									while (layer.Cell(x, num26).HasTile && (double)num26 > layer._region._worldSurface)
									{
										num26--;
									}
								}
								if ((num25 > 10 || (layer.Cell(x, num26 + 1).HasTile && layer.Cell(x, num26 + 1).TileType == 203)) && !layer.IsTileNearby(x, num26, 26, 3))
								{
									PlaceAltar(layer, x, num26, 26, 1);
									if (layer.Cell(x, num26).TileType == 26)
									{
										flag4 = true;
									}
								}
								if (num25 > 100)
								{
									flag4 = true;
								}
							}
						}
					}
					CrimPlaceHearts(layer);
				}
				if (both)
				{
					flag = false;
				}
				if (!flag)
				{

					List<(int Center, long Axis)>? sources = BiomeLayout.SurfaceSources(region, BiomeType.Corruption);
					for (int num27 = 0; num27 < (sources?.Count ?? (int)Math.Ceiling(num8)); num27++)
					{
						int num28 = num3;
						int num29 = num4;
						int num30 = num;
						int num31 = num2;

						bool flag5 = false;
						int num32 = 0;
						int num33 = 0;
						int num34 = 0;
						if (sources != null)
						{
							(num32, num33, num34) = SourceExtent(layer, sources[num27]);
							if (num33 >= num34) continue;
							flag5 = true;
						}
						while (!flag5)
						{
							flag5 = true;
							int num35 = layer._settings.Width / 2;
							int num36 = 200;
							num32 = ((!both) ? layer.Evil.SourceRandom.Next(num6, layer._settings.Width - num6) : (layer._settings.CrimsonLeft ? layer.Evil.SourceRandom.Next((int)((double)layer._settings.Width * 0.5), layer._settings.Width - num6) : layer.Evil.SourceRandom.Next(num6, (int)((double)layer._settings.Width * 0.5))));
							num33 = num32 - layer.Evil.SourceRandom.Next(200) - 100;
							num34 = num32 + layer.Evil.SourceRandom.Next(200) + 100;
							if (num33 < BeachDistance)
							{
								num33 = BeachDistance;
							}
							if (num34 > layer._settings.Width - BeachDistance)
							{
								num34 = layer._settings.Width - BeachDistance;
							}
							if (num32 < num33 + 50)
							{
								num32 = num33 + 50;
							}
							if (num32 > num34 - 50)
							{
								num32 = num34 - 50;
							}
							if (num33 < layer._settings.DungeonLocation + num7 && num34 > layer._settings.DungeonLocation - num7)
							{
								flag5 = false;
							}
							if (!layer._settings.Remix)
							{
								if (!layer._settings.Anniversary)
								{
									if (num32 > num35 - num36 && num32 < num35 + num36)
									{
										flag5 = false;
									}
									if (num33 > num35 - num36 && num33 < num35 + num36)
									{
										flag5 = false;
									}
									if (num34 > num35 - num36 && num34 < num35 + num36)
									{
										flag5 = false;
									}
								}
								if (num32 > desertLeft && num32 < desertRight)
								{
									flag5 = false;
								}
								if (num33 > desertLeft && num33 < desertRight)
								{
									flag5 = false;
								}
								if (num34 > desertLeft && num34 < desertRight)
								{
									flag5 = false;
								}
								if (num33 < num29 && num34 > num28)
								{
									num28++;
									num29--;
									flag5 = false;
								}
								if (num33 < num31 && num34 > num30)
								{
									num30++;
									num31--;
									flag5 = false;
								}
							}
						}
						layer.SelectEventColumn(num32);
						int num37 = 0;
						for (int num38 = num33; num38 < num34; num38++)
						{
							if (num37 > 0)
							{
								num37--;
							}
							if (num38 == num32 || num37 == 0)
							{
								for (int num39 = (int)layer._region._surfaceLow; (double)num39 < layer._region._worldSurface - 1.0; num39++)
								{
									if (layer.Cell(num38, num39).HasTile || layer.Cell(num38, num39).WallType > 0)
									{
										if (num38 == num32)
										{
											num37 = 20;
											ChasmRunner(layer, num38, num39, layer.Evil.SourceRandom.Next(150) + 150, makeOrb: true);
											layer.SelectEventColumn(num32);
										}
										else if (layer.Evil.SourceRandom.Next(35) == 0 && num37 == 0)
										{
											num37 = 30;
											bool makeOrb = true;
											ChasmRunner(layer, num38, num39, layer.Evil.SourceRandom.Next(50) + 50, makeOrb);
											layer.SelectEventColumn(num32);
										}
										break;
									}
								}
							}
							for (int num40 = (int)layer._region._surfaceLow; (double)num40 < layer._region._worldSurface - 1.0; num40++)
							{
								if (layer.Cell(num38, num40).HasTile)
								{
									int num41 = num40 + layer.Evil.SourceRandom.Next(10, 14);
									for (int num42 = num40; num42 < num41; num42++)
									{
										if (layer.Evil.SurfaceEdges is { } edges && (num38 < edges[num42].Left || num38 >= edges[num42].Right)) continue;
											if (layer.Cell(num38, num42).TileType == 60 && num38 >= num33 + layer.Evil.SourceRandom.Next(5) && num38 < num34 - layer.Evil.SourceRandom.Next(5))
										{
											layer.Cell(num38, num42, true).TileType = 661;
										}
									}
									break;
								}
							}
						}
						ConvertEvilSurface(layer, (num33, num34), false);
						layer.SelectEventColumn(num32);
						for (int num46 = num33; num46 < num34; num46++)
						{
							for (int num47 = 0; num47 < layer._settings.Height - 50; num47++)
							{
								if (layer.Cell(num46, num47) is { HasTile: true, TileType: 31 })
								{
									int num48 = num46 - 13;
									int num49 = num46 + 13;
									int num50 = num47 - 13;
									int num51 = num47 + 13;
									for (int num52 = num48; num52 < num49; num52++)
									{
										if (num52 > 10 && num52 < layer._settings.Width - 10)
										{
											for (int num53 = num50; num53 < num51; num53++)
											{
												if (Math.Abs(num52 - num46) + Math.Abs(num53 - num47) < 9 + layer.Evil.SourceRandom.Next(11) && layer.Evil.SourceRandom.Next(3) != 0 && layer.Cell(num52, num53).TileType != 31)
												{
													layer.Cell(num52, num53, true).HasTile = true;
													layer.Cell(num52, num53, true).TileType = 25;
													if (Math.Abs(num52 - num46) <= 1 && Math.Abs(num53 - num47) <= 1)
													{
														layer.Cell(num52, num53, true).HasTile = false;
													}
												}
												if (layer.Cell(num52, num53).TileType != 31 && Math.Abs(num52 - num46) <= 2 + layer.Evil.SourceRandom.Next(3) && Math.Abs(num53 - num47) <= 2 + layer.Evil.SourceRandom.Next(3))
												{
													layer.Cell(num52, num53, true).HasTile = false;
												}
											}
										}
									}
								}
							}
						}
					}
				}
				foreach ((ChunkCoord key, HashSet<int> indices) in layer.Evil._surfaceWrites)
				{
					JungleBlock block = layer.Region.OwnerInputs[key].Block!;
					List<(int Index, TileSnapshot Tile)> entries = new(indices.Count);
					int left = checked((int)layer.Geometry.GetChunkStartX(key)), top = layer.Geometry.GetChunkStartY(key);
					foreach (int index in indices)
					{
						if (block.Dirty[index]) continue;
						ref readonly TileSnapshot tile = ref block.Tiles[index];
						entries.Add((index, tile));
						layer.Region.GrassWalls?.Observe((left + index / layer.Geometry.Height, top + index % layer.Geometry.Height), in tile);
					}
					if (entries.Count != 0) layer.Evil.SurfaceChanges.Add(key, entries.ToArray());
				}
				layer.Evil._surfaceWrites.Clear();
				layer.Evil.SurfaceEdges = null;
				layer.Evil.SourceRandom = layer._random;
				layer.BindEvents();
			}
		}
		if (!ctx.IsPreparingInput)
		{
			layer.Project(ctx);
			if (layer.Evil.SurfaceChanges.TryGetValue(ctx.RegionOwner, out (int Index, TileSnapshot Tile)[]? surface))
			{
				foreach ((int index, TileSnapshot tile) in surface)
					ctx.Chunk.SetTileWithoutDirty(index / ctx.Geometry.Height, index % ctx.Geometry.Height, tile);
			}
		}
	}

    // 自然蔓延和地形生成共用同一组已通过占地检查的来源。查询不能创建区域或发布Pass。
    internal static (int Left, int Right, Random Random) SourceBounds(TerrainProfile profile, long axis)
    {
        TerrainRegionSettings settings = profile.Regions!;
        int center = ChunkGeometry.FloorMod(axis, settings.Width);
        ChunkRandomState key = new(settings.Seed, axis);
        Random random = new(key.HashRange(0, SourceSalt, 0, int.MaxValue));
        // 沙丘单侧最宽250格，两侧各留出气候格的过渡带。
        const int radius = BiomeStream.RegionWidth / 2 - EdgeInset;
        int left = center - random.Next(100, radius + 1);
        int right = center + random.Next(100, radius + 1);
        int dungeon = settings.Anniversary ? 200 : 100;
        int spawn = settings.BothEvils || settings.Drunk ? 100 : 200;
        long region = ChunkGeometry.FloorDiv(axis, settings.Width);
        BiomeLayout layout = BiomeLayout.At(settings, region);
        int dungeonX = DungeonPass.ResolveLocation(profile, region);
        int hive = layout.DesertRadius + layout.DesertTravel;
        bool blocked = left < 150 || right > settings.Width - 150 ||
            left < dungeonX + dungeon && right > dungeonX - dungeon ||
            !settings.Remix && !settings.Anniversary && left < settings.Width / 2 + spawn && right > settings.Width / 2 - spawn ||
            left < layout.Desert + hive && right > layout.Desert - hive ||
            left < layout.Jungle + layout.JungleRadius && right > layout.Jungle - layout.JungleRadius ||
            OceanBasin.Intersects(profile, ((Int128)axis + (left - center) - CoastBuffer, (Int128)axis + (right - center) + CoastBuffer));
        int pageCenter = BiomeStream.RegionWidth / 2;
        if (!blocked)
        {
            foreach ((int start, int end) in profile.SnowPage(axis).Bands)
                blocked |= left - center < end - pageCenter && right - center > start - pageCenter;
        }
        return blocked ? (0, 0, random) : (left - center, right - center, random);
    }

    private static (int Center, int Left, int Right) SourceExtent(PassLayer layer, (int Center, long Axis) source)
    {
        (int westOffset, int eastOffset, Random random) = SourceBounds(layer.Region.Profile, source.Axis);
        int center = source.Center, left = center + westOffset, right = center + eastOffset;
        if (left < right)
        {
            TerrainRegionSettings settings = layer._settings;
            ChunkRandomState key = new(settings.Seed, source.Axis);
            layer.Evil.SourceRandom = random;
            layer.Evil._heartPositions.Clear();
            CoordinateNoise west = new(key.HashRange(left - center, SourceSalt, 0, int.MaxValue));
            CoordinateNoise east = new(key.HashRange(right - center, SourceSalt, 0, int.MaxValue));
            (int Left, int Right)[] edges = layer.Evil.SurfaceEdges ??= new (int, int)[settings.Height];
            for (int y = layer.Region._surfaceLow; y < layer.Region._worldSurface + 50; y++)
            {
                int insetLeft = (int)(EdgeInset * (0.75 * west.Sample(y, 42) + 0.25 * west.Sample(y, 11)));
                int insetRight = (int)(EdgeInset * (0.75 * east.Sample(y, 42) + 0.25 * east.Sample(y, 11)));
                edges[y] = (left + insetLeft, right - insetRight);
            }
        }
        return (center, left, right);
    }

	internal static (int JungleLeft, int JungleRight, int IceLeft, int IceRight) FindBiomeBounds(
		IRegionalPassContext input, IEnumerable<ChunkCoord> jungleOwners)
	{
		RegionalTerrain region = input.Region;
		ChunkGeometry geometry = input.Geometry;
		int width = region.Settings.Width;
		int surface = region.WorldLayers.Surface;
		int jungleLeft = width, jungleRight = 0, iceLeft = width, iceRight = 0;
		// 普通世界的丛林草来自Jungle留下的泥。蜂蜜世界还会转换普通草地。
		HashSet<ChunkCoord> candidates = new(jungleOwners);
		for (int y = 0; y < surface; y++)
		{
			(int left, int right) = region.Snow.Row(y);
			if (region.Settings.NotTheBees || y >= region.Snow.Fringe) (left, right) = (0, width);
			for (int x = Math.Max(0, left); x < Math.Min(width, right); x += geometry.Width - geometry.GetLocalX(x))
				candidates.Add(geometry.GetChunkCoord(x, y));
		}
		foreach (ChunkCoord owner in candidates)
		{
			int top = geometry.GetChunkStartY(owner);
			if (top >= surface || top == 0 && input is PassLayer layer && layer.IsOpenSky(owner)) continue;
			int left = checked((int)geometry.GetChunkStartX(owner));
			int end = Math.Min(width, left + geometry.Width);
			for (int x = left; x < end; x++)
			{
				bool checkJungle = x < jungleLeft || x > jungleRight;
				bool checkIce = x < iceLeft || x > iceRight;
				if (!checkJungle && !checkIce) continue;
				foreach (ref readonly TileSnapshot tile in input.ReadStoneColumn(x, top, surface - top))
				{
					if (!tile.HasTile) continue;
					if (checkJungle && tile.TileType == TileID.JungleGrass)
					{
						jungleLeft = Math.Min(x, jungleLeft);
						jungleRight = Math.Max(x, jungleRight);
						checkJungle = false;
					}
					else if (checkIce && tile.TileType is TileID.SnowBlock or TileID.IceBlock)
					{
						iceLeft = Math.Min(x, iceLeft);
						iceRight = Math.Max(x, iceRight);
						checkIce = false;
					}
					if (!checkJungle && !checkIce) break;
				}
			}
		}
		return (jungleLeft, jungleRight, iceLeft, iceRight);
	}

    private static void ChasmRunnerSideways(PassLayer layer, int i, int j, int direction, int steps)
    {

        double num = steps;
        Vector2D val = new Vector2D
        {
            X = i,
            Y = j
        };
        Vector2D val2 = new Vector2D
        {
            X = (double)layer.Evil.SourceRandom.Next(10, 21) * 0.1 * (double)direction,
            Y = (double)layer.Evil.SourceRandom.Next(-10, 10) * 0.01
        };
        double num2 = layer.Evil.SourceRandom.Next(5) + 7;
        layer.SelectEventColumn(Math.Clamp(i, 0, layer._settings.Width - 1));
        while (num2 > 0.0)
        {
            // 收缩每步可能减零，剩余轨迹按一次刻刷的起点取页。
            if (num <= 0.0) layer.SelectEventColumn(Math.Clamp((int)val.X, 0, layer._settings.Width - 1));
            if (num > 0.0)
            {
                num2 += (double)layer.Evil.SourceRandom.Next(3);
                num2 -= (double)layer.Evil.SourceRandom.Next(3);
                if (num2 < 7.0)
                {
                    num2 = 7.0;
                }
                if (num2 > 20.0)
                {
                    num2 = 20.0;
                }
                if (num == 1.0 && num2 < 10.0)
                {
                    num2 = 10.0;
                }
            }
            else
            {
                num2 -= (double)layer.Evil.SourceRandom.Next(4);
            }
            if (val.Y > layer._region._rockLayer && num > 0.0)
            {
                num = 0.0;
            }
            num -= 1.0;
            int num3 = (int)(val.X - num2 * 0.5);
            int num4 = (int)(val.X + num2 * 0.5);
            int num5 = (int)(val.Y - num2 * 0.5);
            int num6 = (int)(val.Y + num2 * 0.5);
            if (num3 < 0)
            {
                num3 = 0;
            }
            if (num4 > layer._settings.Width - 1)
            {
                num4 = layer._settings.Width - 1;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            for (int k = num3; k < num4; k++)
            {
                for (int l = num5; l < num6; l++)
                {
                    if (Math.Abs((double)k - val.X) + Math.Abs((double)l - val.Y) < num2 * 0.5 * (1.0 + (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.015) && layer.Cell(k, l).TileType != 31 && layer.Cell(k, l).TileType != 22)
                    {
                        layer.Cell(k, l, true).HasTile = false;
                    }
                }
            }
            val += val2;
            val2.Y += (double)layer.Evil.SourceRandom.Next(-10, 10) * 0.1;
            if (val.Y < (double)(j - 20))
            {
                val2.Y += (double)layer.Evil.SourceRandom.Next(20) * 0.01;
            }
            if (val.Y > (double)(j + 20))
            {
                val2.Y -= (double)layer.Evil.SourceRandom.Next(20) * 0.01;
            }
            if (val2.Y < -0.5)
            {
                val2.Y = -0.5;
            }
            if (val2.Y > 0.5)
            {
                val2.Y = 0.5;
            }
            val2.X += (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.01;
            switch (direction)
            {
            case -1:
                if (val2.X > -0.5)
                {
                    val2.X = -0.5;
                }
                if (val2.X < -2.0)
                {
                    val2.X = -2.0;
                }
                break;
            case 1:
                if (val2.X < 0.5)
                {
                    val2.X = 0.5;
                }
                if (val2.X > 2.0)
                {
                    val2.X = 2.0;
                }
                break;
            }
            num3 = (int)(val.X - num2 * 1.1);
            num4 = (int)(val.X + num2 * 1.1);
            num5 = (int)(val.Y - num2 * 1.1);
            num6 = (int)(val.Y + num2 * 1.1);
            if (num3 < 1)
            {
                num3 = 1;
            }
            if (num4 > layer._settings.Width - 1)
            {
                num4 = layer._settings.Width - 1;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            for (int m = num3; m < num4; m++)
            {
                for (int n = num5; n < num6; n++)
                {
                    if (Math.Abs((double)m - val.X) + Math.Abs((double)n - val.Y) < num2 * 1.1 * (1.0 + (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.015) && layer.Cell(m, n).WallType != 3)
                    {
                        if (layer.Cell(m, n).TileType != 25 && n > j + layer.Evil.SourceRandom.Next(3, 20))
                        {
                            layer.Cell(m, n, true).HasTile = true;
                        }
                        layer.Cell(m, n, true).HasTile = true;
                        if (layer.Cell(m, n).TileType != 31 && layer.Cell(m, n).TileType != 22)
                        {
                            layer.Cell(m, n, true).TileType = 25;
                        }
                        if (layer.Cell(m, n).WallType == 2)
                        {
                            layer.Cell(m, n, true).WallType = 0;
                        }
                    }
                }
            }
            for (int num7 = num3; num7 < num4; num7++)
            {
                for (int num8 = num5; num8 < num6; num8++)
                {
                    if (Math.Abs((double)num7 - val.X) + Math.Abs((double)num8 - val.Y) < num2 * 1.1 * (1.0 + (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.015) && layer.Cell(num7, num8).WallType != 3)
                    {
                        if (layer.Cell(num7, num8).TileType != 31 && layer.Cell(num7, num8).TileType != 22)
                        {
                            layer.Cell(num7, num8, true).TileType = 25;
                        }
                        layer.Cell(num7, num8, true).HasTile = true;
                        layer.PlaceEvilWall(num7, num8, 3, mute: true);
                    }
                }
            }
        }
        if (layer.Evil.SourceRandom.Next(3) == 0)
        {
            int num9 = (int)val.X;
            layer.SelectEventColumn(num9);
            int num10;
            for (num10 = (int)val.Y; !layer.Cell(num9, num10).HasTile; num10++)
            {
            }
            layer.RunUnderworldRunner(num9, num10, layer.Evil.SourceRandom.Next(2, 6), layer.Evil.SourceRandom.Next(3, 7), 22);
        }
    }

    private static void CrimStart(PassLayer layer, int i, int j)
    {

        int crimDir = 1;
        int k = j;
        if ((double)k > layer._region._worldSurface)
        {
            k = (int)layer._region._worldSurface;
        }
        for (; !layer.SolidCell(i, k); k++)
        {
        }
        int num = k;
        Vector2D val = default(Vector2D);
        val = new Vector2D((double)i, (double)k);
        Vector2D val2 = default(Vector2D);
        val2 = new Vector2D((double)layer.Evil.SourceRandom.Next(-20, 21) * 0.1, (double)layer.Evil.SourceRandom.Next(20, 201) * 0.01);
        if (val2.X < 0.0)
        {
            crimDir = -1;
        }
        double num2 = layer.Evil.SourceRandom.Next(15, 26);
        bool flag = true;
        int num3 = 0;
        while (flag)
        {
            num2 += (double)layer.Evil.SourceRandom.Next(-50, 51) * 0.01;
            if (num2 < 15.0)
            {
                num2 = 15.0;
            }
            if (num2 > 25.0)
            {
                num2 = 25.0;
            }
            for (int l = (int)(val.X - num2 / 2.0); (double)l < val.X + num2 / 2.0; l++)
            {
                for (int m = (int)(val.Y - num2 / 2.0); (double)m < val.Y + num2 / 2.0; m++)
                {
                    if (m > num)
                    {
                        if (Math.Abs((double)l - val.X) + Math.Abs((double)m - val.Y) < num2 * 0.3)
                        {
                            layer.Cell(l, m, true).HasTile = false;
                            layer.Cell(l, m, true).WallType = 83;
                        }
                        else if (Math.Abs((double)l - val.X) + Math.Abs((double)m - val.Y) < num2 * 0.8 && layer.Cell(l, m).WallType != 83)
                        {
                            layer.Cell(l, m, true).HasTile = true;
                            layer.Cell(l, m, true).TileType = 203;
                            if (Math.Abs((double)l - val.X) + Math.Abs((double)m - val.Y) < num2 * 0.6)
                            {
                                layer.Cell(l, m, true).WallType = 83;
                            }
                        }
                    }
                    else if (Math.Abs((double)l - val.X) + Math.Abs((double)m - val.Y) < num2 * 0.3 && layer.Cell(l, m).HasTile)
                    {
                        layer.Cell(l, m, true).HasTile = false;
                        layer.Cell(l, m, true).WallType = 83;
                    }
                }
            }
            if (val.X > (double)(i + 50))
            {
                num3 = -100;
            }
            if (val.X < (double)(i - 50))
            {
                num3 = 100;
            }
            if (num3 < 0)
            {
                val2.X -= (double)layer.Evil.SourceRandom.Next(20, 51) * 0.01;
            }
            else if (num3 > 0)
            {
                val2.X += (double)layer.Evil.SourceRandom.Next(20, 51) * 0.01;
            }
            else
            {
                val2.X += (double)layer.Evil.SourceRandom.Next(-50, 51) * 0.01;
            }
            val2.Y += (double)layer.Evil.SourceRandom.Next(-50, 51) * 0.01;
            if (val2.Y < 0.25)
            {
                val2.Y = 0.25;
            }
            if (val2.Y > 2.0)
            {
                val2.Y = 2.0;
            }
            if (val2.X < -2.0)
            {
                val2.X = -2.0;
            }
            if (val2.X > 2.0)
            {
                val2.X = 2.0;
            }
            val += val2;
            if (val.Y > layer._region._worldSurface + 100.0)
            {
                flag = false;
            }
        }
        num2 = layer.Evil.SourceRandom.Next(40, 55);
        for (int n = 0; n < 50; n++)
        {
            int num4 = (int)val.X + layer.Evil.SourceRandom.Next(-20, 21);
            int num5 = (int)val.Y + layer.Evil.SourceRandom.Next(-20, 21);
            for (int num6 = (int)((double)num4 - num2 / 2.0); (double)num6 < (double)num4 + num2 / 2.0; num6++)
            {
                for (int num7 = (int)((double)num5 - num2 / 2.0); (double)num7 < (double)num5 + num2 / 2.0; num7++)
                {
                    double num8 = Math.Abs(num6 - num4);
                    double num9 = Math.Abs(num7 - num5);
                    double num10 = 1.0 + (double)layer.Evil.SourceRandom.Next(-20, 21) * 0.01;
                    double num11 = 1.0 + (double)layer.Evil.SourceRandom.Next(-20, 21) * 0.01;
                    double num12 = num8 * num10;
                    num9 *= num11;
                    double num13 = Math.Sqrt(num12 * num12 + num9 * num9);
                    if (num13 < num2 * 0.25)
                    {
                        layer.Cell(num6, num7, true).HasTile = false;
                        layer.Cell(num6, num7, true).WallType = 83;
                    }
                    else if (num13 < num2 * 0.4 && layer.Cell(num6, num7).WallType != 83)
                    {
                        layer.Cell(num6, num7, true).HasTile = true;
                        layer.Cell(num6, num7, true).TileType = 203;
                        if (num13 < num2 * 0.35)
                        {
                            layer.Cell(num6, num7, true).WallType = 83;
                        }
                    }
                }
            }
        }
        int num14 = layer.Evil.SourceRandom.Next(5, 9);
        Vector2D[] array = new Vector2D[num14];
        Vector2D val3 = default(Vector2D);
        for (int num15 = 0; num15 < num14; num15++)
        {
            int num16 = (int)val.X;
            int num17 = (int)val.Y;
            int num18 = 0;
            bool flag2 = true;
            val3 = new Vector2D((double)layer.Evil.SourceRandom.Next(-20, 21) * 0.15, (double)layer.Evil.SourceRandom.Next(0, 21) * 0.15);
            while (flag2)
            {
                val3 = new Vector2D((double)layer.Evil.SourceRandom.Next(-20, 21) * 0.15, (double)layer.Evil.SourceRandom.Next(0, 21) * 0.15);
                while (Math.Abs(val3.X) + Math.Abs(val3.Y) < 1.5)
                {
                    val3 = new Vector2D((double)layer.Evil.SourceRandom.Next(-20, 21) * 0.15, (double)layer.Evil.SourceRandom.Next(0, 21) * 0.15);
                }
                flag2 = false;
                for (int num19 = 0; num19 < num15; num19++)
                {
                    if (val2.X > array[num19].X - 0.75 && val2.X < array[num19].X + 0.75 && val2.Y > array[num19].Y - 0.75 && val2.Y < array[num19].Y + 0.75)
                    {
                        flag2 = true;
                        num18++;
                        break;
                    }
                }
                if (num18 > 10000)
                {
                    break;
                }
            }
            array[num15] = val3;
            CrimVein(layer, new Vector2D((double)num16, (double)num17), val3);
        }
        layer.SelectEventColumn(i);
        int num20 = layer._settings.Width;
        int num21 = 0;
        val.X = i;
        val.Y = num;
        num2 = layer.Evil.SourceRandom.Next(25, 35);
        double num22 = layer.Evil.SourceRandom.Next(0, 6);
        for (int num23 = 0; num23 < 50; num23++)
        {
            if (num22 > 0.0)
            {
                double num24 = (double)layer.Evil.SourceRandom.Next(10, 30) * 0.01;
                num22 -= num24;
                val.Y -= num24;
            }
            int num25 = (int)val.X + layer.Evil.SourceRandom.Next(-2, 3);
            int num26 = (int)val.Y + layer.Evil.SourceRandom.Next(-2, 3);
            for (int num27 = (int)((double)num25 - num2 / 2.0); (double)num27 < (double)num25 + num2 / 2.0; num27++)
            {
                for (int num28 = (int)((double)num26 - num2 / 2.0); (double)num28 < (double)num26 + num2 / 2.0; num28++)
                {
                    double num29 = Math.Abs(num27 - num25);
                    double num30 = Math.Abs(num28 - num26);
                    double num31 = 1.0 + (double)layer.Evil.SourceRandom.Next(-20, 21) * 0.005;
                    double num32 = 1.0 + (double)layer.Evil.SourceRandom.Next(-20, 21) * 0.005;
                    double num33 = num29 * num31;
                    num30 *= num32;
                    double num34 = Math.Sqrt(num33 * num33 + num30 * num30);
                    if (num34 < num2 * 0.2 * ((double)layer.Evil.SourceRandom.Next(90, 111) * 0.01))
                    {
                        layer.Cell(num27, num28, true).HasTile = false;
                        layer.Cell(num27, num28, true).WallType = 83;
                    }
                    else
                    {
                        if (!(num34 < num2 * 0.45))
                        {
                            continue;
                        }
                        if (num27 < num20)
                        {
                            num20 = num27;
                        }
                        if (num27 > num21)
                        {
                            num21 = num27;
                        }
                        if (layer.Cell(num27, num28).WallType != 83)
                        {
                            layer.Cell(num27, num28, true).HasTile = true;
                            layer.Cell(num27, num28, true).TileType = 203;
                            if (num34 < num2 * 0.35)
                            {
                                layer.Cell(num27, num28, true).WallType = 83;
                            }
                        }
                    }
                }
            }
        }
        for (int num35 = num20; num35 <= num21; num35++)
        {
            int num36;
            for (num36 = num; (layer.Cell(num35, num36).TileType == 203 && layer.Cell(num35, num36).HasTile) || layer.Cell(num35, num36).WallType == 83; num36++)
            {
            }
            int num37 = layer.Evil.SourceRandom.Next(15, 20);
            for (; !layer.Cell(num35, num36).HasTile; num36++)
            {
                if (num37 <= 0)
                {
                    break;
                }
                if (layer.Cell(num35, num36).WallType == 83)
                {
                    break;
                }
                num37--;
                layer.Cell(num35, num36, true).TileType = 203;
                layer.Cell(num35, num36, true).HasTile = true;
            }
        }
        CrimEnt(layer, val, crimDir);
    }

    private static void CrimPlaceHearts(PassLayer layer)
    {
        int num = 16;
        for (int i = 0; i < layer.Evil._heartPositions.Count; i++)
        {
            num = layer.Evil.SourceRandom.Next(16, 21);
            int x = layer.Evil._heartPositions[i].X;
            int y = layer.Evil._heartPositions[i].Y;
            layer.SelectEventColumn(x);
            for (int j = x - num / 2; j < x + num / 2; j++)
            {
                for (int k = y - num / 2; k < y + num / 2; k++)
                {
                    double num2 = Math.Abs(j - x);
                    double num3 = Math.Abs(k - y);
                    if (Math.Sqrt(num2 * num2 + num3 * num3) < (double)num * 0.4)
                    {
                        layer.Cell(j, k, true).HasTile = true;
                        layer.Cell(j, k, true).TileType = 203;
                        layer.Cell(j, k, true).WallType = 83;
                    }
                }
            }
        }
        for (int l = 0; l < layer.Evil._heartPositions.Count; l++)
        {
            num = layer.Evil.SourceRandom.Next(10, 14);
            int x2 = layer.Evil._heartPositions[l].X;
            int y2 = layer.Evil._heartPositions[l].Y;
            layer.SelectEventColumn(x2);
            for (int m = x2 - num / 2; m < x2 + num / 2; m++)
            {
                for (int n = y2 - num / 2; n < y2 + num / 2; n++)
                {
                    double num4 = Math.Abs(m - x2);
                    double num5 = Math.Abs(n - y2);
                    if (Math.Sqrt(num4 * num4 + num5 * num5) < (double)num * 0.3)
                    {
                        layer.Cell(m, n, true).HasTile = false;
                        layer.Cell(m, n, true).WallType = 83;
                    }
                }
            }
        }
        for (int num6 = 0; num6 < layer.Evil._heartPositions.Count; num6++)
        {
            AddShadowOrb(layer, layer.Evil._heartPositions[num6].X, layer.Evil._heartPositions[num6].Y, layer._settings.BothEvils || layer._settings.Crimson);
        }
    }

    private static void CrimEnt(PassLayer layer, Vector2D position, int crimDir)
    {

        double num = 0.0;
        double num2 = layer.Evil.SourceRandom.Next(6, 11);
        bool flag = true;
        Vector2D val = default(Vector2D);
        val = new Vector2D(2.0, (double)layer.Evil.SourceRandom.Next(-20, 0) * 0.01);
        val.X *= -crimDir;
        while (flag)
        {
            // 命中猩红石会重置20步计数，从下一步开始新的一段。
            if (num == 0.0) layer.SelectEventColumn((int)position.X);
            num += 1.0;
            if (num >= 20.0)
            {
                flag = false;
            }
            num2 += (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.02;
            if (num2 < 6.0)
            {
                num2 = 6.0;
            }
            if (num2 > 10.0)
            {
                num2 = 10.0;
            }
            for (int i = (int)(position.X - num2 / 2.0); (double)i < position.X + num2 / 2.0; i++)
            {
                for (int j = (int)(position.Y - num2 / 2.0); (double)j < position.Y + num2 / 2.0; j++)
                {
                    double num3 = Math.Abs((double)i - position.X);
                    double num4 = Math.Abs((double)j - position.Y);
                    if (Math.Sqrt(num3 * num3 + num4 * num4) < num2 * 0.5 && layer.Cell(i, j).HasTile && layer.Cell(i, j).TileType == 203)
                    {
                        layer.Cell(i, j, true).HasTile = false;
                        flag = true;
                        num = 0.0;
                    }
                }
            }
            position += val;
        }
    }

    private static void CrimVein(PassLayer layer, Vector2D position, Vector2D velocity)
    {

        layer.SelectEventColumn((int)position.X);
        double num = layer.Evil.SourceRandom.Next(15, 26);
        bool flag = true;
        Vector2D val = velocity;
        Vector2D val2 = position;
        int num2 = layer.Evil.SourceRandom.Next(100, 150);
        if (velocity.Y < 0.0)
        {
            num2 -= 25;
        }
        while (flag)
        {
            num += (double)layer.Evil.SourceRandom.Next(-50, 51) * 0.02;
            if (num < 15.0)
            {
                num = 15.0;
            }
            if (num > 25.0)
            {
                num = 25.0;
            }
            for (int i = (int)(position.X - num / 2.0); (double)i < position.X + num / 2.0; i++)
            {
                for (int j = (int)(position.Y - num / 2.0); (double)j < position.Y + num / 2.0; j++)
                {
                    double num3 = Math.Abs((double)i - position.X);
                    double num4 = Math.Abs((double)j - position.Y);
                    double num5 = Math.Sqrt(num3 * num3 + num4 * num4);
                    if (num5 < num * 0.2)
                    {
                        layer.Cell(i, j, true).HasTile = false;
                        layer.Cell(i, j, true).WallType = 83;
                    }
                    else if (num5 < num * 0.5 && layer.Cell(i, j).WallType != 83)
                    {
                        layer.Cell(i, j, true).HasTile = true;
                        layer.Cell(i, j, true).TileType = 203;
                        if (num5 < num * 0.4)
                        {
                            layer.Cell(i, j, true).WallType = 83;
                        }
                    }
                }
            }
            velocity.X += (double)layer.Evil.SourceRandom.Next(-50, 51) * 0.05;
            velocity.Y += (double)layer.Evil.SourceRandom.Next(-50, 51) * 0.05;
            if (velocity.Y < val.Y - 0.75)
            {
                velocity.Y = val.Y - 0.75;
            }
            if (velocity.Y > val.Y + 0.75)
            {
                velocity.Y = val.Y + 0.75;
            }
            if (velocity.X < val.X - 0.75)
            {
                velocity.X = val.X - 0.75;
            }
            if (velocity.X > val.X + 0.75)
            {
                velocity.X = val.X + 0.75;
            }
            position += velocity;
            if (Math.Abs(position.X - val2.X) + Math.Abs(position.Y - val2.Y) > (double)num2)
            {
                flag = false;
            }
        }
        layer.Evil._heartPositions.Add(((int)position.X, (int)position.Y));

    }

    private static void ChasmRunner(PassLayer layer, int i, int j, int steps, bool makeOrb = false)
    {

        bool flag = false;
        bool flag2 = false;
        bool flag3 = false;
        if (!makeOrb)
        {
            flag2 = true;
        }
        double num = steps;
        Vector2D val = new Vector2D
        {
            X = i,
            Y = j
        };
        Vector2D val2 = new Vector2D
        {
            X = (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.1,
            Y = (double)layer.Evil.SourceRandom.Next(11) * 0.2 + 0.5
        };
        int num2 = 5;
        double num3 = layer.Evil.SourceRandom.Next(5) + 7;
        while (num3 > 0.0)
        {
            if (num > 0.0)
            {
                num3 += (double)layer.Evil.SourceRandom.Next(3);
                num3 -= (double)layer.Evil.SourceRandom.Next(3);
                if (num3 < 7.0)
                {
                    num3 = 7.0;
                }
                if (num3 > 20.0)
                {
                    num3 = 20.0;
                }
                if (num == 1.0 && num3 < 10.0)
                {
                    num3 = 10.0;
                }
            }
            else if (val.Y > layer._region._worldSurface + 45.0)
            {
                num3 -= (double)layer.Evil.SourceRandom.Next(4);
            }
            if (val.Y > layer._region._rockLayer && num > 0.0)
            {
                num = 0.0;
            }
            num -= 1.0;
            if (!flag && val.Y > layer._region._worldSurface + 20.0)
            {
                flag = true;
                ChasmRunnerSideways(layer, (int)val.X, (int)val.Y, -1, layer.Evil.SourceRandom.Next(20, 40));
                ChasmRunnerSideways(layer, (int)val.X, (int)val.Y, 1, layer.Evil.SourceRandom.Next(20, 40));
            }
            int num4;
            int num5;
            int num6;
            int num7;
            int eventX = Math.Clamp((int)val.X, 0, layer._settings.Width - 1);
            if (num > (double)num2)
            {
                layer.SelectEventColumn(eventX);
                num4 = (int)(val.X - num3 * 0.5);
                num5 = (int)(val.X + num3 * 0.5);
                num6 = (int)(val.Y - num3 * 0.5);
                num7 = (int)(val.Y + num3 * 0.5);
                if (num4 < 0)
                {
                    num4 = 0;
                }
                if (num5 > layer._settings.Width - 1)
                {
                    num5 = layer._settings.Width - 1;
                }
                if (num6 < 0)
                {
                    num6 = 0;
                }
                if (num7 > layer._settings.Height)
                {
                    num7 = layer._settings.Height;
                }
                for (int k = num4; k < num5; k++)
                {
                    for (int l = num6; l < num7; l++)
                    {
                        if (Math.Abs((double)k - val.X) + Math.Abs((double)l - val.Y) < num3 * 0.5 * (1.0 + (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.015) && layer.Cell(k, l).TileType != 31 && layer.Cell(k, l).TileType != 22)
                        {
                            layer.Cell(k, l, true).HasTile = false;
                        }
                    }
                }
            }
            if (num <= 2.0 && val.Y < layer._region._worldSurface + 45.0)
            {
                num = 2.0;
            }
            if (num <= 0.0)
            {
                if (!flag2)
                {
                    flag2 = true;
                    AddShadowOrb(layer, (int)val.X, (int)val.Y, !layer._settings.BothEvils && layer._settings.Crimson);
                }
                else if (!flag3)
                {
                    flag3 = false;
                    bool flag4 = false;
                    int num8 = 0;
                    while (!flag4)
                    {
                        int num9 = layer.Evil.SourceRandom.Next((int)val.X - 25, (int)val.X + 25);
                        int num10 = layer.Evil.SourceRandom.Next((int)val.Y - 50, (int)val.Y);
                        if (num9 < 5)
                        {
                            num9 = 5;
                        }
                        if (num9 > layer._settings.Width - 5)
                        {
                            num9 = layer._settings.Width - 5;
                        }
                        if (num10 < 5)
                        {
                            num10 = 5;
                        }
                        if (num10 > layer._settings.Height - 5)
                        {
                            num10 = layer._settings.Height - 5;
                        }
                        if ((double)num10 > layer._region._worldSurface)
                        {
                            layer.SelectEventColumn(num9);
                            if (!layer.IsTileNearby(num9, num10, 26, 3))
                            {
                                PlaceAltar(layer, num9, num10, 26);
                            }
                            if (layer.Cell(num9, num10).TileType == 26)
                            {
                                flag4 = true;
                                continue;
                            }
                            num8++;
                            if (num8 >= 10000)
                            {
                                flag4 = true;
                            }
                        }
                        else
                        {
                            flag4 = true;
                        }
                    }
                }
            }
            val += val2;
            val2.X += (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.01;
            if (val2.X > 0.3)
            {
                val2.X = 0.3;
            }
            if (val2.X < -0.3)
            {
                val2.X = -0.3;
            }
            // 竖向停留和随机收缩都可能延长裂隙，填石沿用本次刻刷的起点。
            layer.SelectEventColumn(eventX);
            num4 = (int)(val.X - num3 * 1.1);
            num5 = (int)(val.X + num3 * 1.1);
            num6 = (int)(val.Y - num3 * 1.1);
            num7 = (int)(val.Y + num3 * 1.1);
            if (num4 < 1)
            {
                num4 = 1;
            }
            if (num5 > layer._settings.Width - 1)
            {
                num5 = layer._settings.Width - 1;
            }
            if (num6 < 0)
            {
                num6 = 0;
            }
            if (num7 > layer._settings.Height)
            {
                num7 = layer._settings.Height;
            }
            for (int m = num4; m < num5; m++)
            {
                for (int n = num6; n < num7; n++)
                {
                    if (Math.Abs((double)m - val.X) + Math.Abs((double)n - val.Y) < num3 * 1.1 * (1.0 + (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.015))
                    {
                        if (layer.Cell(m, n).TileType != 25 && n > j + layer.Evil.SourceRandom.Next(3, 20))
                        {
                            layer.Cell(m, n, true).HasTile = true;
                        }
                        if (steps <= num2)
                        {
                            layer.Cell(m, n, true).HasTile = true;
                        }
                        if (layer.Cell(m, n).TileType != 31)
                        {
                            layer.Cell(m, n, true).TileType = 25;
                        }
                    }
                }
            }
            for (int num11 = num4; num11 < num5; num11++)
            {
                for (int num12 = num6; num12 < num7; num12++)
                {
                    if (Math.Abs((double)num11 - val.X) + Math.Abs((double)num12 - val.Y) < num3 * 1.1 * (1.0 + (double)layer.Evil.SourceRandom.Next(-10, 11) * 0.015))
                    {
                        if (layer.Cell(num11, num12).TileType != 31)
                        {
                            layer.Cell(num11, num12, true).TileType = 25;
                        }
                        if (steps <= num2)
                        {
                            layer.Cell(num11, num12, true).HasTile = true;
                        }
                        if (num12 > j + layer.Evil.SourceRandom.Next(3, 20))
                        {
                            layer.Cell(num11, num12, true).WallType = 3;
                        }
                    }
                }
            }
        }
    }

    private static void AddShadowOrb(PassLayer layer, int x, int y, bool crimson)
    {
        if (x < 10 || x > layer._settings.Width - 10 || y < 10 || y > layer._settings.Height - 10)
        {
            return;
        }
        layer.SelectEventColumn(x);
        for (int i = x - 1; i < x + 1; i++)
        {
            for (int j = y - 1; j < y + 1; j++)
            {
                if (layer.Cell(i, j).HasTile && layer.Cell(i, j).TileType == 31)
                {
                    return;
                }
            }
        }
        short num = 0;
        if (crimson)
        {
            num += 36;
        }
        layer.Cell(x - 1, y - 1, true).HasTile = true;
        layer.Cell(x - 1, y - 1, true).TileType = 31;
        layer.Cell(x - 1, y - 1, true).FrameX = num;
        layer.Cell(x - 1, y - 1, true).FrameY = 0;
        layer.Cell(x, y - 1, true).HasTile = true;
        layer.Cell(x, y - 1, true).TileType = 31;
        layer.Cell(x, y - 1, true).FrameX = (short)(18 + num);
        layer.Cell(x, y - 1, true).FrameY = 0;
        layer.Cell(x - 1, y, true).HasTile = true;
        layer.Cell(x - 1, y, true).TileType = 31;
        layer.Cell(x - 1, y, true).FrameX = num;
        layer.Cell(x - 1, y, true).FrameY = 18;
        layer.Cell(x, y, true).HasTile = true;
        layer.Cell(x, y, true).TileType = 31;
        layer.Cell(x, y, true).FrameX = (short)(18 + num);
        layer.Cell(x, y, true).FrameY = 18;
    }

    private static void ConvertEvilSurface(PassLayer layer, (int Left, int Right) extent, bool crimson)
    {
        int depth = layer._region._worldSurface + 40;
        for (int x = extent.Left; x < extent.Right; x++)
        {
            // 蔓延起点固定在本列，递归最远读到SpreadDepth外再一格。
            layer.SelectEventColumn(x);
            depth = Math.Clamp(depth + layer.Evil.SourceRandom.Next(-2, 3), layer._region._worldSurface + 30, layer._region._worldSurface + 50);
            bool first = true;
            for (int y = layer._region._surfaceLow; y < depth; y++)
            {
                ref TileSnapshot tile = ref layer.Cell(x, y);
                if (!tile.HasTile) continue;
                (int left, int right) = layer.Evil.SurfaceEdges?[y] ?? extent;
                if (x < left || x >= right)
                {
                    first = false;
                    continue;
                }
                ushort original = tile.TileType, wall = tile.WallType;
                if (original == TileID.Sand && x >= left + layer.Evil.SourceRandom.Next(5) && x <= right - layer.Evil.SourceRandom.Next(5))
                    tile.TileType = (ushort)(crimson ? 234 : 112);
                if (first && y < layer._region._worldSurface - 1 && original is TileID.Dirt or TileID.Mud)
                    layer.SpreadGrass(x, y, original, original == TileID.Mud ? (crimson ? 662 : 661) : (crimson ? 199 : 23));
                first = false;
                tile.WallType = wall switch { 216 => (ushort)(crimson ? 218 : 217), 187 => (ushort)(crimson ? 221 : 220), _ => wall };
                tile.TileType = tile.TileType switch
                {
                    TileID.Stone when x >= left + layer.Evil.SourceRandom.Next(5) && x <= right - layer.Evil.SourceRandom.Next(5) => (ushort)(crimson ? 203 : 25),
                    TileID.Grass => (ushort)(crimson ? 199 : 23), TileID.JungleGrass => (ushort)(crimson ? 662 : 661),
                    TileID.IceBlock => (ushort)(crimson ? 200 : 163), TileID.Sandstone => (ushort)(crimson ? 401 : 400),
                    TileID.HardenedSand => (ushort)(crimson ? 399 : 398), _ => tile.TileType
                };
                if (original == tile.TileType && wall == tile.WallType) continue;
                ChunkCoord owner = layer._geometry.GetChunkCoord(x, y);
                if (!layer.Evil._surfaceWrites.TryGetValue(owner, out HashSet<int>? indices))
                    layer.Evil._surfaceWrites.Add(owner, indices = new HashSet<int>());
                indices.Add(layer._geometry.GetLocalX(x) * layer._geometry.Height + layer._geometry.GetLocalY(y));
            }
        }
    }

    private static void PlaceAltar(PassLayer layer, int x, int y, ushort type, int style = 0)
    {
        if (x < 5 || y < 5 || x > layer._settings.Width - 5 || y > layer._settings.Height - 5) return;
        for (int col = x - 1; col <= x + 1; col++)
        {
            if (layer.Cell(col,y).HasTile || layer.Cell(col,y-1).HasTile || !layer.SolidCell(col,y+1) || TileID.Sets.Boulders[layer.Cell(col,y+1).TileType]) return;
        }
        for (int col = 0; col < 3; col++)
        {
            for (int row = 0; row < 2; row++)
            {
                ref TileSnapshot tile = ref layer.Cell(x - 1 + col,y - 1 + row,true);
                tile.HasTile = true;
                tile.TileType = type;
                tile.FrameX = (short)((style * 3 + col) * 18);
                tile.FrameY = (short)(row * 18);
            }
        }
    }
}
