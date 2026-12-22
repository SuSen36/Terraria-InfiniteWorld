using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.BeachesPass;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes.OceanSandPlan;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>按石材拒绝采样生成六种宝石，再按两个方向结算相邻列的沙。</summary>
public sealed class GemsPass : MaterialPass
{
    private const int SandMargin = 10;
    private const int ReferenceMargin = 5;

    public GemsPass()
        : base("Gems", 1.0f, PassReadScope.TargetPlusLocalNeighbor)
    {
    }

    internal override void Apply(MaterialInput input)
    {
        RegionalTerrain region = input.Region;
        Deposits deposits = region.Gems ??= new Deposits(region, input.Geometry);
        int column = checked((int)input.Owner.X);
        if (!deposits.Pages.TryGetValue(column, out SandPage? page))
        {
            int left = Math.Max(0, input.Left - input.Geometry.Width);
            int right = Math.Min(region.Settings.Width, input.Left + 2 * input.Geometry.Width);
            page = new SandPage(region.RequireLayer(ChunkGenerator.RegionalBeachesVersion), (left, right));
            Slide(page, null);
            deposits.Pages.Add(column, page);
        }
        foreach (FeatureSources.Hit<ushort> hit in deposits.Gems.ForOwner(input.Owner))
        {
            int dx = hit.Offset / input.Geometry.Height, dy = hit.Offset % input.Geometry.Height;
            ref TileSnapshot tile = ref input[dx, dy];
            if (tile.TileType != TileID.Stone) continue;
            tile.TileType = hit.Value;
            input.Changed(dx, dy);
        }
        foreach (((int x, int y), TileSnapshot slide) in page.Slides)
        {
            if ((uint)(x - input.Left) >= input.Geometry.Width || (uint)(y - input.Top) >= input.Geometry.Height) continue;
            ref TileSnapshot tile = ref input[x - input.Left, y - input.Top];
            tile.HasTile = slide.HasTile;
            tile.TileType = slide.TileType;
            input.Changed(x - input.Left, y - input.Top);
        }
    }

    internal sealed class Deposits
    {
        private readonly RegionalTerrain _region;
        internal readonly Dictionary<int, SandPage> Pages = new();
        internal readonly FeatureSources.Footprints<ushort> Gems;

        internal Deposits(RegionalTerrain region, ChunkGeometry geometry)
        {
            _region = region;
            Gems = new((region, geometry, ChunkGenerator.RegionalGemsVersion), (1, Draw));
        }

        private void Draw(FeatureSources.Column column, Action<int, int, ushort> record)
        {
            TerrainRegionSettings settings = _region.Settings;
            // 母本仅限制矿脉中心，笔刷仍可越过世界地表线。
            int surface = _region.WorldLayers.Surface;
            ushort gem = TileID.Sapphire;
            Action<int, int, bool> hit = (x, y, _) => record(x, y, gem);
            for (; gem <= TileID.Diamond; gem++)
            foreach ((int x, ChunkRandomState state) in column.Attempts((gem, GemFactor(gem) * 0.2)))
            {
                // 不读取源块来拒绝采样；判定延后到足迹和当前所有者的石格相交时。
                Random random = new(state.HashRange(0, ShapeSalt, 0, int.MaxValue));
                int y = random.Next(surface, settings.Height);
                RegionalTileRunner runner = new(settings, random, hit, continuousEdge: true);
                runner.Run((x, y), (random.Next(2, 6), random.Next(3, 7), 0, 0));
            }
        }
    }

    internal sealed class SandPage
    {
        internal readonly PassLayer Input;
        internal MaterialRows Rows;
        internal readonly Dictionary<(int X, int Y), TileSnapshot> Slides = new();
        internal List<(int X, int Start, int End, ushort Type)>? Supports;
        private readonly PassLayer.SandColumn? _column;

        internal SandPage(PassLayer input, (int Left, int Right) range)
        {
            Input = input;
            if (input.Published) _column = new PassLayer.SandColumn(input);
            Rows = CollectMaterialRows(input, range);
        }

        internal TileSnapshot Read(int x, int y)
        {
            if (!Slides.TryGetValue((x, y), out TileSnapshot tile))
                tile = _column == null ? Input.Cell(x, y) : _column.Read(x, y);
            return tile;
        }

        internal void Finish(int column)
        {
            _column!.Finish();
            Rows = default;
            foreach ((int x, int y) in Slides.Keys)
                if (x / Input.Geometry.Width != column) Slides.Remove((x, y));
        }
    }

    private static void Slide(SandPage page, PassLayer? reference)
    {
        RegionalTerrain region = page.Input.Region;
        TerrainRegionSettings settings = region.Settings;
        DungeonFootprint? dungeon = DungeonFootprint.For(region);
        Rectangle desert = region.DesertState.Underground;
        MaterialRows rows = page.Rows;
        ulong[] sand = rows.Sand, falling = rows.Falling;
        int sandWords = rows.SandWords, fallingWords = rows.FallingWords, surface = rows.Surface;
        // 来源仍限于当前区域，沿用母本边缘。内部页从相邻来源重放两轮，只提交中心页。
        int low = Math.Max(ReferenceMargin, rows.Left);
        int high = Math.Min(settings.Width - ReferenceMargin, rows.Right - 1);
        for (int step = 1; step >= -1; step -= 2)
        {
            int start = step == 1 ? low : high;
            int stop = step == 1 ? high : low;
            for (int x = start; x != stop; x += step)
            {
                int next = x + step;
                if (x > desert.Left && x < desert.Right) continue;
                ReadOnlySpan<ulong> sourceFootprint = dungeon == null ? default : dungeon[x];
                ReadOnlySpan<ulong> targetFootprint = dungeon == null ? default : dungeon[next];
                int column = (x - rows.Left) * sandWords;
                int floor = -1, supportY = -1, supportType = -1;
                int fallingColumn = (x - rows.Left) * fallingWords;
                for (int word = 0; word < sandWords; word++)
                {
                    ulong bits = sand[column + word];
                    if (bits == 0) continue;
                    // 上下两格都可能是沙才需取实格。第 63 位的支撑在下一字的首位。
                    ulong below = bits >> 1;
                    if (word + 1 < sandWords) below |= sand[column + word + 1] << 63;
                    ulong protectedSources = sourceFootprint.IsEmpty ? 0 : sourceFootprint[word];
                    for (ulong pairs = bits & below & ~protectedSources; pairs != 0; pairs &= pairs - 1)
                    {
                        int y = (word << 6) + BitOperations.TrailingZeroCount(pairs);
                        if (supportY != y)
                        {
                            TileSnapshot source = page.Read(x, y);
                            supportType = source.HasTile && TileID.Sets.Conversion.Sand[source.TileType] ? source.TileType : -1;
                            if (y < surface && (!source.HasTile || source.Inactive || !TileID.Sets.Falling[source.TileType]))
                                falling[fallingColumn + word] &= ~(1UL << (y & 63));
                        }
                        int type = supportType;
                        if (type < 0)
                        {
                            sand[column + word] &= ~(1UL << (y & 63));
                            continue;
                        }
                        supportY = y + 1;
                        TileSnapshot support = page.Read(x, supportY);
                        supportType = support.HasTile && TileID.Sets.Conversion.Sand[support.TileType] ? support.TileType : -1;
                        if (supportY < surface && (!support.HasTile || support.Inactive || !TileID.Sets.Falling[support.TileType]))
                            falling[fallingColumn + (supportY >> 6)] &= ~(1UL << (supportY & 63));
                        if (supportType < 0)
                        {
                            sand[column + (supportY >> 6)] &= ~(1UL << (supportY & 63));
                            continue;
                        }
                        // 本列从上往下只向 next 增砖。已探明的空段内，下一粒直接落在上一粒之上。
                        if (y > floor)
                        {
                            floor = y;
                            while (floor < settings.Height && !page.Read(next, floor).HasTile) floor++;
                        }
                        if (floor == settings.Height || floor <= supportY) continue;
                        int target = floor - 1;
                        // 被保护的落点既不消耗源格，也不推进下一粒共享的落点游标。
                        if (!targetFootprint.IsEmpty && (targetFootprint[target >> 6] & (1UL << (target & 63))) != 0) continue;
                        floor = target;
                        bool inactive;
                        if (reference != null)
                        {
                            reference.Cell(x, y, true).HasTile = false;
                            ref TileSnapshot landed = ref reference.Cell(next, target, true);
                            landed.HasTile = true;
                            landed.TileType = (ushort)type;
                            inactive = landed.Inactive;
                        }
                        else
                        {
                            TileSnapshot from = page.Read(x, y), landed = page.Read(next, target);
                            from.HasTile = false;
                            landed.HasTile = true;
                            landed.TileType = (ushort)type;
                            page.Slides[(x, y)] = from;
                            page.Slides[(next, target)] = landed;
                            inactive = landed.Inactive;
                        }
                        sand[column + word] &= ~(1UL << (y & 63));
                        if (target <= settings.Height - SandMargin)
                            sand[(next - rows.Left) * sandWords + (target >> 6)] |= 1UL << (target & 63);
                        if (y < surface) falling[fallingColumn + word] &= ~(1UL << (y & 63));
                        if (target < surface && !inactive && TileID.Sets.Falling[type])
                            falling[(next - rows.Left) * fallingWords + (target >> 6)] |= 1UL << (target & 63);
                    }
                }
            }
        }
    }

    private const int ShapeSalt = 0x47454D;

    private static double GemFactor(ushort gem) => gem switch
    {
        TileID.Sapphire => 0.3,
        TileID.Ruby => 0.1,
        TileID.Emerald => 0.25,
        TileID.Topaz => 0.45,
        TileID.Amethyst => 0.5,
        TileID.Diamond => 0.05,
        _ => throw new ArgumentOutOfRangeException(nameof(gem))
    };

    internal readonly record struct MaterialRows(int Left, int Right, ulong[] Sand, ulong[] Falling, int Height, int Surface, int SandWords, int FallingWords)
    {
        internal void IncludeRange(int x, (int Top, int Bottom) range)
        {
            if (x < Left || x >= Right) return;
            x -= Left;
            // 各来源单独裁剪，不能把两段之间没有材料的 owner 纳入候选。
            int top = Math.Max(SandMargin, range.Top);
            int bottom = Math.Min(Height - SandMargin, range.Bottom);
            for (int y = top; y <= bottom; y = (y | 63) + 1)
            {
                ulong mask = ulong.MaxValue << (y & 63);
                if ((y >> 6) == (bottom >> 6)) mask &= ulong.MaxValue >> (63 - (bottom & 63));
                Sand[x * SandWords + (y >> 6)] |= mask;
            }
            top = Math.Max(1, range.Top);
            bottom = Math.Min(Surface - 1, range.Bottom);
            for (int y = top; y <= bottom; y = (y | 63) + 1)
            {
                ulong mask = ulong.MaxValue << (y & 63);
                if ((y >> 6) == (bottom >> 6)) mask &= ulong.MaxValue >> (63 - (bottom & 63));
                Falling[x * FallingWords + (y >> 6)] |= mask;
            }
        }
    }

    private static MaterialRows CollectMaterialRows(PassLayer input, (int Left, int Right) range)
    {
        RegionalTerrain region = input.Region;
        TerrainRegionSettings settings = region.Settings;
        ChunkGeometry geometry = input.Geometry;
        int surface = region.WorldLayers.Surface;
        Rectangle desert = region.DesertState.Underground;
        int sandWords = (settings.Height + 63) >> 6;
        int fallingWords = (surface + 63) >> 6;
        int left = range.Left, right = range.Right;
        ulong[] sand = new ulong[(right - left) * sandWords];
        ulong[] falling = new ulong[(right - left) * fallingWords];
        OceanLayout ocean = region._ocean.Value;
        MaterialRows rows = new(left, right, sand, falling, settings.Height, surface, sandWords, fallingWords);
        int first = left / geometry.Width, last = (right - 1) / geometry.Width;
        region.SandPatches.IncludeColumnLimits((first, last), rows.IncludeRange);
        for (int page = first; page <= last; page++)
        {
            if (ocean.Basin is OceanBasin basin)
                foreach (OceanBasin.Column run in basin.Page(page)) rows.IncludeRange(run.X, (run.Bed, run.End - 1));
            for (int row = 0; row < input._rows; row++)
            {
                if (!ocean.Owners.TryGetValue(new ChunkCoord(page, row), out OceanOwner? owner)) continue;
                foreach ((int x, int top, int end) in owner.Columns) rows.IncludeRange(x, (top, end - 1));
            }
        }
        Dictionary<int, (int Top, int Bottom)> dunes = region._dunes.Value.SandRows;
        for (int x = left; x < right; x++)
            if (dunes.TryGetValue(x, out (int Top, int Bottom) limits)) rows.IncludeRange(x, limits);

        IncludeEdits(region._desert!);
        IncludeEdits(region._islands!);
        IncludeEdits(region._mushrooms!);
        foreach (PassLayer prior in region.PublishedLayers)
        {
            if (prior._version >= ChunkGenerator.RegionalGemsVersion) break;
            if (prior._version is ChunkGenerator.RegionalShiniesVersion or ChunkGenerator.RegionalSlushVersion) continue;
            IncludeEdits(prior);
        }
        return rows;

        void IncludeEdits(RegionalTileField field)
        {
            if (field.Changes.Count == 0) return;
            for (int page = first; page <= last; page++)
            for (int row = 0; row < input._rows; row++)
            {
                ChunkCoord owner = new(page, row);
                if (!field.Changes.TryGetValue(owner, out (int Index, TileSnapshot Tile)[]? edits)) continue;
                int start = page * geometry.Width;
                int top = geometry.GetChunkStartY(owner);
                bool aboveSurface = top < surface;
                bool canSlide = start <= desert.Left || start + geometry.Width > desert.Right;
                if (!aboveSurface && !canSlide) continue;
                foreach (ref readonly (int Index, TileSnapshot Tile) edit in edits.AsSpan())
                {
                    ref readonly TileSnapshot tile = ref edit.Tile;
                    if (!tile.HasTile) continue;
                    bool isSand = canSlide && TileID.Sets.Conversion.Sand[tile.TileType];
                    bool isFalling = aboveSurface && !tile.Inactive && TileID.Sets.Falling[tile.TileType];
                    if (!isSand && !isFalling) continue;
                    int x = start + edit.Index / geometry.Height;
                    if (x < left || x >= right) continue;
                    x -= left;
                    int y = top + edit.Index % geometry.Height;
                    if (isSand && y >= SandMargin && y <= settings.Height - SandMargin)
                        sand[x * sandWords + (y >> 6)] |= 1UL << (y & 63);
                    if (isFalling && y >= 1 && y < surface)
                        falling[x * fallingWords + (y >> 6)] |= 1UL << (y & 63);
                }
            }
        }
    }
}
