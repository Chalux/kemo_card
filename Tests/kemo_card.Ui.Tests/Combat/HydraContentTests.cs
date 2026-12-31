using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class HydraContentTests
{
    private static CombatTargetRef Player(int i = 0) => new(ECombatSide.Player, i);
    private static CombatTargetRef Enemy(int i = 0) => new(ECombatSide.Enemy, i);

    [Test]
    public void Poison_halves_on_turn_end_but_non_consuming_plague_breath_does_not_halve()
    {
        using var sim = Build(cards: ["hydra_plague_breath"]);
        var hydra = sim.PlayerTeam.Characters[0];
        var e0 = sim.EnemyTeam.Enemies[0];

        // 施加 32 层中毒 + 2 层灾厄侵蚀
        for (var i = 0; i < 32; i++)
            sim.Buffs.Apply(sim, Enemy(0), "poison", source: Player(0));
        for (var i = 0; i < 2; i++)
            sim.Buffs.Apply(sim, Enemy(0), "eta_calamity_erosion", source: Player(0));

        // 打出 不熄的灾瘴 (consume: false)：立即结算中毒(32)与灾厄侵蚀(20)，均不消耗也不减半层数
        var pb = hydra.HandSlots.First(s => s.CardId == "hydra_plague_breath");
        var beforeHp = e0.CurrentHp;
        Assert.That(sim.TryApply(new PlayCardCommand(0, pb.SlotIndex, [Enemy(0)], pb.RuntimeInstanceId)).Success, Is.True);
        Assert.That(e0.Buffs.Find("poison")?.Stacks, Is.EqualTo(32), "不消耗层数的提前结算不减半中毒");
        Assert.That(e0.Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(2));
        Assert.That(beforeHp - e0.CurrentHp, Is.EqualTo(52f).Within(0.01f));

        // 回合结束：中毒结算 32 点后层数减半为 16
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(e0.Buffs.Find("poison")?.Stacks, Is.EqualTo(16));

        // 再次回合结束：减半为 8
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(e0.Buffs.Find("poison")?.Stacks, Is.EqualTo(8));
    }

    [Test]
    public void Active_c_skill_cards_and_passives_work_end_to_end()
    {
        using var sim = Build(cards:
        [
            "hydra_poison_scale",   // 毒鳞: 16盾 + 1回合受击16毒
            "hydra_swamp_maw",      // 腐泽暗涌: 32毒 + 抽2张
            "hydra_serpent_guard",  // 盘蛇壁: 3费 己方全体3回合+8防 自身3回合+4嘲讽
        ], extraDraw: ["hydra_poison_scale", "hydra_poison_scale", "hydra_poison_scale"]);
        var def = BaseGameContent.Load().Characters["hydra"];
        foreach (var p in def.Passives)
            sim.Buffs.Apply(sim, Player(0), p.BuffId);

        var hydra = sim.PlayerTeam.Characters[0];
        var greenAlly = sim.PlayerTeam.Characters[1];
        var otherAlly = sim.PlayerTeam.Characters[2];
        var e0 = sim.EnemyTeam.Enemies[0];

        // P1: 常驻 +2 嘲讽；P4: 同阵营受击-25%且施加中毒额外+8，非同阵营受击+25%
        Assert.That(hydra.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(2f));
        Assert.That(greenAlly.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.25f).Within(0.001f));
        Assert.That(greenAlly.Asc.GetCurrentValue(AttributeIds.PoisonApplyBonusStacks), Is.EqualTo(8f));
        Assert.That(otherAlly.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(0.25f).Within(0.001f));

        // 腐泽暗涌: 32 + 8(p4) = 40 层中毒 + 抽 2 张
        var handBefore = hydra.HandSlots.Count(s => !s.IsEmpty);
        var sm = hydra.HandSlots.First(s => s.CardId == "hydra_swamp_maw");
        Assert.That(sim.TryApply(new PlayCardCommand(0, sm.SlotIndex, [Enemy(0)], sm.RuntimeInstanceId)).Success, Is.True);
        Assert.That(e0.Buffs.Find("poison")?.Stacks, Is.EqualTo(40));
        Assert.That(hydra.HandSlots.Count(s => !s.IsEmpty), Is.EqualTo(handBefore - 1 + 2), "腐泽暗涌抽 2 张牌");

        // 盘蛇壁: 3费 全体+8防(3回合) 自身+4嘲讽(3回合)
        var sg = hydra.HandSlots.First(s => s.CardId == "hydra_serpent_guard");
        Assert.That(sim.TryApply(new PlayCardCommand(0, sg.SlotIndex, [], sg.RuntimeInstanceId)).Success, Is.True);
        Assert.That(greenAlly.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(8f));
        Assert.That(hydra.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(6f));

        // 毒鳞: +16 盾 + 1回合受击16毒
        var ps = hydra.HandSlots.First(s => s.CardId == "hydra_poison_scale");
        Assert.That(sim.TryApply(new PlayCardCommand(0, ps.SlotIndex, [], ps.RuntimeInstanceId)).Success, Is.True);
        Assert.That(hydra.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(16f));

        // 主动技: 无护盾，2回合[+4嘲讽,+8防]，1回合受击64毒+8灾厄侵蚀
        hydra.GainSkillCounter(8);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(hydra.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(16f), "主动技不再给予护盾");

        // 受击触发 p1(8) + 毒鳞(16) + 主动技(64) = 3次施加，每次吃 p4(+8) -> 额外 112 层中毒 + 16(8+8)灾厄? 灾厄不受Poison加成 -> 8层
        sim.EffectExecutor.ApplyFixedDamage(sim, Enemy(0), [Player(0)], 5f);
        sim.FlushOnDamagedHits();
        Assert.That(e0.Buffs.Find("poison")?.Stacks, Is.EqualTo(40 + 16 + 24 + 72));
        Assert.That(e0.Buffs.Find("eta_calamity_erosion")?.Stacks, Is.EqualTo(8));

        // P2 回合开始: 最大生命上限+20 + 按敌方中毒总层数 25% 恢复 (152 * 0.25 = 38 <= 25%上限)
        sim.PlayerTeam.ApplySharedDamage(200f);
        var hpBefore = sim.PlayerTeam.SharedHpExact;
        var maxBefore = sim.PlayerTeam.MaxHp;
        sim.Buffs.FireTurnStart(sim);
        Assert.That(sim.PlayerTeam.MaxHp, Is.EqualTo(maxBefore + 20));
        Assert.That(sim.PlayerTeam.SharedHpExact - hpBefore, Is.EqualTo(38f).Within(0.01f));
    }

    [Test]
    public void Poison_heal_preview_counts_enemy_stacks_and_obeys_team_hp_cap()
    {
        using var sim = Build();
        Assert.That(sim.Definitions.Store.TryGetEffect("hydra_p2_poison_heal", out var heal), Is.True);
        var entry = new SkillValueEntry(ESkillValueKind.Heal, heal!.Id, heal.Params!, null, []);
        var skill = new SkillDto { Id = "test_heal" };
        for (var i = 0; i < 16; i++)
            sim.Buffs.Apply(sim, Enemy(), "poison", source: Player());
        Assert.That(CombatSkillValuePreview.PreviewHeal(sim, 0, skill, entry), Is.EqualTo(4));
        var capped = entry with { Params = new Dictionary<string, object>(entry.Params) { ["perEnemyBuffStackScale"] = 100f } };
        Assert.That(CombatSkillValuePreview.PreviewHeal(sim, 0, skill, capped), Is.EqualTo(MathF.Round(sim.PlayerTeam.MaxHp * 0.25f)));
    }

    [Test]
    public void C_skill_applies_8_poison_per_8_ccount_capped_at_32()
    {
        using var sim = Build();
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(40);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(sim.EnemyTeam.Enemies[0].Buffs.Find("poison")?.Stacks, Is.EqualTo(32), "40/8*8 = 40 capped at 32");
    }

    private static CombatSimulation Build(string[]? cards = null, string[]? extraDraw = null)
    {
        var def = BaseGameContent.Load().Characters["hydra"];
        var identities = new[]
        {
            (EElement.Green, ERace.Dragon | ERace.Calamity),
            (EElement.Green, ERace.Human),
            (EElement.Red, ERace.Human),
        };
        var allCards = (cards ?? []).Concat(extraDraw ?? []).ToArray();
        var chars = identities.Select((id, i) => CharacterBattleInstance.CreateForTests(
            i == 0 ? "hydra" : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250, [AttributeIds.Defense] = 0, [AttributeIds.Attack] = 10,
                [AttributeIds.MaxEnergy] = 20, [AttributeIds.InitialEnergy] = 20,
            },
            drawPile: i == 0 && allCards.Length > 0 ? allCards.Reverse().Select((cid, idx) => new CardRuntimeEntry(cid, $"c{idx}")) : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: id.Item1,
            race: id.Item2,
            cSkillId: i == 0 ? def.CSkillId : null)).ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 2000)]),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261230);
        chars[0].RefillAvailableEnergy();
        chars[0].DrawCards(cards?.Length ?? 0);
        return sim;
    }
}