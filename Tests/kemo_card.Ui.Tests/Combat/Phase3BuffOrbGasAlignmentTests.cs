using KemoCard.Frame.Condition;
using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.Gas.Executions;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// Phase 3 Buff、充能球、伤害通道、GAS、领域与护盾管线加固回归测试（T7–T9）。
/// </summary>
[TestFixture]
public sealed class Phase3BuffOrbGasAlignmentTests
{
    private const float Epsilon = 1e-3f;

    [OneTimeSetUp]
    public void RegisterCombatConditions()
    {
        ConditionDomains.Combat.Clear();
        BuiltinCombatConditions.RegisterAll(ConditionDomains.Combat);
    }

    #region T7：Buff 互斥刷新、到期不乘零、事件序、休眠、攻击者目标与免疫

    [Test]
    public void Exclusive_group_refresh_same_id_refreshes_duration_without_removing()
    {
        var buff = new BuffDto
        {
            Id = "test.stance.a",
            ExclusiveGroup = "stance",
            StackRule = EBuffStackRule.Refresh,
            DurationType = EBuffDurationType.Turns,
            Duration = 2,
        };
        var registry = CombatTestHelper.CreateFullRegistry(buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [buff.Id] = buff });
        using var sim = NewSim(registry);
        var holder = new CombatTargetRef(ECombatSide.Player, 0);

        sim.Buffs.Apply(sim, holder, buff.Id);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id)!.RemainingTurns, Is.EqualTo(1));

        sim.Presentation.Drain();
        sim.Buffs.Apply(sim, holder, buff.Id);

        var events = sim.Presentation.Drain();
        Assert.That(events.OfType<BuffRemovedEvent>(), Is.Empty, "同 ID Refresh 互斥组 Buff 重放不得发射 BuffRemovedEvent");
        Assert.That(events.OfType<BuffAppliedEvent>(), Is.Empty, "同 ID Refresh 重放只刷新时长不重建实例");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id)!.RemainingTurns, Is.EqualTo(2));
    }

    [Test]
    public void Expiring_multiply_max_health_buff_does_not_zero_out_team_hp_and_emits_remove_before_on_remove()
    {
        var onRemoveEffect = new EffectDto
        {
            Id = "eff.on_remove_dmg",
            Kind = EEffectKind.Damage,
            Params = new() { ["amount"] = 10f, ["hookTargets"] = "allEnemies" },
        };
        var buff = new BuffDto
        {
            Id = "test.mul_hp_and_explode",
            DurationType = EBuffDurationType.Turns,
            Duration = 1,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.MaxHealth,
                    Operation = EAttributeModifierOp.Multiply,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 1.5f },
                },
            ],
            Hooks = new BuffEffectHooksDto
            {
                OnRemove = [new EffectRefDto { EffectId = onRemoveEffect.Id }],
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [onRemoveEffect.Id] = onRemoveEffect },
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [buff.Id] = buff });
        using var sim = NewSim(registry, playerMaxHp: 100f);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), buff.Id);
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(150));
        sim.Presentation.Drain();

        sim.Buffs.FireTurnEnd(sim);

        Assert.That(sim.PlayerTeam.IsDefeated, Is.False, "Multiply 修饰 Buff 到期不得按 Stacks=0 重注册导致血量上限归零团灭");
        Assert.That(sim.PlayerTeam.SharedHp, Is.EqualTo(100));

        var events = sim.Presentation.Drain();
        var removedIndex = events.ToList().FindIndex(e => e is BuffRemovedEvent r && r.BuffId == buff.Id);
        var dmgIndex = events.ToList().FindIndex(e => e is DamageDealtEvent);
        Assert.That(removedIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(dmgIndex, Is.GreaterThan(removedIndex), "到期必须先发 BuffRemovedEvent 再执行 OnRemove 产生后续事件");
    }

    [Test]
    public void On_damaged_attacker_hook_applies_buff_and_delay_to_attacking_enemy_not_self()
    {
        var debuff = new BuffDto { Id = "test.retaliate_debuff", DurationType = EBuffDurationType.Permanent };
        var effBuff = new EffectDto
        {
            Id = "eff.counter_buff",
            Kind = EEffectKind.ApplyBuff,
            Params = new() { ["buffId"] = debuff.Id, ["hookTargets"] = "attacker" },
        };
        var effDelay = new EffectDto
        {
            Id = "eff.counter_delay",
            Kind = EEffectKind.SetActionCount,
            Params = new() { ["count"] = 3, ["hookTargets"] = "attacker" },
        };
        var counterPassive = new BuffDto
        {
            Id = "test.counter_passive",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnDamaged =
                [
                    new EffectRefDto { EffectId = effBuff.Id },
                    new EffectRefDto { EffectId = effDelay.Id },
                ],
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [effBuff.Id] = effBuff, [effDelay.Id] = effDelay },
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [debuff.Id] = debuff, [counterPassive.Id] = counterPassive });
        using var sim = NewSim(registry);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), counterPassive.Id);
        DamagePipeline.Settle(sim, new CombatTargetRef(ECombatSide.Enemy, 0), new CombatTargetRef(ECombatSide.Player, 0), 10f);
        sim.FlushOnDamagedHits();

        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find(debuff.Id), Is.Not.Null, "hookTargets: attacker 的 ApplyBuff 应施加给攻击者敌人");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(debuff.Id), Is.Null, "不应反打持有者自身");
        Assert.That(sim.EnemyTeam.Enemies[0].ActionCount, Is.EqualTo(3), "hookTargets: attacker 的 SetActionCount 应推迟攻击者");
    }

    [Test]
    public void Seal_and_poison_immunity_block_buffs_and_is_sealed_reads_buff_tag()
    {
        var immuneBuff = new BuffDto
        {
            Id = "test.immune",
            DurationType = EBuffDurationType.Permanent,
            Tags = [BuiltinBuffTags.TraitImmunePoison, BuiltinBuffTags.TraitImmuneSeal],
        };
        var poisonBuff = new BuffDto { Id = "test.poison", DurationType = EBuffDurationType.Permanent, Tags = [CombatConstants.PoisonTag] };
        var sealBuff = new BuffDto { Id = "test.seal", DurationType = EBuffDurationType.Permanent, Tags = [CombatConstants.SealedTag] };
        var registry = CombatTestHelper.CreateFullRegistry(buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal)
        {
            [immuneBuff.Id] = immuneBuff,
            [poisonBuff.Id] = poisonBuff,
            [sealBuff.Id] = sealBuff,
        });
        using var sim = NewSim(registry, playerCount: 2);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), immuneBuff.Id);
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), poisonBuff.Id);
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), sealBuff.Id);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(poisonBuff.Id), Is.Null, "中毒免疫应阻挡毒 Buff");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(sealBuff.Id), Is.Null, "封印免疫应阻挡封印 Buff");
        Assert.That(sim.PlayerTeam.Characters[0].IsSealed, Is.False);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 1), sealBuff.Id);
        Assert.That(sim.PlayerTeam.Characters[1].IsSealed, Is.True, "持有带 SealedTag 的 Buff 时 IsSealed 必须为真");
    }

    #endregion

    #region T8：连携伪造封堵、GE 阻断不回落、充能球修复与通道对称

    [Test]
    public void Chain_bonus_scale_in_content_params_cannot_spoof_damage_and_blocked_ge_does_not_fallback()
    {
        var geDamage = new GameplayEffectDefDto
        {
            Id = "ge.dmg",
            DurationPolicy = EDurationPolicy.Instant,
            ApplicationBlockedTags = ["state.block_dmg"],
            Executions = [new ExecutionDefDto { Kind = DamageExecution.DamageKind, AttackScale = 0f }],
        };
        var effDamage = new EffectDto
        {
            Id = "eff.dmg",
            Kind = EEffectKind.Damage,
            Params = new()
            {
                ["amount"] = 10f,
                ["damageGameplayEffectId"] = geDamage.Id,
                [DamageExecution.SetByCallerChainBonusScale] = 9f,
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [effDamage.Id] = effDamage },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>(StringComparer.Ordinal) { [geDamage.Id] = geDamage });
        using var sim = NewSim(registry, enemyMaxHp: 200f);

        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = effDamage.Id },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            [new CombatTargetRef(ECombatSide.Enemy, 0)]);

        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(190f).Within(Epsilon),
            "内容参数中的 ChainBonusScale=9 不得放大伤害，应按宿主 CurrentChainBonus=0 结算 10 点");

        // 给目标挂阻断标签：GAS 阻断后不得回落直伤。
        sim.EnemyTeam.Enemies[0].Asc.Tags.AddTag("state.block_dmg");
        sim.EffectExecutor.ExecuteEffectRef(
            new EffectRefDto { EffectId = effDamage.Id },
            sim,
            new CombatTargetRef(ECombatSide.Player, 0),
            [new CombatTargetRef(ECombatSide.Enemy, 0)]);

        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(190f).Within(Epsilon),
            "配置了合法 GE 但被 ApplicationBlockedTags 阻断时，绝不得回落到无标签直伤");
    }

    [Test]
    public void Magic_orb_uses_magic_taken_scale_and_all_negative_attack_resolves_producer()
    {
        var magicOrb = new OrbTypeDto
        {
            Id = "orb.magic_test",
            DisplayNameId = "orb.magic_test",
            Element = EElement.Blue,
            DamageKind = EDamageKind.Magical,
            AttackSource = EOrbAttackSource.Magic,
            DealsDamage = true,
            PerOrbAmount = 20f,
            AttackBonusScale = 0f,
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            orbs: new Dictionary<string, OrbTypeDto>(StringComparer.Ordinal) { [magicOrb.Id] = magicOrb });
        using var sim = NewSim(registry, playerCount: 2, enemyMaxHp: 200f);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.MagicAttack, -10f);
        sim.PlayerTeam.Characters[1].Asc.SetBaseValue(AttributeIds.MagicAttack, -3f);
        sim.PlayerTeam.Characters[1].Asc.SetBaseValue(AttributeIds.DamageDealtScale, 0.5f);
        sim.EnemyTeam.Enemies[0].Asc.SetBaseValue(AttributeIds.MagicDamageTakenScale, 0.5f);

        // 传入 producerIndex = -1 强制走 ResolveHighestAttackCharacter：全员负攻下应选中 -3 的 1 号（带 +50% 增伤）。
        sim.Orbs.Grant(sim, magicOrb.Id, producerIndex: -1, count: 3);
        var result = sim.Orbs.TriggerManual(sim);

        Assert.That(result.Triggered, Is.True);
        // 每球 20 × (1 + 0.5 增伤 + 0.5 魔法受伤倍率) = 40，共 3 球 = 120 伤害。
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(80f).Within(Epsilon),
            "魔法球必须吃 MagicDamageTakenScale，且全员负攻下正确选出魔攻最高者（槽位 1）");
    }

    [Test]
    public void Marble_phase_filtered_effect_does_not_burn_once_per_turn_latch_and_fill_hand_requires_active_skill()
    {
        var drawEff = new EffectDto { Id = "eff.draw1", Kind = EEffectKind.Draw, Params = new() { ["count"] = 1 } };
        var fillAction = new SkillActionDto { Id = "act.fill", Kind = ESkillActionKind.FillHand };
        var hookBuff = new BuffDto
        {
            Id = "test.hook_once",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnActiveSkillCast = [new EffectRefDto { EffectId = drawEff.Id, Params = new() { ["oncePerTurn"] = true } }],
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [drawEff.Id] = drawEff },
            skillActions: new Dictionary<string, SkillActionDto>(StringComparer.Ordinal) { [fillAction.Id] = fillAction },
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [hookBuff.Id] = hookBuff });
        var deck = Enumerable.Range(0, 5).Select(i => new CardRuntimeEntry($"c{i}", $"rt{i}")).ToList();
        var character = CharacterBattleInstance.CreateForTests("c0", new Dictionary<string, float>(StringComparer.Ordinal)
        {
            [AttributeIds.MaxHealth] = 100f,
            [AttributeIds.MaxEnergy] = 10f,
            [AttributeIds.InitialEnergy] = 10f,
        }, drawPile: deck);
        using var sim = new CombatSimulation(
            new PlayerTeamState([character], 100),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 100)]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Marble);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), hookBuff.Id);
        // 弹珠期触发 Draw 被过滤空过，不得消耗 oncePerTurn 门闩。
        sim.Buffs.FireActiveSkillCast(sim, 0);
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.Zero);

        // 切回玩家阶段再触发同一钩子应正常抽 1 张牌。
        sim.TransitionTo(ECombatPhase.Player);
        sim.Buffs.FireActiveSkillCast(sim, 0);
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(1), "弹珠期被过滤的效果不得消耗 oncePerTurn 门闩");

        // FillHand 在非 ActiveSkill 通道下应静默跳过。
        sim.SetDiscardChannel(EDiscardChannel.CardExecution);
        sim.EffectExecutor.ExecuteSkillActionRef(new SkillActionRefDto { ActionId = fillAction.Id },
            sim, new CombatTargetRef(ECombatSide.Player, 0), [new CombatTargetRef(ECombatSide.Player, 0)]);
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(1), "FillHand 非 ActiveSkill 通道不得补满手牌");

        sim.SetDiscardChannel(EDiscardChannel.ActiveSkill);
        sim.EffectExecutor.ExecuteSkillActionRef(new SkillActionRefDto { ActionId = fillAction.Id },
            sim, new CombatTargetRef(ECombatSide.Player, 0), [new CombatTargetRef(ECombatSide.Player, 0)]);
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(5), "FillHand 在 ActiveSkill 通道应抽光剩余牌堆");
    }

    #endregion

    #region T9：GAS、周期 GE、领域、聚合器与护盾事件序

    [Test]
    public void One_turn_ge_fires_on_turn_end_and_mid_turn_tag_unsuspends_ongoing_ge()
    {
        var asc = new AbilitySystemComponent();
        asc.Attributes.InitAttribute(AttributeIds.PhysicalAttack, 10f);
        var dispatcher = new CountingHookDispatcher();
        asc.HookDispatcher = dispatcher;

        var oneTurnGe = new GameplayEffectDefDto
        {
            Id = "ge.one_turn",
            DurationPolicy = EDurationPolicy.HasDuration,
            DurationTurns = 1,
            Hooks = new GameplayEffectHooksDto
            {
                OnTurnEnd = [new SkillActionRefDto { ActionId = "a1" }],
                OnRemove = [new SkillActionRefDto { ActionId = "a2" }],
            },
        };
        var ongoingGe = new GameplayEffectDefDto
        {
            Id = "ge.ongoing",
            DurationPolicy = EDurationPolicy.Infinite,
            OngoingRequiredTags = ["state.enraged"],
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.PhysicalAttack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 25f },
                },
            ],
        };

        asc.ApplyGameplayEffect(new GameplayEffectSpec(oneTurnGe, targetAsc: asc));
        asc.ApplyGameplayEffect(new GameplayEffectSpec(ongoingGe, targetAsc: asc));
        Assert.That(asc.GetCurrentValue(AttributeIds.PhysicalAttack), Is.EqualTo(10f), "缺少 OngoingRequiredTags 时应休眠");

        // 回合中补上标签应立刻解除休眠并生效。
        asc.Tags.AddTag("state.enraged");
        Assert.That(asc.GetCurrentValue(AttributeIds.PhysicalAttack), Is.EqualTo(35f), "标签变化应即时刷新 OngoingRequiredTags 休眠状态");

        asc.OnTurnEnd();
        Assert.That(dispatcher.TurnEndCount, Is.EqualTo(1), "1 回合 GE 到期前必须触发 1 次 OnTurnEnd");
        Assert.That(dispatcher.RemoveCount, Is.EqualTo(1), "1 回合 GE 到期后触发 1 次 OnRemove");
        Assert.That(asc.ActiveEffects.Any(e => e.Def.Id == oneTurnGe.Id), Is.False);
    }

    [Test]
    public void Aggregator_override_is_deterministic_by_insertion_order_and_enforces_attribute_bounds()
    {
        var asc = new CombatAscFactory().BuildAsc(
            new Dictionary<string, AttributeDefDto>(StringComparer.Ordinal)
            {
                [AttributeIds.Shield] = new() { Id = AttributeIds.Shield, DefaultBase = 0f, AllowNegative = false, MaxValue = 50f },
                [AttributeIds.PhysicalAttack] = new() { Id = AttributeIds.PhysicalAttack, DefaultBase = 10f, AllowNegative = true },
            },
            new Dictionary<string, float>(StringComparer.Ordinal));

        asc.SetBaseValue(AttributeIds.Shield, -20f);
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(0f), "AllowNegative=false 下负值应夹紧为 0");
        asc.SetBaseValue(AttributeIds.Shield, 80f);
        Assert.That(asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(50f), "超过 MaxValue 应夹紧到上限");

        var h1 = Guid.NewGuid();
        var h2 = Guid.NewGuid();
        asc.Aggregator.SetModifiersForHandle(AttributeIds.PhysicalAttack, h1, [new AttributeModifier(EAttributeModifierOp.Override, 20f, order: 0, h1)]);
        asc.Aggregator.SetModifiersForHandle(AttributeIds.PhysicalAttack, h2, [new AttributeModifier(EAttributeModifierOp.Override, 99f, order: 0, h2)]);
        Assert.That(asc.GetCurrentValue(AttributeIds.PhysicalAttack), Is.EqualTo(99f), "同 Order Override 确定性取后注册句柄");
    }

    [Test]
    public void Domain_failure_preserves_previous_domain_and_external_ge_removal_clears_domain_state()
    {
        var domainBuff = new BuffDto { Id = "test.dom_buff", DurationType = EBuffDurationType.Permanent };
        var domA = new GameplayEffectDefDto
        {
            Id = "ge.dom_a",
            DurationPolicy = EDurationPolicy.Infinite,
            GrantedTags = ["domain.a"],
            DomainBuffRefs = [new BuffRefDto { BuffId = domainBuff.Id }],
        };
        var domBlocked = new GameplayEffectDefDto
        {
            Id = "ge.dom_blocked",
            DurationPolicy = EDurationPolicy.Infinite,
            ApplicationRequiredTags = ["missing.required.tag"],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [domainBuff.Id] = domainBuff },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>(StringComparer.Ordinal)
            {
                [domA.Id] = domA,
                [domBlocked.Id] = domBlocked,
            });
        using var sim = NewSim(registry);

        Assert.That(sim.DomainManager.TrySetPlayerDomain(domA.Id), Is.True);
        Assert.That(sim.PlayerTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo(domA.Id));
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(domainBuff.Id), Is.Not.Null);

        // 新领域不满足准入标签：必须失败且保留旧领域与领域 Buff。
        Assert.That(sim.DomainManager.TrySetPlayerDomain(domBlocked.Id), Is.False);
        Assert.That(sim.PlayerTeam.ActiveDomain?.GameplayEffectId, Is.EqualTo(domA.Id), "新领域准入失败不得误拆旧领域");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(domainBuff.Id), Is.Not.Null);

        // 外部直接移除队伍 ASC 上的领域 GE：必须自动清空 ActiveDomain 并卸除领域 Buff。
        sim.PlayerTeam.Asc.RemoveActiveEffect(sim.PlayerTeam.ActiveDomain!.ActiveEffectHandle);
        Assert.That(sim.PlayerTeam.ActiveDomain, Is.Null, "领域 GE 被外部移除时必须同步清空 ActiveDomain");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(domainBuff.Id), Is.Null, "领域 Buff 必须随外部移除一并卸除");
    }

    [Test]
    public void Shield_break_emits_hit_and_damage_before_on_shield_depleted_and_reports_exact_absorbed()
    {
        var reShield = new EffectDto { Id = "eff.reshield", Kind = EEffectKind.GainShield, Params = new() { ["amount"] = 50 } };
        var markerBuff = new BuffDto { Id = "test.depleted_marker", DurationType = EBuffDurationType.Permanent };
        var applyMarker = new EffectDto { Id = "eff.apply_marker", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = markerBuff.Id } };
        var shieldReactor = new BuffDto
        {
            Id = "test.shield_reactor",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnShieldDepleted =
                [
                    new EffectRefDto { EffectId = reShield.Id },
                    new EffectRefDto { EffectId = applyMarker.Id },
                ],
            },
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [reShield.Id] = reShield, [applyMarker.Id] = applyMarker },
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [markerBuff.Id] = markerBuff, [shieldReactor.Id] = shieldReactor });
        using var sim = NewSim(registry, playerMaxHp: 100f);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), shieldReactor.Id);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.Shield, 30f);
        sim.Presentation.Drain();

        var settlement = DamagePipeline.Settle(sim, new CombatTargetRef(ECombatSide.Enemy, 0), new CombatTargetRef(ECombatSide.Player, 0), 50f);

        Assert.That(settlement.ShieldAbsorbed, Is.EqualTo(30f).Within(Epsilon), "即使破盾钩子立刻补了 50 新盾，ShieldAbsorbed 仍须精确回报本次吸收的 30");
        Assert.That(settlement.HealthLoss, Is.EqualTo(20f).Within(Epsilon));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(50f).Within(Epsilon));

        var events = sim.Presentation.Drain().ToList();
        var hitIndex = events.FindIndex(e => e is EnemyAttackHitEvent);
        var dmgIndex = events.FindIndex(e => e is DamageDealtEvent);
        var markerIndex = events.FindIndex(e => e is BuffAppliedEvent a && a.BuffId == markerBuff.Id);
        Assert.That(hitIndex, Is.GreaterThanOrEqualTo(0));
        Assert.That(dmgIndex, Is.GreaterThan(hitIndex));
        Assert.That(markerIndex, Is.GreaterThan(dmgIndex), "破盾钩子事件必须排在 EnemyAttackHitEvent 与 DamageDealtEvent 之后");
    }

    #endregion

    private static CombatSimulation NewSim(
        GameDefinitionRegistry registry,
        int playerCount = 1,
        float playerMaxHp = 100f,
        float enemyMaxHp = 100f)
    {
        var characters = Enumerable.Range(0, playerCount).Select(i => CharacterBattleInstance.CreateForTests(
            $"c{i}",
            new Dictionary<string, float>(StringComparer.Ordinal)
            {
                [AttributeIds.MaxHealth] = playerMaxHp,
                [AttributeIds.PhysicalAttack] = 10f,
                [AttributeIds.MagicAttack] = 10f,
                [AttributeIds.MaxEnergy] = 10f,
                [AttributeIds.InitialEnergy] = 10f,
            })).ToArray();
        var enemies = new[] { new EnemyUnit("e0", "slime", (int)enemyMaxHp) };
        return new CombatSimulation(
            new PlayerTeamState(characters, sharedMaxHp: (int)(playerCount * playerMaxHp)),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 42);
    }

    private sealed class CountingHookDispatcher : IGameplayEffectHookDispatcher
    {
        public int TurnEndCount { get; private set; }
        public int RemoveCount { get; private set; }

        public void DispatchTurnStart(ActiveGameplayEffect _, IReadOnlyList<SkillActionRefDto> __) { }
        public void DispatchTurnEnd(ActiveGameplayEffect _, IReadOnlyList<SkillActionRefDto> __) => TurnEndCount++;
        public void DispatchRemove(ActiveGameplayEffect _, IReadOnlyList<SkillActionRefDto> __) => RemoveCount++;
    }
}