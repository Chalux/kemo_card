using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Combat.Effects;

/// <summary>
/// 普通伤害包管线（2026-09-19 统一）：伤害写入必须先过 <c>OnBeforeDamage</c>（可改数额、
/// 可完全抵消），写入完成后再广播 <c>OnAfterDamage</c>（只读观测最终数额）。
/// 独立的战斗机制扣血由 BattleMechanismRuntime 承载，不参与伤害包和受击钩子。
/// </summary>
/// <remarks>
/// <para>统一的起因：此前三条通道彼此不一致——GAS 公式通道（<c>DamageExecution</c>）吃目标受伤倍率
/// 但绕过规则；直伤定值通道吃规则但不吃目标受伤倍率；充能球通道两者都吃。现在三者共用本管线。</para>
/// <para>通道差异只保留在"数额怎么算"：GAS = <c>Amount + 源攻击 + 源 Damage − 目标防御</c>；
/// 直伤 = 定值；充能球 = 定值 + 产球者攻击加成。三者都乘源全伤害增加 / 连携（各自口径）
/// 与 <see cref="ResolveTakenScale"/> 目标受伤倍率，然后走本管线。</para>
/// </remarks>
internal static class DamagePipeline
{
    /// <summary>统一结算入口：未截断数额 → 规则/护盾 → 生命写入 → 命中与实际损血事件。</summary>
    /// <param name="absorbTargetShield">目标（敌方）护盾是否按 1:1 抵扣本包伤害。
    /// 缺省 false，保持既有卡牌 / 充能球 / 敌方伤害口径不变；弹珠普攻显式启用。</param>
    public static DamageSettlementResult Settle(
        CombatSimulation simulation, CombatTargetRef source, CombatTargetRef target, float amount,
        string? effectId = null, EDamageKind kind = EDamageKind.Physical, EElement element = EElement.None,
        bool absorbTargetShield = false,
        EDamageCategory category = EDamageCategory.Generic)
    {
        var asc = CombatGasBridge.ResolveTargetAsc(simulation, target);
        if (asc is null || !float.IsFinite(amount) || amount < 0f)
            return default;
        if (!IsTargetDamageable(simulation, target))
            return default;
        using var budgetScope = simulation.EffectBudget.TryEnter();
        if (budgetScope is null)
            return default;

        // 攻防公式把伤害压到零仍是命中，反击/受击成长与护盾全吸收同口径。
        if (amount == 0f)
        {
            NotifyAfter(simulation, source, target, 0f, effectId, kind, element);
            if (category == EDamageCategory.Counter && source.Side == ECombatSide.Player)
                simulation.RecordAllyCounterattack(source.Index);
            return default;
        }

        float finalAmount;
        float absorbed;
        float loss;
        var advanceLifeBar = false;
        var depletedEnemyIndex = -1;
        var depletedAddsImmunity = false;
        EnemyUnit? depletedEnemy = null;
        var refreshPresenceAfter = false;
        using (simulation.EnterShieldDepletionDeferScope())
        {
            finalAmount = RunBeforeCore(simulation, source, target, amount, effectId, kind, element, out absorbed);
            var enemyUnit = target.Side == ECombatSide.Enemy && target.Index >= 0 && target.Index < simulation.EnemyTeam.Enemies.Count
                ? simulation.EnemyTeam.Enemies[target.Index]
                : null;
            if (absorbTargetShield && finalAmount > 0f && target.Side == ECombatSide.Enemy && (enemyUnit is null || enemyUnit.IsAlive))
            {
                // 敌方护盾不在 RunBefore 的玩家分槽口径里，按调用方要求单独抵扣。
                var consumed = asc.Aggregator.ConsumeCurrentValue(AttributeIds.Shield, finalAmount);
                finalAmount -= consumed;
                absorbed += consumed;
            }

            if (target.Side == ECombatSide.Player)
            {
                var before = simulation.PlayerTeam.SharedHpExact;
                simulation.PlayerTeam.ApplySharedDamage(finalAmount);
                loss = MathF.Max(0f, before - simulation.PlayerTeam.SharedHpExact);
            }
            else if (enemyUnit is not null)
            {
                var before = enemyUnit.HealthForSettlement;
                enemyUnit.WriteHealth(before - finalAmount);
                loss = (float)Math.Max(0d, before - enemyUnit.HealthForSettlement);
                if (before > 0f && enemyUnit.CurrentHpExact <= 0f)
                {
                    // 先写入接续状态；免疫/意图事件与击杀钩子留到命中事件之后，
                    // 保证事件顺序为 EnemyAttackHit / DamageDealt / Rules.OnAfterDamage → 破盾/换条/击杀。
                    advanceLifeBar = simulation.EnemyLifeBars.BeginDepletion(target.Index, out depletedAddsImmunity);
                    depletedEnemyIndex = target.Index;
                    depletedEnemy = enemyUnit;
                }
            }
            else
            {
                var before = asc.GetCurrentValue(AttributeIds.Health);
                var updated = MathF.Max(0f, before - finalAmount);
                var delta = updated - before;
                asc.SetBaseValue(AttributeIds.Health, asc.GetBaseValue(AttributeIds.Health) + delta);
                asc.Attributes.SetCurrentValue(AttributeIds.Health, updated);
                loss = MathF.Max(0f, before - asc.GetCurrentValue(AttributeIds.Health));
                if (before > 0f && asc.GetCurrentValue(AttributeIds.Health) <= 0f)
                    refreshPresenceAfter = true;
            }

            NotifyAfter(simulation, source, target, loss, effectId, kind, element);
        }

        // 本次命中事件与生命写入全部落盘后再冲刷破盾与破条/击杀副作用，
        // 确保事件顺序为 EnemyAttackHit → DamageDealt → onShieldDepleted → 破条/击杀钩子。
        simulation.FlushDeferredShieldDepletions();
        if (refreshPresenceAfter)
            simulation.Buffs.RefreshEnemyPresenceConditions(simulation);
        if (depletedEnemyIndex >= 0 && depletedEnemy is not null &&
            depletedEnemyIndex < simulation.EnemyTeam.Enemies.Count &&
            ReferenceEquals(simulation.EnemyTeam.Enemies[depletedEnemyIndex], depletedEnemy))
        {
            simulation.EnemyLifeBars.CompleteDepletion(depletedEnemyIndex, depletedAddsImmunity);
            simulation.Buffs.RefreshEnemyPresenceConditions(simulation);
            if (!depletedEnemy.IsAlive && source.Side == ECombatSide.Player)
            {
                var killedTags = depletedEnemy.Buffs.All
                    .Where(b => !b.IsDormant)
                    .SelectMany(b => b.Def.EffectiveTags)
                    .ToHashSet(StringComparer.Ordinal);
                var prevTags = simulation.CurrentKilledEnemyTags;
                simulation.CurrentKilledEnemyTags = killedTags;
                try
                {
                    simulation.Buffs.FireEnemyKilled(simulation, source.Index);
                }
                finally
                {
                    simulation.CurrentKilledEnemyTags = prevTags;
                }
            }
        }
        if (advanceLifeBar)
            simulation.EnemyLifeBars.PrepareAction(target.Index);
        if (category == EDamageCategory.Counter && source.Side == ECombatSide.Player)
            simulation.RecordAllyCounterattack(source.Index);
        return new DamageSettlementResult(amount, absorbed, loss, MathF.Max(0f, finalAmount - loss));
    }

    /// <summary>
    /// 无副作用的伤害预演：与 <see cref="Settle"/> 共用<b>规则修正 → 免疫 → 护盾 → 生命损失</b>口径，
    /// 但不写生命 / 护盾、不发表现事件、不触发致命伤 / 受击钩子、不消耗效果预算。
    /// </summary>
    /// <remarks>
    /// 规则的纯数值修正作用于本地伤害包；只有真正提交伤害才运行受击钩子。
    /// </remarks>
    /// <param name="targetShieldOverride">预演用的目标护盾余量；<c>null</c> 时读取目标当前护盾
    /// （追打预演需要传入基础普攻抵扣后的剩余量）。</param>
    /// <param name="targetHealthOverride">预演用的目标当前生命；<c>null</c> 时读取目标当前值
    /// （连续追打预演需要传入上一包之后的生命）。</param>
    internal static DamageSettlementResult Preview(
        CombatSimulation simulation,
        CombatTargetRef source,
        CombatTargetRef target,
        float amount,
        EDamageKind kind = EDamageKind.Physical,
        EElement element = EElement.None,
        bool absorbTargetShield = false,
        float? targetShieldOverride = null,
        float? targetHealthOverride = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        var asc = CombatGasBridge.ResolveTargetAsc(simulation, target);
        if (asc is null || !float.IsFinite(amount) || amount <= 0f || !IsTargetDamageable(simulation, target))
            return default;

        var packet = CreatePacket(source, target, amount, null, kind, element);
        simulation.Rules.PreviewDamage(simulation.CreateContext(), ref packet);
        if (!float.IsFinite(packet.Amount))
            packet.Amount = 0f;
        if (IsImmune(simulation, target))
            return default;

        var packetAmount = MathF.Max(0f, packet.Amount);
        var shield = targetShieldOverride ?? asc.GetCurrentValue(AttributeIds.Shield);
        if (!float.IsFinite(shield) || shield < 0f)
            shield = 0f;

        var absorbed = 0f;
        if (SharedHpSettlement.IsPlayerSlot(target))
        {
            if (source.Side == ECombatSide.Enemy)
                absorbed = MathF.Min(shield, packetAmount);
        }
        else if (absorbTargetShield && target.Side == ECombatSide.Enemy)
        {
            absorbed = MathF.Min(shield, packetAmount);
        }

        var afterShield = MathF.Max(0f, packetAmount - absorbed);
        var health = targetHealthOverride ??
            (SharedHpSettlement.IsPlayerSlot(target) || SharedHpSettlement.IsPlayerTeamLedger(target)
                ? simulation.PlayerTeam.SharedHpExact
                : asc.GetCurrentValue(AttributeIds.Health));
        if (!float.IsFinite(health) || health < 0f)
            health = 0f;

        var loss = MathF.Min(health, afterShield);
        return new DamageSettlementResult(amount, absorbed, loss, afterShield - loss);
    }

    /// <summary>
    /// 无副作用的伤害包预览：仅执行规则修正与免疫判定，<b>不被目标剩余生命或护盾截断</b>，
    /// 供牌面 / 悬停文案显示该目标实际会承受的伤害数值。
    /// </summary>
    internal static float PreviewPacketAmount(
        CombatSimulation simulation,
        CombatTargetRef source,
        CombatTargetRef target,
        float amount,
        EDamageKind kind = EDamageKind.Physical,
        EElement element = EElement.None)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        if (!float.IsFinite(amount) || amount <= 0f || !IsTargetDamageable(simulation, target))
            return 0f;

        var packet = CreatePacket(source, target, amount, null, kind, element);
        simulation.Rules.PreviewDamage(simulation.CreateContext(), ref packet);
        if (!float.IsFinite(packet.Amount))
            return 0f;
        return IsImmune(simulation, target) ? 0f : MathF.Max(0f, packet.Amount);
    }

    /// <summary>
    /// 目标是否仍可承伤：敌方阵亡或等待换条（无敌）期间跳过，避免多段 / AoE 反复触发规则与钩子。
    /// </summary>
    internal static bool IsTargetDamageable(CombatSimulation simulation, CombatTargetRef target)
    {
        if (target.Side != ECombatSide.Enemy)
            return true;
        if (target.Index < 0 || target.Index >= simulation.EnemyTeam.Enemies.Count)
            return false;
        var enemy = simulation.EnemyTeam.Enemies[target.Index];
        return enemy.IsAlive && !enemy.IsAwaitingLifeBar;
    }

    /// <summary>
    /// 目标受伤倍率（<c>DamageTakenScale</c>）。队伍账本目标没有槽位 ASC，取队伍 ASC 的同名属性
    /// （无该属性时为 0，即不缩放）。
    /// </summary>
    /// <param name="kind">伤害包维度：元素 / 物理。2026-12-02 起物攻/魔攻、物防/魔防统一，
    /// 不再有魔法专项受伤倍率；缺省即"只吃全伤害倍率"。</param>
    public static float ResolveTakenScale(
        CombatSimulation simulation,
        CombatTargetRef target,
        EDamageKind kind = EDamageKind.Physical,
        EDamageCategory category = EDamageCategory.Generic)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        var scale = ResolveTakenAttribute(simulation, target, AttributeIds.DamageTakenScale);
        var categoryAttr = ResolveCategoryTakenAttribute(category);
        if (categoryAttr is not null)
            scale += ResolveTakenAttribute(simulation, target, categoryAttr);

        // 玩家侧百分比减伤软上限 -50%（§2.2，避免防队叠满后受到 0 点伤害）
        if (target.Side == ECombatSide.Player && scale < -0.50f)
            scale = -0.50f;

        return scale;
    }

    /// <summary>多类别受伤倍率：在 <c>DamageTakenScale</c> 基础上逐项累加去重后的类别易伤。</summary>
    public static float ResolveTakenScale(
        CombatSimulation simulation,
        CombatTargetRef target,
        EDamageKind kind,
        IReadOnlyList<EDamageCategory> categories)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        ArgumentNullException.ThrowIfNull(categories);
        var scale = ResolveTakenAttribute(simulation, target, AttributeIds.DamageTakenScale);
        var seenMask = 0;
        for (var i = 0; i < categories.Count; i++)
        {
            var category = categories[i];
            var bit = 1 << (int)category;
            if ((seenMask & bit) != 0)
                continue;
            seenMask |= bit;
            var categoryAttr = ResolveCategoryTakenAttribute(category);
            if (categoryAttr is not null)
                scale += ResolveTakenAttribute(simulation, target, categoryAttr);
        }

        // 玩家侧百分比减伤软上限 -50%（§2.2，避免防队叠满后受到 0 点伤害）
        if (target.Side == ECombatSide.Player && scale < -0.50f)
            scale = -0.50f;

        return scale;
    }

    private static string? ResolveCategoryTakenAttribute(EDamageCategory category) => category switch
    {
        EDamageCategory.Card => AttributeIds.CardDamageTakenScale,
        EDamageCategory.Skill => AttributeIds.SkillDamageTakenScale,
        EDamageCategory.Normal => AttributeIds.NormalAttackDamageTakenScale,
        EDamageCategory.Counter => AttributeIds.CounterDamageTakenScale,
        EDamageCategory.Orb => AttributeIds.OrbDamageTakenScale,
        EDamageCategory.Dot => AttributeIds.DotDamageTakenScale,
        _ => null,
    };

    /// <summary>受伤倍率属性取值：队伍账本回落到队伍 ASC，其余目标取槽位 ASC（无 ASC 时为 0）。</summary>
    private static float ResolveTakenAttribute(
        CombatSimulation simulation,
        CombatTargetRef target,
        string attributeId)
    {
        if (SharedHpSettlement.IsPlayerTeamLedger(target))
            return simulation.PlayerTeam.Asc.GetCurrentValue(attributeId);

        return CombatGasBridge.ResolveTargetAsc(simulation, target)
            ?.GetCurrentValue(attributeId) ?? 0f;
    }

    /// <summary>过 <c>OnBeforeDamage</c>；返回规则修正后（≥ 0）的数额。</summary>
    public static float RunBefore(
        CombatSimulation simulation,
        CombatTargetRef source,
        CombatTargetRef target,
        float amount,
        string? effectId = null,
        EDamageKind kind = EDamageKind.Physical,
        EElement element = EElement.None) =>
        RunBeforeCore(simulation, source, target, amount, effectId, kind, element, out _);

    private static float RunBeforeCore(
        CombatSimulation simulation,
        CombatTargetRef source,
        CombatTargetRef target,
        float amount,
        string? effectId,
        EDamageKind kind,
        EElement element,
        out float shieldAbsorbed)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        shieldAbsorbed = 0f;
        if (amount <= 0f)
            return 0f;

        var packet = CreatePacket(source, target, amount, effectId, kind, element);
        simulation.Rules.DispatchBeforeDamage(simulation.CreateContext(), ref packet);
        if (!float.IsFinite(packet.Amount) || packet.Amount <= 0f)
            packet.Amount = 0f;
        if (IsImmune(simulation, target))
            return 0f;

        // 致命判定使用「规则修正后 − 可抵扣护盾」的剩余伤害，先于实际扣盾触发 onBeforeFatalDamage：
        // 免疫钩子不得白白打光护盾，应急护盾也能吸收本次致命伤害。
        var potentialShield = PotentialShieldAbsorb(simulation, source, target, packet.Amount);
        var remainingAfterShield = packet.Amount - potentialShield;
        if (SharedHpSettlement.IsPlayerSlot(target) && !simulation.PlayerTeam.SharedHpLocked &&
            simulation.PlayerTeam.SharedHpExact > 0f && remainingAfterShield > 0f &&
            remainingAfterShield >= simulation.PlayerTeam.SharedHpExact)
        {
            simulation.Buffs.FireBeforeFatalDamage(simulation, target);
            if (IsImmune(simulation, target))
                return 0f;
        }

        shieldAbsorbed = AbsorbByShield(simulation, source, target, ref packet);
        return MathF.Max(0f, packet.Amount);
    }

    private static bool IsImmune(CombatSimulation simulation, CombatTargetRef target) => target.Side switch
    {
        ECombatSide.Player when target.Index >= 0 && target.Index < simulation.PlayerTeam.Characters.Count =>
            simulation.PlayerTeam.Characters[target.Index].Buffs.HasTag(BuiltinBuffTags.TraitImmuneDamage),
        ECombatSide.Enemy when target.Index >= 0 && target.Index < simulation.EnemyTeam.Enemies.Count =>
            simulation.EnemyTeam.Enemies[target.Index].IsAwaitingLifeBar ||
            simulation.EnemyTeam.Enemies[target.Index].Buffs.HasTag(BuiltinBuffTags.TraitImmuneDamage),
        _ => false,
    };

    /// <summary>预读护盾可吸收量（与 <see cref="AbsorbByShield"/> 同口径，不写状态），用于致命伤害前置判定。</summary>
    private static float PotentialShieldAbsorb(
        CombatSimulation simulation,
        CombatTargetRef source,
        CombatTargetRef target,
        float amount)
    {
        if (amount <= 0f || !SharedHpSettlement.IsPlayerSlot(target))
            return 0f;
        if (simulation.PlayerTeam.SharedHpLocked || simulation.PlayerTeam.IsDefeated)
            return 0f;
        if (source.Side != ECombatSide.Enemy || source == target)
            return 0f;
        var characters = simulation.PlayerTeam.Characters;
        if (target.Index >= characters.Count)
            return 0f;

        var shield = characters[target.Index].Asc.GetCurrentValue(AttributeIds.Shield);
        return float.IsFinite(shield) && shield > 0f ? MathF.Min(shield, amount) : 0f;
    }

    /// <summary>
    /// 护盾抵扣（2026-09-26）：点名玩家角色槽位、且来源为敌方的伤害，先按 <b>1 点护盾抵 1 点伤害</b>
    /// 从该角色的护盾里扣，扣完的余额才落到队伍共享账本（见战斗规格「护盾」）。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>队伍账本（<c>scope: Team</c>）没有具体受击角色，不抵扣——与「分槽护盾不吃账本目标」同口径；</item>
    /// <item>自身结算的伤害（中毒 / 手牌槽伤害，<c>source == target</c>）与友方来源的伤害不抵扣，
    /// 与受击钩子 <c>onDamaged</c> 的「敌方来源」口径一致；</item>
    /// <item>放在规则之后：槽位减伤先算，护盾抵扣的是规则修正后的最终数额。</item>
    /// </list>
    /// </remarks>
    private static float AbsorbByShield(
        CombatSimulation simulation,
        CombatTargetRef source,
        CombatTargetRef target,
        ref DamagePacket packet)
    {
        if (packet.Amount <= 0f)
            return 0f;

        if (!SharedHpSettlement.IsPlayerSlot(target))
            return 0f;

        if (simulation.PlayerTeam.SharedHpLocked || simulation.PlayerTeam.IsDefeated)
            return 0f;

        if (source.Side != ECombatSide.Enemy || source == target)
            return 0f;

        var characters = simulation.PlayerTeam.Characters;
        if (target.Index >= characters.Count)
            return 0f;

        var asc = characters[target.Index].Asc;
        var shield = asc.GetCurrentValue(AttributeIds.Shield);
        if (!float.IsFinite(shield) || shield <= 0f)
            return 0f;

        var absorbed = asc.Aggregator.ConsumeCurrentValue(AttributeIds.Shield, packet.Amount);
        packet.Amount -= absorbed;
        return absorbed;
    }

    /// <summary>写入完成后广播 <c>OnAfterDamage</c>（数额 ≤ 0 视为未发生伤害事件，不广播）。</summary>
    public static void NotifyAfter(
        CombatSimulation simulation,
        CombatTargetRef source,
        CombatTargetRef target,
        float appliedAmount,
        string? effectId = null,
        EDamageKind kind = EDamageKind.Physical,
        EElement element = EElement.None)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        // 受击钩子（onDamaged，2026-09-25）的记账：玩家角色被**敌方来源**的攻击命中即记一次，
        // 与"最终掉没掉血"解耦（2026-09-26 起）——护盾 / 减伤把伤害完全抵消时角色仍然"挨了这一下"，
        // 「受到攻击后回复生命」「受到伤害后获得护盾」都应触发（见战斗规格「护盾」「受击钩子」）。
        // 同一批次先累计、批次结束统一触发（见 CombatSimulation.FlushOnDamagedHits）；
        // 中毒 / 手牌槽伤害等由持有者自身结算（source == target），不计入。
        if (SharedHpSettlement.IsPlayerSlot(target) &&
            source.Side == ECombatSide.Enemy &&
            source != target)
        {
            simulation.Presentation.Emit(new EnemyAttackHitEvent(source.Index, target));
            simulation.RecordDamagedPlayerHit(target.Index, source);
            // 受击账（TookDamageLastTurn 条件）：与 onDamaged 同门闩，被护盾 / 减伤完全抵消
            // 也算挨了这一下（与上一行同口径）。2026-12-02 起不再区分伤害维度。
            simulation.RecordDamageTaken(target.Index);
        }

        if (appliedAmount <= 0f)
            return;

        var packet = CreatePacket(source, target, appliedAmount, effectId, kind, element);
        simulation.Rules.DispatchAfterDamage(simulation.CreateContext(), in packet);

        // 表现事件（规格 §16）：所有生产伤害写入都经过这里，是唯一的 DamageDealt 记账点。
        PresentationEmitter.EmitDamage(simulation, source, target, appliedAmount, kind, element, effectId);
    }

    private static DamagePacket CreatePacket(
        CombatTargetRef source,
        CombatTargetRef target,
        float amount,
        string? effectId,
        EDamageKind kind,
        EElement element) => new()
        {
            Source = source,
            Target = target,
            Amount = amount,
            EffectId = effectId,
            Kind = kind,
            Element = element,
        };
}