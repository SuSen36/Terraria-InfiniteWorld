namespace TerrariaInfiniteWorld.Core.World;

/// <summary>在整数网格上定位采样点，只将格内偏移转成浮点数。</summary>
internal sealed class CoordinateNoise(int seed)
{
	public double Sample(long x, int period)
	{
		long cell = ChunkGeometry.FloorDiv(x, period);
		double fraction = ChunkGeometry.FloorMod(x, period) / (double)period;
		double blend = fraction * fraction * (3d - 2d * fraction);
		double left = 0d;
		double right = 0d;
		for (int side = 0; side < 2; side++)
		{
			ulong bits = unchecked((ulong)(cell + side) + (ulong)(uint)seed * 0x9E3779B97F4A7C15UL);
			bits = unchecked((bits ^ (bits >> 30)) * 0xBF58476D1CE4E5B9UL);
			bits = unchecked((bits ^ (bits >> 27)) * 0x94D049BB133111EBUL);
			double value = ((bits ^ (bits >> 31)) >> 11) * (1d / 9007199254740992d);
			if (side == 0)
				left = value;
			else
				right = value;
		}
		return left + (right - left) * blend;
	}
}
