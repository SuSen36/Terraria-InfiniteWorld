using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal enum FinalMask { Water, Seaweed, Ice, Evil, Active, Shimmer, Sapling, Cleanup, ShimmerTree, Typed, GemGround, Wall, Special, Convertible, AnyLiquid, Dirt, Cloud }

internal sealed class FinalPassIndex
{
    // 空格可能保留 TileType，只有部分候选要求 HasTile。表外类型仍参与 Typed 和 Active。
    private const int LastTileType = 665;
    private const int LastWallType = 244;
    private static readonly uint[] TileMasks = new uint[(LastTileType + 1) * 2];
    private static readonly uint[] WallMasks = new uint[LastWallType + 1];
    private const uint AnyWall = (1U << (int)FinalMask.Wall) | (1U << (int)FinalMask.Convertible);
    private readonly int _stride;
    private readonly ulong[][] _bits;
    // 112～114层登记后仍要试画未访问的带，不能在发布时释放候选位图。
    private readonly uint _enabledLayers;
    private readonly uint[] _wordLayers;
    internal readonly ulong[]?[]? WireRows;

    static FinalPassIndex()
    {
        for (int key = 0; key < TileMasks.Length; key++)
        {
            int type = key >> 1;
            bool active = (key & 1) != 0;
            uint mask = 0;
            if (type != 0) mask |= 1U << (int)FinalMask.Typed;
            if (active) mask |= 1U << (int)FinalMask.Active;
            if (active && type == 0) mask |= 1U << (int)FinalMask.Dirt;
            if (active && type is (189 or 196 or 460)) mask |= 1U << (int)FinalMask.Cloud;
            if (type is 53 or 549) mask |= 1U << (int)FinalMask.Seaweed;
            if (type is 147 or 161) mask |= 1U << (int)FinalMask.Ice;
            if (type is 25 or 203) mask |= 1U << (int)FinalMask.Evil;
            if (type == 590) mask |= 1U << (int)FinalMask.Sapling;
            if (active && type is (1 or 25 or 117 or 203 or 182 or 180 or 179 or 381 or 183 or 181 or 534 or 536 or 539 or 625 or 627))
                mask |= 1U << (int)FinalMask.GemGround;
            if (type is 5 or 10 or 11 or 26 or 28 or 72 or 137 or 165 or 187 or 323 or 485 or 596 or 616 or 634 or >= 583 and <= 589 ||
                active && type is (53 or 112 or 234 or 224 or 123 or 138 or 484 or 664 or 665 or 314 or 332))
                mask |= 1U << (int)FinalMask.Cleanup;
            if (type is 20 or 109 or 147 or 477 or 492 or 633 or 661 or 662 or 2 or 5 or 12 or 19 or 23 or 25 or 41 or 43 or 44 or 52 or 53 or 57 or 58 or 59 or 60 or 62 or 70 or 71 or 105 or 137 or 138 or 151 or 187 or 189 or 190 or 191 or 192 or 196 or 199 or 202 or 203 or 226 or 323 or 375 or 382 or 396 or 397 or 460 or 467 or 481 or 482 or 483 or 518 or 519 or 528 or 571 or 578 or 596 or 616 or 637 or 7 or 166 or 6 or 167 or 40 or 123 or 56 or 230 or 229 or 659 or 82 or 83 or 84)
                mask |= 1U << (int)FinalMask.Special;
            if (type is 1 or 2 or 23 or 25 or 199 or 203 or 109 or 117 or 60 or 661 or 662 or 477 or 492 or 161 or 163 or 164 or 200 or 53 or 112 or 116 or 234 or 397 or 398 or 399 or 402 or 396 or 400 or 401 or 403 or 32 or 352 or 69 or 655 or 179 or 180 or 181 or 182 or 183 or 381 or 534 or 536 or 539 or 625 or 627)
                mask |= 1U << (int)FinalMask.Convertible;
            TileMasks[key] = mask;
        }
        for (int wall = 1; wall < WallMasks.Length; wall++)
        {
            WallMasks[wall] = AnyWall;
            if (wall is 7 or 8 or 9 or >= 94 and <= 99 or 34 or 73 or 74 or 80 or 82 or 86 or 87 or 178 or 180 or 187 or 216 or 244)
                WallMasks[wall] |= 1U << (int)FinalMask.Special;
        }
    }

    internal FinalPassIndex(TerrainRegionSettings settings, int target)
    {
        _stride = (settings.Height + 63) / 64;
        _bits = new ulong[(int)FinalMask.Cloud + 1][];
        _enabledLayers = (1U << (int)FinalMask.Water) | (1U << (int)FinalMask.Seaweed);
        if (target >= ChunkGenerator.RegionalStalacVersion)
            _enabledLayers |= (1U << (int)FinalMask.Active) | StalacLayers;
        if (target >= ChunkGenerator.RegionalRemoveBrokenTrapsVersion && (!settings.NoTraps || settings.Anniversary || settings.NotTheBees))
        {
            WireRows = new ulong[settings.Width][];
        }
        if (target >= ChunkGenerator.RegionalFinalCleanupVersion)
        {
            _enabledLayers |= (1U << (int)FinalMask.Cleanup) | (1U << (int)FinalMask.ShimmerTree) | (1U << (int)FinalMask.Wall);
            if (settings.NoTraps || settings.Anniversary || settings.Drunk || settings.NotTheBees || settings.Good || settings.Remix)
                _enabledLayers |= 1U << (int)FinalMask.Special;
            if (settings.Remix) _enabledLayers |= (1U << (int)FinalMask.Convertible) | (1U << (int)FinalMask.Dirt);
            if (settings.NotTheBees || settings.Remix) _enabledLayers |= 1U << (int)FinalMask.AnyLiquid;
            if (settings.NotTheBees || settings.Good || settings.Anniversary) _enabledLayers |= 1U << (int)FinalMask.Cloud;
        }
        int words = checked(settings.Width * _stride);
        _wordLayers = new uint[words];
        for (int layer = 0; layer < _bits.Length; layer++)
            _bits[layer] = (_enabledLayers & (1U << layer)) != 0 ? new ulong[words] : Array.Empty<ulong>();
    }

    private const uint StalacLayers = (1U << (int)FinalMask.Ice) | (1U << (int)FinalMask.Evil) |
        (1U << (int)FinalMask.Shimmer) | (1U << (int)FinalMask.Sapling) | (1U << (int)FinalMask.Typed) | (1U << (int)FinalMask.GemGround);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal uint Match(in TileSnapshot tile)
    {
        int type = tile.TileType, wall = tile.WallType;
        uint matches = type <= LastTileType ? TileMasks[(type << 1) | (tile.HasTile ? 1 : 0)]
            : (1U << (int)FinalMask.Typed) | (tile.HasTile ? 1U << (int)FinalMask.Active : 0);
        matches |= wall <= LastWallType ? WallMasks[wall] : AnyWall;
        if (tile.LiquidAmount != 0)
        {
            matches |= (1U << (int)FinalMask.Water) | (1U << (int)FinalMask.AnyLiquid);
            if (tile.LiquidAmount < 255 || wall is 187 or 216) matches |= 1U << (int)FinalMask.Cleanup;
        }
        // 干格也可能保留液体类型，地牢墙上的熔岩和微光必须按类型判定。
        if (tile.LiquidType == LiquidID.Shimmer)
        {
            matches |= (1U << (int)FinalMask.Shimmer) | (1U << (int)FinalMask.AnyLiquid);
            if (type == 5 && tile.HasTile && tile.LiquidAmount != 0) matches |= 1U << (int)FinalMask.ShimmerTree;
        }
        else if (tile.LiquidType is (ushort)LiquidID.Honey or (ushort)LiquidID.Lava)
            matches |= 1U << (int)FinalMask.AnyLiquid;
        if ((tile.LiquidType == LiquidID.Lava || type == 56 && tile.HasTile) && wall is (7 or 8 or 9 or >= 94 and <= 99))
            matches |= 1U << (int)FinalMask.Cleanup;
        return matches & _enabledLayers;
    }

    // 仅供首次读入 owner 使用。相邻 owner 可共享一个 64 位字，但不会共享同一格。
    internal void AddRun((int X, int Y) start, (int End, uint Layers) run)
    {
        int word = start.X * _stride + (start.Y >> 6);
        ulong bits = (ulong.MaxValue << (start.Y & 63)) & (ulong.MaxValue >> ((-run.End) & 63));
        ref uint wordLayers = ref _wordLayers[word];
        if ((wordLayers & run.Layers) != run.Layers) wordLayers |= run.Layers;
        for (uint layers = run.Layers; layers != 0; layers &= layers - 1)
        {
            int layer = BitOperations.TrailingZeroCount(layers);
            _bits[layer][word] |= bits;
        }
    }

    // 只有少量列有红线。首次登记与改格都在原扫描中完成，清理时只访问命中的列。
    internal void ObserveWire((int X, int Y) site, bool wire)
    {
        (int x, int y) = site;
        ulong bit = 1UL << (y & 63);
        if (wire)
        {
            (WireRows![x] ??= new ulong[_stride])[y >> 6] |= bit;
        }
        else if (WireRows![x] is { } column) column[y >> 6] &= ~bit;
    }

    internal void Observe(int x, int y, in TileSnapshot tile)
    {
        if (WireRows != null) ObserveWire((x, y), tile.WireRed);
        uint matches = Match(in tile);
        int word = x * _stride + (y >> 6);
        ulong bit = 1UL << (y & 63);
        ref uint wordLayers = ref _wordLayers[word];
        for (uint layers = (wordLayers & _enabledLayers) | matches; layers != 0; layers &= layers - 1)
        {
            int layer = BitOperations.TrailingZeroCount(layers);
            uint flag = 1U << layer;
            ref ulong entry = ref _bits[layer][word];
            if (((entry & bit) != 0) == ((matches & flag) != 0)) continue;
            entry ^= bit;
            if (entry == 0) wordLayers &= ~flag;
            else if (entry == bit) wordLayers |= flag;
        }
    }

    internal ReadOnlySpan<ulong> Column(FinalMask layer, int x) => _bits[(int)layer].AsSpan(x * _stride, _stride);

    internal bool TracksActive => _bits[(int)FinalMask.Active].Length != 0;

    internal bool Has(FinalMask layer, int x, int y) => (_bits[(int)layer][x * _stride + y / 64] & (1UL << (y & 63))) != 0;

    internal IEnumerable<int> Rows(FinalMask layer, int x, int top, int end, bool reverse = false)
    {
        ulong[] column = _bits[(int)layer];
        int offset = x * _stride;
        for (int step = 0; top < end && step <= (end - 1) / 64 - top / 64; step++)
        {
            int word = reverse ? (end - 1) / 64 - step : top / 64 + step;
            ulong remaining = ulong.MaxValue;
            ulong bits = column[offset + word];
            if (layer == FinalMask.Wall) bits &= ~((bits >> 1) | (word + 1 < _stride ? column[offset + word + 1] << 63 : 0));
            while (bits != 0)
            {
                int index = reverse ? 63 - BitOperations.LeadingZeroCount(bits) : BitOperations.TrailingZeroCount(bits);
                remaining &= reverse ? (1UL << index) - 1 : ulong.MaxValue << index << 1;
                int y = word * 64 + index;
                if (y >= top && y < end) yield return y;
                bits = column[offset + word];
                if (layer == FinalMask.Wall) bits &= ~((bits >> 1) | (word + 1 < _stride ? column[offset + word + 1] << 63 : 0));
                bits &= remaining;
            }
        }
    }
}
