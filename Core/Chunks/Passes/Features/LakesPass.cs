using System;
using System.Collections.Generic;
using System.Drawing;
using ReLogic.Utilities;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class LakesPass : ChunkGenPass
{
    private const int CaveSpacing = 100;
    internal const int SurfaceOffset = 20;
    private const int EvilStoneRadius = 50;
    private const int BankOffset = 20;
    private const int MaxBankDrop = 10;
    private const int SurfaceClearance = 50;
    private const int Headroom = 20;
    private const int BasinRadius = 60;
    private const int BasinSide = BasinRadius * 2 + 1;
    private const int BasinArea = BasinSide * BasinSide;
    private const double SolidThreshold = BasinArea * 0.8;
    private const int DesertMargin = 8;
    private const double BoostFactor = 1.3;
    private const double RadiusFloor = 3.0;
    private const int OpeningOffset = 5;
    private const int CandidateSearchRadius = 220;
    private const int RetryRadius = 64;

    public LakesPass()
        : base("Lakes", 1.5f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalLakesVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            TerrainRegionSettings settings = layer._settings;
            int scale = settings.Width / 4200;
            int spacing = (int)Math.Round(settings.Width / Math.Max(1.0, (9 * scale - 1) * 0.5));
            SurfaceFillSources? tunnels = layer.Region.Tunnels as SurfaceFillSources;
            SurfaceFillSources? mountains = layer.Region.Mountains as SurfaceFillSources;
            // 同一来源带跨目标复查相同列段。只共享首次落笔前的统计，不借用别的目标的可写页。
            BasinColumns columns = new();
            Dictionary<ChunkCoord, List<(int X, long Band, int Seed)>> sites = new();
            layer.HasCandidates = owner =>
            {
                if (!sites.TryGetValue(owner, out List<(int X, long Band, int Seed)>? entries))
                {
                    entries = new();
                    int top = layer.Geometry.GetChunkStartY(owner);
                    if (top <= layer.Region.WorldLayers.Surface + CandidateSearchRadius &&
                        top + layer.Geometry.Height > layer.Region.SurfaceLow - SurfaceOffset - CandidateSearchRadius)
                        entries.AddRange(layer.IntersectingBands(owner, (spacing, 150 + 2 * RetryRadius, CandidateSearchRadius + RetryRadius)));
                    sites.Add(owner, entries);
                }
                return entries.Count > 0;
            };
            layer.BindSource(null, (_, owner) =>
            {
                BasinColumns? pristine = columns;
                foreach ((int anchor, long band, int seed) in sites[owner])
                {
                    ChunkRandomState key = new(settings.Seed, band);
                    for (int attempt = 0; attempt < 32; attempt++)
                    {
                        int x = anchor + (attempt == 0 ? 0 : key.HashRange(attempt, layer._version, -RetryRadius, RetryRadius + 1));
                        if (x < CandidateSearchRadius || x >= settings.Width - CandidateSearchRadius) continue;
                        if (FindLakeOrigin(layer, (x, tunnels, mountains, pristine)) is not int waterY) continue;
                        layer.FrameSeed = seed;
                        SonOfLakinater(layer, (x, waterY), new Random(seed));
                        pristine = null;
                        break;
                    }
                }
            });
        });
    }

    private sealed class BasinColumns
    {
        internal readonly Dictionary<(int X, int Y, int Count), int> Solid = new();
        internal readonly Dictionary<(int X, int Y, int Count), bool> Evil = new();
    }

    private static int? FindLakeOrigin(PassLayer input,
        (int X, SurfaceFillSources? Tunnels, SurfaceFillSources? Mountains, BasinColumns? Columns) site)
    {
        (int x, SurfaceFillSources? tunnelSources, SurfaceFillSources? mountainSources, BasinColumns? columns) = site;
        int surface = input.Region.WorldLayers.Surface;
        int searchTop = input.Region.SurfaceLow - SurfaceOffset;
        if (tunnelSources != null && tunnelSources.HasCenterNear(x, CaveSpacing)) return null;
        if (mountainSources != null)
        {
            int sourceOwner = ChunkGeometry.FloorDiv(x, ChunkGeometry.DefaultWidth);
            for (int nearbyOwner = sourceOwner - 1; nearbyOwner <= sourceOwner + 1; nearbyOwner++)
                foreach ((int anchor, int _) in mountainSources.MountainSource(nearbyOwner * ChunkGeometry.DefaultWidth).Centers)
                    if (Math.Abs(x - anchor) < CaveSpacing) return null;
        }
        int ground = searchTop;
        while (!input.Cell(x, ground).HasTile)
        {
            ground++;
            if (ground >= surface || input.Cell(x, ground).WallType != 0) return null;
        }
        if (input.Cell(x, ground).TileType == TileID.Sand) return null;
        for (int col = x - EvilStoneRadius; col <= x + EvilStoneRadius; col++)
        for (int row = ground - EvilStoneRadius; row <= ground + EvilStoneRadius;)
        {
            ReadOnlySpan<TileSnapshot> run = input.ReadStoneColumn(col, row, ground + EvilStoneRadius - row + 1);
            if (columns == null || !columns.Evil.TryGetValue((col, row, run.Length), out bool evil))
            {
                evil = false;
                foreach (ref readonly TileSnapshot tile in run)
                {
                    evil = tile.TileType is TileID.Crimstone or TileID.Ebonstone;
                    if (evil) break;
                }
                columns?.Evil.Add((col, row, run.Length), evil);
            }
            if (evil) return null;
            row += run.Length;
        }
        int waterY = ground;
        while (!SolidCell(input.Cell(x - BankOffset, waterY)) || !SolidCell(input.Cell(x + BankOffset, waterY)))
        {
            waterY++;
            if (waterY - ground > MaxBankDrop || waterY > surface - SurfaceClearance) return null;
        }
        Rectangle desert = input.Region.DesertState.Underground;
        if (desert.IntersectsWith(new Rectangle(x - DesertMargin, waterY - DesertMargin, DesertMargin * 2, DesertMargin * 2))) return null;
        for (int col = x - BasinRadius; col <= x + BasinRadius; col++)
            if (input.Cell(col, waterY - Headroom).HasTile || input.Cell(col, waterY - Headroom).WallType != 0) return null;
        int solid = 0, remaining = BasinArea;
        int end = waterY + BasinSide;
        for (int col = x - BasinRadius; col <= x + BasinRadius && solid < SolidThreshold; col++)
        for (int row = waterY; row < end;)
        {
            ReadOnlySpan<TileSnapshot> run = input.ReadStoneColumn(col, row, end - row);
            if (columns == null || !columns.Solid.TryGetValue((col, row, run.Length), out int count))
            {
                count = 0;
                foreach (ref readonly TileSnapshot tile in run)
                    if (SolidCell(tile)) count++;
                columns?.Solid.Add((col, row, run.Length), count);
            }
            solid += count;
            remaining -= run.Length;
            if (solid + remaining < SolidThreshold) return null;
            row += run.Length;
        }
        return waterY;

        static bool SolidCell(in TileSnapshot tile) => tile.HasTile && !tile.Inactive && !tile.HalfBlock &&
            tile.Slope == 0 && SolidGenerationMaterial(tile.TileType);
    }

    private static void SonOfLakinater(PassLayer input, (int X, int Y) origin, Random random)
    {
        (int lakeX, int waterY) = origin;
        TerrainRegionSettings settings = input.Region.Settings;
        bool lava = settings.Good && random.Next(3) == 0;
        double radius = random.Next(15, 31);
        double steps = random.Next(30, 61);
        if (random.Next(5) == 0)
        {
            radius *= BoostFactor;
            steps *= BoostFactor;
        }
        if (settings.Drunk)
        {
            radius *= BoostFactor;
            steps *= BoostFactor;
        }

        Vector2D center = new() { X = lakeX, Y = waterY };
        double drift = random.NextDouble() * 0.002;
        Vector2D velocity = default;
        if (random.Next(4) != 0)
            velocity.X = random.Next(-15, 16) * 0.01;
        else
        {
            velocity.X = random.Next(-50, 51) * 0.01;
            drift = random.NextDouble() * 0.004 + 0.001;
        }
        velocity.Y = random.Next(101) * 0.01;
        double totalSteps = steps;
        int openingY = waterY + OpeningOffset;
        int searchTop = input.Region.SurfaceLow - SurfaceOffset;
        while (radius > RadiusFloor && steps > 0.0)
        {
            radius -= random.Next(11) * 0.1;
            steps -= 1.0;
            double fraction = steps / totalSteps;
            double innerRadius = radius * 0.4;
            bool firstStep = steps == totalSteps - 1.0;
            // 首步开口依赖原始right。之后fraction在 (-1/30, 1) 内，纵向系数至少1.28，
            // 横向系数至少0.3；距中心两倍半径外既不能封边，也到不了内圈。
            double reachX = radius * (firstStep ? 4.0 : 2.0);
            int left = Math.Max(0, (int)(center.X - reachX));
            int right = Math.Min(settings.Width, firstStep ? (int)(center.X + reachX) : (int)(center.X + reachX) + 1);
            int top = Math.Max(0, (int)(center.Y - (firstStep ? radius * 3.0 : radius)));
            int bottom = Math.Min(settings.Height, firstStep ? (int)(center.Y + radius * 2.0) : (int)(center.Y + radius) + 1);
            for (int x = left; x < right; x++)
            {
                double dx = Math.Abs(x - center.X);
                double horizontal = dx * 0.6;
                horizontal += (dx * 0.3 - horizontal) * fraction;
                bool canSeal = dx * 0.8 < radius;
                if (!firstStep && !canSeal && horizontal >= innerRadius) continue;

                double openingX = 0.0, flare = 0.0;
                if (firstStep)
                {
                    openingX = Math.Abs(x - lakeX) * 0.7;
                    flare = 1.0 - (double)Math.Abs(x - lakeX) / (right - lakeX);
                    flare *= 2.3;
                    flare *= flare;
                    flare *= flare;
                }
                for (int y = top; y < bottom; y++)
                {
                    double dy = Math.Abs(y - center.Y);
                    double vertical = dy * 1.4;
                    vertical += (dy * 5.0 - vertical) * fraction;
                    double distance = Math.Sqrt(horizontal * horizontal + vertical * vertical);
                    bool interior = distance < innerRadius;
                    if (!interior && y > waterY + 1 && distance < radius)
                    {
                        if (canSeal && input.Cell(x, y) is { LiquidAmount: 0, WallType: > 0 } &&
                            input.Cell(x - 1, y).WallType > 0 && input.Cell(x + 1, y).WallType > 0 && input.Cell(x, y + 1).WallType > 0)
                            input.Cell(x, y, true).HasTile = true;
                        continue;
                    }
                    if (!interior && (!firstStep || y >= waterY || y <= searchTop ||
                        openingX >= innerRadius + Math.Abs(y - openingY) * 0.5 * flare || TileID.Sets.Clouds[input.Cell(x, y).TileType])) continue;

                    bool fill = y >= waterY && (y > waterY + 1 || WillWaterPlacedHereStayPut(x, y));

                    ref TileSnapshot carved = ref input.Cell(x, y, true);
                    if (fill)
                    {
                        carved.LiquidAmount = byte.MaxValue;
                        if (lava) carved.LiquidType = (ushort)LiquidID.Lava;
                        else if (carved.LiquidType == LiquidID.Lava) carved.LiquidType = (ushort)LiquidID.Water;
                    }
                    carved.HasTile = false;
                    if (carved.TileType is not (TileID.Mud or TileID.JungleGrass)) continue;
                    input.SpreadGrass(x - 1, y, TileID.Mud, TileID.JungleGrass);
                    input.SpreadGrass(x + 1, y, TileID.Mud, TileID.JungleGrass);
                    input.SpreadGrass(x, y + 1, TileID.Mud, TileID.JungleGrass);
                }
            }
            center += velocity;
            velocity.X += random.Next(-100, 101) * drift;
            velocity.Y += random.Next(-100, 101) * 0.01;
            velocity.X = Math.Clamp(velocity.X, -1.0, 1.0);
            velocity.Y = Math.Max(Math.Min(velocity.Y, 1.0), 0.5 * (1.0 - fraction));
        }

        bool WillWaterPlacedHereStayPut(int x, int y)
        {
            ref readonly TileSnapshot below = ref input.Cell(x, y + 1);
            bool supported = below.LiquidAmount == byte.MaxValue || below.HasTile && SolidGenerationMaterial(below.TileType);
            if (supported)
            {
                ref readonly TileSnapshot left = ref input.Cell(x - 1, y);
                supported = left.LiquidAmount == byte.MaxValue || left.HasTile && SolidGenerationMaterial(left.TileType);
            }
            if (supported)
            {
                ref readonly TileSnapshot right = ref input.Cell(x + 1, y);
                supported = right.LiquidAmount == byte.MaxValue || right.HasTile && SolidGenerationMaterial(right.TileType);
            }
            return supported;
        }
    }
}
