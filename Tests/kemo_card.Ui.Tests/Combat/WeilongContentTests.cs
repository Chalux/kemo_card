using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class WeilongContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Content_is_admitted_with_identity_four_cards_and_standard_budget()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        var errors = report.RemovedValidationErrors.Where(e => e.DefinitionId.StartsWith("weilong", StringComparison.Ordinal)).Select(e => e.ToString()).ToArray();
        Assert.That(errors, Is.Empty, string.Join("\n", errors));

        var def = BaseGameContent.Load().Characters["weilong"];
        Assert.That(def.Element, Is.EqualTo(EElement.Green));
        Assert.That(def.Role, Is.EqualTo(ERole.Defense));
        Assert.That(def.Race, Is.EqualTo(ERace.Machine | ERace.Dragon));
        Assert.That(def.CSkillId, Is.EqualTo("weilong_c_skill"));
        Assert.That(def.ActiveSkillChain.Select(t => t.Cooldown), Is.EqualTo(new[] { 6, 6 }));
        Assert.That(def.Cards, Has.Count.EqualTo(4));
        foreach (var id in def.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Green));
            Assert.That(card.Role, Is.EqualTo(ERole.Defense));
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }
    }

    [Test]
    public void Active_tiers_c_skill_cards_and_passives_work_end_to_end()
    {
        var cards = BaseGameContent.Load().Characters["weilong"].Cards.ToArray();
        using var sim = Build(cards: cards);
        foreach (var p in BaseGameContent.Load().Characters["weilong"].Passives)
            sim.Buffs.Apply(sim, Player(), p.BuffId);

        var weilong = sim.PlayerTeam.Characters[0];
        var dragonAlly = sim.PlayerTeam.Characters[1];

        // P4 光环给机械/龙队友 防御+4、反击伤害+35%
        Assert.That(dragonAlly.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(14f));
        Assert.That(dragonAlly.Asc.GetCurrentValue(AttributeIds.CounterDamageDealtScale), Is.EqualTo(0.35f).Within(0.001f));

        // 打出 龙鳞装甲 (1费: 20盾 + 2t防+6 + 1层龙鳞[防+1, 生命+8, 反击+5%])
        var armorSlot = weilong.HandSlots.First(s => s.CardId == "weilong_dragon_armor");
        Assert.That(sim.TryApply(new PlayCardCommand(0, armorSlot.SlotIndex, [Player()], armorSlot.RuntimeInstanceId)).Success, Is.True);
        Assert.That(weilong.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(20f));
        Assert.That(weilong.Buffs.Find("weilong_dragon_scale_armor")?.Stacks, Is.EqualTo(1));

        // 打出 核心回充 (持有护盾 -> 抽2牌 + 2进度 + 15盾)
        var coreSlot = weilong.HandSlots.First(s => s.CardId == "weilong_core_recharge");
        Assert.That(sim.TryApply(new PlayCardCommand(0, coreSlot.SlotIndex, [Player()], coreSlot.RuntimeInstanceId)).Success, Is.True);
        Assert.That(weilong.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(35f));
        Assert.That(weilong.SkillCounter, Is.EqualTo(2));

        // 受击触发 P1 反击 (即使全盾抵消也反击) + P2 龙鳞叠层 & 下回合抽+1
        var enemy = sim.EnemyTeam.Enemies[0];
        DamagePipeline.Settle(sim, Enemy(), Player(), 10f);
        sim.FlushOnDamagedHits();
        Assert.That(enemy.CurrentHp, Is.LessThan(1000));
        Assert.That(weilong.Buffs.Find("weilong_dragon_scale_armor")?.Stacks, Is.EqualTo(2));

        // C 技：C-Count=10 -> 120% 防御绿伤 + 自盾 10
        var hpBeforeCSkill = enemy.CurrentHp;
        var shieldBeforeCSkill = weilong.Asc.GetCurrentValue(AttributeIds.Shield);
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(10);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();
        Assert.That(enemy.CurrentHp, Is.LessThan(hpBeforeCSkill));
        Assert.That(weilong.Asc.GetCurrentValue(AttributeIds.Shield), Is.GreaterThanOrEqualTo(shieldBeforeCSkill));
    }

    [Test]
    public void Active_skill_stances_are_mutually_exclusive()
    {
        var defs = BaseGameContent.Load();
        Assert.That(defs.Buffs["weilong_charged_stance"].ExclusiveGroup, Is.EqualTo("weilong_active_stance"));
        Assert.That(defs.Buffs["weilong_shield_stance"].ExclusiveGroup, Is.EqualTo("weilong_active_stance"));

        using var sim = Build();
        sim.Buffs.Apply(sim, Player(), "weilong_charged_stance");
        sim.Buffs.Apply(sim, Player(), "weilong_shield_stance");

        var buffs = sim.PlayerTeam.Characters[0].Buffs.All;
        Assert.That(buffs.Any(buff => buff.Def.Id == "weilong_charged_stance"), Is.False);
        Assert.That(buffs.Any(buff => buff.Def.Id == "weilong_shield_stance"), Is.True);
    }

    private static CombatSimulation Build(string[]? cards = null)
    {
        var def = BaseGameContent.Load().Characters["weilong"];
        var chars = Enumerable.Range(0, 4).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? "weilong" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Attack] = 10, [AttributeIds.Defense] = 10,
                [AttributeIds.MaxEnergy] = 10, [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? cards?.Reverse().Select((id, idx) => new CardRuntimeEntry(id, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: i == 0 ? EElement.Green : EElement.Yellow,
            race: i switch { 0 => ERace.Machine | ERace.Dragon, 1 => ERace.Dragon, _ => ERace.Human },
            cSkillId: i == 0 ? "weilong_c_skill" : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261011);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}
