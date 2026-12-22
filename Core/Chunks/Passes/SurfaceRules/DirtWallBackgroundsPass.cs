using System;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>按三列实块屋顶与逐列深度铺设地表背景墙。</summary>
public sealed class DirtWallBackgroundsPass : ChunkGenPass
{
    internal const int MaxDirtWallDepth = 10;
    private const int DirtWallCachedColumns = 3;
    private const int DepthSalt = 0x4457414C;
    private static readonly ChunkGeometry WallGeometry = new();

    public DirtWallBackgroundsPass()
        : base("Dirt Wall Backgrounds", 0.9f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal static byte[] BuildDepths(int width, int seed)
    {
        byte[] depths = new byte[width];
        Random random = new(seed);
        int depth = 0;
        for (int column = 1; column < width - 1; column++)
        {
            depth = Math.Clamp(depth + random.Next(-1, 2), 0, MaxDirtWallDepth);
            depths[column] = (byte)depth;
        }
        return depths;
    }

    internal static (int Start, int Limit)[] ReadContinuous(RegionalTerrain region, ChunkCoord owner)
    {
        int width = WallGeometry.Width;
        int top = WallGeometry.GetChunkStartY(owner);
        int surface = region.WorldLayers.Surface;
        int bottom = surface + MaxDirtWallDepth;
        (int Start, int Limit)[] walls = Array.Empty<(int, int)>();
        lock (region.DirtWallColumns)
        {
            if (top >= bottom) return walls;
            if (region.DirtWallColumns.TryGetValue(owner.X, out (int, int)[]? cached)) return cached;
            int left = checked((int)WallGeometry.GetChunkStartX(owner));
            long blockX = checked(region.RegionIndex * (region.Settings.Width / width) + owner.X);
            ChunkRandomState current = new(region.Settings.Seed, blockX);
            ChunkRandomState next = new(region.Settings.Seed, blockX + 1);
            int depth = current.HashRange(0, DepthSalt, 0, MaxDirtWallDepth + 1);
            int target = next.HashRange(0, DepthSalt, 0, MaxDirtWallDepth + 1);
            MountCavesPass.SurfaceTileReader terrain = new(region, includeMountains: true);
            Func<int, int, bool> active = terrain.ReadWallActive;
            walls = new (int, int)[width];
            for (int x = 0; x < width; x++)
            {
                // 块首深度由全局块列锚定。只约束剩余步数能到达下一锚点，接缝处也至多变化一格。
                if (x != 0)
                {
                    int remaining = width - x;
                    depth = Math.Clamp(depth + current.HashRange(x, DepthSalt, -1, 2),
                        Math.Max(0, target - remaining), Math.Min(MaxDirtWallDepth, target + remaining));
                }
                int limit = Math.Min(bottom, surface + depth + 1);
                int column = left + x;
                int start = terrain.FirstPossibleRow(column, limit);
                while (start < limit && !HasDirtWallRoof((column, start), active)) start++;
                walls[x] = (start, limit);
            }
            region.DirtWallColumns.Add(owner.X, walls);
        }
        return walls;
    }

    public override void Apply(ChunkGenContext ctx)
    {
        int columnStart = ctx.RegionStartX;
        int width = ctx.Region.Settings.Width;
        int surface = ctx.Region.WorldLayers.Surface;
        int rowEnd = Math.Min(ctx.ChunkStartY + ctx.Geometry.Height, surface + MaxDirtWallDepth);
        TileSnapshot[] tiles = ctx.Chunk.GenerationTiles;
        int stride = ctx.Chunk.Width;
        {
            (int Start, int Limit)[] walls = ReadContinuous(ctx.Region, ctx.RegionOwner);
            for (int x = 0; x < walls.Length; x++)
                WriteColumn(x, (Math.Max(ctx.ChunkStartY, walls[x].Start), Math.Min(rowEnd, walls[x].Limit)));
        }

        void WriteColumn(int x, (int Start, int Limit) wallRows)
        {
            // 上方区块的真实前序只有泥、石、沙；遇到空气时延用上一实块的墙种。
            ushort wall = WallID.DirtUnsafe;
            for (int row = wallRows.Start; row < wallRows.Limit; row++)
            {
                int y = ctx.LocalY(row);
                ref TileSnapshot tile = ref tiles[y * stride + x];
                if (tile.HasTile) wall = tile.TileType == TileID.SnowBlock ? WallID.SnowWallUnsafe : WallID.DirtUnsafe;
                if (tile.WallType == WallID.JungleUnsafe || tile.WallType == wall) continue;
                tile.WallType = wall;
                ctx.Chunk.Dirty = true;
            }
        }
    }

    internal static bool HasDirtWallRoof((int X, int Y) tile, Func<int, int, bool> active)
    {
        (int x, int y) = tile;
        return active(x, y) && active(x, y - 1) &&
            active(x - 1, y) && active(x - 1, y - 1) &&
            active(x + 1, y) && active(x + 1, y - 1);
    }
}
