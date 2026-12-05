using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using MeltySynth;
using Noteriff.App.Audio;
using Noteriff.App.Practice;
using Noteriff.Core.Audio;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.Browser;

internal sealed class BrowserAudioInput : IAudioInput
{
    public AudioInputDevice GetDefaultDevice() => new("browser-microphone", T("BrowserMicrophone"));
    public IReadOnlyList<AudioInputDevice> GetDevices() => [GetDefaultDevice()];
    public AudioInputFormat GetFormat(AudioInputDevice device) => new(48_000, 1);

    public async Task<IAudioInputSession> StartAsync(AudioInputDevice device, int channelIndex, PitchSettings settings)
    {
        var sampleRate = await BrowserAudio.StartCapture();
        if (sampleRate <= 0)
            throw new AudioDeviceUnavailableException(T("BrowserMicrophoneUnavailable"));
        return new Session(sampleRate, settings);
    }

    private sealed class Session(int sampleRate, PitchSettings settings) : IAudioInputSession
    {
        private readonly PitchAnalyzer _analyzer = new(sampleRate);
        private readonly Queue<AudioObservation> _observations = new();
        private PitchSettings _settings = settings;
        private AudioTarget? _target;
        private long _sequence;
        private int _generation;
        private bool _disposed;
        private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        public AudioAnalysisFrame? LatestReading { get; private set; }
        public Exception? Failure => !_disposed && !BrowserAudio.CaptureAlive()
            ? new AudioDeviceUnavailableException(T("BrowserMicrophoneUnavailable")) : null;

        public bool TryReadObservation(out AudioObservation observation)
        {
            if (_observations.TryDequeue(out observation))
                return true;
            if (_disposed)
                return false;

            var samples = BrowserAudio.ReadCapture();
            var firstSample = Now - samples.Length / (double)sampleRate;
            for (var index = 0; index < samples.Length; index++)
            {
                if (_analyzer.AddSample((float)samples[index], _settings, _target?.Chord, _target?.RingingNote, _target?.BendMidi, _target?.Harmonic) is not { } reading)
                    continue;

                LatestReading = reading;
                var capturedAt = firstSample + index / (double)sampleRate;
                double? attackAt = reading.SamplesSinceAttack is { } offset ? capturedAt - offset / (double)sampleRate : null;
                _observations.Enqueue(new AudioObservation(++_sequence, reading, capturedAt, _generation, attackAt));
            }
            return _observations.TryDequeue(out observation);
        }

        public void UpdateSettings(PitchSettings settings) => _settings = settings;
        public void SetTarget(AudioTarget? target) => _target = target;
        public void ResetAnalysis()
        {
            _generation++;
            _analyzer.Reset();
            _observations.Clear();
            LatestReading = null;
            BrowserAudio.ReadCapture();
        }

        public ValueTask DisposeAsync()
        {
            _disposed = true;
            BrowserAudio.StopCapture();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class BrowserNoteOutput : IReferenceNoteOutput
{
    private readonly HttpClient _http = new();
    private SoundFont? _soundFont;

    public double Position => BrowserAudio.ReferencePosition();

    public async Task PlayAsync(Func<int, SoundFont, NotePreview> createPreview, CancellationToken cancellation,
        Action<double> reportPosition)
    {
        try
        {
            var sampleRate = await BrowserAudio.StartSampleReference().WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            if (_soundFont is null)
            {
                var bytes = await _http.GetByteArrayAsync(BrowserAudio.SoundFontUrl(), cancellation);
                using var stream = new MemoryStream(bytes, writable: false);
                _soundFont = new SoundFont(stream);
            }

            var preview = createPreview(sampleRate, _soundFont);
            var samples = new float[sampleRate / 8];
            var ended = false;
            while (!ended || BrowserAudio.ReferenceBufferedSeconds() > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                for (var chunk = 0; chunk < 3 && !ended && BrowserAudio.ReferenceBufferedSeconds() < .35; chunk++)
                {
                    var count = preview.Read(samples.AsSpan());
                    ended = count < samples.Length;
                    if (count > 0)
                        BrowserAudio.QueueReference(MemoryMarshal.AsBytes(samples.AsSpan(0, count)));
                }

                reportPosition(Position);
                await Task.Delay(30, cancellation);
            }
        }
        finally
        {
            BrowserAudio.StopReference();
        }
    }
}

internal static partial class BrowserAudio
{
    [JSImport("captureAvailable", "noteriff")]
    internal static partial bool CaptureAvailable();

    [JSImport("startCapture", "noteriff")]
    internal static partial Task<int> StartCapture();

    [JSImport("captureAlive", "noteriff")]
    internal static partial bool CaptureAlive();

    [JSImport("readCapture", "noteriff")]
    [return: JSMarshalAs<JSType.Array<JSType.Number>>]
    internal static partial double[] ReadCapture();

    [JSImport("stopCapture", "noteriff")]
    internal static partial void StopCapture();

    [JSImport("startSampleReference", "noteriff")]
    internal static partial Task<int> StartSampleReference();

    [JSImport("soundFontUrl", "noteriff")]
    internal static partial string SoundFontUrl();

    [JSImport("queueReference", "noteriff")]
    internal static partial void QueueReference([JSMarshalAs<JSType.MemoryView>] Span<byte> pcm);

    [JSImport("referenceBufferedSeconds", "noteriff")]
    internal static partial double ReferenceBufferedSeconds();

    [JSImport("referencePosition", "noteriff")]
    internal static partial double ReferencePosition();

    [JSImport("stopReference", "noteriff")]
    internal static partial void StopReference();
}
