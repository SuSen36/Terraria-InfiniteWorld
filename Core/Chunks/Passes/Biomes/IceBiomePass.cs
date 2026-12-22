using System;
using System.Collections;
using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;

/// <summary>
/// 初始建图第17项，按区域的雪带和底缘确定本区块的雪、冰和基础墙。
/// </summary>
public sealed class IceBiomePass : BiomePass
{
	public IceBiomePass() : base("Generate Ice Biome", BiomeType.Snow, 2.0,
		PassCategory.TerrainShape,
		PassReadScope.GlobalLogicalWorld,
		PassWriteScope.TargetChunkOnly,
		PassRandomMode.CoordinateSeeded)
	{
	}

	public override void Apply(ChunkGenContext ctx)
	{
		SnowLayout snow = ctx.Region.Snow;
		ReadOnlySpan<(int Left, int Right)> tailRowBounds = snow.TailRowBounds;
		int fringe = snow.Fringe;
		int startColumn = ctx.RegionStartX;
		int endColumn = startColumn + ctx.Geometry.Width;
		int firstRow = Math.Max(0, ctx.ChunkStartY);
		int endRow = Math.Min(ctx.GlobalY(ctx.Geometry.Height), fringe + tailRowBounds.Length);
		for (int row = firstRow; row < endRow; row++)
		{
			(int left, int right) = snow.Row(row);
			if (left >= right) (left, right) = (endColumn, startColumn);
			int firstColumn = left;
			int rowEndColumn = right;
			bool isTailRow = row >= fringe;
			if (isTailRow)
			{
				// 尾巴可以越过当前行的雪带和 Snow.Bottom，biome 仍按雪带边界标记。
				(int tailLeft, int tailRight) = tailRowBounds[row - fringe];
				firstColumn = Math.Min(firstColumn, tailLeft);
				rowEndColumn = Math.Max(rowEndColumn, tailRight);
			}

			firstColumn = Math.Max(startColumn, firstColumn);
			rowEndColumn = Math.Min(endColumn, rowEndColumn);
			int y = ctx.LocalY(row);
			for (int column = firstColumn; column < rowEndColumn; column++)
			{
				int x = column - startColumn;
				if (snow.Contains(column, row)) ctx.BiomeMap[x, y] = BiomeType.Snow;
				if (!snow.WritesMaterial(column, row)) continue;
				TileSnapshot tile = ctx.Chunk[x, y];
				tile.TileType = tile.TileType switch
				{
					TileID.Dirt or TileID.Grass or TileID.CorruptGrass or TileID.ClayBlock or TileID.Sand => TileID.SnowBlock,
					TileID.Stone => TileID.IceBlock,
					_ => tile.TileType
				};
				if (tile.WallType == WallID.DirtUnsafe) tile.WallType = WallID.SnowWallUnsafe;
				ctx.Chunk.SetTileWithoutDirty(x, y, tile);
			}
		}
	}

	// 每个来源单独走母本随机流。坐标放在正数区间内，避免负区的整除截断改变边缘漂移。
	internal sealed class SnowBand
	{
		internal const int MaxTail = 50;
		internal readonly (int Left, int Right)[] Rows;
		internal readonly int Fringe;
		internal readonly int Offset;
		internal readonly (int Left, int Right)[] TailBounds;
		internal readonly Dictionary<int, BitArray> Tails = new();
		internal int MinX { get; private set; } = int.MaxValue;
		internal int MaxX { get; private set; } = int.MinValue;

		internal SnowBand(TerrainRegionSettings settings, (int Seed, int Lava, int Left, int Right, int Offset) source)
		{
			Offset = source.Offset;
			Random random = new(source.Seed);
			int limit = source.Lava;
			Fringe = limit - random.Next(160, 200);
			if (settings.Remix)
			{
				limit = settings.Height - 250;
				Fringe = limit - random.Next(160, 200);
			}
			Rows = new (int, int)[limit - BiomeStream.SnowFloorOffset + 1];
			TailBounds = new (int, int)[Rows.Length - 1 - Fringe + MaxTail];
			Array.Fill(TailBounds, (int.MaxValue, int.MinValue));
			int left = source.Left, right = source.Right, tail = 10;
			for (int y = 0; y < Rows.Length; y++)
			{
				left += random.Next(-4, 4);
				right += random.Next(-3, 5);
				if (y > 0)
				{
					left = (left + Rows[y - 1].Left) / 2;
					right = (right + Rows[y - 1].Right) / 2;
				}
				if (random.Next(4) == 0)
				{
					int drift = settings.DungeonSide > 0 ? 1 : -1;
					left += drift;
					right += drift;
				}
				Rows[y] = (left, right);
				MinX = Math.Min(MinX, left);
				MaxX = Math.Max(MaxX, right);
				if (y < Fringe) continue;
				for (int x = left; x < right; x++)
				{
					tail += random.Next(-3, 4);
					if (random.Next(3) == 0)
					{
						tail += random.Next(-4, 5);
						if (random.Next(3) == 0) tail += random.Next(-6, 7);
					}
					if (tail < 0) tail = random.Next(3);
					else if (tail > MaxTail) tail = MaxTail - random.Next(3);
					if (tail == 0) continue;
					if (!Tails.TryGetValue(x, out BitArray? column)) Tails.Add(x, column = new BitArray(TailBounds.Length));
					for (int k = y - Fringe; k < y - Fringe + tail; k++)
					{
						column[k] = true;
						(int a, int b) = TailBounds[k];
						TailBounds[k] = (Math.Min(a, x), Math.Max(b, x + 1));
					}
				}
			}
		}
	}

	internal sealed class SnowLayout
	{
		private readonly (int Left, int Right)[] _rows;
		private readonly (int Left, int Right)[] _tailRowBounds;
		private readonly (int Offset, SnowBand Band)[] _sources;
		private readonly int[] _surfaceRuns;
		internal int Top { get; }
		internal int Fringe { get; }
		internal int Bottom => _rows.Length - 1;
		internal ReadOnlySpan<(int Left, int Right)> TailRowBounds => _tailRowBounds;
		internal ReadOnlySpan<(int Left, int Right)> Bands => _bounds;
		private readonly (int Left, int Right)[] _bounds;

		internal SnowLayout(RegionalTerrain region) : this(region.Profile, (region, (Int128)region.RegionIndex * region.Settings.Width, region.Settings.Width)) { }

		internal SnowLayout(TerrainProfile profile, (RegionalTerrain? Region, Int128 Start, int Width) target)
		{
			TerrainRegionSettings settings = profile.Regions!;
			int width = target.Width;
			Top = profile.PublishedLevels!.Surface;
			List<(int Offset, SnowBand Band)> sources = new();
			List<(int Left, int Right)> bounds = new();
			{
				int bottom = (settings.Remix ? settings.Height - 250 : profile.PublishedLevels!.Lava) - BiomeStream.SnowFloorOffset;
				_rows = new (int, int)[bottom + 1];
				Fringe = bottom;
				// 首行最多移动 5 格，以后每行经平滑和漂移最多再移动 3 格。
				int reach = 5 + 3 * bottom;
				long first = (long)Int128.Max(long.MinValue, target.Start - reach);
				long last = (long)Int128.Min(long.MaxValue, target.Start + width - 1 + reach);
				long end = ChunkGeometry.FloorDiv(last, BiomeStream.RegionWidth);
				for (long key = ChunkGeometry.FloorDiv(first, BiomeStream.RegionWidth); key <= end; key++)
				{
					long start = key * BiomeStream.RegionWidth;
					if (profile.SnowSource(start) is not SnowBand band) continue;
					int offset = (int)(start - target.Start) - band.Offset;
					int left = Math.Max(0, offset + band.MinX), right = Math.Min(width, offset + band.MaxX);
					if (left >= right) continue;
					bounds.Add((left, right));
					sources.Add((offset, band));
					Fringe = Math.Min(Fringe, band.Fringe);
				}
				_tailRowBounds = new (int, int)[bottom - Fringe + SnowBand.MaxTail];
				Array.Fill(_rows, (width, 0));
				Array.Fill(_tailRowBounds, (width, 0));
				foreach ((int offset, SnowBand band) in sources)
				{
					for (int y = 0; y <= bottom; y++)
					{
						(int left, int right) = band.Rows[y];
						if (left + offset >= width || right + offset <= 0) continue;
						_rows[y] = (Math.Max(0, Math.Min(_rows[y].Left, left + offset)), Math.Min(width, Math.Max(_rows[y].Right, right + offset)));
						if (y < Fringe || y >= band.Fringe) continue;
						ref (int Left, int Right) body = ref _tailRowBounds[y - Fringe];
						body = (Math.Min(body.Left, _rows[y].Left), Math.Max(body.Right, _rows[y].Right));
					}
					for (int k = 0; k < band.TailBounds.Length; k++)
					{
						(int left, int right) = band.TailBounds[k];
						if (left >= right || left + offset >= width || right + offset <= 0) continue;
						ref (int Left, int Right) row = ref _tailRowBounds[k + band.Fringe - Fringe];
						row = (Math.Max(0, Math.Min(row.Left, left + offset)), Math.Min(width, Math.Max(row.Right, right + offset)));
					}
				}
			}
			_sources = sources.ToArray();
			_bounds = bounds.ToArray();
			List<int> runs = new() { 0 };
			bool previous = false;
			if ((target.Region == null && _sources.Length != 0))
			for (int x = 0; x < width; x++)
			{
				int y = (int)profile.SampleContinuousLayers((long)(target.Start + x)).Surface;
				bool current = Contains(x, y);
				if (x > 0 && current != previous) runs.Add(x);
				previous = current;
			}
			runs.Add(width);
			_surfaceRuns = runs.ToArray();
		}

		internal (int Left, int Right) Row(int y) => (uint)y < _rows.Length ? _rows[y] : (0, 0);

		internal (int Left, int Right) BandAt(int index, int y)
		{
			(int offset, SnowBand band) = _sources[index];
			(int left, int right) = band.Rows[y];
			return (Math.Max(left + offset, _bounds[index].Left), Math.Min(right + offset, _bounds[index].Right));
		}

		internal bool Contains(int x, int y)
		{
			bool hit = (uint)y < _rows.Length && x >= _rows[y].Left && x < _rows[y].Right;
			if (hit && _sources.Length > 1)
			{
				hit = false;
				foreach ((int offset, SnowBand band) in _sources)
				{
					(int left, int right) = band.Rows[y];
					hit = x - offset >= left && x - offset < right;
					if (hit) break;
				}
			}
			return hit;
		}

		internal bool WritesMaterial(int x, int y)
		{
			bool hit = y < Fringe && Contains(x, y);
			if ((uint)(y - Fringe) < _tailRowBounds.Length)
			foreach ((int offset, SnowBand band) in _sources)
			{
				int column = x - offset;
				hit = y < band.Fringe ? column >= band.Rows[y].Left && column < band.Rows[y].Right :
					band.Tails.TryGetValue(column, out BitArray? tail) && tail[y - band.Fringe];
				if (hit) break;
			}
			return hit;
		}

		internal (int Start, int End) SurfaceRun(int x)
		{
			int i = Array.BinarySearch(_surfaceRuns, x);
			if (i < 0) i = ~i - 1;
			return (_surfaceRuns[i], _surfaceRuns[i + 1]);
		}
	}
}
