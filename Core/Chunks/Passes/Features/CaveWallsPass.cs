using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 洞穴背景墙。对应原版 "Cave Walls" 生成段。
///
/// 原版参数：
///   第一段：count = maxTilesX * 0.04（大世界 336），maxTileCount = 1500
///     x ∈ [200, maxTilesX-200]，y ∈ [(worldSurface+rockLayer)/2, maxTilesY-220)
///     countTiles(jungle:false, lavaOk:true) 要求 [10, 1500)，最多重试 500 次；成功后
///     按附近材质选墙：蘑菇 > 岩*0.75 → 80；有冰 → 40/71；有岩浆 → 79；
///     否则 rand(4) 取 59/61/170/171，再 Spread.Wall(x, y, wall)。
///   第二段：count = maxTilesX * 0.02
///     x ∈ [200, maxTilesX-200]，y ∈ [worldSurface, lavaLine)；候选点墙必须是 64（丛林墙），
///     且不在房屋墙/244 上，然后 Spread.Wall2(x, y, 15)。
///
/// Spread.Wall（110-197）是**无界洪水填充**：从起点 BFS，洞内空且无墙的格刷上目标墙并扩散；
/// 撞到实心/有墙的格则只在"实心但没墙"的面上补一层墙。
///
/// 无限世界换算：
///   - 数量按面积密度折算成列距：第一段 8400/336 = 25，第二段 8400/168 = 50；
///     深度在带内哈希抽取，chunk 内期望数自动等于 count×chunkArea/bandArea，
///     世界平均回到 count/336（面积密度口径）。
///   - 原版靠 countTiles(10..1500) + 500 次重试保证"落在一条洞穴里"；区块版改为
///     "候选点必须是空腔"，落在实心岩体里的候选一步就撞墙，直接放弃。
///   - 选墙规则里的 shroomCount/iceCount/lavaCount 是 countTiles 的产物，区块版用
///     群系与邻域岩浆近似：Mushroom→80、Snow→40/71、Underworld→79、其余 59/61/170/171，
///     并把"邻域确实有岩浆"作为 79 的附加条件，避免整段深带都刷成岩浆墙。
///   - 洪水填充裁到本 chunk（越界邻格视为边界），并设访问上限 <see cref="MaxVisitedCells"/>；
///     接缝两侧各自收边，因此边界上可能留一格未刷墙，但不会读到未生成的图格。
/// </summary>
public sealed class CaveWallsPass : ChunkGenPass
{
    /// <summary>第一段数量 = maxTilesX * 0.04（大世界 336）⇒ 列距 25。</summary>
    private const int PrimaryCount = 336;

    /// <summary>第二段数量 = maxTilesX * 0.02（大世界 168）⇒ 列距 50。</summary>
    private const int JungleCount = 168;

    /// <summary>单条带的 BFS 访问上限。</summary>
    private const int MaxVisitedCells = 1500;

    /// <summary>原版 y 上界 maxTilesY-220。</summary>
    private const int BottomMargin = 220;

    /// <summary>第二段判定的丛林墙 id（原版 wall == 64）。</summary>
    private const ushort JungleWall = 64;

    /// <summary>第二段刷的墙 id（原版 Spread.Wall2(x3, y3, 15)）。</summary>
    private const ushort JungleCaveWall = 15;

    /// <summary>原版排除的墙：房屋墙与 244。</summary>
    private const ushort ExcludedWall = 244;

    /// <summary>第二段要求候选点附近有岩浆才算"岩浆墙"，采样半径。</summary>
    private const int LavaSampleRadius = 12;

    private const int SaltColumn = 11101;
    private const int SaltDepth = 11102;
    private const int SaltWallKind = 11103;
    private const int SaltJungleColumn = 11104;
    private const int SaltJungleDepth = 11105;

    private static readonly int PrimarySpacing = Spacing(PrimaryCount);
    private static readonly int JungleSpacing = Spacing(JungleCount);

    private readonly int _regionalVersion;

    public CaveWallsPass() : this(0)
    {
    }

    internal CaveWallsPass(int regionalVersion)
        : base("Cave Walls", 1.0f,
            category: PassCategory.CaveAndCarving,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            ushort crackedBrick = layer._region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
            layer._caveCrackedBrick = crackedBrick;
            layer._caveTempleSolid = true;
            layer.Caves._caveLimit = 1500;
            // 同一来源带、同一壁种内只加墙不改连通性。失败洞室中的任一已访空格都不必再次洪泛。
            int height = layer._settings.Height;
            ulong[] rejected = new ulong[(layer._settings.Width * height + 63) / 64];
            List<int> dirtyWords = new();
            // 只有完整四连通区域小于计数上限时才会扩散，边缘实心格也属于试画范围。
            layer.BindColumns((layer.Caves._caveLimit, 0, layer._settings.Height), column =>
            {
                for (int band = 0; band < 3; band++)
                {
                    if (band == 1 && !layer._settings.Remix) continue;
                    foreach (int word in dirtyWords) rejected[word] = 0;
                    dirtyWords.Clear();
                    int retries = band == 2 ? 1000 : 500;
                    foreach ((int? candidateX, Random random) in FeatureSources.Attempts(layer,
                        (band, band == 2 ? 0.02 : 0.04, 0), column))
                    {
                        int x = candidateX!.Value;
                        for (int attempt = 0; attempt <= retries; attempt++)
                        {
                            int y;
                            if (band == 2) y = random.Next(layer._region._worldSurface, layer._region._holeLavaLine);
                            else if (band == 1) y = random.Next(layer._region._rockLayer, layer._settings.Height - 350);
                            else
                            {
                                y = random.Next((layer._region._worldSurface + layer._region._rockLayer) / 2, layer._settings.Height - 220);
                                if (layer._settings.Remix) y = random.Next(layer._region._worldSurface + 25, layer._region._rockLayer);
                            }
                            if (band == 2 && layer.Cell(x, y).WallType != 64) continue;
                            int index = x * height + y;
                            if ((rejected[index >> 6] & (1UL << (index & 63))) != 0) continue;
                            int count = layer.CountCave(x, y, jungle: band == 2, lavaOk: band == 0);
                            if (count < 10 || count >= layer.Caves._caveLimit)
                            {
                                foreach (int word in layer.Caves.TouchedWords)
                                {
                                    if (rejected[word] == 0) dirtyWords.Add(word);
                                    rejected[word] |= layer.Caves.Visited![word];
                                }
                                continue;
                            }
                            if (attempt == retries) continue;
                            if (band == 1 && (layer.Caves._caveIce > 0 || layer.Caves._caveLava > 0 || layer.Caves._caveSand > 0)) break;
                            ushort wall;
                            if (band == 0)
                            {
                                int variant = random.Next(2);
                                wall = layer.Caves._caveShroom > layer.Caves._caveRock * 0.75 ? (ushort)80 : layer.Caves._caveIce > 0 ? (ushort)(variant == 0 ? 40 : 71) : layer.Caves._caveLava > 0 ? (ushort)79 : random.Next(4) switch { 0 => (ushort)59, 1 => (ushort)61, 2 => (ushort)170, _ => (ushort)171 };
                            }
                            else wall = band == 2 ? (ushort)15 : (ushort)(random.Next(2) == 0 ? 2 : 63);
                            SpreadCaveWall(layer, new Point(x, y), wall);
                            break;
                        }
                    }
                }
            });
        });
    }

    private static int Spacing(int count)
    {
        if (count <= 0)
        {
            return GenDensity.VanillaLargeMaxTilesX;
        }

        return Math.Max(1, (int)Math.Round(GenDensity.VanillaLargeMaxTilesX / (double)count));
    }

    private static void ScatterPrimaryWalls(ChunkGenContext ctx, int minY, int maxY)
    {
        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;
        long firstBand = ChunkGeometry.FloorDiv(chunkStartX - PrimarySpacing, PrimarySpacing);
        long lastBand = ChunkGeometry.FloorDiv(chunkEndX + PrimarySpacing, PrimarySpacing);

        for (long band = firstBand; band <= lastBand; band++)
        {
            long globalX = band * PrimarySpacing + ctx.HashRange(band, SaltColumn, 0, PrimarySpacing);
            if (!ctx.IsInChunkX(globalX))
            {
                continue;
            }

            int startY = ctx.HashRange(band, SaltDepth, minY, maxY);
            if (!ctx.IsInChunkY(startY))
            {
                continue;
            }

            int localX = ctx.LocalX(globalX);
            int localY = ctx.LocalY(startY);

            // 候选点必须在空腔里：墙是"刷在洞壁上"的，落在实心岩体里 BFS 立刻停。
            if (ctx.Chunk[localX, localY].HasTile)
            {
                continue;
            }

            ushort wall = PickWall(ctx, band, globalX, localX, localY);
            WallBfs(ctx, localX, localY, wall);
        }
    }

    /// <summary>
    /// 原版的选墙规则，用群系 + 邻域岩浆替代 countTiles 的产物。
    /// </summary>
    private static ushort PickWall(ChunkGenContext ctx, long band, long globalX, int localX, int localY)
    {
        BiomeType biome = ctx.BiomeStream.GetBiomeAt(globalX, 0);
        if (biome == BiomeType.Mushroom)
        {
            return 80;
        }

        if (biome == BiomeType.Snow)
        {
            // 原版：iceCount > 0 时 40 或 71 二选一。
            return ctx.HashRange(band, SaltWallKind, 0, 2) == 0 ? (ushort)40 : (ushort)71;
        }

        if (biome == BiomeType.Underworld || HasLavaNearby(ctx, localX, localY))
        {
            return 79;
        }

        // 原版：rand(4) 映射到 59/61/170/171。
        return ctx.HashRange(band, SaltWallKind + 1, 0, 4) switch
        {
            0 => 59,
            1 => 61,
            2 => 170,
            _ => 171
        };
    }

    private static void ScatterJungleWalls(ChunkGenContext ctx, int minY, int maxY)
    {
        long chunkStartX = ctx.ChunkStartX;
        long chunkEndX = chunkStartX + ctx.Geometry.Width;
        long firstBand = ChunkGeometry.FloorDiv(chunkStartX - JungleSpacing, JungleSpacing);
        long lastBand = ChunkGeometry.FloorDiv(chunkEndX + JungleSpacing, JungleSpacing);

        for (long band = firstBand; band <= lastBand; band++)
        {
            long globalX = band * JungleSpacing + ctx.HashRange(band, SaltJungleColumn, 0, JungleSpacing);
            if (!ctx.IsInChunkX(globalX))
            {
                continue;
            }

            int startY = ctx.HashRange(band, SaltJungleDepth, minY, maxY);
            if (!ctx.IsInChunkY(startY))
            {
                continue;
            }

            int localX = ctx.LocalX(globalX);
            int localY = ctx.LocalY(startY);
            ushort wall = ctx.Chunk[localX, localY].WallType;

            // 原版 13678/13687：只从丛林墙（64）出发，且不碰房屋墙与 244。
            if (wall != JungleWall || wall == ExcludedWall)
            {
                continue;
            }

            WallBfs(ctx, localX, localY, JungleCaveWall);
        }
    }

    /// <summary>
    /// 对应 Spread.Wall 的 BFS：洞内空且无墙的格刷目标墙并扩散；
    /// 撞到"实心但没墙"的格只补一层墙，不再扩散。
    /// </summary>
    private static void WallBfs(ChunkGenContext ctx, int startLocalX, int startLocalY, ushort wall)
    {
        var queue = new Queue<(int X, int Y)>();
        var visited = new HashSet<long>();
        queue.Enqueue((startLocalX, startLocalY));

        int visitedCount = 0;
        while (queue.Count > 0 && visitedCount < MaxVisitedCells)
        {
            (int x, int y) = queue.Dequeue();
            long key = ((long)x << 32) ^ (uint)y;
            if (!visited.Add(key))
            {
                continue;
            }

            visitedCount++;
            TileSnapshot tile = ctx.Chunk[x, y];

            if (tile.HasTile || tile.WallType != 0)
            {
                // 只在"实心且无墙"的面上补墙。
                if (tile.HasTile && tile.WallType == 0)
                {
                    tile.WallType = wall;
                    ctx.Chunk[x, y] = tile;
                }

                continue;
            }

            tile.WallType = wall;
            ctx.Chunk[x, y] = tile;

            Enqueue(ctx, queue, x - 1, y);
            Enqueue(ctx, queue, x + 1, y);
            Enqueue(ctx, queue, x, y - 1);
            Enqueue(ctx, queue, x, y + 1);
        }
    }

    private static bool HasLavaNearby(ChunkGenContext ctx, int localX, int localY)
    {
        int minX = Math.Max(0, localX - LavaSampleRadius);
        int maxX = Math.Min(ctx.Geometry.Width - 1, localX + LavaSampleRadius);
        int minY = Math.Max(0, localY - LavaSampleRadius);
        int maxY = Math.Min(ctx.Geometry.Height - 1, localY + LavaSampleRadius);

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                TileSnapshot tile = ctx.Chunk[x, y];
                if (tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void Enqueue(ChunkGenContext ctx, Queue<(int X, int Y)> queue, int x, int y)
    {
        if (x < 0 || x >= ctx.Geometry.Width || y < 0 || y >= ctx.Geometry.Height)
        {
            return;
        }

        queue.Enqueue((x, y));
    }

    private static void SpreadCaveWall(PassLayer layer, Point start, ushort wall)
    {
        Queue<Point> pending = new();
        HashSet<Point> scheduled = new() { start };
        pending.Enqueue(start);
        int air = 0;
        while (pending.TryDequeue(out Point point))
        {
            int x = point.X, y = point.Y;
            if (x < 1 || x >= layer._settings.Width - 1 || y < 1 || y >= layer._settings.Height - 1) continue;
            ref TileSnapshot tile = ref layer.Cell(x, y);
            bool replace = wall == 15;
            if (replace ? tile.WallType == wall || tile.WallType is 4 or 40 or 3 or 87 or 34 : tile.WallType != 0) continue;
            bool solid = tile.HasTile && layer.CaveSolid(x, y);
            if (replace && !solid && ++air >= 5000) continue;
            layer.Cell(x, y, true).WallType = wall;
            if (solid) continue;
            foreach (Point offset in CaveWallSpread.CaveNeighbors)
            {
                Point neighbor = new(x + offset.X, y + offset.Y);
                if (scheduled.Add(neighbor)) pending.Enqueue(neighbor);
            }
        }
    }

}