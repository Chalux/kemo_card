using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class CrocellContentTests
{
    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    private static (EElement Element, ERace Race)[] DefaultIdentities() =>
    [
        (EElement.Blue, ERace.Academic | ERace.Demon),
        (EElement.Blue, ERace.Academic),
        (EElement.Red, ERace.Demon),
        (EElement.Green, ERace.Animal),
    ];

    [Test]
    public void Character_is_enabled_with_expected_chain_passive_order_and_cards()
    {
        var def = BaseGameContent.Load().Characters["crocell"];
        Assert.That(def.Disabled, Is.False);
        Assert.That(def.ActiveSkillChain, Has.Count.EqualTo(1));
        Assert.That(def.ActiveSkillChain[0].SkillId, Is.EqualTo("crocell_geometric_ward"));
        Assert.That(def.ActiveSkillChain[0].Cooldown, Is.EqualTo(8));
        Assert.That(def.CSkillId, Is.EqualTo("crocell_c_skill"));
        Assert.That(def.Passives.Select(passive => passive.BuffId), Is.EqualTo(new[]
        {
            "crocell_passive_p1",
            "crocell_passive_p3",
            "crocell_passive_p2",
            "crocell_passive_p4",
        }));
        Assert.That(def.Passives.Select(passive => passive.RequiredStars), Is.EqualTo(new[] { 1, 1, 2, 2 }));
        Assert.That(def.Cards, Is.EqualTo(new[]
        {
            "crocell_ward_script",
            "crocell_frost_theorem",
            "crocell_arcane_lattice",
            "crocell_abyssal_proof",
        }));
    }

    [Test]
    public void Active_skill_shields_allies_buffs_defense_and_converts_two_non_special_pegs()
    {
        using var sim = Build();
        var caster = sim.PlayerTeam.Characters[0];
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("plain_a", new MarbleVec(120f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("plain_b", new MarbleVec(200f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("plain_c", new MarbleVec(280f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("plain_d", new MarbleVec(360f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition(
                "special", new MarbleVec(500f, 200f), 16f, 1,
                new MarblePegEffect("other_charge", Kind: EMarblePegEffectKind.Charge, CombatEffectId: "other_charge"),
                MarbleColor.Red),
        ]);

        caster.GainSkillCounter(8);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(caster.SkillCounter, Is.Zero);

        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield) - 20f) < 0.01f), Is.True,
            "己方全体获得 20 点护盾");
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Defense) - 28f) < 0.01f), Is.True,
            "基础 20 防御 + 2 回合 +8 防御");
        Assert.That(sim.PlayerTeam.Characters.All(character =>
        {
            var guard = character.Buffs.Find("crocell_active_guard");
            return guard is not null && guard.RemainingTurns == 2 && guard.Stacks == 1;
        }), Is.True);

        var converted = sim.Marble.Pegs.Where(peg => peg.AttachedEffect?.CombatEffectId == "crocell_peg_charge_3").ToArray();
        Assert.That(converted, Has.Length.EqualTo(2));
        Assert.That(converted.All(peg =>
            peg.AttachedEffect!.Kind == EMarblePegEffectKind.Charge &&
            peg.AttachedEffect.EffectId == "peg.crocell_charge_3" &&
            peg.AttachedEffect.Persistent &&
            peg.AttachedEffect.RemainingTurns is null), Is.True);
        Assert.That(sim.Marble.Pegs.Count(peg => peg.AttachedEffect is null), Is.EqualTo(2));
        Assert.That(sim.Marble.Pegs.Single(peg => peg.Id == "special").AttachedEffect!.CombatEffectId,
            Is.EqualTo("other_charge"), "已带特殊效果的撞钉不会被「特殊以外」选中");
    }

    [Test]
    public void C_skill_shields_allies_by_half_c_count_capped_at_15_and_deals_blue_defense_damage()
    {
        using (var sim = Build())
        {
            sim.Marble.AddCCount(0, 10);
            sim.NormalAttacks.SettleMarblePhase(sim);

            Assert.That(sim.PlayerTeam.Characters.All(character =>
                Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield) - 5f) < 0.01f), Is.True,
                "0.5 × C-Count 10 = 5 护盾（己方全体）");
            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - 20).Within(0.01),
                "10% × 防御 20 × C-Count 10 = 20 蓝元素 C 伤");
        }

        using (var capped = Build())
        {
            capped.Marble.AddCCount(0, 40);
            capped.NormalAttacks.SettleMarblePhase(capped);

            Assert.That(capped.PlayerTeam.Characters.All(character =>
                Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield) - 15f) < 0.01f), Is.True,
                "0.5 × C-Count 40 = 20 被封顶为 15 护盾");
            Assert.That(capped.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - 80).Within(0.01),
                "10% × 防御 20 × C-Count 40 = 80 蓝元素 C 伤");
        }
    }

    [Test]
    public void Exclusive_card_ward_script_grants_self_shield_16_and_draws_one()
    {
        using var sim = Build(cardInHand: "crocell_ward_script");
        var caster = sim.PlayerTeam.Characters[0];
        var energyBefore = caster.AvailableEnergy;

        var result = sim.TryApply(new PlayCardCommand(0, 0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(caster.AvailableEnergy, Is.EqualTo(energyBefore - 1));
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(16f).Within(0.01f));
        Assert.That(sim.PlayerTeam.Characters.Skip(1).All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield)) < 0.01f), Is.True,
            "仅自身获得护盾");
        Assert.That(HandCount(caster), Is.EqualTo(1), "打出后抽 1 张牌");
    }

    [Test]
    public void Exclusive_card_frost_theorem_deals_defense_blue_damage_and_draws_two()
    {
        using var sim = Build(cardInHand: "crocell_frost_theorem");
        var caster = sim.PlayerTeam.Characters[0];
        var energyBefore = caster.AvailableEnergy;

        var result = sim.TryApply(new PlayCardCommand(0, 0, [Enemy()]));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(caster.AvailableEnergy, Is.EqualTo(energyBefore - 2));
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000 - (12 + 20 * 1.5)).Within(0.01),
            "12 + 150% × 防御 20 = 42 蓝元素伤害");
        Assert.That(HandCount(caster), Is.EqualTo(2), "打出后抽 2 张牌");
    }

    [Test]
    public void Exclusive_card_arcane_lattice_buffs_team_defense_and_converts_one_non_special_peg()
    {
        using var sim = Build(cardInHand: "crocell_arcane_lattice");
        var caster = sim.PlayerTeam.Characters[0];
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("plain_a", new MarbleVec(120f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("plain_b", new MarbleVec(200f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("plain_c", new MarbleVec(280f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition(
                "special", new MarbleVec(400f, 200f), 16f, 1,
                new MarblePegEffect("other_charge", Kind: EMarblePegEffectKind.Charge, CombatEffectId: "other_charge"),
                MarbleColor.Red),
        ]);
        var energyBefore = caster.AvailableEnergy;

        var result = sim.TryApply(new PlayCardCommand(0, 0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(caster.AvailableEnergy, Is.EqualTo(energyBefore - 2));
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Defense) - 26f) < 0.01f), Is.True,
            "基础 20 防御 + 2 回合 +6 防御");
        Assert.That(sim.PlayerTeam.Characters.All(character =>
        {
            var guard = character.Buffs.Find("crocell_arcane_lattice_guard");
            return guard is not null && guard.RemainingTurns == 2 && guard.Stacks == 1;
        }), Is.True);

        var converted = sim.Marble.Pegs.Where(peg => peg.AttachedEffect?.CombatEffectId == "crocell_peg_charge_3").ToArray();
        Assert.That(converted, Has.Length.EqualTo(1));
        Assert.That(converted[0].AttachedEffect!.EffectId, Is.EqualTo("peg.crocell_charge_3"));
        Assert.That(sim.Marble.Pegs.Single(peg => peg.Id == "special").AttachedEffect!.CombatEffectId,
            Is.EqualTo("other_charge"));
        Assert.That(sim.Marble.Pegs.Count(peg => peg.AttachedEffect is null), Is.EqualTo(2));
        Assert.That(caster.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(0f).Within(0.01f));
    }

    [Test]
    public void Exclusive_card_abyssal_proof_weakens_enemy_damage_and_grants_team_extra_blue_balls()
    {
        using var sim = Build(cardInHand: "crocell_abyssal_proof");
        var caster = sim.PlayerTeam.Characters[0];
        var energyBefore = caster.AvailableEnergy;

        var result = sim.TryApply(new PlayCardCommand(0, 0, [Enemy()]));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(caster.AvailableEnergy, Is.EqualTo(energyBefore - 3));
        var target = sim.EnemyTeam.Enemies[0];
        var debuff = target.Buffs.Find("crocell_abyssal_proof_debuff");
        Assert.That(debuff, Is.Not.Null);
        Assert.That(debuff!.RemainingTurns, Is.EqualTo(2));
        Assert.That(target.Asc.GetCurrentValue(AttributeIds.DamageDealtScale), Is.EqualTo(-0.25f).Within(0.001f));

        Assert.That(sim.PlayerTeam.Characters.All(character =>
        {
            var balls = character.Buffs.Find("crocell_abyssal_proof_blue_balls");
            return balls is not null &&
                   balls.RemainingTurns == 1 &&
                   Math.Abs(character.Asc.GetCurrentValue(AttributeIds.ExtraBlueBalls) - 2f) < 0.001f;
        }), Is.True, "己方全体 1 回合获得额外 2 颗蓝元素弹珠");
    }

    [Test]
    public void Ward_charge_peg_3_grants_team_shield_8_and_destruction_15()
    {
        using var sim = Build();
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition(
                "charge3", new MarbleVec(300f, 300f), 16f, 1,
                new MarblePegEffect(
                    "peg.crocell_charge_3",
                    Kind: EMarblePegEffectKind.Charge,
                    CombatEffectId: "crocell_peg_charge_3",
                    OwnerCharacterIndex: 0),
                MarbleColor.Blue),
        ]);
        var countBefore = sim.Marble.Count;

        Assert.That(sim.Marble.TryTriggerChargePeg("charge3"), Is.True);

        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield) - 8f) < 0.01f), Is.True,
            "法阵充能撞钉Ⅲ：己方全体获得 8 点护盾");
        Assert.That(sim.Marble.Count, Is.EqualTo(countBefore + 15).Within(0.001),
            "法阵充能撞钉Ⅲ：毁灭 15");
    }

    [Test]
    public void Passive_p1_once_per_turn_grants_team_shield_16_and_destruction_30_on_charge_peg()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(0), "crocell_passive_p1");
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition(
                "charge", new MarbleVec(300f, 300f), 16f, 1,
                new MarblePegEffect("peg.plain_charge", Kind: EMarblePegEffectKind.Charge),
                MarbleColor.Blue),
        ]);
        var countBefore = sim.Marble.Count;

        for (var i = 0; i < 5; i++)
            Assert.That(sim.Marble.TryTriggerChargePeg("charge"), Is.True);

        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield) - 16f) < 0.01f), Is.True,
            "每回合限 1 次：己方全体获得 16 点护盾");
        Assert.That(sim.Marble.Count, Is.EqualTo(countBefore + 30).Within(0.001), "毁灭 30 同样每回合限 1 次");

        sim.Buffs.FireTurnStart(sim);
        var countBeforeNextTurn = sim.Marble.Count;
        Assert.That(sim.Marble.TryTriggerChargePeg("charge"), Is.True);
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield) - 32f) < 0.01f), Is.True,
            "新回合重置每回合 1 次限制");
        Assert.That(sim.Marble.Count, Is.EqualTo(countBeforeNextTurn + 30).Within(0.001));
    }

    [Test]
    public void Passive_p3_grants_skill_progress_at_wave_start_and_every_8_turns_in_wave()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(0), "crocell_passive_p3");

        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 1, 0 }),
            "自身 +2；蓝元素·学术队友 +2（元素+种族可叠加）；恶魔队友 +1；其余 +0");

        for (var t = 1; t < 8; t++)
        {
            sim.IncrementTurnsIntoWave();
            sim.Buffs.FireTurnStart(sim, expireBoundary: false);
            Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 1, 0 }),
                $"TurnsIntoWave={sim.TurnsIntoWave} 不应触发");
        }

        sim.IncrementTurnsIntoWave(); // TurnsIntoWave == 8
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 4, 4, 2, 0 }));
    }

    [Test]
    public void Passive_p2_procs_up_to_3_times_per_turn_team_defense_stacks_and_left_xxlarge_blue_laser()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(0), "crocell_passive_p2");
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition(
                "charge", new MarbleVec(300f, 300f), 16f, 1,
                new MarblePegEffect("peg.plain_charge", Kind: EMarblePegEffectKind.Charge),
                MarbleColor.Blue),
        ]);

        sim.Presentation.Clear();
        Assert.That(sim.Marble.TryTriggerChargePeg("charge"), Is.True);
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Defense) - 24f) < 0.01f), Is.True,
            "首次触发：己方全体 2 回合 +4 防御");
        Assert.That(sim.PlayerTeam.Characters.All(character =>
        {
            var buff = character.Buffs.Find("crocell_p2_def_buff");
            return buff is not null && buff.Stacks == 1 && buff.RemainingTurns == 2;
        }), Is.True);
        var lasers = LaserEvents(sim);
        Assert.That(lasers, Has.Length.EqualTo(1));
        Assert.That(lasers[0].Direction, Is.EqualTo(EMarbleLaserDirection.Left));
        Assert.That(lasers[0].Width, Is.EqualTo(EMarbleLaserWidth.XXLarge));
        Assert.That(lasers[0].Color, Is.EqualTo(MarbleColor.Blue));

        sim.Presentation.Clear();
        Assert.That(sim.Marble.TryTriggerChargePeg("charge"), Is.True);
        Assert.That(sim.Marble.TryTriggerChargePeg("charge"), Is.True);
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Defense) - 28f) < 0.01f), Is.True,
            "3 次触发叠到上限 2 层：20 + 4 × 2 = 28 防御");
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            character.Buffs.Find("crocell_p2_def_buff")!.Stacks == 2), Is.True);
        Assert.That(LaserEvents(sim), Has.Length.EqualTo(2), "第 2、3 次触发各发射一次左侧极大蓝镭射");

        sim.Presentation.Clear();
        Assert.That(sim.Marble.TryTriggerChargePeg("charge"), Is.True);
        Assert.That(sim.Marble.TryTriggerChargePeg("charge"), Is.True);
        Assert.That(LaserEvents(sim), Is.Empty, "每回合最多触发 3 次");
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            character.Buffs.Find("crocell_p2_def_buff")!.Stacks == 2), Is.True, "防御层数不超过 2 层");

        sim.Buffs.FireTurnStart(sim);
        sim.Presentation.Clear();
        Assert.That(sim.Marble.TryTriggerChargePeg("charge"), Is.True);
        Assert.That(LaserEvents(sim), Has.Length.EqualTo(1), "新回合重新累计每回合 3 次上限");
    }

    [Test]
    public void Passive_p4_reduces_own_damage_taken_by_25_percent()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(0), "crocell_passive_p4");

        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.DamageTakenScale),
            Is.EqualTo(-0.25f).Within(0.001f));
        Assert.That(sim.PlayerTeam.Characters.Skip(1).All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.DamageTakenScale)) < 0.001f), Is.True,
            "无条件仅作用于自身（Self 作用域）");
    }

    private static CombatSimulation Build(
        (EElement Element, ERace Race)[]? identities = null,
        string? cardInHand = null)
    {
        var def = BaseGameContent.Load().Characters["crocell"];
        identities ??= DefaultIdentities();
        var characters = identities.Select((identity, index) =>
        {
            var drawPile = index == 0 && cardInHand is not null
                ? Enumerable.Range(0, 5).Select(i => new CardRuntimeEntry(cardInHand, $"card-{i}"))
                : null;
            return CharacterBattleInstance.CreateForTests(
                index == 0 ? "crocell" : $"ally{index}",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = 250,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.Defense] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                    [AttributeIds.NormalAttackDamageDealtScale] = -1,
                },
                drawPile: drawPile,
                skillCounterCap: 20,
                activeSkillChain: index == 0 ? def.ActiveSkillChain : null,
                element: identity.Element,
                race: identity.Race,
                cSkillId: index == 0 ? def.CSkillId : null);
        }).ToArray();
        if (cardInHand is not null)
            characters[0].DrawCards(1);
        foreach (var character in characters)
            character.RefillAvailableEnergy();

        var enemies = new[]
        {
            new EnemyUnit("e0", "slime", new Dictionary<string, float> { [AttributeIds.MaxHealth] = 2000 }),
        };
        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261223);
    }

    private static int HandCount(CharacterBattleInstance character) =>
        character.HandSlots.Count(slot => !slot.IsEmpty);

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();

    private static MarbleLaserFiredEvent[] LaserEvents(CombatSimulation sim) =>
        sim.Presentation.Pending
            .OfType<MarbleFxEvent>()
            .Select(e => e.Event)
            .OfType<MarbleLaserFiredEvent>()
            .ToArray();
}
