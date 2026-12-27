using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Combat;

/// <summary>
/// 出货内容（<c>Config/mods/base-game</c>）的全量不变量守卫：
/// 取代此前分散在 20+ 个角色测试文件里的重复校验、属性预算与配置抄写断言。
/// </summary>
[TestFixture]
public sealed class BaseGameContentInvariantsTests
{
    private static readonly string[] FixedDebuffIds =
    [
        "cupid_peace",
        "perseus_battle_pressure",
        "perseus_mirror_weakness",
        "perseus_valor_debuff",
        "perseus_valor_empowered",
        "reinhardt_normal_attack_vulnerable",
        "turing_attack_down",
        "turing_damage_taken_up",
        "turing_magic_def_down",
        "turing_radix_weaken",
        "kagi_roar_weakness",
    ];

    private static readonly string[] CardPhaseOnlyActiveSkillIds =
    [
        "einstein_myriad_grace",
        "einstein_charge_one",
    ];

    [Test]
    public void Shipped_content_passes_validation_without_removals()
    {
        var registry = BaseGameContent.ReadOnlyRegistry;
        var report = BaseGameContent.ReadOnlyReport;
        var definitions = BaseGameContent.Load();

        Assert.That(report.RemovedValidationErrors, Is.Empty,
            "出货内容不应有任何定义被校验剔除: "
            + string.Join("; ", report.RemovedValidationErrors.Select(e => $"{e.Category}/{e.DefinitionId}: {e.Message}")));
        Assert.That(new ContentDefinitionValidator().Validate(registry.Store), Is.Empty);
        Assert.That(CombatContentValidator.TryValidateHealTargeting(registry, out var healError), Is.True, healError);
        Assert.That(CombatContentValidator.TryValidateMarbleActiveSkills(registry, out var marbleError), Is.True, marbleError);

        foreach (var actionId in definitions.SkillActions.Keys)
        {
            Assert.That(registry.Store.SkillActions.ContainsKey(actionId), Is.True,
                $"技能动作 {actionId} 被校验剔除");
        }
    }

    [Test]
    public void Every_shipped_character_has_valid_active_skill_chain_and_explicit_target_overrides()
    {
        var definitions = BaseGameContent.Load();
        Assert.That(definitions.Characters, Is.Not.Empty, "base-game 至少应有一个角色");

        foreach (var (characterId, character) in definitions.Characters)
        {
            Assert.That(character.ActiveSkillChain, Is.Not.Empty, $"角色 {characterId} 至少应有一档主动技");
            Assert.That(CombatContentValidator.TryValidateActiveSkillChain(character, out var error), Is.True,
                $"角色 {characterId} 的 activeSkillChain 非法: {error}");

            foreach (var tier in character.ActiveSkillChain)
            {
                Assert.That(tier.Cooldown, Is.GreaterThanOrEqualTo(1),
                    $"角色 {characterId} 档位 {tier.SkillId} 的 cooldown 必须 >= 1");
                Assert.That(definitions.Skills.TryGetValue(tier.SkillId, out var skill), Is.True,
                    $"角色 {characterId} 的档位技能 {tier.SkillId} 在内容中不存在");
                Assert.That(skill!.TargetOverride, Is.Not.Null,
                    $"角色 {characterId} 的档位技能 {tier.SkillId} 未声明 targetOverride");
            }
        }
    }

    [Test]
    public void Every_shipped_character_has_four_passives_and_valid_c_skill()
    {
        var definitions = BaseGameContent.Load();

        foreach (var (characterId, character) in definitions.Characters)
        {
            Assert.That(character.Passives, Has.Count.EqualTo(4), $"角色 {characterId} 的被动应为 4 条");
            Assert.That(character.Passives.Select(p => p.RequiredStars), Is.EqualTo(new[] { 1, 1, 2, 2 }),
                $"角色 {characterId} 的被动星级门槛应为 [1, 1, 2, 2]");

            if (characterId is not ("betelgeuse" or "carter"))
            {
                Assert.That(character.Passives[1].BuffId, Does.EndWith("_passive_p3"),
                    $"角色 {characterId} 增加技能进度的被动（原 p3）应已与被动 2 互换到第 2 位");
            }

            foreach (var passive in character.Passives)
            {
                Assert.That(definitions.Buffs.ContainsKey(passive.BuffId), Is.True,
                    $"角色 {characterId} 的被动 {passive.BuffId} 不存在");
            }

            Assert.That(character.CSkillId, Is.Not.Null.And.Not.Empty, $"角色 {characterId} 缺少 cSkillId");
            Assert.That(definitions.Skills.ContainsKey(character.CSkillId!), Is.True,
                $"角色 {characterId} 的 cSkillId {character.CSkillId} 在技能表中不存在");
        }
    }

    [Test]
    public void Every_shipped_character_has_four_exclusive_cards_with_40_point_attribute_budget()
    {
        var definitions = BaseGameContent.Load();
        var store = BaseGameContent.ReadOnlyRegistry.Store;

        foreach (var (characterId, character) in definitions.Characters)
        {
            Assert.That(character.Cards, Has.Count.EqualTo(4), $"角色 {characterId} 应有 4 张专属卡");

            foreach (var cardId in character.Cards)
            {
                Assert.That(store.TryGetCard(cardId, out var card), Is.True,
                    $"角色 {characterId} 引用了不存在的卡牌 {cardId}");
                Assert.That(card!.IsExclusive, Is.True, $"{cardId} 应为专属卡");
                Assert.That(card.Rarity, Is.EqualTo(ERarity.Exclusive), $"{cardId} 稀有度应为 Exclusive");
                Assert.That(card.Stats, Is.Not.Null, $"{cardId} 缺少 stats");

                var budget = card.Stats!.Attributes.Sum(p =>
                    p.Key == AttributeIds.MaxHealth ? p.Value : p.Value * 10f);
                Assert.That(budget, Is.EqualTo(40f).Within(0.01f),
                    $"{cardId} 属性预算应严格等价 40 MaxHealth");
            }
        }
    }

    [Test]
    public void Shipped_health_potion_always_heals_exact_20_hp_regardless_of_selected_character_scaling()
    {
        using var sim = CreateShippedSimulation(BaseGameContent.ReadOnlyRegistry);
        sim.Items.Restore([], ["health_potion"]);

        var casterAsc = sim.PlayerTeam.Characters[0].Asc;
        casterAsc.SetBaseValue(AttributeIds.HealPower, 100f);
        casterAsc.SetBaseValue(AttributeIds.HealingDealtScale, 0.5f);

        sim.PlayerTeam.ApplySharedDamage(50f);
        var before = sim.PlayerTeam.SharedHpExact;

        var result = sim.TryApply(new UseConsumableCommand(0, "health_potion", 0, []));

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(sim.PlayerTeam.SharedHpExact - before, Is.EqualTo(20f).Within(0.001f));
    }

    [Test]
    public void Shipped_fixed_debuff_buffs_are_tagged_as_debuff_and_dispellable()
    {
        var registry = BaseGameContent.ReadOnlyRegistry;
        using var sim = CreateShippedSimulation(registry);
        var target = CombatTestHelper.Player(0);

        foreach (var buffId in FixedDebuffIds)
        {
            Assert.That(registry.Store.TryGetBuff(buffId, out var buff), Is.True, $"缺少 buff: {buffId}");
            Assert.That(buff!.EffectiveTags.Any(BuiltinBuffTags.IsDebuffTag), Is.True,
                $"{buffId} 应包含可识别的负面标签");
            Assert.That(sim.Buffs.Apply(sim, target, buffId).Success, Is.True, $"施加 {buffId} 失败");
        }

        Assert.That(sim.PlayerTeam.Characters[0].Buffs.All.Count, Is.GreaterThanOrEqualTo(FixedDebuffIds.Length - 1));
        Assert.That(sim.Buffs.DispelDebuffs(sim, target), Is.GreaterThan(0));

        foreach (var buffId in FixedDebuffIds)
        {
            Assert.That(sim.PlayerTeam.Characters[0].Buffs.All.Any(b => b.Def.Id == buffId), Is.False,
                $"{buffId} 应被 DispelDebuffs 驱散");
        }
    }

    [Test]
    public void Shipped_card_phase_only_active_skills_are_rejected_in_marble_phase()
    {
        var registry = BaseGameContent.ReadOnlyRegistry;

        foreach (var skillId in CardPhaseOnlyActiveSkillIds)
        {
            Assert.That(registry.Store.TryGetSkill(skillId, out var skill), Is.True, $"缺少主动技: {skillId}");
            Assert.That(skill!.CardPhaseOnly, Is.True, $"{skillId} 必须声明 cardPhaseOnly: true");
        }

        using var sim = CreateShippedSimulation(registry, partyCharacterIds: ["einstein", "chalux", "betelgeuse"]);
        var einstein = sim.PlayerTeam.Characters[0];
        einstein.GainSkillCounter(Math.Max(0, 6 - einstein.SkillCounter));
        var tier = einstein.ResolveCastableTier();
        Assert.That(tier, Is.EqualTo(0));
        Assert.That(einstein.ActiveSkillChain[tier].SkillId, Is.EqualTo("einstein_myriad_grace"));
        Assert.That(sim.TryApply(new EndTurnCommand()).Success, Is.True);
        Assert.That(sim.Phase, Is.EqualTo(ECombatPhase.Marble));

        var castResult = sim.TryApply(new CastActiveSkillCommand(0, []));
        Assert.That(castResult.Success, Is.False);
        Assert.That(castResult.Error, Is.EqualTo("UI_COMBAT_MARBLE_ACTION_INVALID"));
    }

    private static CombatSimulation CreateShippedSimulation(
        GameDefinitionRegistry registry,
        string[]? partyCharacterIds = null)
    {
        var ids = partyCharacterIds ?? ["chalux", "einstein", "betelgeuse"];
        var party = ids.Select(id => new CharacterInstance(registry.Store.Characters[id])).ToArray();
        var battle = registry.Store.Battles.Values.First();
        var sim = CombatSimulationFactory.TryCreate(
            battle,
            party,
            registry,
            new HostRng(42, "invariants-test"),
            runSeed: 42,
            runRuleIds: null,
            scriptHost: null,
            modId: "base.game",
            catalog: new CombatRuleCatalog(),
            out var error);
        Assert.That(sim, Is.Not.Null, error);
        sim!.AdvancePhase();
        return sim;
    }
}
