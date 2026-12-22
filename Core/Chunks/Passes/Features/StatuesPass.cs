using System;
using System.Drawing;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.NoiseTerrain;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

/// <summary>
/// 地下雕像。对应原版 "Statues" 生成段。
///
/// 原版参数：
///   num2 = maxTilesX / 4200.0
///   num3 = (int)(GenVars.statueList.Length * 2 * num2)；大世界 73*2*2 = 292 个
///   x    = genRand.Next(20, maxTilesX - 20)
///   y    = genRand.Next((int)(worldSurface*2 + rockLayer)/3, maxTilesY - 300)   
///   oceanDepths(x, y) 成立就换点；沿该列向下找第一个实心块 k，
///   把 k 上一行作为锚点 PlaceTile(x, k-1, type, forced:true, style)，失败重试至 10000 次。
///   样式按 statueList 顺序轮转（num 越界归零）。
///   <c>SetupStatueList</c> 给出 73 项：105/0..43（34 号换成 349/0，43 号换成 105/50），
///   再追加 63..66,68..73,75,51..62,77,78,67,74,37,2。
///
/// 无限世界按建图候选总数折算密度，每个地下候选独立抽样一次。
/// </summary>
public sealed class StatuesPass : ChunkGenPass
{
    private readonly int _regionalVersion;

    public StatuesPass() : this(0)
    {
    }

    internal StatuesPass(int regionalVersion)
        : base("Statues", 0.9f,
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
        UndergroundDecoration.Apply(ctx, new UndergroundDecoration.Work(InputVersion, static settings =>
        {
            double density = settings.Statues.Length * 2.0 / 4200.0 * settings.StarGameMultiplier;
            if (settings.NoTraps) density *= 15.0 / (settings.NotTheBees || settings.Anniversary ? 5 : 1);
            return [new(0, density, -3, settings.Height - 300)];
        }, Generate, static layer =>
        {
            layer.LateCaveFraming = true;
            layer._caveCrackedBrick = layer.Region.RequireLayer(ChunkGenerator.RegionalDungeonVersion).Dungeon!.CrackedType;
        }));
    }

    private static void Generate(PassLayer layer, UndergroundDecoration.Candidate? candidate)
    {
        ReadOnlySpan<RegionalStatue?> statues = layer._settings.Statues.Span;
        if (candidate is { } site && !statues.IsEmpty && statues[site.Random.Next(statues.Length)] is RegionalStatue statue)
        {
            int x = site.X, y = site.Y;
            int end = Math.Min(layer._settings.Height, y + UndergroundDecoration.SearchDepth);
            if (layer._settings.Remix) site.Random.Next(layer._region._worldSurface, layer._settings.Height - 400);
            bool inland = !layer.OceanDepths(x, y);
            while (inland && y < end && !layer.Cell(x, y).HasTile) y++;
            if (inland && y < end)
            {
                y--;
                if (layer.Cell(x, y).LiquidType != LiquidID.Shimmer) layer.PlaceRegionalStatue(new Point(x, y), statue);
                if (layer.Cell(x, y).HasTile && layer.Cell(x, y).TileType == statue.Type && statue.Trapped) layer.PlaceStatuePlate(x, y);
            }
        }
    }
}
