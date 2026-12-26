namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 生成密度系统。将原版的面积比例计数转换为无限世界的每列概率。
///
/// 原版模式：count = f(maxTilesX * maxTilesY)，基于固定世界面积
/// 无限世界：density_per_column = count / vanilla_maxTilesX，按列概率采样
///
/// 按原版大世界宽度8400与密度换算高度常量1200做计数换算。
/// 各Pass直接调用ShouldPlace判断当前列是否触发放置，
/// 或调用PerColumn获取每列期望密度用于连续操作。
/// </summary>
public static class GenDensity
{
	// 原版世界尺寸：Small=4200/1200，Medium=6400/1800，Large=8400/2400
	// 换算宽度取大世界8400，换算高度沿用1200作为密度基准
	public const int VanillaLargeMaxTilesX = 8400;
	public const int VanillaLargeMaxTilesY = 1200;

	/// <summary>
	/// 用hash替代原版的"循环N次"模式。
	/// </summary>
	/// <param name="hash">确定性hash值（0到int.MaxValue）</param>
	/// <param name="vanillaCount">原版大世界中的总放置次数</param>
	public static bool ShouldPlace(int hash, double vanillaCount)
	{
		double density = vanillaCount / VanillaLargeMaxTilesX;
		double threshold = density * int.MaxValue;
		return hash < threshold;
	}

	/// <summary>用于原版中以maxTilesX * maxTilesY面积计算的模式。</summary>
	public static bool ShouldPlaceByArea(int hash, double vanillaCount, int maxTilesY)
	{
		double density = vanillaCount / (VanillaLargeMaxTilesX * (double)VanillaLargeMaxTilesY / maxTilesY);
		double threshold = density * int.MaxValue;
		return hash < threshold;
	}

	/// <summary>返回值表示此列期望放置的数量（可以是小数，表示概率）。</summary>
	public static double PerColumn(double vanillaCount)
	{
		return vanillaCount / VanillaLargeMaxTilesX;
	}

	public static double PerTile(double vanillaCount, int maxTilesY)
	{
		return vanillaCount / (VanillaLargeMaxTilesX * (double)VanillaLargeMaxTilesY);
	}

	// 数据来源：原版WorldGen.cs中的计数逻辑
	// 注：部分计数是范围值，取中间值；部分依赖世界evil类型

	/// <summary>矿脉总数（Shinies pass）</summary>
	public static class Ore
	{
		public const double Copper = 900;
		public const double Iron = 550;
		public const double Silver = 350;
		public const double Gold = 250;
		public const double Demonite = 120;
		public const double Meteorite = 50;
		public const double Cobalt = 200;
		public const double Mythril = 160;
		public const double Adamantite = 120;
		public const double Chlorophyte = 80;
		public const double Tin = 900;
		public const double Lead = 550;
		public const double Tungsten = 350;
		public const double Platinum = 250;
		public const double Crimtane = 120;
		public const double Palladium = 200;
		public const double Orichalcum = 160;
		public const double Titanium = 120;
	}

	public static class Gem
	{
		public const double Amethyst = 180;
		public const double Topaz = 140;
		public const double Sapphire = 100;
		public const double Emerald = 80;
		public const double Ruby = 60;
		public const double Diamond = 40;
	}

	public const double LifeCrystals = 280;

	public const double Statues = 50;

	public const double FloatingIslands = 8;

	public const double Pyramids = 3;

	public const double Traps = 120;

	public const double BuriedChests = 180;

	public const double WaterChests = 25;

	public const double SpiderCaves = 8;

	public const double GemCaves = 5;
}