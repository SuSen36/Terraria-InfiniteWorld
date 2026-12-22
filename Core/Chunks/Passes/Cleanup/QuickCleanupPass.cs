using System;
using System.Collections.Generic;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;

/// <summary>
/// 原版 "Quick Cleanup"（AddGenPasses 第 72 项）。
///
/// 按全球200列带回读前序候选，带内保留母本列序和纵向跨块写入。
/// 蜜蜂材质先于清理，补土、补墙、液体与斜坡修正只提交给相交的目标块。
/// </summary>
public sealed class QuickCleanupPass : ChunkGenPass
{
    private const int FillSalt = 17201;
    private readonly int _regionalVersion;

    public QuickCleanupPass() : this(0)
    {
    }

    internal QuickCleanupPass(int regionalVersion)
        : base("Quick Cleanup", 1374.467f,
            category: PassCategory.CleanupAndFraming,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.ClippedFromSourceEvents,
            randomMode: regionalVersion > 0 ? PassRandomMode.CoordinateSeeded : PassRandomMode.DeterministicHashApproximation)
    {
        _regionalVersion = regionalVersion;
    }

    internal override int InputVersion => _regionalVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static layer =>
        {
            layer._lateSolid[130] = layer._lateSolid[137] = false;
            LateDecorationCandidates candidates = layer.Region._decorationCandidates!;
            ulong[][]? bees = layer._settings.NotTheBees ? layer.BeeEdits() : null;
            int width = layer.Geometry.Width;
            // 后继草化消费地表曝光和本层的排液余量。只请求仍未解析的来源，已提交的裁片不重复计数。
            layer.VisitSources = visit =>
            {
                int surface = layer.Region.WorldLayers.Surface;
                int last = layer._settings.Width / width;
                for (int column = 0; column <= last; column++)
                {
                    if (layer.HasProjection(column)) continue;
                    int x = Math.Min(column * width, layer._settings.Width - 1);
                    visit(x, surface);
                }
            };
            layer.BindColumns((3, 0, layer._settings.Height), band =>
            {
                int left = Math.Max(0, band.Left), right = Math.Min(layer._settings.Width, band.Left + width);
                if (bees != null) layer.ApplyBeeMaterials((left, right, bees));
                Clean(layer, candidates.CleanupBand((Math.Max(20, left), Math.Min(layer._settings.Width - 20, right))));
            });
        });
    }

    private static void Clean(PassLayer layer, IEnumerable<Point> candidates)
    {
        IReadOnlyList<bool> clearable = layer._lateInput.Clearable;
        foreach (Point point in candidates)
        {
            int i = point.X, j = point.Y;
            if (j < 20 || j >= layer._settings.Height - 20) continue;

            bool aboveSurface = (double)j < layer._region._worldSurface;
            // 邻块首次写入可能隔离前态，中心格写入时重新绑定引用。
            ref TileSnapshot center = ref layer.Cell(i, j);
            if (center.WallType is not (187 or 216) && center.Slope == 0 && !center.HalfBlock &&
                !(aboveSurface && center.HasTile && center.TileType == 53)) continue;
            if (aboveSurface && center.TileType == 53 && center.HasTile && layer.OceanDepths(i, j))
            {
                long globalPage = checked(layer._firstChunk + layer.Geometry.GetChunkCoord(i, 0).X);
                ChunkRandomState candidate = new(layer._settings.Seed, globalPage);
                int position = layer.Geometry.GetLocalX(i) * layer._settings.Height + j;
                if (center.Slope is 3 or 4)
                {
                    center = ref layer.Cell(i, j, true);
                    center.Slope = 0;
                }
                for (int k = j + 1; k < j + candidate.HashRange(position, FillSalt + k - j, 4, 7); k++)
                {
                    ref TileSnapshot probe = ref layer.Cell(i, k);
                    if (probe.HasTile && probe.TileType is 397 or 53) break;
                    probe = ref layer.Cell(i, k + 1);
                    if (probe.HasTile && probe.TileType is 397 or 53 or 495) break;
                    probe = ref layer.Cell(i, k + 2);
                    if (probe.HasTile && probe.TileType is 397 or 53 or 495) break;

                    ref TileSnapshot fill = ref layer.Cell(i, k, true);
                    fill.TileType = 0;
                    fill.HasTile = true;
                    fill.HalfBlock = false;
                    fill.Slope = 0;
                }
            }
            if (center.WallType is 187 or 216)
            {
                if (center.TileType is 59 or 123 or 224 or 368 or 367)
                {
                    center = ref layer.Cell(i, j, true);
                    center.TileType = 397;
                }
                if ((double)j <= layer._region._rockLayer)
                {
                    center = ref layer.Cell(i, j, true);
                    center.LiquidAmount = 0;
                }
                else if (center.LiquidAmount > 0)
                {
                    center = ref layer.Cell(i, j, true);
                    center.LiquidAmount = byte.MaxValue;
                    center.LiquidType = (ushort)LiquidID.Lava;
                }
            }
            if (aboveSurface && center.HasTile && center.TileType == 53 && layer.Cell(i, j + 1).WallType == 0 && !layer.LateSolidTile(i, j + 1))
            {
                ushort num = 0;
                int num2 = 3;
                for (int l = i - num2; l <= i + num2; l++)
                {
                    for (int m = j - num2; m <= j + num2; m++)
                    {
                        ushort wall = layer.Cell(l, m).WallType;
                        if (wall > 0)
                        {
                            num = wall;
                            break;
                        }
                    }
                }
                if (num > 0)
                {
                    layer.Cell(i, j + 1, true).WallType = num;
                    if (center.WallType == 0)
                    {
                        center = ref layer.Cell(i, j, true);
                        center.WallType = num;
                    }
                }
            }
            if (center.TileType != 19 && clearable[center.TileType])
            {
                if ((center.Slope is 1 or 2) || center.HalfBlock)
                {
                    if (center.TileType != 225 || !center.HalfBlock)
                    {
                        if (!layer.LateSolidTile(i, j + 1))
                        {
                            layer.Cell(i, j, true).HasTile = false;
                        }
                        if (layer.Cell(i + 1, j).TileType == 137 || layer.Cell(i - 1, j).TileType == 137)
                        {
                            layer.Cell(i, j, true).HasTile = false;
                        }
                    }
                }
                else if (center.Slope is 3 or 4)
                {
                    if (!layer.LateSolidTile(i, j - 1))
                    {
                        layer.Cell(i, j, true).HasTile = false;
                    }
                    if (layer.Cell(i + 1, j).TileType == 137 || layer.Cell(i - 1, j).TileType == 137)
                    {
                        layer.Cell(i, j, true).HasTile = false;
                    }
                }
            }

        }
    }
}
