using System;
using System.Text.Json.Serialization;
using TerrariaInfiniteWorld.Core.Chunks;

namespace TerrariaInfiniteWorld.Core.World;

public sealed partial record TerrainRegionSettings
{
    [JsonIgnore]
    public IRegionalStructureAdapter? StructureAdapter { get; init; }
    internal ReadOnlyMemory<RegionalStatue?> Statues { get; init; }
    internal IRegionalStructureAdapter StructureRules => StructureAdapter ?? throw new InvalidOperationException("Regional structures require a structure adapter.");
}

internal readonly record struct RegionalStatue(ushort Type, int Style, bool Trapped = false);

public readonly record struct RegionalChestItem(int Type);

public interface IRegionalChestInventory
{
    RegionalChestItem this[int slot] { set; }
    ref int Stack(int slot);
    void RollPrefix(int slot);
    byte[][] CaptureItems();
}

public interface IRegionalStructureAdapter
{
    TerrainRegionSettings BindGenerationTiles(TerrainRegionSettings settings);
    bool MergesWithDirt(ushort type);
    bool IsBrick(ushort type);
    bool AllowsAttachment(ushort type);
    bool IsOre(ushort type);
    bool IsSolidTop(ushort type);
    bool IsPlatform(ushort type);
    bool IsTable(ushort type);
    bool IsBoulder(ushort type);
    bool DiesInLiquid(TileSnapshot tile);
    bool IsFrameImportant(ushort type);
    bool BlocksWaterDrawing(ushort type);
    bool IsDungeonWall(ushort wall);
    bool IsGemTreeWall(ushort wall);
    bool IsGemTreeGround(ushort type);
    bool SupportsTree(ushort type);
    bool IsSapling(ushort type);
    bool IgnoresSapling(ushort type);
    IRegionalChestInventory CreateChestInventory(Random random);
    void StoreChest(ChunkData chunk, (long X, int Y) anchor, ReadOnlySpan<byte[]> items);
}

public interface IFinalChestPrefixes
{
    byte[] ImproveWorldgenPrefixes(byte[] itemTag, Random random);
}
