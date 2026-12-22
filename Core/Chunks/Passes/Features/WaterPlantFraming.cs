using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class WaterPlantFraming
{
    internal static void FrameFinalWaterPlant(this PassLayer inputLayer, int x, int y)
    {
        ref TileSnapshot tile = ref inputLayer.Cell(x, y);
        if (tile.HasTile)
        {
            switch (tile.TileType)
            {
                case 518: inputLayer.CheckLilyPad(x, y); break;
                case 519: WaterPlantsPass.CheckCatTail(inputLayer, (x, y)); break;
                case 549: WaterPlantsPass.CheckUnderwaterPlant(inputLayer, (x, y)); break;
                case 571: WaterPlantsPass.CheckBamboo(inputLayer, (x, y)); break;
            }
        }
    }

    // 最终清理也会直接检查睡莲，不经过装饰帧的 HasTile 门槛。
    internal static void CheckLilyPad(this PassLayer inputLayer, int x, int y)
    {
        if (!WaterPlantsPass.TryFrameLilyPad(inputLayer, (x, y))) inputLayer.KillDecorationTile(x, y);
    }
}
