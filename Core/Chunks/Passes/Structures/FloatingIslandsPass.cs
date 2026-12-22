using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

/// <summary>起源区块登记空岛，相交区块按同一候选放置自己范围内的云体和房屋。</summary>
public sealed class FloatingIslandsPass : StructurePass
{
	internal sealed class IslandField : PassLayer
	{
		internal readonly SortedDictionary<int, StructureOrigin> Islands = new();
		internal bool OriginsResolved { get; private set; }
		internal readonly int Spacing, IslandCount, LakeCount;
		internal const int Reach = 180;
		internal int _minX, _maxX, _minY, _maxY;

		internal IslandField(RegionalTileField previous, ChunkGenContext ctx) : base(previous,
			ChunkGenerator.RegionalFloatingIslandsVersion, ctx.Chunk.GeneratorVersion,
			ChunkGenPipeline.RequireInput(ctx, ChunkGenerator.RegionalFloatingIslandsVersion).Contract)
		{
			IslandCount = (int)(_settings.Width * 0.0008);
			LakeCount = 1 + (_settings.Width > 6000 ? 1 : 0) + (_settings.Width > 8000 ? 1 : 0);
			Spacing = (int)Math.Round((double)_settings.Width / (IslandCount + LakeCount));
		}

		// 只有原本就需要所有岛的消费者才取起点。不能把先前恰好访问过的岛当作完整候选集。
		internal IEnumerable<StructureOrigin> ResolveOrigins(PassLayer consumer)
		{
			long first = ChunkGeometry.FloorDiv(RegionOriginX, Spacing);
			long last = ChunkGeometry.FloorDiv(RegionOriginX + _settings.Width - 1, Spacing);
			for (long band = first; band <= last; band++)
			{
				ChunkRandomState key = new(_settings.Seed, band);
				int offset = key.HashRange(_version, 0, 0, Spacing - 2 * Reach + 1) + Reach;
				int x = checked((int)((Int128)band * Spacing + offset - RegionOriginX));
				if (x < Reach || x >= _settings.Width - Reach) continue;
				if (!HasProjection(band) && NeedsInput(Geometry.GetChunkCoord(x, 200)))
				{
					if (consumer._version == ChunkGenerator.RegionalSmoothWorldVersion) consumer.SelectEventColumn(x);
					consumer.Cell(x, 200);
				}
				if (Islands.TryGetValue(x, out StructureOrigin? origin)) yield return origin;
			}
			OriginsResolved = true;
		}

		internal void ProjectOrigins(ChunkGenContext ctx)
		{
			int start = ctx.RegionStartX;
			foreach (StructureOrigin local in Islands.Values)
			{
				if (!local.IntersectsX(start, ctx.Geometry.Width) || ctx.ChunkStartY >= local.OriginY + local.Height / 2 ||
					ctx.ChunkStartY + ctx.Geometry.Height <= local.OriginY - local.Height / 2) continue;
				long center = ctx.GlobalX((int)local.OriginX - start);
				ChunkCoord owner = ctx.Geometry.GetChunkCoord(center, local.OriginY);
				StructureOrigin origin = new(local.Type, center, local.OriginY, local.Width, local.Height, local.SeedHash, local.IsSkyLake, local.IslandStyle);
				if (owner == ctx.Coord)
				{
					ctx.Chunk.StructureOrigins.Add(origin);
				}
				else ctx.Chunk.StructureReferences.Add(new StructureReference(origin.Type, owner.X, center));
			}
		}

		internal void SquareTileFrame(int x, int y)
		{
			_minX = Math.Min(_minX, x);
			_maxX = Math.Max(_maxX, x);
			_minY = Math.Min(_minY, y);
			_maxY = Math.Max(_maxY, y);
			for (int col = x - 1; col <= x + 1; col++)
				for (int row = y - 1; row <= y + 1; row++) this.Frame(col, row, col == x && row == y);
		}

		internal bool WillWaterPlacedHereStayPut(int x, int y)
		{
			return Supports(Cell(x, y + 1)) && Supports(Cell(x - 1, y)) && Supports(Cell(x + 1, y));
			static bool Supports(TileSnapshot tile) => tile.LiquidAmount == byte.MaxValue || tile.HasTile && tile.TileType is not (165 or 187 or 484 or 485);
		}

		internal void FillWater(int x, int y)
		{
			ref TileSnapshot tile = ref Cell(x, y, true);
			tile.LiquidAmount = byte.MaxValue;
		}
	}


	private readonly bool _houseBoundary;

	public FloatingIslandsPass() : this(false)
	{
	}

	internal FloatingIslandsPass(bool houseBoundary) : base(houseBoundary ? "Floating Island Houses" : "Floating Islands", StructureType.FloatingIsland, 80, 1.0,
		PassCategory.TerrainShape, PassReadScope.TargetPlusLocalNeighbor,
		PassWriteScope.TargetChunkOnly)
	{
		_houseBoundary = houseBoundary;
	}

	internal override int InputVersion => _houseBoundary ? ChunkGenerator.RegionalFloatingIslandHousesVersion : ChunkGenerator.RegionalFloatingIslandsVersion;

	public override void Apply(ChunkGenContext ctx)
	{
		if (_houseBoundary)
		{
			ApplyLayer(ctx, static layer =>
			{
				IslandField source = layer.Region._islands!;
				// 平滑阶段已经按全球带解析完父岛，不能把任意时刻的已访问岛当成起点全集。
				if (!source.OriginsResolved) throw new InvalidOperationException("Island house origins are incomplete.");
				List<PassLayer.Site> sites = new();
				foreach (StructureOrigin origin in source.Islands.Values)
				{
					if (origin.IsSkyLake) continue;
					int x = checked((int)origin.OriginX), y = origin.OriginY;
					// 首四间屋按父岛顺序轮换主物品，不按目标页的到达顺序计数。
					int ordinal = sites.Count;
					const int reach = 50 + RegionalTerrain.FrameDepthLimit + 4;
					Rectangle bounds = new(x - reach, y - reach, 2 * reach + 1, 2 * reach + 1);
					int seed = new ChunkRandomState(layer._settings.Seed, layer.PlantGlobalX(x)).HashRange(y, layer._version, 0, int.MaxValue);
					sites.Add(new(bounds, seed, () => BuildIslandHouse(layer, x, y, origin.IslandStyle, ordinal)));
				}
				layer.SkyIslandHouseCount = sites.Count;
				layer.BindSites(sites);
			})?.ProjectStructures(ctx);
		}
		else
		{
			PassLayer? projected = ApplyLayer(ctx, static input =>
			{
				IslandField field = (IslandField)input;
				RegionalTerrain region = field.Region;
				int middle = field._settings.Width / 2;
				Dictionary<ChunkCoord, List<(int X, long Band, int Seed)>> sites = new();
				field.HasCandidates = owner =>
				{
					if (!sites.TryGetValue(owner, out List<(int X, long Band, int Seed)>? entries))
					{
						entries = new();
						if (field.Geometry.GetChunkStartY(owner) <= region.SurfaceLow + IslandField.Reach)
							entries.AddRange(field.IntersectingBands(owner, (field.Spacing, 2 * IslandField.Reach, IslandField.Reach)));
						sites.Add(owner, entries);
					}
					// 起点已试画后，包围盒中没有实际裁片的天空页不再触发查底。
					bool needed = false;
					foreach ((_, long band, _) in entries)
					{
						if (!field.NeedsProjection(band, owner)) continue;
						needed = true;
						break;
					}
					return needed;
				};
				field.NeedsDraw = owner =>
				{
					bool pending = false;
					foreach ((_, long band, _) in sites[owner]) pending |= !field.HasProjection(band);
					return pending;
				};
				field.BindSource(null, (_, owner) =>
				{
					foreach ((int x, long band, int seed) in sites[owner])
					field.ProjectCandidate(band, () =>
					{
						if (x < IslandField.Reach || x >= field._settings.Width - IslandField.Reach) return;
						int ground = 200;
						while (ground < region.WorldLayers.Surface && !field.Cell(x, ground).HasTile) ground++;
						if (ground >= region.WorldLayers.Surface) return;
						Random random = new(seed);
						field.FrameSeed = seed;
						int y = Math.Min(random.Next(90, ground - 100), region.SurfaceLow - 50);
						field._minX = field._maxX = x;
						field._minY = field._maxY = y;
						bool lake = random.Next(field.IslandCount + field.LakeCount) < field.LakeCount;
						int style = 0;
						if (lake)
						{
							double num = random.Next(100, 150);
							double num2 = num;
							double num3 = random.Next(20, 30);
							int num4 = x;
							int num5 = x;
							int num6 = x;
							int num7 = y;
							double centerX = x, centerY = y;
							double speedX = (double)random.Next(-20, 21) * 0.2;
							double speedY;
							while (speedX > -2.0 && speedX < 2.0)
							{
								speedX = (double)random.Next(-20, 21) * 0.2;
							}
							speedY = (double)random.Next(-20, -10) * 0.02;
							while (num > 0.0 && num3 > 0.0)
							{
								num -= (double)random.Next(4);
								num3 -= 1.0;
								int num8 = (int)(centerX - num * 0.5);
								int num9 = (int)(centerX + num * 0.5);
								int num10 = (int)(centerY - num * 0.5);
								int num11 = (int)(centerY + num * 0.5);
								if (num8 < 0)
								{
									num8 = 0;
								}
								if (num9 > field._settings.Width)
								{
									num9 = field._settings.Width;
								}
								if (num10 < 0)
								{
									num10 = 0;
								}
								if (num11 > field._settings.Height)
								{
									num11 = field._settings.Height;
								}
								num2 = num * (double)random.Next(80, 120) * 0.01;
								double num12 = centerY + 1.0;
								for (int k = num8; k < num9; k++)
								{
									if (random.Next(2) == 0)
									{
										num12 += (double)random.Next(-1, 2);
									}
									if (num12 < centerY)
									{
										num12 = centerY;
									}
									if (num12 > centerY + 2.0)
									{
										num12 = centerY + 2.0;
									}
									for (int l = num10; l < num11; l++)
									{
										if (!((double)l > num12))
										{
											continue;
										}
										double num13 = Math.Abs((double)k - centerX);
										double num14 = Math.Abs((double)l - centerY) * 3.0;
										if (Math.Sqrt(num13 * num13 + num14 * num14) < num2 * 0.4)
										{
											if (k < num4)
											{
												num4 = k;
											}
											if (k > num5)
											{
												num5 = k;
											}
											if (l < num6)
											{
												num6 = l;
											}
											if (l > num7)
											{
												num7 = l;
											}
											ref TileSnapshot cloud = ref field.Cell(k, l, true);
											cloud.HasTile = true;
											cloud.TileType = 189;
											field.SquareTileFrame(k, l);
										}
									}
								}
								centerX += speedX;
								centerY += speedY;
								speedX += (double)random.Next(-20, 21) * 0.05;
								if (speedX > 1.0)
								{
									speedX = 1.0;
								}
								if (speedX < -1.0)
								{
									speedX = -1.0;
								}
								if (speedY > 0.2)
								{
									speedY = -0.2;
								}
								if (speedY < -0.2)
								{
									speedY = -0.2;
								}
							}
							int num15 = num4;
							int num17;
							for (num15 += random.Next(5); num15 < num5; num15 += random.Next(num17, (int)((double)num17 * 1.5)))
							{
								int num16 = num7;
								while (!field.Cell(num15, num16).HasTile)
								{
									num16--;
								}
								num16 += random.Next(-3, 4);
								num17 = random.Next(4, 8);
								int num18 = 189;
								if (random.Next(4) == 0)
								{
									num18 = 196;
								}
								for (int m = num15 - num17; m <= num15 + num17; m++)
								{
									for (int n = num16 - num17; n <= num16 + num17; n++)
									{
										if (n > num6)
										{
											double num19 = Math.Abs(m - num15);
											double num20 = Math.Abs(n - num16) * 2;
											if (Math.Sqrt(num19 * num19 + num20 * num20) < (double)(num17 + random.Next(2)))
											{
												ref TileSnapshot cloud = ref field.Cell(m, n, true);
												cloud.HasTile = true;
												cloud.TileType = (ushort)num18;
												field.SquareTileFrame(m, n);
											}
										}
									}
								}
							}
							num = random.Next(80, 95);
							num2 = num;
							num3 = random.Next(10, 15);
							centerX = x;
							centerY = num6;
							speedX = (double)random.Next(-20, 21) * 0.2;
							while (speedX > -2.0 && speedX < 2.0)
							{
								speedX = (double)random.Next(-20, 21) * 0.2;
							}
							speedY = (double)random.Next(-20, -10) * 0.02;
							while (num > 0.0 && num3 > 0.0)
							{
								num -= (double)random.Next(4);
								num3 -= 1.0;
								int num21 = (int)(centerX - num * 0.5);
								int num22 = (int)(centerX + num * 0.5);
								int num23 = num6 - 1;
								int num24 = (int)(centerY + num * 0.5);
								if (num21 < 0)
								{
									num21 = 0;
								}
								if (num22 > field._settings.Width)
								{
									num22 = field._settings.Width;
								}
								if (num23 < 0)
								{
									num23 = 0;
								}
								if (num24 > field._settings.Height)
								{
									num24 = field._settings.Height;
								}
								num2 = num * (double)random.Next(80, 120) * 0.01;
								double num25 = centerY + 1.0;
								for (int num26 = num21; num26 < num22; num26++)
								{
									if (random.Next(2) == 0)
									{
										num25 += (double)random.Next(-1, 2);
									}
									if (num25 < centerY)
									{
										num25 = centerY;
									}
									if (num25 > centerY + 2.0)
									{
										num25 = centerY + 2.0;
									}
									for (int num27 = num23; num27 < num24; num27++)
									{
										if (!((double)num27 > num25 - 2.0))
										{
											continue;
										}
										double num28 = Math.Abs((double)num26 - centerX);
										double num29 = Math.Abs((double)num27 - centerY) * 3.0;
										if (!(Math.Sqrt(num28 * num28 + num29 * num29) < num2 * 0.4) || field.Cell(num26, num27).TileType != 189)
										{
											continue;
										}
										field.Cell(num26, num27, true).HasTile = false;
										if ((double)num27 > num25 + 1.0)
										{
											if (field.WillWaterPlacedHereStayPut(num26, num27))
											{
												field.FillWater(num26, num27);
											}
											if (field.Cell(num26, num27).LiquidType == LiquidID.Honey) field.Cell(num26, num27, true).LiquidType = (ushort)LiquidID.Water;
											if (field.Cell(num26, num27).LiquidType == LiquidID.Lava) field.Cell(num26, num27, true).LiquidType = (ushort)LiquidID.Water;
										}
									}
								}
								centerX += speedX;
								centerY += speedY;
								speedX += (double)random.Next(-20, 21) * 0.05;
								if (speedX > 1.0)
								{
									speedX = 1.0;
								}
								if (speedX < -1.0)
								{
									speedX = -1.0;
								}
								if (speedY > 0.2)
								{
									speedY = -0.2;
								}
								if (speedY < 0.0)
								{
									speedY = 0.0;
								}
							}
							for (int num30 = num4 - 20; num30 <= num5 + 20; num30++)
							{
								for (int num31 = num6 - 20; num31 <= num7 + 20; num31++)
								{
									bool flag = true;
									for (int num32 = num30 - 1; num32 <= num30 + 1; num32++)
									{
										for (int num33 = num31 - 1; num33 <= num31 + 1; num33++)
										{
											if (!field.Cell(num32, num33).HasTile)
											{
												flag = false;
											}
										}
									}
									if (flag)
									{
										field.Cell(num30, num31, true).WallType = 73;
									}
								}
							}
							for (int num34 = num4; num34 <= num5; num34++)
							{
								int num35;
								for (num35 = num6 - 10; !field.Cell(num34, num35 + 1).HasTile; num35++)
								{
								}
								if (num35 >= num7 || field.Cell(num34, num35 + 1).TileType != 189)
								{
									continue;
								}
								if (random.Next(10) == 0)
								{
									int num36 = random.Next(1, 3);
									for (int num37 = num34 - num36; num37 <= num34 + num36; num37++)
									{
										if (field.Cell(num37, num35).TileType == 189 && field.WillWaterPlacedHereStayPut(num37, num35))
										{
											ref TileSnapshot pool = ref field.Cell(num37, num35, true);
											pool.HasTile = false;
											pool.LiquidAmount = byte.MaxValue;
											if (pool.LiquidType == LiquidID.Lava) pool.LiquidType = (ushort)LiquidID.Water;
											field.SquareTileFrame(num34, num35);
										}
										if (field.Cell(num37, num35 + 1).TileType == 189 && field.WillWaterPlacedHereStayPut(num37, num35 + 1))
										{
											ref TileSnapshot pool = ref field.Cell(num37, num35 + 1, true);
											pool.HasTile = false;
											pool.LiquidAmount = byte.MaxValue;
											if (pool.LiquidType == LiquidID.Lava) pool.LiquidType = (ushort)LiquidID.Water;
											field.SquareTileFrame(num34, num35 + 1);
										}
										if (num37 > num34 - num36 && num37 < num34 + 2 && field.Cell(num37, num35 + 2).TileType == 189 && field.WillWaterPlacedHereStayPut(num37, num35 + 2))
										{
											ref TileSnapshot pool = ref field.Cell(num37, num35 + 2, true);
											pool.HasTile = false;
											pool.LiquidAmount = byte.MaxValue;
											if (pool.LiquidType == LiquidID.Lava) pool.LiquidType = (ushort)LiquidID.Water;
											field.SquareTileFrame(num34, num35 + 2);
										}
									}
								}
								if (random.Next(5) == 0 && field.WillWaterPlacedHereStayPut(num34, num35))
								{
									field.FillWater(num34, num35);
								}
								if (field.Cell(num34, num35).LiquidType == LiquidID.Lava) field.Cell(num34, num35, true).LiquidType = (ushort)LiquidID.Water;
								field.SquareTileFrame(num34, num35);
							}
							int num38 = random.Next(1, 4);
							for (int num39 = 0; num39 <= num38; num39++)
							{
								int num40 = random.Next(num4 - 5, num5 + 5);
								int num41 = num6 - random.Next(20, 40);
								int num42 = random.Next(4, 8);
								int num43 = 189;
								if (random.Next(4) != 0)
								{
									num43 = 196;
								}
								for (int num44 = num40 - num42; num44 <= num40 + num42; num44++)
								{
									for (int num45 = num41 - num42; num45 <= num41 + num42; num45++)
									{
										double num46 = Math.Abs(num44 - num40);
										double num47 = Math.Abs(num45 - num41) * 2;
										if (Math.Sqrt(num46 * num46 + num47 * num47) < (double)(num42 + random.Next(-1, 2)))
										{
											ref TileSnapshot cloud = ref field.Cell(num44, num45, true);
											cloud.HasTile = true;
											cloud.TileType = (ushort)num43;
											field.SquareTileFrame(num44, num45);
										}
									}
								}
								for (int num48 = num40 - num42 + 2; num48 <= num40 + num42 - 2; num48++)
								{
									int num49;
									for (num49 = num41 - num42; !field.Cell(num48, num49).HasTile; num49++)
									{
									}
									if (field.WillWaterPlacedHereStayPut(num48, num49))
									{
										ref TileSnapshot pool = ref field.Cell(num48, num49, true);
										pool.HasTile = false;
										pool.LiquidAmount = byte.MaxValue;
										field.SquareTileFrame(num48, num49);
									}
								}
							}
						}
						else
						{
							if (field._settings.Drunk && !field._settings.Remix) style = random.Next(2) == 0 ? 3 : 1;
							else if (field._settings.Drunk && field._settings.Remix) style = (field._settings.CrimsonLeft ? x < middle : x > middle) ? 5 : 4;
							else if (field._settings.Good || field._settings.Remix) style = field._settings.Crimson ? 5 : 4;
							else if (field._settings.Anniversary) style = 6;

							double num = random.Next(100, 150);
							double num2 = num;
							double num3 = random.Next(20, 30);
							int num4 = x;
							int num5 = x;
							int num6 = x;
							int num7 = y;
							double centerX = x, centerY = y;
							double speedX = (double)random.Next(-20, 21) * 0.2;
							double speedY;
							while (speedX > -2.0 && speedX < 2.0)
							{
								speedX = (double)random.Next(-20, 21) * 0.2;
							}
							speedY = (double)random.Next(-20, -10) * 0.02;
							while (num > 0.0 && num3 > 0.0)
							{
								num -= (double)random.Next(4);
								num3 -= 1.0;
								int num8 = (int)(centerX - num * 0.5);
								int num9 = (int)(centerX + num * 0.5);
								int num10 = (int)(centerY - num * 0.5);
								int num11 = (int)(centerY + num * 0.5);
								if (num8 < 0)
								{
									num8 = 0;
								}
								if (num9 > field._settings.Width)
								{
									num9 = field._settings.Width;
								}
								if (num10 < 0)
								{
									num10 = 0;
								}
								if (num11 > field._settings.Height)
								{
									num11 = field._settings.Height;
								}
								num2 = num * (double)random.Next(80, 120) * 0.01;
								double num12 = centerY + 1.0;
								for (int k = num8; k < num9; k++)
								{
									if (random.Next(2) == 0)
									{
										num12 += (double)random.Next(-1, 2);
									}
									if (num12 < centerY)
									{
										num12 = centerY;
									}
									if (num12 > centerY + 2.0)
									{
										num12 = centerY + 2.0;
									}
									for (int l = num10; l < num11; l++)
									{
										if (!((double)l > num12))
										{
											continue;
										}
										double num13 = Math.Abs((double)k - centerX);
										double num14 = Math.Abs((double)l - centerY) * 3.0;
										if (Math.Sqrt(num13 * num13 + num14 * num14) < num2 * 0.4)
										{
											if (k < num4)
											{
												num4 = k;
											}
											if (k > num5)
											{
												num5 = k;
											}
											if (l < num6)
											{
												num6 = l;
											}
											if (l > num7)
											{
												num7 = l;
											}
											ref TileSnapshot cloud = ref field.Cell(k, l, true);
											cloud.HasTile = true;
											cloud.TileType = 189;
											field.SquareTileFrame(k, l);
										}
									}
								}
								centerX += speedX;
								centerY += speedY;
								speedX += (double)random.Next(-20, 21) * 0.05;
								if (speedX > 1.0)
								{
									speedX = 1.0;
								}
								if (speedX < -1.0)
								{
									speedX = -1.0;
								}
								if (speedY > 0.2)
								{
									speedY = -0.2;
								}
								if (speedY < -0.2)
								{
									speedY = -0.2;
								}
							}
							int num15 = num4;
							int num17;
							for (num15 += random.Next(5); num15 < num5; num15 += random.Next(num17, (int)((double)num17 * 1.5)))
							{
								int num16 = num7;
								while (!field.Cell(num15, num16).HasTile)
								{
									num16--;
								}
								num16 += random.Next(-3, 4);
								num17 = random.Next(4, 8);
								int num18 = 189;
								if (random.Next(4) == 0)
								{
									num18 = style == 3 ? 460 : 196;
								}
								for (int m = num15 - num17; m <= num15 + num17; m++)
								{
									for (int n = num16 - num17; n <= num16 + num17; n++)
									{
										if (n > num6)
										{
											double num19 = Math.Abs(m - num15);
											double num20 = Math.Abs(n - num16) * 2;
											if (Math.Sqrt(num19 * num19 + num20 * num20) < (double)(num17 + random.Next(2)))
											{
												ref TileSnapshot cloud = ref field.Cell(m, n, true);
												cloud.HasTile = true;
												cloud.TileType = (ushort)num18;
												field.SquareTileFrame(m, n);
											}
										}
									}
								}
							}
							num = random.Next(80, 95);
							num2 = num;
							num3 = random.Next(10, 15);
							centerX = x;
							centerY = num6;
							speedX = (double)random.Next(-20, 21) * 0.2;
							while (speedX > -2.0 && speedX < 2.0)
							{
								speedX = (double)random.Next(-20, 21) * 0.2;
							}
							speedY = (double)random.Next(-20, -10) * 0.02;
							while (num > 0.0 && num3 > 0.0)
							{
								num -= (double)random.Next(4);
								num3 -= 1.0;
								int num21 = (int)(centerX - num * 0.5);
								int num22 = (int)(centerX + num * 0.5);
								int num23 = num6 - 1;
								int num24 = (int)(centerY + num * 0.5);
								if (num21 < 0)
								{
									num21 = 0;
								}
								if (num22 > field._settings.Width)
								{
									num22 = field._settings.Width;
								}
								if (num23 < 0)
								{
									num23 = 0;
								}
								if (num24 > field._settings.Height)
								{
									num24 = field._settings.Height;
								}
								num2 = num * (double)random.Next(80, 120) * 0.01;
								double num25 = centerY + 1.0;
								for (int num26 = num21; num26 < num22; num26++)
								{
									if (random.Next(2) == 0)
									{
										num25 += (double)random.Next(-1, 2);
									}
									if (num25 < centerY)
									{
										num25 = centerY;
									}
									if (num25 > centerY + 2.0)
									{
										num25 = centerY + 2.0;
									}
									for (int num27 = num23; num27 < num24; num27++)
									{
										if ((double)num27 > num25)
										{
											double num28 = Math.Abs((double)num26 - centerX);
											double num29 = Math.Abs((double)num27 - centerY) * 3.0;
											if (Math.Sqrt(num28 * num28 + num29 * num29) < num2 * 0.4 && field.Cell(num26, num27).TileType == 189)
											{
												field.Cell(num26, num27, true).TileType = style switch { 3 => 147, 1 => 53, _ => 0 };
												field.SquareTileFrame(num26, num27);
											}
										}
									}
								}
								centerX += speedX;
								centerY += speedY;
								speedX += (double)random.Next(-20, 21) * 0.05;
								if (speedX > 1.0)
								{
									speedX = 1.0;
								}
								if (speedX < -1.0)
								{
									speedX = -1.0;
								}
								if (speedY > 0.2)
								{
									speedY = -0.2;
								}
								if (speedY < -0.2)
								{
									speedY = -0.2;
								}
							}
							int num30 = num4;
							num30 += random.Next(5);
							while (num30 < num5)
							{
								int num31 = num7;
								while (field.Cell(num30, num31) is not { HasTile: true, TileType: 0 } && num30 < num5)
								{
									num31--;
									if (num31 < num6)
									{
										num31 = num7;
										num30 += random.Next(1, 4);
									}
								}
								if (num30 >= num5)
								{
									continue;
								}
								num31 += random.Next(0, 4);
								int num32 = random.Next(2, 5);
								int num33 = 189;
								for (int num34 = num30 - num32; num34 <= num30 + num32; num34++)
								{
									for (int num35 = num31 - num32; num35 <= num31 + num32; num35++)
									{
										if (num35 > num6)
										{
											double num36 = Math.Abs(num34 - num30);
											double num37 = Math.Abs(num35 - num31) * 2;
											if (Math.Sqrt(num36 * num36 + num37 * num37) < (double)num32)
											{
												field.Cell(num34, num35, true).TileType = (ushort)num33;
												field.SquareTileFrame(num34, num35);
											}
										}
									}
								}
								num30 += random.Next(num32, (int)((double)num32 * 1.5));
							}
							for (int num38 = num4 - 20; num38 <= num5 + 20; num38++)
							{
								for (int num39 = num6 - 20; num39 <= num7 + 20; num39++)
								{
									bool flag = true;
									for (int num40 = num38 - 1; num40 <= num38 + 1; num40++)
									{
										for (int num41 = num39 - 1; num41 <= num39 + 1; num41++)
										{
											if (!field.Cell(num40, num41).HasTile)
											{
												flag = false;
											}
										}
									}
									if (flag)
									{
										field.Cell(num38, num39, true).WallType = 73;
										field.SquareWallFrame(num38, num39);
									}
								}
							}
							for (int num42 = num4; num42 <= num5; num42++)
							{
								int num43;
								for (num43 = num6 - 10; !field.Cell(num42, num43 + 1).HasTile; num43++)
								{
								}
								if (num43 >= num7 || field.Cell(num42, num43 + 1).TileType != 189)
								{
									continue;
								}
								if (random.Next(10) == 0)
								{
									int num44 = random.Next(1, 3);
									for (int num45 = num42 - num44; num45 <= num42 + num44; num45++)
									{
										if (field.Cell(num45, num43).TileType == 189 && field.WillWaterPlacedHereStayPut(num45, num43))
										{
											ref TileSnapshot pool = ref field.Cell(num45, num43, true);
											pool.HasTile = false;
											pool.LiquidAmount = byte.MaxValue;
											if (pool.LiquidType == LiquidID.Lava) pool.LiquidType = (ushort)LiquidID.Water;
											field.SquareTileFrame(num42, num43);
										}
										if (field.Cell(num45, num43 + 1).TileType == 189 && field.WillWaterPlacedHereStayPut(num45, num43 + 1))
										{
											ref TileSnapshot pool = ref field.Cell(num45, num43 + 1, true);
											pool.HasTile = false;
											pool.LiquidAmount = byte.MaxValue;
											if (pool.LiquidType == LiquidID.Lava) pool.LiquidType = (ushort)LiquidID.Water;
											field.SquareTileFrame(num42, num43 + 1);
										}
										if (num45 > num42 - num44 && num45 < num42 + 2 && field.Cell(num45, num43 + 2).TileType == 189 && field.WillWaterPlacedHereStayPut(num45, num43 + 2))
										{
											ref TileSnapshot pool = ref field.Cell(num45, num43 + 2, true);
											pool.HasTile = false;
											pool.LiquidAmount = byte.MaxValue;
											if (pool.LiquidType == LiquidID.Lava) pool.LiquidType = (ushort)LiquidID.Water;
											field.SquareTileFrame(num42, num43 + 2);
										}
									}
								}
								if (random.Next(5) == 0 && field.WillWaterPlacedHereStayPut(num42, num43))
								{
									field.FillWater(num42, num43);
								}
								if (field.Cell(num42, num43).LiquidType == LiquidID.Lava) field.Cell(num42, num43, true).LiquidType = (ushort)LiquidID.Water;
								field.SquareTileFrame(num42, num43);
							}
							int num46 = random.Next(4);
							for (int num47 = 0; num47 <= num46; num47++)
							{
								int num48 = random.Next(num4 - 5, num5 + 5);
								int num49 = num6 - random.Next(20, 40);
								int num50 = random.Next(4, 8);
								int num51 = 189;
								if (random.Next(2) == 0)
								{
									num51 = style == 3 ? 460 : 196;
								}
								for (int num52 = num48 - num50; num52 <= num48 + num50; num52++)
								{
									for (int num53 = num49 - num50; num53 <= num49 + num50; num53++)
									{
										double num54 = Math.Abs(num52 - num48);
										double num55 = Math.Abs(num53 - num49) * 2;
										if (Math.Sqrt(num54 * num54 + num55 * num55) < (double)(num50 + random.Next(-1, 2)))
										{
											ref TileSnapshot cloud = ref field.Cell(num52, num53, true);
											cloud.HasTile = true;
											cloud.TileType = (ushort)num51;
											field.SquareTileFrame(num52, num53);
										}
									}
								}
								for (int num56 = num48 - num50 + 2; num56 <= num48 + num50 - 2; num56++)
								{
									int num57;
									for (num57 = num49 - num50; !field.Cell(num56, num57).HasTile; num57++)
									{
									}
									if (field.WillWaterPlacedHereStayPut(num56, num57))
									{
										ref TileSnapshot pool = ref field.Cell(num56, num57, true);
										pool.HasTile = false;
										pool.LiquidAmount = byte.MaxValue;
										field.SquareTileFrame(num56, num57);
									}
								}
							}
						}
						int rx = Math.Max(Math.Max(x - field._minX, field._maxX - x) + 2, lake ? 0 : 65);
						int ry = Math.Max(Math.Max(y - field._minY, field._maxY - y) + 2, lake ? 0 : 75);
						int layoutKey = (seed & ~511) | (ChunkGeometry.FloorMod(band, 32) << 4) | (style << 1) | (lake ? 1 : 0);
						field.Islands.Add(x, new StructureOrigin(StructureType.FloatingIsland, x, y, 2 * rx, 2 * ry, layoutKey, lake, style));
					});
				});
			});
			if (projected is IslandField islands) islands.ProjectOrigins(ctx);
		}
	}

    internal static void BuildIslandHouse(PassLayer layer, int i, int j, int islandStyle, int ordinal)
    {
        bool flag = layer._settings.Crimson;
        if (layer._settings.Drunk)
        {
            flag = (layer._settings.CrimsonLeft && i < layer._settings.Width / 2) || ((!layer._settings.CrimsonLeft && i > layer._settings.Width / 2) ? true : false);
        }
        byte b = 202;
        byte b2 = 82;
        (double X, double Y) val = (i,j);
        int num = 1;
        if (layer._random.Next(2) == 0)
        {
            num = -1;
        }
        int num2 = layer._random.Next(7, 12);
        int num3 = layer._random.Next(5, 7);
        val.X = i + (num2 + 2) * num;

        for (int k = j - 15; k < j + 30; k++)
        {
            if (layer.Cell((int)val.X, k).HasTile)
            {
                val.Y = k - 1;
                break;
            }
        }
        val.X = i;
        int num4 = (int)(val.X - (double)num2 - 1.0);
        int num5 = (int)(val.X + (double)num2 + 1.0);
        int num6 = (int)(val.Y - (double)num3 - 1.0);
        int num7 = (int)(val.Y + 2.0);
        if (num4 < 0)
        {
            num4 = 0;
        }
        if (num5 > layer._settings.Width)
        {
            num5 = layer._settings.Width;
        }
        if (num6 < 0)
        {
            num6 = 0;
        }
        if (num7 > layer._settings.Height)
        {
            num7 = layer._settings.Height;
        }
        for (int l = num4; l <= num5; l++)
        {
            for (int m = num6 - 1; m < num7 + 1; m++)
            {
                if (m != num6 - 1 || (l != num4 && l != num5))
                {
                    ref TileSnapshot brick = ref layer.Cell(l, m, true);
                    brick.HasTile = true;
                    brick.LiquidAmount = 0;
                    brick.TileType = b;
                    brick.WallType = 0;
                    brick.HalfBlock = false;
                    brick.Slope = 0;
                }
            }
        }
        num4 = (int)(val.X - (double)num2);
        num5 = (int)(val.X + (double)num2);
        num6 = (int)(val.Y - (double)num3);
        num7 = (int)(val.Y + 1.0);
        if (num4 < 0)
        {
            num4 = 0;
        }
        if (num5 > layer._settings.Width)
        {
            num5 = layer._settings.Width;
        }
        if (num6 < 0)
        {
            num6 = 0;
        }
        if (num7 > layer._settings.Height)
        {
            num7 = layer._settings.Height;
        }
        for (int n = num4; n <= num5; n++)
        {
            for (int num8 = num6; num8 < num7; num8++)
            {
                if (num8 != num6 || (n != num4 && n != num5))
                {
                    if (layer.Cell(n, num8).WallType == 0)
                    {
                        ref TileSnapshot brick = ref layer.Cell(n, num8, true);
                        brick.HasTile = false;
                        brick.WallType = b2;
                    }
                }
            }
        }
        int num9 = i + (num2 + 1) * num;
        int num10 = (int)val.Y;
        for (int num11 = num9 - 2; num11 <= num9 + 2; num11++)
        {
            layer.Cell(num11, num10, true).HasTile = false;
            layer.Cell(num11, num10 - 1, true).HasTile = false;
            layer.Cell(num11, num10 - 2, true).HasTile = false;
        }
        if (layer._settings.Remix)
        {
            if (flag)
            {
                layer.PlaceLateObject(num9, num10, 10, 5);
            }
            else
            {
                layer.PlaceLateObject(num9, num10, 10, 38);
            }
        }
        else
        {
            layer.PlaceLateObject(num9, num10, 10, 9);
        }
        num9 = i + (num2 + 1) * -num - num;
        for (int num12 = num6; num12 <= num7 + 1; num12++)
        {
            ref TileSnapshot brick = ref layer.Cell(num9, num12, true);
            brick.HasTile = true;
            brick.LiquidAmount = 0;
            brick.TileType = b;
            brick.WallType = 0;
            brick.HalfBlock = false;
            brick.Slope = 0;
        }
        int contain = 0;
        int num13 = ordinal;
        if (num13 > 3)
        {
            num13 = layer._random.Next(4);
        }
        switch (num13)
        {
        case 0:
            contain = 159;
            break;
        case 1:
            contain = 65;
            break;
        case 2:
            contain = 158;
            break;
        case 3:
            contain = 2219;
            break;
        }
        if (layer._settings.Good)
        {
            layer.PlaceStructureChest(i, num10 - 3, contain, 2);
        }
        else
        {
            layer.PlaceStructureChest(i, num10 - 3, contain, 13);
        }
        if (islandStyle > 0)
        {
            for (int trial = 0; trial < 100000; trial++)
            {
                int x = i + layer._random.Next(-50, 51), y = num10 + layer._random.Next(21);
                ref TileSnapshot candidate = ref layer.Cell(x, y);
                if (trial < 50000 && candidate.TileType == 202 || candidate.HasTile) continue;
                bool free = layer.LateSupport(x, y + 1) && layer.LateSupport(x + 1, y + 1);
                for (int dx = 0; dx < 2 && free; dx++)
                    for (int dy = 0; dy < 4; dy++) free &= !layer.Cell(x + dx, y - dy).HasTile;
                if (!free) continue;
                for (int dx = 0; dx < 2; dx++)
                    for (int dy = 0; dy < 4; dy++)
                    {
                        ref TileSnapshot part = ref layer.Cell(x + dx, y - 3 + dy, true);
                        part.HasTile = true;
                        part.TileType = 207;
                        part.FrameX = (short)(islandStyle * 36 + dx * 18);
                        part.FrameY = (short)(72 + dy * 18);
                    }
                break;
            }
        }
        if (!layer._settings.Remix)
        {
            int num17 = i - num2 / 2 + 1;
            int num18 = i + num2 / 2 - 1;
            int num19 = 1;
            if (num2 > 10)
            {
                num19 = 2;
            }
            int num20 = (num6 + num7) / 2 - 1;
            for (int num21 = num17 - num19; num21 <= num17 + num19; num21++)
            {
                for (int num22 = num20 - 1; num22 <= num20 + 1; num22++)
                {
                    layer.Cell(num21, num22, true).WallType = 21;
                }
            }
            for (int num23 = num18 - num19; num23 <= num18 + num19; num23++)
            {
                for (int num24 = num20 - 1; num24 <= num20 + 1; num24++)
                {
                    layer.Cell(num23, num24, true).WallType = 21;
                }
            }
        }
        int num25 = i + (num2 / 2 + 1) * -num;
        if (layer._settings.Remix)
        {
            if (flag)
            {
                layer.PlaceLateObject(num25, num7 - 1, 14, 5);
                layer.PlaceLateObject(num25 - 2, num7 - 1, 15, 8);
                layer.PlaceLateObject(num25 + 2, num7 - 1, 15, 8);
            }
            else
            {
                layer.PlaceLateObject(num25, num7 - 1, 469, 2);
                layer.PlaceLateObject(num25 - 2, num7 - 1, 15, 38);
                layer.PlaceLateObject(num25 + 2, num7 - 1, 15, 38);
            }
        }
        else
        {
            layer.PlaceLateObject(num25, num7 - 1, 14, 7);
            layer.PlaceLateObject(num25 - 2, num7 - 1, 15, 10);
            layer.PlaceLateObject(num25 + 2, num7 - 1, 15, 10);
        }
        layer.Cell(num25 - 2, num7 - 1, true).FrameX += 18;
        layer.Cell(num25 - 2, num7 - 2, true).FrameX += 18;
        if (!layer._settings.Remix)
        {
            int i2 = num4 + 1;
            int j2 = num6;
            layer.PlaceLateObject(i2, j2, 91, layer._random.Next(7, 10));
            i2 = num5 - 1;
            j2 = num6;
            layer.PlaceLateObject(i2, j2, 91, layer._random.Next(7, 10));
            if (num > 0)
            {
                i2 = num4;
                j2 = num6 + 1;
            }
            else
            {
                i2 = num5;
                j2 = num6 + 1;
            }
            layer.PlaceLateObject(i2, j2, 91, layer._random.Next(7, 10));
        }
        if (islandStyle == 1)
        {
            int remaining = layer._random.Next(3, 6);
            for (int attempt = 0; attempt < 100000 && remaining > 0; attempt++)
            {
                int x = i + layer._random.Next(-50, 51), y = num10 + layer._random.Next(-10, 21);
                if (layer.Cell(x, y).HasTile) continue;
                layer.GrowPalmTree(x, y + 1);
                if (layer.Cell(x, y).HasTile) remaining--;
            }
        }
    }
}
