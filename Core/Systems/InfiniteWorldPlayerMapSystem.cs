using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using Ionic.Zip;
using Terraria;
using Terraria.ID;
using Terraria.Map;
using Terraria.ModLoader;
using Terraria.Social;
using Terraria.Utilities;
using TerrariaInfiniteWorld.Core.World;
using ZipFile = Ionic.Zip.ZipFile;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// 为无限世界维护玩家私有的地图存档。Main.Map 仅作为当前活动窗口的有限投影。
/// </summary>
public sealed partial class InfiniteWorldPlayerMapSystem : ModSystem
{
	private const int FileMagic = 1414086477;
	private const string FileMarker = "TerrariaInfiniteWorld.PlayerMap";
	private const int DeflateVersion = 2;
	private const int ChunkedMapVersion = 3;
	private const int PackedHeaderBytes = ChunkHeaderBytes + sizeof(int);
	private const long MaxMapBytes = 10L * 1024 * 1024 * 1024;
	private const string MapPayloadKind = "map";
	private const string TMapPayloadKind = "tmap";
	private const string TMapExtension = ".tmap";
	private const int MaxTypeBytes = 128 * 1024 * 1024;
	private readonly ChunkGeometry _geometry = new();
	private readonly object _projectionLock = new();
	private readonly object _localMapCommitLock = new();
	private bool _movingProjection;
	private string? _deferredMapReadPath;
	private (WeakReference<WorldMap> Map, string Path, Guid World, bool Cloud, ActiveWindow? Layout)? _disconnectMap;
	private bool _mapReadRetryQueued;
	private readonly Dictionary<ChunkCoord, MapChunk> _tiles = new();
	private readonly Dictionary<ushort, MapTypeMapping> _typeMappings = new();
	private (int First, MapTypeMapping[] Entries)? _mapRegistry;

	private delegate void WorldMapLoadOrig(WorldMap self);
	private delegate void WorldMapLoadHook(WorldMapLoadOrig orig, WorldMap self);
	private delegate void WorldMapSaveOrig(WorldMap self);
	private delegate void WorldMapSaveHook(WorldMapSaveOrig orig, WorldMap self);
	private delegate void WriteArchiveOrig(ZipFile zip, bool isCloudSave, string path);
	private delegate void WriteArchiveHook(WriteArchiveOrig orig, ZipFile zip, bool isCloudSave, string path);

	private readonly record struct MapTypeMapping(bool IsTile, string ModName, string Name, ushort Option);

	public override void Load()
	{
		MonoModHooks.Add(typeof(WorldMap).GetMethod(nameof(WorldMap.Load))!, new WorldMapLoadHook(WorldMapLoadDetour));
		MonoModHooks.Add(typeof(WorldMap).GetMethod(nameof(WorldMap.Save))!, new WorldMapSaveHook(WorldMapSaveDetour));
		if (!Main.dedServ)
		{
			Type? playerBackup = typeof(Mod).Assembly.GetType("Terraria.ModLoader.BackupIO+Player");
			MethodInfo? writeArchive = playerBackup?.GetMethod("WriteArchive", BindingFlags.NonPublic | BindingFlags.Static,
				new[] { typeof(ZipFile), typeof(bool), typeof(string) });
			if (writeArchive?.ReturnType == typeof(void))
				MonoModHooks.Add(writeArchive, new WriteArchiveHook(WriteArchiveDetour));
			else
				Mod.Logger.Warn("Player backup hook unavailable. Using default map compression for backups.");
		}
	}

	private static void WriteArchiveDetour(WriteArchiveOrig orig, ZipFile zip, bool isCloudSave, string path)
	{
		orig(zip, isCloudSave, path);
		// tML 每次备份都会收集该角色所有世界的地图，.map 本身已压缩。
		if (ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld)
		{
			foreach (ZipEntry entry in zip.Entries)
			{
				if (entry.FileName.EndsWith(".map", StringComparison.OrdinalIgnoreCase))
					entry.CompressionMethod = CompressionMethod.None;
			}
		}
	}

	public override void OnWorldUnload()
	{
		// Netplay 在最后一次玩家保存前切回单人模式。只保留本次地图的身份和布局，投影仍在 Save 捕获。
		lock (_projectionLock)
		{
			if (Main.netMode == NetmodeID.MultiplayerClient && CanUseInfiniteMap() && Main.Map is WorldMap map)
			{
				InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
				ActiveWindow? layout = world.TryGetWindowState(out InfiniteWorldWindowSyncState state, refreshBoundaryCoverage: false)
					&& state.Initialized ? state.Layout : null;
				_disconnectMap = (new WeakReference<WorldMap>(map), GetMapPath(), Main.ActiveWorldFileData.UniqueId,
					Main.ActivePlayerFileData.IsCloudSave, layout);
			}
		}
	}

	public override void ClearWorld()
	{
		lock (_projectionLock)
		{
			_disconnectMap = null;
			_movingProjection = false;
			_tiles.Clear();
			_typeMappings.Clear();
		}
	}

	/// <summary>
	/// 把 <see cref="Main.Map"/> 上的当前窗口投影写回玩家地图存档。
	///
	/// 调用契约：只在窗口即将平移、以及 WorldMap.Save 钩子里调用。
	/// 世界保存路径不调用——那时 Main.Map 可能已被卸载，读它会抛 NRE。
	/// </summary>
	internal void CaptureCurrentWindow(ActiveWindow window, bool beforeMove = true)
	{
		lock (_projectionLock)
		{
			if (TryGetMapProjection(window, out int width, out int height))
			{
				WorldMap map = Main.Map!;
				(int first, MapTypeMapping[] entries) = _mapRegistry ??= BuildMapRegistry();
				int lastTop = (height - 1) / ChunkHeight * ChunkHeight;
				int tileCount = (lastTop + ChunkHeight) * ChunkWidth;
				MapTileData[] tileBuffer = ArrayPool<MapTileData>.Shared.Rent(tileCount);
				byte[] runBuffer = ArrayPool<byte>.Shared.Rent(DenseChunkBytes);
				try
				{
					Span<MapTileData> tiles = tileBuffer.AsSpan(0, tileCount);
					Span<byte> runs = runBuffer.AsSpan(0, DenseChunkBytes);
					for (int left = 0; left < width; left += ChunkWidth)
					{
						if (!window.ContainsLocal(left, 0))
							continue;
						long globalX = window.ToGlobalX(left);
						// Main.Map 是有限投影。重生换窗或 section 未到时，零亮度不代表玩家撤销了探索。
						for (int top = 0; top < height; top += ChunkHeight)
						{
							ChunkCoord coord = _geometry.GetChunkCoord(globalX, top);
							MapChunk stored = _tiles.GetValueOrDefault(coord, MapChunk.Empty);
							stored.Materialize().CopyTiles(tiles.Slice(top * ChunkWidth, ChunkArea));
						}

						// 保持原投影按 X、再按 Y 的类型映射记录顺序。
						for (int x = left, right = left + ChunkWidth; x < right; x++)
						{
							for (int y = 0, key = x - left; y < height; y++, key += ChunkWidth)
							{
								MapTile tile = map[x, y];
								if (tile.Light == 0)
									continue;
								tiles[key] = new MapTileData(tile.Type, tile.Light, tile.Color);
								if (tile.Type >= first && tile.Type < entries.Length)
									_typeMappings.TryAdd(tile.Type, entries[tile.Type]);
							}
						}

						for (int top = 0; top < height; top += ChunkHeight)
						{
							ChunkCoord coord = _geometry.GetChunkCoord(globalX, top);
							MapChunk previous = _tiles.GetValueOrDefault(coord, MapChunk.Empty);
							MapChunk chunk = previous.Update(tiles.Slice(top * ChunkWidth, ChunkArea), runs);
							if (chunk == previous)
								continue;
							if (chunk == MapChunk.Empty)
								_tiles.Remove(coord);
							else
								_tiles[coord] = chunk;
						}
					}
				}
				finally
				{
					ArrayPool<byte>.Shared.Return(runBuffer);
					ArrayPool<MapTileData>.Shared.Return(tileBuffer);
				}
			}
			// 后台人物保存可能落在切换布局与恢复 Main.Map 之间。
			_movingProjection = beforeMove;
		}
	}

	/// <summary>
	/// 投影可用性判定：地图未启用、未初始化、或窗口比地图大时都不能读写。
	/// 所有对 Main.Map 的索引访问必须先过这一关。
	/// </summary>
	private bool TryGetMapProjection(ActiveWindow window, out int width, out int height)
	{
		width = 0;
		height = 0;
		if (Main.Map == null || (!CanUseInfiniteMap() &&
			!(ReferenceEquals(window, _disconnectMap?.Layout) && IsDisconnectMap(Main.Map))))
		{
			return false;
		}

		if (window.Width <= 0 || window.Height <= 0 || window.Width > Main.Map.MaxWidth || window.Height > Main.Map.MaxHeight || window.Width > Main.maxTilesX || window.Height > Main.maxTilesY)
		{
			return false;
		}

		width = window.Width;
		height = window.Height;
		return true;
	}

	internal void RestoreCurrentWindow(ActiveWindow window, bool alreadyCleared = false)
	{
		lock (_projectionLock)
		{
			if (TryGetMapProjection(window, out int width, out int height))
			{
				WorldMap map = Main.Map!;
				if (!window.IsContiguous && Mod.Logger.IsDebugEnabled)
					Mod.Logger.Debug($"Player map projection (empty slots are unmapped): [{string.Join(",", window.Columns.ToArray())}]");
				if (!alreadyCleared)
					ClearWindowMap(width, height);
				for (int left = 0; left < width; left += ChunkWidth)
				{
					if (!window.ContainsLocal(left, 0))
						continue;
					long globalX = window.ToGlobalX(left);
					for (int top = 0; top < height; top += ChunkHeight)
					{
						ChunkCoord coord = _geometry.GetChunkCoord(globalX, top);
						if (!_tiles.TryGetValue(coord, out MapChunk? chunk))
							continue;
						MapChunk active = chunk.Materialize();
						if (active != chunk)
							_tiles[coord] = active;
						active.Restore(map, (left, top, Math.Min(height - top, ChunkHeight)));
					}
				}
			}
			_movingProjection = false;
		}
	}

	private void WorldMapLoadDetour(WorldMapLoadOrig orig, WorldMap self)
	{
		lock (_projectionLock)
		{
			_disconnectMap = null;
			bool infiniteMap = CanUseInfiniteMap();
			bool probeBeforeLayout = !infiniteMap && Main.netMode == NetmodeID.MultiplayerClient && Main.mapEnabled && !string.IsNullOrEmpty(Main.playerPathName);
			string? mapPath = infiniteMap || probeBeforeLayout ? GetMapPath() : null;
			bool infiniteSignature = false;
			// 首次进服时 WorldMap.Load 早于服务端布局。先识别文件，布局到达后再投影。
			if (mapPath != null && (probeBeforeLayout || _deferredMapReadPath == mapPath))
			{
				try
				{
					bool cloud = Main.ActivePlayerFileData.IsCloudSave;
					if (FileUtilities.Exists(mapPath, cloud))
					{
						byte[] signature = new byte[sizeof(int)];
						FileUtilities.Read(mapPath, signature, signature.Length, cloud);
						infiniteSignature = BitConverter.ToInt32(signature) == FileMagic;
					}
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
				{
					_deferredMapReadPath = mapPath;
					Mod.Logger.Warn($"Deferring player map load '{mapPath}': {exception.Message}");
					return;
				}
				infiniteMap |= infiniteSignature;
			}
			if (!infiniteMap)
			{
				orig(self);
				if (mapPath != null)
					_deferredMapReadPath = null;
				return;
			}

			_movingProjection = false;
			Lighting.Clear();
			_tiles.Clear();
			_typeMappings.Clear();
			self.Clear();
			if (TryLoadMapFile(mapPath!, MapPayloadKind, out Dictionary<ChunkCoord, MapChunk> loadedTiles))
			{
				string typePath = Path.ChangeExtension(mapPath!, TMapExtension);
				if (TryLoadTypeMappings(typePath, out Dictionary<ushort, MapTypeMapping> mappings))
				{
					ApplyTypeMappings(loadedTiles, mappings);
				}
				else if (FileUtilities.Exists(typePath, Main.ActivePlayerFileData.IsCloudSave))
				{
					// 缺少可选类型表时沿用原始编号。已有类型表读失败时，禁止用空映射覆盖并等待主线程重读。
					_deferredMapReadPath = mapPath;
					return;
				}

				foreach ((ChunkCoord coord, MapChunk chunk) in loadedTiles)
				{
					if (chunk != null)
					{
						_tiles[coord] = chunk;
					}
				}
			}
			else if (infiniteSignature || FileUtilities.Exists(mapPath!, Main.ActivePlayerFileData.IsCloudSave))
			{
				_deferredMapReadPath = mapPath;
				return;
			}
			_deferredMapReadPath = null;

			InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
			if (world.TryGetWindowState(out InfiniteWorldWindowSyncState state, refreshBoundaryCoverage: false) && state.Initialized)
				RestoreCurrentWindow(state.Layout!, alreadyCleared: true);
		}
		Main.clearMap = true;
		Main.loadMap = true;
		Main.loadMapLock = true;
		Main.refreshMap = false;
	}

	private void WorldMapSaveDetour(WorldMapSaveOrig orig, WorldMap self)
	{
		long started = Stopwatch.GetTimestamp();
		ActiveWindow? capturedWindow = null;
		KeyValuePair<ChunkCoord, MapChunk>[]? mapChunks = null;
		byte[]? typePayload = null;
		string? mapPath = null;
		bool forwardToVanilla = false;
		lock (_projectionLock)
		{
			bool disconnect = IsDisconnectMap(self);
			if (_deferredMapReadPath is string deferredPath && !string.IsNullOrEmpty(Main.playerPathName) && GetMapPath() == deferredPath)
			{
				// Save 可从后台调用，重试加载需要在主线程恢复地图投影。
				if (Main.mapEnabled && !_mapReadRetryQueued)
				{
					_mapReadRetryQueued = true;
					Main.QueueMainThreadAction(() =>
					{
						lock (_projectionLock)
						{
							_mapReadRetryQueued = false;
							if (Main.mapEnabled && _deferredMapReadPath == deferredPath && Main.Map == self && !string.IsNullOrEmpty(Main.playerPathName) && GetMapPath() == deferredPath)
								self.Load();
						}
					});
				}
			}
			else if (disconnect || CanUseInfiniteMap())
			{
				mapPath = GetMapPath();
				InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
				if (!_movingProjection && disconnect)
					capturedWindow = _disconnectMap?.Layout;
				else if (!_movingProjection && world.TryGetWindowState(out InfiniteWorldWindowSyncState state, refreshBoundaryCoverage: false) && state.Initialized)
					capturedWindow = state.Layout;
				if (capturedWindow != null)
					CaptureCurrentWindow(capturedWindow, beforeMove: false);
				mapChunks = _tiles.ToArray();
				typePayload = CreateTypeMappingPayload();
			}
			else
			{
				forwardToVanilla = true;
			}
		}
		if (forwardToVanilla)
			orig(self);
		else if (mapPath != null)
		{
			try
			{
				int typeLength = typePayload!.Length;
				if (typeLength > MaxTypeBytes)
					throw new InvalidDataException($"Infinite map type data exceeds the v2 uncompressed limit of {MaxTypeBytes} bytes.");
				byte[] compressedTypes = Compress(typePayload);
				if (compressedTypes.Length > MaxTypeBytes)
					throw new InvalidDataException($"Infinite map type data exceeds the v2 compressed limit of {MaxTypeBytes} bytes.");

				byte[] typeFile = CreateTypeFile(compressedTypes, typeLength);
				string typePath = Path.ChangeExtension(mapPath, TMapExtension);
				if (Main.ActivePlayerFileData.IsCloudSave && SocialAPI.Cloud != null)
				{
					using MemoryStream stream = new();
					WriteMapFile(stream, mapChunks!);
					bool savedMap = SocialAPI.Cloud.Write(mapPath, stream.GetBuffer(), (int)stream.Length);
					if (!savedMap)
						throw new IOException("Cloud storage rejected the infinite player map.");
					bool savedTypes = SocialAPI.Cloud.Write(typePath, typeFile, typeFile.Length);
					if (!savedTypes)
						throw new IOException("Cloud storage rejected the infinite map type data.");
				}
				else
				{
					WriteLocalMap(mapPath, (mapChunks!, typeFile));
				}
				ReleaseInactiveMapTiles(mapChunks!, capturedWindow);
				Mod.Logger.Debug($"Player map: {mapChunks!.Length} chunks in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
			}
			catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
			{
				Mod.Logger.Error($"Could not save infinite player map '{mapPath}': {exception.Message}");
			}
		}
	}

	private void WriteLocalMap(string mapPath, (KeyValuePair<ChunkCoord, MapChunk>[] Chunks, byte[] Types) snapshot)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(mapPath)!);
		string typePath = Path.ChangeExtension(mapPath, TMapExtension);
		string suffix = "." + Guid.NewGuid().ToString("N") + ".tmp";
		string mapTemp = mapPath + suffix;
		string typeTemp = typePath + suffix;
		string backup = typeTemp + ".bak";
		try
		{
			using (FileStream stream = new(mapTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
				WriteMapFile(stream, snapshot.Chunks);
			using (FileStream stream = new(typeTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
				stream.Write(snapshot.Types);

			// 两个文件无法一起原子替换。只备份较小的类型表，地图发布失败时恢复上一对文件。
			lock (_localMapCommitLock)
			{
				bool hadTypes = File.Exists(typePath);
				if (hadTypes)
					File.Replace(typeTemp, typePath, backup);
				else
					File.Move(typeTemp, typePath);
				try
				{
					File.Move(mapTemp, mapPath, overwrite: true);
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
				{
					if (hadTypes)
						File.Move(backup, typePath, overwrite: true);
					else
						File.Delete(typePath);
					throw;
				}
				if (hadTypes)
					File.Delete(backup);
			}
		}
		finally
		{
			File.Delete(mapTemp);
			File.Delete(typeTemp);
		}
	}

	private void ReleaseInactiveMapTiles(KeyValuePair<ChunkCoord, MapChunk>[] snapshot, ActiveWindow? window)
	{
		// 压缩期间可能已切换布局或更新投影，只能收回仍与保存快照相同的副本。
		lock (_projectionLock)
		{
			foreach ((ChunkCoord coord, MapChunk saved) in snapshot)
			{
				if (window != null && window.ContainsGlobal(_geometry.GetChunkStartX(coord), _geometry.GetChunkStartY(coord)))
					continue;
				if (_tiles.GetValueOrDefault(coord) == saved)
					_tiles[coord] = saved.CompressedOnly;
			}
		}
	}

	private bool IsDisconnectMap(WorldMap self)
	{
		return _disconnectMap is { } saved && Main.gameMenu && Main.netMode == NetmodeID.SinglePlayer &&
			Main.mapEnabled && Main.Map == self &&
			saved.Map.TryGetTarget(out WorldMap? previous) && previous == self &&
			Main.ActiveWorldFileData?.UniqueId == saved.World &&
			Main.ActivePlayerFileData?.IsCloudSave == saved.Cloud &&
			!string.IsNullOrEmpty(Main.playerPathName) && GetMapPath() == saved.Path;
	}

	private bool CanUseInfiniteMap()
	{
		return !Main.dedServ && Main.mapEnabled && ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld && !string.IsNullOrEmpty(Main.playerPathName);
	}

	private static string GetMapPath()
	{
		string directory = Main.playerPathName.Substring(0, Main.playerPathName.Length - 4) + Path.DirectorySeparatorChar;
		return Main.ActiveWorldFileData.UseGuidAsMapName
			? directory + Main.ActiveWorldFileData.UniqueId + ".map"
			: directory + Main.worldID + ".map";
	}

	private static void ClearWindowMap(int width, int height)
	{
		WorldMap map = Main.Map!;
		if (map.MaxWidth == width && map.MaxHeight == height)
		{
			map.Clear();
		}
		else
		{
			MapTile empty = default;
			for (int x = 0; x < width; x++)
			{
				for (int y = 0; y < height; y++)
					map.SetTile(x, y, ref empty);
			}
		}
	}

	private void WriteHeader(BinaryWriter writer, string kind)
	{
		writer.Write(FileMagic);
		writer.Write(FileMarker);
		writer.Write(kind == MapPayloadKind ? ChunkedMapVersion : DeflateVersion);
		writer.Write(kind);
		writer.Write(Main.worldID);
		writer.Write(Main.ActiveWorldFileData.UniqueId.ToByteArray());
		writer.Write(_geometry.Width);
		writer.Write(_geometry.Height);
	}

	private byte[] CreateTypeFile(byte[] compressedTypes, int typeLength)
	{
		using MemoryStream stream = new();
		using BinaryWriter writer = new(stream);
		WriteHeader(writer, TMapPayloadKind);
		writer.Write((long)typeLength);
		writer.Write((long)compressedTypes.Length);
		writer.Write(compressedTypes);
		writer.Flush();
		return stream.ToArray();
	}

	private bool TryLoadMapFile(string path, string expectedPayloadKind, out Dictionary<ChunkCoord, MapChunk> tiles)
	{
		Dictionary<ChunkCoord, MapChunk> loaded = new();
		bool success = TryReadPayload(path, expectedPayloadKind, out _, (reader, length, version) =>
		{
			int chunkCount = reader.ReadInt32();
			bool packed = version == ChunkedMapVersion;
			int headerBytes = packed ? PackedHeaderBytes : ChunkHeaderBytes;
			int runBytes = packed ? PackedRunBytes : RunBytes;
			long remaining = length - sizeof(int);
			if (remaining < 0 || chunkCount < 0 || chunkCount > remaining / headerBytes)
				throw new InvalidDataException("Invalid infinite map chunk count.");

			byte[] buffer = ArrayPool<byte>.Shared.Rent(packed ? PackingBufferBytes : MaxRunBytes);
			try
			{
				for (int i = 0; i < chunkCount; i++)
				{
					if (remaining < headerBytes)
						throw new InvalidDataException("Incomplete infinite map chunk header.");
					ChunkCoord coord = new(reader.ReadInt64(), reader.ReadInt32());
					int runCount = reader.ReadInt32();
					remaining -= headerBytes;
					if (runCount < 0 || runCount > ChunkArea || runCount > remaining / runBytes)
						throw new InvalidDataException("Invalid infinite map run count.");
					int bytes = runCount * runBytes;
					MapChunk chunk;
					if (packed)
					{
						int compressed = reader.ReadInt32();
						if (runCount == 0 || compressed <= 0 || compressed > MaxRunBytes || loaded.ContainsKey(coord))
							throw new InvalidDataException("Invalid packed infinite map chunk.");
						chunk = MapChunk.Decode(new PackedChunk(runCount, ReadExactly(reader, compressed)), (buffer, false));
					}
					else
					{
						Span<byte> runs = buffer.AsSpan(0, bytes);
						reader.BaseStream.ReadExactly(runs);
						chunk = MapChunk.Read(runs);
					}
					if (chunk != MapChunk.Empty)
						loaded[coord] = chunk;
					remaining -= bytes;
				}
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}

			if (remaining != 0 || reader.BaseStream.ReadByte() != -1)
				throw new InvalidDataException("Infinite map payload does not match its declared length.");
		});
		if (!success)
			loaded.Clear();
		tiles = loaded;
		return success;
	}

	private bool TryLoadTypeMappings(string path, out Dictionary<ushort, MapTypeMapping> mappings)
	{
		mappings = new Dictionary<ushort, MapTypeMapping>();
		if (!TryReadPayload(path, TMapPayloadKind, out byte[] payload))
		{
			return false;
		}

		try
		{
			using MemoryStream stream = new(payload, writable: false);
			using BinaryReader reader = new(stream);
			int count = reader.ReadInt32();
			if (count < 0 || count > ushort.MaxValue)
			{
				throw new InvalidDataException("Invalid infinite tmap mapping count.");
			}

			for (int i = 0; i < count; i++)
			{
				ushort entry = reader.ReadUInt16();
				bool isTile = reader.ReadBoolean();
				string modName = reader.ReadString();
				string name = reader.ReadString();
				ushort option = reader.ReadUInt16();
				mappings[entry] = new MapTypeMapping(isTile, modName, name, option);
			}

			if (stream.Position != stream.Length)
			{
				throw new InvalidDataException("Infinite tmap payload has trailing data.");
			}

			return true;
		}
		catch (Exception exception)
		{
			mappings.Clear();
			Mod.Logger.Warn($"Ignoring corrupted infinite tmap '{path}': {exception.Message}");
			return false;
		}
	}

	private bool TryReadPayload(string path, string expectedPayloadKind, out byte[] payload, Action<BinaryReader, long, int>? readPayload = null)
	{
		payload = Array.Empty<byte>();
		bool isCloudSave = Main.ActivePlayerFileData.IsCloudSave;
		if (!FileUtilities.Exists(path, isCloudSave))
		{
			return false;
		}

		try
		{
			using Stream stream = isCloudSave && SocialAPI.Cloud != null
				? new MemoryStream(FileUtilities.ReadAllBytes(path, isCloudSave), writable: false)
				: new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			using BinaryReader reader = new(stream);
			if (reader.ReadInt32() != FileMagic || reader.ReadString() != FileMarker)
				throw new InvalidDataException("Invalid infinite player map signature.");
			int version = reader.ReadInt32();
			bool chunked = version == ChunkedMapVersion && expectedPayloadKind == MapPayloadKind;
			if ((!chunked && version != DeflateVersion) || reader.ReadString() != expectedPayloadKind || reader.ReadInt32() != Main.worldID)
			{
				throw new InvalidDataException("File is not an infinite player map for the active world.");
			}

			if (new Guid(ReadExactly(reader, 16)) != Main.ActiveWorldFileData.UniqueId || reader.ReadInt32() != _geometry.Width || reader.ReadInt32() != _geometry.Height)
			{
				throw new InvalidDataException("Infinite player map identity or chunk geometry does not match the active world.");
			}

			long uncompressedLength = reader.ReadInt64();
			long compressedLength = reader.ReadInt64();
			long limit = expectedPayloadKind == MapPayloadKind ? MaxMapBytes : MaxTypeBytes;
			if (uncompressedLength < 0 || uncompressedLength > limit || compressedLength < 0 || compressedLength > limit || compressedLength != stream.Length - stream.Position)
			{
				throw new InvalidDataException("Infinite player map payload lengths are invalid.");
			}

			if (readPayload == null)
				payload = Decompress(ReadExactly(reader, (int)compressedLength), (int)uncompressedLength);
			else if (chunked)
				readPayload(reader, uncompressedLength, version);
			else
			{
				using DeflateStream deflate = new(stream, CompressionMode.Decompress);
				using BufferedStream buffered = new(deflate);
				using BinaryReader payloadReader = new(buffered);
				readPayload(payloadReader, uncompressedLength, version);
			}
			return true;
		}
		catch (Exception exception)
		{
			Mod.Logger.Warn($"Ignoring infinite map file '{path}': {exception.Message}");
			return false;
		}
	}

	private void WriteMapFile(Stream stream, KeyValuePair<ChunkCoord, MapChunk>[] chunks)
	{
		long length = sizeof(int) + (long)chunks.Length * PackedHeaderBytes;
		long compressedLength = length;
		PackedChunk[] packed = new PackedChunk[chunks.Length];
		byte[] buffer = ArrayPool<byte>.Shared.Rent(PackingBufferBytes);
		try
		{
			for (int i = 0; i < chunks.Length; i++)
			{
				PackedChunk chunk = chunks[i].Value.Pack(buffer);
				length += chunk.RunCount * PackedRunBytes;
				compressedLength += chunk.Data.Length;
				if (length > MaxMapBytes || compressedLength > MaxMapBytes)
					throw new InvalidDataException($"Infinite map exceeds the size limit of {MaxMapBytes} bytes.");
				packed[i] = chunk;
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(buffer);
		}

		using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
		WriteHeader(writer, MapPayloadKind);
		writer.Write(length);
		writer.Write(compressedLength);
		// tML 云接口使用单个 byte[] 和 int 长度，本地文件不受此限制。
		if (stream is MemoryStream cloud)
		{
			long size = stream.Position + compressedLength;
			if (size > Array.MaxLength)
				throw new InvalidDataException("Compressed map exceeds the cloud API buffer limit. Move this player to local storage.");
			cloud.Capacity = (int)size;
		}
		writer.Write(chunks.Length);
		for (int i = 0; i < chunks.Length; i++)
		{
			writer.Write(chunks[i].Key.X);
			writer.Write(chunks[i].Key.Y);
			writer.Write(packed[i].RunCount);
			writer.Write(packed[i].Data.Length);
			writer.Write(packed[i].Data);
		}
		writer.Flush();
	}

	private static (int First, MapTypeMapping[] Entries) BuildMapRegistry()
	{
		// MapLoader.FinishSetup 将所有模组地图选项连续追加在原版色表之后。基号为零表示没有地图条目。
		// 探索记录可能早于当前方块，且实际显示的也可能是墙、液体或天空，不能从 Main.tile 反推。
		MapTypeMapping[] entries = new MapTypeMapping[MapHelper.LookupCount()];
		for (int i = TileID.Count; i < MapHelper.tileLookup.Length; i++)
		{
			ushort entry = MapHelper.tileLookup[i];
			if (entry != 0 && entry < entries.Length && TileLoader.GetTile(i) is ModTile tile)
				entries[entry] = new MapTypeMapping(true, tile.Mod.Name, tile.Name, 0);
		}
		for (int i = WallID.Count; i < MapHelper.wallLookup.Length; i++)
		{
			ushort entry = MapHelper.wallLookup[i];
			if (entry != 0 && entry < entries.Length && WallLoader.GetWall(i) is ModWall wall)
				entries[entry] = new MapTypeMapping(false, wall.Mod.Name, wall.Name, 0);
		}

		int first = 0;
		while (first < entries.Length && entries[first].ModName == null)
			first++;
		for (int i = first + 1; i < entries.Length; i++)
		{
			if (entries[i].ModName == null)
				entries[i] = entries[i - 1] with { Option = (ushort)(entries[i - 1].Option + 1) };
		}
		return (first, entries);
	}

	private byte[] CreateTypeMappingPayload()
	{
		using MemoryStream stream = new();
		using BinaryWriter writer = new(stream);
		writer.Write(_typeMappings.Count);
		foreach ((ushort entry, MapTypeMapping mapping) in _typeMappings)
		{
			writer.Write(entry);
			writer.Write(mapping.IsTile);
			writer.Write(mapping.ModName);
			writer.Write(mapping.Name);
			writer.Write(mapping.Option);
		}

		writer.Flush();
		return stream.ToArray();
	}

	private void ApplyTypeMappings(Dictionary<ChunkCoord, MapChunk> tiles, Dictionary<ushort, MapTypeMapping> mappings)
	{
		if (mappings.Count != 0)
		{
			(int first, MapTypeMapping[] entries) = _mapRegistry ??= BuildMapRegistry();
			ushort[] types = new ushort[ushort.MaxValue + 1];
			for (int i = 0; i < types.Length; i++)
				types[i] = (ushort)i;

			bool remap = false;
			foreach ((ushort entry, MapTypeMapping mapping) in mappings)
			{
				// 原版颜色不经过模组表，即使旧档曾把它们错误地登记为占位物。
				if (entry < first)
					continue;

				ushort baseEntry = 0;
				if (mapping.IsTile && ModContent.TryFind<ModTile>(mapping.ModName, mapping.Name, out ModTile modTile))
					baseEntry = MapHelper.tileLookup[modTile.Type];
				else if (!mapping.IsTile && ModContent.TryFind<ModWall>(mapping.ModName, mapping.Name, out ModWall modWall))
					baseEntry = MapHelper.wallLookup[modWall.Type];

				ushort target = 0;
				if (baseEntry >= first && baseEntry < entries.Length)
				{
					// 与 MapIO 一致：选项已移除时使用本项的默认色，不能越界到下一种方块或墙。
					int candidate = baseEntry + mapping.Option;
					target = candidate < entries.Length && entries[candidate].Option == mapping.Option ? (ushort)candidate : baseEntry;
					_typeMappings.TryAdd(target, entries[target]);
				}
				types[entry] = target;
				remap |= types[entry] != entry;
			}

			if (remap)
			{
				foreach ((ChunkCoord coord, MapChunk chunk) in tiles)
				{
					MapChunk decoded = chunk.Materialize();
					MapChunk mapped = decoded.RemapTypes(types);
					if (mapped != decoded)
						tiles[coord] = mapped;
				}
			}
		}
	}

	private static byte[] ReadExactly(BinaryReader reader, int length)
	{
		byte[] bytes = reader.ReadBytes(length);
		if (bytes.Length != length)
		{
			throw new EndOfStreamException();
		}

		return bytes;
	}

	private static byte[] Compress(byte[] payload)
	{
		using MemoryStream stream = new();
		using (DeflateStream deflate = new(stream, CompressionLevel.Optimal, leaveOpen: true))
		{
			deflate.Write(payload, 0, payload.Length);
		}

		return stream.ToArray();
	}

	private static byte[] Decompress(byte[] compressedPayload, int expectedLength)
	{
		byte[] payload = new byte[expectedLength];
		using MemoryStream input = new(compressedPayload, writable: false);
		using DeflateStream deflate = new(input, CompressionMode.Decompress);
		int offset = 0;
		while (offset < payload.Length)
		{
			int read = deflate.Read(payload, offset, payload.Length - offset);
			if (read == 0)
			{
				throw new InvalidDataException("Infinite map payload ended before its declared length.");
			}

			offset += read;
		}

		if (deflate.ReadByte() != -1)
		{
			throw new InvalidDataException("Infinite map payload exceeds its declared length.");
		}

		return payload;
	}
}
