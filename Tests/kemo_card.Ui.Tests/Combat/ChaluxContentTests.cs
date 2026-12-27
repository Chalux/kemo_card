using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class ChaluxContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Character_is_enabled_with_reworked_loadout_and_card_metadata_preserved()
    {
        var defs = BaseGameContent.Load();
        var chalux = defs.Characters["chalux"];

        Assert.That(chalux.Disabled, Is.False, "克鲁克斯重做完成后应解除屏蔽");
        Assert.That(chalux.ActiveSkillChain, Has.Count.EqualTo(1));
        Assert.That(chalux.ActiveSkillChain[0].SkillId, Is.EqualTo("chalux_glacial_overflow"));
        Assert.That(chalux.ActiveSkillChain[0].Cooldown, Is.EqualTo(8));
        Assert.That(chalux.CSkillId, Is.EqualTo("chalux_c_skill"));
        Assert.That(chalux.Passives.Select(p => p.BuffId), Is.EqualTo(new[]
        {
            "chalux_passive_p1",
            "chalux_passive_p3",
            "chalux_passive_p2",
            "chalux_passive_p4",
        }));
        Assert.That(chalux.Passives.Select(p => p.RequiredStars), Is.EqualTo(new[] { 1, 1, 2, 2 }));
        Assert.That(chalux.Cards, Is.EqualTo(new[]
        {
            "chalux_orca_ice_rush",
            "chalux_resplendent_path",
            "chalux_brilliant_sword",
            "chalux_absolute_resolve",
        }));

        var orca = defs.Cards["chalux_orca_ice_rush"];
        Assert.That(orca.Cost, Is.EqualTo(2));
        Assert.That(orca.CardType, Is.EqualTo(ECardType.Physics));
        Assert.That(orca.TargetSide, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(orca.TargetScope, Is.EqualTo(ETargetScope.Single));

        var path = defs.Cards["chalux_resplendent_path"];
        Assert.That(path.Cost, Is.EqualTo(3));
        Assert.That(path.CardType, Is.EqualTo(ECardType.Physics));
        Assert.That(path.TargetSide, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(path.TargetScope, Is.EqualTo(ETargetScope.All));

        var sword = defs.Cards["chalux_brilliant_sword"];
        Assert.That(sword.Cost, Is.EqualTo(2));
        Assert.That(sword.CardType, Is.EqualTo(ECardType.Support));
        Assert.That(sword.TargetSide, Is.EqualTo(ETargetSide.Self));
        Assert.That(sword.TargetScope, Is.EqualTo(ETargetScope.Self));

        var resolve = defs.Cards["chalux_absolute_resolve"];
        Assert.That(resolve.Cost, Is.EqualTo(2));
        Assert.That(resolve.CardType, Is.EqualTo(ECardType.Support));
        Assert.That(resolve.TargetSide, Is.EqualTo(ETargetSide.Self));
        Assert.That(resolve.TargetScope, Is.EqualTo(ETargetScope.Self));
    }

    [Test]
    public void Dragon_might_is_combat_duration_attack_buff_capped_at_six_without_p4()
    {
        var defs = BaseGameContent.Load();
        var might = defs.Buffs["chalux_dragon_might"];
        Assert.That(might.MaxStacks, Is.EqualTo(6));
        Assert.That(might.StackRule, Is.EqualTo(EBuffStackRule.Add));
        Assert.That(might.DurationType, Is.EqualTo(EBuffDurationType.Combat));
        Assert.That(might.Modifiers, Has.Count.EqualTo(1));
        Assert.That(might.Modifiers[0].AttributeId, Is.EqualTo(AttributeIds.Attack));
        Assert.That(might.Modifiers[0].Magnitude.Kind, Is.EqualTo(EMagnitudeKind.Scalar));
        Assert.That(might.Modifiers[0].Magnitude.Scalar, Is.EqualTo(2f).Within(0.001f));

        using var sim = Build();
        var chalux = sim.PlayerTeam.Characters[0];
        for (var i = 0; i < 8; i++)
            sim.Buffs.Apply(sim, Player(0), "chalux_dragon_might");

        var instance = chalux.Buffs.Find("chalux_dragon_might");
        Assert.That(instance, Is.Not.Null);
        Assert.That(instance!.Stacks, Is.EqualTo(6), "无 p4 时叠层上限为 6");
        Assert.That(instance.EffectiveMaxStacks, Is.EqualTo(6));
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f + 6 * 2f).Within(0.01f),
            "每层 +2 攻击");

        sim.Buffs.FireTurnEnd(sim);
        sim.Buffs.FireWaveStart(sim);
        Assert.That(chalux.Buffs.Find("chalux_dragon_might"), Is.Not.Null,
            "Combat 时长跨回合 / 跨波次保留");
        Assert.That(chalux.Buffs.Find("chalux_dragon_might")!.Stacks, Is.EqualTo(6));
    }

    [Test]
    public void Active_skill_grants_two_might_stacks_normal_attack_50_percent_and_two_team_blue_balls()
    {
        using var sim = Build();
        var chalux = sim.PlayerTeam.Characters[0];
        chalux.GainSkillCounter(8);

        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(2));
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f + 2f * 2f).Within(0.01f));
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(chalux.Buffs.Find("chalux_sword_buff")?.RemainingTurns, Is.EqualTo(2));
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.ExtraBlueBalls) == 2f), Is.True,
            "己方全体 1 回合获得额外 2 颗蓝弹珠");

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.ExtraBlueBalls) == 0f), Is.True,
            "额外蓝弹珠仅持续 1 回合");
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f),
            "普攻 +50% 持续 2 回合");

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0f).Within(0.001f),
            "普攻 +50% 在 2 回合后到期");
        Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(2),
            "极寒龙威为 Combat 时长，不随回合结束消失");
    }

    [Test]
    public void C_skill_deals_only_damage_scaled_by_ten_percent_plus_one_percent_per_stack()
    {
        var defs = BaseGameContent.Load();
        var cSkill = defs.Skills["chalux_c_skill"];
        Assert.That(cSkill.ActionRefs.Select(a => a.ActionId), Is.EqualTo(new[] { "chalux_c_dmg" }),
            "C 技只保留伤害动作，不再获得极寒龙威");
        Assert.That(defs.SkillActions["chalux_c_dmg"].Kind, Is.EqualTo(ESkillActionKind.ApplyGameplayEffect));

        // 0 层：10% * C-Count 10 * 攻击 20 = 20
        using (var sim = Build())
        {
            var chalux = sim.PlayerTeam.Characters[0];
            sim.Marble.AddCCount(0, 10);
            sim.NormalAttacks.SettleMarblePhase(sim);
            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 20f).Within(0.05f));
            Assert.That(chalux.Buffs.All, Is.Empty, "C 技不获得任何 Buff");
        }

        // 3 层：攻击 20 + 3*2 = 26；(10% + 1%*3) * C-Count 10 = 1.30 -> 33.8
        using (var sim = Build())
        {
            var chalux = sim.PlayerTeam.Characters[0];
            for (var i = 0; i < 3; i++)
                sim.Buffs.Apply(sim, Player(0), "chalux_dragon_might");

            sim.Marble.AddCCount(0, 10);
            sim.NormalAttacks.SettleMarblePhase(sim);

            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 33.8f).Within(0.05f));
            Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(3),
                "C 技结算后极寒龙威层数不变（没有额外获得层数）");
            Assert.That(chalux.Buffs.All.Count, Is.EqualTo(1), "C 技未施加任何其它 Buff");
        }
    }

    [Test]
    public void Exclusive_cards_apply_reworked_effects()
    {
        // 逆戟冰冲：2 费，对敌方单体造成 12 + 150% 攻击蓝伤，自身 +1 层极寒龙威
        using (var sim = Build(cards: ["chalux_orca_ice_rush"]))
        {
            var chalux = sim.PlayerTeam.Characters[0];
            var energyBefore = chalux.AvailableEnergy;
            Play(sim, 0, [Enemy(0)]);

            Assert.That(chalux.AvailableEnergy, Is.EqualTo(energyBefore - 2));
            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - (12f + 1.5f * 20f)).Within(0.05f));
            Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(1));
            Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(22f).Within(0.01f));
        }

        // 璨华长路：3 费，对敌方全体造成 8 + 100% 攻击蓝伤，己方全体 1 回合额外 1 颗蓝弹珠
        using (var sim = Build(cards: ["chalux_resplendent_path"], enemyCount: 2))
        {
            var chalux = sim.PlayerTeam.Characters[0];
            var energyBefore = chalux.AvailableEnergy;
            Play(sim, 0, [Enemy(0), Enemy(1)]);

            Assert.That(chalux.AvailableEnergy, Is.EqualTo(energyBefore - 3));
            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - (8f + 1.0f * 20f)).Within(0.05f));
            Assert.That(sim.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000f - (8f + 1.0f * 20f)).Within(0.05f));
            Assert.That(sim.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.ExtraBlueBalls) == 1f), Is.True);
            Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.01f),
                "璨华长路不再提供攻击加成");

            sim.Buffs.FireTurnEnd(sim);
            Assert.That(sim.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.ExtraBlueBalls) == 0f), Is.True);
        }

        // 才煌的绝剑：2 费，自身 +1 层极寒龙威，2 回合普攻伤害 +50%
        using (var sim = Build(cards: ["chalux_brilliant_sword"]))
        {
            var chalux = sim.PlayerTeam.Characters[0];
            var energyBefore = chalux.AvailableEnergy;
            Play(sim, 0, []);

            Assert.That(chalux.AvailableEnergy, Is.EqualTo(energyBefore - 2));
            Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(1));
            Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(chalux.Buffs.Find("chalux_sword_buff")?.RemainingTurns, Is.EqualTo(2));

            sim.Buffs.FireTurnEnd(sim);
            Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
            sim.Buffs.FireTurnEnd(sim);
            Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0f).Within(0.001f));
        }

        // 绝念：2 费，自身 2 回合 150% 追打
        using (var sim = Build(cards: ["chalux_absolute_resolve"]))
        {
            var chalux = sim.PlayerTeam.Characters[0];
            var energyBefore = chalux.AvailableEnergy;
            Play(sim, 0, []);

            Assert.That(chalux.AvailableEnergy, Is.EqualTo(energyBefore - 2));
            var followUp = chalux.Buffs.Find("chalux_resolve_fu");
            Assert.That(followUp, Is.Not.Null);
            Assert.That(followUp!.RemainingTurns, Is.EqualTo(2));
            Assert.That(followUp.Def.EffectiveTags, Does.Contain(BuiltinBuffTags.TraitFollowUp));
            Assert.That(FollowUpAttack.ResolvePercent(chalux), Is.EqualTo(150f).Within(0.01f));

            sim.Buffs.FireTurnEnd(sim);
            sim.Buffs.FireTurnEnd(sim);
            Assert.That(FollowUpAttack.ResolvePercent(chalux), Is.EqualTo(0f).Within(0.01f));
        }
    }

    [Test]
    public void Passive_p1_grants_might_on_turn_end_and_normal_attack_bonus_at_six_and_twelve_stacks()
    {
        using var sim = Build();
        var chalux = sim.PlayerTeam.Characters[0];

        sim.Buffs.Apply(sim, Player(0), "chalux_passive_p1");
        sim.Buffs.Apply(sim, Player(0), "chalux_passive_p4");

        var tier6 = chalux.Buffs.Find("chalux_p1_tier6");
        var tier12 = chalux.Buffs.Find("chalux_p1_tier12");
        Assert.That(tier6, Is.Not.Null);
        Assert.That(tier12, Is.Not.Null);
        Assert.That(tier6!.IsDormant, Is.True);
        Assert.That(tier12!.IsDormant, Is.True);
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0f).Within(0.001f));

        // 每回合结束 +1 层
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(1));

        // 6 层 -> 普攻伤害 +25%
        for (var i = 0; i < 5; i++)
            sim.Buffs.Apply(sim, Player(0), "chalux_dragon_might");
        Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(6));
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(chalux.Buffs.Find("chalux_p1_tier6")!.IsDormant, Is.False);
        Assert.That(chalux.Buffs.Find("chalux_p1_tier12")!.IsDormant, Is.True);

        // 11 层仍为 +25%
        for (var i = 0; i < 5; i++)
            sim.Buffs.Apply(sim, Player(0), "chalux_dragon_might");
        Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(11));
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));

        // 12 层（需 p4 抬高上限）-> 两档累加 +50%
        sim.Buffs.Apply(sim, Player(0), "chalux_dragon_might");
        Assert.That(chalux.Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(12));
        Assert.That(chalux.Buffs.Find("chalux_p1_tier12")!.IsDormant, Is.False);
        Assert.That(chalux.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
    }

    [Test]
    public void Passive_p3_grants_skill_progress_at_wave_start_and_every_eight_turns_in_wave()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(0), "chalux_passive_p3");

        // 0: chalux (Blue, Animal|Dragon) -> 自身 +2
        // 1: ally1 (Blue, Dragon)        -> Blue +1, Dragon +1 = +2
        // 2: ally2 (Red, Animal)         -> Animal +1 = +1
        // 3: ally3 (Green, Human)        -> +0
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 1, 0 }));

        for (var t = 1; t < 8; t++)
        {
            sim.IncrementTurnsIntoWave();
            sim.Buffs.FireTurnStart(sim, expireBoundary: false);
            Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 1, 0 }),
                $"第 {sim.TurnsIntoWave} 回合不触发（每 8 回合触发一次）");
        }

        sim.IncrementTurnsIntoWave(); // TurnsIntoWave == 8
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 4, 4, 2, 0 }));
    }

    [Test]
    public void Passive_p2_gives_self_only_50_percent_defense_ignore_and_team_extra_blue_ball()
    {
        using var sim = Build();
        var chars = sim.PlayerTeam.Characters;
        sim.Buffs.Apply(sim, Player(0), "chalux_passive_p2");

        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseRatio), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseRatio), Is.EqualTo(0f).Within(0.001f),
            "无视防御仅作用于克鲁克斯自身");
        Assert.That(chars[2].Asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseRatio), Is.EqualTo(0f).Within(0.001f));
        Assert.That(chars[3].Asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseRatio), Is.EqualTo(0f).Within(0.001f));

        Assert.That(chars.All(c => c.Asc.GetCurrentValue(AttributeIds.ExtraBlueBalls) == 1f), Is.True,
            "己方全体每回合获得额外 1 颗蓝元素弹珠");

        for (var turn = 1; turn <= 4; turn++)
        {
            sim.Marble.BeginTurn(turn, chars.Count);
            var baseBalls = sim.Marble.Queue.Count;
            sim.BeginMarblePhase();
            Assert.That(sim.Marble.Queue.Count, Is.EqualTo(baseBalls + 1),
                $"轮值槽位 {(turn - 1) % chars.Count} 时只多出 1 颗蓝弹珠");
            Assert.That(sim.Marble.Queue.Items.Count(b => b.Color == MarbleColor.Blue), Is.EqualTo(1));
        }
    }

    [Test]
    public void Passive_p4_applies_to_self_only_raises_might_cap_to_twelve_and_adds_team_max_hp_per_stack()
    {
        var defs = BaseGameContent.Load();
        Assert.That(defs.Buffs["chalux_passive_p4"].ApplyScope, Is.EqualTo(EBuffApplyScope.Self),
            "p4 必须为 Self 作用域，否则队伍生命上限会按人数翻倍");

        using var sim = Build();
        var chars = sim.PlayerTeam.Characters;
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(1000));

        sim.Buffs.Apply(sim, Player(0), "chalux_passive_p4");
        Assert.That(chars[1].Buffs.Find("chalux_passive_p4"), Is.Null);
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f).Within(0.01f));
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(1000));

        for (var i = 0; i < 3; i++)
            sim.Buffs.Apply(sim, Player(0), "chalux_dragon_might");
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f + 3f * 10f).Within(0.01f),
            "每层极寒龙威 +10 自身最大生命");
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f).Within(0.01f));
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(1000 + 30));

        for (var i = 0; i < 9; i++)
            sim.Buffs.Apply(sim, Player(0), "chalux_dragon_might");
        var instance = chars[0].Buffs.Find("chalux_dragon_might")!;
        Assert.That(instance.Stacks, Is.EqualTo(12), "p4 将极寒龙威上限从 6 抬高到 12");
        Assert.That(instance.EffectiveMaxStacks, Is.EqualTo(12));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.MaxHealth), Is.EqualTo(250f + 12f * 10f).Within(0.01f));
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(1000 + 120));
    }

    private static CombatSimulation Build(string[]? cards = null, int enemyCount = 1)
    {
        var defs = BaseGameContent.Load();
        var chaluxDef = defs.Characters["chalux"];
        var identities = new[]
        {
            (EElement.Blue, ERace.Animal | ERace.Dragon),
            (EElement.Blue, ERace.Dragon),
            (EElement.Red, ERace.Animal),
            (EElement.Green, ERace.Human),
        };
        var chars = identities.Select((id, i) => CharacterBattleInstance.CreateForTests(
            i == 0 ? "chalux" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 && cards is not null
                ? cards.Reverse().Select((cardId, idx) => new CardRuntimeEntry(cardId, $"c{idx}"))
                : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? chaluxDef.ActiveSkillChain : null,
            element: id.Item1,
            race: id.Item2,
            cSkillId: i == 0 ? "chalux_c_skill" : null)).ToArray();

        var enemies = Enumerable.Range(0, enemyCount)
            .Select(i => new EnemyUnit($"e{i}", "slime", 2000))
            .ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261223);
        chars[0].RefillAvailableEnergy();
        if (cards is { Length: > 0 })
            chars[0].DrawCards(cards.Length);
        return sim;
    }

    private static void Play(CombatSimulation sim, int slot, IReadOnlyList<CombatTargetRef> targets)
    {
        var result = sim.TryApply(new PlayCardCommand(0, slot, targets));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(c => c.SkillCounter).ToArray();
}
