using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Text;
using System.Threading;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.Systems;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>
/// 将 <see cref="ChunkData"/> 与 `.twld` 中的 <see cref="TagCompound"/> 互相转换。
/// </summary>
public static class ChunkSerializer
{
    private const int LegacyLiquidFormat = 3;
    private const int WideLiquidFormat = 4;
    private const int ChunkFormatVersion = 5;
    // 四级标头、带帧和颜色的图格、宽墙与颜色、液量与宽ID、两字节重复数。
    private const int MaxTileRecordBytes = 4 + 7 + 3 + 3 + 2;
    private const int MetadataRunSize = sizeof(short) + sizeof(byte);
    private const int MaxMetadataRun = byte.MaxValue + 1;
    private const byte LiquidMask = 0x18;
    private const byte WaterPayload = 0x08;
    private const byte ByteLiquidPayload = 0x10;
    private const byte WideLiquidPayload = 0x18;
    private const byte LegacyShimmer = 0x80;
    private const string InactiveTileMapKey = "inactiveTileMap";
    private const string VanillaFramesKey = "tileFrameImportant";
    private const string ChunkChecksumKey = "checksum";

    private static readonly string[] MetadataPlanes = ["wallFrames", "tileFrameState", "inactiveTypes", "tileFrameXorX", "tileFrameXorY"];
    private const int TilePlaneOverhead = 1024;

    // 每次世界快照独享。合批规则与实际写入使用同一快照；可缓存的平面只涉及原版类型。
    internal sealed class ExportBatch
    {
        internal readonly bool[] Batching = (bool[])TileID.Sets.AllowsSaveCompressionBatching.Clone();
        internal readonly byte[] BatchingKey = new byte[(TileID.Count + 7) / 8];
        internal readonly List<PlaneCandidate> Candidates = new();
        internal long TileTicks;
        internal long ChecksumTicks;
        internal int Hits;

        internal ExportBatch()
        {
            BitArray rules = new(Batching) { Length = TileID.Count };
            rules.CopyTo(BatchingKey, 0);
        }
    }

    internal readonly record struct PlaneCandidate(ChunkData Chunk, TagCompound Encoded, TagCompound? Previous, int Bytes);

    public static TagCompound SaveTag(ChunkData chunk) => SaveTag(chunk, null);

    internal static TagCompound SaveTag(ChunkData chunk, ExportBatch? batch)
    {
        List<TagCompound> chests = new(chunk.Chests.Count);
        foreach (StoredChest chest in chunk.Chests)
        {
            List<TagCompound> items = new(chest.Items.Length);
            for (int i = 0; i < chest.Items.Length; i++)
            {
                TagCompound? item = chest.Items[i];
                if (item == null || item.Count == 0)
                {
                    continue;
                }

                TagCompound itemTag = (TagCompound)item.Clone();
                itemTag["slot"] = (short)i;
                items.Add(itemTag);
            }

            TagCompound chestTag = new()
            {
                ["globalX"] = chest.GlobalX,
                ["y"] = chest.Y,
                ["name"] = chest.Name
            };
            if (items.Count != 0)
            {
                chestTag["items"] = items;
            }

            chests.Add(chestTag);
        }

        List<TagCompound> signs = new(chunk.Signs.Count);
        foreach (StoredSign sign in chunk.Signs)
        {
            signs.Add(new TagCompound
            {
                ["globalX"] = sign.GlobalX,
                ["y"] = sign.Y,
                ["text"] = sign.Text
            });
        }

        List<TagCompound> pressurePlates = new(chunk.PressurePlates.Count);
        foreach (GlobalTilePosition pressurePlate in chunk.PressurePlates)
        {
            pressurePlates.Add(new TagCompound
            {
                ["globalX"] = pressurePlate.X,
                ["y"] = pressurePlate.Y
            });
        }

        byte[] liquidData;
        if (chunk.Liquids.Count == 0)
        {
            liquidData = [];
        }
        else
        {
            using MemoryStream stream = new();
            using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
            long chunkStartX = chunk.Coord.X * chunk.Width;
            int chunkStartY = chunk.Coord.Y * chunk.Height;
            writer.Write(chunk.Liquids.Count);
            foreach (StoredLiquid liquid in chunk.Liquids)
            {
                WriteChunkPosition(writer, chunk, chunkStartX, chunkStartY, liquid.GlobalX, liquid.Y);
                if (liquid.Kill < short.MinValue || liquid.Kill > short.MaxValue)
                {
                    throw new InvalidDataException("Stored liquid kill value is out of range.");
                }

                if (liquid.Delay < byte.MinValue || liquid.Delay > byte.MaxValue)
                {
                    throw new InvalidDataException("Stored liquid delay value is out of range.");
                }

                writer.Write((short)liquid.Kill);
                writer.Write((byte)liquid.Delay);
                writer.Write(liquid.Deferred);
            }

            liquidData = stream.ToArray();
        }

        byte[] liquidBufferData;
        if (chunk.LiquidBuffers.Count == 0)
        {
            liquidBufferData = [];
        }
        else
        {
            using MemoryStream stream = new();
            using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
            long chunkStartX = chunk.Coord.X * chunk.Width;
            int chunkStartY = chunk.Coord.Y * chunk.Height;
            writer.Write(chunk.LiquidBuffers.Count);
            foreach (StoredLiquidBuffer liquidBuffer in chunk.LiquidBuffers)
            {
                WriteChunkPosition(writer, chunk, chunkStartX, chunkStartY, liquidBuffer.GlobalX, liquidBuffer.Y);
            }

            liquidBufferData = stream.ToArray();
        }

        byte[] tileEntityData = WriteTileData(chunk, chunk.TileEntities);
        byte[] modContainerData = WriteTileData(chunk, chunk.ModContainers);

        // 与WorldFile的importance表一致。RLE和帧补充平面共用写入时的快照。
        BitArray vanillaFrames = new(TileID.Count);
        for (int type = 0; type < TileID.Count; type++) vanillaFrames[type] = Main.tileFrameImportant[type];
        byte[] packedFrames = new byte[(TileID.Count + 7) / 8];
        vanillaFrames.CopyTo(packedFrames, 0);
        TagCompound? previous = Volatile.Read(ref chunk.StoredTilePlanes);
        TagCompound? cached = previous;
        if (cached != null && (batch == null || chunk.ModTiles.Count != 0 ||
            !packedFrames.AsSpan().SequenceEqual(cached.GetByteArray(VanillaFramesKey)) ||
            !batch.BatchingKey.AsSpan().SequenceEqual(cached.GetByteArray("batching")))) cached = null;
        TagCompound chunkTag = new()
        {
            ["coordX"] = chunk.Coord.X,
            ["coordY"] = chunk.Coord.Y,
            ["width"] = chunk.Width,
            ["height"] = chunk.Height,
            ["generated"] = chunk.Generated,
            ["generationStage"] = (int)chunk.GenerationStage,
            ["generatorVersion"] = chunk.GeneratorVersion,
            ["heightTopNonAir"] = WriteIntArray(chunk.HeightTopNonAir),
            ["heightTopSolid"] = WriteIntArray(chunk.HeightTopSolid),
            ["biomeMap"] = chunk.ExportBiomes(),
            ["chunkFormatVersion"] = ChunkFormatVersion,
            [VanillaFramesKey] = packedFrames
        };
        long started = Stopwatch.GetTimestamp();
        chunkTag["tiles"] = cached == null
            ? WriteTilesToBytes(chunk, (vanillaFrames, batch?.Batching ?? TileID.Sets.AllowsSaveCompressionBatching))
            : (byte[])cached.GetByteArray("tiles").Clone();
        if (batch != null) batch.TileTicks += Stopwatch.GetTimestamp() - started;
        if (chunk.StructureOrigins.Count != 0)
        {
            List<TagCompound> origins = new(chunk.StructureOrigins.Count);
            foreach (var origin in chunk.StructureOrigins)
            {
                origins.Add(new TagCompound
                {
                    ["type"] = (int)origin.Type,
                    ["originX"] = origin.OriginX,
                    ["originY"] = origin.OriginY,
                    ["width"] = origin.Width,
                    ["height"] = origin.Height,
                    ["seedHash"] = origin.SeedHash
                });
            }
            chunkTag["structureOrigins"] = origins;
        }

        if (chunk.StructureReferences.Count != 0)
        {
            List<TagCompound> refs = new(chunk.StructureReferences.Count);
            foreach (var r in chunk.StructureReferences)
            {
                refs.Add(new TagCompound
                {
                    ["type"] = (int)r.Type,
                    ["originChunkX"] = r.OriginChunkX,
                    ["originX"] = r.OriginX
                });
            }
            chunkTag["structureReferences"] = refs;
        }

        if (chests.Count != 0)
        {
            chunkTag["chests"] = chests;
        }

        if (signs.Count != 0)
        {
            chunkTag["signs"] = signs;
        }

        if (tileEntityData.Length != 0)
        {
            chunkTag["tileEntityData"] = tileEntityData;
        }

        if (pressurePlates.Count != 0)
        {
            chunkTag["pressurePlates"] = pressurePlates;
        }

        if (chunk.Npcs.Count != 0)
        {
            chunkTag["npcs"] = new List<TagCompound>(chunk.Npcs);
        }

        if (modContainerData.Length != 0)
        {
            chunkTag["modContainerData"] = modContainerData;
        }

        if (liquidData.Length != 0)
        {
            chunkTag["liquidData"] = liquidData;
        }

        if (liquidBufferData.Length != 0)
        {
            chunkTag["liquidBufferData"] = liquidBufferData;
        }

        // 只复用存储私有的图格平面。嵌套模组标签与箱子等载荷可能和Load的副本共享，仍从当前数据导出。
        started = Stopwatch.GetTimestamp();
        if (cached == null)
        {
            WriteMetadata(chunk, (chunkTag, vanillaFrames));
            if (batch != null && chunk.TilePlaneBudget > 0 && !chunkTag.ContainsKey("modTileData") && !chunkTag.ContainsKey(InactiveTileMapKey))
            {
                int bytes = TilePlaneOverhead + packedFrames.Length + batch.BatchingKey.Length + chunkTag.GetByteArray("tiles").Length;
                foreach (string key in MetadataPlanes)
                    if (chunkTag.TryGet(key, out byte[] plane)) bytes = checked(bytes + plane.Length);
                batch.Candidates.Add(new(chunk, chunkTag, previous, bytes));
            }
        }
        else
        {
            foreach (string key in MetadataPlanes)
                if (cached.TryGet(key, out byte[] plane)) chunkTag[key] = (byte[])plane.Clone();
            batch!.Hits++;
        }
        if (batch != null) batch.TileTicks += Stopwatch.GetTimestamp() - started;
        started = Stopwatch.GetTimestamp();
        chunkTag[ChunkChecksumKey] = ComputeTagChecksum(chunkTag);
        if (batch != null) batch.ChecksumTicks += Stopwatch.GetTimestamp() - started;
        return chunkTag;
    }

    internal static TagCompound CopyTilePlanes(TagCompound encoded, byte[] batchingKey)
    {
        TagCompound cache = new()
        {
            [VanillaFramesKey] = (byte[])encoded.GetByteArray(VanillaFramesKey).Clone(),
            ["batching"] = batchingKey,
            ["tiles"] = (byte[])encoded.GetByteArray("tiles").Clone()
        };
        foreach (string key in MetadataPlanes)
            if (encoded.TryGet(key, out byte[] plane)) cache[key] = (byte[])plane.Clone();
        return cache;
    }

    private static void WriteMetadata(ChunkData chunk, (TagCompound Tag, BitArray Frames) output)
    {
        (TagCompound chunkTag, BitArray vanillaFrames) = output;
        // 独立的可选平面保持v3主记录的RLE与字段语义。无墙的格子也可能有帧。
        byte[]? wallFrames = null;
        // 主记录省略非重要帧与空格底层类型。附加平面只在该字段与解码缺省值不同时出现。
        byte[]? frameState = null;
        short[]? frameX = null, frameY = null;
        short[]? inactiveTypes = null;
        Dictionary<ushort, TagCompound>? inactiveMap = null;
        List<StoredTileData>? modTiles = null;
        int cursor = 0;
        int count = checked(chunk.Width * chunk.Height);
        for (int x = 0; x < chunk.Width; x++)
        {
            for (int y = 0; y < chunk.Height; y++)
            {
                TileSnapshot tile = chunk[x, y];
                int index = x * chunk.Height + y;
                // 原版流只载原版层。已有逐格身份保留缺失模组的原名；尚未投影的块直接从快照捕获。
                bool modFrame = false;
                if ((tile.HasTile && tile.TileType >= TileID.Count) || tile.WallType >= WallID.Count)
                {
                    long globalX = chunk.Coord.X * chunk.Width + x;
                    int globalY = chunk.Coord.Y * chunk.Height + y;
                    while (cursor < chunk.ModTiles.Count && (chunk.ModTiles[cursor].GlobalX < globalX ||
                        chunk.ModTiles[cursor].GlobalX == globalX && chunk.ModTiles[cursor].Y < globalY)) cursor++;
                    TagCompound identity;
                    if (cursor < chunk.ModTiles.Count && chunk.ModTiles[cursor].GlobalX == globalX && chunk.ModTiles[cursor].Y == globalY)
                    {
                        identity = chunk.ModTiles[cursor++].Tag;
                    }
                    else
                    {
                        identity = VanillaPersistenceAdapter.SaveModTile(tile, null);
                        modTiles ??= new List<StoredTileData>(chunk.ModTiles);
                        modTiles.Add(new StoredTileData(globalX, globalY, identity));
                    }
                    modFrame = identity.TryGet("tile", out TagCompound entry) && entry.GetBool("frameImportant");
                }
                if (!tile.HasTile && tile.TileType >= TileID.Count && !(inactiveMap ??= new()).ContainsKey(tile.TileType))
                {
                    ModTile block = TileLoader.GetTile(tile.TileType) ?? throw new InvalidDataException($"Unknown tile type {tile.TileType}.");
                    inactiveMap.Add(tile.TileType, VanillaPersistenceAdapter.SaveBlockEntry(block, null));
                }
                ushort bits = tile.WallFrameBits;
                if (bits > 511) throw new InvalidDataException("Invalid packed wall frame.");
                if (bits != 0)
                {
                    wallFrames ??= new byte[checked(count * 2)];
                    wallFrames[2 * index] = (byte)bits;
                    wallFrames[2 * index + 1] = (byte)(bits >> 8);
                }
                if (tile.TileFrameNumber > 3) throw new InvalidDataException("Invalid tile metadata.");
                byte state = (byte)(tile.TileFrameNumber | (tile.CheckingLiquid ? 32 : 0));
                if (state != 0) (frameState ??= new byte[count])[index] = state;
                if (!tile.HasTile && tile.TileType != 0) (inactiveTypes ??= new short[count])[index] = unchecked((short)tile.TileType);
                bool vanilla = tile.HasTile && tile.TileType < TileID.Count;
                if (modFrame || vanilla && vanillaFrames[tile.TileType]) continue;
                short baseline = vanilla ? (short)-1 : (short)0;
                if (tile.FrameX != baseline) (frameX ??= new short[count])[index] = (short)(tile.FrameX ^ baseline);
                if (tile.FrameY != baseline) (frameY ??= new short[count])[index] = (short)(tile.FrameY ^ baseline);
            }
        }
        if (modTiles != null)
            modTiles.Sort(static (a, b) => a.GlobalX != b.GlobalX ? a.GlobalX.CompareTo(b.GlobalX) : a.Y.CompareTo(b.Y));
        if (modTiles != null || chunk.ModTiles.Count != 0) chunkTag["modTileData"] = WriteTileData(chunk, modTiles ?? chunk.ModTiles);
        if (inactiveMap != null) chunkTag[InactiveTileMapKey] = new List<TagCompound>(inactiveMap.Values);
        if (wallFrames != null) chunkTag["wallFrames"] = wallFrames;
        if (frameState != null) chunkTag["tileFrameState"] = frameState;
        if (inactiveTypes != null) chunkTag["inactiveTypes"] = WriteMetadataPlane(inactiveTypes);
        if (frameX != null) chunkTag["tileFrameXorX"] = WriteMetadataPlane(frameX);
        if (frameY != null) chunkTag["tileFrameXorY"] = WriteMetadataPlane(frameY);
    }

    public static ChunkData LoadTag(TagCompound tag)
    {
        int version = tag.ContainsKey("chunkFormatVersion") ? tag.GetInt("chunkFormatVersion") : -1;
        if (version is not (LegacyLiquidFormat or WideLiquidFormat or ChunkFormatVersion))
        {
            throw new InvalidDataException("Unsupported chunk format version.");
        }

        if (!tag.ContainsKey(ChunkChecksumKey) || tag.GetInt(ChunkChecksumKey) != ComputeTagChecksum(tag))
        {
            throw new InvalidDataException("Stored chunk checksum does not match its payload.");
        }

        ChunkData chunk = new(new ChunkCoord(tag.GetLong("coordX"), tag.GetInt("coordY")), tag.GetInt("width"), tag.GetInt("height"))
        {
            Generated = tag.GetBool("generated"),
            GenerationStage = (ChunkGenerationStage)tag.GetInt("generationStage"),
            GeneratorVersion = tag.GetInt("generatorVersion")
        };

        if (tag.ContainsKey("modTileData"))
            ReadTileData("modTileData", chunk.ModTiles);
        ReadTilesFromBytes(chunk, tag);

        if (tag.ContainsKey("wallFrames"))
        {
            byte[] frames = tag.GetByteArray("wallFrames");
            if (frames.Length != checked(chunk.Width * chunk.Height * 2)) throw new InvalidDataException("Invalid wall frame plane size.");
            for (int offset = 0; offset < frames.Length; offset += 2)
            {
                ushort bits = (ushort)(frames[offset] | frames[offset + 1] << 8);
                if (bits == 0) continue;
                if (bits > 511) throw new InvalidDataException("Invalid packed wall frame.");
                int x = offset / 2 / chunk.Height, y = offset / 2 % chunk.Height;
                TileSnapshot tile = chunk[x, y];
                tile.WallFrameBits = bits;
                chunk.SetTileWithoutDirty(x, y, tile);
            }
        }
        if (tag.ContainsKey("tileFrameState") || tag.ContainsKey("inactiveTypes") || tag.ContainsKey("tileFrameXorX") || tag.ContainsKey("tileFrameXorY"))
        {
            byte[]? state = tag.ContainsKey("tileFrameState") ? tag.GetByteArray("tileFrameState") : null;
            int count = checked(chunk.Width * chunk.Height);
            ReadOnlySpan<short> types = ReadMetadataPlane("inactiveTypes");
            Dictionary<ushort, ushort>? inactiveMap = null;
            if (tag.ContainsKey(InactiveTileMapKey))
            {
                inactiveMap = new();
                foreach (TagCompound entry in tag.GetList<TagCompound>(InactiveTileMapKey))
                    inactiveMap.Add(checked((ushort)entry.GetInt("type")), VanillaPersistenceAdapter.ResolveBlock(entry, isTile: true));
            }
            ReadOnlySpan<short> dx = ReadMetadataPlane("tileFrameXorX");
            ReadOnlySpan<short> dy = ReadMetadataPlane("tileFrameXorY");
            if (state != null && state.Length != count)
                throw new InvalidDataException("Invalid tile metadata plane size.");
            for (int index = 0; index < count; index++)
            {
                int x = index / chunk.Height, y = index % chunk.Height;
                TileSnapshot tile = chunk[x, y];
                byte value = state?[index] ?? 0;
                int dryKind = (value >> 2) & 7;
                if ((value & 192) != 0 || dryKind > LiquidID.Shimmer + 1 || dryKind != 0 && (version != LegacyLiquidFormat || tile.LiquidAmount != 0))
                    throw new InvalidDataException("Invalid tile metadata.");
                tile.TileFrameNumber = (byte)(value & 3);
                tile.CheckingLiquid = (value & 32) != 0;
                // v3在干格状态中以0表示默认类型，其余值为原始ID + 1。
                if (dryKind != 0) tile.LiquidType = (ushort)(dryKind - 1);
                if (!tile.HasTile && !types.IsEmpty)
                {
                    ushort saved = unchecked((ushort)types[index]);
                    tile.TileType = saved < TileID.Count ? saved : inactiveMap?[saved] ?? 0;
                }
                if (!dx.IsEmpty) tile.FrameX ^= dx[index];
                if (!dy.IsEmpty) tile.FrameY ^= dy[index];
                chunk.SetTileWithoutDirty(x, y, tile);
            }

            ReadOnlySpan<short> ReadMetadataPlane(string key)
            {
                short[] values = [];
                bool present = tag.ContainsKey(key);
                if (present && version == ChunkFormatVersion)
                {
                    ReadOnlySpan<byte> data = tag.GetByteArray(key);
                    if (data.Length % MetadataRunSize != 0 || data.Length / MetadataRunSize > count)
                        throw new InvalidDataException($"Invalid {key} run payload.");
                    values = new short[count];
                    int position = 0;
                    while (!data.IsEmpty)
                    {
                        int length = data[sizeof(short)] + 1;
                        if (length > count - position) throw new InvalidDataException($"Overlong {key} run.");
                        values.AsSpan(position, length).Fill(BinaryPrimitives.ReadInt16LittleEndian(data));
                        position += length;
                        data = data[MetadataRunSize..];
                    }
                    if (position != count) throw new InvalidDataException($"Incomplete {key} plane.");
                }
                else if (present)
                {
                    int[] legacy = tag.GetIntArray(key);
                    if (legacy.Length != count) throw new InvalidDataException($"Invalid {key} plane size.");
                    values = new short[count];
                    bool unsignedType = key == "inactiveTypes";
                    for (int i = 0; i < count; i++)
                        values[i] = unsignedType ? unchecked((short)legacy[i]) : checked((short)legacy[i]);
                }
                return values;
            }
        }
        // 恢复身份必须早于存储压缩和任何图格消费者，不能等到投影Main.tile时才修正。
        foreach (StoredTileData stored in chunk.ModTiles)
        {
            int x = checked((int)(stored.GlobalX - chunk.Coord.X * chunk.Width));
            int y = stored.Y - chunk.Coord.Y * chunk.Height;
            chunk.SetTileWithoutDirty(x, y, VanillaPersistenceAdapter.RestoreModTile(chunk[x, y], stored.Tag));
        }
        int width = chunk.Width;
        int[] nonAir = ReadIntArray(tag.GetByteArray("heightTopNonAir"), width);
        int[] solid = ReadIntArray(tag.GetByteArray("heightTopSolid"), width);
        Array.Copy(nonAir, chunk.HeightTopNonAir, width);
        Array.Copy(solid, chunk.HeightTopSolid, width);
        ChunkData.ReadBiomeMap(tag.GetByteArray("biomeMap"), chunk.BiomeMap);

        foreach (TagCompound originTag in GetTagList(tag, "structureOrigins"))
        {
            StructureType type = (StructureType)originTag.GetInt("type");
            int seedHash = originTag.GetInt("seedHash");
            bool islandLayout = type == StructureType.FloatingIsland;
            chunk.StructureOrigins.Add(new StructureOrigin(
                type: type,
                originX: originTag.GetLong("originX"),
                originY: originTag.GetInt("originY"),
                width: originTag.GetInt("width"),
                height: originTag.GetInt("height"),
                seedHash: seedHash, isSkyLake: islandLayout && (seedHash & 1) != 0,
                islandStyle: islandLayout ? (seedHash >> 1) & 7 : 0));
        }

        foreach (TagCompound refTag in GetTagList(tag, "structureReferences"))
        {
            chunk.StructureReferences.Add(new StructureReference(
                type: (StructureType)refTag.GetInt("type"),
                originChunkX: refTag.GetLong("originChunkX"),
                originX: refTag.GetLong("originX")));
        }

        Span<int> slotSources = stackalloc int[Chest.maxItems];
        foreach (TagCompound chestTag in GetTagList(tag, "chests"))
        {
            IList<TagCompound> itemTags = chestTag.ContainsKey("items") ? chestTag.GetList<TagCompound>("items") : Array.Empty<TagCompound>();
            int count = 0;
            if (itemTags.Count > 0) slotSources.Fill(-1);
            for (int i = 0; i < itemTags.Count; i++)
            {
                TagCompound item = itemTags[i];
                int slot = item.ContainsKey("slot") ? item.GetShort("slot") : i;
                if (slot < 0 || slot >= Chest.maxItems) continue;
                // 旧档可能乱序或重复写入同一槽，仍以最后一条有效记录为准。
                slotSources[slot] = i;
                count = Math.Max(count, slot + 1);
            }

            TagCompound?[] items = count == 0 ? Array.Empty<TagCompound?>() : new TagCompound?[count];
            for (int slot = 0; slot < count; slot++)
            {
                int source = slotSources[slot];
                if (source < 0) continue;
                TagCompound itemTag = (TagCompound)itemTags[source].Clone();
                itemTag.Remove("slot");
                items[slot] = itemTag;
            }

            chunk.Chests.Add(new StoredChest
            {
                GlobalX = chestTag.GetLong("globalX"),
                Y = chestTag.GetInt("y"),
                Name = chestTag.GetString("name"),
                Items = items
            });
        }

        foreach (TagCompound signTag in GetTagList(tag, "signs"))
        {
            chunk.Signs.Add(new StoredSign
            {
                GlobalX = signTag.GetLong("globalX"),
                Y = signTag.GetInt("y"),
                Text = signTag.GetString("text")
            });
        }

        void ReadTileData(string key, List<StoredTileData> entries)
        {
            using MemoryStream stream = new(tag.GetByteArray(key), writable: false);
            using BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
            long chunkStartX = chunk.Coord.X * chunk.Width;
            int chunkStartY = chunk.Coord.Y * chunk.Height;
            int count = reader.ReadInt32();
            if (count < 0) throw new InvalidDataException($"Invalid {key} count.");
            for (int i = 0; i < count; i++)
            {
                ReadChunkPosition(reader, chunk, chunkStartX, chunkStartY, out long globalX, out int y);
                entries.Add(new StoredTileData(globalX, y, TagIO.Read(reader)));
            }
            if (stream.Position != stream.Length) throw new InvalidDataException($"Trailing {key} payload.");
        }

        if (tag.ContainsKey("tileEntityData"))
            ReadTileData("tileEntityData", chunk.TileEntities);

        foreach (TagCompound pressurePlateTag in GetTagList(tag, "pressurePlates"))
        {
            chunk.PressurePlates.Add(new GlobalTilePosition(pressurePlateTag.GetLong("globalX"), pressurePlateTag.GetInt("y")));
        }

        if (tag.ContainsKey("npcs"))
            chunk.Npcs.AddRange(tag.GetList<TagCompound>("npcs"));

        if (tag.ContainsKey("modContainerData"))
            ReadTileData("modContainerData", chunk.ModContainers);

        if (tag.ContainsKey("liquidData"))
        {
            using MemoryStream stream = new(tag.GetByteArray("liquidData"), writable: false);
            using BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
            long chunkStartX = chunk.Coord.X * chunk.Width;
            int chunkStartY = chunk.Coord.Y * chunk.Height;
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ReadChunkPosition(reader, chunk, chunkStartX, chunkStartY, out long globalX, out int y);
                if (reader.BaseStream.Length - reader.BaseStream.Position < 4)
                {
                    throw new InvalidDataException("Stored liquid data is truncated.");
                }

                short kill = reader.ReadInt16();
                byte delay = reader.ReadByte();
                chunk.Liquids.Add(new StoredLiquid
                {
                    GlobalX = globalX,
                    Y = y,
                    Kill = kill,
                    Delay = delay,
                    Deferred = reader.ReadBoolean()
                });
            }
        }

        if (tag.ContainsKey("liquidBufferData"))
        {
            using MemoryStream stream = new(tag.GetByteArray("liquidBufferData"), writable: false);
            using BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
            long chunkStartX = chunk.Coord.X * chunk.Width;
            int chunkStartY = chunk.Coord.Y * chunk.Height;
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ReadChunkPosition(reader, chunk, chunkStartX, chunkStartY, out long globalX, out int y);
                chunk.LiquidBuffers.Add(new StoredLiquidBuffer
                {
                    GlobalX = globalX,
                    Y = y
                });
            }
        }

        chunk.Dirty = false;
        return chunk;
    }

    // TagIO的未压缩字节顺序就是存档校验契约。流式计算避免复制整块标签及所有帧平面。
    private sealed class ChecksumStream : Stream
    {
        public uint Checksum { get; private set; } = 2166136261;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void WriteByte(byte value) => Checksum = unchecked((Checksum ^ value) * 16777619);
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            uint checksum = Checksum;
            foreach (byte value in buffer)
                checksum = unchecked((checksum ^ value) * 16777619);
            Checksum = checksum;
        }
    }

    private static int ComputeTagChecksum(TagCompound tag)
    {
        TagCompound payload = tag;
        if (tag.ContainsKey(ChunkChecksumKey))
        {
            payload = new TagCompound();
            foreach (KeyValuePair<string, object> entry in tag)
            {
                if (entry.Key != ChunkChecksumKey)
                    payload[entry.Key] = entry.Value;
            }
        }
        using ChecksumStream stream = new();
        TagIO.ToStream(payload, stream, compress: false);
        return unchecked((int)stream.Checksum);
    }

    // v5沿用列序及原始16位位型。每段为小端值和额外重复数，交给TagIO一次写出整个平面。
    private static byte[] WriteMetadataPlane(ReadOnlySpan<short> values)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(checked(values.Length * MetadataRunSize));
        int written = 0;
        try
        {
            while (!values.IsEmpty)
            {
                short value = values[0];
                int limit = Math.Min(values.Length, MaxMetadataRun);
                int length = values[..limit].IndexOfAnyExcept(value);
                if (length < 0) length = limit;
                BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(written), value);
                buffer[written + sizeof(short)] = (byte)(length - 1);
                written += MetadataRunSize;
                values = values[length..];
            }
            return buffer.AsSpan(0, written).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static byte[] WriteIntArray(int[] array)
    {
        byte[] buffer = new byte[array.Length * 4];
        for (int i = 0; i < array.Length; i++)
        {
            BitConverter.TryWriteBytes(buffer.AsSpan(i * 4), array[i]);
        }
        return buffer;
    }

    private static int[] ReadIntArray(byte[] data, int expectedLength)
    {
        if (data.Length != expectedLength * 4)
        {
            throw new InvalidDataException($"Int array length mismatch: expected {expectedLength * 4}, got {data.Length}");
        }

        int[] result = new int[expectedLength];
        for (int i = 0; i < expectedLength; i++)
        {
            result[i] = BitConverter.ToInt32(data, i * 4);
        }
        return result;
    }

    private static byte[] WriteTilesToBytes(ChunkData chunk, (BitArray Frames, bool[] Batching) rules)
    {
        // 临时区仅参与本次编码。Tag与缓存各自持有独立数组，不能引用还池后的内存。
        byte[] scratch = ArrayPool<byte>.Shared.Rent(checked(chunk.Width * chunk.Height * MaxTileRecordBytes));
        try
        {
            int written = WriteTileRuns(chunk, (scratch, rules.Frames, rules.Batching));
            return scratch.AsSpan(0, written).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    private static int WriteTileRuns(ChunkData chunk, (byte[] Scratch, BitArray Frames, bool[] Batching) output)
    {
        (byte[] scratch, BitArray vanillaFrames, bool[] batching) = output;
        byte[] buffer = new byte[MaxTileRecordBytes];
        int written = 0;
        for (int x = 0; x < chunk.Width; x++)
        {
            for (int y = 0; y < chunk.Height; y++)
            {
                TileSnapshot tile = chunk[x, y];
                int length = WriteTile(tile, (buffer, vanillaFrames));
                short repeatCount = 0;
                int nextY = y + 1;
                int remaining = chunk.Height - y - 1;
                bool allowsSaveCompressionBatching = !tile.HasTile
                    || (tile.TileType < batching.Length && batching[tile.TileType]);
                while (remaining > 0 && allowsSaveCompressionBatching)
                {
                    TileSnapshot nextTile = chunk[x, nextY];
                    // 完全相同的图格直接合批。独立帧平面或运行时标志不同仍须按主记录字段判定。
                    if (Unsafe.SizeOf<TileSnapshot>() == Vector256<byte>.Count &&
                        Unsafe.BitCast<TileSnapshot, Vector256<byte>>(tile) == Unsafe.BitCast<TileSnapshot, Vector256<byte>>(nextTile))
                    {
                        repeatCount++;
                        remaining--;
                        nextY++;
                        continue;
                    }
                    if (tile.HasTile != nextTile.HasTile
                        || tile.TileType != nextTile.TileType
                        || tile.WallType != nextTile.WallType
                        || tile.FrameX != nextTile.FrameX
                        || tile.FrameY != nextTile.FrameY
                        || tile.TileColor != nextTile.TileColor
                        || tile.WallColor != nextTile.WallColor
                        || tile.LiquidAmount != nextTile.LiquidAmount
                        || tile.LiquidType != nextTile.LiquidType
                        || tile.Slope != nextTile.Slope
                        || tile.HalfBlock != nextTile.HalfBlock
                        || tile.WireRed != nextTile.WireRed
                        || tile.WireBlue != nextTile.WireBlue
                        || tile.WireGreen != nextTile.WireGreen
                        || tile.WireYellow != nextTile.WireYellow
                        || tile.Actuator != nextTile.Actuator
                        || tile.Inactive != nextTile.Inactive
                        || tile.InvisibleBlock != nextTile.InvisibleBlock
                        || tile.InvisibleWall != nextTile.InvisibleWall
                        || tile.FullbrightBlock != nextTile.FullbrightBlock
                        || tile.FullbrightWall != nextTile.FullbrightWall)
                    {
                        break;
                    }

                    repeatCount++;
                    remaining--;
                    nextY++;
                }

                y += repeatCount;
                if (repeatCount > 0)
                {
                    buffer[length] = (byte)(repeatCount & 0xFF);
                    length++;
                    if (repeatCount > byte.MaxValue)
                    {
                        buffer[0] |= 0x80;
                        buffer[length] = (byte)((repeatCount & 0xFF00) >> 8);
                        length++;
                    }
                    else
                    {
                        buffer[0] |= 0x40;
                    }
                }

                buffer.AsSpan(0, length).CopyTo(scratch.AsSpan(written));
                written += length;
            }
        }

        return written;
    }

    private static void ReadTilesFromBytes(ChunkData chunk, TagCompound tag)
    {
        bool legacyLiquid = tag.GetInt("chunkFormatVersion") == LegacyLiquidFormat;
        BitArray? frames = null;
        if (tag.ContainsKey(VanillaFramesKey))
        {
            byte[] packed = tag.GetByteArray(VanillaFramesKey);
            if (packed.Length != (TileID.Count + 7) / 8) throw new InvalidDataException("Invalid vanilla frame table.");
            frames = new BitArray(packed);
        }
        // 旧主记录还写入了模组层。只用保存时的ID决定读几个字节，当前注册表不参与解码。
        Dictionary<ushort, bool>? modFrames = null;
        if (frames == null && chunk.ModTiles.Count != 0)
        {
            modFrames = new();
            foreach (StoredTileData stored in chunk.ModTiles)
            {
                if (!stored.Tag.TryGet("tile", out TagCompound entry)) continue;
                ushort id = checked((ushort)entry.GetInt("type"));
                bool framed = entry.GetBool("frameImportant");
                if (!modFrames.TryAdd(id, framed) && modFrames[id] != framed)
                    throw new InvalidDataException($"Conflicting frame flags for saved tile {id}.");
            }
        }
        using MemoryStream stream = new(tag.GetByteArray("tiles"), writable: false);
        using BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
        for (int x = 0; x < chunk.Width; x++)
        {
            for (int y = 0; y < chunk.Height; y++)
            {
                (TileSnapshot tile, int repeatCount) = ReadTile(reader, (legacyLiquid, frames, modFrames));
                if ((uint)repeatCount >= chunk.Height - y)
                    throw new InvalidDataException("Invalid tile run length.");
                chunk.SetTileWithoutDirty(x, y, tile);
                while (repeatCount > 0)
                {
                    y++;
                    repeatCount--;
                    chunk.SetTileWithoutDirty(x, y, tile);
                }
            }
        }
        if (stream.Position != stream.Length)
            throw new InvalidDataException("Trailing tile payload.");
    }

    private static byte[] WriteTileData(ChunkData chunk, List<StoredTileData> entries)
    {
        byte[] data = [];
        if (entries.Count != 0)
        {
            using MemoryStream stream = new();
            using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
            long chunkStartX = chunk.Coord.X * chunk.Width;
            int chunkStartY = chunk.Coord.Y * chunk.Height;
            writer.Write(entries.Count);
            foreach (StoredTileData entry in entries)
            {
                WriteChunkPosition(writer, chunk, chunkStartX, chunkStartY, entry.GlobalX, entry.Y);
                TagIO.Write(entry.Tag, writer);
            }
            data = stream.ToArray();
        }
        return data;
    }

    private static void WriteChunkPosition(BinaryWriter writer, ChunkData chunk, long chunkStartX, int chunkStartY, long globalX, int y)
    {
        long localX = globalX - chunkStartX;
        int localY = y - chunkStartY;
        if (localX < 0 || localX >= chunk.Width || localY < 0 || localY >= chunk.Height)
        {
            throw new InvalidDataException("Stored chunk object position is out of bounds.");
        }

        writer.Write((ushort)localX);
        writer.Write((ushort)localY);
    }

    private static void ReadChunkPosition(BinaryReader reader, ChunkData chunk, long chunkStartX, int chunkStartY, out long globalX, out int y)
    {
        int localX = reader.ReadUInt16();
        int localY = reader.ReadUInt16();
        if (localX < 0 || localX >= chunk.Width || localY < 0 || localY >= chunk.Height)
        {
            throw new InvalidDataException("Stored chunk object position is out of bounds.");
        }

        globalX = chunkStartX + localX;
        y = chunkStartY + localY;
    }

    private static int WriteTile(TileSnapshot tile, (byte[] Buffer, BitArray Frames) output)
    {
        // WorldFile.SaveWorldTiles只保存原版层。裁剪值副本，不改动参与合批的快照。
        if (tile.TileType >= TileID.Count) tile.HasTile = false;
        if (tile.WallType >= WallID.Count) tile.WallType = 0;
        byte[] buffer = output.Buffer;
        int length = 4;
        byte flags3 = 0;
        byte flags2 = 0;
        byte flags1 = 0;
        byte header = 0;
        if (tile.HasTile)
        {
            header |= 2;
            buffer[length] = (byte)tile.TileType;
            length++;
            if (tile.TileType > byte.MaxValue)
            {
                buffer[length] = (byte)(tile.TileType >> 8);
                length++;
                header |= 0x20;
            }

            if (output.Frames[tile.TileType])
            {
                short frameX = tile.FrameX;
                if (tile.TileType == TileID.Mannequin || tile.TileType == TileID.Womannequin)
                {
                    int slot = frameX / 100;
                    int position = tile.FrameY / 18;
                    bool hasModArmor = position switch
                    {
                        0 => slot >= ArmorIDs.Head.Count,
                        1 => slot >= ArmorIDs.Body.Count,
                        2 => slot >= ArmorIDs.Legs.Count,
                        _ => false
                    };
                    if (hasModArmor)
                    {
                        frameX = (short)(frameX % 100);
                    }
                }

                buffer[length] = (byte)(frameX & 0xFF);
                length++;
                buffer[length] = (byte)((frameX & 0xFF00) >> 8);
                length++;
                buffer[length] = (byte)(tile.FrameY & 0xFF);
                length++;
                buffer[length] = (byte)((tile.FrameY & 0xFF00) >> 8);
                length++;
            }

            if (tile.TileColor != 0)
            {
                flags2 |= 8;
                buffer[length] = tile.TileColor;
                length++;
            }
        }

        if (tile.WallType != 0)
        {
            header |= 4;
            buffer[length] = (byte)tile.WallType;
            length++;
            if (tile.WallColor != 0)
            {
                flags2 |= 0x10;
                buffer[length] = tile.WallColor;
                length++;
            }
        }

        // v8将类型和液量一起按列游程压缩。默认干格不写，水只写液量，其他类型即使干燥也写原值。
        if (tile.LiquidType != LiquidID.Water)
        {
            bool wide = tile.LiquidType > byte.MaxValue;
            header |= wide ? WideLiquidPayload : ByteLiquidPayload;
            buffer[length++] = tile.LiquidAmount;
            buffer[length++] = (byte)tile.LiquidType;
            if (wide)
                buffer[length++] = (byte)(tile.LiquidType >> 8);
        }
        else if (tile.LiquidAmount != 0)
        {
            header |= WaterPayload;
            buffer[length++] = tile.LiquidAmount;
        }

        if (tile.WireRed)
        {
            flags1 |= 2;
        }

        if (tile.WireBlue)
        {
            flags1 |= 4;
        }

        if (tile.WireGreen)
        {
            flags1 |= 8;
        }

        int blockType = tile.HalfBlock ? 16 : (tile.Slope != 0 ? (tile.Slope + 1) << 4 : 0);
        flags1 |= (byte)blockType;
        if (tile.Actuator)
        {
            flags2 |= 2;
        }

        if (tile.Inactive)
        {
            flags2 |= 4;
        }

        if (tile.WireYellow)
        {
            flags2 |= 0x20;
        }

        if (tile.WallType > byte.MaxValue)
        {
            buffer[length] = (byte)(tile.WallType >> 8);
            length++;
            flags2 |= 0x40;
        }

        if (tile.InvisibleBlock)
        {
            flags3 |= 2;
        }

        if (tile.InvisibleWall)
        {
            flags3 |= 4;
        }

        if (tile.FullbrightBlock)
        {
            flags3 |= 8;
        }

        if (tile.FullbrightWall)
        {
            flags3 |= 0x10;
        }

        int headerIndex = 3;
        if (flags3 != 0)
        {
            flags2 |= 1;
            buffer[headerIndex] = flags3;
            headerIndex--;
        }

        if (flags2 != 0)
        {
            flags1 |= 1;
            buffer[headerIndex] = flags2;
            headerIndex--;
        }

        if (flags1 != 0)
        {
            header |= 1;
            buffer[headerIndex] = flags1;
            headerIndex--;
        }

        buffer[headerIndex] = header;
        if (headerIndex != 0)
        {
            Array.Copy(buffer, headerIndex, buffer, 0, length - headerIndex);
            length -= headerIndex;
        }

        return length;
    }

    private static (TileSnapshot Tile, int RepeatCount) ReadTile(BinaryReader reader,
        (bool LegacyLiquid, BitArray? Frames, Dictionary<ushort, bool>? ModFrames) data)
    {
        bool legacy = data.LegacyLiquid;
        byte header = reader.ReadByte();
        byte flags1 = (header & 1) != 0 ? reader.ReadByte() : (byte)0;
        byte flags2 = (flags1 & 1) != 0 ? reader.ReadByte() : (byte)0;
        byte flags3 = (flags2 & 1) != 0 ? reader.ReadByte() : (byte)0;

        TileSnapshot tile = default;
        if ((header & 2) == 2)
        {
            tile.HasTile = true;
            ushort saved = (header & 0x20) != 0 ? reader.ReadUInt16() : reader.ReadByte();
            bool frameImportant;
            if (saved < TileID.Count)
            {
                tile.TileType = saved;
                frameImportant = data.Frames?[saved] ?? Main.tileFrameImportant[saved];
            }
            else if (data.ModFrames == null || !data.ModFrames.TryGetValue(saved, out frameImportant))
                throw new InvalidDataException($"Missing stored tile entry {saved}.");
            else
                tile.HasTile = false;
            if (frameImportant)
            {
                tile.FrameX = reader.ReadInt16();
                tile.FrameY = reader.ReadInt16();
                if (tile.TileType == TileID.ChristmasTree)
                {
                    tile.FrameY = 0;
                }
            }
            else
            {
                tile.FrameX = -1;
                tile.FrameY = -1;
            }

            if ((flags2 & 8) == 8)
            {
                tile.TileColor = reader.ReadByte();
            }
        }

        if ((header & 4) == 4)
        {
            tile.WallType = reader.ReadByte();
            if ((flags2 & 0x10) == 0x10)
            {
                tile.WallColor = reader.ReadByte();
            }
        }

        int liquid = header & LiquidMask;
        if ((flags2 & LegacyShimmer) != 0 && (!legacy || liquid != WaterPayload))
            throw new InvalidDataException("Invalid shimmer flag.");
        if (liquid != 0)
        {
            tile.LiquidAmount = reader.ReadByte();
            if (legacy)
                tile.LiquidType = (ushort)(((flags2 & LegacyShimmer) != 0) ? LiquidID.Shimmer : (liquid >> 3) - 1);
            else if (liquid != WaterPayload)
                tile.LiquidType = liquid == WideLiquidPayload ? reader.ReadUInt16() : reader.ReadByte();
        }

        if (flags2 > 1)
        {
            tile.Actuator = (flags2 & 2) == 2;
            tile.Inactive = (flags2 & 4) == 4;
            tile.WireYellow = (flags2 & 0x20) == 0x20;
            if ((flags2 & 0x40) == 0x40)
            {
                tile.WallType = (ushort)((reader.ReadByte() << 8) | tile.WallType);
            }
        }

        if (tile.WallType >= WallID.Count) tile.WallType = 0;

        if (flags3 > 1)
        {
            tile.InvisibleBlock = (flags3 & 2) == 2;
            tile.InvisibleWall = (flags3 & 4) == 4;
            tile.FullbrightBlock = (flags3 & 8) == 8;
            tile.FullbrightWall = (flags3 & 0x10) == 0x10;
        }

        if (flags1 > 1)
        {
            tile.WireRed = (flags1 & 2) == 2;
            tile.WireBlue = (flags1 & 4) == 4;
            tile.WireGreen = (flags1 & 8) == 8;
            byte blockType = (byte)((flags1 & 0x70) >> 4);
            bool allowsSavedSlopes = !tile.HasTile || tile.TileType < Main.tileSolid.Length && Main.tileSolid[tile.TileType];
            if (!allowsSavedSlopes && tile.TileType < TileID.Sets.NonSolidSaveSlopes.Length)
            {
                allowsSavedSlopes = TileID.Sets.NonSolidSaveSlopes[tile.TileType];
            }

            if (blockType == 1 && allowsSavedSlopes)
            {
                tile.HalfBlock = true;
            }
            else if (blockType > 1 && allowsSavedSlopes)
            {
                tile.Slope = (byte)(blockType - 1);
            }
        }

        int repeatCount = (byte)((header & 0xC0) >> 6) switch
        {
            0 => 0,
            1 => reader.ReadByte(),
            _ => reader.ReadInt16()
        };
        return (tile, repeatCount);
    }

    private static List<TagCompound> GetTagList(TagCompound tag, string key)
    {
        return tag.ContainsKey(key) ? new List<TagCompound>(tag.GetList<TagCompound>(key)) : new List<TagCompound>();
    }
}
