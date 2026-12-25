using System;
using System.Threading.Tasks;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Audio;
using KemoCard.Frame.Content;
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
    [Export] private PackedScene? _keywordTipLayerScene;
    [Export] private PackedScene? _toastLayerScene;
    [Export] private PackedScene? _transitionLayerScene;

    public override void _Ready()
    {
        var appLog = new GodotAppLog();
        AppLog.Configure(appLog);
        // 必须在启动装配之前配置，否则 Bootstrap / 显隐层 / 条件注册期间产生的事件错误日志会丢失。
        EventDispatcher.Configure(new GodotEventDispatcherLogger(appLog));

        BootstrapServices();
        InitSoundManager();
        InitUIManager();
        RedDotService.Configure();
        RedDotService.SetupUpdateNode(GetTree());
        EnsureKeywordTipLayer();
        _ = OpenMenuObservedAsync();
    }

    private static async Task OpenMenuObservedAsync()
    {
        try
        {
            await GlobalModController.OpenMenuAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error($"MainRoot: 打开主菜单失败: {ex}", "MainRoot");
        }
    }

    private void InitSoundManager()
    {
        var manager = new SoundManager();
        AddChild(manager);
        Sound.Configure(manager);

        var settings = AppRoot.Services.GlobalController.Snapshot.Settings;
        AudioSettingsLoader.Apply(manager, settings);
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

    private void InitUIManager()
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
            AppLog.Error("MainRoot: UI 路由/归属校验发现致命错误，详见上方 UI 日志。", "MainRoot");
        }
    }

    private void EnsureKeywordTipLayer()
    {
        if (_keywordTipLayerScene == null)
        {
            AppLog.Warning("MainRoot: 未绑定词条提示层预制体 _keywordTipLayerScene。", "MainRoot");
            return;
        }

        var layer = _keywordTipLayerScene.Instantiate();
        AddChild(layer);
    }

    public override void _ExitTree()
    {
        Sound.ClearCache();
        Sound.Configure(NullSoundService.Instance);
        CharacterArtLoader.ClearCache();
        CardArtLoader.ClearCache();
        RedDotService.Configure();
        RedDotService.Events.OffAll();
        GlobalEvents.Bus.OffAll();
        AppRoot.Shutdown();
        base._ExitTree();
    }

    private void QuitGame()
    {
        GetTree().Quit();
    }
}