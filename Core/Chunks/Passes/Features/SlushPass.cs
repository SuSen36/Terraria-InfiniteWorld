using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>按雪区逐行范围与相邻植被转换泥、淤泥与石块。</summary>
public sealed class SlushPass : ChunkGenPass
{
    private const int GrowthRadius = 3;

    public SlushPass()
        : base("Slush", 0.5f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.GlobalLogicalWorld,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalSlushVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        RegionalTerrain region = ctx.Region;
        IceBiomePass.SnowLayout snow = region.Snow;
        lock (region.GenerationLock)
        {
            if ((region[InputVersion] == null))
            {
                PassLayer layer = ctx.GetPassInput(InputVersion);
                HashSet<ChunkCoord> owners = new();
                foreach ((int left, int right) in snow.Bands)
                for (int x = left; x < right; x += ctx.Geometry.Width - ctx.Geometry.GetLocalX(x))
                for (int y = snow.Top; y < snow.Bottom; y += ctx.Geometry.Height - ctx.Geometry.GetLocalY(y))
                    owners.Add(ctx.Geometry.GetChunkCoord(x, y));
                layer.VisitFootprint = (owner, visit) =>
                {
                    int start = checked((int)layer.Geometry.GetChunkStartX(owner));
                    int top = layer.Geometry.GetChunkStartY(owner);
                    for (int y = Math.Max(top, snow.Top); y < Math.Min(top + layer.Geometry.Height, snow.Bottom); y++)
                    {
                        (int left, int right) = snow.Row(y);
                        for (int x = Math.Max(start, left); x < Math.Min(right, start + layer.Geometry.Width); x++)
                            if (snow.Contains(x, y)) visit(x, y);
                    }
                };
                layer.BindSource(owners, ApplyOwner);
            }
        }
        if (!ctx.IsPreparingInput)
        {
            int left = ctx.RegionStartX;
            int top = ctx.ChunkStartY;
            int width = ctx.Geometry.Width, height = ctx.Geometry.Height;
            TileSnapshot[] tiles = ctx.Chunk.GenerationTiles;
            ChunkCoord lastOwner = default;
            ulong[]? lastBorder = null;
            for (int y = Math.Max(top, snow.Top); y < Math.Min(top + height, snow.Bottom); y++)
            {
                (int first, int end) = snow.Row(y);
                for (int x = Math.Max(first, left); x < Math.Min(end, left + width); x++)
                {
                    if (!snow.Contains(x, y)) continue;
                    int index = (y - top) * width + x - left;
                    ushort type = tiles[index].TileType;
                    // 母本也转换未激活格的底层类型。雪泥和冰不会改变植被判定。
                    if (type == TileID.Stone) tiles[index].TileType = TileID.IceBlock;
                    else if (type == TileID.Silt || type == TileID.Mud && !HasGrowth(x, y)) tiles[index].TileType = TileID.Slush;
                }
            }

            bool HasGrowth(int x, int y)
            {
                bool found = false;
                TerrainRegionSettings settings = ctx.Region.Settings;
                for (int col = Math.Max(0, x - GrowthRadius); !found && col <= Math.Min(settings.Width - 1, x + GrowthRadius); col++)
                {
                    for (int row = Math.Max(0, y - GrowthRadius); row <= Math.Min(settings.Height - 1, y + GrowthRadius); row++)
                    {
                        int dx = col - left, dy = row - top;
                        if ((uint)dx < width && (uint)dy < height)
                        {
                            ushort type = tiles[dy * width + dx].TileType;
                            found = type is TileID.JungleGrass or TileID.MushroomGrass or TileID.MushroomPlants or TileID.MushroomTrees;
                        }
                        else found = HasBorderGrowth(col, row);
                        if (found) break;
                    }
                }
                return found;
            }

            bool HasBorderGrowth(int col, int row)
            {
                ChunkCoord owner = ctx.Geometry.GetChunkCoord(col, row);
                if (lastBorder == null || owner != lastOwner)
                {
                    lock (ctx.Region.GenerationLock)
                    {
                        ChunkGenPipeline.RequireInput(ctx, InputVersion).Check(owner);
                        PassLayer layer = ctx.Region.RequireLayer(InputVersion);
                        Dictionary<ChunkCoord, ulong[]> borders = layer.SlushBorders ??= new();
                        if (!borders.TryGetValue(owner, out lastBorder))
                        {
                            lastBorder = CaptureBorder(layer.BorrowOwnerInput(owner, ctx), ctx.Geometry);
                            borders.Add(owner, lastBorder);
                        }
                    }
                    lastOwner = owner;
                }
                int index = ctx.Geometry.GetLocalX(col) * height + ctx.Geometry.GetLocalY(row);
                return (lastBorder[index >> 6] & (1UL << (index & 63))) != 0;
            }
        }
    }

    // 跨块只需地牢阶段边缘三格内的植被，转换不改变该判定。
    private static ulong[] CaptureBorder(ReadOnlySpan<TileSnapshot> tiles, ChunkGeometry geometry)
    {
        ulong[] border = new ulong[(tiles.Length + 63) / 64];
        for (int x = 0; x < geometry.Width; x++)
        {
            int start = x * geometry.Height;
            bool outside = x < GrowthRadius || x >= geometry.Width - GrowthRadius;
            for (int y = 0; y < geometry.Height; y++)
            {
                if (!outside && y == GrowthRadius) y = geometry.Height - GrowthRadius;
                int index = start + y;
                if (tiles[index].TileType is TileID.JungleGrass or TileID.MushroomGrass or TileID.MushroomPlants or TileID.MushroomTrees)
                    border[index >> 6] |= 1UL << (index & 63);
            }
        }
        return border;
    }

    // 只在后续生成读取尚未交接的雪区块时补该块。植被读取可以跨边，转换不跨边。
    private static void ApplyOwner(IRegionalPassContext input, ChunkCoord owner)
    {
        TerrainRegionSettings settings = input.Region.Settings;
        IceBiomePass.SnowLayout snow = input.Region.Snow;
        int start = checked((int)input.Geometry.GetChunkStartX(owner));
        int top = input.Geometry.GetChunkStartY(owner);
        for (int y = Math.Max(top, snow.Top); y < Math.Min(top + input.Geometry.Height, snow.Bottom); y++)
        {
            (int left, int right) = snow.Row(y);
            for (int x = Math.Max(start, left); x < Math.Min(right, start + input.Geometry.Width); x++)
            {
                if (!snow.Contains(x, y)) continue;
                ushort type = input.Cell(x, y).TileType;
                if (type == TileID.Stone) input.Cell(x, y, true).TileType = TileID.IceBlock;
                else if (type == TileID.Silt || type == TileID.Mud && !HasSlushGrowth(x, y)) input.Cell(x, y, true).TileType = TileID.Slush;
            }
        }

        bool HasSlushGrowth(int x, int y)
        {
            int colStart = Math.Max(0, x - GrowthRadius);
            int colEnd = Math.Min(settings.Width - 1, x + GrowthRadius);
            int rowStart = Math.Max(0, y - GrowthRadius);
            int rowEnd = Math.Min(settings.Height - 1, y + GrowthRadius);
            bool found = false;
            for (int col = colStart; !found && col <= colEnd; col++)
            {
                for (int row = rowStart; row <= rowEnd; row++)
                {
                    ushort type = input.Cell(col, row).TileType;
                    found = type is TileID.JungleGrass or TileID.MushroomGrass or TileID.MushroomPlants or TileID.MushroomTrees;
                    if (found) break;
                }
            }
            return found;
        }
    }
}
