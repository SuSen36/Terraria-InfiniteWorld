namespace TerrariaInfiniteWorld.Core.World;

/// <summary>
/// 生成密度系统。将原版的面积比例计数转换为无限世界的每列概率。
///
/// 原版模式：count = f(maxTilesX * maxTilesY)，基于固定世界面积
/// 无限世界：density_per_column = count / vanilla_maxTilesX，按列概率采样
///
/// 参考原版大世界 (maxTilesX=8400, maxTilesY=1200) 的计数换算。
/// 各 Pass 直接调用 ShouldPlace 判断当前列是否触发放置，
/// 或调用 PerColumn 获取每列期望密度用于连续操作。
/// </summary>
public static class GenDensity
{
	// --- 原版大世界尺寸基准 ---
	// 原版世界大小：Small=4200/1200, Medium=6400/1200, Large=8400/1200
	// 以大世界为换算基准
	public const int VanillaLargeMaxTilesX = 8400;
	public const int VanillaLargeMaxTilesY = 1200;

	/// <summary>
	/// 用 hash 替代原版的"循环 N 次"模式。
	/// </summary>
	/// <param name="hash">确定性 hash 值（0 到 int.MaxValue）</param>
	/// <param name="vanillaCount">原版大世界中的总放置次数</param>
	public static bool ShouldPlace(int hash, double vanillaCount)
	{
		double density = vanillaCount / VanillaLargeMaxTilesX;
		double threshold = density * int.MaxValue;
		return hash < threshold;
	}

	/// <summary>用于原版中以 maxTilesX * maxTilesY 面积计算的模式。</summary>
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

	// --- 原版各类生成物的大世界计数 ---
	// 数据来源：原版 WorldGen.cs 中的计数逻辑
	// 注：部分计数是范围值，取中间值；部分依赖世界 evil 类型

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

	/// <summary>宝石总数</summary>
	public static class Gem
	{
		public const double Amethyst = 180;
		public const double Topaz = 140;
		public const double Sapphire = 100;
		public const double Emerald = 80;
		public const double Ruby = 60;
		public const double Diamond = 40;
	}

	/// <summary>生命水晶总数</summary>
	public const double LifeCrystals = 280;

	/// <summary>雕像总数</summary>
	public const double Statues = 50;

	/// <summary>浮空岛总数</summary>
	public const double FloatingIslands = 8;

	/// <summary>金字塔总数</summary>
	public const double Pyramids = 3;

	/// <summary>陷阱总数</summary>
	public const double Traps = 120;

	/// <summary>宝箱（地下）总数</summary>
	public const double BuriedChests = 180;

	/// <summary>宝箱（水面）总数</summary>
	public const double WaterChests = 25;

	/// <summary>蜘蛛洞总数</summary>
	public const double SpiderCaves = 8;

	/// <summary>宝石洞总数</summary>
	public const double GemCaves = 5;
}