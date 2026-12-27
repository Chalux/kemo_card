using KemoCard.Domain.Presentation;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Audio;
using KemoCard.Domain.Audio;
using KemoCard.Frame.Display;
using KemoCard.Frame.Locale;
using KemoCard.Frame.Logging;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui.Comp;

namespace KemoCard.Mod.Global.Ui;

/// <summary>
/// 设置界面：按声明式配置表由三种行预制体（<see cref="SettingDropdownRow"/> / <see cref="SettingToggleRow"/> /
/// <see cref="SettingSliderRow"/>）动态实例化并绑定，不再在场景里手摆 11 行重复预制体或三份重复音频代码。
/// </summary>
public partial class SettingDlg : BaseDlg
{
    [Export] private TabContainer? _tabs;
    [Export] private Container? _rowContainer;
    [Export] private Container? _audioRowContainer;
    [Export] private Container? _gameRowContainer;
    [Export] private PackedScene? _dropdownRowScene;
    [Export] private PackedScene? _toggleRowScene;
    [Export] private PackedScene? _sliderRowScene;

    private SettingDropdownRow? _windowModeRow;
    private SettingDropdownRow? _resolutionRow;
    private SettingToggleRow? _vsyncRow;
    private SettingDropdownRow? _maxFpsRow;
    private SettingToggleRow? _suppressMarbleEndPromptRow;
    private SettingDropdownRow? _combatSpeedRow;
    private SettingToggleRow? _screenShakeRow;
    private SettingToggleRow? _highVisualEffectsRow;
    private SettingDropdownRow? _languageRow;
    private readonly Dictionary<int, (SettingToggleRow Mute, SettingSliderRow Volume)> _audioRows = [];
    private readonly Dictionary<int, int> _pendingBusVolumes = [];
    private bool _rowsBuilt;

    private bool _suppressApply;

    private string _confirmedWindowMode = WindowModeIds.Windowed;
    private string _confirmedResolution = DisplaySettingKeys.DefaultResolutionId;
    private bool _displayConfirmBusy;
    private int _displayConfirmEpoch;
    private Task<UIVo?>? _displayAlertTask;
    private string _revertWindowMode = WindowModeIds.Windowed;
    private string _revertResolution = DisplaySettingKeys.DefaultResolutionId;
    private string _trialWindowMode = WindowModeIds.Windowed;
    private string _trialResolution = DisplaySettingKeys.DefaultResolutionId;

    private bool _pendingVSync = DisplaySettingKeys.DefaultVSync;
    private int _pendingMaxFps = DisplaySettingKeys.DefaultMaxFps;
    private bool _pendingSuppressMarbleEndPrompt = GameSettingKeys.DefaultSuppressMarbleEndPrompt;
    private string _pendingCombatSpeed = GameSettingKeys.DefaultCombatSpeed;
    private bool _pendingScreenShake = GameSettingKeys.DefaultScreenShake;
    private bool _pendingHighVisualEffects = GameSettingKeys.DefaultHighVisualEffects;
    private int _pendingMuteFlag = AudioSettingKeys.DefaultMuteFlag;
    private string _pendingLanguage = LocaleSettingKeys.DefaultLanguage;

    public override string UIId => GlobalUiIds.Setting;
    public override string UIDir => "Src/mod/global/Ui";

    #region 生命周期

    protected override void InitEvent()
    {
        EnsureRowsBuilt();

        if (_windowModeRow != null)
        {
            Action<string> handler = _ => OnDisplayRowChanged();
            Binder.Bind(() => _windowModeRow.ValueChanged += handler, () => _windowModeRow.ValueChanged -= handler);
        }

        if (_resolutionRow != null)
        {
            Action<string> handler = _ => OnDisplayRowChanged();
            Binder.Bind(() => _resolutionRow.ValueChanged += handler, () => _resolutionRow.ValueChanged -= handler);
        }

        if (_vsyncRow != null)
        {
            Binder.Bind(() => _vsyncRow.ValueChanged += OnVSyncChanged, () => _vsyncRow.ValueChanged -= OnVSyncChanged);
        }

        if (_maxFpsRow != null)
        {
            Binder.Bind(() => _maxFpsRow.ValueChanged += OnMaxFpsChanged, () => _maxFpsRow.ValueChanged -= OnMaxFpsChanged);
        }

        if (_suppressMarbleEndPromptRow != null)
        {
            Binder.Bind(
                () => _suppressMarbleEndPromptRow.ValueChanged += OnSuppressMarbleEndPromptChanged,
                () => _suppressMarbleEndPromptRow.ValueChanged -= OnSuppressMarbleEndPromptChanged);
        }

        if (_combatSpeedRow != null)
        {
            Binder.Bind(
                () => _combatSpeedRow.ValueChanged += OnCombatSpeedChanged,
                () => _combatSpeedRow.ValueChanged -= OnCombatSpeedChanged);
        }

        if (_screenShakeRow != null)
        {
            Binder.Bind(
                () => _screenShakeRow.ValueChanged += OnScreenShakeChanged,
                () => _screenShakeRow.ValueChanged -= OnScreenShakeChanged);
        }

        if (_highVisualEffectsRow != null)
        {
            Binder.Bind(
                () => _highVisualEffectsRow.ValueChanged += OnHighVisualEffectsChanged,
                () => _highVisualEffectsRow.ValueChanged -= OnHighVisualEffectsChanged);
        }

        foreach (var bus in GamePresentationDefaults.Audio.All)
        {
            if (!_audioRows.TryGetValue(bus.BusIndex, out var pair))
                continue;

            var busIndex = bus.BusIndex;
            Action<bool> muteHandler = muted => OnMuteChanged(busIndex, muted);
            Binder.Bind(() => pair.Mute.ValueChanged += muteHandler, () => pair.Mute.ValueChanged -= muteHandler);

            Action<double> volHandler = value => OnVolumeChanged(busIndex, value);
            Binder.Bind(() => pair.Volume.ValueChanged += volHandler, () => pair.Volume.ValueChanged -= volHandler);
        }

        if (_languageRow != null)
        {
            Binder.Bind(() => _languageRow.ValueChanged += OnLanguageChanged, () => _languageRow.ValueChanged -= OnLanguageChanged);
        }
    }

    protected override void OnOpen()
    {
        EnsureRowsBuilt();
        TabContainerLocalization.ApplyTitles(_tabs, Localization.Tr);

        var settings = Facade<GlobalModController>().Snapshot.Settings;
        var display = DisplaySettingsParser.Parse(settings);
        var muteFlag = ReadIntSetting(settings, AudioSettingKeys.MuteFlag, AudioSettingKeys.DefaultMuteFlag);
        var suppressMarbleEndPrompt = ReadIntSetting(
            settings,
            GameSettingKeys.SuppressMarbleEndPrompt,
            GameSettingKeys.DefaultSuppressMarbleEndPrompt ? 1 : 0) != 0;
        var combatSpeedId = GameSettingsApplier.ParseCombatSpeedId(settings);
        var screenShake = GameSettingsApplier.ParseScreenShake(settings);
        var highVisualEffects = GameSettingsApplier.ParseHighVisualEffects(settings);

        PopulateOptions();

        // 历史存档可能保存了不在注册表中的上限（如旧版提供的 244）：补一项，
        // 保证下拉框显示的就是当前实际生效的限帧值，关闭时也不会把另一个档位写回。
        _maxFpsRow?.EnsureOption(display.MaxFps.ToString(), display.MaxFps.ToString());

        _suppressApply = true;
        _windowModeRow?.SetSelectedId(display.WindowMode, notify: false);
        _resolutionRow?.SetSelectedId(display.ResolutionId, notify: false);
        _vsyncRow?.SetValue(display.VSync, animate: false, notify: false);
        _maxFpsRow?.SetSelectedId(display.MaxFps.ToString(), notify: false);
        _suppressMarbleEndPromptRow?.SetValue(suppressMarbleEndPrompt, animate: false, notify: false);
        _combatSpeedRow?.SetSelectedId(combatSpeedId, notify: false);
        _screenShakeRow?.SetValue(screenShake, animate: false, notify: false);
        _highVisualEffectsRow?.SetValue(highVisualEffects, animate: false, notify: false);
        foreach (var bus in GamePresentationDefaults.Audio.All)
        {
            var volume = ReadIntSetting(settings, bus.SettingKey, AudioSettingKeys.DefaultVolumePercent);
            _pendingBusVolumes[bus.BusIndex] = volume;
            if (_audioRows.TryGetValue(bus.BusIndex, out var pair))
            {
                pair.Mute.SetValue(MuteFlagBits.IsMuted(muteFlag, bus.BusIndex), animate: false, notify: false);
                pair.Volume.SetValue(volume, notify: false);
            }
        }
        _languageRow?.SetSelectedId(display.LanguageCode, notify: false);
        _suppressApply = false;

        _confirmedWindowMode = display.WindowMode;
        _confirmedResolution = display.ResolutionId;
        _pendingVSync = display.VSync;
        _pendingMaxFps = display.MaxFps;
        _pendingSuppressMarbleEndPrompt = suppressMarbleEndPrompt;
        _pendingCombatSpeed = combatSpeedId;
        _pendingScreenShake = screenShake;
        _pendingHighVisualEffects = highVisualEffects;
        _pendingMuteFlag = muteFlag;
        _pendingLanguage = display.LanguageCode;
        _displayConfirmBusy = false;
    }

    protected override void OnClose()
    {
        CancelDisplayConfirmIfNeeded();
        PersistNonConfirmSettings();
    }

    #endregion

    #region 动态行构建与灌值

    private void EnsureRowsBuilt()
    {
        if (_rowsBuilt || _rowContainer == null)
            return;

        var created = new List<Control>(5 + GamePresentationDefaults.Audio.All.Count * 2);
        var windowModeRow = CreateRow<SettingDropdownRow>(_dropdownRowScene, "UI_SETTING_WINDOW_MODE", created);
        var resolutionRow = CreateRow<SettingDropdownRow>(_dropdownRowScene, "UI_SETTING_RESOLUTION", created);
        var vsyncRow = CreateRow<SettingToggleRow>(_toggleRowScene, "UI_SETTING_VSYNC", created);
        var maxFpsRow = CreateRow<SettingDropdownRow>(_dropdownRowScene, "UI_SETTING_MAX_FPS", created);
        var suppressMarbleEndPromptRow = CreateRow<SettingToggleRow>(
            _toggleRowScene, "UI_SETTING_SUPPRESS_MARBLE_END_PROMPT", created);
        var combatSpeedRow = CreateRow<SettingDropdownRow>(
            _dropdownRowScene, "UI_SETTING_COMBAT_SPEED", created);
        var screenShakeRow = CreateRow<SettingToggleRow>(
            _toggleRowScene, "UI_SETTING_SCREEN_SHAKE", created);
        var highVisualEffectsRow = CreateRow<SettingToggleRow>(
            _toggleRowScene, "UI_SETTING_HIGH_EFFECTS", created);

        var audioRows = new List<(int BusIndex, SettingToggleRow Mute, SettingSliderRow Volume)>(GamePresentationDefaults.Audio.All.Count);
        foreach (var bus in GamePresentationDefaults.Audio.All)
        {
            var muteRow = CreateRow<SettingToggleRow>(_toggleRowScene, bus.MuteLabelKey, created);
            var volumeRow = CreateRow<SettingSliderRow>(_sliderRowScene, bus.VolumeLabelKey, created);
            if (muteRow is not null && volumeRow is not null)
                audioRows.Add((bus.BusIndex, muteRow, volumeRow));
        }

        var languageRow = CreateRow<SettingDropdownRow>(_dropdownRowScene, "UI_SETTING_LANGUAGE", created);

        if (windowModeRow is null || resolutionRow is null || vsyncRow is null || maxFpsRow is null
            || suppressMarbleEndPromptRow is null || combatSpeedRow is null || screenShakeRow is null
            || highVisualEffectsRow is null || languageRow is null
            || audioRows.Count != GamePresentationDefaults.Audio.All.Count)
        {
            // 任一行创建失败时不留下孤儿节点，也不锁存 _rowsBuilt：下次打开设置会重试。
            foreach (var row in created)
            {
                if (GodotObject.IsInstanceValid(row))
                    row.Free();
            }

            return;
        }

        var displayTarget = _rowContainer;
        var audioTarget = _audioRowContainer ?? _rowContainer;
        var gameTarget = _gameRowContainer ?? _rowContainer;

        displayTarget.AddChild(windowModeRow);
        displayTarget.AddChild(resolutionRow);
        displayTarget.AddChild(vsyncRow);
        displayTarget.AddChild(maxFpsRow);

        foreach (var (_, muteRow, volumeRow) in audioRows)
        {
            audioTarget.AddChild(muteRow);
            audioTarget.AddChild(volumeRow);
        }

        gameTarget.AddChild(combatSpeedRow);
        gameTarget.AddChild(screenShakeRow);
        gameTarget.AddChild(highVisualEffectsRow);
        gameTarget.AddChild(suppressMarbleEndPromptRow);
        gameTarget.AddChild(languageRow);

        _windowModeRow = windowModeRow;
        _resolutionRow = resolutionRow;
        _vsyncRow = vsyncRow;
        _maxFpsRow = maxFpsRow;
        _suppressMarbleEndPromptRow = suppressMarbleEndPromptRow;
        _combatSpeedRow = combatSpeedRow;
        _screenShakeRow = screenShakeRow;
        _highVisualEffectsRow = highVisualEffectsRow;
        foreach (var (busIndex, muteRow, volumeRow) in audioRows)
            _audioRows[busIndex] = (muteRow, volumeRow);
        _languageRow = languageRow;
        _rowsBuilt = true;
    }

    private TRow? CreateRow<TRow>(PackedScene? template, string labelKey, List<Control> created)
        where TRow : Control
    {
        var node = template?.Instantiate();
        if (node is not TRow row)
        {
            if (node is not null)
            {
                AppLog.Warning(
                    $"SettingDlg 设置行预制体根类型不匹配：期望 {typeof(TRow).Name}，实际 {node.GetType().Name}（{labelKey}）。",
                    nameof(SettingDlg));
                node.Free();
            }
            else if (template is null)
            {
                AppLog.Warning($"SettingDlg 设置行预制体未配置（{labelKey}）。", nameof(SettingDlg));
            }
            else
            {
                AppLog.Warning($"SettingDlg 设置行预制体无法实例化（{labelKey}）。", nameof(SettingDlg));
            }

            return null;
        }

        switch (row)
        {
            case SettingDropdownRow dropdown:
                dropdown.SetNameKey(labelKey);
                break;
            case SettingToggleRow toggle:
                toggle.SetNameKey(labelKey);
                break;
            case SettingSliderRow slider:
                slider.SetNameKey(labelKey);
                break;
        }

        created.Add(row);
        return row;
    }

    private void PopulateOptions()
    {
        var windowModes = new List<(string id, string label)>(WindowModeRegistry.All.Count);
        foreach (var entry in WindowModeRegistry.All)
            windowModes.Add((entry.Id, entry.LabelKey));
        _windowModeRow?.SetOptions(windowModes);

        var resolutions = new List<(string id, string label)>(ResolutionRegistry.All.Count);
        foreach (var entry in ResolutionRegistry.All)
            resolutions.Add((entry.Id, entry.DisplayLabel));
        _resolutionRow?.SetOptions(resolutions);

        var maxFpsOptions = new List<(string id, string label)>(MaxFpsRegistry.All.Count);
        foreach (var entry in MaxFpsRegistry.All)
            maxFpsOptions.Add((entry.Id, entry.Limit == 0 ? "UI_SETTING_FPS_UNLIMITED" : entry.LabelKey ?? entry.FallbackLabel));
        _maxFpsRow?.SetOptions(maxFpsOptions);

        var combatSpeedOptions = new List<(string id, string label)>(GameSettingKeys.CombatSpeedOptions.Length);
        foreach (var entry in GameSettingKeys.CombatSpeedOptions)
            combatSpeedOptions.Add((entry.Id, entry.LabelKey));
        _combatSpeedRow?.SetOptions(combatSpeedOptions);

        var locales = new List<(string id, string label)>(LocaleRegistry.All.Count);
        foreach (var entry in LocaleRegistry.All)
            locales.Add((entry.Code, entry.DisplayNameKey));
        _languageRow?.SetOptions(locales);
    }

    private static int ReadIntSetting(IReadOnlyDictionary<string, string> settings, string key, int defaultValue)
    {
        if (!settings.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
            return defaultValue;

        return int.TryParse(raw, out var value) ? value : defaultValue;
    }

    #endregion

    #region 立即应用（非确认项）

    private void OnVSyncChanged(bool enabled)
    {
        if (_suppressApply)
            return;

        _pendingVSync = enabled;
        DisplayServer.WindowSetVsyncMode(
            enabled ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
    }

    private void OnMaxFpsChanged(string id)
    {
        if (_suppressApply)
            return;

        if (!int.TryParse(id, out var fps) || fps < 0)
        {
            AppLog.Warning($"无效最高帧率选项: {id}", nameof(SettingDlg));
            return;
        }

        _pendingMaxFps = fps;
        Engine.MaxFps = fps;
    }

    private void OnSuppressMarbleEndPromptChanged(bool suppressed)
    {
        if (_suppressApply)
            return;

        _pendingSuppressMarbleEndPrompt = suppressed;
    }

    private void OnCombatSpeedChanged(string id)
    {
        if (_suppressApply)
            return;

        _pendingCombatSpeed = id;
        foreach (var option in GameSettingKeys.CombatSpeedOptions)
        {
            if (string.Equals(option.Id, id, StringComparison.Ordinal))
            {
                PresentationSettings.CombatSpeedScale = option.Scale;
                return;
            }
        }
    }

    private void OnScreenShakeChanged(bool enabled)
    {
        if (_suppressApply)
            return;

        _pendingScreenShake = enabled;
        PresentationSettings.ScreenShakeEnabled = enabled;
    }

    private void OnHighVisualEffectsChanged(bool enabled)
    {
        if (_suppressApply)
            return;

        _pendingHighVisualEffects = enabled;
        PresentationSettings.HighVisualEffectsEnabled = enabled;
    }

    private void OnVolumeChanged(int busIndex, double value)
    {
        if (_suppressApply)
            return;

        var percent = (int)Math.Round(value);
        _pendingBusVolumes[busIndex] = percent;
        Sound.SetBusVolumePercent(busIndex, percent);
    }

    private void OnMuteChanged(int busIndex, bool muted)
    {
        if (_suppressApply)
            return;

        _pendingMuteFlag = MuteFlagBits.WithMuted(_pendingMuteFlag, busIndex, muted);
        Sound.SetMuteFlag(_pendingMuteFlag);
    }

    private void OnLanguageChanged(string code)
    {
        if (_suppressApply)
            return;

        _pendingLanguage = code;
        LocaleSettingsApplier.Apply(code);
        TabContainerLocalization.ApplyTitles(_tabs, Localization.Tr);
    }

    #endregion

    #region 显示确认流

    private void OnDisplayRowChanged()
    {
        if (_suppressApply)
            return;

        var intendedMode = _windowModeRow?.SelectedId ?? _confirmedWindowMode;
        var intendedResolution = _resolutionRow?.SelectedId ?? _confirmedResolution;

        if (_displayConfirmBusy)
        {
            // 已有确认框：复用同一个确认框，只更新试应用值，避免关闭/重开异步确认框的竞态。
            _trialWindowMode = intendedMode;
            _trialResolution = intendedResolution;
            _windowModeRow?.SetSelectedId(_trialWindowMode, notify: false);
            _resolutionRow?.SetSelectedId(_trialResolution, notify: false);

            var trialWindow = GetWindow();
            DisplaySettingsApplier.ApplyWindowMode(trialWindow, _trialWindowMode);
            DisplaySettingsApplier.ApplyResolution(trialWindow, _trialResolution);
            return;
        }

        BeginDisplayConfirm(intendedMode, intendedResolution);
    }

    private void BeginDisplayConfirm(string trialMode, string trialResolution)
    {
        _revertWindowMode = _confirmedWindowMode;
        _revertResolution = _confirmedResolution;
        _trialWindowMode = trialMode;
        _trialResolution = trialResolution;

        _windowModeRow?.SetSelectedId(trialMode, notify: false);
        _resolutionRow?.SetSelectedId(trialResolution, notify: false);

        var window = GetWindow();
        DisplaySettingsApplier.ApplyWindowMode(window, _trialWindowMode);
        DisplaySettingsApplier.ApplyResolution(window, _trialResolution);

        _displayConfirmBusy = true;
        var epoch = _displayConfirmEpoch;
        var task = GlobalModController.OpenAlertAsync(new AlertDlgPayload
        {
            TitleKey = "UI_ALERT_DISPLAY_TITLE",
            DescKey = "UI_ALERT_DISPLAY_DESC",
            Time = DisplaySettingKeys.ConfirmTimeoutSeconds,
            CallbackWhenClose = AlertClosePolicy.Cancel,
            OkCallback = () => OnDisplayConfirmOk(epoch),
            CancelCallback = () => OnDisplayConfirmCancel(epoch),
        });
        _displayAlertTask = task;
        _ = ObserveDisplayAlertAsync(task, epoch);
    }

    private async Task ObserveDisplayAlertAsync(Task<UIVo?> task, int epoch)
    {
        UIVo? opened = null;
        try
        {
            opened = await task;
        }
        catch (Exception ex)
        {
            AppLog.Warning($"SettingDlg: 打开显示确认框失败: {ex.Message}", nameof(SettingDlg));
        }

        if (opened is null)
        {
            // OpenAsync 失败路径以 Result=null 完成任务（不抛异常），必须同样清理 busy 并还原试应用状态。
            if (ReferenceEquals(_displayAlertTask, task))
                _displayAlertTask = null;
            if (epoch == _displayConfirmEpoch && _displayConfirmBusy)
            {
                _displayConfirmBusy = false;
                RevertDisplayTrial(restoreDropdowns: true);
            }

            return;
        }

        if (epoch == _displayConfirmEpoch && _displayConfirmBusy)
            return;

        // 确认框晚于关闭/取消才完成打开：补关一次；若已被新确认框取代则不动新框。
        if (ReferenceEquals(_displayAlertTask, task))
        {
            _displayAlertTask = null;
            UIManager.Instance?.Close(GlobalUiIds.Alert);
        }
    }

    private void OnDisplayConfirmOk(int epoch)
    {
        if (epoch != _displayConfirmEpoch || !_displayConfirmBusy)
            return;

        _displayAlertTask = null;
        _displayConfirmBusy = false;
        _confirmedWindowMode = _trialWindowMode;
        _confirmedResolution = _trialResolution;

        var gc = Facade<GlobalModController>();
        var changes = new List<string>();
        SetSettingLogged(gc, DisplaySettingKeys.WindowMode, _confirmedWindowMode, changes);
        SetSettingLogged(gc, DisplaySettingKeys.Resolution, _confirmedResolution, changes);
        SaveSettingsLogged(gc, changes);
    }

    private void OnDisplayConfirmCancel(int epoch)
    {
        if (epoch != _displayConfirmEpoch || !_displayConfirmBusy)
            return;

        _displayAlertTask = null;
        _displayConfirmBusy = false;
        RevertDisplayTrial(restoreDropdowns: true);
    }

    private void CancelDisplayConfirmIfNeeded() => AbortDisplayConfirm(restoreDropdowns: true);

    private void AbortDisplayConfirm(bool restoreDropdowns)
    {
        if (!_displayConfirmBusy)
            return;

        _displayConfirmBusy = false;
        _displayConfirmEpoch++;
        RevertDisplayTrial(restoreDropdowns);

        if (_displayAlertTask is not { IsCompleted: false })
        {
            _displayAlertTask = null;
            UIManager.Instance?.Close(GlobalUiIds.Alert);
        }
    }

    private void RevertDisplayTrial(bool restoreDropdowns)
    {
        var window = GetWindow();
        DisplaySettingsApplier.ApplyWindowMode(window, _revertWindowMode);
        DisplaySettingsApplier.ApplyResolution(window, _revertResolution);

        if (!restoreDropdowns)
            return;

        _windowModeRow?.SetSelectedId(_revertWindowMode, notify: false);
        _resolutionRow?.SetSelectedId(_revertResolution, notify: false);
    }

    #endregion

    #region 关窗持久化

    private void PersistNonConfirmSettings()
    {
        var gc = Facade<GlobalModController>();
        var changes = new List<string>();
        SetSettingLogged(gc, DisplaySettingKeys.VSync, _pendingVSync ? "1" : "0", changes);
        SetSettingLogged(gc, DisplaySettingKeys.MaxFps, _pendingMaxFps.ToString(), changes);
        SetSettingLogged(
            gc,
            GameSettingKeys.SuppressMarbleEndPrompt,
            _pendingSuppressMarbleEndPrompt ? "1" : "0",
            changes);
        SetSettingLogged(gc, GameSettingKeys.CombatSpeed, _pendingCombatSpeed, changes);
        SetSettingLogged(gc, GameSettingKeys.ScreenShake, _pendingScreenShake ? "1" : "0", changes);
        SetSettingLogged(gc, GameSettingKeys.HighVisualEffects, _pendingHighVisualEffects ? "1" : "0", changes);
        foreach (var bus in GamePresentationDefaults.Audio.All)
        {
            var volume = _pendingBusVolumes.GetValueOrDefault(bus.BusIndex, AudioSettingKeys.DefaultVolumePercent);
            SetSettingLogged(gc, bus.SettingKey, volume.ToString(), changes);
        }
        SetSettingLogged(gc, AudioSettingKeys.MuteFlag, _pendingMuteFlag.ToString(), changes);
        SetSettingLogged(gc, LocaleSettingKeys.Language, _pendingLanguage, changes);
        SaveSettingsLogged(gc, changes);
    }

    private static void SetSettingLogged(
        GlobalModController gc,
        string key,
        string value,
        List<string> changes)
    {
        gc.Snapshot.Settings.TryGetValue(key, out var previous);
        previous ??= string.Empty;
        if (string.Equals(previous, value, StringComparison.Ordinal))
            return;

        changes.Add($"{key}: '{previous}' -> '{value}'");
        gc.SetSetting(key, value);
    }

    private static void SaveSettingsLogged(GlobalModController gc, List<string> changes)
    {
        if (changes.Count == 0)
            return;

        AppLog.Info($"设置写盘变更 ({changes.Count}): {string.Join("; ", changes)}", nameof(SettingDlg));
        gc.SaveToDisk();
    }

    #endregion
}