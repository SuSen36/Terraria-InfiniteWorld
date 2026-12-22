using System;
using System.Collections.Generic;
using System.Linq;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers.SurfaceCavesPass;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Carvers;

/// <summary>饥荒种子专属的波形洞穴，在地表洞穴之后写入本区块。</summary>
public sealed class WavyCavesPass : ChunkGenPass
{
    internal const int StepLimit = 500;
    private const int WaveSpacing = 80;
    private const int WaveWorldMargin = 20;
    internal const int Air = -1, DirtMerge = -2, Same = 1;

    internal readonly record struct WaveEdit(int X, int Y, short FrameX, short FrameY, bool Killed);
    internal sealed record WaveEffects(ILookup<ChunkCoord, WaveEdit> Tiles, ILookup<ChunkCoord, (int X, int Y, bool Buffered, int Order)> Water);
    internal readonly record struct WaveSlice(int X, int Top, int End, int SourceX = 0, int Step = 0);
    internal readonly record struct WaterHit(int X, int Y, int SourceX, int Step, int Visit);

    public WavyCavesPass() : base("Wavy Caves", 0.5f, category: PassCategory.TerrainShape,
        readScope: PassReadScope.GlobalLogicalWorld, writeScope: PassWriteScope.TargetChunkOnly,
        randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    public override void Apply(ChunkGenContext ctx)
    {
        if (ctx.TerrainProfile.Regions!.DontStarve)
        {
            int start = ctx.RegionStartX;
            ChunkCoord owner = ctx.RegionOwner;
            WaveEffects effects = ctx.Region._waveEffects.Value;
            ChunkData chunk = ctx.Chunk;
            TileSnapshot[] tiles = chunk.GenerationTiles;
            foreach (WaveEdit edit in effects.Tiles[owner])
            {
                int index = ctx.LocalY(edit.Y) * chunk.Width + (edit.X - start);
                ref TileSnapshot tile = ref tiles[index];
                if (edit.Killed)
                {
                    tile.HasTile = false;
                    tile.TileType = 0;
                    tile.Slope = tile.TileColor = 0;
                    tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
                }
                tile.FrameX = edit.FrameX;
                tile.FrameY = edit.FrameY;
                chunk.Dirty = true;
            }
            foreach ((int column, int row, bool buffered, int order) in effects.Water[owner])
            {
                int x = column - start, y = ctx.LocalY(row);
                tiles[y * chunk.Width + x].CheckingLiquid = true;
                chunk.Dirty = true;
                if (buffered) chunk.LiquidBuffers.Add(new StoredLiquidBuffer { GlobalX = ctx.GlobalX(x), Y = row, InitialWaveOrder = order });
                else chunk.Liquids.Add(new StoredLiquid { GlobalX = ctx.GlobalX(x), Y = row, InitialWaveOrder = order });
            }
        }
    }

    internal static IReadOnlyList<WaveSlice> BuildPlan(RegionalTerrain region, int seed)
    {
        IReadOnlyList<WaveSlice> plan = new WavyCaveSources(region);
        return plan;
    }

    internal static List<WaveSlice> Draw(RegionalTerrain region, (int Seed, int Offset) source)
    {
        TerrainRegionSettings settings = region.Settings;
        int surface = region.WorldLayers.Surface;
        Random random = new(source.Seed);
        double scale = settings.Width / 4200.0;
        double expected = 35.0 * (scale * scale);
        int count = (int)expected;
        {
            // 保留原版世界尺寸的平方缩放，将总期望沿横向摊到来源列，再做泊松抽样。
            expected *= (double)ChunkGeometry.DefaultWidth / settings.Width;
            count = SourceDensity.Count(source.Seed, 0, settings.Remix ? expected / 3.0 : expected);
        }
        List<WaveSlice> slices = new();
        int previousY = 0;
        for (int i = 0; i < count; i++)
        {
            int startY = random.Next(surface + 100, settings.Height - 300);
            for (int retry = 0; retry < 100 && Math.Abs(startY - previousY) < WaveSpacing; retry++)
                startY = random.Next(surface + 100, settings.Height - 300);
            previousY = startY;
            int startX, direction;
            {
                // 原版按序号选横坐标和方向，这两项不能消耗纵坐标及波形的随机流。
                ChunkRandomState candidate = new(source.Seed, i);
                startX = source.Offset + candidate.HashRange(0, WavyCaveSources.SourceSalt, 0, ChunkGeometry.DefaultWidth);
                direction = candidate.HashBool(1, WavyCaveSources.SourceSalt) ? -1 : 1;
            }
            TraceWave((startX, direction), startY);
        }
        return slices;

        void TraceWave((int X, int Direction) start, int startY)
        {
            (int x, int direction) = start;
            double strength = 12 + random.Next(3, 6);
            double percent = 0.25 + random.NextDouble();
            int steps = random.Next(300, StepLimit);
            int minimum = 2 + random.Next(2), maximum = 15 + random.Next(11), growth = 1 + random.Next(2);
            int ramp = (int)Math.Ceiling((double)maximum / growth);
            double amplitude = 1.0, frequency = 1.0;
            int drift = (int)(-1.0 + random.NextDouble() * 3.0);
            int height = minimum, phase = 0;
            for (int step = 0; step < steps; step++)
            {
                x += direction;
                if (step >= ramp && step < steps - ramp)
                {
                    phase++;
                    amplitude = Math.Clamp(amplitude + (random.NextDouble() - 0.5) * 0.25, 0.5, 2.0);
                    frequency = Math.Clamp(frequency + (random.NextDouble() - 0.5) * 0.02, 0.9, 1.1);
                }
                double y = startY + Math.Sin(phase * 0.1 * frequency * percent) * amplitude * strength + phase * drift;
                int oldHeight = height;
                if (step < ramp) height = Math.Min(maximum, height + growth);
                else if (step >= steps - ramp) height = Math.Max(minimum, height - growth);
                // 母本先整数除以四，再对带偏移的 Y 向零截断。
                int first = (int)(y - (oldHeight + height) / 4);
                int end = Math.Min(first + height, settings.Height - WaveWorldMargin);
                int top = Math.Max(first, WaveWorldMargin);
                // 回放按原顺序逐格推进，到结果发布时才按块归属。
                if (top < end) slices.Add(new(x, top, end, source.Offset, slices.Count));
            }
        }
    }

    internal static WaveEffects BuildEffects(RegionalTerrain region)
    {
        WaveEffects effects;
        if (region._waveSlices.Value is WavyCaveSources sources) effects = sources.Effects;
        else
        {
            ChunkGeometry geometry = new();
            List<WaterHit> water = new();
            ILookup<ChunkCoord, WaveEdit> edits = Replay(region, (0, region._waveSlices.Value, water));
            effects = new WaveEffects(edits, water.Select((hit, order) => (hit.X, hit.Y, order >= ActiveLiquidLimit, order))
                .ToLookup(e => geometry.GetChunkCoord(e.X, e.Y)));
        }
        return effects;
    }

    internal static ILookup<ChunkCoord, WaveEdit> Replay(RegionalTerrain region,
        (int Left, IReadOnlyList<WaveSlice> Slices, List<WaterHit> Water) target)
    {
        TerrainRegionSettings settings = region.Settings;
        ChunkGeometry geometry = new();
        int rows = (settings.Height + geometry.Height - 1) / geometry.Height;
        int width = geometry.Width;
        int margin = WavyCaveSources.InputColumns;
        int first = target.Left / geometry.Width - margin;
        Int128 origin = (Int128)region.RegionIndex * settings.Width;
        int minX = (int)Int128.Max(int.MinValue, (Int128)long.MinValue - origin);
        int maxX = (int)Int128.Min(int.MaxValue, (Int128)long.MaxValue - origin);
        // 邻列只读到地表洞穴。重帧需要看见本次回放在邻列的杀格，但不能把它们发布给当前列。
        SurfaceInput?[] inputs = new SurfaceInput?[((width + geometry.Width - 1) / geometry.Width + 2 * margin) * rows];
        List<(int X, int Y)> changes = new();
        List<WaterHit> water = target.Water;
        WaveSlice current = default;
        int visit = 0;
        foreach (WaveSlice slice in target.Slices)
        {
            current = slice;
            visit = 0;
            if (slice.X < minX || slice.X > maxX) continue;
            for (int y = slice.Top; y < slice.End; y++)
            {
                int x = slice.X, local = x;
                SurfaceInput input = Owner(ref local, y);
                ref TileSnapshot tile = ref input.Read(local, y);
                if (!tile.HasTile) continue;
                ref WaveLayer flags = ref input.Flags[SurfaceCellIndex(local, y)];
                tile.HasTile = false;
                tile.FrameX = tile.FrameY = -1;
                tile.Slope = 0;
                if ((flags & WaveLayer.Changed) == 0 && (uint)(x - target.Left) < width) changes.Add((x, y));
                flags |= WaveLayer.Changed | WaveLayer.Killed;
                for (int col = x - 1; col <= x + 1; col++)
                    for (int row = y - 1; row <= y + 1; row++) Frame(col, row, 0);
            }
        }
        // 首次修改决定顺序，递归重帧结束后才读取已解码格的最终帧。
        ILookup<ChunkCoord, WaveEdit> edits = changes.ToLookup(point => geometry.GetChunkCoord(point.X, point.Y), point =>
        {
            int local = point.X;
            SurfaceInput input = Owner(ref local, point.Y);
            int index = SurfaceCellIndex(point.X, point.Y);
            ref readonly TileSnapshot tile = ref input.Tiles[index];
            bool killed = (input.Flags[index] & WaveLayer.Killed) != 0;
            return new WaveEdit(point.X, point.Y, tile.FrameX, tile.FrameY, killed);
        });
        return edits;

        SurfaceInput Owner(ref int x, int y)
        {
            int slot = (ChunkGeometry.FloorDiv(x, geometry.Width) - first) * rows + y / geometry.Height;
            bool outside = (uint)x >= settings.Width;
            int offset = x;
            if (outside) x = ChunkGeometry.FloorMod(x, settings.Width);
            if (inputs[slot] == null)
            {
                RegionalTerrain terrain = outside ? region.Profile.RegionAt(checked((long)(origin + offset))) : region;
                inputs[slot] = new SurfaceInput(terrain, geometry.GetChunkCoord(x, y), new TileSnapshot[geometry.Width * geometry.Height]);
            }
            return inputs[slot]!;
        }

        Edge Frame(int x, int y, int depth)
        {
            if (x < minX || x > maxX || y <= 5 || y >= settings.Height - 5) return Edge.None;
            int local = x;
            SurfaceInput input = Owner(ref local, y);
            ref TileSnapshot tile = ref input.Read(local, y);
            if (!tile.HasTile)
            {
                visit++;
                if (tile.LiquidAmount > 0 && !tile.CheckingLiquid && water.Count < ActiveLiquidLimit + BufferedLiquidLimit &&
                    (uint)(x - target.Left) < width)
                {
                    tile.CheckingLiquid = true;
                    water.Add(new(x, y, current.SourceX, current.Step, visit));
                }
                return Edge.None;
            }
            short previousX = tile.FrameX, previousY = tile.FrameY;
            int material = tile.TileType;
            byte slope = tile.Slope;
            bool half = tile.HalfBlock;
            int up = Neighbor(x, y - 1, Edge.Down, slope is 1 or 2);
            int down = Neighbor(x, y + 1, Edge.Up, slope is 3 or 4);
            int left = Neighbor(x - 1, y, Edge.Right, slope is 2 or 4);
            int right = Neighbor(x + 1, y, Edge.Left, slope is 1 or 3);
            // 对角查询不会递归，只有四边全连时帧表才需要它们。
            (short fx, short fy, Edge merged) = up == Same && down == Same && left == Same && right == Same
                ? WaveFrame(up, down, left, right,
                    Neighbor(x - 1, y - 1, Edge.None, false), Neighbor(x + 1, y - 1, Edge.None, false),
                    Neighbor(x - 1, y + 1, Edge.None, false), Neighbor(x + 1, y + 1, Edge.None, false))
                : WaveFrame(up, down, left, right, Air, Air, Air, Air);
            tile.FrameX = fx;
            tile.FrameY = fy;
            if (previousX != fx || previousY != fy)
            {
                ref WaveLayer flags = ref input.Flags[SurfaceCellIndex(local, y)];
                if ((flags & WaveLayer.Changed) == 0 && (uint)(x - target.Left) < width) changes.Add((x, y));
                flags |= WaveLayer.Changed;
            }
            if (depth + 1 < FrameDepthLimit && previousX >= 0 && previousY >= 0 && previousX != fx && previousY != fy)
            {
                Frame(x - 1, y, depth + 1);
                Frame(x + 1, y, depth + 1);
                Frame(x, y - 1, depth + 1);
                Frame(x, y + 1, depth + 1);
            }
            return merged;

            int Neighbor(int col, int row, Edge toward, bool blocked)
            {
                if ((col < minX || col > maxX)) return Air;
                int adjacentX = col;
                SurfaceInput adjacentOwner = Owner(ref adjacentX, row);
                ref readonly TileSnapshot adjacent = ref adjacentOwner.Read(adjacentX, row);
                bool hidden = toward switch { Edge.Down => adjacent.Slope is 3 or 4, Edge.Up => adjacent.Slope is 1 or 2,
                    Edge.Right => adjacent.Slope is 1 or 3, Edge.Left => adjacent.Slope is 2 or 4, _ => false };
                int kind = Air;
                bool horizontal = toward is Edge.Left or Edge.Right;
                bool sameMaterial = adjacent.TileType == material || material is 1 or Sand && adjacent.TileType is 1 or Sand;
                bool hiddenHalf = toward == Edge.Down && half || toward == Edge.Up && adjacent.HalfBlock ||
                    horizontal && (half && !adjacent.HalfBlock && !sameMaterial || !half && adjacent.HalfBlock && adjacent.TileType != material);
                if (!blocked && !hidden && !hiddenHalf && adjacent.HasTile)
                {
                    bool joinedSlope = toward == Edge.Down && (slope is 3 or 4 || adjacent.Slope is 1 or 2) ||
                        toward == Edge.Up && (slope is 1 or 2 || adjacent.Slope is 3 or 4);
                    bool joinedHalf = toward == Edge.Down && adjacent.HalfBlock || toward is Edge.Left or Edge.Right && half && adjacent.HalfBlock;
                    if (sameMaterial || joinedSlope || joinedHalf) kind = Same;
                    else if (adjacent.TileType == 0) kind = DirtMerge;
                    else if (material == 0 && (toward == Edge.None || (Frame(col, row, depth) & toward) != 0)) kind = Same;
                }
                return kind;
            }
        }
    }

    // KillTile 只给已挖空的中心传 resetFrame，前缀内实心邻格沿用变体 0。
    internal static (short X, short Y, Edge Merged) WaveFrame(int up, int down, int left, int right,
        int upLeft, int upRight, int downLeft, int downRight)
    {
        return (up, down, left, right) switch
        {
            (DirtMerge, Same, Same, Same) => (144, 108, Edge.Up),
            (Same, DirtMerge, Same, Same) => (144, 90, Edge.Down),
            (Same, Same, DirtMerge, Same) => (162, 126, Edge.Left),
            (Same, Same, Same, DirtMerge) => (144, 126, Edge.Right),
            (DirtMerge, Same, DirtMerge, Same) => (36, 90, Edge.Up | Edge.Left),
            (DirtMerge, Same, Same, DirtMerge) => (54, 90, Edge.Up | Edge.Right),
            (Same, DirtMerge, DirtMerge, Same) => (36, 108, Edge.Down | Edge.Left),
            (Same, DirtMerge, Same, DirtMerge) => (54, 108, Edge.Down | Edge.Right),
            (Same, Same, DirtMerge, DirtMerge) => (180, 126, Edge.Left | Edge.Right),
            (DirtMerge, DirtMerge, Same, Same) => (144, 180, Edge.Up | Edge.Down),
            (DirtMerge, Same, DirtMerge, DirtMerge) => (198, 90, Edge.Up | Edge.Left | Edge.Right),
            (Same, DirtMerge, DirtMerge, DirtMerge) => (198, 144, Edge.Down | Edge.Left | Edge.Right),
            (DirtMerge, DirtMerge, Same, DirtMerge) => (216, 144, Edge.Up | Edge.Down | Edge.Right),
            (DirtMerge, DirtMerge, DirtMerge, Same) => (216, 90, Edge.Up | Edge.Down | Edge.Left),
            (DirtMerge, DirtMerge, DirtMerge, DirtMerge) => (108, 198, Edge.Up | Edge.Down | Edge.Left | Edge.Right),
            (Air, DirtMerge, Same, Same) => (234, 0, Edge.Down),
            (DirtMerge, Air, Same, Same) => (234, 18, Edge.Up),
            (Same, Same, Air, DirtMerge) => (234, 36, Edge.Right),
            (Same, Same, DirtMerge, Air) => (234, 54, Edge.Left),
            (DirtMerge, Same, Air, Same) => (72, 144, Edge.Up),
            (Same, DirtMerge, Air, Same) => (72, 90, Edge.Down),
            (DirtMerge, Same, Same, Air) => (90, 144, Edge.Up),
            (Same, DirtMerge, Same, Air) => (90, 90, Edge.Down),
            (Air, Same, DirtMerge, Same) => (0, 198, Edge.Left),
            (Air, Same, Same, DirtMerge) => (54, 198, Edge.Right),
            (Same, Air, DirtMerge, Same) => (0, 216, Edge.Left),
            (Same, Air, Same, DirtMerge) => (54, 216, Edge.Right),
            (DirtMerge, DirtMerge, Air, Air) => (108, 216, Edge.Up | Edge.Down),
            (DirtMerge, Same, Air, Air) => (126, 144, Edge.Up),
            (Same, DirtMerge, Air, Air) => (126, 90, Edge.Down),
            (Air, Air, DirtMerge, DirtMerge) => (162, 198, Edge.Left | Edge.Right),
            (Air, Air, DirtMerge, Same) => (0, 252, Edge.Left),
            (Air, Air, Same, DirtMerge) => (54, 252, Edge.Right),
            (DirtMerge, Air, Air, Air) => (108, 144, Edge.Up),
            (Air, DirtMerge, Air, Air) => (108, 90, Edge.Down),
            (Air, Air, DirtMerge, Air) => (0, 234, Edge.Left),
            (Air, Air, Air, DirtMerge) => (54, 234, Edge.Right),
            (Same, Same, Same, Same) when downRight == DirtMerge => (0, 90, Edge.None),
            (Same, Same, Same, Same) when downLeft == DirtMerge => (18, 90, Edge.None),
            (Same, Same, Same, Same) when upRight == DirtMerge => (0, 108, Edge.None),
            (Same, Same, Same, Same) when upLeft == DirtMerge => (18, 108, Edge.None),
            (Same, Same, Same, Same) when upLeft != Same && upRight != Same => (108, 18, Edge.None),
            (Same, Same, Same, Same) when downLeft != Same && downRight != Same => (108, 36, Edge.None),
            (Same, Same, Same, Same) when upLeft != Same && downLeft != Same => (180, 0, Edge.None),
            (Same, Same, Same, Same) when upRight != Same && downRight != Same => (198, 0, Edge.None),
            (Same, Same, Same, Same) => (18, 18, Edge.None),
            (not Same, Same, Same, Same) => (18, 0, Edge.None),
            (Same, not Same, Same, Same) => (18, 36, Edge.None),
            (Same, Same, not Same, Same) => (0, 0, Edge.None),
            (Same, Same, Same, not Same) => (72, 0, Edge.None),
            (not Same, Same, not Same, Same) => (0, 54, Edge.None),
            (not Same, Same, Same, not Same) => (18, 54, Edge.None),
            (Same, not Same, not Same, Same) => (0, 72, Edge.None),
            (Same, not Same, Same, not Same) => (18, 72, Edge.None),
            (Same, Same, not Same, not Same) => (90, 0, Edge.None),
            (not Same, not Same, Same, Same) => (108, 72, Edge.None),
            (not Same, Same, not Same, not Same) => (108, 0, Edge.None),
            (Same, not Same, not Same, not Same) => (108, 54, Edge.None),
            (not Same, not Same, not Same, Same) => (162, 0, Edge.None),
            (not Same, not Same, Same, not Same) => (216, 0, Edge.None),
            (not Same, not Same, not Same, not Same) => (162, 54, Edge.None),
        };
    }
}
