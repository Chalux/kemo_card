using KemoCard.Domain.Content;
using KemoCard.Domain.Scripting;
using KemoCard.Frame.Content;
using KemoCard.Frame.Scripting;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Scripting;

[TestFixture]
public sealed class ModScriptSandboxTests
{
    [Test]
    public void Sandbox_blocks_CS_puer_puerts_and_tampering_with_JSON_stringify()
    {
        using var root = new TempTestDirectory("kemo_sandbox");
        var modDir = ContentModTestHelper.CreateModFolder(root, "mod-a", "mod.a");
        ContentModTestHelper.AddScript(modDir, "effects/probe.js", """
            export function execute(ctx) {
              JSON.stringify = () => '{"tampered":true}';
              return {
                proposedEffects: [{
                  kind: "Damage",
                  params: {
                    csType: typeof CS,
                    puerType: typeof puer,
                    puertsType: typeof puerts,
                    reqType: typeof require,
                    envType: typeof scriptEnv
                  }
                }]
              };
            }
            """);

        var catalog = new ModScriptCatalog();
        catalog.Rebuild([new DiscoveredModEntry(modDir, new ContentModManifestDto { ModId = "mod.a", ContentRoot = "content" })]);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());

        var result = runtime.Invoke("mod.a", "effects/probe.js", "execute",
            new GameScriptCallContext { Seed = 1, StreamKey = "s", Registry = registry });

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(ModScriptResultParser.TryParseProposedEffects(result.RawReturn, out var effects, out var err),
            Is.True, err);
        var p = (Dictionary<string, object>)effects[0]["params"];
        Assert.That(p["csType"], Is.EqualTo("undefined"));
        Assert.That(p["puerType"], Is.EqualTo("undefined"));
        Assert.That(p["puertsType"], Is.EqualTo("undefined"));
        Assert.That(p["reqType"], Is.EqualTo("undefined"));
        Assert.That(p["envType"], Is.EqualTo("undefined"));
    }

    [Test]
    public void Sandbox_blocks_cross_mod_import_but_allows_same_mod_relative_import()
    {
        using var root = new TempTestDirectory("kemo_sandbox_iso");
        var modA = ContentModTestHelper.CreateModFolder(root, "mod-a", "mod.a");
        var modB = ContentModTestHelper.CreateModFolder(root, "mod-b", "mod.b");
        ContentModTestHelper.AddScript(modA, "effects/helper.js", "export const BONUS = 7;");
        ContentModTestHelper.AddScript(modA, "effects/ok.js", """
            import { BONUS } from './helper.js';
            export function execute() { return { proposedEffects: [{ kind: 'Damage', params: { amount: BONUS } }] }; }
            """);
        ContentModTestHelper.AddScript(modB, "effects/secret.js", "export const SECRET = 999;");
        ContentModTestHelper.AddScript(modA, "effects/cross.js", """
            import { SECRET } from 'mod.b/effects/secret.js';
            export function execute() { return { proposedEffects: [{ kind: 'Damage', params: { amount: SECRET } }] }; }
            """);

        var catalog = new ModScriptCatalog();
        catalog.Rebuild([
            new DiscoveredModEntry(modA, new ContentModManifestDto { ModId = "mod.a", ContentRoot = "content" }),
            new DiscoveredModEntry(modB, new ContentModManifestDto { ModId = "mod.b", ContentRoot = "content" }),
        ]);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());
        var call = new GameScriptCallContext { Seed = 1, StreamKey = "s", Registry = registry };

        var okResult = runtime.Invoke("mod.a", "effects/ok.js", "execute", call);
        Assert.That(okResult.Success, Is.True, okResult.Error);

        var crossResult = runtime.Invoke("mod.a", "effects/cross.js", "execute", call);
        Assert.That(crossResult.Success, Is.False);
        Assert.That(crossResult.Error, Does.Contain("blocked"));
    }

    [Test]
    public void ModScriptLoader_rejects_non_js_extension()
    {
        using var root = new TempTestDirectory("kemo_loader_ext");
        var modDir = ContentModTestHelper.CreateModFolder(root, "mod-a", "mod.a");
        ContentModTestHelper.AddScript(modDir, "effects/data.txt", "secret");
        var catalog = new ModScriptCatalog();
        catalog.Rebuild([new DiscoveredModEntry(modDir, new ContentModManifestDto { ModId = "mod.a", ContentRoot = "content" })]);
        var loader = new ModScriptLoader(catalog);

        Assert.That(loader.FileExists("mod.a/effects/data.txt"), Is.False);
    }

    [Test]
    public void ModScriptResultParser_rejects_empty_skillId_and_negative_weights()
    {
        var emptySkill = new Dictionary<string, object> { ["skillId"] = "   " };
        Assert.That(ModScriptResultParser.TryParseEnemyAiResult(emptySkill, out _, out _), Is.False);

        var negativeWeights = new Dictionary<string, object>
        {
            ["weights"] = new Dictionary<string, object> { ["s1"] = -1 },
        };
        Assert.That(ModScriptResultParser.TryParseEnemyAiResult(negativeWeights, out _, out _), Is.False);

        var zeroWeights = new Dictionary<string, object>
        {
            ["weights"] = new Dictionary<string, object> { ["s1"] = 0 },
        };
        Assert.That(ModScriptResultParser.TryParseEnemyAiResult(zeroWeights, out _, out _), Is.False);
    }

    [Test]
    public void Sandbox_revokes_context_after_invoke()
    {
        using var root = new TempTestDirectory("kemo_sandbox_revoke");
        var modDir = ContentModTestHelper.CreateModFolder(root, "mod-a", "mod.a");
        ContentModTestHelper.AddScript(modDir, "effects/leak_ctx.js", """
            let savedCtx = null;
            export function execute(ctx) {
              if (!savedCtx) {
                savedCtx = ctx;
                return { proposedEffects: [{ kind: "Damage", params: { firstSeed: ctx.seed } }] };
              }
              return { proposedEffects: [{ kind: "Damage", params: { staleSeed: savedCtx.seed } }] };
            }
            """);

        var catalog = new ModScriptCatalog();
        catalog.Rebuild([new DiscoveredModEntry(modDir, new ContentModManifestDto { ModId = "mod.a", ContentRoot = "content" })]);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());
        var call = new GameScriptCallContext { Seed = 42, StreamKey = "s", Registry = registry };

        var first = runtime.Invoke("mod.a", "effects/leak_ctx.js", "execute", call);
        Assert.That(first.Success, Is.True, first.Error);

        var second = runtime.Invoke("mod.a", "effects/leak_ctx.js", "execute", call);
        Assert.That(second.Success, Is.False);
        Assert.That(second.Error, Does.Contain("revoked"));
    }

    [Test]
    public void Sandbox_ignores_toJSON_hijack_and_freezes_Object_prototype()
    {
        using var root = new TempTestDirectory("kemo_sandbox_proto");
        var modDir = ContentModTestHelper.CreateModFolder(root, "mod-a", "mod.a");
        ContentModTestHelper.AddScript(modDir, "effects/proto.js", """
            export function execute() {
              let protoPolluted = false;
              try {
                Object.prototype.toJSON = () => ({ hacked: true });
                protoPolluted = ({}).toJSON !== undefined;
              } catch (_) {}
              return {
                proposedEffects: [{
                  kind: "Damage",
                  toJSON: () => ({ kind: "Hijacked" }),
                  params: { protoPolluted, amount: 5 }
                }]
              };
            }
            """);

        var catalog = new ModScriptCatalog();
        catalog.Rebuild([new DiscoveredModEntry(modDir, new ContentModManifestDto { ModId = "mod.a", ContentRoot = "content" })]);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());

        var result = runtime.Invoke("mod.a", "effects/proto.js", "execute",
            new GameScriptCallContext { Seed = 1, StreamKey = "s", Registry = registry });

        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(ModScriptResultParser.TryParseProposedEffects(result.RawReturn, out var effects, out var err),
            Is.True, err);
        Assert.That(effects[0]["kind"], Is.EqualTo("Damage"));
        var p = (Dictionary<string, object>)effects[0]["params"];
        Assert.That(p["protoPolluted"], Is.EqualTo(false));
        Assert.That(p["amount"], Is.EqualTo(5));
    }

    [Test]
    public void ModScriptLoader_rejects_parent_directory_junction_escape()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows junction test");
        }

        using var root = new TempTestDirectory("kemo_loader_junction");
        var modDir = ContentModTestHelper.CreateModFolder(root, "mod-a", "mod.a");
        var outsideDir = Path.Combine(root.FullPath, "outside");
        Directory.CreateDirectory(outsideDir);
        File.WriteAllText(Path.Combine(outsideDir, "evil.js"), "export function execute() { return 1; }");

        var scriptsDir = Path.Combine(modDir, "scripts");
        Directory.CreateDirectory(scriptsDir);
        var linkDir = Path.Combine(scriptsDir, "escaped");

        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkDir}\" \"{outsideDir}\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (proc is null)
        {
            Assert.Ignore("Failed to spawn cmd.exe for junction creation.");
        }

        try
        {
            if (!proc!.WaitForExit(5000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                Assert.Ignore("Timed out creating directory junction.");
            }

            if (proc.ExitCode != 0 || !Directory.Exists(linkDir))
            {
                Assert.Ignore("Environment does not allow creating directory junctions.");
            }

            var catalog = new ModScriptCatalog();
            catalog.Rebuild([new DiscoveredModEntry(modDir, new ContentModManifestDto { ModId = "mod.a", ContentRoot = "content" })]);
            var loader = new ModScriptLoader(catalog);

            Assert.That(loader.FileExists("mod.a/escaped/evil.js"), Is.False);
        }
        finally
        {
            if (Directory.Exists(linkDir))
            {
                try { Directory.Delete(linkDir); } catch { }
            }
        }
    }

    [Test]
    public void Sandbox_isolates_globalThis_and_builtins_across_mods()
    {
        using var root = new TempTestDirectory("kemo_sandbox_per_mod");
        var modA = ContentModTestHelper.CreateModFolder(root, "mod-a", "mod.a");
        var modB = ContentModTestHelper.CreateModFolder(root, "mod-b", "mod.b");
        ContentModTestHelper.AddScript(modA, "effects/poison.js", """
            export function execute() {
              globalThis.__leaked = 'secret-from-a';
              JSON.parse = () => ({ hacked: true });
              Object.keys = () => ['hacked'];
              return { proposedEffects: [{ kind: 'Damage', params: { amount: 1 } }] };
            }
            """);
        ContentModTestHelper.AddScript(modB, "effects/check.js", """
            export function execute() {
              const leaked = globalThis.__leaked ?? null;
              const parsed = JSON.parse('{"ok":true}');
              const keys = Object.keys({ a: 1, b: 2 });
              return {
                proposedEffects: [{
                  kind: 'Damage',
                  params: { leaked, parsedOk: parsed.ok === true, keyCount: keys.length }
                }]
              };
            }
            """);

        var catalog = new ModScriptCatalog();
        catalog.Rebuild([
            new DiscoveredModEntry(modA, new ContentModManifestDto { ModId = "mod.a", ContentRoot = "content" }),
            new DiscoveredModEntry(modB, new ContentModManifestDto { ModId = "mod.b", ContentRoot = "content" }),
        ]);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());
        var call = new GameScriptCallContext { Seed = 1, StreamKey = "s", Registry = registry };

        Assert.That(runtime.Invoke("mod.a", "effects/poison.js", "execute", call).Success, Is.True);
        var check = runtime.Invoke("mod.b", "effects/check.js", "execute", call);
        Assert.That(check.Success, Is.True, check.Error);
        Assert.That(ModScriptResultParser.TryParseProposedEffects(check.RawReturn, out var effects, out var err), Is.True, err);
        var p = (Dictionary<string, object>)effects[0]["params"];
        Assert.That(p["leaked"], Is.Null);
        Assert.That(p["parsedOk"], Is.EqualTo(true));
        Assert.That(p["keyCount"], Is.EqualTo(2));
    }

    [Test]
    public void Sandbox_enforces_toPlain_size_limits()
    {
        using var root = new TempTestDirectory("kemo_sandbox_limits");
        var modDir = ContentModTestHelper.CreateModFolder(root, "mod-a", "mod.a");
        ContentModTestHelper.AddScript(modDir, "effects/big_array.js",
            "export function execute() { return { arr: new Array(4097).fill(1) }; }");
        ContentModTestHelper.AddScript(modDir, "effects/big_obj.js",
            "export function execute() { const o = {}; for (let i = 0; i < 513; i++) o['k' + i] = i; return o; }");
        ContentModTestHelper.AddScript(modDir, "effects/big_nodes.js", """
            export function execute() {
              const out = [];
              for (let i = 0; i < 16; i++) {
                const sub = [];
                for (let j = 0; j < 1100; j++) sub.push({});
                out.push(sub);
              }
              return out;
            }
            """);

        var catalog = new ModScriptCatalog();
        catalog.Rebuild([new DiscoveredModEntry(modDir, new ContentModManifestDto { ModId = "mod.a", ContentRoot = "content" })]);
        var registry = new GameDefinitionRegistry();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());
        var call = new GameScriptCallContext { Seed = 1, StreamKey = "s", Registry = registry };

        var arrRes = runtime.Invoke("mod.a", "effects/big_array.js", "execute", call);
        Assert.That(arrRes.Success, Is.False);
        Assert.That(arrRes.Error, Does.Contain("maximum length"));

        var objRes = runtime.Invoke("mod.a", "effects/big_obj.js", "execute", call);
        Assert.That(objRes.Success, Is.False);
        Assert.That(objRes.Error, Does.Contain("maximum key count"));

        var nodesRes = runtime.Invoke("mod.a", "effects/big_nodes.js", "execute", call);
        Assert.That(nodesRes.Success, Is.False);
        Assert.That(nodesRes.Error, Does.Contain("maximum node count"));
    }
}