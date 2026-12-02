using Noteriff.Core.Audio;

namespace Noteriff.App.Audio;

internal sealed class LayoutPreviewAudioInput : IAudioInput
{
    private static readonly AudioInputDevice Device = new("preview", "Layout preview");

    public IReadOnlyList<AudioInputDevice> GetDevices() => [Device];
    public AudioInputDevice GetDefaultDevice() => Device;
    public AudioInputFormat GetFormat(AudioInputDevice device) => new(48_000, 1);

    public Task<IAudioInputSession> StartAsync(AudioInputDevice device, int channelIndex, PitchSettings settings) =>
        Task.FromResult<IAudioInputSession>(new SilentSession());

    private sealed class SilentSession : IAudioInputSession
    {
        public AudioAnalysisFrame? LatestReading => null;
        public Exception? Failure => null;
        public bool TryReadObservation(out AudioObservation observation)
        {
            observation = default;
            return false;
        }

        public void UpdateSettings(PitchSettings settings) { }
        public void SetTarget(AudioTarget? target) { }
        public void ResetAnalysis() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
