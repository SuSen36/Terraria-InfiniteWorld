using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class JungleTileRules
{
    // SolidTile2 还接受顶部实心的平台、金属锭和种植箱。
    internal static bool IsJunglePassSolid(ushort type) =>
        IsJunglePassBlock(type) || type is 19 or 239 or 380 or 427 or (>= 435 and <= 439);

    // 巨树阶段已将 192 从原版初建实心表中移除。
    internal static bool IsJunglePassBlock(ushort type) => type != 192 && SolidGenerationMaterial(type);

    internal static bool SolidJungleCell(this PassLayer inputLayer, int x, int y)
    {
        TileSnapshot tile = inputLayer.Cell(x, y);
        return tile.HasTile && !tile.Inactive && !tile.HalfBlock && tile.Slope == 0 && IsJunglePassBlock(tile.TileType);
    }

    // 原版 frameImportant 包含平台和回声家具在初始化循环中登记的类型。
    internal static bool IsJungleFrameImportant(ushort type) => type is
        (>= 3 and <= 5) or (>= 10 and <= 21) or 24 or (>= 26 and <= 29) or 31 or (>= 33 and <= 36) or 42 or 49 or
        50 or 55 or 61 or (>= 71 and <= 74) or (>= 77 and <= 79) or (>= 81 and <= 106) or 110 or 113 or 114 or 125 or
        126 or 128 or 129 or (>= 132 and <= 139) or (>= 141 and <= 144) or 149 or 165 or (>= 171 and <= 174) or
        178 or (>= 184 and <= 187) or 201 or 207 or 209 or 210 or 212 or (>= 215 and <= 220) or 227 or 228 or 231 or
        233 or (>= 235 and <= 247) or 254 or (>= 269 and <= 271) or (>= 275 and <= 283) or (>= 285 and <= 310) or
        314 or (>= 316 and <= 320) or 323 or 324 or 334 or 335 or (>= 337 and <= 339) or 349 or
        (>= 354 and <= 356) or (>= 358 and <= 364) or (>= 372 and <= 378) or 380 or (>= 386 and <= 395) or 405 or
        406 or (>= 410 and <= 414) or 419 or 420 or (>= 423 and <= 425) or (>= 427 and <= 429) or
        (>= 435 and <= 445) or (>= 452 and <= 457) or (>= 461 and <= 471) or 475 or 476 or 480 or
        (>= 484 and <= 491) or 493 or 494 or 497 or 499 or 505 or 506 or (>= 509 and <= 511) or
        (>= 518 and <= 527) or (>= 529 and <= 533) or 538 or (>= 542 and <= 545) or (>= 547 and <= 556) or
        (>= 558 and <= 560) or 564 or 565 or (>= 567 and <= 573) or (>= 579 and <= 617) or (>= 619 and <= 624) or
        (>= 629 and <= 632) or 634 or 637 or 639 or 640 or (>= 642 and <= 654) or (>= 656 and <= 658) or 660 or
        (>= 663 and <= 665);
}
