using System.IO;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Cleanup;
using TerrariaInfiniteWorld.Core.Chunks.Passes.Features;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class RegionalStructureAdapter : ICleanupChestReader, ICoastalPlantRules
{
    bool ICoastalPlantRules.CanGrowCactus(ushort type) => TileLoader.CanGrowModCactus(type);
    bool ICoastalPlantRules.SaplingStyle(int soil, ref int type, ref int style) => TileLoader.SaplingGrowthType(soil, ref type, ref style);

    int ICleanupChestReader.ReadVanillaItem(byte[] payload)
    {
        int type = 0;
        if (payload.Length > 0)
        {
            using MemoryStream stream = new(payload, writable: false);
            TagCompound tag = TagIO.FromStream(stream, compressed: false);
            if (tag.GetString("mod") == "Terraria") type = tag.GetInt("id");
        }
        return type;
    }
}
