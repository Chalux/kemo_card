using Godot;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// <see cref="CombatAnimator"/> 对战斗界面的只读访问面：按索引取单位节点、取血条 / 手牌槽 / 球位，
/// 生成飘字。界面（<see cref="CombatWin"/>）实现它；动画不直接依赖界面类型。
/// </summary>
public interface ICombatStageView
{
    /// <summary>当前角色信息面板显示的角色索引。</summary>
    int ControlledSlot { get; }

    /// <summary>当前模拟器代次；模拟器被替换时递增，用于丢弃旧表现任务的后续写入。</summary>
    int PlaybackGeneration { get => 0; }

    /// <summary>界面节点是否仍有效且挂在场景树中。</summary>
    bool IsPlaybackAlive { get => true; }

    /// <summary>当前战场友方单位总数（由实现按运行期队伍人数提供，不写死槽位数）。</summary>
    int AllyCount { get; }

    AllyUnitCmp? GetAllyUnit(int slotIndex);

    /// <summary>更新渐强等级显示（0 时隐藏）。</summary>
    void SetCrescendo(int level, int? lastPlayedCost) { }

    /// <summary>把技能动作直接产生的弹珠表现事件交给当前可见的弹珠面板。</summary>
    void PlayMarbleFxEvent(MarbleEvent evt) { }

    /// <summary>批量播放连续的弹珠表现事件（默认逐条委托给 <see cref="PlayMarbleFxEvent"/>）。</summary>
    Task PlayMarbleFxBatchAsync(IReadOnlyList<MarbleEvent> events)
    {
        for (var i = 0; i < events.Count; i++)
            PlayMarbleFxEvent(events[i]);
        return Task.CompletedTask;
    }

    EnemyUnitCmp? GetEnemyUnit(int enemyIndex);

    HpBarCmp? SharedHpBar { get; }

    /// <summary>按归属角色和槽位查找队伍手牌中已绑定的牌面。</summary>
    HandSlotCmp? GetHandSlot(int characterIndex, int slotIndex);

    ActorInfoCmp? ActorInfo { get; }

    OrbQueueCmp? OrbQueue { get; }

    /// <summary>某个 buff 持有者当前对应的图标列（不在界面上的持有者返回 null）。</summary>
    BuffListCmp? GetBuffList(BuffHolderRef holder);

    /// <summary>飘字等特效的挂载层（全屏、不吃鼠标）。</summary>
    Control FxLayer { get; }

    /// <summary>牌堆组件中心（抽牌飞入起点）。</summary>
    Vector2 DeckGlobalCenter => GraveyardGlobalCenter;

    /// <summary>墓地组件中心（弃牌飞向此处）。</summary>
    Vector2 GraveyardGlobalCenter { get; }

    /// <summary>轻震战斗舞台。</summary>
    void ShakeStage(float amplitude, float duration) { }

    /// <summary>根据战斗相位平滑过渡战场氛围灯色温与暗角。</summary>
    void SetAtmosphereMood(ECombatPhase phase) { }

    /// <summary>播放从产球者飞向充能球槽的拖尾光球。</summary>
    Task PlayOrbFlightAsync(Vector2 fromGlobal, Vector2 toGlobal, Color color, float duration) => Task.CompletedTask;

    /// <summary>生成一枚飘字节点（已挂到 <see cref="FxLayer"/>）；场景缺失返回 null。</summary>
    DamageNumberCmp? SpawnDamageNumber();

    /// <summary>生成一枚敌人攻击弹道节点（已挂到 <see cref="FxLayer"/>）；未配置预制体时返回 null。</summary>
    WaterBubbleCmp? SpawnWaterBubble() => null;

    /// <summary>顶部相位横幅短暂显示。</summary>
    Task ShowPhaseBannerAsync(string text, float duration);

    /// <summary>带相位语义色的街机式相位横幅演出。</summary>
    Task ShowPhaseBannerAsync(string text, float duration, ECombatPhase phase) =>
        ShowPhaseBannerAsync(text, duration);

    /// <summary>弹珠阶段结束后的前摇停顿与 Balatro 风格「治疗点数 × 回复量 = 总治疗」结算动画。</summary>
    Task PlayMarbleHealSettlementRevealAsync(MarbleHealSettlementRevealEvent evt) => Task.CompletedTask;

    /// <summary>弹珠阶段结束后的前摇停顿与 Balatro 风格「Count × 攻击力 = 结果」结算动画。</summary>
    Task PlayMarbleSettlementRevealAsync(MarbleSettlementRevealEvent evt) => Task.CompletedTask;

    /// <summary>弹珠结算前的纯计算展示：同时显示 Count / 治疗 Count，1 秒后收起盘面。</summary>
    Task PlayMarbleCalculationRevealAsync(MarbleCalculationRevealEvent evt) => Task.CompletedTask;

    /// <summary>换波：按模拟器状态重建敌方舞台。</summary>
    void RebuildEnemies();

    /// <summary>追加召唤者，不重建已有单位，保持运行时索引稳定。</summary>
    void AddSummonedEnemy(int enemyIndex);

    /// <summary>立即按状态重绘某个敌人（阵亡态等）。</summary>
    void RefreshEnemy(int enemyIndex);

    /// <summary>立即按状态重绘 buff 列表（图标弹入前先把新图标画出来）。</summary>
    void RefreshBuffs(BuffHolderRef holder);

    /// <summary>把新抽到的牌绑定至队伍手牌区，供抽牌动画使用。</summary>
    void ShowDrawnCard(int characterIndex, DrawnCard card);

    /// <summary>立即按状态重绘充能球队列（入队 / 触发的闪光前先把颜色画对）。</summary>
    void RefreshOrbs();

    /// <summary>按触发事件载荷清空充能球显示（不读模拟器终态，避免同批后续产球提前显形）。</summary>
    void ClearOrbs();

    /// <summary>
    /// 按事件载荷单独上色一格球位（不读模拟器状态）：满员自动触发时队列已被清空，
    /// 靠状态重绘看不到刚入队的球，必须用 <c>OrbGainedEvent</c> 的载荷把这一格画出来。
    /// </summary>
    void PaintOrb(int index, string orbTypeId, int queueCount, int producerIndex);

    /// <summary>按事件载荷单独上色一格球位并指定是否带永恒词条。</summary>
    void PaintOrb(int index, string orbTypeId, int queueCount, int producerIndex, bool isEternal) =>
        PaintOrb(index, orbTypeId, queueCount, producerIndex);

    /// <summary>按友方槽位读取角色定义 ID（供攻击特效解析默认母题）。</summary>
    string GetAllyDefinitionId(int slotIndex) => "";

    /// <summary>播放普攻 / 追打 / 主动技特效（等待命中帧 Contact 后返回）。</summary>
    Task PlayCombatVfxAsync(CombatVfxRequest request) => Task.CompletedTask;

    /// <summary>响应领域展开 / 顶替 / 移除事件，平滑过渡舞台背景。</summary>
    Task ApplyDomainChangedAsync(DomainChangedEvent evt) => Task.CompletedTask;
}