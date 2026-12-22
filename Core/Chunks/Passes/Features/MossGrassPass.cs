using System;
using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class MossGrassPass : ChunkGenPass
{
    private const int Margin = 5;
    private const ushort MossPlant = 184;

    public MossGrassPass()
        : base("Moss Grass", 0.5f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalMossGrassVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            LatePassIndex.GrowthSnapshot index = input.Region.LateIndex.FreezeGrowth(1 << LatePassIndex.MossGroup);
            Dictionary<ChunkCoord, List<(int X, ulong[]?[] Groups)>> columns = new();
            input.HasCandidates = owner => GetColumns(owner).Count != 0;
            List<(int X, ulong[]?[] Groups)> GetColumns(ChunkCoord owner)
            {
                if (columns.TryGetValue(owner, out List<(int X, ulong[]?[] Groups)>? cached)) return cached;
                int left = checked((int)input.Geometry.GetChunkStartX(owner)), top = input.Geometry.GetChunkStartY(owner);
                int last = Math.Min(settings.Width - 1, left + input.Geometry.Width + 1);
                int end = Math.Min(settings.Height - Margin, top + input.Geometry.Height + 1);
                List<(int X, ulong[]?[] Groups)> entries = new();
                if (last >= Math.Max(1, left - 1) && end > top - 1)
                foreach ((int x, ulong[]?[] groups) in index.GrowthColumns((Math.Max(1, left - 1), last),
                    (top - 1, end, 1 << LatePassIndex.MossGroup))) entries.Add((x, groups));
                columns.Add(owner, entries);
                return entries;
            }
            input.BindSource(null, (_, owner) =>
            {
                List<(int X, ulong[]?[] Groups)> entries = GetColumns(owner);
                int left = checked((int)input.Geometry.GetChunkStartX(owner)), top = input.Geometry.GetChunkStartY(owner);
                int end = Math.Min(settings.Height - Margin, top + input.Geometry.Height + 1);
                foreach ((int x, ulong[]?[] groups) in entries)
                foreach (int y in LatePassIndex.Rows(groups[LatePassIndex.MossGroup]))
                {
                    if (y >= end) break;
                    if (y < Math.Max(Margin, top - 1)) continue;
                    ref readonly TileSnapshot source = ref input.Cell(x, y);
                    if (!source.HasTile || !settings.DecorationRules.Moss[source.TileType]) continue;
                    if (!input.Cell(x - 1, y).HasTile) input.PlaceLateGrowth((x - 1, y), MossPlant, 0);
                    if (!input.Cell(x + 1, y).HasTile) input.PlaceLateGrowth((x + 1, y), MossPlant, 0);
                    if (!input.Cell(x, y - 1).HasTile) input.PlaceLateGrowth((x, y - 1), MossPlant, 0);
                    if (!input.Cell(x, y + 1).HasTile) input.PlaceLateGrowth((x, y + 1), MossPlant, 0);
                }
                columns.Remove(owner);
            });
        });
    }
}
