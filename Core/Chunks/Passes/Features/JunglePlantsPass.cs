using System;
using System.Collections.Generic;
using System.Numerics;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class JunglePlantsPass : ChunkGenPass
{
    private const double AttemptsPerColumn = 100;
    private const int CandidateSalt = 0x4A50;

    public JunglePlantsPass()
        : base("Jungle Plants", 0.6f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalJunglePlantsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            int bottom = settings.Height - 300;
            const int margin = RegionalTerrain.FrameDepthLimit + 2;
            const int mask = 1 << LatePassIndex.JungleGrassGroup;
            LatePassIndex.GrowthSnapshot index = input.Region.LateIndex.FreezeGrowth(mask);
            Dictionary<ChunkCoord, List<(int X, ulong[]?[] Groups)>> candidatesByOwner = new();
            input.HasCandidates = owner =>
            {
                int left = checked((int)input.Geometry.GetChunkStartX(owner));
                int top = input.Geometry.GetChunkStartY(owner);
                if (top - margin > bottom) return false;
                if (candidatesByOwner.TryGetValue(owner, out List<(int X, ulong[]?[] Groups)>? cached)) return cached.Count != 0;
                int end = Math.Min(bottom + 1, top + input.Geometry.Height + margin);
                List<(int X, ulong[]?[] Groups)> candidates = new();
                foreach ((int x, ulong[]?[] groups) in index.GrowthColumns((left - margin, left + input.Geometry.Width + margin), (top - margin, end, mask)))
                    candidates.Add((x, groups));
                candidatesByOwner.Add(owner, candidates);
                return candidates.Count != 0;
            };
            input.BindSource(null, (_, owner) =>
            {
                int left = checked((int)input.Geometry.GetChunkStartX(owner));
                int top = input.Geometry.GetChunkStartY(owner);
                int end = Math.Min(bottom + 1, top + input.Geometry.Height + margin);
                List<(int X, ulong[]?[] Groups)> candidates = candidatesByOwner[owner];
                candidatesByOwner.Remove(owner);
                foreach ((int x, ulong[]?[] groups) in candidates)
                {
                    if (x < 1 || x >= settings.Width - 1) continue;
                    ChunkRandomState column = new(settings.Seed, input.PlantGlobalX(x));
                    foreach (int ground in LatePassIndex.Rows(groups[LatePassIndex.JungleGrassGroup]))
                    {
                        if (ground >= end) break;
                        if (ground < Math.Max(6, top - margin)) continue;
                        if (input.Cell(x, ground) is not { HasTile: true, TileType: 60 }) continue;
                        // 宽株和窄株都占用正中一列。该列无法替换时不探查上方空气段。
                        ref readonly TileSnapshot center = ref input.Cell(x, ground - 1);
                        if (center.HasTile && center.TileType is not (61 or 62 or 655 or 69 or 74) &&
                            !(center.TileType == 185 && center.FrameY == 0)) continue;
                        // 一段连续空气和它的底格都落到同一支撑。底行本身不在原始抽样区间内。
                        int first = ground;
                        int min = Math.Max(0, ground - (input.Geometry.Height - margin));
                        while (first > min && !input.Cell(x, first - 1).HasTile) first--;
                        if (first == min && min > 0 && index.Support.TryGetValue(x, out ulong[]? bits))
                        {
                            while (first > 0)
                            {
                                int word = (first - 1) >> 6;
                                ulong occupied = bits[word] & (ulong.MaxValue >> (63 - ((first - 1) & 63)));
                                first = word * 64;
                                if (occupied == 0) continue;
                                first += 64 - BitOperations.LeadingZeroCount(occupied);
                                break;
                            }
                        }
                        double expected = AttemptsPerColumn * (Math.Min(bottom, ground + 1) - first) / bottom;
                        int seed = column.HashRange(ground, CandidateSalt, 0, int.MaxValue);
                        if (SourceDensity.Count(seed, 0, expected) == 0) continue;
                        // 成功后同址已被本株占用，失败也不会修改支撑，重复尝试无额外副作用。
                        input.FrameSeed = seed;
                        TryPlant((x, ground - 1), new ChunkRandomState(seed, ground));
                    }
                }
                input.FrameSeed = null;
            });

            void TryPlant((int X, int Y) anchor, ChunkRandomState trial)
            {
                (int x, int y) = anchor;
                int style = trial.HashRange(0, 4, 0, 8);
                int validColumns = 0;
                bool valid = y >= 5 && y <= settings.Height - 5;
                for (int col = x - 1; valid && col <= x + 1; col++)
                {
                    valid = input.DecorationSolid(col, y + 1) && input.Cell(col, y + 1).TileType == 60;
                    for (int row = y - 1; row <= y; row++)
                    {
                        ref readonly TileSnapshot tile = ref input.Cell(col, row);
                        valid &= !tile.HasTile || tile.TileType is 61 or 62 or 655 or 69 or 74 || tile.TileType == 185 && tile.FrameY == 0;
                    }
                    if (valid) validColumns++;
                }
                if (validColumns == 3) PlaceJunglePlant((x, y), (style, 0));
                // 首次失败没有写格。窄株沿用前两列的判定，位置无效也要按原条件抽样。
                if (input.Cell(x, y).TileType != 233)
                {
                    int narrowStyle = trial.HashRange(0, 5, 0, 12);
                    if (validColumns == 2) PlaceJunglePlant((x, y), (narrowStyle, 1));
                }
            }

            void PlaceJunglePlant((int X, int Y) anchor, (int X, int Y) style)
            {
                (int x, int y) = anchor;
                int width = style.Y == 0 ? 3 : 2;
                for (int col = x - 1; col < x - 1 + width; col++)
                for (int row = y - 1; row <= y; row++)
                {
                    if (!input.Cell(col, row).HasTile) continue;
                    ref TileSnapshot old = ref input.Cell(col, row, true);
                    old.HasTile = old.HalfBlock = old.InvisibleBlock = old.FullbrightBlock = false;
                    old.FrameX = old.FrameY = -1;
                    old.TileType = old.TileFrameNumber = old.TileColor = 0;
                    old.Inactive = false;
                    input.FrameDecorationSquare(col, row);
                }
                for (int col = 0; col < width; col++)
                for (int row = 0; row < 2; row++)
                {
                    ref TileSnapshot plant = ref input.Cell(x - 1 + col, y - 1 + row, true);
                    plant.HasTile = true;
                    plant.TileType = 233;
                    plant.FrameX = (short)(18 * (width * style.X + col));
                    plant.FrameY = (short)(36 * style.Y + 18 * row);
                }
            }
        });
    }

}
