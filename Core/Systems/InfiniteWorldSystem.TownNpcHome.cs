using System;
using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private delegate void SendDataOrig(int msgType, int remoteClient, int ignoreClient, NetworkText text, int number, float number2, float number3, float number4, int number5, int number6, int number7);
	private delegate void SendDataHook(SendDataOrig orig, int msgType, int remoteClient, int ignoreClient, NetworkText text, int number, float number2, float number3, float number4, int number5, int number6, int number7);
	private delegate void GetDataOrig(MessageBuffer self, int start, int length, out int messageType);
	private delegate void GetDataHook(GetDataOrig orig, MessageBuffer self, int start, int length, out int messageType);
	
	private void RegisterTownNpcHomeHooks()
	{
		MethodInfo sendData = typeof(NetMessage).GetMethod(nameof(NetMessage.SendData), BindingFlags.Public | BindingFlags.Static);
		if (sendData != null)
		{
			MonoModHooks.Add(sendData, new SendDataHook(SendDataDetour));
		}

		MethodInfo getData = typeof(MessageBuffer).GetMethod(nameof(MessageBuffer.GetData), BindingFlags.Public | BindingFlags.Instance);
		if (getData != null)
		{
			MonoModHooks.Add(getData, new GetDataHook(GetDataDetour));
		}
	}

	private static void SendDataDetour(SendDataOrig orig, int msgType, int remoteClient, int ignoreClient, NetworkText text, int number, float number2, float number3, float number4, int number5, int number6, int number7)
	{
		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (msgType == MessageID.NPCHome && Main.netMode == NetmodeID.Server && system.IsInfiniteWorld && number >= 0 && number < Main.maxNPCs)
		{
			NPC npc = Main.npc[number];
			if (npc != null && npc.active && npc.townNPC && npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome home) && system.TryGetWindowState(out InfiniteWorldWindowSyncState state, refreshBoundaryCoverage: false))
			{
				home.EnsureInitializedFromCurrentLocal(npc, state.Layout!);
				if (home.TryGetTruth(out bool homeless, out long homeGlobalX, out int homeTileY))
				{
					short localHomeX = -1;
					short localHomeY = -1;
					byte householdStatus = 1;
					if (!homeless)
					{
						householdStatus = 2;
						if (state.Layout!.ContainsGlobal(homeGlobalX, homeTileY))
						{
							localHomeX = (short)state.Layout!.ToLocalX(homeGlobalX);
							localHomeY = (short)homeTileY;
						}
					}

					orig(msgType, remoteClient, ignoreClient, text, number, localHomeX, localHomeY, householdStatus, number5, number6, number7);
					if (!homeless && (localHomeX < 0 || localHomeY < 0))
					{
						InfiniteWorldNet.SendTownNpcHomeTruth(number, homeless, homeGlobalX, homeTileY, remoteClient, ignoreClient);
					}
					return;
				}
			}
		}

		orig(msgType, remoteClient, ignoreClient, text, number, number2, number3, number4, number5, number6, number7);
	}

	private static void GetDataDetour(GetDataOrig orig, MessageBuffer self, int start, int length, out int messageType)
	{
		orig(self, start, length, out messageType);

		InfiniteWorldSystem system = ModContent.GetInstance<InfiniteWorldSystem>();
		if (messageType != MessageID.NPCHome || Main.netMode != NetmodeID.MultiplayerClient || !system.IsInfiniteWorld)
		{
			return;
		}

		int npcId = BitConverter.ToInt16(self.readBuffer, start + 1);
		short localHomeX = BitConverter.ToInt16(self.readBuffer, start + 3);
		short localHomeY = BitConverter.ToInt16(self.readBuffer, start + 5);
		byte householdStatus = self.readBuffer[start + 7];
		if (npcId < 0 || npcId >= Main.maxNPCs)
		{
			return;
		}

		NPC npc = Main.npc[npcId];
		if (npc == null || !npc.active || !npc.townNPC || !npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome home) || !system.TryGetWindowState(out InfiniteWorldWindowSyncState state, refreshBoundaryCoverage: false))
		{
			return;
		}

		if (householdStatus == 1)
		{
			home.SetTruth(homeless: true, -1L, -1);
			home.ApplyCurrentProjection(npc, state);
			return;
		}

		if (householdStatus == 2 && state.Layout!.ContainsLocal(localHomeX, localHomeY))
		{
			home.SetTruth(homeless: false, state.Layout!.ToGlobalX(localHomeX), localHomeY);
			home.ApplyCurrentProjection(npc, state);
			return;
		}

		if (home.TryGetTruth(out _, out _, out _))
		{
			home.ApplyCurrentProjection(npc, state);
		}
	}

	internal void RefreshProjectedHomes()
	{
		if (!IsInfiniteWorld || !TryGetWindowState(out InfiniteWorldWindowSyncState state, refreshBoundaryCoverage: false))
		{
			return;
		}

		for (int i = 0; i < Main.npc.Length; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || !npc.townNPC || !npc.TryGetGlobalNPC(out InfiniteWorldTownNpcHome home))
			{
				continue;
			}

			home.ApplyCurrentProjection(npc, state);
		}
	}
}
