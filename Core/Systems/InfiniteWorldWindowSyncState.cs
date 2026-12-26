#nullable enable

using System;
using System.IO;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

internal readonly record struct NpcProjection(byte Slot, int Type, NpcRestore? Restore);

// 与SyncNPC使用同一组状态和tML ExtraAI，但位置、关联槽及AI必须由同一版布局提交。
internal sealed class NpcRestore
{
    internal readonly Vector2 Position, Velocity;
    internal readonly int NetId, Life, RealLife;
    internal readonly ushort Target;
    internal readonly byte PlayerCount, ReleaseOwner;
    internal readonly float Strength;
    internal readonly BitsByte Flags;
    internal readonly float[] AI = new float[NPC.maxAI];
    internal readonly byte[] ExtraAI;

    internal NpcRestore(NPC npc)
    {
        Position = npc.position;
        Velocity = npc.velocity;
        NetId = npc.netID;
        Life = npc.life;
        RealLife = npc.realLife;
        Target = (ushort)npc.target;
        PlayerCount = (byte)Math.Max(1, npc.statsAreScaledForThisManyPlayers);
        ReleaseOwner = (byte)npc.releaseOwner;
        Strength = npc.strengthMultiplier;
        Flags = new BitsByte(npc.direction > 0, npc.directionY > 0, npc.spriteDirection > 0,
            npc.SpawnedFromStatue, NPC.mechQueen == npc.whoAmI, npc.life == npc.lifeMax);
        npc.ai.AsSpan(0, AI.Length).CopyTo(AI);
        ExtraAI = NPCLoader.WriteExtraAI(npc) ?? Array.Empty<byte>();
    }

    internal void Write(BinaryWriter writer)
    {
        writer.WriteVector2(Position);
        writer.WriteVector2(Velocity);
        writer.Write(NetId);
        writer.Write(Life);
        writer.Write(RealLife);
        writer.Write(Target);
        writer.Write(PlayerCount);
        writer.Write(ReleaseOwner);
        writer.Write(Strength);
        writer.Write(Flags);
        foreach (float value in AI) writer.Write(value);
        NPCLoader.SendExtraAI(writer, ExtraAI);
    }

    internal NpcRestore(BinaryReader reader, ActiveWindow layout)
    {
        Position = reader.ReadVector2();
        Velocity = reader.ReadVector2();
        NetId = reader.ReadInt32();
        Life = reader.ReadInt32();
        RealLife = reader.ReadInt32();
        Target = reader.ReadUInt16();
        PlayerCount = reader.ReadByte();
        ReleaseOwner = reader.ReadByte();
        Strength = reader.ReadSingle();
        Flags = reader.ReadByte();
        for (int i = 0; i < AI.Length; i++) AI[i] = reader.ReadSingle();
        int length = reader.Read7BitEncodedInt();
        if ((uint)length > ushort.MaxValue || !float.IsFinite(Position.X) || !float.IsFinite(Position.Y) ||
            !layout.ContainsLocal((int)Math.Floor(Position.X / 16d), 0) || Life <= 0 || PlayerCount == 0 ||
            NetId <= NPCID.NegativeIDCount || NetId >= NPCLoader.NPCCount || NetId == 0)
            throw new InvalidDataException("Invalid restored NPC for this layout.");
        ExtraAI = reader.ReadBytes(length);
        if (ExtraAI.Length != length) throw new EndOfStreamException();
    }
}

internal readonly record struct InfiniteWorldWindowSyncState(ActiveWindow? Layout, long Revision, bool Initialized, bool LeftEdgeGenerated, bool RightEdgeGenerated)
{
    private const byte VanillaProtocolVersion = 1;
    private const byte ProtocolVersion = 4;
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
                writer.Write(npc.Restore != null);
                npc.Restore?.Write(writer);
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
                if (slot >= Main.maxNPCs || seen[slot] || type <= 0 || type >= NPCLoader.NPCCount)
                    throw new InvalidDataException("Invalid NPC projection for this layout.");
                seen[slot] = true;
                NpcRestore? restore = reader.ReadBoolean() ? new NpcRestore(reader, layout) : null;
                if (restore != null && NPCID.FromNetId(restore.NetId) != type)
                    throw new InvalidDataException("NPC projection type does not match its network ID.");
                npcs[i] = new(slot, type, restore);
            }
            result = new InfiniteWorldWindowSyncState(layout, revision, initialized, leftOpen, rightOpen)
            {
                Coasts = coasts, Visuals = visuals, Npcs = npcs
            };
        }
        return result;
    }
}
