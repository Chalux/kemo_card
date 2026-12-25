using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run.Tutorial;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class CombatTutorialGuideTests
{
    [Test]
    public void Non_tutorial_story_keeps_guide_inactive_and_unblocking()
    {
        var guide = CombatTutorialGuide.CreateForStory("base-rogue");

        Assert.That(guide.IsActive, Is.False);
        Assert.That(guide.CanEndTurn(anyOtherSlotCanPlay: true, out var endHint), Is.True);
        Assert.That(endHint, Is.Null);
        Assert.That(guide.BuildViewState().IsVisible, Is.False);
    }

    [Test]
    public void Tutorial_enforces_steps_blocks_missteps_and_advances_to_victory()
    {
        var guide = CombatTutorialGuide.CreateForStory(CombatTutorialGuide.TutorialStoryId);
        Assert.That(guide.IsActive, Is.True);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.PlayFirstCard));

        // 步骤 1：未出牌前拦截结束回合
        Assert.That(guide.CanEndTurn(anyOtherSlotCanPlay: true, out var step1Block), Is.False);
        Assert.That(step1Block, Is.EqualTo("UI_TUTORIAL_RETRY_PLAY_CARD"));

        guide.OnCardPlayed(0);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.SwitchAndPlaySecondCard));
        Assert.That(guide.LastFeedbackKey, Is.EqualTo("UI_TUTORIAL_FEEDBACK_STEP1"));

        // 步骤 2：未切人出牌前拦截结束回合
        Assert.That(guide.CanEndTurn(anyOtherSlotCanPlay: true, out var step2Block), Is.False);
        Assert.That(step2Block, Is.EqualTo("UI_TUTORIAL_RETRY_SWITCH_AND_PLAY"));

        guide.OnSlotSwitched(1, canThatSlotPlayAnyCard: true);
        guide.OnCardPlayed(1);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.EndTurnEnterMarble));
        Assert.That(guide.LastFeedbackKey, Is.EqualTo("UI_TUTORIAL_FEEDBACK_STEP2"));

        // 步骤 3：允许结束回合进入弹珠阶段
        Assert.That(guide.CanEndTurn(anyOtherSlotCanPlay: true, out _), Is.True);
        guide.OnPhaseChanged(ECombatPhase.Marble);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.LaunchAndSettleMarble));
        Assert.That(guide.LastFeedbackKey, Is.EqualTo("UI_TUTORIAL_FEEDBACK_STEP3"));

        // 步骤 4：未发球拦截提前结束
        Assert.That(guide.CanEndMarbleEarly(hasLaunched: false, out var marbleBlock), Is.False);
        Assert.That(marbleBlock, Is.EqualTo("UI_TUTORIAL_RETRY_LAUNCH_MARBLE"));

        guide.OnMarbleLaunched();
        Assert.That(guide.CanEndMarbleEarly(hasLaunched: true, out _), Is.True);
        guide.OnPhaseChanged(ECombatPhase.Player);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.DefeatDummy));
        Assert.That(guide.LastFeedbackKey, Is.EqualTo("UI_TUTORIAL_FEEDBACK_STEP4"));

        // 步骤 5：胜利收尾
        guide.OnPhaseChanged(ECombatPhase.Victory);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.Completed));
        Assert.That(guide.LastFeedbackKey, Is.EqualTo("UI_TUTORIAL_FEEDBACK_VICTORY"));
    }

    [Test]
    public void Step1_unblocks_end_turn_when_no_slot_has_a_playable_card()
    {
        var guide = CombatTutorialGuide.CreateForStory(CombatTutorialGuide.TutorialStoryId);

        Assert.That(guide.CanEndTurn(anyOtherSlotCanPlay: false, out var hint), Is.True);
        Assert.That(hint, Is.Null);
    }

    [Test]
    public void Step2_requires_a_card_from_a_different_slot_even_after_switching_back()
    {
        var guide = CombatTutorialGuide.CreateForStory(CombatTutorialGuide.TutorialStoryId);
        guide.OnCardPlayed(0);
        guide.OnSlotSwitched(1, canThatSlotPlayAnyCard: true);

        // 切走又切回原槽位出牌不满足“换人出牌”，避免绕过第二步。
        guide.OnCardPlayed(0);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.SwitchAndPlaySecondCard));

        guide.OnCardPlayed(1);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.EndTurnEnterMarble));
    }

    [Test]
    public void Step2_unblocks_when_switched_ally_has_no_playable_cards()
    {
        var guide = CombatTutorialGuide.CreateForStory(CombatTutorialGuide.TutorialStoryId);
        guide.OnCardPlayed(0);
        guide.OnSlotSwitched(1, canThatSlotPlayAnyCard: false);

        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.EndTurnEnterMarble));
        Assert.That(guide.LastFeedbackKey, Is.EqualTo("UI_TUTORIAL_FEEDBACK_STEP2_NO_CARD"));
    }

    [Test]
    public void Step2_allows_a_single_deployed_character_to_end_turn()
    {
        var guide = CombatTutorialGuide.CreateForStory(CombatTutorialGuide.TutorialStoryId);
        guide.OnCardPlayed(0);

        // 单人队（无第二个可切换槽位）直接放行。
        Assert.That(guide.CanEndTurn(anyOtherSlotCanPlay: false, out var hint, hasSwitchableSlot: false), Is.True);
        Assert.That(hint, Is.Null);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.EndTurnEnterMarble));

        // 多人队但尚未换人：即使其它槽位当前打不出牌也必须先换人（保留第二步引导）。
        guide.Reset();
        guide.OnCardPlayed(0);
        Assert.That(guide.CanEndTurn(anyOtherSlotCanPlay: false, out var blockHint, hasSwitchableSlot: true), Is.False);
        Assert.That(blockHint, Is.EqualTo("UI_TUTORIAL_RETRY_SWITCH_AND_PLAY"));

        // 完成换人且该角色无牌可打后则放行。
        guide.OnSlotSwitched(1, canThatSlotPlayAnyCard: false);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.EndTurnEnterMarble));
    }

    [Test]
    public void RebindForTurn_exits_failed_and_resumes_from_the_current_turn()
    {
        var guide = CombatTutorialGuide.CreateForStory(CombatTutorialGuide.TutorialStoryId);
        guide.OnPhaseChanged(ECombatPhase.Defeat);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.Failed));

        // 第 2 回合战败后回滚：引导必须退出 Failed，且不再重放前四步。
        guide.RebindForTurn(2);
        var view = guide.BuildViewState();
        Assert.That(view.Step, Is.EqualTo(CombatTutorialStep.DefeatDummy));
        Assert.That(view.ShowRetryActions, Is.False);
        Assert.That(guide.CanEndTurn(anyOtherSlotCanPlay: false, out _), Is.True);
        Assert.That(guide.CanEndMarbleEarly(hasLaunched: false, out _), Is.True);

        // 第 1 回合回滚（或整场重开）仍从第一步开始。
        guide.OnPhaseChanged(ECombatPhase.Defeat);
        guide.RebindForTurn(1);
        Assert.That(guide.Step, Is.EqualTo(CombatTutorialStep.PlayFirstCard));
    }

    [Test]
    public void Defeat_surfaces_retry_actions_and_reset_restores_step1()
    {
        var guide = CombatTutorialGuide.CreateForStory(CombatTutorialGuide.TutorialStoryId);
        guide.OnPhaseChanged(ECombatPhase.Defeat);

        var view = guide.BuildViewState();
        Assert.That(view.Step, Is.EqualTo(CombatTutorialStep.Failed));
        Assert.That(view.ShowRetryActions, Is.True);
        Assert.That(view.RetryHintKey, Is.EqualTo("UI_TUTORIAL_FAILED_RETRY"));

        guide.Reset();
        var resetView = guide.BuildViewState();
        Assert.That(resetView.Step, Is.EqualTo(CombatTutorialStep.PlayFirstCard));
        Assert.That(resetView.ShowRetryActions, Is.False);
    }
}