using KemoCard.Mod.Combat.StateMachine;

namespace KemoCard.Mod.Run.Tutorial;

public enum CombatTutorialStep
{
    Inactive = 0,
    PlayFirstCard = 1,
    SwitchAndPlaySecondCard = 2,
    EndTurnEnterMarble = 3,
    LaunchAndSettleMarble = 4,
    DefeatDummy = 5,
    Completed = 6,
    Failed = 7,
}

public sealed record CombatTutorialViewState(
    bool IsVisible,
    CombatTutorialStep Step,
    int StepIndex,
    int TotalSteps,
    string TitleKey,
    string PromptKey,
    string? FeedbackKey,
    string? RetryHintKey,
    bool ShowRetryActions);

/// <summary>
/// 战斗新手教程强引导状态机（纯 C#，无 Godot 依赖，可单测）。
/// 仅在故事 <see cref="TutorialStoryId"/> 激活；提供分步引导、误操作拦截、无可用手牌防卡死与战败重试闭环。
/// </summary>
public sealed class CombatTutorialGuide
{
    public const string TutorialStoryId = "combat-tutorial";
    public const string TutorialBattleId = "tutorial_combat_basics";
    public const int TotalSteps = 5;

    private int _step1SlotIndex = -1;
    private bool _switchedInStep2;

    public bool IsActive { get; }
    public CombatTutorialStep Step { get; private set; }
    public int Step1SlotIndex => _step1SlotIndex;
    public string? LastFeedbackKey { get; private set; }
    public string? LastRetryHintKey { get; private set; }

    private CombatTutorialGuide(bool active)
    {
        IsActive = active;
        Step = active ? CombatTutorialStep.PlayFirstCard : CombatTutorialStep.Inactive;
    }

    public static CombatTutorialGuide CreateForStory(string? storyId) =>
        new(string.Equals(storyId, TutorialStoryId, StringComparison.Ordinal));

    public void Reset()
    {
        _step1SlotIndex = -1;
        _switchedInStep2 = false;
        LastFeedbackKey = null;
        LastRetryHintKey = null;
        Step = IsActive ? CombatTutorialStep.PlayFirstCard : CombatTutorialStep.Inactive;
    }

    /// <summary>
    /// 回合回滚 / 战斗重开替换模拟器后，按当前回合重绑引导：
    /// 第 1 回合回到第一步；之后已完成的步骤不再重放，只保留「击败假人」目标。
    /// 该入口同时负责退出 <see cref="CombatTutorialStep.Failed"/>——否则战败覆盖层与重试按钮
    /// 会在回滚后的真实战斗上继续显示，教程门闩也不会恢复。
    /// </summary>
    public void RebindForTurn(int turnNumber)
    {
        if (!IsActive)
            return;

        _step1SlotIndex = -1;
        _switchedInStep2 = false;
        LastFeedbackKey = null;
        LastRetryHintKey = null;
        Step = turnNumber <= 1
            ? CombatTutorialStep.PlayFirstCard
            : CombatTutorialStep.DefeatDummy;
    }

    public bool CanEndTurn(bool anyOtherSlotCanPlay, out string? blockHintKey, bool hasSwitchableSlot = true)
    {
        blockHintKey = null;
        if (!IsActive)
            return true;

        switch (Step)
        {
            case CombatTutorialStep.PlayFirstCard:
                // 无任何角色能打出手牌时放行结束回合，避免教程第一步把玩家硬卡死。
                if (!anyOtherSlotCanPlay)
                {
                    LastRetryHintKey = null;
                    return true;
                }

                blockHintKey = "UI_TUTORIAL_RETRY_PLAY_CARD";
                LastRetryHintKey = blockHintKey;
                return false;
            case CombatTutorialStep.SwitchAndPlaySecondCard:
                // 单人队没有第二个可切换的角色，直接放行；多人队仍需先切到另一角色且该角色确实无牌可打。
                if (!hasSwitchableSlot || (_switchedInStep2 && !anyOtherSlotCanPlay))
                {
                    Step = CombatTutorialStep.EndTurnEnterMarble;
                    LastFeedbackKey = "UI_TUTORIAL_FEEDBACK_STEP2_NO_CARD";
                    LastRetryHintKey = null;
                    return true;
                }

                blockHintKey = "UI_TUTORIAL_RETRY_SWITCH_AND_PLAY";
                LastRetryHintKey = blockHintKey;
                return false;
            default:
                LastRetryHintKey = null;
                return true;
        }
    }

    public bool CanEndMarbleEarly(bool hasLaunched, out string? blockHintKey)
    {
        blockHintKey = null;
        if (!IsActive || Step != CombatTutorialStep.LaunchAndSettleMarble || hasLaunched)
            return true;

        blockHintKey = "UI_TUTORIAL_RETRY_LAUNCH_MARBLE";
        LastRetryHintKey = blockHintKey;
        return false;
    }

    public void OnCardPlayed(int characterIndex)
    {
        if (!IsActive)
            return;

        if (Step == CombatTutorialStep.PlayFirstCard)
        {
            _step1SlotIndex = characterIndex;
            _switchedInStep2 = false;
            Step = CombatTutorialStep.SwitchAndPlaySecondCard;
            LastFeedbackKey = "UI_TUTORIAL_FEEDBACK_STEP1";
            LastRetryHintKey = null;
            return;
        }

        // 第二步必须由“换人后的角色”打出：仅在原槽位出牌（即使曾切走又切回）不满足条件。
        if (Step == CombatTutorialStep.SwitchAndPlaySecondCard &&
            characterIndex != _step1SlotIndex)
        {
            Step = CombatTutorialStep.EndTurnEnterMarble;
            LastFeedbackKey = "UI_TUTORIAL_FEEDBACK_STEP2";
            LastRetryHintKey = null;
        }
    }

    public void OnSlotSwitched(int slotIndex, bool canThatSlotPlayAnyCard)
    {
        if (!IsActive || Step != CombatTutorialStep.SwitchAndPlaySecondCard)
            return;

        if (slotIndex != _step1SlotIndex)
        {
            _switchedInStep2 = true;
            LastRetryHintKey = null;
            if (!canThatSlotPlayAnyCard)
            {
                Step = CombatTutorialStep.EndTurnEnterMarble;
                LastFeedbackKey = "UI_TUTORIAL_FEEDBACK_STEP2_NO_CARD";
            }
        }
    }

    public void OnMarbleLaunched()
    {
        if (!IsActive || Step != CombatTutorialStep.LaunchAndSettleMarble)
            return;

        LastRetryHintKey = null;
        LastFeedbackKey = "UI_TUTORIAL_FEEDBACK_MARBLE_LAUNCHED";
    }

    public void OnPhaseChanged(ECombatPhase phase)
    {
        if (!IsActive)
            return;

        switch (phase)
        {
            case ECombatPhase.Victory:
                Step = CombatTutorialStep.Completed;
                LastFeedbackKey = "UI_TUTORIAL_FEEDBACK_VICTORY";
                LastRetryHintKey = null;
                break;
            case ECombatPhase.Defeat:
                Step = CombatTutorialStep.Failed;
                LastRetryHintKey = "UI_TUTORIAL_FAILED_RETRY";
                break;
            case ECombatPhase.Marble when Step is CombatTutorialStep.PlayFirstCard or CombatTutorialStep.SwitchAndPlaySecondCard or CombatTutorialStep.EndTurnEnterMarble:
                Step = CombatTutorialStep.LaunchAndSettleMarble;
                LastFeedbackKey = "UI_TUTORIAL_FEEDBACK_STEP3";
                LastRetryHintKey = null;
                break;
            case ECombatPhase.Player when Step == CombatTutorialStep.LaunchAndSettleMarble:
                Step = CombatTutorialStep.DefeatDummy;
                LastFeedbackKey = "UI_TUTORIAL_FEEDBACK_STEP4";
                LastRetryHintKey = null;
                break;
        }
    }

    public CombatTutorialViewState BuildViewState()
    {
        if (!IsActive || Step == CombatTutorialStep.Inactive)
        {
            return new CombatTutorialViewState(
                false,
                CombatTutorialStep.Inactive,
                0,
                TotalSteps,
                "",
                "",
                null,
                null,
                false);
        }

        var (stepIndex, titleKey, promptKey, showRetry) = Step switch
        {
            CombatTutorialStep.PlayFirstCard => (1, "UI_TUTORIAL_STEP1_TITLE", "UI_TUTORIAL_STEP1_PROMPT", false),
            CombatTutorialStep.SwitchAndPlaySecondCard => (2, "UI_TUTORIAL_STEP2_TITLE", "UI_TUTORIAL_STEP2_PROMPT", false),
            CombatTutorialStep.EndTurnEnterMarble => (3, "UI_TUTORIAL_STEP3_TITLE", "UI_TUTORIAL_STEP3_PROMPT", false),
            CombatTutorialStep.LaunchAndSettleMarble => (4, "UI_TUTORIAL_STEP4_TITLE", "UI_TUTORIAL_STEP4_PROMPT", false),
            CombatTutorialStep.DefeatDummy => (5, "UI_TUTORIAL_STEP5_TITLE", "UI_TUTORIAL_STEP5_PROMPT", false),
            CombatTutorialStep.Completed => (5, "UI_TUTORIAL_COMPLETED_TITLE", "UI_TUTORIAL_COMPLETED_PROMPT", false),
            CombatTutorialStep.Failed => (5, "UI_TUTORIAL_FAILED_TITLE", "UI_TUTORIAL_FAILED_PROMPT", true),
            _ => (0, "", "", false),
        };

        return new CombatTutorialViewState(
            true,
            Step,
            stepIndex,
            TotalSteps,
            titleKey,
            promptKey,
            LastFeedbackKey,
            LastRetryHintKey,
            showRetry);
    }
}