using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Scripting;
using KemoCard.Domain.Scripting;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class ModScriptCatalogTests
{
    [Test]
    public void TryGetContentRootPath_combines_folder_and_content_root()
    {
        using var root = new TempTestDirectory("kemo_catalog_tests");
        var modDir = Path.Combine(root, "base-game");
        Directory.CreateDirectory(modDir);

        var catalog = new ModScriptCatalog();
        catalog.Rebuild(
        [
            new DiscoveredModEntry(
                modDir,
                new ContentModManifestDto { ModId = "base.game", ContentRoot = "content" }),
        ]);

        Assert.That(catalog.TryGetFolderPath("base.game", out var folder), Is.True);
        Assert.That(folder, Is.EqualTo(modDir));

        Assert.That(catalog.TryGetContentRootPath("base.game", out var contentRoot), Is.True);
        Assert.That(Path.GetFullPath(contentRoot), Is.EqualTo(Path.GetFullPath(Path.Combine(modDir, "content"))));
    }

    [Test]
    public void TryGetContentRootPath_unknown_mod_returns_false()
    {
        var catalog = new ModScriptCatalog();
        Assert.That(catalog.TryGetContentRootPath("missing", out _), Is.False);
    }

    [Test]
    public void TryGetDisplayNameKey_returns_manifest_display_name()
    {
        var catalog = new ModScriptCatalog();
        catalog.Rebuild(
        [
            new DiscoveredModEntry(
                Path.Combine(Path.GetTempPath(), "unused"),
                new ContentModManifestDto
                {
                    ModId = "base.game",
                    DisplayName = "MOD_BASE_GAME_DISPLAY_NAME",
                    ContentRoot = "content",
                }),
        ]);

        Assert.That(catalog.TryGetDisplayNameKey("base.game", out var key), Is.True);
        Assert.That(key, Is.EqualTo("MOD_BASE_GAME_DISPLAY_NAME"));
    }

    [Test]
    public void TryGetDisplayNameKey_unknown_returns_false()
    {
        var catalog = new ModScriptCatalog();
        Assert.That(catalog.TryGetDisplayNameKey("missing", out _), Is.False);
    }

    [Test]
    public void Null_mod_id_queries_return_false()
    {
        var catalog = new ModScriptCatalog();

        Assert.That(catalog.TryGetFolderPath(null, out _), Is.False);
        Assert.That(catalog.TryGetContentRootPath(null, out _), Is.False);
        Assert.That(catalog.TryGetDisplayNameKey(null, out _), Is.False);
    }

    [Test]
    public void Collect_includes_story_scripts()
    {
        var registry = new GameDefinitionRegistry();
        registry.Rebuild(
        [
            new ModContentBundle("base.game", ModDefinitionsBundle.Empty with
            {
                Stories = new Dictionary<string, StoryDto>(StringComparer.Ordinal)
                {
                    ["story_x"] = new StoryDto { Id = "story_x", ScriptPath = "stories/x.js" },
                },
            }),
        ], out _);

        var paths = ModScriptPathCollector.Collect(registry);

        Assert.That(paths, Does.Contain(("base.game", "stories/x.js")));
    }
}
