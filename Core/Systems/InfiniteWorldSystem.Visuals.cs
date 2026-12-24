using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using Terraria.IO;
using Terraria.ModLoader.IO;
using Terraria.Utilities;
using TerrariaInfiniteWorld.Core.World;
using Area = Terraria.GameContent.TreeTopsInfo.AreaId;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private const string BiomeVisualsKey = "biomeVisuals";
	private readonly Dictionary<long, byte[]> _visualEdits = new();
	private ReadOnlyMemory<BiomeVisualRange> _visualRanges;
	private BiomeVisuals? _treeGlobe;
	private bool _primingBackgrounds;
	private (int HeightX, int WidthX, int Y, int LocalX)? _caveSample;

	private void ReadBiomeVisuals(TagCompound tag)
	{
		_visualEdits.Clear();
		foreach (TagCompound entry in tag.GetList<TagCompound>(BiomeVisualsKey))
		{
			byte[] edits = entry.GetByteArray("styles");
			BiomeVisuals.ValidateEdits(edits);
			if (!entry.ContainsKey("source") || !_visualEdits.TryAdd(entry.GetLong("source"), edits))
				throw new InvalidDataException("Invalid or duplicate biome visual source.");
		}
	}

	private BiomeVisuals? VisualsAt(int localX)
	{
		BiomeVisuals? result = null;
		if (_initialized && _window is ActiveWindow window && window.ContainsLocal(localX, 0) && EnsureWindowClimate(window))
		{
			foreach (BiomeVisualRange range in _visualRanges.Span)
			{
				if (range.End <= localX) continue;
				if (localX >= range.Start) result = range.Styles;
				break;
			}
		}
		return result;
	}

	// 世界仪直接按 Main.treeX 选槽。固定写第一槽，让原版只触发一次变更闪光。
	private static readonly int[] ForestBounds = [int.MaxValue, int.MaxValue, int.MaxValue, 0];

	// 自动保存可以从另一线程读取原版字段。只与世界头互斥，不阻塞整次世界保存。
	private int SaveUnprojectedHeader(On_WorldFile.orig_SaveWorldHeader orig, BinaryWriter writer)
	{
		int result;
		lock (_visualEdits)
		{
			// 只在写世界头时投影；出生区在窗外时，保留原版用于进服的临时位置。
			if (_savingWorld is WorldSaveCapture save && save.Layout.ContainsGlobal(save.Spawn.X, save.Spawn.Y))
			{
				(int x, int y) = (Main.spawnTileX, Main.spawnTileY);
				try
				{
					Main.spawnTileX = save.Layout.ToLocalX(save.Spawn.X);
					Main.spawnTileY = save.Spawn.Y;
					result = orig(writer);
				}
				finally
				{
					(Main.spawnTileX, Main.spawnTileY) = (x, y);
				}
			}
			else
				result = orig(writer);
		}
		return result;
	}

	private void DrawBiomeSurface(On_Main.orig_DrawBG orig, Main self)
	{
		if (GetWindowBackgroundSource() is not { } source || VisualsAt(source.LocalX) is not BiomeVisuals styles)
		{
			orig(self);
			return;
		}

		lock (_visualEdits)
		{
			Span<int> saved = stackalloc int[Area.Count];
			BiomeVisuals.CaptureSurface(saved);
			try
			{
				BiomeVisuals.ApplySurface(styles.Surface);
				orig(self);
			}
			finally
			{
				BiomeVisuals.ApplySurface(saved);
			}
		}
	}

	private void DrawBiomeUnderground(On_Main.orig_DrawBackground orig, Main self)
	{
		if (GetWindowBackgroundSource() is not { } source || VisualsAt(source.LocalX) is not BiomeVisuals styles)
		{
			orig(self);
			return;
		}

		lock (_visualEdits)
		{
			int[] caves = Main.caveBackStyle;
			(int HeightX, int WidthX, int Y, int LocalX)? previous = _caveSample;
			(int ice, int jungle, int hell) = (Main.iceBackStyle, Main.jungleBackStyle, Main.hellBackStyle);
			try
			{
				// 原版两条绘制路径分别用半屏高和半屏宽采样海岸，统一校正到镜头列。
				_caveSample = ((int)(Main.screenPosition.X + Main.screenHeight / 2) / EntityTilePixels,
					(int)(Main.screenPosition.X + Main.screenWidth / 2) / EntityTilePixels, source.LocalY, source.LocalX);
				Main.caveBackStyle = styles.Caves;
				(Main.iceBackStyle, Main.jungleBackStyle, Main.hellBackStyle) = (styles.Ice, styles.Jungle, styles.Hell);
				orig(self);
			}
			finally
			{
				_caveSample = previous;
				Main.caveBackStyle = caves;
				(Main.iceBackStyle, Main.jungleBackStyle, Main.hellBackStyle) = (ice, jungle, hell);
			}
		}
	}

	private bool GetBiomeTreeFoliage(On_WorldGen.orig_GetCommonTreeFoliageData orig, int i, int j, int xoffset,
		ref int treeFrame, ref int treeStyle, out int floorY, out int topTextureFrameWidth, out int topTextureFrameHeight)
	{
		int x = i + xoffset;
		BiomeVisuals? styles = UseRuntimeCoast ? VisualsAt(x) : null;
		bool result;
		if (styles == null)
			result = orig(i, j, xoffset, ref treeFrame, ref treeStyle, out floorY, out topTextureFrameWidth, out topTextureFrameHeight);
		else
		{
			lock (_visualEdits)
			{
				TreeTopsInfo tops = WorldGen.TreeTops;
				int[] trees = Main.treeStyle;
				try
				{
					Main.treeStyle = styles.Trees;
					WorldGen.TreeTops = styles.Tops;
					result = orig(i, j, xoffset, ref treeFrame, ref treeStyle, out floorY, out topTextureFrameWidth, out topTextureFrameHeight);
				}
				finally
				{
					WorldGen.TreeTops = tops;
					Main.treeStyle = trees;
				}
			}
		}
		return result;
	}

	private void RandomizeBiomeTree(On_TreeTopsInfo.orig_RandomizeTreeStyleBasedOnWorldPosition orig, TreeTopsInfo self,
		UnifiedRandom random, Vector2 position)
	{
		int x = (int)Math.Floor(position.X / EntityTilePixels);
		if (self != WorldGen.TreeTops || !UseRuntimeCoast)
			orig(self, random, position);
		else if (!UsesRemoteWindowState && VisualsAt(x) is BiomeVisuals styles)
		{
			// 原版仍从落点下方的图格决定 area。它会在随机方法内发 WorldData，不能临时改全局树冠或分界。
			BiomeVisuals? previous = _treeGlobe;
			_treeGlobe = styles;
			try
			{
				orig(self, random, position);
			}
			finally
			{
				_treeGlobe = previous;
			}
		}
	}

	private void RandomizeBiomeTreeArea(On_TreeTopsInfo.orig_RandomizeTreeStyle orig, TreeTopsInfo self, UnifiedRandom random, int areaId)
	{
		if (_treeGlobe is BiomeVisuals styles && self == WorldGen.TreeTops)
		{
			int area = areaId is >= Area.Forest1 and <= Area.Forest4 ? Area.Forest1 : areaId;
			orig(styles.Tops, random, area);
			lock (_visualEdits) _visualEdits[styles.Source] = styles.CaptureEdits();
		}
		else
			orig(self, random, areaId);
	}

	// 世界仪内部更新缓存时才允许闪光。进入和退出投影不属于玩家改动。
	private void PrimeBackgroundCache()
	{
		bool previous = _primingBackgrounds;
		_primingBackgrounds = true;
		try
		{
			WorldGen.BackgroundsCache.UpdateCache();
		}
		finally
		{
			_primingBackgrounds = previous;
		}
	}

	private void FlashBiomeBackground(On_BackgroundChangeFlashInfo.orig_ValueChanged orig, BackgroundChangeFlashInfo self, int areaId)
	{
		if (!_primingBackgrounds || self != WorldGen.BackgroundsCache) orig(self, areaId);
	}

	private void RandomizeBiomeBackground(On_WorldGen.orig_RandomizeBackgroundBasedOnPlayer orig, UnifiedRandom random, Player player)
	{
		int x = (int)Math.Floor(player.Center.X / EntityTilePixels);
		if (!UseRuntimeCoast)
			orig(random, player);
		else if (!UsesRemoteWindowState && VisualsAt(x) is BiomeVisuals styles)
		{
			lock (_visualEdits)
			{
				Span<int> saved = stackalloc int[Area.Count];
				BiomeVisuals.CaptureSurface(saved);
				int[] bounds = Main.treeX;
				try
				{
					Main.treeX = ForestBounds;
					BiomeVisuals.ApplySurface(styles.Surface);
					PrimeBackgroundCache();
					orig(random, player);
					BiomeVisuals.CaptureSurface(styles.Surface);
					_visualEdits[styles.Source] = styles.CaptureEdits();
				}
				finally
				{
					Main.treeX = bounds;
					BiomeVisuals.ApplySurface(saved);
					PrimeBackgroundCache();
				}
			}
		}
	}
}
