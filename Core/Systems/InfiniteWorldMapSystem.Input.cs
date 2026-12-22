using Terraria;
using Terraria.GameInput;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldMapSystem
{
	private ActiveWindow? _clickWindow;
	private MapClickButton _mapLeft;
	private MapClickButton _mapRight;
	private bool _leftPressForControls;
	private bool _fullscreenClickActive;

	// 只在 DrawMap 的交互区段投放点击；不改原版拖拽读取的持续按住状态，也不改释放锁存。
	private struct MapClickButton
	{
		internal bool Pending;
		private bool _hiddenHeld;
		private bool _hiddenCurrent;
		private bool _changedEdge;
		private bool _originalEdge;

		internal void Present(bool right, bool pressed)
		{
			TriggersSet current = PlayerInput.Triggers.Current;
			TriggersSet edge = PlayerInput.Triggers.JustPressed;
			_originalEdge = right ? edge.MouseRight : edge.MouseLeft;
			_changedEdge = _originalEdge != pressed;
			_hiddenHeld = !pressed && (right ? Main.mouseRight : Main.mouseLeft);
			_hiddenCurrent = !pressed && (right ? current.MouseRight : current.MouseLeft);
			if (right)
			{
				if (_hiddenHeld) Main.mouseRight = false;
				if (_hiddenCurrent) current.MouseRight = false;
				if (_changedEdge) edge.MouseRight = pressed;
			}
			else
			{
				if (_hiddenHeld) Main.mouseLeft = false;
				if (_hiddenCurrent) current.MouseLeft = false;
				if (_changedEdge) edge.MouseLeft = pressed;
			}
		}

		internal void Restore(bool right)
		{
			if (right)
			{
				if (_hiddenHeld) Main.mouseRight = true;
				if (_hiddenCurrent) PlayerInput.Triggers.Current.MouseRight = true;
				if (_changedEdge) PlayerInput.Triggers.JustPressed.MouseRight = _originalEdge;
			}
			else
			{
				if (_hiddenHeld) Main.mouseLeft = true;
				if (_hiddenCurrent) PlayerInput.Triggers.Current.MouseLeft = true;
				if (_changedEdge) PlayerInput.Triggers.JustPressed.MouseLeft = _originalEdge;
			}
			_hiddenHeld = false;
			_hiddenCurrent = false;
			_changedEdge = false;
		}
	}

	public override void PostUpdateInput()
	{
		if (!Main.mapFullscreen || !Main.mouseLeft && !Main.mouseRight)
		{
			_clickWindow = null;
			_mapLeft.Pending = false;
			_mapRight.Pending = false;
		}
		else if (!Main.dedServ && _fullscreenPatchReady)
		{
			_mapLeft.Pending &= Main.mouseLeft;
			_mapRight.Pending &= Main.mouseRight;
			bool left = PlayerInput.Triggers.JustPressed.MouseLeft;
			bool right = PlayerInput.Triggers.JustPressed.MouseRight;
			if ((left || right) && ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window))
			{
				_mapLeft.Pending = left || _mapLeft.Pending && ReferenceEquals(_clickWindow, window);
				_mapRight.Pending = right || _mapRight.Pending && ReferenceEquals(_clickWindow, window);
				_clickWindow = window;
			}
		}
	}
}
