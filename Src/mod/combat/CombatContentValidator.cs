using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Combat;

/// <summary>
/// 战斗相关内容的形状校验。与 <c>ContentDefinitionValidator</c> 的引用完整性校验互补：
/// 这里只管战斗规格附加的约束（如主动链的档位配置）。
/// </summary>
public static class CombatContentValidator
{
    /// <summary>
    /// 规格 §5.1：主动链每项须有 skillId 且 <c>cooldown >= 1</c>。
    /// 空链视为「该角色没有主动技」，直接通过。
    /// </summary>
    public static bool TryValidateActiveSkillChain(CharacterDto character, out string? error)
    {
        ArgumentNullException.ThrowIfNull(character);

        for (var i = 0; i < character.ActiveSkillChain.Count; i++)
        {
            var entry = character.ActiveSkillChain[i];
            if (string.IsNullOrWhiteSpace(entry.SkillId))
            {
                error = $"角色 {character.Id} 的 activeSkillChain[{i}] 缺少 skillId。";
                return false;
            }

            if (entry.Cooldown < 1)
            {
                error = $"角色 {character.Id} 的 activeSkillChain[{i}] cooldown 必须大于等于 1。";
                return false;
            }
        }

        error = null;
        return true;
    }

    #region Heal 目标校验（规格 §1.3）

    /// <summary>
    /// 规格 §1.3：玩家侧治疗只能回队伍共享账本，内容必须写 <c>scope: Team</c>；
    /// 写成 <c>Single</c> / <c>All</c> 会被运行期软失败丢弃，这里在进战斗前先报出来。
    /// </summary>
    /// <remarks>
    /// 只检查「持有者一定是玩家角色」的两类内容：卡牌，以及角色主动链各档的技能。
    /// 独立技能的 <c>targetOverride.side</c> 是相对施法者的，敌人自愈同样写 <c>Self</c>，无法在此判定敌我，故跳过。
    /// </remarks>
    public static bool TryValidateHealTargeting(GameDefinitionRegistry definitions, out string? error)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        foreach (var (cardId, card) in definitions.Store.Cards)
        {
            if (IsLegalPlayerHealTargeting(card.TargetSide, card.TargetScope))
                continue;
            if (!card.SkillRefs.Any(skillRef => SkillYieldsHeal(definitions, skillRef.SkillId)))
                continue;

            error = $"卡牌 {cardId} 含治疗效果，玩家侧治疗的 targetScope 必须为 Team。";
            return false;
        }

        foreach (var (characterId, character) in definitions.Store.Characters)
        {
            foreach (var tier in character.ActiveSkillChain)
            {
                if (!definitions.Store.TryGetSkill(tier.SkillId, out var skill))
                    continue;

                // 缺省 targetOverride 视作 Self 单体（2026-07-28 决议），治疗会打到施法者自己的槽位上。
                var side = skill.TargetOverride?.Side ?? ETargetSide.Self;
                var scope = skill.TargetOverride?.Scope ?? ETargetScope.Self;
                if (IsLegalPlayerHealTargeting(side, scope))
                    continue;
                if (!SkillYieldsHeal(definitions, tier.SkillId))
                    continue;

                error = $"角色 {characterId} 的主动技 {tier.SkillId} 含治疗效果，targetOverride.scope 必须为 Team。";
                return false;
            }
        }

        foreach (var (itemId, item) in definitions.Store.Items)
        {
            var side = item.TargetSpec?.Side ?? ETargetSide.Self;
            var scope = item.TargetSpec?.Scope ?? ETargetScope.Self;
            if (!IsLegalPlayerHealTargeting(side, scope) &&
                item.UseSkillRefs.Any(skillRef => SkillYieldsHeal(definitions, skillRef.SkillId)))
            {
                error = $"道具 {itemId} 含治疗效果，targetSpec.scope 必须为 Team。";
                return false;
            }

            foreach (var skillRef in item.BattleStartSkillRefs)
            {
                if (!definitions.Store.TryGetSkill(skillRef.SkillId, out var skill))
                    continue;
                var skillSide = skill.TargetOverride?.Side ?? ETargetSide.Self;
                var skillScope = skill.TargetOverride?.Scope ?? ETargetScope.Self;
                if (IsLegalPlayerHealTargeting(skillSide, skillScope))
                    continue;
                if (!SkillYieldsHeal(definitions, skillRef.SkillId))
                    continue;

                error = $"遗物 {itemId} 的开战技能 {skillRef.SkillId} 含治疗效果，targetOverride.scope 必须为 Team。";
                return false;
            }
        }

        error = null;
        return true;
    }

    /// <summary>
    /// 弹珠阶段主动技准入校验：凡含非随机交互弃牌、或全部载荷动作在弹珠阶段均会被过滤空过的主动技，
    /// 必须显式标记 <c>cardPhaseOnly: true</c>，避免玩家在弹珠期白白消耗技能计数 S。
    /// </summary>
    public static bool TryValidateMarbleActiveSkills(GameDefinitionRegistry definitions, out string? error)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        foreach (var (characterId, character) in definitions.Store.Characters)
        {
            foreach (var tier in character.ActiveSkillChain)
            {
                if (!definitions.Store.TryGetSkill(tier.SkillId, out var skill) || skill.CardPhaseOnly)
                    continue;

                var hasInteractiveDiscard = false;
                var totalLeafOperations = 0;
                var filteredLeafOperations = 0;
                InspectSkillForMarblePhase(
                    definitions,
                    skill,
                    ref hasInteractiveDiscard,
                    ref totalLeafOperations,
                    ref filteredLeafOperations,
                    new HashSet<string>(StringComparer.Ordinal),
                    new HashSet<string>(StringComparer.Ordinal));

                if (hasInteractiveDiscard)
                {
                    error = $"角色 {characterId} 的主动技 {tier.SkillId} 包含交互弃牌，必须声明 cardPhaseOnly: true。";
                    return false;
                }

                if (totalLeafOperations > 0 && filteredLeafOperations == totalLeafOperations)
                {
                    error = $"角色 {characterId} 的主动技 {tier.SkillId} 全部动作在弹珠阶段空过，必须声明 cardPhaseOnly: true。";
                    return false;
                }
            }
        }

        error = null;
        return true;
    }

    private static void InspectSkillForMarblePhase(
        GameDefinitionRegistry definitions,
        SkillDto skill,
        ref bool hasInteractiveDiscard,
        ref int totalLeafOperations,
        ref int filteredLeafOperations,
        HashSet<string> visitedActions,
        HashSet<string> visitedEffects)
    {
        if (skill.ActionRefs.Count > 0)
        {
            foreach (var actionRef in skill.ActionRefs)
                InspectActionForMarblePhase(definitions, actionRef.ActionId, actionRef.Params,
                    ref hasInteractiveDiscard, ref totalLeafOperations, ref filteredLeafOperations, visitedActions);
            return;
        }

        foreach (var effectRef in skill.EffectRefs)
            InspectEffectForMarblePhase(definitions, effectRef.EffectId, effectRef.Params,
                ref hasInteractiveDiscard, ref totalLeafOperations, ref filteredLeafOperations, visitedEffects);
    }

    private static void InspectActionForMarblePhase(
        GameDefinitionRegistry definitions,
        string actionId,
        IReadOnlyDictionary<string, object>? refParams,
        ref bool hasInteractiveDiscard,
        ref int totalLeafOperations,
        ref int filteredLeafOperations,
        HashSet<string> visited)
    {
        if (!visited.Add(actionId) || !definitions.Store.TryGetSkillAction(actionId, out var action))
            return;

        if (action.Kind == ESkillActionKind.ChainActions)
        {
            foreach (var child in action.ActionRefs)
                InspectActionForMarblePhase(definitions, child.ActionId, child.Params,
                    ref hasInteractiveDiscard, ref totalLeafOperations, ref filteredLeafOperations, visited);
            return;
        }

        totalLeafOperations++;
        var merged = ContentParameters.Merge(action.Params, refParams);
        if (action.Kind is ESkillActionKind.Discard or ESkillActionKind.DiscardAndRecord &&
            !DiscardSelection.ReadFlag(merged, "random"))
        {
            hasInteractiveDiscard = true;
        }

        if (IsActionFilteredInMarble(action.Kind, merged))
            filteredLeafOperations++;
    }

    private static void InspectEffectForMarblePhase(
        GameDefinitionRegistry definitions,
        string effectId,
        IReadOnlyDictionary<string, object>? refParams,
        ref bool hasInteractiveDiscard,
        ref int totalLeafOperations,
        ref int filteredLeafOperations,
        HashSet<string> visited)
    {
        if (!visited.Add(effectId) || !definitions.Store.TryGetEffect(effectId, out var effect))
            return;

        if (effect.Kind == EEffectKind.ChainEffects)
        {
            foreach (var child in effect.EffectRefs)
                InspectEffectForMarblePhase(definitions, child.EffectId, child.Params,
                    ref hasInteractiveDiscard, ref totalLeafOperations, ref filteredLeafOperations, visited);
            return;
        }

        totalLeafOperations++;
        var merged = ContentParameters.Merge(effect.Params, refParams);
        if (effect.Kind == EEffectKind.Discard && !DiscardSelection.ReadFlag(merged, "random"))
            hasInteractiveDiscard = true;

        if (IsEffectFilteredInMarble(effect.Kind, merged))
            filteredLeafOperations++;
    }

    private static bool IsActionFilteredInMarble(ESkillActionKind kind, IReadOnlyDictionary<string, object> merged)
    {
        if (kind is ESkillActionKind.Draw or ESkillActionKind.Discard or ESkillActionKind.DiscardAndRecord
            or ESkillActionKind.DrawByDiscard or ESkillActionKind.FillHand
            or ESkillActionKind.ModifyDrawCount or ESkillActionKind.ModifyDrawCountByDiscard)
        {
            return true;
        }

        if (kind == ESkillActionKind.GainResource)
        {
            var resource = merged.TryGetValue("resource", out var value) && value is not null
                ? (value.ToString() ?? string.Empty).Trim().ToLowerInvariant()
                : "energy";
            return resource == "energy";
        }

        return false;
    }

    private static bool IsEffectFilteredInMarble(EEffectKind kind, IReadOnlyDictionary<string, object> merged)
    {
        if (kind is EEffectKind.Draw or EEffectKind.Discard or EEffectKind.ModifyDrawCount or EEffectKind.ModifyDrawCountByDiscard)
            return true;

        if (kind == EEffectKind.GainResource)
        {
            var resource = merged.TryGetValue("resource", out var value) && value is not null
                ? (value.ToString() ?? string.Empty).Trim().ToLowerInvariant()
                : "energy";
            return resource == "energy";
        }

        return false;
    }

    private static bool IsLegalPlayerHealTargeting(ETargetSide side, ETargetScope scope) =>
        side is not (ETargetSide.Self or ETargetSide.Ally) || scope is ETargetScope.Team;

    private static bool SkillYieldsHeal(GameDefinitionRegistry definitions, string skillId)
    {
        if (!definitions.Store.TryGetSkill(skillId, out var skill))
            return false;

        var visitedEffects = new HashSet<string>(StringComparer.Ordinal);
        if (skill.EffectRefs.Any(effectRef => EffectYieldsHeal(definitions, effectRef.EffectId, visitedEffects)))
            return true;

        var visitedActions = new HashSet<string>(StringComparer.Ordinal);
        return skill.ActionRefs.Any(actionRef => ActionYieldsHeal(definitions, actionRef.ActionId, actionRef.Params, visitedActions));
    }

    private static bool ActionYieldsHeal(
        GameDefinitionRegistry definitions,
        string actionId,
        IReadOnlyDictionary<string, object>? refParams,
        HashSet<string> visited)
    {
        if (!visited.Add(actionId) || !definitions.Store.TryGetSkillAction(actionId, out var action))
            return false;

        var merged = ContentParameters.Merge(action.Params, refParams);
        if (action.Kind == ESkillActionKind.ApplyGameplayEffect &&
            merged.TryGetValue("gameplayEffectId", out var raw) &&
            raw is not null &&
            definitions.Store.TryGetGameplayEffect(raw.ToString() ?? string.Empty, out var ge) &&
            ge.DurationPolicy == EDurationPolicy.Instant &&
            ge.Modifiers.Any(m =>
                string.Equals(m.AttributeId, KemoCard.Domain.Gas.AttributeIds.Health, StringComparison.Ordinal) &&
                m.Operation == KemoCard.Frame.Gas.EAttributeModifierOp.Add &&
                m.Magnitude.Kind == EMagnitudeKind.Scalar &&
                m.Magnitude.Scalar > 0f))
        {
            return true;
        }

        return action.ActionRefs.Any(child => ActionYieldsHeal(definitions, child.ActionId, child.Params, visited));
    }

    private static bool EffectYieldsHeal(GameDefinitionRegistry definitions, string effectId, HashSet<string> visited)
    {
        if (!visited.Add(effectId) || !definitions.Store.TryGetEffect(effectId, out var effect))
            return false;
        if (effect.Kind is EEffectKind.Heal)
            return true;

        return effect.EffectRefs.Any(child => EffectYieldsHeal(definitions, child.EffectId, visited));
    }

    #endregion
}