using System;
using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>地形修正器组合算子的静态工厂。</summary>
public static class TerrainModifiers
{
	public enum MappedType { Abs, Square, Cube, HalfNegative, Invert, Squeeze }

	private enum TwoArgType { Add, Mul, Min, Max }

	public static ITerrainModifier Constant(double value) => new ConstantModifier(value);

	public static readonly ITerrainModifier Zero = new ConstantModifier(0.0);

	/// <summary>
	/// 确定性哈希噪声。以 (globalX, y, salt) 为种子，返回 [-amplitude, +amplitude] 范围内的值。
	/// </summary>
	public static ITerrainModifier Noise(int seed, double amplitude, double xScale, double yScale, int salt = 0)
		=> new NoiseModifier(seed, amplitude, xScale, yScale, salt);

	public static ITerrainModifier Add(ITerrainModifier a, ITerrainModifier b) => TwoArg(TwoArgType.Add, a, b);

	public static ITerrainModifier Mul(ITerrainModifier a, ITerrainModifier b) => TwoArg(TwoArgType.Mul, a, b);

	public static ITerrainModifier Min(ITerrainModifier a, ITerrainModifier b) => TwoArg(TwoArgType.Min, a, b);

	public static ITerrainModifier Max(ITerrainModifier a, ITerrainModifier b) => TwoArg(TwoArgType.Max, a, b);

	public static ITerrainModifier Clamp(ITerrainModifier input, double min, double max) => new ClampModifier(input, min, max);

	public static ITerrainModifier Map(ITerrainModifier input, MappedType type) => new MappedModifier(input, type);

	/// <summary>
	/// input 位于 [minInclusive, maxExclusive) 时取 whenInRange，否则取 whenOutOfRange。
	/// </summary>
	public static ITerrainModifier RangeChoice(
		ITerrainModifier input, double minInclusive, double maxExclusive,
		ITerrainModifier whenInRange, ITerrainModifier whenOutOfRange)
		=> new RangeChoiceModifier(input, minInclusive, maxExclusive, whenInRange, whenOutOfRange);

	/// <summary>线性插值。t 应位于 [0, 1]。</summary>
	public static ITerrainModifier Lerp(ITerrainModifier a, ITerrainModifier t, ITerrainModifier b)
		=> Add(Mul(a, Add(Constant(1.0), Mul(t, Constant(-1.0)))), Mul(b, t));

	/// <summary>在 [fromY, toY] 内从 fromValue 线性过渡到 toValue。</summary>
	public static ITerrainModifier YGradient(int fromY, int toY, double fromValue, double toValue)
		=> new YGradientModifier(fromY, toY, fromValue, toValue);

	public static ITerrainModifier Cache2D(ITerrainModifier inner, int columnWidth = 200)
		=> new Cache2DModifier(inner, columnWidth);

	private static ITerrainModifier TwoArg(TwoArgType type, ITerrainModifier a, ITerrainModifier b)
	{
		double minA = a.MinValue, maxA = a.MaxValue;
		double minB = b.MinValue, maxB = b.MaxValue;

		double min = type switch
		{
			TwoArgType.Add => minA + minB,
			TwoArgType.Mul => MulMin(minA, maxA, minB, maxB),
			TwoArgType.Min => Math.Min(minA, minB),
			TwoArgType.Max => Math.Max(minA, minB),
			_ => double.NegativeInfinity
		};
		double max = type switch
		{
			TwoArgType.Add => maxA + maxB,
			TwoArgType.Mul => MulMax(minA, maxA, minB, maxB),
			TwoArgType.Min => Math.Min(maxA, maxB),
			TwoArgType.Max => Math.Max(maxA, maxB),
			_ => double.PositiveInfinity
		};

		return new TwoArgModifier(type, a, b, min, max);
	}

	private static double MulMin(double minA, double maxA, double minB, double maxB)
	{
		double v1 = minA * minB, v2 = minA * maxB, v3 = maxA * minB, v4 = maxA * maxB;
		return Math.Min(Math.Min(v1, v2), Math.Min(v3, v4));
	}

	private static double MulMax(double minA, double maxA, double minB, double maxB)
	{
		double v1 = minA * minB, v2 = minA * maxB, v3 = maxA * minB, v4 = maxA * maxB;
		return Math.Max(Math.Max(v1, v2), Math.Max(v3, v4));
	}

	private sealed class ConstantModifier : ITerrainModifier
	{
		private readonly double _value;
		public double MinValue => _value;
		public double MaxValue => _value;

		public ConstantModifier(double value) { _value = value; }

		public double Compute(TerrainContext ctx) => _value;

		public void FillColumn(Span<double> column, ColumnContextProvider provider)
		{
			column.Fill(_value);
		}
	}

	private sealed class NoiseModifier : ITerrainModifier
	{
		private readonly int _seed;
		private readonly double _amplitude;
		private readonly double _xScale;
		private readonly double _yScale;
		private readonly int _salt;

		public double MinValue => -_amplitude;
		public double MaxValue => _amplitude;

		public NoiseModifier(int seed, double amplitude, double xScale, double yScale, int salt)
		{
			_seed = seed;
			_amplitude = amplitude;
			_xScale = xScale;
			_yScale = yScale;
			_salt = salt;
		}

		public double Compute(TerrainContext ctx)
		{
			// 量化为整数坐标后哈希，以整数噪声近似连续噪声
			long sx = (long)(ctx.GlobalX * _xScale);
			long sy = (long)(ctx.Y * _yScale);
			double n = HashNoise2D(sx, sy);
			return n * _amplitude;
		}

		public void FillColumn(Span<double> column, ColumnContextProvider provider)
		{
			for (int i = 0; i < column.Length; i++)
			{
				column[i] = Compute(provider.ForIndex(i));
			}
		}

		private double HashNoise2D(long x, long y)
		{
			unchecked
			{
				long h = x;
				h ^= (long)_salt * 1103515245L;
				h ^= _seed * 2147483647L;
				h = (h ^ (h >> 30)) * -4658895280553007687L;
				h = (h ^ (h >> 27)) * -7723592293110705685L;

				long v = h ^ (y * (long)0x9E3779B97F4A7C15L);
				v = (v ^ (v >> 30)) * -4658895280553007687L;
				v = (v ^ (v >> 27)) * -7723592293110705685L;
				v ^= v >> 31;
				return (v & int.MaxValue) / (double)int.MaxValue * 2.0 - 1.0;
			}
		}
	}

	private sealed class TwoArgModifier : ITerrainModifier
	{
		private readonly TwoArgType _type;
		private readonly ITerrainModifier _a;
		private readonly ITerrainModifier _b;

		public double MinValue { get; }
		public double MaxValue { get; }

		public TwoArgModifier(TwoArgType type, ITerrainModifier a, ITerrainModifier b, double min, double max)
		{
			_type = type;
			_a = a;
			_b = b;
			MinValue = min;
			MaxValue = max;
		}

		public double Compute(TerrainContext ctx)
		{
			double va = _a.Compute(ctx);
			return _type switch
			{
				TwoArgType.Add => va + _b.Compute(ctx),
				TwoArgType.Mul => va == 0.0 ? 0.0 : va * _b.Compute(ctx),
				TwoArgType.Min => va < _b.MinValue ? va : Math.Min(va, _b.Compute(ctx)),
				TwoArgType.Max => va > _b.MaxValue ? va : Math.Max(va, _b.Compute(ctx)),
				_ => va
			};
		}

		public void FillColumn(Span<double> column, ColumnContextProvider provider)
		{
			_a.FillColumn(column, provider);
			switch (_type)
			{
				case TwoArgType.Add:
					for (int i = 0; i < column.Length; i++)
						column[i] += _b.Compute(provider.ForIndex(i));
					break;
				case TwoArgType.Mul:
					for (int i = 0; i < column.Length; i++)
					{
						double v = column[i];
						column[i] = v == 0.0 ? 0.0 : v * _b.Compute(provider.ForIndex(i));
					}
					break;
				case TwoArgType.Min:
					for (int i = 0; i < column.Length; i++)
						column[i] = Math.Min(column[i], _b.Compute(provider.ForIndex(i)));
					break;
				case TwoArgType.Max:
					for (int i = 0; i < column.Length; i++)
						column[i] = Math.Max(column[i], _b.Compute(provider.ForIndex(i)));
					break;
			}
		}
	}

	private sealed class ClampModifier : ITerrainModifier
	{
		private readonly ITerrainModifier _input;
		public double MinValue { get; }
		public double MaxValue { get; }

		public ClampModifier(ITerrainModifier input, double min, double max)
		{
			_input = input;
			MinValue = min;
			MaxValue = max;
		}

		public double Compute(TerrainContext ctx)
		{
			double v = _input.Compute(ctx);
			return v < MinValue ? MinValue : v > MaxValue ? MaxValue : v;
		}

		public void FillColumn(Span<double> column, ColumnContextProvider provider)
		{
			_input.FillColumn(column, provider);
			for (int i = 0; i < column.Length; i++)
			{
				double v = column[i];
				column[i] = v < MinValue ? MinValue : v > MaxValue ? MaxValue : v;
			}
		}
	}

	private sealed class MappedModifier : ITerrainModifier
	{
		private readonly ITerrainModifier _input;
		private readonly MappedType _type;

		public double MinValue { get; }
		public double MaxValue { get; }

		public MappedModifier(ITerrainModifier input, MappedType type)
		{
			_input = input;
			_type = type;
			double d0 = input.MinValue, d1 = input.MaxValue;
			double d2 = Transform(d0), d3 = Transform(d1);

			if (type == MappedType.Invert && d0 < 0.0 && d1 > 0.0)
			{
				MinValue = double.NegativeInfinity;
				MaxValue = double.PositiveInfinity;
			}
			else if (type == MappedType.Abs || type == MappedType.Square)
			{
				MinValue = Math.Max(0.0, d0);
				MaxValue = Math.Max(d2, d3);
			}
			else
			{
				MinValue = d2;
				MaxValue = d3;
			}
		}

		public double Compute(TerrainContext ctx) => Transform(_input.Compute(ctx));

		public void FillColumn(Span<double> column, ColumnContextProvider provider)
		{
			_input.FillColumn(column, provider);
			for (int i = 0; i < column.Length; i++)
				column[i] = Transform(column[i]);
		}

		private double Transform(double v) => _type switch
		{
			MappedType.Abs => Math.Abs(v),
			MappedType.Square => v * v,
			MappedType.Cube => v * v * v,
			MappedType.HalfNegative => v > 0.0 ? v : v * 0.5,
			MappedType.Invert => 1.0 / v,
			MappedType.Squeeze => Squeeze(v),
			_ => v
		};

		private static double Squeeze(double v)
		{
			double c = Math.Clamp(v, -1.0, 1.0);
			return c / 2.0 - c * c * c / 24.0;
		}
	}

	private sealed class RangeChoiceModifier : ITerrainModifier
	{
		private readonly ITerrainModifier _input;
		private readonly double _minInclusive, _maxExclusive;
		private readonly ITerrainModifier _whenInRange, _whenOutOfRange;

		public double MinValue => Math.Min(_whenInRange.MinValue, _whenOutOfRange.MinValue);
		public double MaxValue => Math.Max(_whenInRange.MaxValue, _whenOutOfRange.MaxValue);

		public RangeChoiceModifier(ITerrainModifier input, double minInclusive, double maxExclusive,
			ITerrainModifier whenInRange, ITerrainModifier whenOutOfRange)
		{
			_input = input;
			_minInclusive = minInclusive;
			_maxExclusive = maxExclusive;
			_whenInRange = whenInRange;
			_whenOutOfRange = whenOutOfRange;
		}

		public double Compute(TerrainContext ctx)
		{
			double v = _input.Compute(ctx);
			return v >= _minInclusive && v < _maxExclusive
				? _whenInRange.Compute(ctx)
				: _whenOutOfRange.Compute(ctx);
		}
	}

	private sealed class YGradientModifier : ITerrainModifier
	{
		private readonly int _fromY, _toY;
		private readonly double _fromValue, _toValue;

		public double MinValue => Math.Min(_fromValue, _toValue);
		public double MaxValue => Math.Max(_fromValue, _toValue);

		public YGradientModifier(int fromY, int toY, double fromValue, double toValue)
		{
			_fromY = fromY;
			_toY = toY;
			_fromValue = fromValue;
			_toValue = toValue;
		}

		public double Compute(TerrainContext ctx)
		{
			if (ctx.Y <= _fromY) return _fromValue;
			if (ctx.Y >= _toY) return _toValue;
			double t = (double)(ctx.Y - _fromY) / (_toY - _fromY);
			return _fromValue + t * (_toValue - _fromValue);
		}

		public void FillColumn(Span<double> column, ColumnContextProvider provider)
		{
			for (int i = 0; i < column.Length; i++)
				column[i] = Compute(provider.ForIndex(i));
		}
	}

	private sealed class Cache2DModifier : ITerrainModifier
	{
		private readonly ITerrainModifier _inner;
		private readonly int _columnWidth;
		private readonly Dictionary<long, double> _cache = new();

		public double MinValue => _inner.MinValue;
		public double MaxValue => _inner.MaxValue;

		public Cache2DModifier(ITerrainModifier inner, int columnWidth)
		{
			_inner = inner;
			_columnWidth = columnWidth;
		}

		public double Compute(TerrainContext ctx)
		{
			long key = ((ctx.GlobalX / _columnWidth) << 32) | (uint)ctx.Y;
			if (_cache.TryGetValue(key, out double cached))
				return cached;

			double result = _inner.Compute(ctx);
			_cache[key] = result;
			return result;
		}

		public void FillColumn(Span<double> column, ColumnContextProvider provider)
		{
			_inner.FillColumn(column, provider);
		}
	}
}