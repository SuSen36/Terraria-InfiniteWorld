using System;
using System.Buffers;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

public sealed class GranitePass : BiomePass
{
    public GranitePass()
        : base("Granite", BiomeType.Granite, 1.0f,
            category: PassCategory.TerrainShape,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {

    }

    internal override int InputVersion => ChunkGenerator.RegionalGraniteVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer => layer.BindStoneSites(PlaceGranite))?.ProjectStructures(ctx);
    }

    private struct Magma(bool solid)
    {
        internal double Pressure;
        internal double Resistance = solid ? 4 : 1;
        internal bool Active;
        internal bool Surrounded;
        internal bool Solid = solid;
    }

    private const int MagmaWidth = 200;
    private const int MagmaCells = MagmaWidth * MagmaWidth;
    private const int IceRadius = 50;

    private static readonly double Diagonal = 1.0 / Math.Sqrt(2.0);

    private static Rectangle PlaceGranite(PassLayer layer, (Point Center, int Seed) site)
    {
        Point center = site.Center;
        int originX = center.X - MagmaWidth / 2, originY = center.Y - MagmaWidth / 2;
        using IMemoryOwner<Magma> buffer = MemoryPool<Magma>.Shared.Rent(2 * MagmaCells);
        Span<Magma> source = buffer.Memory.Span[..MagmaCells];
        Span<Magma> target = buffer.Memory.Span.Slice(MagmaCells, MagmaCells);
        Span<(int First, int Last)> activeRows = stackalloc (int, int)[MagmaWidth];
        bool lava = center.Y > layer._region._holeLavaLine - 30;
        for (int x = 0; x < MagmaWidth; x++)
        {
            activeRows[x] = (MagmaWidth, -1);
            bool checkIce = lava && x >= MagmaWidth / 2 - IceRadius && x < MagmaWidth / 2 + IceRadius;
            for (int y = 0; y < MagmaWidth;)
            {
                ReadOnlySpan<TileSnapshot> run = layer.ReadStoneColumn(originX + x, originY + y, MagmaWidth - y);
                foreach (ref readonly TileSnapshot tile in run)
                {
                    if (checkIce && y >= MagmaWidth / 2 - IceRadius && y < MagmaWidth / 2 + IceRadius &&
                        tile.HasTile && tile.TileType is 147 or 161 or 162 or 163 or 200)
                    {
                        lava = false;
                        checkIce = false;
                    }
                    source[x * MagmaWidth + y++] = new Magma(StonePlacement.StoneSolid(in tile));
                }
            }
        }
        source.CopyTo(target);
        int left = MagmaWidth / 2, right = left, top = left, bottom = left;
        // 两缓冲的活动范围取并集。扩散只激活目标缓冲，当前列开始后新扩出的行本轮无需访问。
        activeRows[left] = (top, bottom);
        for (int iteration = 0; iteration < 300; iteration++)
        {
            for (int x = left; x <= right; x++)
            {
                int first = Math.Max(top, activeRows[x].First);
                int last = Math.Min(bottom, activeRows[x].Last);
                if (first > last) continue;
                int index = x * MagmaWidth + first;
                // 源压力整轮不变。沿列移动时保留前两行，遇到未激活格也必须推进窗口。
                double w = source[index - MagmaWidth - 1].Pressure, sw = source[index - MagmaWidth].Pressure;
                double middle = source[index - 1].Pressure, s = source[index].Pressure;
                double e = source[index + MagmaWidth - 1].Pressure, se = source[index + MagmaWidth].Pressure;
                for (int y = first; y <= last; y++, index++)
                {
                    double nw = w, n = middle, ne = e;
                    w = sw;
                    middle = s;
                    e = se;
                    sw = source[index - MagmaWidth + 1].Pressure;
                    s = source[index + 1].Pressure;
                    se = source[index + MagmaWidth + 1].Pressure;
                    ref Magma current = ref source[index];
                    if (!current.Active) continue;
                    // 两个缓冲区各自只会增加活动格。仅当本缓冲八邻全活跃后，才可永久跳过扩散检查。
                    if (!current.Surrounded && middle > 0.01)
                    {
                        current.Surrounded = true;
                        for (int i = -1; i <= 1; i++)
                            for (int j = -1; j <= 1; j++)
                            {
                                if (i == 0 && j == 0) continue;
                                int adjacent = index + i * MagmaWidth + j;
                                ref readonly Magma near = ref source[adjacent];
                                if (near.Active) continue;
                                current.Surrounded = false;
                                if (i < 0) left = Math.Clamp(x+i, 1, left);
                                else right = Math.Clamp(x+i, right, MagmaWidth-2);
                                if (j < 0) top = Math.Clamp(y+j, 1, top);
                                else bottom = Math.Clamp(y+j, bottom, MagmaWidth-2);
                                ref (int First, int Last) rows = ref activeRows[x + i];
                                rows.First = Math.Min(rows.First, y + j);
                                rows.Last = Math.Max(rows.Last, y + j);
                                target[adjacent] = near;
                                target[adjacent].Active = true;
                            }
                    }
                    // 保持母本按列累加的顺序。只有压力超过阻力时才会用到流速。
                    double pressure = (nw + w + sw + n + s + ne + e + se) / 8.0;
                    double resistance = current.Resistance;
                    if (pressure > resistance)
                    {
                        double nwDiagonal = nw * Diagonal, swDiagonal = sw * Diagonal;
                        double neDiagonal = ne * Diagonal, seDiagonal = se * Diagonal;
                        double vx = -nwDiagonal - w - swDiagonal + neDiagonal + e + seDiagonal;
                        double vy = -nwDiagonal + swDiagonal - n + s - neDiagonal + seDiagonal;
                        double flow = Math.Sqrt(vx * vx + vy * vy) / 8.0;
                        // 三项均非负。阻力耗尽后无需再扣减和截断，但另一缓冲仍须写回零阻力。
                        double next = Math.Max(pressure - flow - middle, 0.0) + flow + middle * 0.875;
                        if (resistance != 0.0)
                        {
                            next = Math.Max(0.0, next - resistance);
                            resistance = Math.Max(0.0, resistance - next * 0.02);
                        }
                        ref Magma updated = ref target[index];
                        updated.Pressure = next;
                        updated.Resistance = resistance;
                        updated.Active = true;
                    }
                }
            }
            if (iteration < 2)
            {
                const int centerIndex = MagmaWidth / 2 * MagmaWidth + MagmaWidth / 2;
                target[centerIndex] = new Magma(source[centerIndex].Solid) { Pressure = 25, Resistance = 0, Active = true };
            }
            Span<Magma> previous = source;
            source = target;
            target = previous;
        }
        ushort wall = layer._settings.Drunk ? (ushort)178 : (ushort)180;
        ushort stone = layer._settings.Drunk ? (ushort)367 : (ushort)368;
        Span<double> waves = stackalloc double[MagmaWidth];
        for (int j = top; j <= bottom; j++) waves[j] = Math.Sin((originY + j) * 0.4) * 0.7 + 1.2;
        for (int i = left; i <= right; i++)
            for (int j = Math.Max(top, activeRows[i].First), end = Math.Min(bottom, activeRows[i].Last); j <= end; j++)
            {
                ref Magma magma = ref source[i * MagmaWidth + j];
                if (!magma.Active) continue;
                int x = originX + i, y = originY + j;

                ref TileSnapshot tile = ref layer.Cell(x,y,true);
                double threshold = 0.35 + (magma.Solid ? 0.0 : 0.5);
                // 波因子恒正，压差非正时衰减为正无穷，只有压力项能过阈值。
                bool replace = magma.Pressure / 15.0 > threshold;
                if (!replace && magma.Pressure > magma.Resistance)
                {
                    double attenuation = 0.2 + 0.5 / Math.Sqrt(magma.Pressure - magma.Resistance);
                    replace = 1.0 - waves[j] * attenuation > threshold;
                }
                if (replace)
                {
                    StonePlacement.ResetStone(ref tile, stone);
                    tile.WallType = wall;
                    magma.Solid = true;
                }
                else if (magma.Resistance < 0.01)
                {
                    tile.Slope = 0;
                    tile.HalfBlock = tile.HasTile = tile.Inactive = false;
                    tile.WallType = wall;
                    magma.Solid = false;
                }
                if (lava && tile.LiquidAmount > 0) tile.LiquidType = (ushort)LiquidID.Lava;
            }
        // 实心标记冻结在写石结束时。拆格与重帧只改图格，不影响后续隔离判定。
        for (int i = left; i <= right; i++)
            for (int j = Math.Max(top, activeRows[i].First), end = Math.Min(bottom, activeRows[i].Last); j <= end; j++)
            {
                int index = i * MagmaWidth + j;
                if (!source[index].Active || !source[index].Solid) continue;
                if (source[index - 1].Solid && source[index + 1].Solid) continue;
                int neighbors = source[index - 1].Solid || source[index + 1].Solid ? 1 : 0;
                for (int col = index - MagmaWidth; col <= index + MagmaWidth && neighbors < 2; col += 2 * MagmaWidth)
                    for (int cell = col - 1; cell <= col + 1 && neighbors < 2; cell++)
                        if (source[cell].Solid) neighbors++;
                if (neighbors >= 2) continue;
                int x = originX + i, y = originY + j;

                ref TileSnapshot tile = ref layer.Cell(x,y,true);
                tile.Slope = 0;
                tile.HalfBlock = tile.HasTile = tile.Inactive = false;
                layer.Frame(x+1,y); layer.Frame(x-1,y); layer.Frame(x,y+1); layer.Frame(x,y-1);
                tile.WallType = wall;
            }
        ulong fast = unchecked((ulong)layer._fileSeed) ^ RegionalTileField.FastSeed(65440);
        for (int i = left; i <= right; i++)
            for (int j = Math.Max(top, activeRows[i].First), end = Math.Min(bottom, activeRows[i].Last); j <= end; j++)
            {
                if (!source[i*MagmaWidth+j].Active) continue;
                int x = i + originX, y = j + originY;

                layer.Frame(x,y,true);
                layer.SquareWallFrame(x,y);
                ulong state = fast ^ RegionalTileField.FastSeed((ulong)(x + 2654435769u + ((long)y << 6)) + ((ulong)y >> 2));
                // FastSeed 保留 48 位，Next(8) 和 Next(2) 分别取最高三位和最高一位。
                state = RegionalTileField.FastSeed(state);
                if ((state >> 45) == 0 && layer.Cell(x,y).HasTile)
                {
                    if (!layer.Cell(x,y+1).HasTile) layer.PlaceStoneDecoration(x,y+1,Next(2) == 0,Next(3));
                    if (!layer.Cell(x,y-1).HasTile) layer.PlaceStoneDecoration(x,y-1,Next(2) == 0,Next(3));
                }
                state = RegionalTileField.FastSeed(state);
                if ((state >> 47) == 0) layer.SmoothStone(x,y);

                int Next(int maximum)
                {
                    int bits, value;
                    do
                    {
                        state = RegionalTileField.FastSeed(state);
                        bits = (int)(state >> 17);
                        value = (maximum & -maximum) == maximum ? (int)((long)maximum * bits >> 31) : bits % maximum;
                    } while (maximum == 3 && unchecked(bits - value + 2) < 0);
                    return value;
                }
            }
        return new Rectangle(originX + left, originY + top, right - left + 1, bottom - top + 1);
    }
}
