using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Biomes;

/// <summary>
/// 1D 气候噪声生成器。
///
/// 提供三个独立的 1D value noise：
///   - Temperature：温度（0=冷，1=热）
///   - Humidity：湿度（0=干，1=湿）
///   - Continentalness：大陆性（0=海洋，1=内陆）
///
/// 每个噪声有多个八度，支持大尺度平滑变化。
/// 查询某点的 biome 通过在参数空间中找最近的 biome 参数点。
/// </summary>
public sealed class ClimateNoise
{
	private readonly ValueNoise1D _temperature;
	private readonly ValueNoise1D _humidity;
	private readonly ValueNoise1D _continentalness;

	private const int TemperatureOctaves = 3;
	private const int HumidityOctaves = 3;
	private const int ContinentalnessOctaves = 4;

	public ClimateNoise(int seed)
	{
		_temperature = new ValueNoise1D(seed + 100);
		_humidity = new ValueNoise1D(seed + 200);
		_continentalness = new ValueNoise1D(seed + 300);
	}

	public double GetTemperature(long globalX)
	{
		return _temperature.SampleOctaves(globalX, 800, TemperatureOctaves);
	}

	public double GetHumidity(long globalX)
	{
		return _humidity.SampleOctaves(globalX, 600, HumidityOctaves);
	}

	public double GetContinentalness(long globalX)
	{
		return _continentalness.SampleOctaves(globalX, 1200, ContinentalnessOctaves);
	}

	public (double temp, double humid, double cont) GetAll(long globalX)
	{
		return (GetTemperature(globalX), GetHumidity(globalX), GetContinentalness(globalX));
	}

	/// <summary>
	/// 一维值噪声叠加分形布朗运动（FBM）。
	/// 基于确定性哈希的值噪声，不需要预计算表。
	/// </summary>
	private sealed class ValueNoise1D
	{
		private readonly CoordinateNoise _coordinateNoise;

		public ValueNoise1D(int seed)
		{
			_coordinateNoise = new CoordinateNoise(seed);
		}

		public double SampleOctaves(long x, int period, int octaves)
		{
			double value = 0d;
			double total = 0d;
			double weight = 1d;
			for (int i = 0; i < octaves; i++)
			{
				value += weight * _coordinateNoise.Sample(x, period >> i);
				total += weight;
				weight *= 0.5d;
			}
			return value / total;
		}
	}
}
