using System;
using System.Collections.Generic;
using System.Drawing;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.BeachesPass;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

public sealed class PyramidsPass : StructurePass
{
	// 塔高最多124格，塔尖上移最多6格，外墙再向两侧扩6格。
	private const int MaxHalfWidth = 124 + 6 + 6;
	internal override int InputVersion => ChunkGenerator.RegionalPyramidsVersion;

	public PyramidsPass() : base("Pyramids", StructureType.Pyramid, 80, 6.6884f,
		PassCategory.StructureAndMacro, readScope: PassReadScope.TargetPlusLocalNeighbor,
		writeScope: PassWriteScope.ClippedFromSourceEvents, randomMode: PassRandomMode.SourceEventSeeded)
	{
	}

	public override void Apply(ChunkGenContext ctx)
	{
		ApplyLayer(ctx, static layer =>
		{
			TerrainRegionSettings settings = layer.Region.Settings;
			Rectangle desert = layer.Region.DesertState.Underground;
			int dungeonX = layer.Region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon?.FinalX ?? throw new InvalidOperationException("Pyramids requires the generated dungeon X.");
			int separation = settings.Drunk ? 110 : 220;
			List<(int X, int Y, int Order)> candidates = new();
			if (settings.Anniversary) candidates.Add((desert.Left + desert.Width / 2, desert.Top - 10, -1));
			List<(int X, int Y)> dunes = layer.Region._dunes.Value.PyramidCandidates;
			for (int index = 0; index < dunes.Count; index++)
			{
				(int x, int y) = dunes[index];
				if (x <= 300 || x >= settings.Width - 300 || settings.Anniversary && desert.Contains(x, y)) continue;
				if (settings.DungeonSide < 0 && x < dungeonX + settings.Width * 0.15 ||
					settings.DungeonSide > 0 && x > dungeonX - settings.Width * 0.15) continue;
				// 母本比较PyrX[0..i)，即使早先的沙丘没通过选址也占用间距。周年塔不在该序列内。
				int prior = 0;
				while (prior < index && Math.Abs(x - dunes[prior].X) >= separation) prior++;
				if (prior == index) candidates.Add((x, y, index));
			}
			// 相邻塔共享选址、碰撞及房间试画，保留沙丘产出顺序。通道最多再走799步。
			const int reach = MaxHalfWidth + 800 + 64;
			List<PassLayer.Site> sites = new();
			candidates.Sort(static (a, b) => a.X.CompareTo(b.X));
			for (int first = 0; first < candidates.Count;)
			{
				int end = first + 1;
				while (end < candidates.Count && candidates[end].X - candidates[end - 1].X <= 2 * MaxHalfWidth) end++;
				int left = candidates[first].X, right = candidates[end - 1].X;
				List<(int X, int Y, int Order)> group = candidates.GetRange(first, end - first);
				group.Sort(static (a, b) => a.Order.CompareTo(b.Order));
				Rectangle bounds = new(left - reach, 0, right - left + 2 * reach + 1, settings.Height);
				ChunkRandomState source = new(settings.Seed, checked(layer.RegionOriginX + left));
				sites.Add(new(bounds, source.HashRange(layer._version, 0, 0, int.MaxValue), () =>
				{
					foreach ((int x, int start, int order) in group)
					{
						if (order < 0)
						{
							Pyramid(layer, x, start);
							continue;
						}
						int y = start;
						while (y < layer._region._worldSurface && !layer.Cell(x, y).HasTile) y++;
						if (y >= layer._region._worldSurface || layer.Cell(x, y).TileType != 53) continue;
						Pyramid(layer, x, y - 1);
					}
				}));
				first = end;
			}
			layer.BindSites(sites, resolveAnchors: true);
		})?.ProjectStructures(ctx);
	}

	private static bool Pyramid(PassLayer layer, int i, int j)
    {
        ushort num = 151;
        TileSnapshot origin = layer.Cell(i, j);
        if (origin.TileType == 151 || origin.WallType == 151 ||
			(origin.LiquidAmount != 0 || layer.Cell(i, j + 1).LiquidAmount != 0 ||
			layer.Region.Profile.ClimateAt(unchecked(layer.RegionOriginX + i)).Type != BiomeType.Desert ||
			OceanBasin.Intersects(layer.Region, (i - MaxHalfWidth, i + MaxHalfWidth + 1))))
        {
            return false;
        }
        layer._structureBounds = new Rectangle(i, j, 1, 1);
        int num2 = j - layer._random.Next(0, 7);
        int num3 = layer._random.Next(9, 13);
        int num4 = 1;
        int num5 = j + layer._random.Next(75, 125);
        for (int k = num2; k < num5; k++)
        {
            for (int l = i - num4; l < i + num4 - 1; l++)
            {
                layer.StructureTile(l, k).TileType = num;
                layer.StructureTile(l, k).HasTile = true;
                layer.StructureTile(l, k).HalfBlock = false;
                layer.StructureTile(l, k).Slope = 0;
            }
            num4++;
        }
        for (int m = i - num4 - 5; m <= i + num4 + 5; m++)
        {
            for (int n = j - 1; n <= num5 + 1; n++)
            {
                bool flag = true;
                for (int num6 = m - 1; num6 <= m + 1; num6++)
                {
                    for (int num7 = n - 1; num7 <= n + 1; num7++)
                    {
                        if (layer.Cell(num6, num7).TileType != num)
                        {
                            flag = false;
                        }
                    }
                }
                if (flag)
                {
                    layer.StructureTile(m, n).WallType = 34;
                    layer.SquareWallFrame(m, n);
                }
            }
        }
        int num8 = 1;
        if (layer._random.Next(2) == 0)
        {
            num8 = -1;
        }
        int num9 = i - num3 * num8;
        int num10 = j + num3;
        int num11 = layer._random.Next(5, 8);
        bool flag2 = true;
        int num12 = layer._random.Next(20, 30);
        while (flag2)
        {
            flag2 = false;
            bool flag3 = false;
            for (int num13 = num10; num13 <= num10 + num11; num13++)
            {
                int num14 = num9;
                if (layer.Cell(num14, num13 - 1).TileType == 53)
                {
                    flag3 = true;
                }
                if (layer.Cell(num14, num13).TileType == num)
                {
                    layer.StructureTile(num14, num13 + 1).WallType = 34;
                    layer.StructureTile(num14 + num8, num13).WallType = 34;
                    layer.StructureTile(num14, num13).HasTile = false;
                    flag2 = true;
                }
                if (flag3)
                {
                    layer.StructureTile(num14, num13).TileType = 53;
                    layer.StructureTile(num14, num13).HasTile = true;
                    layer.StructureTile(num14, num13).HalfBlock = false;
                    layer.StructureTile(num14, num13).Slope = 0;
                }
            }
            num9 -= num8;
        }
        num9 = i - num3 * num8;
        bool flag4 = true;
        bool flag5 = false;
        flag2 = true;
        while (flag2)
        {
            for (int num15 = num10; num15 <= num10 + num11; num15++)
            {
                int x = num9;
                layer.StructureTile(x, num15).HasTile = false;
            }
            num9 += num8;
            num10++;
            num12--;
            if (num10 >= num5 - num11 * 2)
            {
                num12 = 10;
            }
            if (num12 <= 0)
            {
                bool flag6 = false;
                if (!flag4 && !flag5)
                {
                    flag5 = true;
                    flag6 = true;
                    int num16 = layer._random.Next(7, 13);
                    int num17 = layer._random.Next(23, 28);
                    int num18 = num17;
                    int num19 = num9;
                    while (num17 > 0)
                    {
                        for (int num20 = num10 - num16 + num11; num20 <= num10 + num11; num20++)
                        {
                            if (num17 == num18 || num17 == 1)
                            {
                                if (num20 >= num10 - num16 + num11 + 2)
                                {
                                    layer.StructureTile(num9, num20).HasTile = false;
                                }
                            }
                            else if (num17 == num18 - 1 || num17 == 2 || num17 == num18 - 2 || num17 == 3)
                            {
                                if (num20 >= num10 - num16 + num11 + 1)
                                {
                                    layer.StructureTile(num9, num20).HasTile = false;
                                }
                            }
                            else
                            {
                                layer.StructureTile(num9, num20).HasTile = false;
                            }
                        }
                        num17--;
                        num9 += num8;
                    }
                    int num21 = num9 - num8;
                    int num22 = num21;
                    int num23 = num19;
                    if (num21 > num19)
                    {
                        num22 = num19;
                        num23 = num21;
                    }
                    int num24 = layer._random.Next(3);
                    if (num24 == 0)
                    {
                        num24 = layer._random.Next(3);
                    }
                    if (layer._settings.Anniversary && num24 == 0)
                    {
                        num24 = 1;
                    }
                    switch (num24)
                    {
                    case 0:
                        num24 = 848;
                        break;
                    case 1:
                        num24 = 857;
                        break;
                    case 2:
                        num24 = 934;
                        break;
                    }
                    layer.PlaceStructureChest((num22 + num23) / 2, num10, num24, 1);
                    int num25 = layer._random.Next(1, 10);
                    for (int num26 = 0; num26 < num25; num26++)
                    {
                        int i2 = layer._random.Next(num22, num23);
                        int j2 = num10 + num11;
                        layer.PlaceStructurePile(i2, j2, layer._random.Next(16, 19), 1, 185);
                    }
                    layer.PlaceStructureObject(num22 + 2, num10 - num16 + num11 + 1, 91, layer._random.Next(4, 7));
                    layer.PlaceStructureObject(num22 + 3, num10 - num16 + num11, 91, layer._random.Next(4, 7));
                    layer.PlaceStructureObject(num23 - 2, num10 - num16 + num11 + 1, 91, layer._random.Next(4, 7));
                    layer.PlaceStructureObject(num23 - 3, num10 - num16 + num11, 91, layer._random.Next(4, 7));
                    for (int num27 = num22; num27 <= num23; num27++)
                    {
                        layer.PlaceStructurePot(num27, num10 + num11, 28, layer._random.Next(25, 28));
                    }
                }
                if (flag4)
                {
                    flag4 = false;
                    num8 *= -1;
                    num12 = layer._random.Next(15, 20);
                }
                else if (flag6)
                {
                    num12 = layer._random.Next(10, 15);
                }
                else
                {
                    num8 *= -1;
                    num12 = layer._random.Next(20, 40);
                }
            }
            if (num10 >= num5 - num11)
            {
                flag2 = false;
            }
        }
        int num28 = layer._random.Next(100, 200);
        int num29 = layer._random.Next(500, 800);
        flag2 = true;
        int num30 = num11;
        num12 = layer._random.Next(10, 50);
        if (num8 == 1)
        {
            num9 -= num30;
        }
        int num31 = layer._random.Next(5, 10);
        while (flag2)
        {
            num28--;
            num29--;
            num12--;
            for (int num32 = num9 - num31 - layer._random.Next(0, 2); num32 <= num9 + num30 + num31 + layer._random.Next(0, 2); num32++)
            {
                int y = num10;
                if (num32 >= num9 && num32 <= num9 + num30)
                {
                    layer.StructureTile(num32, y).HasTile = false;
                }
                else
                {
                    layer.StructureTile(num32, y).TileType = num;
                    layer.StructureTile(num32, y).HasTile = true;
                    layer.StructureTile(num32, y).HalfBlock = false;
                    layer.StructureTile(num32, y).Slope = 0;
                }
                if (num32 >= num9 - 1 && num32 <= num9 + 1 + num30)
                {
                    layer.StructureTile(num32, y).WallType = 34;
                }
            }
            num10++;
            num9 += num8;
            if (num28 <= 0)
            {
                flag2 = false;
                for (int num33 = num9 + 1; num33 <= num9 + num30 - 1; num33++)
                {
                    if (layer.Cell(num33, num10).HasTile)
                    {
                        flag2 = true;
                    }
                }
            }
            if (num12 < 0)
            {
                num12 = layer._random.Next(10, 50);
                num8 *= -1;
            }
            if (num29 <= 0)
            {
                flag2 = false;
            }
        }
        layer.PlacedStructures.Add((StructureType.Pyramid, i, j, layer._structureBounds));
        return true;
    }
}
