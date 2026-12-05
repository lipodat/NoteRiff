using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.App.Audio;

internal sealed record AudioInputDevice(string Id, string Name)
{
    public override string ToString() => Name;
}

internal readonly record struct AudioInputFormat(int SampleRate, int ChannelCount);
internal sealed record AudioPracticeSetup(AudioInputDevice Device, int ChannelIndex, PitchSettings Settings, double CentsTolerance,
    int InputLatencyMs = 0, bool RecordDiagnosticAudio = false, bool UseBasicPitch = false);
internal readonly record struct AudioObservation(long Sequence, AudioAnalysisFrame? Reading, double CapturedAt,
    int Generation, double? AttackAt = null, bool CaptureGap = false);
internal sealed record AudioTarget(ChordTarget? Chord, RingingNoteTarget? RingingNote, long? BendMidi = null,
    HarmonicTarget? Harmonic = null);

internal interface IAudioInput
{
    IReadOnlyList<AudioInputDevice> GetDevices();
    AudioInputDevice? GetDefaultDevice();
    AudioInputFormat GetFormat(AudioInputDevice device);
    Task<IAudioInputSession> StartAsync(AudioInputDevice device, int channelIndex, PitchSettings settings);
}

internal interface IAudioInputSession : IAsyncDisposable
{
    AudioAnalysisFrame? LatestReading { get; }
    Exception? Failure { get; }
    bool TryReadObservation(out AudioObservation observation);
    void UpdateSettings(PitchSettings settings);
    void SetTarget(AudioTarget? target);
    void SuppressMetronome() { }
    void EnableDiagnosticAudio() { }
    Task SaveDiagnosticAudioAsync(string path) => Task.CompletedTask;
    bool EnableBasicPitch() => false;
    LatencyCapture? BeginLatencyCapture() => null;
    Exception? BasicPitchFailure => null;
    bool TryReadBasicPitch(out BasicPitchFrame frame)
    {
        frame = default;
        return false;
    }
    void ResetAnalysis();
}
