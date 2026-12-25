using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Util;

public static class UIResourceLoader
{
	/// <summary>
	/// 加载界面场景。<b>必须在主线程同步加载</b>（2026-09-19 修复）。
	/// </summary>
	/// <remarks>
	/// <para>此前用的是 <c>ResourceLoader.LoadThreadedRequest</c> + 轮询 + <c>await Task.Delay</c>：
	/// 后台线程加载无法创建 C# 脚本，含 <c>script = ExtResource(...)</c> 的场景会在脚本赋值那一步
	/// 报 <c>Parse Error: Failed.</c> —— 结果是主菜单等所有经 UI 管理器打开的界面都加载失败。</para>
	/// <para>签名与取消令牌保持 <see cref="Task"/> 形态，调用方（UI 状态机）无需改动；
	/// 若要恢复异步加载，必须先把界面脚本改成非 C# 资源或改用 Godot 支持的方式。</para>
	/// </remarks>
	public static Task<PackedScene?> LoadSceneAsync(string path, CancellationToken cancellationToken = default)
	{
		if (cancellationToken.IsCancellationRequested)
		{
			return Task.FromCanceled<PackedScene?>(cancellationToken);
		}

		return Task.FromResult(LoadSceneCore(path));
	}

	/// <summary>批量同步加载场景；取消时返回已取消任务而不是同步抛异常。</summary>
	public static Task<PackedScene?[]> LoadScenesAsync(
		IEnumerable<string> paths,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(paths);
		if (cancellationToken.IsCancellationRequested)
		{
			return Task.FromCanceled<PackedScene?[]>(cancellationToken);
		}

		List<PackedScene?> scenes = [];
		foreach (string path in paths)
		{
			if (cancellationToken.IsCancellationRequested)
			{
				return Task.FromCanceled<PackedScene?[]>(cancellationToken);
			}
			scenes.Add(LoadSceneCore(path));
		}

		return Task.FromResult(scenes.ToArray());
	}

	/// <summary>批量同步加载任意资源（供 PreLoadResList 持有引用，避免加载结果立即被丢弃）。</summary>
	public static Task<Resource?[]> LoadResourcesAsync(
		IEnumerable<string> paths,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(paths);
		if (cancellationToken.IsCancellationRequested)
		{
			return Task.FromCanceled<Resource?[]>(cancellationToken);
		}

		List<Resource?> resources = [];
		foreach (string path in paths)
		{
			if (cancellationToken.IsCancellationRequested)
			{
				return Task.FromCanceled<Resource?[]>(cancellationToken);
			}
			resources.Add(LoadResourceCore(path));
		}

		return Task.FromResult(resources.ToArray());
	}

	private static PackedScene? LoadSceneCore(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			AppLog.Error("资源路径不能为空.", "UIResourceLoader");
			return null;
		}

		if (!ResourceLoader.Exists(path))
		{
			AppLog.Error($"资源不存在 '{path}'.", "UIResourceLoader");
			return null;
		}

		var scene = ResourceLoader.Load<PackedScene>(path);
		if (scene == null)
		{
			AppLog.Error($"加载资源失败 '{path}'.", "UIResourceLoader");
		}

		return scene;
	}

	private static Resource? LoadResourceCore(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			AppLog.Error("资源路径不能为空.", "UIResourceLoader");
			return null;
		}

		if (!ResourceLoader.Exists(path))
		{
			AppLog.Error($"资源不存在 '{path}'.", "UIResourceLoader");
			return null;
		}

		var resource = ResourceLoader.Load<Resource>(path);
		if (resource == null)
		{
			AppLog.Error($"加载资源失败 '{path}'.", "UIResourceLoader");
		}

		return resource;
	}
}
