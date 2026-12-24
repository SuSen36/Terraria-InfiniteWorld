#nullable enable annotations

using System;
using System.Collections.Generic;

namespace TerrariaInfiniteWorld.Core.World;

internal readonly struct SharedWindowLayoutPlanner
{
    private readonly ActiveWindow _window;
    private readonly Func<long, bool>? _resident;
    internal int ContiguousMarginColumns { get; init; }

    internal SharedWindowLayoutPlanner(ActiveWindow window, Func<long, bool>? resident = null)
    {
        _window = window;
        _resident = resident;
    }

    // 先扣除在线玩家和重生位置。单列空隙无论填实还是作为隔离槽，最小成本都相同。
    internal sealed class Capacity
    {
        private readonly HashSet<long> _columns = new();
        private readonly int _width;
        private int _remaining;

        internal Capacity(ActiveWindow window)
        {
            _width = window.ChunkWidth;
            _remaining = window.Columns.Length + 1;
        }

        internal bool TryReserve(GlobalRange tiles)
        {
            long left = ChunkGeometry.FloorDiv(tiles.LeftInclusive, _width);
            long right = ChunkGeometry.FloorDiv(tiles.RightInclusive, _width);
            bool fits = left >= long.MinValue / _width && right <= (long.MaxValue - (_width - 1)) / _width;
            int remaining = _remaining;
            for (long column = left; fits && column <= right; column++)
            {
                if (_columns.Contains(column))
                    continue;
                // 每个新段需要一列和一个隔离槽，接上已有邻居时每侧少占一个槽。
                remaining -= 2;
                if (column > left || _columns.Contains(column - 1))
                    remaining++;
                if (_columns.Contains(column + 1))
                    remaining++;
                fits = remaining >= 0;
            }
            if (fits)
            {
                for (long column = left; column <= right; column++)
                    _columns.Add(column);
                _remaining = remaining;
            }
            return fits;
        }
    }

    internal ActiveWindow? Plan(IReadOnlyList<GlobalRange> requiredTiles, GlobalRange preferredColumns)
    {
        ActiveWindow window = _window;
        int width = window.ChunkWidth;
        int slotCount = window.Columns.Length;
        long firstColumn = long.MinValue / width;
        long lastColumn = (long.MaxValue - (width - 1)) / width;
        List<GlobalRange> spans = new(requiredTiles.Count);
        foreach (GlobalRange required in requiredTiles)
        {
            long left = ChunkGeometry.FloorDiv(required.LeftInclusive, width);
            long right = ChunkGeometry.FloorDiv(required.RightInclusive, width);
            if (left < firstColumn || right > lastColumn || right - left >= slotCount)
                break;
            bool ready = true;
            for (long column = left; _resident != null && ready && column <= right; column++)
                ready = _resident(column);
            if (!ready)
                break;
            spans.Add(new GlobalRange(left, right));
        }

        ActiveWindow? layout = null;
        if (spans.Count == requiredTiles.Count && spans.Count > 0)
        {
            spans.Sort((a, b) => a.LeftInclusive.CompareTo(b.LeftInclusive));
            long left = spans[0].LeftInclusive;
            long right = left;
            foreach (GlobalRange span in spans)
                right = Math.Max(right, span.RightInclusive);

            // 普通移窗预留移动余量。即时落位优先连接必需范围，不把远端预取当成提交条件。
            left = Math.Max(firstColumn, left - ContiguousMarginColumns);
            right = Math.Min(lastColumn, right + ContiguousMarginColumns);
            bool connected = right - left < slotCount;
            for (long column = left; _resident != null && connected && column <= right; column++)
                connected = _resident(column);
            if (connected)
            {
                long start = Math.Clamp(preferredColumns.LeftInclusive,
                    Math.Max(firstColumn, right - slotCount + 1), Math.Min(left, lastColumn - slotCount + 1));
                if (_resident == null)
                    layout = new ActiveWindow(start * width, window.Width, window.Height, width);
                else
                    layout = FitContiguous(new GlobalRange(left, right), start);
            }
            else
                layout = PlanSegments(spans);
        }
        return layout;
    }

    // 从必需区间连续向外扩展。遇到未就绪列只向另一侧借位，不越过缺口拼接可选列。
    private ActiveWindow FitContiguous(GlobalRange required, long preferredStart)
    {
        int width = _window.ChunkWidth;
        int count = _window.Columns.Length;
        long left = required.LeftInclusive;
        long right = required.RightInclusive;
        while (left > preferredStart && _resident!(left - 1))
            left--;
        while (right - left + 1 < count && right < (long.MaxValue - (width - 1)) / width && _resident!(right + 1))
            right++;
        while (right - left + 1 < count && left > long.MinValue / width && _resident!(left - 1))
            left--;

        long?[] columns = new long?[count];
        int offset = (int)Math.Clamp(left - preferredStart, 0, count - (right - left + 1));
        for (long column = left; column <= right; column++)
            columns[offset++] = column;
        return new ActiveWindow(columns, _window.Height, width);
    }

    private ActiveWindow? PlanSegments(List<GlobalRange> spans)
    {
        ActiveWindow window = _window;
        int width = window.ChunkWidth;
        long firstColumn = long.MinValue / width;
        long lastColumn = (long.MaxValue - (width - 1)) / width;
        int slotCount = window.Columns.Length;
        int segments = 0;
        for (int i = 0; i < spans.Count; i++)
        {
            GlobalRange span = spans[i];
            // 仅合并重叠或直接相邻的必需列。中间相隔的列另行核对容量和就绪状态。
            if (segments > 0 && span.LeftInclusive <= spans[segments - 1].RightInclusive + 1)
            {
                GlobalRange previous = spans[segments - 1];
                spans[segments - 1] = new GlobalRange(previous.LeftInclusive, Math.Max(previous.RightInclusive, span.RightInclusive));
            }
            else
            {
                spans[segments++] = span;
            }
        }

        long remaining = slotCount - (segments - 1);
        for (int i = 0; i < segments; i++)
            remaining -= spans[i].Width;

        // 填满间隔会收回一个隔离槽。先接通同一片已就绪区域，再给各段分配剩余预取宽度。
        // 普通平移只合并零额外成本的单列间隔，保留原有的移动余量策略。
        int merged = 1;
        for (int i = 1; i < segments; i++)
        {
            GlobalRange previous = spans[merged - 1];
            GlobalRange current = spans[i];
            long cost = current.LeftInclusive - previous.RightInclusive - 2;
            bool connect = cost <= remaining && (cost == 0 || _resident != null);
            for (long column = previous.RightInclusive + 1; connect && _resident != null && column < current.LeftInclusive; column++)
                connect = _resident(column);
            if (connect)
            {
                spans[merged - 1] = new GlobalRange(previous.LeftInclusive, current.RightInclusive);
                remaining -= cost;
            }
            else
                spans[merged++] = current;
        }
        segments = merged;

        ActiveWindow? layout = null;
        // 连续布局已因两侧余量不足被拒绝，单段回退会让静止玩家反复合窗、拆窗。
        if (segments > 1 && remaining >= 0)
        {
            // 轮流补足窄片段两侧，同时保留本地隔离槽和全局列唯一性。
            bool grew = true;
            while (remaining > 0 && grew)
            {
                grew = false;
                for (int i = 0; i < segments && remaining > 0; i++)
                {
                    GlobalRange span = spans[i];
                    long leftLimit = i == 0 ? firstColumn : spans[i - 1].RightInclusive + 2;
                    long rightLimit = i == segments - 1 ? lastColumn : spans[i + 1].LeftInclusive - 2;
                    long left = span.LeftInclusive;
                    long right = span.RightInclusive;
                    if (left > leftLimit && (_resident == null || _resident(left - 1)))
                    {
                        left--;
                        remaining--;
                    }
                    if (right < rightLimit && remaining > 0 && (_resident == null || _resident(right + 1)))
                    {
                        right++;
                        remaining--;
                    }
                    grew |= left != span.LeftInclusive || right != span.RightInclusive;
                    spans[i] = new GlobalRange(left, right);
                }
            }

            long?[] columns = new long?[slotCount];
            int slot = (int)(remaining / 2);
            for (int i = 0; i < segments; i++)
            {
                GlobalRange span = spans[i];
                for (long column = span.LeftInclusive; column <= span.RightInclusive; column++)
                    columns[slot++] = column;
                slot++;
            }
            layout = new ActiveWindow(columns, window.Height, width);
        }
        return layout;
    }
}
