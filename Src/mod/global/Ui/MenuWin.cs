using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Ui;

namespace KemoCard.Mod.Global.Ui;

public partial class MenuWin : BaseWin
{
    [Export] public Button? StartBtn { get; set; }
    [Export] public Button? LoadBtn { get; set; }
    [Export] public Label? LoadSummaryLabel { get; set; }
    [Export] public Button? SettingsBtn { get; set; }
    [Export] public Button? CodexBtn { get; set; }
    [Export] public Button? QuitBtn { get; set; }
    [Export] private TextureRect? _backdrop;
    [Export] private ColorRect? _godRays;
    [Export] private Control? _cards;

    private ShaderMaterial? _godRaysMat;
    private bool _fxSubscribed;

    public override string UIId => GlobalUiIds.Menu;
    public override string UIDir => "Src/mod/global/Ui";

    protected override void InitEvent()
    {
        _godRaysMat = _godRays?.Material as ShaderMaterial;
        if (!_fxSubscribed)
        {
            PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged;
            _fxSubscribed = true;
        }
        ApplyHighVisualEffects();
        SetProcess(true);

        if (StartBtn != null)
        {
            OnClicks(StartBtn, () => _ = RunUiController.OpenStorySelectAsync());
        }

        if (LoadBtn != null)
        {
            OnClicks(LoadBtn, OnContinue);
        }

        if (SettingsBtn != null)
        {
            OnClicks(SettingsBtn, () => _ = GlobalModController.OpenSettingAsync());
        }

        if (CodexBtn != null)
        {
            OnClicks(CodexBtn, () => _ = GlobalModController.OpenCodexAsync());
        }

        if (QuitBtn != null)
        {
            OnClicks(QuitBtn, () => GetTree().Quit());
        }
    }

    protected override void OnExitTree()
    {
        if (_fxSubscribed)
        {
            PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged;
            _fxSubscribed = false;
        }
        SetProcess(false);
        base.OnExitTree();
    }

    private void OnHighVisualEffectsChanged() => ApplyHighVisualEffects();

    private void ApplyHighVisualEffects()
    {
        _godRaysMat?.SetShaderParameter("enable_fx", PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f);
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || Size.X < 1f || Size.Y < 1f)
            return;

        var highFx = PresentationSettings.HighVisualEffectsEnabled && UiJuice.CanAnimate(this);
        var dt = (float)Math.Clamp(delta, 0d, 0.05d);
        var lerpT = 1f - MathF.Exp(-5.5f * dt);

        var mouse = GetLocalMousePosition();
        var norm = new Vector2(
            Math.Clamp(mouse.X / Size.X, 0f, 1f) - 0.5f,
            Math.Clamp(mouse.Y / Size.Y, 0f, 1f) - 0.5f);

        if (_backdrop is not null && GodotObject.IsInstanceValid(_backdrop))
        {
            if (highFx)
            {
                UiJuice.EnsureVisualOffset(_backdrop);
                _backdrop.OffsetTransformScale = new Vector2(1.03f, 1.03f);
                _backdrop.OffsetTransformPosition = _backdrop.OffsetTransformPosition.Lerp(-norm * 16f, lerpT);
            }
            else if (_backdrop.OffsetTransformEnabled)
            {
                _backdrop.OffsetTransformScale = Vector2.One;
                _backdrop.OffsetTransformPosition = Vector2.Zero;
            }
        }

        if (_cards is not null && GodotObject.IsInstanceValid(_cards))
        {
            if (highFx)
            {
                UiJuice.EnsureVisualOffset(_cards);
                _cards.OffsetTransformPosition = _cards.OffsetTransformPosition.Lerp(norm * 20f, lerpT);
            }
            else if (_cards.OffsetTransformEnabled)
            {
                _cards.OffsetTransformPosition = Vector2.Zero;
            }
        }
    }

    private void OnContinue()
    {
        if (RunRuntime.TryLoadLatest())
        {
            _ = RunUiController.OpenRunMainAsync();
            return;
        }
        RefreshContinue();
    }

    protected override void OnOpen() => RefreshContinue();

    private void RefreshContinue()
    {
        var hasSave = RunRuntime.HasSave;
        if (LoadBtn != null)
            LoadBtn.Disabled = !hasSave;

        if (LoadSummaryLabel != null)
        {
            if (hasSave && RunRuntime.TryPeekSaveSummary(out var storyId, out var ring, out var maxRing))
            {
                var storyName = storyId;
                if (Facade<GlobalModController>().Store.TryGetStory(storyId, out var story)
                    && !string.IsNullOrWhiteSpace(story.DisplayNameId))
                {
                    storyName = Localization.Tr(story.DisplayNameId);
                }

                LoadSummaryLabel.Visible = true;
                LoadSummaryLabel.Text = string.Format(
                    Localization.Tr("UI_MENU_CONTINUE_SUMMARY"), storyName, ring, maxRing);
            }
            else
            {
                LoadSummaryLabel.Visible = false;
                LoadSummaryLabel.Text = "";
            }
        }
    }

    protected override void UpdateView()
    {
    }
}
