#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using TerrariaInfiniteWorld.Core.Chunks;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed partial class InfiniteWorldSystem
{
	private readonly record struct Resident(int Type, string GivenName, int Variation);
	private readonly record struct ResidentIcon(Resident Resident, int Head);
	private const int ResidentsPerPacket = 64;
	private readonly List<Resident> _storedResidents = new();
	private readonly List<Resident> _rosterBuffer = new();
	private readonly Dictionary<int, Resident> _residentsByType = new();
	private ActiveWindow? _rosterWindow;
	private Resident[] _townRoster = [];
	private Resident[]? _iconSource;
	private readonly List<ResidentIcon> _residentIcons = new();
	private readonly HashSet<int> _visibleHeads = new();

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_npcTypesThatAlreadyDrewAHead")]
	private static extern ref List<int> DrawnTypes(Main main);
	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_npcIndexWhoHoldsHeadIndex")]
	private static extern ref int[] HeadOwners(Main main);
	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "mH")]
	private static extern ref int EquipmentOffset(Main? main);
	[UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = "hidePVPIcons")]
	private static extern ref bool HideTeamIcons(Main? main);

	private static NPC? ResidentSample(TwldChunkStore.TownNpcSnapshot npc)
	{
		int id = npc.NetId;
		if (npc.Mod != "Terraria")
		{
			id = ModContent.TryFind(npc.Mod, npc.Name, out ModNPC modNpc) ? modNpc.Type : NPCID.None;
		}
		else if (id == NPCID.None && !NPCID.Search.TryGetId(npc.Name, out id))
			id = NPCID.None;
		return id != NPCID.None && ContentSamples.NpcsByNetId.TryGetValue(id, out NPC? sample) ? sample : null;
	}

	private void RefreshTownRoster(ActiveWindow window)
	{
		// 区块出窗前已完成捕获。入窗的旧快照不再有效，即使原 NPC 刚刚死亡或搬迁。
		if (_rosterWindow != window && _store is TwldChunkStore store)
		{
			List<TwldChunkStore.TownNpcSnapshot> snapshots = new();
			store.CopyStoredTownNpcs(null, snapshots);
			_storedResidents.Clear();
			foreach (TwldChunkStore.TownNpcSnapshot npc in snapshots)
			{
				if ((uint)npc.Position.Y >= window.Height || window.ContainsGlobal(npc.Position.X, npc.Position.Y) ||
					ResidentSample(npc) is not { townNPC: true } sample || sample.ModNPC?.TownNPCStayingHomeless == true) continue;
				_storedResidents.Add(new(sample.type, npc.GivenName, npc.Variation));
			}
			_rosterWindow = window;
		}

		// 同一服务器窗口中，远端玩家所在段的活体也未必已同步给本机。
		_residentsByType.Clear();
		for (int i = 0; i < Main.maxNPCs; i++)
		{
			NPC npc = Main.npc[i];
			if (!npc.active || !npc.townNPC || npc.ModNPC?.TownNPCStayingHomeless == true) continue;
			_residentsByType.TryAdd(npc.type, new(npc.type, npc.GivenName, npc.townNpcVariationIndex));
		}
		foreach (Resident resident in _storedResidents)
			_residentsByType.TryAdd(resident.Type, resident);

		// 回窗可能改变 NPC 槽位顺序，但不应因此重发名册。
		bool changed = _residentsByType.Count != _townRoster.Length;
		for (int i = 0; !changed && i < _townRoster.Length; i++)
		{
			Resident previous = _townRoster[i];
			changed = !_residentsByType.TryGetValue(previous.Type, out Resident current) || current != previous;
		}
		if (changed)
		{
			_townRoster = [.. _residentsByType.Values];
			if (Main.netMode == NetmodeID.Server) SendTownRoster(-1);
		}
	}

	internal void SendTownRoster(int recipient)
	{
		Resident[] residents = _townRoster;
		int offset = 0;
		do
		{
			int count = Math.Min(ResidentsPerPacket, residents.Length - offset);
			ModPacket packet = Mod.GetPacket();
			packet.Write((byte)InfiniteWorldPacketType.TownRoster);
			packet.Write(offset == 0);
			packet.Write(offset + count == residents.Length);
			packet.Write((byte)count);
			foreach (Resident resident in residents.AsSpan(offset, count))
			{
				packet.Write(resident.Type);
				packet.Write(resident.GivenName);
				packet.Write(resident.Variation);
			}
			packet.Send(recipient);
			offset += count;
		} while (offset < residents.Length);
	}

	internal void ReceiveTownRoster(BinaryReader reader)
	{
		if (reader.ReadBoolean()) _rosterBuffer.Clear();
		bool last = reader.ReadBoolean();
		int count = reader.ReadByte();
		if (count > ResidentsPerPacket || _rosterBuffer.Count + count > NPCLoader.NPCCount)
			throw new InvalidDataException("Invalid housing roster size.");
		for (int i = 0; i < count; i++)
		{
			Resident resident = new(reader.ReadInt32(), reader.ReadString(), reader.ReadInt32());
			if ((uint)resident.Type >= NPCLoader.NPCCount) throw new InvalidDataException("Unknown housing NPC type.");
			_rosterBuffer.Add(resident);
		}
		if (last) _townRoster = _rosterBuffer.ToArray();
	}

	private void RefreshResidentIcons(Resident[] residents)
	{
		_residentIcons.Clear();
		foreach (Resident resident in residents)
		{
			if (!ContentSamples.NpcsByNetId.TryGetValue(resident.Type, out NPC? sample) || sample.ModNPC?.TownNPCStayingHomeless == true) continue;
			// 变体只用于查询头像，不能改写共享样本，也不向 Main.npc 插入占位实体。
			NPC profile = (NPC)sample.Clone();
			profile.townNpcVariationIndex = resident.Variation;
			profile.GivenName = resident.GivenName;
			int head = TownNPCProfiles.GetHeadIndexSafe(profile);
			if (head <= 0 || head >= TextureAssets.NpcHead.Length || NPCHeadID.Sets.CannotBeDrawnInHousingUI[head]) continue;
			_residentIcons.Add(new(resident, head));
		}
		_residentIcons.Sort(static (a, b) => a.Head.CompareTo(b.Head));
		_iconSource = residents;
	}

	private void DrawTownRoster(On_Main.orig_DrawNPCHousesInUI orig, Main main)
	{
		orig(main);
		Resident[] residents = _townRoster;
		if (IsInfiniteWorld && residents.Length != 0)
		{
			if (_iconSource != residents) RefreshResidentIcons(residents);
			List<int> drawn = DrawnTypes(main);
			int[] owners = HeadOwners(main);
			_visibleHeads.Clear();
			int top = 174 + EquipmentOffset(null);
			float pitch = 56f * Main.inventoryScale;
			// 原版首格是住房查询。补充图标沿用同一网格，但不注册没有 whoAmI 的住房操作或手柄焦点。
			int rows = Math.Max(1, (int)Math.Ceiling((Main.screenHeight - 80 - top + 1) / pitch));
			int index = 1 + drawn.Count;
			foreach (ResidentIcon icon in _residentIcons)
			{
				if (drawn.Contains(icon.Resident.Type) || icon.Head >= owners.Length || owners[icon.Head] != -1 || !_visibleHeads.Add(icon.Head)) continue;
				int column = Math.DivRem(index++, rows, out int row);
				int x = Main.screenWidth - 92 - column * 48;
				int y = top + (int)(row * pitch);
				if (column >= 3) HideTeamIcons(null) = true;
				DrawRemoteResident(icon, new Point(x, y));
			}
		}
	}

	private static void DrawRemoteResident(ResidentIcon icon, Point corner)
	{
		float scale = Main.inventoryScale;
		Vector2 position = corner.ToVector2();
		Texture2D head = TextureAssets.NpcHead[icon.Head].Value;
		float fit = Math.Min(1f, 36f / Math.Max(head.Width, head.Height));
		Main.spriteBatch.Draw(TextureAssets.InventoryBack11.Value, position, null, Main.inventoryBack, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
		Main.spriteBatch.Draw(head, position + new Vector2(26f * scale), null, Color.Silver, 0f, head.Size() * 0.5f, fit, SpriteEffects.None, 0f);
		if (!PlayerInput.IgnoreMouseInterface && Main.mouseX >= corner.X && Main.mouseX <= corner.X + TextureAssets.InventoryBack.Width() * scale &&
			Main.mouseY >= corner.Y && Main.mouseY <= corner.Y + TextureAssets.InventoryBack.Height() * scale)
		{
			Main.LocalPlayer.mouseInterface = true;
			Main.mouseText = true;
			string title = ContentSamples.NpcsByNetId[icon.Resident.Type].TypeName;
			string name = icon.Resident.GivenName;
			if (Main.mouseItem.type == ItemID.None) Main.instance.MouseText(name.Length == 0 ? title : Language.GetTextValue("Game.NPCTitle", name, title));
		}
	}
}
