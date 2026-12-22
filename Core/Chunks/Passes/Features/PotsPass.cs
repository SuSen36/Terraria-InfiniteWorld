using System;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 陶罐。对应原版 "Pots" 生成段。
///
/// 原版参数：
///   num3 = maxTilesX * maxTilesY * 0.0008；大世界 8064 个
///   每个罐子：y = genRand.Next((int)GenVars.worldSurfaceHigh, maxTilesY - 10)
///             x = genRand.Next(20, maxTilesX - 20)
///   沿该列向下，先找第一个"实心且上方不是岩浆/微光"的格作为地面；再继续向下，
///   对每行 l 调 PlacePot(x, l, 28, style)：
///     x..x+1 两列、l-1..l 两行必须没有图格；l+1 两列必须 nactive、非 halfBrick、slope 0、
///     tileSolid —— 满足才写 2x2 的 28 号图格。
///   样式先取 genRand.Next(0, 4)，再按"罐底图格/墙"覆盖成对应材质的样式段：
///     147/161/162 → 4..6；60（丛林草）→ 7..9；地牢墙 → 10..12；
///     41/43/44/481/482/483 → 10..12；22/23/25 → 16..18；199/200/203/204 → 22..24；
///     367 → 31..33；226 → 28..30；墙 187/216 → 34..36；低于地狱层 → 13..15。
///   13828/13829 临时把 137、130 标成实心，让罐子能落在这些"装饰性"图格上。
///
/// 无限世界换算：
///   - 0.0008/格的面积密度 ⇒ 每 chunk 期望 0.0008×30000 = 24 个。罐子带覆盖了
///     worldSurfaceHigh 以下几乎所有高度，竖直覆盖率足够，所以这个口径直接可用：
///     列距 = 8400/8064 ≈ 1（即每列一个候选），深度在带内均匀抽取，
///     chunk 只接住落在自己行范围内的那部分，期望仍是 24 个/200x150。
///   - 原版用"进度 > 0.75 / > 0.93 就把 y 强行改成 worldSurfaceLow / maxTilesY-150"
///     来保证两头也有罐子——那是进度条副作用，区块版按均匀分布即可覆盖，故不搬。
///   - noTrapsWorldGen 专属的 138 三连块段不搬：那是特殊种子的陷阱堆，
///     与"陶罐"职责不同，且依赖世界级开关。
///   - 罐子不是箱子，不写 ctx.Chunk.Chests；罐内战利品由原版破坏逻辑（PotDropItem）决定。
/// </summary>
public sealed class PotsPass : ChunkGenPass
{
    /// <summary>原版 13856 的面积密度：每格期望罐子数 0.0008。</summary>
    private const double VanillaDensityPerTile = 0.0008;

    /// <summary>28 = 陶罐（原版 PlacePot 的 type 默认参数）。</summary>
    private const ushort PotTile = 28;

    /// <summary>物件贴图按 18 像素一格切。</summary>
    private const int FrameStep = 18;

    /// <summary>一个样式占 2 格宽、2 格高，所以样式基址按 36 走。</summary>
    private const int StyleStride = 36;

    /// <summary>陶罐的三种朝向（原版 num = genRand.Next(3) * 36）。</summary>
    private const int PotVariantCount = 3;

    /// <summary>worldSurfaceHigh 相对 WorldSurfaceBase 的偏移（与 ShiniesPass 同口径）。</summary>
    private const int WorldSurfaceHighOffset = 20;

    /// <summary>原版 y 上界 maxTilesY-10。</summary>
    private const int BottomMargin = 10;

    /// <summary>原版 Main.UnderworldLayer 的近似：世界底部 200 行是地狱。</summary>
    private const int UnderworldLayerOffset = 200;

    /// <summary>原版临时标为实心的两种图格 id。</summary>
    private const ushort ForcedSolidTileA = 137;
    private const ushort ForcedSolidTileB = 130;

    /// <summary>落点最多横跨 2 格，重放邻带时按此半径外扩。</summary>
    private const int PotReach = 2;

    private const int SaltColumn = 10701;
    private const int SaltDepth = 10702;
    private const int SaltStyleBase = 10703;
    private const int SaltVariant = 10720;

    private static readonly int BandSpacing = ComputeBandSpacing();

    private readonly int _regionalVersion;

    public PotsPass() : this(0)
    {
    }

    internal PotsPass(int regionalVersion)
        : base("Pots", 1.0f,
            category: PassCategory.ResourceAndObject,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        {
            UndergroundDecoration.Apply(ctx, new UndergroundDecoration.Work(InputVersion, static settings =>
            {
                int height = settings.Height;
                double density = height * VanillaDensityPerTile * settings.StarGameMultiplier;
                UndergroundDecoration.Distribution[] regular =
                [
                    new(0, density * 0.75, -1, height - 10),
                    new(2, density * 0.18, -1, -4),
                    new(3, density * 0.07, height - 150, height - 149)
                ];
                return settings.NoTraps ? [new(1, height * 0.0004 / (settings.Remix ? 2 : 1), -1, height - 250), .. regular] : regular;
            }, Generate, static layer =>
            {
                layer._lateSolid[130] = layer._lateSolid[137] = true;
                if (layer._settings.NoTraps) layer._lateSolid[138] = false;
            }));
        }
    }

    private static void Generate(PassLayer layer, UndergroundDecoration.Candidate? candidate)
    {
        Random random = candidate?.Random ?? layer.Random;
            layer._lateSolid[130] = layer._lateSolid[137] = true;
            double low = layer._lateInput.Low;
            double high = layer._lateInput.High;
            double starMultiplier = layer._lateInput.StarMultiplier;
                        if (layer._settings.NoTraps)
                        {
            			layer._lateSolid[138] = true;
            			int num = candidate.HasValue ? (candidate.Value.Band == 1 ? 1 : 0) : (int)((double)(layer._settings.Width * layer._settings.Height) * 0.0004);
            			if (layer._settings.Remix && !candidate.HasValue)
            			{
            				num /= 2;
            			}
            			for (int i = 0; i < num; i++)
            			{
            				int num2 = (candidate?.X ?? random.Next(50, layer._settings.Width - 50));
            				int j;
            				for (j = candidate?.Y ?? random.Next((int)layer._region._worldSurface, layer._settings.Height - 250); !layer.Cell(num2, j).HasTile && j < (candidate.HasValue ? Math.Min(layer._settings.Height - 250, candidate.Value.Y + UndergroundDecoration.SearchDepth) : layer._settings.Height - 250); j++)
            				{
            				}
            				j--;
            				if (layer.Cell(num2, j).LiquidType != LiquidID.Shimmer)
            				{
            					layer.PlaceTrapObject(num2,j,138,0);
            					layer.PlaceTrapObject(num2 + 2,j,138,0);
            					layer.PlaceTrapObject(num2 + 1,j - 2,138,0);
            				}
            			}
            			layer._lateSolid[138] = false;
            		}
                        double num3 = candidate.HasValue ? (candidate.Value.Band != 1 ? 1 : 0) : (double)(layer._settings.Width * layer._settings.Height) * 0.0008;
                            if (!candidate.HasValue) num3 *= starMultiplier;
                            for (int k = 0; (double)k < num3; k++)
                            {
                                double num4 = candidate.HasValue ? (candidate.Value.Band == 3 ? 0.95 : candidate.Value.Band == 2 ? 0.8 : 0.0) : (double)k / num3;
                                bool flag = false;
                                int num5 = 0;
                                for (int attempt = 0; !flag && (!candidate.HasValue || attempt == 0); attempt++)
                                {
                                    int num6 = candidate?.Y ?? random.Next((int)high, layer._settings.Height - 10);
                                    if (num4 > 0.93)
                                    {
                                        num6 = layer._settings.Height - 150;
                                    }
                                    else if (num4 > 0.75)
                                    {
                                        num6 = candidate.HasValue ? layer.Region.Profile.GetSurfaceYInt(layer.Geometry.GetChunkStartX(new ChunkCoord(layer._firstChunk, 0)) + candidate.Value.X) : (int)low;
                                    }
                                    int x = candidate?.X ?? random.Next(20, layer._settings.Width - 20);
                                    bool flag2 = false;
                                    for (int l = num6; l < (candidate.HasValue ? Math.Min(layer._settings.Height - 20, num6 + UndergroundDecoration.SearchDepth) : layer._settings.Height - 20); l++)
                                    {
                                        if (!flag2)
                                        {
                                            if (layer.Cell(x, l).HasTile && layer.LateSolid(layer.Cell(x, l).TileType) && layer.Cell(x, l - 1).LiquidType != LiquidID.Lava && layer.Cell(x, l - 1).LiquidType != LiquidID.Shimmer)
                                            {
                                                flag2 = true;
                                            }
                                        }
                                        else if (!((double)l < layer._region._worldSurface) || layer.Cell(x, l).WallType != 0)
                                        {
                                            int style = random.Next(0, 4);
                                            int num7 = 0;
                                            int num8 = 0;
                                            if (l < layer._settings.Height - 5)
                                            {
                                                num7 = layer.Cell(x, l + 1).TileType;
                                                num8 = layer.Cell(x, l).WallType;
                                            }
                                            if (num7 == 147 || num7 == 161 || num7 == 162)
                                            {
                                                style = random.Next(4, 7);
                                            }
                                            if (num7 == 60)
                                            {
                                                style = random.Next(7, 10);
                                            }
                                            if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(x, l).WallType))
                                            {
                                                style = random.Next(10, 13);
                                            }
                                            if (num7 == 41 || num7 == 43 || num7 == 44 || num7 == 481 || num7 == 482 || num7 == 483)
                                            {
                                                style = random.Next(10, 13);
                                            }
                                            if (num7 == 22 || num7 == 23 || num7 == 25)
                                            {
                                                style = random.Next(16, 19);
                                            }
                                            if (num7 == 199 || num7 == 203 || num7 == 204 || num7 == 200)
                                            {
                                                style = random.Next(22, 25);
                                            }
                                            if (num7 == 367)
                                            {
                                                style = random.Next(31, 34);
                                            }
                                            if (num7 == 226)
                                            {
                                                style = random.Next(28, 31);
                                            }
                                            if (num8 == 187 || num8 == 216)
                                            {
                                                style = random.Next(34, 37);
                                            }
                                            if (l > (layer._settings.Height - 200))
                                            {
                                                style = random.Next(13, 16);
                                            }
                                            if (!layer.OceanDepths(x, l) && layer.Cell(x, l).LiquidType != LiquidID.Shimmer && TryLatePot(layer, x, l, style))
                                            {
                                                flag = true;
                                                break;
                                            }
                                            num5++;
                                            if (num5 >= 10000)
                                            {
                                                flag = true;
                                                break;
                                            }
                                        }
                                    }
                                }
                            }
    }

    private static int ComputeBandSpacing()
    {
        double count = VanillaDensityPerTile * GenDensity.VanillaLargeMaxTilesX * GenDensity.VanillaLargeMaxTilesY;
        if (count <= 0.0)
        {
            return GenDensity.VanillaLargeMaxTilesX;
        }

        return Math.Max(1, (int)Math.Round(GenDensity.VanillaLargeMaxTilesX / count));
    }

    /// <summary>
    /// 从 startLocalY 向下找第一处能放罐子的行（返回罐子底行 = PlacePot 的 y）。
    ///
    /// 原版是先找地面、再从地面下一行继续找"2x2 fitting 且下方托底"的行，所以等价于
    /// "从起点向下找第一处 2x2 空位 + 托底"。扫出本 chunk 就放弃：相邻 chunk 对同一条带
    /// 会得出同样结论，不会两边各放一个。
    /// </summary>
    private static int FindPotRow(ChunkGenContext ctx, int localX, int startLocalY)
    {
        int bottomLimit = ctx.Geometry.Height - 2;
        int top = Math.Max(1, startLocalY);

        for (int localY = top; localY <= bottomLimit; localY++)
        {
            if (CanPlacePot(ctx, localX, localY))
            {
                return localY;
            }
        }

        return int.MinValue;
    }

    /// <summary>对应 PlacePot 的判定：两列、上一行与本行皆空，下一行两列都是可承托的实心块。</summary>
    private static bool CanPlacePot(ChunkGenContext ctx, int localX, int localY)
    {
        for (int dx = 0; dx < 2; dx++)
        {
            if (ctx.Chunk[localX + dx, localY - 1].HasTile || ctx.Chunk[localX + dx, localY].HasTile)
            {
                return false;
            }
        }

        for (int dx = 0; dx < 2; dx++)
        {
            TileSnapshot support = ctx.Chunk[localX + dx, localY + 1];
            if (!support.HasTile || support.HalfBlock || support.Slope != 0 || !IsPotSupportSolid(support.TileType))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 原版在 pot pass 期间把 137/130 临时标成实心，这里用同一组白名单判定，
    /// 不去改 Main.tileSolid 全局表（那样会污染同 chunk 上其他 pass 的判定）。
    /// </summary>
    private static bool IsPotSupportSolid(ushort tileType)
    {
        if (tileType == ForcedSolidTileA || tileType == ForcedSolidTileB)
        {
            return true;
        }

        return tileType < Main.tileSolid.Length && Main.tileSolid[tileType];
    }

    /// <summary>
    /// 样式判定链，逐条照抄原版：每条分支用固定盐的哈希取值，因此带号相同的候选
    /// 在任何 chunk 重放都得到同一 style，不依赖前面的分支是否命中。
    /// </summary>
    private static int ResolveStyle(ChunkGenContext ctx, long band, int localX, int potRow, int underworldLayer)
    {
        int style = ctx.HashRange(band, SaltStyleBase + 0, 0, 4);

        // 罐底图格（原版 num7 = Main.tile[x, l + 1].type）与罐体所在行的墙（num8）。
        ushort support = ctx.Chunk[localX, potRow + 1].TileType;
        ushort wall = ctx.Chunk[localX, potRow].WallType;

        switch (support)
        {
            case 147:
            case 161:
            case 162:
                style = ctx.HashRange(band, SaltStyleBase + 1, 4, 7);
                break;
        }

        if (support == 60)
        {
            style = ctx.HashRange(band, SaltStyleBase + 2, 7, 10);
        }

        if (IsDungeonWall(wall))
        {
            style = ctx.HashRange(band, SaltStyleBase + 3, 10, 13);
        }

        switch (support)
        {
            case 41:
            case 43:
            case 44:
            case 481:
            case 482:
            case 483:
                style = ctx.HashRange(band, SaltStyleBase + 4, 10, 13);
                break;
        }

        switch (support)
        {
            case 22:
            case 23:
            case 25:
                style = ctx.HashRange(band, SaltStyleBase + 5, 16, 19);
                break;
        }

        switch (support)
        {
            case 199:
            case 200:
            case 203:
            case 204:
                style = ctx.HashRange(band, SaltStyleBase + 6, 22, 25);
                break;
        }

        if (support == 367)
        {
            style = ctx.HashRange(band, SaltStyleBase + 7, 31, 34);
        }

        if (support == 226)
        {
            style = ctx.HashRange(band, SaltStyleBase + 8, 28, 31);
        }

        if (wall == 187 || wall == 216)
        {
            style = ctx.HashRange(band, SaltStyleBase + 9, 34, 37);
        }

        if (ctx.GlobalY(potRow) > underworldLayer)
        {
            style = ctx.HashRange(band, SaltStyleBase + 10, 13, 16);
        }

        return style;
    }

    private static bool IsDungeonWall(ushort wallType)
    {
        return wallType < Main.wallDungeon.Length && Main.wallDungeon[wallType];
    }

    /// <summary>
    /// 对应 PlacePot 的写格：frameX = variant*36 + dx*18，
    /// frameY = (dy+1)*18 + style*36 —— 上排 dy=-1 得 0，下排 dy=0 得 18。
    /// </summary>
    private static void PlacePot(ChunkGenContext ctx, int localX, int potRow, int style, int variant)
    {
        int variantOffset = variant * StyleStride;

        for (int dx = 0; dx < 2; dx++)
        {
            for (int dy = -1; dy < 1; dy++)
            {
                int x = localX + dx;
                int y = potRow + dy;
                TileSnapshot tile = ctx.Chunk[x, y];
                tile.HasTile = true;
                tile.TileType = PotTile;
                tile.FrameX = (short)(variantOffset + dx * FrameStep);
                tile.FrameY = (short)((dy + 1) * FrameStep + style * StyleStride);
                tile.Slope = 0;
                tile.HalfBlock = false;
                tile.Inactive = false;
                tile.LiquidAmount = 0;
                tile.LiquidType = (ushort)LiquidID.Water;
                ctx.Chunk[x, y] = tile;
            }
        }
    }

    private static bool TryLatePot(PassLayer layer, int x, int y, int style)
    {
        Random random = layer.DecorationRandom ?? layer.Random;
        bool valid = !(layer._settings.Remix && x > layer._settings.Width * 0.48 && x < layer._settings.Width * 0.52 && y > layer._settings.Height - 220);
        for (int col=x;col<x+2;col++)
        {
            TileSnapshot floor=layer.Cell(col,y+1);
            valid &= !layer.Cell(col,y-1).HasTile && !layer.Cell(col,y).HasTile && floor.HasTile && !floor.Inactive && !floor.HalfBlock && floor.Slope==0 && layer.LateSolid(floor.TileType);
        }
        if (valid)
        {
            int frame=random.Next(3)*36;
            for (int dx=0;dx<2;dx++)
                for (int dy=0;dy<2;dy++)
                {
                    ref TileSnapshot tile=ref layer.Cell(x+dx,y-1+dy,true);
                    tile.HasTile=true; tile.TileType=28; tile.FrameX=(short)(frame+dx*18); tile.FrameY=(short)(style*36+dy*18); tile.HalfBlock=false;
                }
        }
        return valid;
    }
}
