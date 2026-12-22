using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>按母本轨迹生成泥团。</summary>
public sealed class DirtToMudPass : MaterialPass
{
    public DirtToMudPass()
        : base("Dirt To Mud", 0.9f)
    {
    }

    private const double AttemptDensity = 0.001;
    private const int ShapeSalt = 0x4D5544;
    private const int RadiusSalt = 0x4D5250;
    private const int StoneSalt = 0x4D5253;
    private const int DrunkSourceRadius = 3;

    internal override void Apply(MaterialInput input)
    {
        RegionalTerrain region = input.Region;
        ChunkGeometry geometry = input.Geometry;
        WorldDepthLevels levels = region.Profile.PublishedLevels!;
        FeatureSources.Footprints<sbyte> plan = region.MudSources ??= BuildSources(region, geometry);
        foreach (FeatureSources.Hit<sbyte> hit in plan.ForOwner(input.Owner))
        {
            int x = hit.Offset / input.Geometry.Height, y = hit.Offset % input.Geometry.Height;
            ref TileSnapshot tile = ref input[x, y];
            if (tile.HasTile && tile.TileType == TileID.Sand) continue;
            ushort original = tile.TileType;
            bool blocked = original switch
            {
                TileID.Sand => input.Region.DesertState.Underground.Contains(input.Left + x, input.Top + y),
                TileID.Stone => input.Top + y < levels.Surface + hit.Value,
                _ => IsProtected(original)
            };
            bool placeMud = !blocked && original != TileID.Mud;
            bool drain = input.Top + y > levels.Water && tile.LiquidAmount != 0;
            if (!placeMud && !drain) continue;
            if (placeMud) tile.TileType = TileID.Mud;
            if (drain)
            {
                tile.LiquidAmount = 0;
                if (tile.LiquidType == LiquidID.Lava) tile.LiquidType = (ushort)LiquidID.Water;
            }
            input.Changed(x, y);
        }
    }

    private static FeatureSources.Footprints<sbyte> BuildSources(RegionalTerrain region, ChunkGeometry geometry)
    {
        TerrainRegionSettings settings = region.Settings;
        WorldDepthLevels levels = region.Profile.PublishedLevels!;
        // 醉酒最长70步，每步横移最多6格；其它模式最多41步，每步1格。
        return new((region, geometry, ChunkGenerator.RegionalDirtToMudVersion), (settings.Drunk ? DrunkSourceRadius : 1, Draw));

        void Draw(FeatureSources.Column column, Action<int, int, sbyte> record)
        {
            foreach ((int x, ChunkRandomState state) in column.Attempts((0, settings.Height * AttemptDensity)))
            {
                Random random = new(state.HashRange(0, ShapeSalt, 0, int.MaxValue));
                int start = settings.Remix ? column.SurfaceLow : column.RockLow;
                int top = Math.Clamp(start, 1, settings.Height - 1);
                int end = settings.Remix ? Math.Clamp(column.RockLow, top + 1, settings.Height) : settings.Height;
                double cy = random.Next(top, end), cx = x;
                double strength = random.Next(2, 6);
                int steps = random.Next(2, 40);
                if (settings.Drunk)
                {
                    strength *= 1.0 + random.Next(-80, 81) * 0.01;
                    steps = (int)(steps * (1.0 + random.Next(-80, 81) * 0.01));
                }
                else if (settings.Remix) strength *= 1.0 + random.Next(-50, 51) * 0.01;
                else if (settings.Good)
                {
                    strength *= 1.0 + random.Next(-80, 81) * 0.015;
                    steps += random.Next(3);
                }

                double vx = random.Next(-10, 11) * 0.1, vy = random.Next(-10, 11) * 0.1;
                if (settings.Good) random.Next(4);
                for (int remaining = steps; strength > 0.0 && remaining > 0; remaining--)
                {
                    if (settings.Drunk && random.Next(30) == 0)
                    {
                        cx += random.Next(-100, 101) * 0.05;
                        cy += random.Next(-100, 101) * 0.05;
                    }
                    if (cy < 0.0) break;
                    double size = strength * ((double)remaining / steps) * 0.5;
                    int left = (int)Math.Floor(cx - size), right = (int)Math.Floor(cx + size);
                    int first = Math.Max(1, (int)(cy - size)), bottom = Math.Min(settings.Height - 1, (int)(cy + size));
                    for (int col = left; col < right; col++)
                    for (int row = first; row < bottom; row++)
                    {
                        long cell = (long)col * settings.Height + row;
                        double limit = strength * 0.5 * (1.0 + state.HashRange(cell, RadiusSalt + remaining, -10, 11) * 0.015);
                        if (Math.Abs(col - cx) + Math.Abs(row - cy) >= limit) continue;
                        record(col, row, (sbyte)state.HashRange(cell, StoneSalt + remaining, -50, 50));
                    }
                    cx += vx;
                    cy += vy;
                    if (settings.Drunk) random.Next(3);
                    vx += random.Next(-10, 11) * 0.05;
                    if (settings.Drunk) vx += random.Next(-10, 11) * 0.25;
                    vx = Math.Clamp(vx, -1.0, 1.0);
                    vy = Math.Clamp(vy + random.Next(-10, 11) * 0.05, -0.5, 0.5);
                    if (cy < levels.Rock + 100.0) vy = 1.0;
                    if (cy > settings.Height - 300) vy = -1.0;
                }
            }
        }
    }

    // 泥团和淤泥共用保护材料，沙和石的判定取决于各自的轨迹。
    internal static bool IsProtected(ushort type) => type is
        TileID.GoldBrick or TileID.SnowBlock or TileID.Cloud or TileID.MushroomBlock or
        TileID.RainCloud or TileID.SnowCloud or TileID.Sandstone or TileID.HardenedSand or
        TileID.CorruptSandstone or TileID.CrimsonSandstone or TileID.CorruptHardenedSand or
        TileID.CrimsonHardenedSand or TileID.DesertFossil or TileID.Marble or TileID.Granite or
        TileID.LihzahrdBrick or TileID.LihzahrdAltar;
}
