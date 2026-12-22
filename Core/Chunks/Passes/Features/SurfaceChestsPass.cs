using System;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 地表箱保留母本放置及物品登记；正式模式按全局来源密度取候选，限次寻地，不补齐视图配额。
/// </summary>
public sealed class SurfaceChestsPass : ChunkGenPass
{
    /// <summary>原版的列密度 0.005，换算成大世界总数 42。</summary>
    private const double VanillaDensityPerColumn = 0.005;

    /// <summary>worldSurfaceLow 相对 WorldSurfaceBase 的偏移（与 ShiniesPass 同口径）。</summary>
    private const int WorldSurfaceLowOffset = 20;

    private const int SaltColumn = 10401;
    private const int SaltLoot = 10402;
    private readonly int _regionalVersion;

    public SurfaceChestsPass() : this(0)
    {
    }

    internal SurfaceChestsPass(int regionalVersion)
        : base("Surface Chests", 12.8337f,
            category: PassCategory.ResourceAndObject,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            // 沙岩墙候选从中心横向找50格；放箱还检查邻箱、支撑和周边材质。
            layer.BindColumns((50 + RegionalTerrain.FrameDepthLimit + 2, 0, layer._settings.Height), band =>
            {
                foreach (PlantPlacement.Trial candidate in layer.Trials((SaltColumn, VanillaDensityPerColumn, 0), band))
                {
                    if (candidate.X < 60 || candidate.X >= layer._settings.Width - 60) continue;
                    Random random = candidate.RandomForShape();
                    layer.Random = new Random(candidate.State.HashRange(0, SaltLoot, 0, int.MaxValue));
                    int surface = (int)layer._region.Surface[candidate.X];
                    int top = Math.Max(5, surface - WorldSurfaceLowOffset);
                    int bottom = Math.Max(top + 1, surface);
                    // 同一候选的横向范围固定。放箱失败不改占用和墙，按奇偶行分别记住已排除的后缀。
                    int evenEmptyFrom = surface, oddEmptyFrom = surface;
                    for (int attempt = 0; attempt < JungleChestPlacement.CandidateAttempts; attempt++)
                    {
                        int x = candidate.X;
                        int y = random.Next(top, bottom);
                        if (layer._settings.Remix)
                        {
                            y = random.Next(layer._settings.Height - 400, layer._settings.Height - 150);
                        }
                        ref readonly TileSnapshot origin = ref layer.Cell(x, y);
                        if (!origin.HasTile)
                        {
                            if (origin.WallType is not (2 or 59 or 244) && !layer._settings.Remix) continue;
                        }
                        else
                        {
                            const int radius = 50;
                            int first = y - radius;
                            ref int emptyFrom = ref ((first & 1) == 0 ? ref evenEmptyFrom : ref oddEmptyFrom);
                            int end = Math.Min(y + radius + 1, emptyFrom);
                            if (first >= end) continue;
                            int choices = 1;
                            for (int j = candidate.X - radius; j <= candidate.X + radius; j += 2)
                            {
                                int row = first;
                                while (row < end)
                                {
                                    ReadOnlySpan<TileSnapshot> column = layer.ReadStoneColumn(j, row, end - row);
                                    for (int offset = 0; offset < column.Length; offset += 2)
                                    {
                                        ref readonly TileSnapshot tile = ref column[offset];
                                        if (tile.HasTile || tile.WallType != 244 || random.Next(choices) != 0) continue;
                                        choices++;
                                        x = j;
                                        y = row + offset;
                                    }
                                    // 跨页保持母本步长，不能从下一页首行重新取奇偶性。
                                    row += (column.Length + 1) & ~1;
                                }
                            }
                            if (choices == 1)
                            {
                                if (end == emptyFrom) emptyFrom = first;
                                continue;
                            }
                        }
                        if (layer.PlaceStructureChest(x, y, 0, -1, nearCheck: true, searchDepth: StructureChestPlacement.FeatureSearchDepth)) break;
                    }
                }
            });
        })?.ProjectStructures(ctx);
    }
}
