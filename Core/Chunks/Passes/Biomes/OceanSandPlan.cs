using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.BeachesPass;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

internal static class OceanSandPlan
{
    internal sealed class OceanLayout : IEnumerable<IGrouping<ChunkCoord, (int X, int Y)>>
    {
        internal readonly List<(int X, int Y, int Outward)> Shores = new();
        internal readonly List<OceanBasin.Cell> Cells = new();
        internal OceanBasin? Basin;
        private readonly ChunkGeometry _geometry = new();
        internal readonly List<(int X, int Y)> PyramidCandidates = new();
        internal readonly Dictionary<ChunkCoord, OceanOwner> Owners = new();
        internal IEnumerable<(int X, int Y)> this[ChunkCoord key] => Owners.TryGetValue(key, out OceanOwner? owner) ? owner : Array.Empty<(int, int)>();

        internal void AddColumn(int x, (int Top, int End) run)
        {
            for (int y = run.Top; y < run.End;)
            {
                ChunkCoord key = _geometry.GetChunkCoord(x, y);
                int end = Math.Min(run.End, _geometry.GetChunkStartY(key) + _geometry.Height);
                if (!Owners.TryGetValue(key, out OceanOwner? owner))
                {
                    owner = new OceanOwner(key);
                    Owners.Add(key, owner);
                }
                owner.Columns.Add((x, y, end));
                y = end;
            }
        }

        public IEnumerator<IGrouping<ChunkCoord, (int X, int Y)>> GetEnumerator() => Owners.Values.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class OceanOwner(ChunkCoord key) : IGrouping<ChunkCoord, (int X, int Y)>
    {
        public ChunkCoord Key { get; } = key;
        internal readonly List<(int X, int Top, int End)> Columns = new();

        public IEnumerator<(int X, int Y)> GetEnumerator()
        {
            foreach ((int x, int top, int end) in Columns)
                for (int y = top; y < end; y++) yield return (x, y);
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal readonly record struct SandColumn(int Thickness, int Skip, bool Pyramid);

    // 原版 Ocean Sand 的一次半海游走。边缘五列才可能跳格，最多八格厚。
    internal static SandColumn[] SandProfile(RegionalTileRunner.TrajectoryRandom random, int width)
    {
        SandColumn[] columns = new SandColumn[width];
        int depth = random.Next(50, 100);
        for (int x = 0; x < width; x++)
        {
            if (random.Next(2) == 0) depth = Math.Clamp(depth + random.Next(-1, 2), 50, 200);
            bool pyramid = x == width / 2 && random.Next(6) == 0;
            int thickness = Math.Min(depth, Math.Min(x, width - x)) + random.Next(5);
            int skip = 0;
            if (x >= 5 && x <= width - 5) random.Advance(2 * thickness);
            else for (int y = 0; y < thickness; y++)
            {
                if (x > random.Next(5) && x < width - random.Next(5)) continue;
                skip |= 1 << y;
            }
            columns[x] = new(thickness, skip, pyramid);
        }
        return columns;
    }
}
