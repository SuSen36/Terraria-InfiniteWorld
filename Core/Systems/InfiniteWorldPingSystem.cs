using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.Map;
using Terraria.ModLoader;
using Terraria.UI;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

/// <summary>
/// 保持原版 Ping 的临时生命周期和图标动画，但将 X 坐标存为不随活动窗口移动的全局 tile 坐标。
/// </summary>
public sealed class InfiniteWorldPingSystem : ModSystem
{
	private const int MaxPings = 100;
	private const double PingDurationSeconds = 15d;
	private const double PingFrameRate = 10d;
	private const double DuplicatePingWindowSeconds = 0.5d;

	private readonly List<GlobalPing> _pings = new();
	private double _lastGlobalPingX;
	private float _lastPingY;
	private DateTime _lastPingCreatedAt;

	public override void Load()
	{
		On_Main.TriggerPing += TriggerPingDetour;
		On_PingMapLayer.Draw += PingMapLayerDrawDetour;
	}

	public override void Unload()
	{
		On_Main.TriggerPing -= TriggerPingDetour;
		On_PingMapLayer.Draw -= PingMapLayerDrawDetour;
	}

	public override void ClearWorld()
	{
		_pings.Clear();
		_lastPingCreatedAt = default;
	}

	/// <summary>
	/// 接收全局 Ping 真值。组合地图视图会重复触发原版输入路径，因此同坐标的半秒内重复写入只保留一次。
	/// </summary>
	internal void ReceiveGlobalPing(double globalTileX, float tileY)
	{
		DateTime now = DateTime.Now;
		if (globalTileX == _lastGlobalPingX
			&& tileY == _lastPingY
			&& (now - _lastPingCreatedAt).TotalSeconds <= DuplicatePingWindowSeconds)
		{
			return;
		}

		if (_pings.Count == MaxPings)
		{
			return;
		}

		_lastGlobalPingX = globalTileX;
		_lastPingY = tileY;
		_lastPingCreatedAt = now;
		_pings.Add(new GlobalPing(globalTileX, tileY, now));
	}

	private static void TriggerPingDetour(On_Main.orig_TriggerPing orig, Vector2 localTilePosition)
	{
		InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!world.TryGetCurrentLayout(out ActiveWindow window))
		{
			orig(localTilePosition);
			return;
		}

		int localX = (int)Math.Floor(localTilePosition.X);
		if (!window.ContainsLocal(localX, (int)Math.Floor(localTilePosition.Y)))
			return;

		double globalTileX = window.ToGlobalX(localX) + ((double)localTilePosition.X - localX);
		InfiniteWorldPingSystem system = ModContent.GetInstance<InfiniteWorldPingSystem>();
		system.ReceiveGlobalPing(globalTileX, localTilePosition.Y);
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			InfiniteWorldNet.SendGlobalPingRequest(globalTileX, localTilePosition.Y);
		}
	}

	private void PingMapLayerDrawDetour(On_PingMapLayer.orig_Draw orig, PingMapLayer self, ref MapOverlayDrawContext context, ref string text)
	{
		InfiniteWorldSystem world = ModContent.GetInstance<InfiniteWorldSystem>();
		if (!world.TryGetCurrentLayout(out ActiveWindow window))
		{
			orig(self, ref context, ref text);
			return;
		}

		SpriteFrame frame = new(1, 5);
		DateTime now = DateTime.Now;
		for (int index = _pings.Count - 1; index >= 0; index--)
		{
			GlobalPing ping = _pings[index];
			double elapsedSeconds = (now - ping.CreatedAt).TotalSeconds;
			if (elapsedSeconds > PingDurationSeconds)
			{
				_pings.RemoveAt(index);
				continue;
			}

			long globalX = (long)Math.Floor(ping.GlobalTileX);
			if (!window.ContainsGlobal(globalX, (int)Math.Floor(ping.TileY)))
				continue;

			frame.CurrentRow = (byte)((int)(elapsedSeconds * PingFrameRate) % frame.RowCount);
			// 原版 MapOverlayDrawContext 仍使用当前窗口 local tile X，故仅在绘制边界投影
			context.Draw(TextureAssets.MapPing.Value, new Vector2((float)(window.ToLocalX(globalX) + (ping.GlobalTileX - globalX)), ping.TileY), frame, Alignment.Center);
		}
	}

	private readonly record struct GlobalPing(double GlobalTileX, float TileY, DateTime CreatedAt);
}
