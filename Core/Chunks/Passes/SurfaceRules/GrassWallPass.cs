using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

public sealed class GrassWallPass : ChunkGenPass
{
    internal const int DirtCountLimit = 3500;
    private const int SourceSalt = 0x4757414C;
    private const int StyleSalt = SourceSalt + 1, FlowerSalt = SourceSalt + 2;
    private const int WallSpreadLimit = 5000;
    private const int DecorationMargin = 5;
    private const int SurfaceInset = 10;
    private const int CardinalLinkCount = 4;
    private static readonly (int X, int Y)[] DirtLinks =
    {
        (-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (-1, 1), (1, -1), (1, 1), (-2, 0), (2, 0)
    };

    public GrassWallPass()
        : base("Grass Wall", 0.5f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalGrassWallVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, Apply);
    }

    internal void Apply(PassLayer input)
    {
        RegionalTerrain region = input.Region;
        TerrainRegionSettings settings = region.Settings;
        int surface = region.WorldLayers.Surface;
        int decorationRight = settings.Width - DecorationMargin, decorationBottom = surface - 1;
        int floodRight = settings.Width - 1, floodBottom = settings.Height - 1;
        Stack<(int X, int Y)> frontier = new();
        Queue<(int X, int Y)> pending = new();
        HashSet<(int X, int Y)> visited = new();
        int count = region.CaveCounts.Count;
        Candidates candidates = region.GrassWalls ?? throw new InvalidOperationException("Missing grass wall sources.");
        // 在首次借页前固定候选，历史回读不追加、也不改变遍历顺序。
        region._grass.Value.IncludeWallSources(candidates);
        region.GrassWalls = null;
        Dictionary<(int X, int Y), ushort> wallEdits = new();
        Int128 origin = (Int128)region.RegionIndex * settings.Width;
        foreach ((int x, int y) in candidates.Sources)
        {
            Int128 globalX = origin + x;
            if ((globalX < long.MinValue || globalX > long.MaxValue)) continue;
            ChunkRandomState state = new(settings.Seed, (long)globalX);
            input.SelectEventColumn(x);
            if (input.SkipOpenSky(x, y) != y) continue;
            ref readonly TileSnapshot tile = ref input.Cell(x, y);
            if (!tile.HasTile || tile.TileType != TileID.Grass || tile.WallType is not (2 or 63)) continue;
            bool exposed = false;
            (int X, int Y) start = (-1, -1);
            for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
            {
                ushort wall = input.Cell(col, row).WallType;
                if (wall is not (0 or 2 or 15) || input.DecorationSolid(col, row)) continue;
                if (wall == 0) exposed = true;
                else start = (col, row);
            }
            if (!exposed || start.X < 0) continue;
            count = CountDirt(start);
            if (count < DirtCountLimit)
            {
                ushort wall = (ushort)(settings.DontStarve && (state.HashRange(y, StyleSalt, 0, 3)) != 0 ? 62 : 63);
                SpreadWall(start, wall);
            }
        }
        // 洪泛只读本层之前的墙。重叠时按坐标顺序取最后一条写入。
        foreach (((int x, int y), ushort wall) in wallEdits)
        {
            input.SelectEventColumn(x);
            input.Cell(x, y, true).WallType = wall;
            if (wall == 63 && x >= DecorationMargin - 1 && x <= decorationRight &&
                y >= SurfaceInset - 1 && y <= decorationBottom) candidates.Walls.Add((x, y));
        }
        SortedSet<(int X, int Y)> sites = new();
        foreach ((int x, int y) in candidates.Walls)
        {
            input.SelectEventColumn(x);
            if (input.SkipOpenSky(x, y) != y || input.Cell(x, y).WallType is not (63 or 65)) continue;
            for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
                if (col >= DecorationMargin && col < decorationRight && row >= SurfaceInset && row < decorationBottom)
                    sites.Add((col, row));
        }
        foreach ((int x, int y) in sites)
        {
            Int128 globalX = origin + x;
            if ((globalX < long.MinValue || globalX > long.MaxValue)) continue;
            input.SelectEventColumn(x);
            ref readonly TileSnapshot tile = ref input.Cell(x, y);
            if (tile.WallType == 63 && (new ChunkRandomState(settings.Seed, (long)globalX).HashRange(y, FlowerSalt, 0, 10)) == 0) input.Cell(x, y, true).WallType = 65;
            if (!tile.HasTile || tile.TileType != TileID.Dirt) continue;
            bool grassy = false;
            for (int col = x - 1; col <= x + 1 && !grassy; col++)
            for (int row = y - 1; row <= y + 1; row++)
            {
                if (input.Cell(col, row).WallType is not (63 or 65)) continue;
                grassy = true;
                break;
            }
            if (grassy) input.SpreadGrass(x, y, TileID.Dirt, TileID.Grass);
        }
        input.GrassWallCount = (count, DirtCountLimit);
        input.BindEvents();
        int CountDirt((int X, int Y) start)
        {
            frontier.Clear();
            visited.Clear();
            frontier.Push(start);
            int dirtCount = 0;
            while (dirtCount < DirtCountLimit && frontier.TryPop(out (int X, int Y) next))
            {
                (int x, int y) = next;
                if (x <= 1 || x >= floodRight || y <= 1 || y >= floodBottom)
                {
                    dirtCount = DirtCountLimit;
                    break;
                }
                // 深度优先在出栈时登记，保留先遇到禁区还是计数上限的原顺序。
                if (!visited.Add(next)) continue;
                input.SelectEventColumn(x);
                ref readonly TileSnapshot tile = ref input.Cell(x, y);
                if (tile.HasTile && tile.TileType is 147 or 161 || tile.WallType is 244 or 83 or 3 or 187 or 216)
                {
                    dirtCount = DirtCountLimit;
                    break;
                }
                if (tile.WallType is not (2 or 59) || input.DecorationSolid(x, y)) continue;
                dirtCount++;
                for (int i = DirtLinks.Length - 1; i >= 0; i--)
                    frontier.Push((x + DirtLinks[i].X, y + DirtLinks[i].Y));
            }
            return dirtCount;
        }
        void SpreadWall((int X, int Y) start, ushort wall)
        {
            bool stopsAtAir = settings.DecorationRules.WallSpreadStopsAtAir[wall];
            int linkCount = stopsAtAir ? DirtLinks.Length : CardinalLinkCount;
            pending.Clear();
            visited.Clear();
            if (start.X >= 1 && start.X < floodRight && start.Y >= 1 && start.Y < floodBottom)
            {
                visited.Add(start);
                pending.Enqueue(start);
            }
            int spreadCount = 0;
            while (pending.TryDequeue(out (int X, int Y) next))
            {
                (int x, int y) = next;
                input.SelectEventColumn(x);
                ushort currentWall = input.Cell(x, y).WallType;
                if (currentWall == wall || settings.DecorationRules.ProtectedWalls[currentWall]) continue;
                if (!input.DecorationSolid(x, y))
                {
                    if (stopsAtAir && currentWall == 0 || ++spreadCount >= WallSpreadLimit) continue;
                    // 广度优先只保留每格首次入队的位置，限额内的写入顺序不变。
                    for (int i = 0; i < linkCount; i++)
                    {
                        (int col, int row) = (x + DirtLinks[i].X, y + DirtLinks[i].Y);
                        if (col < 1 || col >= floodRight || row < 1 || row >= floodBottom || !visited.Add((col, row))) continue;
                        pending.Enqueue((col, row));
                    }
                }
                wallEdits[next] = wall;
            }
        }
    }

    // 只收正式发布的命中；落点可能被后续层覆盖，消费时仍须复核前态。
    internal sealed class Candidates(RegionalTerrain region)
    {
        internal readonly SortedSet<(int X, int Y)> Sources = new();
        internal readonly HashSet<(int X, int Y)> Walls = new();
        internal readonly int Bottom = region.WorldLayers.Surface - 1;
        private readonly Int128 _origin = (Int128)region.RegionIndex * region.Settings.Width;

        internal void Observe((int X, int Y) cell, in TileSnapshot tile)
        {
            (int x, int y) = cell;
            if (tile.WallType is 63 or 65 && x >= DecorationMargin - 1 && x <= region.Settings.Width - DecorationMargin &&
                y >= SurfaceInset - 1 && y <= Bottom) Walls.Add(cell);
            if (tile is { HasTile: true, TileType: TileID.Grass } && AcceptsSource(x, y)) Sources.Add(cell);
        }

        internal bool AcceptsSource(int x, int y)
        {
            // 坐标抽样与读取顺序无关；重复写到同一格不会多一次机会。
            Int128 globalX = _origin + x;
            bool inside = x > 1 && x < region.Settings.Width - 2 && y > 0 &&
                y < region.WorldLayers.Surface - SurfaceInset && globalX >= long.MinValue && globalX <= long.MaxValue;
            return inside && new ChunkRandomState(region.Settings.Seed, (long)globalX).HashRange(y, SourceSalt, 0, 4) == 0;
        }
    }
}
