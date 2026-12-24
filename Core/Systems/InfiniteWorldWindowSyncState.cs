using System;
using System.IO;
using Terraria;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

internal readonly record struct NpcProjection(byte Slot, int Type, bool Restore, bool MechQueen, float PixelX, int RealLife);

internal readonly record struct InfiniteWorldWindowSyncState(ActiveWindow? Layout, long Revision, bool Initialized, bool LeftEdgeGenerated, bool RightEdgeGenerated)
{
    private const byte VanillaProtocolVersion = 1;
    private const byte ProtocolVersion = 3;
    public ReadOnlyMemory<NpcProjection> Npcs { get; init; }
    public ReadOnlyMemory<BiomeVisualRange> Visuals { get; init; }
    public ReadOnlyMemory<(int Start, int End)> Coasts { get; init; }
    public bool IsInfiniteWorld => Layout != null;

    public void Write(BinaryWriter writer)
    {
        writer.Write(IsInfiniteWorld ? ProtocolVersion : VanillaProtocolVersion);
        writer.Write(IsInfiniteWorld);
        if (Layout != null)
        {
            writer.Write(Revision);
            writer.Write(Initialized);
            writer.Write(LeftEdgeGenerated);
            writer.Write(RightEdgeGenerated);
            writer.Write(Layout.Width);
            writer.Write(Layout.Height);
            foreach (long? column in Layout.Columns)
            {
                writer.Write(column.HasValue);
                if (column.HasValue)
                    writer.Write(column.Value);
            }
            writer.Write7BitEncodedInt(Coasts.Length);
            foreach ((int start, int end) in Coasts.Span)
            {
                writer.Write7BitEncodedInt(start);
                writer.Write7BitEncodedInt(end);
            }
            writer.Write7BitEncodedInt(Visuals.Length);
            foreach (BiomeVisualRange range in Visuals.Span)
            {
                writer.Write7BitEncodedInt(range.Start);
                writer.Write7BitEncodedInt(range.End);
                range.Styles.Write(writer);
            }
            writer.Write7BitEncodedInt(Npcs.Length);
            foreach (NpcProjection npc in Npcs.Span)
            {
                writer.Write(npc.Slot);
                writer.Write7BitEncodedInt(npc.Type);
                writer.Write(npc.Restore);
                if (!npc.Restore)
                    continue;
                writer.Write(npc.MechQueen);
                writer.Write(npc.PixelX);
                writer.Write(npc.RealLife);
            }
        }
    }

    public static InfiniteWorldWindowSyncState Read(BinaryReader reader, (int Width, int Height) canvas)
    {
        byte version = reader.ReadByte();
        bool infinite = reader.ReadBoolean();
        if (version != (infinite ? ProtocolVersion : VanillaProtocolVersion))
            throw new InvalidDataException("Incompatible infinite-world layout protocol.");

        InfiniteWorldWindowSyncState result = default;
        if (infinite)
        {
            long revision = reader.ReadInt64();
            bool initialized = reader.ReadBoolean();
            bool leftOpen = reader.ReadBoolean();
            bool rightOpen = reader.ReadBoolean();
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            if (revision < 0 || width != canvas.Width || height != canvas.Height || width <= 0 || width % ChunkGeometry.DefaultWidth != 0 || height <= 0)
                throw new InvalidDataException("Layout does not match the current world.");

            long?[] columns = new long?[width / ChunkGeometry.DefaultWidth];
            for (int i = 0; i < columns.Length; i++)
                columns[i] = reader.ReadBoolean() ? reader.ReadInt64() : null;
            ActiveWindow layout = new(columns, height, ChunkGeometry.DefaultWidth);
            int count = reader.Read7BitEncodedInt();
            if (count < 0 || count > (width + 1) / 2 || (!initialized && count != 0))
                throw new InvalidDataException("Invalid coastal range count.");

            (int Start, int End)[] coasts = new (int, int)[count];
            int previousEnd = -1;
            for (int i = 0; i < count; i++)
            {
                int start = reader.Read7BitEncodedInt();
                int end = reader.Read7BitEncodedInt();
                if (start <= previousEnd || start >= end || !layout.TryGetLocalSegment(start, out _, out int limit) || end > limit)
                    throw new InvalidDataException("Invalid coastal range for this layout.");
                coasts[i] = (start, end);
                previousEnd = end;
            }
            int visualCount = reader.Read7BitEncodedInt();
            if (visualCount < 0 || visualCount > width || (!initialized && visualCount != 0))
                throw new InvalidDataException("Invalid biome visual range count.");
            BiomeVisualRange[] visuals = new BiomeVisualRange[visualCount];
            previousEnd = 0;
            for (int i = 0; i < visualCount; i++)
            {
                int start = reader.Read7BitEncodedInt();
                int end = reader.Read7BitEncodedInt();
                if (start < previousEnd || start >= end || !layout.TryGetLocalSegment(start, out _, out int limit) || end > limit)
                    throw new InvalidDataException("Invalid biome visual range for this layout.");
                visuals[i] = new(start, end, new BiomeVisuals(reader));
                previousEnd = end;
            }
            int npcCount = reader.Read7BitEncodedInt();
            if ((uint)npcCount > Main.maxNPCs || (!initialized && npcCount != 0))
                throw new InvalidDataException("Invalid NPC projection count.");
            Span<bool> seen = stackalloc bool[Main.maxNPCs];
            seen.Clear();
            NpcProjection[] npcs = npcCount == 0 ? Array.Empty<NpcProjection>() : new NpcProjection[npcCount];
            for (int i = 0; i < npcCount; i++)
            {
                byte slot = reader.ReadByte();
                int type = reader.Read7BitEncodedInt();
                bool restore = reader.ReadBoolean();
                bool queen = restore && reader.ReadBoolean();
                float x = restore ? reader.ReadSingle() : 0f;
                int realLife = restore ? reader.ReadInt32() : -1;
                if (slot >= Main.maxNPCs || seen[slot] || type <= 0 || !float.IsFinite(x) ||
                    (restore && !layout.ContainsLocal((int)Math.Floor(x / 16d), 0)))
                    throw new InvalidDataException("Invalid NPC projection for this layout.");
                seen[slot] = true;
                npcs[i] = new(slot, type, restore, queen, x, realLife);
            }
            result = new InfiniteWorldWindowSyncState(layout, revision, initialized, leftOpen, rightOpen)
            {
                Coasts = coasts, Visuals = visuals, Npcs = npcs
            };
        }
        return result;
    }
}
