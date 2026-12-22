using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 宝石洞保留母本的计数、矿化、宝石掩码与邻格刷新。
/// 正式模式使用全局来源密度，限制候选尝试次数和洞穴扩散范围。
/// </summary>
public sealed class GemCavesPass : StructurePass
{
    /// <summary>原版：maxTilesX * 0.003，大世界 25 个。</summary>
    private const int GemCaveCount = 25;

    /// <summary>单条带的 BFS 访问上限，防止一条连通洞穴吃满整个 chunk 的预算。</summary>
    private const int MaxVisitedCells = 1800;

    /// <summary>单条带最多装饰多少个空腔格：原版 maxTileCount = 300，留一倍余量。</summary>
    private const int MaxCaveCells = 600;

    /// <summary>原版 y 上界 maxTilesY-230。</summary>
    private const int BottomMargin = 230;

    /// <summary>原版 y 下界相对 rockLayer 的偏移。</summary>
    private const int RockLayerOffset = 30;

    /// <summary>178 = 宝石簇（贴图按样式 = 宝石序号切）。</summary>
    private const ushort GemClusterTile = 178;

    /// <summary>宝石墙基址：原版 559 行 tile.wall = 48 + randGem()。</summary>
    private const int GemWallBase = 48;

    /// <summary>矿化后 1/20 才出真宝石，其余写成石头（原版 randGemTile）。</summary>
    private const int GemTileOneIn = 20;

    /// <summary>原版 Spread.Gem 的"可成矿"白名单（Gemmable，824-831）。</summary>
    private static readonly ushort[] GemmableTiles = { 0, 1, 40, 59, 60, 70, 147, 161 };

    /// <summary>原版 randGemTile 的 0..5 到图格 id 的映射。</summary>
    private static readonly ushort[] GemTiles = { 67, 66, 63, 65, 64, 68 };

    private const int SaltColumn = 10901;
    private const int SaltDepth = 10902;
    private const int SaltMask = 10903;
    private const int SaltPick = 10904;
    private const int SaltWallGem = 10905;
    private const int SaltClusterStyle = 10906;
    private const int SaltTileGem = 10907;
    private const int SaltMineralize = 10908;

    private static readonly int BandSpacing = ComputeBandSpacing();

    private readonly int _regionalVersion;

    public GemCavesPass() : this(0)
    {
    }

    internal GemCavesPass(int regionalVersion)
        : base("Gem Caves", StructureType.Custom, 20, 1.0f,
        readScope: PassReadScope.TargetPlusLocalNeighbor,
        writeScope: regionalVersion > 0 ? PassWriteScope.TargetChunkOnly : PassWriteScope.CrossChunkDirectWrite)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            ushort crackedBrick = layer._region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
            double starMultiplier = layer._settings.StarGameMultiplier;
            layer.LateCaveFraming = true;
            layer._caveCrackedBrick = crackedBrick;
            layer.FrameCaveGems = true;
            layer._caveWoodSolid = layer._caveIceSolid = true;
            layer.Caves._caveLimit = 300;
            double density = 0.003 * (layer._settings.Anniversary ? 1.5 : 1) * starMultiplier;
            int reach = (int)Math.Sqrt(MaxCaveCells) + RegionalTerrain.FrameDepthLimit + 2;
            layer.BindColumns((reach, 0, layer._settings.NotTheBees ? 0 : layer._settings.Height), column =>
            {
                foreach (PlantPlacement.Trial candidate in layer.Trials((SaltColumn, density, 0), column))
                {
                    if ((candidate.X < 5 || candidate.X >= layer._settings.Width - 5)) continue;
                    Random random = candidate.RandomForShape();
                    int attemptLimit = JungleChestPlacement.CandidateAttempts;
                    int num2 = 0;
                    int x = candidate.X;
                    int y = random.Next(((int)layer._region.Rock[x]) + 30, layer._settings.Height - 230);
                    if (layer._settings.Remix)
                    {
                        y = random.Next(((int)layer._region.Surface[x]) + 30, ((int)layer._region.Rock[x]) - 30);
                    }
                    int num3 = layer.CountCave(x, y);
                    while ((num3 >= 300 || num3 < 50 || layer.Caves._caveLava > 0 || layer.Caves._caveIce > 0 || layer.Caves._caveRock == 0) && num2 < attemptLimit)
                    {
                        num2++;
                        x = candidate.X;
                        y = random.Next(((int)layer._region.Rock[x]) + 30, layer._settings.Height - 230);
                        if (layer._settings.Remix)
                        {
                            y = random.Next(((int)layer._region.Surface[x]) + 30, ((int)layer._region.Rock[x]) - 30);
                        }
                        num3 = layer.CountCave(x, y);
                    }
                    if (num2 < attemptLimit)
                    {
                        SpreadGemCave(layer, x, y);
                    }
                }
            });
        });
    }

    private static int ComputeBandSpacing()
    {
        return Math.Max(1, (int)Math.Round(GenDensity.VanillaLargeMaxTilesX / (double)GemCaveCount));
    }

    /// <summary>
    /// 对应 gemCave 的掩码摇法：先必亮一种，再对 6 种各掷 1/6。
    /// 用 band 派生的哈希代替 genRand，使同一条带在任何 chunk 上得到同一套宝石。
    /// </summary>
    private static bool[] BuildGemMask(ChunkGenContext ctx, long band)
    {
        var mask = new bool[GemTiles.Length];
        mask[ctx.HashRange(band, SaltMask, 0, GemTiles.Length)] = true;

        for (int i = 0; i < mask.Length; i++)
        {
            if (ctx.HashRange(band, SaltMask + 1 + i, 0, 6) == 0)
            {
                mask[i] = true;
            }
        }

        return mask;
    }

    /// <summary>掩码里随机取一种点亮的宝石；掩码全灭时退回第 0 种（BuildGemMask 保证至少一种）。</summary>
    private static int PickGem(ChunkGenContext ctx, long band, bool[] gemMask, int salt)
    {
        int pick = ctx.HashRange(band, salt, 0, GemTiles.Length);
        if (gemMask[pick])
        {
            return pick;
        }

        for (int i = 0; i < gemMask.Length; i++)
        {
            if (gemMask[i])
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>
    /// 对应 Spread.Gem 的 BFS：洞内空腔刷宝石墙（半概率加一颗宝石簇），
    /// 撞到实心面则把可成矿的格同上下左右一起矿化。
    /// </summary>
    private static void PaintGemCave(ChunkGenContext ctx, int startLocalX, int startLocalY, long band, bool[] gemMask)
    {
        Queue<(int X, int Y)> queue = new();
        HashSet<long> queued = new();
        HashSet<long> visited = new();
        long startKey = ((long)startLocalX << 32) ^ (uint)startLocalY;
        queued.Add(startKey);
        queue.Enqueue((startLocalX, startLocalY));

        int visitedCount = 0;
        int caveCells = 0;

        while (queue.Count > 0 && visitedCount < MaxVisitedCells && caveCells < MaxCaveCells)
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
                if (tile.HasTile && IsGemmable(tile.TileType))
                {
                    tile.TileType = RollGemTile(ctx, band, gemMask);
                    ctx.Chunk[x, y] = tile;
                    MineralizeNeighbours(ctx, x, y, band, gemMask);
                }

                continue;
            }

            caveCells++;

            // 原版 558：洞内先铺宝石墙；559-562 半概率再放宝石簇。
            tile.WallType = (ushort)(GemWallBase + PickGem(ctx, band, gemMask, SaltWallGem));
            if (ctx.HashRange(band, SaltClusterStyle + caveCells, 0, 2) == 0)
            {
                int style = PickGem(ctx, band, gemMask, SaltClusterStyle);
                tile.HasTile = true;
                tile.TileType = GemClusterTile;
                tile.FrameX = (short)(style * 18);
                tile.FrameY = 0;
                tile.Slope = 0;
                tile.HalfBlock = false;
                tile.LiquidAmount = 0;
                tile.LiquidType = (ushort)LiquidID.Water;
            }

            ctx.Chunk[x, y] = tile;

            Enqueue(ctx, queue, queued, x - 1, y);
            Enqueue(ctx, queue, queued, x + 1, y);
            Enqueue(ctx, queue, queued, x, y - 1);
            Enqueue(ctx, queue, queued, x, y + 1);
        }
    }

    /// <summary>实心面矿化时，把上下左右同样"可成矿"的格也一起矿化。</summary>
    private static void MineralizeNeighbours(ChunkGenContext ctx, int x, int y, long band, bool[] gemMask)
    {
        TryMineralize(ctx, x - 1, y, band, gemMask);
        TryMineralize(ctx, x + 1, y, band, gemMask);
        TryMineralize(ctx, x, y - 1, band, gemMask);
        TryMineralize(ctx, x, y + 1, band, gemMask);
    }

    private static void TryMineralize(ChunkGenContext ctx, int x, int y, long band, bool[] gemMask)
    {
        if (x < 0 || x >= ctx.Geometry.Width || y < 0 || y >= ctx.Geometry.Height)
        {
            return;
        }

        TileSnapshot tile = ctx.Chunk[x, y];
        if (!tile.HasTile || !IsGemmable(tile.TileType))
        {
            return;
        }

        tile.TileType = RollGemTile(ctx, band, gemMask);
        ctx.Chunk[x, y] = tile;
    }

    /// <summary>原版 randGemTile：1/20 出宝石，否则写成 1 号石头。</summary>
    private static ushort RollGemTile(ChunkGenContext ctx, long band, bool[] gemMask)
    {
        int roll = ctx.HashRange(band, SaltTileGem, 0, GemTileOneIn);
        if (roll != 0)
        {
            return 1;
        }

        return GemTiles[PickGem(ctx, band, gemMask, SaltTileGem + 1)];
    }

    private static bool IsGemmable(ushort tileType)
    {
        for (int i = 0; i < GemmableTiles.Length; i++)
        {
            if (GemmableTiles[i] == tileType)
            {
                return true;
            }
        }

        return false;
    }

    private static void Enqueue(ChunkGenContext ctx, Queue<(int X, int Y)> queue, HashSet<long> queued, int x, int y)
    {
        if (x < 0 || x >= ctx.Geometry.Width || y < 0 || y >= ctx.Geometry.Height)
        {
            return;
        }

        long key = ((long)x << 32) ^ (uint)y;
        if (queued.Add(key))
        {
            queue.Enqueue((x, y));
        }
    }

    private static void SpreadGemCave(PassLayer layer, int startX, int startY)
    {
        Random random = layer.FeatureRandom((startX, startY, SaltMask));
        const int gemCount = 6;
        int gemMask = 1 << random.Next(gemCount);
        for (int i = 0; i < gemCount; i++) if (random.Next(gemCount) == 0) gemMask |= 1 << i;
        Queue<Point> queue = new();
        HashSet<Point> queued = new();
        HashSet<Point> visited = new();
        Point startPoint = new(startX, startY);
        queued.Add(startPoint);
        queue.Enqueue(startPoint);
        while (((visited.Count < MaxVisitedCells)) && queue.TryDequeue(out Point point))
        {
            int x = point.X, y = point.Y;
            if (x < 1 || y < 1 || x >= layer._settings.Width - 1 || y >= layer._settings.Height - 1) continue;
            if ((long)(x - startX) * (x - startX) + (long)(y - startY) * (y - startY) > MaxCaveCells) continue;
            if (!visited.Add(point)) continue;
            ref TileSnapshot tile = ref layer.Cell(x, y);
            if (layer.CaveSolid(x, y) || tile.WallType != 0)
            {
                if (!tile.HasTile) continue;
                TransformRock(x, y);
                foreach (Point offset in CaveWallSpread.CaveNeighbors) TransformRock(x + offset.X, y + offset.Y);
                continue;
            }
            layer.Cell(x, y, true).WallType = (ushort)(48 + ChooseGem());
            if (!tile.HasTile && random.Next(2) == 0) PlaceExposedGem(layer, point, ChooseGem());
            foreach (Point offset in CaveWallSpread.CaveNeighbors)
            {
                Point next = new(x + offset.X, y + offset.Y);
                if (queued.Add(next)) queue.Enqueue(next);
            }
        }

        int ChooseGem()
        {
            int gem;
            do { gem = random.Next(gemCount); } while ((gemMask & (1 << gem)) == 0);
            return gem;
        }

        void TransformRock(int x, int y)
        {
            ushort type = layer.Cell(x, y).TileType;
            if (type is 0 or 1 or 40 or 59 or 60 or 70 or 147 or 161)
            {
                ushort gem = random.Next(20) != 0 ? (ushort)1 : ChooseGem() switch { 0 => (ushort)67, 1 => (ushort)66, 2 => (ushort)63, 3 => (ushort)65, 4 => (ushort)64, _ => (ushort)68 };
                if (type != gem) layer.Cell(x, y, true).TileType = gem;
            }
        }
    }

    private static void PlaceExposedGem(PassLayer layer, Point point, int style)
    {
        int x = point.X, y = point.Y;
        Random random = layer.FeatureRandom((x, y, SaltClusterStyle));
        ref TileSnapshot tile = ref layer.Cell(x, y, true);
        tile.HalfBlock = false;
        tile.FrameX = tile.FrameY = 0;
        if (layer.CaveSolid(x - 1, y) && layer.Cell(x - 1, y).TileType != 10 || layer.CaveSolid(x + 1, y) && layer.Cell(x + 1, y).TileType != 10 || layer.CaveSolid(x, y - 1) || layer.CaveSolid(x, y + 1))
        {
            tile.HasTile = true;
            tile.TileType = 178;
            tile.FrameX = (short)(style * 18);
            tile.FrameY = (short)(random.Next(3) * 18);
            layer.FrameStructureNeighbors(x, y);
            layer.FrameStructureNeighbors(x, y);
        }
    }
}
