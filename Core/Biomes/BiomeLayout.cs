using System;
using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Biomes;

/// <summary>只用种子和全局来源号定位。范围是生成前的占地约束，不是写入或裁剪边界。</summary>
internal readonly record struct BiomeLayout(int Jungle, int JungleRadius, int Desert, int DesertRadius, int DesertTravel)
{
    private const int JungleSalt = 0x4A554E47;
    private const int DesertSalt = 0x44455354;
    private const int SmallWidth = 4200;
    internal const int DuneGap = 300;
    internal const int HiveMargin = 20;
    internal const int SnowGap = 2 * BiomeStream.RegionWidth;

    internal static BiomeLayout At(TerrainRegionSettings settings, long index)
    {
        int width = settings.Width;
        int half = width / 2;
        int side = settings.DungeonSide > 0 ? 1 : -1;
        ChunkRandomState source = new(settings.Seed, index);
        double scale = width / (double)SmallWidth;
        int radius = (int)(600 * scale);
        int hive = (int)(80 * scale) * 2 + HiveMargin;
        int travel = (int)(32 * scale);
        // 原版先定丛林侧，再从中线向同侧偏移 1/16..1/8 个世界宽度放沙漠。
        int desertDistance = source.HashRange(0, DesertSalt, half / 8, half / 4);
        int beach = side > 0 ? settings.LeftBeach : width - settings.RightBeach;
        int min = beach + radius;
        int max = half - desertDistance - hive - travel - radius - (int)(100 * scale);
        int low = settings.Remix ? 20 : settings.Anniversary ? 25 : 15;
        int high = settings.Remix || settings.Anniversary ? 35 : 30;
        int jungle = Math.Clamp(width * source.HashRange(0, JungleSalt, low, high) / 100, Math.Min(min, max), max);
        return new(side > 0 ? jungle : width - jungle, radius, half - side * desertDistance, hive, travel);
    }

    internal static List<(int Center, long Axis)> SurfaceSources(RegionalTerrain region, BiomeType type)
    {
        const int step = BiomeStream.RegionWidth;
        TerrainRegionSettings settings = region.Settings;
        Int128 start = (Int128)region.RegionIndex * settings.Width;
        long first = ChunkGeometry.FloorDiv((long)Int128.Max(long.MinValue, start), step);
        long last = ChunkGeometry.FloorDiv((long)Int128.Min(long.MaxValue, start + settings.Width - 1), step);
        List<(int, long)> sources = new();
        for (long key = first; key <= last; key++)
        {
            long axis = key * step + step / 2;
            int center = checked((int)(axis - start));
            if (center < 0 || center >= settings.Width || region.Profile.ClimateAt(axis).Type != type) continue;
            sources.Add((center, axis));
        }
        return sources;
    }

    internal static bool Intersects(TerrainRegionSettings settings, (long Start, int Width, int Gap) span)
    {
        // 用相对距离避免远端坐标转 int；跨零或跨来源号时，两侧读同一组占地。
        int width = settings.Width;
        long index = ChunkGeometry.FloorDiv(span.Start, width);
        int local = ChunkGeometry.FloorMod(span.Start, width);
        int end = local + span.Width + span.Gap;
        bool blocked = false;
        for (int i = ChunkGeometry.FloorDiv(local - span.Gap, width); i <= ChunkGeometry.FloorDiv(end - 1, width); i++)
        {
            BiomeLayout layout = At(settings, index + i);
            int left = local - span.Gap - i * width, right = end - i * width;
            int desertRadius = layout.DesertRadius + layout.DesertTravel;
            blocked = left < layout.Desert + desertRadius && right > layout.Desert - desertRadius ||
                left + span.Gap < layout.Jungle + layout.JungleRadius && right - span.Gap > layout.Jungle - layout.JungleRadius;
            if (blocked) break;
        }
        return blocked;
    }
}
