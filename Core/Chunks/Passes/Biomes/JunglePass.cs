using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.SurfaceCavesPass;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.WavyCavesPass;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

public sealed class JunglePass : BiomePass
{
	// 中心未放置前，四邻不可能已有四向连接。原版墙帧的低两位是样式，十字连接由帧表反查。
	private static readonly byte[] WallConnections = new byte[512];

	static JunglePass()
	{
		for (byte mask = 0; mask < 15; mask++)
		for (int variant = 0; variant < 4; variant++)
			WallConnections[DecorationFraming.DesertWallFrame(mask, 0, 0, variant)] = mask;
	}

	public JunglePass() : base("JunglePass", BiomeType.Jungle, 2.0,
		PassCategory.TerrainShape,
		PassReadScope.TargetPlusLocalNeighbor, PassWriteScope.TargetChunkOnly,
		PassRandomMode.CoordinateSeeded)
	{
	}

	internal override int InputVersion => ChunkGenerator.RegionalJungleVersion;

	public override void Apply(ChunkGenContext ctx)
	{
		RegionalTerrain region = ctx.Region;
		JungleField field;
		lock (region.GenerationLock)
		{
			if (region._jungle is JungleField cached)
			{
				field = cached;
			}
			else
			{
				field = new JungleField(ctx);
				TerrainRegionSettings settings = region.Settings;
				// 同一笔刷锚点下按块列借页；换列只归还引用，前态仍归JungleField。
				JungleBlock?[] brushPages = new JungleBlock?[(settings.Height + ChunkGeometry.DefaultHeight - 1) / ChunkGeometry.DefaultHeight];
				int brushColumn = -1;
				bool hasCellBlock = false;
				ChunkCoord lastCellKey = default;
				JungleBlock? lastCellBlock = null;
				RegionalTileRunner.TrajectoryRandom random = new(region._regionSeed);
				double worldScale = settings.Width / 4200.0 * 1.5;
				bool mudWall = false;
				(int X, int Y) val = (settings.Jungle, (settings.Height + region._rockLayer) / 2);
				int x = val.X;
				int y = val.Y;
				(int X, int Y) zero = default;
				ApplyRandomMovement(ref x, ref y, 100, 100);
				zero.X += x;
				zero.Y += y;
				PlaceFirstPassMud(x, y, 3);
				PlaceGemsAt(x, y, 63, 2);
				ApplyRandomMovement(ref x, ref y, 250, 150);
				zero.X += x;
				zero.Y += y;
				PlaceFirstPassMud(x, y, 0);
				PlaceGemsAt(x, y, 65, 2);
				int oldX = x;
				int oldY = y;
				ApplyRandomMovement(ref x, ref y, 400, 150);
				zero.X += x;
				zero.Y += y;
				PlaceFirstPassMud(x, y, -3);
				PlaceGemsAt(x, y, 67, 2);
				x = zero.X / 3;
				y = zero.Y / 3;
				int num = random.Next((int)(400.0 * worldScale), (int)(600.0 * worldScale));
				int num2 = (int)(25.0 * worldScale);
				x = Math.Clamp(x, settings.LeftBeach + num / 2 + num2, settings.RightBeach - num / 2 - num2);
				mudWall = true;
				Run(x, y, num, 10000, 59, 0.0, -20.0, noYChange: true);
				{
					double radius = random.Next(5, 11);
					ReadOnlySpan<double> radiusFactors = RegionalTileRunner.RadiusFactors;
					(double X, double Y) tunnel = (x, y);
					(double X, double Y) velocity = ((double)random.Next(-10, 11) * 0.1, (double)random.Next(10, 20) * 0.1);
					int branchAge = 0;
					bool digging = true;
					while (digging)
					{
						field.EventCenter = field._geometry.GetChunkCoord(Math.Clamp((int)tunnel.X, 10, settings.Width - 10), 0);
						hasCellBlock = false;
						if (tunnel.Y < region._worldSurface)
						{
							if (settings.Drunk)
							{
								digging = false;
							}
							int value = (int)tunnel.X;
							int value2 = (int)tunnel.Y;
							value = Math.Clamp(value, 10, settings.Width - 10);
							value2 = Math.Clamp(value2, 10, settings.Height - 10);
							if (value2 < 5)
							{
								value2 = 5;
							}
							if (Cell(value, value2) is { WallType: 0, HasTile: false } &&
								Cell(value, value2 - 3) is { WallType: 0, HasTile: false } &&
								Cell(value, value2 - 1) is { WallType: 0, HasTile: false } &&
								Cell(value, value2 - 4) is { WallType: 0, HasTile: false } &&
								Cell(value, value2 - 2) is { WallType: 0, HasTile: false } &&
								Cell(value, value2 - 5) is { WallType: 0, HasTile: false })
							{
								digging = false;
							}
						}
						field.Exit = (int)tunnel.X;
						radius += (double)random.Next(-20, 21) * 0.1;
						if (radius < 5.0)
						{
							radius = 5.0;
						}
						if (radius > 10.0)
						{
							radius = 10.0;
						}
						double halfRadius = radius * 0.5;
						int value3 = (int)(tunnel.X - halfRadius);
						int value4 = (int)(tunnel.X + halfRadius);
						int value5 = (int)(tunnel.Y - halfRadius);
						int value6 = (int)(tunnel.Y + halfRadius);
						int num3 = Math.Clamp(value3, 10, settings.Width - 10);
						value4 = Math.Clamp(value4, 10, settings.Width - 10);
						value5 = Math.Clamp(value5, 10, settings.Height - 10);
						value6 = Math.Clamp(value6, 10, settings.Height - 10);
						for (int k = num3; k < value4; k++)
						{
							double distanceX = Math.Abs(k - tunnel.X);
							for (int l = value5; l < value6; l++)
							{
								if (distanceX + Math.Abs(l - tunnel.Y) < halfRadius * radiusFactors[random.Next(-10, 11) + 10])
								{
									Kill(k, l);
								}
							}
						}
						branchAge++;
						if (branchAge > 10 && random.Next(50) < branchAge)
						{
							branchAge = 0;
							int num4 = -2;
							if (random.Next(2) == 0)
							{
								num4 = 2;
							}
							Run((int)tunnel.X, (int)tunnel.Y, random.Next(3, 20), random.Next(10, 100), -1, num4);
						}
						tunnel.X += velocity.X;
						tunnel.Y += velocity.Y;
						velocity.Y += (double)random.Next(-10, 11) * 0.01;
						if (velocity.Y > 0.0)
						{
							velocity.Y = 0.0;
						}
						if (velocity.Y < -2.0)
						{
							velocity.Y = -2.0;
						}
						velocity.X += (double)random.Next(-10, 11) * 0.1;
						if (tunnel.X < (double)(x - 200))
						{
							velocity.X += (double)random.Next(5, 21) * 0.1;
						}
						if (tunnel.X > (double)(x + 200))
						{
							velocity.X -= (double)random.Next(5, 21) * 0.1;
						}
						if (velocity.X > 1.5)
						{
							velocity.X = 1.5;
						}
						if (velocity.X < -1.5)
						{
							velocity.X = -1.5;
						}
					}
				}
				mudWall = false;
				{
					for (int i = 0; i < settings.Width / 4; i++)
					{
						int wallX = random.Next(20, settings.Width - 20);
						int wallY = random.Next((int)region.Surface[^1] + 10, (settings.Height - 200));
						while (!HasMud(wallX, wallY, wall: true))
						{
							wallX = random.Next(20, settings.Width - 20);
							wallY = random.Next((int)region.Surface[^1] + 10, (settings.Height - 200));
						}
						RemoveWallPatch(wallX, wallY);
					}
				}
				{
					brushColumn = -1;
					int mudX = oldX;
					int mudY = oldY;
					for (int i = 0; (double)i <= 20.0 * worldScale; i++)
					{
						mudX += random.Next((int)(-5.0 * worldScale), (int)(6.0 * worldScale));
						mudY += random.Next((int)(-5.0 * worldScale), (int)(6.0 * worldScale));
						Run(mudX, mudY, random.Next(40, 100), random.Next(300, 500), 59);
					}
					for (int j = 0; (double)j <= 10.0 * worldScale; j++)
					{
						mudX = oldX + random.Next((int)(-600.0 * worldScale), (int)(600.0 * worldScale));
						mudY = oldY + random.Next((int)(-200.0 * worldScale), (int)(200.0 * worldScale));
						while (mudX < 1 || mudX >= settings.Width - 1 || mudY < 1 || mudY >= settings.Height - 1 || !HasMud(mudX, mudY, wall: false))
						{
							mudX = oldX + random.Next((int)(-600.0 * worldScale), (int)(600.0 * worldScale));
							mudY = oldY + random.Next((int)(-200.0 * worldScale), (int)(200.0 * worldScale));
						}
						for (int k = 0; (double)k < 8.0 * worldScale; k++)
						{
							mudX += random.Next(-30, 31);
							mudY += random.Next(-30, 31);
							int type = -1;
							if (random.Next(7) == 0)
							{
								type = -2;
							}
							Run(mudX, mudY, random.Next(10, 20), random.Next(30, 70), type);
						}
					}
					for (int l = 0; (double)l <= 300.0 * worldScale; l++)
					{
						mudX = oldX + random.Next((int)(-600.0 * worldScale), (int)(600.0 * worldScale));
						mudY = oldY + random.Next((int)(-200.0 * worldScale), (int)(200.0 * worldScale));
						while (mudX < 1 || mudX >= settings.Width - 1 || mudY < 1 || mudY >= settings.Height - 1 || !HasMud(mudX, mudY, wall: false))
						{
							mudX = oldX + random.Next((int)(-600.0 * worldScale), (int)(600.0 * worldScale));
							mudY = oldY + random.Next((int)(-200.0 * worldScale), (int)(200.0 * worldScale));
						}
						Run(mudX, mudY, random.Next(4, 10), random.Next(5, 30), 1);
						if (random.Next(4) == 0)
						{
							int type2 = random.Next(63, 69);
							Run(mudX + random.Next(-1, 2), mudY + random.Next(-1, 2), random.Next(3, 7), random.Next(4, 8), type2);
						}
					}
				}
				field.Publish();
				hasCellBlock = false;
				lastCellBlock = null;
				ref TileSnapshot Cell(int x, int y, bool write = false)
				{
					ChunkCoord key = new(x / ChunkGeometry.DefaultWidth, y / ChunkGeometry.DefaultHeight);
					if (!hasCellBlock || key != lastCellKey)
					{
						lastCellBlock = field.ReadMudGrassSource(key, retain: true);
						lastCellKey = key;
						hasCellBlock = true;
					}
					JungleBlock block = lastCellBlock!;
					int index = SurfaceCellIndex(x, y);
					if (write && !block.Dirty[index])
					{
						block.Dirty[index] = true;
						block.Modified.Add(index);
					}
					return ref block.Tiles[index];
				}

				// 丛林前只有泥墙和其雪带替换。越过泥墙下界且本层尚未触达的邻页不可能有墙。
				ushort WallAt(int col, int row)
				{
					ChunkCoord key = new(col / ChunkGeometry.DefaultWidth, row / ChunkGeometry.DefaultHeight);
					ushort wall = 0;
					(field._input with { Center = field.EventCenter }).Check(key);
					if (field._blocks.TryGetValue(key, out JungleBlock? page))
						wall = page.Tiles[SurfaceCellIndex(col, row)].WallType;
					else if (row < region.WorldLayers.Surface + DirtWallBackgroundsPass.MaxDirtWallDepth)
						wall = Cell(col, row).WallType;
					return wall;
				}

				// 候选探测只查已物化的块。未命中时继续抽样，不能触发读块。
				bool HasMud(int x, int y, bool wall)
				{
					ChunkCoord key = field._geometry.GetChunkCoord(x, y);
					bool result = false;
					if (field._blocks.TryGetValue(key, out JungleBlock? block))
					{
						// 抽样只看候选自身的已写页，不继承上一笔刷的邻域。
						(field._input with { Center = new ChunkCoord(key.X, 0) }).Check(key);
						ref readonly TileSnapshot tile = ref block.Tiles[SurfaceCellIndex(x, y)];
						result = wall ? tile.WallType is 64 or 15 : tile.TileType == 59;
					}
					return result;
				}

				void Kill(int x, int y)
				{
					if (Cell(x, y).HasTile)
					{
						ref TileSnapshot tile = ref Cell(x, y, true);
						tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
						tile.TileType = tile.Slope = tile.TileColor = 0;
						tile.FrameX = tile.FrameY = -1;
						for (int col = x - 1; col <= x + 1; col++)
							for (int row = y - 1; row <= y + 1; row++) Frame(col, row, 0);
					}
				}

				Edge Frame(int x, int y, int depth)
				{
					if (x <= 5 || y <= 5 || x >= settings.Width - 5 || y >= settings.Height - 5) return Edge.None;
					ref TileSnapshot tile = ref Cell(x, y);
					if (!tile.HasTile)
					{
						if (tile.LiquidAmount > 0 && !tile.CheckingLiquid && field.LiquidCount < ActiveLiquidLimit + BufferedLiquidLimit)
						{
							Cell(x, y, true).CheckingLiquid = true;
							field._water.Add((x, y, field.LiquidCount));
						}
						return Edge.None;
					}
					short previousX = tile.FrameX, previousY = tile.FrameY;
					int material = tile.TileType is >= 63 and <= 68 ? 1 : tile.TileType;
					byte slope = tile.Slope;
					bool half = tile.HalfBlock;
					int up = Neighbor(x, y - 1, Edge.Down, slope is 1 or 2);
					int down = Neighbor(x, y + 1, Edge.Up, slope is 3 or 4);
					int left = Neighbor(x - 1, y, Edge.Right, slope is 2 or 4);
					int right = Neighbor(x + 1, y, Edge.Left, slope is 1 or 3);
					(short fx, short fy, Edge merged) = WaveFrame(up, down, left, right,
						Neighbor(x - 1, y - 1, Edge.None, false), Neighbor(x + 1, y - 1, Edge.None, false),
						Neighbor(x - 1, y + 1, Edge.None, false), Neighbor(x + 1, y + 1, Edge.None, false));
					tile.FrameX = fx;
					tile.FrameY = fy;
					if (previousX != fx || previousY != fy) Cell(x, y, true);
					if (depth + 1 < FrameDepthLimit && previousX >= 0 && previousY >= 0 && previousX != fx && previousY != fy)
					{
						Frame(x - 1, y, depth + 1);
						Frame(x + 1, y, depth + 1);
						Frame(x, y - 1, depth + 1);
						Frame(x, y + 1, depth + 1);
					}
					return merged;

					int Neighbor(int col, int row, Edge toward, bool blocked)
					{
						ref readonly TileSnapshot adjacent = ref Cell(col, row);
						bool hidden = toward switch { Edge.Down => adjacent.Slope is 3 or 4, Edge.Up => adjacent.Slope is 1 or 2,
							Edge.Right => adjacent.Slope is 1 or 3, Edge.Left => adjacent.Slope is 2 or 4, _ => false };
						int kind = Air;
						bool horizontal = toward is Edge.Left or Edge.Right;
						int neighbor = adjacent.TileType is >= 63 and <= 68 ? 1 : adjacent.TileType;
						bool sameMaterial = neighbor == material || material is 1 or 2 or Sand or 59 or 147 or 161 && neighbor is 1 or 2 or Sand or 59 or 147 or 161 &&
							!(material == 147 && neighbor == 161 || material == 161 && neighbor == 147);
						bool hiddenHalf = toward == Edge.Down && half || toward == Edge.Up && adjacent.HalfBlock ||
							horizontal && (half && !adjacent.HalfBlock && !sameMaterial || !half && adjacent.HalfBlock && adjacent.TileType != material);
						if (!blocked && !hidden && !hiddenHalf && adjacent.HasTile)
						{
							bool joinedSlope = toward == Edge.Down && (slope is 3 or 4 || adjacent.Slope is 1 or 2) ||
								toward == Edge.Up && (slope is 1 or 2 || adjacent.Slope is 3 or 4);
							bool joinedHalf = toward == Edge.Down && adjacent.HalfBlock || toward is Edge.Left or Edge.Right && half && adjacent.HalfBlock;
							if (sameMaterial || joinedSlope || joinedHalf) kind = Same;
							else if (material == 0 && neighbor == 59 || material is 1 or Sand or 40 && neighbor == 0) kind = DirtMerge;
							else if (material == 0 && neighbor is 1 or Sand or 40 or 147 || material == 59 && neighbor == 0 && y < region._rockLayer)
							{
								if (toward == Edge.None || (Frame(col, row, depth) & toward) != 0) kind = Same;
							}
							else if (material == 59 && neighbor == 0 && toward != Edge.None || material == 0 && neighbor == 2) kind = Same;
						}
						return kind;
					}
				}

				void PlaceGemsAt(int x, int y, ushort baseGem, int gemVariants)
				{
					for (int i = 0; (double)i < 6.0 * worldScale; i++)
					{
						Run(x + random.Next(-(int)(125.0 * worldScale), (int)(125.0 * worldScale)), y + random.Next(-(int)(125.0 * worldScale), (int)(125.0 * worldScale)), random.Next(3, 7), random.Next(3, 8), random.Next(baseGem, baseGem + gemVariants));
					}
				}

				void PlaceFirstPassMud(int x, int y, int xSpeedScale)
				{
					mudWall = true;
					Run(x, y, random.Next((int)(250.0 * worldScale), (int)(500.0 * worldScale)), random.Next(50, 150), 59, settings.DungeonSide * xSpeedScale);
					mudWall = false;
				}

				void ApplyRandomMovement(ref int x, ref int y, int xRange, int yRange)
				{
					x += random.Next((int)((double)(-xRange) * worldScale), 1 + (int)((double)xRange * worldScale));
					{
						// 保留母本泥团的笔刷和运动，只约束锚点，避免三次累积位移把主体推入沙漠。
						int travel = region.Layout.JungleRadius - (int)(300 * worldScale);
						x = Math.Clamp(x, settings.Jungle - travel, settings.Jungle + travel);
					}
					y += random.Next((int)((double)(-yRange) * worldScale), 1 + (int)((double)yRange * worldScale));
					y = Math.Clamp(y, (int)region._rockLayer, settings.Height);
				}

				void Run(int i, int j, double strength, int steps, int type, double speedX = 0, double speedY = 0, bool noYChange = false)
				{
					RegionalTileRunner.TrajectoryRandom rng = random;
					bool paintWalls = mudWall, drunk = settings.Drunk;
					int surface = region._worldSurface, waterLine = region._holeWaterLine, lavaLine = region._holeLavaLine;
					if (!paintWalls && drunk)
					{
						strength *= 1.0 + rng.Next(-80, 81) * 0.01;
						steps = (int)(steps * (1.0 + rng.Next(-80, 81) * 0.01));
					}
					else if (!paintWalls && settings.Remix) strength *= 1.0 + rng.Next(-50, 51) * 0.01;
					else if (!paintWalls && settings.Good)
					{
						strength *= 1.0 + rng.Next(-80, 81) * 0.015;
						steps += rng.Next(3);
					}
					double cx = i, cy = j;
					double vx = rng.Next(-10, 11) * 0.1, vy = rng.Next(-10, 11) * 0.1;
					// 母本先采样速度，再覆盖传入的速度。
					if (speedX != 0 || speedY != 0) (vx, vy) = (speedX, speedY);
					bool lava = settings.Good && rng.Next(4) == 0;
					// 轨迹只收缩遍历框，命中半径始终用初始强度。两次抖动仍在各自条件内独立抽取。
					ReadOnlySpan<double> limits = RegionalTileRunner.RadiusLimits(strength, stackalloc double[RegionalTileRunner.JitterCount]);
					Span<double> wallLimits = stackalloc double[RegionalTileRunner.JitterCount];
					if (paintWalls)
					{
						double wallStrength = strength * 0.45;
						for (int jitter = -10; jitter <= 10; jitter++)
							wallLimits[jitter + 10] = wallStrength * (1.0 + jitter * 0.01);
					}
					bool repeatMud = type == 59;
					double guaranteed = paintWalls ? Math.Min(limits[0], wallLimits[0]) : limits[0];
					int previousLeft = 0, previousRight = 0, previousTop = 0, previousBottom = 0;
					double previousX = 0, previousY = 0;
					int remaining = steps;
					while (strength > 0 && remaining > 0)
					{
						if (drunk && rng.Next(30) == 0)
						{
							cx += rng.Next(-100, 101) * 0.05;
							cy += rng.Next(-100, 101) * 0.05;
						}
						if (cy < 0 && type == 59) remaining = 0;
						double size = strength * ((double)remaining / steps);
						double halfSize = size * 0.5;
						remaining--;
						int left = Math.Max(1, (int)(cx - halfSize));
						int right = Math.Min(settings.Width - 1, (int)(cx + halfSize));
						int top = Math.Max(1, (int)(cy - halfSize));
						int bottom = Math.Min(settings.Height - 1, (int)(cy + halfSize));
						// 宽泥刷逐块列裁剪，保持列内行序和原轨迹消耗；墙与递归刷帧只借相邻页。
						int sliceEnd = left, chunkX = 0;
						for (int col = left; col < right; col++)
						{
							if (col == sliceEnd)
							{
								chunkX = col / ChunkGeometry.DefaultWidth;
								sliceEnd = (chunkX + 1) * ChunkGeometry.DefaultWidth;
								if (chunkX != brushColumn)
								{
									Array.Clear(brushPages);
									brushColumn = chunkX;
								}
								field.EventCenter = new ChunkCoord(chunkX, 0);
								hasCellBlock = false;
							}
							double distanceX = Math.Abs(col - cx);
							int localX = col % ChunkGeometry.DefaultWidth;
							int column = localX * ChunkGeometry.DefaultHeight;
							bool insideColumn = localX > 0 && localX < ChunkGeometry.DefaultWidth - 1;
							int blockTop = -ChunkGeometry.DefaultHeight;
							JungleBlock? block = null;
							if (lava && (col < BeachDistance + 50 || col >= settings.Width - BeachDistance - 50)) lava = false;
							if (top >= bottom) continue;
							// 最大抖动也无法触及的两端只消耗半径抽样。端点向外多留一行，实际命中仍用原浮点式。
							double reach = limits[^1] - distanceX;
							int first = Math.Clamp((int)(cy - reach) - 1, top, bottom);
							int end = Math.Clamp((int)(cy + reach) + 2, first, bottom);
							if (first > top) rng.Advance(first - top);
							int skipStart = end, skipEnd = end;
							if (repeatMud && col >= previousLeft && col < previousRight)
							{
								// 上一步最小半径内已登记并清液。石格抗性最大为 +49，深处只可能留下泥或雪。
								double inner = limits[0] - Math.Abs(col - previousX);
								int from = Math.Max(Math.Max(first, previousTop), (int)(previousY - inner) + 1);
								int to = Math.Min(Math.Min(end, previousBottom), (int)(previousY + inner));
								if (paintWalls)
								{
									// 只折叠本步泥刷和墙刷都必中的交集。底部三行的深度抽样不固定。
									double core = guaranteed - distanceX;
									from = Math.Max(from, (int)(cy - core) + 1);
									to = Math.Min(to, Math.Min((int)(cy + core), settings.Height - 212));
								}
								if (from < to) (skipStart, skipEnd) = (from, to);
							}
							for (int row = first; row < end; row++)
							{
								if (row == skipStart)
								{
									if (!paintWalls)
									{
										rng.Advance(skipEnd - skipStart);
										row = skipEnd - 1;
										continue;
									}
									// 旧墙不能被覆盖。连续段每格只抽泥半径、底界、墙半径和深度，不抽墙帧。
									// 跨页与空墙仍按原序执行，不能因本次跳过而提前借邻页。
									int stop = Math.Min(skipEnd, blockTop + ChunkGeometry.DefaultHeight - 1);
									if (insideColumn && row > blockTop && row < stop)
									{
										TileSnapshot[] page = block!.Tiles;
										int start = row;
										while (row < stop && page[column + row - blockTop].WallType != 0) row++;
										if (row > start) rng.Advance((row - start) * 4);
									}
									skipStart = row + 1 < skipEnd ? row + 1 : end;
									if (row == end) break;
								}
								double limit = limits[rng.Next(-10, 11) + 10];
								double distance = distanceX + Math.Abs(row - cy);
								if (distance >= limit) continue;
								if (paintWalls && row > surface)
								{
									// 本列按行递增。先借上方格所在块，跨块首行仍等墙检查结束才借当前块。
									if (row > blockTop + ChunkGeometry.DefaultHeight)
									{
										int aboveChunkY = (row - 1) / ChunkGeometry.DefaultHeight;
										blockTop = aboveChunkY * ChunkGeometry.DefaultHeight;
										block = brushPages[aboveChunkY] ??= field.ReadMudGrassSource(new ChunkCoord(chunkX, aboveChunkY), retain: true);
									}
									int localY = row - blockTop;
									ushort above = block!.Tiles[column + localY - 1].WallType;
									if (above != 2 && row < settings.Height - 210 - rng.Next(3) &&
										distance < wallLimits[rng.Next(-10, 11) + 10])
									{
										bool deep = row > lavaLine - rng.Next(0, 4) - 50;
										ushort other = deep ? (ushort)64 : (ushort)15;
										bool allowed = above != other;
										if (allowed && insideColumn && localY < ChunkGeometry.DefaultHeight - 1)
										{
											TileSnapshot[] tiles = block!.Tiles;
											int center = column + localY;
											allowed = tiles[center].WallType == 0 && tiles[center + 1].WallType != other &&
												tiles[center - ChunkGeometry.DefaultHeight].WallType != other && tiles[center + ChunkGeometry.DefaultHeight].WallType != other;
										}
										else if (allowed)
										{
											allowed = WallAt(col, row + 1) != other && WallAt(col - 1, row) != other &&
												WallAt(col + 1, row) != other && WallAt(col, row) == 0;
										}
										if (allowed && col > 1 && row > 1 && col < settings.Width - 2 && row < settings.Height - 2)
											PlaceWall((col, row, deep ? (ushort)15 : (ushort)64), localY < ChunkGeometry.DefaultHeight ? block : null);
									}
								}
								// 只在命中后借列，不提前加载墙检查可能触及的邻块。
								if (row >= blockTop + ChunkGeometry.DefaultHeight)
								{
									int chunkY = row / ChunkGeometry.DefaultHeight;
									blockTop = chunkY * ChunkGeometry.DefaultHeight;
									block = brushPages[chunkY] ??= field.ReadMudGrassSource(new ChunkCoord(chunkX, chunkY), retain: true);
								}
								int index = column + row - blockTop;
								if (!block!.Dirty[index])
								{
									block.Dirty[index] = true;
									block.Modified.Add(index);
								}
								ref TileSnapshot tile = ref block.Tiles[index];
								if (type < 0)
								{
									if (tile.TileType == Sand) continue;
									if (type == -2 && tile.HasTile && (row < waterLine || row > lavaLine))
									{
										bool hot = row > lavaLine && (!settings.Remix || (row < region._rockLayer - 80 || row > settings.Height - 350) &&
											(row > (surface + region._rockLayer) / 2.0 + 40 || col >= BeachDistance && col <= settings.Width - BeachDistance));
										tile.LiquidAmount = byte.MaxValue;
										tile.LiquidType = (ushort)(lava || hot ? LiquidID.Lava : LiquidID.Water);
									}
									tile.HasTile = false;
								}
								else if (type == 59)
								{
									// 重叠泥团仍登记首次写入并清液。只有原石格消耗一次抗性抽样。
									if (tile.TileType is not (59 or 147) && (tile.TileType != 1 || row >= surface + rng.Next(-50, 50)))
										tile.TileType = 59;
									if (row > waterLine && tile.LiquidAmount > 0)
									{
										tile.LiquidAmount = 0;
										tile.LiquidType = (ushort)LiquidID.Water;
									}
								}
								else
								{
									bool resist = type is >= 63 and <= 68 && tile.TileType != 1 || tile.TileType == 147 ||
										tile.TileType == Sand && row < surface;
									if (!resist) tile.TileType = (ushort)type;
								}
							}
							if (end < bottom) rng.Advance(bottom - end);
						}
						if (repeatMud)
						{
							previousLeft = left;
							previousRight = right;
							previousTop = Math.Max(top, Math.Max(surface + 49, region.WorldLayers.Surface + DirtWallBackgroundsPass.MaxDirtWallDepth + 1));
							previousBottom = bottom;
							previousX = cx;
							previousY = cy;
						}
						cx += vx;
						cy += vy;
						if (!drunk || rng.Next(3) != 0)
						{
							for (int threshold = 50; threshold <= 900 && size > threshold; threshold += threshold < 300 ? 50 : 100)
							{
								cx += vx;
								cy += vy;
								remaining--;
								vy += rng.Next(-10, 11) * 0.05;
								vx += rng.Next(-10, 11) * 0.05;
							}
						}
						vx += rng.Next(-10, 11) * 0.05;
						if (drunk) vx += rng.Next(-10, 11) * 0.25;
						vx = Math.Clamp(vx, -1.0, 1.0);
						if (!noYChange) vy = Math.Clamp(vy + rng.Next(-10, 11) * 0.05, -1.0, 1.0);
						else if (type != 59 && size < 3.0) vy = Math.Clamp(vy, -1.0, 1.0);
						if (type == 59 && !noYChange)
						{
							vy = Math.Clamp(vy, -0.5, 0.5);
							if (cy < region._rockLayer + 100.0) vy = 1.0;
							if (cy > settings.Height - 300) vy = -1.0;
						}
					}
				}

				void RemoveWallPatch(int i, int j)
				{
					// 墙斑最多32步，半径至多10格，不会越过一圈邻页。
					field.EventCenter = field._geometry.GetChunkCoord(i, j);
					hasCellBlock = false;
					brushColumn = -1;
					double num = random.Next(8, 21);
					double num2 = random.Next(8, 33);
					ReadOnlySpan<double> limits = RegionalTileRunner.RadiusLimits(num, stackalloc double[RegionalTileRunner.JitterCount]);
					double num3 = num2;
					(double X, double Y) val = (i, j);
					(double X, double Y) val2 = ((double)random.Next(-10, 11) * 0.1, (double)random.Next(-10, 11) * 0.1);
					while (num > 0.0 && num3 > 0.0)
					{
						double halfSize = num * (num3 / num2) * 0.5;
						num3 -= 1.0;
						int num5 = (int)(val.X - halfSize);
						int num6 = (int)(val.X + halfSize);
						int num7 = (int)(val.Y - halfSize);
						int num8 = (int)(val.Y + halfSize);
						if (num5 < 0)
						{
							num5 = 0;
						}
						if (num6 > settings.Width)
						{
							num6 = settings.Width;
						}
						if (num7 < 0)
						{
							num7 = 0;
						}
						if (num8 > settings.Height)
						{
							num8 = settings.Height;
						}
						for (int k = num5; k < num6; k++)
						{
							double distanceX = Math.Abs(k - val.X);
							int column = k % ChunkGeometry.DefaultWidth * ChunkGeometry.DefaultHeight;
							int blockTop = -ChunkGeometry.DefaultHeight;
							JungleBlock? block = null;
							for (int l = num7; l < num8; l++)
							{
								// 地表以上也消耗半径抽样，只有命中地下格才借块。
								if (distanceX + Math.Abs(l - val.Y) >= limits[random.Next(-10, 11) + 10] || l <= region._worldSurface) continue;
								if (l >= blockTop + ChunkGeometry.DefaultHeight)
								{
									int chunkX = k / ChunkGeometry.DefaultWidth, chunkY = l / ChunkGeometry.DefaultHeight;
									blockTop = chunkY * ChunkGeometry.DefaultHeight;
									if (chunkX != brushColumn)
									{
										Array.Clear(brushPages);
										brushColumn = chunkX;
									}
									block = brushPages[chunkY] ??= field.ReadMudGrassSource(new ChunkCoord(chunkX, chunkY), retain: true);
								}
								int index = column + l - blockTop;
								ref TileSnapshot tile = ref block!.Tiles[index];
								if (tile.WallType == 0) continue;
								if (!block.Dirty[index])
								{
									block.Dirty[index] = true;
									block.Modified.Add(index);
								}
								tile.WallType = 0;
							}
						}
						val.X += val2.X;
						val.Y += val2.Y;
						val2.X += (double)random.Next(-10, 11) * 0.05;
						if (val2.X > 1.0)
						{
							val2.X = 1.0;
						}
						if (val2.X < -1.0)
						{
							val2.X = -1.0;
						}
						val2.Y += (double)random.Next(-10, 11) * 0.05;
						if (val2.Y > 1.0)
						{
							val2.Y = 1.0;
						}
						if (val2.Y < -1.0)
						{
							val2.Y = -1.0;
						}
					}
				}

				void PlaceWall((int X, int Y, ushort Wall) point, JungleBlock? owner)
				{
					(int x, int y, ushort wall) = point;
					int localX = x % ChunkGeometry.DefaultWidth, localY = y % ChunkGeometry.DefaultHeight;
					// 上方格和落点同页时沿用已校验的输入。跨页首行仍在墙检查之后才借落点。
					if (owner == null) Cell(x, y, true).WallType = wall;
					else
					{
						int center = localX * ChunkGeometry.DefaultHeight + localY;
						if (!owner.Dirty[center])
						{
							owner.Dirty[center] = true;
							owner.Modified.Add(center);
						}
						owner.Tiles[center].WallType = wall;
					}
					const int stride = ChunkGeometry.DefaultHeight;
					bool deep = y > region.WorldLayers.Surface + DirtWallBackgroundsPass.MaxDirtWallDepth + 1;
					if (deep)
					{
						// 深层已有墙均由本轮放置，已经登记。相邻墙只新增指向中心的连接，斜角不变。
						int index = localX * stride + localY;
						TileSnapshot[]? page = owner != null && localX > 0 && localX < ChunkGeometry.DefaultWidth - 1 && localY > 0 && localY < stride - 1
							? owner.Tiles : null;
						int mask = page == null
							? (WallAt(x, y - 1) > 0 ? 1 : 0) | (WallAt(x - 1, y) > 0 ? 2 : 0) |
							  (WallAt(x + 1, y) > 0 ? 4 : 0) | (WallAt(x, y + 1) > 0 ? 8 : 0)
							: (page[index - 1].WallType > 0 ? 1 : 0) | (page[index - stride].WallType > 0 ? 2 : 0) |
							  (page[index + stride].WallType > 0 ? 4 : 0) | (page[index + 1].WallType > 0 ? 8 : 0);
						ref TileSnapshot placed = ref (page == null ? ref Cell(x, y) : ref page[index]);
						placed.WallFrameBits = DecorationFraming.DesertWallFrame(mask, x, y, random.Next(3));
						for (; mask != 0; mask &= mask - 1)
						{
							int side = BitOperations.TrailingZeroCount((uint)mask);
							int dx = side == 1 ? -1 : side == 2 ? 1 : 0;
							int dy = side == 0 ? -1 : side == 3 ? 1 : 0;
							ref TileSnapshot near = ref (page == null ? ref Cell(x + dx, y + dy) : ref page[index + dx * stride + dy]);
							int links = WallConnections[near.WallFrameBits] | (8 >> side);
							near.WallFrameBits = DecorationFraming.DesertWallFrame(links, x + dx, y + dy, near.WallFrameBits & 3);
						}
					}
					else
					{
						// 九格墙帧还向外读一格，边沿保留原来的邻页访问顺序。
						if (localX < 2 || localX >= ChunkGeometry.DefaultWidth - 2 || localY < 2 || localY >= ChunkGeometry.DefaultHeight - 2)
							owner = null;
						TileSnapshot[]? tiles = owner?.Tiles;
						for (int col = x - 1; col <= x + 1; col++)
						{
							int index = (localX + col - x) * ChunkGeometry.DefaultHeight + localY - 1;
							for (int row = y - 1; row <= y + 1; row++, index++)
							{
								if (tiles == null ? WallAt(col, row) == 0 : tiles[index].WallType == 0) continue;
								ref TileSnapshot tile = ref (tiles == null ? ref Cell(col, row) : ref tiles[index]);
								int mask = tiles == null
									? (WallAt(col, row - 1) > 0 ? 1 : 0) | (WallAt(col - 1, row) > 0 ? 2 : 0) |
									  (WallAt(col + 1, row) > 0 ? 4 : 0) | (WallAt(col, row + 1) > 0 ? 8 : 0)
									: (tiles[index - 1].WallType > 0 ? 1 : 0) | (tiles[index - ChunkGeometry.DefaultHeight].WallType > 0 ? 2 : 0) |
									  (tiles[index + ChunkGeometry.DefaultHeight].WallType > 0 ? 4 : 0) | (tiles[index + 1].WallType > 0 ? 8 : 0);
								int variant = col == x && row == y ? random.Next(3) : tile.WallFrameBits & 3;
								ushort bits = DecorationFraming.DesertWallFrame(mask, col, row, variant);
								if (tile.WallFrameBits == bits) continue;
								if (owner == null) Cell(col, row, true).WallFrameBits = bits;
								else
								{
									if (!owner.Dirty[index])
									{
										owner.Dirty[index] = true;
										owner.Modified.Add(index);
									}
									tile.WallFrameBits = bits;
								}
							}
						}
					}
				}
			}
		}

		if (!ctx.IsPreparingInput)
		{
			int start = ctx.RegionStartX;
			ChunkCoord owner = ctx.RegionOwner;
			if (field.Frozen.TryGetValue(owner, out JungleField.Page page))
			{
				for (int word = 0; word < page.Written.Length; word++)
				for (ulong bits = page.Written[word]; bits != 0; bits &= bits - 1)
				{
					int index = word * 64 + BitOperations.TrailingZeroCount(bits);
					TileSnapshot tile = page.Palette[page.Indices[index]];
					int x = index / ctx.Geometry.Height, y = index % ctx.Geometry.Height;
					ctx.Chunk.SetTileWithoutDirty(x, y, tile);
					if (tile.TileType == 59 || tile.WallType is 64 or 15) ctx.BiomeMap[x, y] = BiomeType.Jungle;
				}
			}
			foreach ((int x, int y, int order) in field.Queues[owner])
			{
				long global = ctx.GlobalX(x - start);
				if (order < ActiveLiquidLimit) ctx.Chunk.Liquids.Add(new StoredLiquid { GlobalX = global, Y = y, InitialWaveOrder = order });
				else ctx.Chunk.LiquidBuffers.Add(new StoredLiquidBuffer { GlobalX = global, Y = y, InitialWaveOrder = order });
			}
		}
	}

	private static JungleBlock Load(JungleField field, ChunkCoord key)
	{
		RegionalTerrain region = field._region;
		ChunkGeometry geometry = field._geometry;
		TerrainRegionSettings settings = region.Settings;
		region.Profile.SourceOwnerObserved?.Invoke(ChunkGenerator.RegionalJungleVersion,
			new ChunkCoord(checked(region.RegionIndex * (settings.Width / geometry.Width) + key.X), key.Y), false);
		JungleBlock block = new();
		SurfaceInput input = new(region, key, block.Tiles);
		int left = checked((int)geometry.GetChunkStartX(key)), top = geometry.GetChunkStartY(key);
		int end = Math.Min(top + geometry.Height, settings.Height);
		(int Start, int Limit)[] walls = DirtWallBackgroundsPass.ReadContinuous(region, key);
		IceBiomePass.SnowLayout? snow = null;
		int snowLeft = settings.Width, snowRight = 0;
		for (int col = left; col < left + geometry.Width; col++)
		{
			int wallStart, limit;
			{
				(wallStart, limit) = walls.Length == 0 ? (0, 0) : walls[col - left];
			}
			int index = (col - left) * geometry.Height;
			int surface = (int)region.Surface[col];
			bool checkSnow = col == left || col >= snowLeft && col < snowRight;
			for (int row = top; row < end; row++, index++)
			{
				ref TileSnapshot tile = ref block.Tiles[index];
				WaveLayer layers = input.Flags[index];
				// 新块无叠层的地表上方只有初始帧，空格仍可能被写入墙和雪材质。
				if (row < surface && layers == 0) tile.FrameX = tile.FrameY = -1;
				else input.Decode(ref tile, (col, row, layers));
				if (wallStart >= 0 && row >= wallStart && row < limit && tile.WallType != 15) tile.WallType = 2;
				if (!checkSnow) continue;
				if (col == left)
				{
					// 在首次真实读取时沿首列汇总当前块的雪带，尾部可能超出常规行界。
					snow ??= region.Snow;
					int tail = row - snow.Fringe;
					(int start, int stop) = tail < 0 ? snow.Row(row) :
						tail < snow.TailRowBounds.Length ? snow.TailRowBounds[tail] : (settings.Width, 0);
					snowLeft = Math.Min(snowLeft, start);
					snowRight = Math.Max(snowRight, stop);
				}
				if (!snow!.WritesMaterial(col, row)) continue;
				tile.TileType = tile.TileType switch { 0 or 2 or 23 or 40 or 53 => 147, 1 => 161, _ => tile.TileType };
				if (tile.WallType == 2) tile.WallType = 40;
			}
		}
		if (settings.DontStarve)
		{
			WaveEffects effects = region._waveEffects.Value;
			foreach (WaveEdit edit in effects.Tiles[key])
			{
				ref TileSnapshot tile = ref block.Tiles[SurfaceCellIndex(edit.X, edit.Y)];
				if (edit.Killed)
				{
					tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
					tile.TileType = (snow ??= region.Snow).WritesMaterial(edit.X, edit.Y) ? (ushort)147 : (ushort)0;
					tile.Slope = tile.TileColor = 0;
				}
				tile.FrameX = edit.FrameX;
				tile.FrameY = edit.FrameY;
			}
			foreach ((int col, int row, _, _) in effects.Water[key]) block.Tiles[SurfaceCellIndex(col, row)].CheckingLiquid = true;
		}
		foreach ((int col, int row) in region._grass.Value[key])
		{
			ref TileSnapshot tile = ref block.Tiles[SurfaceCellIndex(col, row)];
			tile.HasTile = true;
			tile.TileType = 2;
		}
		return block;
	}

	internal sealed class JungleField
	{
		internal readonly RegionalTerrain _region;
		internal readonly ChunkGenPipeline.InputWindow _input;
		internal ChunkCoord EventCenter;
		private readonly TerrainRegionSettings _settings;
		internal readonly ChunkGeometry _geometry;
		internal readonly Dictionary<ChunkCoord, JungleBlock> _blocks = new();
		internal readonly MountCavesPass.SurfaceTileReader _surface;
		internal readonly List<(int X, int Y, int Order)> _water = new();
		private readonly int _previousWater;
		internal int Exit;
		// 斜坡、清泥、草墙和地狱共用写入位。液体队列单独保留原入队次序。
		internal readonly record struct Page(TileSnapshot[] Palette, ushort[] Indices, ulong[] Written, bool HasMud);
		internal readonly Dictionary<ChunkCoord, Page> Frozen = new();

		internal ILookup<ChunkCoord, (int X, int Y, int Order)> Queues { get; private set; } = null!;

		internal readonly Dictionary<ChunkCoord, byte[]> _clumpInputs = new();
		internal readonly Dictionary<ChunkCoord, (int First, int End, int[] Grass, int[] Clear)> MudEdits = new();
		internal readonly BeeMaterials.Choices Bees;

		internal JungleBlock ReadMudGrassSource(ChunkCoord key, bool retain)
		{
			if ((ulong)key.X >= (ulong)(_settings.Width / _geometry.Width) || (uint)key.Y >= (_settings.Height + _geometry.Height - 1) / _geometry.Height)
				throw new ArgumentOutOfRangeException(nameof(key));
			if (_region._jungle == null)
			{
				ChunkGenPipeline.RequirePlan(_region, _input.Version);
				(_input with { Center = EventCenter }).Check(key);
			}
			else ChunkGenPipeline.RequireMudSource(_region, key);
			if (!_blocks.TryGetValue(key, out JungleBlock? block))
			{
				if (Frozen.TryGetValue(key, out Page page))
				{
					block = new JungleBlock();
					for (int index = 0; index < page.Indices.Length; index++)
						block.Tiles[index] = page.Palette[page.Indices[index]];
				}
				else
				{
					block = Load(this, key);
					if (retain) _blocks.Add(key, block);
				}
			}
			return block;
		}

		internal JungleField(ChunkGenContext ctx)
		{
			RegionalTerrain region = ctx.Region;
			_geometry = ctx.Geometry;
			_input = ChunkGenPipeline.RequireInput(ctx, ChunkGenerator.RegionalJungleVersion);
			_region = region;
			Bees = new(region, _geometry);
			_settings = region.Settings;
			_surface = new MountCavesPass.SurfaceTileReader(region, includeMountains: true);
			_previousWater = _settings.DontStarve ? region._waveEffects.Value.Water.Sum(g => g.Count()) : 0;
		}

		internal void Publish()
		{
			Queues = _water.ToLookup(e => _geometry.GetChunkCoord(e.X, e.Y));
			// 页内最多30000种图格。桶存首个代表格的位置加一，冲突时比较完整快照后向后探测。
			const int bucketCount = ushort.MaxValue + 1;
			ushort[] representatives = new ushort[bucketCount];
			List<TileSnapshot> palette = new();
			foreach ((ChunkCoord key, JungleBlock block) in _blocks)
			{
				if (block.Modified.Count == 0) continue;
				ReadOnlySpan<Vector256<byte>> tiles = MemoryMarshal.Cast<TileSnapshot, Vector256<byte>>(block.Tiles.AsSpan());
				if (tiles.Length != block.Tiles.Length || tiles.Length > ushort.MaxValue)
					throw new InvalidOperationException("Invalid jungle page layout.");
				Array.Clear(representatives);
				palette.Clear();
				ushort[] indices = new ushort[tiles.Length];
				// 相同的连续图格只查一次调色板。比较完整快照，包括未激活类型、墙帧与液体标记。
				bool hasMud = false;
				for (int index = 0; index < tiles.Length;)
				{
					Vector256<byte> value = tiles[index];
					Vector128<uint> pair = (value.GetLower() ^ value.GetUpper()).AsUInt32();
					uint hash = unchecked((pair[0] ^ BitOperations.RotateLeft(pair[1], 7) ^ pair[2] ^ BitOperations.RotateLeft(pair[3], 13)) * 2654435761U);
					int bucket = (int)(hash >> 16);
					while (representatives[bucket] != 0 && tiles[representatives[bucket] - 1] != value)
						bucket = (bucket + 1) & (bucketCount - 1);
					ushort slot;
					if (representatives[bucket] == 0)
					{
						representatives[bucket] = (ushort)(index + 1);
						slot = (ushort)palette.Count;
						palette.Add(block.Tiles[index]);
						hasMud |= block.Tiles[index] is { HasTile: true, TileType: TileID.Mud };
					}
					else slot = indices[representatives[bucket] - 1];
					int end = index + 1;
					while (end < tiles.Length && tiles[end] == value) end++;
					if (end - index <= 4)
					{
						while (index < end) indices[index++] = slot;
					}
					else indices.AsSpan(index, end - index).Fill(slot);
					index = end;
				}
				ulong[] written = new ulong[(tiles.Length + 63) / 64];
				int left = checked((int)_geometry.GetChunkStartX(key)), top = _geometry.GetChunkStartY(key);
				GrassWallPass.Candidates? walls = _region.GrassWalls;
				foreach (int index in block.Modified)
				{
					written[index >> 6] |= 1UL << (index & 63);
					if (walls == null || top > walls.Bottom) continue;
					ref readonly TileSnapshot tile = ref block.Tiles[index];
					if (tile.TileType == TileID.Grass || tile.WallType is 63 or 65)
						walls.Observe((left + index / _geometry.Height, top + index % _geometry.Height), in tile);
				}
				Frozen.Add(key, new Page(palette.ToArray(), indices, written, hasMud));
			}
			_region._jungle = this;
		}

		internal int LiquidCount => _previousWater + _water.Count;

		internal JungleBlock TakeDesertInput(ChunkCoord key)
		{
			lock (_clumpInputs)
			{
				JungleBlock block = ReadMudGrassSource(key, retain: false);
				MudCavesToGrassPass.ClumpInput((this, key), block);
				// 蜂蜜选择可能仍持有未冻结的输入。其余块在提取支撑位后直接转交。
				if (_settings.NotTheBees && !Frozen.ContainsKey(key))
				{
					JungleBlock copy = new();
					block.Tiles.CopyTo(copy.Tiles, 0);
					block = copy;
				}
				else
				{
					_blocks.Remove(key);
					block.Dirty.SetAll(false);
					block.Modified.Clear();
				}
				return block;
			}
		}
	}
}
