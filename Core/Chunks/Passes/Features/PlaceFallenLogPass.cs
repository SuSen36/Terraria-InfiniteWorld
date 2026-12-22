using System;
using Terraria;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>倒木使用真实的三格支撑和两行物件帧，供后续花丛读取落点。</summary>
public sealed class PlaceFallenLogPass : ChunkGenPass
{
    /// <summary>原版数量：maxTilesX / 2100，大世界 4 棵。</summary>
    private const int LogCount = GenDensity.VanillaLargeMaxTilesX / 2100;

    /// <summary>488 = 倒木图格（原版 <c>PlaceTile</c>）。</summary>
    private const ushort FallenLogTile = 488;

    /// <summary>2 = 土（原版要求三格都是 2 号土）。</summary>
    private const ushort DirtTile = 2;

    /// <summary>原版：y 从 10 行开始找地表。</summary>
    private const int SkyScanStart = 10;

    /// <summary>原版：地面比 worldSurface-10 更深就放弃。</summary>
    private const int SurfaceDepthSlack = 10;

    /// <summary>原版：倒木上方 ±10 格必须是空的（这里用两个方向同一半径）。</summary>
    private const int ClearanceRadius = 10;

    private const int CandidateStep = 73;
    private const int ContinuousTrials = ChunkGeometry.DefaultWidth;
    private const int ReferenceTrials = 50000;
    private const int RelaxedTrials = 5000;
    private const int ExclusionRadius = 50;
    private const int SaltColumn = 11201;
    private const int SaltJitter = 11202;

    private static readonly int BandSpacing = Spacing(LogCount);

    private readonly int _regionalVersion;

    public PlaceFallenLogPass() : this(0)
    {
    }

    internal PlaceFallenLogPass(int regionalVersion)
        : base("Place Fallen Log", 0.5f,
            category: PassCategory.SurfaceDecoration,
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
            TerrainRegionSettings settings = layer.Region.Settings;
            int bottom = settings.Remix ? settings.Height - 350 : (int)layer.Region.TerrainPassLayers.SurfaceHigh + SurfaceDepthSlack;
            // 花丛会在100层重新消费倒木。覆盖花丛边缘的目标也要先解析其来源带。
            int reach = ContinuousTrials / 2 + FlowersPass.LogReach;
            layer.BindColumns((reach, 0, bottom + FlowersPass.LogReach), band =>
            {
                foreach (PlantPlacement.Trial candidate in layer.Trials((SaltColumn, 1.0 / BandSpacing, 0), band))
                {
                    Random random = candidate.RandomForShape();
                    for (int trial = 0; trial < ContinuousTrials; trial++)
                    {
                        int delta = (trial * CandidateStep + ContinuousTrials / 2) % ContinuousTrials - ContinuousTrials / 2;
                        int x = candidate.X + delta;
                        if ((x < 5 || x >= settings.Width - 5)) continue;
                        int localSurface = ((int)layer.Region.Surface[x] + SurfaceDepthSlack);
                        int localBottom = !settings.Remix ? localSurface : bottom;
                        int y = random.Next(SkyScanStart, localSurface);
                        if (settings.Remix) y = random.Next((int)layer.Region.Rock[x], localBottom);
                        int start = layer.SkipOpenSky(x, y);
                        if (start == y && (layer.Cell(x, y).HasTile || layer.Cell(x, y).WallType != 0)) continue;
                        y = start;
                        while (y <= localBottom && !layer.Cell(x, y).HasTile && layer.Cell(x, y).WallType == 0) y++;
                        if (!settings.Remix && y > localSurface - SurfaceDepthSlack) continue;
                        if ((layer.Cell(x, y - 1).LiquidAmount != 0)) continue;
                        if (!Grass(x, y) || !Grass(x - 1, y) || !Grass(x + 1, y)) continue;
                        if (!HasClearance(x, y, random)) continue;
                        layer.PlaceLateObject(x, y - 1, FallenLogTile);
                        if (layer.Cell(x, y - 1) is not { HasTile: true, TileType: FallenLogTile }) continue;
                        if (random.Next(2) == 0) layer.FlowerLogs.Add((x, y - 1));
                        break;
                    }
                }
            });

            bool Grass(int x, int y)
            {
                ushort type = layer.Cell(x, y).TileType;
                return type == TileID.Grass || settings.NotTheBees && type == TileID.JungleGrass;
            }

            bool HasClearance(int x, int y, Random candidate)
            {
                bool clear = true;
                double pressure = 0;
                for (int col = Math.Max(x - ExclusionRadius, 11); clear && col < Math.Min(x + ExclusionRadius, settings.Width - 10); col++)
                for (int row = Math.Max(y - ExclusionRadius, 11); row < Math.Min(y + ExclusionRadius, settings.Height - 10); row++)
                {
                    ushort type = layer.Cell(col, row).TileType;
                    if (type is not (189 or 53 or 41 or 43 or 44) && !layer._lateInput.CrimsonTiles[type] && !layer._lateInput.CorruptTiles[type]) continue;
                    int dx = col - x, dy = row - y;
                    pressure += Math.Max(0, 1 - (dx * dx + dy * dy) / (double)(ExclusionRadius * ExclusionRadius));
                }
                for (int col = Math.Max(0, x - ClearanceRadius); clear && col < Math.Min(settings.Width, x + ClearanceRadius); col++)
                for (int row = Math.Max(0, y - ClearanceRadius); row < y - 1; row++)
                {
                    ref readonly TileSnapshot tile = ref layer.Cell(col, row);
                    if (tile.WallType == 0 && (!tile.HasTile || !layer.LateSolid(tile.TileType))) continue;
                    clear = false;
                    break;
                }
                return clear && (pressure == 0 || candidate.NextDouble() * (ExclusionRadius + pressure) < ExclusionRadius);
            }
        })?.ProjectStructures(ctx);
    }

    private static int Spacing(int count)
    {
        if (count <= 0)
        {
            return GenDensity.VanillaLargeMaxTilesX;
        }

        return Math.Max(1, (int)Math.Round(GenDensity.VanillaLargeMaxTilesX / (double)count));
    }

    /// <summary>
    /// 对应原版的判定序列：找露天列 → 找地表 → 排除不合适的落点 → 放倒木。
    /// 原版靠 50000 次重试换成功率；区块版每带只有一次机会，找不到就这一带没有倒木。
    /// </summary>
    private static void TryPlaceLog(ChunkGenContext ctx, long globalX, long band, int minY, int maxY)
    {
        int localX = ctx.LocalX(globalX);
        int startY = ctx.HashRange(band, SaltJitter, minY, maxY);

        // 抽中的行不在本 chunk 时既不读也不写：相邻 chunk 会各自重放同一条带，结论一致。
        if (!ctx.IsInChunkY(startY))
        {
            return;
        }

        // 原版：抽中的那一格必须"无图格且无墙"，否则这列是被岩体/洞穴封住的。
        int startLocalY = ctx.LocalY(startY);
        TileSnapshot start = ctx.Chunk[localX, startLocalY];
        if (start.HasTile || start.WallType != 0)
        {
            return;
        }

        // 原版：从抽中的那格继续向下，第一处"有图格或有墙"的行就是地面。
        int chunkEndYExclusive = ctx.ChunkStartY + ctx.Geometry.Height;
        int groundY = startY + 1;
        while (groundY < maxY && groundY < chunkEndYExclusive)
        {
            TileSnapshot probe = ctx.Chunk[localX, ctx.LocalY(groundY)];
            if (probe.HasTile || probe.WallType != 0)
            {
                break;
            }

            groundY++;
        }

        if (groundY >= maxY || groundY >= chunkEndYExclusive)
        {
            return;
        }

        int groundLocalY = ctx.LocalY(groundY);
        TileSnapshot ground = ctx.Chunk[localX, groundLocalY];

        // 原版：地面太深（worldSurface-10 以下）不长倒木。
        if (groundY > (int)ctx.WorldSurfaceBase - SurfaceDepthSlack)
        {
            return;
        }

        // 原版：地面三格必须都是土；这里同时要求左右邻列就是土，避免倒木压在异种材质上。
        if (ground.TileType != DirtTile)
        {
            return;
        }

        if (!IsDirt(ctx, localX - 1, groundLocalY) || !IsDirt(ctx, localX + 1, groundLocalY))
        {
            return;
        }

        // 原版：上方不能有液体。
        if (groundLocalY > 0 && ctx.Chunk[localX, groundLocalY - 1].LiquidAmount > 0)
        {
            return;
        }

        // 原版：倒木上方 ±10 格不能有实心块或背景墙，否则会插进山体/洞穴。
        if (!HasClearance(ctx, localX, groundLocalY))
        {
            return;
        }

        int anchorLocalY = groundLocalY - 1;
        if (anchorLocalY < 0)
        {
            return;
        }

        TileSnapshot anchor = ctx.Chunk[localX, anchorLocalY];
        if (anchor.HasTile)
        {
            return;
        }

        anchor.HasTile = true;
        anchor.TileType = FallenLogTile;
        anchor.FrameX = 0;
        anchor.FrameY = 0;
        anchor.Slope = 0;
        anchor.HalfBlock = false;
        anchor.LiquidAmount = 0;
        anchor.LiquidType = (ushort)LiquidID.Water;
        ctx.Chunk[localX, anchorLocalY] = anchor;
    }

    private static bool IsDirt(ChunkGenContext ctx, int localX, int localY)
    {
        if (localX < 0 || localX >= ctx.Geometry.Width || localY < 0 || localY >= ctx.Geometry.Height)
        {
            return false;
        }

        TileSnapshot tile = ctx.Chunk[localX, localY];
        return tile.HasTile && tile.TileType == DirtTile;
    }

    /// <summary>原版：±10 盒子里不许有实心块，也不许有墙（墙说明这里是洞内而不是地表）。</summary>
    private static bool HasClearance(ChunkGenContext ctx, int localX, int groundLocalY)
    {
        int minX = Math.Max(0, localX - ClearanceRadius);
        int maxX = Math.Min(ctx.Geometry.Width - 1, localX + ClearanceRadius);
        int minY = Math.Max(0, groundLocalY - ClearanceRadius);
        int maxY = groundLocalY - 1;

        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                TileSnapshot tile = ctx.Chunk[x, y];
                if (tile.WallType != 0)
                {
                    return false;
                }

                if (tile.HasTile && Main.tileSolid[tile.TileType])
                {
                    return false;
                }
            }
        }

        return true;
    }

}
