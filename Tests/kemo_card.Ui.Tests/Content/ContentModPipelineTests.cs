using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class ContentModPipelineTests
{
    #region Discovery & Activation Planning

    [Test]
    public void Scan_skips_duplicate_modId()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        ContentModTestHelper.CreateModFolder(root, "a", "dup.mod");
        ContentModTestHelper.CreateModFolder(root, "b", "dup.mod");

        var discovery = new ContentModDiscovery();
        var result = discovery.Scan(root);

        Assert.That(result.ValidMods, Has.Count.EqualTo(1));
        Assert.That(result.SkippedMods, Has.Some.Matches<ModSkipEntry>(e =>
            e.Reason == ModSkipReason.DuplicateModId));
    }

    [Test]
    public void Plan_skips_mod_when_required_not_enabled()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        ContentModTestHelper.CreateModFolder(root, "base", "base.game");
        ContentModTestHelper.CreateModFolder(root, "ext", "ext.mod", required: ["missing.dep"]);

        var scan = new ContentModDiscovery().Scan(root);
        var result = new ContentModActivationPlanner().Plan(scan.ValidMods, ["ext.mod"], scan.SkippedMods);

        Assert.That(result.OrderedActiveMods, Is.Empty);
        Assert.That(result.SkippedMods, Has.Some.Matches<ModSkipEntry>(e =>
            e.ModId == "ext.mod" && e.Reason == ModSkipReason.MissingRequiredDependency));
    }

    [Test]
    public void Plan_orders_by_dependency_then_loadOrder()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        ContentModTestHelper.CreateModFolder(root, "base", "base.game", loadOrder: 0);
        ContentModTestHelper.CreateModFolder(root, "addon", "addon.mod", loadOrder: 10, required: ["base.game"]);

        var scan = new ContentModDiscovery().Scan(root);
        var result = new ContentModActivationPlanner().Plan(scan.ValidMods, ["addon.mod", "base.game"], scan.SkippedMods);

        Assert.That(result.OrderedActiveMods.Select(static m => m.Manifest.ModId), Is.EqualTo(new[] { "base.game", "addon.mod" }));
    }

    [Test]
    public void Plan_skips_all_mods_in_cycle()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        ContentModTestHelper.CreateModFolder(root, "a", "mod.a", required: ["mod.b"]);
        ContentModTestHelper.CreateModFolder(root, "b", "mod.b", required: ["mod.a"]);

        var scan = new ContentModDiscovery().Scan(root);
        var result = new ContentModActivationPlanner().Plan(scan.ValidMods, ["mod.a", "mod.b"], scan.SkippedMods);

        Assert.That(result.OrderedActiveMods, Is.Empty);
        Assert.That(result.SkippedMods, Has.Some.Matches<ModSkipEntry>(e => e.Reason == ModSkipReason.CyclicDependency));
    }

    [Test]
    public void Plan_prunes_transitive_dependents_when_required_dependency_is_missing()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        ContentModTestHelper.CreateModFolder(root, "c", "mod.c", required: ["missing.dep"]);
        ContentModTestHelper.CreateModFolder(root, "b", "mod.b", required: ["mod.c"]);
        ContentModTestHelper.CreateModFolder(root, "a", "mod.a", required: ["mod.b"]);

        var scan = new ContentModDiscovery().Scan(root);
        var result = new ContentModActivationPlanner().Plan(scan.ValidMods, ["mod.a"], scan.SkippedMods);

        Assert.That(result.OrderedActiveMods, Is.Empty);
        Assert.That(result.SkippedMods, Has.Some.Matches<ModSkipEntry>(e =>
            e.ModId == "mod.c" && e.Reason == ModSkipReason.MissingRequiredDependency));
        Assert.That(result.SkippedMods, Has.Some.Matches<ModSkipEntry>(e =>
            e.ModId == "mod.b" && e.Reason == ModSkipReason.MissingRequiredDependency));
        Assert.That(result.SkippedMods, Has.Some.Matches<ModSkipEntry>(e =>
            e.ModId == "mod.a" && e.Reason == ModSkipReason.MissingRequiredDependency));
    }

    [Test]
    public void Plan_orders_present_optional_dependencies_before_dependents()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        ContentModTestHelper.CreateModFolder(root, "base", "base.game", loadOrder: 0);
        // 同名 loadOrder 下默认按 modId 字典序会先排 addon；Optional 软边必须让 base 先加载。
        ContentModTestHelper.CreateModFolder(root, "addon", "addon.mod", loadOrder: 0, required: []);
        var addonManifestPath = Path.Combine(root, "addon", "mod.json");
        File.WriteAllText(
            addonManifestPath,
            File.ReadAllText(addonManifestPath).Replace("\"optional\": []", "\"optional\": [\"base.game\"]"));

        var scan = new ContentModDiscovery().Scan(root);
        var result = new ContentModActivationPlanner().Plan(scan.ValidMods, ["addon.mod", "base.game"], scan.SkippedMods);

        Assert.That(
            result.OrderedActiveMods.Select(static m => m.Manifest.ModId),
            Is.EqualTo(new[] { "base.game", "addon.mod" }));
    }

    [Test]
    public void Scan_normalizes_null_manifest_children_and_rejects_escaping_content_root()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        var goodDir = ContentModTestHelper.CreateModFolder(root, "good", "good.mod");
        File.WriteAllText(
            Path.Combine(goodDir, "mod.json"),
            """{ "modId": "good.mod", "dependencies": { "required": null, "optional": null }, "contentRoot": null }""");

        var badDir = ContentModTestHelper.CreateModFolder(root, "bad", "bad.mod");
        File.WriteAllText(
            Path.Combine(badDir, "mod.json"),
            """{ "modId": "bad.mod", "contentRoot": "../outside" }""");

        var stagingDir = ContentModTestHelper.CreateModFolder(root, "staging", "staging.mod");
        Directory.Move(stagingDir, stagingDir + ".staging");

        var scan = new ContentModDiscovery().Scan(root);

        Assert.That(scan.ValidMods.Select(static m => m.Manifest.ModId), Is.EqualTo(new[] { "good.mod" }));
        Assert.That(scan.ValidMods[0].Manifest.Dependencies.Required, Is.Empty);
        Assert.That(scan.ValidMods[0].Manifest.Dependencies.Optional, Is.Empty);
        Assert.That(scan.ValidMods[0].Manifest.ContentRoot, Is.EqualTo("content"));
        Assert.That(scan.SkippedMods, Has.Some.Matches<ModSkipEntry>(e =>
            e.ModId == "bad.mod" && e.Reason == ModSkipReason.InvalidManifest));
        Assert.That(scan.SkippedMods, Has.None.Matches<ModSkipEntry>(e => e.ModId == "staging.mod"));
    }

    #endregion

    #region Pipeline Rebuild

    [Test]
    public void Rebuild_merges_enabled_mods_and_reports_conflict()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        var baseDir = ContentModTestHelper.CreateModFolder(root, "base", "base.game");
        ContentModTestHelper.AddCard(baseDir, "strike");
        var addonDir = ContentModTestHelper.CreateModFolder(root, "addon", "addon.mod", required: ["base.game"]);
        ContentModTestHelper.AddCard(addonDir, "strike");

        var registry = new GameDefinitionRegistry();
        var pipeline = new ContentModPipeline(
            root, registry, new NullContentModLogger(), new NullContentModUserNotifier(),
            NullScriptRuntimeResetter.Instance, new ModScriptCatalog());
        var report = pipeline.Rebuild(["base.game", "addon.mod"]);

        Assert.That(registry.Contains(EContentCategory.Card, "strike"), Is.True);
        Assert.That(report.IdConflicts, Has.Count.EqualTo(1));
    }

    [Test]
    public void Rebuild_prewarms_valid_script_inside_rebuild_window()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        var baseDir = ContentModTestHelper.CreateModFolder(root, "base-game", "base.game");
        ContentModTestHelper.AddEffect(baseDir, "fx_demo",
            """{ "kind": "ExecuteScript", "scriptPath": "effects/demo.js", "scriptEntry": "execute" }""");
        ContentModTestHelper.AddScript(baseDir, "effects/demo.js",
            "export function execute(ctx) { return { proposedEffects: [] }; }");

        var registry = new GameDefinitionRegistry();
        var catalog = new ModScriptCatalog();
        using var runtime = new ModScriptRuntime(catalog, new NullModScriptLogger());
        var pipeline = new ContentModPipeline(
            root, registry, new NullContentModLogger(), new NullContentModUserNotifier(),
            runtime, catalog, null, new ModScriptPrewarmer(runtime, registry));

        var report = pipeline.Rebuild(["base.game"]);

        Assert.That(report.ScriptLoadErrors, Is.Empty,
            () => string.Join(", ", report.ScriptLoadErrors.Select(e => $"{e.ModId}/{e.ScriptPath}")));
    }

    [Test]
    public void Rebuild_cascades_load_failure_to_dependents_and_excludes_failed_mods_from_script_catalog()
    {
        using var root = new TempTestDirectory("kemo_mod_tests");
        var brokenDir = ContentModTestHelper.CreateModFolder(root, "broken", "broken.mod");
        Directory.CreateDirectory(Path.Combine(brokenDir, "content", "tables", "json"));
        File.WriteAllText(Path.Combine(brokenDir, "content", "tables", "json", "tbcard.json"), "{ broken");
        var dependentDir = ContentModTestHelper.CreateModFolder(root, "dependent", "dependent.mod", required: ["broken.mod"]);
        ContentModTestHelper.AddCard(dependentDir, "card.from_dependent");

        var registry = new GameDefinitionRegistry();
        var catalog = new ModScriptCatalog();
        var pipeline = new ContentModPipeline(
            root, registry, new NullContentModLogger(), new NullContentModUserNotifier(),
            NullScriptRuntimeResetter.Instance, catalog);

        var report = pipeline.Rebuild(["broken.mod", "dependent.mod"]);

        Assert.That(report.SkippedMods, Has.Some.Matches<ModSkipEntry>(e =>
            e.ModId == "broken.mod" && e.Reason == ModSkipReason.LoadFailed));
        Assert.That(report.SkippedMods, Has.Some.Matches<ModSkipEntry>(e =>
            e.ModId == "dependent.mod" && e.Reason == ModSkipReason.LoadFailed));
        Assert.That(registry.Contains(EContentCategory.Card, "card.from_dependent"), Is.False);
        Assert.That(catalog.TryGetFolderPath("broken.mod", out _), Is.False);
        Assert.That(catalog.TryGetFolderPath("dependent.mod", out _), Is.False);
    }

    #endregion

    #region Bootstrap

    [Test]
    public void EnsureDefaultModsCopied_copies_when_destination_missing()
    {
        using var root = new TempTestDirectory("kemo_bootstrap_tests");
        var bundled = Path.Combine(root, "bundled");
        var userMods = Path.Combine(root, "user-mods");
        ContentModTestHelper.CreateModFolder(bundled, "base-game", "base.game");

        ContentModBootstrap.EnsureDefaultModsCopied(userMods, bundled);

        Assert.That(File.Exists(Path.Combine(userMods, "base-game", "mod.json")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(userMods, "base-game.staging")), Is.False);
    }

    [Test]
    public void EnsureDefaultModsCopied_recopies_when_bundled_version_changes()
    {
        using var root = new TempTestDirectory("kemo_bootstrap_tests");
        var bundled = Path.Combine(root, "bundled");
        var userMods = Path.Combine(root, "user-mods");
        ContentModTestHelper.CreateModFolder(bundled, "base-game", "base.game", version: "1.0.0");

        ContentModBootstrap.EnsureDefaultModsCopied(userMods, bundled);

        var installedManifest = Path.Combine(userMods, "base-game", "mod.json");
        Assert.That(File.ReadAllText(installedManifest), Does.Contain("\"version\": \"1.0.0\""));

        File.WriteAllText(
            Path.Combine(bundled, "base-game", "mod.json"),
            File.ReadAllText(Path.Combine(bundled, "base-game", "mod.json")).Replace("1.0.0", "2.0.0"));

        ContentModBootstrap.EnsureDefaultModsCopied(userMods, bundled);

        Assert.That(File.ReadAllText(installedManifest), Does.Contain("\"version\": \"2.0.0\""));
    }

    [Test]
    public void EnsureDefaultModsCopied_force_refresh_recopies_without_version_change()
    {
        using var root = new TempTestDirectory("kemo_bootstrap_tests");
        var bundled = Path.Combine(root, "bundled");
        var userMods = Path.Combine(root, "user-mods");
        ContentModTestHelper.CreateModFolder(bundled, "base-game", "base.game", version: "1.0.0");
        ContentModBootstrap.EnsureDefaultModsCopied(userMods, bundled);

        File.WriteAllText(Path.Combine(bundled, "base-game", "content", "new-character.json"), "{}");
        ContentModBootstrap.EnsureDefaultModsCopied(userMods, bundled);
        Assert.That(File.Exists(Path.Combine(userMods, "base-game", "content", "new-character.json")), Is.False,
            "同版本默认跳过拷贝");

        ContentModBootstrap.EnsureDefaultModsCopied(userMods, bundled, forceRefresh: true);

        Assert.That(File.Exists(Path.Combine(userMods, "base-game", "content", "new-character.json")), Is.True,
            "调试构建的强制刷新必须重新拷贝");
        Assert.That(Directory.Exists(Path.Combine(userMods, "base-game.staging")), Is.False, "不留暂存目录");
    }

    #endregion
}
