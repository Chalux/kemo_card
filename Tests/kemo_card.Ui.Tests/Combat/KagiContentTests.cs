using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class KagiContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Exact_character_id_and_four_cards_validate_and_have_standard_budget()
    {
        var registry = BaseGameContent.BuildRegistry(out _);
        var def = BaseGameContent.Load().Characters["Kagi"];
        Assert.That(def.Role, Is.EqualTo(ERole.Attack));
        Assert.That(def.Race, Is.EqualTo(ERace.Animal | ERace.Demon));
        Assert.That(def.Element, Is.EqualTo(EElement.Red));
        Assert.That(def.CSkillId, Is.EqualTo("kagi_c_skill"));
        Assert.That(def.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Red));
            Assert.That(card.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }
    }

    [Test]
    public void Active_applies_mark_triggers_destruction_and_fires_laser()
    {
        using var sim = Build();
        var caster = sim.PlayerTeam.Characters[0];
        caster.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [Enemy(1)])).Success, Is.True);
        Assert.That(caster.SkillCounter, Is.Zero);
        var target = sim.EnemyTeam.Enemies[1];
        Assert.That(target.Buffs.HasTag(BuiltinBuffTags.Marked), Is.True);
        Assert.That(target.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageTakenScale), Is.EqualTo(0.5f));
        Assert.That(target.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(-10f));
        Assert.That(sim.Marble.Count, Is.GreaterThanOrEqualTo(20));
    }

    [Test]
    public void Stance_switches_and_kill_marked_enemy_grants_skill_progress()
    {
        using var sim = Build();
        foreach (var p in BaseGameContent.Load().Characters["Kagi"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        // 无标记：防御姿态 (-15% 受伤)
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.15f));

        // 施加标记：切换攻击姿态 (+6 攻, +25% 普攻) + P4 毁灭12
        sim.Buffs.Apply(sim, Enemy(), "kagi_target_mark");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(26f));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.25f));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseVsMarked), Is.EqualTo(0.5f));
        Assert.That(sim.Marble.Count, Is.EqualTo(12d));

        // 击杀最后一个带标记敌人：技能进度 +4，切回防御姿态
        sim.EffectExecutor.ApplyFixedDamage(sim, Player(), [Enemy()], 10000);
        Assert.That(sim.PlayerTeam.Characters[0].SkillCounter, Is.EqualTo(4));
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.15f));
    }

    private static CombatSimulation Build()
    {
        var defs = BaseGameContent.Load();
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "Kagi" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10, [AttributeIds.Attack] = 20,
            },
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? defs.Characters["Kagi"].ActiveSkillChain : null,
            element: EElement.Red,
            race: i == 0 ? ERace.Animal | ERace.Demon : ERace.Human,
            cSkillId: i == 0 ? "kagi_c_skill" : null)).ToArray();
        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000), new EnemyUnit("e1", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261009);
        return sim;
    }
}
