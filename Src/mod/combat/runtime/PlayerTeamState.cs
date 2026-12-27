using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Gas;

namespace KemoCard.Mod.Combat.Runtime;

public sealed class PlayerTeamState
{
    private readonly CharacterBattleInstance[] _characters;

    public AbilitySystemComponent Asc { get; }
    public int SharedHp => (int)MathF.Round(Asc.GetCurrentValue(AttributeIds.Health));
    public int MaxHp => (int)MathF.Round(Asc.GetCurrentValue(AttributeIds.MaxHealth));
    public CombatDomain? ActiveDomain { get; set; }
    public IReadOnlyList<CharacterBattleInstance> Characters => _characters;
    public TeamCardPiles CardPiles { get; }

    /// <summary>
    /// 存活判定必须用未取整的账本值：<see cref="SharedHp"/> 走 <c>MathF.Round</c>（银行家舍入），
    /// 账本剩 0.5 时会被舍入为 0，导致队伍在还有血量时被判负。
    /// </summary>
    public bool IsDefeated => SharedHpExact <= 0f;

    /// <summary>
    /// BattleStart 通道约束（规格 §1.2）：被动/修饰技能禁止读写 SharedHp。
    /// 置位期间伤害与治疗一律无操作，仅累加 <see cref="BlockedSharedHpWriteCount"/>。
    /// </summary>
    public bool SharedHpLocked { get; set; }

    /// <summary>写锁期间被拦截的 SharedHp 写入次数，供诊断与测试断言。</summary>
    public int BlockedSharedHpWriteCount { get; private set; }

    /// <summary>
    /// 规格 §1.3：治疗只能回队伍账本。点名玩家槽位的治疗被软失败丢弃时累加，供诊断与测试断言。
    /// </summary>
    public int RejectedSlotHealCount { get; private set; }

    /// <summary>账本的未取整值。分槽结算需要它做工作血量基准，避免每槽都吃一次取整误差。</summary>
    internal float SharedHpExact => Asc.GetCurrentValue(AttributeIds.Health);

    public PlayerTeamState(
        IReadOnlyList<CharacterBattleInstance> characters,
        int sharedMaxHp,
        AbilitySystemComponent? teamAsc = null)
    {
        ArgumentNullException.ThrowIfNull(characters);
        if (characters.Count == 0)
            throw new ArgumentException("至少一名角色。", nameof(characters));
        if (sharedMaxHp <= 0)
            throw new ArgumentOutOfRangeException(nameof(sharedMaxHp));
        _characters = characters.ToArray();
        CardPiles = new TeamCardPiles(_characters);
        for (var i = 0; i < _characters.Length; i++)
            _characters[i].JoinTeamPiles(CardPiles, i);
        CardPiles.ReturnExcessHandCards();
        Asc = teamAsc ?? new CombatAscFactory().CreateTeamAsc(
            new Dictionary<string, AttributeDefDto>(StringComparer.Ordinal),
            sharedMaxHp);

        // PartyCountScaled 取值（「队伍每有 1 名 X 角色 → 自身 +N」）需要队伍视角：
        // 上阵名单在战斗内固定，因此这里一次性把查询函数绑给每个角色，buff 修正按回合重估时自动刷新。
        // TeamMaxHealthScaled（2026-09-25）同样需要队伍视角，但取快照：只在 buff 创建时读一次。
        foreach (var character in _characters)
        {
            character.BindPartyCountQuery(CountMatchingMembers);
            character.BindTeamMaxHealthQuery(() => MaxHp);
            character.BindTeamBuffStacksQuery(CountTeamBuffStacks);
        }
    }

    /// <summary>全队所有角色身上指定 Buff 的非休眠层数之和（供 <c>BuffStacksScaled teamWide: true</c>）。</summary>
    public int CountTeamBuffStacks(string buffId)
    {
        if (string.IsNullOrWhiteSpace(buffId))
            return 0;

        var total = 0;
        foreach (var character in _characters)
        {
            foreach (var instance in character.Buffs.All)
            {
                if (!instance.IsDormant &&
                    string.Equals(instance.Def.Id, buffId, StringComparison.Ordinal))
                {
                    total += instance.Stacks;
                }
            }
        }

        return total;
    }

    /// <summary>
    /// 统计上阵名单中命中元素/种族筛选的角色数（未配置的维度不参与筛选）。
    /// 描述约定（2026-09-25）：两个维度都配置时**默认取"或"**（「黄属性·动物」= 黄 或 动物），
    /// 只有显式写「且」时才由 <paramref name="matchAll"/> 取且。含调用者自己、不封顶。
    /// </summary>
    public int CountMatchingMembers(int elementFlags, int raceFlags, bool matchAll)
    {
        var hasElementFilter = elementFlags != 0;
        var hasRaceFilter = raceFlags != 0;
        var count = 0;
        foreach (var character in _characters)
        {
            var elementMatched = hasElementFilter &&
                (character.Element & (EElement)elementFlags) != EElement.None;
            var raceMatched = hasRaceFilter &&
                (character.Race & (ERace)raceFlags) != ERace.None;

            // 只把**已配置**的维度纳入判定（未配置的维度不参与，单维度时两种组合都只看该维度）。
            var matched = (hasElementFilter, hasRaceFilter) switch
            {
                (false, false) => true,
                (true, false) => elementMatched,
                (false, true) => raceMatched,
                _ => matchAll ? elementMatched && raceMatched : elementMatched || raceMatched,
            };
            if (matched)
                count++;
        }

        return count;
    }

    /// <summary>
    /// 唯一的账本扣血入口（规格 §1.2）。取 <see cref="float"/> 是为了让分槽结算保留 GAS 公式算出的小数，
    /// 多槽 AoE 才不会每槽都吃一次取整误差。
    /// </summary>
    public void ApplySharedDamage(float amount)
    {
        if (amount <= 0f)
            return;
        if (SharedHpLocked)
        {
            BlockedSharedHpWriteCount++;
            return;
        }

        if (IsDefeated)
            return;
        WriteSharedHp(MathF.Max(0f, SharedHpExact - amount));
    }

    public void HealShared(float amount)
    {
        if (amount <= 0f)
            return;
        if (SharedHpLocked)
        {
            BlockedSharedHpWriteCount++;
            return;
        }

        if (IsDefeated)
            return;
        WriteSharedHp(MathF.Min(Asc.GetCurrentValue(AttributeIds.MaxHealth), SharedHpExact + amount));
    }

    /// <summary>规格 §1.3：点名玩家槽位的治疗软失败，只记一次诊断计数。</summary>
    internal void CountRejectedSlotHeal() => RejectedSlotHealCount++;

    /// <summary>
    /// 规格 §1.2 第 3 步：按当时 <see cref="MaxHp"/> 冻结账本并补满一次。
    /// 这是唯一合法的补满入口，不受 <see cref="SharedHpLocked"/> 影响。
    /// </summary>
    public void FreezeAndFillSharedHp() =>
        WriteSharedHp(Asc.GetCurrentValue(AttributeIds.MaxHealth));

    /// <summary>共享生命变化后通知（供战斗模拟器刷新生命比例休眠条件）。</summary>
    internal Action? OnSharedHpChanged { get; set; }

    /// <summary>账本是资源余量：同步基础值与当前值，防止回合重算恢复旧生命值。</summary>
    internal void WriteSharedHp(float value)
    {
        var delta = value - SharedHpExact;
        Asc.SetBaseValue(AttributeIds.Health, Asc.GetBaseValue(AttributeIds.Health) + delta);
        Asc.Attributes.SetCurrentValue(AttributeIds.Health, value);
        OnSharedHpChanged?.Invoke();
    }
}