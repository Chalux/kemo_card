using System.Globalization;
using System.Text;
using System.Threading;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;

namespace KemoCard.Domain.Content;

public sealed class GameDefinitionRegistry : IContentLookup
{
    /// <summary>FNV-1a 64 位偏移基数。</summary>
    private const ulong FnvOffsetBasis = 14695981039346656037UL;

    /// <summary>FNV-1a 64 位质数。</summary>
    private const ulong FnvPrime = 1099511628211UL;

    private sealed record RegistrySnapshot(
        GameDefinitionStore Store,
        Dictionary<(EContentCategory Category, string Id), string> OwnerModIds,
        int DefinitionVersion,
        string ContentVersionHash);

    private readonly object _gate = new();
    private RegistrySnapshot _snapshot = CreateInitialSnapshot();

    private static RegistrySnapshot CreateInitialSnapshot() => new(
        new GameDefinitionStore(),
        new Dictionary<(EContentCategory Category, string Id), string>(),
        0,
        ComputeInitialHash());

    private static string ComputeInitialHash() =>
        ComputeFnv1a64Hex(BuildFingerprintPayload(static _ => Array.Empty<string>()));

    public GameDefinitionStore Store => Volatile.Read(ref _snapshot).Store;

    public int DefinitionVersion => Volatile.Read(ref _snapshot).DefinitionVersion;

    /// <summary>
    /// 当前生效定义集的内容版本指纹（16 位小写十六进制，FNV-1a 64 位）。
    /// 载荷按 <see cref="EContentCategory"/> 声明顺序逐类别写出「类别=数量\n」，随后每行一个该类别按
    /// 序数排序的定义 id，因此与 Mod 注册顺序、字典枚举顺序无关；只取 id，与 DTO 内容无关。
    /// 必须使用稳定哈希：<c>string.GetHashCode()</c> / <c>HashCode.Combine</c> 的字符串哈希带
    /// 进程级随机种子，跨会话不可比较，而本指纹要写进全局存档用于检测内容变更
    /// （内容 Mod 规格 §5：与 <see cref="DefinitionVersion"/> 联动）。
    /// 未执行过 <see cref="Rebuild"/> 时为空定义集的指纹。
    /// </summary>
    public string ContentVersionHash => Volatile.Read(ref _snapshot).ContentVersionHash;

    public void Rebuild(IReadOnlyList<ModContentBundle> bundles, out ContentLoadReport report)
    {
        ArgumentNullException.ThrowIfNull(bundles);

        ContentLoadReport result = null!;
        lock (_gate)
        {
            var current = Volatile.Read(ref _snapshot);
            // 先在全新 Store 上合并 / 校验 / 级联剔除，全部成功后再原子替换引用；
            // 并发读取方要么看到上一份完整定义集，要么看到新定义集，不会读到半成品。
            var nextStore = new GameDefinitionStore();
            var merger = new ContentRegistryMerger();
            var mergeResult = merger.Merge(bundles, nextStore);

            var nextOwnerModIds = new Dictionary<(EContentCategory Category, string Id), string>();
            foreach (var (key, modId) in mergeResult.OwnerModIds)
            {
                nextOwnerModIds[key] = modId;
            }

            var validator = new ContentDefinitionValidator();
            // 迭代校验并级联剔除：底层定义（如 Effect/Buff/SkillAction）被剔除后，
            // 引用它的父定义（Skill/Card/Character/Battle）在同一轮 Rebuild 中一并剔除，杜绝悬空引用。
            // 每轮至少剔除一个定义才会继续，因此定义数量有限即必然收敛。
            var removedList = new List<ContentDefinitionValidationError>();
            var remainingErrors = new List<ContentDefinitionValidationError>();
            while (true)
            {
                var foundValidationErrors = validator.Validate(nextStore);
                if (foundValidationErrors.Count == 0)
                {
                    break;
                }

                var removedAny = false;
                var removedThisPass = new HashSet<(EContentCategory Category, string Id)>();
                foreach (var error in foundValidationErrors)
                {
                    var key = (error.Category, error.DefinitionId);
                    if (removedThisPass.Contains(key) || nextStore.Contains(error.Category, error.DefinitionId))
                    {
                        if (removedThisPass.Add(key))
                        {
                            nextStore.Remove(error.Category, error.DefinitionId);
                            nextOwnerModIds.Remove(key);
                            removedAny = true;
                        }

                        removedList.Add(error);
                    }
                    else if (!remainingErrors.Any(existing =>
                                 existing.Category == error.Category &&
                                 existing.DefinitionId == error.DefinitionId &&
                                 string.Equals(existing.Message, error.Message, StringComparison.Ordinal)))
                    {
                        remainingErrors.Add(error);
                    }
                }

                if (!removedAny)
                {
                    break;
                }
            }

            var nextVersion = current.DefinitionVersion + 1;
            var nextHash = ComputeFnv1a64Hex(BuildFingerprintPayload(category => CollectSortedIds(nextStore, category)));

            // 一次引用替换：Store / owner 映射 / 版本 / 指纹永远来自同一份快照。
            Volatile.Write(ref _snapshot, new RegistrySnapshot(nextStore, nextOwnerModIds, nextVersion, nextHash));
            result = new ContentLoadReport(
                Array.Empty<ModSkipEntry>(),
                mergeResult.IdConflicts,
                remainingErrors.ToArray(),
                Array.Empty<ScriptLoadError>(),
                removedList.ToArray());
        }

        report = result;
    }

    public bool Contains(EContentCategory category, string id) =>
        Volatile.Read(ref _snapshot).Store.Contains(category, id);

    bool IContentLookup.Contains(string category, string id)
    {
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        // 严格匹配枚举名称，拒绝数字串与逗号组合串。
        if (!StrictEnumNames.TryParse<EContentCategory>(category, out var contentCategory, allowCombinedFlags: false))
        {
            return false;
        }

        return Contains(contentCategory, id);
    }

    public bool TryGetOwnerModId(EContentCategory category, string id, out string modId)
    {
        if (id is null)
        {
            modId = null!;
            return false;
        }

        return Volatile.Read(ref _snapshot).OwnerModIds.TryGetValue((category, id), out modId!);
    }

    /// <summary>
    /// 按内容类别取当前生效定义集的 id，并按序数排序；排序保证指纹与注册顺序无关。
    /// </summary>
    private static IReadOnlyList<string> CollectSortedIds(GameDefinitionStore store, EContentCategory category)
    {
        IEnumerable<string> ids = category switch
        {
            EContentCategory.Character => store.Characters.Keys,
            EContentCategory.Enemy => store.Enemies.Keys,
            EContentCategory.Battle => store.Battles.Keys,
            EContentCategory.Event => store.Events.Keys,
            EContentCategory.Card => store.Cards.Keys,
            EContentCategory.Item => store.Items.Keys,
            EContentCategory.Skill => store.Skills.Keys,
            EContentCategory.Buff => store.Buffs.Keys,
            EContentCategory.Effect => store.Effects.Keys,
            EContentCategory.SkillAction => store.SkillActions.Keys,
            EContentCategory.Attribute => store.Attributes.Keys,
            EContentCategory.GameplayEffect => store.GameplayEffects.Keys,
            EContentCategory.GameplayTag => store.GameplayTags.Keys,
            EContentCategory.Story => store.Stories.Keys,
            EContentCategory.OrbType => store.OrbTypes.Keys,
            _ => Array.Empty<string>(),
        };

        var sorted = ids.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return sorted;
    }

    /// <summary>
    /// 拼接内容指纹载荷：按 <see cref="EContentCategory"/> 声明顺序逐类别一行「类别=数量」，
    /// 随后每行一个该类别已排序的定义 id。
    /// </summary>
    private static string BuildFingerprintPayload(Func<EContentCategory, IReadOnlyList<string>> idsByCategory)
    {
        var payload = new StringBuilder();
        foreach (var category in Enum.GetValues<EContentCategory>())
        {
            var ids = idsByCategory(category);
            payload.Append(category.ToString()).Append('=').Append(ids.Count).Append('\n');
            foreach (var id in ids)
            {
                payload.Append(id).Append('\n');
            }
        }

        return payload.ToString();
    }

    /// <summary>
    /// FNV-1a 64 位哈希（输入按 UTF-8 取字节），返回 16 位小写十六进制字符串。
    /// </summary>
    private static string ComputeFnv1a64Hex(string payload)
    {
        var hash = FnvOffsetBasis;
        foreach (var value in Encoding.UTF8.GetBytes(payload))
        {
            hash = unchecked((hash ^ value) * FnvPrime);
        }

        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }
}
