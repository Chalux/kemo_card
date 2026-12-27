using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

[TestFixture]
public sealed class EnigmaContentTests
{
    private const string CharacterId = "enigma";
    private const string CipherStrike = "enigma_cipher_strike";
    private const string ChargeOne = "enigma_charge_one";
    private const string ChargeTwo = "enigma_charge_two";
    private const string ChargeThree = "enigma_charge_three";
    private const string CSkill = "enigma_c_skill";

    private const string CipherBlade = "enigma_cipher_blade";
    private const string RedOverride = "enigma_red_override";
    private const string SignalBurst = "enigma_signal_burst";
    private const string ExecutionCode = "enigma_execution_code";

    private const string P1 = "enigma_passive_p1";
    private const string P2 = "enigma_passive_p2";
    private const string P3 = "enigma_passive_p3";
    private const string P4 = "enigma_passive_p4";

    private const string RedOverrideBuff = "enigma_red_override_buff";
    private const string P2NaStack = "enigma_p2_na_stack";
    private const string P4NextTurnRedBall = "enigma_p4_next_turn_red_ball";

    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    [Test]
    public void Definition_is_unblocked_with_four_active_tiers_explicit_target_overrides_and_reworked_cards()
    {
        var definitions = BaseGameContent.Load();
        var character = definitions.Characters[CharacterId];

        Assert.That(character.Disabled, Is.False, "恩尼格玛重做完成后应解除屏蔽");
        Assert.That(character.Element, Is.EqualTo(EElement.Red));
        Assert.That(character.Role, Is.EqualTo(ERole.Attack));
        Assert.That(character.Race.HasFlag(ERace.Machine), Is.True);
        Assert.That(character.Race.HasFlag(ERace.Unknown), Is.True);

        Assert.That(
            character.ActiveSkillChain.Select(tier => (tier.SkillId, tier.Cooldown)).ToArray(),
            Is.EqualTo(new[]
            {
                (CipherStrike, 6),
                (ChargeOne, 6),
                (ChargeTwo, 6),
                (ChargeThree, 6),
            }),
            "四档主动技统一 CD 6（累计进度 6 / 12 / 18 / 24）");

        Assert.That(character.CSkillId, Is.EqualTo(CSkill));
        Assert.That(
            character.Passives.Select(passive => passive.BuffId).ToArray(),
            Is.EqualTo(new[] { P1, P3, P2, P4 }));
        Assert.That(
            character.Passives.Select(passive => passive.RequiredStars).ToArray(),
            Is.EqualTo(new[] { 1, 1, 2, 2 }));
        Assert.That(
            character.Cards,
            Is.EqualTo(new[] { CipherBlade, RedOverride, SignalBurst, ExecutionCode }));

        foreach (var tier in character.ActiveSkillChain)
        {
            var skill = definitions.Skills[tier.SkillId];
            Assert.That(skill.Tags, Does.Contain("active"), $"{tier.SkillId} 应带 active 标签");
            Assert.That(skill.TargetOverride, Is.Not.Null, $"{tier.SkillId} 必须显式声明 targetOverride");
            Assert.That(skill.TargetOverride!.Side, Is.EqualTo(ETargetSide.Self));
            Assert.That(skill.TargetOverride.Scope, Is.EqualTo(ETargetScope.Self));
        }

        var cSkill = definitions.Skills[CSkill];
        Assert.That(cSkill.Tags, Does.Contain("c_skill"));
        Assert.That(cSkill.TargetOverride, Is.Not.Null, "enigma_c_skill 必须显式声明 targetOverride");
        Assert.That(cSkill.TargetOverride!.Side, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(cSkill.TargetOverride.Scope, Is.EqualTo(ETargetScope.Single));
        Assert.That(cSkill.TargetOverride.TargetCount, Is.EqualTo(1));

        // Card costs/targets; Crimson Override is reworked into a self Support card.
        var blade = definitions.Cards[CipherBlade];
        Assert.That(blade.Cost, Is.EqualTo(1));
        Assert.That(blade.TargetSide, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(blade.TargetScope, Is.EqualTo(ETargetScope.Single));

        var overrideCard = definitions.Cards[RedOverride];
        Assert.That(overrideCard.Cost, Is.EqualTo(2));
        Assert.That(overrideCard.CardType, Is.EqualTo(ECardType.Support));
        Assert.That(overrideCard.TargetSide, Is.EqualTo(ETargetSide.Self));
        Assert.That(overrideCard.TargetScope, Is.EqualTo(ETargetScope.Self));

        var burst = definitions.Cards[SignalBurst];
        Assert.That(burst.Cost, Is.EqualTo(2));
        Assert.That(burst.CardType, Is.EqualTo(ECardType.Support));
        Assert.That(burst.TargetSide, Is.EqualTo(ETargetSide.Self));
        Assert.That(burst.TargetScope, Is.EqualTo(ETargetScope.Self));

        var code = definitions.Cards[ExecutionCode];
        Assert.That(code.Cost, Is.EqualTo(3));
        Assert.That(code.TargetSide, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(code.TargetScope, Is.EqualTo(ETargetScope.Single));
    }

    [Test]
    public void Active_tier_one_gains_12_progress_recolors_one_peg_and_boosts_red_pegs_by_50_percent()
    {
        using var sim = BuildSim();
        SetPegs(sim, MarbleColor.Yellow, 5);
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        c0.GainSkillCounter(6);

        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(c0.SkillCounter, Is.EqualTo(12), "先扣 6，再 +12");
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(1));
        Assert.That(c0.Buffs.Find("enigma_red_peg_boost_50")?.RemainingTurns, Is.EqualTo(1));
        Assert.That(ally.Buffs.Find("enigma_red_peg_boost_50"), Is.Not.Null, "己方全体获得强化");
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.RedPegScoreScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.RedPegScoreScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(sim.Marble.RedPegScoreBonus, Is.EqualTo(0.5d).Within(1e-6));
    }

    [Test]
    public void Active_tier_two_gains_18_progress_recolors_two_pegs_and_boosts_red_pegs_by_100_percent()
    {
        using var sim = BuildSim();
        SetPegs(sim, MarbleColor.Yellow, 5);
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        c0.GainSkillCounter(12);

        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(c0.SkillCounter, Is.EqualTo(18), "先扣 12，再 +18");
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(2));
        Assert.That(ally.Buffs.Find("enigma_red_peg_boost_100"), Is.Not.Null);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.RedPegScoreScale), Is.EqualTo(1.0f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.RedPegScoreScale), Is.EqualTo(1.0f).Within(0.001f));
        Assert.That(sim.Marble.RedPegScoreBonus, Is.EqualTo(1.0d).Within(1e-6));
    }

    [Test]
    public void Active_tier_three_gains_24_progress_recolors_three_pegs_and_boosts_red_pegs_by_150_percent()
    {
        using var sim = BuildSim();
        SetPegs(sim, MarbleColor.Yellow, 5);
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        c0.GainSkillCounter(18);

        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(c0.SkillCounter, Is.EqualTo(24), "先扣 18，再 +24（封顶 24）");
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(3));
        Assert.That(ally.Buffs.Find("enigma_red_peg_boost_150"), Is.Not.Null);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.RedPegScoreScale), Is.EqualTo(1.5f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.RedPegScoreScale), Is.EqualTo(1.5f).Within(0.001f));
        Assert.That(sim.Marble.RedPegScoreBonus, Is.EqualTo(1.5d).Within(1e-6));
    }

    [Test]
    public void Active_tier_four_converts_3_nonspecial_pegs_to_red_color_filtered_chain_pegs_and_fires_deferred_4_direction_lasers()
    {
        using var sim = BuildSim();
        var special = new MarblePegEffect("peg.special_charge", Kind: EMarblePegEffectKind.Charge);
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("plain-0", new MarbleVec(100f, 100f), 12f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("plain-1", new MarbleVec(180f, 100f), 12f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("plain-2", new MarbleVec(260f, 100f), 12f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("plain-3", new MarbleVec(340f, 100f), 12f, 1, color: MarbleColor.Yellow),
            new MarblePegDefinition("special", new MarbleVec(420f, 100f), 12f, 1, effect: special, color: MarbleColor.Yellow),
        ]);
        var c0 = sim.PlayerTeam.Characters[0];
        c0.GainSkillCounter(24);

        var result = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(c0.SkillCounter, Is.Zero, "终档先扣 24，无额外进度回复");
        Assert.That(sim.Marble.Pegs.Single(p => p.Id == "special").AttachedEffect, Is.Not.Null,
            "已带特殊效果的撞钉不会被「特殊以外」选中");

        var chainPegs = sim.Marble.Pegs.Where(p => p.AttachedEffect?.Kind == EMarblePegEffectKind.Chain).ToArray();
        Assert.That(chainPegs, Has.Length.EqualTo(3));
        foreach (var peg in chainPegs)
        {
            Assert.That(peg.Color, Is.EqualTo(MarbleColor.Red), "被转化的撞钉同时染为红元素");
            var chain = peg.AttachedEffect!.ChainSpec!;
            Assert.That(chain.Filter, Is.EqualTo(EMarbleChainTargetFilter.Color));
            Assert.That(chain.RequiredColor, Is.EqualTo(MarbleColor.Red));
            Assert.That(chain.TargetCount, Is.EqualTo(5));
            Assert.That(chain.RemainingCharges, Is.EqualTo(1));
            Assert.That(chain.CountMultiplier, Is.EqualTo(1));
            Assert.That(peg.AttachedEffect.Persistent, Is.False, "chainCharges 用尽后自动移除");
        }

        Assert.That(sim.Marble.Pegs.Count(p => p.AttachedEffect is null), Is.EqualTo(1),
            "5 枚撞钉中 3 枚普通钉转化，剩余 1 枚普通钉原样保留");

        // The converted chain pegs only chain to Red pegs (the other two converted pegs), not the Yellow pegs.
        var source = chainPegs[0].Id;
        var otherRedIds = chainPegs.Skip(1).Select(p => p.Id).ToArray();
        var triggerEvents = new List<MarbleEvent>();
        Assert.That(sim.Marble.TryTriggerPegHit(source, MarblePegHitSourceKind.Projectile, 1, events: triggerEvents), Is.True);
        var chainEvent = triggerEvents.OfType<MarbleChainTriggeredEvent>().Single();
        Assert.That(chainEvent.TargetPegIds, Is.EquivalentTo(otherRedIds), "颜色筛选连锁只命中红元素撞钉");

        // Deferred lasers: nothing fires in the card phase; early-ending the marble phase flushes all four.
        sim.Marble.BeginTurn(1, 1);
        sim.BeginMarblePhase();
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));
        sim.Presentation.Drain();
        Assert.That(sim.TryApply(new EndMarbleCommand()).Success, Is.True);

        var lasers = sim.Presentation.Pending
            .OfType<MarbleFxEvent>()
            .Select(e => e.Event)
            .OfType<MarbleLaserFiredEvent>()
            .ToArray();
        Assert.That(lasers, Has.Length.EqualTo(4));
        Assert.That(
            lasers.Select(l => l.Direction).ToArray(),
            Is.EqualTo(new[]
            {
                EMarbleLaserDirection.Right,
                EMarbleLaserDirection.BottomLeft,
                EMarbleLaserDirection.Bottom,
                EMarbleLaserDirection.BottomRight,
            }),
            "横 -> 左下 -> 正下 -> 右下");
        Assert.That(lasers.All(l => l.Color == MarbleColor.Red), Is.True);
        Assert.That(lasers.All(l => l.Width == EMarbleLaserWidth.Normal), Is.True);
    }

    [Test]
    public void C_skill_red_peg_scaled_damage_matches_preview_and_never_recolors_pegs()
    {
        using var sim = BuildSim(attack: 20f, enemyMaxHp: 10000f);
        var skill = BaseGameContent.Load().Skills[CSkill];
        var entry = SkillPayloadInspector.CollectEntries(sim.Definitions.Store, skill).Single();
        var enemy = sim.EnemyTeam.Enemies[0];

        (int RedPegs, int Expected)[] cases = [(0, 20), (1, 20), (2, 22), (3, 22), (5, 24), (7, 26)];
        foreach (var (redPegs, expected) in cases)
        {
            SetRedPegs(sim, redPegs);
            using var scope = sim.EnterCSkillContext(10, 1f);

            enemy.WriteHealth(1000f);
            var preview = CombatSkillValuePreview.PreviewDamage(sim, 0, card: null, skill, entry, target: Enemy(0));
            var before = enemy.CurrentHpExact;
            sim.EffectExecutor.ExecuteSkillActionRef(skill.ActionRefs[0], sim, Player(0), [Enemy(0)]);
            var actual = before - enemy.CurrentHpExact;

            Assert.That(preview, Is.EqualTo(expected), $"{redPegs} 枚红钉时预览");
            Assert.That(actual, Is.EqualTo(expected).Within(0.01f), $"{redPegs} 枚红钉时执行（/2 整数分组）");
            Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(redPegs), "C 技不改色撞钉");
        }
    }

    [Test]
    public void Card_cipher_blade_deals_4_plus_50_percent_attack_and_recolors_one_peg()
    {
        using var sim = BuildSim();
        SetPegs(sim, MarbleColor.Yellow, 5);
        var enemy = sim.EnemyTeam.Enemies[0];
        var before = enemy.CurrentHpExact;

        PlayCard(sim, CipherBlade, Enemy(0));

        Assert.That(before - enemy.CurrentHpExact, Is.EqualTo(9f).Within(0.01f), "4 + 50% * 10 Attack");
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(1));
    }

    [Test]
    public void Card_red_override_is_self_support_and_counterattacks_attacker_for_20x_attack_red_damage()
    {
        using var sim = BuildSim();
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        var enemy = sim.EnemyTeam.Enemies[0];

        PlayCard(sim, RedOverride);

        var buff = c0.Buffs.Find(RedOverrideBuff);
        Assert.That(buff, Is.Not.Null);
        Assert.That(buff!.RemainingTurns, Is.EqualTo(3));
        Assert.That(ally.Buffs.Find(RedOverrideBuff), Is.Null, "自身支援卡只作用于施放者");
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(16f).Within(0.001f), "10 + 6");

        var beforeCounter = enemy.CurrentHpExact;
        sim.Buffs.FireOnDamagedHits(sim, 0, 1, Enemy(0));
        Assert.That(beforeCounter - enemy.CurrentHpExact, Is.EqualTo(320f).Within(0.01f),
            "20x Attack (16) 红元素反击伤害打向攻击者");

        // Duration 3: survives two turn-end ticks, expires on the third.
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(c0.Buffs.Find(RedOverrideBuff)?.RemainingTurns, Is.EqualTo(2));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(c0.Buffs.Find(RedOverrideBuff)?.RemainingTurns, Is.EqualTo(1));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(c0.Buffs.Find(RedOverrideBuff), Is.Null);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f).Within(0.001f));
    }

    [Test]
    public void Card_signal_burst_grants_all_allies_extra_red_ball_for_one_turn_and_recolors_one_peg()
    {
        using var sim = BuildSim();
        SetPegs(sim, MarbleColor.Yellow, 5);
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];

        PlayCard(sim, SignalBurst);

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls), Is.EqualTo(1f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls), Is.EqualTo(1f).Within(0.001f));
        Assert.That(sim.Marble.CountPegsByColor(MarbleColor.Red), Is.EqualTo(1));
        Assert.That(c0.Buffs.Find("enigma_signal_red_ball")?.RemainingTurns, Is.EqualTo(1));

        sim.BeginMarblePhase();
        Assert.That(sim.Marble.Queue.Items.Count(b => b.Color == MarbleColor.Red), Is.EqualTo(1),
            "仅轮值角色自身那份 +1 生效，不按人数叠乘");

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(c0.Buffs.Find("enigma_signal_red_ball"), Is.Null);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls), Is.Zero);
    }

    [Test]
    public void Card_execution_code_deals_12_plus_150_percent_attack_and_grants_red_peg_boost_to_allies()
    {
        using var sim = BuildSim();
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        var enemy = sim.EnemyTeam.Enemies[0];
        var before = enemy.CurrentHpExact;

        PlayCard(sim, ExecutionCode, Enemy(0));

        Assert.That(before - enemy.CurrentHpExact, Is.EqualTo(27f).Within(0.01f), "12 + 150% * 10 Attack");
        Assert.That(c0.Buffs.Find("enigma_red_peg_boost_50"), Is.Not.Null);
        Assert.That(ally.Buffs.Find("enigma_red_peg_boost_50"), Is.Not.Null);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.RedPegScoreScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.RedPegScoreScale), Is.EqualTo(0.5f).Within(0.001f));
    }

    [Test]
    public void Passive_p1_grants_attack_per_5_red_pegs_capped_at_12()
    {
        using var sim = BuildSim();
        var c0 = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(0), P1);

        SetPegs(sim, MarbleColor.Red, 0);
        c0.Buffs.RefreshDynamicMagnitudeModifiers();
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f).Within(0.001f));

        SetPegs(sim, MarbleColor.Red, 4);
        c0.Buffs.RefreshDynamicMagnitudeModifiers();
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(10f).Within(0.001f), "4 枚不足 1 档");

        SetPegs(sim, MarbleColor.Red, 5);
        c0.Buffs.RefreshDynamicMagnitudeModifiers();
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(14f).Within(0.001f), "+4");

        SetPegs(sim, MarbleColor.Red, 10);
        c0.Buffs.RefreshDynamicMagnitudeModifiers();
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(18f).Within(0.001f), "+8");

        SetPegs(sim, MarbleColor.Red, 15);
        c0.Buffs.RefreshDynamicMagnitudeModifiers();
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(22f).Within(0.001f), "+12 上限");

        SetPegs(sim, MarbleColor.Red, 20);
        c0.Buffs.RefreshDynamicMagnitudeModifiers();
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(22f).Within(0.001f), "超过上限仍为 +12");
    }

    [Test]
    public void Passive_p2_on_active_skill_cast_grants_16_shield_and_stacks_normal_attack_damage_up_to_4()
    {
        using var sim = BuildSim();
        SetPegs(sim, MarbleColor.Yellow, 12);
        var c0 = sim.PlayerTeam.Characters[0];
        var ally = sim.PlayerTeam.Characters[1];
        sim.Buffs.Apply(sim, Player(0), P2);

        // Five active skill casts: tier 1 -> 2 -> 3 -> 4 -> 4.
        c0.GainSkillCounter(6);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(16f).Within(0.01f));
        Assert.That(c0.Buffs.Find(P2NaStack)?.Stacks, Is.EqualTo(1));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));
        Assert.That(ally.Asc.GetCurrentValue(AttributeIds.Shield), Is.Zero, "护盾仅自身");

        for (var cast = 2; cast <= 4; cast++)
        {
            Assert.That(c0.SkillCounter, Is.GreaterThanOrEqualTo(12));
            Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
            Assert.That(c0.Buffs.Find(P2NaStack)?.Stacks, Is.EqualTo(cast));
        }

        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(64f).Within(0.01f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(1.0f).Within(0.001f),
            "4 层 × +25% 普攻伤害");
        Assert.That(c0.Buffs.Find(P2NaStack)?.RemainingTurns, Is.EqualTo(2), "AddAndRefresh 刷新为 2 回合");

        c0.GainSkillCounter(24);
        Assert.That(sim.TryApply(new CastActiveSkillCommand(0, [])).Success, Is.True);
        Assert.That(c0.Buffs.Find(P2NaStack)?.Stacks, Is.EqualTo(4), "上限 4 层");
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.Shield), Is.EqualTo(80f).Within(0.01f));
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.NormalAttackDamageDealtScale), Is.EqualTo(1.0f).Within(0.001f));
    }

    [Test]
    public void Passive_p3_wave_start_and_every_6_turns_grant_self_2_and_matching_red_machine_unknown_allies_1_each()
    {
        using var sim = BuildSim(allies:
        [
            (EElement.Blue, ERace.Machine),                     // Machine -> +1
            (EElement.Blue, ERace.Unknown),                     // Unknown -> +1
            (EElement.Blue, ERace.Human),                       // no match -> 0
            (EElement.Red, ERace.Machine | ERace.Unknown),      // Red + Machine + Unknown -> +3
        ]);
        var chars = sim.PlayerTeam.Characters;
        sim.Buffs.Apply(sim, Player(0), P3);

        sim.Buffs.FireWaveStart(sim);
        Assert.That(chars.Select(c => c.SkillCounter).ToArray(), Is.EqualTo(new[] { 2, 1, 1, 0, 3 }),
            "波次开始：自身 +2，红/机械/未知队友各 +1（可叠加）");

        for (var turn = 1; turn <= 5; turn++)
        {
            sim.IncrementTurnsIntoWave();
            sim.Buffs.FireTurnStart(sim);
            Assert.That(chars.Select(c => c.SkillCounter).ToArray(), Is.EqualTo(new[] { 2, 1, 1, 0, 3 }),
                $"波内第 {turn} 回合未到 6 回合间隔");
        }

        sim.IncrementTurnsIntoWave(); // turn 6
        sim.Buffs.FireTurnStart(sim);
        Assert.That(chars.Select(c => c.SkillCounter).ToArray(), Is.EqualTo(new[] { 4, 2, 2, 0, 6 }),
            "每 6 回合再次触发");

        for (var turn = 7; turn <= 12; turn++)
        {
            sim.IncrementTurnsIntoWave();
            if (turn == 12)
                sim.Buffs.FireTurnStart(sim);
        }
        Assert.That(chars.Select(c => c.SkillCounter).ToArray(), Is.EqualTo(new[] { 6, 3, 3, 0, 9 }),
            "第 12 回合再次触发");
    }

    [Test]
    public void Passive_p4_ignores_50_percent_defense_and_grants_next_turn_extra_red_marble_when_count_reaches_100()
    {
        using var sim = BuildSim();
        var chars = sim.PlayerTeam.Characters;
        sim.Buffs.Apply(sim, Player(0), P4);

        Assert.That(chars[0].Asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseRatio), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(chars[1].Asc.GetCurrentValue(AttributeIds.NormalAttackIgnoreDefenseRatio), Is.Zero, "无视防御仅自身");

        sim.Marble.AddDestructionCount(99);
        sim.Buffs.FireMarbleSettled(sim, 0);
        Assert.That(chars.All(c => c.Buffs.Find(P4NextTurnRedBall) is null), Is.True, "Count 未达 100 不触发");

        sim.Marble.AddDestructionCount(1);
        sim.Buffs.FireMarbleSettled(sim, 0);
        foreach (var ch in chars)
        {
            Assert.That(ch.Buffs.Find(P4NextTurnRedBall), Is.Not.Null, "Count 达到 100 时己方全体获得下回合额外红弹珠");
            Assert.That(ch.Buffs.Find(P4NextTurnRedBall)!.RemainingTurns, Is.EqualTo(2));
            Assert.That(ch.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls), Is.EqualTo(1f).Within(0.001f));
        }

        // End of this turn: duration 2 -> 1, still active at the start of next turn's marble phase.
        sim.Buffs.FireTurnEnd(sim);
        foreach (var ch in chars)
        {
            Assert.That(ch.Buffs.Find(P4NextTurnRedBall)?.RemainingTurns, Is.EqualTo(1));
            Assert.That(ch.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls), Is.EqualTo(1f).Within(0.001f));
        }

        sim.Marble.BeginTurn(2, 2);
        sim.BeginMarblePhase();
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));
        Assert.That(sim.Marble.Queue.Items.Count(b => b.Color == MarbleColor.Red), Is.EqualTo(1),
            "下一回合弹珠阶段获得 1 颗额外红元素弹珠");

        // End of next turn: duration expires before the turn after next.
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(chars.All(c => c.Buffs.Find(P4NextTurnRedBall) is null), Is.True);
        Assert.That(chars.All(c => c.Asc.GetCurrentValue(AttributeIds.ExtraRedBalls) < 0.001f), Is.True);

        sim.TransitionTo(ECombatPhase.Player);
        sim.Marble.BeginTurn(3, 2);
        sim.BeginMarblePhase();
        Assert.That(sim.Marble.Queue.Items.Count(b => b.Color == MarbleColor.Red), Is.Zero,
            "再下一回合不再获得额外红元素弹珠");
    }

    private static void PlayCard(CombatSimulation sim, string cardId, params CombatTargetRef[] targets)
    {
        var character = sim.PlayerTeam.Characters[0];
        character.HandSlots[0].PlaceCard(cardId, $"rt-{cardId}");
        var result = sim.TryApply(new PlayCardCommand(0, 0, targets));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void SetPegs(CombatSimulation sim, MarbleColor color, int count)
    {
        sim.Marble.ResetBoard(
            Enumerable.Range(0, count)
                .Select(i => new MarblePegDefinition(
                    $"peg-{i}",
                    new MarbleVec(80f + (i % 5) * 60f, 100f + (i / 5) * 60f),
                    12f,
                    1,
                    color: color))
                .ToArray());
    }

    private static void SetRedPegs(CombatSimulation sim, int count) => SetPegs(sim, MarbleColor.Red, count);

    private static CombatSimulation BuildSim(
        float attack = 10f,
        float enemyMaxHp = 2000f,
        (EElement Element, ERace Race)[]? allies = null)
    {
        var def = BaseGameContent.Load().Characters[CharacterId];
        var characters = new List<CharacterBattleInstance>
        {
            CharacterBattleInstance.CreateForTests(
                CharacterId,
                DefaultAttributes(attack),
                skillCounterCap: 24,
                activeSkillChain: def.ActiveSkillChain,
                element: EElement.Red,
                race: ERace.Machine | ERace.Unknown,
                cSkillId: def.CSkillId),
        };
        var identities = allies ?? [(EElement.Blue, ERace.Human)];
        for (var i = 0; i < identities.Length; i++)
        {
            characters.Add(CharacterBattleInstance.CreateForTests(
                $"ally{i + 1}",
                DefaultAttributes(attack),
                skillCounterCap: 24,
                element: identities[i].Element,
                race: identities[i].Race));
        }
        foreach (var character in characters)
            character.RefillAvailableEnergy();

        var enemies = new[]
        {
            new EnemyUnit("e0", "slime", new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = enemyMaxHp,
                [AttributeIds.NormalAttackDamageDealtScale] = 0f,
            }),
        };
        return new CombatSimulation(
            new PlayerTeamState(characters.ToArray(), sharedMaxHp: 100),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261223);
    }

    private static Dictionary<string, float> DefaultAttributes(float attack) => new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = 50f,
        [AttributeIds.Attack] = attack,
        [AttributeIds.Damage] = 0f,
        [AttributeIds.NormalAttackDamageDealtScale] = 0f,
        [AttributeIds.MaxEnergy] = 10f,
        [AttributeIds.InitialEnergy] = 10f,
    };
}
