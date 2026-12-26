using System;
using System.Collections.Generic;
using System.Drawing;
using ReLogic.Utilities;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.Chunks.Passes.SurfaceRules;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;

/// <summary>
/// 地牢放置器。负责"在哪里放"（概率、群系、地表检查），
/// 对应原版: WorldGen.AddGenerationPass("Dungeon") 
/// </summary>
public sealed class DungeonPass : StructurePass
{


	public DungeonPass() : base("Dungeon", StructureType.Dungeon, priority: 100, 2.0,
		category: PassCategory.TerrainShape,
		readScope: PassReadScope.TargetPlusLocalNeighbor,
		writeScope: PassWriteScope.TargetChunkOnly)
	{

	}

	internal override int InputVersion => ChunkGenerator.RegionalDungeonVersion;

	public override void Apply(ChunkGenContext ctx)
	{
		RegionalTerrain region = ctx.Region;
		int version = InputVersion;
		PassLayer layer;
		lock (region.GenerationLock)
		{
			layer = ctx.GetPassInput(version);
			if (!layer.Published)
			{
				DungeonLayout layout = new(layer);
				int dungeonLocation = layer._settings.DungeonLocation;
				int startY = layout.FindStartY(dungeonLocation);
				layout.MakeDungeon(dungeonLocation, startY);
				int left = dungeonLocation, right = left + 1, top = startY, bottom = startY + 1;
				foreach (ChunkCoord key in layer.EventOwners)
				{
					JungleBlock block = layer.Region.OwnerInputs[key].Block!;
					int chunkX = checked((int)layer._geometry.GetChunkStartX(key)), chunkY = layer._geometry.GetChunkStartY(key);
					foreach (int index in block.Modified)
					{
						int x = chunkX + index / layer._geometry.Height, y = chunkY + index % layer._geometry.Height;
						left = Math.Min(left, x);
						right = Math.Max(right, x + 1);
						top = Math.Min(top, y);
						bottom = Math.Max(bottom, y + 1);
					}
				}
				Rectangle bounds = Rectangle.FromLTRB(left, top, right, bottom);
				layer.Structures.Add(bounds);
				layer.PlacedStructures.Add((StructureType.Dungeon, dungeonLocation, startY, bounds));
				layer.BindEvents();
				if (layer.Dungeon is { } dungeon) ctx.TerrainProfile.DungeonEntrances?.Publish(dungeon.Entrance);
			}
		}
		if (!ctx.IsPreparingInput)
		{
			layer.Project(ctx);
			layer.ProjectStructures(ctx);
		}
	}

    internal sealed record Result(GlobalTilePosition Entrance, GlobalTilePosition Routing, ushort CrackedType, int? FinalX);

    // 入口两段最大外伸 ceil(29×0.6 + 49×1.15 + 2) = 76，最高房间还能横移19格。
    // 沿用母本走廊的100格边距。只查海岸来源，不创建海滩层，也不消耗地牢随机流。
    private const int CoastMargin = 100;

    internal static int ResolveLocation(TerrainProfile profile, long regionIndex)
    {
        TerrainRegionSettings settings = profile.Regions!;
        int x = settings.DungeonLocation;
        Int128 origin = (Int128)regionIndex * settings.Width;
        Int128 axis = origin + x;
        if (x > 0 && x < settings.Width && profile.PublishedLevels != null &&
            BeachesPass.OceanBasin.FirstOverlap(profile, (axis - CoastMargin, axis + CoastMargin + 1)) is { } coast)
        {
            int west = checked((int)(coast.Left - origin)) - CoastMargin - 1;
            int east = checked((int)(coast.Right - origin)) + CoastMargin;
            // 优先留在Reset原选址带；狭窄世界放不下时向内陆让出完整入口。
            const int beachGap = 50;
            bool left = x < settings.Width / 2;
            bool westFits = left ? west >= settings.LeftBeach + beachGap : west >= settings.Width * 4 / 5;
            bool eastFits = left ? east < settings.Width / 5 : east < settings.RightBeach - beachGap;
            if (westFits && eastFits) x = x - west < east - x ? west : east;
            else if (westFits || eastFits) x = westFits ? west : east;
            else x = left ? east : west;
        }
        return x;
    }

    private sealed class DungeonLayout(PassLayer layer)
    {
        private const ushort DungeonTreeWood = TileID.LivingWood;

        private const ushort DungeonTreeWall = WallID.LivingWoodUnsafe;

        private int _dEnteranceX, _numDRooms, _numDDoors, _numDungeonPlatforms;
        private int _coastLeft = int.MinValue, _coastRight = int.MaxValue;

        private int _dungeonX, _dungeonY, _dMinX, _dMinY, _dMaxX, _dMaxY;

        private bool _dungeonLake, _dSurface;

        private double _dxStrength1, _dxStrength2, _dyStrength1, _dyStrength2;

        private Vector2D _lastDungeonHall;

        private int[] _dRoomX = new int[100];

        private int[] _dRoomY = new int[100];

        private int[] _dRoomT = new int[100];

        private int[] _dRoomB = new int[100];

        private int[] _dRoomL = new int[100];

        private int[] _dRoomR = new int[100];

        private bool[] _dRoomTreasure = new bool[100];

        private int[] _dRoomSize = new int[100];

        private int[] _DDoorX = new int[500];

        private int[] _DDoorY = new int[500];

        private int[] _DDoorPos = new int[500];

        private int[] _dungeonPlatformX = new int[500];

        private int[] _dungeonPlatformY = new int[500];

        internal int FindStartY(int dungeonLocation)
        {
            if (dungeonLocation <= 0 || dungeonLocation >= layer._settings.Width) throw new InvalidOperationException("Dungeon requires Reset dungeonLocation.");
            layer.SelectEventColumn(dungeonLocation);
            int num = (int)((layer._region._worldSurface + layer._region._rockLayer) / 2.0) + layer._random.Next(-200, 200);
            int num2 = (int)((layer._region._worldSurface + layer._region._rockLayer) / 2.0) + 200;
            int i = num;
            bool flag = false;
            for (int j = 0; j < 10; j++)
            {
                if (layer.SolidCell(dungeonLocation, i + j))
                {
                    flag = true;
                    break;
                }
            }
            if (!flag)
            {
                for (; i < num2 && !layer.SolidCell(dungeonLocation, i + 10); i++)
                {
                }
            }
            if (layer._settings.Drunk)
            {
                i = (int)layer._region._worldSurface + 70;
            }
            return i;
        }

        internal void MakeDungeon(int x, int y)
        {
            // 楼梯从最高房间起步。复用前置海沙的稀疏来源，只在朝向岸线时折返，不切断通道。
            if (layer.Region.Profile.PublishedLevels != null)
            {
                foreach (BeachesPass.OceanBasin.Cell coast in layer.Region._ocean.Value.Cells)
                {
                    int center = checked((int)(coast.Center - (Int128)layer.RegionOriginX));
                    if (center < x) _coastLeft = Math.Max(_coastLeft, center + coast.Radius + CoastMargin);
                    else _coastRight = Math.Min(_coastRight, center - coast.Radius - CoastMargin - 1);
                }
            }
            _dEnteranceX = 0;
            _numDRooms = 0;
            _numDDoors = 0;
            _numDungeonPlatforms = 0;
            int num = layer._random.Next(3);
            layer._random.Next(3);
            if (layer._settings.Remix)
            {
                num = (layer._settings.Crimson ? 2 : 0);
            }
            ushort num2;
            int num3;
            switch (num)
            {
            case 0:
                num2 = 41;
                num3 = 7;
                layer._crackedType = 481;
                break;
            case 1:
                num2 = 43;
                num3 = 8;
                layer._crackedType = 482;
                break;
            default:
                num2 = 44;
                num3 = 9;
                layer._crackedType = 483;
                break;
            }

            _dungeonLake = true;
            _numDDoors = 0;
            _numDungeonPlatforms = 0;
            _numDRooms = 0;
            _dungeonX = x;
            _dungeonY = y;
            _dMinX = x;
            _dMaxX = x;
            _dMinY = y;
            _dMaxY = y;
            _dxStrength1 = layer._random.Next(25, 30);
            _dyStrength1 = layer._random.Next(20, 25);
            _dxStrength2 = layer._random.Next(35, 50);
            _dyStrength2 = layer._random.Next(10, 15);
            double num4 = layer._settings.Width / 60;
            num4 += (double)layer._random.Next(0, (int)(num4 / 3.0));

            int num6 = 5;
            DungeonRoom(_dungeonX, _dungeonY, num2, num3);
            while (num4 > 0.0)
            {
                if (_dungeonX < _dMinX)
                {
                    _dMinX = _dungeonX;
                }
                if (_dungeonX > _dMaxX)
                {
                    _dMaxX = _dungeonX;
                }
                if (_dungeonY > _dMaxY)
                {
                    _dMaxY = _dungeonY;
                }
                num4 -= 1.0;

                if (num6 > 0)
                {
                    num6--;
                }
                if ((num6 == 0) & (layer._random.Next(3) == 0))
                {
                    num6 = 5;
                    if (layer._random.Next(2) == 0)
                    {
                        int dungeonX = _dungeonX;
                        int dungeonY = _dungeonY;
                        DungeonHalls(_dungeonX, _dungeonY, num2, num3);
                        if (layer._random.Next(2) == 0)
                        {
                            DungeonHalls(_dungeonX, _dungeonY, num2, num3);
                        }
                        DungeonRoom(_dungeonX, _dungeonY, num2, num3);
                        _dungeonX = dungeonX;
                        _dungeonY = dungeonY;
                    }
                    else
                    {
                        DungeonRoom(_dungeonX, _dungeonY, num2, num3);
                    }
                }
                else
                {
                    DungeonHalls(_dungeonX, _dungeonY, num2, num3);
                }
            }
            DungeonRoom(_dungeonX, _dungeonY, num2, num3);
            int num7 = _dRoomX[0];
            int num8 = _dRoomY[0];
            for (int i = 0; i < _numDRooms; i++)
            {
                if (_dRoomY[i] < num8)
                {
                    num7 = _dRoomX[i];
                    num8 = _dRoomY[i];
                }
            }
            _dungeonX = num7;
            _dungeonY = num8;
            _dEnteranceX = num7;
            _dSurface = false;
            num6 = 5;
            if (layer._settings.Drunk)
            {
                _dSurface = true;
            }
            while (!_dSurface)
            {
                if (num6 > 0)
                {
                    num6--;
                }
                if (num6 == 0 && layer._random.Next(5) == 0 && (double)_dungeonY > layer._region._worldSurface + 100.0)
                {
                    num6 = 10;
                    int dungeonX2 = _dungeonX;
                    int dungeonY2 = _dungeonY;
                    DungeonHalls(_dungeonX, _dungeonY, num2, num3, forceX: true);
                    DungeonRoom(_dungeonX, _dungeonY, num2, num3);
                    _dungeonX = dungeonX2;
                    _dungeonY = dungeonY2;
                }
                DungeonStairs(_dungeonX, _dungeonY, num2, num3);
            }
            DungeonEnt(_dungeonX, _dungeonY, num2, num3);

            int num9 = layer._settings.Width * 2;
            int num10;
            for (num10 = 0; num10 < num9; num10++)
            {
                int i2 = layer._random.Next(_dMinX, _dMaxX);
                int num11 = _dMinY;
                if ((double)num11 < layer._region._worldSurface)
                {
                    num11 = (int)layer._region._worldSurface;
                }
                int j = layer._random.Next(num11, _dMaxY);
                num10 = ((!DungeonPitTrap(i2, j, num2, num3)) ? (num10 + 1) : (num10 + 1500));
            }
            for (int k = 0; k < _numDRooms; k++)
            {
                layer.SelectEventColumn(_dRoomX[k]);
                for (int l = _dRoomL[k]; l <= _dRoomR[k]; l++)
                {
                    if (!layer.Cell(l, _dRoomT[k] - 1).HasTile)
                    {
                        _dungeonPlatformX[_numDungeonPlatforms] = l;
                        _dungeonPlatformY[_numDungeonPlatforms] = _dRoomT[k] - 1;
                        _numDungeonPlatforms++;
                        break;
                    }
                }
                for (int m = _dRoomL[k]; m <= _dRoomR[k]; m++)
                {
                    if (!layer.Cell(m, _dRoomB[k] + 1).HasTile)
                    {
                        _dungeonPlatformX[_numDungeonPlatforms] = m;
                        _dungeonPlatformY[_numDungeonPlatforms] = _dRoomB[k] + 1;
                        _numDungeonPlatforms++;
                        break;
                    }
                }
                for (int n = _dRoomT[k]; n <= _dRoomB[k]; n++)
                {
                    if (!layer.Cell(_dRoomL[k] - 1, n).HasTile)
                    {
                        _DDoorX[_numDDoors] = _dRoomL[k] - 1;
                        _DDoorY[_numDDoors] = n;
                        _DDoorPos[_numDDoors] = -1;
                        _numDDoors++;
                        break;
                    }
                }
                for (int num12 = _dRoomT[k]; num12 <= _dRoomB[k]; num12++)
                {
                    if (!layer.Cell(_dRoomR[k] + 1, num12).HasTile)
                    {
                        _DDoorX[_numDDoors] = _dRoomR[k] + 1;
                        _DDoorY[_numDDoors] = num12;
                        _DDoorPos[_numDDoors] = 1;
                        _numDDoors++;
                        break;
                    }
                }
            }

            int num13 = 0;
            int num14 = 1000;
            int num15 = 0;
            int num16 = layer._settings.Width / 100;
            if (layer._settings.Good)
            {
                num16 *= 3;
            }
            while (num15 < num16)
            {
                num13++;
                int num17 = layer._random.Next(_dMinX, _dMaxX);
                int num18 = layer._random.Next((int)layer._region._worldSurface + 25, _dMaxY);
                if (layer._settings.Drunk)
                {
                    num18 = layer._random.Next(_dungeonY + 25, _dMaxY);
                }
                layer.SelectEventColumn(num17);
                int num19 = num17;
                if (layer.Cell(num17, num18).WallType == num3 && !layer.Cell(num17, num18).HasTile)
                {
                    int num20 = 1;
                    if (layer._random.Next(2) == 0)
                    {
                        num20 = -1;
                    }
                    for (; !layer.Cell(num17, num18).HasTile; num18 += num20)
                    {
                    }
                    if (layer.Cell(num17 - 1, num18).HasTile && layer.Cell(num17 + 1, num18).HasTile && layer.Cell(num17 - 1, num18).TileType != layer._crackedType && !layer.Cell(num17 - 1, num18 - num20).HasTile && !layer.Cell(num17 + 1, num18 - num20).HasTile)
                    {
                        num15++;
                        int num21 = layer._random.Next(5, 13);
                        while (layer.Cell(num17 - 1, num18).HasTile && layer.Cell(num17 - 1, num18).TileType != layer._crackedType && layer.Cell(num17, num18 + num20).HasTile && layer.Cell(num17, num18).HasTile && !layer.Cell(num17, num18 - num20).HasTile && num21 > 0)
                        {
                            layer.Cell(num17, num18, true).TileType = 48;
                            if (!layer.Cell(num17 - 1, num18 - num20).HasTile && !layer.Cell(num17 + 1, num18 - num20).HasTile)
                            {
                                layer.Cell(num17, num18 - num20, true).Slope = 0;
                        layer.Cell(num17, num18 - num20, true).HalfBlock = false;
                                layer.Cell(num17, num18 - num20, true).TileType = 48;
                                layer.Cell(num17, num18 - num20, true).HasTile = true;
                                layer.Cell(num17, num18 - num20 * 2, true).Slope = 0;
                        layer.Cell(num17, num18 - num20 * 2, true).HalfBlock = false;
                                layer.Cell(num17, num18 - num20 * 2, true).TileType = 48;
                                layer.Cell(num17, num18 - num20 * 2, true).HasTile = true;
                            }
                            num17--;
                            num21--;
                        }
                        num21 = layer._random.Next(5, 13);
                        num17 = num19 + 1;
                        while (layer.Cell(num17 + 1, num18).HasTile && layer.Cell(num17 + 1, num18).TileType != layer._crackedType && layer.Cell(num17, num18 + num20).HasTile && layer.Cell(num17, num18).HasTile && !layer.Cell(num17, num18 - num20).HasTile && num21 > 0)
                        {
                            layer.Cell(num17, num18, true).TileType = 48;
                            if (!layer.Cell(num17 - 1, num18 - num20).HasTile && !layer.Cell(num17 + 1, num18 - num20).HasTile)
                            {
                                layer.Cell(num17, num18 - num20, true).Slope = 0;
                        layer.Cell(num17, num18 - num20, true).HalfBlock = false;
                                layer.Cell(num17, num18 - num20, true).TileType = 48;
                                layer.Cell(num17, num18 - num20, true).HasTile = true;
                                layer.Cell(num17, num18 - num20 * 2, true).Slope = 0;
                        layer.Cell(num17, num18 - num20 * 2, true).HalfBlock = false;
                                layer.Cell(num17, num18 - num20 * 2, true).TileType = 48;
                                layer.Cell(num17, num18 - num20 * 2, true).HasTile = true;
                            }
                            num17++;
                            num21--;
                        }
                    }
                }
                if (num13 > num14)
                {
                    num13 = 0;
                    num15++;
                }
            }
            num13 = 0;
            num14 = 1000;
            num15 = 0;

            while (num15 < num16)
            {
                num13++;
                int num22 = layer._random.Next(_dMinX, _dMaxX);
                int num23 = layer._random.Next((int)layer._region._worldSurface + 25, _dMaxY);
                layer.SelectEventColumn(num22);
                int num24 = num23;
                if (layer.Cell(num22, num23).WallType == num3 && !layer.Cell(num22, num23).HasTile)
                {
                    int num25 = 1;
                    if (layer._random.Next(2) == 0)
                    {
                        num25 = -1;
                    }
                    while (num22 > 5 && num22 < layer._settings.Width - 5 && !layer.Cell(num22, num23).HasTile)
                    {
                        num22 += num25;
                        if (num22 % ChunkGeometry.DefaultWidth == (num25 > 0 ? 0 : ChunkGeometry.DefaultWidth - 1)) layer.SelectEventColumn(num22);
                    }
                    if (layer.Cell(num22, num23 - 1).HasTile && layer.Cell(num22, num23 + 1).HasTile && layer.Cell(num22, num23 - 1).TileType != layer._crackedType && !layer.Cell(num22 - num25, num23 - 1).HasTile && !layer.Cell(num22 - num25, num23 + 1).HasTile)
                    {
                        num15++;
                        int num26 = layer._random.Next(5, 13);
                        while (layer.Cell(num22, num23 - 1).HasTile && layer.Cell(num22, num23 - 1).TileType != layer._crackedType && layer.Cell(num22 + num25, num23).HasTile && layer.Cell(num22, num23).HasTile && !layer.Cell(num22 - num25, num23).HasTile && num26 > 0)
                        {
                            layer.Cell(num22, num23, true).TileType = 48;
                            if (!layer.Cell(num22 - num25, num23 - 1).HasTile && !layer.Cell(num22 - num25, num23 + 1).HasTile)
                            {
                                layer.Cell(num22 - num25, num23, true).TileType = 48;
                                layer.Cell(num22 - num25, num23, true).HasTile = true;
                                layer.Cell(num22 - num25, num23, true).Slope = 0;
                        layer.Cell(num22 - num25, num23, true).HalfBlock = false;
                                layer.Cell(num22 - num25 * 2, num23, true).TileType = 48;
                                layer.Cell(num22 - num25 * 2, num23, true).HasTile = true;
                                layer.Cell(num22 - num25 * 2, num23, true).Slope = 0;
                        layer.Cell(num22 - num25 * 2, num23, true).HalfBlock = false;
                            }
                            num23--;
                            num26--;
                        }
                        num26 = layer._random.Next(5, 13);
                        num23 = num24 + 1;
                        while (layer.Cell(num22, num23 + 1).HasTile && layer.Cell(num22, num23 + 1).TileType != layer._crackedType && layer.Cell(num22 + num25, num23).HasTile && layer.Cell(num22, num23).HasTile && !layer.Cell(num22 - num25, num23).HasTile && num26 > 0)
                        {
                            layer.Cell(num22, num23, true).TileType = 48;
                            if (!layer.Cell(num22 - num25, num23 - 1).HasTile && !layer.Cell(num22 - num25, num23 + 1).HasTile)
                            {
                                layer.Cell(num22 - num25, num23, true).TileType = 48;
                                layer.Cell(num22 - num25, num23, true).HasTile = true;
                                layer.Cell(num22 - num25, num23, true).Slope = 0;
                        layer.Cell(num22 - num25, num23, true).HalfBlock = false;
                                layer.Cell(num22 - num25 * 2, num23, true).TileType = 48;
                                layer.Cell(num22 - num25 * 2, num23, true).HasTile = true;
                                layer.Cell(num22 - num25 * 2, num23, true).Slope = 0;
                        layer.Cell(num22 - num25 * 2, num23, true).HalfBlock = false;
                            }
                            num23++;
                            num26--;
                        }
                    }
                }
                if (num13 > num14)
                {
                    num13 = 0;
                    num15++;
                }
            }

            for (int num27 = 0; num27 < _numDDoors; num27++)
            {
                layer.SelectEventColumn(_DDoorX[num27]);
                int num28 = _DDoorX[num27] - 10;
                int num29 = _DDoorX[num27] + 10;
                int num30 = 100;
                int num31 = 0;
                int num32 = 0;
                int num33 = 0;
                for (int num34 = num28; num34 < num29; num34++)
                {
                    bool flag = true;
                    int num35 = _DDoorY[num27];
                    while (num35 > 10 && !layer.Cell(num34, num35).HasTile)
                    {
                        num35--;
                    }
                    if (!(layer.Cell(num34, num35).TileType is 41 or 43 or 44))
                    {
                        flag = false;
                    }
                    num32 = num35;
                    for (num35 = _DDoorY[num27]; !layer.Cell(num34, num35).HasTile; num35++)
                    {
                    }
                    if (!(layer.Cell(num34, num35).TileType is 41 or 43 or 44))
                    {
                        flag = false;
                    }
                    num33 = num35;
                    if (num33 - num32 < 3)
                    {
                        continue;
                    }
                    int num36 = num34 - 20;
                    int num37 = num34 + 20;
                    int num38 = num33 - 10;
                    int num39 = num33 + 10;
                    for (int num40 = num36; num40 < num37; num40++)
                    {
                        for (int num41 = num38; num41 < num39; num41++)
                        {
                            if (layer.Cell(num40, num41).HasTile && layer.Cell(num40, num41).TileType == 10)
                            {
                                flag = false;
                                break;
                            }
                        }
                    }
                    if (flag)
                    {
                        for (int num42 = num33 - 3; num42 < num33; num42++)
                        {
                            for (int num43 = num34 - 3; num43 <= num34 + 3; num43++)
                            {
                                if (layer.Cell(num43, num42).HasTile)
                                {
                                    flag = false;
                                    break;
                                }
                            }
                        }
                    }
                    if (flag && num33 - num32 < 20)
                    {
                        bool flag2 = false;
                        if (_DDoorPos[num27] == 0 && num33 - num32 < num30)
                        {
                            flag2 = true;
                        }
                        if (_DDoorPos[num27] == -1 && num34 > num31)
                        {
                            flag2 = true;
                        }
                        if (_DDoorPos[num27] == 1 && (num34 < num31 || num31 == 0))
                        {
                            flag2 = true;
                        }
                        if (flag2)
                        {
                            num31 = num34;
                            num30 = num33 - num32;
                        }
                    }
                }
                if (num30 >= 20)
                {
                    continue;
                }
                int num44 = num31;
                int num45 = _DDoorY[num27];
                int num46 = num45;
                for (; !layer.Cell(num44, num45).HasTile; num45++)
                {
                    layer.Cell(num44, num45, true).HasTile = false;
                }
                while (!layer.Cell(num44, num46).HasTile)
                {
                    num46--;
                }
                num45--;
                num46++;
                for (int num47 = num46; num47 < num45 - 2; num47++)
                {
                    layer.Cell(num44, num47, true).Slope = 0;
                        layer.Cell(num44, num47, true).HalfBlock = false;
                    layer.Cell(num44, num47, true).HasTile = true;
                    layer.Cell(num44, num47, true).TileType = num2;
                    if (layer.Cell(num44 - 1, num47).TileType == num2)
                    {
                        layer.Cell(num44 - 1, num47, true).HasTile = false;
                        layer.Cell(num44 - 1, num47, true) = default;
                        layer.Cell(num44 - 1, num47, true).WallType = (ushort)num3;
                    }
                    if (layer.Cell(num44 - 2, num47).TileType == num2)
                    {
                        layer.Cell(num44 - 2, num47, true).HasTile = false;
                        layer.Cell(num44 - 2, num47, true) = default;
                        layer.Cell(num44 - 2, num47, true).WallType = (ushort)num3;
                    }
                    if (layer.Cell(num44 + 1, num47).TileType == num2)
                    {
                        layer.Cell(num44 + 1, num47, true).HasTile = false;
                        layer.Cell(num44 + 1, num47, true) = default;
                        layer.Cell(num44 + 1, num47, true).WallType = (ushort)num3;
                    }
                    if (layer.Cell(num44 + 2, num47).TileType == num2)
                    {
                        layer.Cell(num44 + 2, num47, true).HasTile = false;
                        layer.Cell(num44 + 2, num47, true) = default;
                        layer.Cell(num44 + 2, num47, true).WallType = (ushort)num3;
                    }
                }
                int style = 13;
                if (layer._random.Next(3) == 0)
                {
                    switch (num3)
                    {
                    case 7:
                        style = 16;
                        break;
                    case 8:
                        style = 17;
                        break;
                    case 9:
                        style = 18;
                        break;
                    }
                }
                layer.PlaceFortObject(num44, num45, 10, style);
                num44--;
                int num48 = num45 - 3;
                while (!layer.Cell(num44, num48).HasTile)
                {
                    num48--;
                }
                if (num45 - num48 < num45 - num46 + 5 && (layer.Cell(num44, num48).TileType is 41 or 43 or 44))
                {
                    for (int num49 = num45 - 4 - layer._random.Next(3); num49 > num48; num49--)
                    {
                        layer.Cell(num44, num49, true).Slope = 0;
                        layer.Cell(num44, num49, true).HalfBlock = false;
                        layer.Cell(num44, num49, true).HasTile = true;
                        layer.Cell(num44, num49, true).TileType = num2;
                        if (layer.Cell(num44 - 1, num49).TileType == num2)
                        {
                            layer.Cell(num44 - 1, num49, true).HasTile = false;
                            layer.Cell(num44 - 1, num49, true) = default;
                            layer.Cell(num44 - 1, num49, true).WallType = (ushort)num3;
                        }
                        if (layer.Cell(num44 - 2, num49).TileType == num2)
                        {
                            layer.Cell(num44 - 2, num49, true).HasTile = false;
                            layer.Cell(num44 - 2, num49, true) = default;
                            layer.Cell(num44 - 2, num49, true).WallType = (ushort)num3;
                        }
                    }
                }
                num44 += 2;
                num48 = num45 - 3;
                while (!layer.Cell(num44, num48).HasTile)
                {
                    num48--;
                }
                if (num45 - num48 < num45 - num46 + 5 && (layer.Cell(num44, num48).TileType is 41 or 43 or 44))
                {
                    for (int num50 = num45 - 4 - layer._random.Next(3); num50 > num48; num50--)
                    {
                        layer.Cell(num44, num50, true).HasTile = true;
                        layer.Cell(num44, num50, true).Slope = 0;
                        layer.Cell(num44, num50, true).HalfBlock = false;
                        layer.Cell(num44, num50, true).TileType = num2;
                        if (layer.Cell(num44 + 1, num50).TileType == num2)
                        {
                            layer.Cell(num44 + 1, num50, true).HasTile = false;
                            layer.Cell(num44 + 1, num50, true) = default;
                            layer.Cell(num44 + 1, num50, true).WallType = (ushort)num3;
                        }
                        if (layer.Cell(num44 + 2, num50).TileType == num2)
                        {
                            layer.Cell(num44 + 2, num50, true).HasTile = false;
                            layer.Cell(num44 + 2, num50, true) = default;
                            layer.Cell(num44 + 2, num50, true).WallType = (ushort)num3;
                        }
                    }
                }
                num45++;
                num44--;
                for (int num51 = num45 - 8; num51 < num45; num51++)
                {
                    if (layer.Cell(num44 + 2, num51).TileType == num2)
                    {
                        layer.Cell(num44 + 2, num51, true).HasTile = false;
                        layer.Cell(num44 + 2, num51, true) = default;
                        layer.Cell(num44 + 2, num51, true).WallType = (ushort)num3;
                    }
                    if (layer.Cell(num44 + 3, num51).TileType == num2)
                    {
                        layer.Cell(num44 + 3, num51, true).HasTile = false;
                        layer.Cell(num44 + 3, num51, true) = default;
                        layer.Cell(num44 + 3, num51, true).WallType = (ushort)num3;
                    }
                    if (layer.Cell(num44 - 2, num51).TileType == num2)
                    {
                        layer.Cell(num44 - 2, num51, true).HasTile = false;
                        layer.Cell(num44 - 2, num51, true) = default;
                        layer.Cell(num44 - 2, num51, true).WallType = (ushort)num3;
                    }
                    if (layer.Cell(num44 - 3, num51).TileType == num2)
                    {
                        layer.Cell(num44 - 3, num51, true).HasTile = false;
                        layer.Cell(num44 - 3, num51, true) = default;
                        layer.Cell(num44 - 3, num51, true).WallType = (ushort)num3;
                    }
                }
                layer.Cell(num44 - 1, num45, true).HasTile = true;
                layer.Cell(num44 - 1, num45, true).TileType = num2;
                layer.Cell(num44 - 1, num45, true).Slope = 0;
                        layer.Cell(num44 - 1, num45, true).HalfBlock = false;
                layer.Cell(num44 + 1, num45, true).HasTile = true;
                layer.Cell(num44 + 1, num45, true).TileType = num2;
                layer.Cell(num44 + 1, num45, true).Slope = 0;
                        layer.Cell(num44 + 1, num45, true).HalfBlock = false;
            }
            int[] array = new int[3];
            switch (num3)
            {
            case 7:
                array[0] = 7;
                array[1] = 94;
                array[2] = 95;
                break;
            case 9:
                array[0] = 9;
                array[1] = 96;
                array[2] = 97;
                break;
            default:
                array[0] = 8;
                array[1] = 98;
                array[2] = 99;
                break;
            }
            for (int num52 = 0; num52 < 5; num52++)
            {
                for (int num53 = 0; num53 < 3; num53++)
                {
                    int num54 = layer._random.Next(40, 240);
                    int num55 = layer._random.Next(_dMinX, _dMaxX);
                    int num56 = layer._random.Next(_dMinY, _dMaxY);
                    layer.SelectEventColumn(num55);
                    double radius = num54 * 0.4;
                    int extent = (int)Math.Ceiling(radius) - 1;
                    int top = Math.Max(num56 - extent, (int)layer._region._worldSurface + 1);
                    for (int col = num55 - extent; col <= num55 + extent; col++)
                    {
                        int dx = col - num55;
                        for (int row = top; row <= num56 + extent; row++)
                        {
                            int dy = row - num56;
                            if (dx * dx + dy * dy >= radius * radius) continue;
                            ref readonly TileSnapshot origin = ref layer.Cell(col, row);
                            if (origin.WallType is not (>= 7 and <= 9 or >= 94 and <= 99)) continue;
                            if (origin.WallType == array[num53] && !origin.HasTile) continue;
                            SpreadDungeonWall((col, row, num55), (ushort)array[num53]);
                        }
                    }
                }
            }

            for (int num61 = 0; num61 < _numDungeonPlatforms; num61++)
            {
                int num62 = _dungeonPlatformX[num61];
                int num63 = _dungeonPlatformY[num61];
                int num64 = layer._settings.Width;
                int num65 = 10;
                if ((double)num63 < layer._region._worldSurface + 50.0)
                {
                    num65 = 20;
                }
                for (int num66 = num63 - 5; num66 <= num63 + 5; num66++)
                {
                    layer.SelectEventColumn(num62);
                    int num67 = num62;
                    int num68 = num62;
                    bool flag3 = false;
                    if (layer.Cell(num67, num66).HasTile)
                    {
                        flag3 = true;
                    }
                    else
                    {
                        while (!layer.Cell(num67, num66).HasTile)
                        {
                            num67--;
                            if (num67 % ChunkGeometry.DefaultWidth == ChunkGeometry.DefaultWidth - 1) layer.SelectEventColumn(num67);
                            if (!(layer.Cell(num67, num66).TileType is 41 or 43 or 44) || num67 == 0)
                            {
                                flag3 = true;
                                break;
                            }
                        }
                        layer.SelectEventColumn(num62);
                        while (!layer.Cell(num68, num66).HasTile)
                        {
                            num68++;
                            if (num68 % ChunkGeometry.DefaultWidth == 0) layer.SelectEventColumn(num68);
                            if (!(layer.Cell(num68, num66).TileType is 41 or 43 or 44) || num68 == layer._settings.Width - 1)
                            {
                                flag3 = true;
                                break;
                            }
                        }
                    }
                    if (flag3 || num68 - num67 > num65)
                    {
                        continue;
                    }
                    layer.SelectEventColumn(num62);
                    bool flag4 = true;
                    int num69 = num62 - num65 / 2 - 2;
                    int num70 = num62 + num65 / 2 + 2;
                    int num71 = num66 - 5;
                    int num72 = num66 + 5;
                    for (int num73 = num69; num73 <= num70; num73++)
                    {
                        for (int num74 = num71; num74 <= num72; num74++)
                        {
                            if (layer.Cell(num73, num74).HasTile && layer.Cell(num73, num74).TileType == 19)
                            {
                                flag4 = false;
                                break;
                            }
                        }
                    }
                    for (int num75 = num66 + 3; num75 >= num66 - 5; num75--)
                    {
                        if (layer.Cell(num62, num75).HasTile)
                        {
                            flag4 = false;
                            break;
                        }
                    }
                    if (flag4)
                    {
                        num64 = num66;
                        break;
                    }
                }
                if (num64 <= num63 - 10 || num64 >= num63 + 10)
                {
                    continue;
                }
                int num76 = num62;
                int num77 = num64;
                int num78 = num62 + 1;
                // 实际铺设行和探测跨度的行可能不同。
                layer.SelectEventColumn(num62);
                while (!layer.Cell(num76, num77).HasTile)
                {
                    layer.Cell(num76, num77, true).HasTile = true;
                    layer.Cell(num76, num77, true).TileType = 19;
                    layer.Cell(num76, num77, true).Slope = 0;
                        layer.Cell(num76, num77, true).HalfBlock = false;
                    switch (num3)
                    {
                    case 7:
                        layer.Cell(num76, num77, true).FrameY = 108;
                        break;
                    case 8:
                        layer.Cell(num76, num77, true).FrameY = 144;
                        break;
                    default:
                        layer.Cell(num76, num77, true).FrameY = 126;
                        break;
                    }

                    FrameDungeonPlatform(num76, num77);
                    num76--;
                    if (num76 % ChunkGeometry.DefaultWidth == ChunkGeometry.DefaultWidth - 1) layer.SelectEventColumn(num76);
                }
                layer.SelectEventColumn(num62);
                while (!layer.Cell(num78, num77).HasTile)
                {
                    layer.Cell(num78, num77, true).HasTile = true;
                    layer.Cell(num78, num77, true).TileType = 19;
                    layer.Cell(num78, num77, true).Slope = 0;
                        layer.Cell(num78, num77, true).HalfBlock = false;
                    switch (num3)
                    {
                    case 7:
                        layer.Cell(num78, num77, true).FrameY = 108;
                        break;
                    case 8:
                        layer.Cell(num78, num77, true).FrameY = 144;
                        break;
                    default:
                        layer.Cell(num78, num77, true).FrameY = 126;
                        break;
                    }
                    FrameDungeonPlatform(num78, num77);
                    num78++;
                    if (num78 % ChunkGeometry.DefaultWidth == 0) layer.SelectEventColumn(num78);
                }
            }

            DecorateDungeon(num2, array);
            // 楼梯入口记录的是中途位置，金字塔和神庙依赖装饰结束后的横坐标。
            if (layer.Dungeon is { } dungeon)
                layer.Dungeon = dungeon with { FinalX = _dungeonX };
        }

        private void DungeonStairs(int i, int j, ushort tileType, int wallType)
        {

            Vector2D zero = Vector2D.Zero;
            double num = layer._random.Next(5, 9);
            int num2 = 1;
            Vector2D val = new Vector2D
            {
                X = i,
                Y = j
            };
            int num3 = layer._random.Next(10, 30);
            num2 = ((i <= _dEnteranceX) ? 1 : (-1));
            if (i > layer._settings.Width - 400)
            {
                num2 = -1;
            }
            else if (i < 400)
            {
                num2 = 1;
            }
            zero.Y = -1.0;
            zero.X = num2;
            if (layer._random.Next(3) != 0)
            {
                zero.X *= 1.0 + (double)layer._random.Next(0, 200) * 0.01;
            }
            else if (layer._random.Next(3) == 0)
            {
                zero.X *= (double)layer._random.Next(50, 76) * 0.01;
            }
            else if (layer._random.Next(6) == 0)
            {
                zero.Y *= 2.0;
            }
            if (_dungeonX < layer._settings.Width / 2 && zero.X < 0.0 && zero.X < 0.5)
            {
                zero.X = -0.5;
            }
            if (_dungeonX > layer._settings.Width / 2 && zero.X > 0.0 && zero.X > 0.5)
            {
                zero.X = -0.5;
            }
            if (layer._settings.Drunk)
            {
                num2 *= -1;
                zero.X *= -1.0;
            }
            while (num3 > 0)
            {
                num3--;
                int num4 = (int)(val.X - num - 4.0 - (double)layer._random.Next(6));
                int num5 = (int)(val.X + num + 4.0 + (double)layer._random.Next(6));
                int num6 = (int)(val.Y - num - 4.0);
                int num7 = (int)(val.Y + num + 4.0 + (double)layer._random.Next(6));
                if (num4 < 0)
                {
                    num4 = 0;
                }
                if (num5 > layer._settings.Width)
                {
                    num5 = layer._settings.Width;
                }
                if (num6 < 0)
                {
                    num6 = 0;
                }
                if (num7 > layer._settings.Height)
                {
                    num7 = layer._settings.Height;
                }
                int num8 = 1;
                if (val.X > (double)(layer._settings.Width / 2))
                {
                    num8 = -1;
                }
                int num9 = (int)(val.X + _dxStrength1 * 0.6 * (double)num8 + _dxStrength2 * (double)num8);
                int num10 = (int)(_dyStrength2 * 0.5);
                if (val.Y < layer._region._worldSurface - 5.0)
                {
                    layer.SelectEventColumn(num9);
                    if (layer.Cell(num9, (int)(val.Y - num - 6.0 + (double)num10)).WallType == 0 && layer.Cell(num9, (int)(val.Y - num - 7.0 + (double)num10)).WallType == 0 && layer.Cell(num9, (int)(val.Y - num - 8.0 + (double)num10)).WallType == 0)
                    {
                        _dSurface = true;
                        layer.RunUnderworldRunner(num9, (int)(val.Y - num - 6.0 + (double)num10), layer._random.Next(25, 35), layer._random.Next(10, 20), -1, addTile: false, 0.0, -1.0);
                    }
                }
                layer.SelectEventColumn(Math.Clamp((int)val.X, 0, layer._settings.Width - 1));
                for (int k = num4; k < num5; k++)
                {
                    for (int l = num6; l < num7; l++)
                    {
                        ref TileSnapshot tile = ref layer.Cell(k, l, true);
                        tile.LiquidAmount = 0;
                        if (tile.WallType is not (>= 7 and <= 9 or >= 94 and <= 99))
                        {
                            tile.WallType = 0;
                            tile.HasTile = true;
                            tile.TileType = tileType;
                        }
                        if (k > num4 && k < num5 - 1 && l > num6 && l < num7 - 1) tile.WallType = (ushort)wallType;
                    }
                }
                int num11 = 0;
                if (layer._random.Next((int)num) == 0)
                {
                    num11 = layer._random.Next(1, 3);
                }
                num4 = (int)(val.X - num * 0.5 - (double)num11);
                num5 = (int)(val.X + num * 0.5 + (double)num11);
                num6 = (int)(val.Y - num * 0.5 - (double)num11);
                num7 = (int)(val.Y + num * 0.5 + (double)num11);
                if (num4 < 0)
                {
                    num4 = 0;
                }
                if (num5 > layer._settings.Width)
                {
                    num5 = layer._settings.Width;
                }
                if (num6 < 0)
                {
                    num6 = 0;
                }
                if (num7 > layer._settings.Height)
                {
                    num7 = layer._settings.Height;
                }
                for (int num12 = num4; num12 < num5; num12++)
                {
                    for (int num13 = num6; num13 < num7; num13++)
                    {
                        layer.Cell(num12, num13, true).HasTile = false;
                        layer.PlaceEvilWall(num12, num13, wallType, mute: true);
                    }
                }
                if (_dSurface)
                {
                    num3 = 0;
                }
                if (zero.X < 0 && val.X + zero.X < _coastLeft || zero.X > 0 && val.X + zero.X > _coastRight)
                    zero.X = -zero.X;
                val += zero;
                if (val.Y < layer._region._worldSurface)
                {
                    zero.Y *= 0.98;
                }
            }
            _dungeonX = (int)val.X;
            _dungeonY = (int)val.Y;
        }

        private bool DungeonPitTrap(int i, int j, ushort tileType, int wallType)
        {
            layer.SelectEventColumn(i);
            int num = 30;
            int num2 = j;
            int num3 = num2;
            int num4 = layer._random.Next(8, 19);
            int num5 = layer._random.Next(19, 46);
            int num6 = num4 + layer._random.Next(6, 10);
            int num7 = num5 + layer._random.Next(6, 10);
            if (!(layer.Cell(i, num2).WallType is >= 7 and <= 9 or >= 94 and <= 99))
            {
                return false;
            }
            if (layer.Cell(i, num2).HasTile)
            {
                return false;
            }
            for (int k = num2; k < layer._settings.Height; k++)
            {
                if (k > layer._settings.Height - 300)
                {
                    return false;
                }
                if (layer.Cell(i, k).HasTile && layer.SolidCell(i, k))
                {
                    if (layer.Cell(i, k).TileType == 48)
                    {
                        return false;
                    }
                    num2 = k;
                    break;
                }
            }
            if (!(layer.Cell(i - num4, num2).WallType is >= 7 and <= 9 or >= 94 and <= 99) || !(layer.Cell(i + num4, num2).WallType is >= 7 and <= 9 or >= 94 and <= 99))
            {
                return false;
            }
            bool flag = true;
            for (int l = num2; l < num2 + num; l++)
            {
                flag = true;
                for (int m = i - num4; m <= i + num4; m++)
                {
                    TileSnapshot tile = layer.Cell(m, l);
                    if (tile.HasTile && (tile.TileType is 41 or 43 or 44))
                    {
                        flag = false;
                    }
                }
                if (flag)
                {
                    num2 = l;
                    break;
                }
            }
            for (int n = i - num4; n <= i + num4; n++)
            {
                for (int num8 = num2; num8 <= num2 + num5; num8++)
                {
                    TileSnapshot tile2 = layer.Cell(n, num8);
                    if (tile2.HasTile && ((tile2.TileType is 41 or 43 or 44) || tile2.TileType == layer._crackedType))
                    {
                        return false;
                    }
                }
            }
            bool flag2 = false;
            if (_dungeonLake)
            {
                flag2 = true;
                _dungeonLake = false;
            }
            else if (layer._random.Next(8) == 0)
            {
                flag2 = true;
            }
            for (int num9 = i - num4; num9 <= i + num4; num9++)
            {
                for (int num10 = num3; num10 <= num2 + num5; num10++)
                {
                    if ((layer.Cell(num9, num10).TileType is 41 or 43 or 44))
                    {
                        layer.Cell(num9, num10, true).TileType = layer._crackedType;
                        layer.Cell(num9, num10, true).WallType = (ushort)wallType;
                    }
                }
            }
            for (int num11 = i - num6; num11 <= i + num6; num11++)
            {
                for (int num12 = num3; num12 <= num2 + num7; num12++)
                {
                    layer.SetRegionalLava((num11, num12), false);
                    layer.Cell(num11, num12, true).LiquidAmount = 0;
                    if (!(layer.Cell(num11, num12).WallType is >= 7 and <= 9 or >= 94 and <= 99) && layer.Cell(num11, num12).TileType != layer._crackedType)
                    {
                        layer.Cell(num11, num12, true).Slope = 0;
                        layer.Cell(num11, num12, true).HalfBlock = false;
                        layer.Cell(num11, num12, true).TileType = tileType;
                        layer.Cell(num11, num12, true).HasTile = true;
                        if (num11 > i - num6 && num11 < i + num6 && num12 < num2 + num7)
                        {
                            layer.Cell(num11, num12, true).WallType = (ushort)wallType;
                        }
                    }
                }
            }
            for (int num13 = i - num4; num13 <= i + num4; num13++)
            {
                for (int num14 = num3; num14 <= num2 + num5; num14++)
                {
                    if (layer.Cell(num13, num14).TileType != layer._crackedType)
                    {
                        if (flag2)
                        {
                            layer.Cell(num13, num14, true).LiquidAmount = byte.MaxValue;
                        }
                        if (num13 == i - num4 || num13 == i + num4 || num14 == num2 + num5)
                        {
                            layer.Cell(num13, num14, true).TileType = 48;
                        }
                        else if ((num13 == i - num4 + 1 && num14 % 2 == 0) || (num13 == i + num4 - 1 && num14 % 2 == 0) || (num14 == num2 + num5 - 1 && num13 % 2 == 0))
                        {
                            layer.Cell(num13, num14, true).TileType = 48;
                        }
                        else
                        {
                            layer.Cell(num13, num14, true).HasTile = false;
                        }
                    }
                }
            }
            return true;
        }

        // 房间与走廊先按原墙决定是否砌砖，内圈换墙不影响其它格的判定。
        private void FillDungeonShell(Rectangle bounds, (ushort Brick, int Wall) material)
        {
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                _dMinX = Math.Min(_dMinX, bounds.Left);
                _dMaxX = Math.Max(_dMaxX, bounds.Right - 1);
                _dMaxY = Math.Max(_dMaxY, bounds.Bottom - 1);
            }
            for (int x = bounds.Left; x < bounds.Right; x++)
            {
                bool inner = x > bounds.Left && x < bounds.Right - 1;
                for (int y = bounds.Top; y < bounds.Bottom; y++)
                {
                    ref TileSnapshot tile = ref layer.Cell(x, y, true);
                    tile.LiquidAmount = 0;
                    if (tile.WallType is not (>= 7 and <= 9 or >= 94 and <= 99))
                    {
                        tile.HasTile = true;
                        tile.TileType = material.Brick;
                        tile.Slope = 0;
                        tile.HalfBlock = false;
                    }
                    if (inner && y > bounds.Top && y < bounds.Bottom - 1) tile.WallType = (ushort)material.Wall;
                }
            }
        }

        private void DungeonHalls(int i, int j, ushort tileType, int wallType, bool forceX = false)
        {
            layer.SelectEventColumn(i);

            Vector2D zero = Vector2D.Zero;
            double num = layer._random.Next(4, 6);
            double num2 = num;
            Vector2D zero2 = Vector2D.Zero;
            Vector2D zero3 = Vector2D.Zero;
            int num3 = 1;
            Vector2D val = new Vector2D
            {
                X = i,
                Y = j
            };
            int num4 = layer._random.Next(35, 80);
            bool flag = false;
            if (layer._random.Next(6) == 0)
            {
                flag = true;
            }
            if (forceX)
            {
                num4 += 20;
                _lastDungeonHall = Vector2D.Zero;
            }
            else if (layer._random.Next(5) == 0)
            {
                num *= 2.0;
                num4 /= 2;
            }
            bool flag2 = false;
            bool flag3 = false;
            bool flag4 = true;
            bool flag5 = false;
            while (!flag2)
            {
                flag5 = false;
                if (flag4 && !forceX)
                {
                    bool flag6 = true;
                    bool flag7 = true;
                    bool flag8 = true;
                    bool flag9 = true;
                    int num5 = num4;
                    bool flag10 = false;
                    for (int num6 = j; num6 > j - num5; num6--)
                    {
                        if (layer.Cell(i, num6).WallType == wallType)
                        {
                            if (flag10)
                            {
                                flag6 = false;
                                break;
                            }
                        }
                        else
                        {
                            flag10 = true;
                        }
                    }
                    flag10 = false;
                    for (int k = j; k < j + num5; k++)
                    {
                        if (layer.Cell(i, k).WallType == wallType)
                        {
                            if (flag10)
                            {
                                flag7 = false;
                                break;
                            }
                        }
                        else
                        {
                            flag10 = true;
                        }
                    }
                    flag10 = false;
                    for (int num7 = i; num7 > i - num5; num7--)
                    {
                        if (layer.Cell(num7, j).WallType == wallType)
                        {
                            if (flag10)
                            {
                                flag8 = false;
                                break;
                            }
                        }
                        else
                        {
                            flag10 = true;
                        }
                    }
                    flag10 = false;
                    for (int l = i; l < i + num5; l++)
                    {
                        if (layer.Cell(l, j).WallType == wallType)
                        {
                            if (flag10)
                            {
                                flag9 = false;
                                break;
                            }
                        }
                        else
                        {
                            flag10 = true;
                        }
                    }
                    if (!flag8 && !flag9 && !flag6 && !flag7)
                    {
                        num3 = ((layer._random.Next(2) != 0) ? 1 : (-1));
                        if (layer._random.Next(2) == 0)
                        {
                            flag5 = true;
                        }
                    }
                    else
                    {
                        int num8 = layer._random.Next(4);
                        do
                        {
                            num8 = layer._random.Next(4);
                        }
                        while (!(num8 == 0 && flag6) && !(num8 == 1 && flag7) && !(num8 == 2 && flag8) && !(num8 == 3 && flag9));
                        switch (num8)
                        {
                        case 0:
                            num3 = -1;
                            break;
                        case 1:
                            num3 = 1;
                            break;
                        default:
                            flag5 = true;
                            num3 = ((num8 != 2) ? 1 : (-1));
                            break;
                        }
                    }
                }
                else
                {
                    num3 = ((layer._random.Next(2) != 0) ? 1 : (-1));
                    if (layer._random.Next(2) == 0)
                    {
                        flag5 = true;
                    }
                }
                flag4 = false;
                if (forceX)
                {
                    flag5 = true;
                }
                if (flag5)
                {
                    zero2.Y = 0.0;
                    zero2.X = num3;
                    zero3.Y = 0.0;
                    zero3.X = -num3;
                    zero.Y = 0.0;
                    zero.X = num3;
                    if (layer._random.Next(3) == 0)
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            zero.Y = -0.2;
                        }
                        else
                        {
                            zero.Y = 0.2;
                        }
                    }
                }
                else
                {
                    num += 1.0;
                    zero.Y = num3;
                    zero.X = 0.0;
                    zero2.X = 0.0;
                    zero2.Y = num3;
                    zero3.X = 0.0;
                    zero3.Y = -num3;
                    if (layer._random.Next(3) != 0)
                    {
                        flag3 = true;
                        if (layer._random.Next(2) == 0)
                        {
                            zero.X = (double)layer._random.Next(10, 20) * 0.1;
                        }
                        else
                        {
                            zero.X = (double)(-layer._random.Next(10, 20)) * 0.1;
                        }
                    }
                    else if (layer._random.Next(2) == 0)
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            zero.X = (double)layer._random.Next(20, 40) * 0.01;
                        }
                        else
                        {
                            zero.X = (double)(-layer._random.Next(20, 40)) * 0.01;
                        }
                    }
                    else
                    {
                        num4 /= 2;
                    }
                }
                if (_lastDungeonHall != zero3)
                {
                    flag2 = true;
                }
            }
            int num9 = 0;
            bool flag11 = val.Y < layer._region._rockLayer + 100.0;
            if (layer._settings.Remix)
            {
                flag11 = val.Y < layer._region._worldSurface + 100.0;
            }
            if (!forceX)
            {
                if (val.X > (double)(layer._settings.Width - 200))
                {
                    num3 = -1;
                    zero2.Y = 0.0;
                    zero2.X = num3;
                    zero.Y = 0.0;
                    zero.X = num3;
                    if (layer._random.Next(3) == 0)
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            zero.Y = -0.2;
                        }
                        else
                        {
                            zero.Y = 0.2;
                        }
                    }
                }
                else if (val.X < 200.0)
                {
                    num3 = 1;
                    zero2.Y = 0.0;
                    zero2.X = num3;
                    zero.Y = 0.0;
                    zero.X = num3;
                    if (layer._random.Next(3) == 0)
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            zero.Y = -0.2;
                        }
                        else
                        {
                            zero.Y = 0.2;
                        }
                    }
                }
                else if (val.Y > (double)(layer._settings.Height - 300))
                {
                    num3 = -1;
                    num += 1.0;
                    zero.Y = num3;
                    zero.X = 0.0;
                    zero2.X = 0.0;
                    zero2.Y = num3;
                    if (layer._random.Next(2) == 0)
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            zero.X = (double)layer._random.Next(20, 50) * 0.01;
                        }
                        else
                        {
                            zero.X = (double)(-layer._random.Next(20, 50)) * 0.01;
                        }
                    }
                }
                else if (flag11)
                {
                    num3 = 1;
                    num += 1.0;
                    zero.Y = num3;
                    zero.X = 0.0;
                    zero2.X = 0.0;
                    zero2.Y = num3;
                    if (layer._random.Next(3) != 0)
                    {
                        flag3 = true;
                        if (layer._random.Next(2) == 0)
                        {
                            zero.X = (double)layer._random.Next(10, 20) * 0.1;
                        }
                        else
                        {
                            zero.X = (double)(-layer._random.Next(10, 20)) * 0.1;
                        }
                    }
                    else if (layer._random.Next(2) == 0)
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            zero.X = (double)layer._random.Next(20, 50) * 0.01;
                        }
                        else
                        {
                            zero.X = (double)layer._random.Next(20, 50) * 0.01;
                        }
                    }
                }
                else if (val.X < (double)(layer._settings.Width / 2) && val.X > (double)layer._settings.Width * 0.25)
                {
                    num3 = -1;
                    zero2.Y = 0.0;
                    zero2.X = num3;
                    zero.Y = 0.0;
                    zero.X = num3;
                    if (layer._random.Next(3) == 0)
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            zero.Y = -0.2;
                        }
                        else
                        {
                            zero.Y = 0.2;
                        }
                    }
                }
                else if (val.X > (double)(layer._settings.Width / 2) && val.X < (double)layer._settings.Width * 0.75)
                {
                    num3 = 1;
                    zero2.Y = 0.0;
                    zero2.X = num3;
                    zero.Y = 0.0;
                    zero.X = num3;
                    if (layer._random.Next(3) == 0)
                    {
                        if (layer._random.Next(2) == 0)
                        {
                            zero.Y = -0.2;
                        }
                        else
                        {
                            zero.Y = 0.2;
                        }
                    }
                }
            }
            if (zero2.Y == 0.0)
            {
                _DDoorX[_numDDoors] = (int)val.X;
                _DDoorY[_numDDoors] = (int)val.Y;
                _DDoorPos[_numDDoors] = 0;
                _numDDoors++;
            }
            else
            {
                _dungeonPlatformX[_numDungeonPlatforms] = (int)val.X;
                _dungeonPlatformY[_numDungeonPlatforms] = (int)val.Y;
                _numDungeonPlatforms++;
            }
            _lastDungeonHall = zero2;
            if (Math.Abs(zero.X) > Math.Abs(zero.Y) && layer._random.Next(3) != 0)
            {
                num = (int)(num2 * ((double)layer._random.Next(110, 150) * 0.01));
            }
            while (num4 > 0)
            {
                num9++;
                if (zero2.X > 0.0 && val.X > (double)(layer._settings.Width - 100))
                {
                    num4 = 0;
                }
                else if (zero2.X < 0.0 && val.X < 100.0)
                {
                    num4 = 0;
                }
                else if (zero2.Y > 0.0 && val.Y > (double)(layer._settings.Height - 100))
                {
                    num4 = 0;
                }
                else if (layer._settings.Remix && zero2.Y < 0.0 && val.Y < (layer._region._rockLayer + layer._region._worldSurface) / 2.0)
                {
                    num4 = 0;
                }
                else if (!layer._settings.Remix && zero2.Y < 0.0 && val.Y < layer._region._rockLayer + 50.0)
                {
                    num4 = 0;
                }
                num4--;
                layer.SelectEventColumn(Math.Clamp((int)val.X, 0, layer._settings.Width - 1));
                int num10 = (int)(val.X - num - 4.0 - (double)layer._random.Next(6));
                int num11 = (int)(val.X + num + 4.0 + (double)layer._random.Next(6));
                int num12 = (int)(val.Y - num - 4.0 - (double)layer._random.Next(6));
                int num13 = (int)(val.Y + num + 4.0 + (double)layer._random.Next(6));
                if (num10 < 0)
                {
                    num10 = 0;
                }
                if (num11 > layer._settings.Width)
                {
                    num11 = layer._settings.Width;
                }
                if (num12 < 0)
                {
                    num12 = 0;
                }
                if (num13 > layer._settings.Height)
                {
                    num13 = layer._settings.Height;
                }
                FillDungeonShell(Rectangle.FromLTRB(num10, num12, num11, num13), (tileType, wallType));
                int num16 = 0;
                if (zero.Y == 0.0 && layer._random.Next((int)num + 1) == 0)
                {
                    num16 = layer._random.Next(1, 3);
                }
                else if (zero.X == 0.0 && layer._random.Next((int)num - 1) == 0)
                {
                    num16 = layer._random.Next(1, 3);
                }
                else if (layer._random.Next((int)num * 3) == 0)
                {
                    num16 = layer._random.Next(1, 3);
                }
                num10 = (int)(val.X - num * 0.5 - (double)num16);
                num11 = (int)(val.X + num * 0.5 + (double)num16);
                num12 = (int)(val.Y - num * 0.5 - (double)num16);
                num13 = (int)(val.Y + num * 0.5 + (double)num16);
                if (num10 < 0)
                {
                    num10 = 0;
                }
                if (num11 > layer._settings.Width)
                {
                    num11 = layer._settings.Width;
                }
                if (num12 < 0)
                {
                    num12 = 0;
                }
                if (num13 > layer._settings.Height)
                {
                    num13 = layer._settings.Height;
                }
                for (int num17 = num10; num17 < num11; num17++)
                {
                    for (int num18 = num12; num18 < num13; num18++)
                    {
                        ref TileSnapshot tile = ref layer.Cell(num17, num18, true);
                        tile.Slope = 0;
                        tile.HalfBlock = false;
                        if (!flag) tile.HasTile = false;
                        else if (tile.HasTile || tile.WallType != wallType)
                        {
                            tile.HasTile = true;
                            tile.TileType = layer._crackedType;
                        }
                        tile.WallType = (ushort)wallType;
                    }
                }
                if (zero.X < 0 && val.X + zero.X < _coastLeft || zero.X > 0 && val.X + zero.X > _coastRight)
                    zero.X = -zero.X;
                val += zero;
                if (flag3 && num9 > layer._random.Next(10, 20))
                {
                    num9 = 0;
                    zero.X *= -1.0;
                }
            }
            _dungeonX = (int)val.X;
            _dungeonY = (int)val.Y;
            if (zero2.Y == 0.0)
            {
                _DDoorX[_numDDoors] = (int)val.X;
                _DDoorY[_numDDoors] = (int)val.Y;
                _DDoorPos[_numDDoors] = 0;
                _numDDoors++;
            }
            else
            {
                _dungeonPlatformX[_numDungeonPlatforms] = (int)val.X;
                _dungeonPlatformY[_numDungeonPlatforms] = (int)val.Y;
                _numDungeonPlatforms++;
            }
        }

        private void DungeonRoom(int i, int j, ushort tileType, int wallType)
        {
            layer.SelectEventColumn(Math.Clamp(i, 0, layer._settings.Width - 1));

            double num = layer._random.Next(15, 30);
            Vector2D val = new Vector2D
            {
                X = (double)layer._random.Next(-10, 11) * 0.1,
                Y = (double)layer._random.Next(-10, 11) * 0.1
            };
            Vector2D val2 = new Vector2D
            {
                X = i,
                Y = (double)j - num / 2.0
            };
            int num2 = layer._random.Next(10, 20);
            double num3 = val2.X;
            double num4 = val2.X;
            double num5 = val2.Y;
            double num6 = val2.Y;
            while (num2 > 0)
            {
                num2--;
                int num7 = (int)(val2.X - num * 0.8 - 5.0);
                int num8 = (int)(val2.X + num * 0.8 + 5.0);
                int num9 = (int)(val2.Y - num * 0.8 - 5.0);
                int num10 = (int)(val2.Y + num * 0.8 + 5.0);
                if (num7 < 0)
                {
                    num7 = 0;
                }
                if (num8 > layer._settings.Width)
                {
                    num8 = layer._settings.Width;
                }
                if (num9 < 0)
                {
                    num9 = 0;
                }
                if (num10 > layer._settings.Height)
                {
                    num10 = layer._settings.Height;
                }
                FillDungeonShell(Rectangle.FromLTRB(num7, num9, num8, num10), (tileType, wallType));
                num7 = (int)(val2.X - num * 0.5);
                num8 = (int)(val2.X + num * 0.5);
                num9 = (int)(val2.Y - num * 0.5);
                num10 = (int)(val2.Y + num * 0.5);
                if (num7 < 0)
                {
                    num7 = 0;
                }
                if (num8 > layer._settings.Width)
                {
                    num8 = layer._settings.Width;
                }
                if (num9 < 0)
                {
                    num9 = 0;
                }
                if (num10 > layer._settings.Height)
                {
                    num10 = layer._settings.Height;
                }
                if ((double)num7 < num3)
                {
                    num3 = num7;
                }
                if ((double)num8 > num4)
                {
                    num4 = num8;
                }
                if ((double)num9 < num5)
                {
                    num5 = num9;
                }
                if ((double)num10 > num6)
                {
                    num6 = num10;
                }
                for (int num11 = num7; num11 < num8; num11++)
                {
                    for (int num12 = num9; num12 < num10; num12++)
                    {
                        ref TileSnapshot tile = ref layer.Cell(num11, num12, true);
                        tile.HasTile = false;
                        tile.WallType = (ushort)wallType;
                    }
                }
                val2 += val;
                val.X += (double)layer._random.Next(-10, 11) * 0.05;
                val.Y += (double)layer._random.Next(-10, 11) * 0.05;
                if (val.X > 1.0)
                {
                    val.X = 1.0;
                }
                if (val.X < -1.0)
                {
                    val.X = -1.0;
                }
                if (val.Y > 1.0)
                {
                    val.Y = 1.0;
                }
                if (val.Y < -1.0)
                {
                    val.Y = -1.0;
                }
            }
            _dRoomX[_numDRooms] = (int)val2.X;
            _dRoomY[_numDRooms] = (int)val2.Y;
            _dRoomSize[_numDRooms] = (int)num;
            _dRoomL[_numDRooms] = (int)num3;
            _dRoomR[_numDRooms] = (int)num4;
            _dRoomT[_numDRooms] = (int)num5;
            _dRoomB[_numDRooms] = (int)num6;
            _dRoomTreasure[_numDRooms] = false;
            _numDRooms++;
        }

        private void DungeonEnt(int i, int j, ushort tileType, int wallType)
        {
            layer.SelectEventColumn(Math.Clamp(i, 0, layer._settings.Width - 1));

            int num = 60;
            for (int k = i - num; k < i + num; k++)
            {
                for (int l = j - num; l < j + num; l++)
                {
                    if ((k >= 0 && l >= 0 && k < layer._settings.Width && l < layer._settings.Height))
                    {
                        layer.Cell(k, l, true).LiquidAmount = 0;
                        layer.SetRegionalLava((k, l), false);
                        layer.Cell(k, l, true).Slope = 0;
                        layer.Cell(k, l, true).HalfBlock = false;
                    }
                }
            }
            double dxStrength = _dxStrength1;
            double dyStrength = _dyStrength1;
            Vector2D val = new Vector2D
            {
                X = i,
                Y = (double)j - dyStrength / 2.0
            };
            _dMinY = (int)val.Y;
            int num2 = 1;
            if (i > layer._settings.Width / 2)
            {
                num2 = -1;
            }
            if (layer._settings.Drunk || layer._settings.Good)
            {
                num2 *= -1;
            }
            int num3 = (int)(val.X - dxStrength * 0.6 - (double)layer._random.Next(2, 5));
            int num4 = (int)(val.X + dxStrength * 0.6 + (double)layer._random.Next(2, 5));
            int num5 = (int)(val.Y - dyStrength * 0.6 - (double)layer._random.Next(2, 5));
            int num6 = (int)(val.Y + dyStrength * 0.6 + (double)layer._random.Next(8, 16));
            if (num3 < 0)
            {
                num3 = 0;
            }
            if (num4 > layer._settings.Width)
            {
                num4 = layer._settings.Width;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            for (int m = num3; m < num4; m++)
            {
                for (int n = num5; n < num6; n++)
                {
                    layer.Cell(m, n, true).LiquidAmount = 0;
                    if (layer.Cell(m, n).WallType != wallType)
                    {
                        layer.Cell(m, n, true).WallType = 0;
                        if (m > num3 + 1 && m < num4 - 2 && n > num5 + 1 && n < num6 - 2)
                        {
                            layer.Cell(m, n, true).WallType = (ushort)wallType;
                        }
                        layer.Cell(m, n, true).HasTile = true;
                        layer.Cell(m, n, true).TileType = tileType;
                        layer.Cell(m, n, true).Slope = 0;
                        layer.Cell(m, n, true).HalfBlock = false;
                    }
                }
            }
            int num7 = num3;
            int num8 = num3 + 5 + layer._random.Next(4);
            int num9 = num5 - 3 - layer._random.Next(3);
            int num10 = num5;
            for (int num11 = num7; num11 < num8; num11++)
            {
                for (int num12 = num9; num12 < num10; num12++)
                {
                    layer.Cell(num11, num12, true).LiquidAmount = 0;
                    if (layer.Cell(num11, num12).WallType != wallType)
                    {
                        layer.Cell(num11, num12, true).HasTile = true;
                        layer.Cell(num11, num12, true).TileType = tileType;
                        layer.Cell(num11, num12, true).Slope = 0;
                        layer.Cell(num11, num12, true).HalfBlock = false;
                    }
                }
            }
            num7 = num4 - 5 - layer._random.Next(4);
            num8 = num4;
            num9 = num5 - 3 - layer._random.Next(3);
            num10 = num5;
            for (int num13 = num7; num13 < num8; num13++)
            {
                for (int num14 = num9; num14 < num10; num14++)
                {
                    layer.Cell(num13, num14, true).LiquidAmount = 0;
                    if (layer.Cell(num13, num14).WallType != wallType)
                    {
                        layer.Cell(num13, num14, true).HasTile = true;
                        layer.Cell(num13, num14, true).TileType = tileType;
                        layer.Cell(num13, num14, true).Slope = 0;
                        layer.Cell(num13, num14, true).HalfBlock = false;
                    }
                }
            }
            int num15 = 1 + layer._random.Next(2);
            int num16 = 2 + layer._random.Next(4);
            int num17 = 0;
            for (int num18 = num3; num18 < num4; num18++)
            {
                for (int num19 = num5 - num15; num19 < num5; num19++)
                {
                    layer.Cell(num18, num19, true).LiquidAmount = 0;
                    if (layer.Cell(num18, num19).WallType != wallType)
                    {
                        layer.Cell(num18, num19, true).HasTile = true;
                        layer.Cell(num18, num19, true).TileType = tileType;
                        layer.Cell(num18, num19, true).Slope = 0;
                        layer.Cell(num18, num19, true).HalfBlock = false;
                    }
                }
                num17++;
                if (num17 >= num16)
                {
                    num18 += num16;
                    num17 = 0;
                }
            }
            for (int num20 = num3; num20 < num4; num20++)
            {
                for (int num21 = num6; (double)num21 < layer._region._worldSurface; num21++)
                {
                    layer.Cell(num20, num21, true).LiquidAmount = 0;
                    if (!(layer.Cell(num20, num21).WallType is >= 7 and <= 9 or >= 94 and <= 99))
                    {
                        layer.Cell(num20, num21, true).HasTile = true;
                        layer.Cell(num20, num21, true).TileType = tileType;
                    }
                    if (num20 > num3 && num20 < num4 - 1)
                    {
                        layer.Cell(num20, num21, true).WallType = (ushort)wallType;
                    }
                    layer.Cell(num20, num21, true).Slope = 0;
                        layer.Cell(num20, num21, true).HalfBlock = false;
                }
            }
            num3 = (int)(val.X - dxStrength * 0.6);
            num4 = (int)(val.X + dxStrength * 0.6);
            num5 = (int)(val.Y - dyStrength * 0.6);
            num6 = (int)(val.Y + dyStrength * 0.6);
            if (num3 < 0)
            {
                num3 = 0;
            }
            if (num4 > layer._settings.Width)
            {
                num4 = layer._settings.Width;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            for (int num22 = num3; num22 < num4; num22++)
            {
                for (int num23 = num5; num23 < num6; num23++)
                {
                    layer.Cell(num22, num23, true).LiquidAmount = 0;
                    layer.Cell(num22, num23, true).WallType = (ushort)wallType;
                    layer.Cell(num22, num23, true).Slope = 0;
                        layer.Cell(num22, num23, true).HalfBlock = false;
                }
            }
            num3 = (int)(val.X - dxStrength * 0.6 - 1.0);
            num4 = (int)(val.X + dxStrength * 0.6 + 1.0);
            num5 = (int)(val.Y - dyStrength * 0.6 - 1.0);
            num6 = (int)(val.Y + dyStrength * 0.6 + 1.0);
            if (num3 < 0)
            {
                num3 = 0;
            }
            if (num4 > layer._settings.Width)
            {
                num4 = layer._settings.Width;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            if (layer._settings.Drunk)
            {
                num3 -= 4;
            }
            for (int num24 = num3; num24 < num4; num24++)
            {
                for (int num25 = num5; num25 < num6; num25++)
                {
                    layer.Cell(num24, num25, true).LiquidAmount = 0;
                    layer.Cell(num24, num25, true).WallType = (ushort)wallType;
                    layer.Cell(num24, num25, true).Slope = 0;
                        layer.Cell(num24, num25, true).HalfBlock = false;
                }
            }
            num3 = (int)(val.X - dxStrength * 0.5);
            num4 = (int)(val.X + dxStrength * 0.5);
            num5 = (int)(val.Y - dyStrength * 0.5);
            num6 = (int)(val.Y + dyStrength * 0.5);
            if (num3 < 0)
            {
                num3 = 0;
            }
            if (num4 > layer._settings.Width)
            {
                num4 = layer._settings.Width;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            for (int num26 = num3; num26 < num4; num26++)
            {
                for (int num27 = num5; num27 < num6; num27++)
                {
                    layer.Cell(num26, num27, true).LiquidAmount = 0;
                    layer.Cell(num26, num27, true).HasTile = false;
                    layer.Cell(num26, num27, true).WallType = (ushort)wallType;
                }
            }
            int num28 = (int)val.X;
            int num29 = num6;
            for (int num30 = 0; num30 < 20; num30++)
            {
                num28 = (int)val.X - num30;
                if (!layer.Cell(num28, num29).HasTile && (layer.Cell(num28, num29).WallType is >= 7 and <= 9 or >= 94 and <= 99))
                {
                    _dungeonPlatformX[_numDungeonPlatforms] = num28;
                    _dungeonPlatformY[_numDungeonPlatforms] = num29;
                    _numDungeonPlatforms++;
                    break;
                }
                num28 = (int)val.X + num30;
                if (!layer.Cell(num28, num29).HasTile && (layer.Cell(num28, num29).WallType is >= 7 and <= 9 or >= 94 and <= 99))
                {
                    _dungeonPlatformX[_numDungeonPlatforms] = num28;
                    _dungeonPlatformY[_numDungeonPlatforms] = num29;
                    _numDungeonPlatforms++;
                    break;
                }
            }
            val.X += dxStrength * 0.6 * (double)num2;
            val.Y += dyStrength * 0.5;
            dxStrength = _dxStrength2;
            dyStrength = _dyStrength2;
            val.X += dxStrength * 0.55 * (double)num2;
            layer.SelectEventColumn(Math.Clamp((int)val.X, 0, layer._settings.Width - 1));
            val.Y -= dyStrength * 0.5;
            num3 = (int)(val.X - dxStrength * 0.6 - (double)layer._random.Next(1, 3));
            num4 = (int)(val.X + dxStrength * 0.6 + (double)layer._random.Next(1, 3));
            num5 = (int)(val.Y - dyStrength * 0.6 - (double)layer._random.Next(1, 3));
            num6 = (int)(val.Y + dyStrength * 0.6 + (double)layer._random.Next(6, 16));
            if (num3 < 0)
            {
                num3 = 0;
            }
            if (num4 > layer._settings.Width)
            {
                num4 = layer._settings.Width;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            for (int num31 = num3; num31 < num4; num31++)
            {
                for (int num32 = num5; num32 < num6; num32++)
                {
                    layer.Cell(num31, num32, true).LiquidAmount = 0;
                    if (layer.Cell(num31, num32).WallType == wallType)
                    {
                        continue;
                    }
                    bool flag = true;
                    if (num2 < 0)
                    {
                        if ((double)num31 < val.X - dxStrength * 0.5)
                        {
                            flag = false;
                        }
                    }
                    else if ((double)num31 > val.X + dxStrength * 0.5 - 1.0)
                    {
                        flag = false;
                    }
                    if (flag)
                    {
                        layer.Cell(num31, num32, true).WallType = 0;
                        layer.Cell(num31, num32, true).HasTile = true;
                        layer.Cell(num31, num32, true).TileType = tileType;
                        layer.Cell(num31, num32, true).Slope = 0;
                        layer.Cell(num31, num32, true).HalfBlock = false;
                    }
                }
            }
            for (int num33 = num3; num33 < num4; num33++)
            {
                for (int num34 = num6; (double)num34 < layer._region._worldSurface; num34++)
                {
                    layer.Cell(num33, num34, true).LiquidAmount = 0;
                    if (!(layer.Cell(num33, num34).WallType is >= 7 and <= 9 or >= 94 and <= 99))
                    {
                        layer.Cell(num33, num34, true).HasTile = true;
                        layer.Cell(num33, num34, true).TileType = tileType;
                    }
                    layer.Cell(num33, num34, true).WallType = (ushort)wallType;
                    layer.Cell(num33, num34, true).Slope = 0;
                        layer.Cell(num33, num34, true).HalfBlock = false;
                }
            }
            num3 = (int)(val.X - dxStrength * 0.5);
            num4 = (int)(val.X + dxStrength * 0.5);
            num7 = num3;
            if (num2 < 0)
            {
                num7++;
            }
            num8 = num7 + 5 + layer._random.Next(4);
            num9 = num5 - 3 - layer._random.Next(3);
            num10 = num5;
            for (int num35 = num7; num35 < num8; num35++)
            {
                for (int num36 = num9; num36 < num10; num36++)
                {
                    layer.Cell(num35, num36, true).LiquidAmount = 0;
                    if (layer.Cell(num35, num36).WallType != wallType)
                    {
                        layer.Cell(num35, num36, true).HasTile = true;
                        layer.Cell(num35, num36, true).TileType = tileType;
                        layer.Cell(num35, num36, true).Slope = 0;
                        layer.Cell(num35, num36, true).HalfBlock = false;
                    }
                }
            }
            num7 = num4 - 5 - layer._random.Next(4);
            num8 = num4;
            num9 = num5 - 3 - layer._random.Next(3);
            num10 = num5;
            for (int num37 = num7; num37 < num8; num37++)
            {
                for (int num38 = num9; num38 < num10; num38++)
                {
                    layer.Cell(num37, num38, true).LiquidAmount = 0;
                    if (layer.Cell(num37, num38).WallType != wallType)
                    {
                        layer.Cell(num37, num38, true).HasTile = true;
                        layer.Cell(num37, num38, true).TileType = tileType;
                        layer.Cell(num37, num38, true).Slope = 0;
                        layer.Cell(num37, num38, true).HalfBlock = false;
                    }
                }
            }
            num15 = 1 + layer._random.Next(2);
            num16 = 2 + layer._random.Next(4);
            num17 = 0;
            if (num2 < 0)
            {
                num4++;
            }
            for (int num39 = num3 + 1; num39 < num4 - 1; num39++)
            {
                for (int num40 = num5 - num15; num40 < num5; num40++)
                {
                    layer.Cell(num39, num40, true).LiquidAmount = 0;
                    if (layer.Cell(num39, num40).WallType != wallType)
                    {
                        layer.Cell(num39, num40, true).HasTile = true;
                        layer.Cell(num39, num40, true).TileType = tileType;
                        layer.Cell(num39, num40, true).Slope = 0;
                        layer.Cell(num39, num40, true).HalfBlock = false;
                    }
                }
                num17++;
                if (num17 >= num16)
                {
                    num39 += num16;
                    num17 = 0;
                }
            }
            if (!layer._settings.Drunk)
            {
                num3 = (int)(val.X - dxStrength * 0.6);
                num4 = (int)(val.X + dxStrength * 0.6);
                num5 = (int)(val.Y - dyStrength * 0.6);
                num6 = (int)(val.Y + dyStrength * 0.6);
                if (num3 < 0)
                {
                    num3 = 0;
                }
                if (num4 > layer._settings.Width)
                {
                    num4 = layer._settings.Width;
                }
                if (num5 < 0)
                {
                    num5 = 0;
                }
                if (num6 > layer._settings.Height)
                {
                    num6 = layer._settings.Height;
                }
                for (int num41 = num3; num41 < num4; num41++)
                {
                    for (int num42 = num5; num42 < num6; num42++)
                    {
                        layer.Cell(num41, num42, true).LiquidAmount = 0;
                        layer.Cell(num41, num42, true).WallType = 0;
                    }
                }
            }
            num3 = (int)(val.X - dxStrength * 0.5);
            num4 = (int)(val.X + dxStrength * 0.5);
            num5 = (int)(val.Y - dyStrength * 0.5);
            num6 = (int)(val.Y + dyStrength * 0.5);
            if (num3 < 0)
            {
                num3 = 0;
            }
            if (num4 > layer._settings.Width)
            {
                num4 = layer._settings.Width;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            for (int num43 = num3; num43 < num4; num43++)
            {
                for (int num44 = num5; num44 < num6; num44++)
                {
                    layer.Cell(num43, num44, true).LiquidAmount = 0;
                    layer.Cell(num43, num44, true).HasTile = false;
                    layer.Cell(num43, num44, true).WallType = 0;
                }
            }
            long regionStart = layer._geometry.GetChunkStartX(new ChunkCoord(layer._firstChunk, 0));
            layer.Dungeon = new Result(new GlobalTilePosition(checked(regionStart + (int)val.X), num6),
                new GlobalTilePosition(checked(regionStart + _dungeonX), _dungeonY), layer._crackedType, null);
            if (layer._settings.Drunk)
            {
                // 树和通道消耗地牢的同一条随机流，必须先于入口砌墙及装饰。
                layer.SelectEventColumn(_dungeonX);
                int treeY = (int)layer._region._worldSurface;
                const int minTreeY = 50;
                while (treeY > minTreeY)
                {
                    int clear = 0;
                    for (; clear < 5; clear++)
                    {
                        ref TileSnapshot tile = ref layer.Cell(_dungeonX, treeY - clear);
                        if (tile.HasTile || tile.WallType != 0) break;
                    }
                    if (clear == 5) break;
                    treeY--;
                }
                if (treeY > minTreeY) GrowDungeonTree(_dungeonX, treeY);
            }
            else
            {
                int num47 = 100;
                if (num2 == 1)
                {
                    int num48 = 0;
                    for (int num49 = num4; num49 < num4 + num47; num49++)
                    {
                        num48++;
                        for (int num50 = num6 + num48; num50 < num6 + num47; num50++)
                        {
                            layer.Cell(num49, num50, true).LiquidAmount = 0;
                            layer.Cell(num49, num50 - 1, true).LiquidAmount = 0;
                            layer.Cell(num49, num50 - 2, true).LiquidAmount = 0;
                            layer.Cell(num49, num50 - 3, true).LiquidAmount = 0;
                            if (!(layer.Cell(num49, num50).WallType is >= 7 and <= 9 or >= 94 and <= 99) && layer.Cell(num49, num50).WallType != 3 && layer.Cell(num49, num50).WallType != 83)
                            {
                                layer.Cell(num49, num50, true).HasTile = true;
                                layer.Cell(num49, num50, true).TileType = tileType;
                                layer.Cell(num49, num50, true).Slope = 0;
                        layer.Cell(num49, num50, true).HalfBlock = false;
                            }
                        }
                    }
                }
                else
                {
                    int num51 = 0;
                    for (int num52 = num3; num52 > num3 - num47; num52--)
                    {
                        num51++;
                        for (int num53 = num6 + num51; num53 < num6 + num47; num53++)
                        {
                            layer.Cell(num52, num53, true).LiquidAmount = 0;
                            layer.Cell(num52, num53 - 1, true).LiquidAmount = 0;
                            layer.Cell(num52, num53 - 2, true).LiquidAmount = 0;
                            layer.Cell(num52, num53 - 3, true).LiquidAmount = 0;
                            if (!(layer.Cell(num52, num53).WallType is >= 7 and <= 9 or >= 94 and <= 99) && layer.Cell(num52, num53).WallType != 3 && layer.Cell(num52, num53).WallType != 83)
                            {
                                layer.Cell(num52, num53, true).HasTile = true;
                                layer.Cell(num52, num53, true).TileType = tileType;
                                layer.Cell(num52, num53, true).Slope = 0;
                        layer.Cell(num52, num53, true).HalfBlock = false;
                            }
                        }
                    }
                }
            }
            layer.SelectEventColumn(Math.Clamp((int)val.X, 0, layer._settings.Width - 1));
            num15 = 1 + layer._random.Next(2);
            num16 = 2 + layer._random.Next(4);
            num17 = 0;
            num3 = (int)(val.X - dxStrength * 0.5);
            num4 = (int)(val.X + dxStrength * 0.5);
            if (layer._settings.Drunk)
            {
                if (num2 == 1)
                {
                    num4--;
                    num3--;
                }
                else
                {
                    num3++;
                    num4++;
                }
            }
            else
            {
                num3 += 2;
                num4 -= 2;
            }
            for (int num54 = num3; num54 < num4; num54++)
            {
                for (int num55 = num5; num55 < num6 + 1; num55++)
                {
                    layer.PlaceEvilWall(num54, num55, wallType, mute: true);
                }
                if (!layer._settings.Drunk)
                {
                    num17++;
                    if (num17 >= num16)
                    {
                        num54 += num16 * 2;
                        num17 = 0;
                    }
                }
            }
            if (layer._settings.Drunk)
            {
                num3 = (int)(val.X - dxStrength * 0.5);
                num4 = (int)(val.X + dxStrength * 0.5);
                if (num2 == 1)
                {
                    num3 = num4 - 3;
                }
                else
                {
                    num4 = num3 + 3;
                }
                for (int num56 = num3; num56 < num4; num56++)
                {
                    for (int num57 = num5; num57 < num6 + 1; num57++)
                    {
                        layer.Cell(num56, num57, true).HasTile = true;
                        layer.Cell(num56, num57, true).TileType = tileType;
                        layer.Cell(num56, num57, true).Slope = 0;
                        layer.Cell(num56, num57, true).HalfBlock = false;
                    }
                }
            }
            val.X -= dxStrength * 0.6 * (double)num2;
            layer.SelectEventColumn(Math.Clamp((int)val.X, 0, layer._settings.Width - 1));
            val.Y += dyStrength * 0.5;
            dxStrength = 15.0;
            dyStrength = 3.0;
            val.Y -= dyStrength * 0.5;
            num3 = (int)(val.X - dxStrength * 0.5);
            num4 = (int)(val.X + dxStrength * 0.5);
            num5 = (int)(val.Y - dyStrength * 0.5);
            num6 = (int)(val.Y + dyStrength * 0.5);
            if (num3 < 0)
            {
                num3 = 0;
            }
            if (num4 > layer._settings.Width)
            {
                num4 = layer._settings.Width;
            }
            if (num5 < 0)
            {
                num5 = 0;
            }
            if (num6 > layer._settings.Height)
            {
                num6 = layer._settings.Height;
            }
            for (int num58 = num3; num58 < num4; num58++)
            {
                for (int num59 = num5; num59 < num6; num59++)
                {
                    layer.Cell(num58, num59, true).HasTile = false;
                }
            }
            if (num2 < 0)
            {
                val.X -= 1.0;
            }
            layer.PlaceFortObject((int)val.X, (int)val.Y + 1, 10, 13);
        }

        private void GrowDungeonTree(int x, int groundY)
        {
            layer.SelectEventColumn(x);
            const byte paint = 28;
            const ushort leaves = 192;
            int left = x - layer._random.Next(2, 3);
            int right = x + layer._random.Next(2, 3);
            if (layer._random.Next(5) == 0)
            {
                if (layer._random.Next(2) == 0) left--;
                else right++;
            }
            int width = right - left;
            (int Left, int Right) trunk = (left, right);
            Span<(int X, int Y, int Direction, int Width)> branches = stackalloc (int, int, int, int)[width];
            (int X, int Y, bool Round)[] crowns = new (int, int, bool)[2000];
            int crownCount = 0;
            int gap = layer._random.Next(-8, -4);
            int side = layer._random.Next(2);
            int y = groundY;
            int spacing = layer._random.Next(5, 15);
            layer._treePassageOpen = true;
            int branchCount = 0;
            while (branchCount < width)
            {
                gap++;
                if (gap > spacing)
                {
                    spacing = layer._random.Next(5, 15);
                    gap = 0;
                    int branchY = y + layer._random.Next(5);
                    if (layer._random.Next(5) == 0) side = 1 - side;
                    int direction = side == 0 ? -1 : 1;
                    branches[branchCount++] = (side == 0 ? left : right, branchY, direction, right - left);
                    bool narrow = layer._random.Next(2) == 0;
                    if (narrow && side == 0) left++;
                    else if (narrow) right--;
                    side = 1 - side;
                }
                for (int col = left; col <= right; col++)
                {
                    ref TileSnapshot wood = ref layer.Cell(col, y, true);
                    wood.TileType = DungeonTreeWood;
                    wood.HasTile = true;
                    wood.HalfBlock = false;
                    wood.Slope = 0;
                    wood.TileColor = paint;
                }
                y--;
            }

            for (int index = 0; index < branchCount - 1; index++)
            {
                (int bx, int by, int direction, int branchWidth) = branches[index];
                bx += direction;
                int length = (int)(branchWidth * (1.0 + layer._random.Next(20, 30) * 0.1));
                ref TileSnapshot baseWood = ref layer.Cell(bx, by + 1, true);
                baseWood.TileType = DungeonTreeWood;
                baseWood.HasTile = true;
                baseWood.HalfBlock = false;
                baseWood.TileColor = paint;
                int fork = layer._random.Next(3, 5);
                while (length > 0)
                {
                    length--;
                    ref TileSnapshot wood = ref layer.Cell(bx, by, true);
                    wood.TileType = DungeonTreeWood;
                    wood.HasTile = true;
                    wood.HalfBlock = false;
                    wood.TileColor = paint;
                    wood.Slope = 0;
                    if (layer._random.Next(10) == 0) by += layer._random.Next(2) != 0 ? 1 : -1;
                    else bx += direction;
                    if (fork > 0) fork--;
                    else if (layer._random.Next(2) == 0)
                    {
                        fork = layer._random.Next(2, 5);
                        int tipY = by + (layer._random.Next(2) == 0 ? -1 : 1);
                        ref TileSnapshot joint = ref layer.Cell(bx, by, true);
                        joint.TileType = DungeonTreeWood;
                        joint.HasTile = true;
                        joint.HalfBlock = false;
                        joint.TileColor = paint;
                        joint.Slope = 0;
                        ref TileSnapshot tip = ref layer.Cell(bx, tipY, true);
                        tip.TileType = DungeonTreeWood;
                        tip.HasTile = true;
                        tip.HalfBlock = false;
                        tip.TileColor = paint;
                        crowns[crownCount++] = (bx, by, false);
                    }
                    if (length == 0) crowns[crownCount++] = (bx, by, false);
                }
            }

            int topX = (left + right) / 2;
            int height = layer._random.Next(width * 3, width * 5);
            int leftGap = 0, rightGap = 0;
            for (; height > 0; height--, y--)
            {
                ref TileSnapshot top = ref layer.Cell(topX, y, true);
                top.TileType = DungeonTreeWood;
                top.HasTile = true;
                top.HalfBlock = false;
                top.TileColor = paint;
                if (leftGap > 0) leftGap--;
                if (rightGap > 0) rightGap--;
                for (int direction = -1; direction <= 1; direction += 2)
                {
                    if ((direction < 0 ? leftGap : rightGap) != 0 || layer._random.Next(2) != 0) continue;
                    int bx = topX, by = y;
                    int length = layer._random.Next(width, width * 3);
                    if (direction < 0) leftGap = layer._random.Next(3, 5);
                    else rightGap = layer._random.Next(3, 5);
                    int fork = 0;
                    while (length > 0)
                    {
                        length--;
                        bx += direction;
                        ref TileSnapshot wood = ref layer.Cell(bx, by, true);
                        wood.TileType = DungeonTreeWood;
                        wood.HasTile = true;
                        wood.HalfBlock = false;
                        wood.TileColor = paint;
                        if (length == 0) crowns[crownCount++] = (bx, by, true);
                        if (layer._random.Next(5) == 0)
                        {
                            by += layer._random.Next(2) != 0 ? 1 : -1;
                            ref TileSnapshot bend = ref layer.Cell(bx, by, true);
                            bend.TileType = DungeonTreeWood;
                            bend.HasTile = true;
                            bend.HalfBlock = false;
                            bend.TileColor = paint;
                        }
                        if (fork > 0) fork--;
                        else if (layer._random.Next(3) == 0)
                        {
                            fork = layer._random.Next(2, 4);
                            int tipY = by + (layer._random.Next(2) != 0 ? 1 : -1);
                            ref TileSnapshot tip = ref layer.Cell(bx, tipY, true);
                            tip.TileType = DungeonTreeWood;
                            tip.HasTile = true;
                            tip.HalfBlock = false;
                            tip.TileColor = paint;
                            crowns[crownCount++] = (bx, tipY, true);
                            crowns[crownCount++] = (bx + layer._random.Next(-5, 6), tipY + layer._random.Next(-5, 6), true);
                        }
                    }
                }
                crowns[crownCount++] = (topX, y, false);
                if (layer._random.Next(4) == 0)
                {
                    topX += layer._random.Next(2) != 0 ? 1 : -1;
                    ref TileSnapshot bend = ref layer.Cell(topX, y, true);
                    bend.TileType = DungeonTreeWood;
                    bend.HasTile = true;
                    bend.HalfBlock = false;
                    bend.TileColor = paint;
                }
            }

            // 地下树根保留原格的颜色，且不穿过已有生命木墙。
            int center = (trunk.Left + trunk.Right) / 2;
            for (int col = trunk.Left; col <= trunk.Right; col++)
            {
                int depth = layer._random.Next(1, 6);
                int rootY = groundY + 1;
                while (depth > 0)
                {
                    if (layer.TreeSolid(col, rootY)) depth--;
                    ref TileSnapshot root = ref layer.Cell(col, rootY, true);
                    root.TileType = DungeonTreeWood;
                    root.HasTile = true;
                    root.HalfBlock = false;
                    root.Slope = 0;
                    rootY++;
                }
                int roots = layer._random.Next(2, width + 1);
                for (int index = 0; index < roots; index++)
                {
                    int rx = col, ry = rootY;
                    int direction = Math.Sign(col - center);
                    int dx = direction, dy = 1;
                    int length = layer._random.Next((int)(width * 3.5), width * 6);
                    while (length > 0)
                    {
                        length--;
                        rx += dx;
                        for (int step = 0; step < 2; step++)
                        {
                            if (step == 1) ry += dy;
                            if (layer.Cell(rx, ry).WallType == DungeonTreeWall) continue;
                            ref TileSnapshot root = ref layer.Cell(rx, ry, true);
                            root.TileType = DungeonTreeWood;
                            root.HasTile = true;
                            root.HalfBlock = false;
                            root.Slope = 0;
                        }
                        if (!layer.Cell(rx, ry + 1).HasTile)
                        {
                            dx = 0;
                            dy = 1;
                        }
                        if (layer._random.Next(3) == 0) dx = direction == 0 ? layer._random.Next(-1, 2) : dx == 0 ? direction : 0;
                        if (layer._random.Next(3) == 0) dy = 1 - dy;
                    }
                }
            }

            for (int index = 0; !layer._settings.Remix && index < crownCount; index++)
            {
                (int cx, int cy, bool round) = crowns[index];
                int radius = (int)(layer._random.Next(5, 8) * (1.0 + width * 0.05));
                if (round) radius = layer._random.Next(6, 12) + width;
                double stretch = 2.0 - layer._random.Next(5) * 0.1;
                double limit = radius * 0.9;
                for (int col = cx - radius * 2; col <= cx + radius * 2; col++)
                {
                    for (int row = cy - radius * 2; row <= cy + radius * 2; row++)
                    {
                        int dx = cx - col, dy = cy - row;
                        if (round ? dx * dx + dy * dy >= limit * limit : Math.Abs(dx) + Math.Abs(dy) * stretch >= radius) continue;
                        if (layer.Cell(col, row).TileType == DungeonTreeWood) continue;
                        ref TileSnapshot leaf = ref layer.Cell(col, row, true);
                        leaf.TileType = leaves;
                        leaf.HasTile = true;
                        leaf.HalfBlock = false;
                        leaf.TileColor = paint;
                    }
                }
            }
            GrowDungeonTree_MakePassage(groundY, trunk);
            layer._treePassageOpen = false;
        }

        private void GrowDungeonTree_MakePassage(int groundY, (int Left, int Right) trunk)
        {
            const int woodStyle = 23, dungeonStyle = 12;
            int left = trunk.Left, right = trunk.Right;
            int rows = 0;
            bool firstPlatform = true;
            // 母本仍抽取一次间距，地牢通道本身不生成密室。
            layer._random.Next(5, 16);
            for (int y = groundY - 5; y <= _dungeonY - 5; y++)
            {
                int center = (left + right) / 2;
                layer.SelectEventColumn(center);
                int edge = y > groundY && right - left <= 4 ? 2 : 1;
                for (int x = left - edge; x <= right + edge; x++)
                {
                    ref TileSnapshot tile = ref layer.Cell(x, y);
                    if (x < center - 1 || x > center + 1)
                    {
                        bool protectedTile = tile.TileType is 15 or 304 or 21 or 10 || layer.Cell(x - 1, y).TileType == 10 || layer.Cell(x + 1, y).TileType == 10;
                        if (!protectedTile && !layer._settings.StructureRules.IsDungeonWall(tile.WallType))
                        {
                            ref TileSnapshot wood = ref layer.Cell(x, y, true);
                            wood.TileType = DungeonTreeWood;
                            wood.HasTile = true;
                            wood.HalfBlock = false;
                        }
                        if (!protectedTile && layer.Cell(x - 1, y).TileType == 40) layer.Cell(x - 1, y, true).TileType = 0;
                        if (!protectedTile && layer.Cell(x + 1, y).TileType == 40) layer.Cell(x + 1, y, true).TileType = 0;
                        if (y <= groundY && y > groundY - 4 && x > left - edge && x < right + edge)
                            layer.Cell(x, y, true).WallType = DungeonTreeWall;
                        continue;
                    }
                    if (y <= groundY - 4) continue;
                    if (tile.TileType is not (19 or 15 or 304 or 21 or 10) && layer.Cell(x, y - 1).TileType is not (15 or 304 or 21 or 10) && layer.Cell(x, y + 1).TileType != 10)
                        layer.Cell(x, y, true).HasTile = false;
                    if (!layer._settings.StructureRules.IsDungeonWall(tile.WallType)) layer.Cell(x, y, true).WallType = DungeonTreeWall;
                    for (int neighbor = x - 1; neighbor <= x + 1; neighbor += 2)
                    {
                        ushort wall = layer.Cell(neighbor, y).WallType;
                        if (!layer._settings.StructureRules.IsDungeonWall(wall) && (wall != 0 || y >= layer._region._worldSurface))
                            layer.Cell(neighbor, y, true).WallType = DungeonTreeWall;
                    }
                    if (y == groundY)
                    {
                        layer.Cell(x, y + 1, true).HasTile = false;
                        layer.PlaceStructureObject(x, y + 1, 19, woodStyle);
                    }
                }

                rows++;
                if (rows < 6) continue;
                rows = 0;
                int shift = layer._random.Next(3);
                if (firstPlatform) shift = 2;
                else if (shift == 0) shift = -1;
                if (shift == -1 && layer.Cell(left - 5, y).WallType == DungeonTreeWall) shift = 1;
                else if (shift == 1 && layer.Cell(right + 5, y).WallType == DungeonTreeWall) shift = -1;
                if (shift != 2)
                {
                    left += shift;
                    right += shift;
                    continue;
                }
                firstPlatform = false;
                bool atDungeon = layer._settings.StructureRules.IsDungeonWall(layer.Cell(left, y + 1).WallType)
                    || layer._settings.StructureRules.IsDungeonWall(layer.Cell(left + 1, y + 1).WallType)
                    || layer._settings.StructureRules.IsDungeonWall(layer.Cell(left + 2, y + 1).WallType);
                if (!layer.TreeSolid(left - 1, y + 1) && !layer.TreeSolid(right + 1, y + 1) && atDungeon) continue;
                for (int x = center - 1; x <= center + 1; x++)
                {
                    ref TileSnapshot platform = ref layer.Cell(x, y + 1, true);
                    platform.HasTile = false;
                    platform.HalfBlock = false;
                    platform.Slope = 0;
                    layer.PlaceStructureObject(x, y + 1, 19, atDungeon ? dungeonStyle : woodStyle);
                }
            }
            layer.SelectEventColumn((trunk.Left + trunk.Right) / 2);
            for (int x = trunk.Left; x <= trunk.Right; x++)
            {
                for (int y = groundY - 3; y <= groundY; y++)
                {
                    ref TileSnapshot tile = ref layer.Cell(x, y, true);
                    tile.HasTile = false;
                    if (!layer._settings.StructureRules.IsDungeonWall(tile.WallType)) tile.WallType = DungeonTreeWall;
                }
            }
        }

        private readonly Queue<(int X, int Y)> _wallFrontier = new();

        private void SpreadDungeonWall((int X, int Y, int Anchor) start, ushort wallType)
        {
            // 只有异色通路会扩张，写入目标墙即为访问标志。保留母本的FIFO顺序和实心边缘写入。
            int anchorPage = start.Anchor / ChunkGeometry.DefaultWidth;
            int eventPage = anchorPage;
            _wallFrontier.Enqueue((start.X, start.Y));
            while (_wallFrontier.TryDequeue(out (int X, int Y) point))
            {
                (int col, int row) = point;
                if (col < 1 || row < 1 || col >= layer._settings.Width - 1 || row >= layer._settings.Height - 1) continue;
                int page = col / ChunkGeometry.DefaultWidth;
                if (Math.Abs(page - eventPage) > 1)
                {
                    layer.SelectEventColumn(col);
                    eventPage = page;
                }
                ref readonly TileSnapshot tile = ref layer.Cell(col, row);
                bool spread = tile.WallType != wallType && tile.WallType is not (0 or 244) && !layer.SolidCell(col, row);
                if (spread || tile.HasTile) layer.Cell(col, row, true).WallType = wallType;
                if (!spread) continue;
                foreach ((int dx, int dy) in UnderworldTerrain.LiquidNeighbors) _wallFrontier.Enqueue((col + dx, row + dy));
            }
            if (eventPage != anchorPage) layer.SelectEventColumn(start.Anchor);
        }

        private void DecorateDungeon(ushort brick, int[] array)
        {
            int biomeChestCount = layer._settings.Drunk || layer._settings.BothEvils ? 6 : 5;
            for (int num80 = 0; num80 < biomeChestCount; num80++)
            {
                bool flag5 = false;
                while (!flag5)
                {
                    int num81 = layer._random.Next(_dMinX, _dMaxX);
                    int num82 = layer._random.Next((int)layer._region._worldSurface, _dMaxY);
                    layer.SelectEventColumn(num81);
                    TileSnapshot entry = layer.Cell(num81, num82);
                    if (!(entry.WallType is >= 7 and <= 9 or >= 94 and <= 99) || entry.HasTile)
                    {
                        continue;
                    }
                    ushort chestTileType = 21;
                    int contain = 0;
                    int style2 = 0;
                    switch (num80)
                    {
                    case 0:
                        style2 = 23;
                        contain = 1156;
                        break;
                    case 1:
                        if (!layer._settings.Crimson)
                        {
                            style2 = 24;
                            contain = 1571;
                        }
                        else
                        {
                            style2 = 25;
                            contain = 1569;
                        }
                        break;
                    case 5:
                        if (layer._settings.Crimson)
                        {
                            style2 = 24;
                            contain = 1571;
                        }
                        else
                        {
                            style2 = 25;
                            contain = 1569;
                        }
                        break;
                    case 2:
                        style2 = 26;
                        contain = 1260;
                        break;
                    case 3:
                        style2 = 27;
                        contain = 1572;
                        break;
                    case 4:
                        chestTileType = 467;
                        style2 = 13;
                        contain = 4607;
                        break;
                    }
                    flag5 = layer.PlaceStructureChest(num81, num82, contain, style2, chestTileType);
                }
            }
            int[] array2 = new int[3]
            {
                layer._random.Next(9, 13),
                layer._random.Next(9, 13),
                0
            };
            while (array2[1] == array2[0])
            {
                array2[1] = layer._random.Next(9, 13);
            }
            array2[2] = layer._random.Next(9, 13);
            while (array2[2] == array2[0] || array2[2] == array2[1])
            {
                array2[2] = layer._random.Next(9, 13);
            }

            int num13 = 0;
            const int num14 = 1000;
            int num15 = 0;
            while (num15 < layer._settings.Width / 20)
            {
                num13++;
                int num83 = layer._random.Next(_dMinX, _dMaxX);
                int num84 = layer._random.Next(_dMinY, _dMaxY);
                bool flag6 = true;
                layer.SelectEventColumn(num83);
                TileSnapshot platform = layer.Cell(num83, num84);
                if ((platform.WallType is >= 7 and <= 9 or >= 94 and <= 99) && !platform.HasTile)
                {
                    int num85 = 1;
                    if (layer._random.Next(2) == 0)
                    {
                        num85 = -1;
                    }
                    while (flag6 && !layer.Cell(num83, num84).HasTile)
                    {
                        num83 -= num85;
                        if (num83 >= 5 && num83 <= layer._settings.Width - 5 && num83 % ChunkGeometry.DefaultWidth == (num85 < 0 ? 0 : ChunkGeometry.DefaultWidth - 1)) layer.SelectEventColumn(num83);
                        if (num83 < 5 || num83 > layer._settings.Width - 5)
                        {
                            flag6 = false;
                        }
                        else if (layer.Cell(num83, num84).HasTile && !(layer.Cell(num83, num84).TileType is 41 or 43 or 44))
                        {
                            flag6 = false;
                        }
                    }
                    if (flag6 && layer.Cell(num83, num84).HasTile && (layer.Cell(num83, num84).TileType is 41 or 43 or 44) && layer.Cell(num83, num84 - 1).HasTile && (layer.Cell(num83, num84 - 1).TileType is 41 or 43 or 44) && layer.Cell(num83, num84 + 1).HasTile && (layer.Cell(num83, num84 + 1).TileType is 41 or 43 or 44))
                    {
                        num83 += num85;
                        for (int num86 = num83 - 3; num86 <= num83 + 3; num86++)
                        {
                            for (int num87 = num84 - 3; num87 <= num84 + 3; num87++)
                            {
                                if (layer.Cell(num86, num87).HasTile && layer.Cell(num86, num87).TileType == 19)
                                {
                                    flag6 = false;
                                    break;
                                }
                            }
                        }
                        if (flag6 && (!layer.Cell(num83, num84 - 1).HasTile & !layer.Cell(num83, num84 - 2).HasTile & !layer.Cell(num83, num84 - 3).HasTile))
                        {
                            int num88 = num83;
                            int num89 = num83;
                            while (num88 > _dMinX && num88 < _dMaxX && !layer.Cell(num88, num84).HasTile && !layer.Cell(num88, num84 - 1).HasTile && !layer.Cell(num88, num84 + 1).HasTile)
                            {
                                num88 += num85;
                                if (num88 > _dMinX && num88 < _dMaxX && num88 % ChunkGeometry.DefaultWidth == (num85 > 0 ? 0 : ChunkGeometry.DefaultWidth - 1)) layer.SelectEventColumn(num88);
                            }
                            layer.SelectEventColumn(num83);
                            num88 = Math.Abs(num83 - num88);
                            bool flag7 = false;
                            if (layer._random.Next(2) == 0)
                            {
                                flag7 = true;
                            }
                            if (num88 > 5)
                            {
                                for (int num90 = layer._random.Next(1, 4); num90 > 0; num90--)
                                {
                                    layer.Cell(num83, num84, true).HasTile = true;
                                    layer.Cell(num83, num84, true).Slope = 0;
                                    layer.Cell(num83, num84, true).HalfBlock = false;
                                    layer.Cell(num83, num84, true).TileType = 19;
                                    if (layer.Cell(num83, num84).WallType == array[0])
                                    {
                                        layer.Cell(num83, num84, true).FrameY = (short)(18 * array2[0]);
                                    }
                                    else if (layer.Cell(num83, num84).WallType == array[1])
                                    {
                                        layer.Cell(num83, num84, true).FrameY = (short)(18 * array2[1]);
                                    }
                                    else
                                    {
                                        layer.Cell(num83, num84, true).FrameY = (short)(18 * array2[2]);
                                    }
                                    FrameDungeonPlatform(num83, num84);
                                    if (flag7)
                                    {
                                        PlaceDungeonDecor(num83, num84 - 1, 50);
                                        if (layer._random.Next(50) == 0 && (double)num84 > (layer._region._worldSurface + layer._region._rockLayer) / 2.0 && layer.Cell(num83, num84 - 1).TileType == 50)
                                        {
                                            layer.Cell(num83, num84 - 1, true).FrameX = 90;
                                        }
                                    }
                                    num83 += num85;
                                }
                                num13 = 0;
                                num15++;
                                if (!flag7 && layer._random.Next(2) == 0)
                                {
                                    num83 = num89;
                                    num84--;
                                    int num91 = 0;
                                    if (layer._random.Next(4) == 0)
                                    {
                                        num91 = 1;
                                    }
                                    switch (num91)
                                    {
                                    case 0:
                                        num91 = 13;
                                        break;
                                    case 1:
                                        num91 = 49;
                                        break;
                                    }
                                    PlaceDungeonDecor(num83, num84, (ushort)num91);
                                    if (layer.Cell(num83, num84).TileType == 13)
                                    {
                                        if (layer._random.Next(2) == 0)
                                        {
                                            layer.Cell(num83, num84, true).FrameX = 18;
                                        }
                                        else
                                        {
                                            layer.Cell(num83, num84, true).FrameX = 36;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                if (num13 > num14)
                {
                    num13 = 0;
                    num15++;
                }
            }

            int num92 = 1;
            for (int num93 = 0; num93 < _numDRooms; num93++)
            {
                int num94 = 0;
                while (num94 < 1000)
                {
                    int num95 = (int)((double)_dRoomSize[num93] * 0.4);
                    int i3 = _dRoomX[num93] + layer._random.Next(-num95, num95 + 1);
                    int num96 = _dRoomY[num93] + layer._random.Next(-num95, num95 + 1);
                    int num97 = 0;
                    int style3 = 2;
                    if (num92 == 1)
                    {
                        num92++;
                    }
                    switch (num92)
                    {
                    case 2:
                        num97 = 155;
                        break;
                    case 3:
                        num97 = 156;
                        break;
                    case 4:
                        num97 = ((!layer._settings.Remix) ? 157 : 2623);
                        break;
                    case 5:
                        num97 = 163;
                        break;
                    case 6:
                        num97 = 113;
                        break;
                    case 7:
                        num97 = 3317;
                        break;
                    case 8:
                        num97 = 327;
                        style3 = 0;
                        break;
                    default:
                        num97 = 164;
                        num92 = 0;
                        break;
                    }
                    if ((double)num96 < layer._region._worldSurface + 50.0)
                    {
                        num97 = 327;
                        style3 = 0;
                    }
                    if (num97 == 0 && layer._random.Next(2) == 0)
                    {
                        num94 = 1000;
                        continue;
                    }
                    layer.SelectEventColumn(i3);
                    if (layer.PlaceStructureChest(i3, num96, num97, style3))
                    {
                        num94 += 1000;
                        num92++;
                    }
                    num94++;
                }
            }
            _dMinX -= 25;
            _dMaxX += 25;
            _dMinY -= 25;
            _dMaxY += 25;
            if (_dMinX < 0)
            {
                _dMinX = 0;
            }
            if (_dMaxX > layer._settings.Width)
            {
                _dMaxX = layer._settings.Width;
            }
            if (_dMinY < 0)
            {
                _dMinY = 0;
            }
            if (_dMaxY > layer._settings.Height)
            {
                _dMaxY = layer._settings.Height;
            }
            num13 = num15 = 0;
            MakeDungeon_Lights(brick, ref num13, num14, ref num15, array);
            num13 = num15 = 0;
            MakeDungeon_Traps(ref num13, num14, ref num15);
            double count = MakeDungeon_GroundFurniture(array[0]);
            count = MakeDungeon_Pictures(array, count);
            MakeDungeon_Banners(array, count);
        }

        private void MakeDungeon_Traps(ref int failCount, int failMax, ref int numAdd)
        {
            while (numAdd < layer._settings.Width / 500)
            {
                failCount++;
                int num = layer._random.Next(_dMinX, _dMaxX);
                int num2 = layer._random.Next(_dMinY, _dMaxY);
                while ((double)num2 < layer._region._worldSurface)
                {
                    num2 = layer._random.Next(_dMinY, _dMaxY);
                }
                layer.SelectEventColumn(num);
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(num, num2).WallType) && PlaceDungeonDartTrap(num, num2))
                {
                    failCount = failMax;
                }
                if (failCount > failMax)
                {
                    numAdd++;
                    failCount = 0;
                }
            }
        }

        private void MakeDungeon_Lights(ushort tileType, ref int failCount, int failMax, ref int numAdd, int[] roomWall)
        {

            int[] array = new int[3]
            {
                layer._random.Next(7),
                layer._random.Next(7),
                0
            };
            while (array[1] == array[0])
            {
                array[1] = layer._random.Next(7);
            }
            array[2] = layer._random.Next(7);
            while (array[2] == array[0] || array[2] == array[1])
            {
                array[2] = layer._random.Next(7);
            }
            while (numAdd < layer._settings.Width / 150)
            {
                failCount++;
                int num = layer._random.Next(_dMinX, _dMaxX);
                int num2 = layer._random.Next(_dMinY, _dMaxY);
                layer.SelectEventColumn(num);
                if (layer._settings.StructureRules.IsDungeonWall(layer.Cell(num, num2).WallType))
                {
                    for (int num3 = num2; num3 > _dMinY; num3--)
                    {
                        if (layer.Cell(num, num3 - 1).HasTile && layer.Cell(num, num3 - 1).TileType == tileType)
                        {
                            bool flag = false;
                            for (int i = Math.Max(num - 15, 1); !flag && i <= Math.Min(num + 14, layer._settings.Width - 1); i++)
                            {
                                for (int j = Math.Max(num3 - 15, 1); j <= Math.Min(num3 + 14, layer._settings.Height - 1); j++)
                                {
                                    TileSnapshot tile = layer.Cell(i, j);
                                    if (tile.TileType == 42 || tile.TileType == 34)
                                    {
                                        flag = true;
                                        break;
                                    }
                                }
                            }
                            if (layer.Cell(num - 1, num3).HasTile || layer.Cell(num + 1, num3).HasTile || layer.Cell(num - 1, num3 + 1).HasTile || layer.Cell(num + 1, num3 + 1).HasTile || layer.Cell(num, num3 + 2).HasTile)
                            {
                                flag = true;
                            }
                            if (flag)
                            {
                                break;
                            }
                            bool flag2 = false;
                            if (!flag2 && layer._random.Next(7) == 0)
                            {
                                int style = 27;
                                switch (roomWall[0])
                                {
                                case 7:
                                    style = 27;
                                    break;
                                case 8:
                                    style = 28;
                                    break;
                                case 9:
                                    style = 29;
                                    break;
                                }
                                bool flag3 = false;
                                for (int k = 0; k < 15; k++)
                                {
                                    if (layer.SolidCell(num, num3 + k))
                                    {
                                        flag3 = true;
                                        break;
                                    }
                                }
                                if (!flag3)
                                {
                                    PlaceDungeonDecor(num, num3, 34, style);
                                }
                                if (layer.Cell(num, num3).TileType == 34)
                                {
                                    flag2 = true;
                                    failCount = 0;
                                    numAdd++;
                                    for (int l = 0; l < 1000; l++)
                                    {
                                        int num4 = num + layer._random.Next(-12, 13);
                                        int num5 = num3 + layer._random.Next(3, 21);
                                        if (layer.Cell(num4, num5).HasTile || layer.Cell(num4, num5 + 1).HasTile || !(layer.Cell(num4 - 1, num5).TileType is 41 or 43 or 44) || !(layer.Cell(num4 + 1, num5).TileType is 41 or 43 or 44) || !DungeonSwitchVisible((num4, num5), (num, num3)))
                                        {
                                            continue;
                                        }
                                        if (((layer.SolidCell(num4 - 1, num5) && layer.Cell(num4 - 1, num5).TileType != 10) || (layer.SolidCell(num4 + 1, num5) && layer.Cell(num4 + 1, num5).TileType != 10) || layer.SolidCell(num4, num5 + 1)) && layer._settings.StructureRules.IsDungeonWall(layer.Cell(num4, num5).WallType) && ((layer.Cell(num4 - 1, num5).TileType is 41 or 43 or 44) || (layer.Cell(num4 + 1, num5).TileType is 41 or 43 or 44)))
                                        {
                                            PlaceDungeonDecor(num4, num5, 136);
                                        }
                                        if (!layer.Cell(num4, num5).HasTile)
                                        {
                                            continue;
                                        }
                                        while (num4 != num || num5 != num3)
                                        {
                                            layer.Cell(num4, num5, true).WireRed = true;
                                            if (num4 > num)
                                            {
                                                num4--;
                                            }
                                            if (num4 < num)
                                            {
                                                num4++;
                                            }
                                            layer.Cell(num4, num5, true).WireRed = true;
                                            if (num5 > num3)
                                            {
                                                num5--;
                                            }
                                            if (num5 < num3)
                                            {
                                                num5++;
                                            }
                                            layer.Cell(num4, num5, true).WireRed = true;
                                        }
                                        if (layer._random.Next(3) > 0)
                                        {
                                            layer.Cell(num, num3, true).FrameX = 18;
                                            layer.Cell(num, num3 + 1, true).FrameX = 18;
                                        }
                                        break;
                                    }
                                }
                            }
                            if (flag2)
                            {
                                break;
                            }
                            int style2 = array[0];
                            if (layer.Cell(num, num3).WallType == roomWall[1])
                            {
                                style2 = array[1];
                            }
                            if (layer.Cell(num, num3).WallType == roomWall[2])
                            {
                                style2 = array[2];
                            }
                            PlaceDungeonDecor(num, num3, 42, style2);
                            if (layer.Cell(num, num3).TileType != 42)
                            {
                                break;
                            }
                            flag2 = true;
                            failCount = 0;
                            numAdd++;
                            for (int m = 0; m < 1000; m++)
                            {
                                int num6 = num + layer._random.Next(-12, 13);
                                int num7 = num3 + layer._random.Next(3, 21);
                                if (layer.Cell(num6, num7).HasTile || layer.Cell(num6, num7 + 1).HasTile || layer.Cell(num6 - 1, num7).TileType == 48 || layer.Cell(num6 + 1, num7).TileType == 48 || !DungeonSwitchVisible((num6, num7), (num, num3)))
                                {
                                    continue;
                                }
                                if ((layer.SolidCell(num6 - 1, num7) && layer.Cell(num6 - 1, num7).TileType != 10) || (layer.SolidCell(num6 + 1, num7) && layer.Cell(num6 + 1, num7).TileType != 10) || layer.SolidCell(num6, num7 + 1))
                                {
                                    PlaceDungeonDecor(num6, num7, 136);
                                }
                                if (!layer.Cell(num6, num7).HasTile)
                                {
                                    continue;
                                }
                                while (num6 != num || num7 != num3)
                                {
                                    layer.Cell(num6, num7, true).WireRed = true;
                                    if (num6 > num)
                                    {
                                        num6--;
                                    }
                                    if (num6 < num)
                                    {
                                        num6++;
                                    }
                                    layer.Cell(num6, num7, true).WireRed = true;
                                    if (num7 > num3)
                                    {
                                        num7--;
                                    }
                                    if (num7 < num3)
                                    {
                                        num7++;
                                    }
                                    layer.Cell(num6, num7, true).WireRed = true;
                                }
                                if (layer._random.Next(3) > 0)
                                {
                                    layer.Cell(num, num3, true).FrameX = 18;
                                    layer.Cell(num, num3 + 1, true).FrameX = 18;
                                }
                                break;
                            }
                            break;
                        }
                    }
                }
                if (failCount > failMax)
                {
                    numAdd++;
                    failCount = 0;
                }
            }
        }

        private double MakeDungeon_Banners(int[] roomWall, double count)
        {
            count = 840000.0 / (double)layer._settings.Width;
            for (int i = 0; (double)i < count; i++)
            {
                int num = layer._random.Next(_dMinX, _dMaxX);
                int num2 = layer._random.Next(_dMinY, _dMaxY);
                layer.SelectEventColumn(num);
                while (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(num, num2).WallType) || layer.Cell(num, num2).HasTile)
                {
                    num = layer._random.Next(_dMinX, _dMaxX);
                    num2 = layer._random.Next(_dMinY, _dMaxY);
                    layer.SelectEventColumn(num);
                }
                while (!layer.SolidCell(num, num2) && num2 > 10)
                {
                    num2--;
                }
                num2++;
                if (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(num, num2).WallType) || layer.Cell(num, num2 - 1).TileType == 48 || layer.Cell(num, num2).HasTile || layer.Cell(num, num2 + 1).HasTile || layer.Cell(num, num2 + 2).HasTile || layer.Cell(num, num2 + 3).HasTile)
                {
                    continue;
                }
                bool flag = true;
                for (int j = num - 1; j <= num + 1; j++)
                {
                    for (int k = num2; k <= num2 + 3; k++)
                    {
                        TileSnapshot tile = layer.Cell(j, k);
                        if (tile.HasTile && (tile.TileType == 10 || tile.TileType == 11 || tile.TileType == 91))
                        {
                            flag = false;
                        }
                    }
                }
                if (flag)
                {
                    int num3 = 10;
                    if (layer.Cell(num, num2).WallType == roomWall[1])
                    {
                        num3 = 12;
                    }
                    if (layer.Cell(num, num2).WallType == roomWall[2])
                    {
                        num3 = 14;
                    }
                    num3 += layer._random.Next(2);
                    PlaceDungeonDecor(num, num2, 91, num3);
                }
            }
            return count;
        }

        private double MakeDungeon_Pictures(int[] roomWall, double count)
        {
            count = 420000.0 / (double)layer._settings.Width;
            for (int i = 0; (double)i < count; i++)
            {
                int num = layer._random.Next(_dMinX, _dMaxX);
                int num2 = layer._random.Next((int)layer._region._worldSurface, _dMaxY);
                layer.SelectEventColumn(num);
                while (!layer._settings.StructureRules.IsDungeonWall(layer.Cell(num, num2).WallType) || layer.Cell(num, num2).HasTile)
                {
                    num = layer._random.Next(_dMinX, _dMaxX);
                    num2 = layer._random.Next((int)layer._region._worldSurface, _dMaxY);
                    layer.SelectEventColumn(num);
                }
                int num3 = num;
                int num4 = num;
                int num5 = num2;
                int num6 = num2;
                int num7 = 0;
                int num8 = 0;
                for (int j = 0; j < 2; j++)
                {
                    num3 = num;
                    num4 = num;
                    layer.SelectEventColumn(num);
                    while (!layer.Cell(num3, num2).HasTile && layer._settings.StructureRules.IsDungeonWall(layer.Cell(num3, num2).WallType))
                    {
                        num3--;
                        if (num3 % ChunkGeometry.DefaultWidth == ChunkGeometry.DefaultWidth - 1) layer.SelectEventColumn(num3);
                    }
                    num3++;
                    layer.SelectEventColumn(num);
                    while (!layer.Cell(num4, num2).HasTile && layer._settings.StructureRules.IsDungeonWall(layer.Cell(num4, num2).WallType))
                    {
                        num4++;
                        if (num4 % ChunkGeometry.DefaultWidth == 0) layer.SelectEventColumn(num4);
                    }
                    num4--;
                    num = (num3 + num4) / 2;
                    layer.SelectEventColumn(num);
                    num5 = num2;
                    num6 = num2;
                    while (!layer.Cell(num, num5).HasTile && layer._settings.StructureRules.IsDungeonWall(layer.Cell(num, num5).WallType))
                    {
                        num5--;
                    }
                    num5++;
                    for (; !layer.Cell(num, num6).HasTile && layer._settings.StructureRules.IsDungeonWall(layer.Cell(num, num6).WallType); num6++)
                    {
                    }
                    num6--;
                    num2 = (num5 + num6) / 2;
                }
                num3 = num;
                num4 = num;
                layer.SelectEventColumn(num);
                while (!layer.Cell(num3, num2).HasTile && !layer.Cell(num3, num2 - 1).HasTile && !layer.Cell(num3, num2 + 1).HasTile)
                {
                    num3--;
                    if (num3 % ChunkGeometry.DefaultWidth == ChunkGeometry.DefaultWidth - 1) layer.SelectEventColumn(num3);
                }
                num3++;
                layer.SelectEventColumn(num);
                while (!layer.Cell(num4, num2).HasTile && !layer.Cell(num4, num2 - 1).HasTile && !layer.Cell(num4, num2 + 1).HasTile)
                {
                    num4++;
                    if (num4 % ChunkGeometry.DefaultWidth == 0) layer.SelectEventColumn(num4);
                }
                num4--;
                num5 = num2;
                num6 = num2;
                while (!layer.Cell(num, num5).HasTile && !layer.Cell(num - 1, num5).HasTile && !layer.Cell(num + 1, num5).HasTile)
                {
                    num5--;
                }
                num5++;
                for (; !layer.Cell(num, num6).HasTile && !layer.Cell(num - 1, num6).HasTile && !layer.Cell(num + 1, num6).HasTile; num6++)
                {
                }
                num6--;
                num = (num3 + num4) / 2;
                layer.SelectEventColumn(num);
                num2 = (num5 + num6) / 2;
                num7 = num4 - num3;
                num8 = num6 - num5;
                if (num7 <= 7 || num8 <= 5)
                {
                    continue;
                }
                bool[] array = new bool[3] { true, false, false };
                if (num7 > num8 * 3 && num7 > 21)
                {
                    array[1] = true;
                }
                if (num8 > num7 * 3 && num8 > 21)
                {
                    array[2] = true;
                }
                int num9 = layer._random.Next(3);
                if (layer.Cell(num, num2).WallType == roomWall[0])
                {
                    num9 = 0;
                }
                while (!array[num9])
                {
                    num9 = layer._random.Next(3);
                }
                if (NearDungeonPictureGroup(num, num2))
                {
                    num9 = -1;
                }
                switch (num9)
                {
                case 0:
                {
                    (int tileType, int style) paintingEntry2 = RollDungeonPicture();
                    if (layer.Cell(num, num2).WallType != roomWall[0])
                    {
                        paintingEntry2 = RollDungeonBonePicture();
                    }
                    if (!NearDungeonPicture(num, num2))
                    {
                        PlaceDungeonDecor(num, num2, paintingEntry2.tileType, paintingEntry2.style);
                    }
                    break;
                }
                case 1:
                {
                    (int tileType, int style) paintingEntry3 = RollDungeonPicture();
                    if (layer.Cell(num, num2).WallType != roomWall[0])
                    {
                        paintingEntry3 = RollDungeonBonePicture();
                    }
                    if (!layer.Cell(num, num2).HasTile)
                    {
                        PlaceDungeonDecor(num, num2, paintingEntry3.tileType, paintingEntry3.style);
                    }
                    int num13 = num;
                    int num14 = num2;
                    int num15 = num2;
                    for (int m = 0; m < 2; m++)
                    {
                        num += 7;
                        num5 = num15;
                        num6 = num15;
                        while (!layer.Cell(num, num5).HasTile && !layer.Cell(num - 1, num5).HasTile && !layer.Cell(num + 1, num5).HasTile)
                        {
                            num5--;
                        }
                        num5++;
                        for (; !layer.Cell(num, num6).HasTile && !layer.Cell(num - 1, num6).HasTile && !layer.Cell(num + 1, num6).HasTile; num6++)
                        {
                        }
                        num6--;
                        num15 = (num5 + num6) / 2;
                        paintingEntry3 = RollDungeonPicture();
                        if (layer.Cell(num, num15).WallType != roomWall[0])
                        {
                            paintingEntry3 = RollDungeonBonePicture();
                        }
                        if (Math.Abs(num14 - num15) >= 4 || NearDungeonPicture(num, num15))
                        {
                            break;
                        }
                        PlaceDungeonDecor(num, num15, paintingEntry3.tileType, paintingEntry3.style);
                    }
                    num15 = num2;
                    num = num13;
                    for (int n = 0; n < 2; n++)
                    {
                        num -= 7;
                        num5 = num15;
                        num6 = num15;
                        while (!layer.Cell(num, num5).HasTile && !layer.Cell(num - 1, num5).HasTile && !layer.Cell(num + 1, num5).HasTile)
                        {
                            num5--;
                        }
                        num5++;
                        for (; !layer.Cell(num, num6).HasTile && !layer.Cell(num - 1, num6).HasTile && !layer.Cell(num + 1, num6).HasTile; num6++)
                        {
                        }
                        num6--;
                        num15 = (num5 + num6) / 2;
                        paintingEntry3 = RollDungeonPicture();
                        if (layer.Cell(num, num15).WallType != roomWall[0])
                        {
                            paintingEntry3 = RollDungeonBonePicture();
                        }
                        if (Math.Abs(num14 - num15) >= 4 || NearDungeonPicture(num, num15))
                        {
                            break;
                        }
                        PlaceDungeonDecor(num, num15, paintingEntry3.tileType, paintingEntry3.style);
                    }
                    break;
                }
                case 2:
                {
                    (int tileType, int style) paintingEntry = RollDungeonPicture();
                    if (layer.Cell(num, num2).WallType != roomWall[0])
                    {
                        paintingEntry = RollDungeonBonePicture();
                    }
                    if (!layer.Cell(num, num2).HasTile)
                    {
                        PlaceDungeonDecor(num, num2, paintingEntry.tileType, paintingEntry.style);
                    }
                    int num10 = num2;
                    int num11 = num;
                    int num12 = num;
                    for (int k = 0; k < 3; k++)
                    {
                        num2 += 7;
                        num3 = num12;
                        num4 = num12;
                        layer.SelectEventColumn(num12);
                        while (!layer.Cell(num3, num2).HasTile && !layer.Cell(num3, num2 - 1).HasTile && !layer.Cell(num3, num2 + 1).HasTile)
                        {
                            num3--;
                            if (num3 % ChunkGeometry.DefaultWidth == ChunkGeometry.DefaultWidth - 1) layer.SelectEventColumn(num3);
                        }
                        num3++;
                        layer.SelectEventColumn(num12);
                        while (!layer.Cell(num4, num2).HasTile && !layer.Cell(num4, num2 - 1).HasTile && !layer.Cell(num4, num2 + 1).HasTile)
                        {
                            num4++;
                            if (num4 % ChunkGeometry.DefaultWidth == 0) layer.SelectEventColumn(num4);
                        }
                        num4--;
                        num12 = (num3 + num4) / 2;
                        layer.SelectEventColumn(num12);
                        paintingEntry = RollDungeonPicture();
                        if (layer.Cell(num12, num2).WallType != roomWall[0])
                        {
                            paintingEntry = RollDungeonBonePicture();
                        }
                        if (Math.Abs(num11 - num12) >= 4 || NearDungeonPicture(num12, num2))
                        {
                            break;
                        }
                        PlaceDungeonDecor(num12, num2, paintingEntry.tileType, paintingEntry.style);
                    }
                    num12 = num;
                    num2 = num10;
                    for (int l = 0; l < 3; l++)
                    {
                        num2 -= 7;
                        num3 = num12;
                        num4 = num12;
                        layer.SelectEventColumn(num12);
                        while (!layer.Cell(num3, num2).HasTile && !layer.Cell(num3, num2 - 1).HasTile && !layer.Cell(num3, num2 + 1).HasTile)
                        {
                            num3--;
                            if (num3 % ChunkGeometry.DefaultWidth == ChunkGeometry.DefaultWidth - 1) layer.SelectEventColumn(num3);
                        }
                        num3++;
                        layer.SelectEventColumn(num12);
                        while (!layer.Cell(num4, num2).HasTile && !layer.Cell(num4, num2 - 1).HasTile && !layer.Cell(num4, num2 + 1).HasTile)
                        {
                            num4++;
                            if (num4 % ChunkGeometry.DefaultWidth == 0) layer.SelectEventColumn(num4);
                        }
                        num4--;
                        num12 = (num3 + num4) / 2;
                        layer.SelectEventColumn(num12);
                        paintingEntry = RollDungeonPicture();
                        if (layer.Cell(num12, num2).WallType != roomWall[0])
                        {
                            paintingEntry = RollDungeonBonePicture();
                        }
                        if (Math.Abs(num11 - num12) >= 4 || NearDungeonPicture(num12, num2))
                        {
                            break;
                        }
                        PlaceDungeonDecor(num12, num2, paintingEntry.tileType, paintingEntry.style);
                    }
                    break;
                }
                }
            }
            return count;
        }

        private double MakeDungeon_GroundFurniture(int wallType)
        {
            double num = (double)(2000 * layer._settings.Width) / 4200.0;
            int num2 = 1 + (int)((double)layer._settings.Width / 4200.0);
            int num3 = 1 + (int)((double)layer._settings.Width / 4200.0);
            for (int i = 0; (double)i < num; i++)
            {
                if (num2 > 0 || num3 > 0)
                {
                    i--;
                }
                int num4 = layer._random.Next(_dMinX, _dMaxX);
                int j = layer._random.Next((int)layer._region._worldSurface + 10, _dMaxY);
                TileSnapshot tile;
                while (true)
                {
                    layer.SelectEventColumn(num4);
                    tile = layer.Cell(num4, j);
                    if (layer._settings.StructureRules.IsDungeonWall(tile.WallType))
                    {
                        if (!tile.HasTile)
                        {
                            break;
                        }
                    }
                    num4 = layer._random.Next(_dMinX, _dMaxX);
                    j = layer._random.Next((int)layer._region._worldSurface + 10, _dMaxY);
                }
                if (!layer._settings.StructureRules.IsDungeonWall(tile.WallType))
                {
                    continue;
                }
                if (tile.HasTile)
                {
                    continue;
                }
                for (; !layer.SolidCell(num4, j) && j < (layer._settings.Height - 200); j++)
                {
                }
                j--;
                int num5 = num4;
                int num6 = num4;
                while (true)
                {
                    tile = layer.Cell(num5, j);
                    if (tile.HasTile || !layer.SolidCell(num5, j + 1))
                    {
                        break;
                    }
                    num5--;
                    if (num5 % ChunkGeometry.DefaultWidth == ChunkGeometry.DefaultWidth - 1) layer.SelectEventColumn(num5);
                }
                num5++;
                layer.SelectEventColumn(num4);
                while (true)
                {
                    tile = layer.Cell(num6, j);
                    if (tile.HasTile || !layer.SolidCell(num6, j + 1))
                    {
                        break;
                    }
                    num6++;
                    if (num6 % ChunkGeometry.DefaultWidth == 0) layer.SelectEventColumn(num6);
                }
                num6--;
                int num7 = num6 - num5;
                int num8 = (num6 + num5) / 2;
                layer.SelectEventColumn(num8);
                tile = layer.Cell(num8, j);
                if (tile.HasTile)
                {
                    continue;
                }
                if (!layer._settings.StructureRules.IsDungeonWall(tile.WallType) || !layer.SolidCell(num8, j + 1))
                {
                    continue;
                }
                tile = layer.Cell(num8, j + 1);
                if (tile.TileType == 48)
                {
                    continue;
                }
                int style = 13;
                int style2 = 10;
                int style3 = 11;
                int num9 = 1;
                int num10 = 46;
                int style4 = 1;
                int num11 = 5;
                int num12 = 11;
                int num13 = 5;
                int num14 = 6;
                int num15 = 21;
                int num16 = 22;
                int num17 = 24;
                int num18 = 30;
                switch (wallType)
                {
                case 8:
                    style = 14;
                    style2 = 11;
                    style3 = 12;
                    num9 = 2;
                    num10 = 47;
                    style4 = 2;
                    num11 = 6;
                    num12 = 12;
                    num13 = 6;
                    num14 = 7;
                    num15 = 22;
                    num16 = 23;
                    num17 = 25;
                    num18 = 31;
                    break;
                case 9:
                    style = 15;
                    style2 = 12;
                    style3 = 13;
                    num9 = 3;
                    num10 = 48;
                    style4 = 3;
                    num11 = 7;
                    num12 = 13;
                    num13 = 7;
                    num14 = 8;
                    num15 = 23;
                    num16 = 24;
                    num17 = 26;
                    num18 = 32;
                    break;
                }
                tile = layer.Cell(num8, j);
                if (tile.WallType >= 94)
                {
                    tile = layer.Cell(num8, j);
                    if (tile.WallType <= 105)
                    {
                        style = 17;
                        style2 = 14;
                        style3 = 15;
                        num9 = -1;
                        num10 = -1;
                        style4 = 5;
                        num11 = -1;
                        num12 = -1;
                        num13 = -1;
                        num14 = -1;
                        num15 = -1;
                        num16 = -1;
                        num17 = -1;
                        num18 = -1;
                    }
                }
                int num19 = layer._random.Next(13);
                if ((num19 == 10 || num19 == 11 || num19 == 12) && layer._random.Next(4) != 0)
                {
                    num19 = layer._random.Next(13);
                }
                while ((num19 == 2 && num10 == -1) || (num19 == 5 && num11 == -1) || (num19 == 6 && num12 == -1) || (num19 == 7 && num13 == -1) || (num19 == 8 && num14 == -1) || (num19 == 9 && num15 == -1) || (num19 == 10 && num16 == -1) || (num19 == 11 && num17 == -1) || (num19 == 12 && num18 == -1))
                {
                    num19 = layer._random.Next(13);
                }
                int num20 = 0;
                int num21 = 0;
                if (num19 == 0)
                {
                    num20 = 5;
                    num21 = 4;
                }
                if (num19 == 1)
                {
                    num20 = 4;
                    num21 = 3;
                }
                if (num19 == 2)
                {
                    num20 = 3;
                    num21 = 5;
                }
                if (num19 == 3)
                {
                    num20 = 4;
                    num21 = 6;
                }
                if (num19 == 4)
                {
                    num20 = 3;
                    num21 = 3;
                }
                if (num19 == 5)
                {
                    num20 = 5;
                    num21 = 3;
                }
                if (num19 == 6)
                {
                    num20 = 5;
                    num21 = 4;
                }
                if (num19 == 7)
                {
                    num20 = 5;
                    num21 = 4;
                }
                if (num19 == 8)
                {
                    num20 = 5;
                    num21 = 4;
                }
                if (num19 == 9)
                {
                    num20 = 5;
                    num21 = 3;
                }
                if (num19 == 10)
                {
                    num20 = 2;
                    num21 = 4;
                }
                if (num19 == 11)
                {
                    num20 = 3;
                    num21 = 3;
                }
                if (num19 == 12)
                {
                    num20 = 2;
                    num21 = 5;
                }
                for (int k = num8 - num20; k <= num8 + num20; k++)
                {
                    for (int l = j - num21; l <= j; l++)
                    {
                        tile = layer.Cell(k, l);
                        if (tile.HasTile)
                        {
                            num19 = -1;
                            break;
                        }
                    }
                }
                if ((double)num7 < (double)num20 * 1.75)
                {
                    num19 = -1;
                }
                if (num2 > 0 || num3 > 0)
                {
                    if (num2 > 0)
                    {
                        PlaceDungeonDecor(num8, j, 355);
                        tile = layer.Cell(num8, j);
                        if (tile.TileType == 355)
                        {
                            num2--;
                        }
                    }
                    else if (num3 > 0)
                    {
                        PlaceDungeonDecor(num8, j, 354);
                        tile = layer.Cell(num8, j);
                        if (tile.TileType == 354)
                        {
                            num3--;
                        }
                    }
                    continue;
                }
                switch (num19)
                {
                case 0:
                {
                    PlaceDungeonDecor(num8, j, 14, style2);
                    tile = layer.Cell(num8, j);
                    if (tile.HasTile)
                    {
                        tile = layer.Cell(num8 - 2, j);
                        if (!tile.HasTile)
                        {
                            PlaceDungeonDecor(num8 - 2, j, 15, style);
                            tile = layer.Cell(num8 - 2, j);
                            if (tile.HasTile)
                            {
                                layer.Cell(num8 - 2, j, true).FrameX += 18;
                                layer.Cell(num8 - 2, j - 1, true).FrameX += 18;
                            }
                        }
                        tile = layer.Cell(num8 + 2, j);
                        if (!tile.HasTile)
                        {
                            PlaceDungeonDecor(num8 + 2, j, 15, style);
                        }
                    }
                    for (int n = num8 - 1; n <= num8 + 1; n++)
                    {
                        if (layer._random.Next(2) != 0)
                        {
                            continue;
                        }
                        tile = layer.Cell(n, j - 2);
                        if (tile.HasTile)
                        {
                            continue;
                        }
                        int num23 = layer._random.Next(5);
                        if (num9 != -1 && num23 <= 1)
                        {
                            tile = layer.Cell(n - 1, j - 2);
                            if (!DungeonTileLighted(tile.TileType))
                            {
                                PlaceDungeonDecor(n, j - 2, 33, num9);
                            }
                        }
                        if (num23 == 2)
                        {
                            tile = layer.Cell(n - 1, j - 2);
                            if (!DungeonTileLighted(tile.TileType))
                            {
                                PlaceDungeonDecor(n, j - 2, 49);
                            }
                        }
                        if (num23 == 3)
                        {
                            PlaceDungeonDecor(n, j - 2, 50);
                        }
                        if (num23 == 4)
                        {
                            PlaceDungeonDecor(n, j - 2, 103);
                        }
                    }
                    break;
                }
                case 1:
                {
                    PlaceDungeonDecor(num8, j, 18, style3);
                    tile = layer.Cell(num8, j);
                    if (!tile.HasTile)
                    {
                        break;
                    }
                    if (layer._random.Next(2) == 0)
                    {
                        tile = layer.Cell(num8 - 1, j);
                        if (!tile.HasTile)
                        {
                            PlaceDungeonDecor(num8 - 1, j, 15, style);
                            tile = layer.Cell(num8 - 1, j);
                            if (tile.HasTile)
                            {
                                layer.Cell(num8 - 1, j, true).FrameX += 18;
                                layer.Cell(num8 - 1, j - 1, true).FrameX += 18;
                            }
                        }
                    }
                    else
                    {
                        tile = layer.Cell(num8 + 2, j);
                        if (!tile.HasTile)
                        {
                            PlaceDungeonDecor(num8 + 2, j, 15, style);
                        }
                    }
                    for (int m = num8; m <= num8 + 1; m++)
                    {
                        if (layer._random.Next(2) != 0)
                        {
                            continue;
                        }
                        tile = layer.Cell(m, j - 1);
                        if (tile.HasTile)
                        {
                            continue;
                        }
                        int num22 = layer._random.Next(5);
                        if (num9 != -1 && num22 <= 1)
                        {
                            tile = layer.Cell(m - 1, j - 1);
                            if (!DungeonTileLighted(tile.TileType))
                            {
                                PlaceDungeonDecor(m, j - 1, 33, num9);
                            }
                        }
                        if (num22 == 2)
                        {
                            tile = layer.Cell(m - 1, j - 1);
                            if (!DungeonTileLighted(tile.TileType))
                            {
                                PlaceDungeonDecor(m, j - 1, 49);
                            }
                        }
                        if (num22 == 3)
                        {
                            PlaceDungeonDecor(m, j - 1, 50);
                        }
                        if (num22 == 4)
                        {
                            PlaceDungeonDecor(m, j - 1, 103);
                        }
                    }
                    break;
                }
                case 2:
                    PlaceDungeonDecor(num8, j, 105, num10);
                    break;
                case 3:
                    PlaceDungeonDecor(num8, j, 101, style4);
                    break;
                case 4:
                    if (layer._random.Next(2) == 0)
                    {
                        PlaceDungeonDecor(num8, j, 15, style);
                        layer.Cell(num8, j, true).FrameX += 18;
                        layer.Cell(num8, j - 1, true).FrameX += 18;
                    }
                    else
                    {
                        PlaceDungeonDecor(num8, j, 15, style);
                    }
                    break;
                case 5:
                    if (layer._random.Next(2) == 0)
                    {
                        PlaceDungeonDecor(num8, j, 79, num11, 1);
                    }
                    else
                    {
                        PlaceDungeonDecor(num8, j, 79, num11, -1);
                    }
                    break;
                case 6:
                    PlaceDungeonDecor(num8, j, 87, num12);
                    break;
                case 7:
                    PlaceDungeonDecor(num8, j, 88, num13);
                    break;
                case 8:
                    PlaceDungeonDecor(num8, j, 89, num14);
                    break;
                case 9:
                    if (layer._random.Next(2) == 0)
                    {
                        PlaceDungeonDecor(num8, j, 90, num15, 1);
                    }
                    else
                    {
                        PlaceDungeonDecor(num8, j, 90, num15, -1);
                    }
                    break;
                case 10:
                    PlaceDungeonDecor(num8, j, 93, num17);
                    break;
                case 11:
                    PlaceDungeonDecor(num8, j, 100, num16);
                    break;
                case 12:
                    PlaceDungeonDecor(num8, j, 104, num18);
                    break;
                }
            }
            return num;
        }

        private (int tileType, int style) RollDungeonBonePicture()
        {
            int num = layer._random.Next(2);
            int num2 = 0;
            switch (num)
            {
            case 0:
                num = 240;
                num2 = layer._random.Next(2);
                switch (num2)
                {
                case 0:
                    num2 = 16;
                    break;
                case 1:
                    num2 = 17;
                    break;
                }
                break;
            case 1:
                num = 241;
                num2 = layer._random.Next(9);
                break;
            }
            return (num, num2);
        }

        private (int tileType, int style) RollDungeonPicture()
        {
            int num = layer._random.Next(3);
            int num2 = 0;
            if (num <= 1)
            {
                int maxValue = 7;
                num = 240;
                num2 = layer._random.Next(maxValue);
                if (num2 == 6)
                {
                    num2 = layer._random.Next(maxValue);
                }
                switch (num2)
                {
                case 0:
                    num2 = 12;
                    break;
                case 1:
                    num2 = 13;
                    break;
                case 2:
                    num2 = 14;
                    break;
                case 3:
                    num2 = 15;
                    break;
                case 4:
                    num2 = 18;
                    break;
                case 5:
                    num2 = 19;
                    break;
                case 6:
                    num2 = 23;
                    break;
                }
            }
            else if (num == 2)
            {
                num = 242;
                int maxValue2 = 17;
                num2 = layer._random.Next(maxValue2);
                switch (num2)
                {
                case 14:
                    num2 = 15;
                    break;
                case 15:
                    num2 = 16;
                    break;
                case 16:
                    num2 = 30;
                    break;
                }
            }
            return (num, num2);
        }

        private bool NearDungeonPicture(int x, int y)
        {
            for (int i = x - 4; i <= x + 3; i++)
            {
                for (int j = y - 3; j <= y + 2; j++)
                {
                    if (layer.Cell(i, j).HasTile)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private bool NearDungeonPictureGroup(int x, int y)
        {
            TileSnapshot origin = layer.Cell(x, y);
            if (origin.WallType != 7 && origin.WallType != 8 && origin.WallType != 9)
            {
                for (int i = x - 8; i <= x + 8; i++)
                {
                    for (int j = y - 5; j <= y + 5; j++)
                    {
                        TileSnapshot tile = layer.Cell(i, j);
                        if (tile.HasTile && (tile.TileType == 240 || tile.TileType == 241 || tile.TileType == 242))
                        {
                            return true;
                        }
                    }
                }
            }
            else
            {
                for (int k = x - 15; k <= x + 15; k++)
                {
                    for (int l = y - 10; l <= y + 10; l++)
                    {
                        TileSnapshot tile = layer.Cell(k, l);
                        if (tile.HasTile && (tile.TileType == 240 || tile.TileType == 241 || tile.TileType == 242))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        // 地牢装饰检查相邻图格的材料ID，即使该格已经失活。
        private static bool DungeonTileLighted(ushort type) => type is
            4 or 17 or 19 or 20 or 22 or 26 or 27 or 31 or >= 33 and <= 35 or 37 or 42 or 49 or 58 or 61 or >= 70 and <= 72 or
            76 or 77 or 83 or 84 or 92 or 93 or 95 or 96 or 98 or 100 or 109 or 125 or 126 or 129 or 133 or 140 or
            149 or 160 or 171 or 173 or 174 or 184 or 190 or 204 or 209 or 215 or 237 or 238 or >= 262 and <= 268 or
            270 or 271 or 286 or 302 or >= 316 and <= 318 or 327 or 336 or >= 340 and <= 344 or >= 346 and <= 350 or
            354 or 356 or 370 or 372 or 381 or 390 or 391 or 405 or >= 415 and <= 418 or 429 or 463 or 491 or
            >= 500 and <= 503 or 517 or 519 or 528 or >= 534 and <= 537 or 539 or 540 or 548 or 564 or >= 568 and <= 570 or
            572 or 578 or >= 580 and <= 582 or >= 592 and <= 594 or 597 or 598 or 613 or 614 or 619 or 620 or
            >= 625 and <= 628 or 633 or 634 or 637 or 638 or 646 or 656 or >= 658 and <= 660 or 663 or 667 or
            684 or >= 687 and <= 692;

        private void FrameDungeonPlatform(int x, int y)
        {
            TileSnapshot left = layer.Cell(x - 1, y), right = layer.Cell(x + 1, y);
            int a = Side(left), b = Side(right);
            if (a == -1 && layer.Cell(x - 1, y - 1) is { HasTile: true, TileType: 19, Slope: 1 }) a = 19;
            if (b == -1 && layer.Cell(x + 1, y - 1) is { HasTile: true, TileType: 19, Slope: 2 }) b = 19;
            if (a == 19 && left.Slope == 2 && b != 19) b = -1;
            if (b == 19 && right.Slope == 1 && a != 19) a = -1;
            int frame = (a, b) switch
            {
                (19, 19) => (left.Slope == 2, right.Slope == 1) switch { (true,true) => 252, (true,false) => 216, (false,true) => 234, _ => 0 },
                (19, -1) => left.Slope == 2 ? 270 : 18, (-1, 19) => right.Slope == 1 ? 288 : 36,
                (_, 19) => 54, (19, _) => 72, (-1, -1) => 90, (_, -1) => 108, (-1, _) => 126, _ => 90
            };
            if (layer.Cell(x, y).FrameX != frame) layer.Cell(x, y, true).FrameX = (short)frame;
            int Side(TileSnapshot tile) => !tile.HasTile ? -1 : layer._settings.StructureRules.IsPlatform(tile.TileType)
                ? (tile.HalfBlock ? -1 : 19) : tile.TileType != layer._crackedType && SolidGenerationMaterial(tile.TileType) ? tile.TileType : -1;
        }

        private bool DungeonSwitchVisible((int X, int Y) start, (int X, int Y) end)
        {
            (int x, int y) = start;
            bool clear = true;
            while (clear && (x != end.X || y != end.Y))
            {
                if (Math.Abs(x - end.X) > Math.Abs(y - end.Y))
                {
                    x += Math.Sign(end.X - x);
                    clear = !layer.SolidCell(x, y - 1) || !layer.SolidCell(x, y + 1);
                }
                else
                {
                    y += Math.Sign(end.Y - y);
                    clear = !layer.SolidCell(x - 1, y) || !layer.SolidCell(x + 1, y);
                }
                TileSnapshot tile = layer.Cell(x, y);
                clear &= !tile.HasTile || tile.Inactive || tile.TileType == layer._crackedType || !SolidGenerationMaterial(tile.TileType);
            }
            return clear;
        }

        private bool PlaceDungeonDartTrap(int x, int y)
        {
            if (x * (long)x + y * (long)y < 10000) return false;
            bool deep = false;
            while (!TrapSolid(x, y))
            {
                if (++y > layer._settings.Height - 10) return false;
                deep |= y >= layer._settings.Height - 300;
            }
            y--;
            if (deep || x < 3 || x >= layer._settings.Width - 3 || y < 3 || y >= layer._settings.Height - 3) return false;
            TileSnapshot plate = layer.Cell(x, y);
            if (plate.WallType == 87 || (plate.LiquidAmount > 0 && plate.LiquidType == LiquidID.Lava)) return false;
            if (!layer._settings.NoTraps)
                for (int col = Math.Max(0, x - 20); col <= Math.Min(layer._settings.Width - 1, x + 20); col++)
                    for (int row = Math.Max(0, y - 20); row <= Math.Min(layer._settings.Height - 1, y + 20); row++)
                        if (layer.Cell(col, row) is { HasTile: true, TileType: 70 }) return false;
            for (int col = x - 1; col <= x + 1; col++)
                for (int row = y - 2; row <= y; row++)
                    if (layer.Cell(col,row) is { HasTile: true, Inactive: false }) return false;
            if (layer.Cell(x, y + 1).TileType is 48 or 232) return false;
            int dartY = y - layer._random.Next(3), left = x, right = x;
            while (left >= 0 && !TrapSolid(left, dartY) && layer.Cell(left, dartY).TileType is not (481 or 482 or 483))
            {
                left--;
                if (left >= 0 && left % ChunkGeometry.DefaultWidth == ChunkGeometry.DefaultWidth - 1) layer.SelectEventColumn(left);
            }
            layer.SelectEventColumn(x);
            while (right < layer._settings.Width && !TrapSolid(right, dartY) && layer.Cell(right, dartY).TileType is not (481 or 482 or 483))
            {
                right++;
                if (right < layer._settings.Width && right % ChunkGeometry.DefaultWidth == 0) layer.SelectEventColumn(right);
            }
            if (left < 0 || right >= layer._settings.Width) return false;
            layer.SelectEventColumn(x);
            bool leftFits = Fits(left), rightFits = Fits(right);
            if (!leftFits && !rightFits) return false;
            bool useRight = rightFits && (!leftFits || layer._random.Next(2) == 0);
            int dartX = useRight ? right : left;
            if (layer.Cell(dartX,dartY).TileType == 190) return false;
            PlaceDungeonDecor(x,y,135,plate.WallType != 0 ? 2 : layer._random.Next(2,4));
            ref TileSnapshot dart = ref layer.Cell(dartX,dartY,true);
            if (dart.HasTile)
            {
                dart.HasTile = dart.HalfBlock = dart.Inactive = dart.InvisibleBlock = dart.FullbrightBlock = false;
                dart.TileType = dart.TileColor = dart.TileFrameNumber = 0;
                dart.FrameX = dart.FrameY = -1;
                FrameDungeonSquare(dartX,dartY);
            }
            PlaceDungeonDecor(dartX,dartY,137);
            if (!useRight) dart.FrameX += 18;
            while (x != dartX || y != dartY)
            {
                layer.Cell(x,y,true).WireRed = true;
                x += Math.Sign(dartX - x);
                layer.Cell(x,y,true).WireRed = true;
                y += Math.Sign(dartY - y);
                layer.Cell(x,y,true).WireRed = true;
            }
            return true;
            bool TrapSolid(int col, int row) => layer.SolidCell(col,row) && (!layer._settings.NoTraps || layer.Cell(col,row).TileType != 138);
            bool Fits(int col) => Math.Abs(col-x) is > 5 and < 50 && TrapSolid(col,dartY+1) &&
                layer.Cell(col,dartY).TileType is not (10 or 48) && layer.Cell(col,dartY+1).TileType is not (10 or 48);
        }

        private void FrameDungeonSquare(int x, int y)
        {
            // 地形变帧会递归到沙漠物件，拆除失去支撑的物件时仍需沿用结构刷帧规则。
            bool previousMode = layer.FramingStructureObjects;
            layer.FramingStructureObjects = true;
            for (int col = x - 1; col <= x + 1; col++)
                for (int row = y - 1; row <= y + 1; row++)
                {
                    TileSnapshot tile = layer.Cell(col,row);
                    if (tile.HasTile && layer._settings.StructureRules.IsFrameImportant(tile.TileType) && tile.LiquidAmount > 0 &&
                        !tile.CheckingLiquid && !UnderworldTerrain.BlocksQuickWater(tile) && layer.LiquidCount < ActiveLiquidLimit + BufferedLiquidLimit)
                    {
                        layer.Cell(col, row, true).CheckingLiquid = true;
                        ChunkCoord owner = layer._geometry.GetChunkCoord(col, row);
                        if (!layer.Water.TryGetValue(owner, out List<(int, int, int)>? queue)) layer.Water.Add(owner, queue = new());
                        queue.Add((col, row, layer.LiquidCount++));
                    }
                    if (tile is { HasTile: true, TileType: 19, HalfBlock: false, Slope: 0 }) FrameDungeonPlatform(col,row);
                    else if (tile is { HasTile: true, TileType: 135 } && !layer.Cell(col, row + 1).HasTile)
                    {
                        // 箭头替换支撑砖前有一次空格刷帧，母本Check1x1在这里拆除压力板。
                        ref TileSnapshot plate = ref layer.Cell(col, row, true);
                        plate.HasTile = plate.HalfBlock = plate.Inactive = plate.InvisibleBlock = plate.FullbrightBlock = false;
                        plate.TileType = plate.TileColor = plate.TileFrameNumber = 0;
                        plate.FrameX = plate.FrameY = -1;
                        FrameDungeonSquare(col, row);
                    }
                    else if (tile is { HasTile: true, TileType: 136 })
                    {
                        TileSnapshot below = layer.Cell(col, row + 1), left = layer.Cell(col - 1, row), right = layer.Cell(col + 1, row);
                        bool Supports(TileSnapshot support) => support.HasTile && !support.Inactive && !support.HalfBlock && support.TileType != layer._crackedType &&
                            SolidGenerationMaterial(support.TileType) && layer._settings.StructureRules.AllowsAttachment(support.TileType);
                        bool SideSupport(int at, TileSnapshot side) => side.HasTile && !side.Inactive && (TileID.Sets.IsBeam[side.TileType] ||
                            TileID.Sets.IsATreeTrunk[side.TileType] && layer.Cell(at, row - 1) is { HasTile: true, Inactive: false } above && TileID.Sets.IsATreeTrunk[above.TileType] &&
                            layer.Cell(at, row + 1) is { HasTile: true, Inactive: false } under && TileID.Sets.IsATreeTrunk[under.TileType]);
                        short frame = 54;
                        if (Supports(below) && below.Slope is 0 or 3 or 4) frame = 0;
                        else if (Supports(left) && left.Slope is 0 or 2 or 4 || SideSupport(col - 1, left)) frame = 18;
                        else if (Supports(right) && right.Slope is 0 or 1 or 3 || SideSupport(col + 1, right)) frame = 36;
                        if (tile.FrameX != frame) layer.Cell(col, row, true).FrameX = frame;
                    }
                    else UnderworldPass.FrameHellNeighbor(layer, col, row, 0, col == x && row == y, underworld: true);
                }
            layer.FramingStructureObjects = previousMode;
        }

        private bool CanAttachDungeonSwitch(int x, int y)
        {
            bool supported = layer.SolidCell(x, y + 1);
            for (int col = x - 1; !supported && col <= x + 1; col += 2)
            {
                ref readonly TileSnapshot side = ref layer.Cell(col, y);
                if (!side.HasTile || side.Inactive || side.HalfBlock || side.Slope != 0 || TileID.Sets.NotReallySolid[side.TileType]) continue;
                supported = layer.SolidCell(col, y) || TileID.Sets.IsBeam[side.TileType] ||
                    side.TileType == TileID.Trees && layer.Cell(col, y - 1).TileType == TileID.Trees && layer.Cell(col, y + 1).TileType == TileID.Trees;
            }
            return supported;
        }

        private void PlaceDungeonDecor(int x, int y, int type, int style = 0, int direction = -1)
        {
            bool direct = type is 34 or 42 or 79 or 90;
            bool hanging = type is 34 or 42 or 91;
            bool picture = type is 240 or 241 or 242;
            ref TileSnapshot anchor = ref layer.Cell(x, y);
            if (!direct && TileID.Sets.ResetsHalfBrickPlacementAttempt[type] && (!anchor.HasTile || !layer._settings.StructureRules.IsFrameImportant(anchor.TileType)))
            {
                layer.Cell(x,y,true);
                anchor.HalfBlock = false;
                anchor.FrameX = anchor.FrameY = 0;
            }
            (int left, int top, int width, int height, int frameX, int frameY) = type switch
            {
                13 or 49 or 50 or 136 or 137 => (x,y,1,1,0,0), 135 => (x,y,1,1,0,18*style),
                14 or 87 or 88 or 89 => (x-1,y-1,3,2,54*style,0), 15 => (x,y-1,1,2,0,40*style),
                18 or 103 => (x,y,2,1,36*style,0), 33 => (x,y,1,1,0,22*style),
                34 => (x-1,y,3,3,0,54*style), 42 => (x,y,1,2,0,36*style),
                79 or 90 => (x-1,y-1,4,2,direction == 1 ? 72 : 0,36*style), 91 => (x,y,1,3,18*style,0),
                93 => (x,y-2,1,3,0,54*style), 100 => (x-1,y-1,2,2,0,36*style),
                101 => (x-1,y-3,3,4,54*style,0), 104 => (x,y-4,2,5,36*style,0), 105 => (x,y-2,2,3,36*style,0),
                240 => (x-1,y-1,3,3,54*(style%36),54*(style/36)), 241 => (x-1,y-1,4,3,0,54*style),
                242 => (x-2,y-2,6,4,108*(style/27),72*(style%27)), 354 or 355 => (x-1,y-2,3,3,54*style,0),
                _ => throw new ArgumentOutOfRangeException(nameof(type))
            };
            bool valid = true;
            for (int col = left; col < left + width; col++)
            {
                for (int row = top; row < top + height; row++)
                {
                    TileSnapshot tile = layer.Cell(col,row);
                    valid &= (!tile.HasTile || (type == 42 && row == top) || type == 137)
                        && (!picture || tile.WallType != 0) && (type != 93 || tile.LiquidAmount == 0);
                }
                if (picture || hanging || type is 136 or 137) continue;
                ref readonly TileSnapshot floor = ref layer.Cell(col, y + 1);
                IRegionalStructureAdapter rules = layer._settings.StructureRules;
                if (type is 13 or 33 or 49 or 50 or 103)
                {
                    // Place2x1的书本只要求active，单格桌饰要求nactive。
                    valid &= floor.HasTile && (type == 103 || !floor.Inactive) && rules.IsTable(floor.TileType);
                    continue;
                }
                // SolidTile2(x,y)允许平台上斜面；Place2x2使用Tile重载，另接受桌面。
                bool platform = rules.IsPlatform(floor.TileType);
                bool solid = !floor.HalfBlock && (floor.Slope == 0 || type != 100 && platform && floor.Slope is 1 or 2) &&
                    (platform || floor.TileType != layer._crackedType && SolidGenerationMaterial(floor.TileType));
                valid &= floor.HasTile && !floor.Inactive && (solid || type == 100 && rules.IsTable(floor.TileType));
            }
            if (hanging) valid &= layer.Cell(x,y-1) is { HasTile: true, Inactive: false } ceiling && ceiling.TileType != layer._crackedType && SolidGenerationMaterial(ceiling.TileType);
            if (type == 136 && anchor.WallType == 0) valid &= CanAttachDungeonSwitch(x, y);
            if (valid && type == 88) valid = UnderworldPass.ReserveHellDresser(layer, left,top);
            if (valid)
            {
                if (type == 50) frameX = 18 * layer._random.Next(5);
                for (int col = left; col < left + width; col++)
                    for (int row = top; row < top + height; row++)
                    {
                        ref TileSnapshot tile = ref layer.Cell(col,row,true);
                        tile.HasTile = true;
                        tile.TileType = (ushort)type;
                        tile.FrameX = (short)(frameX + 18*(col-left));
                        tile.FrameY = (short)(frameY + 18*(row-top));
                    }
            }
            if (!direct && !picture && type is not (100 or 137) && (type != 136 || valid)) FrameDungeonSquare(x,y);
            if (!direct && anchor.HasTile) FrameDungeonSquare(x,y);
        }
    }
}
