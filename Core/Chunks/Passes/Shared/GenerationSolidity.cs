using System.Collections.Generic;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class GenerationSolidity
{
    internal static IEnumerable<(ushort Type, bool Solid)> DecorationSolidityChanges(this PassLayer inputLayer)
    {
        for (int type = 0; type < inputLayer._lateSolid.Length; type++)
            if (inputLayer._lateSolid[type] != inputLayer._lateInput.Solid[type]) yield return (checked((ushort)type), inputLayer._lateSolid[type]);
    }

    internal static bool SolidCell(this PassLayer inputLayer, int x, int y)
    {
        ref TileSnapshot tile = ref inputLayer.Cell(x, y);
        // MakeDungeon 在选砖后才关闭本地裂砖的实心标志。
        bool crackedDungeonBrick = inputLayer._version == ChunkGenerator.RegionalDungeonVersion && inputLayer._crackedType != 0 && tile.TileType == inputLayer._crackedType;
        return !crackedDungeonBrick && tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 && SolidGenerationMaterial(tile.TileType);
    }

    // 只在初始窗口提交时发布原生表的出口值。区域计算不改运行中世界的全局材质表。
    internal static IEnumerable<(ushort Type, bool Solid)> SolidityChanges(this RegionalTerrain region, int version)
    {
        switch (version)
        {
            case ChunkGenerator.RegionalSpreadingGrassVersion when region.Settings.Remix:
                yield return (225, false);
                yield return (379, true);
                yield return (138, true);
                yield return (546, true);
                yield return (484, false);
                break;
            case ChunkGenerator.RegionalTrapsVersion:
            case ChunkGenerator.RegionalPilesVersion:
                if (region[version] is PassLayer field)
                    foreach ((ushort type, bool solid) in field.DecorationSolidityChanges()) yield return (type, solid);
                break;
            case ChunkGenerator.RegionalSpiderCavesVersion:
                yield return (162, true);
                break;
            case ChunkGenerator.RegionalTempleVersion:
                yield return (162, false);
                yield return (226, true);
                yield return (232, false);
                break;
            case ChunkGenerator.RegionalQuickCleanupVersion:
            case ChunkGenerator.RegionalPotsVersion:
                yield return (130, version == ChunkGenerator.RegionalPotsVersion);
                yield return (137, version == ChunkGenerator.RegionalPotsVersion);
                if (version == ChunkGenerator.RegionalPotsVersion && region.Settings.NoTraps) yield return (138, false);
                break;
            case ChunkGenerator.RegionalJungleChestsVersion:
                yield return (137, false);
                break;
            case ChunkGenerator.RegionalLarvaVersion:
                yield return (229, true);
                yield return (232, true);
                yield return (162, true);
                break;
            case ChunkGenerator.RegionalSettleLiquidsAgainVersion:
                if (region.Settings.Good) yield return (56, true);
                goto case ChunkGenerator.RegionalSettleLiquidsVersion;
            case ChunkGenerator.RegionalSettleLiquidsVersion:
                yield return (10, true);
                yield return (138, true);
                yield return (190, true);
                yield return (191, true);
                yield return (192, true);
                yield return (379, true);
                yield return (484, false);
                yield return (546, true);
                break;
            case ChunkGenerator.RegionalRemoveWaterFromSandVersion:
                yield return (192, true);
                break;
            case ChunkGenerator.RegionalSmoothWorldVersion:
                yield return (137, true);
                yield return (190, false);
                yield return (192, false);
                if (region[ChunkGenerator.RegionalDungeonVersion]?.Dungeon is { } dungeon) yield return (dungeon.CrackedType, false);
                break;
            case ChunkGenerator.RegionalWaterfallsVersion:
                yield return (191, true);
                break;
            case ChunkGenerator.RegionalIceVersion:
                yield return (226, false);
                yield return (162, false);
                break;
            case ChunkGenerator.RegionalLifeCrystalsVersion:
                if (region.Settings.Good) yield return (56, false);
                yield return (225, false);
                break;
        }
    }

    // 母本初建期的 tileSolid && !tileSolidTop；Reset 和浮岛阶段已关闭 659 和 484。
    internal static bool SolidGenerationMaterial(ushort type) => type < GenerationSolid.Length && GenerationSolid[type];

    private const int LastGenerationTile = 692;
    private static readonly bool[] GenerationSolid = new bool[LastGenerationTile + 1];

    static GenerationSolidity()
    {
        for (int type = 0; type < GenerationSolid.Length; type++)
            GenerationSolid[type] = type is
            (>= 0 and <= 2) or (>= 6 and <= 10) or 22 or 23 or 25 or 30 or (>= 37 and <= 41) or (>= 43 and <= 48) or
            53 or 54 or (>= 56 and <= 60) or (>= 63 and <= 68) or 70 or 75 or 76 or (>= 107 and <= 109) or
            111 or 112 or (>= 116 and <= 123) or 127 or 130 or 137 or 138 or 140 or (>= 145 and <= 148) or
            (>= 150 and <= 164) or (>= 166 and <= 170) or (>= 175 and <= 177) or (>= 179 and <= 183) or
            (>= 188 and <= 200) or (>= 202 and <= 204) or 206 or 208 or 211 or (>= 221 and <= 226) or
            229 or 230 or 232 or 234 or 235 or (>= 248 and <= 253) or (>= 255 and <= 268) or (>= 272 and <= 274) or
            284 or (>= 311 and <= 313) or 315 or 321 or 322 or (>= 325 and <= 329) or (>= 345 and <= 348) or
            350 or 357 or (>= 367 and <= 371) or 379 or 381 or (>= 383 and <= 385) or 387 or 388 or (>= 396 and <= 404) or
            (>= 407 and <= 409) or (>= 415 and <= 418) or 421 or 422 or 426 or (>= 430 and <= 434) or
            (>= 446 and <= 448) or (>= 458 and <= 460) or (>= 472 and <= 474) or (>= 476 and <= 479) or
            (>= 481 and <= 483) or 492 or 495 or 496 or 498 or (>= 500 and <= 503) or 507 or 508 or (>= 512 and <= 517) or
            (>= 534 and <= 537) or (>= 539 and <= 541) or 546 or 557 or 562 or 563 or 566 or 618 or (>= 625 and <= 628) or
            633 or 635 or 641 or 661 or 662 or 664 or (>= 666 and <= LastGenerationTile);
    }
}
