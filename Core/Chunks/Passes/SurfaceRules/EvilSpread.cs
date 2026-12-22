using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

internal static class EvilSpread
{
    internal const int SpreadDepth = 1000;

    internal sealed class State
    {
        internal Random SourceRandom = null!;
        internal (int Left, int Right)[]? SurfaceEdges;
        internal readonly List<(int X, int Y)> _heartPositions = new();
        // 表层转换必须立即对下一列、祭坛和下一片邪恶区域可见。
        internal readonly Dictionary<ChunkCoord, HashSet<int>> _surfaceWrites = new();
        internal readonly Dictionary<ChunkCoord, (int Index, TileSnapshot Tile)[]> SurfaceChanges = new();
        internal MushroomScan[]? _mushroomFree;
    }

    internal struct MushroomScan
    {
        private int _processed;
        private (byte Top, byte End)[]? _columns;

        internal (byte Top, byte End)[] UnwrittenColumns(JungleBlock block, ChunkGeometry geometry)
        {
            _columns ??= new (byte, byte)[geometry.Width];
            // Modified 只登记首次写入。写过的列永久回到实时扫描，覆盖同格后续改写。
            while (_processed < block.Modified.Count)
            {
                int index = block.Modified[_processed++];
                _columns[index / geometry.Height] = (byte.MaxValue, 0);
            }
            return _columns;
        }
    }

    internal static void PlaceEvilWall(this PassLayer inputLayer, int x, int y, int type, bool mute)
    {
        if (x > 1 && y > 1 && x < inputLayer._settings.Width - 2 && y < inputLayer._settings.Height - 2 && inputLayer.Cell(x, y).WallType == 0)
        {
            inputLayer.Cell(x, y, true).WallType = (ushort)type;
            inputLayer.SquareWallFrame(x, y);
        }
    }

    internal static bool IsTileNearby(this PassLayer inputLayer, int x, int y, int type, int distance)
    {
        int left = Math.Max(0, x - distance);
        int right = Math.Min(inputLayer._settings.Width - 1, x + distance);
        int top = Math.Max(0, y - distance);
        int bottom = Math.Min(inputLayer._settings.Height - 1, y + distance);
        ChunkGeometry geometry = inputLayer._geometry;
        int stride = geometry.Height;
        // 陷阱重试反复查找蘑菇草。只记本层已经完整扫过的无命中区间，不持有借出的块。
        MushroomScan[]? free = null;
        if (inputLayer._version == ChunkGenerator.RegionalTrapsVersion && type == TileID.MushroomGrass && stride < byte.MaxValue)
            free = inputLayer.Evil._mushroomFree ??= new MushroomScan[inputLayer._blocks.Length];

        bool found = false;
        int col = left;
        while (!found && col <= right && top <= bottom)
        {
            (int colSlot, int colCell) = inputLayer._columnIndex[col];
            // 纵向跨块时必须逐列从上到下借块，不能提前触及命中点后的列。
            int count = bottom - top < stride - inputLayer._rowIndex[top].Cell
                ? Math.Min(right - col + 1, geometry.Width - colCell / stride) : 1;
            int row = top;
            while (!found && row <= bottom)
            {
                (int rowSlot, int first) = inputLayer._rowIndex[row];
                int slot = inputLayer.BufferSlot(colSlot + rowSlot);
                JungleBlock block = inputLayer._blocks[slot] ??= inputLayer.LoadInput(geometry.GetChunkCoord(col, row));
                int length = Math.Min(bottom - row + 1, stride - first);
                (byte Top, byte End)[]? columns = free == null ? null : free[slot].UnwrittenColumns(block, geometry);
                found = ScanColumns(block.Tiles, columns);
                row += length;

                bool ScanColumns(TileSnapshot[] tiles, (byte Top, byte End)[]? known)
                {
                    int localX = known == null ? 0 : colCell / stride;
                    int offset = colCell;
                    bool hit = false;
                    for (int i = 0; i < count; i++, offset += stride, localX++)
                    {
                        int start = first, end = first + length;
                        (int knownTop, int knownEnd) = known == null ? (byte.MaxValue, (byte)0) : known[localX];
                        if (knownTop <= start) start = Math.Max(start, knownEnd);
                        else if (knownEnd >= end) end = Math.Min(end, knownTop);
                        if (start >= end) continue;
                        ReadOnlySpan<TileSnapshot> column = tiles.AsSpan(offset + start, end - start);
                        foreach (ref readonly TileSnapshot tile in column)
                        {
                            if (!tile.HasTile || tile.TileType != type) continue;
                            hit = true;
                            break;
                        }
                        if (hit) break;
                        if (knownTop == byte.MaxValue) continue;
                        // 仅合并相接或重叠的区间，间隙中的格子从未读取。
                        bool join = knownEnd != 0 && knownTop <= end && knownEnd >= start;
                        known![localX] = ((byte)(join ? Math.Min(start, knownTop) : start),
                            (byte)(join ? Math.Max(end, knownEnd) : end));
                    }
                    return hit;
                }
            }
            col += count;
        }
        return found;
    }

    internal static void SpreadGrass(this PassLayer inputLayer, int i, int j, int dirt, int grass, bool repeat = true)
    {
        if (i < 10 || j < 10 || i >= inputLayer._settings.Width - 10 || j >= inputLayer._settings.Height - 10) return;
        TileSnapshot seed = inputLayer.Cell(i,j);
        if (!seed.HasTile || seed.TileType != dirt) return;
        if (grass is 199 or 23)
        {
            if ((!inputLayer._settings.Anniversary && i > inputLayer._settings.Width * 0.45 && i <= inputLayer._settings.Width * 0.55) || i < BeachDistance || i >= inputLayer._settings.Width - BeachDistance) return;
        }
        else if (j >= inputLayer._region._worldSurface && dirt == 0) return;
        bool sealedIn = true;
        for (int x=i-1; x<=i+1; x++)
        {
            for (int y=j-1; y<=j+1; y++)
            {
                TileSnapshot neighbor = inputLayer.Cell(x,y);
                if (!neighbor.HasTile || !SolidGenerationMaterial(neighbor.TileType)) sealedIn = false;
                if (neighbor.LiquidAmount > 0 && neighbor.LiquidType == LiquidID.Lava) { sealedIn = true; break; }
            }
        }
        if (sealedIn || !TileID.Sets.CanBeClearedDuringGeneration[seed.TileType] || grass is (23 or 661 or 199 or 662) && inputLayer.Cell(i,j-1).TileType == 27) return;
        ref TileSnapshot target = ref inputLayer.Cell(i,j,true);
        target.TileType = (ushort)grass;
        if (inputLayer.Caves._mossCandidates != null && (i, j).CompareTo(inputLayer.Caves._mossCursor) > 0) inputLayer.Caves._mossCandidates.Add((i, j));
        target.TileColor = 0;
        target.InvisibleBlock = false;
        target.FullbrightBlock = false;
        if (repeat && inputLayer._grassSpread < SpreadDepth)
        {
            inputLayer._grassSpread++;
            for (int x=i-1; x<=i+1; x++)
                for (int y=j-1; y<=j+1; y++)
                    if (inputLayer.Cell(x,y).HasTile && inputLayer.Cell(x,y).TileType == dirt) inputLayer.SpreadGrass(x,y,dirt,grass);
            inputLayer._grassSpread--;
        }
    }
}
