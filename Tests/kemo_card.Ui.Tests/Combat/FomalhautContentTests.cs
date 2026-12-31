using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class FomalhautContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void C_skill_deals_blue_c_damage_and_grants_orbs_per_15_ccount()
    {
        using var sim = NewSimulation();
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(32);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        // 0.1 * 20 * 32 = 64 - 5 enemy Def = 59
        Assert.That(Hp(sim, 0), Is.EqualTo(1000f - 59f).Within(0.01f));
        Assert.That(sim.Orbs.Queue.Orbs.Select(o => o.OrbTypeId), Is.EqualTo(new[] { "blue", "blue" }), "32/15 = 2 capped at 2");
    }

    [Test]
    public void Active_buffs_attack_and_orb_damage_gains_orbs_and_recolors_colorless_balls()
    {
        using var sim = NewSimulation();
        sim.Marble.EnqueueBall(new MarbleBallSpec(1, 10f, MarbleColor.None));
        sim.Marble.EnqueueBall(new MarbleBallSpec(1, 10f, MarbleColor.Red));

        Cast(sim);

        var caster = sim.PlayerTeam.Characters[0];
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f), "+8 Attack");
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.5f).Within(0.001f), "+50% Orb damage");
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(3));
        Assert.That(sim.Marble.Queue[^2].Color, Is.EqualTo(MarbleColor.Blue));
        Assert.That(sim.Marble.Queue[^1].Color, Is.EqualTo(MarbleColor.Red), "Active recolors only colorless balls");

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f));
    }

    [Test]
    public void Four_exclusive_cards_work_end_to_end()
    {
        using var sim = NewSimulation(
        [
            "fomalhaut_southern_fish_light", // 秋星: 1费纯产1蓝球
            "fomalhaut_dust_ring",           // 尘环折射: 2枚撞钉转蓝 + 无色弹珠转蓝
            "fomalhaut_lone_star_echo",      // 孤星的回响: 2回合+25%球伤 + 1回合每20Count转1蓝球(上限3)
            "fomalhaut_stellar_tide",        // 蓝星潮: 全体8+100%蓝卡伤 + 1蓝球
        ]);
        sim.Marble.EnqueueBall(new MarbleBallSpec(1, 10f, MarbleColor.None));
        sim.Marble.EnqueueBall(new MarbleBallSpec(1, 10f, MarbleColor.Red));
        var blueBefore = sim.Marble.CountPegsByColor(MarbleColor.Blue);

        Mark(sim, 0);
        Mark(sim, 1);
        Mark(sim, 2);
        Mark(sim, 3);
        Execute(sim);

        // 蓝星潮: 8 + 20 = 28 - 5 Def = 23；秋星无伤害
        Assert.That(Hp(sim, 0), Is.EqualTo(1000f - 23f).Within(0.01f));
        Assert.That(Hp(sim, 1), Is.EqualTo(1000f - 23f).Within(0.01f));
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2), "秋星 (+1) + 蓝星潮 (+1)");
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Blue), Is.GreaterThanOrEqualTo(blueBefore + 2));
        Assert.That(sim.Marble.Queue[^2].Color, Is.EqualTo(MarbleColor.Blue), "尘环折射仅染无色弹珠");
        Assert.That(sim.Marble.Queue[^1].Color, Is.EqualTo(MarbleColor.Red));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.25f).Within(0.001f));

        // 每 20 点 Count 转 1 颗蓝球，上限 3 颗（85/20 = 4 → 3）
        sim.Marble.AddDestructionCount(85);
        sim.Buffs.FireBeforeMarbleAttackSettle(sim, 0);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(5));
    }

    [Test]
    public void Passives_wire_blue_orb_bonus_followup_peg_count_surge_and_p3_progress()
    {
        using var sim = NewSimulation();
        ApplyPassive(sim, 1);
        ApplyPassive(sim, 2);
        ApplyPassive(sim, 3);
        ApplyPassive(sim, 4);

        var caster = sim.PlayerTeam.Characters[0];
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScaleFor(EElement.Blue)), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScaleFor(EElement.Red)), Is.Zero);

        // P3 WaveStart: self +2, Blue/Astronomy/Unknown allies +1 each
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 1, 2, 0 }));

        // P4 TurnStart: 盘面每4颗蓝元素撞钉，自身1回合[充能球伤害+50%]（最多2层）
        // 先将盘面蓝钉清空为 0 → 0 层
        while (sim.Marble.CountPegsByColor(MarbleColor.Blue) > 0)
            sim.Marble.RecolorRandomPegs(1, MarbleColor.Red);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0f).Within(0.001f));

        // 染出 5 颗蓝钉 → 1 层 (+50%)
        sim.Marble.RecolorRandomPegs(5, MarbleColor.Blue);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(0.5f).Within(0.001f));

        // 染出 9 颗蓝钉 → 上限 2 层 (+100%)
        sim.Marble.RecolorRandomPegs(5, MarbleColor.Blue);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.OrbDamageScale), Is.EqualTo(1.0f).Within(0.001f));

        // Trigger 4 Blue orbs -> 4 stacks * 25% = 100% FollowUp + P1 +6 Attack
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, 0, 4);
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(26f));
        Assert.That(FollowUpAttack.ResolvePercent(caster), Is.EqualTo(100));

        // Trigger 4 more Blue orbs -> capped at 6 stacks * 25% = 150% FollowUp
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, 0, 4);
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);
        Assert.That(FollowUpAttack.ResolvePercent(caster), Is.EqualTo(150));

        EnableNormalAttacks(sim);
        sim.IncrementTurnNumber();
        var result = LegacyNormalAttackTestHelper.Execute(sim.NormalAttacks, sim)!;
        Assert.That(result.Strikes.Count(s => !s.IsOwnerStrike && s.Percent == 150), Is.EqualTo(1));
    }

    [Test]
    public void Passive_p2_counts_blue_orbs_per_batch_and_includes_ally_produced_orbs()
    {
        using var sim = NewSimulation();
        ApplyPassive(sim, 2);
        var caster = sim.PlayerTeam.Characters[0];

        // 混合批次：2 颗蓝球（队友产）+ 2 颗红球 -> 仅蓝球计入，叠加 2 层 (50% 追打)
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Blue, 1, 2);
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Red, 1, 2);
        Assert.That(sim.Orbs.TriggerManual(sim).Triggered, Is.True);
        Assert.That(caster.Buffs.Find("fh_p2_followup")?.Stacks, Is.EqualTo(2));
        Assert.That(FollowUpAttack.ResolvePercent(caster), Is.EqualTo(50));
    }

    private static CombatSimulation NewSimulation(string[]? cards = null)
    {
        var definition = BaseGameContent.Load().Characters["fomalhaut"];
        var identities = new[]
        {
            (EElement.Blue, ERace.Astronomy | ERace.Unknown),
            (EElement.Blue, ERace.Human),
            (EElement.Red, ERace.Astronomy | ERace.Unknown),
            (EElement.Green, ERace.Animal),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "fomalhaut" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.NormalAttackDamageDealtScale] = -2,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: index == 0 ? cards?.Reverse().Select((id, number) => new CardRuntimeEntry(id, $"card-{number}")) : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? definition.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? definition.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        var enemies = Enumerable.Range(0, 2).Select(index => new EnemyUnit($"e{index}", "slime", new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 1000,
            [AttributeIds.Defense] = 5,
        })).ToArray();
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void ApplyPassive(CombatSimulation sim, int number) =>
        sim.Buffs.Apply(sim, Player(), $"fomalhaut_passive_p{number}");

    private static void EnableNormalAttacks(CombatSimulation sim)
    {
        foreach (var character in sim.PlayerTeam.Characters)
            character.Asc.SetBaseValue(AttributeIds.NormalAttackDamageDealtScale, 0);
    }

    private static void Cast(CombatSimulation sim)
    {
        sim.PlayerTeam.Characters[0].GainSkillCounter(7);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Mark(CombatSimulation sim, int slot, params CombatTargetRef[] targets)
    {
        var result = sim.TryApply(new PlayCardCommand(0, slot, targets));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Execute(CombatSimulation sim)
    {
        sim.TransitionTo(ECombatPhase.CardExecution);
        sim.AdvancePhase();
    }

    private static float Hp(CombatSimulation sim, int index) => sim.EnemyTeam.Enemies[index].Asc.GetCurrentValue(AttributeIds.Health);
    private static int[] Counters(CombatSimulation sim) => sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();
}