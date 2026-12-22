using System;
using System.Collections.Generic;
using System.Drawing;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

internal static class HivePlacement
{
    internal const int SiteAttempts = 10000;
    internal const int PatchAttempts = 10000;
    internal const int SiteMargin = 150;
    // 当前前态只能在固定生成域内借用。拒绝可能被域边界改变的结果，不发布半座蜂巢。
    internal const int InputEdgeGuard = 70;
    internal const int SiteSalt = 0x48495600;
    internal const int XSalt = SiteSalt + 1;
    internal const int YSalt = SiteSalt + 2;
    internal const int ShapeSalt = SiteSalt + 3;
    internal const int LarvaSalt = SiteSalt + 4;

    internal static int SourceReach(TerrainRegionSettings settings)
    {
        // 每轮隧道消耗两步。初速度绝对值至多2，加速度至多0.5；同一分支的多条隧道共享起点。
        int branches = settings.Drunk ? 13 : settings.Remix ? 8 : 4;
        double scale = settings.Drunk ? (settings.Width / 4200.0 + 1) / 2 : 1;
        int steps = (int)Math.Ceiling((settings.Drunk ? 40 : 20) * scale / 2);
        int distance = 2 * steps + (steps - 1) * steps / 4 + 1;
        int shell = (int)Math.Ceiling(25 * scale * 1.2);
        return branches * distance + Math.Max(SiteMargin, shell + FrameDepthLimit);
    }

    // Modified 是区域暂存块的写入日志，涵盖工具函数间接产生的帧和液体队列标记。
    // 每座蜂巢开启新的去重区间，以便两座结构写过同一格时都能登记该格。
    internal static Rectangle CollectJungleWriteBounds(this PassLayer inputLayer, int[]? starts)
    {
        int left = inputLayer._settings.Width, top = inputLayer._settings.Height, right = 0, bottom = 0;
        foreach (int slot in inputLayer.LoadedSlots)
        {
            JungleBlock? block = inputLayer._blocks[inputLayer.BufferSlot(slot)];
            int start = starts?[slot] ?? 0;
            if (block == null || start == block.Modified.Count) continue;
            ChunkCoord key = new(slot / inputLayer._rows, slot % inputLayer._rows);
            int chunkX = checked((int)inputLayer._geometry.GetChunkStartX(key));
            int chunkY = inputLayer._geometry.GetChunkStartY(key);
            for (int i = start; i < block.Modified.Count; i++)
            {
                int index = block.Modified[i];
                int x = chunkX + index / inputLayer._geometry.Height, y = chunkY + index % inputLayer._geometry.Height;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x + 1);
                bottom = Math.Max(bottom, y + 1);
                if (starts != null) block.Dirty[index] = false;
            }
            if (starts != null) starts[slot] = block.Modified.Count;
        }
        return right == 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right, bottom);
    }

    internal static void ProjectHiveOrigins(this PassLayer layer, ChunkGenContext context)
    {
        Rectangle target = new(context.RegionStartX, context.ChunkStartY, context.Geometry.Width, context.Geometry.Height);
        foreach ((StructureType type, int x, int y, Rectangle footprint) in layer.PlacedStructures)
        {
            if (!target.IntersectsWith(footprint)) continue;
            long globalX = context.GlobalX(x - target.Left);
            ChunkCoord owner = context.Geometry.GetChunkCoord(globalX, y);
            if (owner == context.Coord)
            {
                if (context.Chunk.StructureOrigins.Exists(origin => origin.Type == type && origin.OriginX == globalX && origin.OriginY == y)) continue;
                int width = 2 * Math.Max(x - footprint.Left, footprint.Right - x);
                int height = 2 * Math.Max(y - footprint.Top, footprint.Bottom - y);
                int seed = new ChunkRandomState(layer._settings.Seed, globalX).HashRange(y, ShapeSalt, 0, int.MaxValue);
                StructureOrigin origin = new(type, globalX, y, width, height, seed);
                context.Chunk.StructureOrigins.Add(origin);
            }
            else if (!context.Chunk.StructureReferences.Exists(reference => reference.Type == type && reference.OriginX == globalX))
            {
                context.Chunk.StructureReferences.Add(new StructureReference(type, owner.X, globalX));
            }
        }
    }

    // 拒绝的蜂巢不得改写同一来源内已接受的蜂巢。只隔离实际触及的页，探测直接读父试画。
    internal sealed class SourceField : PassLayer
    {
        private readonly PassLayer _parent;

        internal SourceField(PassLayer layer, int seed) : base(layer, layer._version, -1, layer.Contract, new Random(seed))
        {
            _parent = layer;
            TargetSlot = layer.TargetSlot;
            _blocks = new JungleBlock?[layer._blocks.Length];
        }

        protected internal override JungleBlock LoadInput(ChunkCoord key)
        {
            int slot = checked((int)key.X * _rows + key.Y);
            int buffer = BufferSlot(slot);
            JungleBlock source = _parent._blocks[buffer] ??= _parent.LoadInput(key);
            JungleBlock isolated = _region.TrialBlocks.TryPop(out JungleBlock? spare) ? spare : new(trial: true);
            source.Tiles.CopyTo(isolated.Tiles, 0);
            LoadedSlots.Add(slot);
            return isolated;
        }

        internal void ReleaseInputs()
        {
            foreach (int slot in LoadedSlots)
            {
                int buffer = BufferSlot(slot);
                JungleBlock block = _blocks[buffer]!;
                block.Modified.Clear();
                block.Dirty.SetAll(false);
                if (_region.TrialBlocks.Count < 8) _region.TrialBlocks.Push(block);
                _blocks[buffer] = null;
            }
            LoadedSlots.Clear();
        }

        internal bool FitsSourceDomain(Rectangle footprint)
        {
            // 刷帧和幼虫重放的邻侧输入也不能落在这个边界上。
            bool fits = footprint.Left >= InputEdgeGuard && footprint.Right <= _settings.Width - InputEdgeGuard;
            foreach (Point larva in LarvaPositions)
                if (larva.X < SiteMargin || larva.X >= _settings.Width - SiteMargin) fits = false;
            return fits;
        }

        internal bool OverlapsHive(Rectangle area)
        {
            bool overlaps = false;
            foreach (Rectangle occupied in _parent.Structures)
            {
                if (!area.IntersectsWith(occupied)) continue;
                overlaps = true;
                break;
            }
            return overlaps;
        }

        internal void Commit()
        {
            foreach (int slot in LoadedSlots)
            {
                JungleBlock block = _blocks[BufferSlot(slot)]!;
                if (block.Modified.Count == 0) continue;
                ChunkCoord key = new(slot / _rows, slot % _rows);
                int left = checked((int)_geometry.GetChunkStartX(key)), top = _geometry.GetChunkStartY(key);
                foreach (int index in block.Modified)
                    _parent.Cell(left + index / _geometry.Height, top + index % _geometry.Height, true) = block.Tiles[index];
            }
            foreach ((ChunkCoord key, List<(int X, int Y, int Order)> queue) in Water)
            {
                Dictionary<ChunkCoord, List<(int X, int Y)>> trial = _parent.TrialWater!;
                if (!trial.TryGetValue(key, out List<(int X, int Y)>? output)) trial.Add(key, output = new());
                foreach ((int x, int y, _) in queue)
                    if (!output.Contains((x, y))) output.Add((x, y));
            }
            ReleaseInputs();
            _parent.LiquidCount = LiquidCount;
            if (LastMaterialMerge is Edge merged) _parent.LastMaterialMerge = merged;
        }
    }
}
