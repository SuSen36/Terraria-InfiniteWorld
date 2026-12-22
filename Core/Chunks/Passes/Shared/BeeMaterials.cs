using System;
using System.Collections.Generic;
using System.Numerics;
using Terraria.ID;
using TerrariaInfiniteWorld.Core.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Biomes;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;
using TerrariaInfiniteWorld.Core.World;
using static TerrariaInfiniteWorld.Core.Chunks.Passes.Shared.GenerationSolidity;
using static TerrariaInfiniteWorld.Core.World.RegionalTerrain;

namespace TerrariaInfiniteWorld.Core.Chunks.Passes.Shared;

internal static class BeeMaterials
{
    internal const int BeeBottomMargin = 180, BeeHoneyCoast = BeachDistance + 200;
    internal const byte BeeSkip = 1, BeeSand = 2, BeeDeep = 4, BeeHive = 8, BeeWall = 16;
    internal const ushort HiveWall = 86;

    // 每次转换各有独立随机域。海岸来自全球群系，旧区的左右端点不参与判定。
    internal readonly struct Column
    {
        internal readonly ChunkRandomState State;
        internal readonly bool Coast;
        internal readonly int Salt;

        internal Column(RegionalTerrain region, (long X, int Version) source)
        {
            State = new(region.Settings.Seed, source.X);
            Coast = region.Profile.ClimateAt(source.X).Type is BiomeType.Ocean or BiomeType.Beach;
            Salt = unchecked(0x424545 + source.Version * 397);
        }

        internal bool Skip(RegionalTerrain region, int y) => region.Settings.Remix && (Coast ||
            y > (region._worldSurface * 2.0 + region._rockLayer) / 3.0 + State.HashRange(y, Salt, 0, 3) &&
            y < region.Settings.Height - 350 - State.HashRange(y, Salt + 1, 0, 3));
    }

    internal sealed class Choices(RegionalTerrain region, ChunkGeometry geometry)
    {
        private readonly Dictionary<ChunkCoord, byte[]> _byOwner = new();
        private const int ChoiceSalt = 0x424545;
        internal ulong[][] Columns { get; private set; } = Array.Empty<ulong[]>();

        internal byte[] ForOwner(ChunkCoord owner)
        {
            lock (_byOwner)
            {
                {
                    if (!_byOwner.TryGetValue(owner, out byte[]? choices))
                    {
                        choices = BuildOwner(owner);
                        _byOwner.Add(owner, choices);
                    }
                    return choices;
                }
            }
        }

        private byte[] BuildOwner(ChunkCoord owner)
        {
            int top = geometry.GetChunkStartY(owner);
            int end = region.Settings.Height - BeeBottomMargin;
            int bottom = Math.Min(end, top + geometry.Height);
            int left = checked((int)geometry.GetChunkStartX(owner));
            long global = geometry.GetChunkStartX(new ChunkCoord(checked(region.RegionIndex * (region.Settings.Width / geometry.Width) + owner.X), owner.Y));
            byte[] choices = new byte[geometry.Width * geometry.Height];
            if (Columns.Length == 0) Columns = new ulong[region.Settings.Width][];
            if (top >= end) return choices;
            JunglePass.JungleField jungle = region.Jungle;
            TileSnapshot[] tiles;
            ushort[]? indices = null;
            if (jungle.Frozen.TryGetValue(owner, out JunglePass.JungleField.Page page))
            {
                ChunkGenPipeline.RequireMudSource(region, owner);
                tiles = page.Palette;
                indices = page.Indices;
            }
            else tiles = jungle.ReadMudGrassSource(owner, retain: false).Tiles;
            for (int dx = 0; dx < geometry.Width; dx++)
            {
                long column = checked(global + dx);
                ChunkRandomState state = new(region.Settings.Seed, column);
                bool coast = region.Profile.ClimateAt(column).Type is BiomeType.Ocean or BiomeType.Beach;
                ulong[] candidates = Columns[left + dx] ??= new ulong[(end + 63) / 64];
                for (int y = top, index = dx * geometry.Height; y < bottom; y++, index++)
                {
                    ref readonly TileSnapshot tile = ref tiles[indices == null ? index : indices[index]];
                    if (tile.HasTile || tile.WallType != 0 || tile.LiquidAmount != 0 || tile.TileType == 52)
                        candidates[y / 64] |= 1UL << (y & 63);
                    bool skip = region.Settings.Remix && (coast ||
                        y > (region._worldSurface * 2.0 + region._rockLayer) / 3.0 + state.HashRange(y, ChoiceSalt, 0, 3) &&
                        y < region.Settings.Height - 350 - state.HashRange(y, ChoiceSalt + 1, 0, 3));
                    if (skip)
                    {
                        choices[index] = BeeSkip;
                        continue;
                    }
                    bool material = tile.HasTile && !tile.Inactive && tile.TileType is not (TileID.ClayBlock or (>= 63 and <= 68));
                    if (material && tile.TileType == TileID.Sand) choices[index] = coast ? BeeSand : (byte)0;
                    else if (material && tile.TileType is not (TileID.Dirt or TileID.Mud))
                    {
                        if (y > region._holeLavaLine + state.HashRange(y, ChoiceSalt + 2, -2, 3) + 2) choices[index] = BeeDeep;
                        else if (tile.TileType != TileID.Grass && (!region.Settings.Remix || y > region._worldSurface + state.HashRange(y, ChoiceSalt + 3, -1, 2))) choices[index] = BeeHive;
                    }
                    if (tile.WallType == 40 && (!region.Settings.Remix || y > region._worldSurface + state.HashRange(y, ChoiceSalt + 4, -1, 2))) choices[index] |= BeeWall;
                }
            }
            return choices;
        }

    }

    internal static ulong[][] BeeEdits(this PassLayer inputLayer)
    {
        int end = inputLayer._settings.Height - BeeBottomMargin;
        ulong[][] columns = new ulong[inputLayer._settings.Width][];
        for (int x = 0; x < columns.Length; x++) columns[x] = new ulong[(end + 63) / 64];
        // 源列在生成第19项时已记录。后续阶段只会在各自的 owner 足迹新增候选。
        foreach (RegionalTileField field in new RegionalTileField[] { inputLayer._region._desert!, inputLayer._region._islands!, inputLayer._region._mushrooms! })
            foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] edits) in field.Changes)
                foreach ((int index, _) in edits) Mark(owner, index);
        foreach (PassLayer prior in inputLayer._region.PublishedLayers)
        {
            if (prior._version >= inputLayer._version) break;
            prior.VisitCandidates((x, y) =>
            {
                if (y < end) columns[x][y / 64] |= 1UL << (y & 63);
            });
            foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] edits) in prior.Changes)
                foreach ((int index, _) in edits) Mark(owner, index);
            if (prior._version == ChunkGenerator.RegionalCorruptionVersion)
                foreach ((ChunkCoord owner, (int Index, TileSnapshot Tile)[] edits) in prior.Evil.SurfaceChanges)
                    foreach ((int index, _) in edits) Mark(owner, index);
        }
        return columns;

        void Mark(ChunkCoord owner, int index)
        {
            int y = inputLayer._geometry.GetChunkStartY(owner) + index % inputLayer._geometry.Height;
            if (y < end)
            {
                int x = checked((int)inputLayer._geometry.GetChunkStartX(owner)) + index / inputLayer._geometry.Height;
                columns[x][y / 64] |= 1UL << (y & 63);
            }
        }
    }

    internal static void ApplyBeeMaterials(this PassLayer inputLayer, (int Left, int Right, ulong[][] Edits)? band = null)
    {
        JunglePass.JungleField jungle = inputLayer._region.Jungle;
        int end = inputLayer._settings.Height - BeeBottomMargin;
        (int left, int right, ulong[][] edits) = band ?? (0, inputLayer._settings.Width, inputLayer.BeeEdits());
        int page = inputLayer.Geometry.Width;
        for (int x = left - left % page; x < right; x += page)
        for (int y = 0; y < end; y += inputLayer.Geometry.Height)
        {
            // 有界试画只通过本带前态取得已经登记的泥草选择，禁止直接绕到泥草整区。
            if (band.HasValue) inputLayer.Cell(Math.Max(left, x), y);
            else jungle.Bees.ForOwner(inputLayer.Geometry.GetChunkCoord(x, y));
        }
        for (int x = left; x < right; x++)
        {
            if (inputLayer._version == ChunkGenerator.RegionalFinalCleanupVersion) inputLayer.SelectEventColumn(x);
            Column column = new(inputLayer._region, (inputLayer.PlantGlobalX(x), inputLayer._version));
            ulong[] source = jungle.Bees.Columns[x];
            for (int word = 0; word < source.Length; word++)
            {
                for (ulong bits = source[word] | edits[x][word]; bits != 0; bits &= bits - 1)
                {
                    int y = word * 64 + BitOperations.TrailingZeroCount(bits);
                    if (column.Skip(inputLayer._region, y)) continue;
                    TileSnapshot tile = inputLayer.Cell(x, y);
                    if (!ConvertTile(ref tile, (inputLayer._region, inputLayer._version, inputLayer, column, x, y))) continue;
                    inputLayer.Cell(x, y, true) = tile;
                }
            }
        }
    }

    internal static bool ConvertTile(ref TileSnapshot tile, (RegionalTerrain Region, int Version, PassLayer? Layer, Column Column, int X, int Y) source)
    {
        (RegionalTerrain region, int version, PassLayer? layer, Column column, int x, int y) = source;
        Random? random = layer?._random;
        TerrainRegionSettings settings = region.Settings;
        ushort type = tile.TileType == 52 ? (ushort)62 : tile.TileType, wall = tile.WallType;
        byte color = tile.TileColor, wallColor = tile.WallColor;
        bool solid = tile.HasTile && !tile.Inactive && SolidGenerationMaterial(type) && type != 192 &&
            (version == ChunkGenerator.RegionalSettleLiquidsVersion ? type != 137 : type != 190) &&
            (version != ChunkGenerator.RegionalLifeCrystalsVersion || type is not (162 or 226) && (!settings.Good || type != 56));
        if (layer?._latePassSolid != null) solid = tile.HasTile && !tile.Inactive && layer._latePassSolid[type] && !settings.StructureRules.IsSolidTop(type);
        // 第二次转换使用幼虫放置后的实心表。母本在这次转换前恢复困难种子的狱石。
        if ((version == ChunkGenerator.RegionalSettleLiquidsAgainVersion) &&
            (type is 162 or 229 or 232 || type == 56 && settings.Good))
            solid = tile.HasTile && !tile.Inactive && !settings.StructureRules.IsSolidTop(type);
        if (version == ChunkGenerator.RegionalQuickCleanupVersion) solid = tile.HasTile && !tile.Inactive && layer!._lateInput.Solid[type] && !settings.StructureRules.IsSolidTop(type);
        if ((solid || TileID.Sets.CrackedBricks[type]) && !TileID.Sets.Ore[type] && type is not (123 or 40))
        {
            if (type is 191 or 383 or 192 or 384)
            {
                if (!settings.Remix) type = type is 191 or 383 ? (ushort)383 : (ushort)384;
            }
            else if (type is >= 63 and <= 68) type = TileID.CrispyHoneyBlock;
            else if (type == 224) type = TileID.HoneyBlock;
            else if (type == TileID.Sand)
            {
                if (column.Coast) type = TileID.HoneyBlock;
            }
            else if (type is not (151 or 662 or 661 or 189 or 196 or 120 or 158 or 175 or 45 or 119 or 57 or 76 or 75 or 229 or 230 or 407 or 404) &&
                ((column.Coast) || type is not (397 or 396)) &&
                type is not (10 or 203 or 25 or 137 or 138 or 141))
            {
                if (type is 41 or 43 or 44 || TileID.Sets.CrackedBricks[type]) color = 14;
                else if (type == 226) color = 15;
                else if (type is not (202 or 70 or 48 or 232))
                {
                    if (TileID.Sets.Conversion.Grass[type] || type == TileID.JungleGrass)
                        type = y > region._holeLavaLine + (column.State.HashRange(y, column.Salt + 2, -2, 3)) + 2 ? TileID.MushroomGrass : TileID.JungleGrass;
                    else if (type is 0 or TileID.Mud) type = TileID.Mud;
                    else if (type != 633)
                    {
                        if (y > region._holeLavaLine + (column.State.HashRange(y, column.Salt + 2, -2, 3)) + 2) type = TileID.CrispyHoneyBlock;
                        else if (!settings.Remix || y > region._worldSurface + (column.State.HashRange(y, column.Salt + 3, -1, 2))) type = TileID.Hive;
                    }
                }
            }
        }
        if (wall == 87) wallColor = 15;
        else if (wall is (>= 7 and <= 9) or (>= 94 and <= 99)) wallColor = 14;
        else if (wall == 63) wall = 64;
        else if (wall is not (0 or 2 or 3 or 10 or 13 or 14 or 15 or 21 or 23 or 24 or 34 or 42 or 62 or 64 or 73 or 82 or 83 or 187 or
            (>= 196 and <= 199) or (>= 204 and <= 207) or 216 or 244) && (!settings.Remix || y > region._worldSurface + (column.State.HashRange(y, column.Salt + 4, -1, 2)))) wall = HiveWall;
        ushort liquid = tile.LiquidType;
        // 仅已有液体参与，地牢判定必须使用上面转换后的墙。
        if (tile.LiquidAmount > 0 && settings.NotTheBees && y < settings.Height - BeeBottomMargin && y <= region._holeLavaLine + 2)
        {
            bool deepCoast = y > region._rockLayer && (column.Coast);
            bool dungeonWall = wall is >= 7 and <= 9 or >= 94 and <= 99;
            ushort kind = deepCoast || dungeonWall ? (tile.LiquidType == LiquidID.Honey ? (ushort)LiquidID.Water : tile.LiquidType) : (ushort)LiquidID.Honey;
            liquid = kind;
        }
        bool changed = type != tile.TileType || wall != tile.WallType || color != tile.TileColor || wallColor != tile.WallColor || liquid != tile.LiquidType;
        if (changed)
        {
            tile.TileType = type;
            tile.WallType = wall;
            tile.TileColor = color;
            tile.WallColor = wallColor;
            tile.LiquidType = liquid;
        }
        return changed;
    }
}

internal sealed class BeeMaterialPass : MaterialPass
{
    private readonly int _version;

    internal BeeMaterialPass(int version) : base($"Bee Materials {version}", 0.0)
    {
        _version = version;
    }

    internal override void Apply(MaterialInput input)
    {
        RegionalTerrain region = input.Region;
        TerrainRegionSettings settings = region.Settings;
        int end = Math.Min(input.Top + input.Geometry.Height, settings.Height - BeeMaterials.BeeBottomMargin);
        long global = input.Geometry.GetChunkStartX(new ChunkCoord(checked(region.RegionIndex * (settings.Width / input.Geometry.Width) + input.Owner.X), input.Owner.Y));
        PassLayer? previous = _version == ChunkGenerator.RegionalSettleLiquidsAgainVersion
            ? region.RequireLayer(ChunkGenerator.RegionalLarvaVersion) : null;
        for (int dx = 0; input.Top < end && dx < input.Geometry.Width; dx++)
        {
            int x = input.Left + dx;
            BeeMaterials.Column column = new(region, (checked(global + dx), _version));
            for (int y = input.Top; y < end; y++)
            {
                ref TileSnapshot tile = ref input[dx, y - input.Top];
                if (!tile.HasTile && tile.WallType == 0 && tile.LiquidAmount == 0 && tile.TileType != 52) continue;
                if (column.Skip(region, y)) continue;
                if (BeeMaterials.ConvertTile(ref tile, (region, _version, previous, column, x, y))) input.Changed(dx, y - input.Top);
            }
        }
    }

}
