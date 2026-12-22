using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Localization;
using Terraria.ModLoader;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// 修正罗盘 InfoDisplay，使其显示基于全局坐标的东/西距离而非局部坐标。
/// </summary>
public sealed class InfiniteWorldInfoDisplay : GlobalInfoDisplay
{
	public override void ModifyDisplayParameters(InfoDisplay currentDisplay, ref string displayValue, ref string displayName, ref Color displayColor, ref Color displayShadowColor)
	{
		if (currentDisplay != InfoDisplay.Compass)
		{
			return;
		}

		Player player = Main.player[Main.myPlayer];
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.TryCapturePlayerPosition(player, out double globalPixelX, out _))
		{
			return;
		}

		long distance = (long)((globalPixelX + player.width / 2f) * 2d / 16d - Main.maxTilesX);
		displayValue = distance > 0
			? Language.GetTextValue("GameUI.CompassEast", distance)
			: distance < 0
				? Language.GetTextValue("GameUI.CompassWest", -distance)
				: Language.GetTextValue("GameUI.CompassCenter");
	}
}
