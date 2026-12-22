using System;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

/// <summary>将区域地表带内首个实块为丛林草的列灌湿。</summary>
public sealed class WetJunglePass : ChunkGenPass
{
    internal const int WetDepth = 2;

    public WetJunglePass()
        : base("Wet Jungle", 0.5f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.NoRandom)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalWetJungleVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        {
            ApplyLayer(ctx, static input =>
            {
                int top = input.Region.SurfaceLow, bottom = input.Region.WorldLayers.Surface - 1;
                Dictionary<ChunkCoord, List<(int X, int Y)>> hits = new();
                LateDecorationCandidates candidates = input.Region._decorationCandidates!;
                for (int x = 0; x < input.Region.Settings.Width && top < bottom; x++)
                {
                    int? floor = candidates.FirstJungleGrass(x, (top, bottom));
                    if (floor == -1) continue;
                    int start = floor.HasValue ? floor.Value - WetDepth : top - WetDepth;
                    int end = floor ?? bottom - 1;
                    for (int y = start; y < end; y += input.Geometry.Height - input.Geometry.GetLocalY(y))
                    {
                        ChunkCoord key = input.Geometry.GetChunkCoord(x, y);
                        if (!hits.TryGetValue(key, out List<(int X, int Y)>? page)) hits.Add(key, page = new());
                        page.Add((x, floor ?? 0));
                    }
                }
                // 已知地面的列只写本页。未建立地表索引时，仅读取首实块可能所在的同列页。
                foreach ((ChunkCoord owner, List<(int X, int Y)> page) in hits)
                {
                    if (!page.Exists(static site => site.Y == 0)) continue;
                    for (int row = top; row < bottom; row += input.Geometry.Height - input.Geometry.GetLocalY(row))
                    {
                        int sourceY = row / input.Geometry.Height;
                        if (sourceY != owner.Y) input.DeclareNeighbor(owner, new ChunkCoord(owner.X, sourceY));
                    }
                }
                input.VisitFootprint = (owner, visit) =>
                {
                    int start = input.Geometry.GetChunkStartY(owner);
                    foreach ((int x, int floor) in hits[owner])
                    {
                        int low = Math.Max(start, (floor == 0 ? top : floor) - WetDepth);
                        int end = Math.Min(start + input.Geometry.Height, floor == 0 ? bottom - 1 : floor);
                        for (int y = low; y < end; y++) visit(x, y);
                    }
                };
                input.BindSource(new HashSet<ChunkCoord>(hits.Keys), (context, owner) =>
                {
                    int start = context.Geometry.GetChunkStartY(owner);
                    foreach ((int x, int floor) in hits[owner])
                        WetColumn((PassLayer)context, (x, floor, start, start + context.Geometry.Height));
                });
            });
        }
    }

    private static void WetColumn(PassLayer input, (int X, int Floor, int Start, int End) site)
    {
        int floor = site.Floor;
        int bottom = input.Region.WorldLayers.Surface - 1;
        int y = input.Region.SurfaceLow;
        while (floor == 0 && y < bottom)
        {
            ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(site.X, y, bottom - y);
            int offset = 0;
            while (offset < column.Length && !column[offset].HasTile) offset++;
            y += offset;
            if (offset == column.Length) continue;
            floor = column[offset].TileType == TileID.JungleGrass ? y : -1;
        }
        for (int row = Math.Min(floor, site.End) - 1; row >= Math.Max(site.Start, floor - WetDepth); row--)
        {
            if (input.Cell(site.X, row).LiquidAmount != byte.MaxValue)
                input.Cell(site.X, row, true).LiquidAmount = byte.MaxValue;
        }
    }
}
