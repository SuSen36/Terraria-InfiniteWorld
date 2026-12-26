using System;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.JungleTileRules;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class AltarsPass : ChunkGenPass
{
    private const int ShimmerRadius = 150;
    private const int CandidateSalt = 10101;

    public AltarsPass()
        : base("Altars", 0.7f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalAltarsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            RegionalTerrain region = input.Region;
            TerrainRegionSettings settings = region.Settings;
            int width = settings.Width, height = settings.Height;
            bool drunkMirror = !settings.BothEvils && settings.Drunk;
            Point shimmer = region.RequireLayer(ChunkGenerator.RegionalShimmerVersion).ShimmerCenter ?? Point.Empty;
            double density = height * 3.3e-6 * (settings.Remix ? 3 : 1);
            // 祭坛只占抽样行及其上一行。只用地表下界，岩层统计值可能因最小层间距被上调。
            int firstRow = settings.Remix ? 100 : region.SurfaceLow;
            input.BindColumns((JungleChestPlacement.CandidateReach + 1, firstRow - 1, height), column =>
            {
                foreach (PlantPlacement.Trial candidate in input.Trials((CandidateSalt, density, 0), column))
                {
                    Random random = candidate.RandomForShape();
                    int attempts = JungleChestPlacement.CandidateAttempts;
                    for (int attempt = 0; attempt < attempts; attempt++)
                    {
                        int x, y;
                        long globalX;
                        {
                            x = candidate.X + random.Next(-JungleChestPlacement.CandidateReach, JungleChestPlacement.CandidateReach + 1);
                            if (x < 5 || x >= width - 5) continue;
                            globalX = input.PlantGlobalX(x);
                            if (globalX > width * 0.45 && globalX < width * 0.55) continue;
                            int columnSurface = (int)region.Surface[x], columnRock = (int)region.Rock[x];
                            int top = settings.Remix ? 100 : (2 * columnSurface + columnRock) / 3;
                            int bottom = settings.Remix ? (int)(height * 0.9) : (columnRock + 2 * (height - 350)) / 3;
                            if (bottom <= top) continue;
                            y = random.Next(top, bottom);
                            if (shimmer != Point.Empty && (long)(x - shimmer.X) * (x - shimmer.X) +
                                (long)(y - shimmer.Y) * (y - shimmer.Y) < ShimmerRadius * ShimmerRadius) continue;
                        }
                        ref readonly TileSnapshot anchor = ref input.Cell(x, y);
                        if (!anchor.HasTile && input.Cell(x, y + 1).HasTile)
                        {
                            bool nearby = false;
                            for (int col = x - 3; col <= x + 3 && !nearby; col++)
                            for (int row = y - 3; row <= y + 3 && !nearby; row++)
                                nearby = input.Cell(col, row) is { HasTile: true, TileType: TileID.DemonAltar };
                            bool crimson = drunkMirror ? settings.CrimsonLeft == (globalX < width / 2) : settings.IsCrimsonAt(globalX);
                            if (!nearby) Place(input, (x, y, crimson ? 1 : 0));
                        }
                        if (anchor.TileType == TileID.DemonAltar) break;
                    }
                }
            });
        });
    }

    // 神庙沿用负样式，支撑规则和图帧与普通祭坛共用。
    internal static void Place(IRegionalPassContext input, (int X, int Y, int Style) origin)
    {
        (int x, int y, int style) = origin;
        TerrainRegionSettings settings = input.Region.Settings;
        bool valid = x >= 5 && x <= settings.Width - 5 && y >= 5 && y <= settings.Height - 5;
        for (int col = x - 1; col <= x + 1 && valid; col++)
        {
            ref readonly TileSnapshot support = ref input.Cell(col, y + 1);
            bool platform = support.TileType is 19 or 427 or (>= 435 and <= 439);
            valid = !input.Cell(col, y - 1).HasTile && !input.Cell(col, y).HasTile && support.HasTile && !support.Inactive &&
                !support.HalfBlock && IsJunglePassSolid(support.TileType) && (support.Slope == 0 || platform && support.Slope <= 2) &&
                (style < 0 || support.TileType is not (138 or 484 or 664 or 665));
        }
        if (valid)
        {
            for (int col = x - 1; col <= x + 1; col++)
                for (int row = y - 1; row <= y; row++)
                {
                    ref TileSnapshot tile = ref input.Cell(col, row, true);
                    tile.HasTile = true;
                    tile.TileType = style < 0 ? (ushort)237 : (ushort)26;
                    tile.FrameX = (short)((style > 0 ? 54 : 0) + (col - x + 1) * 18);
                    tile.FrameY = (short)((row - y + 1) * 18);
                }
        }
    }
}
