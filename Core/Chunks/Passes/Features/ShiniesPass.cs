using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 按来源列生成矿脉，相邻块共用跨界的随机游走。
/// </summary>
public sealed class ShiniesPass : MaterialPass
{
    public ShiniesPass()
        : base("Shinies", 1.4f)
    {
    }

    internal override void Apply(MaterialInput input)
    {
        int surface = input.Region.WorldLayers.Surface;
        foreach (OreWrite write in input.Region.Ores.Value[input.Owner])
        {
            ref TileSnapshot tile = ref input[write.X, write.Y];
            if (!CanReplace(tile.TileType, (write.Material, input.Top + write.Y < surface))) continue;
            tile.TileType = write.Material;
            input.Changed(write.X, write.Y);
        }
    }

    // 后续跨块读取借用已推进到矿脉入口的列优先图格，不创建邻块或重跑轨迹。
    private static void ApplyOwner(IRegionalPassContext input, ChunkCoord owner)
    {
        OrePlan plan = input.Region.Ores.Value;
        int surface = input.Region.WorldLayers.Surface;
        int left = checked((int)input.Geometry.GetChunkStartX(owner));
        int top = input.Geometry.GetChunkStartY(owner);
        foreach (OreWrite write in plan[owner])
        {
            int x = left + write.X, y = top + write.Y;
            if (CanReplace(input.Cell(x, y).TileType, (write.Material, y < surface)))
                input.Cell(x, y, true).TileType = write.Material;
        }
    }

    internal readonly record struct OreWrite(byte X, byte Y, ushort Material);

    // 母本也会改未激活格的底层类型，沙岩仅允许矿物替换。
    internal static bool CanReplace(ushort original, (ushort Material, bool AboveSurface) target)
    {
        bool allowed = original != target.Material;
        if (original is TileID.Sandstone or TileID.HardenedSand)
            allowed &= TileID.Sets.Ore[target.Material];
        else
            allowed &= TileID.Sets.CanBeClearedDuringGeneration[original]
                && original is not (TileID.GoldBrick or TileID.SnowBlock or TileID.Cloud or TileID.MushroomBlock or TileID.RainCloud or TileID.SnowCloud)
                && (original != TileID.Sand || !target.AboveSurface);
        return allowed;
    }

    internal sealed class OrePlan : TrajectoryColumns<Dictionary<ChunkCoord, List<OreWrite>>>
    {
        // 最长7步，醉酒世界最多12步，每步横移不超过6格，笔刷半径不超过9格。
        private const int SourceSalt = 0x4F5245;
        protected override (int Radius, int Id, int Salt) Domain => (1, ChunkGenerator.RegionalShiniesVersion, SourceSalt);
        private readonly List<OreWrite>?[] _writes;
        private readonly int _rows;
        private readonly bool _allOres;
        private readonly ushort _copper, _iron, _silver, _gold;
        internal HashSet<ChunkCoord>? Owners { get; }
        internal ReadOnlySpan<OreWrite> this[ChunkCoord owner]
        {
            get
            {
                int column = checked((int)owner.X);
                PrepareColumn(column);
                return CollectionsMarshal.AsSpan(_writes[column * _rows + owner.Y]);
            }
        }

        internal OrePlan(RegionalTerrain region) : base(region)
        {
            TerrainRegionSettings settings = region.Settings;
            _rows = (settings.Height + ChunkGeometry.DefaultHeight - 1) / ChunkGeometry.DefaultHeight;
            _writes = new List<OreWrite>?[settings.Width / SourceWidth * _rows];
            // 只采用醉酒世界的逐矿脉选种和双邪恶矿带，不改变 TileRunner 的形状与随机游走。
            // 母本的普通世界在 Reset 选定各档矿种，只有醉酒世界逐矿脉抽取。
            bool allOres = settings.Drunk || settings.AllOreVariants;
            ushort copper = settings.Copper, iron = settings.Iron, silver = settings.Silver, gold = settings.Gold;
            if (!allOres)
            {
                // 旧存档保留原有 Reset 重放，避免改变未生成区域。
                Random reset = new(settings.Seed);
                reset.Next(2); // crimsonLeft
                reset.Next(10, 200); // RandomizeWeather
                int wind;
                do { wind = reset.Next(-400, 401); } while (wind == 0);
                for (int remaining = 5; remaining > 0; remaining--) reset.Next(remaining);
                reset.Next(172800, 259200); // slimeRainTime
                reset.Next(8640, 86400); // cloudBGActive
                bool allTiers = !settings.DontStarve;
                copper = reset.Next(2) == 0 ? TileID.Tin : TileID.Copper;
                iron = allTiers && reset.Next(2) == 0 ? TileID.Lead : TileID.Iron;
                silver = reset.Next(2) == 0 ? TileID.Tungsten : TileID.Silver;
                gold = allTiers && reset.Next(2) == 0 ? TileID.Platinum : TileID.Gold;
            }
            (_allOres, _copper, _iron, _silver, _gold) = (allOres, copper, iron, silver, gold);
        }

        protected override void Merge(int owner, Dictionary<ChunkCoord, List<OreWrite>> writes)
        {
            for (int row = 0; row < _rows; row++)
            {
                if (!writes.Remove(new ChunkCoord(owner, row), out List<OreWrite>? hits)) continue;
                ref List<OreWrite>? target = ref _writes[owner * _rows + row];
                if (target == null) target = hits;
                else target.AddRange(hits);
            }
        }

        protected override Dictionary<ChunkCoord, List<OreWrite>> GenerateSource(Source source)
        {
            TerrainRegionSettings settings = Region.Settings;
            ChunkGeometry geometry = new();
            RegionalTileRunner.TrajectoryRandom random = new(source.Seed);
            (int surfaceLow, int surfaceHigh, int rockLow, int rockHigh) = (source.SurfaceLow, source.SurfaceHigh, source.RockLow, source.RockHigh);
            (bool allOres, ushort copper, ushort iron, ushort silver, ushort gold) = (_allOres, _copper, _iron, _silver, _gold);
            int surface = Region.WorldLayers.Surface, rock = Region.WorldLayers.Rock, bottom = settings.Height;
            bool remix = settings.Remix;
            double area = (double)source.Width * bottom;
            ushort material = 0;
            Dictionary<ChunkCoord, List<OreWrite>> plan = new();
            List<OreWrite>? current = null;
            int left = 0, topRow = 0;
            // 同一格在两次同矿命中间未被其它矿覆盖时，第二次替换必定无效。
            // 只记最近 32×32 个槽。坐标冲突覆盖旧记录，不影响后续写入顺序。
            const int side = 32;
            (int X, int Y, ushort Material)[] recent = new (int, int, ushort)[side * side];
            RegionalTileRunner runner = new(settings, random, (x, y, _) =>
            {
                x += source.Offset;
                ref (int X, int Y, ushort Material) last = ref recent[(x & (side - 1)) * side + (y & (side - 1))];
                if (last == (x, y, material)) return;
                last = (x, y, material);
                // 矿脉连续命中同一块时复用坐标和写入序列，换块才重新查表。
                if (current == null || (uint)(x - left) >= geometry.Width || (uint)(y - topRow) >= geometry.Height)
                {
                    ChunkCoord owner = geometry.GetChunkCoord(x, y);
                    left = checked((int)geometry.GetChunkStartX(owner));
                    topRow = geometry.GetChunkStartY(owner);
                    if (!plan.TryGetValue(owner, out current))
                    {
                        current = new List<OreWrite>();
                        plan.Add(owner, current);
                    }
                }
                current.Add(new OreWrite(checked((byte)(x - left)), checked((byte)(y - topRow)), material));
            }, continuousEdge: true);
            runner.OwnedColumns = OwnedColumns(source);

            // 每一带独立截断团数。酒醉的两条半密度邪恶矿带在世界邪恶矿带之前。
            (double Density, int Top, int Bottom, int StrengthMin, int StrengthMax, int StepsMin, int StepsMax,
                ushort ResetType, ushort Normal, ushort Alternate)[] bands =
            [
                (0.00006, surfaceLow, surfaceHigh, 3, 6, 2, 6, copper, TileID.Copper, TileID.Tin),
                (0.00008, surfaceHigh, rockHigh, 3, 7, 3, 7, copper, TileID.Copper, TileID.Tin),
                (0.0002, rockLow, bottom, 4, 9, 4, 8, copper, TileID.Copper, TileID.Tin),
                (0.00003, surfaceLow, surfaceHigh, 3, 7, 2, 5, iron, TileID.Iron, TileID.Lead),
                (0.00008, surfaceHigh, rockHigh, 3, 6, 3, 6, iron, TileID.Iron, TileID.Lead),
                (0.0002, rockLow, bottom, 4, 9, 4, 8, iron, TileID.Iron, TileID.Lead),
                (0.000026, remix ? rock - 100 : surfaceHigh, remix ? bottom - 250 : rockHigh, 3, 6, 3, 6, silver, TileID.Silver, TileID.Tungsten),
                (0.00015, remix ? surface : rockLow, remix ? rock : bottom, 4, 9, 4, 8, silver, TileID.Silver, TileID.Tungsten),
                (0.00017, 0, surfaceLow, 4, 9, 4, 8, silver, TileID.Silver, TileID.Tungsten),
                (0.00012, remix ? surface : rockLow, remix ? rock : bottom, 4, 8, 4, 8, gold, TileID.Gold, TileID.Platinum),
                (0.00012, 0, surfaceLow - 20, 4, 8, 4, 8, gold, TileID.Gold, TileID.Platinum),
                (allOres ? 0.0000225 / 2.0 : 0.0, rock, bottom, 3, 6, 4, 8, TileID.Crimtane, 0, 0),
                (allOres ? 0.0000225 / 2.0 : 0.0, rock, bottom, 3, 6, 4, 8, TileID.Demonite, 0, 0),
                (remix ? 0.0000425 : 0.0000225, remix ? surface : rock, remix ? rock : bottom, 3, 6, 4, 8,
                    settings.Crimson ? TileID.Crimtane : TileID.Demonite, 0, 0)
            ];
            int band = 0;
            foreach ((double density, int top, int end, int strengthMin, int strengthMax, int stepsMin, int stepsMax,
                ushort resetType, ushort normal, ushort alternate) in bands)
            {
                int count = SourceDensity.Count(source.Seed, band, area * density);
                band++;
                for (int attempt = 0; attempt < count; attempt++)
                {
                    material = allOres && alternate != 0 ? (random.Next(2) == 0 ? normal : alternate) : resetType;
                    int x = random.Next(source.Width), y = random.Next(top, end);
                    int strength = random.Next(strengthMin, strengthMax), steps = random.Next(stepsMin, stepsMax);
                    runner.Run((x, y), (strength, steps, 0, 0));
                }
            }

            return plan;
        }
    }
}
