using System;
using System.IO;
using System.Runtime.CompilerServices;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;
using Terraria.Utilities;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.Persistence;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class RegionalStructureAdapter : IRegionalStructureAdapter
{
    public TerrainRegionSettings BindGenerationTiles(TerrainRegionSettings settings)
    {
        // 只有两个版本共有的原版前缀可以按编号复用。模组段即便等长，注册顺序也可能改变。
        int vanilla = settings.VanillaTileCount > 0 ? Math.Min(settings.VanillaTileCount, TileID.Count) : TileID.Count;
        bool[] solidity = (bool[])Main.tileSolid.Clone();
        int retained = Math.Min(settings.ResetSolidity.Length, vanilla);
        settings.ResetSolidity.AsSpan(0, retained).CopyTo(solidity);
        if (settings.ResetSolidity.Length != solidity.Length)
            ModContent.GetInstance<InfiniteWorldSystem>()?.Mod.Logger.Debug($"Bound tile solidity for {solidity.Length} registered tiles ({settings.ResetSolidity.Length} saved, {retained} vanilla rules retained).");

        // 不压缩缺失槽：密度、按坐标抽样和机关均以建图时的候选序号为准。
        RegionalStatue?[] statues = new RegionalStatue?[settings.StatueTiles.Length];
        int unresolved = 0;
        for (int index = 0; index < statues.Length; index++)
        {
            int packed = settings.StatueTiles[index];
            if (Resolve((ushort)packed) is not ushort type) continue;
            statues[index] = new RegionalStatue(type, packed >> 16, Array.IndexOf(settings.TrappedStatues, index) >= 0);
        }

        // 矿脉与小屋必须有实体材料；缺失的模组材料按对应原版矿阶和小屋材料生成。
        int missingSlots = unresolved;
        TerrainRegionSettings bound = settings with
        {
            ResetSolidity = solidity,
            Statues = statues,
            Copper = Resolve(settings.Copper) ?? TileID.Copper,
            Iron = Resolve(settings.Iron) ?? TileID.Iron,
            Silver = Resolve(settings.Silver) ?? TileID.Silver,
            Gold = Resolve(settings.Gold) ?? TileID.Gold,
            JungleHut = Resolve(settings.JungleHut) ?? TileID.IridescentBrick
        };
        if (unresolved != 0)
            ModContent.GetInstance<InfiniteWorldSystem>()?.Mod.Logger.Warn($"Unresolved generation tiles: {missingSlots} unavailable statue slots, {unresolved - missingSlots} default materials. Saved settings are unchanged.");
        return bound;

        ushort? Resolve(ushort saved)
        {
            ushort? current = null;
            if (saved < vanilla) current = saved;
            else if (settings.TileNames != null && settings.TileNames.TryGetValue(saved, out string? name) && !string.IsNullOrEmpty(name))
            {
                // 生成配方是内容引用，不是已放置图格。未加载的定义只保留身份，不生成占位砖。
                TileDefinition definition = new(name);
                int type = definition.Type;
                if (type >= TileID.Count && type < solidity.Length && TileLoader.GetTile(type)?.FullName == name)
                    current = (ushort)type;
            }
            if (!current.HasValue) unresolved++;
            return current;
        }
    }

    public bool MergesWithDirt(ushort type) => Main.tileMergeDirt[type];
    public bool IsBrick(ushort type) => Main.tileBrick[type];
    public bool AllowsAttachment(ushort type) => !Main.tileNoAttach[type];
    public bool IsOre(ushort type) => TileID.Sets.Ore[type];
    public bool IsSolidTop(ushort type) => Main.tileSolidTop[type];
    public bool IsPlatform(ushort type) => TileID.Sets.Platforms[type];
    public bool IsTable(ushort type) => Main.tileTable[type];
    public bool IsBoulder(ushort type) => TileID.Sets.Boulders[type];
    public bool DiesInLiquid(TileSnapshot tile)
    {
        ushort type = tile.TileType;
        bool lava = tile.LiquidType == LiquidID.Lava;
        bool dies = lava ? Main.tileLavaDeath[type] : Main.tileWaterDeath[type];
        TileObjectData definition = TileObjectData.GetTileData(type, int.MaxValue);
        if (definition != null)
        {
            int col = tile.FrameX / definition.CoordinateFullWidth;
            int row = tile.FrameY / definition.CoordinateFullHeight;
            int wrap = Math.Max(1, definition.StyleWrapLimit);
            int placement = definition.StyleHorizontal ? row / definition.StyleLineSkip * wrap + col : col / definition.StyleLineSkip * wrap + row;
            int style = placement / definition.StyleMultiplier;
            int placementAlternate = placement % definition.StyleMultiplier;
            TileObjectData styled = style < 0 ? definition : TileObjectData.GetTileData(type, style);
            TileObjectData matched = styled;
            for (int index = 1; style >= 0; index++)
            {
                TileObjectData alternate = TileObjectData.GetTileData(type, style, index);
                if (ReferenceEquals(alternate, styled)) break;
                if (placementAlternate < alternate.Style || placementAlternate > alternate.Style + alternate.RandomStyleRange) continue;
                matched = alternate;
                break;
            }
            dies = lava ? matched.LavaDeath : matched.WaterDeath;
        }
        return dies;
    }

    public bool IsFrameImportant(ushort type) => Main.tileFrameImportant[type];
    public bool BlocksWaterDrawing(ushort type) => TileID.Sets.BlocksWaterDrawingBehindSelf[type];
    public bool IsDungeonWall(ushort wall) => Main.wallDungeon[wall];
    public bool IsGemTreeWall(ushort wall) => WorldGen.GemTreeWallTest(wall);
    public bool IsGemTreeGround(ushort type) => WorldGen.GemTreeGroundTest(type);
    public bool SupportsTree(ushort type) => WorldGen.IsTileTypeFitForTree(type);
    public bool IsSapling(ushort type) => TileID.Sets.CommonSapling[type];
    public bool IgnoresSapling(ushort type) => TileID.Sets.IgnoredByGrowingSaplings[type];

    public IRegionalChestInventory CreateChestInventory(Random random) => new ChestInventory(random);

    // 所有入口都从同一条区域随机流消费，包括模组前缀钩子收到的UnifiedRandom。
    private sealed class PrefixRandom(Random source) : UnifiedRandom(0)
    {
        protected override double Sample() => source.NextDouble();
        public override int Next() => source.Next();
        public override int Next(int maxValue) => source.Next(maxValue);
        public override int Next(int minValue, int maxValue) => source.Next(minValue, maxValue);
        public override double NextDouble() => source.NextDouble();
        public override void NextBytes(byte[] buffer) => source.NextBytes(buffer);
    }

    private sealed class ChestInventory : IRegionalChestInventory
    {
        private readonly PrefixRandom _random;
        private readonly Item[] _items = new Item[Chest.maxItems];

        internal ChestInventory(Random source)
        {
            _random = new PrefixRandom(source);
            for (int slot = 0; slot < _items.Length; slot++) _items[slot] = new Item();
        }

        public RegionalChestItem this[int slot] { set => _items[slot].SetDefaults(value.Type); }
        public ref int Stack(int slot) => ref _items[slot].stack;

        // Item.Prefix(-1) 自选全局RNG。复用同版本的实际数值校验，保持拒绝重抽与Apply钩子的先后顺序。
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryGetPrefixStatMultipliersForItem")]
        private static extern bool TryModifiers(Item item, int prefix, out float damage, out float knockback, out float speed,
            out float size, out float shootSpeed, out float manaCost, out int crit);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UndoItemAnimationCompensations")]
        private static extern void UndoAnimationCompensations(Item item);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ApplyItemAnimationCompensationsToVanillaItems")]
        private static extern void ApplyAnimationCompensations(Item item);

        public void RollPrefix(int slot)
        {
            Item item = _items[slot];
            if (!item.CanHavePrefixes() || item.maxStack > 1) return;
            bool? chance = ItemLoader.PrefixChance(item, -1, _random);
            while (chance != false)
            {
                if (chance != true && _random.Next(4) == 0) break;
                if (!PrefixLoader.Roll(item, _random, out int prefix, justCheck: false)) break;
                if (chance != true && PrefixID.Sets.ReducedNaturalChance[prefix] && _random.Next(3) != 0) break;
                if (!ApplyRolledPrefix(item, prefix)) continue;
                break;
            }
        }

        internal static bool ApplyRolledPrefix(Item item, int prefix)
        {
            if (!TryModifiers(item, prefix, out float damage, out float knockback, out float speed,
                out float size, out float shootSpeed, out float manaCost, out int crit)) return false;

            UndoAnimationCompensations(item);
            item.damage = (int)Math.Round(item.damage * damage);
            item.useAnimation = (int)Math.Round(item.useAnimation * speed);
            item.useTime = (int)Math.Round(item.useTime * speed);
            item.reuseDelay = (int)Math.Round(item.reuseDelay * speed);
            item.mana = (int)Math.Round(item.mana * manaCost);
            item.knockBack *= knockback;
            item.scale *= size;
            item.shootSpeed *= shootSpeed;
            item.crit += crit;
            if (prefix >= PrefixID.Count) PrefixLoader.GetPrefix(prefix)?.Apply(item);
            ItemLoader.ApplyPrefix(item, prefix);
            ApplyAnimationCompensations(item);

            float valueMult = damage * (2f - speed) * (2f - manaCost) * size * knockback * shootSpeed * (1f + crit * 0.02f);
            if (prefix is 62 or 69 or 73 or 77) valueMult *= 1.05f;
            if (prefix is 63 or 70 or 74 or 78 or 67) valueMult *= 1.1f;
            if (prefix is 64 or 71 or 75 or 79 or 66) valueMult *= 1.15f;
            if (prefix is 65 or 72 or 76 or 80 or 68) valueMult *= 1.2f;
            if (prefix >= PrefixID.Count) PrefixLoader.GetPrefix(prefix)?.ModifyValue(ref valueMult);
            int rarity = item.rare;
            if ((double)valueMult >= 1.2) item.rare += 2;
            else if ((double)valueMult >= 1.05) item.rare++;
            else if ((double)valueMult <= 0.8) item.rare -= 2;
            else if ((double)valueMult <= 0.95) item.rare--;
            if (rarity > ItemRarityID.Purple) item.rare = RarityLoader.GetRarity(rarity).GetPrefixedRarity(item.rare - rarity, valueMult);
            else if (item.rare > ItemRarityID.Purple) item.rare = ItemRarityID.Purple;
            if (item.rare > ItemRarityID.Quest) item.rare = Math.Clamp(item.rare, ItemRarityID.Gray, RarityLoader.RarityCount - 1);
            valueMult *= valueMult;
            item.value = (int)(item.value * valueMult);
            item.prefix = prefix;
            return true;
        }

        public byte[][] CaptureItems()
        {
            byte[][] tags = new byte[_items.Length][];
            for (int slot = 0; slot < tags.Length; slot++)
            {
                tags[slot] = [];
                if (_items[slot].IsAir) continue;
                using MemoryStream stream = new();
                TagIO.ToStream(ItemIO.Save(_items[slot]), stream, compress: false);
                tags[slot] = stream.ToArray();
            }
            return tags;
        }
    }

    public void StoreChest(ChunkData chunk, (long X, int Y) anchor, ReadOnlySpan<byte[]> items)
    {
        if (!chunk.Chests.Exists(chest => chest.GlobalX == anchor.X && chest.Y == anchor.Y))
        {
            // 生成期间仍需完整槽位供后续添加物品，只在写入区块时裁掉末尾空槽。
            int count = items.Length;
            while (count > 0 && items[count - 1].Length == 0) count--;
            TagCompound?[] payload = count == 0 ? Array.Empty<TagCompound?>() : new TagCompound?[count];
            for (int slot = 0; slot < count; slot++)
            {
                if (items[slot].Length == 0) continue;
                using MemoryStream stream = new(items[slot], writable: false);
                payload[slot] = TagIO.FromStream(stream, compressed: false);
            }
            chunk.Chests.Add(new StoredChest { GlobalX = anchor.X, Y = anchor.Y, Items = payload });
        }
    }
}
