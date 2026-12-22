using System;
using System.IO;
using Terraria;
using Terraria.GameContent;
using TerrariaInfiniteWorld.Core.World;
using Area = Terraria.GameContent.TreeTopsInfo.AreaId;

namespace TerrariaInfiniteWorld.Core.Systems;

internal readonly record struct BiomeVisualRange(int Start, int End, BiomeVisuals Styles);

internal sealed class BiomeVisuals
{
	// 地表和树冠共用原版 AreaId 顺序；只有 setBG 的三个附加森林槽排在末尾。
	private static ReadOnlySpan<byte> BackgroundIds => [0, 10, 11, 12, 1, 2, 3, 4, 5, 6, 7, 8, 9];
	private static ReadOnlySpan<byte> Forest => [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 31, 51, 71, 72, 73];
	private static ReadOnlySpan<byte> Snow => [0, 1, 2, 21, 22, 3, 31, 32, 4, 41, 42, 5, 6, 7];
	private static ReadOnlySpan<byte> Counts => [6, 6, 6, 6, 5, 6, 8, 5, 6, 5, 6, 4, 3];
	private const int BackgroundSalt = 0x424753;
	private const int TreeSalt = 0x545245;
	private const int CaveSalt = 0x434156;
	internal const int CaveCount = 8;

	internal long Source { get; }
	internal int[] Surface { get; } = new int[Area.Count];
	internal TreeTopsInfo Tops { get; } = new();
	internal int[] Caves { get; } = new int[4];
	internal int[] Trees { get; } = new int[4];
	internal int Ice { get; }
	internal int Jungle { get; }
	internal int Hell { get; }

	internal BiomeVisuals(int seed, long source)
	{
		Source = source;
		// 实际场景由原版按玩家周围的图格判定，不一定与气候边界重合。来源只隔离道具修改。
		ChunkRandomState random = new(seed, 0);
		Surface[Area.Forest1] = Forest[random.HashRange(Area.Forest1, BackgroundSalt, 0, Forest.Length)];
		for (int i = Area.Forest4 + 1; i < Surface.Length; i++)
			Surface[i] = i == Area.Snow ? Snow[random.HashRange(i, BackgroundSalt, 0, Snow.Length)]
				: random.HashRange(i, BackgroundSalt, 0, Counts[i]);

		Span<int> tops = stackalloc int[Area.Count];
		Surface.CopyTo(tops);
		tops[Area.Forest1] = random.HashRange(Area.Forest1, TreeSalt, 0, Counts[Area.Forest1]);
		ApplyStyles(tops);
		Array.Fill(Caves, random.HashRange(0, CaveSalt, 0, CaveCount));
		Ice = random.HashRange(4, CaveSalt, 0, 4);
		Jungle = random.HashRange(5, CaveSalt, 0, 2);
		Hell = random.HashRange(6, CaveSalt, 0, 3);
	}

	internal BiomeVisuals(BinaryReader reader)
	{
		LoadEdits(reader.ReadBytes(Area.Count * 2));
		for (int i = 0; i < Caves.Length; i++)
		{
			Caves[i] = reader.ReadByte();
			if (Caves[i] >= CaveCount) throw new InvalidDataException("Invalid cave background.");
		}
		Array.Fill(Caves, Caves[0]);
		Ice = reader.ReadByte();
		Jungle = reader.ReadByte();
		Hell = reader.ReadByte();
		if (Ice >= 4 || Jungle >= 2 || Hell >= 3) throw new InvalidDataException("Invalid underground background.");
	}

	internal void Write(BinaryWriter writer)
	{
		foreach (int style in Surface) writer.Write((byte)style);
		Tops.SyncSend(writer);
		foreach (int cave in Caves) writer.Write((byte)cave);
		writer.Write((byte)Ice);
		writer.Write((byte)Jungle);
		writer.Write((byte)Hell);
	}

	internal static void ValidateEdits(ReadOnlySpan<byte> edits)
	{
		if (edits.Length != Area.Count * 2) throw new InvalidDataException("Invalid biome visual data length.");
		for (int i = 0; i < Area.Count; i++)
		{
			byte surface = edits[i];
			byte tree = edits[i + Area.Count];
			bool valid = i <= Area.Forest4 ? Forest.Contains(surface) : surface < Counts[i];
			bool validTree = tree < (i == Area.Underworld ? 6 : Counts[i]);
			if (i == Area.Snow) valid = Snow.Contains(surface) && Snow.Contains(tree);
			if (!valid || (i != Area.Snow && !validTree)) throw new InvalidDataException("Invalid biome style index.");
		}
	}

	internal void LoadEdits(byte[] edits)
	{
		ValidateEdits(edits);
		Span<int> tops = stackalloc int[Area.Count];
		for (int i = 0; i < Area.Count; i++)
		{
			Surface[i] = edits[i];
			tops[i] = edits[i + Area.Count];
		}
		ApplyStyles(tops);
	}

	internal byte[] CaptureEdits()
	{
		Span<int> tops = stackalloc int[Area.Count];
		for (int i = 0; i < tops.Length; i++) tops[i] = Tops.GetTreeStyle(i);
		ApplyStyles(tops);

		byte[] edits = new byte[Area.Count * 2];
		for (int i = 0; i < Area.Count; i++)
		{
			edits[i] = checked((byte)Surface[i]);
			edits[i + Area.Count] = checked((byte)tops[i]);
		}
		return edits;
	}

	private void ApplyStyles(Span<int> tops)
	{
		// 原版四槽和存储布局不变；生成、读档、收包和两仪改动都以第一槽为准。
		Array.Fill(Surface, Surface[Area.Forest1], Area.Forest1, Trees.Length);
		tops[..Trees.Length].Fill(tops[Area.Forest1]);
		using MemoryStream data = new();
		using BinaryWriter writer = new(data);
		writer.Write(tops.Length);
		foreach (int style in tops) writer.Write(style);
		data.Position = 0;
		using BinaryReader reader = new(data);
		Tops.Load(reader, Main.curRelease);
		for (int i = 0; i < Trees.Length; i++) Trees[i] = Tops.GetTreeStyle(i);
	}

	internal static void CaptureSurface(Span<int> styles)
	{
		styles[Area.Forest1] = WorldGen.treeBG1;
		styles[Area.Forest2] = WorldGen.treeBG2;
		styles[Area.Forest3] = WorldGen.treeBG3;
		styles[Area.Forest4] = WorldGen.treeBG4;
		styles[Area.Corruption] = WorldGen.corruptBG;
		styles[Area.Jungle] = WorldGen.jungleBG;
		styles[Area.Snow] = WorldGen.snowBG;
		styles[Area.Hallow] = WorldGen.hallowBG;
		styles[Area.Crimson] = WorldGen.crimsonBG;
		styles[Area.Desert] = WorldGen.desertBG;
		styles[Area.Ocean] = WorldGen.oceanBG;
		styles[Area.GlowingMushroom] = WorldGen.mushroomBG;
		styles[Area.Underworld] = WorldGen.underworldBG;
	}

	internal static void ApplySurface(ReadOnlySpan<int> styles)
	{
		Span<int> current = stackalloc int[Area.Count];
		CaptureSurface(current);
		for (int i = 0; i < styles.Length; i++)
		{
			if (current[i] != styles[i]) WorldGen.setBG(BackgroundIds[i], styles[i]);
		}
	}
}
