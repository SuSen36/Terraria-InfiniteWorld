using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

internal static class MicroBiomeFraming
{
    internal static bool FrameMicroDecoration(this PassLayer inputLayer, int x, int y, int material)
    {
        bool handled = inputLayer.HasMicroRules;
        if (handled && material == 5)
        {
            inputLayer.CheckTree(x, y);
        }
        else if (handled)
        {
            handled = inputLayer.MicroActions.FrameMicroDecoration(x, y, material);
        }
        return handled;
    }

    internal static void FrameMicroHerb(this PassLayer inputLayer, int x, int y)
    {
        ref TileSnapshot herb = ref inputLayer.Cell(x, y, true);
        TileSnapshot ground = inputLayer.Cell(x, y + 1);
        herb.FrameY = 0;
        int style = herb.FrameX / 18;
        bool valid = ground.HasTile && !ground.Inactive && !ground.HalfBlock;
        if (valid)
        {
            valid = ground.TileType is 78 or 380 || style switch
            {
                0 => ground.TileType is 109 or 2 or 477 or 492, 1 => ground.TileType == 60,
                2 => ground.TileType is 0 or 59, 3 => ground.TileType is 661 or 662 or 199 or 203 or 23 or 25,
                4 => ground.TileType is 53 or 116, 5 => ground.TileType is 57 or 633,
                6 => ground.TileType is 147 or 161 or 163 or 164 or 200, _ => true
            };
            if (style == 5 && herb.TileType != 82 && herb.LiquidType == LiquidID.Lava) herb.TileType = (ushort)(herb.LiquidAmount > 16 ? 84 : 83);
            if (style is >= 0 and <= 6 && style != 5 && herb.LiquidType == LiquidID.Lava && herb.LiquidAmount > 0) valid = false;
        }
        if (!valid && inputLayer._version == ChunkGenerator.RegionalSettleLiquidsAgainVersion) inputLayer.KillDecorationTile(x, y);
        else if (!valid) inputLayer.MicroActions.ExcavateMicroTrack(x, y);
    }
}
