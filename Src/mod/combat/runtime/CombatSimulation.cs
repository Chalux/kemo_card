using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Mod.Combat.Ai;
using KemoCard.Mod.Combat.Buffs;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Effects;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.NormalAttack;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Combat.Gas;

namespace KemoCard.Mod.Combat.Runtime;

public sealed partial class CombatSimulation : IDisposable
{
    public int BlockedUnselectedDiscardCount { get; private set; }
    internal void CountBlockedUnselectedDiscard() => BlockedUnselectedDiscardCount++;
    internal List<HandCardChoice>? SelectedDiscardCards { get; set; }
    internal List<AssignedDiscard>? PlannedDiscards { get; set; }
    private readonly ShieldLifecycle _shieldLifecycle;
    internal float CurrentOrbHealingBonus { get; set; }
    private readonly CombatStateMachine _stateMachine;
    private readonly TeamMaxHealthCoordinator _teamMaxHealthCoordinator;
    private readonly List<PlayedCardRecord> _playedThisTurn = [];
    private readonly Dictionary<string, int> _orbsTriggeredThisTurn = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TempCardModifier> _tempCardModifiers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _mirroredCards = new(StringComparer.Ordinal);
    private readonly HashSet<int> _activeSkillCastCharactersThisTurn = [];
    private readonly Dictionary<int, int> _actionDelayLastTurn = [];
    private int _counterattackRecursionDepth;
    private int _counterattackDeferDepth;
    private readonly List<int> _deferredCounterattacks = [];
    private readonly List<DeferredFireLaser> _deferredFireLasers = [];
    private readonly List<CombatReplayEntry> _replayLog = [];

    private readonly List<PendingLeapPlay> _pendingLeapPlays = [];
    private bool _flushingLeapPlays;
    private readonly record struct PendingLeapPlay(int CharacterIndex, CardDto Card, int SlotIndex, string? RuntimeInstanceId);

    public sealed record TurnStartDiscardRequest(int CharacterIndex, int MinCount, int MaxCount, int DrawMultiplier);
    private readonly Queue<TurnStartDiscardRequest> _queuedTurnStartDiscards = new();
    public TurnStartDiscardRequest? PendingTurnStartDiscard { get; private set; }

    internal void QueueTurnStartDiscard(int characterIndex, int minCount, int maxCount, int drawMultiplier) =>
        _queuedTurnStartDiscards.Enqueue(new TurnStartDiscardRequest(characterIndex, Math.Max(0, minCount), Math.Max(minCount, maxCount), Math.Max(1, drawMultiplier)));

    internal void ActivateNextTurnStartDiscard()
    {
        PendingTurnStartDiscard = null;
        while (_queuedTurnStartDiscards.Count > 0)
        {
            var next = _queuedTurnStartDiscards.Dequeue();
            if (next.MaxCount <= 0 || PlayerTeam.CardPiles.HandCount == 0)
                continue;
            PendingTurnStartDiscard = next;
            break;
        }
    }

    internal void ClearPendingTurnStartDiscard()
    {
        PendingTurnStartDiscard = null;
        _queuedTurnStartDiscards.Clear();
    }

    /// <summary>[跃迁]（<c>kw.leap</c>）：弃置后登记一张待免费自动打出的卡（弃牌归账 / onCardDiscarded 之后再统一结算）。</summary>
    internal void EnqueueLeapPlay(int characterIndex, CardDto card, int slotIndex, string? runtimeInstanceId) =>
        _pendingLeapPlays.Add(new PendingLeapPlay(characterIndex, card, slotIndex, runtimeInstanceId));

    /// <summary>[跃迁]：顺序结算全部待自动打出的卡；重入时只入队，由最外层循环消费（配合 EffectExecutionBudget 防环）。</summary>
    internal void FlushLeapPlays()
    {
        if (_flushingLeapPlays)
            return;

        // 整个队列共用一层预算作用域：即使从层级 0 进入，_depth 也保持 > 0，
        // 跨卡累积步数直到预算耗尽，避免每张卡重置步数而无限循环。
        using var flushScope = EffectBudget.TryEnter();
        if (flushScope is null)
        {
            _pendingLeapPlays.Clear();
            return;
        }

        _flushingLeapPlays = true;
        try
        {
            while (_pendingLeapPlays.Count > 0)
            {
                var play = _pendingLeapPlays[0];
                _pendingLeapPlays.RemoveAt(0);
                CombatStateMachine.ResolveFreePlayedCard(this, play.CharacterIndex, play.Card, play.SlotIndex, play.RuntimeInstanceId);
            }
        }
        finally
        {
            _flushingLeapPlays = false;
        }
    }

    private readonly record struct DeferredFireLaser(CombatTargetRef Source, IReadOnlyDictionary<string, object> Parameters);

    /// <summary>登记一条延迟到本轮弹珠阶段结束时统一发射的镭射（参数做快照，避免后续覆盖改动原字典）。</summary>
    internal void EnqueueDeferredFireLaser(CombatTargetRef source, IReadOnlyDictionary<string, object> parameters) =>
        _deferredFireLasers.Add(new DeferredFireLaser(source, new Dictionary<string, object>(parameters, StringComparer.Ordinal)));

    /// <summary>丢弃尚未发射的延迟镭射（跨波 / 跨回合 / 终局时不泄漏到后续弹珠阶段）。</summary>
    internal void ClearDeferredFireLasers() => _deferredFireLasers.Clear();

    /// <summary>发射全部已登记的延迟镭射；命中记分直接写入当前弹珠轮，随后的结算会使用更新后的 Count / HealCount。</summary>
    internal void FlushDeferredFireLasers(bool allowSpawn = true)
    {
        // 镭射命中可能触发钩子再次登记延迟镭射（如充能钉 / 连锁钩子），循环消费直到清空。
        const int maxPasses = 64;
        for (var pass = 0; pass < maxPasses && _deferredFireLasers.Count > 0; pass++)
        {
            var pending = _deferredFireLasers.ToArray();
            _deferredFireLasers.Clear();
            foreach (var laser in pending)
                SkillActionExecutor.ExecuteFireLaser(
                    this, laser.Source, laser.Parameters, ignoreDeferral: true, allowSpawn: allowSpawn);
        }

        // 防御：钩子链异常持续登记时丢弃剩余项，避免跨回合残留。
        _deferredFireLasers.Clear();
    }

    public IReadOnlyList<CombatReplayEntry> ReplayLog => _replayLog;
    public int CurrentTurnStartReplayCount { get; private set; }

    public sealed record TempCardModifier(
        int CostDelta = 0,
        bool ExpiresTurnEnd = true,
        int OnPlayCpDelta = 0,
        float OnPlayTeamSkillDamageBonus = 0f);

    /// <summary>统一回合边界，包含幂等收尾、钩子与终局检查。</summary>
    private readonly CombatTurnCoordinator _turnCoordinator;

    public PlayerTeamState PlayerTeam { get; }
    public EnemyTeamState EnemyTeam { get; }
    public CombatRuleEngine Rules { get; }
    public GameDefinitionRegistry Definitions { get; }
    public CombatEffectExecutor EffectExecutor { get; }
    internal EffectExecutionBudget EffectBudget { get; } = new();
    public int RejectedEffectExecutionCount => EffectBudget.RejectedCount;
    public TeamDomainManager DomainManager { get; }
    internal CombatEffectLifecycle EffectLifecycle { get; }
    internal EnemyLifeBarRuntime EnemyLifeBars { get; }
    internal EnemyIntentRuntime EnemyIntents { get; }
    internal EnemySummonRuntime EnemySummons { get; }
    internal BattleMechanismRuntime Mechanisms { get; }
    internal int EnemyPhaseNumber { get; set; }
    internal int EnemyActionIndex { get; set; } = -1;
    internal bool IsInEnemyActionLoop { get; set; }
    public EnemyAiController EnemyAi { get; }
    public IContentEffectScriptHost ScriptHost { get; }

    /// <summary>Buff 运行时：投放/叠层/钩子/时长 tick/驱散 的统一编排入口。</summary>
    public BuffRuntime Buffs { get; }

    /// <summary>充能球运行时：全队共享队列的授予、触发与回合结束产出。</summary>
    public OrbRuntime Orbs { get; }

    /// <summary>普通攻击运行时：每回合卡牌结算完成后自动执行一次（槽位轮转）。</summary>
    public NormalAttackRuntime NormalAttacks { get; }

    /// <summary>
    /// 弹珠盘面与待发队列：独立于卡牌 / 能量；撞钉布局跨回合、跨波保留，
    /// 待发队列与本轮点数在每个玩家回合开始时重置。
    /// </summary>
    public MarbleRuntime Marble { get; }

    /// <summary>
    /// 表现事件日志（规格 §16）：逻辑只在编排层 <c>Emit</c> 值事件，界面 <c>Drain</c> 后自行安排动画。
    /// 始终存在（不是构造参数），逻辑层不知道是否有人消费。
    /// </summary>
    public CombatPresentationLog Presentation { get; }

    /// <summary>本场战斗的日志与统计聚合（伤害占比等），经 <see cref="Presentation"/> 同步记账。</summary>
    public CombatJournal Journal { get; }

    public CombatItemInventory Items { get; set; } = new();

    public string ModId { get; }
    public BattleDto? Battle { get; }
    public int CurrentWaveIndex { get; private set; }
    public int WaveCount => Battle?.Waves.Count ?? 1;
    public bool HasMoreWaves => CurrentWaveIndex + 1 < WaveCount;
    public int TurnNumber { get; private set; } = 1;

    /// <summary>当前波次（阶层）内的回合计数，换波清零；"波内每 N 回合"类钩子按此分档。</summary>
    public int TurnsIntoWave { get; private set; }

    public int RunSeed { get; }
    public ECombatPhase Phase => _stateMachine.Phase;

    /// <summary>首个玩家阶段：当前能量不 +1、不按公式抽牌（规格 §6.2）。</summary>
    public bool IsFirstPlayerPhase { get; private set; } = true;

    /// <summary>开战注入的技能序列，由调用方按规格 §6.1 排好序（被动在前、修饰在后）。</summary>
    public IReadOnlyList<BattleStartSkillEntry> BattleStartSkills { get; }

    /// <summary>开战注入的被动 buff：技能注入之后、冻结 SharedHp 之前挂载。</summary>
    public IReadOnlyList<BattleStartBuffEntry> InitialBuffs { get; }

    /// <summary>规格 §4.6：当前中途弃牌通道；由状态机在进入主动技 / 执行阶段 / 其它上下文时设置。</summary>
    public EDiscardChannel CurrentDiscardChannel { get; private set; } = EDiscardChannel.Other;

    /// <summary>
    /// 当前结算卡牌适用的连携加成（独立乘算）。
    /// 由状态机在单卡结算区间设置，结算完归零——卡牌上下文之外恒为 0。
    /// </summary>
    public float CurrentChainBonus { get; private set; }

    /// <summary>本回合结算区间内各属性的连携人头数快照（结算开始前一次性定档）；区间之外为空。</summary>
    public IReadOnlyDictionary<EElement, int> CurrentChainCounts => _currentChainCounts;

    /// <summary>当前正在结算的卡牌属性位（0 = 不在单卡结算区间内）；连携条件按它取"这张牌的属性"。</summary>
    public int CurrentChainCardElementFlags { get; private set; }

    /// <summary>
    /// 当前正在结算的卡牌类型（<c>null</c> = 不在单卡结算区间内）。
    /// 供「物理攻击的卡牌攻击次数 +N」这类按卡牌类型生效的加成判定（<c>PhysicalCardAttackCount</c>）。
    /// </summary>
    public KemoCard.Domain.Content.Definitions.ECardType? CurrentCardType { get; private set; }

    /// <summary>当前正在结算卡牌的打出者槽位（-1 = 不在单卡结算区间内）。</summary>
    public int CurrentCardSourceIndex { get; private set; } = -1;

    /// <summary>当前正在结算卡牌实际支付的能量费用。</summary>
    public int CurrentCardPaidCost { get; private set; }

    /// <summary>当前正在结算卡牌是否带有 [镜面] 词条。</summary>
    public bool CurrentCardHasMirror { get; private set; }

    /// <summary>本回合上一张打出卡牌的支付费用（用于精准费用联动）。</summary>
    public int? PreviousCardPaidCostThisTurn { get; private set; }

    /// <summary>渐强等级（§3.6）：连续 +1 递增出牌时累加，否则重置为 1。</summary>
    public int CrescendoLevel { get; private set; }

    /// <summary>渐弱等级：连续 -1 递减出牌时累加，否则重置为 1。</summary>
    public int DecrescendoLevel { get; private set; }

    /// <summary>渐强 / 渐弱追踪用的上一张打出卡牌费用。</summary>
    public int? LastPlayedCardCost { get; private set; }

    /// <summary>当前是否处于 C 技能结算上下文。</summary>
    public bool IsInCSkillContext { get; private set; }

    /// <summary>当前 C 技结算时的 C-Count。</summary>
    public int CurrentCCount { get; private set; }

    /// <summary>当前 C 技结算时的 C 技效果增幅倍率（1 + CSkillPowerScale）。</summary>
    public float CurrentCSkillPowerScale { get; private set; } = 1f;

    /// <summary>本回合累计弃置手牌张数。</summary>
    public int DiscardedCountThisTurn { get; private set; }

    /// <summary>本回合是否触发过反击 / 上回合是否触发过反击。</summary>
    public bool CounteredThisTurn { get; private set; }
    public bool CounteredLastTurn { get; private set; }
    public CardDto? LastSettledCard { get; private set; }
    public int LastSettledCardOwnerIndex { get; private set; } = -1;
    internal IReadOnlyList<CombatTargetRef> LastSettledCardTargets { get; private set; } = [];
    internal bool IsRepeatingCard { get; set; }
    /// <summary>上一回合结束时的总 Count（弹珠攻击 Count + 治疗 HealCount）。</summary>
    public double LastTurnTotalMarbleCount { get; private set; }
    internal IReadOnlyCollection<string>? CurrentKilledEnemyTags { get; set; }

    /// <summary>上回合是否触发过充能撞钉。</summary>
    public bool ChargePegTriggeredLastTurn { get; private set; }

    /// <summary>下回合首颗弹珠额外点数加成。</summary>
    public int NextTurnFirstBallPointsBonus { get; private set; }

    /// <summary>本回合由临时费用加成触发的 CP 阈值偏移。</summary>
    public int TurnCpOffsetBonus { get; private set; }

    /// <summary>本回合由临时费用加成触发的全队技能伤害加成。</summary>
    public float TurnTeamSkillDamageBonus { get; private set; }

    /// <summary>是否处于反击伤害结算上下文（防反击弹幕递归触发）。</summary>
    public bool IsInCounterattackScope => _counterattackRecursionDepth > 0;

    private IReadOnlyDictionary<EElement, int> _currentChainCounts =
        new Dictionary<EElement, int>();

    /// <summary>规格 §4.3：战斗中途即时抽牌被拒绝的次数（诊断计数器，禁止 GD.Print）。</summary>
    public int BlockedMidDrawCount { get; private set; }

    internal HostRng EnemyAiRng { get; }
    internal HostRng DrawRng { get; }

    /// <summary>执行阶段单体目标失效时的均匀重选流（规格 §2.4）。</summary>
    internal HostRng RetargetRng { get; }
    internal int RandomTargetSkillCasts { get; private set; }
    internal void RecordRandomTargetSkillCast() => RandomTargetSkillCasts++;

    /// <summary>规格 §4.6：中途弃牌独立随机流。</summary>
    internal HostRng DiscardRng { get; }

    /// <summary>充能球回合结束产出（平局随机）独立随机流。</summary>
    internal HostRng OrbRng { get; }

    /// <summary>弹珠开战随机抽取预设撞钉点位的独立随机流。</summary>
    internal HostRng MarbleRng { get; }

    public CombatSimulation(
        PlayerTeamState playerTeam,
        EnemyTeamState enemyTeam,
        CombatRuleEngine rules,
        GameDefinitionRegistry definitions,
        ECombatPhase initialPhase = ECombatPhase.BattleStart,
        int runSeed = 1,
        BattleDto? battle = null,
        int currentWaveIndex = 0,
        EnemyAiScriptInvoker? enemyAiScriptInvoker = null,
        IContentEffectScriptHost? scriptHost = null,
        string modId = "test.mod",
        IReadOnlyList<BattleStartSkillEntry>? battleStartSkills = null,
        IReadOnlyList<BattleStartBuffEntry>? initialBuffs = null)
    {
        ArgumentNullException.ThrowIfNull(playerTeam);
        ArgumentNullException.ThrowIfNull(enemyTeam);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentException.ThrowIfNullOrWhiteSpace(modId);
        PlayerTeam = playerTeam;
        EnemyTeam = enemyTeam;
        Journal = new CombatJournal(playerTeam.Characters.Count);
        Presentation = new CombatPresentationLog(RecordPresentationEvent);
        Rules = rules;
        Definitions = definitions;
        Battle = battle;
        CurrentWaveIndex = currentWaveIndex;
        RunSeed = runSeed;
        ScriptHost = scriptHost ?? new NullContentEffectScriptHost();
        ModId = modId;
        BattleStartSkills = battleStartSkills ?? [];
        InitialBuffs = initialBuffs ?? [];
        EnemyAiRng = new HostRng(runSeed, "combat.ai");
        DrawRng = new HostRng(runSeed, "combat.draw");
        RetargetRng = new HostRng(runSeed, "combat.retarget");
        DiscardRng = new HostRng(runSeed, "combat.discard");
        OrbRng = new HostRng(runSeed, "combat.orb");
        MarbleRng = new HostRng(runSeed, "combat.marble");
        EffectExecutor = new CombatEffectExecutor(definitions);
        Buffs = new BuffRuntime(definitions, EffectExecutor);
        EffectExecutor.AttachBuffRuntime(Buffs);
        Orbs = new OrbRuntime(definitions);
        NormalAttacks = new NormalAttackRuntime();
        var marbleConfig = MarblePhysicsConfig.Default;
        var initialPegs = MarbleBoardLayout.CreateRandomPegs(
            marbleConfig,
            marbleConfig.InitialPegCount,
            MarbleRng.NextInt);
        Marble = new MarbleRuntime(marbleConfig, initialPegs, MarbleRng.NextInt);
        Marble.AddPegHook(new CombatMarblePegHook(this));
        foreach (var ch in PlayerTeam.Characters)
            ch.BindPegColorCountQuery(color => Marble.CountPegsByColor(color));
        DomainManager = new TeamDomainManager(this);
        EffectLifecycle = new CombatEffectLifecycle(this);
        EnemyLifeBars = new EnemyLifeBarRuntime(this);
        EnemyIntents = new EnemyIntentRuntime(this);
        EnemySummons = new EnemySummonRuntime(this);
        Mechanisms = new BattleMechanismRuntime(this);
        EffectLifecycle.AttachHolders();
        EnemyAi = new EnemyAiController(definitions, enemyAiScriptInvoker, modId, runSeed);
        _teamMaxHealthCoordinator = new TeamMaxHealthCoordinator(PlayerTeam);
        _stateMachine = new CombatStateMachine(initialPhase);
        _turnCoordinator = new CombatTurnCoordinator(this);
        _shieldLifecycle = new ShieldLifecycle(this);
        PlayerTeam.OnSharedHpChanged = () => Buffs.RefreshTeamHpDormancy(this);
        if (initialPhase == ECombatPhase.Player)
            Marble.BeginTurn(TurnNumber, PlayerTeam.Characters.Count);
    }

    /// <summary>表现事件同步观察者：日志与统计必须在入队时记账，不依赖界面是否 Drain。</summary>
    private void RecordPresentationEvent(CombatPresentationEvent presentationEvent) =>
        Journal.Record(presentationEvent, this);

    public CombatApplyResult TryApply(ICombatCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var prevTurn = TurnNumber;
        var result = _stateMachine.TryApply(this, command);
        if (result.Success)
        {
            if (Phase == ECombatPhase.Player)
                EnemyIntents.RefreshAll();
            _replayLog.Add(new CombatReplayCommandEntry(command));
            if (TurnNumber != prevTurn && Phase == ECombatPhase.Player)
                CurrentTurnStartReplayCount = _replayLog.Count;
        }
        return result;
    }

    public CombatContext CreateContext() => new(this, TurnNumber);

    internal void TransitionTo(ECombatPhase phase)
    {
        var previous = _stateMachine.Phase;
        if (previous == ECombatPhase.Marble && phase != previous)
        {
            Marble.RecallBalls();
            // 正常离场（FinishIfMarblesEmpty / EndMarblesEarly）已先发射延迟镭射；此处兜底清掉被清波/终局跳过的残留。
            ClearDeferredFireLasers();
        }
        if (phase == ECombatPhase.Enemy && previous != phase)
            EnemyActionIndex = -1;
        _stateMachine.TransitionTo(phase);
        if (previous != phase)
            Presentation.Emit(new PhaseChangedEvent(previous, phase, TurnNumber));
    }

    public void AdvancePhase()
    {
        var prevTurn = TurnNumber;
        var prevPhase = Phase;
        _stateMachine.Advance(this);
        if (prevPhase != Phase || prevTurn != TurnNumber)
        {
            _replayLog.Add(CombatReplayAdvancePhaseEntry.Instance);
            if (TurnNumber != prevTurn && Phase == ECombatPhase.Player)
                CurrentTurnStartReplayCount = _replayLog.Count;
        }
    }

    internal void RecordMarbleStep(int prevTurn)
    {
        if (_replayLog.Count > CurrentTurnStartReplayCount && _replayLog[^1] is CombatReplayMarbleStepEntry last)
            _replayLog[^1] = new CombatReplayMarbleStepEntry(last.Steps + 1);
        else
            _replayLog.Add(new CombatReplayMarbleStepEntry(1));

        if (TurnNumber != prevTurn && Phase == ECombatPhase.Player)
            CurrentTurnStartReplayCount = _replayLog.Count;
    }

    internal void Replay(IReadOnlyList<CombatReplayEntry> entries)
    {
        foreach (var entry in entries)
        {
            switch (entry)
            {
                case CombatReplayCommandEntry cmd:
                    var result = TryApply(cmd.Command);
                    if (!result.Success)
                        throw new InvalidOperationException($"战斗重放指令失败：{result.Error}");
                    break;
                case CombatReplayMarbleStepEntry step:
                    for (var i = 0; i < step.Steps; i++)
                        StepMarble();
                    break;
                case CombatReplayAdvancePhaseEntry:
                    AdvancePhase();
                    break;
            }
        }
    }

    /// <summary>
    /// 宿主（战斗界面）在一条玩家指令成功后调用：把不需要玩家输入的相位（轮值普攻 → 敌方）一路推进，
    /// 直到回到玩家阶段或战斗结束。表现事件在此期间持续记入 <see cref="Presentation"/>，界面事后统一播放。
    /// </summary>
    public void AdvanceAutomaticPhases()
    {
        // 每个自动相位各推进一次即回到 Player / 终局；守卫只是防御状态机异常时的死循环。
        var guard = 0;
        while (Phase is ECombatPhase.CardExecution or ECombatPhase.Enemy && guard++ < 8)
            AdvancePhase();
    }

    /// <summary>执行 BattleStart 管线（规格 §6.1），结束后停在首个玩家阶段。</summary>
    public void RunBattleStart() => _stateMachine.RunBattleStart(this);


    internal void MarkFirstPlayerPhaseDone() => IsFirstPlayerPhase = false;

    internal void IncrementTurnNumber() => TurnNumber++;

    internal void IncrementTurnsIntoWave() => TurnsIntoWave++;

    /// <summary>测试与状态机共用：切换当前弃牌通道。</summary>
    public void SetDiscardChannel(EDiscardChannel channel) => CurrentDiscardChannel = channel;

    /// <summary>
    /// 最近一次 <c>DiscardAndRecord</c>（技能动作）<b>实际</b>弃置的张数：请求弃 N 张但可弃池不足时为实际张数，
    /// 一张没弃到记 0。未写入时为 0。
    /// </summary>
    /// <remarks>
    /// 记账语义（2026-09-27「弃 X 张，则下次抽牌 +X」）：<c>DiscardAndRecord</c> 写入
    /// （<see cref="SetLastDiscardCount"/>）；读取方<b>不清账</b>，因此同一账期内可以有多个读取者
    /// （如「按弃牌数补抽」与「按弃牌数扣减行动次数」）看到同一个数值。
    /// 账期与玩家阶段对齐：<c>PlayerPhasePipeline</c> 在每个玩家阶段开始时清一次
    /// （<see cref="ClearLastDiscardCount"/>），主动技在玩家阶段内释放、其弃牌记录因此只在本回合有效，
    /// 不会把上一回合的弃牌数泄漏给下一次读取。
    /// </remarks>
    public int LastDiscardCount { get; private set; }

    /// <summary>当前技能内最近一次吸收的撞钉数量，嵌套技能结束后恢复。</summary>
    internal int LastAbsorbedPegCount { get; set; }

    /// <summary><c>DiscardAndRecord</c> 专用：登记本次实际弃置的张数（负数按 0 处理）。</summary>
    internal void SetLastDiscardCount(int count) => LastDiscardCount = Math.Max(0, count);

    /// <summary>玩家阶段开始清账：弃牌记录只在本回合内有效（由 <c>PlayerPhasePipeline</c> 调用）。</summary>
    internal void ClearLastDiscardCount() => LastDiscardCount = 0;

    /// <summary>状态机专用：设置/清零当前结算卡牌的连携加成（结算区间之外恒为 0）。</summary>
    internal void SetChainBonus(float bonus) => CurrentChainBonus = bonus;

    /// <summary>状态机专用：登记本回合连携定档快照（结算阶段开始时一次性写入）。</summary>
    internal void SetChainCounts(IReadOnlyDictionary<EElement, int> counts) =>
        _currentChainCounts = counts ?? new Dictionary<EElement, int>();

    /// <summary>状态机专用：登记当前正在结算的卡牌属性位（0 = 离开单卡结算区间）。</summary>
    internal void SetChainCardElementFlags(int elementFlags) => CurrentChainCardElementFlags = elementFlags;

    /// <summary>状态机专用：登记当前正在结算的卡牌类型与打出者（null / -1 = 离开单卡结算区间）。</summary>
    internal void SetCurrentCardContext(
        KemoCard.Domain.Content.Definitions.ECardType? cardType,
        int sourceIndex)
    {
        CurrentCardType = cardType;
        CurrentCardSourceIndex = cardType is null ? -1 : sourceIndex;
    }

    /// <summary>单卡上下文（传 null 可在充能球触发等子作用域内挂起外层卡牌上下文）；异常退出或嵌套结算后恢复。</summary>
    internal CardContextScope EnterCardContext(ECardType? cardType, int sourceIndex, int elementFlags, float chainBonus)
    {
        var scope = new CardContextScope(this, CurrentCardType, CurrentCardSourceIndex, CurrentChainCardElementFlags, CurrentChainBonus);
        SetCurrentCardContext(cardType, sourceIndex);
        SetChainCardElementFlags(elementFlags);
        SetChainBonus(chainBonus);
        return scope;
    }

    internal IDisposable EnterShieldDepletionDeferScope() => _shieldLifecycle.EnterDeferScope();

    internal void FlushDeferredShieldDepletions() => _shieldLifecycle.FlushDeferred();

    internal readonly struct CardContextScope(CombatSimulation simulation, ECardType? cardType, int sourceIndex, int elementFlags, float chainBonus) : IDisposable
    {
        public void Dispose()
        {
            simulation.SetCurrentCardContext(cardType, sourceIndex);
            simulation.SetChainCardElementFlags(elementFlags);
            simulation.SetChainBonus(chainBonus);
        }
    }

    internal CSkillContextScope EnterCSkillContext(int cCount, float powerScale)
    {
        var scope = new CSkillContextScope(this, IsInCSkillContext, CurrentCCount, CurrentCSkillPowerScale);
        IsInCSkillContext = true;
        CurrentCCount = cCount;
        CurrentCSkillPowerScale = powerScale;
        return scope;
    }

    internal readonly struct CSkillContextScope(
        CombatSimulation simulation,
        bool prevInContext,
        int prevCCount,
        float prevScale) : IDisposable
    {
        public void Dispose()
        {
            simulation.IsInCSkillContext = prevInContext;
            simulation.CurrentCCount = prevCCount;
            simulation.CurrentCSkillPowerScale = prevScale;
        }
    }

    internal CounterattackScope EnterCounterattackScope()
    {
        _counterattackRecursionDepth++;
        return new CounterattackScope(this);
    }

    internal readonly struct CounterattackScope(CombatSimulation simulation) : IDisposable
    {
        public void Dispose() => simulation._counterattackRecursionDepth--;
    }

    /// <summary>
    /// 弹珠结算期间延迟反击钩子：C 技 → 治疗 → 普攻全部结束后再统一触发，
    /// 避免反击伤害插入结算中间改变属性/伤害结果。
    /// </summary>
    internal CounterattackDeferralScope BeginCounterattackDeferral()
    {
        _counterattackDeferDepth++;
        return new CounterattackDeferralScope(this);
    }

    internal readonly struct CounterattackDeferralScope(CombatSimulation simulation) : IDisposable
    {
        public void Dispose()
        {
            if (--simulation._counterattackDeferDepth > 0)
                return;

            simulation.FlushDeferredCounterattacks();
        }
    }

    internal void SetCurrentCardPaidCost(int paidCost) => CurrentCardPaidCost = paidCost;

    internal void SetCurrentCardHasMirror(bool value) => CurrentCardHasMirror = value;

    internal bool HasMirror(string runtimeInstanceId) => _mirroredCards.Contains(runtimeInstanceId);

    internal bool TryGrantMirror(string runtimeInstanceId) => _mirroredCards.Add(runtimeInstanceId);

    internal bool TakeMirror(string runtimeInstanceId) => _mirroredCards.Remove(runtimeInstanceId);

    internal void RecordCardPaidCostAfterPlay(int paidCost) => PreviousCardPaidCostThisTurn = paidCost;

    internal bool IsNextCardCrescendoContinuation(int effectiveCost) =>
        LastPlayedCardCost is { } prev && effectiveCost == prev + 1;

    internal void RecordCrescendoCardPlayed(int paidCost)
    {
        var oldDecrescendo = DecrescendoLevel;
        bool wasReset;
        if (LastPlayedCardCost is { } prev)
        {
            CrescendoLevel = IsNextCardCrescendoContinuation(paidCost) ? CrescendoLevel + 1 : 1;
            wasReset = paidCost != prev - 1;
            DecrescendoLevel = wasReset ? 1 : DecrescendoLevel + 1;
        }
        else
        {
            CrescendoLevel = 1;
            DecrescendoLevel = 1;
            wasReset = true;
        }
        LastPlayedCardCost = paidCost;
        Presentation.Emit(new CrescendoChangedEvent(CrescendoLevel, LastPlayedCardCost, DecrescendoLevel));
        if (wasReset)
            Buffs.FireDecrescendoReset(this);
        else if (DecrescendoLevel > oldDecrescendo)
            Buffs.FireDecrescendoReached(this);
    }

    internal void AdvanceCrescendo(int delta)
    {
        CrescendoLevel = Math.Max(0, CrescendoLevel + delta);
        Presentation.Emit(new CrescendoChangedEvent(CrescendoLevel, LastPlayedCardCost, DecrescendoLevel));
    }

    internal void AdvanceDecrescendo(int delta)
    {
        var old = DecrescendoLevel;
        DecrescendoLevel = Math.Max(0, DecrescendoLevel + delta);
        Presentation.Emit(new CrescendoChangedEvent(CrescendoLevel, LastPlayedCardCost, DecrescendoLevel));
        if (DecrescendoLevel > old)
            Buffs.FireDecrescendoReached(this);
    }

    internal int GetTempCardCostDelta(string runtimeInstanceId) =>
        _tempCardModifiers.TryGetValue(runtimeInstanceId, out var mod) ? mod.CostDelta : 0;

    internal void AddTempCardModifier(string runtimeInstanceId, TempCardModifier modifier)
    {
        if (_tempCardModifiers.TryGetValue(runtimeInstanceId, out var existing))
        {
            _tempCardModifiers[runtimeInstanceId] = new TempCardModifier(
                existing.CostDelta + modifier.CostDelta,
                existing.ExpiresTurnEnd && modifier.ExpiresTurnEnd,
                existing.OnPlayCpDelta + modifier.OnPlayCpDelta,
                existing.OnPlayTeamSkillDamageBonus + modifier.OnPlayTeamSkillDamageBonus);
        }
        else
        {
            _tempCardModifiers[runtimeInstanceId] = modifier;
        }
    }

    internal TempCardModifier? TakeTempCardModifier(string runtimeInstanceId) =>
        _tempCardModifiers.Remove(runtimeInstanceId, out var mod) ? mod : null;

    internal void RecordActiveSkillCastThisTurn(int characterIndex) =>
        _activeSkillCastCharactersThisTurn.Add(characterIndex);

    internal bool HasActiveSkillCastThisTurn(int characterIndex, bool selfOnly) =>
        selfOnly
            ? _activeSkillCastCharactersThisTurn.Contains(characterIndex)
            : _activeSkillCastCharactersThisTurn.Count > 0;

    internal void RecordDiscardedCards(int characterIndex, int count)
    {
        if (count <= 0)
            return;
        DiscardedCountThisTurn += count;
        Buffs.FireCardDiscarded(this, characterIndex, count);
    }

    internal void RecordAllyCounterattack(int characterIndex)
    {
        CounteredThisTurn = true;
        if (_counterattackDeferDepth > 0)
        {
            _deferredCounterattacks.Add(characterIndex);
            return;
        }

        FireAllyCounterattack(characterIndex);
    }

    private void FireAllyCounterattack(int characterIndex)
    {
        if (IsInCounterattackScope)
            return;

        using var scope = EnterCounterattackScope();
        Buffs.FireAnyAllyCounterattack(this, characterIndex);
    }

    private void FlushDeferredCounterattacks()
    {
        if (_deferredCounterattacks.Count == 0)
            return;

        var pending = _deferredCounterattacks.ToArray();
        _deferredCounterattacks.Clear();
        foreach (var characterIndex in pending)
            FireAllyCounterattack(characterIndex);
    }

    internal void AddNextTurnFirstBallPointsBonus(int delta)
    {
        if (delta > 0)
            NextTurnFirstBallPointsBonus += delta;
    }

    internal void ApplyAndClearNextTurnFirstBallBonus()
    {
        if (NextTurnFirstBallPointsBonus <= 0)
            return;
        Marble.ModifyNextQueuedBallPoints(NextTurnFirstBallPointsBonus);
        NextTurnFirstBallPointsBonus = 0;
    }

    internal bool CanApplyActionDelay(int enemyIndex, int cooldownTurns)
    {
        if (cooldownTurns <= 1)
            return true;
        if (!_actionDelayLastTurn.TryGetValue(enemyIndex, out var lastTurn))
            return true;
        return TurnNumber - lastTurn >= cooldownTurns;
    }

    internal void RecordActionDelayApplied(int enemyIndex) =>
        _actionDelayLastTurn[enemyIndex] = TurnNumber;

    internal void AddTurnOnPlayBonuses(int cpDelta, float teamSkillDamageBonus)
    {
        TurnCpOffsetBonus += cpDelta;
        TurnTeamSkillDamageBonus += teamSkillDamageBonus;
        SyncMarbleThresholds();
    }

    internal void SyncMarbleThresholds()
    {
        var cpOffset = TurnCpOffsetBonus;
        var scpOffset = 0;
        var chainCountScale = 0f;
        var waveTierBonus = 0;
        foreach (var ch in PlayerTeam.Characters)
        {
            cpOffset += (int)MathF.Round(ch.Asc.GetCurrentValue(AttributeIds.CpThresholdOffset));
            scpOffset += (int)MathF.Round(ch.Asc.GetCurrentValue(AttributeIds.ScpThresholdOffset));
            var chainScale = ch.Asc.GetCurrentValue(AttributeIds.ChainCountScale);
            if (float.IsFinite(chainScale) && chainScale > 0f)
                chainCountScale += chainScale;
            var rawWaveBonus = ch.Asc.GetCurrentValue(AttributeIds.MarbleWaveTierBonus);
            if (float.IsFinite(rawWaveBonus))
                waveTierBonus += (int)MathF.Round(rawWaveBonus);
        }
        Marble.CpThresholdOffset = cpOffset;
        Marble.ScpThresholdOffset = scpOffset;
        Marble.ChainCountMultiplier = 1d + chainCountScale;
        Marble.WaveTierBonus = Math.Max(0, waveTierBonus);
        SyncRedPegScoreBonus();
        SyncMarbleLaunchAndSizeModifiers();
        SyncMarbleColorSynergies();
    }

    private void SyncMarbleColorSynergies()
    {
        var list = new List<MarbleColorSynergy>();
        foreach (var ch in PlayerTeam.Characters)
        {
            foreach (var inst in ch.Buffs.All)
            {
                if (inst.IsDormant)
                    continue;
                TryAddSynergyFromParams(list, inst.Params);
            }
        }
        Marble.ColorSynergies = list;
    }

    private static void TryAddSynergyFromParams(List<MarbleColorSynergy> list, IReadOnlyDictionary<string, object>? parameters)
    {
        if (parameters is null ||
            !parameters.TryGetValue("synergySources", out var srcRaw) ||
            !parameters.TryGetValue("synergyTargets", out var dstRaw))
            return;
        var srcMask = ParseElementMask(srcRaw);
        var dstMask = ParseElementMask(dstRaw);
        if (srcMask != EElement.None && dstMask != EElement.None)
            list.Add(new MarbleColorSynergy(srcMask, dstMask));
    }

    private static EElement ParseElementMask(object? raw)
    {
        var mask = EElement.None;
        if (raw is null)
            return mask;
        if (raw is System.Text.Json.JsonElement el && el.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == System.Text.Json.JsonValueKind.String &&
                    Enum.TryParse<EElement>(item.GetString(), ignoreCase: true, out var parsed))
                    mask |= parsed;
            }
            return mask;
        }
        if (raw is IEnumerable<string> strSeq)
        {
            foreach (var item in strSeq)
            {
                if (Enum.TryParse<EElement>(item, ignoreCase: true, out var parsed))
                    mask |= parsed;
            }
            return mask;
        }
        foreach (var part in (raw.ToString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Enum.TryParse<EElement>(part, ignoreCase: true, out var parsed))
                mask |= parsed;
        }
        return mask;
    }

    private void SyncMarbleLaunchAndSizeModifiers()
    {
        var owner = Marble.OwnerSlotIndex;
        var launchScale = 0f;
        var sizeScale = 0f;
        if (owner >= 0 && owner < PlayerTeam.Characters.Count)
        {
            var asc = PlayerTeam.Characters[owner].Asc;
            var rawLaunch = asc.GetCurrentValue(AttributeIds.MarbleLaunchSpeedScale);
            if (float.IsFinite(rawLaunch))
                launchScale = rawLaunch;
            var rawSize = asc.GetCurrentValue(AttributeIds.MarbleBallSizeScale);
            if (float.IsFinite(rawSize))
                sizeScale = rawSize;
        }

        Marble.LaunchSpeedMultiplier = Math.Clamp(1f + launchScale, 0.25f, 3f);
        Marble.BallSizeMultiplier = Math.Clamp(1f + sizeScale, 0.5f, 2f);
    }

    /// <summary>
    /// 红元素撞钉数值强化按<b>轮值角色</b>作用域同步（与 ExtraBlueBalls / ExtraRedBalls 同口径）：
    /// 只读轮值角色自己的 <see cref="AttributeIds.RedPegScoreScale"/>，全队 Buff 每人各持一份、不会按人数叠乘。
    /// </summary>
    private void SyncRedPegScoreBonus()
    {
        var owner = Marble.OwnerSlotIndex;
        var bonus = 0d;
        if (owner >= 0 && owner < PlayerTeam.Characters.Count)
        {
            var raw = PlayerTeam.Characters[owner].Asc.GetCurrentValue(AttributeIds.RedPegScoreScale);
            if (float.IsFinite(raw))
                bonus = raw;
        }

        Marble.RedPegScoreBonus = bonus;
    }

    internal void SetLastSettledCard(CardDto? card, int ownerIndex, IReadOnlyList<CombatTargetRef>? targets = null)
    {
        LastSettledCard = card;
        LastSettledCardOwnerIndex = card is null ? -1 : ownerIndex;
        LastSettledCardTargets = card is null || targets is null ? [] : targets.ToArray();
    }

    internal void RollTurnLedgers()
    {
        LastTurnTotalMarbleCount = Marble.Count + Marble.HealCount;
        CounteredLastTurn = CounteredThisTurn;
        CounteredThisTurn = false;
        ChargePegTriggeredLastTurn = Marble.ChargePegTriggeredThisTurn;
        DiscardedCountThisTurn = 0;
        PreviousCardPaidCostThisTurn = null;
        TurnCpOffsetBonus = 0;
        TurnTeamSkillDamageBonus = 0f;
        _activeSkillCastCharactersThisTurn.Clear();

        foreach (var ch in PlayerTeam.Characters)
            ch.ClearTurnExpiringCostModifiers();

        var expiredKeys = _tempCardModifiers
            .Where(pair => pair.Value.ExpiresTurnEnd)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (var key in expiredKeys)
            _tempCardModifiers.Remove(key);
    }

    private sealed class CombatMarblePegHook(CombatSimulation simulation) : IMarblePegHook
    {
        public void OnChargePegTriggered(in MarbleChargePegTriggerContext context)
        {
            var effectId = context.Effect.CombatEffectId;
            if (!string.IsNullOrWhiteSpace(effectId))
            {
                var ownerIdx = context.Effect.OwnerCharacterIndex >= 0
                    ? context.Effect.OwnerCharacterIndex
                    : Math.Max(0, simulation.Marble.OwnerSlotIndex);
                var source = new CombatTargetRef(ECombatSide.Player, ownerIdx);
                if (simulation.Definitions.Store.TryGetEffect(effectId, out var eff))
                {
                    var targets = global::KemoCard.Mod.Combat.Buffs.CombatTargetSelector.Resolve(simulation, source, eff.Params);
                    simulation.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = effectId }, simulation, source, targets);
                }
                else if (simulation.Definitions.Store.TryGetSkillAction(effectId, out var action))
                {
                    var targets = global::KemoCard.Mod.Combat.Buffs.CombatTargetSelector.Resolve(simulation, source, action.Params);
                    simulation.EffectExecutor.ExecuteSkillActionRef(new SkillActionRefDto { ActionId = effectId }, simulation, source, targets);
                }
            }

            // 任意充能撞钉实际触发后分发 onChargePegTriggered（与本次撞钉自身的 CombatEffectId 无关）。
            simulation.Buffs.FireChargePegTriggered(simulation);
        }

        public void OnBurningPegTurnEnd(in MarbleBurningPegContext context)
        {
            var effectId = context.Effect.CombatEffectId;
            if (string.IsNullOrWhiteSpace(effectId))
                return;
            var ownerIdx = context.Effect.OwnerCharacterIndex >= 0
                ? context.Effect.OwnerCharacterIndex
                : Math.Max(0, simulation.Marble.OwnerSlotIndex);
            var source = new CombatTargetRef(ECombatSide.Player, ownerIdx);
            if (simulation.Definitions.Store.TryGetEffect(effectId, out var eff))
            {
                var targets = global::KemoCard.Mod.Combat.Buffs.CombatTargetSelector.Resolve(simulation, source, eff.Params);
                simulation.EffectExecutor.ExecuteEffectRef(new EffectRefDto { EffectId = effectId }, simulation, source, targets);
            }
        }

        public void OnCountChanged(MarbleBoard board, double oldCount, double newCount)
        {
            // 当本轮 Count 跨越里程碑步长时，触发 onMarbleCountMilestone 钩子（如玄羽 P3）。
            var step = MarblePhysicsConfig.CountMilestoneStep;
            var oldStep = (int)Math.Floor(oldCount / step);
            var newStep = (int)Math.Floor(newCount / step);
            if (newStep > oldStep)
                simulation.Buffs.FireMarbleCountMilestone(simulation, newStep - oldStep);
        }

        public void OnChainTriggered(in MarbleChainTriggerContext context) =>
            simulation.Buffs.FireMarbleChainTriggered(simulation);

        public void OnBallSettled(in MarbleBallSettledContext context) =>
            simulation.Buffs.FireMarbleBallSettled(simulation);
    }

    /// <summary>
    /// 连携人头数查询（战斗条件 <c>ChainTierAtLeast</c> 读它）：
    /// <paramref name="elementFlags"/> 为 0 时用**当前结算卡**的属性位；
    /// 取这些属性里参与人数（不同角色数）的<b>最大值</b>，多属性卡取最优。
    /// 结算区间之外（或该属性无人参与）返回 0。
    /// </summary>
    public int CountChainParticipants(int elementFlags)
    {
        var flags = elementFlags != 0 ? elementFlags : CurrentChainCardElementFlags;
        if (flags == 0)
            return 0;

        var best = 0;
        foreach (var element in AllElements)
        {
            if (element == EElement.None || (flags & (int)element) == 0)
                continue;

            if (_currentChainCounts.TryGetValue(element, out var count))
                best = Math.Max(best, count);
        }

        return best;
    }

    private static readonly EElement[] AllElements = Enum.GetValues<EElement>();

    internal void CountBlockedMidDraw() => BlockedMidDrawCount++;

    /// <summary>当前批次内每个角色被敌方攻击命中的次数（一次敌方技能 = 一个批次）。</summary>
    private readonly Dictionary<int, List<CombatTargetRef?>> _pendingDamagedHits = [];
    private bool _flushingDamagedHits;

    /// <summary>
    /// 记一次玩家角色的受击。调用点是伤害统一落点 <c>DamagePipeline.NotifyAfter</c>，
    /// 只在"玩家槽位 + 敌方来源 + 非自我结算"时计入；同一批次里先累计，
    /// 由 <see cref="FlushOnDamagedHits"/> 在批次结束时按次数逐次触发 onDamaged——
    /// 「先结算完全部伤害，再按受击次数回复生命」。
    /// </summary>
    internal void RecordDamagedPlayerHit(int characterIndex, CombatTargetRef? attacker = null)
    {
        if (characterIndex < 0 || characterIndex >= PlayerTeam.Characters.Count)
            return;

        if (!_pendingDamagedHits.TryGetValue(characterIndex, out var hits))
            _pendingDamagedHits[characterIndex] = hits = [];
        hits.Add(attacker);
    }

    /// <summary>
    /// 批次结束：逐角色按其受击次数触发 onDamaged 钩子并清账（无待处理时零操作）。
    /// 钩子自身可能造成新的受击（如反击/反伤），因此按带轮次上限的循环持续冲刷到稳定；
    /// 重入调用只由最外层循环统一消费。
    /// </summary>
    internal void FlushOnDamagedHits()
    {
        if (_flushingDamagedHits || _pendingDamagedHits.Count == 0)
            return;

        _flushingDamagedHits = true;
        try
        {
            const int maxPasses = 64;
            for (var pass = 0; pass < maxPasses && _pendingDamagedHits.Count > 0; pass++)
            {
                // 快照后清账：钩子（回血等）自身不会再产生受击，但保持防御性。
                var pending = _pendingDamagedHits.ToArray();
                _pendingDamagedHits.Clear();
                foreach (var (characterIndex, hits) in pending)
                    foreach (var attacker in hits)
                        Buffs.FireOnDamagedHits(this, characterIndex, 1, attacker);
            }
        }
        finally
        {
            _flushingDamagedHits = false;
            // 防御：极端钩子链在轮次上限后仍持续制造受击时丢弃残留，避免跨回合泄漏。
            if (_pendingDamagedHits.Count > 0)
                _pendingDamagedHits.Clear();
        }
    }

    #region 充能球触发批次（OrbTriggered 条件）

    /// <summary>批次区间是否有效（只在 onOrbTriggered 钩子求值期间为 true）。</summary>
    private readonly Stack<OrbTriggerBatch?> _orbTriggeredBatches = new();

    private sealed record OrbTriggerBatch(
        int ElementFlags,
        IReadOnlySet<string> OrbTypeIds,
        IReadOnlyDictionary<string, int> OrbTypeCounts);

    /// <summary>进入触发流程时遮蔽外层批次，避免内层逐球效果误读外层钩子的批次。</summary>
    internal OrbTriggerScope EnterOrbTriggerScope()
    {
        _orbTriggeredBatches.Push(null);
        return new OrbTriggerScope(this);
    }

    internal readonly struct OrbTriggerScope(CombatSimulation simulation) : IDisposable
    {
        public void Dispose() => simulation.EndOrbTriggeredBatch();
    }

    /// <summary>
    /// 开始记录一次充能球触发批次（<c>OrbRuntime.Trigger</c> 在 <c>FireOrbTriggered</c> 之前调用）：
    /// 汇总本次清空队列里所有球的类型 id、数量与元素位，供 <c>OrbTriggered</c> 条件及按球叠层逻辑读取。
    /// </summary>
    /// <remarks>
    /// 区间只覆盖 onOrbTriggered 钩子的求值：逐球触发效果（<c>orbType.triggerEffects</c>）在批次记录之前执行，
    /// 读不到批次——它们的条件按"这一颗球"的上下文（源 = 产球者）表达，不需要批次信息。
    /// 嵌套触发使用独立批次；内层结束后恢复外层，后续钩子仍读取原批次。
    /// </remarks>
    internal void BeginOrbTriggeredBatch(IReadOnlyCollection<string> orbTypeIds)
    {
        ArgumentNullException.ThrowIfNull(orbTypeIds);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var elements = 0;
        foreach (var orbTypeId in orbTypeIds)
        {
            if (string.IsNullOrWhiteSpace(orbTypeId))
                continue;

            ids.Add(orbTypeId);
            counts[orbTypeId] = counts.GetValueOrDefault(orbTypeId) + 1;
            if (Definitions.Store.TryGetOrbType(orbTypeId, out var orbType))
                elements |= (int)orbType.Element;
        }
        _orbTriggeredBatches.Push(new(elements, ids, counts));
    }

    /// <summary>结束批次记录（钩子求值结束后调用）；区间之外 <see cref="OrbBatchMatches"/> 一律 false。</summary>
    internal void EndOrbTriggeredBatch()
    {
        _orbTriggeredBatches.TryPop(out _);
    }

    /// <summary>
    /// 当前触发批次里是否有匹配的充能球（<c>OrbTriggered</c> 条件读它）：
    /// <paramref name="elementMask"/> 为 0 时不筛属性、<paramref name="orbTypeId"/> 为空时不筛球类型；
    /// 两者都给出时须<b>同时</b>命中（"且"）。批次之外（含逐球触发效果区间）恒为 false。
    /// </summary>
    public bool OrbBatchMatches(int elementMask, string? orbTypeId)
    {
        if (!_orbTriggeredBatches.TryPeek(out var batch) || batch is null)
            return false;

        if (elementMask != 0 && (batch.ElementFlags & elementMask) == 0)
            return false;

        return string.IsNullOrWhiteSpace(orbTypeId) || batch.OrbTypeIds.Contains(orbTypeId);
    }

    /// <summary>
    /// 统计当前触发批次中匹配元素掩码与球类型 id 的充能球总数量。
    /// 批次之外返回 0。
    /// </summary>
    public int CountOrbBatchMatches(int elementMask, string? orbTypeId = null)
    {
        if (!_orbTriggeredBatches.TryPeek(out var batch) || batch is null)
            return 0;

        var total = 0;
        foreach (var (id, count) in batch.OrbTypeCounts)
        {
            if (!string.IsNullOrWhiteSpace(orbTypeId) && !string.Equals(id, orbTypeId, StringComparison.Ordinal))
                continue;
            if (elementMask != 0 &&
                (!Definitions.Store.TryGetOrbType(id, out var orbType) || ((int)orbType.Element & elementMask) == 0))
            {
                continue;
            }
            total += count;
        }
        return total;
    }

    #endregion

    #region 受击账（TookDamageLastTurn 条件）

    /// <summary>本回合受到敌方伤害的玩家角色槽位。</summary>
    private readonly HashSet<int> _damagedThisTurn = [];

    /// <summary>上一回合受到敌方伤害的玩家角色槽位（回合边界由本回合账滚动而来）。</summary>
    private readonly HashSet<int> _damagedLastTurn = [];

    /// <summary>
    /// 记一次玩家角色的敌方受击。调用点与 onDamaged 记账同处（<c>DamagePipeline.NotifyAfter</c>：
    /// 玩家槽位 + 敌方来源 + 非自我结算）；同一角色一回合内多次受击只记一次（条件是布尔语义）。
    /// </summary>
    internal void RecordDamageTaken(int characterIndex)
    {
        if (characterIndex < 0 || characterIndex >= PlayerTeam.Characters.Count)
            return;

        _damagedThisTurn.Add(characterIndex);
    }

    /// <summary>
    /// 回合边界滚动受击账：本回合账转为"上一回合"账，新回合从零累计
    /// （与 <see cref="ResetOrbsTriggeredThisTurn"/> 同一时点，由 <c>CombatTurnCoordinator.BeginNext</c> 调用）。
    /// </summary>
    /// <remarks>
    /// 必须双缓冲：条件语义是"<b>上一回合</b>受到过伤害"，若像球数统计那样单账在回合开始清零，
    /// 上回合的记录会在被读取之前就抹掉，条件永远为假。滚动发生在 <c>Start()</c> 之前，
    /// 因此回合开始的钩子（如爱因斯坦被动2 的 onTurnStart）读到的是上一回合的账。
    /// </remarks>
    internal void RollDamageTurnLedger()
    {
        _damagedLastTurn.Clear();
        _damagedLastTurn.UnionWith(_damagedThisTurn);
        _damagedThisTurn.Clear();
    }

    /// <summary>该槽位角色上一回合是否受到过敌方伤害（<c>TookDamageLastTurn</c> 条件读它）。</summary>
    public bool TookDamageLastTurn(int characterIndex) =>
        characterIndex >= 0 &&
        characterIndex < PlayerTeam.Characters.Count &&
        _damagedLastTurn.Contains(characterIndex);

    #endregion

    /// <summary>本回合已打出的卡牌登记（充能球回合结束统计口径；含空放——牌已离手即算打出）。</summary>
    internal void RecordPlayedCard(string cardId, int characterIndex) =>
        _playedThisTurn.Add(new PlayedCardRecord(cardId, characterIndex));

    /// <summary>
    /// 本回合出牌登记的只读视图（<c>CardPlayedThisTurn</c> 条件与回合内被动读它）。
    /// 生命周期：结算阶段累计 → 回合结束产球时由 <see cref="TakePlayedThisTurn"/> 取走并清空。
    /// </summary>
    public IReadOnlyList<PlayedCardRecord> PlayedThisTurn => _playedThisTurn;

    /// <summary>
    /// 本回合该角色打出的卡牌张数：只统计属性与 <paramref name="elementFlags"/> 有交集的卡
    /// （<paramref name="elementFlags"/> 为 0 时不筛属性）。含空放——牌离开手牌即算打出。
    /// </summary>
    public int CountCardsPlayedThisTurn(int characterIndex, int elementFlags)
    {
        var count = 0;
        foreach (var record in _playedThisTurn)
        {
            if (record.CharacterIndex != characterIndex)
                continue;

            if (elementFlags == 0)
            {
                count++;
                continue;
            }

            if (Definitions.Store.TryGetCard(record.CardId, out var card) &&
                (card.Element & elementFlags) != 0)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>本回合全队打出的卡牌中，元素与 <paramref name="elementFlags"/> 有交集的张数。</summary>
    public int CountTeamCardsPlayedThisTurn(int elementFlags)
    {
        var count = 0;
        foreach (var record in _playedThisTurn)
        {
            if (elementFlags == 0)
            {
                count++;
                continue;
            }
            if (Definitions.Store.TryGetCard(record.CardId, out var card) &&
                (card.Element & elementFlags) != 0)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>取走本回合出牌记录并清空（每回合结束产出充能球时调用一次）。</summary>
    internal IReadOnlyList<PlayedCardRecord> TakePlayedThisTurn()
    {
        if (_playedThisTurn.Count == 0)
            return [];

        var records = _playedThisTurn.ToArray();
        _playedThisTurn.Clear();
        return records;
    }

    /// <summary>
    /// 回合开始：清空"本回合已触发充能球"统计。
    /// </summary>
    /// <remarks>
    /// 账期必须与<b>回合边界</b>对齐。这个统计曾经挂在 <see cref="TakePlayedThisTurn"/>（回合结束产球时）
    /// 一起清，但产球会即时触发并再次记账，于是"上一回合结束产出的球"被算进了下一回合——
    /// 于是「本回合每触发 1 个绿球 +100% 攻击」会凭空多算。改到回合开始清，语义回到
    /// "本回合内触发的球"；回合结束产出的球发生在全部卡牌结算之后，本就不该归给任何一回合的卡牌。
    /// </remarks>
    internal void ResetOrbsTriggeredThisTurn() => _orbsTriggeredThisTurn.Clear();

    /// <summary>登记本次触发结算掉的充能球（按类型计数，回合开始清账）。</summary>
    internal void RecordOrbsTriggered(IReadOnlyDictionary<string, int> cleared)
    {
        ArgumentNullException.ThrowIfNull(cleared);
        foreach (var (orbTypeId, count) in cleared)
            _orbsTriggeredThisTurn[orbTypeId] = _orbsTriggeredThisTurn.GetValueOrDefault(orbTypeId) + count;
    }

    /// <summary>
    /// 本回合已触发的、元素命中 <paramref name="elementMask"/> 的充能球总数
    /// （掩码 0 = 全部球，含物理/魔法球）。「本回合每触发 1 个绿球 → 增伤」这类效果读它。
    /// </summary>
    public int CountOrbsTriggeredThisTurn(int elementMask)
    {
        var count = 0;
        foreach (var (orbTypeId, triggered) in _orbsTriggeredThisTurn)
        {
            if (elementMask == 0)
            {
                count += triggered;
                continue;
            }

            if (Definitions.Store.TryGetOrbType(orbTypeId, out var orbType) &&
                ((int)orbType.Element & elementMask) != 0)
            {
                count += triggered;
            }
        }

        return count;
    }

    public void CheckEndConditions()
    {
        if (TryFinishBattle() || !EnemyTeam.AllDefeated)
            return;

        var continuePlayerTurn = Phase == ECombatPhase.Player;
        if (!continuePlayerTurn)
        {
            if (Phase == ECombatPhase.Marble)
            {
                if (Marble.SettledHealCount > 0)
                    NormalAttacks.SettleMarbleHeal(this, Marble.SettledHealCount, emitReveal: false);
                TransitionTo(ECombatPhase.WaveTransition);
            }
            ResolveTurnEnd();
            if (PlayerTeam.IsDefeated)
            {
                ClearDeferredFireLasers();
                TransitionTo(ECombatPhase.Defeat);
                return;
            }
            // 旧回合的 UntilNextTurnStart Buff 在新波入场前到期；新波入场机制/技能新挂的同类 Buff 保留至下一回合初。
            Buffs.ExpireTurnStartBuffs(this);
        }

        var nextWaveEnteredTurn = continuePlayerTurn ? TurnNumber : TurnNumber + 1;
        do
        {
            EnterNextWave(nextWaveEnteredTurn);
            if (TryFinishBattle())
                return;
        } while (EnemyTeam.AllDefeated);

        if (continuePlayerTurn)
        {
            TransitionTo(ECombatPhase.Player);
            EnemyIntents.RefreshAll();
        }
        else
        {
            BeginNextTurn(incrementTurnsIntoWave: false, expireTurnStartBoundary: false);
        }
    }

    private bool TryFinishBattle()
    {
        if (Phase is ECombatPhase.Victory or ECombatPhase.Defeat)
            return true;

        var decision = new EndDecision { Kind = EEndDecisionKind.None };
        Rules.DispatchCheckEndCondition(CreateContext(), ref decision);

        if (decision.Kind == EEndDecisionKind.Defeat || PlayerTeam.IsDefeated)
        {
            ClearDeferredFireLasers();
            TransitionTo(ECombatPhase.Defeat);
            return true;
        }

        if (decision.Kind == EEndDecisionKind.Victory || (EnemyTeam.AllDefeated && !HasMoreWaves))
        {
            if (Phase == ECombatPhase.Marble && Marble.SettledHealCount > 0)
                NormalAttacks.SettleMarbleHeal(this, Marble.SettledHealCount, emitReveal: false);
            ClearDeferredFireLasers();
            TransitionTo(ECombatPhase.Victory);
            return true;
        }

        return false;
    }

    private void EnterNextWave(int? enteredTurnOverride = null)
    {
        TransitionTo(ECombatPhase.WaveTransition);
        // 上一波残留的延迟镭射不得带入新波；新波弹珠阶段只发射本波登记的镭射。
        ClearDeferredFireLasers();
        // 上一波的 Wave 期限 Buff 在生成新波敌人与入场 Buff 之前到期，避免把新波刚挂上的 Wave Buff 清掉。
        Buffs.ExpireWaveBuffs(this);
        CurrentWaveIndex++;
        var enemies = CombatSimulationFactory.SpawnWaveEnemies(
            Battle!.Waves[CurrentWaveIndex],
            Definitions,
            out var error);
        if (enemies is null)
            throw new InvalidOperationException(error ?? "下一波敌人生成失败。");

        EnemyTeam.ReplaceEnemies(enemies);
        // 延迟冷却按敌人下标记账；换波后下标会指向全新敌人，必须清空以免继承上一波冷却。
        _actionDelayLastTurn.Clear();
        EffectLifecycle.AttachHolders();
        TurnsIntoWave = 0;
        Presentation.Emit(new WaveStartedEvent(CurrentWaveIndex));
        // 新波次的敌人是全新的实例（buff 容器为空）：必须重新挂载内容声明的开战 buff，
        // 否则 EnemyDto.buffRefs 只在第一波生效。顺序与 BattleStart 一致——先挂 buff 再发阶层钩子。
        ApplyEnemyInitialBuffs(enteredTurnOverride);
        Mechanisms.WaveEntry();
        if (PlayerTeam.IsDefeated)
            return;
        // 阶层开始钩子（波内每 N 回合的计时基准同时归零；Wave 期限 Buff 已在换波前到期）。
        Buffs.FireWaveStart(this, expireWaveBoundary: false);
        FlushOnDamagedHits();
    }

    internal void ResolveTurnEnd() => _turnCoordinator.End();
    internal void BeginNextTurn(bool incrementTurnsIntoWave, bool expireTurnStartBoundary = true) =>
        _turnCoordinator.BeginNext(incrementTurnsIntoWave, expireTurnStartBoundary);
    internal void RunTurnStart() => _turnCoordinator.Start(expireTurnStartBoundary: false);
    /// <summary>
    /// 把每个敌人 <c>buffRefs</c> 声明的 buff 挂到它自己身上（与玩家侧开战被动注入对称）。
    /// 未找到敌人定义时软失败跳过。BattleStart 与每次换波都要调用一次。
    /// </summary>
    internal void ApplyEnemyInitialBuffs(int? enteredTurnOverride = null)
    {
        var initialCount = EnemyTeam.Enemies.Count;
        for (var i = 0; i < initialCount; i++)
            InitializeEnemy(i, enteredTurnOverride);
        DomainManager.RefreshDomainBuffs();
    }

    internal void InitializeEnemy(int index, int? enteredTurnOverride = null)
    {
        var enemy = EnemyTeam.Enemies[index];
        enemy.LifeBarEnteredTurn = enteredTurnOverride ?? TurnNumber;
        if (Definitions.Store.TryGetEnemy(enemy.DefinitionId, out var definition))
        {
            foreach (var buffRef in definition.BuffRefs)
                Buffs.Apply(this, new CombatTargetRef(ECombatSide.Enemy, index), buffRef.BuffId, buffRef.Params);
            ExecuteEnemyEntrySkills(index, definition.EntrySkillRefs);
            if (enemy.LifeBars.Count > 0)
                ExecuteEnemyEntrySkills(index, enemy.LifeBars[enemy.LifeBarIndex].EntrySkillRefs);
        }
        Buffs.FireEnemyEntered(this, index);
    }

    internal void ExecuteEnemyEntrySkills(int enemyIndex, IReadOnlyList<SkillRefDto> references)
    {
        foreach (var reference in references)
        {
            if (!Definitions.Store.TryGetSkill(reference.SkillId, out var skill))
                continue;
            var source = new CombatTargetRef(ECombatSide.Enemy, enemyIndex);
            var targets = CombatTargetResolver.ResolveEnemySkillTargets(this, skill, enemyIndex);
            Presentation.Emit(new EnemyActionStartedEvent(enemyIndex, skill.Id));
            SkillPayloadExecutor.Execute(this, skill, source, targets, reference.Params);
            Presentation.Emit(new EnemyActionEndedEvent(enemyIndex, skill.Id));
            FlushOnDamagedHits();
        }
    }

    public void Dispose()
    {
        _teamMaxHealthCoordinator.Dispose();
        _shieldLifecycle.Dispose();
        DomainManager.Dispose();
    }
}