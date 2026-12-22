using System;
using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.World;

/// <summary>一次布局变更。所有索引均为本地 section 列号，先搬运仍然可见的列，再清空改绑槽。</summary>
internal sealed class WindowColumnTransition
{
    public WindowColumnTransition(ActiveWindow previous, ActiveWindow next)
    {
        if (previous.Width != next.Width || previous.Height != next.Height || previous.ChunkWidth != next.ChunkWidth)
            throw new ArgumentException("Cannot remap layouts with different dimensions.", nameof(next));

        int count = next.Columns.Length;
        SourceSlots = new int[count];
        bool[] usedAsSource = new bool[count];
        bool[] finished = new bool[count];
        int scratch = -1;
        for (int dest = 0; dest < count; dest++)
        {
            long? column = next.Columns[dest];
            long start = column.GetValueOrDefault() * next.ChunkWidth;
            int source = column.HasValue && previous.ContainsGlobal(start, 0) ? previous.ToLocalX(start) / next.ChunkWidth : -1;
            SourceSlots[dest] = source;
            if (source >= 0)
                usedAsSource[source] = true;
            else
                scratch = dest;
            finished[dest] = source < 0 || source == dest;
            if (source < 0 && (column.HasValue || previous.Columns[dest].HasValue))
                ClearSlots.Add(dest);
        }

        // 从无人再读取的目的槽逆向沿链复制，保住每一列尚未搬走的原版及模组 TileData。
        for (int head = 0; head < count; head++)
        {
            if (usedAsSource[head])
                continue;
            int dest = head;
            while (!finished[dest])
            {
                int source = SourceSlots[dest];
                Copies.Add((source, dest));
                finished[dest] = true;
                dest = source;
            }
        }

        for (int head = 0; head < count; head++)
        {
            if (finished[head])
                continue;
            // 单段平移没有环。发生环时，两版中至少一版有空槽，链搬完后可借一个待清空的列。
            if (scratch < 0)
                throw new InvalidOperationException("No scratch slot for cyclic column movement.");
            Copies.Add((head, scratch));
            if (!ClearSlots.Contains(scratch))
                ClearSlots.Add(scratch);
            int dest = head;
            do
            {
                int source = SourceSlots[dest];
                Copies.Add((source == head ? scratch : source, dest));
                finished[dest] = true;
                dest = source;
            } while (dest != head);
        }
    }

    internal int[] SourceSlots { get; }
    internal List<(int Source, int Destination)> Copies { get; } = new();
    internal List<int> ClearSlots { get; } = new();
}
