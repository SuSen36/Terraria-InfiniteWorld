using System;
using JetBrains.Annotations;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>附属模组 API：按原版规则为地形方块选帧。传入已处理合并关系的邻格，顺序为上、下、左、右、左上、右上、左下、右下。</summary>
[PublicAPI]
public readonly struct TerrainFrame
{
	public const int DepthLimit = RegionalTerrain.FrameDepthLimit;
	public short X { get; }
	public short Y { get; }
	private readonly RegionalTerrain.Edge _merge;

	public TerrainFrame(ReadOnlySpan<int> neighbors, ushort material, byte variant, bool odd)
	{
		if (neighbors.Length != MaterialFraming.Neighbors.Length) throw new ArgumentException("Expected eight neighbors.", nameof(neighbors));
		(int x, int y, _merge) = MaterialFraming.SelectFrame(neighbors, material, variant, odd);
		X = checked((short)x);
		Y = checked((short)y);
	}

	public bool MergesFrom(int side) => (_merge & MaterialFraming.Opposite[side]) != 0;
}
