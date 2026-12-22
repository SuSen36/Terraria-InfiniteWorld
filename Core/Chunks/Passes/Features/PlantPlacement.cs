using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class PlantPlacement
{
    private const int ColumnSalt = 1;
    internal const int RowSalt = 2;
    internal const int ShapeSalt = 3;

    internal readonly record struct Trial(int X, ChunkRandomState State)
    {
        internal int Row(int min, int max) => State.HashRange(0, RowSalt, min, max);
        internal Random RandomForShape() => new(State.HashRange(0, ShapeSalt, 0, int.MaxValue));
    }

    // 区块列只用于定位独立的泊松来源，不补齐失败落点，也不以活动视图定数量。
    internal static IEnumerable<Trial> Trials(this PassLayer layer, (int Salt, double Density, int ReferenceCount) plan,
        PassLayer.SourceBand? band = null)
    {
        int first = band?.Left ?? 0;
        int end = band.HasValue ? first + layer.Geometry.Width : layer._settings.Width;
        for (int left = first; left < end; left += ChunkGeometry.DefaultWidth)
        {
            long source = band?.Index ?? checked(layer._firstChunk + layer.Geometry.GetChunkCoord(left, 0).X);
            foreach (Trial trial in BandTrials((layer._settings.Seed, layer._version, plan.Salt, plan.Density), new(source, left)))
                if ((uint)trial.X < layer._settings.Width) yield return trial;
        }
    }

    // 具备影响半径的来源先推导完整全球带，再裁剪落点，不能在中心处截断。
    internal static IEnumerable<Trial> BandTrials((int Seed, int Version, int Salt, double Density) plan, PassLayer.SourceBand band)
    {
        ChunkRandomState domain = new(plan.Seed, band.Index);
        int seed = domain.HashRange(plan.Version, plan.Salt, 0, int.MaxValue);
        int count = SourceDensity.Count(seed, 0, ChunkGeometry.DefaultWidth * plan.Density);
        for (int i = 0; i < count; i++)
        {
            ChunkRandomState candidate = new(seed, i);
            int x = band.Left + candidate.HashRange(0, ColumnSalt, 0, ChunkGeometry.DefaultWidth);
            yield return new Trial(x, candidate);
        }
    }

    // 来源列可越过旧区端点。每个目标列只计算自身和两侧的候选，按来源列、尝试序号稳定合并。
    internal static void BindPatches(this PassLayer layer, (int Salt, double Density, int Reach) plan,
        Action<ChunkCoord, IReadOnlyList<Trial>> apply)
    {
        Dictionary<long, List<Trial>> columns = new();
        ChunkGeometry geometry = layer.Geometry;
        TerrainRegionSettings settings = layer.Region.Settings;
        bool flowers = layer._version == ChunkGenerator.RegionalFlowersVersion;
        HashSet<long> unsupported = new();
        if (!flowers) layer.SurfaceReach = (RegionalTerrain.FrameDepthLimit + 2, RegionalTerrain.FrameDepthLimit + 4);
        PassLayer? logs = flowers ? layer.Region.RequireLayer(ChunkGenerator.RegionalPlaceFallenLogVersion) : null;
        int margin = plan.Reach + RegionalTerrain.FrameDepthLimit + 2;
        layer.HasCandidates = owner =>
        {
            int left = checked((int)geometry.GetChunkStartX(owner));
            int top = geometry.GetChunkStartY(owner);
            bool hasLog = logs != null && logs.NeedsInput(owner);
            if (logs != null && !hasLog)
            {
                foreach ((int x, int y) in logs.FlowerLogs)
                {
                    if (x < left - margin || x >= left + geometry.Width + margin || y < top - margin || y >= top + geometry.Height + margin) continue;
                    hasLog = true;
                    break;
                }
            }
            if (!hasLog && (!flowers || !settings.Remix) && top > layer.Region.TerrainPassLayers.SurfaceHigh + margin + plan.Reach) return false;
            if (!columns.TryGetValue(owner.X, out List<Trial>? entries))
            {
                columns.Add(owner.X, entries = new());
                for (int offset = -1; offset <= 1; offset++)
                {
                    long source = checked(layer._firstChunk + owner.X + offset);
                    Int128 start = (Int128)source * geometry.Width;
                    if (start < long.MinValue || start + geometry.Width - 1 > long.MaxValue) continue;
                    ChunkRandomState domain = new(settings.Seed, source);
                    int seed = domain.HashRange(layer._version, plan.Salt, 0, int.MaxValue);
                    int count = SourceDensity.Count(seed, 0, geometry.Width * plan.Density);
                    for (int attempt = 0; attempt < count; attempt++)
                    {
                        ChunkRandomState candidate = new(seed, attempt);
                        int x = left + offset * geometry.Width + candidate.HashRange(0, ColumnSalt, 0, geometry.Width);
                        if (x >= left - margin && x < left + geometry.Width + margin) entries.Add(new Trial(x, candidate));
                    }
                }
            }
            bool needed = hasLog || entries.Count != 0;
            // 向日葵必须落在草地上；保留双列花头和递归刷帧可达的支撑带。
            if (needed && !flowers && owner.Y == 0)
            {
                needed = false;
                if (!unsupported.Contains(owner.X))
                {
                    foreach (Trial trial in entries)
                    {
                        // 根列左右最大偏移由本层的斑块半径给出，另留一格给右侧花茎。
                        if (!layer.HasSurfaceSupport(owner, (trial.X - plan.Reach, trial.X + plan.Reach + 1))) continue;
                        needed = true;
                        break;
                    }
                    if (!needed) unsupported.Add(owner.X);
                }
            }
            return needed;
        };
        layer.BindSource(null, (_, owner) =>
        {
            apply(owner, columns.TryGetValue(owner.X, out List<Trial>? trials) ? trials : Array.Empty<Trial>());
            layer.FrameSeed = null;
        });
    }

    internal static long PlantGlobalX(this PassLayer layer, int x)
    {
        long globalChunk = checked(layer._firstChunk + layer.Geometry.GetChunkCoord(x, 0).X);
        long globalX = checked(layer.Geometry.GetChunkStartX(new ChunkCoord(globalChunk, 0)) + layer.Geometry.GetLocalX(x));
        return globalX;
    }

    internal static void FramePlantPlacementWithPots(this PassLayer inputLayer, int x, int y)
    {
        for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
            {
                if (!inputLayer.InsideDecorationRegion(col, row, 6)) continue;
                inputLayer.FrameDecorationTile(col, row, col == x && row == y);
                if (inputLayer.Cell(col, row) is { HasTile: true, TileType: TileID.Pots }) inputLayer.CheckPlantPlacementPot(col, row);
            }
    }

    internal static void CheckPlantPlacementPot(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot part = inputLayer.Cell(x, y);
        int left = x - part.FrameX / 18 % 2, top = y - part.FrameY / 18 % 2;
        int style = part.FrameY / 36;
        bool intact = true;
        for (int col = left; col < left + 2 && intact; col++)
        {
            TileSnapshot ground = inputLayer.Cell(col, top + 2);
            bool platform = inputLayer._settings.DecorationRules.Platforms[ground.TileType];
            intact = ground.HasTile && !ground.Inactive && !ground.HalfBlock &&
                (ground.Slope == 0 || platform && ground.Slope is 1 or 2) && (platform || inputLayer.DecorationMaterialSolid(ground.TileType));
            for (int row = top; row < top + 2 && intact; row++)
            {
                TileSnapshot piece = inputLayer.Cell(col, row);
                intact = piece.HasTile && piece.TileType == TileID.Pots && piece.FrameX / 18 % 2 == col - left &&
                    piece.FrameY == style * 36 + (row - top) * 18;
            }
        }
        if (!intact)
        {
            for (int col = left; col < left + 2; col++)
                for (int row = top; row < top + 2; row++)
                    if (inputLayer.Cell(col, row) is { HasTile: true, TileType: TileID.Pots }) inputLayer.KillDecorationTile(col, row);
            // 原版专服在跳过碎片生成前仍会抽取这些样式的随机数。
            if (style is >= 25 and <= 30)
            {
                int first = style < 28 ? 217 : 315, end = style < 28 ? 220 : 317;
                inputLayer._random.Next(first, end);
                inputLayer._random.Next(first, end);
            }
            else if (style is >= 31 and <= 33)
                for (int pieces = inputLayer._random.Next(2, 5); pieces > 0; pieces--) inputLayer._random.Next(6);
        }
    }
}
