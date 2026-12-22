using System;
using System.Collections.Generic;
using System.Drawing;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 按红线列和行的顺序遍历，保留不完整线路、机关刷帧与后续排液。
/// </summary>
public sealed class RemoveBrokenTrapsPass : ChunkGenPass
{
    private const int WireReach = 128;
    private const int WireLimit = 4096;
    public RemoveBrokenTrapsPass()
        : base("Remove Broken Traps", 0.3f,
            category: PassCategory.CleanupAndFraming,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalRemoveBrokenTrapsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            FinalPassIndex index = layer.Region.LateIndex.Final!;
            layer.PrepareCoastalFraming();
            // 一条连通线只能由最左侧起点所在带清理。越界或探测不完整时，原样保留整条线。
            layer.BindColumns((WireReach + RegionalTerrain.FrameDepthLimit + 2, 0, layer._settings.Height), band =>
            {
                int left = Math.Max(6, band.Left), right = Math.Min(layer._settings.Width - 6, band.Left + layer.Geometry.Width);
                CleanupWires(layer, (index, Rectangle.FromLTRB(left, 6, right, layer._settings.Height - 6)));
            });
            if (index.WireRows == null) layer.HasCandidates = static _ => false;
        });
    }

    private static void CleanupWires(PassLayer layer, (FinalPassIndex Index, Rectangle Bounds) source)
    {
        (FinalPassIndex index, Rectangle bounds) = source;
        HashSet<Point> visited = new();
        Queue<Point> pending = new();
        HashSet<Point> connected = new();
        List<Point> wireOrder = new();
        for (int x = bounds.Left; x < bounds.Right; x++)
        {
            if (index.WireRows![x] == null) continue;
            foreach (int y in LatePassIndex.Rows(index.WireRows![x]))
            {
                if (y < bounds.Top || y >= bounds.Bottom) continue;
                Point start = new(x, y);
                if (visited.Contains(start) || !layer.Cell(x, y).WireRed) continue;
                connected.Clear();
                wireOrder.Clear();
                pending.Clear();
                pending.Enqueue(start);
                bool mechanism = false, trigger = false, incomplete = false;
                while (pending.TryDequeue(out Point p))
                {
                    if ((Math.Abs(p.X - start.X) > WireReach || Math.Abs(p.Y - start.Y) > WireReach || connected.Count >= WireLimit ||
                        !layer.InsideDecorationRegion(p.X, p.Y, 6)))
                    {
                        incomplete = true;
                        break;
                    }
                    // 越界必须先判为不完整。未登记的邻块仍须读取真实前态，不能视为断线。
                    if ((index.WireRows![p.X]?[p.Y >> 6] & (1UL << (p.Y & 63)) ?? 0) == 0 &&
                        layer.Region._latePassIndex?.Owners.Contains(layer.Geometry.GetChunkCoord(p.X, p.Y)) == true) continue;
                    ref readonly TileSnapshot tile = ref layer.Cell(p.X, p.Y);
                    if (!tile.WireRed || !connected.Add(p)) continue;
                    if (p.X < bounds.Left)
                    {
                        incomplete = true;
                        break;
                    }
                    visited.Add(p);
                    wireOrder.Add(p);
                    mechanism |= IsMechanism(tile);
                    trigger |= IsTrigger(tile);
                    if (mechanism && trigger) break;
                    Enqueue(p.X - 1, p.Y);
                    Enqueue(p.X + 1, p.Y);
                    Enqueue(p.X, p.Y - 1);
                    Enqueue(p.X, p.Y + 1);
                }
                if (mechanism && trigger || incomplete) continue;
                foreach (Point p in wireOrder)
                {
                    ref TileSnapshot tile = ref layer.Cell(p.X, p.Y, true);
                    tile.WireRed = false;
                    if (IsMechanism(tile))
                    {
                        if (tile.Actuator) tile.Actuator = false;
                        else if (tile.TileType != 105) layer.KillDecorationTile(p.X, p.Y);
                    }
                    else if (IsTrigger(tile))
                    {
                        if (tile.TileType == 314) tile.FrameX = 1;
                        else if (tile.TileType == 411)
                        {
                            int left = p.X - tile.FrameX / 18 % 2, top = p.Y - tile.FrameY / 18 % 2;
                            layer.KillDecorationTile(p.X, p.Y);
                            for (int col = left; col < left + 2; col++)
                            for (int row = top; row < top + 2; row++)
                                if (layer.Cell(col, row).HasTile && layer.Cell(col, row).TileType == 411) layer.KillDecorationTile(col, row);
                        }
                        else layer.KillDecorationTile(p.X, p.Y);
                    }
                }
            }
        }
        void Enqueue(int x, int y)
        {
            Point p = new(x, y);
            if (!connected.Contains(p)) pending.Enqueue(p);
        }
        static bool IsMechanism(TileSnapshot tile) => tile.Actuator || tile.HasTile && tile.TileType is
            (137 or 443 or 105 or 349 or 141 or 142 or 143 or 42 or 34 or 130 or 131 or 506 or 546 or 557 or 593 or 594);
        static bool IsTrigger(TileSnapshot tile) => tile.HasTile && (tile.TileType is 135 or 136 or 132 or 144 or 411 or 441 or 468 ||
                                                                     tile.TileType == 467 && tile.FrameX / 36 == 4 || tile.TileType == 314 && tile.FrameX is 20 or 21);

    }

    internal static (int Left, int Top, ushort Type)? FindBrokenBoulder(PassLayer layer, Point position)
    {
        TileSnapshot tile = layer.Cell(position.X, position.Y);
        int offset = tile.FrameX / 18;
        int style = offset > 1 ? 36 : 0;
        int left = position.X - offset + style / 18;
        int top = position.Y - tile.FrameY % 36 / 18;
        (int Left, int Top, ushort Type)? broken = null;
        if (!layer._breakingCoastalObject && tile.HasTile && layer.InsideDecorationRegion(left, top - 1) && layer.InsideDecorationRegion(left + 1, top + 2))
        {
            bool intact = true;
            for (int col = left; col < left + 2; col++)
            for (int row = top; row < top + 2; row++)
            {
                TileSnapshot part = layer.Cell(col, row);
                intact &= part.HasTile && part.TileType == tile.TileType && part.FrameX == (col - left) * 18 + style && part.FrameY == (row - top) * 18 + tile.FrameY / 36 * 36;
            }
            if (!intact || !layer.CoastalSupport(left, top + 2) && !layer.CoastalSupport(left + 1, top + 2) &&
                !ProtectsBoulder(layer.Cell(left, top - 1).TileType) && !ProtectsBoulder(layer.Cell(left + 1, top - 1).TileType))
                broken = (left, top, tile.TileType);
        }
        return broken;

        bool ProtectsBoulder(ushort type) => layer._settings.DecorationRules.BasicChest[type] || type is 88 or 441 or 468 or 470 or 475;
    }
}
