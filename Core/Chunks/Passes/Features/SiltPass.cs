using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>按候选格墙体筛选两段淤泥轨迹。</summary>
public sealed class SiltPass : MaterialPass
{
    /// <summary>原版第一段密度：每格面积 1e-4 团。</summary>
    private const double LargeDensity = 0.0001;

    /// <summary>原版第二段密度：每格面积 5e-4 团。</summary>
    private const double SmallDensity = 0.0005;

    public SiltPass()
        : base("Silt", 0.8f)
    {
    }

    private const int ShapeSalt = 0x53494C;
    private const int DrunkSourceRadius = 3;

    internal override void Apply(MaterialInput input)
    {
        RegionalTerrain region = input.Region;
        ChunkGeometry geometry = input.Geometry;
        int surface = region.Profile.PublishedLevels!.Surface;
        FeatureSources.Footprints<byte> plan = region.SiltSources ??= BuildSources(region, geometry);
        foreach (FeatureSources.Hit<byte> hit in plan.ForOwner(input.Owner))
        {
            int x = hit.Offset / geometry.Height, y = hit.Offset % geometry.Height;
            ushort original = input[x, y].TileType;
            bool blocked = original == TileID.Sand ? input.Top + y < surface : DirtToMudPass.IsProtected(original);
            if (blocked || original == TileID.Silt) continue;
            input[x, y].TileType = TileID.Silt;
            input.Changed(x, y);
        }
    }

    private static FeatureSources.Footprints<byte> BuildSources(RegionalTerrain region, ChunkGeometry geometry)
    {
        TerrainRegionSettings settings = region.Settings;
        // 读取已发布的稀疏墙改动，不为筛选笔刷起点读取邻块前态。
        RegionalTileField[] wallInputs =
        [
            region._desert!, region._islands!, region._mushrooms!,
            region.RequireLayer(ChunkGenerator.RegionalMarbleVersion), region.RequireLayer(ChunkGenerator.RegionalGraniteVersion)
        ];
        Dictionary<ChunkCoord, HashSet<int>> desertWalls = new();
        // 最大89步，每步横移最多6格；最大半径不足13格。
        return new((region, geometry, ChunkGenerator.RegionalSiltVersion), (settings.Drunk ? DrunkSourceRadius : 1, Draw));

        void Draw(FeatureSources.Column column, Action<int, int, byte> record)
        {
            Action<int, int, bool> hit = (x, y, _) => record(x, y, 0);
            for (int band = 0; band < 2; band++)
            foreach ((int x, ChunkRandomState state) in column.Attempts((band, settings.Height * (band == 0 ? LargeDensity : SmallDensity))))
            {
                Random random = new(state.HashRange(0, ShapeSalt, 0, int.MaxValue));
                int rockHigh = Math.Clamp(column.RockHigh, 1, settings.Height - 1);
                int y = random.Next(rockHigh, settings.Height);
                if (settings.Remix)
                {
                    int surface = Math.Clamp(column.SurfaceLow, 1, settings.Height - 1);
                    y = random.Next(surface, Math.Clamp(column.RockLow, surface + 1, settings.Height));
                }
                int anchor = column.Offset + x;
                // 区域外只派生几何轨迹；没有已发布墙足迹，不能加载另一地区来验证起点。
                if ((uint)anchor < settings.Width && IsDesertWall((anchor, y))) continue;
                bool large = band == 0;
                int strength = large ? random.Next(5, 12) : random.Next(2, 5);
                int steps = large ? random.Next(15, 50) : random.Next(2, 5);
                RegionalTileRunner runner = new(settings, random, hit, continuousEdge: true);
                runner.Run((x, y), (strength, steps, 0.0, 0.0));
            }
        }

        bool IsDesertWall((int X, int Y) at)
        {
            ChunkCoord owner = geometry.GetChunkCoord(at.X, at.Y);
            bool blocked = false;
            if (wallInputs[0].Changes.ContainsKey(owner))
            {
                if (!desertWalls.TryGetValue(owner, out HashSet<int>? walls))
                {
                    desertWalls.Add(owner, walls = new());
                    foreach (RegionalTileField field in wallInputs)
                    {
                        if (!field.Changes.TryGetValue(owner, out (int Index, TileSnapshot Tile)[]? edits)) continue;
                        foreach ((int index, TileSnapshot tile) in edits)
                        {
                            if (tile.WallType is WallID.Sandstone or WallID.HardenedSand) walls.Add(index);
                            else walls.Remove(index);
                        }
                    }
                }
                blocked = walls.Contains(geometry.GetLocalX(at.X) * geometry.Height + geometry.GetLocalY(at.Y));
            }
            return blocked;
        }
    }

}
