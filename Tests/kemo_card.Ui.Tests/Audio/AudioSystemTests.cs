using KemoCard.Frame.Audio;
using KemoCard.Domain.Audio;
using NUnit.Framework;

namespace KemoCard.Ui.Tests;

[TestFixture]
[NonParallelizable]
public sealed class AudioSystemTests
{
    [TearDown]
    public void TearDown()
    {
        Sound.Configure(NullSoundService.Instance);
    }

    #region MuteFlagBits

    [Test]
    public void Set_and_IsMuted_round_trip()
    {
        var flag = 0;
        flag = MuteFlagBits.WithMuted(flag, SoundBus.Master, true);
        flag = MuteFlagBits.WithMuted(flag, SoundBus.Sfx, true);
        Assert.That(MuteFlagBits.IsMuted(flag, SoundBus.Master), Is.True);
        Assert.That(MuteFlagBits.IsMuted(flag, SoundBus.Sound), Is.False);
        Assert.That(MuteFlagBits.IsMuted(flag, SoundBus.Sfx), Is.True);
        Assert.That(flag, Is.EqualTo((1 << SoundBus.Master) | (1 << SoundBus.Sfx)));
    }

    [Test]
    public void WithMuted_false_clears_bit()
    {
        var flag = MuteFlagBits.WithMuted(0, SoundBus.Sound, true);
        flag = MuteFlagBits.WithMuted(flag, SoundBus.Sound, false);
        Assert.That(flag, Is.EqualTo(0));
    }

    [Test]
    public void Bus_index_out_of_range_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MuteFlagBits.IsMuted(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => MuteFlagBits.IsMuted(0, 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => MuteFlagBits.WithMuted(0, -1, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => MuteFlagBits.WithMuted(0, 32, true));
        Assert.That(MuteFlagBits.WithMuted(0, 31, true), Is.EqualTo(int.MinValue));
        Assert.That(MuteFlagBits.WithMuted(int.MinValue, 31, false), Is.EqualTo(0));
    }

    #endregion

    #region AudioSettingsLoader

    [Test]
    public void Apply_uses_defaults_when_keys_missing()
    {
        var recording = new RecordingSoundService();
        AudioSettingsLoader.Apply(recording, new Dictionary<string, string>());

        Assert.That(recording.Calls, Is.EqualTo(new[]
        {
            $"SetBusVolumePercent:{SoundBus.Master}:100",
            $"SetBusVolumePercent:{SoundBus.Sound}:100",
            $"SetBusVolumePercent:{SoundBus.Sfx}:100",
            "SetMuteFlag:0",
        }));
    }

    [Test]
    public void Apply_reads_valid_values()
    {
        var recording = new RecordingSoundService();
        AudioSettingsLoader.Apply(recording, new Dictionary<string, string>
        {
            [AudioSettingKeys.MasterVolume] = "80",
            [AudioSettingKeys.SoundVolume] = "60",
            [AudioSettingKeys.SfxVolume] = "40",
            [AudioSettingKeys.MuteFlag] = "5",
        });

        Assert.That(recording.Calls, Is.EqualTo(new[]
        {
            $"SetBusVolumePercent:{SoundBus.Master}:80",
            $"SetBusVolumePercent:{SoundBus.Sound}:60",
            $"SetBusVolumePercent:{SoundBus.Sfx}:40",
            "SetMuteFlag:5",
        }));
    }

    [Test]
    public void Apply_falls_back_on_invalid_numbers()
    {
        var recording = new RecordingSoundService();
        AudioSettingsLoader.Apply(recording, new Dictionary<string, string>
        {
            [AudioSettingKeys.MasterVolume] = "nope",
            [AudioSettingKeys.SoundVolume] = "",
            [AudioSettingKeys.SfxVolume] = "999",
            [AudioSettingKeys.MuteFlag] = "x",
        });

        Assert.That(recording.Calls, Is.EqualTo(new[]
        {
            $"SetBusVolumePercent:{SoundBus.Master}:100",
            $"SetBusVolumePercent:{SoundBus.Sound}:100",
            $"SetBusVolumePercent:{SoundBus.Sfx}:999",
            "SetMuteFlag:0",
        }));
    }

    [Test]
    public void Apply_parses_numbers_with_invariant_culture()
    {
        var recording = new RecordingSoundService();
        AudioSettingsLoader.Apply(recording, new Dictionary<string, string>
        {
            [AudioSettingKeys.MasterVolume] = " 80 ",
        });

        Assert.That(recording.Calls[0], Is.EqualTo($"SetBusVolumePercent:{SoundBus.Master}:80"));
    }

    #endregion

    #region Sound Facade

    [Test]
    public void Configure_forwards_calls_to_implementation()
    {
        var recording = new RecordingSoundService();
        Sound.Configure(recording);

        Sound.PlayBgm("res://a.ogg");
        Sound.StopBgm();
        Sound.PlayAmbient("res://b.ogg");
        Sound.StopAmbient();
        Sound.PlaySfx("res://c.ogg");
        Sound.SetBusVolumePercent(SoundBus.Master, 80);
        _ = Sound.GetBusVolumePercent(SoundBus.Sound);
        Sound.SetMuteFlag(1);
        _ = Sound.GetMuteFlag();
        Sound.ClearCache();

        Assert.That(recording.Calls, Is.EqualTo(new[]
        {
            "PlayBgm:res://a.ogg",
            "StopBgm",
            "PlayAmbient:res://b.ogg",
            "StopAmbient",
            "PlaySfx:res://c.ogg",
            "SetBusVolumePercent:0:80",
            "GetBusVolumePercent:1",
            "SetMuteFlag:1",
            "GetMuteFlag",
            "ClearCache",
        }));
    }

    [Test]
    public void Without_configure_does_not_throw()
    {
        Sound.Configure(NullSoundService.Instance);
        Assert.DoesNotThrow(() =>
        {
            Sound.PlayBgm("res://x.ogg");
            Sound.PlayAmbient("res://x.ogg");
            Sound.PlaySfx("res://x.ogg");
            Sound.SetBusVolumePercent(0, 50);
            _ = Sound.GetBusVolumePercent(0);
            Sound.SetMuteFlag(0);
            _ = Sound.GetMuteFlag();
            Sound.ClearCache();
        });
    }

    [Test]
    public void Configure_null_throws()
    {
        Assert.Throws<ArgumentNullException>(() => Sound.Configure(null!));
    }

    [Test]
    public void ResetIfCurrent_resets_only_matching_instance()
    {
        var first = new RecordingSoundService();
        var second = new RecordingSoundService();
        Sound.Configure(first);

        Sound.ResetIfCurrent(second);
        Sound.PlayBgm("res://still_first.ogg");
        Assert.That(first.Calls, Is.EqualTo(new[] { "PlayBgm:res://still_first.ogg" }));

        Sound.ResetIfCurrent(first);
        Sound.PlayBgm("res://ignored.ogg");
        Assert.That(first.Calls, Has.Count.EqualTo(1));
    }

    #endregion
}