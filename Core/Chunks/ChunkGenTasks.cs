#nullable enable
using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using Terraria.ModLoader;

namespace TerrariaInfiniteWorld.Core.Chunks;

/// <summary>附属模组 API：由 <see cref="Terraria.ModLoader.ModSystem"/> 实现的区块生成注册入口。仅在内容装载结束时收集声明，不在生成线程调用。</summary>
[PublicAPI]
public interface IChunkWorldGen
{
	void ModifyChunkGenTasks(ChunkGenTasks tasks);
}

/// <summary>附属模组 API：随世界进度解锁的同形方块替换规则。只处理进入窗口的区块，<c>EndY</c> 为不含的世界高度上界。</summary>
[PublicAPI]
public readonly record struct ChunkTileUpgrade(ushort From, ushort To, int EndY);

/// <summary>附属模组 API：在 <see cref="IChunkWorldGen.ModifyChunkGenTasks"/> 中声明地形 Pass 的插入位置和方块升级规则，不直接修改运行中的管线。</summary>
[PublicAPI]
public sealed class ChunkGenTasks
{
	private readonly record struct Entry(string Owner, string Anchor, bool After, ChunkTerrainPass Pass);
	private static Entry[] _entries = [];
	private static Func<ChunkTileUpgrade?>[] _upgrades = [];
	internal static ReadOnlySpan<Func<ChunkTileUpgrade?>> Upgrades => _upgrades;
	private readonly List<Func<ChunkTileUpgrade?>> _pendingUpgrades = new();
	private readonly List<Entry> _pending = new();
	private string _owner = string.Empty;

	private ChunkGenTasks() { }

	public void InsertBefore(string anchor, ChunkTerrainPass pass) => Add(new(_owner, anchor, false, pass));
	public void InsertAfter(string anchor, ChunkTerrainPass pass) => Add(new(_owner, anchor, true, pass));

	/// <summary>回调只在权威端投影时读取当前进度，未解锁返回null。不会在地形生成或前态重放时执行。</summary>
	public void RegisterTileUpgrade(Func<ChunkTileUpgrade?> resolve)
	{
		if (_owner.Length == 0) throw new InvalidOperationException("Chunk generation registration is closed.");
		ArgumentNullException.ThrowIfNull(resolve);
		if (!_pendingUpgrades.Contains(resolve)) _pendingUpgrades.Add(resolve);
	}

	private void Add(Entry entry)
	{
		if (_owner.Length == 0) throw new InvalidOperationException("Chunk generation registration is closed.");
		ArgumentException.ThrowIfNullOrWhiteSpace(entry.Anchor);
		ArgumentNullException.ThrowIfNull(entry.Pass);
		if (!_pending.Contains(entry)) _pending.Add(entry);
	}

	internal static void Load(IEnumerable<ModSystem> systems)
	{
		ChunkGenTasks tasks = new();
		foreach (ModSystem system in systems)
		{
			if (system is not IChunkWorldGen provider) continue;
			tasks._owner = system.Mod.Name;
			provider.ModifyChunkGenTasks(tasks);
			tasks._owner = string.Empty;
		}
		_entries = tasks._pending.ToArray();
		_upgrades = tasks._pendingUpgrades.ToArray();
	}

	internal static void Unload()
	{
		_entries = [];
		_upgrades = [];
	}

	internal static void Bind(ChunkGenPipeline pipeline)
	{
		Entry[] entries = _entries;
		if (entries.Length == 0) return;
		Dictionary<string, int> anchors = new(StringComparer.Ordinal);
		int replayStart = -1;
		for (int i = 0; i < pipeline.Passes.Count; i++)
		{
			ChunkGenPass pass = pipeline.Passes[i];
			if (!anchors.TryAdd(pass.Name, i)) anchors[pass.Name] = -1;
			if (pass.InputVersion == ChunkGenerator.RegionalFloatingIslandsVersion) replayStart = i;
		}

		// 锚定内置列表的间隙；同一侧按稳定身份排序，不依赖模组装载次序。
		HashSet<string> names = new(anchors.Keys, StringComparer.Ordinal);
		List<(int Slot, ChunkTerrainPass.Bound Pass)> inserts = new(entries.Length);
		foreach (Entry entry in entries)
		{
			if (!anchors.TryGetValue(entry.Anchor, out int index) || index < 0)
				throw new InvalidOperationException($"{entry.Owner}: missing or ambiguous built-in pass '{entry.Anchor}'.");
			int slot = entry.After ? index + 1 : index;
			if (replayStart < 0 || slot < replayStart)
				throw new InvalidOperationException($"{entry.Owner}: '{entry.Anchor}' precedes replayable terrain. Insert before 'Floating Islands' or later.");
			ChunkTerrainPass.Bound pass = new(entry.Owner, entry.Pass);
			if (!names.Add(pass.Name)) throw new InvalidOperationException($"{entry.Owner}: duplicate chunk pass '{pass.Name}'.");
			pass.ExecutionStage = pipeline.Passes[index].ExecutionStage;
			inserts.Add((slot, pass));
		}
		inserts.Sort(static (a, b) =>
		{
			int order = a.Slot.CompareTo(b.Slot);
			if (order == 0 && a.Pass.ExecutionStage != b.Pass.ExecutionStage)
				order = ChunkGenerationStages.IsBefore(a.Pass.ExecutionStage, b.Pass.ExecutionStage) ? -1 : 1;
			return order != 0 ? order : string.CompareOrdinal(a.Pass.Name, b.Pass.Name);
		});
		for (int i = inserts.Count - 1; i >= 0; i--)
			pipeline.InsertAt(inserts[i].Slot, inserts[i].Pass);
	}
}
