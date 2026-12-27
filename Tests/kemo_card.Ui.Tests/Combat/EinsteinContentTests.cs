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
/// 爱因斯坦（<c>einstein</c> · 黄 · 攻击 · 人类/学术）Phase 2 重做内容回归：
/// 两档主动技（弃 2 抽 2 / 弃 3 抽 3 + 光电充能撞钉）、C 技（10% 攻击 × C-Count，计入卡牌类别）、
/// 4 张专属卡（质能方程 / 受激辐射 [跃迁] / 相对论 / 光电效应）、
/// 4 条被动（弃牌叠攻+三牌抽 1 / 充能撞钉下回合回能抽牌 / 波次与每 6 回合充能 / 卡牌增伤+撞钉充能计数）。
/// </summary>
[TestFixture]
public sealed class EinsteinContentTests
{
    private const string CharacterId = "einstein";
    private const string ActiveT1 = "einstein_myriad_grace";
    private const string ActiveT2 = "einstein_charge_one";
    private const string CSkillId = "einstein_c_skill";

    private const string MassEnergy = "einstein_mass_energy";
    private const string Condensate = "einstein_condensate";
    private const string Relativity = "einstein_relativity";
    private const string Photoelectric = "einstein_photoelectric";

    private const string P1 = "einstein_passive_p1";
    private const string P2 = "einstein_passive_p2";
    private const string P3 = "einstein_passive_p3";
    private const string P4 = "einstein_passive_p4";

    private const string AtkStackBuff = "einstein_p4_atk_stack";
    private const string PhotoelectricPegEffect = "einstein_peg_photoelectric";
    private const string PermPegNextBuff = "einstein_perm_peg_next";
    private const string NextTurnEnergyBuff = "einstein_next_turn_energy";
    private const string PegCardBuff = "einstein_peg_card_buff";
    private const string RelativityBuff = "einstein_relativity_buff";

    private static CombatTargetRef Player(int index = 0) => new(ECombatSide.Player, index);
    private static CombatTargetRef Enemy(int index = 0) => new(ECombatSide.Enemy, index);

    // 0: 爱因斯坦（黄 / 人类|学术）
    // 1: 黄 / 人类        -> P3 命中 黄 +1、人类 +1
    // 2: 绿 / 人类        -> P3 命中 人类 +1
    // 3: 红 / 动物        -> P3 不命中
    private static readonly (EElement Element, ERace Race)[] Identities =
    [
        (EElement.Yellow, ERace.Human | ERace.Academic),
        (EElement.Yellow, ERace.Human),
        (EElement.Green, ERace.Human),
        (EElement.Red, ERace.Animal),
    ];

    #region 定义与配置

    [Test]
    public void Definition_is_unblocked_with_reworked_loadout_and_content_shapes()
    {
        var defs = BaseGameContent.Load();
        var store = BaseGameContent.ReadOnlyRegistry.Store;
        var character = defs.Characters[CharacterId];

        Assert.That(character.Disabled, Is.False, "爱因斯坦重做完成后应解除屏蔽");
        Assert.That(character.Element, Is.EqualTo(EElement.Yellow));
        Assert.That(character.Role, Is.EqualTo(ERole.Attack));
        Assert.That(character.Race, Is.EqualTo(ERace.Human | ERace.Academic));
        Assert.That(
            character.ActiveSkillChain.Select(tier => (tier.SkillId, tier.Cooldown)).ToArray(),
            Is.EqualTo(new[] { (ActiveT1, 6), (ActiveT2, 6) }),
            "主动链 CD 6 / 6（累计进度 6 / 12）");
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
            Is.EquivalentTo(new[] { MassEnergy, Condensate, Relativity, Photoelectric }));

        // Active tier definitions: explicit Enemy RandomN(1) target override + repeats + active tag.
        var activeT1 = store.Skills[ActiveT1];
        Assert.That(activeT1.CardPhaseOnly, Is.True);
        Assert.That(activeT1.EnemyRandomTargetRepeats, Is.EqualTo(2));
        Assert.That(activeT1.Tags, Does.Contain("active"));
        Assert.That(activeT1.TargetOverride, Is.Not.Null);
        Assert.That(activeT1.TargetOverride!.Side, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(activeT1.TargetOverride.Scope, Is.EqualTo(ETargetScope.RandomN));
        Assert.That(activeT1.TargetOverride.TargetCount, Is.EqualTo(1));
        Assert.That(
            activeT1.ActionRefs.Select(reference => reference.ActionId).ToArray(),
            Is.EqualTo(new[] { "einstein_discard_two", "einstein_draw_by_discard", "einstein_myriad_grace_hit" }),
            "先弃牌记账 → 立即按弃牌数补抽 → 伤害（旧弹珠动作已移除）");

        var activeT2 = store.Skills[ActiveT2];
        Assert.That(activeT2.CardPhaseOnly, Is.True);
        Assert.That(activeT2.EnemyRandomTargetRepeats, Is.EqualTo(3));
        Assert.That(activeT2.Tags, Does.Contain("active"));
        Assert.That(activeT2.TargetOverride, Is.Not.Null);
        Assert.That(activeT2.TargetOverride!.Side, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(activeT2.TargetOverride.Scope, Is.EqualTo(ETargetScope.RandomN));
        Assert.That(activeT2.TargetOverride.TargetCount, Is.EqualTo(1));
        Assert.That(
            activeT2.ActionRefs.Select(reference => reference.ActionId).ToArray(),
            Is.EqualTo(new[]
            {
                "einstein_discard_three",
                "einstein_draw_by_discard",
                "einstein_charge_one_hit",
                "einstein_charge_one_pegs",
            }));

        foreach (var actionId in new[] { "einstein_discard_two", "einstein_discard_three" })
        {
            var action = store.SkillActions[actionId];
            Assert.That(action.Kind, Is.EqualTo(ESkillActionKind.DiscardAndRecord));
            Assert.That(ContentParameters.ReadInt(action.Params!, "count", 0),
                Is.EqualTo(actionId == "einstein_discard_two" ? 2 : 3));
            Assert.That(HasTrueFlag(action.Params, "allowFewer"), Is.True);
        }

        var drawByDiscard = store.SkillActions["einstein_draw_by_discard"];
        Assert.That(drawByDiscard.Kind, Is.EqualTo(ESkillActionKind.DrawByDiscard));
        Assert.That(drawByDiscard.Params!.ContainsKey("targetFilter"), Is.True);

        var t1Hit = store.SkillActions["einstein_myriad_grace_hit"];
        Assert.That(t1Hit.Kind, Is.EqualTo(ESkillActionKind.ApplyGameplayEffect));
        Assert.That(t1Hit.Params!["gameplayEffectId"].ToString(), Is.EqualTo("yellow_damage"));
        Assert.That(ContentParameters.ReadInt(t1Hit.Params!, "Amount", 0), Is.EqualTo(12));
        Assert.That(ContentParameters.ReadFloat(t1Hit.Params!, "attackScale", 0f), Is.EqualTo(1.5f).Within(0.0001f));
        Assert.That(t1Hit.Params!["category"].ToString(), Is.EqualTo("Card"));

        var t2Hit = store.SkillActions["einstein_charge_one_hit"];
        Assert.That(t2Hit.Kind, Is.EqualTo(ESkillActionKind.ApplyGameplayEffect));
        Assert.That(t2Hit.Params!["gameplayEffectId"].ToString(), Is.EqualTo("yellow_damage"));
        Assert.That(ContentParameters.ReadInt(t2Hit.Params!, "Amount", 0), Is.EqualTo(16));
        Assert.That(ContentParameters.ReadFloat(t2Hit.Params!, "attackScale", 0f), Is.EqualTo(2.0f).Within(0.0001f));
        Assert.That(t2Hit.Params!["category"].ToString(), Is.EqualTo("Card"));

        var t2Pegs = store.SkillActions["einstein_charge_one_pegs"];
        Assert.That(t2Pegs.Kind, Is.EqualTo(ESkillActionKind.ModifyMarbleBoard));
        Assert.That(t2Pegs.Params!["op"].ToString(), Is.EqualTo("convertpegstoeffect"));
        Assert.That(ContentParameters.ReadInt(t2Pegs.Params!, "count", 0), Is.EqualTo(2));
        Assert.That(HasTrueFlag(t2Pegs.Params, "nonSpecialOnly"), Is.True);
        Assert.That(t2Pegs.Params!["pegEffectKind"].ToString(), Is.EqualTo("Charge"));
        Assert.That(ContentParameters.ReadInt(t2Pegs.Params!, "remainingTurns", -1), Is.EqualTo(0));
        Assert.That(t2Pegs.Params!["combatEffectId"].ToString(), Is.EqualTo(PhotoelectricPegEffect));
        Assert.That(t2Pegs.Params!["effectId"].ToString(), Is.EqualTo("peg.einstein_photoelectric"));

        // C-skill: explicit Enemy Single override + 10% attack × C-Count with Card extra category.
        var cSkill = store.Skills[CSkillId];
        Assert.That(cSkill.Tags, Does.Contain("c_skill"));
        Assert.That(cSkill.TargetOverride, Is.Not.Null);
        Assert.That(cSkill.TargetOverride!.Side, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(cSkill.TargetOverride.Scope, Is.EqualTo(ETargetScope.Single));
        Assert.That(cSkill.TargetOverride.TargetCount, Is.EqualTo(1));
        Assert.That(cSkill.ActionRefs.Select(reference => reference.ActionId).ToArray(),
            Is.EqualTo(new[] { "einstein_c_dmg" }));
        var cDmg = store.SkillActions["einstein_c_dmg"];
        Assert.That(cDmg.Kind, Is.EqualTo(ESkillActionKind.ApplyGameplayEffect));
        Assert.That(cDmg.Params!["gameplayEffectId"].ToString(), Is.EqualTo("yellow_c_damage"));
        Assert.That(ContentParameters.ReadInt(cDmg.Params!, "Amount", -1), Is.EqualTo(0));
        Assert.That(ContentParameters.ReadFloat(cDmg.Params!, "attackScale", -1f), Is.EqualTo(0f));
        Assert.That(ContentParameters.ReadFloat(cDmg.Params!, "perCCountAttackScale", 0f),
            Is.EqualTo(0.1f).Within(0.0001f));
        Assert.That(cDmg.Params!.ContainsKey("extraCategories"), Is.True, "C 技伤害需额外计入卡牌类别");

        // Cards.
        var massEnergy = store.Cards[MassEnergy];
        Assert.That(massEnergy.Cost, Is.EqualTo(1));
        Assert.That(massEnergy.CardType, Is.EqualTo(ECardType.Physics));
        Assert.That(massEnergy.TargetSide, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(massEnergy.TargetScope, Is.EqualTo(ETargetScope.Single));
        Assert.That(massEnergy.IsExclusive, Is.True);
        var massDmg = store.SkillActions["einstein_me_dmg"];
        Assert.That(massDmg.Kind, Is.EqualTo(ESkillActionKind.ApplyGameplayEffect));
        Assert.That(ContentParameters.ReadInt(massDmg.Params!, "Amount", 0), Is.EqualTo(4));
        Assert.That(ContentParameters.ReadFloat(massDmg.Params!, "attackScale", 0f), Is.EqualTo(0.5f).Within(0.0001f));
        Assert.That(ContentParameters.ReadFloat(massDmg.Params!, "perDiscardedBonus", 0f), Is.EqualTo(0.25f).Within(0.0001f));
        Assert.That(ContentParameters.ReadFloat(massDmg.Params!, "perDiscardedCap", 0f), Is.EqualTo(1.0f).Within(0.0001f));

        var condensate = store.Cards[Condensate];
        Assert.That(condensate.Cost, Is.EqualTo(4));
        Assert.That(condensate.CardType, Is.EqualTo(ECardType.Support));
        Assert.That(condensate.TargetSide, Is.EqualTo(ETargetSide.Self));
        Assert.That(condensate.TargetScope, Is.EqualTo(ETargetScope.Self));
        Assert.That(condensate.Tags, Is.EquivalentTo(new[] { "exclusive", "kw.leap" }));
        var condensateSkill = store.Skills[Condensate];
        Assert.That(condensateSkill.ActionRefs.Select(reference => reference.ActionId).ToArray(),
            Is.EqualTo(new[] { "einstein_condensate_draw" }));
        var condensateDraw = store.SkillActions["einstein_condensate_draw"];
        Assert.That(condensateDraw.Kind, Is.EqualTo(ESkillActionKind.Draw));
        Assert.That(ContentParameters.ReadInt(condensateDraw.Params!, "count", 0), Is.EqualTo(3));

        var relativity = store.Cards[Relativity];
        Assert.That(relativity.Cost, Is.EqualTo(2));
        Assert.That(relativity.CardType, Is.EqualTo(ECardType.Support));
        Assert.That(relativity.TargetSide, Is.EqualTo(ETargetSide.Self));
        Assert.That(relativity.TargetScope, Is.EqualTo(ETargetScope.Self));
        Assert.That(store.Skills[Relativity].ActionRefs.Select(reference => reference.ActionId).ToArray(),
            Is.EqualTo(new[] { "einstein_rel_buff", "einstein_rel_draw", "einstein_rel_discard" }),
            "先增益 → 抽 3 张 → 随机弃 2 张（旧弹珠动作已移除）");
        Assert.That(store.SkillActions["einstein_rel_draw"].Kind, Is.EqualTo(ESkillActionKind.Draw));
        Assert.That(ContentParameters.ReadInt(store.SkillActions["einstein_rel_draw"].Params!, "count", 0), Is.EqualTo(3));
        var relDiscard = store.SkillActions["einstein_rel_discard"];
        Assert.That(relDiscard.Kind, Is.EqualTo(ESkillActionKind.Discard));
        Assert.That(ContentParameters.ReadInt(relDiscard.Params!, "count", 0), Is.EqualTo(2));
        Assert.That(HasTrueFlag(relDiscard.Params, "random"), Is.True);

        var photoelectric = store.Cards[Photoelectric];
        Assert.That(photoelectric.Cost, Is.EqualTo(3));
        Assert.That(photoelectric.CardType, Is.EqualTo(ECardType.Physics));
        Assert.That(photoelectric.TargetSide, Is.EqualTo(ETargetSide.Enemy));
        Assert.That(photoelectric.TargetScope, Is.EqualTo(ETargetScope.All));
        Assert.That(photoelectric.CostModifiers, Is.Empty, "光电效应费用修正已清空");
        Assert.That(store.Skills[Photoelectric].EffectRefs, Is.Empty);
        Assert.That(store.Skills[Photoelectric].ActionRefs.Select(reference => reference.ActionId).ToArray(),
            Is.EqualTo(new[] { "einstein_pe_hit", "einstein_pe_draw", "einstein_pe_discard" }),
            "先 AoE 伤害 → 抽 2 张 → 随机弃 1 张");
        var peHit = store.SkillActions["einstein_pe_hit"];
        Assert.That(peHit.Kind, Is.EqualTo(ESkillActionKind.ApplyGameplayEffect));
        Assert.That(peHit.Params!["gameplayEffectId"].ToString(), Is.EqualTo("yellow_damage"));
        Assert.That(ContentParameters.ReadInt(peHit.Params!, "Amount", 0), Is.EqualTo(16));
        Assert.That(ContentParameters.ReadFloat(peHit.Params!, "attackScale", 0f), Is.EqualTo(2.0f).Within(0.0001f));
        Assert.That(store.SkillActions["einstein_pe_draw"].Kind, Is.EqualTo(ESkillActionKind.Draw));
        Assert.That(ContentParameters.ReadInt(store.SkillActions["einstein_pe_draw"].Params!, "count", 0), Is.EqualTo(2));
        var peDiscard = store.SkillActions["einstein_pe_discard"];
        Assert.That(peDiscard.Kind, Is.EqualTo(ESkillActionKind.Discard));
        Assert.That(ContentParameters.ReadInt(peDiscard.Params!, "count", 0), Is.EqualTo(1));
        Assert.That(HasTrueFlag(peDiscard.Params, "random"), Is.True);

        // Passives: Permanent / Replace / Self / passive+undispellable tags.
        foreach (var passiveId in new[] { P1, P2, P3, P4 })
        {
            var passive = store.Buffs[passiveId];
            Assert.That(passive.DurationType, Is.EqualTo(EBuffDurationType.Permanent), passiveId);
            Assert.That(passive.StackRule, Is.EqualTo(EBuffStackRule.Replace), passiveId);
            Assert.That(passive.ApplyScope, Is.EqualTo(EBuffApplyScope.Self), passiveId);
            Assert.That(passive.Tags, Is.EquivalentTo(new[] { BuiltinBuffTags.Passive, BuiltinBuffTags.Undispellable }),
                $"{passiveId} 仅保留被动/不可驱散标签");
        }

        var p1 = store.Buffs[P1];
        Assert.That(p1.Modifiers, Is.Empty, "旧的减伤修正已移除");
        Assert.That(p1.Hooks.OnCardDiscarded.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "einstein_p4_discard_atk" }));
        Assert.That(p1.Hooks.OnAnyAllyCardSettled.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "einstein_p1_draw_third_card" }));
        Assert.That(HasTrueFlag(p1.Hooks.OnAnyAllyCardSettled[0].Params, "oncePerTurn"), Is.True);
        var thirdCardDraw = store.Effects["einstein_p1_draw_third_card"];
        Assert.That(thirdCardDraw.Kind, Is.EqualTo(EEffectKind.Draw));
        Assert.That(ContentParameters.ReadInt(thirdCardDraw.Params!, "count", 0), Is.EqualTo(1));
        Assert.That(thirdCardDraw.Conditions.Single().Kind, Is.EqualTo("CardPlayedThisTurn"));
        Assert.That(ContentParameters.ReadInt(thirdCardDraw.Conditions.Single().Params!, "count", 0), Is.EqualTo(3));
        Assert.That(HasTrueFlag(thirdCardDraw.Conditions.Single().Params, "teamWide"), Is.True);

        var p2 = store.Buffs[P2];
        Assert.That(p2.Hooks.OnWaveStart, Is.Empty, "旧常驻充能撞钉钩子已移除");
        Assert.That(p2.Hooks.OnChargePegTriggered.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "einstein_peg_perm_photoelectric" }));
        Assert.That(HasTrueFlag(p2.Hooks.OnChargePegTriggered[0].Params, "oncePerTurn"), Is.True);

        var p3 = store.Buffs[P3];
        Assert.That(p3.Hooks.OnTurnStart, Has.Count.EqualTo(4));
        Assert.That(p3.Hooks.OnTurnStart.All(reference =>
            reference.EffectId == "gain_skill_counter" &&
            ContentParameters.ReadInt(reference.Params!, "turnInterval", 0) == 6), Is.True);
        Assert.That(p3.Hooks.OnWaveStart, Has.Count.EqualTo(4));
        Assert.That(p3.Hooks.OnWaveStart.All(reference => reference.EffectId == "gain_skill_counter"), Is.True);

        var p4 = store.Buffs[P4];
        Assert.That(p4.Hooks.OnApply, Is.Empty, "旧的 +4 攻击光环钩子已移除");
        Assert.That(p4.Hooks.OnCardDiscarded, Is.Empty, "旧的弃牌叠攻钩子已移动到 p1");
        Assert.That(p4.Hooks.OnChargePegTriggered.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "einstein_p4_charge_counter" }));
        Assert.That(ContentParameters.ReadInt(p4.Hooks.OnChargePegTriggered[0].Params!, "maxPerTurn", 0), Is.EqualTo(3));
        Assert.That(
            p4.Modifiers.Select(modifier => (modifier.AttributeId, modifier.Magnitude.Scalar)).ToArray(),
            Is.EqualTo(new[] { (AttributeIds.CardDamageDealtScale, 0.5f) }));
        var chargeCounter = store.Effects["einstein_p4_charge_counter"];
        Assert.That(chargeCounter.Kind, Is.EqualTo(EEffectKind.GainResource));
        Assert.That(chargeCounter.Params!["resource"].ToString(), Is.EqualTo("SkillCounter"));
        Assert.That(ContentParameters.ReadInt(chargeCounter.Params!, "amount", 0), Is.EqualTo(1));
        Assert.That(chargeCounter.Params!["hookTargets"].ToString(), Is.EqualTo("self"));

        // Helper buffs / effects.
        var atkStack = store.Buffs[AtkStackBuff];
        Assert.That(atkStack.MaxStacks, Is.EqualTo(4));
        Assert.That(atkStack.StackRule, Is.EqualTo(EBuffStackRule.AddAndRefresh));
        Assert.That(atkStack.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(atkStack.Duration, Is.EqualTo(1));
        Assert.That(
            atkStack.Modifiers.Select(modifier => (modifier.AttributeId, modifier.Magnitude.Scalar)).ToArray(),
            Is.EqualTo(new[] { (AttributeIds.Attack, 4f) }));

        var relBuff = store.Buffs[RelativityBuff];
        Assert.That(relBuff.StackRule, Is.EqualTo(EBuffStackRule.Replace));
        Assert.That(relBuff.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(relBuff.Duration, Is.EqualTo(2));
        Assert.That(
            relBuff.Modifiers.Select(modifier => (modifier.AttributeId, modifier.Magnitude.Scalar)).ToArray(),
            Is.EqualTo(new[]
            {
                (AttributeIds.Attack, 8f),
                (AttributeIds.CardDamageDealtScale, 0.5f),
            }));

        var pegCardBuff = store.Buffs[PegCardBuff];
        Assert.That(pegCardBuff.StackRule, Is.EqualTo(EBuffStackRule.Replace));
        Assert.That(pegCardBuff.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(pegCardBuff.Duration, Is.EqualTo(2));
        Assert.That(
            pegCardBuff.Modifiers.Select(modifier => (modifier.AttributeId, modifier.Magnitude.Scalar)).ToArray(),
            Is.EqualTo(new[] { (AttributeIds.CardDamageDealtScale, 0.25f) }));

        var nextTurnEnergy = store.Buffs[NextTurnEnergyBuff];
        Assert.That(nextTurnEnergy.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(nextTurnEnergy.Duration, Is.EqualTo(2));
        Assert.That(nextTurnEnergy.Hooks.OnTurnStart.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "einstein_turn_energy_grant" }));
        Assert.That(HasTrueFlag(nextTurnEnergy.Hooks.OnTurnStart[0].Params, "oncePerTurn"), Is.True);
        var energyGrant = store.Effects["einstein_turn_energy_grant"];
        Assert.That(energyGrant.Kind, Is.EqualTo(EEffectKind.GainResource));
        Assert.That(energyGrant.Params!["resource"].ToString(), Is.EqualTo("energy"));
        Assert.That(ContentParameters.ReadInt(energyGrant.Params!, "amount", 0), Is.EqualTo(1));

        var permPegNext = store.Buffs[PermPegNextBuff];
        Assert.That(permPegNext.DurationType, Is.EqualTo(EBuffDurationType.Turns));
        Assert.That(permPegNext.Duration, Is.EqualTo(2));
        Assert.That(permPegNext.Hooks.OnTurnStart.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "einstein_turn_energy_grant", "einstein_turn_draw_grant" }));
        Assert.That(permPegNext.Hooks.OnTurnStart.All(reference => HasTrueFlag(reference.Params, "oncePerTurn")), Is.True);
        var drawGrant = store.Effects["einstein_turn_draw_grant"];
        Assert.That(drawGrant.Kind, Is.EqualTo(EEffectKind.Draw));
        Assert.That(ContentParameters.ReadInt(drawGrant.Params!, "count", 0), Is.EqualTo(1));

        var pegEffect = store.Effects[PhotoelectricPegEffect];
        Assert.That(pegEffect.Kind, Is.EqualTo(EEffectKind.ChainEffects));
        Assert.That(pegEffect.EffectRefs.Select(reference => reference.EffectId).ToArray(),
            Is.EqualTo(new[] { "einstein_peg_apply_energy", "einstein_peg_apply_card" }));
        Assert.That(store.Effects["einstein_peg_apply_energy"].Params!["buffId"].ToString(),
            Is.EqualTo(NextTurnEnergyBuff));
        Assert.That(store.Effects["einstein_peg_apply_card"].Params!["buffId"].ToString(),
            Is.EqualTo(PegCardBuff));

        // Obsolete rows are gone.
        Assert.That(store.TryGetSkillAction("einstein_rel_balls", out _), Is.False);
        Assert.That(store.TryGetSkillAction("einstein_myriad_grace_ball", out _), Is.False);
        Assert.That(store.TryGetSkillAction("einstein_condensate_pegs", out _), Is.False);
        Assert.That(store.TryGetEffect("einstein_p4_apply_aura", out _), Is.False);
        Assert.That(store.TryGetEffect("einstein_p2_perm_peg", out _), Is.False);
        Assert.That(store.TryGetEffect("einstein_pe_dmg", out _), Is.False);
        Assert.That(store.TryGetBuff("einstein_p4_ally_aura", out _), Is.False);
    }

    #endregion

    #region 主动技

    [Test]
    public void Active_tier_one_discards_two_draws_two_and_deals_12_plus_150_percent_card_damage()
    {
        using var sim = Build(hand: Fillers(4), deck: Fillers(6));
        var einstein = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];

        einstein.GainSkillCounter(6);
        var choices = DiscardChoices(einstein, 2);
        var result = sim.TryApply(new CastActiveSkillCommand(0, [], DiscardCards: choices));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(einstein.SkillCounter, Is.Zero, "释放 T1 消耗 6 点技能进度");
        Assert.That(sim.LastDiscardCount, Is.EqualTo(2));
        Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(2));
        Assert.That(HandCount(sim), Is.EqualTo(4), "弃 2 张后按实际弃牌数立即抽 2 张");
        Assert.That(enemy.CurrentHpExact, Is.EqualTo(2000f - (12f + 1.5f * 20f)).Within(0.05f),
            "单体黄元素卡牌伤害：12 + 150% 攻击 = 42");
        Assert.That(sim.Marble.HasChargePeg(), Is.False, "T1 不转换充能撞钉");
    }

    [Test]
    public void Active_tier_two_discards_three_draws_three_deals_16_plus_200_percent_and_converts_two_charge_pegs()
    {
        using var sim = Build(hand: Fillers(4), deck: Fillers(8));
        var einstein = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];
        SetBoardWithPlainAndSpecialPegs(sim);

        einstein.GainSkillCounter(12);
        var choices = DiscardChoices(einstein, 3);
        var result = sim.TryApply(new CastActiveSkillCommand(0, [], DiscardCards: choices));
        Assert.That(result.Success, Is.True, result.Error);

        Assert.That(einstein.SkillCounter, Is.Zero, "释放 T2 消耗累计 12 点技能进度");
        Assert.That(sim.LastDiscardCount, Is.EqualTo(3));
        Assert.That(HandCount(sim), Is.EqualTo(4), "弃 3 张后立即抽 3 张");
        Assert.That(enemy.CurrentHpExact, Is.EqualTo(2000f - (16f + 2.0f * 20f)).Within(0.05f),
            "单体黄元素卡牌伤害：16 + 200% 攻击 = 56");

        var converted = sim.Marble.Pegs
            .Where(peg => peg.AttachedEffect?.CombatEffectId == PhotoelectricPegEffect)
            .ToArray();
        Assert.That(converted, Has.Length.EqualTo(2), "只把 2 枚特殊以外的撞钉转为充能撞钉");
        Assert.That(converted.All(peg =>
            peg.AttachedEffect!.Kind == EMarblePegEffectKind.Charge &&
            peg.AttachedEffect.EffectId == "peg.einstein_photoelectric" &&
            peg.AttachedEffect.Persistent &&
            peg.AttachedEffect.RemainingTurns is null &&
            peg.AttachedEffect.MaxTriggersPerTurn == 0), Is.True);
        Assert.That(sim.Marble.Pegs.Count(peg => peg.AttachedEffect is null), Is.EqualTo(2));
        Assert.That(sim.Marble.Pegs.Single(peg => peg.Id == "special").AttachedEffect!.CombatEffectId,
            Is.EqualTo("other_charge"), "已带特殊效果的撞钉不会被「特殊以外」选中");
    }

    [Test]
    public void Active_skill_chain_two_tiers_applies_discard_stacks_card_damage_scale_and_charge_pegs_end_to_end()
    {
        using var sim = Build(hand: Fillers(6), deck: Fillers(8));
        var einstein = sim.PlayerTeam.Characters[0];
        var enemy = sim.EnemyTeam.Enemies[0];
        ApplyPassives(sim);

        // T1：弃 2 → 2 层攻击 +8（攻击 28）；12 + 28×150% = 54；P4 卡牌增伤 +50% → 81。
        einstein.GainSkillCounter(6);
        var t1 = sim.TryApply(new CastActiveSkillCommand(0, [], DiscardCards: DiscardChoices(einstein, 2)));
        Assert.That(t1.Success, Is.True, t1.Error);
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f).Within(0.01f));
        Assert.That(enemy.CurrentHpExact, Is.EqualTo(2000f - 81f).Within(0.05f));
        Assert.That(sim.Marble.HasChargePeg(), Is.False);

        // T2：弃 3 → 叠层封顶 4 层（攻击 36）；16 + 36×200% = 88；×1.5 = 132；转化 2 枚光电充能撞钉。
        SetBoardWithPlainAndSpecialPegs(sim);
        einstein.GainSkillCounter(12);
        var t2 = sim.TryApply(new CastActiveSkillCommand(0, [], DiscardCards: DiscardChoices(einstein, 3)));
        Assert.That(t2.Success, Is.True, t2.Error);
        Assert.That(einstein.Buffs.Find(AtkStackBuff)!.Stacks, Is.EqualTo(4));
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(36f).Within(0.01f));
        Assert.That(enemy.CurrentHpExact, Is.EqualTo(2000f - 81f - 132f).Within(0.05f));
        Assert.That(sim.Marble.Pegs.Count(peg => peg.AttachedEffect?.CombatEffectId == PhotoelectricPegEffect),
            Is.EqualTo(2));
        Assert.That(enemy.CurrentHpExact, Is.GreaterThan(0f), "敌人仍存活以便核对总伤害");
    }

    #endregion

    #region C 技

    [Test]
    public void C_skill_deals_ten_percent_attack_times_c_count_to_single_enemy_and_honors_card_damage_scale()
    {
        // 无 P4：10% × 攻击 20 × C-Count 10 = 20，仅命中 Enemy Single 的单体目标。
        using (var sim = Build(enemyCount: 2))
        {
            sim.Marble.AddCCount(0, 10);
            sim.NormalAttacks.SettleMarblePhase(sim);

            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 20f).Within(0.05f));
            Assert.That(sim.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000f).Within(0.05f),
                "C 技为 Enemy Single，不命中第二名敌人");
        }

        // 有 P4（CardDamageDealtScale +0.5）：20 × (1 + 0.5) = 30（extraCategories: ["Card"]）。
        using (var sim = Build(enemyCount: 2))
        {
            sim.Buffs.Apply(sim, Player(0), P4);
            Assert.That(sim.PlayerTeam.Characters[0].Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale),
                Is.EqualTo(0.5f).Within(0.001f));

            sim.Marble.AddCCount(0, 10);
            sim.NormalAttacks.SettleMarblePhase(sim);

            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 30f).Within(0.05f));
            Assert.That(sim.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000f).Within(0.05f));
        }
    }

    #endregion

    #region 专属卡牌

    [Test]
    public void Mass_energy_card_scales_with_discarded_cards_capped_at_100_percent()
    {
        // 0 张弃牌：4 + 50% × 20 = 14。
        using (var sim = Build(hand: [MassEnergy]))
        {
            PlayCard(sim, MassEnergy, [Enemy(0)]);
            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 14f).Within(0.05f));
        }

        // 2 张弃牌：14 × (1 + 0.25×2) = 21。
        using (var sim = Build(hand: [MassEnergy]))
        {
            sim.RecordDiscardedCards(0, 2);
            PlayCard(sim, MassEnergy, [Enemy(0)]);
            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 21f).Within(0.05f));
        }

        // 5 张弃牌：每张 +25% 但封顶 +100% → 14 × 2 = 28。
        using (var sim = Build(hand: [MassEnergy]))
        {
            sim.RecordDiscardedCards(0, 5);
            PlayCard(sim, MassEnergy, [Enemy(0)]);
            Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - 28f).Within(0.05f));
        }
    }

    [Test]
    public void Condensate_card_costs_four_draws_three_and_leap_auto_plays_when_discarded()
    {
        // 正常打出：4 费，抽 3 张。
        using (var sim = Build(hand: [Condensate], deck: Fillers(6)))
        {
            var einstein = sim.PlayerTeam.Characters[0];
            var energyBefore = einstein.AvailableEnergy;
            PlayCard(sim, Condensate);

            Assert.That(einstein.AvailableEnergy, Is.EqualTo(energyBefore - 4));
            Assert.That(HandCount(sim), Is.EqualTo(3), "受激辐射打出后抽 3 张");
            Assert.That(sim.Marble.HasChargePeg(), Is.False, "受激辐射不再转换充能撞钉");
        }

        // [跃迁]：被弃置后免费自动打出（不耗能量，抽 3 张，并计入本回合已打出）。
        using (var sim = Build(hand: [Condensate], deck: Fillers(6)))
        {
            var einstein = sim.PlayerTeam.Characters[0];
            var energyBefore = einstein.AvailableEnergy;
            var runtimeId = einstein.HandSlots.Single(slot => !slot.IsEmpty).RuntimeInstanceId!;

            sim.EffectExecutor.ExecuteSkillActionRef(
                new SkillActionRefDto { ActionId = "einstein_pe_discard" },
                sim,
                Player(0),
                [Player(0)]);

            Assert.That(einstein.Graveyard.Any(card =>
                card.CardId == Condensate && card.RuntimeInstanceId == runtimeId), Is.True, "先进入墓地");
            Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(1));
            Assert.That(sim.PlayedThisTurn.Any(played =>
                played.CardId == Condensate && played.CharacterIndex == 0), Is.True, "[跃迁]自动打出计入已打出");
            Assert.That(einstein.AvailableEnergy, Is.EqualTo(energyBefore), "[跃迁]免费打出不消耗能量");
            Assert.That(HandCount(sim), Is.EqualTo(3), "自动打出受激辐射抽 3 张");
        }
    }

    [Test]
    public void Relativity_card_buffs_self_draws_then_discards_two_and_has_no_marble_action()
    {
        using var sim = Build(hand: [Relativity, MassEnergy, MassEnergy, MassEnergy], deck: Fillers(6));
        var einstein = sim.PlayerTeam.Characters[0];
        var energyBefore = einstein.AvailableEnergy;

        PlayCard(sim, Relativity);

        Assert.That(einstein.AvailableEnergy, Is.EqualTo(energyBefore - 2));
        var buff = einstein.Buffs.Find(RelativityBuff);
        Assert.That(buff, Is.Not.Null);
        Assert.That(buff!.RemainingTurns, Is.EqualTo(2));
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f).Within(0.01f),
            "自身攻击 +8");
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f),
            "自身卡牌伤害 +50%");
        Assert.That(HandCount(sim), Is.EqualTo(4), "4 张手牌 - 打出 1 + 抽 3 - 弃 2 = 4");
        Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(2));
        Assert.That(einstein.Graveyard.Count, Is.EqualTo(3), "打出的相对论 + 随机弃置的 2 张");

        // 2 回合后到期。
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(28f).Within(0.01f));
        sim.Buffs.FireTurnEnd(sim);
        Assert.That(einstein.Buffs.Find(RelativityBuff), Is.Null);
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.01f));
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0f).Within(0.001f));
    }

    [Test]
    public void Photoelectric_card_has_no_cost_modifier_deals_aoe_damage_draws_then_discards_one()
    {
        using var sim = Build(hand: [Photoelectric], deck: Fillers(6), enemyCount: 2);
        var einstein = sim.PlayerTeam.Characters[0];
        var energyBefore = einstein.AvailableEnergy;

        PlayCard(sim, Photoelectric, [Enemy(0), Enemy(1)]);

        Assert.That(einstein.AvailableEnergy, Is.EqualTo(energyBefore - 3), "费用修正已清空，固定 3 费");
        Assert.That(sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(2000f - (16f + 2.0f * 20f)).Within(0.05f));
        Assert.That(sim.EnemyTeam.Enemies[1].CurrentHpExact, Is.EqualTo(2000f - (16f + 2.0f * 20f)).Within(0.05f),
            "对敌方全体造成 16 + 200% 攻击黄元素伤害");
        Assert.That(HandCount(sim), Is.EqualTo(1), "打出后抽 2 张再随机弃 1 张");
        Assert.That(sim.DiscardedCountThisTurn, Is.EqualTo(1));
    }

    #endregion

    #region 被动

    [Test]
    public void Passive_p1_stacks_attack_on_card_discard_and_draws_once_on_third_team_card()
    {
        // 弃牌叠攻：每弃 1 张 +4 攻击（最多 4 层），持续 1 回合。
        using (var sim = Build())
        {
            var einstein = sim.PlayerTeam.Characters[0];
            sim.Buffs.Apply(sim, Player(0), P1);

            sim.RecordDiscardedCards(0, 2);
            var stack = einstein.Buffs.Find(AtkStackBuff);
            Assert.That(stack, Is.Not.Null);
            Assert.That(stack!.Stacks, Is.EqualTo(2));
            Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f + 8f).Within(0.01f));

            sim.RecordDiscardedCards(0, 5);
            Assert.That(einstein.Buffs.Find(AtkStackBuff)!.Stacks, Is.EqualTo(4), "最多 4 层");
            Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f + 16f).Within(0.01f));

            sim.Buffs.FireTurnEnd(sim);
            Assert.That(einstein.Buffs.Find(AtkStackBuff), Is.Null, "持续 1 回合后到期");
            Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.01f));
        }

        // 每回合第 3 张牌（全队口径）结算后抽 1 张，每回合仅 1 次。
        using (var sim = Build(hand: Fillers(4), deck: Fillers(6)))
        {
            sim.Buffs.Apply(sim, Player(0), P1);

            PlayCard(sim, MassEnergy, [Enemy(0)]);
            Assert.That(HandCount(sim), Is.EqualTo(3));
            PlayCard(sim, MassEnergy, [Enemy(0)]);
            Assert.That(HandCount(sim), Is.EqualTo(2));
            PlayCard(sim, MassEnergy, [Enemy(0)]);
            Assert.That(HandCount(sim), Is.EqualTo(2), "第 3 张牌结算后触发抽 1 张");

            PlayCard(sim, MassEnergy, [Enemy(0)]);
            Assert.That(HandCount(sim), Is.EqualTo(1), "同回合第 4 张牌不再触发（oncePerTurn）");
        }

        // teamWide：队友已打出的牌也计入 3 张。
        using (var sim = Build(hand: [MassEnergy], deck: Fillers(4)))
        {
            sim.Buffs.Apply(sim, Player(0), P1);
            sim.RecordPlayedCard(MassEnergy, 1);
            sim.RecordPlayedCard(MassEnergy, 1);

            PlayCard(sim, MassEnergy, [Enemy(0)]);

            Assert.That(sim.PlayedThisTurn.Count, Is.EqualTo(3));
            Assert.That(HandCount(sim), Is.EqualTo(1), "团队第 3 张牌打出后触发抽 1 张");
        }
    }

    [Test]
    public void Passive_p2_applies_next_turn_energy_draw_buff_once_per_turn_from_charge_peg()
    {
        using var sim = Build(deck: Fillers(6));
        var einstein = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(0), P2);
        ResetBoardWithChargePeg(sim);

        Assert.That(sim.Marble.TryTriggerChargePeg("p_charge"), Is.True);
        var next = einstein.Buffs.Find(PermPegNextBuff);
        Assert.That(next, Is.Not.Null, "充能撞钉触发后挂上 einstein_perm_peg_next");
        Assert.That(next!.RemainingTurns, Is.EqualTo(2));
        Assert.That(next.Stacks, Is.EqualTo(1));

        // 同回合再次触发：oncePerTurn 阻止重新施加。
        einstein.Buffs.Remove(next);
        Assert.That(sim.Marble.TryTriggerChargePeg("p_charge"), Is.True);
        Assert.That(einstein.Buffs.Find(PermPegNextBuff), Is.Null, "同回合只触发一次");

        // 新回合重置门闩后再次触发成功；随后回合开始获得 +1 能量并抽 1 张。
        sim.Buffs.FireTurnStart(sim);
        Assert.That(sim.Marble.TryTriggerChargePeg("p_charge"), Is.True);
        var applied = einstein.Buffs.Find(PermPegNextBuff);
        Assert.That(applied, Is.Not.Null);

        var energyBefore = einstein.AvailableEnergy;
        var handBefore = HandCount(sim);
        sim.Buffs.FireTurnStart(sim);

        Assert.That(einstein.AvailableEnergy, Is.EqualTo(energyBefore + 1), "下回合开始 +1 能量");
        Assert.That(HandCount(sim), Is.EqualTo(handBefore + 1), "下回合开始抽 1 张牌");
    }

    [Test]
    public void Passive_p3_grants_skill_counter_at_wave_start_and_every_six_turns()
    {
        using var sim = Build();
        sim.Buffs.Apply(sim, Player(0), P3);

        sim.Buffs.FireWaveStart(sim);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 1, 0 }),
            "自身 +2；黄/人类/学术的队友各 +1（同一队友命中多个身份可叠加）");

        for (var turn = 1; turn < 6; turn++)
        {
            sim.IncrementTurnsIntoWave();
            sim.Buffs.FireTurnStart(sim, expireBoundary: false);
            Assert.That(Counters(sim), Is.EqualTo(new[] { 2, 2, 1, 0 }),
                $"第 {sim.TurnsIntoWave} 回合不触发（每 6 回合触发一次）");
        }

        sim.IncrementTurnsIntoWave(); // TurnsIntoWave == 6
        sim.Buffs.FireTurnStart(sim, expireBoundary: false);
        Assert.That(Counters(sim), Is.EqualTo(new[] { 4, 4, 2, 0 }));
    }

    [Test]
    public void Passive_p4_grants_card_damage_scale_and_skill_counter_up_to_three_per_turn_from_charge_peg()
    {
        using var sim = Build();
        var einstein = sim.PlayerTeam.Characters[0];
        sim.Buffs.Apply(sim, Player(0), P4);
        ResetBoardWithChargePeg(sim);

        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.5f).Within(0.001f));
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.Attack), Is.EqualTo(20f).Within(0.01f),
            "旧的 +4 攻击光环已移除");

        for (var i = 0; i < 5; i++)
            Assert.That(sim.Marble.TryTriggerChargePeg("p_charge"), Is.True);
        Assert.That(einstein.SkillCounter, Is.EqualTo(3), "每回合最多触发 3 次充能计数");

        sim.Buffs.FireTurnStart(sim);
        for (var i = 0; i < 5; i++)
            Assert.That(sim.Marble.TryTriggerChargePeg("p_charge"), Is.True);
        Assert.That(einstein.SkillCounter, Is.EqualTo(6), "新回合重置上限后再次获得 3 点");
    }

    [Test]
    public void Photoelectric_charge_peg_applies_energy_and_card_damage_buffs_to_self()
    {
        using var sim = Build(hand: Fillers(4), deck: Fillers(8));
        var einstein = sim.PlayerTeam.Characters[0];
        SetBoardWithPlainAndSpecialPegs(sim);

        einstein.GainSkillCounter(12);
        var result = sim.TryApply(new CastActiveSkillCommand(0, [], DiscardCards: DiscardChoices(einstein, 3)));
        Assert.That(result.Success, Is.True, result.Error);

        var peg = sim.Marble.Pegs.First(candidate =>
            candidate.AttachedEffect?.CombatEffectId == PhotoelectricPegEffect);
        Assert.That(sim.Marble.TryTriggerChargePeg(peg.Id), Is.True);

        var cardBuff = einstein.Buffs.Find(PegCardBuff);
        Assert.That(cardBuff, Is.Not.Null, "触发光电充能撞钉后获得卡牌增伤 Buff");
        Assert.That(cardBuff!.RemainingTurns, Is.EqualTo(2));
        Assert.That(einstein.Asc.GetCurrentValue(AttributeIds.CardDamageDealtScale), Is.EqualTo(0.25f).Within(0.001f));

        var energyBuff = einstein.Buffs.Find(NextTurnEnergyBuff);
        Assert.That(energyBuff, Is.Not.Null, "同时挂上下一回合回能 Buff");
        Assert.That(energyBuff!.RemainingTurns, Is.EqualTo(2));

        var energyBefore = einstein.AvailableEnergy;
        sim.Buffs.FireTurnStart(sim);
        Assert.That(einstein.AvailableEnergy, Is.EqualTo(energyBefore + 1), "下一回合开始 +1 能量");

        // 电荷增伤作用于后续卡牌伤害：质能方程 14 × (1 + 25%) = 17.5。
        sim.RollTurnLedgers(); // 清空本轮主动技弃牌账，隔离 perDiscardedBonus
        var hpBefore = sim.EnemyTeam.Enemies[0].CurrentHpExact;
        PlayCard(sim, MassEnergy, [Enemy(0)]);
        Assert.That(hpBefore - sim.EnemyTeam.Enemies[0].CurrentHpExact, Is.EqualTo(14f * 1.25f).Within(0.05f));
    }

    #endregion

    #region 辅助

    private static CombatSimulation Build(
        string[]? hand = null,
        string[]? deck = null,
        int enemyCount = 1)
    {
        BaseGameContent.EnsureBuiltinConditionsRegistered();
        var einsteinDef = BaseGameContent.Load().Characters[CharacterId];
        var chars = Identities.Select((identity, i) =>
        {
            var drawPile = i == 0 && deck is { Length: > 0 }
                ? deck.Select((cardId, idx) => new CardRuntimeEntry(cardId, $"deck-{idx}-{cardId}"))
                : null;
            return CharacterBattleInstance.CreateForTests(
                i == 0 ? CharacterId : $"ally{i}",
                new Dictionary<string, float>
                {
                    [AttributeIds.MaxHealth] = 250,
                    [AttributeIds.Attack] = 20,
                    [AttributeIds.MaxEnergy] = 10,
                    [AttributeIds.InitialEnergy] = 10,
                },
                drawPile: drawPile,
                skillCounterCap: 20,
                activeSkillChain: i == 0 ? einsteinDef.ActiveSkillChain : null,
                element: identity.Element,
                race: identity.Race,
                cSkillId: i == 0 ? CSkillId : null);
        }).ToArray();

        var enemies = Enumerable.Range(0, enemyCount)
            .Select(i => new EnemyUnit($"e{i}", "slime", 2000))
            .ToArray();

        var sim = new CombatSimulation(
            new PlayerTeamState(chars, 1000),
            new EnemyTeamState(enemies),
            new CombatRuleEngine([]),
            BaseGameContent.ReadOnlyRegistry,
            initialPhase: ECombatPhase.Player,
            runSeed: 20261223);
        chars[0].RefillAvailableEnergy();

        if (hand is { Length: > 0 })
        {
            for (var i = 0; i < hand.Length; i++)
                chars[0].HandSlots[i].PlaceCard(hand[i], $"hand-{i}-{hand[i]}");
        }

        return sim;
    }

    private static string[] Fillers(int count) =>
        Enumerable.Repeat(MassEnergy, count).ToArray();

    private static void ApplyPassives(CombatSimulation sim)
    {
        foreach (var passive in BaseGameContent.Load().Characters[CharacterId].Passives)
            sim.Buffs.Apply(sim, Player(0), passive.BuffId);
    }

    private static void PlayCard(
        CombatSimulation sim,
        string cardId,
        IReadOnlyList<CombatTargetRef>? targets = null)
    {
        var character = sim.PlayerTeam.Characters[0];
        var slot = character.HandSlots.First(candidate => candidate.CardId == cardId);
        var result = sim.TryApply(new PlayCardCommand(0, slot.SlotIndex, targets ?? [], slot.RuntimeInstanceId));
        Assert.That(result.Success, Is.True, result.Error);
    }

    private static HandCardChoice[] DiscardChoices(CharacterBattleInstance character, int count) =>
        character.HandSlots
            .Where(slot => !slot.IsEmpty)
            .Take(count)
            .Select(slot => new HandCardChoice(0, slot.RuntimeInstanceId!))
            .ToArray();

    private static int HandCount(CombatSimulation sim) =>
        sim.PlayerTeam.Characters[0].HandSlots.Count(slot => !slot.IsEmpty);

    private static int[] Counters(CombatSimulation sim) =>
        sim.PlayerTeam.Characters.Select(character => character.SkillCounter).ToArray();

    private static void ResetBoardWithChargePeg(CombatSimulation sim) =>
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition(
                "p_charge",
                new MarbleVec(200f, 300f),
                12f,
                1,
                effect: new MarblePegEffect("peg.test_charge", Kind: EMarblePegEffectKind.Charge)),
        ]);

    private static void SetBoardWithPlainAndSpecialPegs(CombatSimulation sim) =>
        sim.Marble.ResetBoard(
        [
            new MarblePegDefinition("plain_a", new MarbleVec(120f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("plain_b", new MarbleVec(200f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("plain_c", new MarbleVec(280f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition("plain_d", new MarbleVec(360f, 200f), 16f, 1, color: MarbleColor.Blue),
            new MarblePegDefinition(
                "special",
                new MarbleVec(500f, 200f),
                16f,
                1,
                new MarblePegEffect("other_charge", Kind: EMarblePegEffectKind.Charge, CombatEffectId: "other_charge"),
                MarbleColor.Red),
        ]);

    private static bool HasTrueFlag(IReadOnlyDictionary<string, object>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var value) || value is null)
            return false;

        return value is bool flag
            ? flag
            : bool.TryParse(value.ToString(), out var parsed) && parsed;
    }

    #endregion
}
