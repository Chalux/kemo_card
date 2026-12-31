using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Global.Ui.Tip;
using KemoCard.Mod.Run.Ui.CombatUi.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 战场上的敌人：立绘或占位图标（<see cref="BindPresentation"/> 支持序列帧）
/// + 常驻血条 + buff 列表；悬停显示属性摘要；选目标态可点击。
/// </summary>
public partial class EnemyUnitCmp : BaseCmp
{
    [Export] private CharacterPresenter? _presenter;
    [Export] private Label? _lblName;
    [Export] private Label? _lblIntent;
    [Export] private Control? _intentBadge;
    [Export] private TextureRect? _intentIcon;
    [Export] private HpBarCmp? _hp;
    [Export] private BuffListCmp? _buffs;
    [Export] private Panel? _highlight;
    [Export] private Label? _focusMark;
    [Export] private TextureRect? _crosshair;

    private static readonly Dictionary<EEnemyIntentKind, Texture2D?> IntentIconCache = [];

    /// <summary>点击回调（选目标态），参数为敌人索引。</summary>
    public Action<int>? Clicked { get; set; }

    /// <summary>悬停状态变更回调（参数：敌人索引、是否进入悬停）。</summary>
    public Action<int, bool>? HoverChanged { get; set; }

    /// <summary>选目标态下提供该敌人实时伤害/效果预览文案（返回 null 表示不附加）。</summary>
    public Func<int, string?>? TargetPreviewProvider { get; set; }

    public int EnemyIndex { get; private set; } = -1;
    public string? BoundRuntimeId => _unit?.RuntimeId;
    public HpBarCmp? HpBar => _hp;
    public BuffListCmp? BuffList => _buffs;

    /// <summary>视觉中心锚点（供弹道/受击动画定位，不依赖外部硬编码子节点名）。</summary>
    public Control VisualAnchor => (Control?)_presenter ?? this;

    private EnemyUnit? _unit;
    private EnemyDto? _definition;
    private bool _targetable;
    private bool _marbleFocused;
    private bool _hovered;
    private bool _dissolved;
    private EEnemyIntentKind _lastIntentKind = EEnemyIntentKind.None;
    private int _lastActionCount = -1;
    private Tween? _marbleFocusTween;
    private Tween? _intentPulseTween;

    protected override void OnReady()
    {
        MouseFilter = MouseFilterEnum.Stop;
        if (_focusMark != null)
        {
            _focusMark.Text = "◎";
            _focusMark.TooltipText = Localization.Tr("UI_COMBAT_MARBLE_FOCUS");
            _focusMark.SelfModulate = KemoPalette.Accent;
        }
    }

    protected override void InitEvent()
    {
        OnClicks(this, () =>
        {
            if (_targetable && EnemyIndex >= 0)
                Clicked?.Invoke(EnemyIndex);
        });
        Binder.OnMouseEnterExit(this, OnHoverEntered, OnHoverExited);
    }

    protected override void OnExitTree()
    {
        _marbleFocusTween?.Kill();
        _marbleFocusTween = null;
        _intentPulseTween?.Kill();
        _intentPulseTween = null;
        KeywordTipService.Current?.HideTips(this);
    }

    public void Bind(int enemyIndex, EnemyUnit unit, EnemyDto? definition)
    {
        EnemyIndex = enemyIndex;
        _unit = unit;
        _definition = definition;
        _dissolved = false;
        _hovered = false;
        _lastIntentKind = EEnemyIntentKind.None;
        _lastActionCount = -1;
        if (_lblName != null)
            _lblName.Text = CombatUnitFormat.DisplayName(definition?.DisplayNameId, unit.DefinitionId);

        BindPresentation(null);
        Refresh();
    }

    /// <summary>与模拟器对账：血条终值、buff 列表、阵亡态。</summary>
    /// <remarks>
    /// 阵亡即退场（2026-09-26）：不留在场上当幽灵——<see cref="Visible"/> 置 false 后
    /// 所在 HBox 会让存活敌人重新排布；<see cref="FadeOutAsync"/> 先把当前实例淡出，随后这里收尾隐藏。
    /// </remarks>
    public void Refresh()
    {
        if (_unit is null)
            return;

        _hp?.SetValue(_unit.CurrentHp, _unit.MaxHp);
        SetLifeBarColor(_unit.LifeBarIndex, _unit.LifeBarCount);
        SetIntent(_unit.Intent);
        _buffs?.Bind(_unit.Buffs.Visible);
        Visible = _unit.IsAlive;
        if (_unit.IsAlive)
        {
            Modulate = Modulate with { A = 1f };
            if (_dissolved)
            {
                _dissolved = false;
                _presenter?.ResetVisualEffects();
            }
        }
        RefreshOutline();
    }

    /// <summary>
    /// 序列帧接口预留：传入 <see cref="CharacterPresentationDto"/> 即可播放（复用角色的 <see cref="CharacterPresenter"/>）。
    /// 没有序列帧时沿用敌人定义的立绘，缺失立绘时由呈现组件处理占位图。
    /// </summary>
    public void BindPresentation(CharacterPresentationDto? presentation)
    {
        if (_presenter == null)
            return;

        if (_unit is null)
        {
            _presenter.Visible = false;
            return;
        }

        _presenter.Visible = true;
        _presenter.Bind(_unit.DefinitionId, _definition?.ArtPath ?? string.Empty, presentation, EContentCategory.Enemy);
    }

    public void SetTargetable(bool targetable)
    {
        _targetable = targetable && (_unit?.IsAlive ?? false);
        if (_highlight != null)
        {
            _highlight.Visible = _targetable;
            _highlight.SelfModulate = KemoPalette.Danger;
        }

        RefreshOutline();
        MouseDefaultCursorShape = _targetable ? CursorShape.PointingHand : CursorShape.Arrow;
    }

    /// <summary>弹珠阶段的敌方聚焦（Focus，点击切换 Count 分配优先级）；切换选中时播放 100bcards 风格弹入与呼吸脉冲。</summary>
    public void SetMarbleFocused(bool focused)
    {
        var changed = _marbleFocused != focused;
        _marbleFocused = focused;
        RefreshOutline();
        if (_focusMark == null)
            return;

        _focusMark.Visible = focused;
        if (!focused)
        {
            _marbleFocusTween?.Kill();
            _marbleFocusTween = null;
            _focusMark.Scale = Vector2.One;
            return;
        }

        if (changed && IsInsideTree())
        {
            _marbleFocusTween?.Kill();
            _marbleFocusTween = MarbleUiMotion.PlayFocusPop(_focusMark, () =>
            {
                if (_marbleFocused && _focusMark is not null && _focusMark.Visible)
                {
                    _marbleFocusTween?.Kill();
                    _marbleFocusTween = MarbleUiMotion.PlayFocusBreath(_focusMark);
                }
            });
        }
    }

    /// <summary>敌方嘲讽标识：是否显示 Crosshair（判定见 <see cref="CombatTauntMarks.ResolveEnemies"/>）。</summary>
    public void SetTauntMark(bool marked)
    {
        if (_crosshair != null)
            _crosshair.Visible = marked;
    }

    public Task ShakeAsync(float duration) => UnitTweens.ShakeAsync(this, 8f, duration);

    public Task PlayHitImpactAsync(float duration)
    {
        var shake = UnitTweens.HitSquashAndShakeAsync(this, 9f, duration);
        var flash = _presenter?.PlayHitFlashAsync(duration) ?? Task.CompletedTask;
        return Task.WhenAll(shake, flash);
    }

    public Task PlayTelegraphAsync(float duration) =>
        _presenter?.PlayTelegraphAsync(KemoPalette.Danger, duration) ?? Task.CompletedTask;

    public void SetLifeBarColor(int index, int count)
    {
        _hp?.SetLifeBarColors(index, count);
    }

    public void SetIntent(EnemyIntentChangedEvent? intent)
    {
        if (_lblIntent is not null)
        {
            _lblIntent.Text = intent is { AwaitingLifeBar: true }
                ? Localization.Tr("UI_COMBAT_INTENT_LIFE_BAR")
                : intent is null || string.IsNullOrWhiteSpace(intent.SkillNameId)
                    ? Localization.Tr("UI_COMBAT_INTENT_NONE")
                    : string.Format(Localization.Tr("UI_COMBAT_INTENT_SKILL"), Localization.Tr(intent.SkillNameId), intent.ActionCount);
            _lblIntent.TooltipText = intent is not null && !string.IsNullOrWhiteSpace(intent.SkillDescriptionId)
                ? KeywordTextFormatter.StripKeywordLinks(Localization.Tr(intent.SkillDescriptionId)) : _lblIntent.Text;
        }

        UpdateIntentBadge(intent);
    }

    private void UpdateIntentBadge(EnemyIntentChangedEvent? intent)
    {
        if (_intentBadge is null)
            return;

        var kind = ResolveIntentKind(intent);
        var actionCount = intent?.ActionCount ?? -1;
        var changed = kind != _lastIntentKind || actionCount != _lastActionCount;
        _lastIntentKind = kind;
        _lastActionCount = actionCount;

        if (kind == EEnemyIntentKind.None)
        {
            _intentPulseTween?.Kill();
            _intentPulseTween = null;
            _intentBadge.Visible = false;
            return;
        }

        _intentBadge.Visible = true;
        var tint = ResolveIntentColor(kind);
        _intentBadge.SelfModulate = tint;
        if (_intentIcon is not null)
        {
            _intentIcon.Texture = LoadIntentIcon(kind);
            _intentIcon.SelfModulate = tint;
        }

        if (changed && IsInsideTree())
            UiJuice.PlayPop(_intentBadge, peakScale: 1.22f, duration: 0.22f);

        _intentPulseTween?.Kill();
        _intentPulseTween = null;
        if (intent is { ActionCount: 1, AwaitingLifeBar: false } && IsInsideTree())
        {
            UiJuice.CenterPivot(_intentBadge);
            _intentPulseTween = _intentBadge.CreateTween().SetLoops();
            _intentPulseTween.TweenProperty(_intentBadge, Control.PropertyName.Scale.ToString(), new Vector2(1.08f, 1.08f), 0.55f)
                .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
            _intentPulseTween.TweenProperty(_intentBadge, Control.PropertyName.Scale.ToString(), Vector2.One, 0.55f)
                .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        }
        else
        {
            _intentBadge.Scale = Vector2.One;
        }
    }

    private static EEnemyIntentKind ResolveIntentKind(EnemyIntentChangedEvent? intent)
    {
        if (intent is null)
            return EEnemyIntentKind.None;
        if (intent.IntentKind != EEnemyIntentKind.None)
            return intent.IntentKind;
        if (intent.AwaitingLifeBar)
            return EEnemyIntentKind.LifeBar;
        return string.IsNullOrWhiteSpace(intent.SkillNameId) ? EEnemyIntentKind.None : EEnemyIntentKind.Special;
    }

    private static Color ResolveIntentColor(EEnemyIntentKind kind) => kind switch
    {
        EEnemyIntentKind.Attack or EEnemyIntentKind.MultiAttack => KemoPalette.Danger,
        EEnemyIntentKind.Defend => new Color("6ec6ff"),
        EEnemyIntentKind.Heal => KemoPalette.Heal,
        EEnemyIntentKind.Buff => KemoPalette.Accent,
        EEnemyIntentKind.Debuff => new Color("c57bff"),
        EEnemyIntentKind.Summon or EEnemyIntentKind.Special => new Color("5ce1e6"),
        EEnemyIntentKind.LifeBar => new Color("ffd166"),
        _ => Colors.White,
    };

    private static Texture2D? LoadIntentIcon(EEnemyIntentKind kind)
    {
        if (IntentIconCache.TryGetValue(kind, out var cached))
            return cached;

        var file = kind switch
        {
            EEnemyIntentKind.Attack => "intent_attack.svg",
            EEnemyIntentKind.MultiAttack => "intent_multi_attack.svg",
            EEnemyIntentKind.Defend => "intent_defend.svg",
            EEnemyIntentKind.Heal => "intent_heal.svg",
            EEnemyIntentKind.Buff => "intent_buff.svg",
            EEnemyIntentKind.Debuff => "intent_debuff.svg",
            EEnemyIntentKind.Summon => "intent_summon.svg",
            EEnemyIntentKind.LifeBar => "intent_lifebar.svg",
            EEnemyIntentKind.Special => "intent_special.svg",
            _ => null,
        };

        Texture2D? texture = null;
        if (file is not null)
        {
            var path = $"res://Resource/Asset/Icon/Intent/{file}";
            if (ResourceLoader.Exists(path))
                texture = ResourceLoader.Load<Texture2D>(path);
        }

        IntentIconCache[kind] = texture;
        return texture;
    }

    public Task LungeAsync(float duration) => UnitTweens.PulseAsync(this, 1.08f, duration);

    /// <summary>阵亡退场：播放像素溶解 + 淡出（随后的 <see cref="Refresh"/> 隐藏并释放占位）。</summary>
    public Task FadeOutAsync(float duration)
    {
        _dissolved = true;
        var dissolve = _presenter?.PlayDissolveOutAsync(duration) ?? Task.CompletedTask;
        var fade = UnitTweens.FadeAsync(this, 0f, duration);
        return Task.WhenAll(dissolve, fade);
    }

    private void RefreshOutline()
    {
        if (_presenter is null)
            return;

        if (_unit is not { IsAlive: true } || !Visible)
        {
            _presenter.SetOutline(Colors.Transparent);
            return;
        }

        if (_targetable)
        {
            var c = KemoPalette.Danger;
            var boost = _hovered ? 1.55f : 1.25f;
            _presenter.SetOutline(new Color(c.R * boost, c.G * boost, c.B * boost, _hovered ? 1.0f : 0.85f), _hovered ? 2.2f : 1.6f);
        }
        else if (_marbleFocused)
        {
            var c = KemoPalette.Accent;
            _presenter.SetOutline(new Color(c.R * 1.35f, c.G * 1.35f, c.B * 1.35f, 0.95f), 2.0f);
        }
        else if (_hovered)
        {
            _presenter.SetOutline(new Color(1.05f, 0.98f, 1.2f, 0.55f), 1.3f);
        }
        else
        {
            _presenter.SetOutline(Colors.Transparent);
        }
    }

    #region 悬停属性摘要

    private void OnHoverEntered()
    {
        if (_unit is null)
            return;

        _hovered = true;
        RefreshOutline();

        var title = CombatUnitFormat.DisplayName(_definition?.DisplayNameId, _unit.DefinitionId);
        var lines = new List<string>();
        var preview = TargetPreviewProvider?.Invoke(EnemyIndex);
        if (!string.IsNullOrWhiteSpace(preview))
            lines.Add(preview);
        var identity = CombatUnitFormat.RaceAndRole(_unit.Race, _definition?.Role ?? ERole.None);
        if (identity.Length > 0)
            lines.Add(identity);
        lines.Add(string.Format(Localization.Tr("UI_COMBAT_TIP_HP"), _unit.CurrentHp, _unit.MaxHp));
        if (!string.IsNullOrWhiteSpace(_definition?.DescId))
            lines.Add(Localization.Tr(_definition.DescId));
        if (_unit.Intent is { } intent)
        {
            lines.Add(_lblIntent?.Text ?? "");
            if (!string.IsNullOrWhiteSpace(intent.SkillDescriptionId))
                lines.Add(Localization.Tr(intent.SkillDescriptionId));
        }
        lines.Add(string.Format(
            Localization.Tr("UI_COMBAT_TIP_ATTACK"),
            CombatUnitFormat.Attack(_unit.Asc)));
        lines.Add(string.Format(
            Localization.Tr("UI_COMBAT_TIP_DEFENSE"),
            CombatUnitFormat.Defense(_unit.Asc)));

        var body = string.Join("\n", lines);
        var tips = KeywordTipService.BuildKeywordEffectTips(body, KeywordCatalog.Shared, Localization.Tr);
        tips.Insert(0, (title, body));
        KeywordTipService.Current?.ShowCustomTips(this, tips, TipSide.Left);
        if (EnemyIndex >= 0)
            HoverChanged?.Invoke(EnemyIndex, true);
    }

    private void OnHoverExited()
    {
        _hovered = false;
        RefreshOutline();
        if (EnemyIndex >= 0)
            HoverChanged?.Invoke(EnemyIndex, false);
        KeywordTipService.Current?.HideTips(this);
    }

    #endregion
}