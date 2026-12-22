using System;
using System.Collections.Generic;
using System.IO;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.World;
using static Terraria.WorldGen.TenthAnniversaryWorldInfo;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class RegionalStructureAdapter : IFinalChestPrefixes
{
    byte[] IFinalChestPrefixes.ImproveWorldgenPrefixes(byte[] itemTag, Random random)
    {
        if (itemTag.Length == 0) return itemTag;
        using MemoryStream input = new(itemTag, writable: false);
        Item item = ItemIO.Load(TagIO.FromStream(input, compressed: false));
        PrefixRandom source = new(random);
        if (item.accessory) Improve(GoodPrefixIdsForAccessory);
        if (item.CountsAsClass(DamageClass.Melee)) Improve(GoodPrefixIdsForMeleeWeapon);
        if (item.CountsAsClass(DamageClass.Ranged)) Improve(GoodPrefixIdsForRangedWeapon);
        if (item.CountsAsClass(DamageClass.Magic)) Improve(GoodPrefixIdsForMagicWeapon);
        if (item.CountsAsClass(DamageClass.Summon)) Improve(GoodPrefixIdsForSummonerWeapon);
        using MemoryStream output = new();
        TagIO.ToStream(ItemIO.Save(item), output, compress: false);
        return output.ToArray();

        void Improve(int[] options)
        {
            int previous = item.prefix;
            if (!item.CanHavePrefixes() || ItemLoader.PrefixChance(item, -3, source) == false || !PrefixLoader.Roll(item, source, out _, justCheck: true)) return;
            List<int> remaining = new(options);
            while (remaining.Count > 0)
            {
                int index = source.Next(remaining.Count);
                int choice = remaining[index];
                Apply(choice);
                if (item.prefix == choice) break;
                remaining.RemoveAt(index);
            }
            if (remaining.Count == 0) Apply(previous);
        }

        void Apply(int choice)
        {
            if (choice > 0 && item.CanHavePrefixes() && item.CanApplyPrefix(choice) && ItemLoader.PrefixChance(item, choice, source) != false)
                ChestInventory.ApplyRolledPrefix(item, choice);
        }
    }
}
