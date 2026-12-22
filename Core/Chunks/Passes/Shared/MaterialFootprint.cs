using System;
using System.Collections.Generic;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

// 单一材料的重复命中幂等。只记录每列的命中位，供目标块与洞穴前态共用。
internal sealed class MaterialFootprint : TrajectoryColumns<MaterialFootprint.Deposit>
{
    private const int MaterialSalt = 0x4D4154;
    private readonly ushort _material;
    private readonly Action<Batch> _draw;
    protected override Action<(int Left, int Right)>? OnReady { get; }
    protected override (int Radius, int Id, int Salt) Domain => (Region.Settings.Drunk ? 3 : 1, _material, MaterialSalt);

    internal sealed record Deposit(int Left, ulong[] Words);
    internal readonly record struct Batch(RegionalTerrain Terrain, int Left, int Width, int SurfaceLow,
        int SurfaceHigh, int RockLow, int RockHigh, int Seed, bool Owned, RegionalTileRunner.TrajectoryRandom Random, RegionalTileRunner Runner);

    private readonly ulong[] _bits;
    private readonly int _wordsPerColumn;
    private readonly ChunkGeometry _geometry = new();

    internal MaterialFootprint(RegionalTerrain region, ushort material, Action<Batch> draw,
        Action<(int Left, int Right)>? onReady = null) : base(region)
    {
        _material = material;
        _draw = draw;
        OnReady = onReady;
        _wordsPerColumn = (region.Settings.Height + 63) / 64;
        _bits = new ulong[region.Settings.Width * _wordsPerColumn];
    }

    protected override Deposit GenerateSource(Source source)
    {
        // 最多49步。醉酒的步数倍率不超过1.8，每步额外偏移不超过5，半径不超过13。
        int reach = Region.Settings.Drunk ? 544 : 68;
        int left = source.Offset - reach;
        ulong[] words = new ulong[(SourceWidth + reach * 2) * _wordsPerColumn];
        RegionalTileRunner.TrajectoryRandom random = new(source.Seed);
        RegionalTileRunner runner = new(Region.Settings, random, (x, y, _) =>
            words[(x + reach) * _wordsPerColumn + (y >> 6)] |= 1UL << (y & 63), continuousEdge: true)
            { OwnedColumns = OwnedColumns(source) };
        RegionalTerrain terrain = Region;
        if (_material == TileID.Stone && (uint)source.Offset >= Region.Settings.Width)
        {
            long global = checked((long)((Int128)Region.RegionIndex * Region.Settings.Width + source.Offset));
            terrain = Region.Profile.RegionAt(global);
        }
        _draw(new Batch(terrain, (int)ChunkGeometry.FloorMod(source.Offset, Region.Settings.Width), SourceWidth,
            source.SurfaceLow, source.SurfaceHigh, source.RockLow, source.RockHigh, source.Seed, (uint)source.Offset < Region.Settings.Width, random, runner));
        return new Deposit(left, words);
    }

    protected override void Merge(int owner, Deposit writes)
    {
        int left = Math.Max(owner * SourceWidth, writes.Left);
        int right = Math.Min((owner + 1) * SourceWidth, writes.Left + writes.Words.Length / _wordsPerColumn);
        int end = right * _wordsPerColumn;
        int offset = writes.Left * _wordsPerColumn;
        for (int i = left * _wordsPerColumn; i < end; i++) _bits[i] |= writes.Words[i - offset];
    }

    internal bool HasHitAbove(int x, int end)
    {
        int start = x * _wordsPerColumn;
        int limit = Math.Min(_wordsPerColumn, (end + 63) >> 6);
        bool found = false;
        for (int i = 0; i < limit; i++)
        {
            int count = Math.Min(64, end - i * 64);
            if ((_bits[start + i] & (ulong.MaxValue >> (64 - count))) == 0) continue;
            found = true;
            break;
        }
        return found;
    }

    internal IEnumerable<(int X, int Y)> this[ChunkCoord owner]
    {
        get
        {
            PrepareColumn(checked((int)owner.X));
            int left = checked((int)_geometry.GetChunkStartX(owner));
            int top = _geometry.GetChunkStartY(owner);
            int end = Math.Min(top + _geometry.Height, _wordsPerColumn * 64);
            for (int x = left; x < left + _geometry.Width; x++)
            {
                int start = x * _wordsPerColumn;
                for (int word = top >> 6; word * 64 < end; word++)
                {
                    ulong hits = _bits[start + word];
                    if (word == top >> 6) hits &= ulong.MaxValue << (top & 63);
                    if (word == (end - 1) >> 6) hits &= ulong.MaxValue >> (63 - ((end - 1) & 63));
                    for (; hits != 0; hits &= hits - 1)
                        yield return (x, word * 64 + BitOperations.TrailingZeroCount(hits));
                }
            }
        }
    }

}
