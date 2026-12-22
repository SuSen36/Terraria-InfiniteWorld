using System;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class HerbsPass : ChunkGenPass
{
    private const int MaxHerbsNearby = 5;
    private const int ReferenceRadius = 15;
    private const double AttemptsPerColumn = 1.7;
    private const int CandidateSalt = 0x4842;

    public HerbsPass()
        : base("Herbs", 0.6f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.SourceEventSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalHerbsVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            TerrainRegionSettings settings = input.Region.Settings;
            int bottom = settings.Height - 20;
            double density = AttemptsPerColumn * (settings.Remix ? 5 : 1);
            // 寻地可跨多页，但只有来源列能写入，压力只借两侧各15格的前态。
            input.BindColumns((0, 0, bottom), column =>
            {
                foreach (PlantPlacement.Trial trial in input.Trials((CandidateSalt, density, 0), column))
                {
                    Random random = trial.RandomForShape();
                    int x = trial.X;
                    int y;
                    if (settings.Remix) y = random.Next(20, bottom);
                    else if (random.Next(40) == 0) y = random.Next((((int)input.Region.Rock[x]) + settings.Height) / 2, bottom);
                    else if (random.Next(10) != 0) y = random.Next((int)input.Region.Surface[x], bottom);
                    else y = random.Next(20, bottom);
                    y = input.SkipOpenSky(x, y);
                    while (y < bottom)
                    {
                        ReadOnlySpan<TileSnapshot> segment = input.ReadStoneColumn(x, y, bottom - y);
                        int step = 0;
                        while (step < segment.Length && !segment[step].HasTile) step++;
                        y += step;
                        if (step < segment.Length) break;
                    }
                    ref readonly TileSnapshot ground = ref input.Cell(x, y);
                    ref readonly TileSnapshot air = ref input.Cell(x, y - 1);
                    if (!ground.HasTile || ground.Inactive || ground.HalfBlock || ground.Slope != 0 || air.HasTile || air.LiquidAmount > 0) continue;
                    int style = ground.TileType switch
                    {
                        2 or 109 => 0, 60 => 1, 0 or 59 => 2, 23 or 661 or 25 or 203 or 199 or 662 => 3,
                        53 or 116 when input.Region.Profile.ClimateAt(input.PlantGlobalX(x)).Type is not (BiomeType.Ocean or BiomeType.Beach) => 4,
                        57 or 633 => 5, 147 or 163 or 164 or 161 or 200 => 6, _ => -1
                    };
                    if (style < 0) continue;
                    double pressure = input.PlantPressure((x, y, ReferenceRadius), anyStyle: false);
                    if (trial.State.HashFloat(0, 7) * (MaxHerbsNearby + pressure) >= MaxHerbsNearby) continue;
                    ref TileSnapshot herb = ref input.Cell(x, y - 1, true);
                    herb.TileType = 82;
                    herb.HasTile = true;
                    herb.FrameX = (short)(18 * style);
                    herb.FrameY = 0;
                    if (input.Region._latePassIndex?.PlantRows is { } plants)
                        (plants[x] ??= new ulong[(settings.Height + 63) >> 6])[(y - 1) >> 6] |= 1UL << ((y - 1) & 63);
                }
            });
        });
    }
}
