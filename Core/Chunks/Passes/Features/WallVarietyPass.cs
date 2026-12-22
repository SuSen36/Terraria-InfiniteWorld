using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class WallVarietyPass : ChunkGenPass
{
    private const int Capacity = 1000;
    private const int ShimmerRadius = 150;
    private const int SearchSide = 128;
    private const int StateCount = 3;
    private static readonly Point[] WallOutlineOffsets =
    {
        new(1, 0), new(-1, 0), new(0, 1), new(0, -1), new(1, 1), new(1, -1), new(-1, 1), new(-1, -1)
    };

    // 父格已检查完整八邻域，子格只需按原顺序检查新露出的三个邻格。
    private static readonly Point[][] NewOutlineOffsets =
    [
        [new(1, 0), new(1, 1), new(1, -1)],
        [new(-1, 0), new(-1, 1), new(-1, -1)],
        [new(0, 1), new(1, 1), new(-1, 1)],
        [new(0, -1), new(1, -1), new(-1, -1)],
        WallOutlineOffsets
    ];

    public WallVarietyPass()
        : base("Wall Variety", 1.0f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalWallVarietyVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            RegionalTerrain region = input.Region;
            TerrainRegionSettings settings = region.Settings;
            Point shimmerCenter = region.RequireLayer(ChunkGenerator.RegionalShimmerVersion).ShimmerCenter!.Value;
            int lavaLine = region._holeLavaLine;
            ushort crackedType = region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
            int height = settings.Height;
            Point[] shape = new Point[Capacity];
            // 起点一个，首格最多入队四个，后续每个洞室格最多三个。保留全部重复项和实心项。
            (Point Cell, int Direction)[] pending = new (Point, int)[1 + 4 + (Capacity - 1) * 3];
            int[] marks = new int[SearchSide * SearchSide];
            Dictionary<int, int>? outside = null;
            int left = 0, top = 0, generation = 0;
            // 最长单格通道也受 FloodFill 容量约束，外缘与墙帧再各占一格。
            input.BindColumns((Capacity + 2, 0, height), column =>
            {
                foreach ((int? candidateX, Random random) in FeatureSources.Attempts(input, (0, 300.0 * settings.Height / 5040000.0, -1), column))
                {
                    int x = candidateX!.Value;
                    (int surfaceLow, _, int rockLow, _) = FeatureSources.Bounds(region, x);
                    int y = random.Next(surfaceLow, settings.Height - 190);
                    double candidateRock = rockLow;
                    long dx = x - shimmerCenter.X, dy = y - shimmerCenter.Y;
                    if (dx * dx + dy * dy < ShimmerRadius * ShimmerRadius) continue;
                    ref readonly TileSnapshot floor = ref input.Cell(x, y);
                    ref readonly TileSnapshot entrance = ref input.Cell(x, y - 1);
                    int wallBase;
                    if (floor.TileType == 60) wallBase = 204;
                    else if (floor.TileType != 1 || entrance.WallType != 0) continue;
                    else if (settings.Remix) wallBase = y > candidateRock ? 196 : y > lavaLine && random.Next(2) == 0 ? 208 : 212;
                    else wallBase = y < candidateRock ? 196 : y >= lavaLine ? 208 : 212;
                    ushort wall = (ushort)(wallBase + random.Next(4));
                    if (!floor.HasTile || entrance.HasTile) continue;

                    left = x - SearchSide / 2;
                    top = y - 1 - SearchSide / 2;
                    if (generation > int.MaxValue - 2 * StateCount)
                    {
                        Array.Clear(marks);
                        generation = 0;
                    }
                    if (outside is { Count: > 0 }) outside.Clear();
                    generation += StateCount;
                    int blocked = generation + 1, member = generation + 2;
                    int head = 0, tail = 0, count = 0;
                    pending[tail++] = (new Point(x, y - 1), NewOutlineOffsets.Length - 1);
                    bool invalid = false;
                    while (head < tail && count < Capacity)
                    {
                        (Point p, int direction) = pending[head++];
                        // 入口已判空，其他队列项必经父格的八邻域检查。直到铺墙前图格不变。
                        ref int state = ref State(p.X, p.Y);
                        if (state == member || state == blocked) continue;
                        state = member;
                        shape[count++] = p;
                        // 区域边界会截断搜索，跨界洞室不能按本区的封闭洞室铺墙。
                        if ((p.X <= 1 || p.X >= settings.Width - 2))
                        {
                            invalid = true;
                            break;
                        }
                        foreach (Point offset in NewOutlineOffsets[direction])
                        {
                            int col = p.X + offset.X, row = p.Y + offset.Y;
                            ref int mark = ref State(col, row);
                            if (mark >= generation) continue;
                            ref readonly TileSnapshot near = ref input.Cell(col, row);
                            if (near.HasTile && near.TileType is 147 or 161 or 396 or 397 or 70 or 191)
                            {
                                invalid = true;
                                break;
                            }
                            mark = near.HasTile && !near.Inactive && near.TileType != crackedType &&
                                near.TileType is not (162 or 190 or 192 or 226) && SolidGenerationMaterial(near.TileType)
                                ? blocked : generation;
                        }
                        if (invalid) break;
                        if (direction != 1 && p.X + 1 < settings.Width - 1) pending[tail++] = (new Point(p.X + 1, p.Y), 0);
                        if (direction != 0 && p.X > 1) pending[tail++] = (new Point(p.X - 1, p.Y), 1);
                        if (direction != 3 && p.Y + 1 < settings.Height - 1) pending[tail++] = (new Point(p.X, p.Y + 1), 2);
                        if (direction != 2 && p.Y > 1) pending[tail++] = (new Point(p.X, p.Y - 1), 3);
                    }
                    if (invalid || count <= 50) continue;
                    while (head < tail)
                    {
                        Point next = pending[head].Cell;
                        if (State(next.X, next.Y) != member) break;
                        head++;
                    }
                    if (head < tail) continue;

                    // FloodFill 以 y-1 为原点，OuterOutline 按 y 投影。重复的外缘写入也会重抽墙帧。
                    for (int i = 0; i < count; i++)
                    {
                        Point cell = shape[i];
                        PlaceVarietyWall(new Point(cell.X, cell.Y + 1), wall);
                        foreach (Point offset in WallOutlineOffsets)
                        {
                            int col = cell.X + offset.X, row = cell.Y + offset.Y;
                            if (State(col, row) != member) PlaceVarietyWall(new Point(col, row + 1), wall);
                        }
                    }
                }
            });

            // 常见洞室用入口附近的稠密标记，狭长通道越出窗口后仍按完整坐标继续探索。
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            ref int State(int col, int row)
            {
                int localX = col - left, localY = row - top;
                if ((uint)localX < SearchSide && (uint)localY < SearchSide)
                    return ref marks[localX * SearchSide + localY];
                outside ??= new Dictionary<int, int>();
                return ref CollectionsMarshal.GetValueRefOrAddDefault(outside, col * height + row, out _);
            }

            void PlaceVarietyWall(Point p, ushort wall)
            {
                if (p.Y < settings.Height && input.Cell(p.X, p.Y).WallType != 87)
                {
                    input.Cell(p.X, p.Y, true).WallType = wall;
                    input.FrameGenerationWall(p.X, p.Y);
                    input.FrameGenerationWall(p.X + 1, p.Y);
                    input.FrameGenerationWall(p.X - 1, p.Y);
                    input.FrameGenerationWall(p.X, p.Y - 1);
                    input.FrameGenerationWall(p.X, p.Y + 1);
                }
            }
        });
    }

}
