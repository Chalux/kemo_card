using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Combat.Condition;

/// <summary>
/// 战斗域内置条件类型（2026-09-21 启用；此前 v1 刻意留空）。
/// </summary>
/// <remarks>
/// 效果（<c>EffectDto.conditions</c>）在战斗内求值，用于「本回合打出过 N 张某属性卡」这类门闩——
/// 莱因哈特被动2 即 <c>CardPlayedThisTurn</c>。
/// 未知类型/参数非法一律视为<b>不通过</b>（运行期保守失败），内容准入阶段由
/// <c>ContentDefinitionValidator</c> 提前报错。
/// </remarks>
public static class BuiltinCombatConditions
{
    /// <summary>「本回合打出过 N 张指定属性的卡」：参数 <c>{ count, elementAny? }</c>。</summary>
    public const string CardPlayedThisTurn = "CardPlayedThisTurn";

    /// <summary>「自身当前标记队列有至少 N 张卡」：参数 <c>{ count, elementAny? }</c>。</summary>
    public const string CardsQueuedForExecution = "CardsQueuedForExecution";

    /// <summary>
    /// 「本回合连携达到 N 档」：参数 <c>{ tier, elementAny? }</c>。
    /// <c>tier</c> = 该属性的参与人数下限（2/3/4 = 二/三/四连携档）；
    /// <c>elementAny</c> 缺省时按<b>当前正在结算的卡牌</b>的属性判定（冯·诺依曼被动2）。
    /// </summary>
    public const string ChainTierAtLeast = "ChainTierAtLeast";

    /// <summary>
    /// 「属性/种族身份匹配」（2026-09-26 统一）：参数
    /// <c>{ elementAny?, raceAny?, raceAll?, matchAll?, partyMinCount?, partyElementAny?, partyRaceAny? }</c>。
    /// 判定主体 = <see cref="ICombatCondContext.SubjectElementFlags"/> /
    /// <see cref="ICombatCondContext.SubjectRaceFlags"/>（效果条件缺省为来源角色；目标筛选逐候选；
    /// buff 持有者条件为持有者）。队伍人数门闩与主体维度取"且"，只配人数时完全由人数决定。
    /// 所有「某元素/某种族特殊加成」一律走这条，不再为每个效果单写条件。
    /// </summary>
    public const string IdentityMatch = "IdentityMatch";

    /// <summary>
    /// 「当前充能球触发批次里包含指定球」（2026-09-26 新增）：参数
    /// <c>{ elementAny?: ["Yellow"], orbTypeId?: "yellow" }</c>（<b>至少一项</b>；两者都给时取"且"）。
    /// </summary>
    /// <remarks>
    /// 判定区间 = 一次触发（<c>OrbRuntime.Trigger</c>）清空队列后、<c>onOrbTriggered</c> 钩子的求值期间：
    /// 批次记录在钩子前后开关，因此只有挂在 <c>onOrbTriggered</c> 上的效果（含 <c>oncePerTurn</c>）读得到，
    /// 逐球触发效果与钩子之外一律不通过。「这次触发里有没有黄球 → 给护盾」这类效果用它表达
    /// （爱因斯坦凝析 buff 即 <c>elementAny: ["Yellow"]</c>）。
    /// </remarks>
    public const string OrbTriggered = "OrbTriggered";

    /// <summary>
    /// 「条件主体上一回合受到过敌方伤害」（2026-09-26 新增）：<b>无参数</b>。
    /// </summary>
    /// <remarks>
    /// 上下文保留主体的阵营与索引（效果条件 = 来源，目标筛选 = 候选，Buff 休眠 = 持有者）；
    /// 非玩家主体与无模拟上下文一律不通过。记账口径与 <c>onDamaged</c> 一致：
    /// 玩家槽位 + 敌方来源 + 非自我结算的敌方伤害（护盾完全抵消也算"挨了这一下"）。
    /// 账期由回合边界滚动——上一回合记的账在下一回合开始时转入可读账（爱因斯坦被动2 用它）。
    /// 目标筛选逐候选查询，敌方来源不能借用同索引的玩家账本。
    /// </remarks>
    public const string TookDamageLastTurn = "TookDamageLastTurn";

    /// <summary>存活敌人中是否存在指定 Buff 标签；params: { tag, exists? }。</summary>
    public const string EnemyHasBuffTag = "EnemyHasBuffTag";

    /// <summary>效果目标是否持有指定 Buff 标签；params: { tag, exists? }。按目标逐个求值。</summary>
    public const string TargetHasBuffTag = "TargetHasBuffTag";

    /// <summary>效果目标身上的负面 Buff 数量；params: { count }。按目标逐个求值。</summary>
    public const string TargetDebuffCountAtLeast = "TargetDebuffCountAtLeast";

    public const string CrescendoAtLeast = "CrescendoAtLeast";
    public const string DecrescendoAtLeast = "DecrescendoAtLeast";
    public const string DecrescendoExact = "DecrescendoExact";
    public const string TurnInCycle = "TurnInCycle";
    public const string PlayedCardCostExact = "PlayedCardCostExact";
    public const string PlayedCardCostAtLeast = "PlayedCardCostAtLeast";
    /// <summary>「当前结算卡牌实际支付费用 ≤ cost」：参数 <c>{ cost: int }</c>（允许 0 与负数，供 [镜面]）。</summary>
    public const string PlayedCardCostAtMost = "PlayedCardCostAtMost";
    /// <summary>「当前结算卡牌带有 [镜面] 词条」。</summary>
    public const string PlayedCardHasMirror = "PlayedCardHasMirror";
    /// <summary>「本轮弹珠累计 Count（向下取整）≥ count」：参数 <c>{ count: int ≥ 0 }</c>。</summary>
    public const string MarbleCountAtLeast = "MarbleCountAtLeast";
    /// <summary>「队伍当前生命 / 最大生命 ≤ ratio」：参数 <c>{ ratio: (0, 1] }</c>。</summary>
    public const string TeamHpRatioAtMost = "TeamHpRatioAtMost";
    public const string TeamHpRatioAbove = "TeamHpRatioAbove";
    public const string OrbQueueCount = "OrbQueueCount";
    public const string ChargePegPresent = "ChargePegPresent";
    public const string ChargePegTriggeredLastTurn = "ChargePegTriggeredLastTurn";
    public const string HasShieldOrTaunt = "HasShieldOrTaunt";
    public const string HasTaunt = "HasTaunt";
    public const string ActiveSkillCastThisTurn = "ActiveSkillCastThisTurn";
    public const string BuffStacksAtLeast = "BuffStacksAtLeast";
    public const string EnemyDebuffCountAtLeast = "EnemyDebuffCountAtLeast";
    public const string CounteredLastTurn = "CounteredLastTurn";
    public const string CCountAtLeast = "CCountAtLeast";
    public const string HasFollowUp = "HasFollowUp";
    public const string SettledCardMatches = "SettledCardMatches";
    public const string PartyCountAtLeast = "PartyCountAtLeast";

    public static void RegisterAll(ConditionRegistry<ICombatCondContext> registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        registry.Register(CondTypeHandler.Create<ICombatCondContext, EnemyBuffTagArgs>(
            EnemyHasBuffTag, "COND_ENEMY_BUFF_TAG_SHORT", "COND_ENEMY_BUFF_TAG_LONG",
            TryParseEnemyBuffTag, (args, context) => new LeafEvalData
            { Passed = context.AnyLivingEnemyHasBuffTag(args.Tag) == args.Exists, Fill = [args.Tag, args.Exists] }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, EnemyBuffTagArgs>(
            TargetHasBuffTag, "COND_TARGET_BUFF_TAG_SHORT", "COND_TARGET_BUFF_TAG_LONG",
            TryParseEnemyBuffTag, (args, context) => new LeafEvalData
            { Passed = context.TargetHasBuffTag(args.Tag, args.Exists), Fill = [args.Tag, args.Exists] },
            targetScoped: true));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IntMinArgs>(
            TargetDebuffCountAtLeast, "COND_TARGET_DEBUFF_COUNT_SHORT", "COND_TARGET_DEBUFF_COUNT_LONG",
            (JsonElement args, string path, out IntMinArgs? parsed, out string? error) =>
                TryParseIntMin(args, path, "count", 1, out parsed, out error),
            (args, context) => new LeafEvalData
            {
                Passed = context.TargetDebuffCount >= args.Min,
                Fill = [context.TargetDebuffCount, args.Min],
                Progress = new ConditionProgress(Math.Min(context.TargetDebuffCount, args.Min), args.Min),
            },
            targetScoped: true));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, CardPlayedArgs>(
            CardPlayedThisTurn,
            "COND_CARD_PLAYED_THIS_TURN_SHORT",
            "COND_CARD_PLAYED_THIS_TURN_LONG",
            TryParseCardPlayed,
            CheckCardPlayed));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, CardPlayedArgs>(
            CardsQueuedForExecution,
            "COND_CARDS_QUEUED_SHORT",
            "COND_CARDS_QUEUED_LONG",
            TryParseCardPlayed,
            CheckCardsQueued));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, ChainTierArgs>(
            ChainTierAtLeast,
            "COND_CHAIN_TIER_SHORT",
            "COND_CHAIN_TIER_LONG",
            TryParseChainTier,
            CheckChainTier));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IdentityArgs>(
            IdentityMatch,
            "COND_IDENTITY_SHORT",
            "COND_IDENTITY_LONG",
            TryParseIdentity,
            CheckIdentity));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, OrbTriggeredArgs>(
            OrbTriggered,
            "COND_ORB_TRIGGERED_SHORT",
            "COND_ORB_TRIGGERED_LONG",
            TryParseOrbTriggered,
            CheckOrbTriggered));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, NoArgs>(
            TookDamageLastTurn,
            "COND_TOOK_DAMAGE_SHORT",
            "COND_TOOK_DAMAGE_LONG",
            TryParseNoArgs,
            CheckTookDamageLastTurn));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IntMinArgs>(
            CrescendoAtLeast, "COND_CRESCENDO_AT_LEAST_SHORT", "COND_CRESCENDO_AT_LEAST_LONG",
            (JsonElement args, string path, out IntMinArgs? parsed, out string? error) => TryParseIntMin(args, path, "level", 1, out parsed, out error),
            (args, ctx) => new LeafEvalData
            {
                Passed = ctx.CrescendoLevel >= args.Min,
                Fill = [ctx.CrescendoLevel, args.Min],
                Progress = new ConditionProgress(Math.Min(ctx.CrescendoLevel, args.Min), args.Min),
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IntMinArgs>(
            DecrescendoAtLeast, "COND_DECRESCENDO_AT_LEAST_SHORT", "COND_DECRESCENDO_AT_LEAST_LONG",
            (JsonElement args, string path, out IntMinArgs? parsed, out string? error) => TryParseIntMin(args, path, "level", 1, out parsed, out error),
            (args, ctx) => new LeafEvalData
            {
                Passed = ctx.DecrescendoLevel >= args.Min,
                Fill = [ctx.DecrescendoLevel, args.Min],
                Progress = new ConditionProgress(Math.Min(ctx.DecrescendoLevel, args.Min), args.Min),
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IntExactArgs>(
            DecrescendoExact, "COND_DECRESCENDO_EXACT_SHORT", "COND_DECRESCENDO_EXACT_LONG",
            (JsonElement args, string path, out IntExactArgs? parsed, out string? error) => TryParseIntExact(args, path, "level", out parsed, out error),
            (args, ctx) => new LeafEvalData
            {
                Passed = ctx.DecrescendoLevel == args.Value,
                Fill = [ctx.DecrescendoLevel, args.Value],
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, TurnInCycleArgs>(
            TurnInCycle, "COND_TURN_IN_CYCLE_SHORT", "COND_TURN_IN_CYCLE_LONG",
            TryParseTurnInCycle,
            CheckTurnInCycle));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, PlayedCostExactArgs>(
            PlayedCardCostExact, "COND_COST_EXACT_SHORT", "COND_COST_EXACT_LONG",
            TryParsePlayedCostExact,
            CheckPlayedCostExact));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IntMinArgs>(
            PlayedCardCostAtLeast, "COND_COST_AT_LEAST_SHORT", "COND_COST_AT_LEAST_LONG",
            (JsonElement args, string path, out IntMinArgs? parsed, out string? error) => TryParseIntMin(args, path, "cost", 0, out parsed, out error),
            (args, ctx) => new LeafEvalData
            {
                Passed = ctx.CurrentCardPaidCost >= args.Min,
                Fill = [ctx.CurrentCardPaidCost, args.Min],
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IntExactArgs>(
            PlayedCardCostAtMost, "COND_PLAYED_COST_MAX_SHORT", "COND_PLAYED_COST_MAX_LONG",
            (JsonElement args, string path, out IntExactArgs? parsed, out string? error) => TryParseIntExact(args, path, "cost", out parsed, out error),
            (args, ctx) => new LeafEvalData
            {
                Passed = ctx.CurrentCardPaidCost <= args.Value,
                Fill = [ctx.CurrentCardPaidCost, args.Value],
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IntMinArgs>(
            MarbleCountAtLeast, "COND_MARBLE_COUNT_MIN_SHORT", "COND_MARBLE_COUNT_MIN_LONG",
            (JsonElement args, string path, out IntMinArgs? parsed, out string? error) => TryParseIntMin(args, path, "count", 0, out parsed, out error),
            (args, ctx) =>
            {
                var count = ctx.MarbleCount;
                return new LeafEvalData
                {
                    Passed = count >= args.Min,
                    Fill = [count, args.Min],
                    Progress = new ConditionProgress(Math.Min(count, args.Min), args.Min),
                };
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, FloatMaxArgs>(
            TeamHpRatioAtMost, "COND_TEAM_HP_RATIO_AT_MOST_SHORT", "COND_TEAM_HP_RATIO_AT_MOST_LONG",
            (JsonElement args, string path, out FloatMaxArgs? parsed, out string? error) =>
                TryParseFloatRange(args, path, "ratio", 0f, 1f, out parsed, out error),
            (args, ctx) =>
            {
                var ratio = ctx.TeamHpRatio;
                return new LeafEvalData
                {
                    Passed = ratio <= args.Max + 1e-5f,
                    Fill = [MathF.Round(ratio * 100f), MathF.Round(args.Max * 100f)],
                };
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, FloatMaxArgs>(
            TeamHpRatioAbove, "COND_TEAM_HP_RATIO_ABOVE_SHORT", "COND_TEAM_HP_RATIO_ABOVE_LONG",
            (JsonElement args, string path, out FloatMaxArgs? parsed, out string? error) =>
                TryParseFloatRange(args, path, "ratio", 0f, 1f, out parsed, out error),
            (args, ctx) =>
            {
                var ratio = ctx.TeamHpRatio;
                return new LeafEvalData
                {
                    Passed = ratio > args.Max + 1e-5f,
                    Fill = [MathF.Round(ratio * 100f), MathF.Round(args.Max * 100f)],
                };
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, OrbQueueCountArgs>(
            OrbQueueCount, "COND_ORB_QUEUE_COUNT_SHORT", "COND_ORB_QUEUE_COUNT_LONG",
            TryParseOrbQueueCount,
            (args, ctx) =>
            {
                var count = ctx.OrbQueueCount;
                var ok = (args.Exact is not { } exact || count == exact) &&
                         (args.Min is not { } min || count >= min) &&
                         (args.Max is not { } max || count <= max);
                return new LeafEvalData { Passed = ok, Fill = [count] };
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, ChargePegPresentArgs>(
            ChargePegPresent, "COND_CHARGE_PEG_PRESENT_SHORT", "COND_CHARGE_PEG_PRESENT_LONG",
            TryParseChargePegPresent,
            (args, ctx) => new LeafEvalData { Passed = ctx.HasChargePegMatching(args.CombatEffectPrefix) == args.Expected }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, NoArgs>(
            ChargePegTriggeredLastTurn, "COND_CHARGE_PEG_LAST_TURN_SHORT", "COND_CHARGE_PEG_LAST_TURN_LONG",
            TryParseNoArgs,
            (_, ctx) => new LeafEvalData { Passed = ctx.ChargePegTriggeredLastTurn }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, NoArgs>(
            HasShieldOrTaunt, "COND_HAS_SHIELD_OR_TAUNT_SHORT", "COND_HAS_SHIELD_OR_TAUNT_LONG",
            TryParseNoArgs,
            (_, ctx) => new LeafEvalData { Passed = ctx.SubjectHasShieldOrTaunt() }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, NoArgs>(
            HasTaunt, "COND_HAS_TAUNT_SHORT", "COND_HAS_TAUNT_LONG",
            TryParseNoArgs,
            (_, ctx) => new LeafEvalData { Passed = ctx.SubjectHasTaunt() }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, NoArgs>(
            PlayedCardHasMirror, "COND_PLAYED_MIRROR_SHORT", "COND_PLAYED_MIRROR_LONG",
            TryParseNoArgs,
            (_, ctx) => new LeafEvalData { Passed = ctx.CurrentCardHasMirror }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, BoolFlagArgs>(
            ActiveSkillCastThisTurn, "COND_ACTIVE_SKILL_CAST_SHORT", "COND_ACTIVE_SKILL_CAST_LONG",
            (JsonElement args, string path, out BoolFlagArgs? parsed, out string? error) => TryParseOptionalBoolFlag(args, path, "selfOnly", false, out parsed, out error),
            (args, ctx) => new LeafEvalData { Passed = ctx.ActiveSkillCastThisTurn(args.Expected) }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, BuffStacksArgs>(
            BuffStacksAtLeast, "COND_BUFF_STACKS_SHORT", "COND_BUFF_STACKS_LONG",
            TryParseBuffStacks,
            (args, ctx) =>
            {
                var stacks = ctx.GetBuffStacks(args.BuffId, args.TeamWide);
                return new LeafEvalData
                {
                    Passed = stacks >= args.Stacks,
                    Fill = [stacks, args.Stacks],
                    Progress = new ConditionProgress(Math.Min(stacks, args.Stacks), args.Stacks),
                };
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, EnemyDebuffCountArgs>(
            EnemyDebuffCountAtLeast, "COND_ENEMY_DEBUFF_COUNT_SHORT", "COND_ENEMY_DEBUFF_COUNT_LONG",
            TryParseEnemyDebuffCount,
            (args, ctx) => new LeafEvalData
            {
                Passed = args.SubjectOnly
                    ? ctx.TargetEnemyHasDebuffCountAtLeast(args.Count)
                    : ctx.MaxLivingEnemyDebuffCount >= args.Count,
                Fill = [ctx.MaxLivingEnemyDebuffCount, args.Count],
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, NoArgs>(
            CounteredLastTurn, "COND_COUNTERED_LAST_TURN_SHORT", "COND_COUNTERED_LAST_TURN_LONG",
            TryParseNoArgs,
            (_, ctx) => new LeafEvalData { Passed = ctx.CounteredLastTurn }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, IntMinArgs>(
            CCountAtLeast, "COND_C_COUNT_AT_LEAST_SHORT", "COND_C_COUNT_AT_LEAST_LONG",
            (JsonElement args, string path, out IntMinArgs? parsed, out string? error) => TryParseIntMin(args, path, "count", 0, out parsed, out error),
            (args, ctx) => new LeafEvalData
            {
                Passed = ctx.CurrentCCount >= args.Min,
                Fill = [ctx.CurrentCCount, args.Min],
                Progress = new ConditionProgress(Math.Min(ctx.CurrentCCount, args.Min), args.Min),
            }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, BoolFlagArgs>(
            HasFollowUp, "COND_HAS_FOLLOW_UP_SHORT", "COND_HAS_FOLLOW_UP_LONG",
            (JsonElement args, string path, out BoolFlagArgs? parsed, out string? error) => TryParseOptionalBoolFlag(args, path, "expected", true, out parsed, out error),
            (args, ctx) => new LeafEvalData { Passed = ctx.SubjectHasFollowUp() == args.Expected }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, SettledCardArgs>(
            SettledCardMatches, "COND_SETTLED_CARD_SHORT", "COND_SETTLED_CARD_LONG",
            TryParseSettledCard,
            (args, ctx) => new LeafEvalData { Passed = ctx.LastSettledCardMatches(args.ElementFlags, args.RaceFlags, args.CardTypeNames) }));

        registry.Register(CondTypeHandler.Create<ICombatCondContext, PartyCountArgs>(
            PartyCountAtLeast, "COND_PARTY_COUNT_SHORT", "COND_PARTY_COUNT_LONG",
            TryParsePartyCount,
            (args, ctx) =>
            {
                var actual = ctx.CountPartyIdentityMatches(args.ElementFlags, args.RaceFlags, args.MatchAll);
                return new LeafEvalData
                {
                    Passed = actual >= args.Count,
                    Fill = [actual, args.Count],
                    Progress = new ConditionProgress(Math.Min(actual, args.Count), args.Count),
                };
            }));
    }

    private sealed record CardPlayedArgs(int Count, int ElementFlags, int RaceFlags, bool TeamWide, bool DistinctActors, bool MatchAll);

    private static bool TryParseCardPlayed(
        JsonElement args,
        string sourcePath,
        out CardPlayedArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象，例如 {{ \"count\": 2, \"elementAny\": [\"Yellow\"] }}";
            return false;
        }

        var count = 0;
        var elementFlags = 0;
        var raceFlags = 0;
        var teamWide = false;
        var distinctActors = false;
        var matchAll = false;
        foreach (var property in args.EnumerateObject())
        {
            switch (property.Name)
            {
                case "count":
                    if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out count) || count < 1)
                    {
                        error = $"{sourcePath}.count: 须为 ≥ 1 的整数";
                        return false;
                    }

                    break;
                case "elementAny":
                    if (!TryParseElementFlags(property.Value, sourcePath, out elementFlags, out error))
                        return false;
                    break;
                case "raceAny":
                    if (!TryParseEnumList<ERace>(property.Value, $"{sourcePath}.raceAny", out var races, out error))
                        return false;
                    foreach (var race in races!)
                        raceFlags |= (int)race;
                    break;
                case "teamWide":
                    if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.teamWide: 须为布尔值";
                        return false;
                    }

                    teamWide = property.Value.GetBoolean();
                    break;
                case "distinctActors":
                    if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.distinctActors: 须为布尔值";
                        return false;
                    }

                    distinctActors = property.Value.GetBoolean();
                    break;
                case "matchAll":
                    if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.matchAll: 须为布尔值";
                        return false;
                    }

                    matchAll = property.Value.GetBoolean();
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{property.Name}'";
                    return false;
            }
        }

        if (count == 0)
        {
            error = $"{sourcePath}.count: 缺失（须为 ≥ 1 的整数）";
            return false;
        }

        parsed = new CardPlayedArgs(count, elementFlags, raceFlags, teamWide, distinctActors, matchAll);
        return true;
    }

    private static bool TryParseElementFlags(
        JsonElement value,
        string sourcePath,
        out int flags,
        out string? error)
    {
        flags = 0;
        error = null;

        if (value.ValueKind != JsonValueKind.Array)
        {
            error = $"{sourcePath}.elementAny: 须为属性名数组";
            return false;
        }

        foreach (var item in value.EnumerateArray())
        {
            var name = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) ||
                !Enum.TryParse<EElement>(name, ignoreCase: true, out var element) ||
                element == EElement.None)
            {
                error = $"{sourcePath}.elementAny: 未知属性 '{name}'";
                return false;
            }

            flags |= (int)element;
        }

        return true;
    }

    private static LeafEvalData CheckCardPlayed(CardPlayedArgs args, ICombatCondContext context)
    {
        var played = context.CountCardsPlayedThisTurn(
            context.SourceCharacterIndex,
            args.ElementFlags,
            args.RaceFlags,
            args.TeamWide,
            args.DistinctActors,
            args.MatchAll);
        return new LeafEvalData
        {
            Passed = played >= args.Count,
            Fill = [played, args.Count],
            Progress = new ConditionProgress(Math.Min(played, args.Count), args.Count),
        };
    }

    private static LeafEvalData CheckCardsQueued(CardPlayedArgs args, ICombatCondContext context)
    {
        var queued = context.CountCardsQueuedForExecution(context.SourceCharacterIndex, args.ElementFlags);
        return new LeafEvalData
        {
            Passed = queued >= args.Count,
            Fill = [queued, args.Count],
            Progress = new ConditionProgress(Math.Min(queued, args.Count), args.Count),
        };
    }

    private sealed record ChainTierArgs(int Tier, int ElementFlags);

    private static bool TryParseChainTier(
        JsonElement args,
        string sourcePath,
        out ChainTierArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象，例如 {{ \"tier\": 2, \"elementAny\": [\"Blue\"] }}";
            return false;
        }

        var tier = 0;
        var elementFlags = 0;
        foreach (var property in args.EnumerateObject())
        {
            switch (property.Name)
            {
                case "tier":
                    if (property.Value.ValueKind != JsonValueKind.Number ||
                        !property.Value.TryGetInt32(out tier) ||
                        tier < 2)
                    {
                        error = $"{sourcePath}.tier: 须为 ≥ 2 的整数（连携档位由参与人数决定）";
                        return false;
                    }

                    break;
                case "elementAny":
                    if (!TryParseElementFlags(property.Value, sourcePath, out elementFlags, out error))
                        return false;
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{property.Name}'（可用：tier / elementAny）";
                    return false;
            }
        }

        if (tier == 0)
        {
            error = $"{sourcePath}.tier: 缺失（须为 ≥ 2 的整数）";
            return false;
        }

        parsed = new ChainTierArgs(tier, elementFlags);
        return true;
    }

    private static LeafEvalData CheckChainTier(ChainTierArgs args, ICombatCondContext context)
    {
        var participants = context.CountChainParticipants(args.ElementFlags);
        return new LeafEvalData
        {
            Passed = participants >= args.Tier,
            Fill = [participants, args.Tier],
            Progress = new ConditionProgress(Math.Min(participants, args.Tier), args.Tier),
        };
    }

    #region EnemyHasBuffTag（存活敌人标签）

    private sealed record EnemyBuffTagArgs(string Tag, bool Exists);

    private static bool TryParseEnemyBuffTag(JsonElement args, string sourcePath,
        out EnemyBuffTagArgs? parsed, out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("tag", out var tag) ||
            tag.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tag.GetString()))
        {
            error = $"{sourcePath}.tag: 须为非空字符串";
            return false;
        }
        var exists = true;
        foreach (var property in args.EnumerateObject())
        {
            if (property.Name == "tag")
                continue;
            if (property.Name != "exists" || property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = $"{sourcePath}: 仅接受 tag 与布尔 exists";
                return false;
            }
            exists = property.Value.GetBoolean();
        }
        parsed = new(tag.GetString()!, exists);
        return true;
    }

    #endregion

    #region OrbTriggered（充能球触发批次）

    private sealed record OrbTriggeredArgs(int ElementFlags, string? OrbTypeId);

    private static bool TryParseOrbTriggered(
        JsonElement args,
        string sourcePath,
        out OrbTriggeredArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象，例如 {{ \"elementAny\": [\"Yellow\"] }} 或 {{ \"orbTypeId\": \"yellow\" }}";
            return false;
        }

        var elementFlags = 0;
        string? orbTypeId = null;
        foreach (var property in args.EnumerateObject())
        {
            switch (property.Name)
            {
                case "elementAny":
                    if (!TryParseElementFlags(property.Value, sourcePath, out elementFlags, out error))
                        return false;
                    break;
                case "orbTypeId":
                    var id = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        error = $"{sourcePath}.orbTypeId: 须为非空字符串（球类型 id，如 \"yellow\"）";
                        return false;
                    }

                    orbTypeId = id;
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{property.Name}'（可用：elementAny / orbTypeId）";
                    return false;
            }
        }

        if (elementFlags == 0 && orbTypeId is null)
        {
            error = $"{sourcePath}: 至少配置 elementAny 或 orbTypeId 之一";
            return false;
        }

        parsed = new OrbTriggeredArgs(elementFlags, orbTypeId);
        return true;
    }

    private static LeafEvalData CheckOrbTriggered(OrbTriggeredArgs args, ICombatCondContext context) =>
        new() { Passed = context.OrbTriggeredInBatch(args.ElementFlags, args.OrbTypeId) };

    #endregion

    #region TookDamageLastTurn（上一回合的受击账）

    /// <summary>无参数条件的占位载荷（<see cref="CondTypeHandler"/> 需要一个 <c>TArgs</c>）。</summary>
    private sealed record NoArgs;

    private static bool TryParseNoArgs(
        JsonElement args,
        string sourcePath,
        out NoArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 该条件不接受参数（不写 params 即可）";
            return false;
        }

        foreach (var property in args.EnumerateObject())
        {
            error = $"{sourcePath}: 未知参数 '{property.Name}'（该条件无参数）";
            return false;
        }

        parsed = new NoArgs();
        return true;
    }

    /// <summary>
    /// 条件主体由上下文携带：效果读取来源，筛选读取候选，Buff 休眠读取持有者。
    /// 非玩家主体与无模拟上下文的容器恒为 false。
    /// </summary>
    private static LeafEvalData CheckTookDamageLastTurn(NoArgs _, ICombatCondContext context) =>
        new() { Passed = context.SubjectTookDamageLastTurn() };

    #endregion

    #region IdentityMatch（属性/种族身份 + 队伍人数门闩）

    private sealed record IdentityArgs(IdentityFilter Filter, int PartyMinCount, IdentityFilter PartyFilter, bool Negate);

    private static bool TryParseIdentity(
        JsonElement args,
        string sourcePath,
        out IdentityArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象，例如 {{ \"elementAny\": [\"Green\"], \"raceAny\": [\"Human\"] }}";
            return false;
        }

        List<EElement>? elementAny = null;
        List<ERace>? raceAny = null;
        List<ERace>? raceAll = null;
        var matchAll = false;
        var partyMinCount = 0;
        var negate = false;
        List<EElement>? partyElementAny = null;
        List<ERace>? partyRaceAny = null;

        foreach (var property in args.EnumerateObject())
        {
            switch (property.Name)
            {
                case "elementAny":
                    if (!TryParseEnumList<EElement>(property.Value, $"{sourcePath}.elementAny", out elementAny, out error))
                        return false;
                    break;
                case "raceAny":
                    if (!TryParseEnumList<ERace>(property.Value, $"{sourcePath}.raceAny", out raceAny, out error))
                        return false;
                    break;
                case "raceAll":
                    if (!TryParseEnumList<ERace>(property.Value, $"{sourcePath}.raceAll", out raceAll, out error))
                        return false;
                    break;
                case "matchAll":
                    if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.matchAll: 须为布尔值";
                        return false;
                    }

                    matchAll = property.Value.GetBoolean();
                    break;
                case "negate":
                    if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.negate: 须为布尔值";
                        return false;
                    }

                    negate = property.Value.GetBoolean();
                    break;
                case "partyMinCount":
                    if (property.Value.ValueKind != JsonValueKind.Number ||
                        !property.Value.TryGetInt32(out partyMinCount) ||
                        partyMinCount < 1)
                    {
                        error = $"{sourcePath}.partyMinCount: 须为 ≥ 1 的整数";
                        return false;
                    }

                    break;
                case "partyElementAny":
                    if (!TryParseEnumList<EElement>(property.Value, $"{sourcePath}.partyElementAny", out partyElementAny, out error))
                        return false;
                    break;
                case "partyRaceAny":
                    if (!TryParseEnumList<ERace>(property.Value, $"{sourcePath}.partyRaceAny", out partyRaceAny, out error))
                        return false;
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{property.Name}'"
                        + "（可用：elementAny / raceAny / raceAll / matchAll / negate / partyMinCount / partyElementAny / partyRaceAny）";
                    return false;
            }
        }

        var filter = new IdentityFilter(elementAny ?? [], raceAny ?? [], raceAll ?? [], matchAll);
        if (filter.IsEmpty && partyMinCount <= 0)
        {
            error = $"{sourcePath}: 至少配置一个身份维度（elementAny / raceAny / raceAll）或队伍人数门闩（partyMinCount）";
            return false;
        }

        var partyFilter = new IdentityFilter(partyElementAny ?? [], partyRaceAny ?? [], [], matchAll);
        parsed = new IdentityArgs(filter, partyMinCount, partyFilter, negate);
        return true;
    }

    private static LeafEvalData CheckIdentity(IdentityArgs args, ICombatCondContext context)
    {
        var element = (EElement)context.SubjectElementFlags;
        var race = (ERace)context.SubjectRaceFlags;
        var holderMatched = args.Filter.Matches(element, race);

        // 队伍人数门闩（2026-09-21 语义）：与主体维度取"且"；只配人数时完全由人数决定。
        if (args.PartyMinCount > 0)
        {
            var partyCount = context.CountPartyIdentityMatches(
                args.PartyFilter.ElementFlags,
                args.PartyFilter.RaceFlags,
                args.Filter.MatchAll);
            var passed = partyCount >= args.PartyMinCount && (args.Filter.IsEmpty || holderMatched);
            return new LeafEvalData
            {
                Passed = args.Negate ? !passed : passed,
                Fill = [partyCount, args.PartyMinCount],
                Progress = new ConditionProgress(Math.Min(partyCount, args.PartyMinCount), args.PartyMinCount),
            };
        }

        return new LeafEvalData { Passed = args.Negate ? !holderMatched : holderMatched };
    }

    /// <summary>解析枚举名数组（<c>["Green", "Blue"]</c>）；非数组/未知名/全空报错。</summary>
    /// <param name="rejectZero">是否拒绝数值为 0 的枚举成员。仅适用于首项不是 <c>None</c> 标记的枚举
    /// （如 <c>ECardType.Physics == 0</c> 需传 <c>false</c>）；该模式额外以 <c>Enum.IsDefined</c> 拒绝未定义值。</param>
    private static bool TryParseEnumList<TEnum>(
        JsonElement value,
        string sourcePath,
        out List<TEnum>? parsed,
        out string? error,
        bool rejectZero = true)
        where TEnum : struct, Enum
    {
        parsed = null;
        error = null;

        if (value.ValueKind != JsonValueKind.Array)
        {
            error = $"{sourcePath}: 须为枚举名数组，例如 [\"Green\"]";
            return false;
        }

        var list = new List<TEnum>();
        foreach (var item in value.EnumerateArray())
        {
            var name = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) ||
                name.Trim().All(static ch => char.IsDigit(ch) || ch is '+' or '-' or ' ') ||
                !Enum.TryParse<TEnum>(name, ignoreCase: true, out var flag) ||
                !Enum.IsDefined(flag) ||
                (rejectZero && Convert.ToInt64(flag) == 0))
            {
                error = $"{sourcePath}: 未知枚举名 '{name}'";
                return false;
            }

            list.Add(flag);
        }

        if (list.Count == 0)
        {
            error = $"{sourcePath}: 列表不能为空";
            return false;
        }

        parsed = list;
        return true;
    }

    #endregion

    #region 新增机制条件（2026-12-07 重构）

    private sealed record IntMinArgs(int Min);

    private sealed record IntExactArgs(int Value);

    private sealed record FloatMaxArgs(float Max);

    private static bool TryParseFloatRange(
        JsonElement args,
        string sourcePath,
        string key,
        float exclusiveMin,
        float inclusiveMax,
        out FloatMaxArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object ||
            !args.TryGetProperty(key, out var prop) ||
            prop.ValueKind != JsonValueKind.Number ||
            !prop.TryGetDouble(out var raw) ||
            !double.IsFinite(raw) ||
            raw <= exclusiveMin ||
            raw > inclusiveMax)
        {
            error = $"{sourcePath}.{key}: 须为 ({exclusiveMin}, {inclusiveMax}] 内的有限数值";
            return false;
        }

        parsed = new FloatMaxArgs((float)raw);
        return true;
    }

    private static bool TryParseIntExact(
        JsonElement args,
        string sourcePath,
        string key,
        out IntExactArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object ||
            !args.TryGetProperty(key, out var prop) ||
            prop.ValueKind != JsonValueKind.Number ||
            !prop.TryGetInt32(out var val))
        {
            error = $"{sourcePath}.{key}: 须为整数";
            return false;
        }

        parsed = new IntExactArgs(val);
        return true;
    }

    private static bool TryParseIntMin(
        JsonElement args,
        string sourcePath,
        string key,
        int minAllowed,
        out IntMinArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object ||
            !args.TryGetProperty(key, out var prop) ||
            prop.ValueKind != JsonValueKind.Number ||
            !prop.TryGetInt32(out var val) ||
            val < minAllowed)
        {
            error = $"{sourcePath}.{key}: 须为 ≥ {minAllowed} 的整数";
            return false;
        }

        parsed = new IntMinArgs(val);
        return true;
    }

    private sealed record BoolFlagArgs(bool Expected);

    private sealed record ChargePegPresentArgs(bool Expected, string? CombatEffectPrefix);

    /// <summary>
    /// <c>ChargePegPresent</c> 参数：<c>present</c>（缺省 true）+ 可选 <c>combatEffectPrefix</c>
    /// （按充能撞钉 CombatEffectId 前缀筛选，如只检查「南门二充能撞钉」）。
    /// </summary>
    private static bool TryParseChargePegPresent(
        JsonElement args,
        string sourcePath,
        out ChargePegPresentArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        var expected = true;
        string? prefix = null;
        foreach (var prop in args.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "present":
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.present: 须为布尔值";
                        return false;
                    }

                    expected = prop.Value.GetBoolean();
                    break;
                case "combatEffectPrefix":
                    if (prop.Value.ValueKind is JsonValueKind.Null)
                    {
                        prefix = null;
                        break;
                    }

                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        error = $"{sourcePath}.combatEffectPrefix: 须为字符串";
                        return false;
                    }

                    var text = prop.Value.GetString();
                    prefix = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                    return false;
            }
        }

        parsed = new ChargePegPresentArgs(expected, prefix);
        return true;
    }

    private static bool TryParseOptionalBoolFlag(
        JsonElement args,
        string sourcePath,
        string key,
        bool defaultValue,
        out BoolFlagArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        var flag = defaultValue;
        foreach (var prop in args.EnumerateObject())
        {
            if (prop.Name == key)
            {
                if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = $"{sourcePath}.{key}: 须为布尔值";
                    return false;
                }

                flag = prop.Value.GetBoolean();
            }
            else
            {
                error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                return false;
            }
        }

        parsed = new BoolFlagArgs(flag);
        return true;
    }

    private sealed record TurnInCycleArgs(int Cycle, int Match, bool GlobalScope, bool OnZeroBasedStart);

    private static bool TryParseTurnInCycle(
        JsonElement args,
        string sourcePath,
        out TurnInCycleArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        var cycle = 0;
        var match = 0;
        var globalScope = false;
        var onZeroBasedStart = false;
        foreach (var prop in args.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "cycle":
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out cycle) || cycle < 1)
                    {
                        error = $"{sourcePath}.cycle: 须为 ≥ 1 的整数";
                        return false;
                    }
                    break;
                case "match":
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out match) || match < 0)
                    {
                        error = $"{sourcePath}.match: 须为 ≥ 0 的整数";
                        return false;
                    }
                    break;
                case "scope":
                    var s = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
                    if (string.Equals(s, "Global", StringComparison.OrdinalIgnoreCase))
                        globalScope = true;
                    else if (!string.Equals(s, "Wave", StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"{sourcePath}.scope: 须为 Wave 或 Global";
                        return false;
                    }
                    break;
                case "onStart":
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.onStart: 须为布尔值";
                        return false;
                    }
                    onZeroBasedStart = prop.Value.GetBoolean();
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                    return false;
            }
        }

        if (cycle <= 0)
        {
            error = $"{sourcePath}.cycle: 必填且 ≥ 1";
            return false;
        }

        parsed = new TurnInCycleArgs(cycle, match % cycle, globalScope, onZeroBasedStart);
        return true;
    }

    private static LeafEvalData CheckTurnInCycle(TurnInCycleArgs args, ICombatCondContext context)
    {
        // TurnsIntoWave 在首回合为 0，对外口径按 1 基回合数计算。
        var turn = args.GlobalScope ? context.TurnNumber : context.TurnsIntoWave + 1;
        if (turn <= 0)
            return new LeafEvalData { Passed = false };
        var value = args.OnZeroBasedStart ? (turn - 1) : turn;
        var passed = (value % args.Cycle) == args.Match;
        return new LeafEvalData { Passed = passed, Fill = [turn, args.Cycle] };
    }

    private sealed record PlayedCostExactArgs(int? Cost, bool EqualPrevious);

    private static bool TryParsePlayedCostExact(
        JsonElement args,
        string sourcePath,
        out PlayedCostExactArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        int? cost = null;
        var equalPrevious = false;
        foreach (var prop in args.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "cost":
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out var c) || c < 0)
                    {
                        error = $"{sourcePath}.cost: 须为 ≥ 0 的整数";
                        return false;
                    }
                    cost = c;
                    break;
                case "equalPrevious":
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.equalPrevious: 须为布尔值";
                        return false;
                    }
                    equalPrevious = prop.Value.GetBoolean();
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                    return false;
            }
        }

        if (cost is null && !equalPrevious)
        {
            error = $"{sourcePath}: 至少配置 cost 或 equalPrevious";
            return false;
        }

        parsed = new PlayedCostExactArgs(cost, equalPrevious);
        return true;
    }

    private static LeafEvalData CheckPlayedCostExact(PlayedCostExactArgs args, ICombatCondContext context)
    {
        if (args.EqualPrevious)
        {
            return new LeafEvalData
            {
                Passed = context.PreviousCardPaidCostThisTurn is { } prev && prev == context.CurrentCardPaidCost,
            };
        }

        var passed = context.CurrentCardPaidCost == args.Cost!.Value;
        return new LeafEvalData { Passed = passed, Fill = [context.CurrentCardPaidCost, args.Cost.Value] };
    }

    private sealed record OrbQueueCountArgs(int? Min, int? Max, int? Exact);

    private static bool TryParseOrbQueueCount(
        JsonElement args,
        string sourcePath,
        out OrbQueueCountArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        int? min = null, max = null, exact = null;
        foreach (var prop in args.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out var v) || v < 0)
            {
                error = $"{sourcePath}.{prop.Name}: 须为 ≥ 0 的整数";
                return false;
            }
            switch (prop.Name)
            {
                case "min": min = v; break;
                case "max": max = v; break;
                case "exact": exact = v; break;
                default:
                    error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                    return false;
            }
        }

        if (min is null && max is null && exact is null)
        {
            error = $"{sourcePath}: 至少配置 min / max / exact 之一";
            return false;
        }

        parsed = new OrbQueueCountArgs(min, max, exact);
        return true;
    }

    private sealed record BuffStacksArgs(string BuffId, int Stacks, bool TeamWide);

    private static bool TryParseBuffStacks(
        JsonElement args,
        string sourcePath,
        out BuffStacksArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        string? buffId = null;
        var stacks = 1;
        var teamWide = false;
        foreach (var prop in args.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "buffId":
                    buffId = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
                    if (string.IsNullOrWhiteSpace(buffId))
                    {
                        error = $"{sourcePath}.buffId: 须为非空字符串";
                        return false;
                    }
                    break;
                case "stacks":
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out stacks) || stacks < 1)
                    {
                        error = $"{sourcePath}.stacks: 须为 ≥ 1 的整数";
                        return false;
                    }
                    break;
                case "teamWide":
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.teamWide: 须为布尔值";
                        return false;
                    }
                    teamWide = prop.Value.GetBoolean();
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(buffId))
        {
            error = $"{sourcePath}.buffId: 必填";
            return false;
        }

        parsed = new BuffStacksArgs(buffId, stacks, teamWide);
        return true;
    }

    private sealed record EnemyDebuffCountArgs(int Count, bool SubjectOnly);

    private static bool TryParseEnemyDebuffCount(
        JsonElement args,
        string sourcePath,
        out EnemyDebuffCountArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        var count = 0;
        var subjectOnly = false;
        foreach (var prop in args.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "count":
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out count) || count < 1)
                    {
                        error = $"{sourcePath}.count: 须为 ≥ 1 的整数";
                        return false;
                    }
                    break;
                case "subjectOnly":
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.subjectOnly: 须为布尔值";
                        return false;
                    }
                    subjectOnly = prop.Value.GetBoolean();
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                    return false;
            }
        }

        if (count < 1)
        {
            error = $"{sourcePath}.count: 必填且 ≥ 1";
            return false;
        }

        parsed = new EnemyDebuffCountArgs(count, subjectOnly);
        return true;
    }

    private sealed record SettledCardArgs(int ElementFlags, int RaceFlags, string[]? CardTypeNames);

    private static bool TryParseSettledCard(
        JsonElement args,
        string sourcePath,
        out SettledCardArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        var elementFlags = 0;
        var raceFlags = 0;
        string[]? cardTypes = null;
        foreach (var prop in args.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "elementAny":
                    if (!TryParseElementFlags(prop.Value, sourcePath, out elementFlags, out error))
                        return false;
                    break;
                case "raceAny":
                    if (!TryParseEnumList<ERace>(prop.Value, $"{sourcePath}.raceAny", out var races, out error))
                        return false;
                    foreach (var race in races!)
                        raceFlags |= (int)race;
                    break;
                case "cardTypeAny":
                    // ECardType.Physics == 0 是合法卡牌类型，不能按「0 = 未选择」拒绝。
                    if (!TryParseEnumList<ECardType>(prop.Value, $"{sourcePath}.cardTypeAny", out var parsedTypes, out error, rejectZero: false))
                        return false;
                    cardTypes = parsedTypes!.Select(t => t.ToString()).ToArray();
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                    return false;
            }
        }

        if (elementFlags == 0 && raceFlags == 0 && cardTypes is not { Length: > 0 })
        {
            error = $"{sourcePath}: 至少配置 elementAny / raceAny / cardTypeAny 之一";
            return false;
        }

        parsed = new SettledCardArgs(elementFlags, raceFlags, cardTypes);
        return true;
    }

    private sealed record PartyCountArgs(int Count, int ElementFlags, int RaceFlags, bool MatchAll);

    private static bool TryParsePartyCount(
        JsonElement args,
        string sourcePath,
        out PartyCountArgs? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (args.ValueKind != JsonValueKind.Object)
        {
            error = $"{sourcePath}: 参数须为对象";
            return false;
        }

        var count = 0;
        var elementFlags = 0;
        var raceFlags = 0;
        var matchAll = false;
        foreach (var prop in args.EnumerateObject())
        {
            switch (prop.Name)
            {
                case "count":
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out count) || count < 1)
                    {
                        error = $"{sourcePath}.count: 须为 ≥ 1 的整数";
                        return false;
                    }
                    break;
                case "elementAny":
                    if (!TryParseElementFlags(prop.Value, sourcePath, out elementFlags, out error))
                        return false;
                    break;
                case "raceAny":
                    if (!TryParseEnumList<ERace>(prop.Value, $"{sourcePath}.raceAny", out var races, out error))
                        return false;
                    foreach (var race in races!)
                        raceFlags |= (int)race;
                    break;
                case "matchAll":
                    if (prop.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = $"{sourcePath}.matchAll: 须为布尔值";
                        return false;
                    }
                    matchAll = prop.Value.GetBoolean();
                    break;
                default:
                    error = $"{sourcePath}: 未知参数 '{prop.Name}'";
                    return false;
            }
        }

        if (count < 1)
        {
            error = $"{sourcePath}.count: 必填且 ≥ 1";
            return false;
        }

        parsed = new PartyCountArgs(count, elementFlags, raceFlags, matchAll);
        return true;
    }

    #endregion
}