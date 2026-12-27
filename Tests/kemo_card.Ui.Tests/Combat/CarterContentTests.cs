using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 卡特（<c>carter</c> · 红 · 防御 · 动物/旋律）重做内容回归：
/// 主动技（渐强+1、自身 40 盾、己方全体 2 回合 16+200% 防御反击，无嘲讽）、
/// C 技（全队 +floor(0.5*C-Count) 防御上限 +10；对敌方单体 10% 防御*C-Count C 伤）、
/// 4 张专属卡（16 盾抽 1 / 无上限渐强盾 / 6 回合循环防御 / 40 群盾 + 2*X 抽牌 + 额外红弹珠）、
/// 4 条被动（P1 渐强 2、P2 每 6 回合进度、P3 20 C-Count + 渐强+1、P4 反击 +50% 与嘲讽减伤 -25%）。
/// </summary>
[TestFixture]
public sealed class CarterContentTests
{
    private const string CharacterId = "carter";
    private const float BaseDefense = 6f;
    private const string ReserveCardId = "bach_fugue";

    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    private static readonly (EElement Element, ERace Race)[] DefaultIdentities =
    [
        (EElement.Red, ERace.Animal | ERace.Melody),
        (EElement.Blue, ERace.Human),
        (EElement.Blue, ERace.Human),
        (EElement.Blue, ERace.Human),
    ];

    [Test]
    public void Character_is_enabled_with_expected_loadout()
    {
        var def = BaseGameContent.Load().Characters[CharacterId];
        Assert.That(def.Disabled, Is.False, "卡特重做后应解除屏蔽");
        Assert.That(def.ActiveSkillChain, Has.Count.EqualTo(1));
        Assert.That(def.ActiveSkillChain[0].SkillId, Is.EqualTo("carter_frenzied_strings"));
        Assert.That(def.ActiveSkillChain[0].Cooldown, Is.EqualTo(6));
        Assert.That(def.CSkillId, Is.EqualTo("carter_c_skill"));
        Assert.That(def.Passives.Select(p => p.BuffId), Is.EqualTo(new[]
        {
            "carter_passive_p1",
            "carter_passive_p2",
            "carter_passive_p3",
            "carter_passive_p4",
        }));
        Assert.That(def.Passives.Select(p => p.RequiredStars), Is.EqualTo(new[] { 1, 1, 2, 2 }));
        Assert.That(def.Cards, Is.EqualTo(new[]
        {
            "carter_blood_ladder",
            "carter_aishi_rescue",
            "carter_radio_crackle",
            "carter_heaven_gate_knock",
        }));
    }

    [Test]
    public void Active_skill_grants_crescendo_shield_and_team_counter_without_taunt()
    {
        using var sim = NewSimulation(defenses: [BaseDefense, 10f, BaseDefense, BaseDefense]);
        var carter = sim.PlayerTeam.Characters[0];

        carter.GainSkillCounter(6);
        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(sim.CrescendoLevel, Is.EqualTo(1), "主动技：渐强+1");
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(40f), "自身获得 40 点护盾");
        Assert.That(sim.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(0f), "护盾只给自身");
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(0f), "主动技已移除 +4 嘲讽");
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Buffs.Find("carter_frenzied_counter")?.RemainingTurns == 2), Is.True,
            "己方全体获得 2 回合受击反击");

        // 每次受击都反击（不设每回合次数上限），且每名队友以本人防御计算：16 + 200% 防御。
        sim.Buffs.FireOnDamagedHits(sim, 0, 1, attacker: Enemy());
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(1000f - (16f + 2f * BaseDefense)).Within(0.05f),
            "卡特防御 6 → 16 + 12 = 28");

        sim.Buffs.FireOnDamagedHits(sim, 1, 1, attacker: Enemy());
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(1000f - 28f - (16f + 2f * 10f)).Within(0.05f),
            "队友 1 防御 10 → 16 + 20 = 36");

        sim.Buffs.FireOnDamagedHits(sim, 0, 2, attacker: Enemy());
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(1000f - 28f - 36f - 56f).Within(0.05f),
            "同一回合内多次受击各触发一次反击");

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(carter.Buffs.Find("carter_frenzied_counter")?.RemainingTurns, Is.EqualTo(1));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(carter.Buffs.Find("carter_frenzied_counter"), Is.Null, "2 回合后到期");
    }

    [TestCase(1, 0, 0.6f)]
    [TestCase(7, 3, 6.3f)]
    [TestCase(10, 5, 11f)]
    [TestCase(20, 10, 32f)]
    [TestCase(30, 10, 48f)]
    public void C_skill_grants_team_capped_defense_and_deals_defense_scaled_damage(
        int cCount,
        int expectedDefenseBonus,
        float expectedDamage)
    {
        using var sim = NewSimulation();
        sim.Marble.AddCCount(0, cCount);
        sim.NormalAttacks.SettleMarblePhase(sim);

        foreach (var character in sim.PlayerTeam.Characters)
        {
            Assert.That(character.Asc.GetCurrentValue(AttributeIds.Defense), Is.EqualTo(BaseDefense + expectedDefenseBonus).Within(0.01f),
                $"C-Count {cCount}：己方全体 +floor(0.5*C-Count) 防御（上限 +10）");
            Assert.That(character.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(0f).Within(0.01f), "C 技不再提供护盾");
            Assert.That(character.Buffs.Find("carter_c_melody_guard"), Is.Not.Null);
        }

        var stacks = sim.PlayerTeam.Characters[0].Buffs.Find("carter_c_melody_guard_stacks");
        if (expectedDefenseBonus == 0)
            Assert.That(stacks, Is.Null, "floor(0.5*1) = 0，不叠层");
        else
            Assert.That(stacks?.Stacks, Is.EqualTo(expectedDefenseBonus));

        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(1000f - expectedDamage).Within(0.05f),
            $"C 伤 = 10% × (6 + {expectedDefenseBonus}) × {cCount}");
    }

    [Test]
    public void Heaven_gate_knock_grants_16_shield_and_draws_one_card()
    {
        using var sim = NewSimulation(handCards: ["carter_heaven_gate_knock"], reserves: 2);
        var carter = sim.PlayerTeam.Characters[0];
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.CardPiles.DrawPile.Count, Is.EqualTo(2));

        Play(sim, "carter_heaven_gate_knock");

        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(16f), "自身获得 16 点护盾");
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(1), "打出 1 张后抽 1 张");
        Assert.That(sim.PlayerTeam.CardPiles.DrawPile.Count, Is.EqualTo(1));
    }

    [Test]
    public void Blood_ladder_grants_20_shield_plus_5_per_crescendo_without_cap()
    {
        using var sim = NewSimulation(handCards: ["carter_heaven_gate_knock", "carter_blood_ladder"]);
        var carter = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];

        Play(sim, "carter_heaven_gate_knock"); // 1 费 → 渐强 1
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));
        Play(sim, "carter_blood_ladder", Player(1)); // 2 费 → 渐强 2
        Assert.That(sim.CrescendoLevel, Is.EqualTo(2));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(30f), "20 + 5 × 2 = 30");
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(16f), "热血阶梯只给己方单体目标");

        // 渐强 13 时也无上限：20 + 5 × 13 = 85（若误配 cap 会被截断）。
        using var high = NewSimulation();
        high.AdvanceCrescendo(13);
        var ladder = BaseGameContent.ReadOnlyRegistry.Store.Skills["carter_blood_ladder"];
        SkillPayloadExecutor.Execute(high, ladder, Player(0), [Player(1)]);
        Assert.That(high.PlayerTeam.Characters[1].Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(85f),
            "无上限：Crescendo 13 → 20 + 65 = 85");
    }

    [Test]
    public void Radio_crackle_cycles_4_6_8_defense_for_6_turns_and_expires()
    {
        using var sim = NewSimulation(handCards: ["carter_radio_crackle"]);
        Play(sim, "carter_radio_crackle");

        var bonuses = new[] { 4f, 6f, 8f, 4f, 6f, 8f };
        for (var turn = 0; turn < bonuses.Length; turn++)
        {
            var expected = BaseDefense + bonuses[turn];
            Assert.That(
                sim.PlayerTeam.Characters.All(c => MathF.Abs(c.Asc.GetCurrentValue(AttributeIds.Defense) - expected) < 0.01f),
                Is.True,
                $"第 {turn + 1} 回合全体防御应为 {expected}");
            sim.Buffs.FireTurnEnd(sim);
        }

        Assert.That(sim.PlayerTeam.Characters.All(c => c.Buffs.Find("carter_radio_guard") is null), Is.True);
        Assert.That(
            sim.PlayerTeam.Characters.All(c => MathF.Abs(c.Asc.GetCurrentValue(AttributeIds.Defense) - BaseDefense) < 0.01f),
            Is.True);
    }

    [Test]
    public void Aishi_rescue_grants_team_40_shield_extra_red_balls_and_draws_2_per_crescendo()
    {
        using var sim = NewSimulation(handCards: ["carter_aishi_rescue"], reserves: 3);
        Play(sim, "carter_aishi_rescue"); // 首张牌 → 渐强 1

        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.Shield) == 40f), Is.True,
            "己方全体 40 点护盾");
        Assert.That(
            sim.PlayerTeam.Characters.All(c => MathF.Abs(c.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls) - 2f) < 0.01f),
            Is.True);
        Assert.That(sim.PlayerTeam.Characters.All(c => c.Buffs.Find("carter_aishi_balls")?.RemainingTurns == 1), Is.True);
        Assert.That(sim.PlayerTeam.CardPiles.HandCount, Is.EqualTo(2), "渐强 1 → 抽 2×1 = 2 张牌");
        Assert.That(sim.PlayerTeam.CardPiles.DrawPile.Count, Is.EqualTo(1));

        var queueBefore = sim.Marble.Queue.Count;
        sim.BeginMarblePhase();
        Assert.That(sim.Marble.Queue.Count, Is.EqualTo(queueBefore + 2), "1 回合额外 2 颗红元素弹珠");
        Assert.That(sim.Marble.Queue.Items.Count(b => b.Color == MarbleColor.Red), Is.EqualTo(2));

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(
            sim.PlayerTeam.Characters.All(c => MathF.Abs(c.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls)) < 0.01f),
            Is.True,
            "额外红弹珠只持续 1 回合");

        // 渐强(X) 抽 2*X 张：渐强 3 → 抽 6 张。
        using var scaled = NewSimulation(reserves: 12);
        scaled.AdvanceCrescendo(3);
        var aishi = BaseGameContent.ReadOnlyRegistry.Store.Skills["carter_aishi_rescue"];
        SkillPayloadExecutor.Execute(scaled, aishi, Player(0), [Player(0)]);
        Assert.That(scaled.PlayerTeam.CardPiles.HandCount, Is.EqualTo(6), "渐强 3 → 抽 2×3 = 6 张牌");
        Assert.That(scaled.PlayerTeam.Characters.All(c => c.Asc.GetCurrentValue(AttributeIds.Shield) == 40f), Is.True);
    }

    [Test]
    public void Passive_p1_first_crescendo_2_each_turn_gives_15_shield_and_2_turn_4_taunt()
    {
        using var sim = NewSimulation(handCards:
        [
            "carter_heaven_gate_knock",
            "carter_blood_ladder",
            "carter_radio_crackle",
            "carter_heaven_gate_knock",
            "carter_blood_ladder",
        ]);
        var carter = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        sim.Buffs.Apply(sim, Player(0), "carter_passive_p1");

        Play(sim, "carter_heaven_gate_knock"); // 渐强 1，尚未触发
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(0f));

        Play(sim, "carter_blood_ladder", Player(1)); // 渐强 2 → P1
        Assert.That(sim.CrescendoLevel, Is.EqualTo(2));
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(16f + 15f), "16（天堂之门）+ 15（P1）");
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(30f));
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(4f), "2 回合 +4 嘲讽");
        Assert.That(carter.Buffs.Find("carter_p1_taunt")?.RemainingTurns, Is.EqualTo(2));

        Play(sim, "carter_radio_crackle"); // 渐强 3：同回合不应再触发
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(31f), "每回合首次达到渐强 2 只触发一次");
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Taunt), Is.EqualTo(4f));

        // 下一回合重新计数后可再次触发。
        sim.Buffs.FireTurnEnd(sim);
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        Play(sim, "carter_heaven_gate_knock"); // 新回合首张：渐强 1
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1));
        Play(sim, "carter_blood_ladder", Player(1)); // 渐强 2 → P1 再触发
        Assert.That(sim.CrescendoLevel, Is.EqualTo(2));
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(31f + 16f + 15f),
            "新回合：16（天堂之门）+ 15（P1）再次触发");
        Assert.That(carter.Buffs.Find("carter_p1_taunt")?.RemainingTurns, Is.EqualTo(2), "嘲讽刷新为 2 回合");
    }

    [Test]
    public void Passive_p2_wave_start_and_every_6_turns_in_wave_grants_skill_progress()
    {
        var identities = new (EElement Element, ERace Race)[]
        {
            (EElement.Red, ERace.Animal | ERace.Melody), // 卡特：自身 +2（自身不吃身份加成）
            (EElement.Red, ERace.Animal | ERace.Melody), // 红 +1、动物 +1、旋律 +1 = +3
            (EElement.Blue, ERace.Human),                // 0
            (EElement.Green, ERace.Melody),              // 旋律 +1
        };
        using var sim = NewSimulation(identities: identities);
        sim.Buffs.Apply(sim, Player(0), "carter_passive_p2");

        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 3, 0, 1 }));

        for (var turn = 1; turn <= 5; turn++)
        {
            sim.IncrementTurnsIntoWave();
            sim.Buffs.FireTurnStart(sim, expireBoundary: false);
            Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 3, 0, 1 }), $"波内第 {turn} 回合不应触发");
        }

        sim.IncrementTurnsIntoWave(); // TurnsIntoWave == 6
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 4, 6, 0, 2 }), "波次内每 6 回合再次触发");
    }

    [Test]
    public void Passive_p3_turn_start_grants_20_ccount_and_crescendo_plus_1()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(0), "carter_passive_p3");
        Assert.That(sim.CrescendoLevel, Is.EqualTo(0));
        Assert.That(sim.Marble.GetCCount(0), Is.EqualTo(0));

        sim.Buffs.FireTurnStart(sim, expireBoundary: false);

        Assert.That(sim.Marble.GetCCount(0), Is.EqualTo(20), "每回合开始自身获得 20 点 C-Count");
        Assert.That(sim.CrescendoLevel, Is.EqualTo(1), "每回合开始渐强 +1");
        Assert.That(sim.Marble.GetCCount(1), Is.EqualTo(0), "只给自身");
    }

    [Test]
    public void Passive_p4_unconditional_counter_plus_50_and_taunt_gated_damage_reduction()
    {
        using var sim = NewSimulation();
        var carter = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(0), "carter_passive_p4");

        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.CounterDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f),
            "无条件：自身反击伤害 +50%");
        var guard = carter.Buffs.Find("carter_passive_p4_taunt_guard");
        Assert.That(guard, Is.Not.Null);
        Assert.That(guard!.IsDormant, Is.True, "未嘲讽时减伤休眠");
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(0f).Within(0.001f));

        // 嘲讽中 → 激活 -25% 受伤。
        sim.Buffs.Apply(sim, Player(0), "carter_p1_taunt");
        Assert.That(guard.IsDormant, Is.False, "获得嘲讽后立即激活");
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(-0.25f).Within(0.001f));

        // 反击伤害吃到无条件 +50%：(16 + 200% × 6) × 1.5 = 42。
        carter.GainSkillCounter(6);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        sim.Buffs.FireOnDamagedHits(sim, 0, 1, attacker: Enemy());
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(1000f - 42f).Within(0.05f));

        // 失去嘲讽 → 减伤立即休眠。
        sim.Buffs.Dispel(sim, Player(0), "carter_p1_taunt");
        Assert.That(guard.IsDormant, Is.True);
        Assert.That(carter.Asc.GetCurrentValue(AttributeIds.DamageTakenScale), Is.EqualTo(0f).Within(0.001f));
    }

    private static CombatSimulation NewSimulation(
        string[]? handCards = null,
        int reserves = 0,
        (EElement Element, ERace Race)[]? identities = null,
        float[]? defenses = null)
    {
        var def = BaseGameContent.Load().Characters[CharacterId];
        var ids = identities ?? DefaultIdentities;
        var drawPile = Enumerable.Repeat(ReserveCardId, reserves)
            .Concat((handCards ?? []).Reverse())
            .Select((id, index) => new CardRuntimeEntry(id, $"card-{index}"))
            .ToList();
        var characters = Enumerable.Range(0, ids.Length).Select(i => CharacterBattleInstance.CreateForTests(
            i == 0 ? CharacterId : $"ally{i}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.Defense] = defenses is not null ? defenses[i] : BaseDefense,
                [AttributeIds.Damage] = 0,
                [AttributeIds.NormalAttackDamageDealtScale] = -1,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: i == 0 ? drawPile : null,
            skillCounterCap: 20,
            activeSkillChain: i == 0 ? def.ActiveSkillChain : null,
            element: ids[i].Element,
            race: ids[i].Race,
            cSkillId: i == 0 ? def.CSkillId : null)).ToArray();
        characters[0].DrawCards(handCards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();

        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState([new EnemyUnit("e0", "slime", 1000)]),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261223);
    }

    private static void Play(CombatSimulation sim, string cardId, params CombatTargetRef[] targets)
    {
        var character = sim.PlayerTeam.Characters[0];
        var slot = character.HandSlots.First(s => !s.IsEmpty && s.CardId == cardId);
        var result = sim.TryApply(new PlayCardCommand(0, slot.SlotIndex, targets, slot.RuntimeInstanceId));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(c => c.SkillCounter).ToArray();
}
