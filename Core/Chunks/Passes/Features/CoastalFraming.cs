using System;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

internal static class CoastalFraming
{
    private const int SaltKillCoastal = 0x434B494C;

    internal static Random DecorationRandom(this PassLayer inputLayer, (int X, int Y, int Salt) site)
    {
        Random random = inputLayer.Random;
        {
            ChunkGeometry geometry = inputLayer.Geometry;
            long chunkX = checked(inputLayer._firstChunk + ChunkGeometry.FloorDiv(site.X, geometry.Width));
            int localX = ChunkGeometry.FloorMod(site.X, geometry.Width);
            long tileIndex = checked((long)localX * inputLayer.Region.Settings.Height + site.Y);
            ChunkRandomState source = new(inputLayer.Region.Settings.Seed, chunkX);
            int seed = source.HashRange(tileIndex, site.Salt, 0, int.MaxValue);
            random = new Random(seed);
        }
        return random;
    }

    internal static void PrepareCoastalFraming(this PassLayer inputLayer)
    {
        PassLayer piles = inputLayer._region.RequireLayer(ChunkGenerator.RegionalPilesVersion);
        inputLayer._lateInput = piles._lateInput;
        inputLayer._lateSolid = (bool[])piles._lateSolid.Clone();
        for (int prior = ChunkGenerator.RegionalPilesVersion + 1; prior < inputLayer._version; prior++)
            foreach ((ushort type, bool solid) in inputLayer._region.SolidityChanges(prior)) inputLayer._lateSolid[type] = solid;
        inputLayer._smoothFrameTables = SmoothFraming.CreateSmoothFrameMaterials(inputLayer._settings);
        Array.Copy(inputLayer._lateSolid, inputLayer._smoothFrameTables.Solid, inputLayer._smoothFrameTables.Solid.Length);
        inputLayer._coastalFrameEnabled = true;
    }

    internal static bool CoastalSolid(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot tile = inputLayer.Cell(x, y);
        return tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 && inputLayer.LateSolid(tile.TileType) && !inputLayer._settings.StructureRules.IsSolidTop(tile.TileType);
    }

    internal static bool FrameCoastalObject(this PassLayer inputLayer, int x, int y)
    {
        return inputLayer._coastalFrameEnabled && CactusPalmCoralPass.FrameCoastalObject(inputLayer, (x, y));
    }

    internal static bool CoastalSupport(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot ground = inputLayer.Cell(x, y);
        int frame = ground.FrameX / 18;
        bool platform = inputLayer._settings.StructureRules.IsPlatform(ground.TileType) && frame is >= 0 and <= 7 or >= 12 and <= 16 or >= 25 and <= 26;
        return ground.HasTile && !ground.Inactive && !ground.HalfBlock && (ground.Slope is not (1 or 2) || platform) && (inputLayer.LateSolid(ground.TileType) || inputLayer._settings.StructureRules.IsSolidTop(ground.TileType));
    }

    internal static void KillCoastalDecoration(this PassLayer inputLayer, int x, int y)
    {
        Random random = inputLayer.DecorationRandom((x, y, SaltKillCoastal));
        TileSnapshot before = inputLayer.Cell(x, y), below = inputLayer.Cell(x, y + 1);
        bool lockedDoor = below.HasTile && below.TileType == 10 && below.FrameY is >= 594 and <= 646 && below.FrameX < 54;
        if (before.HasTile && !lockedDoor)
        {
            if (before.TileType is 24 or 27) for (int dust = 0; dust < 10; dust++) random.Next(2);
            ref TileSnapshot tile = ref inputLayer.Cell(x, y, true);
            tile.HasTile = tile.HalfBlock = false;
            tile.FrameX = tile.FrameY = -1;
            tile.TileColor = tile.TileFrameNumber = 0;
            tile.InvisibleBlock = tile.FullbrightBlock = false;
            if (inputLayer._settings.StructureRules.BlocksWaterDrawing(before.TileType)) inputLayer.SquareWallFrame(x, y);
            tile.TileType = 0;
            tile.Inactive = false;
            inputLayer.FrameDecorationSquare(x, y);
        }
    }
}
