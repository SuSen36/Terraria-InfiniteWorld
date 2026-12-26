using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class PileFraming
{
    internal static void FramePileSquare(this PassLayer inputLayer, int x, int y)
    {
        for (int col = x - 1; col <= x + 1; col++)
            for (int row = y - 1; row <= y + 1; row++)
                inputLayer.SmoothFrame(col, row, col == x && row == y);
    }

    internal static void CheckLargePile(this PassLayer inputLayer, int x, int y)
    {
        Random random = inputLayer.DecorationRandom ?? inputLayer.Random;
        TileSnapshot part = inputLayer.Cell(x, y);
        int style = part.FrameX / 54;
        int left = x - part.FrameX % 54 / 18;
        int top = y - part.FrameY % 36 / 18;
        int height = part.TileType == 14 && style == 25 ? 1 : 2;
        bool valid = true;
        bool grass = false;
        for (int col = left; col < left + 3; col++)
        {
            TileSnapshot ground = inputLayer.Cell(col, top + height);
            ushort floor = ground.TileType;
            valid &= inputLayer.PileFloor(ground);
            grass |= floor is 2 or 477 or 492;
            valid &= (part.TileType, style) switch
            {
                (186, >= 26 and <= 31) => TileID.Sets.Snow[floor] || TileID.Sets.Conversion.Ice[floor] || floor is 162 or 224,
                (186, >= 32 and <= 34) => TileID.Sets.Mud[floor] || floor == 70,
                (187, <= 5) => TileID.Sets.Mud[floor] || floor is 60 or 226,
                (187, >= 6 and <= 8) => floor is 57 or 58 or 75 or 76,
                (187, >= 29 and <= 34) => TileID.Sets.Conversion.Sand[floor] || TileID.Sets.Conversion.HardenedSand[floor] || TileID.Sets.Conversion.Sandstone[floor],
                _ => true
            };
            for (int row = top; row < top + height; row++)
            {
                TileSnapshot other = inputLayer.Cell(col, row);
                valid &= other.HasTile && other.TileType == part.TileType && other.FrameX == style * 54 + (col - left) * 18 && other.FrameY == (row - top) * 18 + part.FrameY / 36 * 36;
            }
        }
        if (!inputLayer._destroyingPile && part.TileType == 187 && style is >= 14 and <= 16 && !grass)
            for (int col = left; col < left + 3; col++)
                for (int row = top; row < top + 2; row++)
                {
                    ref TileSnapshot other = ref inputLayer.Cell(col, row, true);
                    other.FrameX -= 378;
                    other.TileType = 186;
                }
        if (!inputLayer._destroyingPile && !valid)
        {
            inputLayer._destroyingPile = true;
            for (int col = left; col < left + 3; col++)
                for (int row = top; row < top + 3; row++)
                {
                    TileSnapshot old = inputLayer.Cell(col, row);
                    if (!old.HasTile || old.TileType != part.TileType) continue;
                    inputLayer.KillPileNeighbor(col, row);
                }
            if (inputLayer._version == ChunkGenerator.RegionalSettleLiquidsAgainVersion && part.TileType == 186 && part.FrameX is >= 864 and <= 1170)
            {
                // Check3x2在建图期仍计算钱币堆掉落的数量。
                if (part.FrameX <= 954)
                {
                    for (int amount = 20; amount <= 40; amount += 10) random.Next(amount, 100);
                    for (int amount = 20; amount <= 40; amount += 10)
                        if (random.Next(3) != 0) random.Next(amount, 100);
                    for (int chance = 2; chance <= 5; chance++)
                        for (int amount = 20; amount <= 40; amount += 10)
                            if (random.Next(chance) == 0) random.Next(amount, 100);
                }
                else
                {
                    int scale = part.FrameX <= 1062 ? 10 : 1;
                    int limit = scale == 10 ? 100 : 7;
                    random.Next(scale, limit);
                    for (int chance = 2; chance <= 5; chance++)
                        if (random.Next(chance) == 0) random.Next(chance * scale, limit);
                }
            }
            inputLayer._destroyingPile = false;
            for (int col = left - 1; col < left + 4; col++)
                for (int row = top - 1; row < top + 4; row++) inputLayer.SmoothFrame(col, row);
        }
    }

    internal static bool PileFloor(this PassLayer inputLayer, TileSnapshot ground) => ground.HasTile && !ground.Inactive && !ground.HalfBlock &&
        ((inputLayer._latePassSolid?[ground.TileType] ?? inputLayer.LateSolid(ground.TileType)) || inputLayer._settings.StructureRules.IsSolidTop(ground.TileType)) &&
        (ground.Slope is not (1 or 2) || TileID.Sets.Platforms[ground.TileType] && ground.FrameX / 18 is (>= 0 and <= 7) or (>= 12 and <= 16) or 25 or 26);

    internal static void KillPileNeighbor(this PassLayer inputLayer, int x, int y)
    {
        ref TileSnapshot tile = ref inputLayer.Cell(x, y, true);
        tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
        tile.TileType = tile.TileFrameNumber = tile.TileColor = tile.Slope = 0;
        tile.FrameX = tile.FrameY = -1;
        inputLayer.FramePileSquare(x, y);
    }

    internal static void FramePileObject(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot part = inputLayer.Cell(x, y);
        int type = part.TileType;
        if (type is 14 or 186 or 187 && !inputLayer._destroyingPile) inputLayer.CheckLargePile(x, y);
        else if (type == 178) inputLayer.FrameExposedGem(x, y);
        else if (type == 165) inputLayer.CheckStoneDecoration(x, y);
        else if (type is 484 or 485 && !inputLayer._destroyingPile) inputLayer.CheckUnderworldDesertObject(x, y);
        else if (type == 135 && !inputLayer.PileFloor(inputLayer.Cell(x, y + 1))) inputLayer.KillPileNeighbor(x, y);
        else if (type == 19) UnderworldPass.FrameHellNeighbor(inputLayer, x, y, 0);
        else if (type == 443 && !inputLayer._destroyingPile) inputLayer.FramePileGeyser(x, y);
        else if (type == 15 && !inputLayer._destroyingPile)
        {
            int styleY = part.FrameY / 40 * 40, top = part.FrameY % 40 == 18 ? y - 1 : y;
            TileSnapshot upper = inputLayer.Cell(x, top), lower = inputLayer.Cell(x, top + 1), floor = inputLayer.Cell(x, top + 2);
            bool intact = upper.TileType == type && lower.TileType == type && upper.FrameY == styleY && lower.FrameY == styleY + 18;
            if (!intact || !inputLayer.PileFloor(floor) && !inputLayer._settings.StructureRules.IsPlatform(floor.TileType))
            {
                inputLayer._destroyingPile = true;
                if (upper.HasTile && upper.TileType == type) inputLayer.KillPileNeighbor(x, top);
                if (lower.HasTile && lower.TileType == type) inputLayer.KillPileNeighbor(x, top + 1);
                inputLayer._destroyingPile = false;
            }
        }
        else if (type is 12 or 639 && !inputLayer._destroyingPile)
        {
            int left = part.FrameX is 0 or 36 ? x : x - 1, top = part.FrameY == 0 ? y : y - 1;
            bool intact = inputLayer.PileFloor(inputLayer.Cell(left, top + 2)) && inputLayer.PileFloor(inputLayer.Cell(left + 1, top + 2));
            for (int index = 0; intact && index < 4; index++)
            {
                TileSnapshot cell = inputLayer.Cell(left + index / 2, top + index % 2);
                intact = cell.HasTile && !cell.Inactive && cell.TileType == type;
            }
            if (!intact)
            {
                inputLayer._destroyingPile = true;
                for (int index = 0; index < 4; index++)
                {
                    int col = left + index / 2, row = top + index % 2;
                    TileSnapshot cell = inputLayer.Cell(col, row);
                    if (cell.HasTile && cell.TileType == type) inputLayer.KillPileNeighbor(col, row);
                }
                inputLayer._destroyingPile = false;
            }
        }
        else if (type is 240 or 440 && !inputLayer._destroyingPile)
        {
            int left = x - part.FrameX / 18 % 3, top = y - part.FrameY / 18 % 3;
            int frameX = part.FrameX / 54 * 54, frameY = part.FrameY / 54 * 54;
            bool intact = true;
            for (int dx = 0; dx < 3 && intact; dx++)
                for (int dy = 0; dy < 3 && intact; dy++)
                {
                    TileSnapshot cell = inputLayer.Cell(left + dx, top + dy);
                    intact = cell.HasTile && cell.TileType == type && cell.WallType != 0 &&
                        cell.FrameX == frameX + dx * 18 && cell.FrameY == frameY + dy * 18;
                }
            if (!intact)
            {
                inputLayer._destroyingPile = true;
                for (int index = 0; index < 9; index++)
                {
                    int col = left + index / 3, row = top + index % 3;
                    TileSnapshot cell = inputLayer.Cell(col, row);
                    if (cell.HasTile && cell.TileType == type) inputLayer.KillPileNeighbor(col, row);
                }
                inputLayer._destroyingPile = false;
            }
        }
        else if (type is 10 or 28 or 105 && !inputLayer._destroyingPile)
        {
            int width = type == 10 ? 1 : 2;
            int height = type == 28 ? 2 : 3;
            int left = x - part.FrameX / 18 % width;
            int top = y - inputLayer.Cell(left, y).FrameY / 18 % height;
            short referenceX = inputLayer.Cell(left, y).FrameX;
            int referenceY = inputLayer.Cell(left, y).FrameY / (height * 18) * height * 18;
            bool valid = type != 10 || inputLayer.LateSupport(left, top - 1) && !inputLayer._settings.StructureRules.IsSolidTop(inputLayer.Cell(left, top - 1).TileType);
            for (int col = left; col < left + width; col++)
            {
                TileSnapshot ground = inputLayer.Cell(col, top + height);
                valid &= type == 105 ? inputLayer.PileFloor(ground) : inputLayer.LateSupport(col, top + height) && (type != 10 || !inputLayer._settings.StructureRules.IsSolidTop(ground.TileType));
                for (int row = top; row < top + height; row++)
                {
                    TileSnapshot cell = inputLayer.Cell(col, row);
                    valid &= cell.HasTile && cell.TileType == type && (type == 10 || cell.FrameY == referenceY + (row - top) * 18 &&
                        (type == 28 ? cell.FrameX / 18 % 2 == col - left : cell.FrameX == referenceX + (col - left) * 18));
                }
            }
            if (!valid)
            {
                inputLayer._destroyingPile = true;
                for (int k = 0; k < width * height; k++)
                {
                    int col = left + (type == 105 ? k % width : k / height);
                    int row = top + (type == 105 ? k / width : k % height);
                    TileSnapshot cell = inputLayer.Cell(col, row);
                    if (cell.HasTile && (type == 10 || cell.TileType == type)) inputLayer.KillPileNeighbor(col, row);
                }
                inputLayer._destroyingPile = false;
            }
        }
    }

    internal static void FramePileGeyser(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot part = inputLayer.Cell(x, y);
        int style = part.FrameX / 36;
        int left = x - part.FrameX / 18 % 2;
        bool intact = true, floor = true, ceiling = true;
        for (int col = left; col < left + 2; col++)
        {
            TileSnapshot cell = inputLayer.Cell(col, y), below = inputLayer.Cell(col, y + 1), above = inputLayer.Cell(col, y - 1);
            intact &= cell.HasTile && cell.TileType == 443 && cell.FrameY == 0 && cell.FrameX == style * 36 + (col - left) * 18;
            bool flat = inputLayer.LateSolid(below.TileType) && !inputLayer._settings.StructureRules.IsSolidTop(below.TileType);
            int variant = below.FrameX / 18;
            bool top = TileID.Sets.Platforms[below.TileType] ? !below.HalfBlock && variant is >= 0 and <= 7 || variant is >= 12 and <= 16 or 25 or 26 : inputLayer.LateSolid(below.TileType) && inputLayer._settings.StructureRules.IsSolidTop(below.TileType);
            floor &= below.HasTile && !below.Inactive && (flat && (!below.HalfBlock && below.Slope == 0 && inputLayer._settings.StructureRules.AllowsAttachment(below.TileType) || below.Slope is 3 or 4) || top);
            ceiling &= above.HasTile && !above.Inactive && !TileID.Sets.NotReallySolid[above.TileType] && above.Slope is not (3 or 4) &&
                (inputLayer.LateSolid(above.TileType) && !inputLayer._settings.StructureRules.IsSolidTop(above.TileType) || above.HalfBlock || above.Slope is 1 or 2);
        }
        if (intact && (floor || ceiling))
        {
            int frame = floor ? style / 2 * 36 : (style - 2) / 2 * 36 + 72;
            for (int col = left; col < left + 2; col++) inputLayer.Cell(col, y, true).FrameX = (short)(frame + (col - left) * 18);
        }
        else
        {
            inputLayer._destroyingPile = true;
            for (int col = left; col < left + 2; col++)
                if (inputLayer.Cell(col, y).HasTile && inputLayer.Cell(col, y).TileType == 443) inputLayer.KillPileNeighbor(col, y);
            inputLayer._destroyingPile = false;
            for (int col = left - 1; col <= left + 2; col++)
                for (int row = y - 1; row <= y + 1; row++) inputLayer.SmoothFrame(col, row);
        }
    }
}


// 正式候选只寻址固定邻域；放置仍读取该版本的真实前态，不回写其它owner。
internal sealed class UndergroundDecoration
{
    internal const int SearchDepth = 120;
    private const int CandidateSize = 16;
    private const int HorizontalReach = 16;
    private const int VerticalReach = 32;
    private const int CandidateSalt = 0x554447;

    private UndergroundDecoration()
    {
    }

    internal readonly record struct Candidate(int X, int Y, int Band, Random Random);
    internal readonly record struct Distribution(int Band, double PerColumn, int Top, int Bottom);
    internal readonly record struct Work(int Version, Func<TerrainRegionSettings, Distribution[]> Distributions,
        Action<PassLayer, Candidate?> Place, Action<PassLayer>? Prepare = null, Action<PassLayer>? Begin = null, Action<PassLayer>? End = null);
    private readonly record struct Site(int X, int Y, int Band, int Seed);

    internal static void Apply(ChunkGenContext ctx, Work work)
    {
        RegionalTerrain region = ctx.Region;
        PassLayer layer;
        lock (region.GenerationLock)
        {
            layer = ctx.GetPassInput(work.Version);
            if (!layer.Published)
            {
                work.Prepare?.Invoke(layer);
                Distribution[] bands = work.Distributions(region.Settings);
                if (work.Version == ChunkGenerator.RegionalPilesVersion) layer.SurfaceReach = (HorizontalReach, VerticalReach);
                HashSet<ChunkCoord> excluded = new();
                Dictionary<ChunkCoord, List<Site>> sitesByOwner = new();
                layer.HasCandidates = owner =>
                {
                    bool found = false;
                    if (!excluded.Contains(owner))
                    {
                        List<Site> sites = GetSites(owner);
                        found = sites.Count != 0 && (work.Version != ChunkGenerator.RegionalPilesVersion ||
                            layer.HasSurfaceSupport(owner, (0, region.Settings.Width)));
                        // 地表大石堆到达下探上限仍会尝试PlaceTile。即使没有支撑，也会先重置锚点帧和半砖。
                        if (!found && owner.Y == 0 && work.Version == ChunkGenerator.RegionalPilesVersion)
                        {
                            foreach (Site site in sites)
                            {
                                if (site.Band != 2 || site.Y + SearchDepth >= layer.Geometry.Height ||
                                    layer.Geometry.GetChunkCoord(site.X, site.Y) != owner) continue;
                                found = true;
                                break;
                            }
                        }
                        // 读者统计可能先于同层支撑带就绪。只记住已证明无候选的页。
                        if (!found) excluded.Add(owner);
                    }
                    return found;
                };
                layer.BindSource(null, (_, owner) =>
                {
                    List<Site> sites = GetSites(owner);
                    sitesByOwner.Remove(owner);
                    layer._mergeEdges = layer._smoothFrameMerge = default;
                    layer.LastMaterialMerge = null;
                    work.Begin?.Invoke(layer);
                    foreach (Site site in sites)
                    {
                        if (work.Version == ChunkGenerator.RegionalPilesVersion && site.Band is 2 or 3 or 5 or 6 &&
                            layer.SkipOpenSky(site.X, site.Y) != site.Y && (site.Band is 3 or 6 || site.Y + SearchDepth + 1 < layer.Geometry.Height)) continue;
                        Random random = new(site.Seed);
                        layer.DecorationRandom = random;
                        layer.FrameSeed = site.Seed;
                        work.Place(layer, new Candidate(site.X, site.Y, site.Band, random));
                        layer.FrameSeed = null;
                    }
                    work.End?.Invoke(layer);
                });

                // 先用全球种子确定来源，空邻块不借出图格，也不计入前态的读者数。
                List<Site> GetSites(ChunkCoord owner)
                {
                    if (sitesByOwner.TryGetValue(owner, out List<Site>? cached)) return cached;
                    int left = checked((int)layer.Geometry.GetChunkStartX(owner));
                    int top = layer.Geometry.GetChunkStartY(owner);
                    Rectangle bounds = Rectangle.FromLTRB(Math.Max(20, left - HorizontalReach), Math.Max(1, top - SearchDepth - VerticalReach),
                        Math.Min(region.Settings.Width - 20, left + layer.Geometry.Width + HorizontalReach),
                        Math.Min(region.Settings.Height - 5, top + layer.Geometry.Height + VerticalReach));
                    List<Site> sites = new();
                    foreach (Distribution band in bands)
                    foreach (Site site in Candidates(layer, (bounds, band))) sites.Add(site);
                    sitesByOwner.Add(owner, sites);
                    return sites;
                }
            }
            if (!ctx.IsPreparingInput) layer.MaterializeTarget(ctx);
        }
        if (!ctx.IsPreparingInput)
        {
            layer.Project(ctx);
            layer.ProjectStructures(ctx);
        }
    }

    private static IEnumerable<Site> Candidates(PassLayer layer, (Rectangle Bounds, Distribution Distribution) request)
    {
        Rectangle bounds = request.Bounds;
        Distribution distribution = request.Distribution;
        Int128 origin = layer.Geometry.GetChunkStartX(new ChunkCoord(layer._firstChunk, 0));
        long left = (long)Int128.Clamp(origin + bounds.Left, long.MinValue, long.MaxValue);
        long right = (long)Int128.Clamp(origin + bounds.Right - 1, long.MinValue, long.MaxValue);
        long first = ChunkGeometry.FloorDiv(left, CandidateSize);
        long last = ChunkGeometry.FloorDiv(right, CandidateSize);
        int firstRow = Math.Max(bounds.Top, distribution.Top) / CandidateSize;
        int end = distribution.Bottom > 0 ? Math.Min(bounds.Bottom, distribution.Bottom) : bounds.Bottom;
        int salt = unchecked(CandidateSalt + layer._version * 397 + distribution.Band * 7919);
        for (long col = first; col <= last; col++)
        for (int row = firstRow; row * CandidateSize < end; row++)
        {
            Int128 source = (Int128)col * CandidateSize;
            if (source < long.MinValue || source > long.MaxValue) continue;
            ChunkRandomState state = new(layer._settings.Seed, col);
            int x = checked((int)(source - origin + state.HashRange(row, salt + 1, 0, CandidateSize)));
            if (x < bounds.Left || x >= bounds.Right) continue;
            Int128 global = origin + x;
            if (global < long.MinValue || global > long.MaxValue) continue;
            int top = distribution.Top switch
            {
                -1 => (int)layer.Region.Surface[x],
                -2 => (int)layer.Region.Rock[x],
                -3 => (int)(layer.Region.Surface[x] * 2 + layer.Region.Rock[x]) / 3,
                _ => distribution.Top
            };
            int bottom = distribution.Bottom switch
            {
                -1 => (int)layer.Region.Surface[x],
                _ => distribution.Bottom
            };
            top = Math.Max(5, top);
            bottom = Math.Min(layer._settings.Height - 5, bottom);
            // 只跳过与高度带无交集的候选格。权重分母仍是整带高度，不能按目标裁片重算。
            int rowTop = row * CandidateSize;
            if (bottom <= top || rowTop >= bottom || rowTop + CandidateSize <= top) continue;
            double weight = distribution.PerColumn * CandidateSize * CandidateSize / (bottom - top);
            int trials = Math.Max(1, (int)Math.Ceiling(weight));
            for (int trial = 0; trial < trials; trial++)
            {
                int trialSalt = unchecked(salt + trial * 104729);
                if (state.HashFloat(row, trialSalt) >= weight / trials) continue;
                int y = rowTop + state.HashRange(row, trialSalt + 2, 0, CandidateSize);
                if (y < top || y >= bottom || y < bounds.Top || y >= bounds.Bottom) continue;
                yield return new Site(x, y, distribution.Band, state.HashRange(row, trialSalt + 3, 0, int.MaxValue));
            }
        }
    }

    internal static Random At(PassLayer layer, Point point)
    {
        Int128 origin = layer.Geometry.GetChunkStartX(new ChunkCoord(layer._firstChunk, 0));
        Int128 global = origin + point.X;
        if (global < long.MinValue || global > long.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(point));
        ChunkRandomState state = new(layer._settings.Seed, (long)global);
        int seed = state.HashRange(point.Y, unchecked(CandidateSalt + layer._version * 397), 0, int.MaxValue);
        Random random = new(seed);
        layer.DecorationRandom = random;
        return random;
    }


}
