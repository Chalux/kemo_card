using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Debug;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

/// <summary>
/// Run 调试面板的操作语义。逻辑层刻意不依赖 Godot，因此每条调试动作的
/// 「给了什么 / 改了什么 / 在哪一步失败」都能在这里直接断言。
/// </summary>
[TestFixture]
public sealed class RunDebugServiceTests
{
    private const string StoryId = "story.test";
    private const string HpCardId = "card.hp";
    private const string ExtraCardId = "card.extra";
    private const string EnemyId = "enemy.test";
    private const string BattleId = "battle.test";
    private const string ScriptEventId = "event.script";
    private const string DataEventId = "event.data";
    private const string PassiveBuffId = "buff.debug_passive";
    private const string ActiveSkillId = "skill.debug_active";
    private const string OrbId = "blue";
    private const int Seed = 20260915;

    private static readonly string[] HeroIds = ["hero.a", "hero.b", "hero.c", "hero.d"];

    #region 卡牌

    [Test]
    public void ListCards_returns_definitions_sorted_by_id()
    {
        var (service, _, _) = Build();

        var cards = service.ListCards();

        Assert.That(cards.Select(c => c.Id), Is.EqualTo(new[] { ExtraCardId, HpCardId }));
    }

    [Test]
    public void GrantCard_adds_to_collection_and_role_pool()
    {
        var (service, controller, _) = Build();

        var result = service.GrantCard(HpCardId);

        Assert.That(result.Ok, Is.True);
        Assert.That(controller.State.CanUseCard(HpCardId), Is.True);
        Assert.That(controller.State.GetRoleCardPool(ERole.Support), Does.Contain(HpCardId));
    }

    [Test]
    public void GrantCard_rejects_unknown_card()
    {
        var (service, controller, _) = Build();

        var result = service.GrantCard("card.nope");

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Message, Does.Contain("card.nope"));
        Assert.That(controller.State.CanUseCard("card.nope"), Is.False);
    }

    [Test]
    public void GrantCard_rejects_blank_id()
    {
        var (service, _, _) = Build();

        Assert.That(service.GrantCard("  ").Ok, Is.False);
    }

    [Test]
    public void RevokeCard_removes_from_collection_and_role_pool()
    {
        var (service, controller, _) = Build();
        service.GrantCard(HpCardId);

        var result = service.RevokeCard(HpCardId);

        Assert.That(result.Ok, Is.True);
        Assert.That(controller.State.CanUseCard(HpCardId), Is.False);
        Assert.That(controller.State.GetRoleCardPool(ERole.Support), Does.Not.Contain(HpCardId));
    }

    [Test]
    public void GrantCard_is_idempotent_for_existing_card()
    {
        var (service, controller, _) = Build();
        service.GrantCard(ExtraCardId);

        var again = service.GrantCard(ExtraCardId);

        Assert.That(again.Ok, Is.True);
        Assert.That(controller.State.GetRoleCardPool(ERole.Attack).Count(id => id == ExtraCardId), Is.EqualTo(1));
    }

    #endregion

    #region 角色

    [Test]
    public void GrantCharacter_adds_to_pool_and_auto_deploys()
    {
        var (service, controller, _) = Build();

        var result = service.GrantCharacter(HeroIds[0]);

        Assert.That(result.Ok, Is.True);
        Assert.That(controller.State.CharacterPool, Has.Count.EqualTo(1));
        Assert.That(
            controller.State.ActiveParty[0]?.DefinitionId,
            Is.EqualTo(HeroIds[0]),
            "队伍有空位时获得角色自动上阵");
    }

    [Test]
    public void GrantCharacter_deploys_when_slot_given()
    {
        var (service, controller, _) = Build();

        var result = service.GrantCharacter(HeroIds[1], deploySlot: 2);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(controller.State.ActiveParty[2], Is.Not.Null);
        Assert.That(controller.State.ActiveParty[2]!.DefinitionId, Is.EqualTo(HeroIds[1]));
        Assert.That(controller.State.ActiveParty[0], Is.Null, "自动上阵的槽位要让给指定槽位");
    }

    [Test]
    public void GrantCharacter_rejects_unknown_character()
    {
        var (service, _, _) = Build();

        var result = service.GrantCharacter("hero.nope");

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Message, Does.Contain("hero.nope"));
    }

    [Test]
    public void DeployCharacter_finds_pool_instance_by_definition_id()
    {
        var (service, controller, _) = Build();
        service.GrantCharacter(HeroIds[0]);
        service.GrantCharacter(HeroIds[1]);

        var result = service.DeployCharacter(HeroIds[1], RunConstants.SlotCount - 1);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(controller.State.ActiveParty[^1]!.DefinitionId, Is.EqualTo(HeroIds[1]));
    }

    [Test]
    public void DeployCharacter_rejects_character_not_in_pool()
    {
        var (service, _, _) = Build();

        var result = service.DeployCharacter(HeroIds[0], 0);

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Message, Does.Contain("请先「加入角色池」"));
    }

    [Test]
    public void FillPartyFromPool_fills_every_slot_when_pool_is_big_enough()
    {
        var (service, controller, _) = Build();
        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }

        var result = service.FillPartyFromPool();

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(controller.State.ValidateParty(), Is.True);
        Assert.That(
            controller.State.ActiveParty.Select(c => c!.InstanceId).Distinct().Count(),
            Is.EqualTo(RunConstants.SlotCount),
            "同一个角色实例不得占用多个槽位");
    }

    [Test]
    public void FillPartyFromPool_reports_failure_when_pool_is_empty()
    {
        var (service, controller, _) = Build();

        var result = service.FillPartyFromPool();

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Message, Does.Contain("没有空闲角色"));
        Assert.That(controller.State.ValidateParty(), Is.False);
    }

    #endregion

    #region 战斗

    [Test]
    public void StartBattle_prepares_party_and_enters_battle()
    {
        var (service, controller, _) = Build();
        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }

        var result = service.StartBattle(BattleId);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Battle));
        Assert.That(result.Message, Does.Contain(BattleId));
    }

    [Test]
    public void StartBattle_uses_the_supplied_seed()
    {
        var (service, controller, _) = Build();
        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }

        Assert.That(service.StartBattle(BattleId, seed: 424242).Ok, Is.True);

        Assert.That(controller.Simulation!.RunSeed, Is.EqualTo(424242));
    }

    [Test]
    public void StartBattle_defaults_to_run_seed_and_randomizes_when_checked()
    {
        var (service, controller, _) = Build();
        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }

        Assert.That(service.StartBattle(BattleId).Ok, Is.True);
        Assert.That(
            controller.Simulation!.RunSeed,
            Is.EqualTo(controller.State.RunSeed),
            "种子留空且未勾选：沿用 RunSeed + run_debug 流");

        Assert.That(service.EndBattle(won: false).Ok, Is.True);
        Assert.That(service.StartBattle(BattleId, seed: null, useRandomSeed: true).Ok, Is.True);
        Assert.That(
            controller.Simulation!.RunSeed,
            Is.Not.EqualTo(controller.State.RunSeed),
            "种子留空但勾选随机种子：换一局随机流");
    }

    [Test]
    public void StartBattle_rejects_unknown_battle()
    {
        var (service, controller, _) = Build();

        var result = service.StartBattle("battle.nope");

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Message, Does.Contain("battle.nope"));
        Assert.That(controller.State.Phase, Is.Not.EqualTo(ERunPhase.Battle));
    }

    [Test]
    public void StartBattle_starts_with_a_single_deployed_character()
    {
        var (service, controller, _) = Build();
        service.GrantCharacter(HeroIds[0]);

        var result = service.StartBattle(BattleId);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Battle));
        Assert.That(controller.Simulation!.PlayerTeam.Characters, Has.Count.EqualTo(1));
    }

    [Test]
    public void StartBattle_restores_the_previous_phase_when_the_run_rejects_the_battle()
    {
        var (service, controller, _) = Build();
        foreach (var hero in HeroIds)
            service.GrantCharacter(hero);
        controller.State.Phase = ERunPhase.Reward;
        controller.State.AddBattleRecord(new BattleRecordDto
        {
            Ring = controller.State.CurrentRing,
            BattleId = BattleId,
            Won = true,
        });

        var result = service.StartBattle(BattleId);

        Assert.That(result.Ok, Is.False);
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Reward), "调试开战失败必须还原原来的 Run 阶段");
    }

    [Test]
    public void StartBattle_bypasses_phase_but_keeps_production_pipeline()
    {
        var (service, controller, _) = Build();
        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }

        // 调试前阶段是 Event（由 Build 的 CreateRun 决定），StartBattle 必须自己补到 Reward。
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Event));

        var result = service.StartBattle(BattleId);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(result.Message, Does.Contain("1 波"), "必须报出内容里真实的波次，说明走的是内容定义");
    }

    [Test]
    public void StartBattle_rejects_when_a_battle_is_already_active()
    {
        var (service, controller, _) = Build();
        foreach (var hero in HeroIds)
            service.GrantCharacter(hero);
        Assert.That(service.StartBattle(BattleId).Ok, Is.True);

        var result = service.StartBattle(BattleId);
        var phaseResult = service.SetPhase(ERunPhase.Event);
        var eventResult = service.TriggerEvent(DataEventId);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Message, Does.Contain("已有战斗"));
            Assert.That(phaseResult.Ok, Is.False);
            Assert.That(eventResult.Ok, Is.False);
            Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Battle));
            Assert.That(controller.Simulation, Is.Not.Null, "调试操作不得留下幽灵模拟器或关闭战斗");
        });
    }

    [Test]
    public void SetPhase_rejects_combat_phases_without_a_simulation()
    {
        var (service, controller, _) = Build();

        var battle = service.SetPhase(ERunPhase.Battle);
        var battleEnd = service.SetPhase(ERunPhase.BattleEnd);

        Assert.Multiple(() =>
        {
            Assert.That(battle.Ok, Is.False);
            Assert.That(battleEnd.Ok, Is.False);
            Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Event));
        });
    }

    [Test]
    public void StartBattle_failure_does_not_restore_a_combat_phase_without_a_simulation()
    {
        var (service, controller, registry) = Build();
        foreach (var hero in HeroIds)
            service.GrantCharacter(hero);
        registry.Store.BattlesMutable[BattleId] = new BattleDto
        {
            Id = BattleId,
            Waves = [],
        };
        controller.ForceSetPhase(ERunPhase.BattleEnd);

        var result = service.StartBattle(BattleId);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Event),
                "没有模拟器的战斗阶段不能作为失败恢复目标");
        });
    }

    [Test]
    public void EndBattle_resolves_battle_and_returns_to_ring_end()
    {
        var (service, controller, _) = Build();
        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }

        service.StartBattle(BattleId);
        var result = service.EndBattle(won: true);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.RingEnd));
    }

    [Test]
    public void EndBattle_rejects_when_not_in_battle()
    {
        var (service, controller, _) = Build();

        var result = service.EndBattle(won: true);

        Assert.That(result.Ok, Is.False);
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Event));
    }

    #endregion

    #region 事件

    [Test]
    public void TriggerEvent_sets_phase_and_records_flag()
    {
        var (service, controller, _) = Build();

        var result = service.TriggerEvent(DataEventId);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Event));
        foreach (var state in controller.State.PlayerStates)
        {
            Assert.That(
                state.GetEventFlag<string>("debug.lastTriggeredEventId"),
                Is.EqualTo(DataEventId),
                "每个槽位都要留下可随存档往返的事件标记");
        }

        Assert.That(result.Message, Does.Contain("事件运行时未实现"), "必须显式说明不会弹窗，避免误判为脚本没跑");
    }

    [Test]
    public void TriggerEvent_runs_script_when_declared()
    {
        var host = new RecordingScriptHost();
        var (service, _, _) = Build(host);

        var result = service.TriggerEvent(ScriptEventId);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(host.Calls, Is.EqualTo(1));
        Assert.That(host.LastModId, Is.EqualTo("test.mod"), "脚本按事件归属 mod 执行");
        Assert.That(host.LastPath, Is.EqualTo("effects/event.ts"));
        Assert.That(host.LastScriptEntry, Is.EqualTo("execute"));
        Assert.That(result.Message, Does.Contain("产出 1 条效果"));
    }

    [Test]
    public void TriggerEvent_reports_missing_script_without_failing()
    {
        var host = new RecordingScriptHost();
        var (service, _, _) = Build(host);

        var result = service.TriggerEvent(DataEventId);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(host.Calls, Is.Zero);
        Assert.That(result.Message, Does.Contain("未声明 ScriptPath"));
    }

    [Test]
    public void TriggerEvent_rejects_unknown_event()
    {
        var (service, _, _) = Build();

        var result = service.TriggerEvent("event.nope");

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Message, Does.Contain("event.nope"));
    }

    #endregion

    #region 通用

    [Test]
    public void AddGold_rejects_non_positive_amount()
    {
        var (service, controller, _) = Build();

        Assert.That(service.AddGold(0).Ok, Is.False);
        Assert.That(controller.GetGold(), Is.Zero);
    }

    [Test]
    public void SetRing_accepts_in_range_and_rejects_out_of_range()
    {
        var (service, controller, _) = Build();

        Assert.That(service.SetRing(3).Ok, Is.True);
        Assert.That(controller.State.CurrentRing, Is.EqualTo(3));

        Assert.That(service.SetRing(0).Ok, Is.False);
        Assert.That(service.SetRing(controller.State.MaxRing + 1).Ok, Is.False);
        Assert.That(controller.State.CurrentRing, Is.EqualTo(3), "越界时不得改动环数");
    }

    [Test]
    public void SetPhase_sets_phase()
    {
        var (service, controller, _) = Build();

        var result = service.SetPhase(ERunPhase.Reward);

        Assert.That(result.Ok, Is.True);
        Assert.That(controller.State.Phase, Is.EqualTo(ERunPhase.Reward));
    }

    #endregion

    #region 角色与检查

    [Test]
    public void InspectBattle_reports_no_battle_before_start()
    {
        var (service, _, _) = Build();

        Assert.That(service.InspectBattle(), Does.Contain("没有进行中的战斗"));
    }

    [Test]
    public void InspectBattle_reports_battle_summary_after_start()
    {
        var (service, _, _) = Build();
        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }
        service.StartBattle(BattleId);

        var text = service.InspectBattle();

        Assert.That(text, Does.Contain(BattleId));
        Assert.That(text, Does.Contain("波 1/1"), "报出真实波次进度");
        Assert.That(text, Does.Contain("回合"), "报出回合与阶段");
        Assert.That(text, Does.Contain("充能球 0/7"), "报出充能球队列状态");
    }

    [Test]
    public void AddSkillProgress_grants_and_clamps_to_character_cap()
    {
        var (service, controller, _) = Build();

        Assert.That(service.AddSkillProgress(0, 1).Ok, Is.False, "未开战时报明原因");

        foreach (var hero in HeroIds)
            service.GrantCharacter(hero);
        service.StartBattle(BattleId);

        Assert.That(service.AddSkillProgress(0, 0).Ok, Is.False, "增量必须为正");
        Assert.That(service.AddSkillProgress(99, 1).Ok, Is.False, "越界槽位");

        var character = controller.Simulation!.PlayerTeam.Characters[1];
        var before = character.SkillCounter;
        var result = service.AddSkillProgress(1, 2);
        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(character.SkillCounter, Is.EqualTo(before + 2));
        Assert.That(result.Message, Does.Contain($"{character.SkillCounter}/{character.SkillCounterCap}"));

        var capped = service.AddSkillProgress(1, 10);
        Assert.That(capped.Ok, Is.True, capped.Message);
        Assert.That(character.SkillCounter, Is.EqualTo(character.SkillCounterCap), "不超过 Cap");
    }

    [Test]
    public void AddCornOnNextBallFirstHit_requires_battle_and_queued_ball()
    {
        var (service, _, _) = Build();

        var withoutBattle = service.AddCornOnNextBallFirstHit(5);
        Assert.That(withoutBattle.Ok, Is.False);
        Assert.That(withoutBattle.Message, Does.Contain("不在战斗中"));

        foreach (var hero in HeroIds)
            service.GrantCharacter(hero);
        service.StartBattle(BattleId);

        var result = service.AddCornOnNextBallFirstHit(5);

        Assert.That(result.Ok, Is.True, result.Message);
        Assert.That(result.Message, Does.Contain("5"));
        Assert.That(service.AddCornOnNextBallFirstHit(0).Ok, Is.False, "数量必须为正");
    }

    #endregion

    #region 充能球

    [Test]
    public void GrantOrb_reports_failure_without_battle_or_unknown_type()
    {
        var (service, _, _) = Build();

        Assert.That(service.GrantOrb(OrbId).Ok, Is.False, "未开战时报明原因");
        Assert.That(service.GrantOrb(OrbId).Message, Does.Contain("没有进行中的战斗"));

        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }
        service.StartBattle(BattleId);

        var unknown = service.GrantOrb("orb.missing");

        Assert.That(unknown.Ok, Is.False);
        Assert.That(unknown.Message, Does.Contain("orb.missing"));
    }

    [Test]
    public void GrantOrb_enqueues_into_shared_queue_and_TriggerOrbs_resolves_it()
    {
        var (service, _, _) = Build();
        foreach (var hero in HeroIds)
        {
            service.GrantCharacter(hero);
        }
        service.StartBattle(BattleId);

        Assert.That(service.TriggerOrbs().Ok, Is.False, "空队列不可触发");

        Assert.That(service.GrantOrb(OrbId, count: 3, producerSlot: 1).Ok, Is.True);
        Assert.That(service.TriggerOrbs().Ok, Is.False, "不足门槛不可触发");

        Assert.That(service.GrantOrb(OrbId, producerSlot: 2).Ok, Is.True);
        var triggered = service.TriggerOrbs();

        Assert.That(triggered.Ok, Is.True, triggered.Message);
        Assert.That(triggered.Message, Does.Contain($"{OrbId}×4"));
        Assert.That(service.InspectBattle(), Does.Contain("充能球 0/7"), "触发后队列清空");
    }

    #endregion

    #region 装配

    private static (RunDebugService Service, RunController Controller, GameDefinitionRegistry Registry) Build(
        IContentEffectScriptHost? scriptHost = null)
    {
        var registry = CreateRegistry();
        var controller = new RunController(new RunMod { MaxRing = 5 });
        controller.CreateRun(StoryId, new HostRng(Seed, "test"), []);

        return (new RunDebugService(controller, registry, scriptHost), controller, registry);
    }

    private static GameDefinitionRegistry CreateRegistry()
    {
        var characters = new Dictionary<string, CharacterDto>(StringComparer.Ordinal);
        foreach (var hero in HeroIds)
        {
            characters[hero] = new CharacterDto
            {
                Id = hero,
                Cards = [HpCardId],
                Passives = hero == HeroIds[0]
                    ? [new PassiveRefDto { BuffId = PassiveBuffId }]
                    : [],
                ActiveSkillChain = hero == HeroIds[1]
                    ? [new ActiveSkillChainEntryDto { SkillId = ActiveSkillId, Cooldown = 5 }]
                    : [],
            };
        }

        var definitions = ModDefinitionsBundle.Empty with
        {
            Buffs = new Dictionary<string, BuffDto>(StringComparer.Ordinal)
            {
                // hero.a 的被动目标 buff：不注册的话内容校验会把整个角色定义剔除。
                [PassiveBuffId] = new() { Id = PassiveBuffId, DurationType = EBuffDurationType.Permanent },
            },
            Skills = new Dictionary<string, SkillDto>(StringComparer.Ordinal)
            {
                // hero.b 的主动技链引用：用于验证调试面板增加技能进度。
                [ActiveSkillId] = new() { Id = ActiveSkillId },
            },
            OrbTypes = new Dictionary<string, OrbTypeDto>(StringComparer.Ordinal)
            {
                // 调试面板的充能球操作需要内容里有球类型。
                [OrbId] = new()
                {
                    Id = OrbId,
                    DisplayNameId = "orb.blue.name",
                    DamageKind = EDamageKind.Elemental,
                    Element = EElement.Blue,
                    PerOrbAmount = 6,
                    AttackBonusScale = 1,
                },
            },
            Cards = new Dictionary<string, CardDto>(StringComparer.Ordinal)
            {
                [HpCardId] = new() { Id = HpCardId, Role = ERole.Support, Stats = new CardStatBlockDto { HpCap = 10 } },
                [ExtraCardId] = new() { Id = ExtraCardId, Role = ERole.Attack, Stats = new CardStatBlockDto { HpCap = 4 } },
            },
            Characters = characters,
            Enemies = new Dictionary<string, EnemyDto>(StringComparer.Ordinal)
            {
                [EnemyId] = new() { Id = EnemyId, MaxHp = 10 },
            },
            Battles = new Dictionary<string, BattleDto>(StringComparer.Ordinal)
            {
                [BattleId] = new()
                {
                    Id = BattleId,
                    Waves =
                    [
                        new BattleWaveDto
                        {
                            EnemySpawns = [new EnemySpawnDto { EnemyId = EnemyId, Count = 1 }],
                        },
                    ],
                },
            },
            Events = new Dictionary<string, EventDto>(StringComparer.Ordinal)
            {
                [ScriptEventId] = new()
                {
                    Id = ScriptEventId,
                    EventKind = EEventKind.Script,
                    ScriptPath = "effects/event.ts",
                },
                // Data 事件必须至少有一个选项，否则内容校验会直接把它剔除。
                [DataEventId] = new()
                {
                    Id = DataEventId,
                    EventKind = EEventKind.Data,
                    Pages = [new EventPageDto { TextId = "event.data.page0" }],
                    Options = [new EventOptionDto { OptionId = "opt.a", LabelId = "event.data.opt.a" }],
                },
            },
        };

        var registry = new GameDefinitionRegistry();
        registry.Rebuild([new ModContentBundle("test.mod", definitions)], out _);
        return registry;
    }

    private sealed class RecordingScriptHost : IContentEffectScriptHost
    {
        public int Calls { get; private set; }

        public string? LastModId { get; private set; }

        public string? LastPath { get; private set; }

        public string? LastScriptEntry { get; private set; }

        public bool TryExecute(
            string modId,
            string scriptPath,
            string scriptEntry,
            IReadOnlyDictionary<string, object>? context,
            out IReadOnlyList<Dictionary<string, object>> proposedEffects)
        {
            Calls++;
            LastModId = modId;
            LastPath = scriptPath;
            LastScriptEntry = scriptEntry;
            proposedEffects = [new Dictionary<string, object>(StringComparer.Ordinal) { ["kind"] = "Damage" }];
            return true;
        }
    }

    #endregion
}