using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class LateObjectPlacement
{
    internal static void FrameLateWall(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot tile = inputLayer.Cell(x,y);
        if (tile.WallType != 0)
        {
            int mask = (inputLayer.Cell(x,y-1).WallType != 0 ? 1 : 0) | (inputLayer.Cell(x-1,y).WallType != 0 ? 2 : 0) |
                (inputLayer.Cell(x+1,y).WallType != 0 ? 4 : 0) | (inputLayer.Cell(x,y+1).WallType != 0 ? 8 : 0);
            ushort bits = DecorationFraming.DesertWallFrame(mask,x,y,tile.WallFrameBits & 3);
            if (tile.WallFrameBits != bits) inputLayer.Cell(x,y,true).WallFrameBits = bits;
        }
    }

    internal static void FrameLatePlacement(this PassLayer inputLayer, int x, int y, ushort placing)
    {
        if (inputLayer.FramingPiles) { inputLayer.FramePileSquare(x, y); return; }
        if (placing != 77) { inputLayer.FrameStructureNeighbors(x,y); return; }
        for (int col=x-1;col<=x+1;col++)
            for(int row=y-1;row<=y+1;row++)
            {
                TileSnapshot tile=inputLayer.Cell(col,row);
                if(tile.LiquidAmount>0 && !tile.CheckingLiquid && (!tile.HasTile || tile.Inactive || !inputLayer.LateSolid(tile.TileType) || tile.TileType==546 || inputLayer._settings.StructureRules.IsPlatform(tile.TileType)) && inputLayer.LiquidCount<ActiveLiquidLimit+BufferedLiquidLimit) inputLayer.QueueFrameLiquid(col,row);
                UnderworldPass.FrameHellNeighbor(inputLayer, col,row,0,col==x && row==y,underworld:true);
            }
    }

    internal static bool LateSupport(this PassLayer inputLayer, int x,int y)
    {
        TileSnapshot tile=inputLayer.Cell(x,y);
        bool supportedSlope = tile.Slope == 0 || inputLayer.FramingPiles && inputLayer._settings.StructureRules.IsPlatform(tile.TileType) && tile.Slope is 1 or 2;
        return tile.HasTile && !tile.Inactive && supportedSlope && !tile.HalfBlock && inputLayer.LateSolid(tile.TileType);
    }

    internal static bool LateSolid(this PassLayer inputLayer, ushort type) => inputLayer._lateSolid[type];

    internal static void PlaceLateObject(this PassLayer inputLayer, int x, int y, ushort type, int style = 0)
    {
        if (type is 10 or 15 or 91) { inputLayer.PlaceStructureObject(x, y, type, style); return; }
        if (x < 5 || x > inputLayer._settings.Width - 5 || y < 5 || y > inputLayer._settings.Height - 5 || !inputLayer.FramingPiles && (x == inputLayer._settings.Width - 5 || y == inputLayer._settings.Height - 5)) return;
        ref TileSnapshot anchor = ref inputLayer.Cell(x,y);
        if (inputLayer._lateInput.ResetFrame[type] && (!anchor.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(anchor.TileType)))
        {
            anchor = ref inputLayer.Cell(x, y, true);
            anchor.FrameX = anchor.FrameY = 0;
            anchor.HalfBlock = false;
        }
        if (anchor.HasTile && inputLayer.LateSolid(type)) return;
        int width = 3;
        int height = 2;
        int left = x-1, top = y-height+1;
        bool fits = true;
        for (int col=left;col<left+width;col++)
        {
            fits &= inputLayer.LateSupport(col, y + 1);
            for (int row=top;row<=y;row++) fits &= !inputLayer.Cell(col,row).HasTile;
        }
        if (fits)
            for (int col=left;col<left+width;col++)
                for (int row=top;row<=y;row++)
                {
                    ref TileSnapshot tile=ref inputLayer.Cell(col,row,true);
                    tile.HasTile=true; tile.TileType=type; tile.FrameX=(short)(style*54+(col-left)*18); tile.FrameY=(short)((row-top)*18);
                }
        if(type!=488) inputLayer.FrameLatePlacement(x,y,type);
        if (inputLayer.Cell(x, y).HasTile)
        {
            if (inputLayer._settings.StructureRules.BlocksWaterDrawing(anchor.TileType)) inputLayer.SquareWallFrame(x,y);
            inputLayer.FrameLatePlacement(x,y,type);
        }
    }
}
