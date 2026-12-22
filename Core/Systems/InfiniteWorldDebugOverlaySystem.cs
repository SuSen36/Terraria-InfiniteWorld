using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.UI;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// 接入原版 F7 诊断显示流程，并在无限世界中追加窗口、chunk 与阈值调试叠加层。
/// 文本信息复用原版 Debug Stuff 的 UI 槽位，世界可视化则挂到世界渲染层。
/// 在原版诊断显示开启时按一次 F7+C 可切换本模组叠加层。
/// </summary>
public sealed class InfiniteWorldDebugOverlaySystem : ModSystem
{
	private const string DebugStuffLayerName = "Vanilla: Debug Stuff";
	private const int TileSize = 16;
	private const int ChunkLineThickness = 2;
	private const int TextLeft = 20;
	private const int TextTop = 616;
	private const int TextLineHeight = 16;
	private static bool _overlayEnabled;

	public override void Load()
	{
		_overlayEnabled = false;
	}

	public override void Unload()
	{
		_overlayEnabled = false;
	}

	public override void PostUpdateInput()
	{
		if (Main.dedServ || Main.gameMenu || Main.drawingPlayerChat || Main.editSign || Main.editChest)
		{
			return;
		}

		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.IsInfiniteWorld)
		{
			_overlayEnabled = false;
			return;
		}

		bool f7Down = Main.keyState.IsKeyDown(Keys.F7);
		bool cDown = Main.keyState.IsKeyDown(Keys.C);
		if (!f7Down || !cDown)
		{
			return;
		}

		bool f7WasDown = Main.oldKeyState.IsKeyDown(Keys.F7);
		bool cWasDown = Main.oldKeyState.IsKeyDown(Keys.C);
		if (f7WasDown && cWasDown)
		{
			return;
		}

		_overlayEnabled = !_overlayEnabled;
	}

	public override void PostDrawTiles()
	{
		if (!ShouldDrawOverlay())
		{
			return;
		}

		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.TryGetDebugViewSnapshot(out var window, out var activeChunks, out int chunkWidth, out int chunkHeight, out int recenterThresholdTiles))
		{
			return;
		}

		DrawWorldOverlay(window, activeChunks, chunkWidth, chunkHeight, recenterThresholdTiles);
	}

	public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
	{
		int insertIndex = layers.FindIndex(layer => layer.Name == DebugStuffLayerName);
		if (insertIndex < 0)
		{
			return;
		}

		layers.Insert(insertIndex + 1, new LegacyGameInterfaceLayer(
			"TerrariaInfiniteWorld: Debug Stuff",
			DrawDebugInterfaceLayer,
			InterfaceScaleType.UI));
	}

	internal static bool ShouldDrawOverlay()
	{
		if (!ModContent.GetInstance<InfiniteWorldSystem>().IsInfiniteWorld)
		{
			return false;
		}

		if (Main.dedServ || Main.gameMenu || !Main.drawDiag || !_overlayEnabled)
		{
			return false;
		}

		if (Main.drawingPlayerChat || Main.editSign || Main.editChest)
		{
			return false;
		}

		return true;
	}

	private static void DrawWorldOverlay(ActiveWindow window, ChunkCoord[] activeChunks, int chunkWidth, int chunkHeight, int recenterThresholdTiles)
	{
		Texture2D pixel = TextureAssets.MagicPixel.Value;
		Main.spriteBatch.Begin(
			SpriteSortMode.Deferred,
			BlendState.AlphaBlend,
			SamplerState.PointClamp,
			DepthStencilState.None,
			Main.Rasterizer,
			null,
			Main.Transform);
		DrawChunkGrid(pixel, window, activeChunks, chunkWidth, chunkHeight, recenterThresholdTiles);
		Main.spriteBatch.End();
	}

	private static bool ShouldAppendDebugText()
	{
		if (!ShouldDrawOverlay() || Main.mapFullscreen)
		{
			return false;
		}

		return true;
	}

	private static bool DrawDebugInterfaceLayer()
	{
		if (!ShouldAppendDebugText())
		{
			return true;
		}

		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!system.TryGetDebugViewSnapshot(out var window, out _, out int chunkWidth, out int chunkHeight, out int recenterThresholdTiles))
		{
			return true;
		}

		DrawDebugText(system, window, chunkWidth, chunkHeight, recenterThresholdTiles);
		return true;
	}

	private static void DrawChunkGrid(Texture2D pixel, ActiveWindow window, ChunkCoord[] activeChunks, int chunkWidth, int chunkHeight, int recenterThresholdTiles)
	{
		int leftThresholdLocalX = recenterThresholdTiles;
		int rightThresholdLocalX = window.Width - recenterThresholdTiles;
		Color thresholdColor = new(255, 215, 0, 220);
		for (int i = 0; i < activeChunks.Length; i++)
		{
			ChunkCoord coord = activeChunks[i];
			long globalStartX = coord.X * chunkWidth;
			int localStartX = window.ToLocalX(globalStartX);
			int localStartY = coord.Y * chunkHeight;
			int localEndX = localStartX + chunkWidth;
			int localEndY = localStartY + chunkHeight;
			int clippedLeft = Math.Max(0, localStartX);
			int clippedTop = Math.Max(0, localStartY);
			int clippedRight = Math.Min(window.Width, localEndX);
			int clippedBottom = Math.Min(window.Height, localEndY);
			if (clippedLeft >= clippedRight || clippedTop >= clippedBottom)
			{
				continue;
			}

			int left = clippedLeft * TileSize;
			int top = clippedTop * TileSize;
			int width = (clippedRight - clippedLeft) * TileSize;
			int height = (clippedBottom - clippedTop) * TileSize;
			Color leftColor = (localStartX == leftThresholdLocalX || localStartX == rightThresholdLocalX) ? thresholdColor : Color.White;
			Color rightColor = (localEndX == leftThresholdLocalX || localEndX == rightThresholdLocalX) ? thresholdColor : Color.White;
			Vector2 topLeft = new(left, top);
			Main.spriteBatch.Draw(pixel, topLeft - Main.screenPosition, new Rectangle(0, 0, width, ChunkLineThickness), Color.White);
			Main.spriteBatch.Draw(pixel, topLeft - Main.screenPosition, new Rectangle(0, 0, ChunkLineThickness, height), leftColor);
			Main.spriteBatch.Draw(pixel, new Vector2(left, top + height - ChunkLineThickness) - Main.screenPosition, new Rectangle(0, 0, width, ChunkLineThickness), Color.White);
			Main.spriteBatch.Draw(pixel, new Vector2(left + width - ChunkLineThickness, top) - Main.screenPosition, new Rectangle(0, 0, ChunkLineThickness, height), rightColor);
		}
	}

	private static void DrawDebugText(InfiniteWorldSystem system, ActiveWindow window, int chunkWidth, int chunkHeight, int recenterThresholdTiles)
	{
		string originText = "originX: n/a";
		if (system.TryGetWindowOrigin(out long originX))
		{
			originText = $"originX: {originX}";
		}

		string globalText = "globalX: n/a";
		string chunkText = "currentChunk: n/a";
		string thresholdText = "thresholdX: n/a / n/a";
		string closeText = Language.GetTextValue("tModLoader.PressXToClose", "F7+C");
		float thresholdTextTop = TextTop + TextLineHeight * 3;
		float closeTextTop = thresholdTextTop + TextLineHeight * 2;
		string leftThresholdValue = "n/a";
		if (recenterThresholdTiles >= 0 && recenterThresholdTiles < window.Width)
		{
			leftThresholdValue = window.ToGlobalX(recenterThresholdTiles).ToString();
		}

		int rightThresholdLocalX = window.Width - recenterThresholdTiles;
		string rightThresholdValue = "n/a";
		if (rightThresholdLocalX >= 0 && rightThresholdLocalX < window.Width)
		{
			rightThresholdValue = window.ToGlobalX(rightThresholdLocalX).ToString();
		}
		thresholdText = $"thresholdX: {leftThresholdValue} / {rightThresholdValue}";

		Player player = Main.LocalPlayer;
		if (player != null && system.TryCapturePlayerPosition(player, out double globalPixelX, out float pixelY))
		{
			double playerCenterGlobalPixelX = globalPixelX + player.width * 0.5d;
			float playerCenterPixelY = pixelY + player.height * 0.5f;
			long globalTileX = (long)Math.Floor(playerCenterGlobalPixelX / TileSize);
			int tileY = (int)Math.Floor(playerCenterPixelY / TileSize);
			long chunkX = ChunkGeometry.FloorDiv(globalTileX, chunkWidth);
			int chunkY = ChunkGeometry.FloorDiv(tileY, chunkHeight);
			globalText = $"globalX: {globalTileX}";
			chunkText = $"currentChunk: ({chunkX}, {chunkY})";
		}

		DynamicSpriteFontExtensionMethods.DrawString(Main.spriteBatch, FontAssets.MouseText.Value, originText, new Vector2(TextLeft, TextTop), Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
		DynamicSpriteFontExtensionMethods.DrawString(Main.spriteBatch, FontAssets.MouseText.Value, globalText, new Vector2(TextLeft, TextTop + TextLineHeight), Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
		DynamicSpriteFontExtensionMethods.DrawString(Main.spriteBatch, FontAssets.MouseText.Value, chunkText, new Vector2(TextLeft, TextTop + TextLineHeight * 2), Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
		DynamicSpriteFontExtensionMethods.DrawString(Main.spriteBatch, FontAssets.MouseText.Value, thresholdText, new Vector2(TextLeft, thresholdTextTop), Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
		DynamicSpriteFontExtensionMethods.DrawString(Main.spriteBatch, FontAssets.MouseText.Value, closeText, new Vector2(TextLeft, closeTextTop), Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
	}
}
