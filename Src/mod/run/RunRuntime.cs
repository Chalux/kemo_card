using Godot;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Logging;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using KemoCard.Frame.UI;
using KemoCard.Mod.Global.Condition;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Run.Debug;
using KemoCard.Mod.Run.Save;
using KemoCard.Mod.Run.Ui;

namespace KemoCard.Mod.Run;

/// <summary>
/// Run 会话门面：持有当前 RunController，供选故事 / Run 主界面读取与操作。
/// seed &lt; 0 视为随机；&gt;= 0 视为手写 seed（精确成为 RunSeed）。
/// 存档为单槽：user://saves/run/，覆盖式写入。
/// </summary>
public static class RunRuntime
{
    private static RunController? _current;
    private static RunSaveService? _saveService;

    public static RunController? Current => _current;

    /// <summary>全局设置是否关闭了“弹珠提前结束提示”（默认 false = 仍弹出）。</summary>
    public static bool SuppressMarbleEndPromptBySetting =>
        AppRoot.IsInitialized &&
        AppRoot.Services.GlobalController.TryGetSetting(
            GameSettingKeys.SuppressMarbleEndPrompt, out var raw) &&
        string.Equals(raw, "1", StringComparison.Ordinal);

    /// <summary>记录本局不再提醒弹珠提前结束。</summary>
    public static void SuppressMarbleEndPrompt()
    {
        if (_current is not null)
            _current.MarbleEndPromptSuppressed = true;
    }
    public static Adventure.RunAdventureService? CreateAdventureService() => _current is null ? null
        : new(_current, AppRoot.Services.ContentModPipeline.Registry);

    /// <summary>
    /// 单槽存档门面（懒加载；目录 user://saves/run）。
    /// </summary>
    public static RunSaveService SaveService
    {
        get
        {
            if (_saveService != null)
            {
                return _saveService;
            }

            var dir = ProjectSettings.GlobalizePath("user://saves/run");
            // 必须接日志：损坏存档归档、写盘失败、删档失败都只走 logWarning，
            // 不接就等于整条异常路径静默无输出。
            _saveService = new RunSaveService(dir, message => AppLog.Warning(message, "RunSave"));
            return _saveService;
        }
    }

    /// <summary>
    /// 是否存在可继续的存档。
    /// </summary>
    public static bool HasSave => SaveService.Exists;

    /// <summary>轻量读取存档摘要（不创建会话），供主菜单「继续游戏」按钮下方展示。</summary>
    public static bool TryPeekSaveSummary(out string storyId, out int currentRing, out int maxRing)
    {
        storyId = string.Empty;
        currentRing = 0;
        maxRing = 0;

        // 直接读一次存档即可；此前先 HasSave 再 LoadOrDefault 会把坏档/备份扫描与 JSON 反序列化做两遍。
        var dto = SaveService.LoadOrDefault();
        if (string.IsNullOrEmpty(dto.RunId))
            return false;

        storyId = dto.StoryId;
        currentRing = dto.CurrentRing;
        maxRing = dto.MaxRing;
        return true;
    }

    public static RunController CreateNew(string storyId, int seed, IReadOnlyList<CharacterDto> candidates)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storyId);
        ArgumentNullException.ThrowIfNull(candidates);

        SaveService.Delete();
        CloseRunUi();
        _current?.Dispose();
        var controller = CreateController();
        controller.EnableAutoSave(SaveService);
        var hostRng = seed >= 0
            ? new HostRng(seed, "story_select")
            : new HostRng(Random.Shared.Next(1, int.MaxValue), "story_select");
        // 环数以故事实际配置的最高环为界：单环教程故事完成后不应再提供「下一环」。
        var registry = AppRoot.Services.ContentModPipeline.Registry;
        int? maxRing = registry.Store.TryGetStory(storyId, out var story) && story.RingBattlePools.Count > 0
            ? story.RingBattlePools.Max(pool => pool.Ring)
            : null;
        controller.CreateRun(storyId, hostRng, candidates, maxRing);
        _current = controller;
        return controller;
    }

    /// <summary>
    /// 关闭并销毁本功能的全部界面（决策 1：<c>RunMain</c> 生命周期与 Run 会话一致，不留缓存）。
    /// </summary>
    /// <remarks>
    /// 解绑订阅由各节点离场时的 <c>BindingScope</c> 负责；这里只负责"界面随会话一起消失"。
    /// </remarks>
    private static void CloseRunUi() =>
        UIManager.Instance?.CloseByOwner(RunMod.FeatureId, destroy: true);

    private static readonly string[] SecondaryRunUiIds =
    [
        RunUiIds.StorySelect,
        RunUiIds.Consumable,
        RunUiIds.NodeDialog,
        RunUiIds.RunDebug,
        RunUiIds.TeamEdit,
        RunUiIds.DeckOverview,
        RunUiIds.CharacterDeck,
        RunUiIds.PauseMenu,
        RunUiIds.Combat,
        RunUiIds.CombatLog,
    ];

    /// <summary>只关闭 Run 的次级弹窗，保留 <c>RunMain</c>（用于换档后重绑而非整窗销毁）。</summary>
    private static void CloseSecondaryRunUi()
    {
        var manager = UIManager.Instance;
        if (manager is null)
            return;
        foreach (var id in SecondaryRunUiIds)
        {
            if (manager.GetUIVo(id) is { IsOpen: true })
                manager.Close(id);
        }
    }

    /// <summary>
    /// 组合根装配：Run 只从菜单进入，此时 <c>MainRoot</c> 已执行 <c>ModFactory.Bootstrap</c>，
    /// 因此可安全取到真实的脚本宿主（缺省会退化为 Null 实现，导致内容脚本效果静默失效）。
    /// </summary>
    private static RunController CreateController() =>
        new(new RunMod(), AppRoot.Services.ContentEffectScriptHost,
            characterDefinitionResolver: ResolveCharacterDefinition);

    /// <summary>
    /// 读档时按 <c>definitionId</c> 取回角色完整定义（显示名/元素/能量/被动）。
    /// 存档只记 id 与卡表，缺了这一步读档后的角色会退化成"无名无元素"的空壳。
    /// </summary>
    private static CharacterDto? ResolveCharacterDefinition(string definitionId) =>
        AppRoot.Services.ContentModPipeline.Registry.Store.TryGetCharacter(definitionId, out var dto)
            ? dto
            : null;

    /// <summary>
    /// 教程战败后回滚并立即重开教学战斗。
    /// </summary>
    public static bool RetryTutorialBattle()
    {
        if (_current is null)
            return false;

        if (_current.State.Phase.IsCombatPhase())
            _current.EndBattle(false);

        var definitions = AppRoot.Services.ContentModPipeline.Registry;
        var rng = new HostRng(_current.State.RunSeed, $"battle:{_current.State.CurrentRing}");
        _current.StartBattle(definitions, rng, _current.State.RunSeed, Tutorial.CombatTutorialGuide.TutorialBattleId);
        return true;
    }

    /// <summary>
    /// 手动 / 退出前保存当前会话。
    /// </summary>
    public static void SaveCurrent() => _current?.Save(SaveService);

    /// <summary>
    /// 构造调试面板的操作服务；没有进行中的 Run 时返回 <c>null</c>。
    /// </summary>
    /// <remarks>
    /// 脚本宿主与内容注册表都取自组合根，因此这一步仍留在功能侧（<c>RunRuntime</c>），
    /// 界面只拿一个已经装配好的服务，不直接访问 <c>AppRoot.Services</c>。
    /// </remarks>
    public static RunDebugService? CreateDebugService()
    {
        if (_current is null)
        {
            return null;
        }

        return new RunDebugService(
            _current,
            AppRoot.Services.ContentModPipeline.Registry,
            AppRoot.Services.ContentEffectScriptHost);
    }

    /// <summary>
    /// 构造队伍编辑的操作服务；没有进行中的 Run 时返回 <c>null</c>。
    /// </summary>
    /// <remarks>与 <see cref="CreateDebugService"/> 同思路：装配留在功能侧，界面只拿现成服务。</remarks>
    public static Team.RunTeamEditService? CreateTeamEditService()
    {
        if (_current is null)
        {
            return null;
        }

        return new Team.RunTeamEditService(_current, AppRoot.Services.ContentModPipeline.Registry);
    }

    /// <summary>
    /// 构造故事选择界面的数据服务；组合根未就绪时返回 <c>null</c>。
    /// </summary>
    /// <remarks>把跨功能读取（故事表 + 全局解锁条件上下文）收口在功能侧，界面不再直接触碰 <c>AppRoot.Services</c>。</remarks>
    public static Adventure.RunStorySelectService? CreateStorySelectService()
    {
        if (!AppRoot.IsInitialized)
            return null;

        return new Adventure.RunStorySelectService(
            AppRoot.Services.ContentModPipeline.Registry,
            new GlobalPersistentCondContext(AppRoot.Services.GlobalController));
    }

    /// <summary>
    /// 从最近存档恢复会话；失败（无档）返回 false。
    /// </summary>
    public static bool TryLoadLatest()
    {
        var loaded = SaveService.LoadOrDefault();
        if (string.IsNullOrEmpty(loaded.RunId))
        {
            return false;
        }

        _current?.Dispose();
        var controller = CreateController();
        controller.EnableAutoSave(SaveService);
        controller.LoadRun(loaded);
        _current = controller;
        // 次级弹窗仍订阅旧 RunMod；换档后必须关闭并销毁，否则会向已废弃的会话写状态/回放。
        CloseSecondaryRunUi();
        return true;
    }

    /// <summary>
    /// 放弃当前 Run：销毁会话并删除存档（「继续游戏」不再指向已放弃的档）。
    /// </summary>
    public static void Abandon()
    {
        CloseRunUi();
        _current?.Dispose();
        _current = null;
        SaveService.Delete();
    }

    /// <summary>退出或场景卸载时清理当前内存会话（不删除磁盘存档）。</summary>
    public static void ClearCurrent()
    {
        _current?.Dispose();
        _current = null;
    }
}