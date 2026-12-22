using System;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class TrapPlacement
{
    private const int FrameSalt = 11308;
    private const int BreakSalt = 11309;

    // 装饰帧回调与海岸物件共用递归保护，拆格时仍须逐格触发邻格更新。
    internal static void FrameBrokenTrapBoulder(this PassLayer inputLayer, int x, int y)
    {
        if (RemoveBrokenTrapsPass.FindBrokenBoulder(inputLayer, new Point(x, y)) is { } broken)
        {
            inputLayer._breakingCoastalObject = true;
            for (int col = broken.Left; col < broken.Left + 2; col++)
            for (int row = broken.Top; row < broken.Top + 2; row++)
                if (inputLayer.Cell(col, row).TileType == broken.Type) inputLayer.KillDecorationTile(col, row);
            inputLayer._breakingCoastalObject = false;
        }
    }

    internal static void FrameTrapNeighbors(this PassLayer inputLayer, int x, int y)
    {
        Random random = inputLayer.FeatureRandom((x, y, FrameSalt));
        LateDecoration.Inputs? previousRules = inputLayer.LateFrameRules;
        bool previousMode = inputLayer.FramingStructureObjects;
        inputLayer.LateFrameRules = inputLayer._lateInput;
        inputLayer.FramingStructureObjects = true;
        for (int col=x-1;col<=x+1;col++)
            for (int row=y-1;row<=y+1;row++)
            {
                inputLayer.Frame(col, row, col == x && row == y);
                TileSnapshot part=inputLayer.Cell(col,row);
                if (!part.HasTile) continue;
                bool altar = false;
                if (inputLayer._breakingTrapObject || !altar && part.TileType is not (12 or 28 or 105 or 138 or 664)) continue;
                int width = altar ? 3 : 2;
                int height=part.TileType==105?3:2;
                int left=col-(part.FrameX/18%width), top=row-(part.FrameY/18%height);
                bool valid=true;
                for(int dx=0;dx<width;dx++)
                {
                    if (altar) valid &= inputLayer.TrapSolidTop(left + dx, top + height) && !TileID.Sets.Boulders[inputLayer.Cell(left + dx, top + height).TileType];
                    else if (!TileID.Sets.Boulders[part.TileType]) valid &= inputLayer.LateSupport(left+dx, top+height);
                    for(int dy=0;dy<height;dy++)
                    {
                        TileSnapshot tile=inputLayer.Cell(left+dx,top+dy);
                        valid &= tile.HasTile && tile.TileType==part.TileType && tile.FrameX/18%width==dx && tile.FrameY/18%height==dy;
                    }
                }
                if (TileID.Sets.Boulders[part.TileType])
                {
                    bool supported = false;
                    for (int dx = 0; dx < 2; dx++)
                    {
                        TileSnapshot below = inputLayer.Cell(left+dx, top+2);
                        ushort above = inputLayer.Cell(left+dx, top-1).TileType;
                        supported |= below.HasTile && !below.Inactive && inputLayer.LateSolid(below.TileType) && !below.HalfBlock && below.Slope is not (1 or 2) || inputLayer._lateInput.BasicChest[above] || TileID.Sets.BasicDresser[above] || TileID.Sets.BasicChestFake[above] || above is 470 or 475;
                    }
                    valid &= supported;
                }
                if(valid) continue;
                inputLayer._breakingTrapObject=true;
                for(int dx=0;dx<width;dx++)
                    for(int dy=0;dy<height;dy++)
                    {
                        TileSnapshot tile=inputLayer.Cell(left+dx,top+dy);
                        if(tile.HasTile && tile.TileType==part.TileType) inputLayer.KillTrapTile(left+dx,top+dy);
                    }
                inputLayer._breakingTrapObject=false;
                if (TileID.Sets.Boulders[part.TileType])
                    for (int dx=-1;dx<=2;dx++) for (int dy=-1;dy<=2;dy++) inputLayer.Frame(left+dx,top+dy);
                if(part.TileType==28)
                {
                    int style=part.FrameY/36;
                    if(style is >=25 and <=30){random.Next(3);random.Next(3);}
                    if(style is >=31 and <=33){int pieces=random.Next(2,5);for(int i=0;i<pieces;i++) random.Next(6);}
                }
            }
        inputLayer.FramingStructureObjects = previousMode;
        inputLayer.LateFrameRules = previousRules;
    }

    internal static bool TrapSolidTop(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot floor = inputLayer.Cell(x, y);
        bool supported = floor.HasTile && !floor.Inactive && !floor.HalfBlock &&
            (inputLayer.LateSolid(floor.TileType) || inputLayer._settings.StructureRules.IsSolidTop(floor.TileType));
        if (supported && floor.Slope is 1 or 2)
        {
            int frame = floor.FrameX / 18;
            supported = inputLayer._settings.StructureRules.IsPlatform(floor.TileType) && frame is (>= 0 and <= 7) or (>= 12 and <= 16) or 25 or 26;
        }
        return supported;
    }

    internal static void ClearTrapTile(this PassLayer inputLayer, int x,int y)
    {
        ref TileSnapshot tile=ref inputLayer.Cell(x,y,true);
        tile.HasTile=false;tile.HalfBlock=false;tile.Slope=0;tile.Inactive=false;
    }

    internal static void KillTrapTile(this PassLayer inputLayer, int x,int y)
    {
        Random random = inputLayer.FeatureRandom((x, y, BreakSalt));
        TileSnapshot current = inputLayer.Cell(x,y);
        TileSnapshot above = inputLayer.Cell(x,y-1);
        bool protectedSupport = current.HasTile && inputLayer.LateSolid(current.TileType) && above.HasTile && above.TileType != current.TileType && (TileID.Sets.PreventsTileRemovalIfOnTopOfIt[above.TileType] || above.TileType == 77 || inputLayer._lateInput.BasicChest[above.TileType]);
        if (protectedSupport && TileID.Sets.IsATreeTrunk[above.TileType]) protectedSupport = !(above.FrameX == 66 && above.FrameY is >= 0 and <= 44 || above.FrameX == 88 && above.FrameY is >= 66 and <= 110 || above.FrameY >= 198);
        if(current.HasTile && !protectedSupport)
        {
            // 每一颗碎屑均由建图 RNG 选择材质，专服也会消耗。
            if (current.TileType == 25 || current.TileType == 31 && current.FrameX < 36)
                for (int particle = 0; particle < 10; particle++) random.Next(2);
            ref TileSnapshot tile=ref inputLayer.Cell(x,y,true);tile.HasTile=tile.HalfBlock=tile.Inactive=false;
            if (inputLayer._settings.StructureRules.BlocksWaterDrawing(tile.TileType)) inputLayer.SquareWallFrame(x,y);tile.TileType=0;tile.TileColor=0;tile.TileFrameNumber=0;tile.FrameX=tile.FrameY=-1;tile.FullbrightBlock=tile.InvisibleBlock=false;
            inputLayer.FrameTrapNeighbors(x,y);
        }
    }

    internal static void PlaceTrapObject(this PassLayer inputLayer, int x,int y,ushort type,int style)
    {
        ref TileSnapshot anchor = ref inputLayer.Cell(x, y);
        if (type is 130 or 138 or 664 && anchor.HasTile && inputLayer.LateSolid(type)) return;
        if (inputLayer._lateInput.ResetFrame[type] && (!anchor.HasTile || !inputLayer._settings.StructureRules.IsFrameImportant(anchor.TileType)))
        {
            inputLayer.Cell(x,y,true); anchor.HalfBlock = false; anchor.FrameX = anchor.FrameY = 0;
        }
        if(type is 138 or 664 or 654)
        {
            for (int col = x - 1; col <= x; col++)
            {
                TileSnapshot floor = inputLayer.Cell(col, y + 1);
                if (!inputLayer.LateSupport(col, y + 1) && !(type == 654 && floor.HasTile && !floor.Inactive && inputLayer._settings.DecorationRules.Tables[floor.TileType])) return;
            }
            for(int col=x-1;col<=x;col++)
                for(int row=y-1;row<=y;row++) if(inputLayer.Cell(col,row).HasTile) return;
            for(int col=x-1;col<=x;col++)for(int row=y-1;row<=y;row++)
            {ref TileSnapshot segment=ref inputLayer.Cell(col,row,true);segment.HasTile=true;segment.TileType=type;segment.FrameX=(short)((col-x+1)*18);segment.FrameY=(short)((row-y+1)*18);}
        }
        else
        {
            if(type==135 && (!inputLayer.LateSupport(x,y+1)||inputLayer.Cell(x,y).HasTile)) return;
            ref TileSnapshot tile=ref inputLayer.Cell(x,y,true);tile.HasTile=true;tile.TileType=type;tile.FrameX=0;tile.FrameY=(short)(18*style);
        }
        if(type==135)inputLayer.FrameTrapNeighbors(x,y);
        inputLayer.FrameTrapNeighbors(x,y);
    }
}
