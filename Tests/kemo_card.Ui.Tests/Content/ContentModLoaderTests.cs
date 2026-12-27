using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
public sealed class ContentModLoaderTests
{
    [Test]
    public void Load_collects_card_ids_from_luban_table_rows()
    {
        var root = NewRoot();
        var modDir = ContentModTestHelper.CreateModFolder(root, "base", "base.game");
        ContentModTestHelper.AddCard(modDir, "strike");

        var bundle = LoadSingle(root);

        Assert.That(bundle.Definitions.Cards.ContainsKey("strike"), Is.True);
        Assert.That(bundle.Definitions.Cards["strike"].Id, Is.EqualTo("strike"));
    }

    [Test]
    public void Load_allows_partial_tables_and_treats_missing_tables_as_empty()
    {
        var root = NewRoot();
        var modDir = ContentModTestHelper.CreateModFolder(root, "base", "base.game");
        ContentModTestHelper.AddCard(modDir, "strike");

        var bundle = LoadSingle(root);

        Assert.That(bundle.Definitions.Cards, Has.Count.EqualTo(1));
        Assert.That(bundle.Definitions.Effects, Is.Empty);
        Assert.That(bundle.Definitions.Stories, Is.Empty);
    }

    [Test]
    public void Load_reads_dev_json_and_release_binary_tables_identically()
    {
        var json = Combat.BaseGameContent.Load(ContentDataFormat.Json);
        var binary = Combat.BaseGameContent.Load(ContentDataFormat.Binary);

        Assert.That(binary.Cards.Keys, Is.EquivalentTo(json.Cards.Keys));
        Assert.That(binary.Skills.Keys, Is.EquivalentTo(json.Skills.Keys));
        Assert.That(binary.Buffs.Keys, Is.EquivalentTo(json.Buffs.Keys));
        Assert.That(binary.Effects.Keys, Is.EquivalentTo(json.Effects.Keys));
        Assert.That(binary.Characters.Keys, Is.EquivalentTo(json.Characters.Keys));
        Assert.That(binary.Stories.Keys, Is.EquivalentTo(json.Stories.Keys));

        Assert.That(binary.Cards["alpha_centauri_binary_resonance"].SkillRefs[0].SkillId,
            Is.EqualTo(json.Cards["alpha_centauri_binary_resonance"].SkillRefs[0].SkillId));
        Assert.That(binary.Effects["ac_active_heal"].Params, Is.Not.Null);
        Assert.That(binary.Effects["ac_active_heal"].Params!.Count,
            Is.EqualTo(json.Effects["ac_active_heal"].Params!.Count));
        Assert.That(binary.OrbTypes, Has.Count.EqualTo(json.OrbTypes.Count));
    }

    [Test]
    public void Load_reports_table_path_when_table_json_is_invalid()
    {
        var root = NewRoot();
        var modDir = ContentModTestHelper.CreateModFolder(root, "base", "base.game");
        var dir = Path.Combine(modDir, "content", "tables", "json");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "tbcard.json"), "{ broken");

        var ex = Assert.Throws<ContentModLoadException>(() => LoadSingle(root));

        Assert.That(ex!.Message, Does.Contain("tbcard.json"));
        Assert.That(ex.ModId, Is.EqualTo("base.game"));
    }

    [Test]
    public void Load_treats_missing_tables_folder_as_empty_content()
    {
        var root = NewRoot();
        var modDir = ContentModTestHelper.CreateModFolder(root, "base", "base.game");
        Directory.Delete(Path.Combine(modDir, "content", "tables"), recursive: true);

        var bundle = LoadSingle(root);

        Assert.That(bundle.Definitions.Cards, Is.Empty);
        Assert.That(bundle.Definitions.Characters, Is.Empty);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), "kemo_mod_tests", Guid.NewGuid().ToString("N"));

    private static ModContentBundle LoadSingle(string root)
    {
        var discovery = new ContentModDiscovery();
        var entry = discovery.Scan(root).ValidMods[0];
        return ContentModLoader.Load(entry);
    }
}
