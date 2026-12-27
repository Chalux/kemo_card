using KemoCard.Domain.Presentation;
using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Domain.Audio;
using KemoCard.Frame.Audio;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Display;
using KemoCard.Frame.Locale;
using KemoCard.Frame.Logging;
using KemoCard.Frame.Mvc;
using KemoCard.Frame.Notification;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;
using KemoCard.Mod;
using KemoCard.Mod.Global;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Toast;
using KemoCard.Mod.Run;

namespace MainRoot;

public partial class MainRoot : Control
{
    private const double ScriptTickIntervalSeconds = 0.5;

    [Export] private PackedScene? _keywordTipLayerScene;
    [Export] private PackedScene? _toastLayerScene;
    [Export] private PackedScene? _transitionLayerScene;

    private CancellationTokenSource? _startupCts;
    private SoundManager? _soundManager;
    private double _scriptTickAccum;

    public override void _Ready()
    {
        GamePresentationDefaults.ConfigureLocales();
        GamePresentationDefaults.ConfigureDisplay();
        var appLog = new GodotAppLog();
        AppLog.Configure(appLog);
        // 必须在启动装配之前配置，否则 Bootstrap / 显隐层 / 条件注册期间产生的事件错误日志会丢失。
        EventDispatcher.Configure(new GodotEventDispatcherLogger(appLog));

        _startupCts = new CancellationTokenSource();
        try
        {
            BootstrapServices();
            InitAudio();
            ApplyUserSettings();
            var uiOk = InitUIManager();
            RedDotService.Configure();
            RedDotUpdateNode.Attach(GetTree());
            EnsureKeywordTipLayer();
            if (uiOk)
            {
                _ = OpenMenuObservedAsync(_startupCts.Token);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"MainRoot: 启动装配失败，已回滚全局服务: {ex}", "MainRoot");
            AppRoot.Shutdown();
        }
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (!AppRoot.IsInitialized)
        {
            return;
        }

        _scriptTickAccum += delta;
        if (_scriptTickAccum >= ScriptTickIntervalSeconds)
        {
            _scriptTickAccum = 0;
            AppRoot.Services.ScriptRuntime.Tick();
        }
    }

    private async Task OpenMenuObservedAsync(CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || !IsInsideTree())
            {
                return;
            }
            await GlobalModController.OpenMenuAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && IsInsideTree())
            {
                AppLog.Error($"MainRoot: 打开主菜单失败: {ex}", "MainRoot");
            }
        }
    }

    private void InitAudio()
    {
        var manager = new SoundManager(new UiCombatAudioSynth(), GamePresentationDefaults.Audio);
        _soundManager = manager;
        AddChild(manager);
        Sound.Configure(manager);
    }

    private void ApplyUserSettings()
    {
        var settings = AppRoot.Services.GlobalController.Snapshot.Settings;
        if (_soundManager is not null && GodotObject.IsInstanceValid(_soundManager))
        {
            AudioSettingsLoader.Apply(_soundManager, settings);
        }
        var displayState = DisplaySettingsParser.Parse(settings);
        DisplaySettingsApplier.Apply(GetWindow(), displayState);
        LocaleSettingsApplier.Apply(displayState.LanguageCode);
        KemoCard.Mod.Global.Def.GameSettingsApplier.Apply(settings);
    }

    private static void BootstrapServices()
    {
        var context = new ModStartupContext
        {
            SaveDirectory = ProjectSettings.GlobalizePath("user://saves"),
            ContentModRootDirectory = ProjectSettings.GlobalizePath("user://content_mods"),
            BundledContentModsDirectory = BundledContentModStager.Resolve(),
            // 调试构建：忽略 mod.json 版本号，每次启动都把随包内容重新暂存到用户目录。
            // 否则开发期新增的角色/卡牌/翻译会因为版本号没变而永远不出现在游戏里。
            ForceContentModRefresh = OS.IsDebugBuild(),
            // 开发构建用 JSON 表方便调试；导出/打包版本（Release）读二进制表。
            ContentDataFormat = OS.IsDebugBuild() ? ContentDataFormat.Json : ContentDataFormat.Binary,
        };

        ModFactory.Bootstrap(context);
    }

    private bool InitUIManager()
    {
        // 功能 Mod 的界面由各自声明、在 FeatureModCatalog 统一登记；此处只负责迭代装配，
        // 不再点名具体 Mod（新增功能 Mod 只需改 FeatureModCatalog 一处）。
        var services = AppRoot.Services;
        var features = services.Features;

        var registry = new UIRuntimeRegistry();
        foreach (var feature in features)
        {
            foreach (var registration in feature.Declare())
            {
                registry.Register(registration.ToRuntimeEntry());
            }
        }

        var uiManager = new UIManager();
        AddChild(uiManager);

        uiManager.Init(new UIManagerInitOpt
        {
            Registry = registry,
            StageRoot = this,
            FacadeProvider = services,
            DialogPresentationFactory = static view => new DialogPresentation(view),
            KnownOwnerModIds = [.. features.Select(feature => feature.ModId)],
            Layers =
            [
                EUILayer.Win,
                EUILayer.Dlg,
                EUILayer.Loading,
                EUILayer.Pop,
            ],
            TopLayers =
            [
                // 调试面板永远压在 Toast / Guide 等顶层之上，避免被战斗提示或关键词提示遮挡。
                EUILayer.Notice,
                EUILayer.Guide,
                EUILayer.Debug,
            ],
        });

        ToastService.Configure(UIManager.Instance?.GetLayer(EUILayer.Notice), _toastLayerScene);
        ScreenTransitionService.Configure(UIManager.Instance?.GetLayer(EUILayer.Notice), _transitionLayerScene);

        if (registry.HasErrors)
        {
            AppLog.Error("MainRoot: UI 路由/归属校验发现致命错误，已中止主菜单打开，详见上方 UI 日志。", "MainRoot");
            return false;
        }

        return true;
    }

    private void EnsureKeywordTipLayer()
    {
        if (_keywordTipLayerScene == null)
        {
            AppLog.Warning("MainRoot: 未绑定词条提示层预制体 _keywordTipLayerScene。", "MainRoot");
            return;
        }

        // 注意：KeywordTipLayer 为独立 CanvasLayer（layer = 100），渲染在 CanvasLayer 0 的 UIManager 各层之上。
        var layer = _keywordTipLayerScene.Instantiate();
        AddChild(layer);
    }

    public override void _ExitTree()
    {
        if (_startupCts is not null)
        {
            _startupCts.Cancel();
            _startupCts.Dispose();
            _startupCts = null;
        }

        _soundManager = null;
        Sound.ClearCache();
        Sound.Configure(NullSoundService.Instance);
        CharacterArtLoader.ClearCache();
        CardArtLoader.ClearCache();
        RedDotService.Configure();
        RedDotUpdateNode.Detach();
        RedDotService.Events.OffAll();
        GlobalEvents.Bus.OffAll();
        AppRoot.Shutdown();
        base._ExitTree();
    }
}
