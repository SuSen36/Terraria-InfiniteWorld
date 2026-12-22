using System;
using Terraria.ModLoader.IO;

namespace TerrariaInfiniteWorld.Core.Persistence;

/// <summary>
/// 箱子持久化 DTO。记录全局 X 坐标、Y 坐标、名称和物品数组。
/// </summary>
public sealed class StoredChest
{
	/// <summary>箱子在全局坐标系中的 X 坐标。</summary>
	public long GlobalX { get; set; }

	/// <summary>箱子在世界中的 Y 坐标。</summary>
	public int Y { get; set; }

	public string Name { get; set; } = string.Empty;

	/// <summary>下标对应原版槽位，中间空槽为 null，末尾空槽省略。</summary>
	public TagCompound?[] Items { get; set; } = Array.Empty<TagCompound?>();
}
