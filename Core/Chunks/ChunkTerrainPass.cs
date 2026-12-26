#nullable enable
using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>附属模组 API：自定义地形 Pass 的基类。直接生成与邻块重放复用同一算法；不得持有世界状态、随机游标或可变的跨块缓存。</summary>
[PublicAPI]
public abstract class ChunkTerrainPass
{
	public string Name { get; }
	public double Weight { get; }
	public int ReadRadius { get; }

	protected ChunkTerrainPass(string name, double weight = 1.0, int readRadius = 0)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		if (!double.IsFinite(weight) || weight < 0) throw new ArgumentOutOfRangeException(nameof(weight));
		if (readRadius < 0 || readRadius > ChunkGeometry.DefaultHeight) throw new ArgumentOutOfRangeException(nameof(readRadius));
		ReadRadius = readRadius;
		Name = name;
		Weight = weight;
	}

	protected abstract void ApplyPass(ChunkTerrainContext context);

	// 每个生成器独占阶段绑定；附属作者不接触MaterialInput、执行阶段或可变的ChunkGenContext。
	internal sealed class Bound : MaterialPass
	{
		private readonly ChunkTerrainPass _pass;
		private readonly int _salt;

		internal Bound(string owner, ChunkTerrainPass pass) : base($"{owner}:{pass.Name}", pass.Weight,
			pass.ReadRadius == 0 ? PassReadScope.TargetChunkOnly : PassReadScope.TargetPlusLocalNeighbor)
		{
			_pass = pass;
			uint hash = 2166136261u;
			foreach (char c in Name) hash = unchecked((hash ^ c) * 16777619u);
			_salt = unchecked((int)hash);
		}

		internal int Radius => _pass.ReadRadius;
		internal int Before { get; set; }
		internal int Previous { get; set; }
		internal ChunkGenPipeline Pipeline { get; set; } = null!;

		internal override void Apply(MaterialInput input)
		{
			ChunkTerrainContext context = new(input, this, _salt);
			try
			{
				_pass.ApplyPass(context);
			}
			catch (Exception error)
			{
				throw new InvalidOperationException($"Chunk pass '{Name}' failed at {context.Coord}.", error);
			}
		}
	}
}

/// <summary>附属模组 API：仅在当前 Pass 调用期间借用的目标块。读写使用块内坐标，<see cref="StartX"/> 为全局横坐标。只能写入本块，邻块前态通过 <see cref="ReadNeighbor"/> 读取。</summary>
[PublicAPI]
public readonly ref struct ChunkTerrainContext
{
	private readonly MaterialInput _input;
	private readonly ChunkTerrainPass.Bound _pass;
	private readonly Dictionary<ChunkCoord, TileSnapshot[]>? _neighbors;
	public ChunkCoord Coord { get; }
	public long StartX { get; }
	public int StartY => _input.Top;
	public int Width => _input.Geometry.Width;
	public int Height => Math.Min(_input.Geometry.Height, _input.Region.Settings.Height - StartY);
	public int WorldSeed => _input.Region.Settings.Seed;
	public int PassSeed { get; }
	public int WorldSurface => _input.Region.WorldLayers.Surface;
	public int RockLayer => _input.Region.WorldLayers.Rock;
	public bool Remix => _input.Region.Settings.Remix;

	internal ChunkTerrainContext(MaterialInput input, ChunkTerrainPass.Bound pass, int salt)
	{
		_input = input;
		_pass = pass;
		_neighbors = pass.Radius > 0 ? new() : null;
		TerrainRegionSettings settings = input.Region.Settings;
		long first = checked(input.Region.RegionIndex * (settings.Width / input.Geometry.Width));
		Coord = new ChunkCoord(checked(first + input.Owner.X), input.Owner.Y);
		StartX = input.Geometry.GetChunkStartX(Coord);
		PassSeed = settings.Seed ^ salt;
	}

	/// <summary>只读本块以外的较早阶段输入。块内直接使用索引器；邻块不能看到本次写入。</summary>
	public TileSnapshot ReadNeighbor(int x, int y)
	{
		int radius = _pass.Radius;
		if (_neighbors == null || x < -radius || x >= Width + radius || y < -radius || y >= Height + radius ||
			(uint)x < Width && (uint)y < Height || (uint)(StartY + y) >= _input.Region.Settings.Height)
			throw new ArgumentOutOfRangeException($"{_pass.Name}: ({x},{y}) outside declared border of {Coord}.");
		long globalX = checked(StartX + x);
		int globalY = StartY + y;
		ChunkGeometry geometry = _input.Geometry;
		ChunkCoord source = geometry.GetChunkCoord(globalX, globalY);
		if (!_neighbors.TryGetValue(source, out TileSnapshot[]? tiles))
		{
			tiles = _input.SourceTiles != null ? _input.SourceTiles(source) : _pass.Pipeline.ReadEarlierSource(_pass, source);
			_neighbors.Add(source, tiles);
		}
		return tiles[geometry.GetLocalX(globalX) * geometry.Height + geometry.GetLocalY(globalY)];
	}

	/// <summary>只对自有的可流动液体调用。借页重放只保留标志，不重复发布队列。</summary>
	public void QueueLiquid(int x, int y)
	{
		TileSnapshot tile = this[x, y];
		ChunkData? target = _input.Target;
		int count = target?.Liquids.Count ?? 0;
		int buffered = target?.LiquidBuffers.Count ?? 0;
		bool buffer = count >= RegionalTerrain.ActiveLiquidLimit;
		if (tile.LiquidAmount > 0 && !tile.CheckingLiquid && (!buffer || buffered < RegionalTerrain.BufferedLiquidLimit))
		{
			long globalX = checked(StartX + x);
			int globalY = StartY + y;
			tile.CheckingLiquid = true;
			if (buffer)
				target?.LiquidBuffers.Add(new StoredLiquidBuffer { GlobalX = globalX, Y = globalY, InitialWaveOrder = count + buffered });
			else
			{
				tile.SkipLiquid = false;
				target?.Liquids.Add(new StoredLiquid { GlobalX = globalX, Y = globalY, InitialWaveOrder = count });
			}
			this[x, y] = tile;
		}
	}

	public TileSnapshot this[int x, int y]
	{
		get
		{
			if ((uint)x >= Width || (uint)y >= Height) throw new ArgumentOutOfRangeException($"({x},{y}) outside {Coord}");
			return _input[x, y];
		}
		set
		{
			if ((uint)x >= Width || (uint)y >= Height) throw new ArgumentOutOfRangeException($"({x},{y}) outside {Coord}");
			_input[x, y] = value;
			_input.Changed(x, y);
		}
	}
}
