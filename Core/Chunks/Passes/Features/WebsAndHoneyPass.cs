using System.Collections.Generic;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

public sealed class WebsAndHoneyPass : ChunkGenPass
{
    private const int Margin = 100;
    private const int HiveStalactiteSalt = 0x57424800;
    private const int WebSkipSalt = HiveStalactiteSalt + 1;
    private const int WebRadiusSalt = HiveStalactiteSalt + 2;
    private const int WebFrameSalt = HiveStalactiteSalt + 3;

    public WebsAndHoneyPass()
        : base("Webs And Honey", 0.6f,
            category: PassCategory.SurfaceDecoration,
            readScope: PassReadScope.TargetPlusLocalNeighbor,
            writeScope: PassWriteScope.TargetChunkOnly,
            randomMode: PassRandomMode.CoordinateSeeded)
    {
    }

    internal override int InputVersion => ChunkGenerator.RegionalWebsAndHoneyVersion;

    public override void Apply(ChunkGenContext ctx)
    {
        ApplyLayer(ctx, static input =>
        {
            {
                PassLayer hives = input.Region.RequireLayer(ChunkGenerator.RegionalHivesVersion);
                PassLayer spiders = input.Region.RequireLayer(ChunkGenerator.RegionalSpiderCavesVersion);
                input.HasCandidates = owner =>
                {
                    bool found = false;
                    for (long x = owner.X - 1; x <= owner.X + 1 && !found; x++)
                    for (int y = owner.Y - 1; y <= owner.Y + 1 && !found; y++)
                    {
                        ChunkCoord key = new(x, y);
                        found = hives.Changes.ContainsKey(key) || spiders.Changes.ContainsKey(key) ||
                            (ulong)x < (ulong)(input._settings.Width / input.Geometry.Width) && (uint)y < (uint)input._rows && (hives.NeedsInput(key) || spiders.NeedsInput(key));
                    }
                    return found;
                };
                input.BindSource(null, (_, owner) => Generate(input, owner));
            }
        });
    }

    private static void Generate(PassLayer input, ChunkCoord target)
    {
        TerrainRegionSettings settings = input.Region.Settings;
        int leftEdge = checked((int)input.Geometry.GetChunkStartX(target));
        int topEdge = input.Geometry.GetChunkStartY(target);
        const int reach = RegionalTerrain.FrameDepthLimit + 2;
        int top = settings.DontStarve ? 50 : input.Region.WorldLayers.Surface;
        int end = settings.Height - Margin;
        int height = input.Geometry.Height;
        List<int> candidates = new();
        Collect(input.Region.RequireLayer(ChunkGenerator.RegionalHivesVersion));
        Collect(input.Region.RequireLayer(ChunkGenerator.RegionalSpiderCavesVersion));
        // 两层可覆盖同一格。按母本列序去重，再从当前层复核墙，保留放置和刷帧的抽样顺序。
        candidates.Sort();
        int last = -1;
        foreach (int index in candidates)
        {
            if (index == last) continue;
            last = index;
            int x = index / settings.Height, y = index % settings.Height;
            ChunkRandomState source = new(settings.Seed, input.PlantGlobalX(x));
            ref readonly TileSnapshot tile = ref input.Cell(x, y);
            if (tile.WallType == WallID.HiveUnsafe)
            {
                if (tile.LiquidAmount > 0) input.Cell(x, y, true).LiquidType = (ushort)LiquidID.Honey;
                if ((source.HashRange(y, HiveStalactiteSalt, 0, 3)) == 0) input.PlaceTight(x, y);
            }
            if (tile.WallType != WallID.SpiderUnsafe) continue;
            ref TileSnapshot web = ref input.Cell(x, y, true);
            web.LiquidAmount = 0;
            web.LiquidType = (ushort)LiquidID.Water;
            if (web.HasTile || (source.HashRange(y, WebSkipSalt, 0, 10)) == 0) continue;
            int radius = source.HashRange(y, WebRadiusSalt, 2, 5);
            bool supported = false;
            for (int col = x - radius; col <= x + radius && !supported; col++)
            for (int row = y - radius; row <= y + radius; row++)
            {
                if (!input.DecorationSolid(col, row)) continue;
                supported = true;
                break;
            }
            if (!supported) continue;
            if (input.PreparePlantPlacement((x, y), TileID.Cobweb))
            {
                web.HasTile = true;
                web.TileType = TileID.Cobweb;
                // 正式中心帧由坐标决定；邻格仍交给共享刷帧，母本仍在中心顺序抽样。
                web.TileFrameNumber = (byte)source.HashRange(y, WebFrameSalt, 0, 3);
                input.FrameDecorationSquare(x, y, resetFrame: false);
            }
            input.FrameDecorationTile(x, y);
        }

        void Collect(PassLayer producer)
        {
            ChunkCoord center = target;
            {
                for (long x = center.X - 1; x <= center.X + 1; x++)
                for (int y = center.Y - 1; y <= center.Y + 1; y++)
                {
                    ChunkCoord key = new(x, y);
                    // 蜂巢和蜘蛛洞按来源带试画。先走声明邻域内的前态，再从已提交的改格取候选。
                    if ((ulong)x < (ulong)(settings.Width / input.Geometry.Width) &&
                        (uint)y < (uint)input._rows && producer.NeedsInput(key))
                        input.Cell(checked((int)input.Geometry.GetChunkStartX(key)), input.Geometry.GetChunkStartY(key));
                    if (producer.Changes.TryGetValue(key, out (int Index, TileSnapshot Tile)[]? edits)) Add(key, edits);
                }
            }

            void Add(ChunkCoord owner, (int Index, TileSnapshot Tile)[] edits)
            {
                int left = checked((int)input.Geometry.GetChunkStartX(owner));
                int first = input.Geometry.GetChunkStartY(owner);
                foreach ((int offset, TileSnapshot tile) in edits)
                {
                    if (tile.WallType is not (WallID.HiveUnsafe or WallID.SpiderUnsafe)) continue;
                    int x = left + offset / height, y = first + offset % height;
                    if ((x < leftEdge - reach || x >= leftEdge + input.Geometry.Width + reach ||
                        y < topEdge - reach || y >= topEdge + height + reach)) continue;
                    int margin = 4;
                    if (x >= margin && x < settings.Width - margin && y >= top && y < end)
                        candidates.Add(x * settings.Height + y);
                }
            }
        }
    }
}
