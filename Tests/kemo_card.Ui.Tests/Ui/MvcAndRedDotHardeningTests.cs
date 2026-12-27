using KemoCard.Frame.Mvc;
using KemoCard.Frame.Notification;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Ui;

public enum KeywordEventEnum
{
    [EventPayload(typeof(int))]
    @event = 1,
}

[EventTable(typeof(KeywordEventEnum), typeof(KeywordEventMod))]
public static partial class KeywordEventTable;

public sealed partial class KeywordEventMod() : BaseMod("kw.test");

[TestFixture]
[NonParallelizable]
public sealed class MvcAndRedDotHardeningTests
{
    private enum DualScopeEvent
    {
        [EventPayload(typeof(int))]
        Ping = 1,
    }

    private sealed class DummyMod() : BaseMod("dummy")
    {
    }

    private sealed class DummyController(DummyMod model) : BaseController<DummyMod>(model)
    {
        public int DisposeCount { get; private set; }

        protected override void OnDispose() => DisposeCount++;
    }

    private sealed class DualScopeTarget
    {
        public int Hits { get; private set; }

        [EventSubscribe(DualScopeEvent.Ping, Bus = EventBusScope.Owner)]
        [EventSubscribe(DualScopeEvent.Ping, Bus = EventBusScope.Global)]
        public void OnPing(int value, IEventListener<int> _) => Hits += value;
    }

    private sealed class PayloadAndListenerTarget
    {
        public int Hits { get; private set; }

        [EventSubscribe(DualScopeEvent.Ping)]
        public void OnPing(int value, IEventListener<int> _) => Hits += value;
    }

    [Test]
    public void EventKey_ToString_includes_numeric_id_and_supports_equality()
    {
        var key = new EventKey<int>(42);
        Assert.That(key.ToString(), Does.Contain("42"));
        Assert.That(key == new EventKey<int>(42), Is.True);
        Assert.That(key != new EventKey<int>(7), Is.True);
    }

    [Test]
    public void Decorated_PayloadAndListener_unbind_does_not_remove_manual_subscription()
    {
        var bus = new EventDispatcher();
        var key = new EventKey<int>((int)DualScopeEvent.Ping);
        var target = new PayloadAndListenerTarget();

        var binding = bus.BindDecorated(target);
        bus.On(key, target.OnPing, target);

        bus.Send(key, 1);
        Assert.That(target.Hits, Is.EqualTo(2));

        binding.Off();
        bus.Send(key, 1);
        Assert.That(target.Hits, Is.EqualTo(3), "解绑装饰器不得误杀手动 On 的监听器");
    }

    [Test]
    public void BindDecorated_without_scopeFilter_deduplicates_dual_scope_attribute_on_same_method()
    {
        var bus = new EventDispatcher();
        var target = new DualScopeTarget();

        var binding = bus.BindDecorated(target, scopeFilter: null);
        Assert.That(binding.Count, Is.EqualTo(1));

        bus.Send(new EventKey<int>((int)DualScopeEvent.Ping), 5);
        Assert.That(target.Hits, Is.EqualTo(5));
    }

    [Test]
    public void BaseController_Dispose_is_idempotent_and_clears_global_bus_caller()
    {
        GlobalEvents.Bus.OffAll();
        var mod = new DummyMod();
        var controller = new DummyController(mod);
        var key = new EventKey<int>(99);
        var hits = 0;
        GlobalEvents.Bus.On(key, (_, _) => hits++, controller);

        controller.Dispose();
        controller.Dispose();

        Assert.That(controller.DisposeCount, Is.EqualTo(1));
        GlobalEvents.Bus.Send(key, 1);
        Assert.That(hits, Is.EqualTo(0));
    }

    [Test]
    public void RedDotService_unregister_mid_broadcast_does_not_double_emit_deleted_node()
    {
        RedDotService.Configure();
        RedDotService.Events.OffAll();
        try
        {
            var activeA = false;
            var activeB = false;
            var received = new List<(string Id, bool Active, RedDotChangeScope Scope)>();
            RedDotService.RegisterNode("a", () => activeA);
            RedDotService.RegisterNode("b", () => activeB);

            var unregistered = false;
            RedDotService.Events.On(RedDotEvents.Changed, (payload, _) =>
            {
                received.Add((payload.Id, payload.Active, payload.Scope));
                if (payload.Id == "a" && payload.Active && !unregistered)
                {
                    unregistered = true;
                    // 节点 b 仍在节点表中且同处本轮变更批次，回调内注销后不得再次发出 active=true 的自身广播。
                    RedDotService.UnregisterNode("b");
                }
            }, this);

            activeA = true;
            activeB = true;
            RedDotService.Refresh("a");
            RedDotService.Refresh("b");
            RedDotService.Flush();

            Assert.That(unregistered, Is.True);
            Assert.That(received.Count(e => e.Id == "b" && e.Scope == RedDotChangeScope.Self && e.Active), Is.EqualTo(0));
            Assert.That(received.Count(e => e.Id == "b" && e.Scope == RedDotChangeScope.Self && !e.Active), Is.EqualTo(1));
        }
        finally
        {
            RedDotService.Events.OffAll();
            RedDotService.Configure();
        }
    }

    [Test]
    public void RedDotService_reentrant_register_inside_checkFunc_is_not_overwritten()
    {
        RedDotService.Configure();
        try
        {
            var reentered = false;
            RedDotService.RegisterNode("re", () =>
            {
                if (!reentered)
                {
                    reentered = true;
                    RedDotService.RegisterNode("re", () => true);
                }
                return false;
            });

            Assert.That(RedDotService.IsActive("re"), Is.True, "外层旧注册不得覆盖回调内重入注册的新节点");
        }
        finally
        {
            RedDotService.Configure();
        }
    }

    [Test]
    public void EventTableGenerator_handles_keyword_enum_members()
    {
        var mod = new KeywordEventMod();
        var received = 0;
        var listener = mod.Onevent((v, _) => received = v, mod);
        mod.Notifyevent(77);
        Assert.That(received, Is.EqualTo(77));
        listener.Off();
        Assert.That(KeywordEventTable.@event.Id, Is.EqualTo(1));
    }

    [Test]
    public void EventDispatcher_listener_reverse_index_cleans_up_on_off_and_offAll()
    {
        var bus = new EventDispatcher();
        var target = new DualScopeTarget();
        var binding = bus.BindDecorated(target, scopeFilter: EventBusScope.Owner);
        Assert.That(binding.Count, Is.EqualTo(1));
        Assert.That(bus.DecoratedBindingCount, Is.EqualTo(1));
        Assert.That(bus.ListenerBindingIndexCount, Is.EqualTo(1));

        bus.OffId((int)DualScopeEvent.Ping);
        Assert.That(bus.DecoratedBindingCount, Is.EqualTo(0));
        Assert.That(bus.ListenerBindingIndexCount, Is.EqualTo(0));

        bus.BindDecorated(target, scopeFilter: EventBusScope.Owner);
        Assert.That(bus.ListenerBindingIndexCount, Is.EqualTo(1));
        bus.OffAll();
        Assert.That(bus.DecoratedBindingCount, Is.EqualTo(0));
        Assert.That(bus.ListenerBindingIndexCount, Is.EqualTo(0));
    }

    [Test]
    public void RedDotService_Subscribe_receives_only_target_id_and_disposes_cleanly()
    {
        RedDotService.Configure();
        try
        {
            var hits = new List<bool>();
            var sub = RedDotService.Subscribe("target", payload => hits.Add(payload.Active));

            RedDotService.RegisterNode("other", () => true);
            Assert.That(hits, Is.Empty);

            RedDotService.RegisterNode("target", () => true);
            Assert.That(hits, Is.EqualTo(new[] { true }));

            sub.Dispose();
            sub.Dispose();
            RedDotService.UnregisterNode("target");
            Assert.That(hits, Is.EqualTo(new[] { true }));
        }
        finally
        {
            RedDotService.Configure();
        }
    }

    [Test]
    public void RedDotService_Subscribe_skips_subscription_disposed_mid_dispatch_and_handles_duplicate_delegate()
    {
        RedDotService.Configure();
        try
        {
            IDisposable? subB = null;
            var calls = new List<string>();
            _ = RedDotService.Subscribe("mid", _ =>
            {
                calls.Add("A");
                subB?.Dispose();
            });
            subB = RedDotService.Subscribe("mid", _ => calls.Add("B"));

            RedDotService.RegisterNode("mid", () => true);
            Assert.That(calls, Is.EqualTo(new[] { "A" }), "同批次回调中已 Dispose 的订阅 B 不得再被调用");

            // 同一委托重复订阅时，Dispose 其中一个句柄不得移除另一个句柄。
            var dupHits = 0;
            Action<RedDotChangedPayload> sharedHandler = _ => dupHits++;
            var dup1 = RedDotService.Subscribe("dup", sharedHandler);
            var dup2 = RedDotService.Subscribe("dup", sharedHandler);

            dup1.Dispose();
            dup1.Dispose();
            RedDotService.RegisterNode("dup", () => true);
            Assert.That(dupHits, Is.EqualTo(1));

            dup2.Dispose();
            RedDotService.UnregisterNode("dup");
            Assert.That(dupHits, Is.EqualTo(1));
        }
        finally
        {
            RedDotService.Configure();
        }
    }
}