using System;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class StalacPass : ChunkGenPass
{
    private const int TreeChance = 0x53544100;
    private const int TreeType = TreeChance + 1;
    private const int TightChance = TreeChance + 2;
    private const int SurfaceIce = TreeChance + 3;
    private const int SurfaceCeiling = TreeChance + 4;
    private const int SurfaceFloor = TreeChance + 5;

    public StalacPass()
        : base("Stalac", 0.5f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalStalacVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            RegionalTerrain region = input.Region;
            TerrainRegionSettings settings = input.Region.Settings;
            input.PrepareCoastalFraming();
            input.FramingStructureObjects = true;
            FinalPassIndex index = region.LateIndex.Final!;
            (int surface, int rock) = input.Region.WorldLayers;
            double oceanBottom = (surface + rock) / 2.0 + 40.0;
            bool alwaysTryTree = settings.Anniversary || settings.Drunk;
            input.BindColumns((RegionalTerrain.FrameDepthLimit + 16, 0, input._settings.Height), band =>
            {
                int right = Math.Min(input._settings.Width - 20, band.Left + input.Geometry.Width);
                for (int x = Math.Max(20, band.Left); x < right; x++)
                {
                    ChunkRandomState source = new(settings.Seed, input.PlantGlobalX(x));
                    bool coast = input.OceanDepths(x, 0);
                    // 地下装饰以世界深度分界为准。列高是露天地面，裸露的邪恶石也能通过宝石树地基判定。
                    ReadOnlySpan<ulong> active = index.Column(FinalMask.Active, x);
                    ReadOnlySpan<ulong> typed = index.Column(FinalMask.Typed, x);
                    ReadOnlySpan<ulong> saplings = index.Column(FinalMask.Sapling, x);
                    ReadOnlySpan<ulong> ground = index.Column(FinalMask.GemGround, x);
                    // 实心宝石树地基上方若仍是地基，树干净空必然不足。保留字边界的上下邻格。
                    int bottom = settings.Height - 20;
                    for (int word = surface >> 6; word * 64 < bottom; word++)
                    {
                        ulong aboveTypes = (typed[word] << 1) | (word == 0 ? 0 : typed[word - 1] >> 63);
                        ulong belowTypes = (typed[word] >> 1) | (word + 1 == typed.Length ? 0 : typed[word + 1] << 63);
                        ulong covered = (ground[word] << 1) | (word == 0 ? 0 : ground[word - 1] >> 63);
                        ulong trees = saplings[word] | (ground[word] & ~covered);
                        ulong candidates = trees | (~active[word] & (aboveTypes | typed[word] | belowTypes));
                        if (word == surface >> 6) candidates &= ulong.MaxValue << (surface & 63);
                        for (; candidates != 0; candidates &= candidates - 1)
                        {
                            int y = word * 64 + BitOperations.TrailingZeroCount(candidates);
                            if (y >= bottom) break;
                            if ((alwaysTryTree || source.HashRange(y, TreeChance, 0, 5) == 0) &&
                                (input.TryGetEdit((x, y), out TileSnapshot treeBase)
                                    ? treeBase.TileType == 590 || treeBase.HasTile && settings.StructureRules.IsGemTreeGround(treeBase.TileType)
                                    : index.Has(FinalMask.Sapling, x, y) || index.Has(FinalMask.GemGround, x, y)) &&
                                !Has(FinalMask.Water, (x, y - 1)))
                            {
                                ShimmerPass.GrowShimmerTree(input, (ushort)source.HashRange(y, TreeType, 583, 590), x, y);
                            }
                            if (coast && y <= oceanBottom || source.HashRange(y, TightChance, 0, 5) != 0) continue;
                            if (Has(FinalMask.Active, (x, y))) continue;
                            if (Has(FinalMask.Typed, (x, y - 1)) || Has(FinalMask.Typed, (x, y + 1)) || Has(FinalMask.Typed, (x, y)))
                            {
                                ref readonly TileSnapshot above = ref input.Cell(x, y - 1);
                                ref readonly TileSnapshot below = ref input.Cell(x, y + 1);
                                if (CanLevel(above.TileType) && !below.HasTile) input.Cell(x, y - 1, true).Slope = 0;
                                if (CanLevel(below.TileType) && !above.HasTile) input.Cell(x, y + 1, true).Slope = 0;
                                // 倒挂与直立都需要一侧实心、另一侧空。空格可能残留165，仍须让CheckTight处理。
                                if (above.HasTile != below.HasTile || input.Cell(x, y).TileType == TileID.Stalactite)
                                    input.PlaceTight(x, y);
                            }
                        }
                    }

                    // 冰格向下移一行，邪恶石向上下各移一行，字边界保留进位。
                    ReadOnlySpan<ulong> ice = index.Column(FinalMask.Ice, x);
                    ReadOnlySpan<ulong> evil = index.Column(FinalMask.Evil, x);
                    for (int word = 0; word * 64 < surface; word++)
                    {
                        ulong rows = ((ice[word] | evil[word]) << 1) | (evil[word] >> 1);
                        if (word > 0) rows |= (ice[word - 1] | evil[word - 1]) >> 63;
                        if (word + 1 < evil.Length) rows |= evil[word + 1] << 63;
                        for (; rows != 0; rows &= rows - 1)
                        {
                            int y = word * 64 + BitOperations.TrailingZeroCount(rows);
                            if (y < 5 || y >= surface) continue;
                            // 三个坐标域互不消耗随机流，落选时不借页。冰锥放置后仍须重读顶格。
                            bool tryIce = source.HashRange(y, SurfaceIce, 0, 5) == 0;
                            bool tryCeiling = source.HashRange(y, SurfaceCeiling, 0, 5) == 0;
                            if (tryIce && input.Cell(x, y - 1).TileType is 147 or 161)
                            {
                                if (!input.Cell(x, y).HasTile && !input.Cell(x, y + 1).HasTile) input.Cell(x, y - 1, true).Slope = 0;
                                input.PlaceTight(x, y);
                            }
                            if (tryCeiling && input.Cell(x, y - 1).TileType is 25 or 203)
                            {
                                if (!input.Cell(x, y).HasTile && !input.Cell(x, y + 1).HasTile) input.Cell(x, y - 1, true).Slope = 0;
                                input.PlaceTight(x, y);
                            }
                            if (source.HashRange(y, SurfaceFloor, 0, 5) == 0 && input.Cell(x, y + 1).TileType is 25 or 203)
                            {
                                if (!input.Cell(x, y).HasTile && !input.Cell(x, y - 1).HasTile) input.Cell(x, y + 1, true).Slope = 0;
                                input.PlaceTight(x, y);
                            }
                        }
                    }
                }
            });
            bool Has(FinalMask mask, (int X, int Y) point)
            {
                bool edited = input.TryGetEdit(point, out TileSnapshot tile);
                return !edited ? index.Has(mask, point.X, point.Y) : mask switch
                {
                    FinalMask.Active => tile.HasTile,
                    FinalMask.Water => tile.LiquidAmount != 0,
                    FinalMask.Typed => tile.TileType != 0,
                    FinalMask.Shimmer => tile.LiquidType == LiquidID.Shimmer,
                    _ => throw new ArgumentOutOfRangeException(nameof(mask))
                };
            }

            bool CanLevel(ushort type) => type is 1 or 147 or 161 or 25 or 203 or 130 or 131 or >= 63 and <= 68 or 566 || settings.DecorationRules.Moss[type];
        });
    }

}
