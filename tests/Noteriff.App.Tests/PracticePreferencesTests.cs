using Noteriff.App.Audio;
using Noteriff.App.Practice;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.App.Tests;

public sealed class PracticePreferencesTests
{
    [Fact]
    public void InputLatencyFollowsTheActualDeviceAndChannelAcrossRestarts()
    {
        var input = new TestInput();
        var directory = Directory.CreateTempSubdirectory("NoteriffTests");
        var path = Path.Combine(directory.FullName, "settings.json");
        try
        {
            new PracticePreferences { AudioDeviceId = input.Nux.Id, AudioChannel = 1 }
                .WithInputLatency(input.Nux, 1, 38)
                .WithInputLatency(input.Default, 1, 71)
                .Save(path);

            var loaded = PracticePreferences.Load(path);
            Assert.Equal(38, loaded.ResolveAudio(input).InputLatencyMs);
            Assert.Equal(0, (loaded with { AudioChannel = 0 }).ResolveAudio(input).InputLatencyMs);
            Assert.Equal(71, (loaded with { AudioDeviceId = null }).ResolveAudio(input).InputLatencyMs);
            Assert.Equal(0, loaded.WithInputLatency(input.Nux, 1, 0).ResolveAudio(input).InputLatencyMs);
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [Fact]
    public void RemembersExplicitInputAndSettingsAfterReload()
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffTests");
        var path = Path.Combine(directory.FullName, "settings.json");
        var input = new TestInput();
        try
        {
            var defaults = PracticePreferences.Load(path);
            Assert.True(defaults.NormalizeHalfStepDown);
            Assert.True(defaults.UseBasicPitch);
            Assert.Equal("en", defaults.Language);
            Assert.Equal(input.Default, defaults.ResolveAudio(input).Device);

            var preferences = defaults with
            {
                Language = "uk",
                TuningPresetId = "drop-d",
                AudioDeviceId = input.Nux.Id,
                AudioChannel = 1,
                NormalizeHalfStepDown = false,
                PitchSettings = new PitchSettings(-48, 0.9),
                CentsTolerance = 42,
                UseBasicPitch = false
            };
            preferences.Save(path);

            var loaded = PracticePreferences.Load(path);
            Assert.Equal(preferences, loaded);
            var setup = loaded.ResolveAudio(input);
            Assert.Equal(input.Nux, setup.Device);
            Assert.Equal(1, setup.ChannelIndex);
            Assert.False(setup.UseBasicPitch);
            Assert.Throws<AudioDeviceUnavailableException>(() => (loaded with { AudioDeviceId = "missing" }).ResolveAudio(input));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [Fact]
    public void DropDAdjustsFretsAndPreservesTheWrittenPitch()
    {
        var note = new TabNote(0, 6, 0, 1) { LeftHandFinger = 1, IsPalmMuted = true };
        var track = new TablatureTrack("Standard", 1, [note, new TabNote(1, 5, 0, 1)]);
        var preferences = new PracticePreferences { TuningPresetId = "drop-d" };

        var adapted = Assert.IsType<TablatureTrack>(preferences.ResolveTrack(track));

        Assert.Equal(38, preferences.ResolveTunerPitches(track)[5]);
        Assert.Equal("D2", adapted.StringLabel(6));
        Assert.Equal(2, adapted.Notes[0].Fret);
        Assert.Equal(0, adapted.Notes[1].Fret);
        Assert.Equal(track.MidiPitch(note), adapted.MidiPitch(adapted.Notes[0]));
        Assert.True(adapted.Notes[0].IsPalmMuted);
        Assert.Null(adapted.Notes[0].LeftHandFinger);
        Assert.Same(track.Tempo, adapted.Tempo);
    }

    [Fact]
    public void NativeDropDStaysPlayableAndAnUnavailableLowNoteFailsAdaptation()
    {
        var track = new TablatureTrack("Drop D", [0, 4], [64, 59, 55, 50, 45, 38], [new TabNote(0, 6, 0, 1)]);

        Assert.Same(track, new PracticePreferences().ResolveTrack(track));
        Assert.Same(track, new PracticePreferences { TuningPresetId = "drop-d" }.ResolveTrack(track));
        Assert.Null(new PracticePreferences { TuningPresetId = "standard" }.ResolveTrack(track));
    }

    private sealed class TestInput : IAudioInput
    {
        internal AudioInputDevice Default { get; } = new("default", "Microphone");
        internal AudioInputDevice Nux { get; } = new("nux", "Line (NUX Audio)");
        public IReadOnlyList<AudioInputDevice> GetDevices() => [Default, Nux];
        public AudioInputDevice GetDefaultDevice() => Default;
        public AudioInputFormat GetFormat(AudioInputDevice device) => new(48000, 2);
        public Task<IAudioInputSession> StartAsync(AudioInputDevice device, int channelIndex, PitchSettings settings)
            => throw new NotSupportedException();
    }
}
