using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.Cil;
using ReLogic.Content;
using ReLogic.Content.Sources;
using Terraria;
using Terraria.GameContent;
using Terraria.GameContent.UI.Elements;
using Terraria.GameContent.UI.States;
using Terraria.ID;
using Terraria.IO;
using Terraria.Localization;
using Terraria.Map;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.UI;
using TerrariaInfiniteWorld.Core.World;

namespace TerrariaInfiniteWorld.Core.Systems;

public sealed class InfiniteWorldCreationSystem : ModSystem
{
	private const int InfiniteWorldSizeX = WorldGen.WorldSizeLargeX;
	private const int InfiniteWorldSizeY = WorldGen.WorldSizeMediumY;

	[UnsafeAccessor(UnsafeAccessorKind.Constructor)]
	private static extern Tilemap CreateTilemap(ushort width, ushort height);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_staticSources")]
	private static extern ref readonly List<IContentSource> StaticSources(AssetSourceController controller);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_descriptionText")]
	private static extern ref UIText DescriptionText(UIWorldCreation self);

	[UnsafeAccessor(UnsafeAccessorKind.Method)]
	private static extern void AssignRandomWorldName(UIWorldCreation self);

	[UnsafeAccessor(UnsafeAccessorKind.Method)]
	private static extern void AssignRandomWorldSeed(UIWorldCreation self);

	[UnsafeAccessor(UnsafeAccessorKind.Method)]
	private static extern void UpdateInputFields(UIWorldCreation self);

	[UnsafeAccessor(UnsafeAccessorKind.Method)]
	private static extern void UpdatePreviewPlate(UIWorldCreation self);

	private static GroupOptionButton<InfiniteWorldSizeId>[] _sizeButtons = Array.Empty<GroupOptionButton<InfiniteWorldSizeId>>();
	private static InfiniteWorldSizeId _sizeChoice = InfiniteWorldSizeId.Infinite;
	private static bool _creatingInfiniteWorld;
	internal static bool CreatingBothEvils { get; private set; }
	private static bool _limitsExtended;

	// 三个选项和难度按钮依赖 UIWorldCreation 的私有枚举，访问器无法声明相同的字段签名。
	private static FieldInfo? _optionSizeField;
	private static FieldInfo? _optionDifficultyField;
	private static FieldInfo? _optionEvilField;
	private static bool _registeredInfiniteIconSource;
	private static UIElement? _evilButtonContainer;
	private static string? _evilButtonTagGroup;
	private static float _evilButtonsAccumulatedHeight;
	private static float _evilButtonsUsableWidthPercent;
	private static GroupOptionButton<int>[] _evilButtons = Array.Empty<GroupOptionButton<int>>();

	internal static bool TryGetWorldSizeId(int worldWidth, int worldHeight, out InfiniteWorldSizeId sizeId)
	{
		if (worldWidth == WorldGen.WorldSizeSmallX && worldHeight == WorldGen.WorldSizeSmallY)
		{
			sizeId = InfiniteWorldSizeId.Small;
			return true;
		}

		if (worldWidth == WorldGen.WorldSizeMediumX && worldHeight == WorldGen.WorldSizeMediumY)
		{
			sizeId = InfiniteWorldSizeId.Medium;
			return true;
		}

		if (worldWidth == WorldGen.WorldSizeLargeX && worldHeight == WorldGen.WorldSizeLargeY)
		{
			sizeId = InfiniteWorldSizeId.Large;
			return true;
		}

		sizeId = default;
		return false;
	}

	internal static InfiniteWorldSizeId ResolveWorldSizeId(WorldFileData? worldFileData)
	{
		if (worldFileData != null)
		{
			if (worldFileData.TryGetHeaderData<InfiniteWorldSystem>(out var headerData)
				&& InfiniteWorldSystem.HasInfiniteWorldHeaderTag(headerData))
			{
				return InfiniteWorldSizeId.Infinite;
			}

			if (TryGetWorldSizeId(worldFileData.WorldSizeX, worldFileData.WorldSizeY, out InfiniteWorldSizeId fileSizeId))
			{
				return fileSizeId;
			}
		}

		if (_creatingInfiniteWorld)
		{
			return InfiniteWorldSizeId.Infinite;
		}

		if (TryGetWorldSizeId(Main.maxTilesX, Main.maxTilesY, out InfiniteWorldSizeId currentSizeId))
		{
			return currentSizeId;
		}

		return InfiniteWorldSizeId.Large;
	}

	internal static bool IsInfiniteWorld(WorldFileData? worldFileData)
	{
		return ResolveWorldSizeId(worldFileData) == InfiniteWorldSizeId.Infinite;
	}

	internal static void ClearPendingInfiniteWorldCreation()
	{
		_creatingInfiniteWorld = false;
		CreatingBothEvils = false;
	}

	public override void Load()
	{
		SetWorldLimit(Main.maxTilesX, Main.maxTilesY);
		_limitsExtended = true;
		On_UIWorldCreation.SetDefaultOptions += OnSetDefaultOptions;
		On_UIWorldCreation.AddWorldSizeOptions += OnAddWorldSizeOptions;
		On_UIWorldCreation.AddWorldEvilOptions += OnAddWorldEvilOptions;
		On_UIWorldCreation.UpdateSliders += OnUpdateSliders;
		On_AWorldListItem.GetIconElement += OnGetWorldIconElement;
		On_WorldFile.GetAllMetadata += OnGetAllMetadata;
		On_WorldFileData.GetFullSeedText += OnGetFullSeedText;
		On_WorldGen.GetWorldSize += OnGetWorldSize;
		IL_UIWorldCreation.FinishCreatingWorld += ILFinishCreatingWorld;
		On_UIGenProgressBar.ctor += OnGenProgressBar;
	}

	public override void Unload()
	{
		TerrariaInfiniteWorld mod = ModContent.GetInstance<TerrariaInfiniteWorld>();
		UnregisterInfiniteIconSource(mod);

		if (_limitsExtended)
		{
			On_UIWorldCreation.SetDefaultOptions -= OnSetDefaultOptions;
			On_UIWorldCreation.AddWorldSizeOptions -= OnAddWorldSizeOptions;
			On_UIWorldCreation.AddWorldEvilOptions -= OnAddWorldEvilOptions;
			On_UIWorldCreation.UpdateSliders -= OnUpdateSliders;
			On_AWorldListItem.GetIconElement -= OnGetWorldIconElement;
			On_WorldFile.GetAllMetadata -= OnGetAllMetadata;
			On_WorldFileData.GetFullSeedText -= OnGetFullSeedText;
			On_WorldGen.GetWorldSize -= OnGetWorldSize;
			IL_UIWorldCreation.FinishCreatingWorld -= ILFinishCreatingWorld;
			On_UIGenProgressBar.ctor -= OnGenProgressBar;
			SetWorldLimit(Main.maxTilesX, Main.maxTilesY);
		}

		_sizeButtons = Array.Empty<GroupOptionButton<InfiniteWorldSizeId>>();
		_sizeChoice = InfiniteWorldSizeId.Infinite;
		_creatingInfiniteWorld = false;
		CreatingBothEvils = false;
		_limitsExtended = false;
		_optionSizeField = null;
		_optionDifficultyField = null;
		_optionEvilField = null;
		_registeredInfiniteIconSource = false;
		_evilButtonContainer = null;
		_evilButtonTagGroup = null;
		_evilButtonsAccumulatedHeight = 0f;
		_evilButtonsUsableWidthPercent = 0f;
		_evilButtons = Array.Empty<GroupOptionButton<int>>();
	}

	private static void SetWorldLimit(int worldWidth, int worldHeight)
	{
		int requestedWidth = Math.Max(worldWidth, Main.maxTilesX);
		int requestedHeight = Math.Max(worldHeight, Main.maxTilesY);
		int tileWidth = ((requestedWidth - 1) / Main.sectionWidth + 1) * Main.sectionWidth;
		int tileHeight = ((requestedHeight - 1) / Main.sectionHeight + 1) * Main.sectionHeight;
		if (Main.Map == null || Main.Map.MaxWidth < tileWidth || Main.Map.MaxHeight < tileHeight)
		{
			Main.Map = new WorldMap(tileWidth, tileHeight);
		}

		if (Main.tile.Width < tileWidth || Main.tile.Height < tileHeight)
		{
			Main.tile = CreateTilemap((ushort)tileWidth, (ushort)tileHeight);
		}

		if (Main.instance != null)
		{
			int mapWidth = Math.Max(5, requestedWidth / Main.textureMaxWidth + 2);
			int mapHeight = Math.Max(3, requestedHeight / Main.textureMaxHeight + 2);
			if (Main.instance.mapTarget == null || Main.mapTargetX < mapWidth || Main.mapTargetY < mapHeight)
			{
				Main.mapTargetX = mapWidth;
				Main.mapTargetY = mapHeight;
				Main.instance.mapTarget = new RenderTarget2D[mapWidth, mapHeight];
				Main.initMap = new bool[mapWidth, mapHeight];
				Main.mapWasContentLost = new bool[mapWidth, mapHeight];
			}
		}
	}

	private static void OnSetDefaultOptions(On_UIWorldCreation.orig_SetDefaultOptions orig, UIWorldCreation self)
	{
		AssignRandomWorldName(self);
		AssignRandomWorldSeed(self);
		UpdateInputFields(self);

		_sizeChoice = InfiniteWorldSizeId.Infinite;
		SetWorldCreationField(self, ref _optionSizeField, "_optionSize", 2);
		SetWorldCreationField(self, ref _optionDifficultyField, "_optionDifficulty", Main.ActivePlayerFileData.Player.difficulty == 3 ? 3 : 0);
		SetWorldCreationField(self, ref _optionEvilField, "_optionEvil", 0);

		foreach (GroupOptionButton<InfiniteWorldSizeId> button in _sizeButtons)
		{
			button.SetCurrentOption(_sizeChoice);
		}

		Array? difficultyButtons = typeof(UIWorldCreation).GetField("_difficultyButtons", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(self) as Array;
		if (difficultyButtons != null)
		{
			int difficultyChoice = Main.ActivePlayerFileData.Player.difficulty == 3 ? 3 : 0;
			foreach (object? button in difficultyButtons)
			{
				if (button == null)
				{
					continue;
				}

				button.GetType().GetMethod("SetCurrentOption", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(
					button,
					new[] { Enum.ToObject(button.GetType().GenericTypeArguments[0], difficultyChoice) });
			}
		}

		SyncEvilButtonStates(self);
		UpdatePreviewPlate(self);
	}

	private static void OnAddWorldSizeOptions(On_UIWorldCreation.orig_AddWorldSizeOptions orig, UIWorldCreation self, UIElement container, float accumulatedHeight, UIElement.MouseEvent clickEvent, string tagGroup, float usableWidthPercent)
	{
		_sizeChoice = InfiniteWorldSizeId.Infinite;
		TerrariaInfiniteWorld mod = ModContent.GetInstance<TerrariaInfiniteWorld>();
		RegisterInfiniteIconSource(mod);
		InfiniteWorldSizeId[] sizes =
		{
			InfiniteWorldSizeId.Small,
			InfiniteWorldSizeId.Medium,
			InfiniteWorldSizeId.Large,
			InfiniteWorldSizeId.Infinite
		};
		LocalizedText[] titles =
		{
			Lang.menu[92],
			Lang.menu[93],
			Lang.menu[94],
			Language.GetText(mod.GetLocalizationKey("UI.WorldSizeInfinite"))
		};
		LocalizedText[] descriptions =
		{
			Language.GetText("UI.WorldDescriptionSizeSmall"),
			Language.GetText("UI.WorldDescriptionSizeMedium"),
			Language.GetText("UI.WorldDescriptionSizeLarge"),
			Language.GetText(mod.GetLocalizationKey("UI.WorldDescriptionSizeInfinite"))
		};
		Color[] colors =
		{
			Color.Cyan,
			Color.Lerp(Color.Cyan, Color.LimeGreen, 0.5f),
			Color.LimeGreen,
			Color.Gold
		};
		string[] icons =
		{
			"Images/UI/WorldCreation/IconSizeSmall",
			"Images/UI/WorldCreation/IconSizeMedium",
			"Images/UI/WorldCreation/IconSizeLarge",
			"Images/UI/WorldCreation/IconSizeInfinite"
		};

		_sizeButtons = new GroupOptionButton<InfiniteWorldSizeId>[sizes.Length];
		for (int i = 0; i < _sizeButtons.Length; i++)
		{
			GroupOptionButton<InfiniteWorldSizeId> button = new(sizes[i], titles[i], descriptions[i], colors[i], icons[i], 1f, 1f, 16f)
			{
				Width = StyleDimension.FromPixelsAndPercent(-1 * (_sizeButtons.Length - 1), 1f / _sizeButtons.Length * usableWidthPercent),
				Left = StyleDimension.FromPercent(1f - usableWidthPercent),
				HAlign = (float)i / (_sizeButtons.Length - 1)
			};
			button.Top.Set(accumulatedHeight, 0f);
			button.SetSnapPoint(tagGroup, i);
			button.OnLeftMouseDown += (_, element) => ClickSizeOption(self, element);
			button.OnMouseOver += (_, element) => ShowOptionDescription(self, element);
			button.OnMouseOut += self.ClearOptionDescription;
			container.Append(button);
			_sizeButtons[i] = button;
		}
	}

	private static void OnAddWorldEvilOptions(On_UIWorldCreation.orig_AddWorldEvilOptions orig, UIWorldCreation self, UIElement container, float accumulatedHeight, UIElement.MouseEvent clickEvent, string tagGroup, float usableWidthPercent)
	{
		TerrariaInfiniteWorld mod = ModContent.GetInstance<TerrariaInfiniteWorld>();
		_evilButtonContainer = container;
		_evilButtonTagGroup = tagGroup;
		_evilButtonsAccumulatedHeight = accumulatedHeight;
		_evilButtonsUsableWidthPercent = usableWidthPercent;
		RegisterInfiniteIconSource(mod);
		RebuildWorldEvilButtons(self);
	}

	private static void OnUpdateSliders(On_UIWorldCreation.orig_UpdateSliders orig, UIWorldCreation self)
	{
		foreach (GroupOptionButton<InfiniteWorldSizeId> button in _sizeButtons)
		{
			button.SetCurrentOption(_sizeChoice);
		}

		SyncEvilButtonStates(self);
	}

	private static UIElement OnGetWorldIconElement(On_AWorldListItem.orig_GetIconElement orig, AWorldListItem self)
	{
		WorldFileData data = self.Data;
		UIElement element = orig(self);
		if (element is UIImage frame && !data.ZenithWorld && !data.DrunkWorld && data.TryGetHeaderData<InfiniteWorldSystem>(out TagCompound header)
			&& InfiniteWorldSystem.HasInfiniteWorldHeaderTag(header) && header.GetBool(nameof(TerrainRegionSettings.BothEvils)))
		{
			string seed = data switch
			{
				{ ForTheWorthy: true } => "ForTheWorthy",
				{ NotTheBees: true } => "NotTheBees",
				{ Anniversary: true } => "Celebration",
				{ DontStarve: true } => "TheConstant",
				{ RemixWorld: true } => "Remix",
				{ NoTrapsWorld: true } => "NoTraps",
				_ => "Normal"
			};
			// Seed_* 仅含前景。列表按原图标的宽度排版，底框和树都不应改变它的尺寸。
			frame.AllowResizingDimensions = false;
			frame.SetImage(Main.Assets.Request<Texture2D>("Images/UI/PlayerBackground", AssetRequestMode.ImmediateLoad));
			frame.Append(new UIImage(Main.Assets.Request<Texture2D>("Images/UI/WorldCreation/Seed_" + seed, AssetRequestMode.ImmediateLoad))
			{
				HAlign = 0.5f,
				VAlign = 0.5f,
				IgnoresMouseInteraction = true
			});
		}

		return element;
	}

	private static WorldFileData? OnGetAllMetadata(On_WorldFile.orig_GetAllMetadata orig, string file, bool cloudSave)
	{
		WorldFileData? worldFileData = orig(file, cloudSave);
		if (worldFileData != null&& worldFileData.TryGetHeaderData<InfiniteWorldSystem>(out TagCompound headerData)&& InfiniteWorldSystem.HasInfiniteWorldHeaderTag(headerData))
		{
			TerrariaInfiniteWorld mod = ModContent.GetInstance<TerrariaInfiniteWorld>();
			worldFileData!._worldSizeName = Language.GetText(mod.GetLocalizationKey("UI.WorldSizeInfinite"));
		}

		return worldFileData;
	}


	private static int OnGetWorldSize(On_WorldGen.orig_GetWorldSize orig)
	{
		if (_sizeChoice == InfiniteWorldSizeId.Infinite || IsInfiniteWorld(Main.ActiveWorldFileData))
		{
			return 3;
		}

		return orig();
	}

	private static string OnGetFullSeedText(On_WorldFileData.orig_GetFullSeedText orig, WorldFileData self, bool allowCropping)
	{
		if (!IsInfiniteWorld(self))
		{
			return orig(self, allowCropping);
		}

		int sizeValue = 4;
		bool bothEvils = self.TryGetHeaderData<InfiniteWorldSystem>(out TagCompound header) && header.GetBool(nameof(TerrainRegionSettings.BothEvils));
		int evilValue = bothEvils ? 0 : self.HasCorruption ? 1 : self.HasCrimson ? 2 : 0;
		int difficultyValue = self.GameMode + 1;
		string seedText = self.SeedText;
		if (allowCropping)
		{
			seedText = FontAssets.MouseText.Value.CreateCroppedText(seedText, 340f);
		}

		return $"{sizeValue}.{difficultyValue}.{evilValue}.{seedText}";
	}

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_texOuterCorrupt")]
	private static extern ref Asset<Texture2D> CorruptProgressFrame(UIGenProgressBar bar);

	[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_texOuterCrimson")]
	private static extern ref Asset<Texture2D> CrimsonProgressFrame(UIGenProgressBar bar);

	private static void OnGenProgressBar(On_UIGenProgressBar.orig_ctor orig, UIGenProgressBar self)
	{
		orig(self);
		if (Main.netMode != NetmodeID.Server && CreatingBothEvils)
		{
			// 原版绘制时可能在两张外框之间切换，两个槽位共用同一张纯净贴图。
			Asset<Texture2D> frame = Main.Assets.Request<Texture2D>("Images/UI/WorldGen/Outer_Random");
			CorruptProgressFrame(self) = frame;
			CrimsonProgressFrame(self) = frame;
		}
	}

	private static void ILFinishCreatingWorld(ILContext il)
	{
		TerrariaInfiniteWorld mod = ModContent.GetInstance<TerrariaInfiniteWorld>();
		ILCursor cursor = new(il);
		if (!cursor.TryGotoNext(MoveType.After, instruction => instruction.MatchCallOrCallvirt(typeof(WorldGen), nameof(WorldGen.setWorldSize))))
		{
			mod.Logger.Error("Failed to find WorldGen.setWorldSize in UIWorldCreation.FinishCreatingWorld.");
			return;
		}

		cursor.EmitLdarg0();
		cursor.EmitDelegate((UIWorldCreation creation) =>
		{
			CreatingBothEvils = _sizeChoice == InfiniteWorldSizeId.Infinite && GetCurrentEvilChoice(creation) == 0;
			if (_sizeChoice != InfiniteWorldSizeId.Infinite)
			{
				_creatingInfiniteWorld = false;
				return;
			}

			_creatingInfiniteWorld = true;
			Main.maxTilesX = InfiniteWorldSizeX;
			Main.maxTilesY = InfiniteWorldSizeY;
			SetWorldLimit(Main.maxTilesX, Main.maxTilesY);
			WorldGen.setWorldSize();
		});
	}

	private static void RebuildWorldEvilButtons(UIWorldCreation self)
	{
		if (_evilButtonContainer == null || _evilButtonTagGroup == null)
		{
			return;
		}

		foreach (GroupOptionButton<int> evilButton in _evilButtons)
		{
			_evilButtonContainer.RemoveChild(evilButton);
		}

		TerrariaInfiniteWorld mod = ModContent.GetInstance<TerrariaInfiniteWorld>();
		bool useInfiniteAppearance = _sizeChoice == InfiniteWorldSizeId.Infinite;
		int[] values = { 0, 1, 2 };
		LocalizedText[] titles =
		{
			useInfiniteAppearance ? Language.GetText(mod.GetLocalizationKey("UI.WorldEvilBoth")) : Lang.misc[103],
			Lang.misc[101],
			Lang.misc[102]
		};
		LocalizedText[] descriptions =
		{
			useInfiniteAppearance ? Language.GetText(mod.GetLocalizationKey("UI.WorldDescriptionEvilBoth")) : Language.GetText("UI.WorldDescriptionEvilRandom"),
			Language.GetText("UI.WorldDescriptionEvilCorrupt"),
			Language.GetText("UI.WorldDescriptionEvilCrimson")
		};
		Color[] colors =
		{
			Color.White,
			Color.MediumPurple,
			Color.IndianRed
		};
		string[] icons =
		{
			useInfiniteAppearance ? "Images/UI/WorldCreation/IconEvilBoth" : "Images/UI/WorldCreation/IconEvilRandom",
			"Images/UI/WorldCreation/IconEvilCorruption",
			"Images/UI/WorldCreation/IconEvilCrimson"
		};

		_evilButtons = new GroupOptionButton<int>[values.Length];
		for (int i = 0; i < _evilButtons.Length; i++)
		{
			GroupOptionButton<int> button = new(values[i], titles[i], descriptions[i], colors[i], icons[i], 1f, 1f, 16f)
			{
				Width = StyleDimension.FromPixelsAndPercent(-4 * (_evilButtons.Length - 1), 1f / _evilButtons.Length * _evilButtonsUsableWidthPercent),
				Left = StyleDimension.FromPercent(1f - _evilButtonsUsableWidthPercent),
				HAlign = (float)i / (_evilButtons.Length - 1)
			};
			button.Top.Set(_evilButtonsAccumulatedHeight, 0f);
			button.SetSnapPoint(_evilButtonTagGroup, i);
			button.OnLeftMouseDown += (_, element) => ClickEvilOption(self, element);
			button.OnMouseOver += (_, element) => ShowOptionDescription(self, element);
			button.OnMouseOut += self.ClearOptionDescription;
			_evilButtonContainer.Append(button);
			_evilButtons[i] = button;
		}

		SyncEvilButtonStates(self);
	}

	private static void RegisterInfiniteIconSource(TerrariaInfiniteWorld mod)
	{
		if (_registeredInfiniteIconSource || Main.AssetSourceController == null)
		{
			return;
		}

		List<IContentSource> staticSources = StaticSources(Main.AssetSourceController);
		if (!mod.RootContentSource.HasAsset("Images/UI/WorldCreation/IconSizeInfinite"))
		{
			return;
		}

		staticSources.Add(mod.RootContentSource);
		_registeredInfiniteIconSource = true;
		Main.AssetSourceController.Refresh();
	}

	private static void UnregisterInfiniteIconSource(TerrariaInfiniteWorld mod)
	{
		if (!_registeredInfiniteIconSource || Main.AssetSourceController == null)
		{
			return;
		}

		List<IContentSource> staticSources = StaticSources(Main.AssetSourceController);
		staticSources.Remove(mod.RootContentSource);
		_registeredInfiniteIconSource = false;
	}

	private static void ClickSizeOption(UIWorldCreation self, UIElement listeningElement)
	{
		if (listeningElement is not GroupOptionButton<InfiniteWorldSizeId> button)
		{
			return;
		}

		SetWorldCreationField(self, ref _optionSizeField, "_optionSize", Math.Min((int)button.OptionValue, 2));
		_sizeChoice = button.OptionValue;
		foreach (GroupOptionButton<InfiniteWorldSizeId> sizeButton in _sizeButtons)
		{
			sizeButton.SetCurrentOption(button.OptionValue);
		}

		UpdatePreviewPlate(self);
		RebuildWorldEvilButtons(self);
	}

	private static void ShowOptionDescription(UIWorldCreation self, UIElement listeningElement)
	{
		LocalizedText? text = (listeningElement as GroupOptionButton<InfiniteWorldSizeId>)?.Description;
		text ??= (listeningElement as GroupOptionButton<int>)?.Description;
		if (text == null)
		{
			return;
		}

		DescriptionText(self)?.SetText(text);
	}

	private static void ClickEvilOption(UIWorldCreation self, UIElement listeningElement)
	{
		if (listeningElement is not GroupOptionButton<int> button)
		{
			return;
		}

		SetWorldCreationField(self, ref _optionEvilField, "_optionEvil", button.OptionValue);
		SyncEvilButtonStates(self);
		UpdatePreviewPlate(self);
	}

	private static void SyncEvilButtonStates(UIWorldCreation self)
	{
		int currentChoice = GetCurrentEvilChoice(self);
		foreach (GroupOptionButton<int> button in _evilButtons)
		{
			button.SetCurrentOption(currentChoice);
		}
	}

	private static int GetCurrentEvilChoice(UIWorldCreation self)
	{
		_optionEvilField ??= typeof(UIWorldCreation).GetField("_optionEvil", BindingFlags.Instance | BindingFlags.NonPublic);
		object? value = _optionEvilField?.GetValue(self);
		return value == null ? 0 : Convert.ToInt32(value);
	}

	private static void SetWorldCreationField(UIWorldCreation self, ref FieldInfo? field, string fieldName, int value)
	{
		field ??= typeof(UIWorldCreation).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
		if (field == null)
		{
			return;
		}

		field.SetValue(self, Enum.ToObject(field.FieldType, value));
	}
}
