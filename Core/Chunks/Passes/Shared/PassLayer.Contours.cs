using System;
using System.Collections.Generic;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal partial class PassLayer
{
    internal (ulong[] Active, ulong[] Special, ulong[] Candidates) ReadContourInput(int firstColumn)
    {
        int width = _settings.Width, height = _settings.Height, words = (height + 63) / 64;
        (ulong[] active, ulong[] unresolved, ulong[] special) = ReadTerrainMask(firstColumn);
        // 雪带包含跨区来源和尾部；平滑未解析的两侧边带仍保守保留。
        ulong[] iceColumns = new ulong[(width + 63) / 64];
        foreach ((int left, int right) in Region.Snow.Bands)
            for (int x = left; x < right; x++) iceColumns[x >> 6] |= 1UL << (x & 63);
        for (int x = 0; x < firstColumn; x++)
        {
            iceColumns[x >> 6] |= 1UL << (x & 63);
            int right = width - 1 - x;
            iceColumns[right >> 6] |= 1UL << (right & 63);
        }
        // 按发布顺序解析稀疏锚点。未试画的足迹不能覆盖已经提交的真实材料。
        Action<int, int> resolve = (x, y) => { SelectEventColumn(x); Cell(x, y); };
        foreach (PassLayer prior in Region.PublishedLayers)
        {
            if (prior._version >= _version) break;
            prior.VisitAnchors?.Invoke(resolve);
        }
        // 排水计划只登记可能的落点。此处结构已解析，在既有改格遍历中补回真正的湿格。
        PassLayer drain = Region.RequireLayer(ChunkGenerator.RegionalRemoveWaterFromSandVersion);
        Action<int, int> wet = drain.MarkUnderworldLiquid;
        Action<int, int> mark = (x, y) => unresolved[x * words + (y >> 6)] |= 1UL << (y & 63);
        List<PassLayer>? pending = drain.LiquidQueue.PendingWetSites;
        // 浮岛可能完全悬在未读取的空气块内。先解析稀疏起点，未提交的裁片由VisitCandidates标记。
        FloatingIslandsPass.IslandField islands = Region._islands!;
        foreach (StructureOrigin island in islands.ResolveOrigins(this))
            mark(checked((int)island.OriginX), island.OriginY);
        foreach (KeyValuePair<ChunkCoord, (int Index, TileSnapshot Tile)[]> page in Region._desert!.Changes)
            Record(page, false);
        foreach (PassLayer prior in Region.PublishedLayers)
        {
            if (prior._version >= _version) break;
            // 浮岛起点到这里才全部确定。已提交页与待投影裁片必须向同一湿列索引交接实际水源。
            bool addWet = prior == islands || pending?.Contains(prior) == true;
            if (addWet && !prior.PendingLiquidBounds.IsEmpty)
                throw new InvalidOperationException($"Unresolved liquid site {prior._version}.");
            prior.VisitCandidates(mark, addWet ? wet : null);
            foreach (KeyValuePair<ChunkCoord, (int Index, TileSnapshot Tile)[]> page in prior.Changes)
                Record(page, addWet);
            if (prior._evil != null)
                foreach (KeyValuePair<ChunkCoord, (int Index, TileSnapshot Tile)[]> page in prior._evil.SurfaceChanges)
                    Record(page, false);
        }
        drain.LiquidQueue.PendingWetSites = null;
        drain.LiquidQueue.IceColumns = iceColumns;
        for (int x = firstColumn; x < width - firstColumn; x++)
        {
            // 未决位从上往下消费。同一页内只借一次列，空列不移动事件带。
            ReadOnlySpan<TileSnapshot> page = default;
            int start = 0;
            int offset = x * words;
            for (int word = 0; word < words; word++)
            {
                ulong bits = unresolved[offset + word];
                if (bits == 0) continue;
                ulong solid = active[offset + word], unusual = special[offset + word];
                for (; bits != 0; bits &= bits - 1)
                {
                    int y = word * 64 + BitOperations.TrailingZeroCount(bits);
                    if (y < firstColumn || y >= height - firstColumn) continue;
                    if (y >= start + page.Length)
                    {
                        if (page.IsEmpty) SelectEventColumn(x);
                        page = ReadStoneColumn(x, y, height - y);
                        start = y;
                    }
                    ref readonly TileSnapshot tile = ref page[y - start];
                    if (tile.TileType is TileID.SnowBlock or TileID.IceBlock) iceColumns[x >> 6] |= 1UL << (x & 63);
                    ulong bit = bits & (0UL - bits);
                    solid = tile.HasTile ? solid | bit : solid & ~bit;
                    unusual = IsSpecial(tile) ? unusual | bit : unusual & ~bit;
                }
                active[offset + word] = solid;
                special[offset + word] = unusual;
            }
        }
        // 未决位已全部消费，原地复用作输出，避免再分配一幅全宽位图。
        Array.Clear(unresolved);
        return (active, special, unresolved);

        void Record(KeyValuePair<ChunkCoord, (int Index, TileSnapshot Tile)[]> page, bool addWet)
        {
            int left = checked((int)Geometry.GetChunkStartX(page.Key)), top = Geometry.GetChunkStartY(page.Key);
            int stride = Geometry.Height;
            foreach (ref readonly (int Index, TileSnapshot Tile) edit in page.Value.AsSpan())
            {
                int dx = edit.Index / stride;
                int x = left + dx, y = top + edit.Index - dx * stride;
                int word = x * words + (y >> 6);
                ulong bit = 1UL << (y & 63);
                ref readonly TileSnapshot tile = ref edit.Tile;
                // MakeWateryIceThing检查底层类型，未激活的雪和冰也能作为托层。
                if (tile.TileType is TileID.SnowBlock or TileID.IceBlock) iceColumns[x >> 6] |= 1UL << (x & 63);
                unresolved[word] &= ~bit;
                if (tile.HasTile) active[word] |= bit;
                else active[word] &= ~bit;
                if (IsSpecial(tile)) special[word] |= bit;
                else special[word] &= ~bit;
                if (addWet && tile.LiquidAmount != 0) drain.MarkUnderworldLiquid(x, y);
            }
        }
        static bool IsSpecial(in TileSnapshot tile) => tile.HalfBlock || tile.Slope != 0 || tile.TileType == 136 ||
            tile.HasTile && (tile.Inactive || tile.TileType == 137 || !SolidGenerationMaterial(tile.TileType));
    }
}
