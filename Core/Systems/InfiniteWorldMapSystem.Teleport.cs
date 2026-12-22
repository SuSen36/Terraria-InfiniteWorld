using System;
using System.Linq;
using System.Threading;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldMapSystem
{
	private const long MapTeleportReplyTimeoutMs = 5_000;

	private readonly record struct MapTeleportTarget(Vector2 Position, int Style, int ExtraInfo);
	private sealed record MapTeleportRequest(ActiveWindow Window, Player Player, MapTeleportTarget Target, long ExpiresAt);

	private MapTeleportRequest? _pendingMapTeleport;

	public override void OnWorldUnload() => Interlocked.Exchange(ref _pendingMapTeleport, null);

	private void OnPlayerTeleport(On_Player.orig_Teleport orig, Player player, Vector2 destination, int style, int extraInfo)
	{
		// 成功广播会先取走匹配记录；其他本机传送使旧请求失效，但仍照常执行。
		if (Volatile.Read(ref _pendingMapTeleport) != null && Main.netMode == NetmodeID.MultiplayerClient && player == Main.LocalPlayer)
			Interlocked.Exchange(ref _pendingMapTeleport, null);

		// 晶塔先关闭地图再传送，因此以本轮有效点击为准，而不是读取 mapFullscreen。
		bool fromMapClick = _fullscreenClickActive && Main.netMode == NetmodeID.SinglePlayer && player == Main.LocalPlayer;
		Vector2 previousPosition = player.position;
		orig(player, destination, style, extraInfo);
		if (fromMapClick && player.position != previousPosition &&
			ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out _))
		{
			Main.SetCameraLerp(0f, 0);
		}
	}

	private void OnPylonRequest(On_TeleportPylonsSystem.orig_RequestTeleportation orig, TeleportPylonsSystem self, TeleportPylonInfo info, Player player)
	{
		// 原版和 ModPylon 都可能先关图再请求。按本次点击跟踪，不依赖图层内部的调用位置。
		if (_fullscreenClickActive && Main.netMode == NetmodeID.MultiplayerClient && player == Main.LocalPlayer)
		{
			Vector2 destination = info.PositionInTiles.ToWorldCoordinates() - new Vector2(0f, player.HeightOffsetBoost);
			TrackMapTeleport(player, new MapTeleportTarget(destination, TeleportationStyleID.TeleportationPylon, (int)info.TypeOfPylon));
		}
		orig(self, info, player);
	}

	private void OnWormholeRequest(On_Player.orig_UnityTeleport orig, Player player, Vector2 position)
	{
		if (_fullscreenClickActive)
			TrackMapTeleport(player, new MapTeleportTarget(position, TeleportationStyleID.RecallPotion, 0));
		orig(player, position);
	}

	private void TrackMapTeleport(Player player, MapTeleportTarget target)
	{
		if (Main.netMode == NetmodeID.MultiplayerClient && player == Main.LocalPlayer &&
			ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window) && ReferenceEquals(_fullscreenWindow, window))
		{
			// 客户端可在网络线程处理回包。完整发布玩家、布局、目标和样式。
			Interlocked.Exchange(ref _pendingMapTeleport, new MapTeleportRequest(window, player, target,
				Environment.TickCount64 + MapTeleportReplyTimeoutMs));
		}
	}

	private void PatchMapTeleportResponse(ILContext il)
	{
		ILCursor cursor = new(il);
		ILLabel[]? cases = null;
		bool found = cursor.TryGotoNext(MoveType.Before, i => i.MatchSwitch(out cases) && cases.Length == 3 &&
			cases[0].Target!.MatchLdsfld<Main>(nameof(Main.player)) && cases[1].Target!.MatchLdsfld<Main>(nameof(Main.npc)) &&
			cases[2].Target!.MatchLdsfld<Main>(nameof(Main.player)));
		if (found)
		{
			// TeleportEntity 的分支 0 是成功广播，分支 1/2 分别是 NPC 和客户端虫洞请求。
			Instruction[] apply = il.Body.Instructions.Skip(il.Body.Instructions.IndexOf(cases![0].Target!))
				.Where(i => i.OpCode != OpCodes.Nop).Take(7).ToArray();
			Instruction action = il.Body.Instructions.Take(cursor.Index).Last(i => i.OpCode != OpCodes.Nop);
			if (apply.Length == 7 && apply[1].MatchLdloc(out int player) && apply[2].MatchLdelemRef() &&
				apply[3].MatchLdloc(out int position) && apply[4].MatchLdloc(out int style) && apply[5].MatchLdloc(out int extraInfo) &&
				apply[6].MatchCallvirt<Player>(nameof(Player.Teleport)) &&
				cursor.TryGotoPrev(MoveType.Before, i => i.MatchBrfalse(out ILLabel? branch) && branch!.Target == action) &&
				il.Body.Instructions.Take(cursor.Index).Last(i => i.OpCode != OpCodes.Nop).MatchLdloc(out int useCurrentPosition))
			{
				VariableDefinition match = new(il.Import(typeof(MapTeleportRequest)));
				il.Body.Variables.Add(match);
				cursor.Goto(apply[0], MoveType.AfterLabel);
				cursor.Emit(OpCodes.Ldloc, il.Body.Variables[player]);
				cursor.Emit(OpCodes.Ldloc, il.Body.Variables[position]);
				cursor.Emit(OpCodes.Ldloc, il.Body.Variables[style]);
				cursor.Emit(OpCodes.Ldloc, il.Body.Variables[extraInfo]);
				cursor.Emit(OpCodes.Ldloc, il.Body.Variables[useCurrentPosition]);
				cursor.EmitDelegate<Func<int, Vector2, int, int, int, MapTeleportRequest?>>(TakeMapTeleportResponse);
				cursor.Emit(OpCodes.Stloc, match);
				cursor.Goto(apply[6], MoveType.After);
				cursor.Emit(OpCodes.Ldloc, match);
				cursor.EmitDelegate<Action<MapTeleportRequest?>>(request =>
				{
					if (request != null && ModContent.GetInstance<InfiniteWorldSystem>().TryGetCurrentLayout(out ActiveWindow window) &&
						ReferenceEquals(request.Window, window) && request.Player.position == request.Target.Position)
					{
						Main.SetCameraLerp(0f, 0);
					}
				});
			}
			else
				found = false;
		}
		if (!found)
			Mod.Logger.Warn("Could not find the successful TeleportEntity branch. Multiplayer map camera transitions will be unchanged.");
	}

	private MapTeleportRequest? TakeMapTeleportResponse(int index, Vector2 target, int style, int extraInfo, int useCurrentPosition)
	{
		MapTeleportRequest? matched = null;
		if (Main.netMode == NetmodeID.MultiplayerClient && index == Main.myPlayer)
		{
			MapTeleportRequest? request = Interlocked.Exchange(ref _pendingMapTeleport, null);
			if (request != null && request.Player == Main.LocalPlayer && useCurrentPosition == 0 &&
				Environment.TickCount64 < request.ExpiresAt && request.Target == new MapTeleportTarget(target, style, extraInfo))
			{
				matched = request;
			}
		}
		return matched;
	}
}
