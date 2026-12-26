using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class LateDecoration
{
    internal sealed class Inputs
    {
        internal required IReadOnlyList<bool> CrimsonTiles;
        internal required IReadOnlyList<bool> CorruptTiles;
        internal required IReadOnlyList<bool> ResetFrame;
        internal required IReadOnlyList<bool> Grass;
        internal required IReadOnlyList<bool> Clouds;
        internal required IReadOnlyList<bool> Sand;
        internal required IReadOnlyList<bool> BasicChest;
        internal required IReadOnlyList<bool> Paintings;
        internal required IReadOnlyList<bool> Clearable;
        internal required bool[] Solid;
        internal required IReadOnlyList<bool> Moss;
        internal required IEnumerable<Point> Candidates;
        internal required IEnumerable<Point> Exposed;
        internal double Low, High, Surface, RockLow, StarMultiplier = 1;
        internal int JungleMin, JungleMax, Copper, Iron, OreCapacity, LavaLine;
        internal ushort CrackedBrick;
        internal Point Shimmer;

        internal int? PrepareFrame(Span<int> neighbors, int material)
        {
            bool moss = Moss[material];
            bool mossBrick = TileID.Sets.tileMossBrick[material];
            bool grassFrame = moss || mossBrick || TileID.Sets.Grass[material] || TileID.Sets.GrassSpecial[material] || TileID.Sets.NeedsGrassFraming[material];
            int substrate = moss ? 1 : mossBrick ? 38 : TileID.Sets.GrassSpecial[material] ? 59 : TileID.Sets.NeedsGrassFramingDirt[material];
            for (int i = 0; i < neighbors.Length; i++)
            {
                int id = neighbors[i];
                if (id < 0) continue;
                if (material == 0 && (Moss[id] || TileID.Sets.tileMossBrick[id]) || material == 1 && Moss[id] || material == 38 && TileID.Sets.tileMossBrick[id] || (moss || mossBrick) && TileID.Sets.Dirt[id]) neighbors[i] = material;
                else if (grassFrame && id != material && !Solid[id]) neighbors[i] = -1;
                else if (material is 2 or 477 && id == 23 || material == 23 && id == 2) neighbors[i] = substrate;
            }
            return grassFrame ? substrate : null;
        }
    }

    internal static void PrepareLateDecoration(this PassLayer inputLayer, int version)
    {
        int boundary = 70 + version - ChunkGenerator.RegionalJungleTreesVersion;
        IRegionalDecorationRules rules = inputLayer._settings.DecorationRules;
        bool[] solids = (bool[])inputLayer._settings.ResetSolidity.Clone();
        solids[484] = false;
        for (int earlier = ChunkGenerator.RegionalJungleChestsVersion; earlier < version; earlier++)
            foreach ((ushort type, bool solid) in inputLayer._region.SolidityChanges(earlier)) solids[type] = solid;
        LateDecorationCandidates candidates = inputLayer._region._decorationCandidates!;
        candidates.BindOrigin(inputLayer);
        inputLayer._lateInput = new Inputs
        {
            CrimsonTiles = rules.CrimsonTiles,
            CorruptTiles = rules.CorruptTiles,
            ResetFrame = rules.ResetFrame,
            Grass = rules.Grass,
            Clouds = rules.Clouds,
            Sand = rules.Sand,
            BasicChest = rules.BasicChest,
            Paintings = rules.Paintings,
            Clearable = rules.Clearable,
            Moss = rules.Moss,
            Solid = solids, Candidates = boundary is 70 or 75 ? candidates.Ordered(boundary) : Array.Empty<Point>(),
            Exposed = boundary == 75 ? candidates.ExposedSurface() : Array.Empty<Point>(),
            Low = inputLayer._region._decorationSurfaceLow, High = inputLayer._region._holeSurfaceHigh, Surface = inputLayer._region.Surface[^1], RockLow = inputLayer._region._decorationRockLow,
            JungleMin = inputLayer._settings.JungleMinX, JungleMax = inputLayer._settings.JungleMaxX, Copper = inputLayer._settings.Copper, Iron = inputLayer._settings.Iron,
            OreCapacity = inputLayer._settings.OrePatchCapacity, LavaLine = inputLayer._region._holeLavaLine, CrackedBrick = inputLayer._region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType,
            Shimmer = inputLayer._region.RequireLayer(ChunkGenerator.RegionalShimmerVersion).ShimmerCenter!.Value,
            StarMultiplier = inputLayer._settings.StarGameMultiplier
        };
        inputLayer._lateSolid = (bool[])solids.Clone();
    }
}

// 在前序owner写入图格时更新；同一坐标的后写覆盖先写。区域发布后只读。
internal sealed class LateDecorationCandidates
{
    private const int PageWidth = ChunkGeometry.DefaultWidth;
    private readonly Dictionary<long, Page> _pages = new();
    private long _firstPage;
    private bool _originBound;
    private readonly bool _remix;

    private sealed class Page
    {
        internal readonly Column?[] Columns = new Column?[PageWidth];
        internal readonly HashSet<int> ObservedRows = new();
        internal ulong[][]? Remix;
    }

    internal ReadOnlySpan<ulong> RemixColumn(int x)
    {
        if ((uint)x >= (uint)_width) throw new ArgumentOutOfRangeException(nameof(x));
        _pages.TryGetValue(checked(_firstPage + x / PageWidth), out Page? page);
        return page?.Remix?[x % PageWidth];
    }

    internal void BindOrigin(PassLayer input)
    {
        long firstPage = input._firstChunk;
        if (_originBound && firstPage != _firstPage)
            throw new InvalidOperationException("Decoration pages cannot change their global origin.");
        if (!_originBound)
        {
            // 早期观察只收到区内owner；首次绑定后，所有页键保持全球chunk坐标。
            if (firstPage != 0 && _pages.Count != 0)
            {
                KeyValuePair<long, Page>[] existing = _pages.ToArray();
                _pages.Clear();
                foreach (KeyValuePair<long, Page> item in existing)
                    _pages.Add(checked(firstPage + item.Key), item.Value);
            }
            _firstPage = firstPage;
            _originBound = true;
        }
    }

    internal void ObserveInput(ChunkCoord owner, JungleBlock block)
    {
        int index = checked((int)owner.X);
        long key = checked(_firstPage + owner.X);
        if (!_pages.TryGetValue(key, out Page? page)) _pages.Add(key, page = new Page());
        // 首次读取时填充位图，之后只应用写入增量。登记顺序不决定遍历顺序。
        if (page.ObservedRows.Add(owner.Y))
        {
            int height = ChunkGeometry.DefaultHeight;
            int top = owner.Y * height;
            for (int dx = 0; dx < PageWidth; dx++)
                ObserveColumn((index * PageWidth + dx, top), block.Tiles.AsSpan(dx * height, height));
        }
    }

    private IEnumerable<(int X, Column Data)> PopulatedColumns()
    {
        // 放置期间首次读取可能登记后续页；按坐标查找，避免可变字典枚举失效。
        int first = 0;
        int end = (_width + PageWidth - 1) / PageWidth;
        for (int index = first; index < end; index++)
        {
            if (!_pages.TryGetValue(checked(_firstPage + index), out Page? page)) continue;
            for (int local = 0; local < PageWidth; local++)
            {
                if (page.Columns[local] is Column column) yield return (index * PageWidth + local, column);
            }
        }
    }

    private readonly int _width, _height, _surface;
    private readonly double _high;
    private readonly IRegionalStructureAdapter _rules;

    private sealed class Column(int height, int surface)
    {
        internal readonly ulong[] Jungle = new ulong[(height+63)/64];
        internal readonly ulong[] Settlement = new ulong[(height+63)/64];
        internal readonly ulong[] Materials = new ulong[(surface+64)/64];
        internal readonly ulong[] Active = new ulong[(surface+64)/64];
        internal readonly ulong[] AirWall = new ulong[(surface+64)/64];
    }

    internal LateDecorationCandidates(TerrainRegionSettings settings, int surface, double high)
    {
        _remix = settings.Remix;
        _rules = settings.StructureRules;
        _width = settings.Width;
        _height = settings.Height;
        _surface = surface;
        _high = high;
    }

    private void ObserveColumn((int X, int Top) start, ReadOnlySpan<TileSnapshot> tiles)
    {
        int x = start.X, y = start.Top, end = y + tiles.Length;
        // 颠倒世界还要按原序查询矿物、苔藓和墙。越界时保留逐格校验的失败位置。
        if (_remix || (uint)x >= (uint)_width || y < 0 || end > _height)
            for (; y < end; y++) Observe(x, y, in tiles[y - start.Top]);

        // 首读前可能已有清墙记录，只覆盖本列属于该owner的位。地表五个位面共用一次页定位。
        Page page = _pages[checked(_firstPage + x / PageWidth)];
        int local = x % PageWidth;
        int split = Math.Min(end, _surface + 1);
        while (y < split)
        {
            int word = y >> 6;
            int stop = Math.Min(split, (word + 1) << 6);
            ulong mask = (ulong.MaxValue << (y & 63)) & (ulong.MaxValue >> ((-stop) & 63));
            ulong jungle = 0, settlement = 0, material = 0, active = 0, airWall = 0;
            for (; y < stop; y++)
            {
                ref readonly TileSnapshot tile = ref tiles[y - start.Top];
                ulong bit = 1UL << (y & 63);
                if (tile.HasTile)
                {
                    active |= bit;
                    if (tile.TileType is 0 or 1 or 40 or 60 || _rules.IsOre(tile.TileType)) material |= bit;
                    if (tile.TileType == TileID.JungleGrass && (y < _surface - 1 || y < _height - 350)) jungle |= bit;
                    if (tile.TileType == TileID.Sand && y < _surface) settlement |= bit;
                }
                else if (tile.WallType != 0) airWall |= bit;
                if (tile.WallType is 187 or 216 || tile.Slope != 0 || tile.HalfBlock) settlement |= bit;
            }
            Column? column = page.Columns[local];
            if (column == null && (active | airWall | settlement) == 0) continue;
            column ??= page.Columns[local] = new Column(_height, _surface);
            column.Jungle[word] = (column.Jungle[word] & ~mask) | jungle;
            column.Settlement[word] = (column.Settlement[word] & ~mask) | settlement;
            column.Materials[word] = (column.Materials[word] & ~mask) | material;
            column.Active[word] = (column.Active[word] & ~mask) | active;
            column.AirWall[word] = (column.AirWall[word] & ~mask) | airWall;
        }
        while (y < end)
        {
            int word = y >> 6;
            int stop = Math.Min(end, (word + 1) << 6);
            ulong mask = (ulong.MaxValue << (y & 63)) & (ulong.MaxValue >> ((-stop) & 63));
            ulong jungle = 0, settlement = 0;
            for (; y < stop; y++)
            {
                ref readonly TileSnapshot tile = ref tiles[y - start.Top];
                if (tile.TileType == 60 && tile.HasTile && y < _height - 350) jungle |= 1UL << (y & 63);
                if (tile.WallType is 187 or 216 || tile.Slope != 0 || tile.HalfBlock) settlement |= 1UL << (y & 63);
            }
            Column? column = page.Columns[local];
            if (column == null && (jungle | settlement) == 0) continue;
            column ??= page.Columns[local] = new Column(_height, _surface);
            ref ulong grass = ref column.Jungle[word];
            ref ulong settle = ref column.Settlement[word];
            if ((grass & mask) != jungle) grass = (grass & ~mask) | jungle;
            if ((settle & mask) != settlement) settle = (settle & ~mask) | settlement;
        }
    }

    internal void Observe(int x, int y, in TileSnapshot tile, bool beforeCleanup = true)
    {
        if ((uint)x >= (uint)_width || (uint)y >= (uint)_height) throw new ArgumentOutOfRangeException();
        long key = checked(_firstPage + x / PageWidth);
        if (!_pages.TryGetValue(key, out Page? page)) _pages.Add(key, page = new Page());
        int local = x % PageWidth;
        if (_remix)
        {
            ushort type = tile.TileType, wall = tile.WallType;
            bool target = tile.TileColor != 0 || tile.WallColor != 0 || type == 2 || tile.HasTile && (type is 0 or 40 || _rules.IsOre(type) || _rules is IRegionalDecorationRules rules && rules.Moss[type] || TileID.Sets.Conversion.Stone[type] || TileID.Sets.Conversion.JungleGrass[type] || TileID.Sets.Conversion.Grass[type] || TileID.Sets.Conversion.Ice[type] || TileID.Sets.Conversion.Sand[type] || TileID.Sets.Conversion.HardenedSand[type] || TileID.Sets.Conversion.Sandstone[type] || TileID.Sets.Conversion.Thorn[type]) || wall > 0 && (WallID.Sets.Conversion.Grass[wall] || WallID.Sets.Conversion.Stone[wall] || WallID.Sets.Conversion.HardenedSand[wall] || WallID.Sets.Conversion.Sandstone[wall] || WallID.Sets.Conversion.NewWall1[wall] || WallID.Sets.Conversion.NewWall2[wall] || WallID.Sets.Conversion.NewWall3[wall] || WallID.Sets.Conversion.NewWall4[wall]);
            if (target || page.Remix?[local] != null)
            {
                page.Remix ??= new ulong[PageWidth][];
                ulong[] words = page.Remix[local] ??= new ulong[(_height + 63) / 64];
                ulong mask = 1UL << (y & 63);
                words[y / 64] = target ? words[y / 64] | mask : words[y / 64] & ~mask;
            }
        }
        bool jungle = tile.HasTile && tile.TileType == TileID.JungleGrass && (y < _surface - 1 || y < _height - 350);
        bool settlement = tile.WallType is 187 or 216 || tile.Slope != 0 || tile.HalfBlock || (y<_surface && tile.HasTile && tile.TileType==53);
        Column? column = page.Columns[local];
        if (column == null)
        {
            if (!jungle && !settlement && (y>_surface || (!tile.HasTile && tile.WallType==0))) return;
            column = new Column(_height,_surface);
            page.Columns[local] = column;
        }
        int word = y >> 6;
        ulong bit = 1UL << (y & 63);
        ref ulong grass = ref column.Jungle[word];
        ref ulong settle = ref column.Settlement[word];
        if (((grass & bit) != 0) != jungle) grass ^= bit;
        if (beforeCleanup && ((settle & bit) != 0) != settlement) settle ^= bit;
        if (y <= _surface)
        {
            bool material = tile.HasTile && (tile.TileType is 0 or 1 or 40 or 60 || _rules.IsOre(tile.TileType));
            column.Materials[word]=(column.Materials[word]&~bit)|(material?bit:0);
            column.Active[word]=(column.Active[word]&~bit)|(tile.HasTile?bit:0);
            column.AirWall[word]=(column.AirWall[word]&~bit)|(!tile.HasTile && tile.WallType!=0?bit:0);
        }
    }

    internal int? FirstSurfaceObstacle(int x, (int Start, int End) band)
    {
        int? result = null;
        if (_pages.TryGetValue(checked(_firstPage + x / PageWidth), out Page? page))
        {
            Column? column = page.Columns[x % PageWidth];
            int y = band.Start;
            while (y < band.End && page.ObservedRows.Contains(y / ChunkGeometry.DefaultHeight))
            {
                int end = Math.Min(band.End, Math.Min((y / ChunkGeometry.DefaultHeight + 1) * ChunkGeometry.DefaultHeight, (y / 64 + 1) * 64));
                ulong mask = (ulong.MaxValue << (y & 63)) & (ulong.MaxValue >> ((-end) & 63));
                ulong hits = column == null ? 0 : (column.Active[y >> 6] | column.AirWall[y >> 6]) & mask;
                if (hits != 0)
                {
                    result = y / 64 * 64 + BitOperations.TrailingZeroCount(hits);
                    break;
                }
                y = end;
            }
            if (y == band.End) result = band.End;
        }
        return result;
    }

    // 空段与尚未登记的段分开表示，后者必须查询该阶段的真实输入。
    internal int? FirstJungleGrass(int x, (int Top, int End) band)
    {
        int? result = null;
        if (_pages.TryGetValue(checked(_firstPage + x / PageWidth), out Page? page))
        {
            Column? column = page.Columns[x % PageWidth];
            int y = band.Top;
            while (y < band.End && page.ObservedRows.Contains(y / ChunkGeometry.DefaultHeight))
            {
                int end = Math.Min(band.End, Math.Min((y / ChunkGeometry.DefaultHeight + 1) * ChunkGeometry.DefaultHeight, (y / 64 + 1) * 64));
                ulong active = (column?.Active[y / 64] ?? 0) & (ulong.MaxValue << (y & 63)) & (ulong.MaxValue >> ((-end) & 63));
                if (active != 0)
                {
                    int first = BitOperations.TrailingZeroCount(active);
                    result = (column!.Jungle[y / 64] & (1UL << first)) != 0 ? y / 64 * 64 + first : -1;
                    break;
                }
                y = end;
            }
            if (y == band.End) result = -1;
        }
        return result;
    }

    // 延迟试画的前序洞墙仍可还原半砖。只让早于Quick Cleanup的增量更新此位图，
    // 每带在真实读取时按列取字，不复制整区，也不接纳清理自身或后续Pots的新候选。
    internal IEnumerable<Point> CleanupBand((int Left, int Right) band)
    {
        for (int x = band.Left; x < band.Right; x++)
        {
            if (!_pages.TryGetValue(checked(_firstPage + x / PageWidth), out Page? page) ||
                page.Columns[x % PageWidth] is not Column column) continue;
            ulong[] words = column.Settlement;
            for (int i = 0; i < words.Length; i++)
            for (ulong bits = words[i]; bits != 0; bits &= bits - 1)
                yield return new Point(x, i * 64 + BitOperations.TrailingZeroCount(bits));
        }
    }

    internal IEnumerable<Point> Ordered(int boundary)
    {
        foreach ((int x, Column column) in PopulatedColumns())
        {
            if (boundary==75 && (x<50 || x>=_width-50)) continue;
            ulong[] words=boundary switch {70=>column.Jungle,75=>column.Materials,_=>throw new ArgumentOutOfRangeException(nameof(boundary))};
            for (int word=0;word<words.Length;word++)
                for(ulong bits=words[word];bits!=0;bits&=bits-1)
                {
                    int y=word*64+BitOperations.TrailingZeroCount(bits);
                    if (boundary == 70 && y < _surface - 1) continue;
                    if(boundary!=75 || y>=50) yield return new Point(x,y);
                }
        }
    }

    internal IEnumerable<Point> ExposedSurface()
    {
        foreach ((int x, Column column) in PopulatedColumns())
        {
            if(x<10 || x>=_width-10) continue;
            bool open=true, done=false;
            for(int w=0;w<column.Active.Length && !done;w++)
            {
                ulong active=column.Active[w], walls=column.AirWall[w];
                if((active|walls)==0){open=true;continue;}
                for(int offset=0;offset<64;offset++)
                {
                    int y=64*w+offset;
                    if(y>=_surface-1){done=true;break;}
                    ulong mask=1UL<<offset;
                    if((active&mask)!=0)
                    {
                        if(open) yield return new Point(x,y);
                        if(y>_high){done=true;break;}
                        open=false;
                    }
                    else if((walls&mask)==0) open=true;
                }
            }
        }
    }
}
