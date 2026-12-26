#nullable enable
using System;
using Terraria.ModLoader;

namespace TerrariaInfiniteWorld.Core.Compat;

internal readonly struct CompatVersion(string name, Version minimum, Version upperBound)
{
	// 只有主桥接报告版本不匹配，附属内容查询同一范围时不重复告警。
	internal Mod? Resolve(Mod? owner = null)
	{
		Mod? dependency = null;
		if (ModLoader.TryGetMod(name, out Mod other))
		{
			if (other.Version >= minimum && other.Version < upperBound)
				dependency = other;
			else
				owner?.Logger.Warn($"{name} compatibility disabled: expected >= {minimum} and < {upperBound}, found {other.Version}.");
		}
		return dependency;
	}
}
