using System;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class WeedsPass : ChunkGenPass
{
    private const int PumpkinMargin = 40;
    private const int PumpkinSalt = 0x504B;
    private const int WeedsSalt = 0x5744;
    private const int PumpkinTop = 50;

    // LatePassIndex 的地表组还包含树叶，命中后仍须检查当前材质。
    private const int SurfaceGroup = 0;
    private const int CorruptGroup = 3;
    private const int CrimsonGroup = 4;
    private const int AshGroup = 5;

    public WeedsPass()
        : base("Weeds", 0.5f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalWeedsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            const int mask = (1 << SurfaceGroup) | (1 << CorruptGroup) | (1 << CrimsonGroup) | (1 << AshGroup);
            LatePassIndex.GrowthSnapshot growth = input.Region.LateIndex.FreezeGrowth(mask);
            input.BindColumns((PumpkinMargin + RegionalTerrain.FrameDepthLimit, 0, settings.Height), band =>
            {
                int left = Math.Max(0, band.Left), right = Math.Min(settings.Width, band.Left + input.Geometry.Width);
                if (settings.Halloween)
                {
                    for (int x = Math.Max(1, left); x < Math.Min(settings.Width - 1, right); x++)
                    {
                        ChunkRandomState domain = new(settings.Seed, input.PlantGlobalX(x));
                        int end = ((int)input.Region.Surface[x] + 1);
                        for (int y = PumpkinTop; y < end; y++)
                        {
                            if (input.Cell(x, y) is not { HasTile: true, TileType: TileID.Grass }) continue;
                            if ((domain.HashRange(y, PumpkinSalt, 0, 15)) != 0) continue;
                            Random random = new Random(domain.HashRange(y, PumpkinSalt + 1, 0, int.MaxValue));
                            PlacePumpkin(input, (x, y - 1), random);
                            int growth = random.Next(5);
                            for (int step = 0; step < growth; step++) GrowPumpkin(input, x, y - 1, TileID.Pumpkins);
                        }
                    }
                }

                // 南瓜及刷帧的补充位图只覆盖当前来源带，不能用整个区域的槽号寻址邻页。
                int height = input.Geometry.Height;
                int words = (settings.Height + 63) >> 6;
                int[] observed = new int[input._rows];
                ulong[] touched = new ulong[input.Geometry.Width * words];
                for (int x = left; x < right; x++)
                {
                    (int columnSlot, int columnCell) = input._columnIndex[x];
                    int localX = columnCell / height;
                    if (localX == 0 && x != left)
                    {
                        Array.Clear(observed);
                        Array.Clear(touched);
                    }
                    ChunkRandomState weedDomain = new(settings.Seed, input.PlantGlobalX(x));
                    ulong[]?[]? groups = growth.Columns[x];
                    for (int start = 1; start < settings.Height;)
                    {
                        (int rowSlot, int rowCell) = input._rowIndex[start];
                        int slot = input.BufferSlot(columnSlot + rowSlot);
                        int top = start - rowCell;
                        int end = Math.Min(settings.Height, top + height);
                        int y = start;
                        while (y < end)
                        {
                            // 南瓜及递归刷帧可能改动尚未访问的列，命中后必须重读实时值。
                            JungleBlock? block = input._blocks[slot];
                            while (block != null && observed[rowSlot] < block.Modified.Count)
                            {
                                int changed = block.Modified[observed[rowSlot]++];
                                int row = top + changed % height;
                                touched[changed / height * words + (row >> 6)] |= 1UL << (row & 63);
                            }
                            int word = y >> 6;
                            ulong bits = touched[localX * words + word];
                            if (groups != null)
                            {
                                bits |= (groups[SurfaceGroup]?[word] ?? 0) | (groups[CorruptGroup]?[word] ?? 0) |
                                    (groups[CrimsonGroup]?[word] ?? 0) | (groups[AshGroup]?[word] ?? 0);
                            }
                            bits &= ulong.MaxValue << (y & 63);
                            if (bits == 0)
                            {
                                y = (word + 1) << 6;
                                continue;
                            }
                            int groundY = (word << 6) + BitOperations.TrailingZeroCount(bits);
                            if (groundY >= end) break;
                            y = groundY + 1;
                            ref readonly TileSnapshot ground = ref input.Cell(x, groundY);
                            if (!ground.HasTile || ground.Inactive) continue;
                            ushort plant = ground.TileType switch { 2 => 3, 23 => 24, 199 => 201, 633 => 637, _ => 0 };
                            int above = groundY - 1;
                            if (plant == 0 || input.Cell(x, above).HasTile) continue;
                            Random? random = new Random(weedDomain.HashRange(above, WeedsSalt, 0, int.MaxValue));
                            input.PlaceGroundPlant((x, above), plant, random);
                            if (plant != 3) continue;
                            ref TileSnapshot target = ref input.Cell(x, above, true);
                            target.TileColor = ground.TileColor;
                            target.FullbrightBlock = ground.FullbrightBlock;
                            target.InvisibleBlock = ground.InvisibleBlock;
                        }
                        start = end;
                    }
                }
            });
        });
    }

    internal static void ObserveOwner(PassLayer input, (ChunkCoord Key, JungleBlock Block) owner)
    {
        LatePassIndex late = input.Region.LateIndex;
        ChunkGeometry geometry = input.Geometry;
        long left = geometry.GetChunkStartX(new ChunkCoord(checked(input._firstChunk + owner.Key.X), owner.Key.Y));
        int localLeft = checked((int)geometry.GetChunkStartX(owner.Key));
        int top = geometry.GetChunkStartY(owner.Key);
        int end = top + geometry.Height;
        int index = 0;
        TileSnapshot[] tiles = owner.Block.Tiles;
        for (int dx = 0; dx < geometry.Width; dx++)
        {
            long globalX = checked(left + dx);
            if (late.Final is not { } final)
            {
                for (int y = top; y < end; y++) input.ObserveLatePass(late, globalX, y, in tiles[index++], initial: true);
                continue;
            }
            // 首次物化的列与后续改格共用分类规则。每个连续段只更新一次位图，不跨字或跨 owner。
            int x = localLeft + dx;
            int start = top;
            uint previous = 0;
            for (int y = top; y < end; y++)
            {
                ref readonly TileSnapshot tile = ref tiles[index++];
                input.ObserveLatePass(late, globalX, y, in tile, initial: true);
                if (tile.WireRed && final.WireRows != null) final.ObserveWire((x, y), true);
                uint matches = final.Match(in tile);
                if (matches == previous && (y & 63) != 0) continue;
                if (previous != 0) final.AddRun((x, start), (y, previous));
                previous = matches;
                start = y;
            }
            if (previous != 0) final.AddRun((x, start), (end, previous));
        }
    }

    private static void PlacePumpkin(PassLayer input, (int X, int Y) anchor, Random random)
    {
        (int x, int superY) = anchor;
        ushort num = 254;
        int num2 = random.Next(6) * 36;
        int margin = 1;
        if (x < margin || x > input._settings.Width - margin || superY < 5 || superY > input._settings.Height - 5)
        {
            return;
        }
        bool flag = true;
        for (int i = x - 1; i < x + 1; i++)
        {
            for (int j = superY - 1; j < superY + 1; j++)
            {
                if (input.Cell(i, j).HasTile && input.Cell(i, j).TileType != 3 && input.Cell(i, j).TileType != 73 && input.Cell(i, j).TileType != 113 && input.Cell(i, j).TileType != 110 && (input.Cell(i, j).TileType != 185 || input.Cell(i, j).FrameY != 0))
                {
                    flag = false;
                }
                if (input.Cell(i, j).LiquidAmount > 0)
                {
                    flag = false;
                }
            }
            if (!input.DecorationSolid(i, superY + 1) || !input._settings.DecorationRules.SupportsPumpkin(num, input.Cell(i, superY + 1).TileType) || input._settings.DecorationRules.GolfGrass[input.Cell(i, superY + 1).TileType])
            {
                flag = false;
            }
        }
        if (flag)
        {
            input.Cell(x - 1, superY - 1, true).HasTile = true;
            input.Cell(x - 1, superY - 1, true).FrameY = (short)num2;
            input.Cell(x - 1, superY - 1, true).FrameX = 0;
            input.Cell(x - 1, superY - 1, true).TileType = num;
            input.Cell(x, superY - 1, true).HasTile = true;
            input.Cell(x, superY - 1, true).FrameY = (short)num2;
            input.Cell(x, superY - 1, true).FrameX = 18;
            input.Cell(x, superY - 1, true).TileType = num;
            input.Cell(x - 1, superY, true).HasTile = true;
            input.Cell(x - 1, superY, true).FrameY = (short)(num2 + 18);
            input.Cell(x - 1, superY, true).FrameX = 0;
            input.Cell(x - 1, superY, true).TileType = num;
            input.Cell(x, superY, true).HasTile = true;
            input.Cell(x, superY, true).FrameY = (short)(num2 + 18);
            input.Cell(x, superY, true).FrameX = 18;
            input.Cell(x, superY, true).TileType = num;
        }
    }

    private static void GrowPumpkin(PassLayer input, int i, int j, int type)
    {
        bool flag = false;
        int num = j;
        ref TileSnapshot tile = ref input.Cell(i, j, true);
        int num2;
        for (num2 = tile.FrameY / 18; num2 > 1; num2 -= 2)
        {
        }
        num -= num2;
        tile = ref input.Cell(i, j, true);
        int num3 = tile.FrameX / 18;
        int num4 = 0;
        while (num3 > 1)
        {
            num3 -= 2;
            num4++;
        }
        num3 = i - num3;
        int num5 = num4 * 36;
        if (num4 >= 4)
        {
            return;
        }
        for (int k = num3; k < num3 + 2; k++)
        {
            for (int l = num; l < num + 2; l++)
            {
                tile = ref input.Cell(k, l, true);
                if (tile.HasTile)
                {
                    tile = ref input.Cell(k, l, true);
                    if (tile.TileType == type)
                    {
                        tile = ref input.Cell(k, l, true);
                        if (tile.FrameX == (k - num3) * 18 + num5)
                        {
                            continue;
                        }
                    }
                }
                flag = true;
            }
            if (input.DecorationSolid(k, num + 2))
            {
                tile = ref input.Cell(k, num + 2, true);
                if (input._settings.DecorationRules.SupportsPumpkin(type, tile.TileType))
                {
                    continue;
                }
            }
            flag = true;
        }
        if (!flag)
        {
            for (int m = num3; m < num3 + 2; m++)
            {
                for (int n = num; n < num + 2; n++)
                {
                    tile = ref input.Cell(m, n, true);
                    if (tile.TileType == type)
                    {
                        tile = ref input.Cell(m, n, true);
                        if (tile.HasTile)
                        {
                            tile = ref input.Cell(m, n, true);
                            tile.FrameX += 36;
                        }
                    }
                }
            }
        }
    }

}
