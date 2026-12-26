using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 丛林房间与后续箱子放置共用区域发布链；正式候选从全局来源派生，母本沿用顺序随机流。
/// </summary>
public class JungleChestsPass : ChunkGenPass
{
    private const int UnderworldGuard = 400;
    private const int SaltCenterX = 10601;
    private const int SaltChestKind = 10603;
    private const double HutDensity = 9.0 / 4200.0;
    private readonly int _regionalVersion;

    public JungleChestsPass() : this(0)
    {
    }

    public JungleChestsPass(int regionalVersion)
        : base(regionalVersion == ChunkGenerator.RegionalJungleChestsPlacementVersion ? "Jungle Chests Placement" : "Jungle Chests",
            regionalVersion == ChunkGenerator.RegionalJungleChestsPlacementVersion ? 1.3546f : 0.5896f,
            category: regionalVersion == ChunkGenerator.RegionalJungleChestsPlacementVersion ? PassCategory.ResourceAndObject : PassCategory.StructureAndMacro,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.ClippedFromSourceEvents,
            randomMode: regionalVersion > 0 ? PassRandomMode.SourceEventSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    internal static IEnumerable<(GlobalTilePosition Center, GlobalTilePosition TopLeft, int Width, int Height)> ReadJungleHuts(RegionalTerrain region)
    {
        if (region[ChunkGenerator.RegionalJungleChestsVersion] is { } huts)
        {
            long regionStart = huts.RegionOriginX;
            for (int i = 0; i < huts.JungleChestCenters.Count; i++)
            {
                Point center = huts.JungleChestCenters[i];
                Rectangle area = huts.Structures[i];
                yield return (new GlobalTilePosition(checked(regionStart + center.X), center.Y),
                    new GlobalTilePosition(checked(regionStart + area.Left), area.Top), area.Width, area.Height);
            }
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
                if (version == ChunkGenerator.RegionalJungleChestsVersion)
                {
                    ushort hutMaterial = layer._settings.JungleHut;
                    const int clearance = 30;
                    int half = layer._settings.Width / 2;
                    int side = layer._settings.DungeonSide < 0 ? half : 0;
                    int top = (int)(region._worldSurface + region._rockLayer) / 2;
                    int bottom = layer._settings.Height - UnderworldGuard;
                    // 每个来源的拒绝重试可落在地牢对侧的任意列。共用选址域，不能截成锚点附近几块。
                    Rectangle bounds = Rectangle.FromLTRB(side + 40 - clearance, top - clearance,
                        side + half - 40 + clearance, bottom + clearance);
                    ChunkRandomState domain = new(layer._settings.Seed, layer.PlantGlobalX(side));
                    layer.BindSites([new PassLayer.Site(bounds, domain.HashRange(version, SaltCenterX, 0, int.MaxValue), DrawHuts)], resolveAnchors: true);

                    void DrawHuts()
                    {
                        bool skip = false;
                        foreach (PlantPlacement.Trial candidate in layer.Trials((SaltCenterX, HutDensity, 0)))
                        {
                            if (skip)
                            {
                                skip = false;
                                continue;
                            }
                            if (top >= bottom) break;
                            skip = !DrawHut(candidate.RandomForShape());
                        }
                    }

                    bool DrawHut(Random random)
                    {
                        bool retry = true;
                        for (int attempts = 0; retry && attempts <= layer._settings.Width * 10; attempts++)
                        {
                            int x = side + random.Next(40, half - 40);
                            int y = random.Next(top, bottom);
                            int halfWidth = random.Next(2, 4);
                            int halfHeight = random.Next(2, 4);
                            Rectangle area = new(x - halfWidth - 1, y - halfHeight - 1,
                                halfWidth + 1, halfHeight + 1);
                            if (layer.Cell(x, y).TileType == 60)
                            {
                                retry = false;
                                for (int j = x - clearance; !retry && j < x + clearance; j += 3)
                                {
                                    int end = y + clearance;
                                    for (int row = y - clearance; !retry && row < end;)
                                    {
                                        ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(j, row, end - row);
                                        for (int offset = 0; offset < column.Length; offset += 3)
                                        {
                                            ref readonly TileSnapshot tile = ref column[offset];
                                            retry = tile.HasTile && tile.TileType is 225 or 229 or 226 or 119 or 120 || tile.WallType is 86 or 87;
                                            if (retry) break;
                                        }
                                        // 跨页不重置母本每三格一次的采样相位。
                                        row += (column.Length + 2) / 3 * 3;
                                    }
                                }
                                if (!retry && !layer.CanPlaceJungleStructure(area, 1))
                                {
                                    retry = true;
                                }
                            }
                            if (!retry)
                            {
                                ushort wall = 0;
                                if (hutMaterial == 119)
                                {
                                    wall = 23;
                                }
                                else if (hutMaterial == 120)
                                {
                                    wall = 24;
                                }
                                else if (hutMaterial == 158)
                                {
                                    wall = 42;
                                }
                                else if (hutMaterial == 175)
                                {
                                    wall = 45;
                                }
                                else if (hutMaterial == 45)
                                {
                                    wall = 10;
                                }
                                for (int l = x - halfWidth - 1; l <= x + halfWidth + 1; l++)
                                {
                                    for (int m = y - halfHeight - 1; m <= y + halfHeight + 1; m++)
                                    {
                                        {
                                            ref TileSnapshot editedTile = ref layer.Cell(l, m, true);
                                            editedTile.HasTile = true;
                                            editedTile.TileType = hutMaterial;
                                            editedTile.LiquidAmount = 0;
                                            if (editedTile.LiquidType == LiquidID.Lava) editedTile.LiquidType = (ushort)LiquidID.Water;
                                        }
                                    }
                                }
                                for (int n = x - halfWidth; n <= x + halfWidth; n++)
                                {
                                    for (int num9 = y - halfHeight; num9 <= y + halfHeight; num9++)
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(n, num9, true);
                                        editedTile.HasTile = false;
                                        editedTile.WallType = wall;
                                    }
                                }
                                bool placedTorch = false;
                                int torchAttempts = 0;
                                while (!placedTorch && torchAttempts < 100)
                                {
                                    torchAttempts++;
                                    int torchX = random.Next(x - halfWidth, x + halfWidth + 1);
                                    int torchY = random.Next(y - halfHeight, y + halfHeight - 2);
                                    ref TileSnapshot torch = ref layer.Cell(torchX, torchY, true);
                                    if (torch.CheckingLiquid) continue;
                                    torch.HalfBlock = false;
                                    torch.FrameX = 0;
                                    torch.HasTile = true;
                                    torch.TileType = 4;
                                    torch.FrameY = 66;
                                    layer.FrameJungleNeighbors(torchX, torchY);
                                    torch.FrameX = (short)(layer.SolidJungleCell(torchX, torchY + 1) ? 0 : layer.SolidJungleCell(torchX - 1, torchY) ? 22 : layer.SolidJungleCell(torchX + 1, torchY) ? 44 : 0);
                                    layer.FrameJungleNeighbors(torchX, torchY);
                                    if (layer.Cell(torchX, torchY).TileType == 4)
                                    {
                                        placedTorch = true;
                                    }
                                }
                                for (int num13 = x - halfWidth - 1; num13 <= x + halfWidth + 1; num13++)
                                {
                                    for (int num14 = y + halfHeight - 2; num14 <= y + halfHeight; num14++)
                                    {
                                        layer.Cell(num13, num14, true).HasTile = false;
                                    }
                                }
                                for (int num15 = x - halfWidth - 1; num15 <= x + halfWidth + 1; num15++)
                                {
                                    for (int num16 = y + halfHeight - 2; num16 <= y + halfHeight - 1; num16++)
                                    {
                                        layer.Cell(num15, num16, true).HasTile = false;
                                    }
                                }
                                for (int column = x - halfWidth - 1; column <= x + halfWidth + 1; column++)
                                {
                                    int remainingMud = 4;
                                    int row = y + halfHeight + 2;
                                    while (!layer.Cell(column, row).HasTile && row < layer._settings.Height && remainingMud > 0)
                                    {
                                        {
                                            ref TileSnapshot editedTile = ref layer.Cell(column, row, true);
                                            editedTile.HasTile = true;
                                            editedTile.TileType = 59;
                                        }
                                        row++;
                                        remainingMud--;
                                    }
                                }
                                halfWidth -= random.Next(1, 3);
                                int roofY = y - halfHeight - 2;
                                while (halfWidth > -1)
                                {
                                    for (int num21 = x - halfWidth - 1; num21 <= x + halfWidth + 1; num21++)
                                    {
                                        ref TileSnapshot editedTile = ref layer.Cell(num21, roofY, true);
                                        editedTile.HasTile = true;
                                        editedTile.TileType = hutMaterial;
                                    }
                                    halfWidth -= random.Next(1, 3);
                                    roofY--;
                                }
                                layer.JungleChestCenters.Add(new Point(x, y));
                                layer.Structures.Add(area);
                            }
                        }
                        return !retry;
                    }
                }
                else if (version == ChunkGenerator.RegionalJungleChestsPlacementVersion)
                {
                    IReadOnlyList<Point> huts = layer._region.RequireLayer(ChunkGenerator.RegionalJungleChestsVersion).JungleChestCenters;
                    layer.JungleLootIndex = layer._settings.JungleItemCount;
                    List<PassLayer.Site> sites = new(huts.Count);
                    foreach (Point hut in huts)
                    {
                        // GetNextJungleChestItem按建屋顺序推进一次，包含失败的箱；不按请求页的先后计数。
                        int lootIndex = layer.JungleLootIndex++;
                        const int margin = RegionalTerrain.FrameDepthLimit + 3;
                        Rectangle bounds = new(hut.X - margin, hut.Y - margin, 2 * margin + 1, StructureChestPlacement.FeatureSearchDepth + 2 * margin);
                        int seed = new ChunkRandomState(layer._settings.Seed, layer.PlantGlobalX(hut.X)).HashRange(hut.Y, version, 0, int.MaxValue);
                        sites.Add(new(bounds, seed, () =>
                        {
                            Random shape = layer.FeatureRandom((hut.X, hut.Y, SaltChestKind));
                            int contain = (lootIndex % 4) switch { 0 => 211, 1 => 212, 2 => 213, _ => 964 };
                            if (shape.Next(50) == 0) contain = 753;
                            else if (shape.Next(15) == 0) contain = 2292;
                            else if (shape.Next(20) == 0) contain = 3017;
                            int chestX = hut.X + shape.Next(2);
                            if (layer.PlaceStructureChest(chestX, hut.Y, contain, 10, searchDepth: StructureChestPlacement.FeatureSearchDepth)) return;
                            for (int x = hut.X - 1; x <= hut.X + 1; x++)
                                for (int y = hut.Y; y <= hut.Y + 2; y++)
                                {
                                    layer.ClearChestTile(x, y);
                                }
                            for (int x = hut.X - 1; x <= hut.X + 1; x++)
                                for (int y = hut.Y; y <= hut.Y + 3 && y < layer._settings.Height; y++)
                                {
                                    if (!layer.Cell(x, y).HalfBlock && layer.Cell(x, y).Slope == 0) continue;
                                    ref TileSnapshot tile = ref layer.Cell(x, y, true);
                                    tile.Slope = 0;
                                    tile.HalfBlock = false;
                                }
                            layer.PlaceStructureChest(hut.X, hut.Y, contain, 10, searchDepth: StructureChestPlacement.FeatureSearchDepth);
                        }));
                    }
                    layer.BindSites(sites);
                }
                else throw new ArgumentOutOfRangeException(nameof(version));
            }
            if (!ctx.IsPreparingInput) layer.MaterializeTarget(ctx);
        }
        if (!ctx.IsPreparingInput)
        {
            layer.Project(ctx);
            if (version == ChunkGenerator.RegionalJungleChestsPlacementVersion) layer.ProjectStructures(ctx);
        }
    }
}
