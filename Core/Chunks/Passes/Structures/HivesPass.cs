using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.JungleTileRules;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

/// <summary>
/// 蜂巢。对应原版 AddGenerationPass("Hives") 与其调用的
/// HiveBiome / HoneyPatchBiome（Terraria.GameContent.Biomes）。
///
/// 原版目标落地数 = 1 + rand(5n, 8n)（n = maxTilesX / 4200），最多试投10000次；由 HiveBiome
/// 在泥土/丛林草占比 ≥ 75% 的位置凿 rand(2,5) 条隧道，每条隧道由 rand(2,5) 段
/// CreateHiveTunnel 串成；隧道内核是蜂蜜液体 + 蜂巢墙，外壳是蜂巢块；每个端点再凿一个
/// 封死的蜜块（2x2 蜂蜜被蜂巢块包住），最后一个端点做幼虫台；撒点成功后还会在
/// 30..90 格距离上追加 0..4 个蜜块斑块。
///
/// 区域生成在第49项登记蜂巢和幼虫位置。第98项读取当时的地形重建支撑并放置幼虫。
/// 旧版按固定间隔重放蜂巢，在建巢时直接放置幼虫。
/// </summary>
public sealed class HivesPass : StructurePass
{
	/// <summary>
	/// 候选点的列间隔。原版撒点数 ≈ 1 + 6.5n（n = 8400/4200 = 2，取 rand(5n,8n) 的均值），
	/// 即大世界约 14 个；蜂巢总数与世界宽度成正比，所以「宽度 / 数量」这个间隔可直接平移到无限世界。
	/// </summary>
	private static readonly int BandSpacing = ComputeBandSpacing();

	/// <summary>
	/// 蜂巢的外接半径：隧道半径上限 21 加漂移，蜜块斑块再向外 90 + 8。
	/// 相邻 chunk 靠它判断某个 band 的蜂巢是否可能压到自己身上。
	/// </summary>
	private const int BboxRadius = 112;

	/// <summary>中心点下沉量：避免蜂巢顶部核心破到岩石层边界上，破坏地下带的分层观感。</summary>
	private const int BandTopMargin = 40;

	/// <summary>离地狱顶的余量：原版隧道在 maxTilesY - 250 处强制终止，再留 50 格缓冲。</summary>
	private const int UnderworldGuard = 300;
	private const int ReferenceWidth = 4200;

	// band 派生的三组随机流盐值：位置 / 深度 / 形态各自独立，改一处不会连带抖动另外两处。
	/// <summary>原版 RandomWorldPoint 的深度跨度：以地表与岩层中点为界的 ±300。</summary>
	private const int DepthSpread = 300;
	private const int SaltCenterX = 4400;
	private const int SaltCenterY = 4401;
	private const int SaltShape = 4402;

	internal enum Observation
	{
		Hive,
		Larva
	}

	private readonly Observation _observation;
	private readonly int _regionalVersion;


	public HivesPass() : this(0)
	{
	}

	public HivesPass(int regionalVersion)
		: this(regionalVersion == ChunkGenerator.RegionalLarvaVersion ? Observation.Larva : Observation.Hive, regionalVersion)
	{
	}

	internal HivesPass(Observation observation, int regionalVersion)
		: base(observation == Observation.Larva ? "Larva" : "Hives",
			observation == Observation.Larva ? StructureType.Custom : StructureType.Hive,
			priority: observation == Observation.Larva ? 60 : 40,
			weight: observation == Observation.Larva ? 0.2074f : 371.392f,
			category: observation == Observation.Larva ? PassCategory.ResourceAndObject : PassCategory.StructureAndMacro,
			readScope: PassReadScope.TargetPlusLocalNeighbor,
			writeScope: PassWriteScope.ClippedFromSourceEvents,
			randomMode: PassRandomMode.SourceEventSeeded)
	{
		_observation = observation;
		_regionalVersion = regionalVersion;

	}

	internal override int InputVersion => _regionalVersion;

	internal static IEnumerable<GlobalTilePosition> ReadHiveLarvae(RegionalTerrain region)
	{
		if (region[ChunkGenerator.RegionalHivesVersion] is { } hives)
		{
			long regionStart = hives.RegionOriginX;
			foreach (Point larva in hives.LarvaPositions)
				yield return new GlobalTilePosition(checked(regionStart + larva.X), larva.Y);
		}
	}

	internal static IEnumerable<(GlobalTilePosition TopLeft, int Width, int Height)> ReadHiveProtectedAreas(RegionalTerrain region)
	{
		if (region[ChunkGenerator.RegionalHivesVersion] is { } hives)
		{
			long regionStart = hives.RegionOriginX;
			foreach (Rectangle area in hives.Structures)
				yield return (new GlobalTilePosition(checked(regionStart + area.Left), area.Top), area.Width, area.Height);
		}
	}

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
				TerrainRegionSettings settings = region.Settings;
				long left = layer.RegionOriginX;
				long right = checked(left + settings.Width);
				if (_observation == Observation.Hive)
				{
					double scale = settings.Width / (double)ReferenceWidth;
					int firstGoal = 1 + (int)(5 * scale), lastGoal = (int)(8 * scale);
					double goal = 0;
					for (int count = firstGoal; count <= lastGoal; count++)
						goal += settings.Drunk ? Math.Ceiling(count * 0.667) : count;
					goal /= lastGoal - firstGoal + 1;
					int spacing = Math.Max(1, (int)Math.Round(settings.Width / goal));
					long first = ChunkGeometry.FloorDiv(left, spacing);
					long last = ChunkGeometry.FloorDiv(right - 1, spacing);
					int top = Math.Max(50, ((int)ctx.WorldSurfaceBase + (int)ctx.RockLayerBase) >> 1);
					int bottom = settings.Height - UnderworldGuard;
					BiomeLayout layout = region.Layout;
					int minX = Math.Max(HivePlacement.SiteMargin, layout.Jungle - layout.JungleRadius);
					int maxX = Math.Min(settings.Width - HivePlacement.SiteMargin, layout.Jungle + layout.JungleRadius);
					int jitter = Math.Max(1, layout.JungleRadius * spacing / settings.Width);
					// 重试后半段共享同一片丛林，已经接受的蜂巢影响后续选址。一个丛林来源内保持原顺序。
					int reach = HivePlacement.SourceReach(settings);
					Rectangle extent = Rectangle.FromLTRB(Math.Max(0, minX - reach), 0, Math.Min(settings.Width, maxX + reach), settings.Height);
					layer.BindSites([new PassLayer.Site(extent, settings.Seed, Draw)]);

					void Draw()
					{
						// 按全球来源号裁决同域占用。候选失败时只尝试该来源下一落点，不补视图配额。
						int attemptsLeft = HivePlacement.SiteAttempts;
						int localAttempts = Math.Max(1, attemptsLeft / (2 * (int)Math.Ceiling(goal)));
						for (long id = first; id <= last && top < bottom && minX < maxX && attemptsLeft > 0; id++)
						{
							ChunkRandomState domain = new(settings.Seed, id);
							Int128 axis = (Int128)id * spacing + domain.HashRange(0, HivePlacement.SiteSalt, 0, spacing);
							if (axis < left || axis >= right) continue;
							// 按母本成功目标定全球间距，再将提案映射到丛林带；不在全宽重复试投。
							int center = minX + (int)((axis - left) * (maxX - minX) / settings.Width);
							int trialLeft = Math.Max(minX, center - jitter), trialRight = Math.Min(maxX, center + jitter + 1);
							for (int trial = 0; attemptsLeft > 0; trial++, attemptsLeft--)
							{
								// 先尝试就近的列，局部没有合法底块时，剩余尝试仍属于同一丛林来源。
								bool local = trial < localAttempts;
								Point anchor = new(domain.HashRange(trial, HivePlacement.XSalt, local ? trialLeft : minX, local ? trialRight : maxX),
									domain.HashRange(trial, HivePlacement.YSalt, top, bottom));
								if (!CanStartHive(layer, anchor)) continue;
								int seed = new ChunkRandomState(settings.Seed, layer.PlantGlobalX(anchor.X)).HashRange(anchor.Y, HivePlacement.ShapeSalt, 0, int.MaxValue);
								HivePlacement.SourceField source = new(layer, seed);
								BuildHive(source, anchor);
								int patches = source.Random.Next(5);
								for (int patchTrial = 0; patches > 0 && patchTrial < HivePlacement.PatchAttempts; patchTrial++)
								{
									double radius = source.Random.NextDouble() * 60.0 + 30.0;
									double angle = source.Random.NextDouble() * 6.2831854820251465;
									Point candidate = new(anchor.X + (int)(Math.Cos(angle) * radius), anchor.Y + (int)(Math.Sin(angle) * radius));
									if (candidate.X > 50 && candidate.X < settings.Width - 50 && PlaceHoneyPatch(source, candidate)) patches--;
								}
								Rectangle bounds = source.CollectJungleWriteBounds(null);
								foreach (Rectangle area in source.Structures) bounds = Rectangle.Union(bounds, area);
								if (!source.FitsSourceDomain(bounds))
								{
									source.ReleaseInputs();
									continue;
								}
								layer.Structures.AddRange(source.Structures);
								layer.LarvaPositions.AddRange(source.LarvaPositions);
								layer.PlacedStructures.Add((StructureType.Hive, anchor.X, anchor.Y, bounds));
								source.Commit();
								attemptsLeft--;
								break;
							}
						}
					}
                }
                else
                {
                    Dictionary<ChunkCoord, List<Point>> references = new();
                    const int reach = RegionalTerrain.FrameDepthLimit + 2;
                    foreach (Point position in region.RequireLayer(ChunkGenerator.RegionalHivesVersion).LarvaPositions)
                    {
                        ChunkCoord first = layer.Geometry.GetChunkCoord(Math.Max(0, position.X - reach), Math.Max(0, position.Y - reach));
                        ChunkCoord last = layer.Geometry.GetChunkCoord(Math.Min(settings.Width - 1, position.X + reach), Math.Min(settings.Height - 1, position.Y + reach));
                        for (long col = first.X; col <= last.X; col++)
                        for (int row = first.Y; row <= last.Y; row++)
                        {
                            ChunkCoord owner = new(col, row);
                            if (!references.TryGetValue(owner, out List<Point>? entries)) references.Add(owner, entries = new());
                            entries.Add(position);
                        }
                    }
                    layer.BindSource(new HashSet<ChunkCoord>(references.Keys), (_, owner) =>
                    {
                        foreach (Point position in references[owner])
                        {
                            long x = layer.PlantGlobalX(position.X);
                            int seed = new ChunkRandomState(settings.Seed, x).HashRange(position.Y, HivePlacement.LarvaSalt, 0, int.MaxValue);
                            layer.FrameSeed = seed;
                            PlaceObservedLarva(layer, position);
                        }
                        layer.FrameSeed = null;
                    });
                }
            }
			if (!ctx.IsPreparingInput) layer.MaterializeTarget(ctx);
		}
		if (!ctx.IsPreparingInput)
		{
			layer.Project(ctx);
			if (_observation == Observation.Hive) layer.ProjectHiveOrigins(ctx);
		}
	}

	private static int ComputeBandSpacing()
	{
		double n = GenDensity.VanillaLargeMaxTilesX / 4200.0;
		double count = 1.0 + 6.5 * n;
		return Math.Max(1, (int)Math.Round(GenDensity.VanillaLargeMaxTilesX / count));
	}

	private static int PickCenterY(ChunkGenContext ctx, long band)
	{
		// 原版 Hives 的撒点是 RandomWorldPoint((worldSurface + rockLayer) >> 1, 20, 300, 20)，
		// 也就是「地表与岩层的中点 ±300」。这里保持同样的中点与跨度：
		// 用岩层底到地狱顶的整段会把蜂巢系统性地压到岩层以下，与原版观感不符。
		int surfaceBase = (int)ctx.WorldSurfaceBase;
		int rockBase = (int)ctx.RockLayerBase;
		if (surfaceBase <= 0 || rockBase <= surfaceBase)
		{
			return -1;
		}

		int midDepth = (surfaceBase + rockBase) >> 1;
		int minY = Math.Max(1, midDepth - DepthSpread);
		int maxY = Math.Min(ctx.MaxTilesY - 1, midDepth + DepthSpread);
		if (maxY <= minY)
		{
			return -1;
		}

		return ctx.HashRange(band, SaltCenterY, minY, maxY);
	}

	private static void CarveHive(ChunkGenContext ctx, long band, long centerX, int centerY)
	{
		var rng = new BandRandom(ctx.Hash(band, SaltShape));

		// 原版：rand(2,5) 条隧道，每条由 rand(2,5) 段 CreateHiveTunnel 串起来。
		int tunnels = rng.Next(2, 5);
		double x = centerX;
		double y = centerY;

		for (int t = 0; t < tunnels; t++)
		{
			int segments = rng.Next(2, 5);
			for (int s = 0; s < segments; s++)
				CarveTunnel(ctx, ref rng, ref x, ref y);

			// 每个端点都凿一个封死的蜜块：外圈蜂巢块、内圈 2x2 蜂蜜。
			// 这是原版唯一的蜂蜜来源——玩家必须挖开外壳蜂蜜才会流出来。
			PlaceBlockedHoneyCube(ctx, RoundToLong(x), (int)Math.Round(y));
		}

		// 原版只在最后一个端点做幼虫台：3x3 空腔 + 蜂巢地板，
		// 幼虫站的正是这块地板，没有地板幼虫会悬空。
		long standX = RoundToLong(x);
		int standY = (int)Math.Round(y);
		ClearLarvaStand(ctx, standX, standY);
		PlaceLarva(ctx, standX, standY);

		// 原版撒点成功后追加 0..4 个蜜块斑块，位置在蜂巢外 30..90 格。
		int patches = rng.Next(0, 5);
		for (int i = 0; i < patches; i++)
		{
			double angle = rng.NextDouble() * Math.PI * 2.0;
			double distance = 30.0 + rng.NextDouble() * 60.0;
			long patchX = centerX + RoundToLong(Math.Cos(angle) * distance);
			int patchY = centerY + (int)Math.Round(Math.Sin(angle) * distance);
			PlaceHoneyPatch(ctx, patchX, patchY);
		}
	}

	/// <summary>
	/// 单段隧道。原版 CreateHiveTunnel：起始半径 rand(12,21)、步数 rand(10,21)，
	/// 半径每步 ±20% 抖动，速度初始 ±2 且每步叠加 ±0.5 的加速度，因此虫室是弯曲的。
	/// </summary>
	private static void CarveTunnel(ChunkGenContext ctx, ref BandRandom rng, ref double x, ref double y)
	{
		double radiusBase = rng.Next(12, 21);
		double steps = rng.Next(10, 21);
		double radius = radiusBase;

		double vx = rng.Next(-10, 11) * 0.2;
		double vy = rng.Next(-10, 11) * 0.2;

		double px = x;
		double py = y;

		while (radius > 0.0 && steps > 0.0)
		{
			// 原版在接近地狱顶时提前收手，避免把蜂巢凿进灰烬层。
			if (py > ctx.MaxTilesY - 250)
				steps = 0.0;

			radius = radiusBase * (1.0 + rng.Next(-20, 20) * 0.01);
			steps -= 1.0;

			long x0 = (long)Math.Floor(px - radius);
			long x1 = (long)Math.Ceiling(px + radius);
			int y0 = (int)Math.Floor(py - radius);
			int y1 = (int)Math.Ceiling(py + radius);

			for (long gx = x0; gx < x1; gx++)
			{
				for (int gy = y0; gy < y1; gy++)
				{
					double dx = Math.Abs(gx - px);
					double dy = Math.Abs(gy - py);
					double distance = Math.Sqrt(dx * dx + dy * dy);

					// 随机流必须与 chunk 裁剪无关：整块方形无条件抽样，只有落在本 chunk 的格子才落笔。
					// 否则相邻 chunk 的随机序列会错位，接缝两侧的蜂巢形状就对不上。
					double coreJitter = 1.0 + rng.Next(-10, 11) * 0.005;
					if (distance < radiusBase * 0.4 * coreJitter)
					{
						// 内核：蜂巢墙 + 蜂蜜。原版只有 1/3 概率灌满，其余留空腔，
						// 所以蜂巢内部是"蜂窝状"而不是一整池蜂蜜。
						bool filled = rng.Next(3) == 0;
						FillHiveCore(ctx, gx, gy, filled);
					}
					else
					{
						double shellJitter = 1.0 + rng.Next(-10, 11) * 0.005;
						if (distance < radiusBase * 0.75 * shellJitter)
						{
							// 外壳：只有原本不是蜂巢墙的格子才盖成蜂巢块，
							// 这样内核与外壳的边界不会互相覆盖。
							FillHiveShell(ctx, gx, gy);
						}
					}

					double wallJitter = 1.0 + rng.Next(-10, 11) * 0.005;
					if (distance < radiusBase * 0.6 * wallJitter)
						PaintHiveWall(ctx, gx, gy);
				}
			}

			px += vx;
			py += vy;
			// 原版每轮迭代把步数减两次，这里保持同样的收敛速度，否则隧道会长一倍。
			steps -= 1.0;
			vy += rng.Next(-10, 11) * 0.05;
			vx += rng.Next(-10, 11) * 0.05;
		}

		x = px;
		y = py;
	}

	private static void PlaceBlockedHoneyCube(ChunkGenContext ctx, long x, int y)
	{
		// 4x4 方块：内 2x2 是蜂蜜液体，外圈是蜂巢块。
		for (long i = x - 1; i <= x + 2; i++)
		{
			for (int j = y - 1; j <= y + 2; j++)
			{
				if (i >= x && i <= x + 1 && j >= y && j <= y + 1)
					FillHiveCore(ctx, i, j, filled: true);
				else
					FillHiveShell(ctx, i, j);
			}
		}
	}

	private static void ClearLarvaStand(ChunkGenContext ctx, long x, int y)
	{
		// 3 宽 × 3 高：上面三格清空（不动液体，原版 active(false) 也不动），
		// 底下一格铺蜂巢块当作幼虫的地板。
		for (long i = x - 1; i <= x + 1; i++)
		{
			for (int j = y - 2; j <= y + 1; j++)
			{
				if (j == y + 1)
					// 地板必须无条件盖实：FillHiveShell 会因为墙已经是蜂巢墙而跳过，
					// 那样幼虫就会悬在半空。
					SetTileIfInside(ctx, i, j, TileID.Hive);
				else
					ClearTileOnly(ctx, i, j);
			}
		}
	}

	private static void PlaceLarva(ChunkGenContext ctx, long x, int y)
	{
		// 幼虫踩在刚铺的蜂巢地板上（y + 1 是地板，y 就是它站的格子）。
		// 原版把坐标交给 GenVars.larvaX/larvaY 由后续 "Larva" pass 统一落笔；
		// 区块版没有 GenVars，直接在这里落一格，避免蜂巢挖开是空的。
		SetTileIfInside(ctx, x, y, TileID.Larva);
	}

	private static void PlaceHoneyPatch(ChunkGenContext ctx, long centerX, int centerY)
	{
		// 原版 HoneyPatchBiome：半径 8 的蜜块圆盘，中心挖出 4x3 的蜂蜜池，池底铺泥。
		// 这里省略"向下找 80 格实体"的搜索——斑块本身就嵌在岩石层里，天然被实体包住。
		for (long dx = -8; dx <= 8; dx++)
		{
			for (int dy = -8; dy <= 8; dy++)
			{
				if (dx * dx + dy * dy > 64)
					continue;

				double nx = dx / 4.0;
				double ny = dy / 3.0;
				if (nx * nx + ny * ny <= 1.0)
					SetLiquidIfInside(ctx, centerX + dx, centerY + dy, byte.MaxValue);
				else
					SetTileIfInside(ctx, centerX + dx, centerY + dy, TileID.HoneyBlock);
			}
		}
	}

	private static void FillHiveCore(ChunkGenContext ctx, long gx, int gy, bool filled)
	{
		if (!TryGetCell(ctx, gx, gy, out int lx, out int ly))
			return;

		var tile = ctx.Chunk[lx, ly];
		tile.HasTile = false;
		tile.TileType = 0;
		// 原版空腔会带"honey 标记但液体量为 0"的中间态；
		// 区块模型里没有这个中间态，直接按量决定液体种类，避免序列化出量 0 的蜂蜜。
		tile.LiquidAmount = filled ? byte.MaxValue : (byte)0;
		tile.LiquidType = (ushort)(filled ? LiquidID.Honey : LiquidID.Water);
		tile.WallType = WallID.HiveUnsafe;
		tile.Slope = 0;
		tile.HalfBlock = false;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	private static void FillHiveShell(ChunkGenContext ctx, long gx, int gy)
	{
		if (!TryGetCell(ctx, gx, gy, out int lx, out int ly))
			return;

		var tile = ctx.Chunk[lx, ly];
		// 已经是蜂巢墙的格子是被内核打穿过的，再盖成实体就把内部空腔填死了。
		if (tile.WallType == WallID.HiveUnsafe)
			return;

		tile.HasTile = true;
		tile.TileType = TileID.Hive;
		tile.LiquidAmount = 0;
		tile.LiquidType = (ushort)LiquidID.Water;
		tile.Slope = 0;
		tile.HalfBlock = false;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	private static void PaintHiveWall(ChunkGenContext ctx, long gx, int gy)
	{
		if (!TryGetCell(ctx, gx, gy, out int lx, out int ly))
			return;

		var tile = ctx.Chunk[lx, ly];
		tile.WallType = WallID.HiveUnsafe;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	private static void SetTileIfInside(ChunkGenContext ctx, long gx, int gy, ushort tileType)
	{
		if (!TryGetCell(ctx, gx, gy, out int lx, out int ly))
			return;

		var tile = ctx.Chunk[lx, ly];
		tile.HasTile = true;
		tile.TileType = tileType;
		tile.LiquidAmount = 0;
		tile.LiquidType = (ushort)LiquidID.Water;
		tile.Slope = 0;
		tile.HalfBlock = false;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	private static void SetLiquidIfInside(ChunkGenContext ctx, long gx, int gy, byte amount)
	{
		if (!TryGetCell(ctx, gx, gy, out int lx, out int ly))
			return;

		var tile = ctx.Chunk[lx, ly];
		tile.HasTile = false;
		tile.TileType = 0;
		tile.LiquidAmount = amount;
		tile.LiquidType = (ushort)(amount > 0 ? LiquidID.Honey : LiquidID.Water);
		tile.Slope = 0;
		tile.HalfBlock = false;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	private static void ClearTileOnly(ChunkGenContext ctx, long gx, int gy)
	{
		if (!TryGetCell(ctx, gx, gy, out int lx, out int ly))
			return;

		var tile = ctx.Chunk[lx, ly];
		tile.HasTile = false;
		tile.TileType = 0;
		ctx.Chunk.SetTileWithoutDirty(lx, ly, tile);
	}

	private static bool TryGetCell(ChunkGenContext ctx, long gx, int gy, out int lx, out int ly)
	{
		lx = (int)(gx - ctx.ChunkStartX);
		ly = gy - ctx.ChunkStartY;
		return lx >= 0 && lx < ctx.Geometry.Width && ly >= 0 && ly < ctx.Geometry.Height;
	}

	private static long RoundToLong(double value) => (long)Math.Floor(value + 0.5);

	private static long FloorDiv(long value, long divisor)
	{
		long quotient = value / divisor;
		if (value % divisor != 0 && (value < 0) != (divisor < 0))
			quotient--;
		return quotient;
	}

	/// <summary>
	/// band 内的确定性伪随机流。不用 ctx.HashRange 逐点取值，是因为隧道形态需要
	/// "顺序消费"的随机序列；用 band 索引播种保证同一 band 在任何 chunk 里重放出同一形状。
	/// </summary>
	private struct BandRandom
	{
		private ulong _state;

		public BandRandom(int seed)
		{
			unchecked
			{
				_state = ((ulong)(uint)seed << 32) ^ (uint)seed ^ 0x9E3779B97F4A7C15UL;
				if (_state == 0UL)
					_state = 0x9E3779B97F4A7C15UL;
			}
		}

		public int Next(int maxExclusive) => Next(0, maxExclusive);

		public int Next(int minInclusive, int maxExclusive)
		{
			if (maxExclusive <= minInclusive)
				return minInclusive;
			return minInclusive + (int)(NextUInt() % (uint)(maxExclusive - minInclusive));
		}

		public double NextDouble() => (NextUInt() >> 8) * (1.0 / 16777216.0);

		private uint NextUInt()
		{
			unchecked
			{
				_state ^= _state >> 12;
				_state ^= _state << 25;
				_state ^= _state >> 27;
				return (uint)((_state * 2685821657736338717UL) >> 32);
			}
		}
	}

    private static void PlaceObservedLarva(PassLayer layer, Point position)
    {
        int x = position.X, y = position.Y;
        bool supported = true;
        for (int col = x - 1; col <= x + 1; col++)
        {
            for (int row = y - 2; row <= y; row++) layer.Cell(col, row, true).HasTile = false;
            ref TileSnapshot ground = ref layer.Cell(col, y + 1, true);
            ground.HasTile = true;
            ground.TileType = TileID.Hive;
            ground.Slope = 0;
            ground.HalfBlock = false;
            supported &= !ground.Inactive;
        }
        if (layer.PreparePlantPlacement((x, y), TileID.Larva))
        {
            if (supported)
            {
                for (int col = x - 1; col <= x + 1; col++)
                for (int row = y - 2; row <= y; row++)
                {
                    ref TileSnapshot part = ref layer.Cell(col, row, true);
                    part.HasTile = true;
                    part.TileType = TileID.Larva;
                    part.FrameX = (short)((col - x + 1) * 18);
                    part.FrameY = (short)((row - y + 2) * 18);
                }
            }
            layer.FrameDecorationSquare(x, y);
            if (layer.Cell(x, y).HasTile) layer.FrameDecorationSquare(x, y);
        }
    }

    private static bool InHiveRegion(PassLayer layer, int x, int y, int margin = 0) => x >= margin && x < layer._settings.Width - margin && y >= margin && y < layer._settings.Height - margin;

    private static bool CanStartHive(PassLayer layer, Point origin)
    {
        Rectangle area = new(origin.X - 50, origin.Y - 50, 100, 100);
        if (area.Left < 0 || area.Top < 0 || area.Right >= layer._settings.Width || area.Bottom >= layer._settings.Height) return false;
        const int hiveRadius = 15;
        int solid = 0, jungle = 0, grass = 0;
        for (int dy = -hiveRadius; dy <= hiveRadius; dy++)
        {
            // 剩余行即便全部填满丛林材料也达不到 75% 时，后续检测已无意义。
            int remaining = (hiveRadius - dy + 1) * (2 * hiveRadius + 1);
            if (jungle + remaining < 3 * (solid - jungle)) break;
            int radius = Math.Min(hiveRadius, (int)Math.Sqrt(256 - dy * dy));
            for (int dx = -radius; dx <= radius; dx++)
            {
                ref readonly TileSnapshot tile = ref layer.Cell(origin.X + dx, origin.Y + dy);
                if (!tile.HasTile || tile.Inactive || !IsJunglePassBlock(tile.TileType)) continue;
                solid++;
                if (tile.TileType is 59 or 60) jungle++;
                if (tile.TileType == 60) grass++;
            }
        }
        return grass >= 2 && jungle * 4 >= solid * 3 && !TooCloseToImportantLocations(layer, origin) && layer.CanPlaceJungleStructure(area, 0);
    }

    private static void BuildHive(PassLayer layer, Point origin)
    {
        Rectangle area = new(origin.X - 50, origin.Y - 50, 100, 100);
        (double X, double Y) end = (origin.X, origin.Y);
        int branches = layer._random.Next(2, 5);
        if (layer._settings.Drunk)
        {
            branches += layer._random.Next(7, 10);
        }
        else if (layer._settings.Remix)
        {
            branches += layer._random.Next(2, 5);
        }
        Span<Point> ends = stackalloc Point[branches];
        for (int i = 0; i < branches; i++)
        {
            (double X, double Y) nextEnd = end;
            int tunnels = layer._random.Next(2, 5);
            for (int j = 0; j < tunnels; j++)
            {
                nextEnd = CreateHiveTunnel(layer, (int)end.X, (int)end.Y, layer._random);
            }
            end = nextEnd;
            ends[i] = new Point((int)end.X, (int)end.Y);
        }
        FrameOutAllHiveContents(layer, origin, 50);
        foreach (Point endpoint in ends)
        {
            int x = endpoint.X;
            int y = endpoint.Y;
            int direction = 1;
            if (layer._random.Next(2) == 0)
            {
                direction = -1;
            }
            bool tooFar = false;
            while (InHiveRegion(layer, x, y, 10) && BadSpotForHoneyFall(layer, x, y))
            {
                x += direction;
                if (Math.Abs(x - endpoint.X) > 50)
                {
                    tooFar = true;
                    break;
                }
            }
            if (!tooFar)
            {
                x += direction;
                if (!SpotActuallyNotInHive(layer, x, y))
                {
                    CreateBlockedHoneyCube(layer, x, y);
                    CreateDentForHoneyFall(layer, x, y, direction);
                }
            }
        }
        CreateStandForLarva(layer, end);
        if (layer._settings.Drunk)
        {
            for (int l = 0; l < 1000; l++)
            {
                (double X, double Y) candidate = end;
                candidate.X += layer._random.Next(-50, 51);
                candidate.Y += layer._random.Next(-50, 51);
                if (InHiveRegion(layer, (int)candidate.X, (int)candidate.Y) && (end.X - candidate.X) * (end.X - candidate.X) + (end.Y - candidate.Y) * (end.Y - candidate.Y) > 100.0)
                {
                    TileSnapshot tile = layer.Cell((int)candidate.X, (int)candidate.Y);
                    if (!tile.HasTile && tile.WallType == 86)
                    {
                        CreateStandForLarva(layer, candidate);
                        break;
                    }
                }
            }
        }
        layer.Structures.Add(Rectangle.Inflate(area, 5, 5));
    }

    private static void FrameOutAllHiveContents(PassLayer layer, Point origin, int squareHalfWidth)
    {

        int num = Math.Max(10, origin.X - squareHalfWidth);
        int num2 = Math.Min(layer._settings.Width - 10, origin.X + squareHalfWidth);
        int num3 = Math.Max(10, origin.Y - squareHalfWidth);
        int num4 = Math.Min(layer._settings.Height - 10, origin.Y + squareHalfWidth);
        for (int i = num; i < num2; i++)
        {
            for (int j = num3; j < num4; j++)
            {
                TileSnapshot tile = layer.Cell(i, j);
                if (tile.HasTile && tile.TileType == 225)
                {
                    layer.FrameJungleNeighbors(i, j);
                }
                if (tile.WallType == 86)
                {
                    layer.SquareWallFrame(i, j);
                }
            }
        }
    }

    private static (double X, double Y) CreateHiveTunnel(PassLayer layer, int i, int j, Random random)
    {

        double radius = random.Next(12, 21);
        double remaining = random.Next(10, 21);
        if (layer._settings.Drunk)
        {
            radius = random.Next(8, 26);
            remaining = random.Next(10, 41);
            double scale = (double)layer._settings.Width / 4200.0;
            scale = (scale + 1.0) / 2.0;
            radius *= scale;
            remaining *= scale;
        }
        else if (layer._settings.Remix)
        {
            radius += (double)random.Next(3);
        }
        double initialRadius = radius;
        (double X, double Y) position = (i, j);
        (double X, double Y) velocity = ((double)random.Next(-10, 11) * 0.2, (double)random.Next(-10, 11) * 0.2);
        while (radius > 0.0 && remaining > 0.0)
        {
            if (position.Y > (double)(layer._settings.Height - 250))
            {
                remaining = 0.0;
            }
            radius = initialRadius * (1.0 + (double)random.Next(-20, 20) * 0.01);
            remaining -= 1.0;
            int left = (int)(position.X - radius);
            int right = (int)(position.X + radius);
            int top = (int)(position.Y - radius);
            int bottom = (int)(position.Y + radius);
            if (left < 1)
            {
                left = 1;
            }
            if (right > layer._settings.Width - 1)
            {
                right = layer._settings.Width - 1;
            }
            if (top < 1)
            {
                top = 1;
            }
            if (bottom > layer._settings.Height - 1)
            {
                bottom = layer._settings.Height - 1;
            }
            for (int k = left; k < right; k++)
            {
                double dx = Math.Abs((double)k - position.X);
                for (int l = top; l < bottom; l++)
                {
                    // 终止条件只影响下一步。当前截面仍须逐格推进随机流并写入。
                    if (remaining > 0.0 && (!InHiveRegion(layer, k, l, 50) ||
                        layer.Cell(k - 10, l).WallType == 87 || layer.Cell(k + 10, l).WallType == 87 ||
                        layer.Cell(k, l - 10).WallType == 87 || layer.Cell(k, l + 10).WallType == 87 ||
                        l < layer._region._worldSurface && layer.Cell(k, l - 5).WallType == 0))
                    {
                        remaining = 0.0;
                    }
                    double dy = Math.Abs((double)l - position.Y);
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    if (distance < initialRadius * 0.4 * (1.0 + (double)random.Next(-10, 11) * 0.005))
                    {
                        bool filled = random.Next(3) == 0 || layer._settings.Drunk;
                        ref TileSnapshot core = ref layer.Cell(k, l, true);
                        if (filled) core.LiquidAmount = byte.MaxValue;
                        core.LiquidType = (ushort)LiquidID.Honey;
                        core.WallType = 86;
                        core.HasTile = false;
                        core.HalfBlock = false;
                        core.Slope = 0;
                    }
                    else if (distance < initialRadius * 0.75 * (1.0 + (double)random.Next(-10, 11) * 0.005))
                    {
                        ref TileSnapshot editedTile = ref layer.Cell(k, l, true);
                        editedTile.LiquidAmount = 0;
                        if (editedTile.WallType != 86)
                        {
                            editedTile.HasTile = true;
                            editedTile.HalfBlock = false;
                            editedTile.Slope = 0;
                            editedTile.TileType = 225;
                        }
                    }
                    if (distance < initialRadius * 0.6 * (1.0 + (double)random.Next(-10, 11) * 0.005))
                    {
                        ref TileSnapshot editedTile = ref layer.Cell(k, l, true);
                        editedTile.WallType = 86;
                        if (layer._settings.Drunk && random.Next(2) == 0)
                        {
                            editedTile.LiquidAmount = byte.MaxValue;
                            editedTile.LiquidType = (ushort)LiquidID.Honey;
                        }
                    }
                }
            }
            position.X += velocity.X;
            position.Y += velocity.Y;
            remaining -= 1.0;
            velocity.Y += (double)random.Next(-10, 11) * 0.05;
            velocity.X += (double)random.Next(-10, 11) * 0.05;
        }
        return position;
    }

    private static bool TooCloseToImportantLocations(PassLayer layer, Point origin)
    {

        int x = origin.X;
        int y = origin.Y;
        int num = HivePlacement.SiteMargin;
        for (int i = x - num; i < x + num; i += 10)
        {
            if (i <= 0 || i > layer._settings.Width - 1)
            {
                continue;
            }
            for (int j = y - num; j < y + num; j += 10)
            {
                if (j > 0 && j <= layer._settings.Height - 1)
                {
                    TileSnapshot tile = layer.Cell(i, j);
                    if (tile.HasTile && tile.TileType == 226)
                    {
                        return true;
                    }
                    if (tile.WallType == 83 || tile.WallType == 3 || tile.WallType == 87)
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private static void CreateDentForHoneyFall(PassLayer layer, int x, int y, int dir)
    {
        dir *= -1;
        y++;
        int num = 0;
        while ((num < 4 || layer.SolidJungleCell(x, y)) && x > 10 && x < layer._settings.Width - 10)
        {
            num++;
            x += dir;
            if (layer.SolidJungleCell(x, y))
            {
                TileSnapshot above = layer.Cell(x, y - 1);
                if (layer.Cell(x, y).TileType is not (10 or 48 or 137 or 138 or 232 or 380 or 387 or 388 or 476 or 484 or 664 or 665 or 190 or 30) &&
                    (!above.HasTile || above.TileType is not (21 or 26 or 77 or 88 or 235 or 237 or 441 or 467 or 468 or 470 or 475 or 488 or 597)))
                    layer.Cell(x, y, true).HalfBlock = !layer.Cell(x, y).HalfBlock;
                if (!layer.Cell(x, y + 1).HasTile)
                {
                    ref TileSnapshot editedTile = ref layer.Cell(x, y + 1, true);
                    editedTile.HasTile = true;
                    editedTile.TileType = 225;
                }
            }
        }
    }

    private static void CreateBlockedHoneyCube(PassLayer layer, int x, int y)
    {
        for (int i = x - 1; i <= x + 2; i++)
        {
            for (int j = y - 1; j <= y + 2; j++)
            {
                if (i >= x && i <= x + 1 && j >= y && j <= y + 1)
                {
                    ref TileSnapshot editedTile = ref layer.Cell(i, j, true);
                    editedTile.HasTile = false;
                    editedTile.LiquidAmount = byte.MaxValue;
                    editedTile.LiquidType = (ushort)LiquidID.Honey;
                }
                else
                {
                    ref TileSnapshot editedTile = ref layer.Cell(i, j, true);
                    editedTile.HasTile = true;
                    editedTile.TileType = 225;
                }
            }
        }
    }

    private static bool SpotActuallyNotInHive(PassLayer layer, int x, int y)
    {
        for (int i = x - 1; i <= x + 2; i++)
        {
            for (int j = y - 1; j <= y + 2; j++)
            {
                if (i < 10 || i > layer._settings.Width - 10)
                {
                    return true;
                }
                TileSnapshot tile = layer.Cell(i, j);
                if (tile.HasTile && tile.TileType != 225)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool BadSpotForHoneyFall(PassLayer layer, int x, int y)
    {
        if (layer.Cell(x, y).HasTile && layer.Cell(x, y + 1).HasTile && layer.Cell(x + 1, y).HasTile)
        {
            return !layer.Cell(x + 1, y + 1).HasTile;
        }
        return true;
    }

    private static void CreateStandForLarva(PassLayer layer, (double X, double Y) position)
    {

        if (layer is HivePlacement.SourceField || layer.LarvaPositions.Count < 99)
            layer.LarvaPositions.Add(new Point(Math.Clamp((int)position.X, 5, layer._settings.Width - 5), Math.Clamp((int)position.Y, 5, layer._settings.Height - 5)));
        int num = (int)position.X;
        int num2 = (int)position.Y;
        for (int i = num - 1; i <= num + 1 && i > 0 && i < layer._settings.Width; i++)
        {
            for (int j = num2 - 2; j <= num2 + 1 && j > 0 && j < layer._settings.Height; j++)
            {
                if (j != num2 + 1)
                {
                    layer.Cell(i, j, true).HasTile = false;
                    continue;
                }
                {
                    ref TileSnapshot editedTile = ref layer.Cell(i, j, true);
                    editedTile.HasTile = true;
                    editedTile.TileType = 225;
                    editedTile.Slope = 0;
                    editedTile.HalfBlock = false;
                }
            }
        }
    }

    private static bool PlaceHoneyPatch(PassLayer layer, Point origin)
    {
        if (!InHiveRegion(layer, origin.X, origin.Y, 10) || layer.SolidJungleCell(origin.X, origin.Y)) return false;
        int y = origin.Y;
        int limit = Math.Min(y + 80, layer._settings.Height - 10);
        while (y < limit)
        {
            TileSnapshot floor = layer.Cell(origin.X, y);
            if (floor.HasTile && IsJunglePassSolid(floor.TileType)) break;
            y++;
        }
        if (y == limit) return false;
        Point center = new(origin.X, y + 2);
        Rectangle patch = new(center.X - 8, center.Y - 8, 16, 16);
        if (!InHiveRegion(layer, center.X, center.Y, 10)) return false;
        const int requiredSolid = 20;
        int solid = 0;
        for (int dy = -8; dy <= 8 && solid < requiredSolid; dy++)
        {
            int radius = Math.Min(8, (int)Math.Sqrt(81 - dy * dy));
            for (int dx = -radius; dx <= radius; dx++)
            {
                TileSnapshot tile = layer.Cell(center.X + dx, center.Y + dy);
                if (tile.HasTile && !tile.Inactive && IsJunglePassBlock(tile.TileType)) solid++;
            }
        }
        if (solid < requiredSolid || (layer is HivePlacement.SourceField source && source.OverlapsHive(patch)) || !layer.CanPlaceJungleStructure(patch, 0)) return false;
        for (int dy = -8; dy <= 8; dy++)
        {
            int radius = Math.Min(8, (int)Math.Sqrt(81 - dy * dy));
            for (int dx = -radius; dx <= radius; dx++)
            {
                if (layer._random.NextDouble() <= Math.Min(1.0, Math.Sqrt(dx * dx + dy * dy) / 10.0)) continue;
                TileSnapshot tile = layer.Cell(center.X + dx, center.Y + dy);
                if (tile.HasTile && !tile.Inactive && IsJunglePassBlock(tile.TileType))
                    SetHoneyPatchTile(layer, new Point(center.X + dx, center.Y + dy), 229);
            }
        }
        HashSet<Point> water = new();
        for (int dy = -3; dy <= 3; dy++)
        {
            double scaled = 4.0 / 3.0 * dy;
            int radius = Math.Min(4, (int)Math.Sqrt(25 - scaled * scaled));
            for (int dx = -radius; dx <= radius; dx++)
            {
                layer._random.NextDouble();
                int left = 0, right = 0, top = 0, bottom = 0;
                if (layer._random.NextDouble() < 0.3)
                {
                    left = layer._random.Next(-1, 1);
                    right = layer._random.Next(0, 2);
                    top = layer._random.Next(-1, 1);
                    bottom = layer._random.Next(0, 2);
                }
                for (int col = dx + left; col <= dx + right; col++)
                    for (int row = dy + top; row <= dy + bottom; row++)
                    {
                        int x = center.X + col, tileY = center.Y + row;
                        ref TileSnapshot tile = ref layer.Cell(x, tileY);
                        if (!tile.HasTile || tile.Inactive || !IsJunglePassBlock(tile.TileType)) continue;
                        layer.Cell(x, tileY, true);
                        tile.Slope = 0;
                        tile.HalfBlock = tile.HasTile = tile.Inactive = false;
                        layer.FrameJungleTile(x + 1, tileY);
                        layer.FrameJungleTile(x - 1, tileY);
                        layer.FrameJungleTile(x, tileY + 1);
                        layer.FrameJungleTile(x, tileY - 1);
                        if (row < 0 || row > 3 || col < -6 || col > 6) continue;
                        water.Add(new Point(col, row));
                        tile.LiquidAmount = byte.MaxValue;
                        tile.LiquidType = (ushort)LiquidID.Honey;
                    }
            }
        }
        foreach (Point cell in water)
        {
            if (cell.Y < 1 || cell.Y > 3 || layer.Cell(center.X + cell.X, center.Y + cell.Y + 1).HasTile) continue;
            bool edge = false;
            for (int dx = -1; dx <= 1 && !edge; dx++)
                for (int dy = -1; dy <= 1 && !edge; dy++)
                    edge = !water.Contains(new Point(cell.X + dx, cell.Y + dy));
            if (edge) SetHoneyPatchTile(layer, new Point(center.X + cell.X, center.Y + cell.Y + 1), 59);
        }
        layer.Structures.Add(patch);
        return true;
    }

    private static void SetHoneyPatchTile(PassLayer layer, Point position, ushort type)
    {
        int x = position.X, y = position.Y;
        ref TileSnapshot tile = ref layer.Cell(x, y, true);
        tile.HasTile = true;
        tile.TileType = type;
        tile.WallType = 0;
        tile.WallFrameBits &= 3;
        tile.FrameX = tile.FrameY = 0;
        tile.TileColor = tile.WallColor = tile.LiquidAmount = tile.Slope = 0;
        tile.LiquidType = (ushort)LiquidID.Water;
        tile.HalfBlock = tile.InvisibleBlock = tile.InvisibleWall = tile.FullbrightBlock = tile.FullbrightWall = tile.CheckingLiquid = false;
        layer.FrameJungleTile(x, y, true);
        layer.FrameJungleTile(x + 1, y, true);
        layer.FrameJungleTile(x - 1, y, true);
        layer.FrameJungleTile(x, y + 1, true);
        layer.FrameJungleTile(x, y - 1, true);
    }
}
