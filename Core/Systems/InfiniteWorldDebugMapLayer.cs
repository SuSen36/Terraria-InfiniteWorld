using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.Map;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed class InfiniteWorldDebugMapLayer : ModMapLayer
{
	private ActiveWindow? _layout;
	private readonly List<int> _vertical = new();
	private readonly List<int> _horizontal = new();
	private int _threshold;

	public override void Draw(ref MapOverlayDrawContext context, ref string text)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!InfiniteWorldDebugOverlaySystem.ShouldDrawOverlay() || !system.TryGetCurrentLayout(out ActiveWindow window))
			return;

		if (_layout != window && system.TryGetDebugViewSnapshot(out _, out _, out int width, out int height, out _threshold))
		{
			_layout = window;
			_vertical.Clear();
			_horizontal.Clear();
			for (int slot = 0; slot <= window.Columns.Length; slot++)
			{
				if ((slot > 0 && window.Columns[slot - 1].HasValue) || (slot < window.Columns.Length && window.Columns[slot].HasValue))
					_vertical.Add(slot * width);
			}
			for (int y = 0; y < window.Height; y += height)
				_horizontal.Add(y);
			_horizontal.Add(window.Height);
		}

		Vector2 origin = context.MapOffset - context.MapPosition * context.MapScale;
		Vector2 extent = origin + new Vector2(window.Width, window.Height) * context.MapScale;
		float half = Math.Max(1f, context.MapScale) * 0.5f;
		Rectangle clip = context.ClippingRectangle ?? new Rectangle(0, 0, Main.screenWidth, Main.screenHeight);
		Texture2D pixel = TextureAssets.MagicPixel.Value;
		foreach (int boundary in _vertical)
		{
			float x = origin.X + boundary * context.MapScale;
			Color color = boundary == _threshold || boundary == window.Width - _threshold ? new Color(255, 215, 0, 220) : Color.White;
			DrawLine(new Vector4(x - half, origin.Y, x + half, extent.Y), color);
		}
		foreach (int boundary in _horizontal)
		{
			float y = origin.Y + boundary * context.MapScale;
			DrawLine(new Vector4(origin.X, y - half, extent.X, y + half), Color.White);
		}

		// 整像素区域合并成矩形，仅边缘像素需要单独计算覆盖率。
		void DrawLine(Vector4 bounds, Color color)
		{
			float left = Math.Max(clip.Left, bounds.X);
			float top = Math.Max(clip.Top, bounds.Y);
			float right = Math.Min(clip.Right, bounds.Z);
			float bottom = Math.Min(clip.Bottom, bounds.W);
			if (left < right && top < bottom)
			{
				int endX = (int)Math.Ceiling(right);
				int endY = (int)Math.Ceiling(bottom);
				for (int x = (int)Math.Floor(left); x < endX;)
				{
					int w = x < left ? 1 : Math.Max(1, (int)right - x);
					float coverageX = Math.Min(right, x + w) - Math.Max(left, x);
					for (int y = (int)Math.Floor(top); y < endY;)
					{
						int h = y < top ? 1 : Math.Max(1, (int)bottom - y);
						float coverageY = Math.Min(bottom, y + h) - Math.Max(top, y);
						Main.spriteBatch.Draw(pixel, new Rectangle(x, y, w, h), color * ((coverageX / w) * (coverageY / h)));
						y += h;
					}
					x += w;
				}
			}
		}
	}
}
