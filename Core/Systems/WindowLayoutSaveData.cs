using System;
using System.Collections.Generic;
using System.IO;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

internal static class WindowLayoutSaveData
{
    private const int LayoutVersion = 4;
    private const string VersionKey = "saveFormatVersion";
    private const string ColumnsKey = "windowColumns";
    private const string OriginKey = "originX";
    private const long UnmappedColumn = long.MinValue;

    internal static bool HasLayoutData(TagCompound tag)
    {
        return tag.ContainsKey(VersionKey) || tag.ContainsKey(ColumnsKey) || tag.ContainsKey(OriginKey);
    }

    internal static ActiveWindow Read(TagCompound tag, (int Width, int Height) canvas)
    {
        int version = tag.GetInt(VersionKey);
        if (version != LayoutVersion)
            throw new InvalidDataException($"Unsupported TerrariaInfiniteWorld save format version {version}.");

        ActiveWindow layout;
        try
        {
            if (tag.ContainsKey(ColumnsKey))
            {
                IList<long> saved = tag.GetList<long>(ColumnsKey);
                if (saved.Count == 0 || canvas.Width % ChunkGeometry.DefaultWidth != 0 || saved.Count != canvas.Width / ChunkGeometry.DefaultWidth)
                    throw new InvalidDataException("Invalid infinite-world window layout dimensions.");

                long?[] columns = new long?[saved.Count];
                for (int slot = 0; slot < columns.Length; slot++)
                    columns[slot] = saved[slot] == UnmappedColumn ? null : saved[slot];
                layout = new ActiveWindow(columns, canvas.Height, ChunkGeometry.DefaultWidth);
            }
            else
            {
                throw new InvalidDataException("Missing infinite-world window layout.");
            }
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            throw new InvalidDataException("Invalid infinite-world window layout.", exception);
        }
        return layout;
    }

    internal static void Write(TagCompound tag, ActiveWindow layout)
    {
        List<long> columns = new(layout.Columns.Length);
        int firstMappedSlot = -1;
        for (int slot = 0; slot < layout.Columns.Length; slot++)
        {
            long? column = layout.Columns[slot];
            columns.Add(column ?? UnmappedColumn);
            if (column.HasValue && firstMappedSlot == -1)
                firstMappedSlot = slot;
        }
        tag[VersionKey] = LayoutVersion;
        tag[OriginKey] = layout.ToGlobalX(firstMappedSlot * layout.ChunkWidth);
        tag[ColumnsKey] = columns;
    }
}
