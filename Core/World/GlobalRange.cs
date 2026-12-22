using System;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>全局 X 轴上的闭区间 [LeftInclusive, RightInclusive]。</summary>
public readonly struct GlobalRange
{
	public GlobalRange(long leftInclusive, long rightInclusive)
	{
		if (rightInclusive < leftInclusive)
		{
			throw new ArgumentOutOfRangeException(nameof(rightInclusive));
		}

		LeftInclusive = leftInclusive;
		RightInclusive = rightInclusive;
	}

	public long LeftInclusive { get; }

	public long RightInclusive { get; }

	public long Width => RightInclusive - LeftInclusive + 1L;

	public bool Contains(long globalX)
	{
		return globalX >= LeftInclusive && globalX <= RightInclusive;
	}
}
