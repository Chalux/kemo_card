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
public sealed class AnubisContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Skill_cannons_active_skill_and_passives_work()
    {
        var defs = BaseGameContent.Load();
        var anubisDef = defs.Characters["anubis"];
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "anubis" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? anubisDef.ActiveSkillChain : null,
            element: EElement.Red,
            race: i == 0 ? ERace.God | ERace.Animal : ERace.Human,
            cSkillId: i == 0 ? "anubis_c_skill" : null)).ToArray();

        using var sim = CombatSimulationTestBuilder.Create()
            .WithBaseGameContent()
            .WithCharacters(chars)
            .WithSharedMaxHp(1000)
            .WithEnemies(2, maxHp: 2000)
            .WithInitialPhase(ECombatPhase.Player)
            .WithSeed(20261010)
            .Build();
        sim.BeginNextTurn(incrementTurnsIntoWave: true);

        foreach (var p in anubisDef.Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        // P4 阶层炮（onWaveStart）+ 常驻技能伤 +30%
        sim.Buffs.FireWaveStart(sim);
        var hpAfterWaveCannon = sim.EnemyTeam.Enemies[0].CurrentHp;
        // 50 + 200% * 20 = 90; * (1 + 0.30) = 117
        Assert.That(hpAfterWaveCannon, Is.EqualTo(2000 - 117));

        // 释放主动技《祭冥墓者》：全体 120 + 400%*30(=240) * 1.3 + P2单回合技能炮
        chars[0].GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHp, Is.LessThan(hpAfterWaveCannon - 200));
        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(30f));
    }
}
