using System.Text.Json;
using KemoCard.Domain.Presentation;
using KemoCard.Frame.Audio;
using KemoCard.Frame.Condition;
using KemoCard.Frame.Gas;
using KemoCard.Frame.Mvc;
using KemoCard.Frame.Util;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Core;

[TestFixture]
[NonParallelizable]
public sealed class FrameRegressionTests
{
    [Test]
    public void Reinitialization_compares_previous_published_value()
    {
        var set = new AttributeSet();
        var aggregator = new AttributeAggregator(set);
        set.InitAttribute("x", 10);
        var published = new List<float>();
        set.AttributeChanged += (_, _) => published.Add(set.GetCurrentValue("x"));
        set.InitAttribute("x", 30);
        set.InitAttribute("x", 30);
        aggregator.SetAttributeBounds("x", true, null, 30);
        set.InitAttribute("x", 40);
        Assert.That(published, Is.EqualTo(new[] { 30f }));
    }

    [Test]
    public void Late_await_resumes_after_context_uninstalled()
    {
        var previous = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            using var context = new GodotMainThreadSyncContext();
            context.Install();
            var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            static async Task WaitFor(Task pending) => await pending;
            var outer = WaitFor(source.Task);
            context.Uninstall();
            source.SetResult();
            Assert.That(outer.Wait(TimeSpan.FromSeconds(3)), Is.True);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Test]
    public void Stable_dispatch_does_not_allocate_and_updates_after_off()
    {
        var bus = new EventDispatcher();
        var key = new EventKey<int>(1);
        int count = 0;
        Action<int, IEventListener<int>> add = (value, _) => count += value;
        for (int i = 0; i < 8; i++) bus.On(key, add, new object());
        for (int i = 0; i < 1000; i++) bus.Send(key, 1);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100_000; i++) bus.Send(key, 1);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(bytes, Is.Zero);
        Assert.That(count, Is.EqualTo(808000));
        var owner = new object();
        bus.On(key, add, owner);
        bus.Send(key, 1);
        bus.OffCaller(owner);
        bus.Send(key, 1);
        Assert.That(count, Is.EqualTo(808017));
    }

    [Test]
    public void Pass_short_circuits_without_allocating_a_report()
    {
        var registry = new ConditionRegistry<int>();
        var ok = new LeafEvalData { Passed = true };
        var fail = new LeafEvalData { Passed = false };
        var calls = 0;
        registry.Register(CondTypeHandler.Create<int, bool>("x", "", "",
            (JsonElement _, string _, out bool value, out string? error) =>
            { value = false; error = null; return true; },
            (b, _) => { calls++; return b ? ok : fail; }));
        var yes = new LeafNode("x", true);
        var no = new LeafNode("x", false);
        var tree = new OrNode([new AndNode([no, yes]), yes, no]);
        Assert.That(ConditionEvaluator.Pass(tree, 0, registry), Is.True);
        Assert.That(calls, Is.EqualTo(2));
        Assert.That(ConditionEvaluator.Evaluate(tree, 0, registry).Leaves, Has.Count.EqualTo(4));
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) ConditionEvaluator.Pass(tree, 0, registry);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(bytes, Is.Zero);
    }

    [Test]
    public void Audio_layout_supports_shared_routes_and_all_32_mute_bits()
    {
        var mono = new AudioBusRegistry([new(0, "Main", "volume")], 0, 0);
        Assert.That(mono.MuteMask, Is.EqualTo(1));
        var full = new AudioBusRegistry(Enumerable.Range(0, 32)
            .Select(i => new AudioBusSettingEntry(i, $"bus{i}", $"key{i}")), 0, 31);
        Assert.That(full.MuteMask, Is.EqualTo(-1));
        Assert.Throws<ArgumentException>(() => new AudioBusRegistry(
            [new(0, "a", "a"), new(0, "b", "b")], 0, 1));
    }

    [Test]
    public void Non_finite_timing_cannot_poison_animations()
    {
        var previous = PresentationSettings.CombatSpeedScale;
        try
        {
            PresentationSettings.CombatSpeedScale = float.NaN;
            Assert.That(PresentationSettings.ScaleDuration(1f), Is.EqualTo(1f));
            Assert.That(PresentationSettings.ScaleDuration(float.PositiveInfinity), Is.Zero);
        }
        finally { PresentationSettings.CombatSpeedScale = previous; }
    }
}