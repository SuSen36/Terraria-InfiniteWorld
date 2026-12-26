using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class StonePlacement
{
    // 两种石群系共享禁材和选址规则，只有花岗岩额外要求中心为空。
    internal static void BindStoneSites(this PassLayer layer, Func<PassLayer, (Point Center, int Seed), Rectangle> place)
    {
        const int retryRadius = 36;
        const int reach = 104 + retryRadius;
        TerrainRegionSettings settings = layer._settings;
        bool marble = layer._version == ChunkGenerator.RegionalMarbleVersion;
        double scale = marble ? (double)settings.Width * settings.Height / 5040000.0 : settings.Width / 4200.0;
        int minimum = marble ? settings.MarbleMin : settings.GraniteMin;
        int maximum = marble ? settings.MarbleMax : settings.GraniteMax;
        double count = ((minimum < 0 ? (int)(4 * scale) : minimum) + (maximum < 0 ? (int)(8 * scale) : maximum)) * 0.5;
        int spacing = count > 0 ? Math.Max(1, (int)Math.Round(settings.Width / count)) : 1;
        // 同一列的各行共享选址。锚点按全球带序解析，避免先访问的洞穴才有裁片进入地形轮廓。
        Dictionary<long, List<(Point Center, int Seed)>> columns = new();
        Dictionary<int, Rectangle> bounds = new();
        List<(Point Center, int Seed)> Column(ChunkCoord owner)
        {
            if (!columns.TryGetValue(owner.X, out List<(Point Center, int Seed)>? entries))
            {
                entries = new();
                columns.Add(owner.X, entries);
                if (count > 0)
                    foreach ((int x, long band, int seed) in layer.IntersectingBands(owner, (spacing, Math.Min(spacing, 2 * reach), reach)))
                    {
                        (double surface, double rock) = layer.Region.Profile.SampleContinuousLayers(checked(layer.RegionOriginX + x));
                        int start = settings.Remix ? (int)surface + 100 : (int)rock + 20;
                        int end = settings.Remix ? (int)rock : settings.Height - 220;
                        if (end <= start) continue;
                        ChunkRandomState key = new(settings.Seed, band);
                        entries.Add((new Point(x, key.HashRange(layer._version, 2, start, end)), seed));
                    }
            }
            return entries;
        }
        layer.VisitAnchors = visit =>
        {
            for (int left = 0; count > 0 && left < settings.Width; left += layer.Geometry.Width)
            foreach ((Point anchor, _) in Column(layer.Geometry.GetChunkCoord(left, 0)))
                if (anchor.X >= left && anchor.X < left + layer.Geometry.Width && !layer.HasProjection(anchor.X))
                    visit(anchor.X, anchor.Y);
        };
        layer.HasCandidates = owner =>
        {
            int top = layer.Geometry.GetChunkStartY(owner);
            // 结构占地可能大于实际改格。即使没有图格裁片，保护矩形也必须按块登记。
            bool pending = false;
            foreach ((Point anchor, _) in Column(owner))
            {
                if (anchor.Y + reach < top || anchor.Y - reach >= top + layer.Geometry.Height) continue;
                if (layer.NeedsProjection(anchor.X, owner)) pending = true;
                else if (bounds.TryGetValue(anchor.X, out Rectangle footprint))
                {
                    Rectangle chunk = new(checked((int)layer.Geometry.GetChunkStartX(owner)), layer.Geometry.GetChunkStartY(owner),
                        layer.Geometry.Width, layer.Geometry.Height);
                    pending = chunk.IntersectsWith(footprint);
                }
                if (pending) break;
            }
            return pending;
        };
        layer.NeedsDraw = owner =>
        {
            bool pending = false;
            int top = layer.Geometry.GetChunkStartY(owner);
            foreach ((Point anchor, _) in columns[owner.X])
                pending |= anchor.Y + reach >= top && anchor.Y - reach < top + layer.Geometry.Height && !layer.HasProjection(anchor.X);
            return pending;
        };
        layer.BindSource(null, (_, owner) =>
        {
            int top = layer.Geometry.GetChunkStartY(owner);
            foreach ((Point anchor, int seed) in columns[owner.X])
            {
                if (anchor.Y + reach < top || anchor.Y - reach >= top + layer.Geometry.Height) continue;
                layer.ProjectCandidate(anchor.X, () =>
                {
                    ChunkRandomState key = new(seed, checked(layer.RegionOriginX + anchor.X));
                    for (int attempt = 0; attempt < 32; attempt++)
                    {
                        Point center = anchor;
                        if (attempt != 0) center.Offset(key.HashRange(attempt, 0, -retryRadius, retryRadius + 1),
                            key.HashRange(attempt, 1, -retryRadius, retryRadius + 1));
                        if (center.X < 104 || center.X >= settings.Width - 104 || center.Y < 104 || center.Y >= settings.Height - 104) continue;
                        (double surface, double rock) = layer.Region.Profile.SampleContinuousLayers(checked(layer.RegionOriginX + center.X));
                        if (center.Y < (settings.Remix ? (int)surface + 100 : (int)rock + 20) ||
                            center.Y >= (settings.Remix ? (int)rock : settings.Height - 220)) continue;
                        if (!marble && layer.Cell(center.X, center.Y).HasTile || !CanPlaceStone(layer, center)) continue;
                        int shapeSeed = key.HashRange(attempt, 2, 0, int.MaxValue);
                        layer.FrameSeed = shapeSeed;
                        Rectangle placed = place(layer, (center, shapeSeed));
                        bounds.Add(anchor.X, placed);
                        layer.PlacedStructures.Add((marble ? StructureType.MarbleCave : StructureType.GraniteCave, center.X, center.Y, placed));
                        break;
                    }
                });
                if (!bounds.TryGetValue(anchor.X, out Rectangle footprint)) continue;
                Rectangle chunk = new(checked((int)layer.Geometry.GetChunkStartX(owner)), layer.Geometry.GetChunkStartY(owner),
                    layer.Geometry.Width, layer.Geometry.Height);
                if (chunk.IntersectsWith(footprint)) layer.Structures.Add(Rectangle.Intersect(chunk, footprint));
            }
        });
    }

    private static bool CanPlaceStone(PassLayer layer, Point center)
    {
        int endX = Math.Min(layer._settings.Width - 1, center.X + 50);
        int startX = Math.Max(0, center.X - 50);
        int startY = Math.Max(0, center.Y - 50);
        int endY = Math.Min(layer._settings.Height - 1, center.Y + 50);
        bool allowed = true;
        for (int col = startX; allowed && col <= endX; col++)
        {
            for (int row = startY; allowed && row <= endY; )
            {
                ReadOnlySpan<TileSnapshot> run = layer.ReadStoneColumn(col, row, endY - row + 1);
                foreach (ref readonly TileSnapshot tile in run)
                {
                    if (tile.HasTile && tile.TileType is 368 or 367 or 147 or 161 or 162 or 70 or 72 or 396 or 397 ||
                        tile.WallType is 187 or 216)
                    {
                        allowed = false;
                        break;
                    }
                }
                row += run.Length;
            }
        }
        return allowed;
    }

    internal static void ResetStone(ref TileSnapshot tile, ushort type)
    {
        ushort previous = tile.TileType;
        tile = new TileSnapshot { HasTile = true, WallType = tile.WallType,
            TileType = previous is 7 or 166 or 6 or 167 or 9 or 168 or 8 or 169 or 22 or 204 or 37 or 58 or 107 or 221 or 108 or 222 or 111 or 223 or 211 ? previous : type };
    }

    // owner内同一列的格子连续。只加载当前段，选址提前失败时不触碰下一owner。
    internal static bool StoneSolidOrSloped(in TileSnapshot tile) =>
        tile.HasTile && !tile.Inactive && tile.TileType is not (165 or 187 or 484 or 485);

    internal static bool StoneSolidOrSloped(this PassLayer inputLayer, int x, int y) => StoneSolidOrSloped(in inputLayer.Cell(x, y));

    internal static bool StoneSolid(in TileSnapshot tile) => StoneSolidOrSloped(in tile) && !tile.HalfBlock && tile.Slope == 0;

    internal static bool StoneSolid(this PassLayer inputLayer, int x, int y) => StoneSolid(in inputLayer.Cell(x, y));

    internal static void SmoothStone(this PassLayer inputLayer, int x, int y)
    {
        Smooth(x+1,y); Smooth(x-1,y); Smooth(x,y+1); Smooth(x,y-1); Smooth(x,y);
        void Smooth(int col, int row)
        {
            ref TileSnapshot tile = ref inputLayer.Cell(col,row);
            if (StoneSolidOrSloped(in tile) && tile.TileType is not (190 or 30))
            {
                ref TileSnapshot upper = ref inputLayer.Cell(col,row-1);
                bool above = upper.HasTile && !upper.Inactive;
                int mask = (above ? 8 : 0) | (inputLayer.StoneSolidOrSloped(col,row+1) ? 4 : 0) | (inputLayer.StoneSolidOrSloped(col-1,row) ? 2 : 0) | (inputLayer.StoneSolidOrSloped(col+1,row) ? 1 : 0);
                if (mask is not (10 or 9) || StoneSolidOrSloped(in upper))
                {
                    byte slope = mask switch { 10 => 3, 9 => 4, 6 => 1, 5 => 2, _ => 0 };
                    if (tile.Slope != slope || tile.HalfBlock != (mask == 4))
                    {
                        tile = ref inputLayer.Cell(col,row,true);
                        tile.Slope = slope;
                        tile.HalfBlock = mask == 4;
                    }
                }
            }
        }
    }

    internal static void PlaceStoneTight(this PassLayer inputLayer, int x, int y, Random? random = null)
    {
        random ??= inputLayer._random;
        if (inputLayer.Cell(x,y).LiquidType != LiquidID.Shimmer)
        {
            inputLayer.PlaceStoneDecoration(x,y,random.Next(2) == 0,random.Next(3));
            if (inputLayer.Cell(x,y).TileType == 165) inputLayer.CheckStoneDecoration(x,y, random);
        }
    }

    internal static void CheckStoneDecoration(this PassLayer inputLayer, int x, int y, Random? random = null)
    {
        random ??= inputLayer._random;
        TileSnapshot part = inputLayer.Cell(x,y);
        bool single = part.FrameY is 72 or 90;
        bool ceiling = part.FrameY is 72 or 18 or 0;
        int top = part.FrameY is 18 or 54 ? y-1 : y;
        int height = single ? 1 : 2;
        int support = ceiling ? top-1 : top+height;
        int style = inputLayer.Cell(x,support).TileType switch { 1 => 1, 147 or 161 => 0, 396 or 397 => 7,
            368 => 8, 367 => 9, 200 => 12, 164 => 10, 163 => 11, 117 or 402 or 403 => 4,
            25 or 398 or 400 => 5, 203 or 399 or 401 => 6, _ => -1 };
        bool valid = inputLayer.StoneSolid(x,support) && style >= 0 && inputLayer.Cell(x,top).FrameX / 54 is not (2 or 3);
        if (!single) valid &= inputLayer.Cell(x,top).TileType == inputLayer.Cell(x,top+1).TileType && inputLayer.Cell(x,top).FrameX == inputLayer.Cell(x,top+1).FrameX;
        if (valid && inputLayer.Cell(x,top).FrameX / 54 != style)
        {
            short frame = (short)(style * 54 + random.Next(3) * 18);
            for (int row=top; row<top+height; row++) inputLayer.Cell(x,row,true).FrameX = frame;
        }
        else if (!valid)
        {
            for (int row = top; row < top+height; row++)
            {
                ref TileSnapshot tile = ref inputLayer.Cell(x,row);
                if (!tile.HasTile || tile.TileType != inputLayer.Cell(x,y).TileType) continue;
                tile = ref inputLayer.Cell(x,row,true);
                tile.HasTile = tile.HalfBlock = tile.Inactive = tile.InvisibleBlock = tile.FullbrightBlock = false;
                tile.FrameX = tile.FrameY = -1;
                tile.TileType = tile.TileFrameNumber = tile.TileColor = 0;
                for (int col=x-1; col<=x+1; col++)
                    for (int j=row-1; j<=row+1; j++) inputLayer.Frame(col,j,col==x && j==row);
            }
        }
    }
    internal static void PlaceStoneDecoration(this PassLayer inputLayer, int x, int y, bool small, int variation)
    {
        bool ceiling = inputLayer.StoneSolid(x,y-1) && !inputLayer.Cell(x,y).HasTile && !inputLayer.Cell(x,y+1).HasTile;
        bool floor = !ceiling && inputLayer.StoneSolid(x,y+1) && !inputLayer.Cell(x,y).HasTile && !inputLayer.Cell(x,y-1).HasTile;
        if (ceiling || floor)
        {
            ushort support = inputLayer.Cell(x,ceiling ? y-1 : y+1).TileType;
            int style = support switch { 147 or 161 or 163 or 164 or 200 when ceiling => 0, 1 => 54, 225 => 162,
                396 or 397 => 378, 368 => 432, 367 => 486, _ => -1 };
            if (style >= 0)
            {
                inputLayer.WriteStoneDecoration(new(x, y), (style + variation * 18, ceiling, small || support == 225));
            }
        }
    }

    internal static void WriteStoneDecoration(this PassLayer layer, Point anchor, (int FrameX, bool Ceiling, bool Small) shape)
    {
        int top = shape.Ceiling || shape.Small ? anchor.Y : anchor.Y - 1;
        int frame = shape.Small ? (shape.Ceiling ? 72 : 90) : (shape.Ceiling ? 0 : 36);
        for (int part = 0; part < (shape.Small ? 1 : 2); part++)
        {
            ref TileSnapshot tile = ref layer.Cell(anchor.X, top + part, true);
            // 空格可保留旧坡面，非实心装饰不能继承读档时会被丢弃的形状。
            tile.HalfBlock = false;
            tile.Slope = 0;
            tile.HasTile = true;
            tile.TileType = 165;
            tile.FrameX = (short)shape.FrameX;
            tile.FrameY = (short)(frame + part * 18);
        }
    }
}
