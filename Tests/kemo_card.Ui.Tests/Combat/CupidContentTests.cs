using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 丘比特（<c>cupid</c> · 蓝 · 辅助 · 神/天使）Phase 2 重做内容回归：
/// 主动技（16+200% 回复量群疗；仅自身 2 回合 CP 降槛 -2；己方全体 2 回合 C 伤 +50%，不再回能）、
/// C 技（6% 回复量 × C-Count 群疗；己方 1 回合蓝/神/天使 +floor(0.5 × C-Count) 回复量，无伤害）、
/// 4 张专属卡（爱之甘露 / 金矢祝福 / 铅矢止战 / 同心守护含 [祝福]）、
/// 4 条被动（P1 高费治疗+C-Count/零费充能、P2 主动技后随机蓝元素技能伤害+2 张降费、P3 波次与每 6 回合进度、P4 全队光环）。
/// </summary>
[TestFixture]
public sealed class CupidContentTests
{
    private const string CharacterId = "cupid";
    private const string ActiveSkillId = "cupid_discerning_love";
    private const string CSkillId = "cupid_c_skill";
    private const string LoveNectar = "cupid_love_nectar";
    private const string GoldenBlessing = "cupid_golden_blessing";
    private const string LeadenPeace = "cupid_leaden_peace";
    private const string UnitedGuard = "cupid_united_guard";
    private const string P1 = "cupid_passive_p1";
    private const string P2 = "cupid_passive_p2";
    private const string P3 = "cupid_passive_p3";
    private const string P4 = "cupid_passive_p4";
    private const string ZeroCostCard = "anubis_tomb_rite";

    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    private static readonly (EElement Element, ERace Race)[] DefaultIdentities =
    [
        (EElement.Blue, ERace.God | ERace.Angel),
        (EElement.Blue, ERace.Human),
        (EElement.Red, ERace.God),
        (EElement.Green, ERace.Angel),
    ];

    [Test]
    public void Definition_is_unblocked_with_expected_loadout_and_reworked_content_shapes()
    {
        var defs = BaseGameContent.Load();
        var store = BaseGameContent.ReadOnlyRegistry.Store;
        var character = defs.Characters[CharacterId];

        Assert.That(character.Disabled, Is.False, "丘比特 Phase 2 重做后应解除屏蔽");
        Assert.That(character.Element, Is.EqualTo(EElement.Blue));
        Assert.That(character.Role, Is.EqualTo(ERole.Support));
        Assert.That(character.Race, Is.EqualTo(ERace.God | ERace.Angel));

        Assert.That(
            character.ActiveSkillChain.Select(tier => (tier.SkillId, tier.Cooldown)).ToArray(),
            Is.EqualTo(new[] { (ActiveSkillId, 7) }));
        Assert.That(character.CSkillId, Is.EqualTo(CSkillId));
        Assert.That(
            character.Passives.Select(passive => (passive.BuffId, passive.RequiredStars)).ToArray(),
            Is.EqualTo(new[]
            {
                (P1, 1),
                (P3, 1),
                (P2, 2),
                (P4, 2),
            }));
        Assert.That(
            character.Cards,
            Is.EqualTo(new[] { LoveNectar, GoldenBlessing, LeadenPeace, UnitedGuard }));

        // Cards keep their ids, costs, targets and stats.
        Assert.That(defs.Cards[LoveNectar].Cost, Is.EqualTo(1));
        Assert.That(defs.Cards[GoldenBlessing].Cost, Is.EqualTo(1));
        Assert.That(defs.Cards[LeadenPeace].Cost, Is.EqualTo(2));
        Assert.That(defs.Cards[UnitedGuard].Cost, Is.EqualTo(3));
        foreach (var cardId in new[] { LoveNectar, GoldenBlessing, LeadenPeace, UnitedGuard })
        {
            var card = defs.Cards[cardId];
            Assert.That(card.IsExclusive, Is.True, $"{cardId} 应为专属卡");
            Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive), $"{cardId} 稀有度应为 Exclusive");
            Assert.That(card.Stats, Is.Not.Null, $"{cardId} 缺少 stats");
        }

        // Active skill: explicit Ally/Team target, active tag, heal + self CP buff + ally C-skill aura.
        var active = store.Skills[ActiveSkillId];
        Assert.That(active.Tags, Does.Contain("active"));
        Assert.That(active.TargetOverride, Is.Not.Null);
        Assert.That(active.TargetOverride!.Side, Is.EqualTo(ETargetSide.Ally));
        Assert.That(active.TargetOverride.Scope, Is.EqualTo(ETargetScope.Team));
        Assert.That(active.TargetOverride.TargetCount, Is.EqualTo(1));
        Assert.That(
            active.EffectRefs.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "cupid_act_heal", "cupid_act_cp_buff", "cupid_act_aura" }));
        Assert.That(active.EffectRefs.Any(reference => reference.EffectId == "cupid_act_energy"), Is.False,
            "主动技不再附带回能效果");

        // C-skill: no damage payload; heal + conditional HealPower buff only.
        var cSkill = store.Skills[CSkillId];
        Assert.That(cSkill.Tags, Does.Contain("c_skill"));
        Assert.That(cSkill.TargetOverride, Is.Not.Null);
        Assert.That(cSkill.TargetOverride!.Side, Is.EqualTo(ETargetSide.Ally));
        Assert.That(cSkill.TargetOverride.Scope, Is.EqualTo(ETargetScope.Team));
        Assert.That(cSkill.TargetOverride.TargetCount, Is.EqualTo(1));
        Assert.That(
            cSkill.EffectRefs.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "cupid_c_heal", "cupid_c_buff" }));
        Assert.That(cSkill.EffectRefs.Any(reference => reference.EffectId == "cupid_c_dmg"), Is.False,
            "C 技旧伤害效果 cupid_c_dmg 已移除");
        Assert.That(store.Effects["cupid_c_heal"].Kind, Is.EqualTo(EEffectKind.Heal));
        Assert.That(store.Effects["cupid_c_buff"].Kind, Is.EqualTo(EEffectKind.ApplyBuff));
        Assert.That(ContentParameters.ReadFloat(store.Effects["cupid_c_heal"].Params!, "amount", -1f), Is.EqualTo(0f));
        Assert.That(ContentParameters.ReadFloat(store.Effects["cupid_c_heal"].Params!, "healPowerScale", -1f), Is.EqualTo(0f));
        Assert.That(ContentParameters.ReadFloat(store.Effects["cupid_c_heal"].Params!, "perCCountHealPowerScale", 0f),
            Is.EqualTo(0.06f).Within(0.0001f));
        Assert.That(store.Effects["cupid_c_buff"].Params!["buffId"].ToString(), Is.EqualTo("cupid_c_starlight"));
        Assert.That(ContentParameters.ReadFloat(store.Effects["cupid_c_buff"].Params!, "setByCallerPerCCount", 0f),
            Is.EqualTo(0.5f).Within(0.0001f));
        Assert.That(store.Effects["cupid_c_buff"].Params!["setByCallerFloor"].ToString(), Is.EqualTo("True"));

        var starlight = store.Buffs["cupid_c_starlight"];
        Assert.That(starlight.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(starlight.Duration, Is.EqualTo(1));
        Assert.That(starlight.StackRule, Is.EqualTo(EBuffStackRule.Replace));
        Assert.That(starlight.Modifiers.Single().AttributeId, Is.EqualTo(AttributeIds.HealPower));
        Assert.That(starlight.Modifiers.Single().Magnitude.Kind, Is.EqualTo(EMagnitudeKind.SetByCaller));
        Assert.That(starlight.Modifiers.Single().Magnitude.CallerName, Is.EqualTo("Amount"));
        Assert.That(starlight.Conditions.Single().Kind, Is.EqualTo("IdentityMatch"));

        // Active skill buffs.
        var cpThreshold = store.Buffs["cupid_cp_threshold_down"];
        Assert.That(cpThreshold.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(cpThreshold.Duration, Is.EqualTo(2));
        Assert.That(cpThreshold.StackRule, Is.EqualTo(EBuffStackRule.Replace));
        Assert.That(cpThreshold.Modifiers.Single().AttributeId, Is.EqualTo(AttributeIds.CpThresholdOffset));
        Assert.That(cpThreshold.Modifiers.Single().Magnitude.Scalar, Is.EqualTo(-2f).Within(0.001f));

        var loveAura = store.Buffs["cupid_love_aura"];
        Assert.That(loveAura.Duration, Is.EqualTo(2));
        Assert.That(loveAura.Modifiers.Select(modifier => modifier.AttributeId).ToArray(),
            Is.EqualTo(new[] { AttributeIds.CSkillPowerScale }),
            "旧 SkillDamageDealtScale 已移除");
        Assert.That(loveAura.Modifiers.Single().Magnitude.Scalar, Is.EqualTo(0.5f).Within(0.001f));

        // Card damage reduction debuff.
        var peace = store.Buffs["cupid_peace"];
        Assert.That(peace.StackRule, Is.EqualTo(EBuffStackRule.Replace));
        Assert.That(peace.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(peace.Duration, Is.EqualTo(2));
        Assert.That(peace.Modifiers.Single().AttributeId, Is.EqualTo(AttributeIds.DamageDealtScale));
        Assert.That(peace.Modifiers.Single().Magnitude.Scalar, Is.EqualTo(-0.25f).Within(0.001f));
        Assert.That(peace.EffectiveTags, Does.Contain("debuff"));

        // Passives: self scope, permanent, replace, passive + undispellable tags.
        foreach (var buffId in new[] { P1, P2, P3, P4 })
        {
            var buff = store.Buffs[buffId];
            Assert.That(buff.ApplyScope, Is.EqualTo(EBuffApplyScope.Self), $"{buffId} 必须为默认 Self 作用域");
            Assert.That(buff.DurationType, Is.EqualTo(EBuffDurationType.Permanent));
            Assert.That(buff.StackRule, Is.EqualTo(EBuffStackRule.Replace));
            Assert.That(buff.Tags, Does.Contain(BuiltinBuffTags.Passive));
            Assert.That(buff.Tags, Does.Contain(BuiltinBuffTags.Undispellable));
        }

        // P1 hooks & effect conditions.
        var p1 = store.Buffs[P1];
        Assert.That(
            p1.Hooks.OnAnyAllyCardSettled.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "cupid_p1_high_heal", "cupid_p1_high_cp", "cupid_p1_zero_charge" }));
        Assert.That(store.Effects["cupid_p1_high_heal"].Conditions.Single().Kind,
            Is.EqualTo("PlayedCardCostAtLeast"));
        Assert.That(ContentParameters.ReadInt(store.Effects["cupid_p1_high_heal"].Conditions.Single().Params!, "cost", -1),
            Is.EqualTo(3));
        Assert.That(store.Effects["cupid_p1_high_cp"].Conditions.Single().Kind,
            Is.EqualTo("PlayedCardCostAtLeast"));
        Assert.That(ContentParameters.ReadInt(store.Effects["cupid_p1_high_cp"].Conditions.Single().Params!, "cost", -1),
            Is.EqualTo(3));
        Assert.That(store.Effects["cupid_p1_zero_charge"].Conditions.Single().Kind,
            Is.EqualTo("PlayedCardCostAtMost"));
        Assert.That(ContentParameters.ReadInt(store.Effects["cupid_p1_zero_charge"].Conditions.Single().Params!, "cost", -99),
            Is.EqualTo(0));
        Assert.That(store.Effects["cupid_p1_high_heal"].Kind, Is.EqualTo(EEffectKind.Heal));
        Assert.That(store.Effects["cupid_p1_high_cp"].Kind, Is.EqualTo(EEffectKind.GainResource));
        Assert.That(store.Effects["cupid_p1_zero_charge"].Kind, Is.EqualTo(EEffectKind.GainResource));

        // P2 hooks, GE & discount.
        var p2 = store.Buffs[P2];
        Assert.That(
            p2.Hooks.OnAnyAllyActiveSkillCast.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "cupid_p2_bolt", "cupid_p2_discount" }));
        var bolt = store.Effects["cupid_p2_bolt"];
        Assert.That(bolt.Kind, Is.EqualTo(EEffectKind.Damage));
        Assert.That(bolt.Params!["damageGameplayEffectId"].ToString(), Is.EqualTo("blue_hp_damage"));
        Assert.That(ContentParameters.ReadInt(bolt.Params!, "amount", 0), Is.EqualTo(16));
        Assert.That(ContentParameters.ReadFloat(bolt.Params!, "attackScale", 0f), Is.EqualTo(2f).Within(0.0001f));
        Assert.That(bolt.Params!["category"].ToString(), Is.EqualTo("Skill"));
        var discount = store.Effects["cupid_p2_discount"];
        Assert.That(discount.Kind, Is.EqualTo(EEffectKind.ModifyCardCost));
        Assert.That(ContentParameters.ReadInt(discount.Params!, "count", 0), Is.EqualTo(2));
        Assert.That(ContentParameters.ReadInt(discount.Params!, "delta", 0), Is.EqualTo(-2));
        Assert.That(discount.Params!["scope"].ToString(), Is.EqualTo("handrandom"));

        // P3: wave start + every 6 turns, 4 stacking gain_skill_counter entries.
        var p3 = store.Buffs[P3];
        Assert.That(p3.Hooks.OnTurnStart, Has.Count.EqualTo(4));
        Assert.That(p3.Hooks.OnTurnStart.All(reference =>
            reference.EffectId == "gain_skill_counter" &&
            ContentParameters.ReadInt(reference.Params!, "turnInterval", 0) == 6), Is.True);
        Assert.That(p3.Hooks.OnWaveStart, Has.Count.EqualTo(4));
        Assert.That(p3.Hooks.OnWaveStart.All(reference => reference.EffectId == "gain_skill_counter"), Is.True);

        // P4: onApply aura to all allies; old onCSkillSettled heal hook removed.
        var p4 = store.Buffs[P4];
        Assert.That(p4.Hooks.OnApply.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "cupid_p4_apply_aura" }));
        Assert.That(p4.Hooks.OnCSkillSettled, Is.Empty);
        var p4Aura = store.Buffs["cupid_p4_aura"];
        Assert.That(p4Aura.DurationType, Is.EqualTo(EBuffDurationType.Permanent));
        Assert.That(p4Aura.StackRule, Is.EqualTo(EBuffStackRule.Replace));
        Assert.That(
            p4Aura.Modifiers.Select(modifier => (modifier.AttributeId, modifier.Magnitude.Scalar)).ToArray(),
            Is.EqualTo(new[]
            {
                (AttributeIds.Attack, 6f),
                (AttributeIds.HealPower, 6f),
                (AttributeIds.CSkillPowerScale, 0.5f),
            }));

        // Obsolete Cupid rows are gone.
        Assert.That(store.TryGetEffect("cupid_c_dmg", out _), Is.False);
        Assert.That(store.TryGetEffect("cupid_act_energy", out _), Is.False);
        Assert.That(store.TryGetSkillAction("cupid_gb_inflate_card", out _), Is.False);
        Assert.That(store.TryGetBuff("cupid_p1_cp_reduce", out _), Is.False);

        // Golden Blessing uses two GainResource actions (energy + conditional skill counter).
        Assert.That(
            store.Skills[GoldenBlessing].ActionRefs.Select(reference => reference.ActionId).ToArray(),
            Is.EqualTo(new[] { "cupid_gb_energy", "cupid_gb_charge" }));
        Assert.That(store.SkillActions["cupid_gb_energy"].Kind, Is.EqualTo(ESkillActionKind.GainResource));
        Assert.That(store.SkillActions["cupid_gb_charge"].Kind, Is.EqualTo(ESkillActionKind.GainResource));
    }

    [Test]
    public void Active_heals_team_applies_self_only_cp_threshold_and_all_ally_c_skill_aura()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        var c0 = sim.PlayerTeam.Characters[0];
        var energiesBefore = sim.PlayerTeam.Characters.Select(character => character.AvailableEnergy).ToArray();

        CastActive(sim);

        // 16 + 200% * 6 = 28.
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(528f).Within(0.01f));
        Assert.That(sim.PlayerTeam.Characters.Select(character => character.AvailableEnergy),
            Is.EqualTo(energiesBefore), "主动技不再为全队回能");

        // Self-only 2-turn CpThresholdOffset -2. SyncMarbleThresholds sums across the whole party,
        // so applying it to all allies would wrongly yield -8.
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.CpThresholdOffset), Is.EqualTo(-2f).Within(0.001f));
        Assert.That(sim.PlayerTeam.Characters.Skip(1).All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.CpThresholdOffset)) < 0.001f), Is.True,
            "CP 降槛仅作用于丘比特自身");
        Assert.That(c0.Buffs.Find("cupid_cp_threshold_down")?.RemainingTurns, Is.EqualTo(2));
        Assert.That(sim.PlayerTeam.Characters.Skip(1).All(character =>
            character.Buffs.Find("cupid_cp_threshold_down") is null), Is.True);
        sim.SyncMarbleThresholds();
        Assert.That(sim.Marble.CpThresholdOffset, Is.EqualTo(-2),
            "全队求和后抛物阈值偏移只能为 -2，不能按队伍人数翻倍");

        // All allies 2 turns CSkillPowerScale +0.5; old SkillDamageDealtScale removed.
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.CSkillPowerScale) - 0.5f) < 0.001f), Is.True);
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.SkillDamageDealtScale)) < 0.001f), Is.True,
            "旧 SkillDamageDealtScale +0.3 已移除");
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            character.Buffs.Find("cupid_love_aura")?.RemainingTurns == 2), Is.True);

        // Both buffs last exactly 2 turns.
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(c0.Buffs.Find("cupid_cp_threshold_down")?.RemainingTurns, Is.EqualTo(1));
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            character.Buffs.Find("cupid_love_aura")?.RemainingTurns == 1), Is.True);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(c0.Buffs.Find("cupid_cp_threshold_down"), Is.Null);
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            character.Buffs.Find("cupid_love_aura") is null), Is.True);
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.CpThresholdOffset), Is.EqualTo(0f).Within(0.001f));
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.CSkillPowerScale)) < 0.001f), Is.True);
    }

    [TestCase(1, 0, 0.36f)]
    [TestCase(10, 5, 3.6f)]
    [TestCase(11, 5, 3.96f)]
    [TestCase(20, 10, 7.2f)]
    public void C_skill_heals_team_by_six_percent_heal_power_per_c_count_and_buffs_matching_allies(
        int cCount,
        int expectedHealPowerBonus,
        float expectedTeamHeal)
    {
        var identities = new[]
        {
            (EElement.Blue, ERace.God | ERace.Angel),
            (EElement.Blue, ERace.Human),
            (EElement.Red, ERace.God),
            (EElement.Green, ERace.Angel),
            (EElement.Green, ERace.Human),
        };
        using var sim = NewSimulation(identities: identities);
        sim.PlayerTeam.ApplySharedDamage(500);
        var enemyHpBefore = sim.EnemyTeam.Enemies.Select(enemy => enemy.CurrentHpExact).ToArray();

        sim.Marble.AddCCount(0, cCount);
        sim.NormalAttacks.SettleMarblePhase(sim);

        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500f + expectedTeamHeal).Within(0.01f),
            "6% * 回复量 6 * C-Count");

        for (var i = 0; i < 4; i++)
        {
            var character = sim.PlayerTeam.Characters[i];
            Assert.That(character.Asc.GetCurrentValue(AttributeIds.HealPower),
                Is.EqualTo(6f + expectedHealPowerBonus).Within(0.001f),
                $"第 {i} 名角色通过 Blue/God/Angel 任一身份获得 +floor(0.5 * {cCount}) 回复量");
            var buff = character.Buffs.Find("cupid_c_starlight");
            Assert.That(buff, Is.Not.Null);
            Assert.That(buff!.IsDormant, Is.False);
            Assert.That(buff.RemainingTurns, Is.EqualTo(1));
        }

        var nonMatching = sim.PlayerTeam.Characters[4];
        Assert.That(nonMatching.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(6f).Within(0.001f),
            "Green Human 不匹配任何身份，不获得回复量");
        var nonMatchingBuff = nonMatching.Buffs.Find("cupid_c_starlight");
        Assert.That(nonMatchingBuff?.IsDormant ?? true, Is.True, "不匹配身份的 C 技增益处于休眠状态");

        Assert.That(sim.EnemyTeam.Enemies.Select(enemy => enemy.CurrentHpExact), Is.EqualTo(enemyHpBefore),
            "C 技不再造成任何伤害");
        Assert.That(sim.Marble.GetCCount(0), Is.Zero, "回合结束 C 技结算后清空该角色的 C-Count");
    }

    [Test]
    public void Active_c_skill_power_aura_amplifies_c_skill_heal_but_not_the_c_buff_amount()
    {
        using var sim = NewSimulation();
        sim.PlayerTeam.ApplySharedDamage(500);
        CastActive(sim);
        var hpAfterActive = sim.PlayerTeam.SharedHpExact;
        Assert.That(hpAfterActive, Is.EqualTo(528f).Within(0.01f));

        sim.Marble.AddCCount(0, 10);
        sim.NormalAttacks.SettleMarblePhase(sim);

        // C heal = 6% * 6 * 10 = 3.6, amplified by C-skill power 1 + 0.5 = 5.4.
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(hpAfterActive + 5.4f).Within(0.01f));
        // C buff is floor(0.5 * 10) = +5 HealPower, independent of C-skill power scale.
        Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.HealPower),
            Is.EqualTo(11f).Within(0.001f));
    }

    [Test]
    public void Love_nectar_heals_team_and_discounts_one_random_card_until_played()
    {
        using var sim = NewSimulation([LoveNectar, UnitedGuard]);
        sim.PlayerTeam.ApplySharedDamage(500);
        var energyBefore = sim.PlayerTeam.Characters[0].AvailableEnergy;

        Play(sim, LoveNectar);

        // 4 + 50% * 6 = 7.
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(507f).Within(0.01f));
        Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy, Is.EqualTo(energyBefore - 1));
        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield)) < 0.01f), Is.True,
            "旧额外护盾效果已移除");
        Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(2), "3 费 - 1");

        // Discount survives the turn boundary until the card is played.
        sim.RollTurnLedgers();
        Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(2), "直至打出前持续生效");
        var energyBeforeSecondCard = sim.PlayerTeam.Characters[0].AvailableEnergy;
        Play(sim, UnitedGuard);
        Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy,
            Is.EqualTo(energyBeforeSecondCard - 2), "打出时按折后费用结算");
    }

    [Test]
    public void Golden_blessing_grants_allies_energy_and_god_angel_skill_progress_without_inflating_cost()
    {
        using var sim = NewSimulation([GoldenBlessing, LoveNectar]);
        var energyBefore = sim.PlayerTeam.Characters.Select(character => character.AvailableEnergy).ToArray();
        var currentEnergyBefore = sim.PlayerTeam.Characters.Select(character => character.CurrentEnergy).ToArray();
        var loveNectarCostBefore = CostOf(sim, LoveNectar);

        Play(sim, GoldenBlessing);

        // Caster spends 1 to play then gains 1 available energy; the other three gain 1.
        Assert.That(sim.PlayerTeam.Characters.Select(character => character.AvailableEnergy),
            Is.EqualTo(new[] { energyBefore[0], energyBefore[1] + 1, energyBefore[2] + 1, energyBefore[3] + 1 }));
        Assert.That(sim.PlayerTeam.Characters.Select(character => character.CurrentEnergy),
            Is.EqualTo(currentEnergyBefore), "临时能量不改变每回合能量额度");
        Assert.That(Counters(sim), Is.EqualTo(new[] { 1, 0, 1, 1 }),
            "神/天使角色（丘比特、Red God、Green Angel）技能进度 +1");
        Assert.That(CostOf(sim, LoveNectar), Is.EqualTo(loveNectarCostBefore),
            "旧金矢祝福加费效果已移除");
    }

    [Test]
    public void Leaden_peace_weakens_all_enemies_for_two_turns_and_inflates_one_card_for_the_turn()
    {
        using var sim = NewSimulation([LeadenPeace, UnitedGuard], enemyCount: 2);
        var energyBefore = sim.PlayerTeam.Characters[0].AvailableEnergy;
        var blueBallsBefore = sim.Marble.Queue.Items.Count(ball => ball.Color == MarbleColor.Blue);

        Play(sim, LeadenPeace);

        Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy, Is.EqualTo(energyBefore - 2));
        foreach (var enemy in sim.EnemyTeam.Enemies)
        {
            var peace = enemy.Buffs.Find("cupid_peace");
            Assert.That(peace, Is.Not.Null);
            Assert.That(peace!.RemainingTurns, Is.EqualTo(2));
            Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.DamageDealtScale),
                Is.EqualTo(-0.25f).Within(0.001f), "敌方造成伤害 -25%");
            Assert.That(enemy.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(80f).Within(0.01f),
                "旧攻击力 -10 效果已移除");
        }

        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield)) < 0.01f), Is.True, "旧护盾效果已移除");
        Assert.That(sim.Marble.Queue.Items.Count(ball => ball.Color == MarbleColor.Blue),
            Is.EqualTo(blueBallsBefore), "旧额外蓝弹珠效果已移除");

        Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(4), "3 费 + 1");
        sim.RollTurnLedgers();
        Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(3), "加费在本回合结束时失效");

        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.EnemyTeam.Enemies.All(enemy =>
            enemy.Buffs.Find("cupid_peace")?.RemainingTurns == 1), Is.True);
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(sim.EnemyTeam.Enemies.All(enemy =>
            enemy.Buffs.Find("cupid_peace") is null), Is.True);
        Assert.That(sim.EnemyTeam.Enemies.All(enemy =>
            Math.Abs(enemy.Asc.GetCurrentValue(AttributeIds.DamageDealtScale)) < 0.001f), Is.True);
    }

    [Test]
    public void United_guard_heals_team_with_blessing_at_four_paid_cost_and_no_longer_shields_or_charges()
    {
        // Base cost 3: no blessing -> 16 + 200% * 6 = 28.
        using (var sim = NewSimulation([UnitedGuard]))
        {
            sim.PlayerTeam.ApplySharedDamage(500);
            Play(sim, UnitedGuard);

            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(528f).Within(0.01f));
            Assert.That(sim.PlayerTeam.Characters.All(character =>
                Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield)) < 0.01f), Is.True, "旧护盾已移除");
            Assert.That(Counters(sim), Is.EqualTo(new[] { 0, 0, 0, 0 }), "旧技能进度补偿已移除");
            Assert.That(Enumerable.Range(0, 4).All(slot => sim.Marble.GetCCount(slot) == 0), Is.True,
                "旧 C-Count 补偿已移除");
        }

        // Inflated to 4 by Leaden Peace -> blessing doubles healing: (16 + 12) * 2 = 56.
        using (var sim = NewSimulation([LeadenPeace, UnitedGuard]))
        {
            sim.PlayerTeam.ApplySharedDamage(500);
            Play(sim, LeadenPeace);
            Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(4));

            var energyBefore = sim.PlayerTeam.Characters[0].AvailableEnergy;
            Play(sim, UnitedGuard);

            Assert.That(sim.PlayerTeam.Characters[0].AvailableEnergy, Is.EqualTo(energyBefore - 4));
            Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(556f).Within(0.01f), "[祝福] 4 费使治疗翻倍");
            Assert.That(sim.PlayerTeam.Characters.All(character =>
                Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Shield)) < 0.01f), Is.True);
            Assert.That(Counters(sim), Is.EqualTo(new[] { 0, 0, 0, 0 }));
            Assert.That(Enumerable.Range(0, 4).All(slot => sim.Marble.GetCCount(slot) == 0), Is.True);
        }
    }

    [Test]
    public void Passive_p1_high_cost_cards_heal_team_and_grant_self_c_count()
    {
        using var sim = NewSimulation([UnitedGuard, LoveNectar]);
        sim.Buffs.Apply(sim, Player(), P1);
        sim.PlayerTeam.ApplySharedDamage(500);

        // 3-cost United Guard: card heal 28 + passive heal 4 + 50% * 6 = 7; self +10 C-Count.
        Play(sim, UnitedGuard);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(535f).Within(0.01f));
        Assert.That(sim.Marble.GetCCount(0), Is.EqualTo(10));
        Assert.That(Enumerable.Range(1, 3).All(slot => sim.Marble.GetCCount(slot) == 0), Is.True,
            "P1 C-Count 只给丘比特自身");

        // 1-cost Nectar: card heal 7 only; passive does not trigger.
        Play(sim, LoveNectar);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(542f).Within(0.01f));
        Assert.That(sim.Marble.GetCCount(0), Is.EqualTo(10));
    }

    [Test]
    public void Passive_p1_zero_cost_card_grants_all_allies_skill_progress_once_per_turn()
    {
        var identities = new[]
        {
            (EElement.Blue, ERace.God | ERace.Angel),
            (EElement.Blue, ERace.Human),
            (EElement.Red, ERace.Human),
            (EElement.Green, ERace.Human),
        };
        using var sim = NewSimulation([ZeroCostCard, ZeroCostCard], identities: identities);
        sim.Buffs.Apply(sim, Player(), P1);

        // Anubis Tomb Rite (0 cost): self +2 skill counter from its own skill; P1 adds +1 to all allies.
        Play(sim, ZeroCostCard);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 3, 1, 1, 1 }),
            "0 费卡首次打出：己方全体技能进度 +1（与卡牌自身 +2 叠加）");
        Assert.That(sim.Marble.GetCCount(0), Is.Zero, "0 费不触发 P1 C-Count");
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(1000f).Within(0.01f), "0 费不触发 P1 治疗");

        // Same turn second 0-cost card: oncePerTurn blocks P1's allied +1.
        Play(sim, ZeroCostCard);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 5, 1, 1, 1 }),
            "每回合仅首次 0 费及以下卡牌触发一次");
    }

    [Test]
    public void Passive_p1_reacts_to_any_ally_card_settled_with_paid_cost_conditions()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), P1);
        sim.PlayerTeam.ApplySharedDamage(500);

        sim.SetCurrentCardPaidCost(0);
        sim.Buffs.FireAnyAllyCardSettled(sim, 1);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 1, 1, 1, 1 }));
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500f).Within(0.01f));

        // oncePerTurn blocks the second zero-cost event in the same turn.
        sim.Buffs.FireAnyAllyCardSettled(sim, 2);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 1, 1, 1, 1 }));

        // Any ally settling a 3-cost card: team heal 7 and Cupid self +10 C-Count.
        sim.SetCurrentCardPaidCost(3);
        sim.Buffs.FireAnyAllyCardSettled(sim, 2);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(507f).Within(0.01f));
        Assert.That(sim.Marble.GetCCount(0), Is.EqualTo(10));
        Assert.That(Enumerable.Range(1, 3).All(slot => sim.Marble.GetCCount(slot) == 0), Is.True);
    }

    [Test]
    public void Passive_p2_once_per_turn_deals_blue_skill_damage_and_discounts_two_cards_for_the_turn()
    {
        using var sim = NewSimulation([UnitedGuard, LoveNectar], enemyCount: 1);
        sim.Buffs.Apply(sim, Player(), P2);
        var enemy = sim.EnemyTeam.Enemies[0];

        // First active cast: 16 + 200% * 6 = 28 skill damage; both hand cards get -2 cost this turn.
        CastActive(sim);
        Assert.That(enemy.CurrentHpExact, Is.EqualTo(1000f - 28f).Within(0.01f));
        Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(1), "3 费 - 2");
        Assert.That(CostOf(sim, LoveNectar), Is.EqualTo(0), "1 费 - 2 下限 0");

        // Second active cast in the same turn: oncePerTurn blocks both damage and discount.
        CastActive(sim);
        Assert.That(enemy.CurrentHpExact, Is.EqualTo(1000f - 28f).Within(0.01f));
        Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(1));
        Assert.That(CostOf(sim, LoveNectar), Is.EqualTo(0));

        // Cost discount expires at turn end.
        sim.RollTurnLedgers();
        Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(3));
        Assert.That(CostOf(sim, LoveNectar), Is.EqualTo(1));

        // New turn resets the once-per-turn gate.
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        CastActive(sim);
        Assert.That(enemy.CurrentHpExact, Is.EqualTo(1000f - 56f).Within(0.01f));
        Assert.That(CostOf(sim, UnitedGuard), Is.EqualTo(1));
        Assert.That(CostOf(sim, LoveNectar), Is.EqualTo(0));
    }

    [Test]
    public void Passive_p2_bolt_scales_with_live_heal_power_and_p4_aura_raises_it()
    {
        using var sim = NewSimulation(enemyCount: 1);
        sim.Buffs.Apply(sim, Player(), P4);
        sim.Buffs.Apply(sim, Player(), P2);
        var enemy = sim.EnemyTeam.Enemies[0];
        var c0 = sim.PlayerTeam.Characters[0];
        Assert.That(c0.Asc.GetCurrentValue(AttributeIds.HealPower), Is.EqualTo(12f).Within(0.001f));

        CastActive(sim);

        // 16 + 200% * 12 = 40; P4's CSkillPowerScale does not apply to Skill-category damage.
        Assert.That(enemy.CurrentHpExact, Is.EqualTo(1000f - 40f).Within(0.01f));
    }

    [Test]
    public void Passive_p3_grants_wave_start_and_every_six_turns_stacking_by_identity()
    {
        var identities = new[]
        {
            (EElement.Blue, ERace.God | ERace.Angel),
            (EElement.Blue, ERace.God),
            (EElement.Red, ERace.Human),
            (EElement.Green, ERace.Angel),
        };
        using var sim = NewSimulation(identities: identities);
        sim.Buffs.Apply(sim, Player(), P3);

        // Wave start: self +2; Blue+God ally stacks Blue +1 and God +1; Human none; Angel +1.
        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 0, 1 }));

        for (var turn = 1; turn < 6; turn++)
        {
            sim.IncrementTurnsIntoWave();
            sim.Buffs.FireTurnStart(sim, expireBoundary: false);
            Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 0, 1 }),
                $"TurnsIntoWave={sim.TurnsIntoWave} 不是 6 的倍数，不应触发");
        }

        sim.IncrementTurnsIntoWave(); // TurnsIntoWave == 6
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 4, 4, 0, 2 }), "第 6 回合再次触发");

        for (var turn = 7; turn < 12; turn++)
        {
            sim.IncrementTurnsIntoWave();
            sim.Buffs.FireTurnStart(sim, expireBoundary: false);
            Assert.That(Counters(sim), Is.EqualTo(new[] { 4, 4, 0, 2 }));
        }

        sim.IncrementTurnsIntoWave(); // TurnsIntoWave == 12
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 6, 6, 0, 3 }), "第 12 回合再次触发");
    }

    [Test]
    public void Passive_p4_applies_permanent_aura_to_all_allies_and_old_c_skill_heal_is_gone()
    {
        using var sim = NewSimulation();
        sim.Buffs.Apply(sim, Player(), P4);

        Assert.That(sim.PlayerTeam.Characters.All(character =>
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.Attack) - 26f) < 0.01f &&
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.HealPower) - 12f) < 0.01f &&
            Math.Abs(character.Asc.GetCurrentValue(AttributeIds.CSkillPowerScale) - 0.5f) < 0.001f), Is.True,
            "己方全体 +6 攻击、+6 回复量、C 伤 +50%");
        Assert.That(sim.PlayerTeam.Characters.All(character =>
        {
            var aura = character.Buffs.Find("cupid_p4_aura");
            return aura is not null && aura.RemainingTurns is null && aura.Stacks == 1;
        }), Is.True, "光环为永久 Replace 效果且每人仅一份");
        Assert.That(sim.PlayerTeam.Characters.Skip(1).All(character =>
            character.Buffs.Find(P4) is null), Is.True, "被动本体只挂在丘比特自身");

        sim.PlayerTeam.ApplySharedDamage(500);
        sim.Buffs.FireCSkillSettled(sim, 0);
        Assert.That(sim.PlayerTeam.SharedHpExact, Is.EqualTo(500f).Within(0.01f),
            "旧 onCSkillSettled 治疗钩子已移除");
    }

    private static CombatSimulation NewSimulation(
        string[]? cards = null,
        (EElement Element, ERace Race)[]? identities = null,
        int enemyCount = 2)
    {
        var def = BaseGameContent.Load().Characters[CharacterId];
        var party = identities ?? DefaultIdentities;
        var characters = party.Select((identity, index) => CharacterBattleInstance.CreateForTests(
            index == 0 ? CharacterId : $"ally{index}",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 250,
                [AttributeIds.Attack] = 20,
                [AttributeIds.HealPower] = 6,
                [AttributeIds.Damage] = 0,
                [AttributeIds.NormalAttackDamageDealtScale] = -1,
                [AttributeIds.MaxEnergy] = 10,
                [AttributeIds.InitialEnergy] = 10,
            },
            drawPile: index == 0
                ? cards?.Reverse().Select((id, number) => new CardRuntimeEntry(id, $"card-{number}"))
                : null,
            skillCounterCap: 20,
            activeSkillChain: index == 0 ? def.ActiveSkillChain : null,
            element: identity.Element,
            race: identity.Race,
            cSkillId: index == 0 ? def.CSkillId : "")).ToArray();
        characters[0].DrawCards(cards?.Length ?? 0);
        foreach (var character in characters)
            character.RefillAvailableEnergy();

        var enemies = Enumerable.Range(0, enemyCount).Select(index => new EnemyUnit(
            $"e{index}",
            "slime",
            new Dictionary<string, float>
            {
                [AttributeIds.MaxHealth] = 1000f,
                [AttributeIds.Attack] = 80f,
            })).ToArray();

        return new CombatSimulation(
            new PlayerTeamState(characters, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261223);
    }

    private static void CastActive(CombatSimulation sim, int characterIndex = 0)
    {
        var character = sim.PlayerTeam.Characters[characterIndex];
        character.GainSkillCounter(7);
        var result = sim.TryApply(new CastActiveSkillCommand(characterIndex, []));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static void Play(CombatSimulation sim, string cardId, params CombatTargetRef[] targets)
    {
        var character = sim.PlayerTeam.Characters[0];
        var slot = character.HandSlots.First(handSlot => !handSlot.IsEmpty && handSlot.CardId == cardId);
        var result = sim.TryApply(new PlayCardCommand(0, slot.SlotIndex, targets, slot.RuntimeInstanceId));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static int CostOf(CombatSimulation sim, string cardId)
    {
        var character = sim.PlayerTeam.Characters[0];
        var slot = character.HandSlots.First(handSlot => !handSlot.IsEmpty && handSlot.CardId == cardId);
        return CardCostCalculator.Compute(sim, 0, slot, sim.Definitions.Store.Cards[cardId]);
    }

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();
}
