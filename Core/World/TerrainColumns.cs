using System;
using System.Threading;

namespace TerrariaInfiniteWorld.Core.World;

// 地表与岩层由同一次采样产生。独立发布整列页，读者不会看到只写了一半的高度。
internal sealed class TerrainColumns
{
    private const int PageWidth = ChunkGeometry.DefaultWidth;
    private sealed record Page(double[] Ground, double[] Stone);
    private readonly RegionalTerrain _region;
    private readonly Page?[] _pages;
    private readonly bool _stone;
    private readonly double[] _reference;
    public int Length => _region.Settings.Width;

    private TerrainColumns(RegionalTerrain region, Page?[] pages, bool stone, double[] reference)
    {
        _region = region;
        _pages = pages;
        _stone = stone;
        _reference = reference;
    }

    internal static (TerrainColumns Ground, TerrainColumns Stone) Create(RegionalTerrain region, (double[] Ground, double[] Stone) reference)
    {
        Page?[] pages = reference.Ground.Length == 0 ? new Page?[(region.Settings.Width + PageWidth - 1) / PageWidth] : [];
        return (new TerrainColumns(region, pages, false, reference.Ground), new TerrainColumns(region, pages, true, reference.Stone));
    }

    public double this[int x]
    {
        get
        {
            if ((uint)x >= Length) throw new ArgumentOutOfRangeException(nameof(x));
            double value;
            if (_reference.Length != 0) value = _reference[x];
            else
            {
                int index = x / PageWidth;
                Page? page = Volatile.Read(ref _pages[index]);
                if (page == null) page = SamplePage(index);
                value = (_stone ? page.Stone : page.Ground)[x % PageWidth];
            }
            return value;
        }
    }

    private Page SamplePage(int index)
    {
        int left = index * PageWidth;
        int count = Math.Min(PageWidth, Length - left);
        long start = unchecked(_region.RegionIndex * Length + left);
        Page page = new(new double[count], new double[count]);
        for (int x = 0; x < count; x++)
            (page.Ground[x], page.Stone[x]) = _region.Profile.SampleContinuousLayers(unchecked(start + x));
        return Interlocked.CompareExchange(ref _pages[index], page, null) ?? page;
    }
}
