using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI;
using KemoCard.Mod.Run.Tutorial;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 战斗新手教程悬浮强引导面板：展示步骤进度、引导提示、目标反馈与战败重试按钮。
/// 非教程故事保持隐藏，仅在教程战败时显示交互按钮；非按钮区域保持鼠标穿透。
/// </summary>
public partial class CombatTutorialOverlayCmp : Control
{
    [Export] private Label? _lblTitle;
    [Export] private Label? _lblStepBadge;
    [Export] private Label? _lblPrompt;
    [Export] private Label? _lblFeedback;
    [Export] private Label? _lblRetryHint;
    [Export] private Control? _actionsRow;
    [Export] private Button? _btnRetry;
    [Export] private Button? _btnExit;

    private readonly BindingScope _binder = new();

    public Action? RetryRequested { get; set; }
    public Action? ExitRequested { get; set; }

    public override void _EnterTree()
    {
        base._EnterTree();
        if (_btnRetry != null)
            _binder.OnPressed(_btnRetry, () => RetryRequested?.Invoke());
        if (_btnExit != null)
            _binder.OnPressed(_btnExit, () => ExitRequested?.Invoke());
    }

    public sealed override void _ExitTree()
    {
        try { OnExitTree(); }
        finally
        {
            _binder.UnbindAll();
            base._ExitTree();
        }
    }

    protected virtual void OnExitTree()
    {
        RetryRequested = null;
        ExitRequested = null;
    }

    public void ApplyState(CombatTutorialViewState state)
    {
        Visible = state.IsVisible;
        if (!state.IsVisible)
            return;

        if (_lblTitle != null)
            _lblTitle.Text = Localization.Tr(state.TitleKey);
        if (_lblStepBadge != null)
            _lblStepBadge.Text = string.Format(Localization.Tr("UI_TUTORIAL_STEP_BADGE"), state.StepIndex, state.TotalSteps);
        if (_lblPrompt != null)
            _lblPrompt.Text = Localization.Tr(state.PromptKey);

        if (_lblFeedback != null)
        {
            var hasFeedback = !string.IsNullOrWhiteSpace(state.FeedbackKey);
            _lblFeedback.Visible = hasFeedback;
            _lblFeedback.Text = hasFeedback ? Localization.Tr(state.FeedbackKey!) : "";
        }

        if (_lblRetryHint != null)
        {
            var hasHint = !string.IsNullOrWhiteSpace(state.RetryHintKey);
            _lblRetryHint.Visible = hasHint;
            _lblRetryHint.Text = hasHint ? Localization.Tr(state.RetryHintKey!) : "";
        }

        if (_actionsRow != null)
            _actionsRow.Visible = state.ShowRetryActions;
    }
}