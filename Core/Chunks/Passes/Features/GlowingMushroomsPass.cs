using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class GlowingMushroomsPass : ChunkGenPass
{
    private const int MushroomGrassGroup = 2;
    private const int TreeAttempts = 3;
    private const int FrameMargin = 6;
    private const int FrameSize = 18;
    private const int MaxMushroomTreeTrunkHeight = 16;
    private const int TreeSpaceMargin = 4;
    private const int TreeFrameMargin = 2;

    public GlowingMushroomsPass()
        : base("Glowing Mushrooms and Jungle Plants", 0.5f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalGlowingMushroomsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            const int horizontalReach = 5;
            const int verticalReach = MaxMushroomTreeTrunkHeight + TreeSpaceMargin + TreeFrameMargin;
            LatePassIndex.GrowthSnapshot index = input.Region.LateIndex.FreezeGrowth(
                (1 << LatePassIndex.JungleGrassGroup) | (1 << MushroomGrassGroup));
            Dictionary<ChunkCoord, List<Point>> candidates = new();
            input.HasCandidates = owner =>
            {
                if (candidates.ContainsKey(owner)) return candidates[owner].Count != 0;
                int left = checked((int)input.Geometry.GetChunkStartX(owner));
                int top = input.Geometry.GetChunkStartY(owner);
                int bottom = Math.Min(input._settings.Height, top + input.Geometry.Height + verticalReach);
                List<Point> entries = new();
                if (bottom > top)
                {
                    foreach ((int x, ulong[]?[] groups) in index.GrowthColumns(
                        (Math.Max(1, left - horizontalReach), Math.Min(input._settings.Width - 1, left + input.Geometry.Width + horizontalReach)),
                        (Math.Max(0, top - 2), bottom, (1 << LatePassIndex.JungleGrassGroup) | (1 << MushroomGrassGroup))))
                    {
                        ulong[] jungle = groups[LatePassIndex.JungleGrassGroup] ?? Array.Empty<ulong>();
                        ulong[] mushrooms = groups[MushroomGrassGroup] ?? Array.Empty<ulong>();
                        int words = Math.Max(jungle.Length, mushrooms.Length);
                        for (int word = 0; word < words; word++)
                        for (ulong bits = (word < jungle.Length ? jungle[word] : 0UL) |
                            (word < mushrooms.Length ? mushrooms[word] : 0UL); bits != 0; bits &= bits - 1)
                        {
                            int y = word * 64 + BitOperations.TrailingZeroCount(bits);
                            if (y <= 0 || y >= input._settings.Height || y < top - 2 || y >= bottom ||
                                x < left - horizontalReach || x >= left + input.Geometry.Width + horizontalReach) continue;
                            entries.Add(new Point(x, y));
                        }
                    }
                }
                candidates.Add(owner, entries);
                return entries.Count != 0;
            };
            input.BindSource(null, (_, owner) => GenerateOwner(input, candidates[owner]));
        });
    }

    private static void GenerateOwner(PassLayer input, IReadOnlyList<Point> candidates)
    {
            TerrainRegionSettings settings = input.Region.Settings;
            int surface = 0, rock = 0;
            int sampledColumn = -1;
            Random random = input.Random;
            foreach (Point candidate in candidates)
            {
                    int x = candidate.X, y = candidate.Y;
                    ref readonly TileSnapshot ground = ref input.Cell(x, y);
                    if (!ground.HasTile || ground.TileType is not (TileID.MushroomGrass or TileID.JungleGrass)) continue;
                    {
                        if (sampledColumn != x)
                        {
                            sampledColumn = x;
                            (double localSurface, double localRock) = input.Region.Profile.SampleContinuousLayers(input.PlantGlobalX(x));
                            surface = (int)localSurface;
                            rock = (int)localRock;
                        }
                        if (ground.TileType == TileID.MushroomGrass && y < surface || input.Cell(x, y - 1).HasTile) continue;
                        random = UndergroundDecoration.At(input, new Point(x, y));
                    }
                    if (y >= surface && ground.TileType == TileID.MushroomGrass && !input.Cell(x, y - 1).HasTile)
                    {
                        for (int attempt = 0; attempt < TreeAttempts && !input.Cell(x, y - 1).HasTile; attempt++)
                            if (input.GrowTree(x, y, random, surface)) FrameMushroomTreePlatforms(x, y);
                        if (!input.Cell(x, y - 1).HasTile) PlaceMushroomOrJunglePlant((x, y - 1), TileID.MushroomPlants);
                    }
                    if (ground.TileType == TileID.JungleGrass && !input.Cell(x, y - 1).HasTile)
                        PlaceMushroomOrJunglePlant((x, y - 1), TileID.JunglePlants);
            }

            void FrameMushroomTreePlatforms(int x, int ground)
            {
                int firstTrunk = ground;
                while (firstTrunk > 0 && input.Cell(x, firstTrunk - 1) is { HasTile: true, TileType: TileID.Trees }) firstTrunk--;
                // GrowTree 的 RangeFrame 还覆盖树冠两侧和地基下方的平台。
                int right = Math.Min(settings.Width - FrameMargin - 1, x + 3);
                int bottom = Math.Min(settings.Height - FrameMargin - 1, ground + 2);
                for (int col = Math.Max(FrameMargin, x - 3); col <= right; col++)
                for (int row = Math.Max(FrameMargin, firstTrunk - 2); row <= bottom; row++)
                {
                    ref readonly TileSnapshot tile = ref input.Cell(col, row);
                    if (tile.HasTile && settings.DecorationRules.Platforms[tile.TileType]) UnderworldPass.FrameHellNeighbor(input, col, row, 0);
                }
            }

            void PlaceMushroomOrJunglePlant((int X, int Y) anchor, ushort type)
            {
                (int x, int y) = anchor;
                if (input.PreparePlantPlacement(anchor, type))
                {
                    ref TileSnapshot tile = ref input.Cell(x, y, true);
                    ref readonly TileSnapshot support = ref input.Cell(x, y + 1);
                    bool flat = support.HasTile && support.Slope == 0 && !support.HalfBlock;
                    if (flat && type == TileID.JunglePlants && support.TileType == TileID.JungleGrass)
                        PlaceJunglePlant(anchor, ref tile);
                    else if (flat && type == TileID.MushroomPlants && support.TileType == TileID.MushroomGrass)
                        PlaceMushroom(anchor, ref tile);
                    if (tile.HasTile) input.FramePlantPlacementWithPots(x, y);
                }
            }

            void PlaceJunglePlant((int X, int Y) anchor, ref TileSnapshot tile)
            {
                bool deep = anchor.Y > rock || settings.Remix;
                // 深度只限制命中结果，不能提前跳过母本的随机判定。
                if (random.Next(16) == 0 && anchor.Y > surface)
                {
                    tile.HasTile = true;
                    tile.TileType = TileID.JungleThorns;
                    input.FrameDecorationSquare(anchor.X, anchor.Y);
                }
                else if (random.Next(60) == 0 && deep)
                {
                    tile.HasTile = true;
                    tile.TileType = TileID.JunglePlants;
                    tile.FrameX = 144;
                }
                else if (random.Next(230) == 0 && deep)
                {
                    tile.HasTile = true;
                    tile.TileType = TileID.JunglePlants;
                    tile.FrameX = 162;
                }
                else if (random.Next(15) == 0)
                {
                    tile.HasTile = true;
                    tile.TileType = TileID.JunglePlants;
                    tile.FrameX = (short)(random.Next(3) != 0 ? random.Next(2) * FrameSize + 108 : random.Next(13) * FrameSize + 180);
                }
                else
                {
                    tile.HasTile = true;
                    tile.TileType = TileID.JunglePlants;
                    tile.FrameX = (short)(random.Next(6) * FrameSize);
                }
            }

            void PlaceMushroom((int X, int Y) anchor, ref TileSnapshot tile)
            {
                Point stem = anchor.Y > surface ? CatTail.PlaceCatTail(input, anchor) : new Point(-1, -1);
                if (stem.X >= 0 && stem.Y >= 0 && stem.X < settings.Width && stem.Y < settings.Height)
                {
                    int growth = random.Next(14);
                    for (int step = 0; step < growth; step++) CatTail.GrowCatTail(input, stem);
                    input.FrameDecorationSquare(stem.X, stem.Y);
                }
                else
                {
                    tile.HasTile = true;
                    tile.TileType = TileID.MushroomPlants;
                    tile.FrameX = (short)(random.Next(5) * FrameSize);
                }
            }
    }

}
