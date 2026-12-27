using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class ModScriptRuntimeTests
{
    private sealed class RecordingLogger : IModScriptLogger
    {
        public List<string> Messages { get; } = [];

        public void Log(string message) => Messages.Add(message);
    }

    [Test]
    public void Invoke_executes_exported_function_and_returns_success()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            """export function execute(ctx) { return { proposedEffects: [{ kind: "Damage", params: { amount: 3 } }] }; }""");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());

        var result = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "effect:demo"));

        Assert.That(result.Success, Is.True);
        Assert.That(result.RawReturn, Is.Not.Null);
    }

    [Test]
    public void Recreate_picks_up_changed_script()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            """export function execute(ctx) { return { proposedEffects: [{ kind: "Damage", params: { amount: 1 } }] }; }""");
        var scriptPath = Path.Combine(modDir, "scripts", "effects", "demo.js");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());
        var call = NewContext(registry, "effect:demo");

        Assert.That(runtime.Invoke("base.game", "effects/demo.js", "execute", call).Success, Is.True);

        File.WriteAllText(scriptPath,
            """export function execute(ctx) { return { proposedEffects: [{ kind: "Heal", params: { amount: 99 } }] }; }""");
        runtime.Recreate();

        var second = runtime.Invoke("base.game", "effects/demo.js", "execute", call);
        Assert.That(second.Success, Is.True);
        Assert.That(ModScriptResultParser.TryParseProposedEffects(second.RawReturn, out var effects, out var parseError),
            Is.True, parseError);
        Assert.That(effects[0]["kind"], Is.EqualTo("Heal"), "Recreate 后必须命中磁盘上的新脚本");
    }

    [Test]
    public void Invoke_during_BeginRebuild_returns_rebuilding_error()
    {
        using var root = new TempTestDirectory("kemo_runtime_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            "export function execute(ctx) { return { proposedEffects: [] }; }");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());
        runtime.BeginRebuild();

        var result = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test"));

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.Contain("rebuilding"));
    }

    [Test]
    public void Warm_reports_invalid_script_module()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/broken.js", "export function execute( {");
        var registry = new GameDefinitionRegistry();
        registry.Rebuild([ContentModTestHelper.Bundle("base.game", ModDefinitionsBundle.Empty with
        {
            Effects = new Dictionary<string, EffectDto>(StringComparer.Ordinal)
            {
                ["fx_broken"] = new() { Id = "fx_broken", Kind = EEffectKind.ExecuteScript, ScriptPath = "effects/broken.js" },
            },
        })], out _);

        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());
        var errors = new ModScriptPrewarmer(runtime, registry).Warm();

        Assert.That(errors, Is.Not.Empty);
        Assert.That(errors[0].ScriptPath, Is.EqualTo("effects/broken.js"));
    }

    [Test]
    public void TryExecute_returns_proposed_effects()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            """export function execute(ctx) { return { proposedEffects: [{ kind: "Damage", params: { amount: 3 } }] }; }""");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());
        var host = new PuertsContentEffectScriptHost(runtime, registry);

        var ok = host.TryExecute("base.game", "effects/demo.js", "execute",
            new Dictionary<string, object> { ["runSeed"] = 42 }, out var proposedEffects);

        Assert.That(ok, Is.True);
        Assert.That(proposedEffects, Has.Count.EqualTo(1));
        Assert.That(proposedEffects[0]["kind"], Is.EqualTo("Damage"));
        var parameters = (Dictionary<string, object>)proposedEffects[0]["params"];
        Assert.That(parameters["amount"], Is.EqualTo(3));
    }

    [Test]
    public void Dispose_is_idempotent_and_invoke_after_dispose_returns_failure()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js", "export function execute(ctx) { return {}; }");
        var registry = new GameDefinitionRegistry();
        var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());

        runtime.Dispose();

        Assert.DoesNotThrow(() => runtime.Dispose(), "Dispose 必须幂等（热重载/退出路径会重复调用）");
        Assert.That(runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test")).Success, Is.False);
        Assert.DoesNotThrow(() => runtime.Recreate(), "释放后再次 Recreate 不得抛异常");
    }

    [Test]
    public void Repeated_invoke_reuses_cached_entry_and_survives_Recreate()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            "export function execute(ctx) { return { proposedEffects: [] }; }");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());

        var first = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test"));
        var second = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test"));
        Assert.That(first.Success, Is.True, first.Error);
        Assert.That(second.Success, Is.True, second.Error);

        runtime.Recreate();

        var afterRecreate = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test"));
        Assert.That(afterRecreate.Success, Is.True, "Recreate 后入口缓存必须随环境一起失效并重新加载：" + afterRecreate.Error);
    }

    [Test]
    public void Invoke_from_another_thread_is_rejected_with_a_diagnosable_error()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            "export function execute(ctx) { return { proposedEffects: [] }; }");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());

        ModScriptInvokeResult? crossThread = null;
        var thread = new System.Threading.Thread(() =>
            crossThread = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test")));
        thread.Start();
        thread.Join();

        Assert.That(crossThread, Is.Not.Null);
        Assert.That(crossThread!.Success, Is.False);
        Assert.That(crossThread.Error, Does.Contain("线程"));
    }

    [Test]
    public void Invoke_materializes_nested_params_and_extended_proposed_fields()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js", """
            export function execute(ctx) {
              return {
                proposedEffects: [
                  { kind: "Damage", params: { amount: 3, nested: { z: [1, 2] }, empty: [], flag: true } },
                  { effectId: "fx_a", params: { p: 2 } },
                  { actionId: "act_a", scriptPath: "effects/other.js", scriptEntry: "run", params: {} }
                ]
              };
            }
            """);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());

        var result = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test"));

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.RawReturn, Is.InstanceOf<Dictionary<string, object>>());
        Assert.That(ModScriptResultParser.TryParseProposedEffects(result.RawReturn, out var effects, out var error),
            Is.True, error);
        Assert.That(effects, Has.Count.EqualTo(3));
        var parameters = (Dictionary<string, object>)effects[0]["params"];
        Assert.That(parameters["amount"], Is.EqualTo(3));
        Assert.That(parameters["nested"], Is.InstanceOf<Dictionary<string, object>>());
        Assert.That(((Dictionary<string, object>)parameters["nested"])["z"], Is.InstanceOf<List<object>>());
        Assert.That(parameters["empty"], Is.InstanceOf<List<object>>());
        Assert.That(((List<object>)parameters["empty"]), Is.Empty);
        Assert.That(effects[1].ContainsKey("effectId"), Is.True);
        Assert.That(effects[1].ContainsKey("kind"), Is.False);
        Assert.That(effects[2]["actionId"], Is.EqualTo("act_a"));
        Assert.That(effects[2]["scriptPath"], Is.EqualTo("effects/other.js"));
        Assert.That(effects[2]["scriptEntry"], Is.EqualTo("run"));
    }

    [Test]
    public void Invoke_accepts_empty_proposed_effects_array()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            "export function execute(ctx) { return { proposedEffects: [] }; }");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());

        var result = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test"));

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(ModScriptResultParser.TryParseProposedEffects(result.RawReturn, out var effects, out var error),
            Is.True, error);
        Assert.That(effects, Is.Empty);
    }

    [Test]
    public void Invoke_parses_js_arrays_for_story_event_battle_and_ai()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/shapes.js", """
            export function story() { return { options: [] }; }
            export function storyWithNext() {
              return { options: [{ optionId: "o1", labelId: "L1", next: { nodeType: "battle", nodeId: "b1" } }] };
            }
            export function eventResult() { return { pages: ["p1"], options: [{ optionId: "o1", labelId: "L1" }] }; }
            export function battleResult() { return { phase: "win", hooks: ["h1"] }; }
            export function aiWeights() { return { weights: { skill_a: 2, skill_b: 1 } }; }
            export function aiBadWeights() { return { weights: { skill_a: "abc" } }; }
            """);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());
        var call = NewContext(registry, "test");

        var storyResult = runtime.Invoke("base.game", "effects/shapes.js", "story", call);
        Assert.That(ModScriptResultParser.TryParseStoryOptions(storyResult.RawReturn, out var emptyOptions, out var error),
            Is.True, error);
        Assert.That(emptyOptions, Is.Empty);

        var storyNext = runtime.Invoke("base.game", "effects/shapes.js", "storyWithNext", call);
        Assert.That(ModScriptResultParser.TryParseStoryOptions(storyNext.RawReturn, out var options, out error),
            Is.True, error);
        Assert.That(options, Has.Count.EqualTo(1));
        Assert.That(options[0].NextNodeType, Is.EqualTo("battle"));
        Assert.That(options[0].NextNodeId, Is.EqualTo("b1"));

        var eventResult = runtime.Invoke("base.game", "effects/shapes.js", "eventResult", call);
        Assert.That(ModScriptResultParser.TryParseEventResult(eventResult.RawReturn, out var parsedEvent, out error),
            Is.True, error);
        Assert.That(parsedEvent.Pages, Is.EqualTo(new[] { "p1" }));
        Assert.That(parsedEvent.Options, Has.Count.EqualTo(1));

        var battleResult = runtime.Invoke("base.game", "effects/shapes.js", "battleResult", call);
        Assert.That(ModScriptResultParser.TryParseBattleResult(battleResult.RawReturn, out var parsedBattle, out error),
            Is.True, error);
        Assert.That(parsedBattle.Phase, Is.EqualTo("win"));
        Assert.That(parsedBattle.Hooks, Is.EqualTo(new[] { "h1" }));

        var aiResult = runtime.Invoke("base.game", "effects/shapes.js", "aiWeights", call);
        Assert.That(ModScriptResultParser.TryParseEnemyAiResult(aiResult.RawReturn, out var parsedAi, out error),
            Is.True, error);
        Assert.That(parsedAi.Weights, Is.Not.Null);
        Assert.That(parsedAi.Weights!["skill_a"], Is.EqualTo(2));

        var badAi = runtime.Invoke("base.game", "effects/shapes.js", "aiBadWeights", call);
        Assert.That(ModScriptResultParser.TryParseEnemyAiResult(badAi.RawReturn, out _, out var badError),
            Is.False);
        Assert.That(badError, Does.Contain("weights"));
    }

    [Test]
    public void Invoke_wraps_js_context_with_camelCase_and_call_properties()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/context.js", """
            export function execute(ctx) {
              ctx.log("context-log");
              return {
                proposedEffects: [{
                  kind: "Damage",
                  params: {
                    next: ctx.nextInt(4, 8),
                    upper: ctx.NextInt(0, 1),
                    runSeed: ctx.runSeed,
                    streamKey: ctx.streamKey,
                    layer: ctx.layer,
                    callerId: ctx.callerId,
                    contains: ctx.contains("Card", "missing")
                  }
                }]
              };
            }
            """);
        var registry = new GameDefinitionRegistry();
        var logger = new RecordingLogger();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), logger);
        var call = new GameScriptCallContext
        {
            Seed = 77,
            StreamKey = "stream-x",
            Registry = registry,
            Layer = 3,
            CallerId = "caller-z",
        };

        var result = runtime.Invoke("base.game", "effects/context.js", "execute", call);

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(ModScriptResultParser.TryParseProposedEffects(result.RawReturn, out var effects, out var error),
            Is.True, error);
        var parameters = (Dictionary<string, object>)effects[0]["params"];
        Assert.That((int)parameters["next"], Is.InRange(4, 7));
        Assert.That(parameters["upper"], Is.EqualTo(0));
        Assert.That(parameters["runSeed"], Is.EqualTo(77));
        Assert.That(parameters["streamKey"], Is.EqualTo("stream-x"));
        Assert.That(parameters["layer"], Is.EqualTo(3));
        Assert.That(parameters["callerId"], Is.EqualTo("caller-z"));
        Assert.That(parameters["contains"], Is.EqualTo(false));
        Assert.That(logger.Messages, Does.Contain("context-log"));
    }

    [Test]
    public void Invoke_missing_or_non_function_export_is_not_cached()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/no_entry.js",
            "export const execute = 5;");
        var registry = new GameDefinitionRegistry();
        var logger = new RecordingLogger();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), logger);

        var first = runtime.Invoke("base.game", "effects/no_entry.js", "execute", NewContext(registry, "test"));
        var second = runtime.Invoke("base.game", "effects/no_entry.js", "execute", NewContext(registry, "test"));

        Assert.That(first.Success, Is.False);
        Assert.That(first.Error, Does.Contain("not found or is not a function"));
        Assert.That(second.Success, Is.False);
        Assert.That(second.Error, Is.EqualTo(first.Error));
        Assert.That(
            logger.Messages.Count(message => message.Contains("not found or is not a function")),
            Is.GreaterThanOrEqualTo(2),
            "缺失导出不得写入缓存，重复调用应再次报错并记录日志");
    }

    [Test]
    public void TryExecute_uses_distinct_stream_key_per_invocation()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/keys.js", """
            export function execute(ctx) {
              return { proposedEffects: [{ kind: "Damage", params: { streamKey: ctx.streamKey, runSeed: ctx.runSeed } }] };
            }
            """);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());
        var host = new PuertsContentEffectScriptHost(runtime, registry);
        var context = new Dictionary<string, object> { ["runSeed"] = 99, ["effectId"] = "fx_x" };

        Assert.That(host.TryExecute("base.game", "effects/keys.js", "execute", context, out var first), Is.True);
        Assert.That(host.TryExecute("base.game", "effects/keys.js", "execute", context, out var second), Is.True);

        var firstParams = (Dictionary<string, object>)first[0]["params"];
        var secondParams = (Dictionary<string, object>)second[0]["params"];
        Assert.That(firstParams["streamKey"], Is.Not.EqualTo(secondParams["streamKey"]));
        Assert.That(firstParams["runSeed"], Is.EqualTo(99));
        Assert.That(secondParams["runSeed"], Is.EqualTo(99));
    }

    [Test]
    public void Recreate_from_another_thread_is_rejected()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            "export function execute(ctx) { return { proposedEffects: [] }; }");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());

        Exception? captured = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                runtime.Recreate();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.Start();
        thread.Join();

        Assert.That(captured, Is.InstanceOf<InvalidOperationException>());
    }

    [Test]
    public void Dispose_from_another_thread_is_safe_and_disables_runtime()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            "export function execute(ctx) { return { proposedEffects: [] }; }");
        var registry = new GameDefinitionRegistry();
        var runtime = new ModScriptRuntime(BuildCatalog(modDir), new NullModScriptLogger());
        _ = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test"));

        Exception? captured = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                runtime.Dispose();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.Start();
        thread.Join();

        Assert.That(captured, Is.Null, "卸载线程释放不得抛异常");
        Assert.That(runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test")).Success,
            Is.False);
        Assert.DoesNotThrow(() => runtime.Dispose(), "重复释放保持幂等");
    }

    [Test]
    public void Base_game_scripts_execute_with_real_js()
    {
        var modDir = TestRepoPaths.LocateDir(Path.Combine("Config", "mods", "base-game"));
        var catalog = new ModScriptCatalog();
        catalog.Rebuild(
        [
            new DiscoveredModEntry(
                modDir,
                new ContentModManifestDto { ModId = "base.game", ContentRoot = "content" }),
        ]);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());
        var host = new PuertsContentEffectScriptHost(runtime, registry);

        var ok = host.TryExecute(
            "base.game",
            "effects/script_demo.js",
            "execute",
            new Dictionary<string, object> { ["runSeed"] = 123 },
            out var effects);

        Assert.That(ok, Is.True);
        Assert.That(effects, Has.Count.EqualTo(1));
        Assert.That(effects[0]["kind"], Is.EqualTo("Damage"));
        var parameters = (Dictionary<string, object>)effects[0]["params"];
        Assert.That(parameters["amount"], Is.InstanceOf<int>());
        Assert.That((int)parameters["amount"], Is.InRange(4, 7));

        var story = new StoryScriptInvoker(runtime);
        Assert.That(
            story.TryGenerateOptions(
                "base.game",
                "stories/base_rogue.js",
                "execute",
                new GameScriptCallContext { Seed = 1, StreamKey = "story", Registry = registry },
                out var options),
            Is.True);
        Assert.That(options, Is.Empty);
    }

    [Test]
    public void ContentEffectScriptHost_ResetCounters_reproduces_same_random_sequence()
    {
        using var root = new TempTestDirectory("kemo_effect_reset");
        var modDir = CreateModWithScript(
            root,
            "effects/roll.js",
            "export function execute(ctx) { return { proposedEffects: [{ kind: 'Damage', params: { amount: ctx.nextInt(1, 1000000) } }] }; }");
        var catalog = BuildCatalog(modDir);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());
        var host = new PuertsContentEffectScriptHost(runtime, registry);
        var context = new Dictionary<string, object> { ["runSeed"] = 777 };

        Assert.That(host.TryExecute("base.game", "effects/roll.js", "execute", context, out var run1a), Is.True);
        Assert.That(host.TryExecute("base.game", "effects/roll.js", "execute", context, out var run1b), Is.True);
        var v1a = (int)((Dictionary<string, object>)run1a[0]["params"])["amount"];
        var v1b = (int)((Dictionary<string, object>)run1b[0]["params"])["amount"];
        Assert.That(v1b, Is.Not.EqualTo(v1a));

        host.ResetCounters();
        Assert.That(host.TryExecute("base.game", "effects/roll.js", "execute", context, out var run2a), Is.True);
        Assert.That(host.TryExecute("base.game", "effects/roll.js", "execute", context, out var run2b), Is.True);
        Assert.That(((Dictionary<string, object>)run2a[0]["params"])["amount"], Is.EqualTo(v1a));
        Assert.That(((Dictionary<string, object>)run2b[0]["params"])["amount"], Is.EqualTo(v1b));
    }

    private sealed class DisposalLogger : IModScriptLogger
    {
        public Action? OnClose;
        public void Log(string message) { if (message == "close") OnClose?.Invoke(); }
    }

    [Test]
    public void Dispose_inside_script_callback_releases_env_after_return()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var dir = CreateModWithScript(root, "close.js", "export function execute(ctx){ ctx.log('close'); return 1; }");
        var logger = new DisposalLogger();
        using var runtime = new ModScriptRuntime(BuildCatalog(dir), logger);
        logger.OnClose = runtime.Dispose;
        var result = runtime.Invoke("base.game", "close.js", "execute", NewContext(new(), "close"));
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(runtime.HasEnvironment, Is.False);
    }

    [Test]
    public void Worker_disposal_is_completed_by_owner_tick()
    {
        using var runtime = new ModScriptRuntime(new ModScriptCatalog(), new NullModScriptLogger());
        runtime.Recreate();
        Assert.That(runtime.HasEnvironment, Is.True);
        var worker = new Thread(runtime.Dispose);
        worker.Start();
        Assert.That(worker.Join(TimeSpan.FromSeconds(3)), Is.True);
        runtime.Tick();
        Assert.That(runtime.HasEnvironment, Is.False);
    }

    private static string CreateModWithScript(TempTestDirectory root, string relativePath, string content)
    {
        var modDir = ContentModTestHelper.CreateModFolder(root, "base-game", "base.game");
        ContentModTestHelper.AddScript(modDir, relativePath, content);
        return modDir;
    }

    private static ModScriptCatalog BuildCatalog(string modDir)
    {
        var catalog = new ModScriptCatalog();
        catalog.Rebuild([new DiscoveredModEntry(modDir,
            new ContentModManifestDto { ModId = "base.game", ContentRoot = "content" })]);
        return catalog;
    }

    private static GameScriptCallContext NewContext(GameDefinitionRegistry registry, string streamKey) =>
        new() { Seed = 1, StreamKey = streamKey, Registry = registry };
}
