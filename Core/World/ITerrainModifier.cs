using System;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 地形修正器接口，用于可组合的逐列地形计算。
///
/// TerrainContext为 (GlobalX, Y) 列内点
/// GlobalX为long类型，支持无限世界坐标
///
/// </summary>
public interface ITerrainModifier
{
	double Compute(TerrainContext ctx);

	/// <summary>
	/// 批量填充一列的值。
	/// 默认实现回退到逐点Compute，子类可重写为批量实现以获得性能提升。
	/// </summary>
	void FillColumn(Span<double> column, ColumnContextProvider provider)
	{
		for (int i = 0; i < column.Length; i++)
		{
			column[i] = Compute(provider.ForIndex(i));
		}
	}

	double MinValue { get; }

	double MaxValue { get; }

	ITerrainModifier Clamp(double min, double max) => TerrainModifiers.Clamp(this, min, max);

	ITerrainModifier Abs() => TerrainModifiers.Map(this, TerrainModifiers.MappedType.Abs);

	ITerrainModifier Square() => TerrainModifiers.Map(this, TerrainModifiers.MappedType.Square);

	ITerrainModifier Cube() => TerrainModifiers.Map(this, TerrainModifiers.MappedType.Cube);

	/// <summary>半负（正值不变，负值减半）。</summary>
	ITerrainModifier HalfNegative() => TerrainModifiers.Map(this, TerrainModifiers.MappedType.HalfNegative);
}

public readonly struct TerrainContext
{
	/// <summary>全局X坐标（long，支持无限世界）。</summary>
	public long GlobalX { get; init; }

	/// <summary>Y坐标（int）。</summary>
	public int Y { get; init; }

	public TerrainContext(long globalX, int y)
	{
		GlobalX = globalX;
		Y = y;
	}
}

public readonly struct ColumnContextProvider
{
	private readonly long _globalX;
	private readonly int _startY;

	public ColumnContextProvider(long globalX, int startY)
	{
		_globalX = globalX;
		_startY = startY;
	}

	public TerrainContext ForIndex(int index) => new(_globalX, _startY + index);
}