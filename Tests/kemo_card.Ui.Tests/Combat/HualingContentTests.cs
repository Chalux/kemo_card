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
public sealed class HualingContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Content_validates_identity_and_four_standard_budget_cards()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("hualing", StringComparison.Ordinal)).Select(e => e.ToString()).ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["hualing"];
        Assert.That(def.Element, Is.EqualTo(EElement.Blue));
        Assert.That(def.Role, Is.EqualTo(ERole.Attack));
        Assert.That(def.Race, Is.EqualTo(ERace.Machine | ERace.Human));
        Assert.That(def.CSkillId, Is.EqualTo("hualing_c_skill"));
        Assert.That(def.ActiveSkillChain.Single().Cooldown, Is.EqualTo(6));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Blue));
            Assert.That(card.Role, Is.EqualTo(ERole.Attack));
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }
    }

    [Test]
    public void Entry_suppression_debuff_scaling_virtual_world_and_c_skill_work()
    {
        using var sim = Build(cards: ["hualing_silent_prelude", "hualing_prism_dance", "hualing_final_freeze"]);
        var def = BaseGameContent.Load().Characters["hualing"];
        foreach (var p in def.Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);
        sim.Buffs.FireEnemyEntered(sim, 0);

        var hualing = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        // P1 入场永久压制 攻-6、防-4（原始攻20/防10 -> 14/6）
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(14f));
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(6f));

        // 打出 静默序曲 (Weak): 全敌攻-8、卡伤+20%；下张蓝卡费用-1；P4 叠1层卡牌伤+20%
        var sp = hualing.HandSlots.First(s => s.CardId == "hualing_silent_prelude");
        Assert.That(sim.TryApply(new PlayCardCommand(0, sp.SlotIndex, [Enemy()], sp.RuntimeInstanceId)).Success, Is.True);
        Assert.That(hualing.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.2f).Within(0.001f));
        Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(6f));

        // 下张 2 费 棱镜舞步 应只消耗 1 费（降费后剩余能量应=10-1-1=8）
        var pd = hualing.HandSlots.First(s => s.CardId == "hualing_prism_dance");
        Assert.That(sim.TryApply(new PlayCardCommand(0, pd.SlotIndex, [Enemy()], pd.RuntimeInstanceId)).Success, Is.True);
        Assert.That(hualing.AvailableEnergy, Is.EqualTo(8));
        Assert.That(enemy.CurrentHp, Is.LessThan(1000));

        // 主动技释放：P2 展开【虚幻世界】领域（蓝/机械/人类受击-20%）
        hualing.GainSkillCounter(6);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(hualing.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.2f).Within(0.001f));
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["hualing"];
        var registry = BaseGameContent.BuildRegistry();
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "hualing" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 20, [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: EElement.Blue,
            race: i == 0 ? ERace.Machine | ERace.Human : ERace.Human,
            cSkillId: i == 0 ? "hualing_c_skill" : null)).ToArray();

        var enemy = new EnemyUnit("e0", "slime", 1000);
        enemy.Asc.SetBaseValue(AttributeIds.Attack, 20f);
        enemy.Asc.SetBaseValue(AttributeIds.Defense, 10f);
        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([enemy]),
            new CombatRuleEngine([]),
            registry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261013);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
