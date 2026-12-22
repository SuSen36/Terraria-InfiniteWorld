using System;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 地形修正器接口，用于可组合的逐列地形计算。
///
/// TerrainContext 为 (GlobalX, Y) 列内点
/// GlobalX 为 long 类型，支持无限世界坐标
///
/// </summary>
public interface ITerrainModifier
{
	double Compute(TerrainContext ctx);

	/// <summary>
	/// 批量填充一列的值。
	/// 默认实现回退到逐点 Compute，子类可重写为批量实现以获得性能提升。
	/// </summary>
	void FillColumn(Span<double> column, ColumnContextProvider provider)
	{
		for (int i = 0; i < column.Length; i++)
		{
			column[i] = Compute(provider.ForIndex(i));
		}
	}

	/// <summary>值域下界。</summary>
	double MinValue { get; }

	/// <summary>值域上界。</summary>
	double MaxValue { get; }

	/// <summary>夹紧到 [min, max]。</summary>
	ITerrainModifier Clamp(double min, double max) => TerrainModifiers.Clamp(this, min, max);

	ITerrainModifier Abs() => TerrainModifiers.Map(this, TerrainModifiers.MappedType.Abs);

	ITerrainModifier Square() => TerrainModifiers.Map(this, TerrainModifiers.MappedType.Square);

	ITerrainModifier Cube() => TerrainModifiers.Map(this, TerrainModifiers.MappedType.Cube);

	/// <summary>半负（正值不变，负值减半）。</summary>
	ITerrainModifier HalfNegative() => TerrainModifiers.Map(this, TerrainModifiers.MappedType.HalfNegative);
}

/// <summary>
/// 地形求值上下文。
/// </summary>
public readonly struct TerrainContext
{
	/// <summary>全局 X 坐标（long，支持无限世界）。</summary>
	public long GlobalX { get; init; }

	/// <summary>Y 坐标（int）。</summary>
	public int Y { get; init; }

	public TerrainContext(long globalX, int y)
	{
		GlobalX = globalX;
		Y = y;
	}
}

/// <summary>
/// 列批量求值上下文提供器。
/// </summary>
public readonly struct ColumnContextProvider
{
	private readonly long _globalX;
	private readonly int _startY;

	public ColumnContextProvider(long globalX, int startY)
	{
		_globalX = globalX;
		_startY = startY;
	}

	/// <summary>获取列中第 index 个位置的求值上下文。</summary>
	public TerrainContext ForIndex(int index) => new(_globalX, _startY + index);
}