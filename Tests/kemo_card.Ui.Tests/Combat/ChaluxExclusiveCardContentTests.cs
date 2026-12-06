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
public sealed class ChaluxExclusiveCardContentTests
{
    [TestCase("chalux_orca_ice_rush", 2, "Physics", 20, 2)]
    [TestCase("chalux_brilliant_sword", 2, "Support", 30, 1)]
    [TestCase("chalux_absolute_resolve", 2, "Support", 20, 2)]
    [TestCase("chalux_resplendent_path", 3, "Physics", 40, 0)]
    public void Exclusive_cards_match_the_design(string cardId, int cost, string cardType, int maxHealth, int attack)
    {
        var card = BaseGameContent.Load().Cards[cardId];
        Assert.That(card.Element, Is.EqualTo((int)EElement.Blue));
        Assert.That(card.CostType, Is.EqualTo(ECostType.Energy));
        Assert.That(card.Cost, Is.EqualTo(cost));
        Assert.That(card.CardType.ToString(), Is.EqualTo(cardType));
        Assert.That(card.Role, Is.EqualTo(ERole.Attack));
        Assert.That(card.IsExclusive, Is.True);
        Assert.That(card.Stats?.Attributes.GetValueOrDefault("MaxHealth"), Is.EqualTo(maxHealth));
        Assert.That(card.Stats?.Attributes.GetValueOrDefault("Attack"), Is.EqualTo(attack));
    }

    [Test]
    public void Dragon_might_c_skill_and_team_hp_attack_scaling_work()
    {
        var defs = BaseGameContent.Load();
        var chaluxDef = defs.Characters["chalux"];
        Assert.That(chaluxDef.Race, Is.EqualTo(ERace.Animal | ERace.Dragon));
        Assert.That(chaluxDef.CSkillId, Is.EqualTo("chalux_c_skill"));

        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "chalux" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? chaluxDef.ActiveSkillChain : null,
            element: EElement.Blue,
            race: ERace.Animal | ERace.Dragon,
            cSkillId: i == 0 ? "chalux_c_skill" : null)).ToArray();

        using var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20260922);
        sim.BeginNextTurn(incrementTurnsIntoWave: true);

        foreach (var p in chaluxDef.Passives)
            sim.Buffs.Apply(sim, new CombatTargetRef(ECombatSide.Player, 0), p.BuffId);

        // P2 (3% Team MaxHP -> +30 攻击折算) + P4 (全体蓝/动物/龙 +4攻/+25生命)
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.NormalAttackTeamMaxHpScale), Is.EqualTo(0.03f));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(24f));

        // 主动技：+3层极寒龙威 (+6攻 +30生命)、全敌防御归零、蓝球膨胀
        chars[0].GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(chars[0].Buffs.Find("chalux_dragon_might")?.Stacks, Is.EqualTo(3));
        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.HasTag("debuff.defense_zero"), Is.True);
        Assert.That(sim.Marble.ExpandPegOnBlueHit, Is.True);
    }
}
