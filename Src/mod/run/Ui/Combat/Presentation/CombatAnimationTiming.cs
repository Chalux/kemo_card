namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 战斗表现的时长常量（秒）。后续调动画节奏只改这里；<see cref="CombatAnimator"/> 不写魔法数字。
/// </summary>
public static class CombatAnimationTiming
{
    /// <summary>施法者前移到目标面前 / 回原位。</summary>
    public const float UnitMove = 0.18f;

    /// <summary>攻击动作（缩放脉冲或序列帧 attack 的保底等待）。</summary>
    public const float UnitAttack = 0.16f;

    /// <summary>受击抖动。</summary>
    public const float UnitShake = 0.22f;

    /// <summary>阵亡淡出。</summary>
    public const float UnitFadeOut = 0.35f;

    /// <summary>血条数值过渡。</summary>
    public const float HpBar = 0.25f;

    /// <summary>飘字上浮 + 淡出。</summary>
    public const float DamageNumber = 0.7f;

    /// <summary>抽到的牌放入手牌槽（缩放弹出）。</summary>
    public const float CardDraw = 0.16f;

    /// <summary>弃牌飞向墓地。</summary>
    public const float CardDiscard = 0.2f;

    /// <summary>buff 图标弹入 / 弹出。</summary>
    public const float BuffPop = 0.15f;

    /// <summary>充能球入队亮起 / 触发整排闪光。</summary>
    public const float OrbFlash = 0.25f;

    /// <summary>相位横幅停留。</summary>
    public const float PhaseBanner = 0.6f;

    /// <summary>敌人行动前后的短暂停顿，让玩家看清是谁在动。</summary>
    public const float EnemyBeat = 0.12f;

    /// <summary>敌方攻击水泡飞行。</summary>
    public const float EnemyBubbleFlight = 0.34f;

    /// <summary>水泡命中后破裂。</summary>
    public const float EnemyBubbleBurst = 0.12f;

    /// <summary>施法者站在目标面前的停顿（等伤害飘字先出现）。</summary>
    public const float StrikeHold = 0.08f;

    /// <summary>前移时与目标保持的水平间距（像素）。</summary>
    public const float ApproachGap = 24f;

    /// <summary>最后一个弹珠落地后的停顿时长（秒），之后才展开结算动画与攻击动作。</summary>
    public const float MarbleSettlementPreDelay = 1.0f;

    /// <summary>右上角 Count 飞向屏幕中间偏左的时长（秒）。</summary>
    public const float MarbleSettlementCountFly = 0.34f;

    /// <summary>「× 攻击力」弹入的时长（秒）。</summary>
    public const float MarbleSettlementMultPop = 0.28f;

    /// <summary>合算前的短暂蓄力停顿（秒）。</summary>
    public const float MarbleSettlementBeat = 0.14f;

    /// <summary>最终结果砸落与数字滚动的时长（秒）。</summary>
    public const float MarbleSettlementResultSlam = 0.34f;

    /// <summary>最终结果定格展示时长（秒）。</summary>
    public const float MarbleSettlementHold = 0.52f;

    /// <summary>结算面板收束退场时长（秒）。</summary>
    public const float MarbleSettlementExit = 0.22f;

    /// <summary>镭射发射前展开弹珠盘后的等待时长（秒）。</summary>
    public const float MarbleLaserPreDelay = 1.0f;

    /// <summary>镭射发射后关闭弹珠盘前的等待时长（秒）。</summary>
    public const float MarbleLaserPostDelay = 1.0f;

    /// <summary>弹珠盘已展开时等待镭射特效播完的最短结算时长（秒）。</summary>
    public const float MarbleLaserSettleDelay = 0.6f;

    /// <summary>轮询盘面活跃镭射特效是否结束的间隔（秒）。</summary>
    public const float MarbleLaserPollInterval = 0.05f;

    /// <summary>等待盘面活跃镭射特效结束的最大保护时长（秒）。</summary>
    public const float MarbleLaserMaxWait = 1.5f;
}