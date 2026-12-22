using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using Terraria.Map;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldPlayerMapSystem
{
	private const int ChunkWidth = ChunkGeometry.DefaultWidth;
	private const int ChunkHeight = ChunkGeometry.DefaultHeight;
	private const int ChunkArea = ChunkWidth * ChunkHeight;
	private const int TileValueBytes = sizeof(ushort) + 2 * sizeof(byte);
	private const int RunValueOffset = sizeof(int) + sizeof(ushort);
	private const int RunBytes = RunValueOffset + TileValueBytes;
	private const int DenseChunkBytes = ChunkArea * TileValueBytes;
	private const int MaxRunBytes = ChunkArea * RunBytes;
	private const int PackedRunBytes = 3 * sizeof(ushort) + 2 * sizeof(byte);
	private const int PackingBufferBytes = MaxRunBytes + ChunkArea * PackedRunBytes;
	private const int ChunkHeaderBytes = sizeof(long) + 2 * sizeof(int);

	private sealed record PackedChunk(int RunCount, byte[] Data);
	private readonly record struct MapTileData(ushort Type, byte Light, byte Color);

	// 游程直接使用 v2 的字节布局。高熵时用定长值数组限制单块的内存上限。
	private sealed class MapChunk
	{
		internal static readonly MapChunk Empty = new(Array.Empty<byte>(), null);

		private readonly byte[]? _runs;
		private readonly MapTileData[]? _dense;
		// 地图块不可变。投影或类型映射变化时创建新块，旧快照仍能在锁外保存。
		private volatile PackedChunk? _packed;
		internal MapChunk CompressedOnly => _packed is PackedChunk packed && (_runs != null || _dense != null)
			? new MapChunk(null, null) { _packed = packed } : this;

		private MapChunk(byte[]? runs, MapTileData[]? dense)
		{
			_runs = runs;
			_dense = dense;
		}

		internal MapChunk Update(ReadOnlySpan<MapTileData> tiles, Span<byte> buffer)
		{
			int bytes = EncodeRuns(tiles, buffer);
			MapChunk result = Materialize();
			if (bytes < 0 || bytes >= DenseChunkBytes)
			{
				if (result._dense == null || !tiles.SequenceEqual(result._dense))
					result = new MapChunk(null, tiles.ToArray());
			}
			else if (bytes == 0)
				result = Empty;
			else if (result._runs == null || !buffer[..bytes].SequenceEqual(result._runs))
				result = new MapChunk(buffer[..bytes].ToArray(), null);
			return result;
		}

		internal static MapChunk Read(ReadOnlySpan<byte> runs)
		{
			MapTileData[]? dense = runs.Length >= DenseChunkBytes ? new MapTileData[ChunkArea] : null;
			int previousEnd = 0;
			for (int offset = 0; offset < runs.Length; offset += RunBytes)
			{
				MapRun run = new(runs.Slice(offset, RunBytes));
				if (run.Length == 0 || run.Start < previousEnd || run.Start > ChunkArea - run.Length)
					throw new InvalidDataException("Infinite map run is outside its chunk.");
				if (dense != null)
					dense.AsSpan(run.Start, run.Length).Fill(run.Tile);
				previousEnd = run.Start + run.Length;
			}

			return dense != null ? new MapChunk(null, dense) : runs.IsEmpty ? Empty : new MapChunk(runs.ToArray(), null);
		}

		internal void CopyTiles(Span<MapTileData> tiles)
		{
			if (_dense != null)
				_dense.AsSpan().CopyTo(tiles);
			else
			{
				tiles.Clear();
				ReadOnlySpan<byte> runs = _runs;
				for (int offset = 0; offset < runs.Length; offset += RunBytes)
				{
					MapRun run = new(runs.Slice(offset, RunBytes));
					tiles.Slice(run.Start, run.Length).Fill(run.Tile);
				}
			}
		}

		internal void Restore(WorldMap map, (int Left, int Top, int Rows) bounds)
		{
			int limit = bounds.Rows * ChunkWidth;
			if (_dense != null)
			{
				for (int x = 0; x < ChunkWidth; x++)
				{
					int localX = bounds.Left + x;
					for (int key = x, y = bounds.Top; key < limit; key += ChunkWidth, y++)
					{
						MapTileData stored = _dense[key];
						if (stored != default)
						{
							MapTile tile = MapTile.Create(stored.Type, stored.Light, stored.Color);
							map.SetTile(localX, y, ref tile);
						}
					}
				}
			}
			else
			{
				ReadOnlySpan<byte> runs = _runs;
				for (int offset = 0; offset < runs.Length; offset += RunBytes)
				{
					MapRun run = new(runs.Slice(offset, RunBytes));
					if (run.Start >= limit)
						break;
					int end = Math.Min(run.Start + run.Length, limit);
					MapTile tile = MapTile.Create(run.Tile.Type, run.Tile.Light, run.Tile.Color);
					for (int key = run.Start; key < end;)
					{
						int row = Math.DivRem(key, ChunkWidth, out int column);
						int length = Math.Min(end - key, ChunkWidth - column);
						for (int x = bounds.Left + column, right = x + length; x < right; x++)
							map.SetTile(x, bounds.Top + row, ref tile);
						key += length;
					}
				}
			}
		}

		internal MapChunk RemapTypes(ushort[] types)
		{
			MapChunk result = this;
			if (_dense != null)
			{
				MapTileData[]? changed = null;
				for (int i = 0; i < _dense.Length; i++)
				{
					MapTileData stored = _dense[i];
					ushort type = types[stored.Type];
					if (stored != default && type != stored.Type)
					{
						changed ??= (MapTileData[])_dense.Clone();
						changed[i] = stored with { Type = type };
					}
				}
				if (changed != null)
					result = new MapChunk(null, changed);
			}
			else
			{
				ReadOnlySpan<byte> runs = _runs;
				byte[]? changed = null;
				for (int offset = RunValueOffset; offset < runs.Length; offset += RunBytes)
				{
					ushort stored = BinaryPrimitives.ReadUInt16LittleEndian(runs[offset..]);
					ushort type = types[stored];
					if (type != stored)
					{
						changed ??= (byte[])_runs!.Clone();
						BinaryPrimitives.WriteUInt16LittleEndian(changed.AsSpan(offset), type);
					}
				}
				if (changed != null)
					result = new MapChunk(changed, null);
			}
			return result;
		}

		internal PackedChunk Pack(byte[] buffer)
		{
			PackedChunk? packed = _packed;
			if (packed == null)
			{
				ReadOnlySpan<byte> runs = _runs;
				if (_dense != null)
					runs = buffer.AsSpan(0, EncodeRuns(_dense, buffer.AsSpan(0, MaxRunBytes)));

				// 起点改存与上一段末尾的间距，各字段连续排列，避免坐标打断同类值的压缩。
				int count = runs.Length / RunBytes;
				Span<byte> planes = buffer.AsSpan(MaxRunBytes, count * PackedRunBytes);
				int previousEnd = 0;
				for (int i = 0; i < count; i++)
				{
					MapRun run = new(runs.Slice(i * RunBytes, RunBytes));
					BinaryPrimitives.WriteUInt16LittleEndian(planes[(2 * i)..], (ushort)(run.Start - previousEnd));
					BinaryPrimitives.WriteUInt16LittleEndian(planes[(2 * (count + i))..], (ushort)run.Length);
					BinaryPrimitives.WriteUInt16LittleEndian(planes[(2 * (2 * count + i))..], run.Tile.Type);
					planes[6 * count + i] = run.Tile.Light;
					planes[7 * count + i] = run.Tile.Color;
					previousEnd = run.Start + run.Length;
				}

				using MemoryStream output = new();
				using (ZLibStream compressor = new(output, CompressionLevel.Fastest, leaveOpen: true))
					compressor.Write(planes);
				packed = new PackedChunk(count, output.ToArray());
				_packed = packed;
			}
			return packed;
		}

		// 远区只常驻压缩数据。首次投影时才创建可直接读取的游程或稠密数组。
		internal MapChunk Materialize()
		{
			MapChunk result = this;
			if (_dense == null && _runs == null)
			{
				byte[] buffer = ArrayPool<byte>.Shared.Rent(PackingBufferBytes);
				try
				{
					PackedChunk packed = _packed!;
					result = Decode(packed, (buffer, true));
				}
				finally
				{
					ArrayPool<byte>.Shared.Return(buffer);
				}
			}
			return result;
		}

		internal static MapChunk Decode(PackedChunk packed, (byte[] Buffer, bool Materialize) options)
		{
			byte[] buffer = options.Buffer;
			int count = packed.RunCount;
			Span<byte> planes = buffer.AsSpan(MaxRunBytes, count * PackedRunBytes);
			using MemoryStream input = new(packed.Data, writable: false);
			using ZLibStream decoder = new(input, CompressionMode.Decompress);
			decoder.ReadExactly(planes);
			if (decoder.ReadByte() != -1)
				throw new InvalidDataException("Infinite map chunk exceeds its declared run count.");

			Span<byte> runs = buffer.AsSpan(0, count * RunBytes);
			int previousEnd = 0;
			for (int i = 0; i < count; i++)
			{
				int start = previousEnd + BinaryPrimitives.ReadUInt16LittleEndian(planes[(2 * i)..]);
				ushort length = BinaryPrimitives.ReadUInt16LittleEndian(planes[(2 * (count + i))..]);
				if (length == 0 || start > ChunkArea - length)
					throw new InvalidDataException("Packed infinite map run is outside its chunk.");
				previousEnd = start + length;
				if (!options.Materialize)
					continue;
				Span<byte> run = runs.Slice(i * RunBytes, RunBytes);
				BinaryPrimitives.WriteInt32LittleEndian(run, start);
				BinaryPrimitives.WriteUInt16LittleEndian(run[sizeof(int)..], length);
				planes.Slice(2 * (2 * count + i), sizeof(ushort)).CopyTo(run[RunValueOffset..]);
				run[RunBytes - 2] = planes[6 * count + i];
				run[RunBytes - 1] = planes[7 * count + i];
			}
			MapChunk chunk = options.Materialize ? Read(runs) : new MapChunk(null, null);
			chunk._packed = packed;
			return chunk;
		}

		private static int EncodeRuns(ReadOnlySpan<MapTileData> tiles, Span<byte> output)
		{
			int offset = 0;
			for (int index = 0; index < tiles.Length;)
			{
				MapTileData tile = tiles[index];
				if (tile == default)
				{
					index++;
					continue;
				}
				if (offset > output.Length - RunBytes)
				{
					offset = -1;
					break;
				}

				int start = index++;
				while (index < tiles.Length && tiles[index] == tile)
					index++;

				Span<byte> run = output.Slice(offset, RunBytes);
				BinaryPrimitives.WriteInt32LittleEndian(run, start);
				BinaryPrimitives.WriteUInt16LittleEndian(run[sizeof(int)..], (ushort)(index - start));
				BinaryPrimitives.WriteUInt16LittleEndian(run[RunValueOffset..], tile.Type);
				run[RunBytes - 2] = tile.Light;
				run[RunBytes - 1] = tile.Color;
				offset += RunBytes;
			}
			return offset;
		}

		private readonly struct MapRun
		{
			internal readonly int Start;
			internal readonly int Length;
			internal readonly MapTileData Tile;

			internal MapRun(ReadOnlySpan<byte> bytes)
			{
				Start = BinaryPrimitives.ReadInt32LittleEndian(bytes);
				Length = BinaryPrimitives.ReadUInt16LittleEndian(bytes[sizeof(int)..]);
				Tile = new MapTileData(BinaryPrimitives.ReadUInt16LittleEndian(bytes[RunValueOffset..]), bytes[RunBytes - 2], bytes[RunBytes - 1]);
			}
		}
	}
}
