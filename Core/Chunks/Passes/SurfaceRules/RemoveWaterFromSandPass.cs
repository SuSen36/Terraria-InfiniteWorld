using System;
using System.Collections.Generic;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

public sealed class RemoveWaterFromSandPass : ChunkGenPass
{
    public RemoveWaterFromSandPass()
        : base("Remove Water From Sand", 22.0898f,
            category: PassCategory.LiquidAndPhysics,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.NoRandom)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalRemoveWaterFromSandVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        {
            ApplyLayer(ctx, static input =>
            {
                input.LiquidQueue.SandDrainColumns = new();
                input.LiquidQueue.WetColumns = new ulong[input.Region.Settings.Width][];
                input.LiquidQueue.NextWetVersion = input._version;
                input.IndexUnderworldLiquidSources();
                // 排水不会改变地面。只把湿段登记为写入者；干段只在上方未发现实块时才借读。
                Dictionary<ChunkCoord, List<DrainColumn>> pages = new();
                Dictionary<ChunkCoord, bool> sky = new();
                int first = LiquidSettlement.SandDrainTop, last = input.Region.WorldLayers.Surface - 3;
                int height = input.Geometry.Height;
                // 未试画结构只补排水带可能相交的列，绝不把整片包围盒并入后续灌水的来源。
                bool[]? possible = null;
                if (input.LiquidQueue.PendingWetSites is { } pending)
                {
                    possible = new bool[input.Region.Settings.Width];
                    foreach (PassLayer source in pending)
                    {
                        int left = Math.Max(0, source.PendingLiquidBounds.Left);
                        int right = Math.Min(possible.Length, source.PendingLiquidBounds.Right);
                        for (int x = left; x < right; x++)
                        {
                            if (!possible[x] && input.LiquidQueue.WetColumns[x] == null) input.LiquidQueue.SandDrainColumns.Add(x);
                            possible[x] = true;
                        }
                    }
                }
                foreach (int x in input.LiquidQueue.SandDrainColumns)
                {
                    ulong[]? rows = input.LiquidQueue.WetColumns[x];
                    DrainColumn? column = null;
                    for (int word = first / 64; word <= last / 64; word++)
                    {
                        ulong bits = possible?[x] == true ? ulong.MaxValue : rows?[word] ?? 0;
                        if (word == first / 64) bits &= ulong.MaxValue << (first & 63);
                        if (word == last / 64) bits &= ulong.MaxValue >> (63 - (last & 63));
                        if (bits == 0) continue;
                        column ??= new DrainColumn(x, first / height, (last + 1) / height);
                        column.MarkWet(word, (bits, height));
                    }
                    if (column == null || input.OceanDepths(x, first)) continue;
                    for (int y = first / height; y <= (last + 1) / height; y++)
                    {
                        ChunkCoord owner = input.Geometry.GetChunkCoord(x, y * height);
                        if (y == 0)
                        {
                            if (!sky.TryGetValue(owner, out bool clear)) sky.Add(owner, clear = input.IsOpenSky(owner));
                            if (clear)
                            {
                                column.ClearSky = true;
                                continue;
                            }
                        }
                        if (!column.Wet(y)) continue;
                        if (!pages.TryGetValue(owner, out List<DrainColumn>? page)) pages.Add(owner, page = new());
                        page.Add(column);
                    }
                }
                input.LiquidQueue.SandDrainColumns = null;
                foreach (ChunkCoord owner in pages.Keys)
                {
                    int start = sky.GetValueOrDefault(new ChunkCoord(owner.X, 0)) ? 1 : first / height;
                    for (int row = start; row <= (last + 1) / height; row++)
                        if (row != owner.Y) input.DeclareNeighbor(owner, new ChunkCoord(owner.X, row));
                }
                input.BindSource(new HashSet<ChunkCoord>(pages.Keys), (context, owner) =>
                {
                    foreach (DrainColumn column in pages[owner]) column.Apply((PassLayer)context, owner);
                });
            });
        }
    }

    // -1 表示本段全空，0 表示遇到不排水的实块，正值为可排水的底面。
    private static int FindFloor(PassLayer input, (int X, int Start, int End) range)
    {
        int floor = -1;
        int y = input.SkipOpenSky(range.X, range.Start);
        while (y < range.End)
        {
            ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(range.X, y, range.End - y);
            int offset = 0;
            while (offset < column.Length && !column[offset].HasTile) offset++;
            y += offset;
            if (offset == column.Length) continue;
            floor = column[offset].TileType is TileID.Sand or TileID.SandstoneBrick or TileID.Sandstone
                or TileID.HardenedSand or TileID.DesertFossil or TileID.FossilOre ? y : 0;
            break;
        }
        return floor;
    }

    private sealed class DrainColumn(int x, int first, int last)
    {
        private readonly (bool Wet, int? Floor)[] _rows = new (bool, int?)[last - first + 1];

        internal bool ClearSky { get; set; }
        internal bool Wet(int page) => _rows[page - first].Wet;

        internal void MarkWet(int word, (ulong Bits, int Height) source)
        {
            int start = word * 64;
            ulong bits = source.Bits;
            while (bits != 0)
            {
                int row = (start + BitOperations.TrailingZeroCount(bits)) / source.Height;
                _rows[row - first].Wet = true;
                int end = (row + 1) * source.Height - start;
                bits = end >= 64 ? 0 : bits & (ulong.MaxValue << end);
            }
        }

        internal void Apply(PassLayer input, ChunkCoord owner)
        {
            int height = input.Geometry.Height;
            int top = LiquidSettlement.SandDrainTop, bottom = input.Region.WorldLayers.Surface - 1;
            int start = input.Geometry.GetChunkStartY(owner);
            int floor = -1;
            for (int i = ClearSky ? 1 : 0; i < _rows.Length && floor == -1; i++)
            {
                int y = (first + i) * height;
                _rows[i].Floor ??= FindFloor(input, (x, Math.Max(top, y), Math.Min(bottom, y + height)));
                floor = _rows[i].Floor.GetValueOrDefault();
            }
            for (int y = Math.Min(floor, start + height) - 1; y >= Math.Max(top, start); y--)
                if (input.Cell(x, y).LiquidAmount != 0) input.Cell(x, y, true).LiquidAmount = 0;
        }
    }
}
