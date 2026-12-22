using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class CaveWallSpread
{
    internal sealed class State
    {
        internal readonly int[] _mossPalette = new int[3];
        internal ushort _mossTile, _mossWall, _neonMoss;
        internal SortedSet<(int X, int Y)>? _mossCandidates;
        internal (int X, int Y) _mossCursor;
        internal int _caveCount, _caveRock, _caveIce, _caveSand, _caveLava, _caveShroom, _caveLimit;
        internal readonly HashSet<Point> _countedCave = new();
        internal ulong[]? Visited;
        internal readonly List<int> TouchedWords = new();
        internal readonly Stack<Point> _caveFrontier = new();
    }

    internal static readonly Point[] CaveNeighbors = [new(-1, 0), new(1, 0), new(0, -1), new(0, 1)];

    internal static bool IsCaveFrameSupport(this PassLayer inputLayer, ushort type) => SolidGenerationMaterial(type) && !inputLayer.NonSolidAtCaveStage(type);

    internal static bool NonSolidAtCaveStage(this PassLayer inputLayer, ushort type) => (inputLayer._caveCrackedBrick != 0 && type == inputLayer._caveCrackedBrick) || type is 190 or 192 || type == 162 && !inputLayer._caveIceSolid || type == 225 && !inputLayer._caveHiveSolid || type == 226 && !inputLayer._caveTempleSolid || type == 232 && !inputLayer._caveWoodSolid;

    internal static bool CaveSolid(this PassLayer inputLayer, int x, int y)
    {
        ref TileSnapshot tile = ref inputLayer.Cell(x, y);
        bool solid = tile.TileType switch
        {
            162 => inputLayer._caveIceSolid,
            225 => inputLayer._caveHiveSolid,
            226 => inputLayer._caveTempleSolid,
            232 => inputLayer._caveWoodSolid,
            190 or 192 => false,
            _ => tile.TileType != inputLayer._caveCrackedBrick || inputLayer._caveCrackedBrick == 0
        };
        return solid && inputLayer.SolidCell(x, y);
    }

    internal static int CountCave(this PassLayer inputLayer, int x, int y, bool jungle = false, bool lavaOk = false)
    {
        State state = inputLayer.Caves;
        int height = inputLayer._settings.Height;
        ulong[] visited = state.Visited ??= new ulong[(inputLayer._settings.Width * height + 63) / 64];
        foreach (int word in state.TouchedWords) visited[word] = 0;
        state.TouchedWords.Clear();
        state._caveCount = state._caveRock = state._caveIce = state._caveSand = state._caveLava = state._caveShroom = 0;
        state._caveFrontier.Clear();
        state._caveFrontier.Push(new Point(x, y));
        // 母本只给非实心格去重。不同路径碰到同一块岩壁会分别计入 rockCount。
        while (state._caveCount < state._caveLimit && state._caveFrontier.TryPop(out Point point))
        {
            x = point.X;
            y = point.Y;
            if (x <= 1 || x >= inputLayer._settings.Width - 1 || y <= 1 || y >= inputLayer._settings.Height - 1) { state._caveCount = state._caveLimit; break; }
            int index = x * height + y;
            int word = index >> 6;
            ulong mask = 1UL << (index & 63);
            if ((visited[word] & mask) != 0) continue;
            ref TileSnapshot tile = ref inputLayer.Cell(x, y);
            if (tile.WallType == 244 || tile.LiquidType == LiquidID.Shimmer && tile.LiquidAmount > 0 || !jungle && tile.WallType != 0) { state._caveCount = state._caveLimit; break; }
            if (!jungle && tile.LiquidAmount > 0 && tile.LiquidType == LiquidID.Lava)
            {
                state._caveLava++;
                if (!lavaOk) { state._caveCount = state._caveLimit; break; }
            }
            if (tile.HasTile)
            {
                if (tile.TileType == 70) state._caveShroom++;
                if (tile.TileType == 1) state._caveRock++;
                if (tile.TileType is 147 or 161) state._caveIce++;
                if (tile.TileType is 53 or 396 or 397) state._caveSand++;
            }
            if (tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 && inputLayer.IsCaveFrameSupport(tile.TileType)) continue;
            if (visited[word] == 0) state.TouchedWords.Add(word);
            visited[word] |= mask;
            state._caveCount++;
            state._caveFrontier.Push(new Point(x, y + 1));
            state._caveFrontier.Push(new Point(x, y - 1));
            state._caveFrontier.Push(new Point(x + 1, y));
            state._caveFrontier.Push(new Point(x - 1, y));
        }
        return state._caveCount;
    }
}
