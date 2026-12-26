using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.IO;
using Terraria.Utilities;
using Terraria.WorldBuilding;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Structures;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
    private static MicroBiomeSettings CaptureMicroBiomeSettings()
    {
        GameConfiguration pass = GenVars.configuration.GetPassConfiguration("Micro Biomes");
        JObject biomes = GenVars.configuration.Get<JObject>("Biomes");
        JToken? sword = biomes["EnchantedSwordBiome"];
        JToken? chest = biomes["DeadMansChestBiome"];
        MicroBiomeSettings defaults = new();
        return new MicroBiomeSettings
        {
            DeadManChests = ReadRange(nameof(MicroBiomeSettings.DeadManChests)),
            ThinIcePatchCount = ReadRange(nameof(MicroBiomeSettings.ThinIcePatchCount)),
            SwordShrineAttempts = ReadRange(nameof(MicroBiomeSettings.SwordShrineAttempts)),
            CampsiteCount = ReadRange(nameof(MicroBiomeSettings.CampsiteCount)),
            ExplosiveTrapCount = ReadRange(nameof(MicroBiomeSettings.ExplosiveTrapCount)),
            LivingTreeCount = ReadRange(nameof(MicroBiomeSettings.LivingTreeCount)),
            LongTrackCount = ReadRange(nameof(MicroBiomeSettings.LongTrackCount)),
            StandardTrackCount = ReadRange(nameof(MicroBiomeSettings.StandardTrackCount)),
            LongTrackLength = ReadRange(nameof(MicroBiomeSettings.LongTrackLength)),
            StandardTrackLength = ReadRange(nameof(MicroBiomeSettings.StandardTrackLength)),
            SwordShrinePlacementChance = pass.Get<double>("SwordShrinePlacementChance"),
            // JSON缺项时CreateBiome保留类的零初值，内嵌配置为这两个字段显式赋值。
            ChanceOfEntrance = sword?.Value<double?>("ChanceOfEntrance") ?? 0.0,
            ChanceOfRealSword = sword?.Value<double?>("ChanceOfRealSword") ?? 0.0,
            NumberOfDartTraps = ReadChestRange("NumberOfDartTraps", defaults.NumberOfDartTraps),
            NumberOfBoulderTraps = ReadChestRange("NumberOfBoulderTraps", defaults.NumberOfBoulderTraps),
            NumberOfStepsBetweenBoulderTraps = ReadChestRange("NumberOfStepsBetweenBoulderTraps", defaults.NumberOfStepsBetweenBoulderTraps)
        };

        MicroBiomeRange ReadRange(string key)
        {
            WorldGenRange range = pass.Get<WorldGenRange>(key);
            MicroRangeScale scale = range.ScaleWith switch
            {
                WorldGenRange.ScalingMode.WorldWidth => MicroRangeScale.WorldWidth,
                WorldGenRange.ScalingMode.WorldArea => MicroRangeScale.WorldArea,
                _ => MicroRangeScale.None
            };
            return new MicroBiomeRange(range.Minimum, range.Maximum, scale);
        }
        MicroBiomeRange ReadChestRange(string key, MicroBiomeRange fallback)
        {
            IntRange? range = chest?[key]?.ToObject<IntRange>();
            return range.HasValue ? new MicroBiomeRange(range.Value.Minimum, range.Value.Maximum) : fallback;
        }
    }
}

public sealed partial class RegionalStructureAdapter : IMicroBiomeTileRules
{
    internal static void PublishMicroEffects(RegionalTerrain region, ActiveWindow window)
    {
        MicroBiomesPass.State micro = region.RequireLayer(ChunkGenerator.RegionalMicroBiomesVersion).Micro;
        IReadOnlyList<MicroBiomesPass.MicroProjectile> effects = micro.MicroProjectiles;
        while (Main.netMode != NetmodeID.MultiplayerClient && micro.PublishedMicroProjectiles < effects.Count)
        {
            MicroBiomesPass.MicroProjectile effect = effects[micro.PublishedMicroProjectiles++];
            if (!window.ContainsGlobal(effect.Tile.X, effect.Tile.Y)) continue;
            int x = window.ToLocalX(effect.Tile.X), y = effect.Tile.Y;
            int slot;
            if (effect.Hive)
                slot = Projectile.NewProjectile(new EntitySource_TileBreak(x, y), x * 16 + 16, y * 16 + 16, 0f, 0f, ProjectileID.BeeHive, 0, 0f, Main.myPlayer);
            else
            {
                if (Main.netMode == NetmodeID.Server) NetMessage.TrySendData(MessageID.TileManipulation, number: 20, number2: x, number3: y);
                slot = Projectile.NewProjectile(new EntitySource_TileBreak(x, y), x * 16 + 8, y * 16 + 8, 0f, 0.41f, ProjectileID.AshBallFalling, 15, 0f, Main.myPlayer);
                Main.projectile[slot].netUpdate = true;
            }
            Projectile projectile = Main.projectile[slot];
            projectile.wet = effect.Wet && !projectile.ignoreWater;
            projectile.honeyWet = Collision.honey = effect.Wet && effect.Liquid == LiquidID.Honey;
            projectile.shimmerWet = Collision.shimmer = effect.Wet && effect.Liquid == LiquidID.Shimmer;
        }
    }

    bool IMicroBiomeTileRules.BlocksAshRemoval(TileSnapshot above)
    {
        ushort type = above.TileType;
        bool blocked = TileID.Sets.PreventsTileRemovalIfOnTopOfIt[type] || type == 77 ||
            TileID.Sets.BasicDresser[type] || TileID.Sets.BasicChest[type] || TileID.Sets.BasicChestFake[type] ||
            type is 470 or 475 || type == 10 && above.FrameY is >= 594 and <= 646 && above.FrameX < 54;
        if (blocked && TileID.Sets.IsATreeTrunk[type])
            blocked = !(above.FrameX == 66 && above.FrameY is >= 0 and <= 44 || above.FrameX == 88 && above.FrameY is >= 66 and <= 110 || above.FrameY >= 198);
        else if (blocked && type == 323) blocked = above.FrameX is 66 or 220;
        else if (type == 80) blocked = above.FrameX / 18 is 0 or 1 or 4 or 5;
        return above.HasTile && blocked;
    }

    ReadOnlySpan<bool> IMicroBiomeTileRules.PlacementTiles => TileID.Sets.GeneralPlacementTiles;
    IReadOnlyList<bool> IMicroBiomeTileRules.ContainerTiles => TileID.Sets.IsAContainer;
    IReadOnlyList<bool> IMicroBiomeTileRules.DungeonTiles => Main.tileDungeon;
    IReadOnlyList<bool> IMicroBiomeTileRules.HammerProtected => TileID.Sets.PreventsTileHammeringIfOnTopOfIt;
}
