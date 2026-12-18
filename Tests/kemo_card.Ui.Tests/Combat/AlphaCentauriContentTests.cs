using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class AlphaCentauriContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);

    [Test]
    public void Character_and_four_exclusive_support_cards_pass_validation()
    {
        var registry = BaseGameContent.BuildRegistry(out var report);
        Assert.That(report.HasIssues, Is.False, string.Join("\n", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        Assert.That(CombatContentValidator.TryValidateHealTargeting(registry, out var error), Is.True, error);

        var character = BaseGameContent.Load().Characters["alpha_centauri"];
        Assert.That(character.Element, Is.EqualTo(EElement.Yellow));
        Assert.That(character.Role, Is.EqualTo(ERole.Support));
        Assert.That(character.Race, Is.EqualTo(ERace.Astronomy | ERace.Academic));
        Assert.That(character.CSkillId, Is.EqualTo("alpha_centauri_c_skill"));
        Assert.That(character.ActiveSkillChain.Single().Cooldown, Is.EqualTo(8));
        Assert.That(character.Cards, Is.EquivalentTo(new[]
        {
            "alpha_centauri_southern_light",
            "alpha_centauri_centaur_guidance",
            "alpha_centauri_binary_resonance",
            "alpha_centauri_stellar_guard",
        }));
        foreach (var id in character.Cards)
        {
            Assert.That(registry.Store.TryGetCard(id, out var card), Is.True);
            Assert.That(card!.Element, Is.EqualTo((int)EElement.Yellow));
            Assert.That(card.Role, Is.EqualTo(ERole.Support));
            Assert.That(card.IsExclusive, Is.True);
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive));
            Assert.That(card.Stats!.Attributes.Sum(p => p.Key == AttributeIds.MaxHealth ? p.Value : 10 * p.Value), Is.EqualTo(40));
        }

        var guidance = registry.Store.Cards["alpha_centauri_centaur_guidance"];
        Assert.That(guidance.Cost, Is.EqualTo(1));
        Assert.That(guidance.TargetSide, Is.EqualTo(ETargetSide.Ally));
        Assert.That(guidance.TargetScope, Is.EqualTo(ETargetScope.Single));
        Assert.That(registry.Store.Cards["alpha_centauri_stellar_guard"].Cost, Is.EqualTo(3));
        Assert.That(registry.Store.Cards["alpha_centauri_binary_resonance"].Cost, Is.EqualTo(2));

        var br = registry.Store.Buffs["ac_br_buff"];
        Assert.That(br.Modifiers.Single(m => m.AttributeId == AttributeIds.Attack).Magnitude.Scalar, Is.EqualTo(6f));
    }

    [Test]
    public void C_skill_heals_by_heal_power_and_buffs_yellow_or_astronomy_allies()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        sim.PlayerTeam.Characters[0].Asc.SetBaseValue(AttributeIds.HealPower, 20f);
        sim.BeginMarblePhase();
        sim.Marble.AddCCount(10);
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);
        sim.AdvancePhase();

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(512).Within(0.01), "6% * 20 * 10 = 12");
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25));
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25), "Yellow Human matches Yellow");
        Assert.That(sim.PlayerTeam.Characters[2].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(25), "Blue Astronomy matches Astronomy");
        Assert.That(sim.PlayerTeam.Characters[3].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20), "Green Animal does not match");
    }

    [Test]
    public void Active_grants_three_yellow_orbs_heals_and_buffs_team_for_two_turns()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        Cast(sim);

        Assert.That(sim.Orbs.Queue.Orbs.Select(o => o.OrbTypeId), Is.EqualTo(new[] { "yellow", "yellow", "yellow" }));
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(554).Within(0.01), "45 + 1.5 * 6 = 54");
        Assert.That(sim.PlayerTeam.Characters.All(c =>
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - 26f) < 0.01f &&
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.OrbDamageScale) - 0.3f) < 0.01f), Is.True);

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(26));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20));
    }

    [Test]
    public void Four_exclusive_cards_execute_expected_effects()
    {
        using var sim = NewSimulation(
        [
            "alpha_centauri_southern_light",
            "alpha_centauri_centaur_guidance",
            "alpha_centauri_binary_resonance",
            "alpha_centauri_stellar_guard",
        ]);
        sim.PlayerTeam.ApplySharedDamage(500);
        Mark(sim, 0);
        Mark(sim, 1, [Player(1)]);
        Mark(sim, 2);
        Mark(sim, 3);

        // 南天星光：22 + 100% 回复量 = 28 治疗；其余三张不再治疗。
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500 + 28).Within(0.01));
        // 1 + 1 + 2 + 3 = 7 费，移除临时能量后无返还。
        Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy, Is.EqualTo(10 - 7));
        // 半人马引航改为对己方单体 +2 技能进度，不再奖励自身能量。
        Assert.That(sim.PlayerTeam.Characters[1].SkillCounter, Is.EqualTo(2));
        Assert.That(sim.PlayerTeam.Characters[0].SkillCounter, Is.Zero);
        // 双星共鸣全队 +6 攻、+25% 球伤。
        Assert.That(sim.PlayerTeam.Characters.All(c =>
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - 26f) < 0.01f &&
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.OrbDamageScale) - 0.25f) < 0.01f), Is.True);
        // 南天星光与双星共鸣不再产球；仅星轨护佑获得 2 颗黄球。
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(2));
        Assert.That(sim.Orbs.Queue.Orbs.All(o => o.OrbTypeId == "yellow"), Is.True);
        // 星轨护佑不再提供护盾/治疗/充能撞钉。
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.Shield) == 0f), Is.True);
        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect?.Kind == EMarblePegEffectKind.Charge), Is.Zero);
        // 半人马引航不再追加黄弹珠。
        Assert.That(sim.Marble.Queue.Items.Any(b => b.Color == MarbleColor.Yellow), Is.False);
    }

    [Test]
    public void Passive_p1_grants_all_allies_two_skill_progress_on_orb_trigger()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "alpha_centauri_passive_p1");
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.HasTag(BuiltinBuffTags.TraitImmunePoison), Is.False);

        sim.Orbs.Grant(sim, BuiltinOrbTypes.Yellow, 0, 7);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 2, 2 }), "自动星爆触发充能球后己方全体进度 +2");

        using var manual = NewSimulation();
        manual.Buffs.Apply(manual, Player(), "alpha_centauri_passive_p1");
        manual.Orbs.Grant(manual, BuiltinOrbTypes.Yellow, 0, 4);
        Assert.That(manual.Orbs.TriggerManual(manual).Triggered, Is.True);
        Assert.That(Counters(manual), Is.EqualTo(new[] { 2, 2, 2, 2 }), "主动触发充能球同样 +2");

        // 队友产球触发时（南门二未参与产球），南门二 P1 同样生效。
        using var allyAuto = NewSimulation();
        allyAuto.Buffs.Apply(allyAuto, Player(), "alpha_centauri_passive_p1");
        allyAuto.Orbs.Grant(allyAuto, BuiltinOrbTypes.Yellow, 1, 7);
        Assert.That(Counters(allyAuto), Is.EqualTo(new[] { 2, 2, 2, 2 }), "队友产球满球自动触发时己方全体进度 +2");

        using var allyManual = NewSimulation();
        allyManual.Buffs.Apply(allyManual, Player(), "alpha_centauri_passive_p1");
        allyManual.Orbs.Grant(allyManual, BuiltinOrbTypes.Yellow, 1, 4);
        Assert.That(allyManual.Orbs.TriggerManual(allyManual).Triggered, Is.True);
        Assert.That(Counters(allyManual), Is.EqualTo(new[] { 2, 2, 2, 2 }), "队友产球手动触发时己方全体进度 +2");
    }

    [Test]
    public void Passive_p3_converts_non_special_peg_into_permanent_charge_peg_v_on_turn_start()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "alpha_centauri_passive_p2");
        var otherCharge = new MarblePegEffect("other_charge", Kind: EMarblePegEffectKind.Charge, CombatEffectId: "other_peg_charge");
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("plain_a", new MarbleVec(150f, 200f), 20f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("plain_b", new MarbleVec(260f, 200f), 20f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("special", new MarbleVec(370f, 200f), 20f, 1, otherCharge, MarbleColor.Red),
        ]);

        sim.Buffs.FireTurnStart(sim);

        var vPegs = sim.Marble.Pegs.Where(p => p.AttachedEffect?.CombatEffectId == "ac_peg_charge_v").ToArray();
        Assert.That(vPegs, Has.Length.EqualTo(1), "回合开始将 1 枚非特殊撞钉变为南门二充能撞钉Ⅴ");
        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect is null), Is.EqualTo(1), "另一枚普通撞钉保持原样");
        Assert.That(sim.Marble.Pegs.Single(p => p.Id == "special").AttachedEffect!.CombatEffectId, Is.EqualTo("other_peg_charge"),
            "已带特殊效果的撞钉不会被「特殊以外」选中");
        var vEffect = vPegs[0].AttachedEffect!;
        Assert.That(vEffect.Kind, Is.EqualTo(EMarblePegEffectKind.Charge));
        Assert.That(vEffect.Persistent, Is.True);
        Assert.That(vEffect.RemainingTurns, Is.Null);

        // 已有南门二充能撞钉时不再继续转化。
        sim.Buffs.FireTurnStart(sim);
        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect?.CombatEffectId == "ac_peg_charge_v"), Is.EqualTo(1));
        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect is null), Is.EqualTo(1));

        // 触发：产 1 黄球 + 队伍恢复 6 + 100% 回复量（回复量 6 -> 12）。
        sim.PlayerTeam.ApplySharedDamage(500);
        var orbsBefore = sim.Orbs.Queue.Count;
        Assert.That(sim.Marble.TryTriggerChargePeg(vPegs[0].Id), Is.True);
        Assert.That(sim.Orbs.Queue.Count, Is.EqualTo(orbsBefore + 1));
        Assert.That(sim.Orbs.Queue.Orbs.Last().OrbTypeId, Is.EqualTo("yellow"));
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(512).Within(0.01));

        // 盘面没有任何「特殊以外」撞钉时不会覆盖特殊撞钉。
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("only_special", new MarbleVec(150f, 200f), 20f, 1, otherCharge, MarbleColor.Red),
        ]);
        sim.Buffs.FireTurnStart(sim);
        Assert.That(sim.Marble.Pegs.Single().AttachedEffect!.CombatEffectId, Is.EqualTo("other_peg_charge"));
    }

    [Test]
    public void Passive_p4_starburst_buffs_allies_before_orb_effects_and_only_on_full_queue()
    {
        // 未满队列的手动触发不触发星爆。
        using (var manual = NewSimulation())
        {
            manual.Buffs.Apply(manual, Player(), "alpha_centauri_passive_p4");
            manual.Orbs.Grant(manual, BuiltinOrbTypes.Yellow, 0, 4);
            Assert.That(manual.Orbs.TriggerManual(manual).Triggered, Is.True);
            Assert.That(manual.PlayerTeam.Characters[0].Buffs.Find("ac_p4_burst_buff"), Is.Null);
            Assert.That(manual.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20));
        }

        // 满 7 球自动触发：星爆先于充能球效果结算，本批黄球伤害立即吃到 +6 攻与 +50% 球伤。
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), "alpha_centauri_passive_p4");
        sim.Orbs.Grant(sim, BuiltinOrbTypes.Yellow, 0, 7);

        Assert.That(sim.PlayerTeam.Characters.All(c =>
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.Attack) - 26f) < 0.01f &&
            Math.Abs(c.Asc.GetCurrentValue(AttributeIds.OrbDamageScale) - 0.5f) < 0.01f), Is.True);
        var burst = sim.PlayerTeam.Characters[0].Buffs.Find("ac_p4_burst_buff");
        Assert.That(burst, Is.Not.Null);
        Assert.That(burst!.RemainingTurns, Is.EqualTo(2));
        Assert.That(sim.PlayerTeam.Characters[0].Buffs.Find("ac_p4_energy_marker"), Is.Null, "旧的下回合能量效果已移除");

        // 单球 = (9 + 26) × (1 + 0.5) = 52.5；7 球 = 367.5。
        var expectedHp = 1000f - (7f * (9f + 26f) * 1.5f);
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(expectedHp).Within(0.01f));
    }

    private static CombatSimulation NewSimulation(string[]? cards = null, GameDefinitionRegistry? registry = null)
    {
        var def = BaseGameContent.Load().Characters["alpha_centauri"];
        var identities = new[]
        {
            (EElement.Yellow, ERace.Astronomy | ERace.Academic),
            (EElement.Yellow, ERace.Human),
            (EElement.Blue, ERace.Astronomy | ERace.Academic),
            (EElement.Green, ERace.Animal),
        };
        var characters = identities.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? "alpha_centauri" : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.HealPower] = 6,
                [AttributeIds.NormalAttackDamageDealtScale] = -1,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: index == 0 ? cards?.Reverse().Select((id, number) => new CardRuntimeEntry(id, $"card-{number}")) : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? def.ActiveSkillChain : null,
            element: identity.Item1,
            race: identity.Item2,
            cSkillId: index == 0 ? def.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();
        var enemies = new[] { new EnemyUnit("e0", "slime", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 1000, [AttributeIds.Attack] = 0 }) };
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            registry ?? BaseGameContent.BuildRegistry(),
            initialPhase: ECombatPhase.Player,
            runSeed: 20261008);
    }

    private static void Cast(CombatSimulation sim)
    {
        sim.PlayerTeam.Characters[0].GainSkillCounter(8);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Mark(CombatSimulation sim, int slot, IReadOnlyList<CombatTargetRef>? targets = null)
    {
        var result = sim.TryApply(new PlayCardCommand(0, slot, targets ?? []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();
}
