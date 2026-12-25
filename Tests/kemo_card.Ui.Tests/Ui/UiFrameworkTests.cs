using KemoCard.Frame.Logging;
using KemoCard.Frame.StateMachine;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.UI.States;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class UiFrameworkTests
{
    #region 状态机流转

    [Test]
    public void StateMachine_full_lifecycle_load_to_cache()
    {
        var sm = new StateMachine<EUIState, IUIStateContext>();
        var visited = new List<EUIState>();

        sm.Configure(EUIState.Wait, null, onExit: (_, _) => visited.Add(EUIState.Wait));
        sm.Configure(EUIState.Load, onEnter: (_, _, _) => visited.Add(EUIState.Load));
        sm.Configure(EUIState.PreLoad, onEnter: (_, _, _) => visited.Add(EUIState.PreLoad));
        sm.Configure(EUIState.Create, onEnter: (_, _, _) => visited.Add(EUIState.Create));
        sm.Configure(EUIState.Open, onEnter: (_, _, _) => visited.Add(EUIState.Open));
        sm.Configure(EUIState.Close, onEnter: (_, _, _) => visited.Add(EUIState.Close));
        sm.Configure(EUIState.CloseDone, onEnter: (_, _, _) => visited.Add(EUIState.CloseDone));
        sm.Configure(EUIState.Cache, onEnter: (_, _, _) => visited.Add(EUIState.Cache));
        sm.Configure(EUIState.Destroy, onEnter: (_, _, _) => visited.Add(EUIState.Destroy));

        sm.SetInitialState(EUIState.Wait);
        sm.TransitionTo(EUIState.Load);
        sm.TransitionTo(EUIState.PreLoad);
        sm.TransitionTo(EUIState.Create);
        sm.TransitionTo(EUIState.Open);
        sm.TransitionTo(EUIState.Close);
        sm.TransitionTo(EUIState.CloseDone);
        sm.TransitionTo(EUIState.Cache);

        Assert.That(visited, Is.EqualTo(new[]
        {
            EUIState.Wait,
            EUIState.Load,
            EUIState.PreLoad,
            EUIState.Create,
            EUIState.Open,
            EUIState.Close,
            EUIState.CloseDone,
            EUIState.Cache,
        }));
    }

    #endregion

    #region 强类型 OpenTransitionData

    [Test]
    public void Open_transition_presets_carry_expected_flags()
    {
        Assert.That(OpenTransitionData.FirstOpen, Is.EqualTo(default(OpenTransitionData)));
        Assert.That(OpenTransitionData.Reopen, Is.EqualTo(new OpenTransitionData { IsReopen = true }));
        Assert.That(OpenTransitionData.CloseOpen,
            Is.EqualTo(new OpenTransitionData { IsReopen = true }));
        Assert.That(OpenTransitionData.AlreadyOpen,
            Is.EqualTo(new OpenTransitionData { IsReopen = true, IsAlreadyOpen = true }));
    }

    #endregion

    #region 注册与路由

    [Test]
    public void Route_parent_child_resolution()
    {
        var reg = new UIRuntimeRegistry();
        reg.Register(new UIRuntimeEntry
        {
            OwnerModId = "test.mod",
            Id = "page",
            Dir = "ui",
            Type = EUIType.Pge,
        });
        reg.Register(new UIRuntimeEntry
        {
            OwnerModId = "test.mod",
            Id = "page.child",
            Dir = "ui",
            Type = EUIType.Pge,
            RouteMeta = new UIRouteMeta { ParentId = "page" },
        });

        Assert.That(reg.GetParentId("page.child"), Is.EqualTo("page"));
        Assert.That(reg.GetParentId("page"), Is.Null);
        Assert.That(reg.GetChildren("page"), Is.EqualTo(new[] { "page.child" }));
    }

    /// <summary>父路由未注册属于路由一致性问题：<c>Validate</c> 必须留下可诊断的错误日志（不阻断装配）。</summary>
    [Test]
    public void Route_validate_reports_missing_parent()
    {
        var recording = new RecordingAppLog();
        AppLog.Configure(recording);
        try
        {
            var reg = new UIRuntimeRegistry();
            reg.Register(new UIRuntimeEntry
            {
                OwnerModId = "test.mod",
                Id = "orphan",
                Dir = "ui",
                Type = EUIType.Pge,
                RouteMeta = new UIRouteMeta { ParentId = "missing" },
            });

            Assert.That(reg.Validate(), Is.True, "父路由缺失属于注册表错误，Validate/HasErrors 必须暴露");
            Assert.That(
                recording.Entries.Any(entry => entry.Message.Contains("父路由 missing 未注册")),
                Is.True,
                "父路由未注册必须留下错误日志");
        }
        finally
        {
            AppLog.Configure(NullAppLog.Instance);
        }
    }

    #endregion

    #region 强类型 API

    [Test]
    public void UiId_implicit_conversion_to_string()
    {
        var id = new UiId<EmptyPayload>("test.id");
        string str = id;
        Assert.That(str, Is.EqualTo("test.id"));
        Assert.That(id.Value, Is.EqualTo("test.id"));
        Assert.That(id.ToString(), Is.EqualTo("test.id"));
    }

    #endregion

    #region 声明式注册

    [Test]
    public void UiRegistration_converts_to_runtime_entry()
    {
        var reg = UIRegistration.Dialog("test.mod", "testDlg", "ui/test");
        var entry = reg.ToRuntimeEntry();

        Assert.That(entry.Id, Is.EqualTo("testDlg"));
        Assert.That(entry.Dir, Is.EqualTo("ui/test"));
        Assert.That(entry.Type, Is.EqualTo(EUIType.Dlg));
        Assert.That(entry.ScenePath, Is.EqualTo("res://ui/test/testDlg.tscn"));
    }

    [Test]
    public void UiRegistration_with_parent_sets_route_meta()
    {
        var reg = UIRegistration.Page("test.mod", "child", "ui").WithParent("parent");

        Assert.That(reg.Parent, Is.Not.Null);
        Assert.That(reg.Parent!.ParentId, Is.EqualTo("parent"));

        var entry = reg.ToRuntimeEntry();
        Assert.That(entry.RouteMeta, Is.Not.Null);
        Assert.That(entry.RouteMeta!.ParentId, Is.EqualTo("parent"));
    }

    #endregion

    #region 导航栈与控制器生命周期

    [Test]
    public void Push_and_Back_return_previous_entry_and_drop_top()
    {
        var stack = new UIStack();
        stack.Push("Menu");
        stack.Push("RunMain");

        Assert.That(stack.Count, Is.EqualTo(2));
        Assert.That(stack.Top, Is.EqualTo("RunMain"));
        Assert.That(stack.Back(), Is.EqualTo("Menu"));
        Assert.That(stack.Count, Is.EqualTo(1));
        Assert.That(stack.Back(), Is.Null, "栈内不足两层时不得继续回退");
    }

    [Test]
    public void Remove_is_idempotent_and_does_not_touch_other_entries()
    {
        var stack = new UIStack();
        stack.Push("Menu");
        stack.Push("RunMain");

        Assert.That(stack.Remove("RunMain"), Is.True);
        Assert.That(stack.Remove("RunMain"), Is.False, "重复移除必须是无操作");
        Assert.That(stack.Contains("Menu"), Is.True, "移除不得误删其它界面");
        Assert.That(stack.Count, Is.EqualTo(1));
    }

    private readonly struct SamplePayload(int value)
    {
        public int Value { get; } = value;
    }

    [Test]
    public void Dispose_removes_controller_listeners_from_internal_bus()
    {
        var mod = new KemoCard.Mod.Global.GlobalMod();
        var controller = new TestGlobalController(mod);
        var key = new KemoCard.Frame.Mvc.EventKey<SamplePayload>(901);
        var hits = 0;

        mod.InternalBus.On(key, (_, _) => hits++, controller);
        Assert.That(mod.InternalBus.Has(key, caller: controller), Is.True);

        controller.Dispose();
        Assert.That(mod.InternalBus.Has(key, caller: controller), Is.False);

        mod.InternalBus.Send(key, new SamplePayload(1));
        Assert.That(hits, Is.EqualTo(0));
    }

    private sealed class TestGlobalController(KemoCard.Mod.Global.GlobalMod model)
        : KemoCard.Frame.Mvc.BaseController<KemoCard.Mod.Global.GlobalMod>(model)
    {
    }

    #endregion
}