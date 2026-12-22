using Terraria.ModLoader;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// 在无限世界中按屏幕中心对应的全局坐标修正原版背景样式选择。
/// </summary>
public sealed class InfiniteWorldBackgroundStyle : GlobalBackgroundStyle
{
	public override void ChooseSurfaceBackgroundStyle(ref int style)
	{
		InfiniteWorldSystem? system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (system != null && system.TryChooseSurfaceBackgroundStyle(style, out int correctedStyle))
		{
			style = correctedStyle;
		}
	}

	public override void ChooseUndergroundBackgroundStyle(ref int style)
	{
		InfiniteWorldSystem? system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (system != null && system.TryChooseUndergroundBackgroundStyle(style, out int correctedStyle))
		{
			style = correctedStyle;
		}
	}
}
