using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.GameContent;
using Terraria.ModLoader;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldMapSystem
{
	// 原版虫洞命中框半径为 14 UI 像素。所有贴边标记使用同一份可放置中心范围。
	private const int MapMarkerRadius = 14;
	private Rectangle _fullscreenContent;
	private Rectangle _mapMarkerBounds;
	private Rectangle _savedFullscreenScissor;
	private RasterizerState? _fullscreenRasterizer;
	private bool _fullscreenClipped;
	private Point _savedFullscreenMouse;
	private bool _fullscreenMouseMasked;

	private delegate void AlignMapOrigin(ref float x, ref float y);
	private delegate void PositionParchment(ref int left, int top, int width, int height);

	private bool PatchFullscreenParchment(ILContext il)
	{
		ILCursor cursor = new(il);
		int originX = 0, originY = 0, left = 0, top = 0, width = 0, height = 0;
		ILLabel? skipPing = null;
		bool found = cursor.TryGotoNext(MoveType.After, i => i.MatchCall<Main>("DrawMapFullscreenBackground"));
		Instruction? origin = cursor.Next;
		found = found && cursor.TryGotoNext(MoveType.After, i => i.MatchLdloc(out originX),
			i => i.MatchLdsfld<Main>(nameof(Main.mapFullscreenScale)), i => i.MatchLdcR4(MapDrawStart),
			i => i.MatchMul(), i => i.MatchAdd(), i => i.MatchConvI4(), i => i.MatchStloc(out left),
			i => i.MatchLdloc(out originY), i => i.MatchLdsfld<Main>(nameof(Main.mapFullscreenScale)),
			i => i.MatchLdcR4(MapDrawStart), i => i.MatchMul(), i => i.MatchAdd(), i => i.MatchConvI4(), i => i.MatchStloc(out top)) &&
			cursor.TryGotoNext(MoveType.Before, i => i.MatchLdloca(out _), i => i.MatchLdloc(left), i => i.MatchLdloc(top),
				i => i.MatchLdloc(out width), i => i.MatchLdloc(out height), i => i.MatchCall<Rectangle>(".ctor"),
				i => i.MatchLdsfld<Main>(nameof(Main.spriteBatch)), i => i.MatchLdsfld(typeof(TextureAssets), nameof(TextureAssets.Map)));
		Instruction? body = cursor.Next;
		found = found && cursor.TryGotoNext(MoveType.Before, i => i.MatchLdsfld<Main>(nameof(Main.mouseLeft)),
			i => i.MatchBrfalse(out skipPing), i => i.MatchLdsfld<Main>(nameof(Main.mouseLeftRelease)),
			i => i.MatchBrfalse(out ILLabel end) && end.Target == skipPing!.Target);
		Instruction? ping = cursor.Next;
		found = found && cursor.TryGotoNext(MoveType.Before, i => i.MatchLdsfld<Main>(nameof(Main.spriteBatch)),
			i => i.MatchLdcI4(0), i => i.MatchLdsfld<BlendState>(nameof(BlendState.AlphaBlend)), i => i.MatchLdsfld<Main>("SamplerStateForCursor"));
		Instruction? endContent = cursor.Next;
		found = found && cursor.TryGotoNext(MoveType.Before, i => i.MatchCall(typeof(SystemLoader), "PostDrawFullscreenMap"));
		Instruction? overlays = cursor.Next;
		if (found)
		{
			PatchParchmentBatches(il, ping!, endContent!);
			cursor.Goto(origin, MoveType.AfterLabel);
			cursor.Emit(OpCodes.Ldloca, il.Body.Variables[originX]);
			cursor.Emit(OpCodes.Ldloca, il.Body.Variables[originY]);
			cursor.EmitDelegate<AlignMapOrigin>((ref float x, ref float y) =>
			{
				if (_followFullscreenPlayer)
				{
					// 只对最终屏幕平移取整；逻辑相机保留小数，否则低缩放拖动会丢失位移。
					x = MathF.Round(x);
					y = MathF.Round(y);
					_fullscreenDrawOrigin = new Vector2(x, y);
					float headX = _fullscreenScreenSize.X / 2 - _fullscreenPanX * Main.mapFullscreenScale;
					float headY = y + (Main.LocalPlayer.Center.Y / TileSize - MapDrawStart) * Main.mapFullscreenScale;
					_fullscreenPlayerScreen = new Vector2(MathF.Round(headX), MathF.Round(headY));
				}
			});
			cursor.Goto(body, MoveType.AfterLabel);
			cursor.Emit(OpCodes.Ldloca, il.Body.Variables[left]);
			cursor.Emit(OpCodes.Ldloc, il.Body.Variables[top]);
			cursor.Emit(OpCodes.Ldloc, il.Body.Variables[width]);
			cursor.Emit(OpCodes.Ldloc, il.Body.Variables[height]);
			cursor.EmitDelegate<PositionParchment>((ref int x, int y, int w, int h) =>
			{
				if (_followFullscreenPlayer)
				{
					// 两个卷轴与原版纸身共用此原点，保留缩放后的整数尺寸。
					x = (int)MathF.Round(_fullscreenPlayerScreen.X - w * 0.5f);
					_fullscreenContent = Rectangle.Intersect(new Rectangle(x, y, w, h), new Rectangle(0, 0, _fullscreenScreenSize.X, _fullscreenScreenSize.Y));
				}
			});
			cursor.Goto(ping, MoveType.AfterLabel);
			cursor.EmitDelegate<Func<bool>>(BeginFullscreenContent);
			cursor.Emit(OpCodes.Brtrue, skipPing!);
			cursor.Goto(endContent, MoveType.AfterLabel);
			cursor.EmitDelegate<Action>(() =>
			{
				RestoreFullscreenContent();
				// 关闭按钮属于屏幕 UI，在羊皮纸之外也应接收首次左击。
				if (_leftPressForControls)
				{
					_mapLeft.Restore(false);
					_mapLeft.Present(false, true);
				}
			});
			cursor.Goto(overlays, MoveType.AfterLabel);
			cursor.EmitDelegate<Action>(() =>
			{
				// 晶塔、虫洞或关闭按钮已处理本次点击时，不再向后续地图回调投放。
				if (_followFullscreenPlayer && !Main.mapFullscreen)
				{
					_mapLeft.Restore(false);
					_mapRight.Restore(true);
					_mapLeft.Present(false, false);
					_mapRight.Present(true, false);
					_fullscreenClickActive = false;
				}
			});
		}
		return found;
	}

	private bool BeginFullscreenContent()
	{
		if (_followFullscreenPlayer)
		{
			// 原版在此之前已处理拖拽。地图图层与随后所有全屏地图回调共用同一次按下。
			bool sameWindow = ReferenceEquals(_clickWindow, _fullscreenWindow);
			bool left = sameWindow && _mapLeft.Pending && Main.mouseLeft;
			bool right = sameWindow && _mapRight.Pending && Main.mouseRight;
			// 原版在未缩放坐标中画头像，附加文字在 UI 坐标中绘制；共同使用纸身与屏幕的交集。
			_mapMarkers.Clear();
			int leftEdge = (int)MathF.Ceiling(_fullscreenContent.Left / Main.UIScale);
			int topEdge = (int)MathF.Ceiling(_fullscreenContent.Top / Main.UIScale);
			_teamMapBounds = new Rectangle(leftEdge, topEdge, (int)(_fullscreenContent.Right / Main.UIScale) - leftEdge,
				(int)(_fullscreenContent.Bottom / Main.UIScale) - topEdge);
			_mapMarkerBounds = _teamMapBounds;
			_mapMarkerBounds.Inflate(-MapMarkerRadius, -MapMarkerRadius);
			bool pylon = PrepareEdgePylons(left, right);
			bool onMap = !pylon && (left || right) && TryGetFullscreenMapTile(Main.MouseScreen, out _);
			_mapLeft.Pending = false;
			_mapRight.Pending = false;
			_mapLeft.Present(false, left && onMap);
			_mapRight.Present(true, right && onMap);
			_leftPressForControls = left && !pylon && !onMap;
			_fullscreenClickActive = onMap;
		}
		if (_followFullscreenPlayer && (_fullscreenContent.Width != _fullscreenScreenSize.X || _fullscreenContent.Height != _fullscreenScreenSize.Y))
		{
			SpriteBatch batch = Main.spriteBatch;
			batch.End();
			GraphicsDevice graphics = batch.GraphicsDevice;
			_savedFullscreenScissor = graphics.ScissorRectangle;
			Rectangle clip = _fullscreenContent;
			clip.Offset(graphics.Viewport.X, graphics.Viewport.Y);
			_fullscreenRasterizer ??= new RasterizerState { CullMode = CullMode.CullCounterClockwiseFace, ScissorTestEnable = true };
			graphics.ScissorRectangle = clip;
			_fullscreenClipped = true;
			batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, _fullscreenRasterizer);
			_savedFullscreenMouse = new Point(Main.mouseX, Main.mouseY);
			_fullscreenMouseMasked = !_fullscreenContent.Contains(_savedFullscreenMouse);
			if (_fullscreenMouseMasked)
			{
				Main.mouseX = -Main.screenWidth - 1;
				Main.mouseY = -Main.screenHeight - 1;
			}
		}
		return _fullscreenMouseMasked;
	}

	private void RestoreFullscreenContent()
	{
		if (_fullscreenClipped)
		{
			Main.spriteBatch.GraphicsDevice.ScissorRectangle = _savedFullscreenScissor;
			_fullscreenClipped = false;
		}
		if (_fullscreenMouseMasked)
		{
			Main.mouseX = _savedFullscreenMouse.X;
			Main.mouseY = _savedFullscreenMouse.Y;
			_fullscreenMouseMasked = false;
		}
	}

	private void PatchParchmentBatches(ILContext il, Instruction first, Instruction end)
	{
		ILCursor cursor = new(il);
		List<Instruction> batches = new();
		for (Instruction instruction = first; instruction != end; instruction = instruction.Next)
		{
			if (instruction.MatchLdsfld<RasterizerState>(nameof(RasterizerState.CullCounterClockwise)) ||
				instruction.MatchCallvirt(out MethodReference begin) && begin.DeclaringType.FullName == typeof(SpriteBatch).FullName &&
				begin.Name == nameof(SpriteBatch.Begin) && begin.Parameters.Count <= 2)
				batches.Add(instruction);
		}
		foreach (Instruction instruction in batches)
		{
			if (instruction.MatchLdsfld<RasterizerState>(nameof(RasterizerState.CullCounterClockwise)))
			{
				cursor.Goto(instruction, MoveType.After);
				cursor.EmitDelegate<Func<RasterizerState, RasterizerState>>(state => _fullscreenClipped ? _fullscreenRasterizer! : state);
				continue;
			}
			cursor.Goto(instruction, MoveType.Before);
			MethodReference method = (MethodReference)instruction.Operand;
			cursor.Remove();
			if (method.Parameters.Count == 0)
			{
				cursor.EmitDelegate<Action<SpriteBatch>>(batch =>
				{
					if (_fullscreenClipped) batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, _fullscreenRasterizer);
					else batch.Begin();
				});
			}
			else
			{
				cursor.EmitDelegate<Action<SpriteBatch, SpriteSortMode, BlendState>>((batch, sort, blend) =>
				{
					if (_fullscreenClipped) batch.Begin(sort, blend, SamplerState.LinearClamp, DepthStencilState.None, _fullscreenRasterizer);
					else batch.Begin(sort, blend);
				});
			}
		}
	}
}
