using System;
using System.Collections.Generic;
using System.Numerics;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

public sealed class MudWallsInJunglePass : ChunkGenPass
{
    private const int CoinFlipDepth = 2;
    private const int RandomizedDepth = 3;
    private const int EdgeSalt = 0x4D574A47;
    private const int WallSalt = EdgeSalt + 1;
    private const ushort DirtWall = 2;
    private const ushort MudWall = 59;
    private const ushort JungleWall = 15;

    public MudWallsInJunglePass()
        : base("Muds Walls In Jungle", 0.5f,
            category: PassCategory.BiomeMaterial,
            readScope: PassReadScope.TargetChunkOnly,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalJungleMudWallsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            RegionalTerrain region = input.Region;
            const int border = 5;
            int end = Math.Min(region.Settings.Height, region.WorldLayers.Surface + LatePassIndex.JungleWallSurfaceDepth);
            int last = region.Settings.Width - border;
            int min = 0, max = 0;
            // 草列已按全局坐标排序。边界取整片丛林的首尾，不能因中间几列没有草而打断泥墙。
            foreach ((long globalX, ulong[]?[] groups) in region.LateIndex.Columns)
            {
                if (groups[LatePassIndex.JungleGrassGroup] is not { } grass) continue;
                int x = ChunkGeometry.FloorMod(globalX, region.Settings.Width);
                if (x < border || x > last) continue;
                bool found = false;
                for (int row = 0; row < end; row += 64)
                {
                    if ((grass[row >> 6] & (ulong.MaxValue >> Math.Max(0, row + 64 - end))) == 0) continue;
                    found = true;
                    break;
                }
                if (!found) continue;
                if (min == 0 && x < last) min = x;
                if (x > border) max = x;
            }
            region.InitialLateJungleBounds = (input.PlantGlobalX(min), input.PlantGlobalX(max));
            // 按块截取非空位图字，避免为每一格分配候选和重复查找所属块。索引可能在物化前释放。
            Dictionary<ChunkCoord, List<(int X, int Row, ulong Bits)>> walls = new();
            ChunkGeometry geometry = input.Geometry;
            for (int x = min; x <= max; x++)
            {
                long globalX = input.PlantGlobalX(x);
                if (!region.LateIndex.Columns.TryGetValue(globalX, out ulong[]?[]? groups) ||
                    groups[LatePassIndex.MudGroup] is not { } rows) continue;
                int depth = Math.Min(x - min, max - x);
                ChunkRandomState source = new(region.Settings.Seed, globalX);
                for (int row = 0; row < end; row += 64)
                {
                    ulong bits = rows[row >> 6] & (ulong.MaxValue >> Math.Max(0, row + 64 - end));
                    if (bits == 0) continue;
                    if (depth < RandomizedDepth)
                    {
                        for (ulong edge = bits; edge != 0; edge &= edge - 1)
                        {
                            int offset = BitOperations.TrailingZeroCount(edge);
                            int y = row + offset;
                            if ((depth < CoinFlipDepth && source.HashRange(y, EdgeSalt, 0, 2) == 0) ||
                                source.HashRange(y, WallSalt, 0, 3) == 0) bits &= ~(1UL << offset);
                        }
                    }
                    while (bits != 0)
                    {
                        ChunkCoord key = geometry.GetChunkCoord(x, row + BitOperations.TrailingZeroCount(bits));
                        int boundary = geometry.GetChunkStartY(key) + geometry.Height;
                        ulong owned = bits & (ulong.MaxValue >> Math.Max(0, row + 64 - boundary));
                        if (!walls.TryGetValue(key, out List<(int, int, ulong)>? words)) walls.Add(key, words = new());
                        words.Add((x, row, owned));
                        bits ^= owned;
                    }
                }
            }
            input.BindSource(new HashSet<ChunkCoord>(walls.Keys), (_, owner) =>
            {
                foreach ((int x, int row, ulong word) in walls[owner])
                for (ulong bits = word; bits != 0; bits &= bits - 1)
                {
                    int y = row + BitOperations.TrailingZeroCount(bits);
                    if (input.Cell(x, y).WallType is DirtWall or MudWall)
                        input.Cell(x, y, true).WallType = JungleWall;
                }
                walls.Remove(owner);
            });
        });
    }
}
