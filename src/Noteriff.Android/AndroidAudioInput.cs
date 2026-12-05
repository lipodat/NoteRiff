using System.Diagnostics;
using System.Threading.Channels;
using Android.Media;
using Noteriff.App.Audio;
using Noteriff.App.Practice;
using Noteriff.Core.Audio;
using static Noteriff.App.Localization.UiText;
using AudioEncoding = Android.Media.Encoding;

namespace Noteriff.Android;

internal sealed class AndroidAudioInput(Func<Task<bool>> requestMicrophone) : IAudioInput
{
    private const int SampleRate = 48_000;
    private const int PacketFrames = 512;

    public AudioInputDevice GetDefaultDevice() => new("android-microphone", T("SystemMicrophone"));
    public IReadOnlyList<AudioInputDevice> GetDevices() => [GetDefaultDevice()];
    public AudioInputFormat GetFormat(AudioInputDevice device) => new(SampleRate, 1);

    public async Task<IAudioInputSession> StartAsync(AudioInputDevice device, int channelIndex, PitchSettings settings)
    {
        if (!await requestMicrophone())
            throw new AudioDeviceUnavailableException(T("SystemMicrophoneUnavailable"));

        var minimum = AudioRecord.GetMinBufferSize(SampleRate, ChannelIn.Mono, AudioEncoding.Pcm16bit);
        if (minimum <= 0)
            throw new AudioDeviceUnavailableException(T("SystemMicrophoneUnavailable"));
        var recorder = new AudioRecord(AudioSource.VoiceRecognition, SampleRate, ChannelIn.Mono, AudioEncoding.Pcm16bit,
            Math.Max(minimum, PacketFrames * sizeof(short) * 3));
        try
        {
            if (recorder.State != State.Initialized)
                throw new AudioDeviceUnavailableException(T("SystemMicrophoneUnavailable"));
            recorder.StartRecording();
            if (recorder.RecordingState != RecordState.Recording)
                throw new AudioDeviceUnavailableException(T("SystemMicrophoneUnavailable"));
            return new Session(recorder, settings);
        }
        catch
        {
            recorder.Release();
            recorder.Dispose();
            throw;
        }
    }

    private sealed class Session : IAudioInputSession
    {
        private readonly AudioRecord _recorder;
        private readonly Task _worker;
        private readonly Channel<AudioObservation> _observations = Channel.CreateBounded<AudioObservation>(
            new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
        private readonly object _basicPitchGate = new();
        private BasicPitchStream? _basicPitch;
        private PitchSettings _settings;
        private AudioTarget? _target;
        private Exception? _failure;
        private int _generation;
        private int _disposed;

        internal Session(AudioRecord recorder, PitchSettings settings)
        {
            _recorder = recorder;
            _settings = settings;
            _worker = Task.Run(ReadMicrophone);
        }

        public AudioAnalysisFrame? LatestReading { get; private set; }
        public Exception? Failure => Volatile.Read(ref _failure);
        public Exception? BasicPitchFailure => Volatile.Read(ref _basicPitch)?.Failure;

        public bool EnableBasicPitch()
        {
            lock (_basicPitchGate)
            {
                if (Volatile.Read(ref _disposed) != 0)
                    return false;
                if (_basicPitch is null)
                    Volatile.Write(ref _basicPitch, new BasicPitchStream(SampleRate));
                return true;
            }
        }

        public bool TryReadBasicPitch(out BasicPitchFrame frame)
        {
            frame = default;
            return Volatile.Read(ref _basicPitch)?.TryRead(out frame) == true;
        }

        private void ReadMicrophone()
        {
            var analyzer = new PitchAnalyzer(SampleRate);
            var samples = new short[PacketFrames];
            var generation = 0;
            long sequence = 0;
            try
            {
                while (Volatile.Read(ref _disposed) == 0)
                {
                    var packetGeneration = Volatile.Read(ref _generation);
                    var count = _recorder.Read(samples, 0, samples.Length);
                    if (Volatile.Read(ref _disposed) != 0)
                        break;
                    if (count < 0)
                        throw new AudioDeviceUnavailableException(T("SystemMicrophoneUnavailable"));
                    if (packetGeneration != Volatile.Read(ref _generation))
                        continue;
                    var basicPitch = Volatile.Read(ref _basicPitch);
                    if (generation != packetGeneration)
                    {
                        analyzer.Reset();
                        basicPitch?.Reset();
                        generation = packetGeneration;
                    }

                    var firstSample = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - count / (double)SampleRate;
                    var settings = Volatile.Read(ref _settings);
                    var target = Volatile.Read(ref _target);
                    for (var index = 0; index < count; index++)
                    {
                        var sample = samples[index] / 32768f;
                        var capturedAt = firstSample + index / (double)SampleRate;
                        basicPitch?.Add(sample, capturedAt);
                        if (analyzer.AddSample(sample, settings, target?.Chord, target?.RingingNote, target?.BendMidi, target?.Harmonic) is not { } reading)
                            continue;
                        double? attackAt = reading.SamplesSinceAttack is { } offset ? capturedAt - offset / (double)SampleRate : null;
                        _observations.Writer.TryWrite(new(++sequence, reading, capturedAt, generation, attackAt));
                    }
                }
            }
            catch (Exception error)
            {
                if (Volatile.Read(ref _disposed) == 0)
                    Volatile.Write(ref _failure, error);
            }
        }

        public bool TryReadObservation(out AudioObservation observation)
        {
            while (_observations.Reader.TryRead(out observation))
            {
                if (observation.Generation != Volatile.Read(ref _generation))
                    continue;
                LatestReading = observation.Reading;
                return true;
            }
            return false;
        }

        public void UpdateSettings(PitchSettings settings) => Volatile.Write(ref _settings, settings);
        public void SetTarget(AudioTarget? target) => Volatile.Write(ref _target, target);

        public void ResetAnalysis()
        {
            Interlocked.Increment(ref _generation);
            LatestReading = null;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            try
            {
                _recorder.Stop();
                await _worker;
            }
            finally
            {
                _recorder.Release();
                _recorder.Dispose();
                BasicPitchStream? basicPitch;
                lock (_basicPitchGate)
                    basicPitch = _basicPitch;
                if (basicPitch is not null)
                    await basicPitch.DisposeAsync();
            }
        }
    }
}
