using System;
using System.IO;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.Systems;

namespace TerrariaInfiniteWorld;

/// <summary>
/// Terraria 无限世界模组入口。转发网络包至通信工具类。
/// </summary>
public sealed class TerrariaInfiniteWorld : Mod
{
	public override object Call(params object[] args)
	{
		throw new NotImplementedException("The feature API has been removed. Use the deterministic generation system instead.");
	}

	public override void HandlePacket(BinaryReader reader, int whoAmI)
	{
		InfiniteWorldNet.HandlePacket(reader, whoAmI);
	}
}
