using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.SurfaceCavesPass;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

/// <summary>
/// 生命树与树墙的两个原版观察点；连续模式按全局来源裁写生命树。
/// </summary>
public sealed class LivingTreesPass : StructurePass
{
	private const int ReferenceWidth = 4200;
	private const int PrimarySpacing = 50;
	private const int PatchReach = 8 * 30;
	private const int TreeReach = 43; // 通道偏移12、偏心树干1、房间起点1及最大跨度29。
	private const int CrownHeight = 108;
	private const int PassageStep = 6;
	private const int CaveCheckStep = 50;
	private const int PassageDrift = 12;
	private const int RootSalt = 0x0600;
	private const int SiteSalt = 0x0100;
	private const int RankSalt = 0x0200;
	private const int PatchSalt = 0x0300;
	private const int TreeSalt = 0x0400;
	private const int LootSalt = 0x0500;
	private enum TreeTile { Air, Leaf, Root, Wood, Platform, DoorTop, DoorMiddle, DoorBottom, Loom, Chest = Loom + 9 }
	private sealed class TreeBase
	{
		internal readonly HashSet<(int Offset, int Y)> Roots = new();
		internal readonly List<(int Offset, bool Platform)> Passage = new();
		internal (int Offset, int Y)? Room;
		internal int Bottom;
	}

	private readonly int _regionalVersion;

	public LivingTreesPass(int regionalVersion, bool woodTreeWalls = false) : base(woodTreeWalls ? "Wood Tree Walls" : "LivingTrees", StructureType.LivingTree, 80, 1.0,
		PassCategory.TerrainShape, readScope: woodTreeWalls ? PassReadScope.TargetPlusLocalNeighbor : PassReadScope.TargetChunkOnly, writeScope: PassWriteScope.TargetChunkOnly,
		randomMode: woodTreeWalls ? PassRandomMode.NoRandom : PassRandomMode.CoordinateSeeded)
	{
		_regionalVersion = regionalVersion;
	}

	internal override int InputVersion => _regionalVersion;

	public override void Apply(ChunkGenContext ctx)
	{
		RegionalTerrain region = ctx.Region;
		PassLayer layer;
		bool walls = _regionalVersion == ChunkGenerator.RegionalWoodTreeWallsVersion;
		lock (region.GenerationLock)
		{
			layer = ctx.GetPassInput(InputVersion);
			if (!layer.Published && walls)
			{
				// 活树在自身裁片内写墙。这里只看地牢发布时登记的生命木和四邻，保留列序与对角支撑。
				WallCandidates candidates = region.TreeWalls ?? new(region.Settings.Width, region._worldSurface);
				region.TreeWalls = null;
				layer.BindSource(candidates.Owners, (_, owner) =>
				{
					PassLayer input = layer;
					int left = checked((int)input.Geometry.GetChunkStartX(owner));
					int top = input.Geometry.GetChunkStartY(owner);
					int bottom = Math.Min(top + input.Geometry.Height, region._worldSurface);
					for (int x = Math.Max(1, left - 1); x < left + input.Geometry.Width; x++)
					{
						if (candidates.Columns[x] is not { } rows) continue;
						foreach (int y in LatePassIndex.Rows(rows))
						{
							if (y >= bottom + 1) break;
							if (y < top - 1) continue;
							ref readonly TileSnapshot center = ref input.Cell(x, y);
							if (center.WallType == WallID.LivingWoodUnsafe) continue;
							if (center.TileType != TileID.LivingWood && input.Cell(x - 1, y).TileType != TileID.LivingWood &&
								input.Cell(x + 1, y).TileType != TileID.LivingWood && input.Cell(x, y - 1).TileType != TileID.LivingWood &&
								input.Cell(x, y + 1).TileType != TileID.LivingWood) continue;
							bool enclosed = true;
							for (int col = x - 1; col <= x + 1 && enclosed; col += 2)
							for (int row = y - 1; row <= y + 1 && enclosed; row += 2)
							{
								ref readonly TileSnapshot tile = ref input.Cell(col, row);
								enclosed = tile.TileType == TileID.LivingWood || tile.WallType == WallID.LivingWoodUnsafe;
							}
							if (enclosed) input.Cell(x, y, true).WallType = WallID.LivingWoodUnsafe;
						}
					}
				});
			}
			else if (!layer.Published) PublishTrees(layer);
			if (!ctx.IsPreparingInput)
			{
				layer.MaterializeTarget(ctx);
				layer.Project(ctx);
				if (!walls) ProjectTrees(layer);
			}
		}

		void PublishTrees(PassLayer input)
		{
			TerrainRegionSettings settings = input._settings;
			int bonus = settings.Drunk ? 2 : settings.Anniversary ? 3 : settings.Remix ? 2 : 0;
			int eligibleLength = (settings.Anniversary && !settings.Remix ? ReferenceWidth * 7 / 10 : ReferenceWidth - 2 * BeachDistance) - 400;
			// Next(3) 的期望为1；抽到0时以1/2补一棵。固定参考密度在排斥半径内反求提案概率。
			double density = (1.0 + 1.0 / 6.0 + bonus) / eligibleLength;
			const int neighborhood = 2 * PrimarySpacing + 1;
			double proposal = 1.0 - Math.Pow(1.0 - neighborhood * density, 1.0 / neighborhood);
			TerrainProfile profile = input.Region.Profile;
			long regionLeft = input.RegionOriginX;
			ChunkGeometry geometry = input.Geometry;
			int passSeed = TreePassSeed(settings.Seed);
			ChunkRandomState sources = new(passSeed, 0);
			int maxY = settings.Height - 11;
			Dictionary<(long X, bool Patch), TreeBase> bases = new();
			PassLayer dungeon = input.Region.RequireLayer(ChunkGenerator.RegionalDungeonVersion);

			Dictionary<long, List<(long X, bool Patch, int Top)>> columns = new();
			input.HasCandidates = owner =>
			{
				int bottom = Math.Min(geometry.GetChunkStartY(owner) + geometry.Height, maxY + 1);
				if (!columns.TryGetValue(owner.X, out List<(long X, bool Patch, int Top)>? sites))
				{
					int start = checked((int)geometry.GetChunkStartX(owner));
					columns.Add(owner.X, sites = new());
					foreach ((long x, bool patch) in Proposals(start, start + geometry.Width))
					{
						Int128 offset = (Int128)x - regionLeft - start;
						if (offset < -TreeReach || offset >= geometry.Width + TreeReach) continue;
						int ground = (int)profile.SampleContinuousLayers(x).Surface - 1;
						if (ground >= 150) sites.Add((x, patch, ground - CrownHeight));
					}
				}
				bool intersects = false;
				foreach ((long x, bool patch, int top) in sites)
				{
					if (top >= bottom) continue;
					if (bases.TryGetValue((x, patch), out TreeBase? plan) && plan.Bottom <= geometry.GetChunkStartY(owner)) continue;
					intersects = true;
					break;
				}
				return intersects;
			};
			input.VisitSources = visit => GenerateOwner(default, visit);
			input.BindSource(null, (_, owner) => GenerateOwner(owner, null));

			IEnumerable<(long X, bool Patch)> Proposals(int ownerLeft, int ownerRight)
			{
				int reach = PatchReach + TreeReach;
				long left = regionLeft + ownerLeft;
				long right = regionLeft + (ownerRight - 1);
				long first = Math.Max(long.MinValue + PatchReach, Math.Max(left, long.MinValue + reach) - reach);
				long last = Math.Min(long.MaxValue - PatchReach, Math.Min(right, long.MaxValue - reach) + reach);
				for (long sourceX = first; sourceX <= last; sourceX++)
				{
					if (sources.HashFloat(sourceX, SiteSalt) >= proposal) continue;
					double rank = sources.HashFloat(sourceX, RankSalt);
					bool accepted = true;
					for (int dx = -PrimarySpacing; dx <= PrimarySpacing && accepted; dx++)
					{
						long other = sourceX + dx;
						if (dx == 0 || sources.HashFloat(other, SiteSalt) >= proposal) continue;
						double otherRank = sources.HashFloat(other, RankSalt);
						accepted = otherRank > rank || otherRank == rank && dx > 0;
					}
					if (!accepted) continue;
					if (BiomeAllows(sourceX, profile.ClimateAt(sourceX).Type, settings) &&
						(int)profile.SampleContinuousLayers(sourceX).Surface > 150)
					{
						yield return (sourceX, false);
						ChunkRandomState cluster = new(passSeed, sourceX);
						for (int side = -1; side <= 1; side += 2)
						{
							int count = cluster.HashRange(side, PatchSalt, 0, 4);
							if (settings.Drunk || settings.Anniversary) count += cluster.HashRange(side, PatchSalt + 16, 2, 5);
							else if (settings.Remix) count += cluster.HashRange(side, PatchSalt + 16, 1, 6);
							int distance = 0;
							for (int i = 0; i < count; i++)
							{
								distance += cluster.HashRange(side, PatchSalt + 32 + i, 13, 31);
								long patchX = sourceX + side * distance;
								if (BiomeAllows(patchX, profile.ClimateAt(patchX).Type, settings)) yield return (patchX, true);
							}
						}
					}
				}

			}

			void GenerateOwner(ChunkCoord owner, Action<int, int>? footprint)
			{
				int ownerLeft = checked((int)geometry.GetChunkStartX(owner));
				int ownerTop = geometry.GetChunkStartY(owner);
				int ownerRight = footprint == null ? ownerLeft + geometry.Width : settings.Width;
				int ownerBottom = footprint == null ? Math.Min(ownerTop + geometry.Height, maxY + 1) : maxY + 1;
				long left = regionLeft + ownerLeft;
				long right = regionLeft + (ownerRight - 1);
				if (footprint == null)
				{
					foreach ((long x, bool patch, int top) in columns[owner.X])
						if (top < ownerBottom) DrawTree((x, patch));
				}
				else
				{
					foreach ((long x, bool patch) in Proposals(ownerLeft, ownerRight)) DrawTree((x, patch));
				}

				void DrawTree((long X, bool Patch) tree)
				{
					if (tree.X < long.MinValue + TreeReach || tree.X > long.MaxValue - TreeReach ||
						tree.X < Math.Max(left, long.MinValue + TreeReach) - TreeReach ||
						tree.X > Math.Min(right, long.MaxValue - TreeReach) + TreeReach) return;
					int ground = (int)profile.SampleContinuousLayers(tree.X).Surface - 1;
					if (ground < 150) return;
					// 投影索引以目标所有者为基准；树心本身可以在当前区域之外。
					int x = ownerLeft + checked((int)(tree.X - left));
					ChunkRandomState shape = new(passSeed, tree.X);
					int trunkHeight = tree.Patch ? shape.HashRange(ground, TreeSalt, 32, 65) : shape.HashRange(ground, TreeSalt, 54, 92);
					int treeTop = ground - CrownHeight;
					if (treeTop >= ownerBottom) return;
					// 母本在缩窄伴生树之前保存，根长和通道加宽仍取这个跨度。
					bool wide = shape.HashRange(ground, TreeSalt + 9, 0, 5) == 0;
					bool extraLeft = wide && shape.HashBool(ground, TreeSalt + 10);
					int trunkLeft = tree.Patch ? shape.HashRange(ground, TreeSalt + 1, 1, 3) : extraLeft ? 3 : 2;
					int trunkRight = tree.Patch ? shape.HashRange(ground, TreeSalt + 11, 1, 3) : wide && !extraLeft ? 3 : 2;
					int roomSide = shape.HashBool(ground, TreeSalt + 4) ? 1 : -1;
					int roomWidth = shape.HashRange(ground, TreeSalt + 5, 15, 30);
					if (!bases.TryGetValue(tree, out TreeBase? plan))
					{
						plan = PlanBase();
						bases.Add(tree, plan);
					}
					if (plan.Bottom <= ownerTop) return;
					if (footprint == null) RegisterTree(input, (x, ground, treeTop, plan.Bottom));
					int chestLeft = x, chestTop = ground;
					bool chestPlaced = false;

					// 图形全部以树的来源为锚。先树冠后木材，任何块都以相同顺序得到接缝两侧。
					if (!settings.Remix)
					{
						Leaves((x, ground - trunkHeight), shape.HashRange(ground, TreeSalt + 6, 11, 17));
						for (int branch = 0; branch < 6; branch++)
						{
							(int edge, int rise, _) = Branch(branch);
							Leaves((edge, ground - rise), shape.HashRange(ground, TreeSalt + 16 + branch, 7, 13));
						}
					}
					for (int rise = Math.Max(0, ground - ownerBottom + 1); rise <= Math.Min(trunkHeight, ground - ownerTop); rise++)
					{
						int center = x + Bend(rise);
						bool taper = rise > trunkHeight * 2 / 3;
						for (int col = center - (taper ? 1 : trunkLeft); col <= center + (taper ? 1 : trunkRight); col++)
							Stamp((col, ground - rise), TreeTile.Wood);
					}
					for (int branch = 0; branch < 6; branch++)
					{
						(int edge, int rise, int start) = Branch(branch);
						int span = Math.Abs(edge - start);
						int side = edge < start ? -1 : 1;
						for (int step = 0; step <= span; step++)
						{
							int y = ground - rise + (span - step) / 3;
							Stamp((start + side * step, y), TreeTile.Wood);
							if (step < span - 3) Stamp((start + side * step, y + 1), TreeTile.Wood);
						}
					}
					foreach ((int offset, int y) in plan.Roots) Stamp((x + offset, y), TreeTile.Root);
					int firstRow = ground - PassageStep + 1;
					for (int row = Math.Max(ownerTop - firstRow, 0); row < Math.Min(plan.Passage.Count, ownerBottom - firstRow); row++)
					{
						(int offset, bool platform) = plan.Passage[row];
						int y = firstRow + row;
						int margin = y > ground && !wide ? 2 : 1;
						int center = x + offset + (trunkRight < trunkLeft ? -1 : 0);
						int left = x + offset - trunkLeft - margin, right = x + offset + trunkRight + margin;
						for (int col = left; col <= right; col++)
						{
							bool entrance = y <= ground && y > ground - 4 && col > left && col < right;
							if (entrance) Stamp((col, y), TreeTile.Air);
							else if (Math.Abs(col - center) > 1) Stamp((col, y), TreeTile.Wood);
							else if (y > ground - 4) Stamp((col, y), platform ? TreeTile.Platform : TreeTile.Air);
						}
					}
					if (plan.Room is { } room && room.Y + 1 >= ownerTop && room.Y - 5 < ownerBottom)
						DrawRoom((x + room.Offset, room.Y));
					if (chestPlaced)
					{
						StructureChestPlacement.State chests = input.ChestData;
						if (!chests.StructureChests.TryGetValue(owner, out List<(int X, int Y, byte[][] Items)>? entries))
							chests.StructureChests.Add(owner, entries = new());
						Random random = new(shape.HashRange(ground, LootSalt, 0, int.MaxValue));
						IRegionalChestInventory inventory = settings.StructureRules.CreateChestInventory(random);
						int slot = 0;
						if (!settings.Remix)
						{
							int item = random.Next(3) == 0 ? 4281 : 832;
							if (item == 832) inventory[slot++] = new RegionalChestItem(933);
							inventory[slot] = new RegionalChestItem(item);
							inventory.RollPrefix(slot++);
							if (random.Next(10) == 0) inventory[slot++] = new RegionalChestItem(random.Next(2) == 0 ? 4429 : 4427);
						}
						inventory[slot] = new RegionalChestItem(8);
						inventory.Stack(slot) = random.Next(11, 21);
						entries.Add((chestLeft, chestTop, inventory.CaptureItems()));
						int order = chests.StructureChestOrder.FindIndex(entry => entry.X > chestLeft || entry.X == chestLeft && entry.Y > chestTop);
						if (order < 0) order = chests.StructureChestOrder.Count;
						chests.StructureChestOrder.Insert(order, entries[^1]);
					}

					TreeBase PlanBase()
					{
						// 足迹查询和实际投影共用来源计划，不能从当前正在写的块反推洞口。
						TreeBase result = new() { Bottom = ground + 1 };
						Dictionary<ChunkCoord, (SurfaceInput Surface, (int Start, int Limit)[] Walls)> terrain = new();
						Dictionary<(int Offset, int Y), TileSnapshot> dungeonTiles = new();
						int span = wide ? 5 : 4;
						int center = trunkRight < trunkLeft ? -1 : 0;
						TileSnapshot soil = Read(0, ground + 1);
						bool supported = Solid(soil) && !Read(0, ground).HasTile && !Protected(soil) &&
							(soil.TileType is 0 or 1 or 2 or 40 || settings.StructureRules.IsOre(soil.TileType) ||
							settings.Remix && settings.NotTheBees && soil.TileType is 59 or 60);
						if (!supported) result.Bottom = 0;
						for (int col = -trunkLeft; supported && col <= trunkRight; col++)
						{
							int remaining = shape.HashRange(col, RootSalt, 1, 6);
							int row = ground + 1;
							while (remaining > 0 && row <= maxY)
							{
								if (result.Roots.Contains((col, row)) || Solid(Read(col, row))) remaining--;
								result.Roots.Add((col, row));
								row++;
							}
							int count = shape.HashRange(col, RootSalt + 1, 2, span + 1);
							for (int root = 0; root < count; root++) GrowRoot((col, row), root);
						}
						foreach ((_, int y) in result.Roots) result.Bottom = Math.Max(result.Bottom, y + 1);

						bool open = supported;
						int surface = input.Region.WorldLayers.Surface;
						for (int col = -trunkLeft; open && col <= trunkRight; col++)
						for (int y = ground + 1; open && y < Math.Min(ground + 20, surface - 2); y++)
						{
							TileSnapshot tile = Read(col, y);
							open = tile.WallType != 0 || Solid(tile) || result.Roots.Contains((col, y));
						}

						// 从j-6先推进再绘制。400..699是步数预算，检查洞腔使用转向后的树干范围。
						int budget = shape.HashRange(ground, TreeSalt + 2, 400, 700);
						int shift = 0;
						bool inDungeon = false, platform = false, roomAttempted = tree.Patch;
						for (int step = 1; open && step <= budget; step++)
						{
							int y = ground - PassageStep + step;
							if (y > maxY) break;
							TileSnapshot a = Read(shift - trunkLeft, y), b = Read(shift + trunkRight, y);
							if (y > ground && !a.HasTile && !b.HasTile && a.WallType == WallID.LivingWoodUnsafe && b.WallType == WallID.LivingWoodUnsafe) break;
							int margin = y > ground && !wide ? 2 : 1;
							for (int col = shift - trunkLeft - margin; !inDungeon && col <= shift + trunkRight + margin; col++)
								inDungeon = settings.StructureRules.IsDungeonWall(Read(col, y).WallType);
							result.Passage.Add((shift, platform));
							platform = false;
							if (step % PassageStep == 0)
							{
								int move = step == PassageStep ? 0 : shape.HashRange(y - ground, TreeSalt + 64, -1, 2);
								if (move == -1 && Read(shift - trunkLeft - 5, y).WallType == WallID.LivingWoodUnsafe) move = 1;
								else if (move == 1 && Read(shift + trunkRight + 5, y).WallType == WallID.LivingWoodUnsafe) move = -1;
								platform = move == 0;
								shift = Math.Clamp(shift + move, -PassageDrift, PassageDrift);
								if (!roomAttempted && !inDungeon && step >= CaveCheckStep)
								{
									roomAttempted = true;
									TryRoom(shift + center, y);
								}
							}
							if (!inDungeon && step < CaveCheckStep) continue;
							open = false;
							int end = y + (inDungeon ? 2 : 4);
							for (int col = shift - trunkLeft; !open && col <= shift + trunkRight; col++)
							for (int row = y + 1; !open && row <= end; row++)
								open = Solid(Read(col, row)) || result.Roots.Contains((col, row));
						}
						if (result.Passage.Count != 0) result.Bottom = Math.Max(result.Bottom, ground - PassageStep + result.Passage.Count + 1);
						if (result.Room is { } room) result.Bottom = Math.Max(result.Bottom, room.Y + 2);
						return result;

						static bool Solid(in TileSnapshot tile) => tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 &&
							tile.TileType != 48 && GenerationSolidity.SolidGenerationMaterial(tile.TileType);

						void GrowRoot((int Col, int Row) start, int root)
						{
							(int col, int row) = start;
							int side = Math.Sign(col - center), dx = side, dy = 1;
							long key = ((long)col << 32) | (uint)(root << 8);
							int length = shape.HashRange(key, RootSalt + 2, span * 7 / 2, span * 6);
							for (int step = 0; step < length && row < maxY; step++)
							{
								col += dx;
								if (Read(col, row).WallType != WallID.LivingWoodUnsafe) result.Roots.Add((col, row));
								row += dy;
								if (Read(col, row).WallType != WallID.LivingWoodUnsafe) result.Roots.Add((col, row));
								if (!Read(col, row + 1).HasTile && !result.Roots.Contains((col, row + 1))) (dx, dy) = (0, 1);
								if (shape.HashRange(key + step, RootSalt + 3, 0, 3) == 0)
									dx = side == 0 ? shape.HashRange(key + step, RootSalt + 4, -1, 2) : dx == 0 ? side : 0;
								if (shape.HashRange(key + step, RootSalt + 5, 0, 3) == 0) dy = 1 - dy;
							}
						}

						void TryRoom(int anchor, int y)
						{
							int near = anchor + roomSide;
							int far = near + roomSide * roomWidth;
							bool enclosed = y + 1 <= maxY;
							for (int col = Math.Min(near, far); enclosed && col < Math.Max(near, far); col++)
							for (int row = y - 20; enclosed && row < Math.Min(y + 10, surface); row++)
							{
								TileSnapshot tile = Read(col, row);
								int index = row - ground + PassageStep - 1;
								int margin = wide ? 1 : 2;
								bool lined = (uint)index < result.Passage.Count && col >= result.Passage[index].Offset - trunkLeft - margin &&
									col <= result.Passage[index].Offset + trunkRight + margin;
								enclosed = tile.HasTile || tile.WallType != 0 || lined || result.Roots.Contains((col, row));
							}
							if (enclosed) result.Room = (anchor, y);
						}

						TileSnapshot Read(int offset, int y)
						{
							// 只解码根和通道命中的洞穴来源。跨区也读相同的列，不能让足迹枚举物化邻区的整条Pass链。
							long global = checked(tree.X + offset);
							ChunkCoord key = geometry.GetChunkCoord(global, y);
							int local = ChunkGeometry.FloorMod(global, settings.Width);
							if (!terrain.TryGetValue(key, out (SurfaceInput Surface, (int Start, int Limit)[] Walls) block))
							{
								bool here = ChunkGeometry.FloorDiv(global, settings.Width) == input.Region.RegionIndex;
								RegionalTerrain source = here ? input.Region : profile.RegionAt(global);
								ChunkCoord slot = geometry.GetChunkCoord(local, y);
								block = (new SurfaceInput(source, slot, Array.Empty<TileSnapshot>()), DirtWallBackgroundsPass.ReadContinuous(source, slot));
								terrain.Add(key, block);
								if (here && dungeon.Changes.TryGetValue(slot, out (int Index, TileSnapshot Tile)[]? edits))
								{
									int startX = checked((int)(geometry.GetChunkStartX(key) - tree.X));
									int startY = geometry.GetChunkStartY(key);
									foreach ((int index, TileSnapshot tile) in edits)
									{
										int dx = startX + index / geometry.Height;
										if (Math.Abs(dx) <= TreeReach) dungeonTiles[(dx, startY + index % geometry.Height)] = tile;
									}
								}
							}
							if (!dungeonTiles.TryGetValue((offset, y), out TileSnapshot value))
							{
								block.Surface.Decode(ref value, (local, y, block.Surface.Flags[SurfaceCellIndex(local, y)]));
								if (block.Walls.Length != 0)
								{
									(int start, int limit) = block.Walls[geometry.GetLocalX(global)];
									if (y >= start && y < limit) value.WallType = WallID.DirtUnsafe;
								}
							}
							return value;
						}
					}

					int Bend(int rise) => (rise * shape.HashRange(ground, TreeSalt + 7, -5, 6)) / trunkHeight;

					(int End, int Rise, int Start) Branch(int index)
					{
						int side = (index + (shape.HashBool(ground, TreeSalt + 8) ? 1 : 0)) % 2 == 0 ? -1 : 1;
						int rise = trunkHeight * (4 + index) / 10;
						int start = x + Bend(rise);
						int span = shape.HashRange(ground, TreeSalt + 24 + index, 8, tree.Patch ? 16 : 24);
						return (start + side * span, rise, start);
					}

					void Leaves((int X, int Y) center, int radius)
					{
						for (int col = Math.Max(ownerLeft, center.X - radius); col < Math.Min(ownerRight, center.X + radius + 1); col++)
						for (int y = Math.Max(ownerTop, center.Y - radius); y < Math.Min(ownerBottom, center.Y + radius + 1); y++)
						{
							int dx = col - center.X, dy = y - center.Y;
							int rough = shape.HashRange(((long)(col - x) << 32) | (uint)y, TreeSalt + 72, -radius, radius + 1);
							if (dx * dx + 2 * dy * dy < radius * radius + rough) Stamp((col, y), TreeTile.Leaf);
						}
					}

					void DrawRoom((int X, int Y) anchor)
					{
						int far = anchor.X + roomSide * (roomWidth + 1);
						int near = anchor.X + roomSide * 2;
						int low = Math.Min(near, far), high = Math.Max(near, far), ceiling = anchor.Y - 5;
						for (int y = Math.Max(ceiling, ownerTop); y <= anchor.Y + 1 && y < ownerBottom; y++)
						for (int col = Math.Max(low, ownerLeft); col <= high && col < ownerRight; col++)
						{
							bool boundary = y == ceiling || y == anchor.Y + 1 || col == far || col == near && y < anchor.Y - 2;
							Stamp((col, y), boundary ? TreeTile.Wood : TreeTile.Air);
						}
						Stamp((near, anchor.Y - 2), TreeTile.DoorTop);
						Stamp((near, anchor.Y - 1), TreeTile.DoorMiddle);
						Stamp((near, anchor.Y), TreeTile.DoorBottom);
						int loom = far - roomSide * 4;
						for (int dx = 0; dx < 3; dx++)
						for (int dy = 0; dy < 3; dy++)
							Stamp((loom - 1 + dx, anchor.Y - 2 + dy), (TreeTile)((int)TreeTile.Loom + dx * 3 + dy));
						chestLeft = far - roomSide * 10;
						chestTop = anchor.Y - 1;
						// 箱身与底座留给同一所有者验证；接缝上只在房间内微移，避免半只箱子或孤立库存。
						if (geometry.GetLocalX(chestLeft) == geometry.Width - 1) chestLeft--;
						int localY = geometry.GetLocalY(chestTop);
						if (localY > geometry.Height - 3) chestTop -= localY - (geometry.Height - 3);
						if (chestLeft < ownerLeft || chestLeft + 1 >= ownerRight || chestTop < ownerTop || chestTop + 2 >= ownerBottom) return;
						bool supported = true;
						for (int dx = 0; dx < 2 && supported && footprint == null; dx++)
						{
							ref readonly TileSnapshot floor = ref input.Cell(chestLeft + dx, chestTop + 2);
							supported = !input.Cell(chestLeft + dx, chestTop).HasTile && !input.Cell(chestLeft + dx, chestTop + 1).HasTile &&
								!Protected(input.Cell(chestLeft + dx, chestTop)) && !Protected(input.Cell(chestLeft + dx, chestTop + 1)) &&
								!Protected(floor);
						}
						if (!supported) return;
						for (int dx = 0; dx < 2; dx++)
						{
							Stamp((chestLeft + dx, chestTop + 2), TreeTile.Wood);
							for (int dy = 0; dy < 2; dy++)
								Stamp((chestLeft + dx, chestTop + dy), (TreeTile)((int)TreeTile.Chest + dx * 2 + dy));
						}
						chestPlaced = footprint == null;
					}

					void Stamp((int X, int Y) point, TreeTile material)
					{
						if (point.X < ownerLeft || point.X >= ownerRight || point.Y < ownerTop || point.Y >= ownerBottom) return;
						if (footprint != null)
						{
							footprint(point.X, point.Y);
							return;
						}
						ref readonly TileSnapshot prior = ref input.Cell(point.X, point.Y);
						if (Protected(prior) || material == TreeTile.Leaf && prior.HasTile && prior.TileType != TileID.LeafBlock) return;
						ref TileSnapshot tile = ref input.Cell(point.X, point.Y, true);
						tile.HasTile = material != TreeTile.Air;
						tile.HalfBlock = false;
						tile.Slope = 0;
						if (material != TreeTile.Leaf)
						{
							tile.LiquidAmount = 0;
							// 地表只由通道入口的挖空操作铺墙，树干和两侧木柱保留原墙。
							if (material == TreeTile.Air || material != TreeTile.Root && point.Y > ground) tile.WallType = WallID.LivingWoodUnsafe;
						}
						if (material is TreeTile.Wood or TreeTile.Root) tile.TileType = TileID.LivingWood;
						else if (material == TreeTile.Leaf) tile.TileType = TileID.LeafBlock;
						else if (material == TreeTile.Platform)
						{
							tile.TileType = 19;
							tile.FrameY = 23 * 18;
						}
						else if (material >= TreeTile.Chest)
						{
							int part = material - TreeTile.Chest;
							int style = !settings.Remix ? 12 : settings.Crimson ? 14 : 7;
							tile.TileType = TileID.Containers;
							tile.FrameX = (short)(style * 36 + part / 2 * 18);
							tile.FrameY = (short)(part % 2 * 18);
						}
						else if (material >= TreeTile.Loom)
						{
							int part = material - TreeTile.Loom;
							tile.TileType = 304;
							tile.FrameX = (short)(part / 3 * 18);
							tile.FrameY = (short)(part % 3 * 18);
						}
						else if (material >= TreeTile.DoorTop)
						{
							tile.TileType = TileID.ClosedDoor;
							tile.FrameX = 0;
							tile.FrameY = (short)((7 * 3 + material - TreeTile.DoorTop) * 18);
						}
					}
				}
			}

			bool Protected(in TileSnapshot tile) => tile.LiquidAmount != 0 && tile.LiquidType is (ushort)LiquidID.Shimmer or (ushort)LiquidID.Lava ||
				settings.StructureRules.IsDungeonWall(tile.WallType) || tile.HasTile &&
				(tile.TileType is 41 or 43 or 44 or 189 or 196 or 460 or 481 or 482 or 483 || settings.StructureRules.IsFrameImportant(tile.TileType));

			static void RegisterTree(PassLayer input, (int X, int Y, int Top, int Bottom) site)
			{
				List<(StructureType Type, int X, int Y, Rectangle Bounds)> trees = input.PlacedStructures;
				int index = 0;
				while (index < trees.Count && trees[index].X < site.X) index++;
				if (index == trees.Count || trees[index].X != site.X)
				{
					Rectangle bounds = Rectangle.FromLTRB(site.X - TreeReach, site.Top, site.X + TreeReach + 1, site.Bottom);
					trees.Insert(index, (StructureType.LivingTree, site.X, site.Y, bounds));
				}
			}

			static bool BiomeAllows(long x, BiomeType biome, TerrainRegionSettings settings) =>
				(x <= settings.Width / 2 - 200 || x >= settings.Width / 2 + 200) &&
				(biome == BiomeType.Forest || settings.Remix && settings.NotTheBees && biome == BiomeType.Jungle);
		}

		static int TreePassSeed(int worldSeed)
		{
			uint hash = 2166136261;
			foreach (char character in "LivingTrees") hash = unchecked((hash ^ character) * 16777619);
			return worldSeed ^ unchecked((int)hash);
		}

		void ProjectTrees(PassLayer input)
		{
			int left = ctx.RegionStartX, top = ctx.ChunkStartY;
			ChunkRandomState seeds = new(TreePassSeed(region.Settings.Seed), 0);
			List<(StructureType Type, int X, int Y, Rectangle Bounds)> trees = input.PlacedStructures;
			int first = 0, last = trees.Count;
			while (first < last)
			{
				int middle = first + (last - first) / 2;
				if (trees[middle].X < left - TreeReach) first = middle + 1;
				else last = middle;
			}
			for (int i = first; i < trees.Count && trees[i].X < left + ctx.Geometry.Width + TreeReach; i++)
			{
				(StructureType type, int x, int y, Rectangle bounds) = trees[i];
				if (bounds.Bottom <= top || bounds.Top >= top + ctx.Geometry.Height) continue;
				long globalX = ctx.GlobalX(x - left);
				ChunkCoord owner = ctx.Geometry.GetChunkCoord(globalX, y);
				if (owner == ctx.Coord && !ctx.Chunk.StructureOrigins.Exists(origin => origin.Type == type && origin.OriginX == globalX))
				{
					int height = 2 * Math.Max(y - bounds.Top, bounds.Bottom - y);
					StructureOrigin origin = new(type, globalX, y, 2 * (TreeReach + 1), height, seeds.HashRange(globalX, TreeSalt, 0, int.MaxValue));
					ctx.Chunk.StructureOrigins.Add(origin);
				}
				else if (owner != ctx.Coord && !ctx.Chunk.StructureReferences.Exists(reference => reference.Type == type && reference.OriginX == globalX))
					ctx.Chunk.StructureReferences.Add(new StructureReference(type, owner.X, globalX));
			}
			if (input.ExistingChestData is { } chests && chests.StructureChests.TryGetValue(ctx.RegionOwner, out List<(int X, int Y, byte[][] Items)>? entries))
				foreach ((int x, int y, byte[][] items) in entries)
					input._settings.StructureRules.StoreChest(ctx.Chunk, (ctx.GlobalX(x - left), y), items);
		}
	}

	// 母本按类型判断，挖空后保留生命木类型的格子也能支撑树墙。
	internal sealed class WallCandidates(int width, int surface)
	{
		private const int Margin = 25;
		internal readonly ulong[]?[] Columns = new ulong[width][];
		internal readonly HashSet<ChunkCoord> Owners = new();

		internal void Observe((int X, int Y) site, ChunkGeometry geometry)
		{
			(int x, int y) = site;
			for (int col = x - 1; col <= x + 1; col++)
			{
				if (col < 1 || col >= width - 1 || y < Margin - 1 || y > surface) continue;
				ulong[]? words = Columns[col];
				if (words == null)
				{
					words = new ulong[(surface + 63) / 64];
					Columns[col] = words;
				}
				int radius = col == x ? 1 : 0;
				int end = Math.Min(surface - 1, y + radius);
				for (int row = Math.Max(Margin, y - radius); row <= end; row++)
				{
					words[row / 64] |= 1UL << (row & 63);
					Owners.Add(geometry.GetChunkCoord(col, row));
				}
			}
		}
	}

    private static bool NearbyChestExclusion(PassLayer layer, int x, int y)
    {
        bool blocked = false;
        for (int col = x - 20; col <= x + 20 && !blocked; col++)
            for (int row = y - 20; row <= y + 20; row++)
            {
                ref TileSnapshot tile = ref layer.Cell(col, row);
                if (!tile.HasTile || tile.TileType is not (53 or 147 or 59)) continue;
                blocked = true;
                break;
            }
        return blocked;
    }

    private static bool TreeSiteClear(PassLayer layer, int x, int y)
    {
        const int radius = 50;
        bool clear = true;
        for (int col = x - radius; col < x + radius && clear; col++)
        for (int row = y - radius; row < y + radius && clear;)
        {
            ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(col, row, y + radius - row);
            foreach (ref readonly TileSnapshot tile in column)
            {
                if (!tile.HasTile || tile.TileType is not (41 or 43 or 44 or 189 or 196 or 460 or 481 or 482 or 483)) continue;
                clear = false;
                break;
            }
            row += column.Length;
        }
        return clear;
    }

    private static bool GrowLivingTree(PassLayer layer, int i, int j, bool patch = false)
    {
        int num = 0;
        if (!layer.TreeSolid(i, j + 1))
        {
            return false;
        }
        if (layer.Cell(i, j).HasTile)
        {
            return false;
        }
        TileSnapshot baseTile = layer.Cell(i, j + 1);
        if (baseTile.TileType != 0 && baseTile.TileType != 2 && baseTile.TileType != 1 && baseTile.TileType != 40 && !layer._settings.StructureRules.IsOre(baseTile.TileType) && (!layer._settings.Remix || !layer._settings.NotTheBees || (baseTile.TileType != 60 && baseTile.TileType != 59)))
        {
            return false;
        }
        if (j < 150)
        {
            return false;
        }
        int[] array = new int[1000];
        int[] array2 = new int[1000];
        int[] array3 = new int[1000];
        int[] array4 = new int[1000];
        int num2 = 0;
        int[] array5 = new int[2000];
        int[] array6 = new int[2000];
        bool[] array7 = new bool[2000];
        int num3 = i - layer._random.Next(2, 3);
        int num4 = i + layer._random.Next(2, 3);
        if (layer._random.Next(5) == 0)
        {
            if (layer._random.Next(2) == 0)
            {
                num3--;
            }
            else
            {
                num4++;
            }
        }
        int num5 = num4 - num3;
        bool flag = num5 >= 4;
        int num6 = i - 50;
        int num7 = i + 50;
        if (patch)
        {
            num6 = i - 20;
            num7 = i + 20;
            num3 = i - layer._random.Next(1, 3);
            num4 = i + layer._random.Next(1, 3);
            flag = num5 >= 4;
        }
        for (int k = num6; k <= num7; k++)
        {
            for (int l = 5; l < j - 5; l++)
            {
                TileSnapshot tile = layer.Cell(k, l);
                if (tile.HasTile)
                {
                    if (!patch)
                    {
                        return false;
                    }
                    int type = tile.TileType;
                    if (type != 2 && type != 0 && type != 1 && type != 191 && type != 192)
                    {
                        return false;
                    }
                }
            }
        }
        int num8 = num3;
        int num9 = num4;
        int minl = num3;
        int minr = num4;
        bool flag2 = true;
        int num10 = layer._random.Next(-8, -4);
        int num11 = layer._random.Next(2);
        int num12 = j;
        int num13 = layer._random.Next(5, 15);
        layer._structureBounds = new Rectangle(i, j, 1, 1);
        layer._treePassageOpen = true;
        while (flag2)
        {
            num10++;
            if (num10 > num13)
            {
                num13 = layer._random.Next(5, 15);
                num10 = 0;
                array2[num] = num12 + layer._random.Next(5);
                if (layer._random.Next(5) == 0)
                {
                    num11 = ((num11 == 0) ? 1 : 0);
                }
                if (num11 == 0)
                {
                    array3[num] = -1;
                    array[num] = num3;
                    array4[num] = num4 - num3;
                    if (layer._random.Next(2) == 0)
                    {
                        num3++;
                    }
                    num8++;
                    num11 = 1;
                }
                else
                {
                    array3[num] = 1;
                    array[num] = num4;
                    array4[num] = num4 - num3;
                    if (layer._random.Next(2) == 0)
                    {
                        num4--;
                    }
                    num9--;
                    num11 = 0;
                }
                if (num8 == num9)
                {
                    flag2 = false;
                }
                num++;
            }
            for (int m = num3; m <= num4; m++)
            {
                layer.StructureTile(m, num12).TileType = 191;
                layer.StructureTile(m, num12).HasTile = true;
                layer.StructureTile(m, num12).HalfBlock = false;
            }
            num12--;
        }
        for (int n = 0; n < num - 1; n++)
        {
            int num14 = array[n] + array3[n];
            int num15 = array2[n];
            int num16 = (int)((double)array4[n] * (1.0 + (double)layer._random.Next(20, 30) * 0.1));
            layer.StructureTile(num14, num15 + 1).TileType = 191;
            layer.StructureTile(num14, num15 + 1).HasTile = true;
            layer.StructureTile(num14, num15 + 1).HalfBlock = false;
            int num17 = layer._random.Next(3, 5);
            while (num16 > 0)
            {
                num16--;
                layer.StructureTile(num14, num15).TileType = 191;
                layer.StructureTile(num14, num15).HasTile = true;
                layer.StructureTile(num14, num15).HalfBlock = false;
                if (layer._random.Next(10) == 0)
                {
                    num15 = ((layer._random.Next(2) != 0) ? (num15 + 1) : (num15 - 1));
                }
                else
                {
                    num14 += array3[n];
                }
                if (num17 > 0)
                {
                    num17--;
                }
                else if (layer._random.Next(2) == 0)
                {
                    num17 = layer._random.Next(2, 5);
                    if (layer._random.Next(2) == 0)
                    {
                        layer.StructureTile(num14, num15).TileType = 191;
                        layer.StructureTile(num14, num15).HasTile = true;
                        layer.StructureTile(num14, num15).HalfBlock = false;
                        layer.StructureTile(num14, num15 - 1).TileType = 191;
                        layer.StructureTile(num14, num15 - 1).HasTile = true;
                        layer.StructureTile(num14, num15 - 1).HalfBlock = false;
                        array5[num2] = num14;
                        array6[num2] = num15;
                        num2++;
                    }
                    else
                    {
                        layer.StructureTile(num14, num15).TileType = 191;
                        layer.StructureTile(num14, num15).HasTile = true;
                        layer.StructureTile(num14, num15).HalfBlock = false;
                        layer.StructureTile(num14, num15 + 1).TileType = 191;
                        layer.StructureTile(num14, num15 + 1).HasTile = true;
                        layer.StructureTile(num14, num15 + 1).HalfBlock = false;
                        array5[num2] = num14;
                        array6[num2] = num15;
                        num2++;
                    }
                }
                if (num16 == 0)
                {
                    array5[num2] = num14;
                    array6[num2] = num15;
                    num2++;
                }
            }
        }
        int num18 = (num3 + num4) / 2;
        int num19 = num12;
        int num20 = layer._random.Next(num5 * 3, num5 * 5);
        int num21 = 0;
        int num22 = 0;
        while (num20 > 0)
        {
            layer.StructureTile(num18, num19).TileType = 191;
            layer.StructureTile(num18, num19).HasTile = true;
            layer.StructureTile(num18, num19).HalfBlock = false;
            if (num21 > 0)
            {
                num21--;
            }
            if (num22 > 0)
            {
                num22--;
            }
            for (int num23 = -1; num23 < 2; num23++)
            {
                if (num23 == 0 || ((num23 >= 0 || num21 != 0) && (num23 <= 0 || num22 != 0)) || layer._random.Next(2) != 0)
                {
                    continue;
                }
                int num24 = num18;
                int num25 = num19;
                int num26 = layer._random.Next(num5, num5 * 3);
                if (num23 < 0)
                {
                    num21 = layer._random.Next(3, 5);
                }
                if (num23 > 0)
                {
                    num22 = layer._random.Next(3, 5);
                }
                int num27 = 0;
                while (num26 > 0)
                {
                    num26--;
                    num24 += num23;
                    layer.StructureTile(num24, num25).TileType = 191;
                    layer.StructureTile(num24, num25).HasTile = true;
                    layer.StructureTile(num24, num25).HalfBlock = false;
                    if (num26 == 0)
                    {
                        array5[num2] = num24;
                        array6[num2] = num25;
                        array7[num2] = true;
                        num2++;
                    }
                    if (layer._random.Next(5) == 0)
                    {
                        num25 = ((layer._random.Next(2) != 0) ? (num25 + 1) : (num25 - 1));
                        layer.StructureTile(num24, num25).TileType = 191;
                        layer.StructureTile(num24, num25).HasTile = true;
                        layer.StructureTile(num24, num25).HalfBlock = false;
                    }
                    if (num27 > 0)
                    {
                        num27--;
                    }
                    else if (layer._random.Next(3) == 0)
                    {
                        num27 = layer._random.Next(2, 4);
                        int num28 = num24;
                        int num29 = num25;
                        num29 = ((layer._random.Next(2) != 0) ? (num29 + 1) : (num29 - 1));
                        layer.StructureTile(num28, num29).TileType = 191;
                        layer.StructureTile(num28, num29).HasTile = true;
                        layer.StructureTile(num28, num29).HalfBlock = false;
                        array5[num2] = num28;
                        array6[num2] = num29;
                        array7[num2] = true;
                        num2++;
                        array5[num2] = num28 + layer._random.Next(-5, 6);
                        array6[num2] = num29 + layer._random.Next(-5, 6);
                        array7[num2] = true;
                        num2++;
                    }
                }
            }
            array5[num2] = num18;
            array6[num2] = num19;
            num2++;
            if (layer._random.Next(4) == 0)
            {
                num18 = ((layer._random.Next(2) != 0) ? (num18 + 1) : (num18 - 1));
                layer.StructureTile(num18, num19).TileType = 191;
                layer.StructureTile(num18, num19).HasTile = true;
                layer.StructureTile(num18, num19).HalfBlock = false;
            }
            num19--;
            num20--;
        }
        for (int num30 = minl; num30 <= minr; num30++)
        {
            int num31 = layer._random.Next(1, 6);
            int num32 = j + 1;
            while (num31 > 0)
            {
                if (layer.TreeSolid(num30, num32))
                {
                    num31--;
                }
                layer.StructureTile(num30, num32).TileType = 191;
                layer.StructureTile(num30, num32).HasTile = true;
                layer.StructureTile(num30, num32).HalfBlock = false;
                num32++;
            }
            int num33 = num32;
            int num34 = layer._random.Next(2, num5 + 1);
            for (int num35 = 0; num35 < num34; num35++)
            {
                num32 = num33;
                int num36 = (minl + minr) / 2;
                int num37 = 0;
                int num38 = 1;
                num37 = ((num30 >= num36) ? 1 : (-1));
                if (num30 == num36 || (num5 > 6 && (num30 == num36 - 1 || num30 == num36 + 1)))
                {
                    num37 = 0;
                }
                int num39 = num37;
                int num40 = num30;
                num31 = layer._random.Next((int)((double)num5 * 3.5), num5 * 6);
                while (num31 > 0)
                {
                    num31--;
                    num40 += num37;
                    if (layer.Cell(num40, num32).WallType != 244)
                    {
                        layer.StructureTile(num40, num32).TileType = 191;
                        layer.StructureTile(num40, num32).HasTile = true;
                        layer.StructureTile(num40, num32).HalfBlock = false;
                    }
                    num32 += num38;
                    if (layer.Cell(num40, num32).WallType != 244)
                    {
                        layer.StructureTile(num40, num32).TileType = 191;
                        layer.StructureTile(num40, num32).HasTile = true;
                        layer.StructureTile(num40, num32).HalfBlock = false;
                    }
                    if (!layer.Cell(num40, num32 + 1).HasTile)
                    {
                        num37 = 0;
                        num38 = 1;
                    }
                    if (layer._random.Next(3) == 0)
                    {
                        num37 = ((num39 >= 0) ? ((num39 <= 0) ? layer._random.Next(-1, 2) : ((num37 == 0) ? 1 : 0)) : ((num37 == 0) ? (-1) : 0));
                    }
                    if (layer._random.Next(3) == 0)
                    {
                        num38 = ((num38 == 0) ? 1 : 0);
                    }
                }
            }
        }
        if (layer._settings.Remix)
        {
            num2 = 0;
        }
        for (int num41 = 0; num41 < num2; num41++)
        {
            int num42 = layer._random.Next(5, 8);
            num42 = (int)((double)num42 * (1.0 + (double)num5 * 0.05));
            if (array7[num41])
            {
                num42 = layer._random.Next(6, 12) + num5;
            }
            int num43 = array5[num41] - num42 * 2;
            int num44 = array5[num41] + num42 * 2;
            int num45 = array6[num41] - num42 * 2;
            int num46 = array6[num41] + num42 * 2;
            double num47 = 2.0 - (double)layer._random.Next(5) * 0.1;
            for (int num48 = num43; num48 <= num44; num48++)
            {
                for (int num49 = num45; num49 <= num46; num49++)
                {
                    if (layer.Cell(num48, num49).TileType == 191)
                    {
                        continue;
                    }
                    if (array7[num41])
                    {
                        double dx = array5[num41] - num48, dy = array6[num41] - num49;
                        if (dx * dx + dy * dy < num42 * 0.9 * (num42 * 0.9))
                        {
                            layer.StructureTile(num48, num49).TileType = 192;
                            layer.StructureTile(num48, num49).HasTile = true;
                            layer.StructureTile(num48, num49).HalfBlock = false;
                        }
                    }
                    else if ((double)Math.Abs(array5[num41] - num48) + (double)Math.Abs(array6[num41] - num49) * num47 < (double)num42)
                    {
                        layer.StructureTile(num48, num49).TileType = 192;
                        layer.StructureTile(num48, num49).HasTile = true;
                        layer.StructureTile(num48, num49).HalfBlock = false;
                    }
                }
                if (layer._random.Next(30) == 0)
                {
                    int num50 = num45;
                    if (!layer.Cell(num48, num50).HasTile)
                    {
                        for (; !layer.Cell(num48, num50 + 1).HasTile && num50 < num46; num50++)
                        {
                        }
                        if (layer.Cell(num48, num50 + 1).TileType == 192)
                        {
                            layer.PlaceStructureObject(num48, num50, 187, layer._random.Next(50, 52));
                        }
                    }
                }
                if (array7[num41] || layer._random.Next(15) != 0)
                {
                    continue;
                }
                int num51 = num46;
                int num52 = num51 + 100;
                if (layer.Cell(num48, num51).HasTile)
                {
                    continue;
                }
                for (; !layer.Cell(num48, num51 + 1).HasTile && num51 < num52; num51++)
                {
                }
                if (layer.Cell(num48, num51 + 1).TileType == 192)
                {
                    continue;
                }
                if (layer._random.Next(2) == 0)
                {
                    layer.PlaceStructureObject(num48, num51, 187, layer._random.Next(47, 50));
                    continue;
                }
                int num53 = layer._random.Next(2);
                int x = 72;
                if (num53 == 1)
                {
                    x = layer._random.Next(59, 62);
                }
                layer.PlaceStructurePile(num48, num51, x, num53, 185);
            }
        }
        if (flag)
        {
            bool flag3 = false;
            for (int num54 = j; num54 < j + 20 && !((double)num54 >= layer._region._worldSurface - 2.0); num54++)
            {
                for (int num55 = minl; num55 <= minr; num55++)
                {
                    if (layer.Cell(num55, num54).WallType == 0 && !layer.TreeSolid(num55, num54))
                    {
                        flag3 = true;
                    }
                }
            }
            if (!flag3)
            {
                GrowLivingTree_MakePassage(layer, j, num5, ref minl, ref minr, patch);
            }
        }
        layer.PlacedStructures.Add((StructureType.LivingTree, i, j, layer._structureBounds));
        layer._treePassageOpen = false;
        return true;
    }

    private static bool GrowLivingTree_HorizontalTunnel(PassLayer layer, int i, int j)
    {
        int num = i;
        int num2 = i;
        int num3 = 80;
        bool flag = false;
        int num4 = 1;
        if (layer._random.Next(2) == 0)
        {
            num4 *= -1;
        }
        for (int k = 0; k < 2; k++)
        {
            flag = false;
            if (num == i && num4 > 0)
            {
                for (int l = i + 5; l < i + num3; l++)
                {
                    if (l < 10 || l >= layer._settings.Width - 10 || j < 10 || j >= layer._settings.Height - 10)
                    {
                        return false;
                    }
                    if ((double)j < layer._region._worldSurface)
                    {
                        for (int m = j - 7; m <= j + 7 && layer.Cell(l, m).WallType != 0; m++)
                        {
                        }
                    }
                    if (layer.Cell(l, j).TileType == 48)
                    {
                        flag = true;
                        break;
                    }
                    if (layer.Cell(l, j).TileType == 191)
                    {
                        for (int n = j - 2; n <= j; n++)
                        {
                            if (layer.Cell(l + 2, n).WallType != 244)
                            {
                                flag = true;
                            }
                        }
                        if (!flag)
                        {
                            k = 2;
                            num2 = l + 2;
                        }
                        break;
                    }
                    if (layer.Cell(l, j).HasTile)
                    {
                        continue;
                    }
                    bool flag2 = true;
                    for (int num5 = j - 2; num5 <= j; num5++)
                    {
                        if ((double)j < layer._region._worldSurface + 3.0 && (layer.Cell(l + 1, num5).WallType == 0 || layer.Cell(l + 2, num5).WallType == 0 || layer.Cell(l + 3, num5).WallType == 0))
                        {
                            return false;
                        }
                        if (layer.Cell(l, num5).HasTile || layer.Cell(l + 1, num5).HasTile || layer.Cell(l + 2, num5).HasTile)
                        {
                            flag2 = false;
                        }
                    }
                    if (flag2)
                    {
                        k = 2;
                        num2 = l;
                        break;
                    }
                }
            }
            flag = false;
            if (num2 == i && num4 < 0)
            {
                for (int num6 = i - 5; num6 > i - num3; num6--)
                {
                    if (num6 < 10 || num6 >= layer._settings.Width - 10 || j < 10 || j >= layer._settings.Height - 10)
                    {
                        return false;
                    }
                    if ((double)j < layer._region._worldSurface)
                    {
                        for (int num7 = j - 7; num7 <= j + 7 && layer.Cell(num6, num7).WallType != 0; num7++)
                        {
                        }
                    }
                    if (layer.Cell(num6, j).TileType == 48)
                    {
                        flag = true;
                        break;
                    }
                    if (layer.Cell(num6, j).TileType == 191)
                    {
                        for (int num8 = j - 2; num8 <= j; num8++)
                        {
                            if (layer.Cell(num6 - 3, num8).WallType != 244)
                            {
                                flag = true;
                            }
                        }
                        if (!flag)
                        {
                            k = 2;
                            num = num6 - 2;
                        }
                        break;
                    }
                    if (!layer.Cell(num6, j).HasTile)
                    {
                        bool flag3 = true;
                        for (int num9 = j - 2; num9 <= j; num9++)
                        {
                            if ((double)j < layer._region._worldSurface + 3.0 && (layer.Cell(num6 - 1, num9).WallType == 0 || layer.Cell(num6 - 2, num9).WallType == 0 || layer.Cell(num6 - 3, num9).WallType == 0))
                            {
                                return false;
                            }
                            if (layer.Cell(num6, num9).HasTile || layer.Cell(num6 - 1, num9).HasTile || layer.Cell(num6 - 2, num9).HasTile)
                            {
                                flag3 = false;
                            }
                        }
                        if (flag3)
                        {
                            k = 2;
                            num = num6;
                            break;
                        }
                    }
                }
            }
            num4 *= -1;
        }
        if (num == num2)
        {
            return false;
        }
        bool flag4 = false;
        bool flag5 = false;
        for (int num10 = j - 5; num10 <= j + 1; num10++)
        {
            for (int num11 = num; num11 <= num2; num11++)
            {
                int num12 = 2;
                if (Math.Abs(num11 - num2) > 3 && Math.Abs(num11 - num) > 3)
                {
                    num12 = 4;
                }
                TileSnapshot tile = layer.Cell(num11, num10);
                if (tile.WallType != 244 && tile.TileType != 19 && tile.TileType != 15 && tile.TileType != 304 && tile.TileType != 21 && tile.TileType != 10)
                {
                    if (!layer._settings.StructureRules.IsDungeonWall(tile.WallType) && (!tile.HasTile || (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(num11, num10 - 1).WallType) && !layer._settings.StructureRules.IsDungeonWall(layer.Cell(num11, num10 + 1).WallType))))
                    {
                        layer.StructureTile(num11, num10).HasTile = true;
                        layer.StructureTile(num11, num10).TileType = 191;
                        layer.StructureTile(num11, num10).HalfBlock = false;
                    }
                    if (layer.Cell(num11, num10 - 1).TileType == 40)
                    {
                        layer.StructureTile(num11, num10 - 1).TileType = 0;
                    }
                    if (layer.Cell(num11, num10 + 1).TileType == 40)
                    {
                        layer.StructureTile(num11, num10 + 1).TileType = 0;
                    }
                }
                if (num10 >= j - num12 && num10 <= j && layer.Cell(num11, num10).TileType != 19 && layer.Cell(num11, num10).TileType != 15 && layer.Cell(num11, num10).TileType != 304 && layer.Cell(num11, num10).TileType != 21 && layer.Cell(num11, num10).TileType != 10 && layer.Cell(num11, num10 - 1).TileType != 15 && layer.Cell(num11, num10 - 1).TileType != 304 && layer.Cell(num11, num10 - 1).TileType != 21 && layer.Cell(num11, num10 - 1).TileType != 10 && layer.Cell(num11, num10 + 1).TileType != 10)
                {
                    if (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(num11, num10).WallType))
                    {
                        layer.StructureTile(num11, num10).WallType = 244;
                    }
                    ref TileSnapshot drained = ref layer.StructureTile(num11, num10);
                    drained.LiquidAmount = 0;
                    layer.StructureTile(num11, num10).HasTile = false;
                }
                if (num10 != j)
                {
                    continue;
                }
                int style = 7;
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(num11, num10).WallType) || layer._settings.StructureRules.IsDungeonWall(layer.Cell(num11, num10 - 1).WallType) || layer._settings.StructureRules.IsDungeonWall(layer.Cell(num11, num10 - 2).WallType))
                {
                    style = 13;
                }
                if (num11 <= num + 4 && !flag4)
                {
                    if (layer.Cell(num11 - 1, num10).TileType == 10 || layer.Cell(num11 + 1, num10).TileType == 10)
                    {
                        flag4 = true;
                    }
                    else if (layer._random.Next(3) == 0)
                    {
                        layer.PlaceStructureObject(num11, num10, 10, style);
                        if (layer.Cell(num11, num10).TileType == 10)
                        {
                            flag4 = true;
                        }
                    }
                }
                if (num11 < num2 - 4 || flag5)
                {
                    continue;
                }
                if (layer.Cell(num11 - 1, num10).TileType == 10 || layer.Cell(num11 + 1, num10).TileType == 10)
                {
                    flag5 = true;
                }
                else if (layer._random.Next(3) == 0)
                {
                    layer.PlaceStructureObject(num11, num10, 10, style);
                    if (layer.Cell(num11, num10).TileType == 10)
                    {
                        flag5 = true;
                    }
                }
            }
        }
        return true;
    }

    private static void GrowLivingTree_MakePassage(PassLayer layer, int j, int W, ref int minl, ref int minr, bool noSecretRoom = false)
    {
        bool flag = noSecretRoom;
        int num = minl;
        int num2 = minr;
        bool flag2 = false;
        _ = (minl + minr) / 2;
        int num3 = 5;
        int num4 = j - 6;
        int num5 = 50;
        int num6 = layer._random.Next(400, 700);
        int num7 = 0;
        bool flag3 = true;
        int num8 = layer._random.Next(5, 16);
        while (num6 > 0)
        {
            num4++;
            num6--;
            num5--;
            int num9 = (minl + minr) / 2;
            if (!layer.Cell(minl, num4).HasTile && layer.Cell(minl, num4).WallType == 244 && !layer.Cell(minr, num4).HasTile && layer.Cell(minr, num4).WallType == 244)
            {
                num6 = 0;
                break;
            }
            int num10 = 1;
            if (num4 > j && W <= 4)
            {
                num10++;
            }
            for (int i = minl - num10; i <= minr + num10; i++)
            {
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(i, num4).WallType))
                {
                    flag = true;
                    flag2 = true;
                }
                if (i > num9 - 2 && i <= num9 + 1)
                {
                    if (num4 > j - 4)
                    {
                        if (layer.Cell(i, num4).TileType != 19 && layer.Cell(i, num4).TileType != 15 && layer.Cell(i, num4).TileType != 304 && layer.Cell(i, num4).TileType != 21 && layer.Cell(i, num4).TileType != 10 && layer.Cell(i, num4 - 1).TileType != 15 && layer.Cell(i, num4 - 1).TileType != 304 && layer.Cell(i, num4 - 1).TileType != 21 && layer.Cell(i, num4 - 1).TileType != 10 && layer.Cell(i, num4 + 1).TileType != 10)
                        {
                            layer.StructureTile(i, num4).HasTile = false;
                        }
                        if (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(i, num4).WallType))
                        {
                            layer.StructureTile(i, num4).WallType = 244;
                        }
                        if (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(i - 1, num4).WallType) && (layer.Cell(i - 1, num4).WallType > 0 || (double)num4 >= layer._region._worldSurface))
                        {
                            layer.StructureTile(i - 1, num4).WallType = 244;
                        }
                        if (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(i + 1, num4).WallType) && (layer.Cell(i + 1, num4).WallType > 0 || (double)num4 >= layer._region._worldSurface))
                        {
                            layer.StructureTile(i + 1, num4).WallType = 244;
                        }
                        if (num4 == j && i > num9 - 2 && i <= num9 + 1)
                        {
                            layer.StructureTile(i, num4 + 1).HasTile = false;
                            layer.PlaceStructureObject(i, num4 + 1, 19, 23);
                        }
                    }
                }
                else
                {
                    if (layer.Cell(i, num4).TileType != 15 && layer.Cell(i, num4).TileType != 304 && layer.Cell(i, num4).TileType != 21 && layer.Cell(i, num4).TileType != 10 && layer.Cell(i - 1, num4).TileType != 10 && layer.Cell(i + 1, num4).TileType != 10)
                    {
                        if (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(i, num4).WallType))
                        {
                            layer.StructureTile(i, num4).TileType = 191;
                            layer.StructureTile(i, num4).HasTile = true;
                            layer.StructureTile(i, num4).HalfBlock = false;
                        }
                        if (layer.Cell(i - 1, num4).TileType == 40)
                        {
                            layer.StructureTile(i - 1, num4).TileType = 0;
                        }
                        if (layer.Cell(i + 1, num4).TileType == 40)
                        {
                            layer.StructureTile(i + 1, num4).TileType = 0;
                        }
                    }
                    if (num4 <= j && num4 > j - 4 && i > minl - num10 && i <= minr + num10 - 1)
                    {
                        layer.StructureTile(i, num4).WallType = 244;
                    }
                }
            }
            num7++;
            if (num7 >= 6)
            {
                num7 = 0;
                int num11 = layer._random.Next(3);
                if (num11 == 0)
                {
                    num11 = -1;
                }
                if (flag3)
                {
                    num11 = 2;
                }
                if (num11 == -1 && layer.Cell(minl - num3, num4).WallType == 244)
                {
                    num11 = 1;
                }
                else if (num11 == 1 && layer.Cell(minr + num3, num4).WallType == 244)
                {
                    num11 = -1;
                }
                if (num11 == 2)
                {
                    flag3 = false;
                    int style = 23;
                    if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(minl, num4 + 1).WallType) || layer._settings.StructureRules.IsDungeonWall(layer.Cell(minl + 1, num4 + 1).WallType) || layer._settings.StructureRules.IsDungeonWall(layer.Cell(minl + 2, num4 + 1).WallType))
                    {
                        style = 12;
                    }
                    for (int k = minl; k <= minr; k++)
                    {
                        if (k > num9 - 2 && k <= num9 + 1)
                        {
                            layer.StructureTile(k, num4 + 1).HasTile = false;
                            layer.PlaceStructureObject(k, num4 + 1, 19, style);
                        }
                    }
                }
                else
                {
                    minl += num11;
                    minr += num11;
                }
                if (noSecretRoom)
                {
                    num8--;
                    if (num8 <= 0)
                    {
                        num8 = ((!GrowLivingTree_HorizontalTunnel(layer, num9, num4)) ? layer._random.Next(2, 11) : layer._random.Next(5, 21));
                    }
                }
                if (num5 <= 0 && !flag)
                {
                    flag = true;
                    GrowLivingTreePassageRoom(layer, minl, minr, num4);
                }
            }
            if (flag2)
            {
                bool flag4 = true;
                for (int l = minl; l <= minr; l++)
                {
                    for (int m = num4 + 1; m <= num4 + 2; m++)
                    {
                        if (layer.TreeSolid(l, m))
                        {
                            flag4 = false;
                        }
                    }
                }
                if (flag4)
                {
                    num6 = 0;
                }
            }
            else
            {
                if (num5 > 0)
                {
                    continue;
                }
                bool flag5 = true;
                for (int n = minl; n <= minr; n++)
                {
                    for (int num12 = num4 + 1; num12 <= num4 + 4; num12++)
                    {
                        if (layer.TreeSolid(n, num12))
                        {
                            flag5 = false;
                        }
                    }
                }
                if (flag5)
                {
                    num6 = 0;
                }
            }
        }
        minl = num;
        minr = num2;
        _ = (minl + minr) / 2;
        for (int num13 = minl; num13 <= minr; num13++)
        {
            for (int num14 = j - 3; num14 <= j; num14++)
            {
                layer.StructureTile(num13, num14).HasTile = false;
                bool flag6 = true;
                for (int num15 = num13 - 1; num15 <= num13 + 1; num15++)
                {
                    for (int num16 = num14 - 1; num16 <= num14 + 1; num16++)
                    {
                        TileSnapshot tile = layer.Cell(num15, num16);
                        if (!tile.HasTile && tile.WallType == 0)
                        {
                            flag6 = false;
                        }
                    }
                }
                if (flag6 && !layer._settings.StructureRules.IsDungeonWall(layer.Cell(num13, num14).WallType))
                {
                    layer.StructureTile(num13, num14).WallType = 244;
                }
            }
        }
    }

    private static void GrowLivingTreePassageRoom(PassLayer layer, int minl, int minr, int Y)
    {
        int num = layer._random.Next(2);
        if (num == 0)
        {
            num = -1;
        }
        int num2 = Y - 2;
        int num3 = (minl + minr) / 2;
        if (num < 0)
        {
            num3--;
        }
        if (num > 0)
        {
            num3++;
        }
        int num4 = layer._random.Next(15, 30);
        int num5 = num3 + num4;
        if (num < 0)
        {
            num5 = num3;
            num3 -= num4;
        }
        for (int i = num3; i < num5; i++)
        {
            for (int j = Y - 20; j < Y + 10; j++)
            {
                TileSnapshot tile = layer.Cell(i, j);
                if (tile.WallType == 0)
                {
                    if (!tile.HasTile && (double)j < layer._region._worldSurface)
                    {
                        return;
                    }
                }
            }
        }
        layer.LivingRoomMinX = num3;
        layer.LivingRoomMaxX = num5;
        if (num < 0)
        {
            layer.LivingRoomMinX -= 40;
        }
        else
        {
            layer.LivingRoomMaxX += 40;
        }
        for (int k = num3; k <= num5; k++)
        {
            for (int l = num2 - 2; l <= Y + 2; l++)
            {
                if (layer.Cell(k - 1, l).TileType == 40)
                {
                    layer.StructureTile(k - 1, l).TileType = 0;
                }
                if (layer.Cell(k + 1, l).TileType == 40)
                {
                    layer.StructureTile(k + 1, l).TileType = 0;
                }
                if (layer.Cell(k, l - 1).TileType == 40)
                {
                    layer.StructureTile(k, l - 1).TileType = 0;
                }
                if (layer.Cell(k, l + 1).TileType == 40)
                {
                    layer.StructureTile(k, l + 1).TileType = 0;
                }
                TileSnapshot tile = layer.Cell(k, l);
                if (tile.WallType != 244)
                {
                    if (tile.TileType != 19)
                    {
                        layer.StructureTile(k, l).HasTile = true;
                        layer.StructureTile(k, l).TileType = 191;
                        layer.StructureTile(k, l).HalfBlock = false;
                    }
                }
                if (l >= num2 && l <= Y)
                {
                    ref TileSnapshot drained = ref layer.StructureTile(k, l);
                    drained.LiquidAmount = 0;
                    layer.StructureTile(k, l).WallType = 244;
                    layer.StructureTile(k, l).HasTile = false;
                }
            }
        }
        int i2 = (minl + minr) / 2 + 3 * num;
        layer.PlaceStructureObject(i2, Y, 10, 7);
        int num6 = layer._random.Next(5, 9);
        int num7 = layer._random.Next(4, 6);
        if (num < 0)
        {
            num5 = num3 + num6;
            num3 -= num6;
        }
        else
        {
            num3 = num5 - num6;
            num5 += num6;
        }
        num2 = Y - num7;
        for (int m = num3 - 2; m <= num5 + 2; m++)
        {
            for (int n = num2 - 2; n <= Y + 2; n++)
            {
                if (layer.Cell(m - 1, n).TileType == 40)
                {
                    layer.StructureTile(m - 1, n).TileType = 40;
                }
                if (layer.Cell(m + 1, n).TileType == 40)
                {
                    layer.StructureTile(m + 1, n).TileType = 40;
                }
                if (layer.Cell(m, n - 1).TileType == 40)
                {
                    layer.StructureTile(m, n - 1).TileType = 40;
                }
                if (layer.Cell(m, n + 1).TileType == 40)
                {
                    layer.StructureTile(m, n + 1).TileType = 40;
                }
                TileSnapshot tile = layer.Cell(m, n);
                if (tile.WallType != 244)
                {
                    if (tile.TileType != 19)
                    {
                        layer.StructureTile(m, n).HasTile = true;
                        layer.StructureTile(m, n).TileType = 191;
                        layer.StructureTile(m, n).HalfBlock = false;
                    }
                }
                if (n >= num2 && n <= Y && m >= num3 && m <= num5)
                {
                    ref TileSnapshot drained = ref layer.StructureTile(m, n);
                    drained.LiquidAmount = 0;
                    layer.StructureTile(m, n).WallType = 244;
                    layer.StructureTile(m, n).HasTile = false;
                }
            }
        }
        i2 = num3 - 2;
        if (num < 0)
        {
            i2 = num5 + 2;
        }
        layer.PlaceStructureObject(i2, Y, 10, 7);
        int num8 = num5;
        if (num < 0)
        {
            num8 = num3;
        }
        int num9 = 2;
        if (layer._random.Next(num9) == 0)
        {
            num9 += 2;
            layer.PlaceStructureObject(num8, Y, 15, 5);
            if (num < 0)
            {
                layer.StructureTile(num8, Y - 1).FrameX += 18;
                layer.StructureTile(num8, Y).FrameX += 18;
            }
        }
        num8 = num5 - 2;
        if (num < 0)
        {
            num8 = num3 + 2;
        }
        layer.PlaceStructureObject(num8, Y, 304);
        num8 = num5 - 4;
        if (num < 0)
        {
            num8 = num3 + 4;
        }
        if (layer._random.Next(num9) == 0)
        {
            layer.PlaceStructureObject(num8, Y, 15, 5);
            if (num > 0)
            {
                layer.StructureTile(num8, Y - 1).FrameX += 18;
                layer.StructureTile(num8, Y).FrameX += 18;
            }
        }
        num8 = num5 - 7;
        if (num < 0)
        {
            num8 = num3 + 8;
        }
        int contain = 832;
        if (layer._random.Next(3) == 0)
        {
            contain = 4281;
        }
        if (layer._settings.Remix)
        {
            int num10 = layer._random.Next(1, 3);
            for (int num11 = 0; num11 < num10; num11++)
            {
                bool flag = false;
                while (!flag)
                {
                    int num12 = layer._random.Next(layer._settings.Width / 8, layer._settings.Width - layer._settings.Width / 8);
                    int num13 = layer._random.Next((int)layer._region._rockLayer, layer._settings.Height - 350);
                    if (!NearbyChestExclusion(layer, num12, num13))
                    {
                        flag = layer.PlaceStructureChest(num12, num13, contain, 12);
                    }
                }
            }
            if (layer._settings.Crimson)
            {
                layer.PlaceStructureChest(num8, Y, 0, 14);
            }
            else
            {
                layer.PlaceStructureChest(num8, Y, 0, 7);
            }
        }
        else
        {
            layer.PlaceStructureChest(num8, Y, contain, 12);
        }
    }
}
