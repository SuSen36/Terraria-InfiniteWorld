using System;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>沿地表上方的下落材料查找下方支撑，按 ResetToType 填平空隙。</summary>
public sealed class GravitatingSandPass : MaterialPass
{
    public GravitatingSandPass()
        : base("Gravitating Sand", 1.0f, PassReadScope.TargetPlusLocalNeighbor)
    {
    }

    internal override void Apply(MaterialInput input)
    {
        GemsPass.SandPage page = input.Region.Gems!.Pages[checked((int)input.Owner.X)];
        DungeonFootprint? dungeon = DungeonFootprint.For(input.Region);
        if (page.Supports == null)
        {
            // 同列的支撑可能落在更低的纵向块。记录跨度，投影时只裁写本块。
            GemsPass.MaterialRows rows = page.Rows;
            page.Supports = new();
            for (int x = input.Left; x < input.Left + input.Geometry.Width; x++)
            {
                int solidY = -1;
                int first = (x - rows.Left) * rows.FallingWords;
                for (int word = rows.FallingWords - 1; word >= 0; word--)
                {
                    ulong candidates = rows.Falling[first + word];
                    while (candidates != 0)
                    {
                        int bit = BitOperations.Log2(candidates);
                        candidates &= ~(1UL << bit);
                        int y = (word << 6) + bit;
                        TileSnapshot source = page.Read(x, y);
                        ushort type = source.TileType;
                        if (!source.HasTile || source.Inactive || !TileID.Sets.Falling[type] || !SolidGenerationMaterial(type)) continue;
                        bool supported = solidY == y + 1;
                        solidY = y;
                        if (supported) continue;
                        int support = y + 1;
                        while (support < rows.Height)
                        {
                            TileSnapshot tile = page.Read(x, support);
                            if (tile.HasTile && !tile.Inactive && SolidGenerationMaterial(tile.TileType)) break;
                            support++;
                        }
                        if (support < rows.Height && support > y + 1) page.Supports.Add((x, y, support, type));
                    }
                }
            }
            page.Finish(checked((int)input.Owner.X));
        }
        foreach ((int x, int start, int end, ushort type) in page.Supports)
        {
            int stop = Math.Min(end, input.Top + input.Geometry.Height);
            for (int y = Math.Max(start, input.Top); y < stop; y++)
            {
                if (dungeon != null && dungeon[x, y]) continue;
                ref TileSnapshot tile = ref input[x - input.Left, y - input.Top];
                tile = new TileSnapshot { TileType = type, HasTile = true, WallType = tile.WallType };
                input.Changed(x - input.Left, y - input.Top);
            }
        }
    }
}
