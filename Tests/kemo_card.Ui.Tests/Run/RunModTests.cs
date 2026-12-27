using System.Text.Json;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Run;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

[TestFixture]
public sealed class RunModTests
{
    [Test]
    public void ToDto_round_trips_shared_data()
    {
        var mod = new RunMod { RunId = "r1", RunSeed = 42, CurrentRing = 2 };
        var dto = mod.ToDto();

        Assert.That(dto.RunId, Is.EqualTo("r1"));
        Assert.That(dto.RunSeed, Is.EqualTo(42));
        Assert.That(dto.CurrentRing, Is.EqualTo(2));
        Assert.That(dto.Phase, Is.EqualTo(ERunPhase.Event));
    }

    [Test]
    public void ToDto_and_RestoreFrom_preserves_all_run_state()
    {
        var mod = new RunMod { SharedGold = 999 };
        var character = new CharacterInstance(new CharacterDto { Id = "hero", Cards = ["c1", "c2"] }, "inst-1");
        character.TryAddStars(1);
        mod.AddToCharacterPool(character);
        mod.AddCard("card.a", ERole.Attack);
        mod.AddCard("card.b", ERole.Support);
        mod.PlayerStates[0].AddModifier(new RunModifierDto { ModifierId = "atk_up", Value = 5f, Source = "event.1" });

        var dto = mod.ToDto();
        var restored = new RunMod();
        restored.RestoreFrom(dto);

        Assert.That(restored.CharacterPool, Has.Count.EqualTo(1));
        var restoredCharacter = restored.CharacterPool[0];
        Assert.That(restoredCharacter.Stars, Is.EqualTo(1));
        Assert.That(restoredCharacter.InstanceId, Is.EqualTo("inst-1"));
        Assert.That(restoredCharacter.StarterCardIds, Is.EqualTo(new[] { "c1", "c2" }));
        Assert.That(restored.GetRoleCardPool(ERole.Attack), Is.EqualTo(new[] { "card.a" }));
        Assert.That(restored.GetRoleCardPool(ERole.Support), Is.EqualTo(new[] { "card.b" }));
        Assert.That(restored.CardCollection, Is.EquivalentTo(new[] { "card.a", "card.b" }));
        Assert.That(restored.PlayerStates[0].Modifiers, Has.Count.EqualTo(1));
        Assert.That(restored.PlayerStates[0].Modifiers[0].ModifierId, Is.EqualTo("atk_up"));
        Assert.That(restored.SharedGold, Is.EqualTo(999));
    }

    [Test]
    public void ActiveParty_is_computed_from_player_states()
    {
        var mod = new RunMod();
        var characters = new List<CharacterInstance>
        {
            new(new CharacterDto { Id = "c0", Cards = [] }),
            new(new CharacterDto { Id = "c1", Cards = [] }),
            new(new CharacterDto { Id = "c2", Cards = [] }),
            new(new CharacterDto { Id = "c3", Cards = [] }),
        };
        foreach (var c in characters)
            mod.AddToCharacterPool(c);
        for (var i = 0; i < RunConstants.SlotCount; i++)
            mod.PlayerStates[i].SetActiveCharacter(characters[i]);

        var party = mod.ActiveParty;

        Assert.That(party, Has.Length.EqualTo(RunConstants.SlotCount));
        Assert.That(party[0], Is.SameAs(characters[0]));
        Assert.That(party[^1], Is.SameAs(characters[RunConstants.SlotCount - 1]));
    }

    [Test]
    public void ValidateParty_requires_at_least_one_deployed_character()
    {
        var mod = new RunMod();
        Assert.That(mod.ValidateParty(), Is.False);

        mod.PlayerStates[1].SetActiveCharacter(new CharacterInstance());

        Assert.That(mod.ValidateParty(), Is.True);
    }

    [Test]
    public void ToDto_preserves_created_at_across_saves()
    {
        var created = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        var mod = new RunMod { RunId = "r-created", CreatedAt = created };

        Assert.That(mod.ToDto().CreatedAt, Is.EqualTo(created));

        var restored = new RunMod();
        restored.RestoreFrom(mod.ToDto());
        Assert.That(restored.CreatedAt, Is.EqualTo(created));
        Assert.That(restored.ToDto().CreatedAt, Is.EqualTo(created));
    }

    [Test]
    public void RestoreFrom_clears_extra_slots_and_unwraps_deserialized_event_flags()
    {
        var flags = JsonSerializer.Deserialize<Dictionary<string, object>>(
            """{"flag":"true","count":3}""")!;
        var dto = new RunDto
        {
            RunId = "r-flags",
            PlayerStates =
            [
                new PlayerRunStateDto { EventFlags = flags },
            ],
        };

        var mod = new RunMod();
        mod.PlayerStates[1].SetActiveCharacter(new CharacterInstance(new CharacterDto { Id = "hero" }, "old"));
        mod.PlayerStates[2].AddModifier(new RunModifierDto { ModifierId = "stale" });
        mod.RestoreFrom(dto);

        Assert.That(mod.PlayerStates[1].ActiveCharacter, Is.Null);
        Assert.That(mod.PlayerStates[2].Modifiers, Is.Empty);
        Assert.That(mod.PlayerStates[0].GetEventFlag<string>("flag"), Is.EqualTo("true"));
        Assert.That(mod.PlayerStates[0].GetEventFlag<bool>("flag"), Is.False, "字符串 \"true\" 不是布尔 true");
        var boolFlags = JsonSerializer.Deserialize<Dictionary<string, object>>("""{"enabled":true}""")!;
        mod.RestoreFrom(dto with
        {
            PlayerStates =
            [
                new PlayerRunStateDto { EventFlags = boolFlags },
            ],
        });
        Assert.That(mod.PlayerStates[0].GetEventFlag<bool>("enabled"), Is.True);
    }

    [Test]
    public void CanUseCard_uses_card_collection()
    {
        var mod = new RunMod();
        mod.AddCard("card.x", ERole.Attack);
        mod.AddCard("card.y", ERole.Support);

        Assert.That(mod.CanUseCard("card.x"), Is.True);
        Assert.That(mod.CanUseCard("card.y"), Is.True);
        Assert.That(mod.CanUseCard("card.z"), Is.False);
    }
}