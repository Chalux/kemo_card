using System.Collections.Concurrent;
using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Global.Condition;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 出货内容（<c>Config/mods/base-game</c>）的加载辅助：
/// 对只读 <see cref="Load"/> 与 <see cref="ReadOnlyRegistry"/> 做进程级缓存，
/// 避免 140+ 处调用重复扫盘、反序列化与校验。需要篡改 <c>Store.*Mutable</c> 的测试仍使用
/// <see cref="BuildRegistry()"/> 获取全新实例。
/// </summary>
internal static class BaseGameContent
{
    private static readonly object ConditionsLock = new();
    private static readonly JsonSerializerOptions ManifestJsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly ConcurrentDictionary<ContentDataFormat, ModDefinitionsBundle> BundleCache = new();
    private static readonly Lazy<(GameDefinitionRegistry Registry, ContentLoadReport Report)> ReadOnlyCache =
        new(BuildFreshRegistryWithReport, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>只读共享的出货内容注册表（严禁对其 <c>Store.*Mutable</c> 做修改）。</summary>
    public static GameDefinitionRegistry ReadOnlyRegistry => ReadOnlyCache.Value.Registry;

    /// <summary>与 <see cref="ReadOnlyRegistry"/> 对应的内容加载/校验报告。</summary>
    public static ContentLoadReport ReadOnlyReport => ReadOnlyCache.Value.Report;

    public static ModDefinitionsBundle Load(ContentDataFormat format = ContentDataFormat.Json) =>
        BundleCache.GetOrAdd(format, LoadUncached);

    /// <summary>
    /// 复刻 <c>ModFactory.Bootstrap</c> 的注册顺序：条件域必须在内容 Rebuild 之前填好，
    /// 否则 <c>Story.unlock</c> / 效果条件校验会因注册表为空而误报未知名。
    /// 返回全新 <see cref="GameDefinitionRegistry"/>（基于已缓存的 <see cref="Load"/> 数据），可供测试就地修改。
    /// </summary>
    public static GameDefinitionRegistry BuildRegistry(out ContentLoadReport report)
    {
        EnsureBuiltinConditionsRegistered();
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("base.game", Load())], out report);
        return registry;
    }

    public static GameDefinitionRegistry BuildRegistry() => BuildRegistry(out _);

    /// <summary>确保内置条件已注册（幂等且线程安全，避免并发测试下反复 Clear 造成竞态）。</summary>
    public static void EnsureBuiltinConditionsRegistered()
    {
        lock (ConditionsLock)
        {
            if (ConditionDomains.Persistent.Contains("HasFlag")
                && ConditionDomains.Combat.Contains(BuiltinCombatConditions.CardPlayedThisTurn))
            {
                return;
            }

            RegisterBuiltinConditionsUnlocked();
        }
    }

    /// <summary>强制清空并重新注册全部内置条件（仅供显式测试引导/重置的用例使用）。</summary>
    public static void RegisterBuiltinConditions()
    {
        lock (ConditionsLock)
        {
            RegisterBuiltinConditionsUnlocked();
        }
    }

    public static string LocateFolder() =>
        TestRepoPaths.LocateDir(Path.Combine("Config", "mods", "base-game"));

    private static void RegisterBuiltinConditionsUnlocked()
    {
        ConditionDomains.Persistent.Clear();
        ConditionDomains.Combat.Clear();
        BuiltinPersistentConditions.RegisterAll(ConditionDomains.Persistent);
        BuiltinCombatConditions.RegisterAll(ConditionDomains.Combat);
    }

    private static (GameDefinitionRegistry Registry, ContentLoadReport Report) BuildFreshRegistryWithReport()
    {
        var registry = BuildRegistry(out var report);
        return (registry, report);
    }

    private static ModDefinitionsBundle LoadUncached(ContentDataFormat format)
    {
        var modFolder = LocateFolder();
        var manifestPath = Path.Combine(modFolder, "mod.json");
        Assert.That(File.Exists(manifestPath), Is.True, $"找不到 base-game 清单:{manifestPath}");

        var manifest = JsonSerializer.Deserialize<ContentModManifestDto>(
            File.ReadAllText(manifestPath),
            ManifestJsonOptions);
        Assert.That(manifest, Is.Not.Null);

        return ContentModLoader.Load(new DiscoveredModEntry(modFolder, manifest!), format).Definitions;
    }
}
