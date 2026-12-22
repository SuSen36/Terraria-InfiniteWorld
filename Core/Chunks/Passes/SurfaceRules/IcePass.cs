using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;

public sealed class IcePass : ChunkGenPass
{
    private const int SideMargin = 10;
    private const int MinRow = 10;
    private const int ScanBottomSlack = 100;
    private const int DescentBottomSlack = 50;

    public IcePass()
        : base("Ice", 163.0777f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalIceVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            int surface = input.Region.WorldLayers.Surface;
            int scanRight = settings.Width - SideMargin;
            int scanBottom = settings.Height - ScanBottomSlack;
            int descentBottom = settings.Height - DescentBottomSlack;
            ulong[][] wetColumns = LiquidSettlement.CurrentWetColumns(input);
            LiquidSettlement.State sources = input.Region.RequireLayer(ChunkGenerator.RegionalRemoveWaterFromSandVersion).LiquidQueue;
            ulong[] iceColumns = sources.IceColumns ?? throw new InvalidOperationException("Missing ice floor candidates.");
            const int border = RegionalTerrain.FrameDepthLimit + 4;
            List<PassLayer.Site> sites = new(sources.IceRuns.Count);
            foreach ((int first, int last) in sources.IceRuns)
            {
                Rectangle area = Rectangle.FromLTRB(first - border, 0, last + border, settings.Height);
                ChunkRandomState domain = new(settings.Seed, checked(input.RegionOriginX + first));
                sites.Add(new(area, domain.HashRange(input._version, 0, 0, int.MaxValue), () => Freeze(first, last)));
            }
            input.BindSites(sites);
            sources.IceRuns.Clear();
            sources.WetColumns = null;
            sources.IceColumns = null;

            void Freeze(int first, int last)
            {
                // 只筛选下探起点。横向铺冰仍可越出雪带和起始块，按母本顺序遇阻才停。
                for (int page = first >> 6; page <= (last - 1) >> 6; page++)
                for (ulong bits = iceColumns[page]; bits != 0; bits &= bits - 1)
                {
                    int x = (page << 6) + BitOperations.TrailingZeroCount(bits);
                    if (x < first || x >= last || x < SideMargin || x >= scanRight || wetColumns[x] is not ulong[] words) continue;
                    int nextCandidate = surface;
                    while (nextCandidate < scanBottom)
                    {
                        int word = nextCandidate >> 6;
                        ulong candidates = words[word] & (ulong.MaxValue << (nextCandidate & 63));
                        if (candidates == 0)
                        {
                            nextCandidate = (word + 1) << 6;
                            continue;
                        }
                        int y = (word << 6) + BitOperations.TrailingZeroCount(candidates);
                        if (y >= scanBottom) break;
                        nextCandidate = y + 1;
                        ref readonly TileSnapshot start = ref input.Cell(x, y);
                        if (start.HasTile || start.LiquidAmount == 0 || start.LiquidType == LiquidID.Lava && !settings.Remix) continue;

                        int floor = y + 1;
                        bool icyFloor = false;
                        while (floor <= descentBottom)
                        {
                            ReadOnlySpan<TileSnapshot> column = input.ReadStoneColumn(x, floor, descentBottom - floor + 1);
                            int offset = 0;
                            while (offset < column.Length && !column[offset].HasTile && column[offset].LiquidAmount != 0) offset++;
                            floor += offset;
                            if (offset == column.Length) continue;
                            icyFloor = column[offset].TileType is TileID.SnowBlock or TileID.IceBlock;
                            break;
                        }

                        // 母本按列、行升序。没有写入时，同一液柱内的后续入口仍会读到相同的底和水面。
                        nextCandidate = floor;
                        if (!icyFloor) continue;

                        // 从入口到托层前一格已经确认全是液体，回溯只需读取入口以上的图格。
                        int above = y - 1;
                        bool openSurface = false;
                        while (above >= MinRow)
                        {
                            ref readonly TileSnapshot current = ref input.Cell(x, above);
                            if (current.LiquidAmount == 0)
                            {
                                openSurface = !current.HasTile;
                                break;
                            }
                            above--;
                        }
                        int row = above + 1;
                        if (!openSurface || input.Cell(x, row).HasTile) continue;

                        for (int direction = -1; direction <= 1; direction += 2)
                        {
                            int col = direction < 0 ? x : x + 1;
                            while (col + direction >= 0 && col + direction < settings.Width)
                            {
                                ref readonly TileSnapshot wet = ref input.Cell(col, row);
                                if (wet.HasTile || wet.LiquidAmount == 0) break;
                                ref readonly TileSnapshot air = ref input.Cell(col, above);
                                if (air.LiquidAmount != 0 || air.HasTile || input.Cell(col + direction, row).HalfBlock) break;

                                ref TileSnapshot ice = ref input.Cell(col, row, true);
                                ice.HalfBlock = false;
                                ice.FrameX = ice.FrameY = 0;
                                ice.HasTile = true;
                                ice.TileType = TileID.BreakableIce;
                                input.FrameJungleNeighbors(col, row);
                                nextCandidate = y + 1;
                                col += direction;
                            }
                        }
                    }
                }
            }
        });
    }
}
