using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Scripting;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class ModScriptRuntimeTests
{
    [Test]
    public void Invoke_executes_exported_function_and_returns_success()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js",
            """export function execute(ctx) { return { proposedEffects: [{ kind: "Damage", params: { amount: 3 } }] }; }""");
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), registry, new NullModScriptLogger());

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
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), registry, new NullModScriptLogger());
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
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), registry, new NullModScriptLogger());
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

        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), registry, new NullModScriptLogger());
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
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), registry, new NullModScriptLogger());
        var host = new PuertsContentEffectScriptHost(runtime, registry);

        var ok = host.TryExecute("base.game", "effects/demo.js", "execute",
            new Dictionary<string, object> { ["runSeed"] = 42 }, out var proposedEffects);

        Assert.That(ok, Is.True);
        Assert.That(proposedEffects, Has.Count.EqualTo(1));
        Assert.That(proposedEffects[0]["kind"], Is.EqualTo("Damage"));
    }

    [Test]
    public void Dispose_is_idempotent_and_invoke_after_dispose_returns_failure()
    {
        using var root = new TempTestDirectory("kemo_script_tests");
        var modDir = CreateModWithScript(root, "effects/demo.js", "export function execute(ctx) { return {}; }");
        var registry = new GameDefinitionRegistry();
        var runtime = new ModScriptRuntime(BuildCatalog(modDir), registry, new NullModScriptLogger());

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
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), registry, new NullModScriptLogger());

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
        using var runtime = new ModScriptRuntime(BuildCatalog(modDir), registry, new NullModScriptLogger());

        ModScriptInvokeResult? crossThread = null;
        var thread = new System.Threading.Thread(() =>
            crossThread = runtime.Invoke("base.game", "effects/demo.js", "execute", NewContext(registry, "test")));
        thread.Start();
        thread.Join();

        Assert.That(crossThread, Is.Not.Null);
        Assert.That(crossThread!.Success, Is.False);
        Assert.That(crossThread.Error, Does.Contain("线程"));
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

    private static ScriptCallContext NewContext(GameDefinitionRegistry registry, string streamKey) =>
        new() { RunSeed = 1, StreamKey = streamKey, Registry = registry };
}
