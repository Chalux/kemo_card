using KemoCard.Frame.StateMachine;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Def;
using KemoCard.Frame.Util;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Ui;

[TestFixture]
[NonParallelizable]
public sealed class FrameworkHardeningTests
{
    private enum TestState
    {
        A,
        B,
    }

    [Test]
    public void SyncContext_IsInstalled_is_false_before_install_and_reinstall_does_not_cancel_new_cts()
    {
        var previous = SynchronizationContext.Current;
        try
        {
            using var ctx = new GodotMainThreadSyncContext();
            Assert.That(ctx.IsInstalled, Is.False);
            Assert.Throws<InvalidOperationException>(() => ctx.Send(_ => { }, null));

            ctx.Install();
            Assert.That(ctx.IsInstalled, Is.True);
            var ran = false;
            ctx.Send(_ => ran = true, null);
            Assert.That(ran, Is.True);

            ctx.Uninstall();
            Assert.That(ctx.IsInstalled, Is.False);

            ctx.Install();
            Assert.That(ctx.IsInstalled, Is.True);
            var backgroundDone = new ManualResetEventSlim(false);
            var worker = new Thread(() =>
            {
                ctx.Send(_ => backgroundDone.Set(), null);
            });
            worker.Start();
            var deadline = Environment.TickCount64 + 2000;
            while (!backgroundDone.IsSet && Environment.TickCount64 < deadline)
            {
                ctx.Pump();
                Thread.Sleep(5);
            }
            Assert.That(backgroundDone.IsSet, Is.True);
            worker.Join(TimeSpan.FromSeconds(2));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Test]
    public void SyncContext_background_uninstall_forwards_queued_callback_and_avoids_self_loop()
    {
        var previous = SynchronizationContext.Current;
        try
        {
            var fallbackThreadIds = new List<int>();
            using var ctx = new GodotMainThreadSyncContext((cb, state) =>
            {
                lock (fallbackThreadIds)
                {
                    fallbackThreadIds.Add(Environment.CurrentManagedThreadId);
                }
                cb(state);
            });
            ctx.Install();
            // 模拟异常状态下 Current 仍残留为自身后重装，卸载不得陷入自环死循环。
            SynchronizationContext.SetSynchronizationContext(ctx);
            ctx.Uninstall();
            ctx.Install();

            var callbackThreadId = -1;
            ctx.Post(_ => callbackThreadId = Environment.CurrentManagedThreadId, null);

            var workerId = -1;
            var worker = new Thread(() =>
            {
                workerId = Environment.CurrentManagedThreadId;
                ctx.Uninstall();
            });
            worker.Start();
            Assert.That(worker.Join(TimeSpan.FromSeconds(2)), Is.True);

            lock (fallbackThreadIds)
            {
                Assert.That(fallbackThreadIds, Contains.Item(workerId), "非主线程卸载应把队列回调转交给 fallback");
            }
            Assert.That(callbackThreadId, Is.EqualTo(workerId));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Test]
    public void SyncContext_concurrent_Send_and_Uninstall_never_throws_ObjectDisposedException()
    {
        var previous = SynchronizationContext.Current;
        try
        {
            for (var iter = 0; iter < 50; iter++)
            {
                using var ctx = new GodotMainThreadSyncContext();
                ctx.Install();
                Exception? unexpected = null;
                var start = new ManualResetEventSlim(false);
                var senders = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
                {
                    start.Wait();
                    try
                    {
                        ctx.Send(_ => { }, null);
                    }
                    catch (InvalidOperationException)
                    {
                        // 卸载取消属于预期语义。
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref unexpected, ex, null);
                    }
                })).ToArray();

                foreach (var t in senders) t.Start();
                start.Set();
                ctx.Uninstall();
                foreach (var t in senders) Assert.That(t.Join(TimeSpan.FromSeconds(2)), Is.True);
                Assert.That(unexpected, Is.Null);
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Test]
    public void UIOpenCoordinator_ResetCurrentOpening_respects_request_flag_and_nested_dispatch()
    {
        var coordinator = new UIOpenCoordinator(null!);
        var winA = new UIVo("WinA", EUIType.Win, "mod.a", null, null!, []);
        var winB = new UIVo("WinB", EUIType.Win, "mod.b", null, null!, []);
        winA.StateMachine.Configure(EUIState.Load, (_, context, _) => winA.StateMachine.TransitionTo(EUIState.PreLoad, context));
        winB.StateMachine.Configure(EUIState.Load, (_, context, _) => winB.StateMachine.TransitionTo(EUIState.PreLoad, context));

        // 模拟 WinA 进入 Open 分发（flag=1），回调内重入 OpenAsync(WinA) 将 flag 推进到 2。
        winA.Load.PreLoadFlag = 1;
        coordinator.EnqueueOpen(winA);
        coordinator.MarkDispatchingOpen(winA);
        winA.Load.PreLoadFlag = 2;
        coordinator.EnqueueOpen(winA);

        // 外层 Open 结束时传入旧 flag=1，不得清掉嵌套请求（flag=2）的 CurrentOpening。
        coordinator.ClearDispatchingOpen(winA);
        coordinator.ResetCurrentOpening(winA, expectedPreLoadFlag: 1);
        Assert.That(coordinator.CurrentOpening, Is.SameAs(winA));

        // 匹配最新 flag=2 时才允许清除。
        coordinator.ResetCurrentOpening(winA, expectedPreLoadFlag: 2);
        Assert.That(coordinator.CurrentOpening, Is.Null);

        // 嵌套分发 winB（如 Pge/Pop）不得清掉外层 winA 的分发标记。
        winA.Load.PreLoadFlag = 3;
        coordinator.EnqueueOpen(winA);
        coordinator.MarkDispatchingOpen(winA);
        coordinator.MarkDispatchingOpen(winB);
        coordinator.ClearDispatchingOpen(winB);
        winA.StateMachine.SetInitialState(EUIState.Open);
        coordinator.EnqueueOpen(winB);
        // winA 仍在 dispatchingOpen 集合中，OpenNext 不得提前启动 winB。
        Assert.That(coordinator.CurrentOpening, Is.SameAs(winA));
        coordinator.ClearDispatchingOpen(winA);
        coordinator.OpenNext();
        Assert.That(coordinator.CurrentOpening, Is.SameAs(winB));
    }

    [Test]
    public void BindingScope_Bind_rollback_preserves_existing_duplicate_delegate_and_order()
    {
        var scope = new BindingScope();
        var log = new List<string>();
        Action dup = () => log.Add("dup");

        scope.Bind(() => { }, dup);
        scope.Bind(() => { }, () => log.Add("mid"));
        Assert.Throws<InvalidOperationException>(() =>
            scope.Bind(() => throw new InvalidOperationException("boom"), dup));

        Assert.That(scope.Count, Is.EqualTo(2));
        scope.UnbindAll();
        Assert.That(log, Is.EqualTo(new[] { "mid", "dup" }));
    }

    [Test]
    public void StateMachine_ClearState_resets_before_OnExit_and_Enter_bumps_version()
    {
        var sm = new StateMachine<TestState, object>();
        var exitCount = 0;
        var bEnterCount = 0;

        sm.Configure(TestState.A,
            onEnter: (_, _, _) => { },
            onExit: (_, _) =>
            {
                exitCount++;
                throw new InvalidOperationException("exit-fail");
            });
        sm.SetInitialState(TestState.A);

        Assert.Throws<InvalidOperationException>(() => sm.ClearState());
        Assert.That(exitCount, Is.EqualTo(1));
        Assert.DoesNotThrow(() => sm.ClearState());
        Assert.That(exitCount, Is.EqualTo(1), "ClearState 必须先清状态再触发 OnExit，重试不得重复执行 OnExit");

        sm.Configure(TestState.A,
            onEnter: (_, _, _) => { },
            onExit: (_, _) => sm.Enter(TestState.A));
        sm.Configure(TestState.B,
            onEnter: (_, _, _) => bEnterCount++);
        sm.SetInitialState(TestState.A);
        sm.TransitionTo(TestState.B);
        // OnExit 内重入 Enter 已进入 B 并推进 _version，外层 TransitionTo 不得再补调一次 OnEnter。
        Assert.That(bEnterCount, Is.EqualTo(1));
    }

    [Test]
    public void UIRuntimeRegistry_UnregisterOwner_clears_conflict_when_original_owner_removed()
    {
        var registry = new UIRuntimeRegistry();
        registry.Register(new UIRuntimeEntry
        {
            OwnerModId = "mod.a",
            Id = "SharedWin",
            Dir = "DirA",
            Type = EUIType.Win,
        });
        registry.Register(new UIRuntimeEntry
        {
            OwnerModId = "mod.b",
            Id = "SharedWin",
            Dir = "DirB",
            Type = EUIType.Win,
        });
        Assert.That(registry.HasErrors, Is.True);

        registry.UnregisterOwner("mod.a");
        Assert.That(registry.HasErrors, Is.False);
    }
}