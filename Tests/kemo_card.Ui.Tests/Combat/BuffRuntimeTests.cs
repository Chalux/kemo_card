using System.Globalization;
using System.Text.Json;
using KemoCard.Frame.Condition;
using KemoCard.Domain.Condition;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Gas.Executions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Condition;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Gas;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// BuffInstance 运行时：叠层、修正聚合、条件休眠、驱散 tag 规则、时长 tick、
/// 槽位 buff（伤害/充能）与连携批量定档的端到端行为。
/// </summary>
[TestFixture]
public sealed class BuffRuntimeTests
{
    private static readonly Dictionary<string, float> BaseAttrs = new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = 50,
        [AttributeIds.Attack] = 10,
    };

    /// <summary>
    /// 条件域是进程级静态状态：显式注册内置条件，避免 IdentityMatch 等条件求值依赖其它 fixture
    /// 的执行顺序（注册表为空时条件恒不通过）。
    /// </summary>
    [OneTimeSetUp]
    public void RegisterCombatConditions()
    {
        ConditionDomains.Combat.Clear();
        BuiltinCombatConditions.RegisterAll(ConditionDomains.Combat);
    }

    #region 构造辅助

    private static CombatSimulation BuildSim(
        Action<GameDefinitionRegistry>? extend = null,
        CharacterBattleInstance[]? characters = null,
        int enemyHp = 100)
    {
        var registry = new GameDefinitionRegistry();
        extend?.Invoke(registry);
        var team = new PlayerTeamState(
            characters ?? [CharacterBattleInstance.CreateForTests("c0", BaseAttrs)],
            sharedMaxHp: 200);
        var enemyTeam = new EnemyTeamState([new EnemyUnit("e0", "slime", maxHp: enemyHp)]);
        return new CombatSimulation(team, enemyTeam, new CombatRuleEngine([]), registry);
    }

    private static BuffDto StatBuff(string id = "buff.stat", int addAttack = 6, int maxStacks = 1) => new()
    {
        Id = id,
        MaxStacks = maxStacks,
        StackRule = EBuffStackRule.Add,
        DurationType = EBuffDurationType.Permanent,
        Modifiers =
        [
            new AttributeModifierDefDto
            {
                AttributeId = AttributeIds.Attack,
                Operation = EAttributeModifierOp.Add,
                Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = addAttack },
            },
        ],
    };

    #endregion

    #region 投放与叠层

    [Test]
    public void Combined_hook_intervals_advance_independently_and_fire_only_when_both_are_due()
    {
        var instance = new BuffInstance(new BuffDto
        {
            Id = "test.combined_interval",
            DurationType = EBuffDurationType.Permanent,
        }, null);

        // 全局与回合间隔相同：第 1 次两者都到 1，失败时不能只消耗其中一个计数。
        Assert.That(instance.AdvanceHookTriggerIntervals("hook", 2, 2), Is.False);
        Assert.That(instance.AdvanceHookTriggerIntervals("hook", 2, 2), Is.True);
        Assert.That(instance.AdvanceHookTriggerIntervals("hook", 2, 2), Is.False);
        Assert.That(instance.AdvanceHookTriggerIntervals("hook", 2, 2), Is.True);

        // 全局 4 次、回合 2 次：第 2 次回合到点但全局未到，仍要推进全局计数，第 4 次同时到点放行。
        Assert.That(instance.AdvanceHookTriggerIntervals("slow", 4, 2), Is.False);
        Assert.That(instance.AdvanceHookTriggerIntervals("slow", 4, 2), Is.False);
        Assert.That(instance.AdvanceHookTriggerIntervals("slow", 4, 2), Is.False);
        Assert.That(instance.AdvanceHookTriggerIntervals("slow", 4, 2), Is.True);

        instance.ResetTurnFlags();
        Assert.That(instance.AdvanceHookTriggerIntervals("slow", 4, 2), Is.False);
        Assert.That(instance.AdvanceHookTriggerIntervals("slow", 4, 2), Is.False,
            "重置回合账后，仅回合间隔到点不能放行");
    }

    [Test]
    public void Apply_with_unknown_buff_definition_fails_softly_without_mounting()
    {
        using var sim = BuildSim();
        var buff = StatBuff();

        // registry 里没有该 buff 定义 → 投放失败（软失败），容器保持为空；
        // 正路径（注册定义后挂载改属性）见 Apply_with_registered_definition_modifies_attribute。
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), buff.Id);

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.All, Is.Empty);
    }

    [Test]
    public void Apply_with_registered_definition_modifies_attribute()
    {
        var buff = StatBuff();
        using var sim = BuildSim(registry => CombatTestHelper.RebuildInto(
            registry,
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }));
        var before = sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack);

        var result = sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), buff.Id);

        Assert.That(result.Success, Is.True);
        Assert.That(
            sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack),
            Is.EqualTo(before + 6));
    }

    [Test]
    public void Add_stack_multiplies_modifier_and_caps_at_max()
    {
        var buff = StatBuff(maxStacks: 3);
        using var sim = BuildSim(registry => CombatTestHelper.RebuildInto(
            registry,
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }));
        var target = new CombatTargetRef(ECombatSide.Player, 0);
        var before = sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack);

        sim.Buffs.Apply(sim, target, buff.Id);
        sim.Buffs.Apply(sim, target, buff.Id);
        sim.Buffs.Apply(sim, target, buff.Id);
        sim.Buffs.Apply(sim, target, buff.Id);

        var instance = sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id);
        Assert.That(instance!.Stacks, Is.EqualTo(3), "Add 叠层封顶 MaxStacks");
        Assert.That(
            sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack),
            Is.EqualTo(before + 18),
            "修正幅度随层数翻倍");
    }

    [Test]
    public void AllAllies_scope_expands_to_every_character()
    {
        var teamBuff = new BuffDto
        {
            Id = "buff.team",
            DurationType = EBuffDurationType.Permanent,
            ApplyScope = EBuffApplyScope.AllAllies,
            Modifiers = StatBuff().Modifiers,
        };
        var characters = Enumerable.Range(0, 4)
            .Select(i => CharacterBattleInstance.CreateForTests($"c{i}", BaseAttrs))
            .ToArray();
        using var sim = BuildSim(
            registry => CombatTestHelper.RebuildInto(
                registry,
                buffs: new Dictionary<string, BuffDto> { [teamBuff.Id] = teamBuff }),
            characters);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), teamBuff.Id);

        foreach (var character in sim.PlayerTeam.Characters)
        {
            Assert.That(character.Buffs.Find(teamBuff.Id), Is.Not.Null, "团队 buff 展开到每个队友");
        }
    }

    #endregion

    #region 条件休眠

    [Test]
    public void Condition_unmet_buff_is_dormant_and_contributes_nothing()
    {
        var buff = new BuffDto
        {
            Id = "buff.conditional",
            DurationType = EBuffDurationType.Permanent,
            ApplyScope = EBuffApplyScope.AllAllies,
            Conditions = [IdentityMatch(elementAny: [EElement.Blue], raceAny: [ERace.Animal])],
            Modifiers = StatBuff().Modifiers,
        };
        var blueHuman = CharacterBattleInstance.CreateForTests("blue", BaseAttrs, element: EElement.Blue);
        var redHuman = CharacterBattleInstance.CreateForTests("red", BaseAttrs, element: EElement.Red);
        var characters = new[] { blueHuman, redHuman };
        using var sim = BuildSim(
            registry => CombatTestHelper.RebuildInto(
                registry,
                buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }),
            characters);

        var attackBeforeBlue = blueHuman.Asc.GetCurrentValue(AttributeIds.Attack);
        var attackBeforeRed = redHuman.Asc.GetCurrentValue(AttributeIds.Attack);
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), buff.Id);

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id)!.IsDormant, Is.False, "蓝属性命中条件 → 激活");
        Assert.That(sim.PlayerTeam.Characters[1].Buffs.Find(buff.Id)!.IsDormant, Is.True, "红属性不命中 → 休眠");
        Assert.That(blueHuman.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(attackBeforeBlue + 6));
        Assert.That(redHuman.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(attackBeforeRed), "休眠 buff 不参与聚合");
    }

    /// <summary>描述约定（2026-09-25）：元素/种族维度**默认取"或"**（`·` = 或）。</summary>
    [Test]
    public void Condition_dimensions_default_to_or()
    {
        var buff = ConditionalAttackBuff(
            "buff.or",
            IdentityMatch(elementAny: [EElement.Blue], raceAny: [ERace.Animal]));
        var blueHuman = CharacterBattleInstance.CreateForTests("blue_human", BaseAttrs, element: EElement.Blue, race: ERace.Human);
        var redAnimal = CharacterBattleInstance.CreateForTests("red_animal", BaseAttrs, element: EElement.Red, race: ERace.Animal);
        var blueAnimal = CharacterBattleInstance.CreateForTests("blue_animal", BaseAttrs, element: EElement.Blue, race: ERace.Animal);
        var redHuman = CharacterBattleInstance.CreateForTests("red_human", BaseAttrs, element: EElement.Red, race: ERace.Human);
        using var sim = BuildSim(
            registry => CombatTestHelper.RebuildInto(
                registry,
                buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }),
            [blueHuman, redAnimal, blueAnimal, redHuman]);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), buff.Id);

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id)!.IsDormant, Is.False, "蓝·人类：命中元素");
        Assert.That(sim.PlayerTeam.Characters[1].Buffs.Find(buff.Id)!.IsDormant, Is.False, "红·动物：命中种族");
        Assert.That(sim.PlayerTeam.Characters[2].Buffs.Find(buff.Id)!.IsDormant, Is.False, "蓝·动物：两项都命中");
        Assert.That(sim.PlayerTeam.Characters[3].Buffs.Find(buff.Id)!.IsDormant, Is.True, "红·人类：两项都不命中");
    }

    /// <summary>描述里显式写「且」时才用 `matchAll: true`：每个已配置维度都必须命中。</summary>
    [Test]
    public void Condition_match_all_requires_every_configured_dimension()
    {
        var buff = ConditionalAttackBuff(
            "buff.match_all",
            IdentityMatch(elementAny: [EElement.Blue], raceAny: [ERace.Animal], matchAll: true));
        var blueAnimal = CharacterBattleInstance.CreateForTests("blue_animal", BaseAttrs, element: EElement.Blue, race: ERace.Animal);
        var blueHuman = CharacterBattleInstance.CreateForTests("blue_human", BaseAttrs, element: EElement.Blue, race: ERace.Human);
        var redAnimal = CharacterBattleInstance.CreateForTests("red_animal", BaseAttrs, element: EElement.Red, race: ERace.Animal);
        using var sim = BuildSim(
            registry => CombatTestHelper.RebuildInto(
                registry,
                buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }),
            [blueAnimal, blueHuman, redAnimal]);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), buff.Id);

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id)!.IsDormant, Is.False, "蓝·动物：两项都命中");
        Assert.That(sim.PlayerTeam.Characters[1].Buffs.Find(buff.Id)!.IsDormant, Is.True, "蓝·人类：缺动物 → 休眠");
        Assert.That(sim.PlayerTeam.Characters[2].Buffs.Find(buff.Id)!.IsDormant, Is.True, "红·动物：缺蓝 → 休眠");
    }

    /// <summary>`raceAll` = 显式「人类且学术」：列表内取且，只带其一不命中。</summary>
    [Test]
    public void Condition_race_all_requires_every_listed_race()
    {
        var buff = ConditionalAttackBuff(
            "buff.race_all",
            IdentityMatch(raceAll: [ERace.Human, ERace.Academic]));
        var both = CharacterBattleInstance.CreateForTests("both", BaseAttrs, race: ERace.Human | ERace.Academic);
        var humanOnly = CharacterBattleInstance.CreateForTests("human", BaseAttrs, race: ERace.Human);
        var academicOnly = CharacterBattleInstance.CreateForTests("academic", BaseAttrs, race: ERace.Academic);
        using var sim = BuildSim(
            registry => CombatTestHelper.RebuildInto(
                registry,
                buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }),
            [both, humanOnly, academicOnly]);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), buff.Id);

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id)!.IsDormant, Is.False, "人类·学术：两个都带");
        Assert.That(sim.PlayerTeam.Characters[1].Buffs.Find(buff.Id)!.IsDormant, Is.True, "只带人类 → 休眠");
        Assert.That(sim.PlayerTeam.Characters[2].Buffs.Find(buff.Id)!.IsDormant, Is.True, "只带学术 → 休眠");
    }

    /// <summary>
    /// `PartyCountScaled` 的人数筛选同样遵守描述约定：两个维度默认取"或"，
    /// `matchAll: true` 时只数两项都命中的角色。
    /// </summary>
    [Test]
    public void Party_count_scaled_defaults_to_or_and_match_all_counts_intersection()
    {
        var orBuff = PartyCountBuff("buff.count_or", matchAll: false);
        var andBuff = PartyCountBuff("buff.count_and", matchAll: true);
        var blueHuman = CharacterBattleInstance.CreateForTests("blue_human", BaseAttrs, element: EElement.Blue, race: ERace.Human);
        var redAnimal = CharacterBattleInstance.CreateForTests("red_animal", BaseAttrs, element: EElement.Red, race: ERace.Animal);
        var blueAnimal = CharacterBattleInstance.CreateForTests("blue_animal", BaseAttrs, element: EElement.Blue, race: ERace.Animal);
        var redHuman = CharacterBattleInstance.CreateForTests("red_human", BaseAttrs, element: EElement.Red, race: ERace.Human);
        using var sim = BuildSim(
            registry => CombatTestHelper.RebuildInto(
                registry,
                buffs: new Dictionary<string, BuffDto> { [orBuff.Id] = orBuff, [andBuff.Id] = andBuff }),
            [blueHuman, redAnimal, blueAnimal, redHuman]);

        var attackBefore = blueHuman.Asc.GetCurrentValue(AttributeIds.Attack);
        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), orBuff.Id);
        Assert.That(
            blueHuman.Asc.GetCurrentValue(AttributeIds.Attack),
            Is.EqualTo(attackBefore + 9),
            "默认取或：蓝·人类 + 红·动物 + 蓝·动物 = 3 人 × 3");

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), andBuff.Id);
        Assert.That(
            blueHuman.Asc.GetCurrentValue(AttributeIds.Attack),
            Is.EqualTo(attackBefore + 12),
            "matchAll 取且：只有蓝·动物命中 = 1 人 × 3（叠加在 9 之上）");
    }

    private static BuffDto ConditionalAttackBuff(string id, ConditionRefDto condition) => new()
    {
        Id = id,
        DurationType = EBuffDurationType.Permanent,
        ApplyScope = EBuffApplyScope.AllAllies,
        Conditions = [condition],
        Modifiers = StatBuff().Modifiers,
    };

    /// <summary>通用身份条件（IdentityMatch）的测试构造器：参数即内容 JSON 的同名字段。</summary>
    private static ConditionRefDto IdentityMatch(
        IReadOnlyList<EElement>? elementAny = null,
        IReadOnlyList<ERace>? raceAny = null,
        IReadOnlyList<ERace>? raceAll = null,
        bool matchAll = false,
        int partyMinCount = 0,
        IReadOnlyList<EElement>? partyElementAny = null,
        IReadOnlyList<ERace>? partyRaceAny = null)
    {
        var parameters = new Dictionary<string, object>(StringComparer.Ordinal);
        if (elementAny is { Count: > 0 })
            parameters["elementAny"] = elementAny.Select(value => value.ToString()).ToArray();
        if (raceAny is { Count: > 0 })
            parameters["raceAny"] = raceAny.Select(value => value.ToString()).ToArray();
        if (raceAll is { Count: > 0 })
            parameters["raceAll"] = raceAll.Select(value => value.ToString()).ToArray();
        if (matchAll)
            parameters["matchAll"] = true;
        if (partyMinCount > 0)
            parameters["partyMinCount"] = partyMinCount;
        if (partyElementAny is { Count: > 0 })
            parameters["partyElementAny"] = partyElementAny.Select(value => value.ToString()).ToArray();
        if (partyRaceAny is { Count: > 0 })
            parameters["partyRaceAny"] = partyRaceAny.Select(value => value.ToString()).ToArray();

        return new ConditionRefDto { Kind = "IdentityMatch", Params = parameters };
    }

    private static BuffDto PartyCountBuff(string id, bool matchAll) => new()
    {
        Id = id,
        DurationType = EBuffDurationType.Permanent,
        Modifiers =
        [
            new AttributeModifierDefDto
            {
                AttributeId = AttributeIds.Attack,
                Operation = EAttributeModifierOp.Add,
                Magnitude = new MagnitudeDefDto
                {
                    Kind = EMagnitudeKind.PartyCountScaled,
                    PerCount = 3,
                    CountElementAny = [EElement.Blue],
                    CountRaceAny = [ERace.Animal],
                    MatchAll = matchAll,
                },
            },
        ],
    };

    #endregion

    #region 驱散 tag 规则

    [Test]
    public void Dispel_skips_undispellable_tag_and_removes_others()
    {
        var plain = StatBuff(id: "buff.plain");
        var locked = new BuffDto
        {
            Id = "buff.locked",
            DurationType = EBuffDurationType.Permanent,
            Tags = [BuiltinBuffTags.Undispellable],
        };
        using var sim = BuildSim(registry => CombatTestHelper.RebuildInto(
            registry,
            buffs: new Dictionary<string, BuffDto>
            {
                [plain.Id] = plain,
                [locked.Id] = locked,
            }));
        var target = new CombatTargetRef(ECombatSide.Player, 0);
        sim.Buffs.Apply(sim, target, plain.Id);
        sim.Buffs.Apply(sim, target, locked.Id);

        var removedPlain = sim.Buffs.Dispel(sim, target, buffId: plain.Id);
        var removedLocked = sim.Buffs.Dispel(sim, target, buffId: locked.Id);

        Assert.That(removedPlain, Is.EqualTo(1), "无不可驱散 tag 的 buff 可被驱散");
        Assert.That(removedLocked, Is.EqualTo(0), "带不可驱散 tag 的 buff 被跳过");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(locked.Id), Is.Not.Null);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(plain.Id), Is.Null);
    }

    #endregion

    #region 时长 tick

    [Test]
    public void Turns_buff_expires_after_n_turn_ends()
    {
        var buff = new BuffDto
        {
            Id = "buff.timed",
            DurationType = EBuffDurationType.Turns,
            Duration = 2,
            Modifiers = StatBuff().Modifiers,
        };
        using var sim = BuildSim(registry => CombatTestHelper.RebuildInto(
            registry,
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }));
        var target = new CombatTargetRef(ECombatSide.Player, 0);
        sim.Buffs.Apply(sim, target, buff.Id);
        var before = sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack);

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id), Is.Not.Null, "第 1 回合结束仍在");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(before));

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id), Is.Null, "第 2 回合结束到期移除");
        Assert.That(
            sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack),
            Is.EqualTo(before - 6),
            "移除后修正撤销");
    }

    /// <summary>
    /// P0 回归（2026-09-19）：onTurnStart 钩子往<b>同一容器</b>追加 buff。
    /// 分发必须走快照——活列表枚举中修改会抛 InvalidOperationException（.NET 不允许）。
    /// </summary>
    [Test]
    public void TurnStart_hook_appending_to_same_container_completes_without_throwing()
    {
        var grow = new EffectDto
        {
            Id = "effect.grow",
            Kind = EEffectKind.ApplyBuff,
            Params = new Dictionary<string, object> { ["buffId"] = "buff.seed" },
        };
        var spawner = new BuffDto
        {
            Id = "buff.spawner",
            DurationType = EBuffDurationType.Permanent,
            Hooks = new BuffEffectHooksDto
            {
                OnTurnStart = [new EffectRefDto { EffectId = grow.Id }],
            },
        };
        var seed = StatBuff("buff.seed");
        using var sim = BuildSim(registry => CombatTestHelper.RebuildInto(
            registry,
            buffs: new Dictionary<string, BuffDto> { [spawner.Id] = spawner, [seed.Id] = seed },
            effects: new Dictionary<string, EffectDto> { [grow.Id] = grow }));
        var target = new CombatTargetRef(ECombatSide.Player, 0);
        sim.Buffs.Apply(sim, target, spawner.Id);

        Assert.DoesNotThrow(() => sim.Buffs.FireTurnStart(sim));

        var container = sim.PlayerTeam.Characters[0].Buffs;
        Assert.That(container.Find(spawner.Id), Is.Not.Null, "钩子触发后源 buff 仍在");
        Assert.That(container.Find(seed.Id), Is.Not.Null, "钩子挂载的新 buff 已就位");
    }

    /// <summary>
    /// P0 回归（2026-09-19）：同回合到期的两个 buff，前者的 onRemove 驱散了后者。
    /// 后者在到期补发时已不在容器：必须跳过（否则 onRemove 双触发）；
    /// 用 onRemove 挂载计数 marker buff 观察触发次数。
    /// </summary>
    [Test]
    public void TurnEnd_expiry_skips_instance_already_dispersed_by_earlier_onRemove()
    {
        var cleanse = new EffectDto
        {
            Id = "effect.cleanse",
            Kind = EEffectKind.RemoveBuff,
            Params = new Dictionary<string, object> { ["withTags"] = new List<string> { "test.dispel" } },
        };
        var mark = new EffectDto
        {
            Id = "effect.mark",
            Kind = EEffectKind.ApplyBuff,
            Params = new Dictionary<string, object> { ["buffId"] = "buff.echo" },
        };
        var doomed = new BuffDto
        {
            Id = "buff.doomed",
            DurationType = EBuffDurationType.Turns,
            Duration = 1,
            Hooks = new BuffEffectHooksDto
            {
                OnRemove = [new EffectRefDto { EffectId = cleanse.Id }],
            },
        };
        var bleed = new BuffDto
        {
            Id = "buff.bleed",
            DurationType = EBuffDurationType.Turns,
            Duration = 1,
            Tags = ["test.dispel"],
            Hooks = new BuffEffectHooksDto
            {
                OnRemove = [new EffectRefDto { EffectId = mark.Id }],
            },
        };
        var echo = StatBuff("buff.echo", maxStacks: 5);
        using var sim = BuildSim(registry => CombatTestHelper.RebuildInto(
            registry,
            buffs: new Dictionary<string, BuffDto> { [doomed.Id] = doomed, [bleed.Id] = bleed, [echo.Id] = echo },
            effects: new Dictionary<string, EffectDto> { [cleanse.Id] = cleanse, [mark.Id] = mark }));
        var target = new CombatTargetRef(ECombatSide.Player, 0);
        sim.Buffs.Apply(sim, target, doomed.Id);
        sim.Buffs.Apply(sim, target, bleed.Id);

        Assert.DoesNotThrow(() => sim.Buffs.FireTurnEnd(sim));

        var container = sim.PlayerTeam.Characters[0].Buffs;
        Assert.That(container.Find(doomed.Id), Is.Null, "doomed 到期移除");
        Assert.That(container.Find(bleed.Id), Is.Null, "bleed 被 onRemove 驱散（先于到期补发）");
        var marker = container.Find(echo.Id);
        Assert.That(marker, Is.Not.Null, "bleed 的 onRemove 至少触发一次（marker 已挂载）");
        Assert.That(marker!.Stacks, Is.EqualTo(1), "onRemove 不得双触发：已驱散的实例跳过到期补发");
    }

    #endregion

    /// <summary>
    /// IdentityMatch 的队伍人数门闩（2026-09-26 统一）：与主体维度取"且"，
    /// 只配人数时完全由人数决定。
    /// </summary>
    [Test]
    public void Identity_party_gate_requires_min_count_and_holder_match()
    {
        var buff = new BuffDto
        {
            Id = "buff.party_gate",
            DurationType = EBuffDurationType.Permanent,
            ApplyScope = EBuffApplyScope.AllAllies,
            Conditions =
            [
                IdentityMatch(
                    elementAny: [EElement.Blue],
                    partyMinCount: 2,
                    partyElementAny: [EElement.Blue]),
            ],
            Modifiers = StatBuff().Modifiers,
        };
        var blueA = CharacterBattleInstance.CreateForTests("blue_a", BaseAttrs, element: EElement.Blue);
        var blueB = CharacterBattleInstance.CreateForTests("blue_b", BaseAttrs, element: EElement.Blue);
        var red = CharacterBattleInstance.CreateForTests("red", BaseAttrs, element: EElement.Red);
        using var sim = BuildSim(
            registry => CombatTestHelper.RebuildInto(
                registry,
                buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }),
            [blueA, blueB, red]);

        sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), buff.Id);

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find(buff.Id)!.IsDormant, Is.False, "蓝主体 + 队伍 2 蓝 → 激活");
        Assert.That(sim.PlayerTeam.Characters[1].Buffs.Find(buff.Id)!.IsDormant, Is.False, "第二蓝同样激活");
        Assert.That(sim.PlayerTeam.Characters[2].Buffs.Find(buff.Id)!.IsDormant, Is.True, "红主体不命中（人数够也没用）");
    }

    /// <summary>
    /// 新写法 <c>targetFilter.condition</c> 正常筛选：IdentityMatch 逐候选判定，excludeSelf 剔除来源。
    /// </summary>
    [Test]
    public void Target_filter_condition_filters_candidates_and_respects_exclude_self()
    {
        using var sim = BuildSim(characters:
        [
            CharacterBattleInstance.CreateForTests("blue_a", BaseAttrs, element: EElement.Blue),
            CharacterBattleInstance.CreateForTests("green", BaseAttrs, element: EElement.Green),
            CharacterBattleInstance.CreateForTests("blue_b", BaseAttrs, element: EElement.Blue),
        ]);
        var source = new CombatTargetRef(ECombatSide.Player, 0);
        var parameters = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["targetFilter"] = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["excludeSelf"] = true,
                ["condition"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["kind"] = "IdentityMatch",
                    ["params"] = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["elementAny"] = new[] { "Blue" },
                    },
                },
            },
        };

        var targets = CombatTargetSelector.Resolve(sim, source, parameters);

        Assert.That(
            targets,
            Is.EqualTo(new[] { new CombatTargetRef(ECombatSide.Player, 2) }),
            "只命中非来源的蓝属性候选");
    }

    #region 伤害公式（DamageDealtScale + 连携加算）

    [Test]
    public void Damage_execution_multiplies_dealt_scale_and_chain_additively()
    {
        var source = new AbilitySystemComponent();
        source.SetBaseValue(AttributeIds.Attack, 10f);
        source.SetBaseValue(AttributeIds.DamageDealtScale, 0.25f);
        var target = new AbilitySystemComponent();
        target.SetBaseValue(AttributeIds.MaxHealth, 100f);
        target.SetBaseValue(AttributeIds.Health, 100f);
        target.SetBaseValue(AttributeIds.Defense, 2f);
        target.SetBaseValue(AttributeIds.DamageTakenScale, 0.5f);

        var spec = new GameplayEffectSpec(
            new GameplayEffectDefDto { Id = "ge.test", DurationPolicy = EDurationPolicy.Instant },
            sourceAsc: source,
            targetAsc: target,
            setByCaller: new Dictionary<string, float>
            {
                ["Amount"] = 12f,
                [DamageExecution.SetByCallerChainBonusScale] = 0.5f,
            });

        new DamageExecution().Execute(new ExecutionDefDto(), spec, target);

        // base = 12 + 10(物攻) − 2(物防) = 20；
        // ×(1 + 0.25 增伤 + 0.5 受伤增加) = 35 → ×(1 + 0.5 连携) = 52.5（规格「一律加算，连携除外」）。
        Assert.That(target.GetCurrentValue(AttributeIds.Health), Is.EqualTo(100f - 52.5f).Within(0.001f));
    }

    #endregion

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
        using var sim = NewBuffAlignSim(registry);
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
        using var sim = NewBuffAlignSim(registry, playerMaxHp: 100f);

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
        using var sim = NewBuffAlignSim(registry);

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
        using var sim = NewBuffAlignSim(registry, playerCount: 2);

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

    private static CombatSimulation NewBuffAlignSim(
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
                [AttributeIds.Attack] = 10f,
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

    #region 免疫的投放边界

    [TestCase(CombatConstants.PoisonTag, "turing_passive_p1")]
    [TestCase(CombatConstants.SealedTag, "reinhardt_passive_p1")]
    [TestCase(CombatConstants.VirusTag, "perseus_passive_p1")]
    public void Immune_effect_must_not_execute_apply_or_remove_payload(string tag, string passive)
    {
        using var sim = BuildImmuneReviewSim();
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), passive);
        AddDamagingDebuff(sim, tag);

        new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()], "review.debuff");

        Assert.That(sim.PlayerTeam.Characters[0].Asc.Tags.HasTag(tag), Is.False);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(1000), "免疫应拦截应用与移除钩子的伤害");
    }

    [Test]
    public void Immune_damage_effect_must_not_fall_back_to_untagged_damage()
    {
        using var sim = BuildImmuneReviewSim();
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), "turing_passive_p1");
        sim.Definitions.Store.GameplayEffectsMutable["review.poison"] = new()
        {
            Id = "review.poison", DurationPolicy = EDurationPolicy.Instant,
            GrantedTags = [CombatConstants.PoisonTag], Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        sim.Definitions.Store.EffectsMutable["review.hit"] = new()
        {
            Id = "review.hit", Kind = EEffectKind.Damage,
            Params = new() { ["amount"] = 25, ["damageGameplayEffectId"] = "review.poison" }
        };

        sim.EffectExecutor.ExecuteEffectRef(new() { EffectId = "review.hit" }, sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player()]);

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(1000));
    }

    [Test]
    public void Immune_target_must_not_prevent_effect_on_nonimmune_teammate()
    {
        using var sim = BuildImmuneReviewSim();
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), "turing_passive_p1");
        AddDamagingDebuff(sim, CombatConstants.PoisonTag);
        var teammate = CombatTestHelper.Player(1);

        new GameplayEffectApplicator(sim.Definitions).ApplyToTargets(sim, CombatTestHelper.Enemy(), [CombatTestHelper.Player(), teammate], "review.debuff");

        Assert.That(sim.PlayerTeam.Characters[0].Asc.Tags.HasTag(CombatConstants.PoisonTag), Is.False);
        Assert.That(sim.PlayerTeam.Characters[1].Asc.Tags.HasTag(CombatConstants.PoisonTag), Is.True);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(975));
    }

    #endregion

    private static CombatSimulation BuildImmuneReviewSim()
    {
        var characters = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests($"c{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 40
            },
            drawPile: Enumerable.Range(0, 5).Select(j => new CardRuntimeEntry("xuanyu_thunder_raid", $"card{i}.{j}")),
            activeSkillChain: [new() { SkillId = "review.skill", Cooldown = 5 }], element: EElement.Red)).ToArray();
        characters[0].DrawCards(1);
        var enemies = new[] { new EnemyUnit("e", "unknown", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 1000 }) };
        return new(new PlayerTeamState(characters, 1000), new EnemyTeamState(enemies), new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(), initialPhase: ECombatPhase.Player);
    }

    private static void AddDamagingDebuff(CombatSimulation sim, string tag)
    {
        sim.Definitions.Store.SkillActionsMutable["review.apply_damage"] = new()
        {
            Id = "review.apply_damage", Kind = ESkillActionKind.ApplyGameplayEffect,
            Params = new() { ["gameplayEffectId"] = "review.damage", ["Amount"] = 25 }
        };
        sim.Definitions.Store.GameplayEffectsMutable["review.damage"] = new()
        {
            Id = "review.damage", DurationPolicy = EDurationPolicy.Instant, Executions = [new() { Kind = "Damage", AttackScale = 0 }]
        };
        sim.Definitions.Store.GameplayEffectsMutable["review.debuff"] = new()
        {
            Id = "review.debuff", DurationPolicy = EDurationPolicy.HasDuration, DurationTurns = 3, GrantedTags = [tag],
            Hooks = new()
            {
                OnApply = [new() { ActionId = "review.apply_damage" }],
                OnRemove = [new() { ActionId = "review.apply_damage" }]
            }
        };
    }

    [Test]
    public void Buff_removed_by_turn_end_hook_should_not_reregister_modifiers()
    {
        var remove = new EffectDto { Id = "remove", Kind = EEffectKind.RemoveBuff, Params = new() { ["buffId"] = "temporary" } };
        var buff = new BuffDto
        {
            Id = "temporary", StackRule = EBuffStackRule.Add, MaxStacks = 2, DurationType = EBuffDurationType.Turns, Duration = 2,
            Modifiers = [Add(AttributeIds.Attack, 6)], Hooks = new() { OnTurnEnd = [new() { EffectId = remove.Id }] }
        };
        using var sim = BuildAuditBuffSim(CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [remove.Id] = remove },
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff }));
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id).Instance!.TickTurnEnd();
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.All, Is.Empty);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10));
    }

    [Test]
    public void Buff_apply_hook_cycle_should_be_rejected_by_content_validator()
    {
        var effect = new EffectDto { Id = "apply_again", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = "recursive" } };
        var buff = new BuffDto
        {
            Id = "recursive", StackRule = EBuffStackRule.Replace, DurationType = EBuffDurationType.Permanent,
            Hooks = new() { OnApply = [new() { EffectId = effect.Id }] }
        };
        var registry = CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [effect.Id] = effect },
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff });
        Assert.That(registry.Store.TryGetBuff(buff.Id, out _), Is.False);
        Assert.That(registry.Store.TryGetEffect(effect.Id, out _), Is.False);
    }

    [Test]
    public void Buff_recursion_bypassing_admission_is_bounded_at_runtime()
    {
        var registry = CombatTestHelper.CreateFullRegistry();
        registry.Store.EffectsMutable["apply"] = new() { Id = "apply", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = "loop" } };
        registry.Store.BuffsMutable["loop"] = new()
        {
            Id = "loop", StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Permanent, Hooks = new() { OnApply = [new() { EffectId = "apply" }] }
        };
        using var sim = BuildAuditBuffSim(registry);
        Assert.DoesNotThrow(() => sim.Buffs.Apply(sim, CombatTestHelper.Player(), "loop"));
        Assert.That(sim.RejectedEffectExecutionCount, Is.GreaterThan(0));
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.All, Has.Count.EqualTo(1));
    }


    [Test]
    public void Buff_added_to_a_later_holder_at_turn_end_does_not_tick_immediately()
    {
        var effect = new EffectDto { Id = "add", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = "new", ["hookTargets"] = "allies" } };
        var original = new BuffDto
        {
            Id = "original", DurationType = EBuffDurationType.Permanent,
            Hooks = new() { OnTurnEnd = [new() { EffectId = effect.Id }] }
        };
        var added = new BuffDto { Id = "new", DurationType = EBuffDurationType.Turns, Duration = 1 };
        using var sim = BuildAuditBuffSim(CombatTestHelper.CreateFullRegistry(effects: new Dictionary<string, EffectDto> { [effect.Id] = effect },
            buffs: new Dictionary<string, BuffDto> { [original.Id] = original, [added.Id] = added }));
        sim.Buffs.Apply(sim, CombatTestHelper.Player(), original.Id);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters.Skip(1).All(character => character.Buffs.Find(added.Id) is not null), Is.True);
    }


    [Test]
    public void Deferred_turn_hook_and_refresh_feedback_are_not_rejected_as_sync_cycles()
    {
        var store = new GameDefinitionStore();
        store.EffectsMutable["apply"] = new() { Id = "apply", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = "safe" } };
        store.BuffsMutable["safe"] = new()
        {
            Id = "safe", DurationType = EBuffDurationType.Permanent,
            StackRule = EBuffStackRule.Refresh, Hooks = new() { OnApply = [new() { EffectId = "apply" }], OnTurnStart = [new() { EffectId = "apply" }] }
        };
        Assert.That(new ContentDefinitionValidator().Validate(store), Is.Empty);
    }


    [TestCase(EBuffStackRule.Refresh, 1)]
    [TestCase(EBuffStackRule.Add, 3)]
    public void Finite_buff_apply_and_stack_feedback_keeps_a_single_instance(EBuffStackRule rule, int stacks)
    {
        var buff = new BuffDto
        {
            Id = "finite", DurationType = EBuffDurationType.Permanent, StackRule = rule, MaxStacks = 3,
            Hooks = new() { OnApply = [new() { EffectId = "apply" }], OnStackChanged = [new() { EffectId = "apply" }] }
        };
        var effect = new EffectDto { Id = "apply", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = buff.Id } };
        var registry = CombatTestHelper.CreateFullRegistry(buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff },
            effects: new Dictionary<string, EffectDto> { [effect.Id] = effect });
        Assert.That(registry.Store.Buffs.ContainsKey(buff.Id), Is.True);
        using var sim = BuildAuditBuffSim(registry);
        Assert.That(sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id).Success, Is.True);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.All.Single().Stacks, Is.EqualTo(stacks));
        Assert.That(sim.RejectedEffectExecutionCount, Is.Zero);
    }

    [TestCase(EStackingPolicy.AggregateByTarget)]
    [TestCase(EStackingPolicy.AggregateBySource)]
    public void Finite_ge_apply_and_stack_feedback_reaches_max_stacks_without_budget_rejection(EStackingPolicy policy)
    {
        var ge = new GameplayEffectDefDto
        {
            Id = "finite", DurationPolicy = EDurationPolicy.Infinite, StackingPolicy = policy, MaxStacks = 3,
            Hooks = new() { OnApply = [new() { ActionId = "stack" }], OnStackChanged = [new() { ActionId = "stack" }] }
        };
        var action = new SkillActionDto { Id = "stack", Kind = ESkillActionKind.ApplyGameplayEffect, Params = new() { ["gameplayEffectId"] = ge.Id } };
        var registry = CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [ge.Id] = ge },
            skillActions: new Dictionary<string, SkillActionDto> { [action.Id] = action });
        Assert.That(registry.Store.GameplayEffects.ContainsKey(ge.Id), Is.True);
        using var sim = BuildAuditBuffSim(registry);
        new GameplayEffectApplicator(registry).ApplyToTargets(sim, CombatTestHelper.Player(), [CombatTestHelper.Player()], ge.Id);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.ActiveEffects.Single().Stacks, Is.EqualTo(3));
        Assert.That(sim.RejectedEffectExecutionCount, Is.Zero);
    }

    [Test]
    public void Aggregated_ge_remove_and_recreate_feedback_is_rejected()
    {
        var ge = new GameplayEffectDefDto
        {
            Id = "loop", DurationPolicy = EDurationPolicy.Infinite, StackingPolicy = EStackingPolicy.AggregateByTarget,
            Hooks = new() { OnApply = [new() { ActionId = "remove" }], OnRemove = [new() { ActionId = "apply" }] }
        };
        var apply = new SkillActionDto { Id = "apply", Kind = ESkillActionKind.ApplyGameplayEffect, Params = new() { ["gameplayEffectId"] = ge.Id } };
        var remove = new SkillActionDto { Id = "remove", Kind = ESkillActionKind.RemoveGameplayEffect, Params = new() { ["gameplayEffectId"] = ge.Id } };
        var registry = CombatTestHelper.CreateFullRegistry(gameplayEffects: new Dictionary<string, GameplayEffectDefDto> { [ge.Id] = ge },
            skillActions: new Dictionary<string, SkillActionDto> { [apply.Id] = apply, [remove.Id] = remove });
        Assert.That(registry.Store.GameplayEffects.ContainsKey(ge.Id), Is.False);
    }


    [Test]
    public void refresh_apply_remove_loop_should_be_rejected()
    {
        var buff = new BuffDto
        {
            Id = "loop", DurationType = EBuffDurationType.Permanent, StackRule = EBuffStackRule.Refresh,
            Hooks = new()
            {
                OnApply = [new() { EffectId = "remove" }],
                OnRemove = [new() { EffectId = "apply" }]
            }
        };
        var apply = new EffectDto { Id = "apply", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = buff.Id } };
        var remove = new EffectDto { Id = "remove", Kind = EEffectKind.RemoveBuff, Params = new() { ["buffId"] = buff.Id } };
        var registry = CombatTestHelper.CreateFullRegistry(
            buffs: new Dictionary<string, BuffDto> { [buff.Id] = buff },
            effects: new Dictionary<string, EffectDto> { [apply.Id] = apply, [remove.Id] = remove });
        using var sim = BuildAuditBuffSim(registry);
        if (registry.Store.Buffs.ContainsKey(buff.Id))
        {
            sim.Buffs.Apply(sim, CombatTestHelper.Player(), buff.Id);
            TestContext.WriteLine($"Runtime budget rejection count: {sim.RejectedEffectExecutionCount}");
        }
        Assert.That(registry.Store.Buffs.ContainsKey(buff.Id), Is.False,
            "Removing the instance before re-applying makes Refresh create another instance each time");
    }

    [Test]
    public void removal_hook_should_preserve_exclusive_group()
    {
        var a = new BuffDto
        {
            Id = "a", ExclusiveGroup = "g", DurationType = EBuffDurationType.Permanent,
            Hooks = new() { OnRemove = [new() { EffectId = "apply_b" }] }
        };
        var b = new BuffDto { Id = "b", ExclusiveGroup = "g", DurationType = EBuffDurationType.Permanent };
        var c = new BuffDto { Id = "c", ExclusiveGroup = "g", DurationType = EBuffDurationType.Permanent };
        var effect = new EffectDto { Id = "apply_b", Kind = EEffectKind.ApplyBuff, Params = new() { ["buffId"] = b.Id } };
        using var sim = BuildAuditBuffSim(CombatTestHelper.CreateFullRegistry(
            buffs: new Dictionary<string, BuffDto> { [a.Id] = a, [b.Id] = b, [c.Id] = c },
            effects: new Dictionary<string, EffectDto> { [effect.Id] = effect }));
        Assert.That(sim.Buffs.Apply(sim, CombatTestHelper.Player(), a.Id).Success, Is.True);
        Assert.That(sim.Buffs.Apply(sim, CombatTestHelper.Player(), c.Id).Success, Is.True);
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.All.Count(x => x.Def.ExclusiveGroup == "g"), Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.All.Single().Def.Id, Is.EqualTo(b.Id), "The reentrant removal hook commits after the outer replacement");
    }


    [Test]
    public void Buff_definition_params_do_not_override_hook_effect_params_or_targets()
    {
        var hitEffect = new EffectDto
        {
            Id = "test.hook_hit",
            Kind = EEffectKind.Damage,
            Params = new()
            {
                ["damageGameplayEffectId"] = "test.hook_damage",
                ["amount"] = 5,
                ["hookTargets"] = "self",
            },
        };
        var hookBuff = new BuffDto
        {
            Id = "test.hook_buff",
            DurationType = EBuffDurationType.Permanent,
            Params = new() { ["amount"] = 99, ["hookTargets"] = "allEnemies" },
            Hooks = new BuffEffectHooksDto
            {
                OnApply = [new EffectRefDto { EffectId = hitEffect.Id }],
            },
        };
        var damageGe = new GameplayEffectDefDto
        {
            Id = "test.hook_damage",
            DurationPolicy = EDurationPolicy.Instant,
            Executions = [new ExecutionDefDto { Kind = "Damage", AttackScale = 0 }],
        };
        var registry = CombatTestHelper.CreateFullRegistry(
            effects: new Dictionary<string, EffectDto>(StringComparer.Ordinal) { [hitEffect.Id] = hitEffect },
            buffs: new Dictionary<string, BuffDto>(StringComparer.Ordinal) { [hookBuff.Id] = hookBuff },
            gameplayEffects: new Dictionary<string, GameplayEffectDefDto>(StringComparer.Ordinal) { [damageGe.Id] = damageGe });

        using var sim = NewBuffAlignSim(registry, playerMaxHp: 100f, enemyMaxHp: 100f);
        Assert.That(sim.Buffs.Apply(sim, CombatTestHelper.Player(), hookBuff.Id).Success, Is.True);

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(95f), "钩子应使用效果自身 amount=5，而不是 Buff 定义级 params 的 99");
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(100f), "定义级 hookTargets 不得覆盖钩子效果的目标");

        using var sim2 = NewBuffAlignSim(registry, playerMaxHp: 100f, enemyMaxHp: 100f);
        sim2.Buffs.Apply(sim2, CombatTestHelper.Player(), hookBuff.Id, new Dictionary<string, object> { ["amount"] = 7 });

        Assert.That(sim2.PlayerTeam.SharedHpExact, Is.EqualTo(93f), "实例覆盖参数仍应覆盖钩子效果参数");
    }

    private static CombatSimulation BuildAuditBuffSim(GameDefinitionRegistry registry, int enemyCount = 1,
        IReadOnlyList<ICombatRule>? rules = null, BattleDto? battle = null,
        IContentEffectScriptHost? scriptHost = null, string modId = "test.mod")
    {
        var characters = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            $"c{i}", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 25,
                [AttributeIds.Attack] = 10,
                [AttributeIds.InitialEnergy] = 5,
                [AttributeIds.MaxEnergy] = 5,
            }, activeSkillChain: [new() { SkillId = "active", Cooldown = 1 }])).ToArray();
        foreach (var c in characters)
        {
            c.RefillAvailableEnergy();
            c.TickSkillCounter();
        }
        return new CombatSimulation(new PlayerTeamState(characters, 100),
            new EnemyTeamState(Enumerable.Range(0, enemyCount).Select(i => new EnemyUnit($"e{i}", "slime", 100))),
            new CombatRuleEngine(rules ?? []), registry, initialPhase: ECombatPhase.Player, battle: battle,
            scriptHost: scriptHost, modId: modId);
    }

    private static AttributeModifierDefDto Add(string attribute, float amount) => new()
    {
        AttributeId = attribute,
        Operation = EAttributeModifierOp.Add,
        Magnitude = new() { Kind = EMagnitudeKind.Scalar, Scalar = amount },
    };

    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    private static SkillActionDto SkillAction(string id, ESkillActionKind kind, Dictionary<string, object>? parameters = null) =>
        new() { Id = id, Kind = kind, Params = parameters };

    private static SkillDto SkillWithAction(string id, string actionId) =>
        new() { Id = id, ActionRefs = [new SkillActionRefDto { ActionId = actionId }] };

    #region 持有者条件即时重估（HasTaunt / BuffStacksAtLeast）

    [Test]
    public void HasTaunt_condition_checks_subject_taunt_attribute_and_toggles_dormancy()
    {
        var buff = new BuffDto
        {
            Id = "test.taunt_guard",
            StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Permanent,
            Conditions = [new ConditionRefDto { Kind = BuiltinCombatConditions.HasTaunt }],
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.DamageTakenScale,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = -0.25f },
                },
            ],
        };
        var tauntBuff = new BuffDto
        {
            Id = "test.taunt_self",
            StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Turns,
            Duration = 2,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Taunt,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 4f },
                },
            ],
        };
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(buff)
            .WithBuff(tauntBuff)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var character = sim.PlayerTeam.Characters[0];

        sim.Buffs.Apply(sim, Player(0), buff.Id);
        Assert.That(character.Buffs.Find(buff.Id)!.IsDormant, Is.True, "无嘲讽时休眠");
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(0f).Within(0.001f));

        sim.Buffs.Apply(sim, Player(0), tauntBuff.Id);
        Assert.That(character.Buffs.Find(buff.Id)!.IsDormant, Is.False, "获得嘲讽后立即激活（无需等到回合开始）");
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.25f).Within(0.001f));

        sim.Buffs.Dispel(sim, Player(0), tauntBuff.Id);
        Assert.That(character.Buffs.Find(buff.Id)!.IsDormant, Is.True, "嘲讽移除后立即重新休眠");
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(0f).Within(0.001f));
    }

    [Test]
    public void BuffStacksAtLeast_condition_on_helper_buffs_reacts_to_stack_changes()
    {
        var might = new BuffDto
        {
            Id = "test.might_stacks",
            MaxStacks = 12,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
        };
        BuffDto BonusAt(int stacks, float bonus) => new()
        {
            Id = $"test.na_bonus_{stacks}",
            StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Permanent,
            Conditions =
            [
                new ConditionRefDto
                {
                    Kind = BuiltinCombatConditions.BuffStacksAtLeast,
                    Params = new Dictionary<string, object> { ["buffId"] = might.Id, ["stacks"] = stacks },
                },
            ],
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.NormalAttackDamageDealtScale,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = bonus },
                },
            ],
        };
        var bonus6 = BonusAt(6, 0.25f);
        var bonus12 = BonusAt(12, 0.25f);

        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(might)
            .WithBuff(bonus6)
            .WithBuff(bonus12)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var character = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(0), bonus6.Id);
        sim.Buffs.Apply(sim, Player(0), bonus12.Id);
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0f).Within(0.001f));

        for (var i = 0; i < 5; i++)
            sim.Buffs.Apply(sim, Player(0), might.Id);
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0f).Within(0.001f));

        sim.Buffs.Apply(sim, Player(0), might.Id); // 6 层
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(character.Buffs.Find(bonus6.Id)!.IsDormant, Is.False);
        Assert.That(character.Buffs.Find(bonus12.Id)!.IsDormant, Is.True);

        for (var i = 0; i < 6; i++)
            sim.Buffs.Apply(sim, Player(0), might.Id); // 12 层
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f),
            "两个 +25% 档位合计 +50%");

        sim.Buffs.Dispel(sim, Player(0), might.Id);
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0f).Within(0.001f),
            "层数来源移除后阈值辅助 Buff 立即休眠");
    }

    #endregion

    #region 动态层数上限与按层数缩放的属性修正

    [Test]
    public void MaxStacksOverride_raises_effective_cap_for_add_addandrefresh_and_independent()
    {
        var key = new BuffDto
        {
            Id = "test.key",
            MaxStacks = 6,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Attack,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 2f },
                },
            ],
        };
        var refreshKey = new BuffDto
        {
            Id = "test.refresh_key",
            MaxStacks = 2,
            StackRule = EBuffStackRule.AddAndRefresh,
            DurationType = EBuffDurationType.Permanent,
        };
        var independentKey = new BuffDto
        {
            Id = "test.independent_key",
            MaxStacks = 1,
            StackRule = EBuffStackRule.Independent,
            DurationType = EBuffDurationType.Permanent,
        };
        var overrideBuff = new BuffDto
        {
            Id = "test.override",
            DurationType = EBuffDurationType.Permanent,
            Params = new Dictionary<string, object>
            {
                ["maxStacksOverrideBuffId"] = "test.key",
                ["maxStacksOverride"] = 12,
            },
        };
        var refreshOverride = new BuffDto
        {
            Id = "test.refresh_override",
            DurationType = EBuffDurationType.Permanent,
            Params = new Dictionary<string, object>
            {
                ["maxStacksOverrideBuffId"] = "test.refresh_key",
                ["maxStacksOverride"] = 3,
            },
        };
        var independentOverride = new BuffDto
        {
            Id = "test.independent_override",
            DurationType = EBuffDurationType.Permanent,
            Params = new Dictionary<string, object>
            {
                ["maxStacksOverrideBuffId"] = "test.independent_key",
                ["maxStacksOverride"] = 2,
            },
        };

        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(key)
            .WithBuff(refreshKey)
            .WithBuff(independentKey)
            .WithBuff(overrideBuff)
            .WithBuff(refreshOverride)
            .WithBuff(independentOverride)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var character = sim.PlayerTeam.Characters[0];

        sim.Buffs.Apply(sim, Player(0), overrideBuff.Id);
        sim.Buffs.Apply(sim, Player(0), refreshOverride.Id);
        sim.Buffs.Apply(sim, Player(0), independentOverride.Id);

        for (var i = 0; i < 14; i++)
            sim.Buffs.Apply(sim, Player(0), key.Id);
        var keyInstance = character.Buffs.Find(key.Id)!;
        Assert.That(keyInstance.Stacks, Is.EqualTo(12), "覆盖后上限 6 → 12");
        Assert.That(keyInstance.EffectiveMaxStacks, Is.EqualTo(12));
        Assert.That(character.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f + 24f).Within(0.01f));

        for (var i = 0; i < 5; i++)
            sim.Buffs.Apply(sim, Player(0), refreshKey.Id);
        Assert.That(character.Buffs.Find(refreshKey.Id)!.Stacks, Is.EqualTo(3), "AddAndRefresh 使用覆盖上限 3");

        for (var i = 0; i < 4; i++)
            sim.Buffs.Apply(sim, Player(0), independentKey.Id);
        Assert.That(character.Buffs.All.Count(i => i.Def.Id == independentKey.Id), Is.EqualTo(2),
            "Independent 允许新建到覆盖上限 2 个实例");

        sim.Buffs.Dispel(sim, Player(0), overrideBuff.Id);
        Assert.That(keyInstance.EffectiveMaxStacks, Is.EqualTo(6), "覆盖来源移除后回落到定义上限");
    }

    [Test]
    public void MaxStacksOverride_refreshes_when_override_buff_dormancy_changes()
    {
        var key = new BuffDto
        {
            Id = "test.key",
            MaxStacks = 6,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
        };
        var overrideBuff = new BuffDto
        {
            Id = "test.override_cond",
            DurationType = EBuffDurationType.Permanent,
            Conditions = [new ConditionRefDto { Kind = BuiltinCombatConditions.HasTaunt }],
            Params = new Dictionary<string, object>
            {
                ["maxStacksOverrideBuffId"] = "test.key",
                ["maxStacksOverride"] = 12,
            },
        };
        var tauntBuff = new BuffDto
        {
            Id = "test.taunt_self",
            StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Turns,
            Duration = 2,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.Taunt,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto { Kind = EMagnitudeKind.Scalar, Scalar = 4f },
                },
            ],
        };

        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(key)
            .WithBuff(overrideBuff)
            .WithBuff(tauntBuff)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var character = sim.PlayerTeam.Characters[0];

        sim.Buffs.Apply(sim, Player(0), overrideBuff.Id);
        sim.Buffs.Apply(sim, Player(0), key.Id);
        var keyInstance = character.Buffs.Find(key.Id)!;
        Assert.That(character.Buffs.Find(overrideBuff.Id)!.IsDormant, Is.True);
        Assert.That(keyInstance.EffectiveMaxStacks, Is.EqualTo(6), "覆盖 Buff 休眠时不生效");

        sim.Buffs.Apply(sim, Player(0), tauntBuff.Id);
        Assert.That(keyInstance.EffectiveMaxStacks, Is.EqualTo(12), "覆盖 Buff 唤醒后立即刷新上限");

        sim.Buffs.Dispel(sim, Player(0), tauntBuff.Id);
        Assert.That(keyInstance.EffectiveMaxStacks, Is.EqualTo(6), "覆盖 Buff 重新休眠后上限回落");
    }

    [Test]
    public void BuffStacksScaled_modifier_adds_team_max_hp_per_stack_and_refreshes_on_stack_change()
    {
        var might = new BuffDto
        {
            Id = "test.might",
            MaxStacks = 6,
            StackRule = EBuffStackRule.Add,
            DurationType = EBuffDurationType.Permanent,
        };
        var p4 = new BuffDto
        {
            Id = "test.p4",
            StackRule = EBuffStackRule.Replace,
            DurationType = EBuffDurationType.Permanent,
            Params = new Dictionary<string, object>
            {
                ["maxStacksOverrideBuffId"] = "test.might",
                ["maxStacksOverride"] = 12,
            },
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.MaxHealth,
                    Operation = EAttributeModifierOp.Add,
                    Magnitude = new MagnitudeDefDto
                    {
                        Kind = EMagnitudeKind.BuffStacksScaled,
                        BuffId = "test.might",
                        ValuePerStack = 10f,
                    },
                },
            ],
        };

        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(2, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(might)
            .WithBuff(p4)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var chars = sim.PlayerTeam.Characters;
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(500));

        sim.Buffs.Apply(sim, Player(0), p4.Id);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f).Within(0.01f));
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(500));

        for (var i = 0; i < 3; i++)
            sim.Buffs.Apply(sim, Player(0), might.Id);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(280f).Within(0.01f),
            "3 层 × +10 = +30 自身最大生命（仅持有者 p4 生效，不按人数翻倍）");
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f).Within(0.01f));
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(530));

        for (var i = 0; i < 9; i++)
            sim.Buffs.Apply(sim, Player(0), might.Id);
        Assert.That(chars[0].Buffs.Find(might.Id)!.Stacks, Is.EqualTo(12), "p4 把极寒龙威上限从 6 抬到 12");
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(370f).Within(0.01f));
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(620));

        sim.Buffs.Dispel(sim, Player(0), might.Id);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f).Within(0.01f));
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(500), "层数来源移除后修正同步回落");
    }

    #endregion

    #region PegColorCountScaled step / cap 别名与盘面变化即时刷新

    [Test]
    public void PegColorCountScaled_accepts_step_and_cap_aliases_for_red_orb_damage_scale()
    {
        var redOrbScale = new BuffDto
        {
            Id = "test.red_orb_scale",
            DurationType = EBuffDurationType.Permanent,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.OrbDamageScale,
                    Operation = EAttributeModifierOp.Add,
                    ElementMask = (int)EElement.Red,
                    Magnitude = new MagnitudeDefDto
                    {
                        Kind = EMagnitudeKind.PegColorCountScaled,
                        PegColor = "Red",
                        Step = 5f,
                        ValuePerStep = 0.25f,
                        Cap = 0.5f,
                    },
                },
            ],
        };
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(redOrbScale)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var character = sim.PlayerTeam.Characters[0];
        var redScaleKey = AttributeIds.OrbDamageScaleFor(EElement.Red);
        var allOrbKey = AttributeIds.OrbDamageScale;

        sim.Buffs.Apply(sim, Player(0), redOrbScale.Id);
        SetRedPegs(sim, 4);
        Assert.That(character.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0f).Within(0.001f));

        SetRedPegs(sim, 5);
        Assert.That(character.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.25f).Within(0.001f));
        SetRedPegs(sim, 10);
        Assert.That(character.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.5f).Within(0.001f));
        SetRedPegs(sim, 15);
        Assert.That(character.Asc.GetCurrentValue(redScaleKey), Is.EqualTo(0.5f).Within(0.001f), "cap 0.50 封顶");
        Assert.That(character.Asc.GetCurrentValue(allOrbKey), Is.EqualTo(0f).Within(0.001f),
            "elementMask 1 只写入 OrbDamageScale:Red，不污染全球键");
    }

    [Test]
    public void ModifyMarbleBoard_refreshes_peg_color_scaled_modifiers_immediately()
    {
        var redOrbScale = new BuffDto
        {
            Id = "test.red_orb_scale_live",
            DurationType = EBuffDurationType.Permanent,
            Modifiers =
            [
                new AttributeModifierDefDto
                {
                    AttributeId = AttributeIds.OrbDamageScale,
                    Operation = EAttributeModifierOp.Add,
                    ElementMask = (int)EElement.Red,
                    Magnitude = new MagnitudeDefDto
                    {
                        Kind = EMagnitudeKind.PegColorCountScaled,
                        PegColor = "Red",
                        PerGroup = 5,
                        ValuePerStep = 0.25f,
                        MaxValue = 0.5f,
                    },
                },
            ],
        };
        var recolorAction = SkillAction("test.recolor_red", ESkillActionKind.ModifyMarbleBoard, new Dictionary<string, object>
        {
            ["op"] = "recolorpegs",
            ["count"] = 5,
            ["color"] = "Red",
        });
        var recolorSkill = SkillWithAction("test.recolor", "test.recolor_red");
        using var sim = CombatSimulationTestBuilder.Create()
            .WithCharacters(1, maxHp: 250, attack: 20)
            .WithEnemies(1, maxHp: 1000)
            .WithBuff(redOrbScale)
            .WithSkillAction(recolorAction)
            .WithInitialPhase(ECombatPhase.Player)
            .Build();
        var character = sim.PlayerTeam.Characters[0];
        sim.Marble.ResetBoard(
            Enumerable.Range(0, 5)
                .Select(i => new MarblePegDefinition($"y-{i}", new MarbleVec(80f + i * 60f, 200f), 12f, 1, color: MarbleColor.Yellow))
                .ToArray());
        sim.Buffs.Apply(sim, Player(0), redOrbScale.Id);
        var redKey = AttributeIds.OrbDamageScaleFor(EElement.Red);
        Assert.That(character.Asc.GetCurrentValue(redKey), Is.EqualTo(0f).Within(0.001f));

        SkillPayloadExecutor.Execute(sim, recolorSkill, Player(0), [Player(0)]);
        Assert.That(character.Asc.GetCurrentValue(redKey), Is.EqualTo(0.25f).Within(0.001f),
            "盘面染色后无需等到下回合，PegColorCountScaled 立即按 5 枚红钉计 1 档");
    }

    private static void SetRedPegs(CombatSimulation sim, int count)
    {
        var pegs = Enumerable.Range(0, count)
            .Select(i => new MarblePegDefinition(
                $"red-{i}", new MarbleVec(60f + (i % 5) * 60f, 120f + (i / 5) * 60f), 12f, 1, color: MarbleColor.Red))
            .ToArray();
        sim.Marble.ResetBoard(pegs);
        sim.Buffs.FireTurnStart(sim);
    }

    #endregion
}
