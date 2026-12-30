using Godot;
using KemoCard.Domain.Presentation;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 独立角色特效预览实验室：复用与实战完全一致的 <see cref="CombatVfxPlayer"/>、
/// 3× <see cref="CombatPixelCanvas"/> 与 <see cref="DomainBackdropController"/>，
/// 支持浏览已开放角色的普攻、主动技与领域背景切换。
/// </summary>
public partial class CharacterVfxLab : Control
{
    private static readonly float[] SpeedValues = [0.5f, 1.0f, 1.5f, 2.0f, 3.0f];
    private static readonly (string Label, bool IsRuins, string? DomainId)[] BackdropPresets =
    [
        ("峡谷背景", false, null),
        ("遗迹背景", true, null),
        ("领域：卡特狂奏", false, "carter_frenzied_domain"),
        ("领域：虚空", false, "void_domain"),
        ("领域：冰域", true, "glacial_domain"),
    ];

    [Export] private Label? _specInfo;
    [Export] private Control? _arena;
    [Export] private Control? _backgroundRoot;
    [Export] private TextureRect? _baseBackdrop;
    [Export] private TextureRect? _domainBackdropA;
    [Export] private TextureRect? _domainBackdropB;
    [Export] private Control? _backVfxLayer;
    [Export] private Control? _frontVfxLayer;
    [Export] private TextureRect? _casterVisual;
    [Export] private Label? _casterName;
    [Export] private TextureRect? _enemy0Visual;
    [Export] private Label? _enemy0Name;
    [Export] private TextureRect? _enemy1Visual;
    [Export] private Label? _enemy1Name;
    [Export] private TextureRect? _enemy2Visual;
    [Export] private Label? _enemy2Name;
    [Export] private OptionButton? _characterOption;
    [Export] private OptionButton? _actionOption;
    [Export] private OptionButton? _targetOption;
    [Export] private OptionButton? _backdropOption;
    [Export] private OptionButton? _speedOption;
    [Export] private CheckButton? _highVfxCheck;
    [Export] private CheckButton? _shakeCheck;
    [Export] private CheckButton? _loopCheck;
    [Export] private Button? _btnPrev;
    [Export] private Button? _btnPlay;
    [Export] private Button? _btnNext;
    [Export] private Control? _fxLayer;
    [Export] private Texture2D? _canyonBackdrop;
    [Export] private Texture2D? _ruinsBackdrop;
    [Export] private RunBackdropSet? _backdrops;
    [Export] private PackedScene? _damageNumberScene;

    private readonly BindingScope _binder = new();
    private readonly DomainBackdropController _domainBackdrop = new();
    private readonly CombatVfxPlayer _vfxPlayer = new();

    private TextureRect[] _enemyVisuals = [];
    private Label[] _enemyNames = [];
    private IReadOnlyList<CharacterVfxActionEntry> _actions = [];
    private int _selectedEnemyIndex;
    private int _playGeneration;
    private CancellationTokenSource? _playCts;

    private float _savedSpeed;
    private bool _savedHighVfx;
    private bool _savedShake;
    private bool _settingsSaved;

    public override void _Ready()
    {
        _savedSpeed = PresentationSettings.CombatSpeedScale;
        _savedHighVfx = PresentationSettings.HighVisualEffectsEnabled;
        _savedShake = PresentationSettings.ScreenShakeEnabled;
        _settingsSaved = true;

        _enemyVisuals = [_enemy0Visual!, _enemy1Visual!, _enemy2Visual!];
        _enemyNames = [_enemy0Name!, _enemy1Name!, _enemy2Name!];

        _domainBackdrop.Bind(_backgroundRoot, _baseBackdrop, _domainBackdropA, _domainBackdropB, _backdrops);
        _vfxPlayer.Bind(this, _backVfxLayer, _frontVfxLayer, _domainBackdrop);

        PopulateOptions();
        BindEvents();
        SelectCharacter(0);
        UpdateEnemySelectionVisuals();
        ApplyPresentationSettings();
    }

    public override void _ExitTree()
    {
        CancelPlayback();
        _domainBackdrop.Reset();
        _binder.UnbindAll();
        if (_settingsSaved)
        {
            PresentationSettings.CombatSpeedScale = _savedSpeed;
            PresentationSettings.HighVisualEffectsEnabled = _savedHighVfx;
            PresentationSettings.ScreenShakeEnabled = _savedShake;
            _settingsSaved = false;
        }
        base._ExitTree();
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key ||
            key.CtrlPressed || key.AltPressed || key.MetaPressed)
            return;

        switch (key.Keycode)
        {
            case Key.Space:
            case Key.Enter:
            case Key.KpEnter:
                TriggerPlay();
                break;
            case Key.Left:
                StepAction(-1);
                break;
            case Key.Right:
                StepAction(1);
                break;
            case Key.Up:
                StepCharacter(-1);
                break;
            case Key.Down:
                StepCharacter(1);
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    private void PopulateOptions()
    {
        if (_characterOption is not null)
        {
            _characterOption.Clear();
            foreach (var entry in CombatVfxCatalog.PreviewRoster)
                _characterOption.AddItem($"{entry.DisplayName} [{entry.Element}]");
            _characterOption.Select(0);
        }

        if (_targetOption is not null)
        {
            _targetOption.Clear();
            _targetOption.AddItem("单体目标");
            _targetOption.AddItem("全体 (3 目标)");
            _targetOption.AddItem("自身");
            _targetOption.Select(0);
        }

        if (_backdropOption is not null)
        {
            _backdropOption.Clear();
            foreach (var preset in BackdropPresets)
                _backdropOption.AddItem(preset.Label);
            _backdropOption.Select(0);
        }

        if (_speedOption is not null)
        {
            _speedOption.Clear();
            foreach (var speed in SpeedValues)
                _speedOption.AddItem($"{speed:0.#}×");
            _speedOption.Select(1);
        }
    }

    private void BindEvents()
    {
        if (_btnPrev is not null)
            _binder.OnPressed(_btnPrev, () => StepAction(-1));
        if (_btnPlay is not null)
            _binder.OnPressed(_btnPlay, TriggerPlay);
        if (_btnNext is not null)
            _binder.OnPressed(_btnNext, () => StepAction(1));

        BindSignal(_characterOption,
            () => _characterOption!.ItemSelected += OnCharacterSelected,
            () => _characterOption!.ItemSelected -= OnCharacterSelected);
        BindSignal(_actionOption,
            () => _actionOption!.ItemSelected += OnActionSelected,
            () => _actionOption!.ItemSelected -= OnActionSelected);
        BindSignal(_targetOption,
            () => _targetOption!.ItemSelected += OnTargetSelected,
            () => _targetOption!.ItemSelected -= OnTargetSelected);
        BindSignal(_backdropOption,
            () => _backdropOption!.ItemSelected += OnBackdropSelected,
            () => _backdropOption!.ItemSelected -= OnBackdropSelected);
        BindSignal(_speedOption,
            () => _speedOption!.ItemSelected += OnSettingsChanged,
            () => _speedOption!.ItemSelected -= OnSettingsChanged);
        BindSignal(_highVfxCheck,
            () => _highVfxCheck!.Toggled += OnToggleChanged,
            () => _highVfxCheck!.Toggled -= OnToggleChanged);
        BindSignal(_shakeCheck,
            () => _shakeCheck!.Toggled += OnToggleChanged,
            () => _shakeCheck!.Toggled -= OnToggleChanged);
        BindSignal(_loopCheck,
            () => _loopCheck!.Toggled += OnLoopToggled,
            () => _loopCheck!.Toggled -= OnLoopToggled);

        for (var i = 0; i < _enemyVisuals.Length; i++)
        {
            var index = i;
            var visual = _enemyVisuals[i];
            void Handler(InputEvent ev)
            {
                if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
                {
                    _selectedEnemyIndex = index;
                    UpdateEnemySelectionVisuals();
                }
            }
            _binder.Bind(
                () => visual.GuiInput += Handler,
                () =>
                {
                    if (GodotObject.IsInstanceValid(visual))
                        visual.GuiInput -= Handler;
                });
        }
    }

    private void BindSignal(GodotObject? target, Action subscribe, Action unsubscribe)
    {
        if (target is null)
            return;

        _binder.Bind(
            subscribe,
            () =>
            {
                if (GodotObject.IsInstanceValid(target))
                    unsubscribe();
            });
    }

    private void OnCharacterSelected(long index)
    {
        SelectCharacter((int)index);
        if (_loopCheck is { ButtonPressed: true })
            TriggerPlay();
    }

    private void OnActionSelected(long index)
    {
        if (index >= 0 && index < _actions.Count && _targetOption is not null)
            _targetOption.Select((int)_actions[(int)index].DefaultTarget);
        UpdateSpecInfo();
        if (_loopCheck is { ButtonPressed: true })
            TriggerPlay();
    }

    private void OnTargetSelected(long _) => UpdateSpecInfo();

    private void OnBackdropSelected(long index)
    {
        if (index < 0 || index >= BackdropPresets.Length)
            return;

        var preset = BackdropPresets[(int)index];
        if (_baseBackdrop is not null)
            _baseBackdrop.Texture = preset.IsRuins ? _ruinsBackdrop : _canyonBackdrop;
        _ = _domainBackdrop.TransitionToAsync(preset.DomainId);
    }

    private void OnSettingsChanged(long _) => ApplyPresentationSettings();

    private void OnToggleChanged(bool _) => ApplyPresentationSettings();

    private void OnLoopToggled(bool enabled)
    {
        if (enabled)
            TriggerPlay();
        else
            CancelPlayback();
    }

    private void ApplyPresentationSettings()
    {
        if (_speedOption is not null)
        {
            var idx = Math.Clamp(_speedOption.Selected, 0, SpeedValues.Length - 1);
            PresentationSettings.CombatSpeedScale = SpeedValues[idx];
        }
        if (_highVfxCheck is not null)
            PresentationSettings.HighVisualEffectsEnabled = _highVfxCheck.ButtonPressed;
        if (_shakeCheck is not null)
            PresentationSettings.ScreenShakeEnabled = _shakeCheck.ButtonPressed;
    }

    private void SelectCharacter(int index)
    {
        var roster = CombatVfxCatalog.PreviewRoster;
        if (roster.Count == 0)
            return;

        var clamped = ((index % roster.Count) + roster.Count) % roster.Count;
        _characterOption?.Select(clamped);
        var entry = roster[clamped];
        if (_casterName is not null)
            _casterName.Text = entry.DisplayName;

        _actions = CombatVfxCatalog.ListActions(entry.CharacterId);
        if (_actionOption is not null)
        {
            _actionOption.Clear();
            foreach (var action in _actions)
                _actionOption.AddItem(action.Label);
            _actionOption.Select(0);
        }

        if (_actions.Count > 0 && _targetOption is not null)
            _targetOption.Select((int)_actions[0].DefaultTarget);

        UpdateSpecInfo();
    }

    private void StepCharacter(int delta)
    {
        var count = CombatVfxCatalog.PreviewRoster.Count;
        if (count == 0 || _characterOption is null)
            return;

        var next = ((_characterOption.Selected + delta) % count + count) % count;
        SelectCharacter(next);
        TriggerPlay();
    }

    private void StepAction(int delta)
    {
        if (_characterOption is null || _actionOption is null || _actions.Count == 0)
            return;

        var nextAction = _actionOption.Selected + delta;
        if (nextAction < 0)
        {
            var prevChar = ((_characterOption.Selected - 1) % CombatVfxCatalog.PreviewRoster.Count + CombatVfxCatalog.PreviewRoster.Count) % CombatVfxCatalog.PreviewRoster.Count;
            SelectCharacter(prevChar);
            _actionOption.Select(_actions.Count - 1);
            if (_targetOption is not null)
                _targetOption.Select((int)_actions[^1].DefaultTarget);
        }
        else if (nextAction >= _actions.Count)
        {
            var nextChar = (_characterOption.Selected + 1) % CombatVfxCatalog.PreviewRoster.Count;
            SelectCharacter(nextChar);
        }
        else
        {
            _actionOption.Select(nextAction);
            if (_targetOption is not null)
                _targetOption.Select((int)_actions[nextAction].DefaultTarget);
        }

        UpdateSpecInfo();
        TriggerPlay();
    }

    private void UpdateEnemySelectionVisuals()
    {
        for (var i = 0; i < _enemyNames.Length; i++)
        {
            var selected = i == _selectedEnemyIndex;
            _enemyNames[i].SelfModulate = selected ? KemoPalette.Accent : Colors.White;
            _enemyNames[i].Text = selected ? $"◎ 靶标 {i + 1}" : $"靶标 {i + 1}";
        }
    }

    private CombatVfxRequest BuildRequest()
    {
        var charIdx = Math.Clamp(_characterOption?.Selected ?? 0, 0, CombatVfxCatalog.PreviewRoster.Count - 1);
        var entry = CombatVfxCatalog.PreviewRoster[charIdx];
        var actionIdx = Math.Clamp(_actionOption?.Selected ?? 0, 0, Math.Max(0, _actions.Count - 1));
        var action = _actions.Count > 0
            ? _actions[actionIdx]
            : new CharacterVfxActionEntry("普攻", null, false, false, 0, 1, CombatVfxTargetHint.SingleEnemy);

        var targetHint = (CombatVfxTargetHint)Math.Clamp(_targetOption?.Selected ?? 0, 0, 2);
        var casterGlobal = CenterOf(_casterVisual);
        IReadOnlyList<Vector2> targetGlobals = targetHint switch
        {
            CombatVfxTargetHint.Self => [casterGlobal],
            CombatVfxTargetHint.AllEnemies => _enemyVisuals.Select(CenterOf).ToArray(),
            _ => [CenterOf(_enemyVisuals[Math.Clamp(_selectedEnemyIndex, 0, _enemyVisuals.Length - 1)])],
        };

        return new CombatVfxRequest(
            entry.CharacterId,
            action.SkillId,
            AnimationId: null,
            SfxId: null,
            entry.Element,
            action.IsActiveSkill,
            action.IsFollowUp,
            action.TierIndex,
            action.TierCount,
            casterGlobal,
            targetGlobals);
    }

    private void UpdateSpecInfo()
    {
        if (_specInfo is null || _actions.Count == 0)
            return;

        var req = BuildRequest();
        var spec = CombatVfxCatalog.Resolve(req);
        var detail = spec.Style switch
        {
            CombatVfxStyle.ScreenImpact => $"Effect={spec.ScreenEffect} Strength={spec.Strength:0.00} Flash={spec.Flash}",
            CombatVfxStyle.SpriteClip => $"Clip={spec.SpriteFramesPath}",
            _ => $"Contact={spec.ContactSeconds:0.00}s Dur={spec.DurationSeconds:0.00}s Scale={spec.Scale:0.00} PerTarget={spec.PerTarget}",
        };
        _specInfo.Text = $"[{spec.Id}]  Layer={spec.Layer}  Style={spec.Style}  {detail}  |  Space播放  ←/→换招式  ↑/↓换角色";
    }

    private void TriggerPlay()
    {
        CancelPlayback();
        ApplyPresentationSettings();
        var generation = ++_playGeneration;
        var cts = new CancellationTokenSource();
        _playCts = cts;
        _ = PlayLoopAsync(generation, cts.Token);
    }

    private async Task PlayLoopAsync(int generation, CancellationToken ct)
    {
        try
        {
            do
            {
                var req = BuildRequest();
                var targetHint = (CombatVfxTargetHint)Math.Clamp(_targetOption?.Selected ?? 0, 0, 2);

                if (_casterVisual is not null && IsInstanceValid(_casterVisual))
                    _ = UnitTweens.PulseAsync(_casterVisual, 1.09f, PresentationSettings.ScaleDuration(0.18f), throwOnCancellation: false);

                await _vfxPlayer.PlayAsync(req, ct);
                if (generation != _playGeneration || ct.IsCancellationRequested || !IsInsideTree())
                    return;

                if (targetHint == CombatVfxTargetHint.Self)
                {
                    if (_casterVisual is not null && IsInstanceValid(_casterVisual))
                    {
                        _ = UnitTweens.PulseAsync(_casterVisual, 1.12f, PresentationSettings.ScaleDuration(0.22f), throwOnCancellation: false);
                        SpawnNumber(CenterOf(_casterVisual), "+BUFF", KemoPalette.Heal, DamageNumberStyle.Heal);
                    }
                }
                else
                {
                    if (req.IsActiveSkill)
                        _ = UnitTweens.StageShakeAsync(_arena, 6.0f, PresentationSettings.ScaleDuration(0.20f));

                    var indices = targetHint == CombatVfxTargetHint.AllEnemies
                        ? new[] { 0, 1, 2 }
                        : new[] { Math.Clamp(_selectedEnemyIndex, 0, _enemyVisuals.Length - 1) };
                    var dmgText = req.IsActiveSkill ? "-320" : "-120";
                    var dmgStyle = req.IsActiveSkill ? DamageNumberStyle.Heavy : DamageNumberStyle.Normal;
                    foreach (var idx in indices)
                    {
                        var visual = _enemyVisuals[idx];
                        if (!IsInstanceValid(visual))
                            continue;
                        _ = UnitTweens.HitSquashAndShakeAsync(visual, req.IsActiveSkill ? 10f : 7f, PresentationSettings.ScaleDuration(0.22f));
                        SpawnNumber(CenterOf(visual), dmgText, KemoPalette.Danger, dmgStyle);
                    }
                }

                if (_loopCheck is not { ButtonPressed: true })
                    return;

                await UnitTweens.WaitAsync(this, 0.9f);
            }
            while (_loopCheck is { ButtonPressed: true } && generation == _playGeneration && !ct.IsCancellationRequested && IsInsideTree());
        }
        catch (OperationCanceledException)
        {
            // 手动切换招式或退出场景时静默中止
        }
    }

    private void CancelPlayback()
    {
        _playGeneration++;
        _vfxPlayer.ClearAll();
        var cts = _playCts;
        _playCts = null;
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void SpawnNumber(Vector2 globalCenter, string text, Color color, DamageNumberStyle style)
    {
        if (_damageNumberScene?.Instantiate() is not DamageNumberCmp number)
            return;

        (_fxLayer ?? this).AddChild(number);
        _ = number.PlayAsync(globalCenter, text, color, CombatAnimationTiming.DamageNumber, style);
    }

    private static Vector2 CenterOf(Control? control) =>
        control is null ? Vector2.Zero : control.GetGlobalTransform() * (control.Size * 0.5f);
}
