using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 原版 "Planting Trees"（AddGenPasses 顺序 #75，）中 AddTrees 的普通树部分。
/// 帧布局逐字移植 WorldGen.GrowTree（）：树干/枝/冠全部是 type=5 的多帧 tile。
/// 每棵树的随机序列只由锚点 globalX 派生，形态是纯函数；相邻 chunk 重放同一锚点得到同一棵树，
/// 各自只写入落在本 chunk 的帧，因此 ±2 列的跨 chunk 树枝/树冠无缝。
/// 原版 genRand 是全局顺序流，这里以每树独立计数器哈希替代，Next 调用次序与原版逐行一致。
/// </summary>
public sealed class PlantingTreesPass : ChunkGenPass
{
	private const int SourceChunkReach = 1;
	private const int TreeHalfWidth = 2;
	private const int SkipSalt3 = 6100;
	private const int SkipSalt4 = 6101;
	private const int TreeRngSaltBase = 7000;
	private const int PalmRngSaltBase = 8000;
	private const int PalmDensitySegmentWidth = 1024;
	private const int PalmRollSalt = 6210;
	private const int PalmDensitySalt = 6211;
	private const int ClusterSalt = 0x4554;
	private const int TreeCandidateSalt = 0x5452;
	private const double EpicClustersPerColumn = 0.003;
    private const int EpicRadiusLimit = 50;
    // 两个内带的树根、枝和净空检查由同一条交界带隔开，不丢弃任何候选列。
    private const int BoundaryHalfWidth = TreeHalfWidth * 2;
	// 母本每列平均前进 1 + 1/3 + 1/4，倒数是逐列访问密度。
	private const double VisitedColumnWeight = 12.0 / 19;

	private readonly int _regionalVersion;

	public PlantingTreesPass() : this(0)
	{
	}

	internal PlantingTreesPass(int regionalVersion)
		: base("Planting Trees", 1.5f,
			category: PassCategory.SurfaceDecoration,
			readScope: PassReadScope.TargetPlusLocalNeighbor,
			writeScope: regionalVersion > 0 ? PassWriteScope.TargetChunkOnly : PassWriteScope.ClippedFromSourceEvents,
			randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.SourceEventSeeded)
	{
	    _regionalVersion = regionalVersion;
	}

	internal override int InputVersion => _regionalVersion;

	public override void Apply(ChunkGenContext ctx)
	{
        ApplyLayer(ctx, static layer =>
        {
            int bottom = layer._settings.Remix ? layer._settings.Height :
                (int)layer.Region.TerrainPassLayers.SurfaceHigh + RegionalTerrain.FrameDepthLimit + 8;
            // 模组若赋予堆饰或向日葵实体、树基属性，就不能把它们从寻地输入中排除。
            bool skipDecorations = true;
            ReadOnlySpan<ushort> decorations = [TileID.SmallPiles, TileID.LargePiles, TileID.LargePiles2, TileID.Sunflower];
            foreach (ushort type in decorations)
                skipDecorations &= !layer.DecorationMaterialSolid(type) && !layer._settings.StructureRules.SupportsTree(type) &&
                    !layer._settings.DecorationRules.CanGrowModPalmTree(type);
            Dictionary<int, List<(int Left, int Right)>> clusters = new();
            layer.DrawBoundary = boundary => AddContinuousTrees(layer,
                (boundary.Left - BoundaryHalfWidth, boundary.Left + BoundaryHalfWidth, true, skipDecorations, clusters));
            layer.BindColumns((EpicRadiusLimit + RegionalTerrain.FrameDepthLimit + 8, 0, bottom),
                band => AddContinuousTrees(layer, (band.Left + BoundaryHalfWidth,
                    band.Left + layer.Geometry.Width - BoundaryHalfWidth, false, skipDecorations, clusters)));
        });
    }

    private static List<(int Left, int Right)> EpicClusters(PassLayer layer, int column)
    {
        int width = layer.Geometry.Width;
        PassLayer.SourceBand band = new(checked(layer._firstChunk + column), column * width - width / 2);
        List<(int Left, int Right)> clusters = new();
        foreach (PlantPlacement.Trial trial in PlantPlacement.BandTrials(
            (layer._settings.Seed, layer._version, ClusterSalt, EpicClustersPerColumn), band))
        {
            int radius = trial.RandomForShape().Next(25, EpicRadiusLimit);
            int left = Math.Max(0, trial.X - radius), right = Math.Min(layer._settings.Width, trial.X + radius);
            if (left < right) clusters.Add((left, right));
        }
        return clusters;
    }

    private static void AddContinuousTrees(PassLayer layer, (int Left, int Right, bool Boundary, bool SkipDecorations,
        Dictionary<int, List<(int Left, int Right)>> Clusters) range)
    {
        TerrainRegionSettings settings = layer._settings;
        int left = Math.Max(1, range.Left), right = Math.Min(settings.Width - 1, range.Right);
        int bottom = settings.Height - 300;
        bool skipDecorations = range.SkipDecorations;
        if (!settings.Drunk && !settings.Anniversary)
        {
            // 巨树群按原来源带抽取，单棵树按根列归属。相交的群在同一份净空上先于普通树落地。
            int width = layer.Geometry.Width, half = width / 2;
            // 先把交界普通树净空可能触及的巨树落完，内带再接续，避免普通树抢占巨树的位置。
            int guard = TreeHalfWidth + 1;
            int epicLeft = Math.Max(1, range.Left + (range.Boundary ? -guard : guard));
            int epicRight = Math.Min(settings.Width - 1, range.Right + (range.Boundary ? guard : -guard));
            int first = Math.Max(0, (epicLeft + half - EpicRadiusLimit) / width);
            int last = Math.Min(settings.Width / width, (epicRight - 1 + half + EpicRadiusLimit) / width);
            for (int col = first; col <= last; col++)
            {
                if (!range.Clusters.TryGetValue(col, out List<(int Left, int Right)>? groups))
                {
                    groups = EpicClusters(layer, col);
                    range.Clusters.Add(col, groups);
                }
                foreach ((int start, int stop) in groups)
                {
                    for (int x = Math.Max(epicLeft, start); x < Math.Min(epicRight, stop); x++)
                    {
                        ChunkRandomState domain = new(settings.Seed, layer.PlantGlobalX(x));
                        ReadOnlySpan<TileSnapshot> column = default;
                        int offset = 0;
                        for (int y = layer.SkipOpenSky(x, 20, treeGround: skipDecorations), end = (int)layer.Region.Surface[x] + 1; y < end; y++)
                        {
                            if (offset == column.Length)
                            {
                                column = layer.ReadStoneColumn(x, y, end - y);
                                offset = 0;
                            }
                            ref readonly TileSnapshot ground = ref column[offset++];
                            if (!IsSurfaceRoof(ground)) continue;
                            if (ground.TileType == TileID.Grass)
                                GrowEpicTree(layer, x, y, new Random(domain.HashRange(y, ClusterSalt, 0, int.MaxValue)));
                            break;
                        }
                    }
                }
            }
        }
        for (int x = left; x < right; x++)
        {
            long globalX = layer.PlantGlobalX(x);
            ChunkRandomState domain = new(settings.Seed, globalX);
            bool visitSurface = domain.HashFloat(0, TreeCandidateSalt) < VisitedColumnWeight;
            int surface = (int)layer.Region.Surface[x] + 1;
            int start = visitSurface ? layer.SkipOpenSky(x, 20, treeGround: skipDecorations) : surface;
            int end = settings.Remix ? bottom : surface;
            BiomeType biome = layer.Region.Profile.ClimateAt(globalX).Type;
            bool coastal = biome is BiomeType.Ocean or BiomeType.Beach;
            long palmBand = ChunkGeometry.FloorDiv(globalX, PalmDensitySegmentWidth);
            double palmChance = 0.1 + new ChunkRandomState(settings.Seed, palmBand).HashFloat(0, PalmDensitySalt) * 0.35;
            bool surfaceCovered = false;
            ReadOnlySpan<TileSnapshot> column = default;
            int offset = 0;
            for (int y = start; y < end; y++)
            {
                if (offset == column.Length)
                {
                    column = layer.ReadStoneColumn(x, y, end - y);
                    offset = 0;
                }
                ref readonly TileSnapshot ground = ref column[offset++];
                if (!ground.HasTile) continue;
                bool underground = y >= surface;
                // 剖面只限定搜索范围。同列首个实体面本身可作底座，但其下不再是露天地表。
                bool exposed = !underground && !surfaceCovered;
                if (exposed && IsSurfaceRoof(ground)) surfaceCovered = true;
                bool palm = exposed && coastal && ground.LiquidAmount == 0 && domain.HashFloat(y, PalmRollSalt) < palmChance;
                if (palm && (ground.TileType is 53 or 234 or 116 or 112 || settings.DecorationRules.CanGrowModPalmTree(ground.TileType)))
                    layer.GrowPalmTree(x, y, new Random(domain.HashRange(y, PalmRngSaltBase, 0, int.MaxValue)));
                // 不替代地下蘑菇、丛林、灰烬及模组树种的生长规则，也不限制 Remix 地下分支。
                if (!underground && !exposed && ground.TileType is (TileID.Grass or TileID.CorruptGrass or
                    TileID.CrimsonGrass or TileID.HallowedGrass or TileID.SnowBlock or TileID.GolfGrass or TileID.GolfGrassHallowed)) continue;
                if (!settings.StructureRules.SupportsTree(ground.TileType)) continue;
                int chance = underground ? 7 : (settings.Drunk ? 20 / 3 : 20) / (settings.Remix ? 2 : 1);
                Random shape = new(domain.HashRange(y, TreeRngSaltBase, 0, int.MaxValue));
                if (ground.TileType == TileID.Grass && (settings.Anniversary || domain.HashRange(y, TreeCandidateSalt, 0, chance) == 0))
                    layer.GrowTreeWithSettings(x, y, shape.Next(2) == 0 ? (ushort)616 : (ushort)596, shape);
                else layer.GrowTree(x, y, shape, surface);
            }
        }

        bool IsSurfaceRoof(in TileSnapshot tile)
        {
            ushort type = tile.TileType;
            // 半砖和斜坡仍会覆顶；平台、非实体装饰和未激活的块不算。
            ReadOnlySpan<bool> notSolid = settings.DecorationRules.NotReallySolid;
            bool solid = tile.HasTile && !tile.Inactive && type < settings.ResetSolidity.Length &&
                !settings.StructureRules.IsSolidTop(type) && (type >= notSolid.Length || !notSolid[type]);
            if (solid)
                solid = type < TileID.Count ? layer.DecorationMaterialSolid(type) :
                    settings.ResetSolidity[type];
            return solid;
        }
    }

	private static void TryPlantAtColumn(ChunkGenContext ctx, long globalX)
	{
		int groundY = ResolveGroundY(ctx, globalX);
		if (groundY < 0)
		{
			return;
		}

		TreeRng rng = new(ctx, globalX, TreeRngSaltBase);
		ushort groundType = GroundType(ctx, globalX, groundY);
		if (groundType == TileID.Grass && rng.Next(20) == 0)
		{
			// 原版命中后走 GrowTreeWithSettings；此处该 Next(2) 不能省，它占位原版分支内的 rng 消耗
			rng.Next(2);
		}

		if (!CanGrowAt(ctx, globalX, groundY))
		{
			return;
		}

		int height = rng.Next(5, 17);
		int clearance = height + 4;
		if (groundType == TileID.JungleGrass)
		{
			clearance += 5;
		}

		if (!HasClearance(ctx, globalX, groundY, clearance))
		{
			return;
		}

		PlaceTree(ctx, ref rng, globalX, groundY, height);
	}

	private static int ResolveGroundY(ChunkGenContext ctx, long globalX)
	{
		if (ctx.IsInChunkX(globalX))
		{
			int localX = ctx.LocalX(globalX);
			int topY = ctx.TopNonAirY[localX];
			if (topY >= 0)
			{
				return topY;
			}
		}

		return ctx.TerrainProfile.GetSurfaceYInt(globalX);
	}

	private static ushort GroundType(ChunkGenContext ctx, long globalX, int groundY)
	{
		if (TryGetTile(ctx, globalX, groundY, out TileSnapshot tile))
		{
			return tile.HasTile ? tile.TileType : (ushort)0;
		}

		return BiomeGroundType(ctx.BiomeStream.GetBiome(globalX));
	}

	private static ushort BiomeGroundType(BiomeType biome)
	{
		return biome switch
		{
			BiomeType.Desert => TileID.Sand,
			BiomeType.Snow => TileID.SnowBlock,
			_ => TileID.Grass
		};
	}

	private static bool CanGrowAt(ChunkGenContext ctx, long globalX, int groundY)
	{
		if (HasLiquid(ctx, globalX - 1, groundY - 1) || HasLiquid(ctx, globalX, groundY - 1) || HasLiquid(ctx, globalX + 1, groundY - 1))
		{
			return false;
		}

		if (!IsFitGround(ctx, globalX, groundY))
		{
			return false;
		}

		if (WallAbove(ctx, globalX, groundY) != WallID.None)
		{
			return false;
		}

		return IsFitGround(ctx, globalX - 1, groundY) || IsFitGround(ctx, globalX + 1, groundY);
	}

	private static bool IsFitGround(ChunkGenContext ctx, long globalX, int y)
	{
		if (TryGetTile(ctx, globalX, y, out TileSnapshot tile))
		{
			return tile.HasTile && !tile.HalfBlock && tile.Slope == 0 && WorldGen.IsTileTypeFitForTree(tile.TileType);
		}

		int surfaceY = ctx.TerrainProfile.GetSurfaceYInt(globalX);
		return y == surfaceY && WorldGen.IsTileTypeFitForTree(BiomeGroundType(ctx.BiomeStream.GetBiome(globalX)));
	}

	private static bool HasLiquid(ChunkGenContext ctx, long globalX, int y)
	{
		if (TryGetTile(ctx, globalX, y, out TileSnapshot tile))
		{
			return tile.LiquidAmount > 0;
		}

		return false;
	}

	private static ushort WallAbove(ChunkGenContext ctx, long globalX, int groundY)
	{
		if (TryGetTile(ctx, globalX, groundY - 1, out TileSnapshot tile))
		{
			return tile.WallType;
		}

		return WallID.None;
	}

	private static bool HasClearance(ChunkGenContext ctx, long globalX, int groundY, int clearance)
	{
		return HasClearanceRect(ctx, globalX - TreeHalfWidth, globalX + TreeHalfWidth, groundY - clearance, groundY - 1);
	}

	private static bool HasClearanceRect(ChunkGenContext ctx, long x1, long x2, int y1, int y2)
	{
		for (long x = x1; x <= x2; x++)
		{
			for (int y = y1; y <= y2; y++)
			{
				if (!TryGetTile(ctx, x, y, out TileSnapshot tile))
				{
					continue;
				}

				if (tile.HasTile && tile.TileType != TileID.Vines)
				{
					return false;
				}
			}
		}

		return true;
	}

	private static void PlaceTree(ChunkGenContext ctx, ref TreeRng rng, long i, int j, int height)
	{
		bool branchBlockedLeft = false;
		bool branchBlockedRight = false;
		for (int k = j - height; k < j; k++)
		{
			PlaceTreeTile(ctx, i, k, 0, 0);
			// 原版每节先 frameNumber(Next(3))；快照不存该字段，但 Next 调用必须消耗以保持后续序列对齐
			rng.Next(3);
			int trunkVariant = rng.Next(3);
			int piece = rng.Next(10);
			if (k == j - 1 || k == j - height)
			{
				piece = 0;
			}

			while (((piece == 5 || piece == 7) && branchBlockedLeft) || ((piece == 6 || piece == 7) && branchBlockedRight))
			{
				piece = rng.Next(10);
			}

			branchBlockedLeft = false;
			branchBlockedRight = false;
			if (piece == 5 || piece == 7)
			{
				branchBlockedLeft = true;
			}

			if (piece == 6 || piece == 7)
			{
				branchBlockedRight = true;
			}

			switch (piece)
			{
				case 1:
					PlaceTreeTile(ctx, i, k, 0, 66 + trunkVariant * 22);
					break;
				case 2:
					PlaceTreeTile(ctx, i, k, 22, trunkVariant * 22);
					break;
				case 3:
					PlaceTreeTile(ctx, i, k, 44, 66 + trunkVariant * 22);
					break;
				case 4:
					PlaceTreeTile(ctx, i, k, 22, 66 + trunkVariant * 22);
					break;
			}

			if (piece == 5 || piece == 7)
			{
				int variant = rng.Next(3);
				if (rng.Next(3) < 2)
				{
					PlaceTreeTile(ctx, i - 1, k, 44, 198 + variant * 22);
				}
				else
				{
					PlaceTreeTile(ctx, i - 1, k, 66, variant * 22);
				}
			}

			if (piece == 6 || piece == 7)
			{
				int variant = rng.Next(3);
				if (rng.Next(3) < 2)
				{
					PlaceTreeTile(ctx, i + 1, k, 66, 198 + variant * 22);
				}
				else
				{
					PlaceTreeTile(ctx, i + 1, k, 88, 66 + variant * 22);
				}
			}
		}

		int crownStyle = rng.Next(3);
		if (!IsFitGround(ctx, i - 1, j))
		{
			if (crownStyle == 0)
			{
				crownStyle = 2;
			}

			if (crownStyle == 1)
			{
				crownStyle = 3;
			}
		}

		if (!IsFitGround(ctx, i + 1, j))
		{
			if (crownStyle == 0)
			{
				crownStyle = 1;
			}

			if (crownStyle == 2)
			{
				crownStyle = 3;
			}
		}

		if (IsFitGround(ctx, i - 1, j) && !IsFitGround(ctx, i + 1, j))
		{
			crownStyle = 2;
		}

		if (IsFitGround(ctx, i + 1, j) && !IsFitGround(ctx, i - 1, j))
		{
			crownStyle = 1;
		}

		if (crownStyle == 0 || crownStyle == 1)
		{
			int variant = rng.Next(3);
			PlaceTreeTile(ctx, i + 1, j - 1, 22, 132 + variant * 22);
		}

		if (crownStyle == 0 || crownStyle == 2)
		{
			int variant = rng.Next(3);
			PlaceTreeTile(ctx, i - 1, j - 1, 44, 132 + variant * 22);
		}

		int crownVariant = rng.Next(3);
		int trunkTopFrameX;
		switch (crownStyle)
		{
			case 0:
				trunkTopFrameX = 88;
				break;
			case 1:
				trunkTopFrameX = 0;
				break;
			default:
				trunkTopFrameX = 66;
				break;
		}

		PlaceTreeTile(ctx, i, j - 1, trunkTopFrameX, 132 + crownVariant * 22);
		if (rng.Next(13) != 0)
		{
			int topVariant = rng.Next(3);
			PlaceTreeTile(ctx, i, j - height, 22, 198 + topVariant * 22);
		}
		else
		{
			int topVariant = rng.Next(3);
			PlaceTreeTile(ctx, i, j - height, 0, 198 + topVariant * 22);
		}
	}

	private static void TryPlantPalmAtColumn(ChunkGenContext ctx, long globalX)
	{
		// 原版密度 num/num2 由 AddTrees 对左右海滩各取一次（0.1~0.45）；无限世界按 1024 列段派生，避免逐 chunk 跳变
		long segment = globalX / PalmDensitySegmentWidth;
		double density = 0.1 + (ctx.Hash(segment, PalmDensitySalt) % 100000) / 100000.0 * 0.35;
		if (ctx.Hash(globalX, PalmRollSalt) % 100000 >= (int)(density * 100000))
		{
			return;
		}

		int groundY = ResolveGroundY(ctx, globalX);
		if (groundY < 0 || !TryGetTile(ctx, globalX, groundY, out TileSnapshot ground))
		{
			return;
		}

		if (!ground.HasTile || ground.HalfBlock || ground.Slope != 0)
		{
			return;
		}

		if (ground.TileType != TileID.Sand && ground.TileType != TileID.Ebonsand && ground.TileType != TileID.Pearlsand && ground.TileType != TileID.Crimsand)
		{
			return;
		}

		if (WallAbove(ctx, globalX, groundY) != WallID.None || HasLiquid(ctx, globalX, groundY - 1))
		{
			return;
		}

		if (!HasClearanceRect(ctx, globalX, globalX, groundY - 2, groundY - 1))
		{
			return;
		}

		if (!HasClearanceRect(ctx, globalX - 1, globalX + 1, groundY - 30, groundY - 3))
		{
			return;
		}

		TreeRng rng = new(ctx, globalX, PalmRngSaltBase);
		int height = rng.Next(10, 21);
		int bend = rng.Next(-8, 9) * 2;
		int frameY = 0;
		for (int j = 0; j < height; j++)
		{
			int y = groundY - 1 - j;
			if (j == 0)
			{
				PlaceTreeTile(ctx, globalX, y, 66, 0, TileID.PalmTree);
				continue;
			}

			if (j == height - 1)
			{
				PlaceTreeTile(ctx, globalX, y, 22 * rng.Next(4, 7), frameY, TileID.PalmTree);
				continue;
			}

			if (frameY != bend)
			{
				double ratio = (double)j / height;
				if (ratio >= 0.25)
				{
					bool gate = ratio >= 0.5 || rng.Next(13) != 0;
					gate = gate && (ratio >= 0.7 || rng.Next(9) != 0);
					gate = gate && ratio < 0.95;
					if (gate)
					{
						rng.Next(5);
					}

					frameY += Math.Sign(bend) * 2;
				}
			}

			PlaceTreeTile(ctx, globalX, y, 22 * rng.Next(0, 3), frameY, TileID.PalmTree);
		}
	}

	private static void PlaceTreeTile(ChunkGenContext ctx, long globalX, int globalY, int frameX, int frameY, ushort tileType = TileID.Trees)
	{
		if (!ctx.IsInChunk(globalX, globalY))
		{
			return;
		}

		int localX = ctx.LocalX(globalX);
		int localY = ctx.LocalY(globalY);
		TileSnapshot tile = ctx.Chunk[localX, localY];
		tile.HasTile = true;
		tile.TileType = tileType;
		tile.FrameX = (short)frameX;
		tile.FrameY = (short)frameY;
		ctx.Chunk.SetTileWithoutDirty(localX, localY, tile);
	}

	private static bool TryGetTile(ChunkGenContext ctx, long globalX, int globalY, out TileSnapshot tile)
	{
		if (ctx.IsInChunk(globalX, globalY))
		{
			tile = ctx.Chunk[ctx.LocalX(globalX), ctx.LocalY(globalY)];
			return true;
		}

		tile = default;
		return false;
	}

	private struct TreeRng
	{
		private readonly ChunkGenContext _ctx;
		private readonly long _globalX;
		private readonly int _saltBase;
		private int _counter;

		public TreeRng(ChunkGenContext ctx, long globalX, int saltBase)
		{
			_ctx = ctx;
			_globalX = globalX;
			_saltBase = saltBase;
			_counter = 0;
		}

		public int Next(int maxExclusive)
		{
			if (maxExclusive <= 1)
			{
				if (maxExclusive == 1)
				{
					_counter++;
				}

				return 0;
			}

			int value = _ctx.Hash(_globalX, _saltBase + _counter) % maxExclusive;
			_counter++;
			return value;
		}

		public int Next(int minInclusive, int maxExclusive)
		{
			if (maxExclusive <= minInclusive)
			{
				return minInclusive;
			}

			return minInclusive + Next(maxExclusive - minInclusive);
		}
	}

    private static bool GrowEpicTree(PassLayer layer, int i, int y, Random? random = null)
    {
        random ??= layer._random;
        int j;
        for (j = y; layer._settings.DecorationRules.TreeSaplings[layer.Cell(i, j).TileType]; j++)
        {
        }
        if (layer.Cell(i, j).HasTile && !layer.Cell(i, j).HalfBlock && layer.Cell(i, j).Slope == 0 && layer.Cell(i, j).TileType == 2 && layer.Cell(i, j - 1).WallType == 0 && layer.Cell(i, j - 1).LiquidAmount == 0 && ((layer.Cell(i - 1, j).HasTile && (layer.Cell(i - 1, j).TileType == 2 || layer.Cell(i - 1, j).TileType == 23 || layer.Cell(i - 1, j).TileType == 60 || layer.Cell(i - 1, j).TileType == 109 || layer._settings.DecorationRules.CanGrowModTree(layer.Cell(i - 1, j).TileType))) || (layer.Cell(i + 1, j).HasTile && (layer.Cell(i + 1, j).TileType == 2 || layer.Cell(i + 1, j).TileType == 23 || layer.Cell(i + 1, j).TileType == 60 || layer.Cell(i + 1, j).TileType == 109 || layer._settings.DecorationRules.CanGrowModTree(layer.Cell(i + 1, j).TileType)))))
        {
            int num = 2;
            if (layer.EmptyTileCheck(i - num, i + num, j - 55, j - 1, 20))
            {
                bool flag = false;
                bool flag2 = false;
                int num2 = random.Next(20, 30);
                if (layer._settings.Drunk)
                {
                    num2 = random.Next(3, 7);
                }
                int num3;
                for (int k = j - num2; k < j; k++)
                {
                    layer.Cell(i, k, true).TileFrameNumber = (byte)random.Next(3);
                    layer.Cell(i, k, true).HasTile = true;
                    layer.Cell(i, k, true).TileType = 5;
                    num3 = random.Next(3);
                    int num4 = random.Next(10);
                    if (k == j - 1 || k == j - num2)
                    {
                        num4 = 0;
                    }
                    while (((num4 == 5 || num4 == 7) && flag) || ((num4 == 6 || num4 == 7) && flag2))
                    {
                        num4 = random.Next(10);
                    }
                    flag = false;
                    flag2 = false;
                    if (num4 == 5 || num4 == 7)
                    {
                        flag = true;
                    }
                    if (num4 == 6 || num4 == 7)
                    {
                        flag2 = true;
                    }
                    switch (num4)
                    {
                    case 1:
                        if (num3 == 0)
                        {
                            layer.Cell(i, k, true).FrameX = 0;
                            layer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i, k, true).FrameX = 0;
                            layer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i, k, true).FrameX = 0;
                            layer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    case 2:
                        if (num3 == 0)
                        {
                            layer.Cell(i, k, true).FrameX = 22;
                            layer.Cell(i, k, true).FrameY = 0;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i, k, true).FrameX = 22;
                            layer.Cell(i, k, true).FrameY = 22;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i, k, true).FrameX = 22;
                            layer.Cell(i, k, true).FrameY = 44;
                        }
                        break;
                    case 3:
                        if (num3 == 0)
                        {
                            layer.Cell(i, k, true).FrameX = 44;
                            layer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i, k, true).FrameX = 44;
                            layer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i, k, true).FrameX = 44;
                            layer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    case 4:
                        if (num3 == 0)
                        {
                            layer.Cell(i, k, true).FrameX = 22;
                            layer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i, k, true).FrameX = 22;
                            layer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i, k, true).FrameX = 22;
                            layer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    case 5:
                        if (num3 == 0)
                        {
                            layer.Cell(i, k, true).FrameX = 88;
                            layer.Cell(i, k, true).FrameY = 0;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i, k, true).FrameX = 88;
                            layer.Cell(i, k, true).FrameY = 22;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i, k, true).FrameX = 88;
                            layer.Cell(i, k, true).FrameY = 44;
                        }
                        break;
                    case 6:
                        if (num3 == 0)
                        {
                            layer.Cell(i, k, true).FrameX = 66;
                            layer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i, k, true).FrameX = 66;
                            layer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i, k, true).FrameX = 66;
                            layer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    case 7:
                        if (num3 == 0)
                        {
                            layer.Cell(i, k, true).FrameX = 110;
                            layer.Cell(i, k, true).FrameY = 66;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i, k, true).FrameX = 110;
                            layer.Cell(i, k, true).FrameY = 88;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i, k, true).FrameX = 110;
                            layer.Cell(i, k, true).FrameY = 110;
                        }
                        break;
                    default:
                        if (num3 == 0)
                        {
                            layer.Cell(i, k, true).FrameX = 0;
                            layer.Cell(i, k, true).FrameY = 0;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i, k, true).FrameX = 0;
                            layer.Cell(i, k, true).FrameY = 22;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i, k, true).FrameX = 0;
                            layer.Cell(i, k, true).FrameY = 44;
                        }
                        break;
                    }
                    if (num4 == 5 || num4 == 7)
                    {
                        layer.Cell(i - 1, k, true).HasTile = true;
                        layer.Cell(i - 1, k, true).TileType = 5;
                        num3 = random.Next(3);
                        if (random.Next(3) < 2)
                        {
                            if (num3 == 0)
                            {
                                layer.Cell(i - 1, k, true).FrameX = 44;
                                layer.Cell(i - 1, k, true).FrameY = 198;
                            }
                            if (num3 == 1)
                            {
                                layer.Cell(i - 1, k, true).FrameX = 44;
                                layer.Cell(i - 1, k, true).FrameY = 220;
                            }
                            if (num3 == 2)
                            {
                                layer.Cell(i - 1, k, true).FrameX = 44;
                                layer.Cell(i - 1, k, true).FrameY = 242;
                            }
                        }
                        else
                        {
                            if (num3 == 0)
                            {
                                layer.Cell(i - 1, k, true).FrameX = 66;
                                layer.Cell(i - 1, k, true).FrameY = 0;
                            }
                            if (num3 == 1)
                            {
                                layer.Cell(i - 1, k, true).FrameX = 66;
                                layer.Cell(i - 1, k, true).FrameY = 22;
                            }
                            if (num3 == 2)
                            {
                                layer.Cell(i - 1, k, true).FrameX = 66;
                                layer.Cell(i - 1, k, true).FrameY = 44;
                            }
                        }
                    }
                    if (num4 != 6 && num4 != 7)
                    {
                        continue;
                    }
                    layer.Cell(i + 1, k, true).HasTile = true;
                    layer.Cell(i + 1, k, true).TileType = 5;
                    num3 = random.Next(3);
                    if (random.Next(3) < 2)
                    {
                        if (num3 == 0)
                        {
                            layer.Cell(i + 1, k, true).FrameX = 66;
                            layer.Cell(i + 1, k, true).FrameY = 198;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i + 1, k, true).FrameX = 66;
                            layer.Cell(i + 1, k, true).FrameY = 220;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i + 1, k, true).FrameX = 66;
                            layer.Cell(i + 1, k, true).FrameY = 242;
                        }
                    }
                    else
                    {
                        if (num3 == 0)
                        {
                            layer.Cell(i + 1, k, true).FrameX = 88;
                            layer.Cell(i + 1, k, true).FrameY = 66;
                        }
                        if (num3 == 1)
                        {
                            layer.Cell(i + 1, k, true).FrameX = 88;
                            layer.Cell(i + 1, k, true).FrameY = 88;
                        }
                        if (num3 == 2)
                        {
                            layer.Cell(i + 1, k, true).FrameX = 88;
                            layer.Cell(i + 1, k, true).FrameY = 110;
                        }
                    }
                }
                int num5 = random.Next(3);
                bool flag3 = false;
                bool flag4 = false;
                if (layer.Cell(i - 1, j).HasTile && !layer.Cell(i - 1, j).HalfBlock && layer.Cell(i - 1, j).Slope == 0 && (layer.Cell(i - 1, j).TileType == 2 || layer.Cell(i - 1, j).TileType == 23 || layer.Cell(i - 1, j).TileType == 60 || layer.Cell(i - 1, j).TileType == 109 || layer._settings.DecorationRules.CanGrowModTree(layer.Cell(i - 1, j).TileType)))
                {
                    flag3 = true;
                }
                if (layer.Cell(i + 1, j).HasTile && !layer.Cell(i + 1, j).HalfBlock && layer.Cell(i + 1, j).Slope == 0 && (layer.Cell(i + 1, j).TileType == 2 || layer.Cell(i + 1, j).TileType == 23 || layer.Cell(i + 1, j).TileType == 60 || layer.Cell(i + 1, j).TileType == 109 || layer._settings.DecorationRules.CanGrowModTree(layer.Cell(i + 1, j).TileType)))
                {
                    flag4 = true;
                }
                if (!flag3)
                {
                    if (num5 == 0)
                    {
                        num5 = 2;
                    }
                    if (num5 == 1)
                    {
                        num5 = 3;
                    }
                }
                if (!flag4)
                {
                    if (num5 == 0)
                    {
                        num5 = 1;
                    }
                    if (num5 == 2)
                    {
                        num5 = 3;
                    }
                }
                if (flag3 && !flag4)
                {
                    num5 = 2;
                }
                if (flag4 && !flag3)
                {
                    num5 = 1;
                }
                if (num5 == 0 || num5 == 1)
                {
                    layer.Cell(i + 1, j - 1, true).HasTile = true;
                    layer.Cell(i + 1, j - 1, true).TileType = 5;
                    num3 = random.Next(3);
                    if (num3 == 0)
                    {
                        layer.Cell(i + 1, j - 1, true).FrameX = 22;
                        layer.Cell(i + 1, j - 1, true).FrameY = 132;
                    }
                    if (num3 == 1)
                    {
                        layer.Cell(i + 1, j - 1, true).FrameX = 22;
                        layer.Cell(i + 1, j - 1, true).FrameY = 154;
                    }
                    if (num3 == 2)
                    {
                        layer.Cell(i + 1, j - 1, true).FrameX = 22;
                        layer.Cell(i + 1, j - 1, true).FrameY = 176;
                    }
                }
                if (num5 == 0 || num5 == 2)
                {
                    layer.Cell(i - 1, j - 1, true).HasTile = true;
                    layer.Cell(i - 1, j - 1, true).TileType = 5;
                    num3 = random.Next(3);
                    if (num3 == 0)
                    {
                        layer.Cell(i - 1, j - 1, true).FrameX = 44;
                        layer.Cell(i - 1, j - 1, true).FrameY = 132;
                    }
                    if (num3 == 1)
                    {
                        layer.Cell(i - 1, j - 1, true).FrameX = 44;
                        layer.Cell(i - 1, j - 1, true).FrameY = 154;
                    }
                    if (num3 == 2)
                    {
                        layer.Cell(i - 1, j - 1, true).FrameX = 44;
                        layer.Cell(i - 1, j - 1, true).FrameY = 176;
                    }
                }
                num3 = random.Next(3);
                switch (num5)
                {
                case 0:
                    if (num3 == 0)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 88;
                        layer.Cell(i, j - 1, true).FrameY = 132;
                    }
                    if (num3 == 1)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 88;
                        layer.Cell(i, j - 1, true).FrameY = 154;
                    }
                    if (num3 == 2)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 88;
                        layer.Cell(i, j - 1, true).FrameY = 176;
                    }
                    break;
                case 1:
                    if (num3 == 0)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 0;
                        layer.Cell(i, j - 1, true).FrameY = 132;
                    }
                    if (num3 == 1)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 0;
                        layer.Cell(i, j - 1, true).FrameY = 154;
                    }
                    if (num3 == 2)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 0;
                        layer.Cell(i, j - 1, true).FrameY = 176;
                    }
                    break;
                case 2:
                    if (num3 == 0)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 66;
                        layer.Cell(i, j - 1, true).FrameY = 132;
                    }
                    if (num3 == 1)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 66;
                        layer.Cell(i, j - 1, true).FrameY = 154;
                    }
                    if (num3 == 2)
                    {
                        layer.Cell(i, j - 1, true).FrameX = 66;
                        layer.Cell(i, j - 1, true).FrameY = 176;
                    }
                    break;
                }
                if (random.Next(13) != 0)
                {
                    num3 = random.Next(3);
                    if (num3 == 0)
                    {
                        layer.Cell(i, j - num2, true).FrameX = 22;
                        layer.Cell(i, j - num2, true).FrameY = 198;
                    }
                    if (num3 == 1)
                    {
                        layer.Cell(i, j - num2, true).FrameX = 22;
                        layer.Cell(i, j - num2, true).FrameY = 220;
                    }
                    if (num3 == 2)
                    {
                        layer.Cell(i, j - num2, true).FrameX = 22;
                        layer.Cell(i, j - num2, true).FrameY = 242;
                    }
                }
                else
                {
                    num3 = random.Next(3);
                    if (num3 == 0)
                    {
                        layer.Cell(i, j - num2, true).FrameX = 0;
                        layer.Cell(i, j - num2, true).FrameY = 198;
                    }
                    if (num3 == 1)
                    {
                        layer.Cell(i, j - num2, true).FrameX = 0;
                        layer.Cell(i, j - num2, true).FrameY = 220;
                    }
                    if (num3 == 2)
                    {
                        layer.Cell(i, j - num2, true).FrameX = 0;
                        layer.Cell(i, j - num2, true).FrameY = 242;
                    }
                }
                layer.RangeFrame(i - 2, j - num2 - 1, i + 2, j + 1);
                return true;
            }
        }
        return false;
    }

    private static void AddTrees(PassLayer layer, bool undergroundOnly = false)
    {
        double num = 0.1 + layer._random.NextDouble() * 0.35;
        double num2 = 0.1 + layer._random.NextDouble() * 0.35;
        int num3 = 20;
        int num4 = (int)layer._region._worldSurface;
        if (!undergroundOnly)
        {
            for (int i = 1; i < layer._settings.Width - 1; i++)
            {
                for (int j = num3; j < num4; j++)
                {
                    if (i < 380)
                    {
                        if (layer._random.NextDouble() < num && layer.Cell(i, j).LiquidAmount == 0)
                        {
                            layer.GrowPalmTree(i, j);
                        }
                    }
                    else if (i > layer._settings.Width - 380 && layer._random.NextDouble() < num2 && layer.Cell(i, j).LiquidAmount == 0)
                    {
                        layer.GrowPalmTree(i, j);
                    }
                    int num5 = 20;
                    if (layer._settings.Drunk)
                    {
                        num5 /= 3;
                    }
                    if (layer._settings.Remix)
                    {
                        num5 /= 2;
                    }
                    if (layer.Cell(i, j).TileType == 2 && (layer._settings.Anniversary || layer._random.Next(num5) == 0))
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            layer.GrowTreeWithSettings(i, j, 616);
                        }
                        else
                        {
                            layer.GrowTreeWithSettings(i, j, 596);
                        }
                    }
                    else
                    {
                        layer.GrowTree(i, j);
                    }
                }
                if (layer._random.Next(3) == 0)
                {
                    i++;
                }
                if (layer._random.Next(4) == 0)
                {
                    i++;
                }
            }
        }
        if (!layer._settings.Remix)
        {
            return;
        }
        num3 = (int)layer._region._worldSurface;
        num4 = layer._settings.Height - 300;
        for (int k = 1; k < layer._settings.Width - 1; k++)
        {
            for (int l = num3; l < num4; l++)
            {
                int maxValue = 7;
                if (layer.Cell(k, l).TileType == 2 && (layer._settings.Anniversary || layer._random.Next(maxValue) == 0))
                {
                    if (layer._random.Next(2) == 0)
                    {
                        layer.GrowTreeWithSettings(k, l, 616);
                    }
                    else
                    {
                        layer.GrowTreeWithSettings(k, l, 596);
                    }
                }
                else
                {
                    layer.GrowTree(k, l);
                }
            }
        }
    }

}
