using Terraria.ModLoader.IO;

namespace TerrariaInfiniteWorld.Core.Persistence;

/// <summary>图格实体、模组图格和容器共用的定位记录。所属集合决定标签的含义。</summary>
public readonly record struct StoredTileData(long GlobalX, int Y, TagCompound Tag);