using System;
using System.IO;

namespace TerrariaInfiniteWorld.Core.Persistence;

/// <summary>在同一目录暂存原版与 tML 的本地世界文件，保留各自的回读校验和备份流程。</summary>
internal sealed class WorldSavePair : IDisposable
{
	private readonly string _world;
	private readonly string _mod;
	private readonly string _worldStage;
	private readonly string _modStage;
	private bool _wroteWorld;
	private bool _wroteMod;

	internal bool HasWrites => _wroteWorld || _wroteMod;

	internal WorldSavePair(string world)
	{
		_world = world;
		_mod = Path.ChangeExtension(world, ".twld");
		string suffix = "." + Path.GetRandomFileName() + ".tmp";
		_worldStage = _world + suffix;
		_modStage = _mod + suffix;
	}

	internal string Resolve(string path, bool writing)
	{
		// 首次写之前读取旧正本用于备份；写之后的回读必须看到同一个暂存文件。
		if (path == _world && (writing || _wroteWorld))
		{
			_wroteWorld = true;
			path = _worldStage;
		}
		else if (path == _mod && (writing || _wroteMod))
		{
			_wroteMod = true;
			path = _modStage;
		}
		return path;
	}

	internal void Publish()
	{
		if (_wroteWorld != _wroteMod)
			throw new InvalidDataException("Incomplete infinite world save. Both original files were retained.");
		if (_wroteWorld)
		{
			// 先发布带原版修订号的 .twld。即使进程在两次替换之间退出，新标签也能识别旧 .wld。
			string rollback = _modStage + ".previous";
			bool hadMod = File.Exists(_mod);
			if (hadMod)
				File.Replace(_modStage, _mod, rollback);
			else
				File.Move(_modStage, _mod);
			try
			{
				if (File.Exists(_world))
					File.Replace(_worldStage, _world, null);
				else
					File.Move(_worldStage, _world);
			}
			catch
			{
				if (hadMod)
					File.Replace(rollback, _mod, null);
				else
					File.Delete(_mod);
				throw;
			}
			if (hadMod)
				File.Delete(rollback);
		}
	}

	public void Dispose()
	{
		if (_wroteWorld)
			File.Delete(_worldStage);
		if (_wroteMod)
			File.Delete(_modStage);
	}
}
