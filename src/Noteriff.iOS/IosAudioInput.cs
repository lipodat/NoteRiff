using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using AVFoundation;
using Noteriff.App.Audio;
using Noteriff.App.Practice;
using Noteriff.Core.Audio;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.iOS;

internal sealed class IosAudioInput(IosAudioSession audioSession) : IAudioInput
{
    public AudioInputDevice GetDefaultDevice() => new("ios-microphone", T("SystemMicrophone"));
    public IReadOnlyList<AudioInputDevice> GetDevices() => [GetDefaultDevice()];
    public AudioInputFormat GetFormat(AudioInputDevice device) => new(48_000, 1);

    public async Task<IAudioInputSession> StartAsync(AudioInputDevice device, int channelIndex, PitchSettings settings)
    {
        var permission = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        AVAudioApplication.RequestRecordPermission(permission.SetResult);
        if (!await permission.Task)
            throw new AudioDeviceUnavailableException(T("SystemMicrophoneUnavailable"));

        audioSession.Acquire(recording: true);
        var engine = new AVAudioEngine();
        try
        {
            var input = engine.InputNode;
            using var format = input.GetBusOutputFormat(0);
            if (format.SampleRate <= 0 || format.ChannelCount == 0)
                throw new AudioDeviceUnavailableException(T("SystemMicrophoneUnavailable"));

            var session = new Session(engine, input, (int)format.SampleRate, settings, audioSession);
            // This overload also works with the Xcode 26.6 SDK.
#pragma warning disable CA1422
            input.InstallTapOnBus(0, 512, format, session.Capture);
#pragma warning restore CA1422
            engine.Prepare();
            if (!engine.StartAndReturnError(out var error))
                throw new InvalidOperationException(error?.LocalizedDescription ?? "Could not start recording.");
            session.StartAnalysis();
            return session;
        }
        catch
        {
            engine.Dispose();
            audioSession.Release();
            throw;
        }
    }

    private sealed class Session(AVAudioEngine engine, AVAudioInputNode input, int sampleRate, PitchSettings settings,
        IosAudioSession audioSession) : IAudioInputSession
    {
        private readonly record struct Packet(float[] Samples, double FirstSampleTime, long? SamplePosition, int Generation);
        private readonly Channel<Packet> _packets = Channel.CreateBounded<Packet>(
            new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
        private readonly Channel<AudioObservation> _observations = Channel.CreateBounded<AudioObservation>(
            new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });
        private readonly PitchAnalyzer _analyzer = new(sampleRate);
        private PitchSettings _settings = settings;
        private AudioTarget? _target;
        private Task _worker = Task.CompletedTask;
        private int _generation;
        private long _sequence;
        private Exception? _failure;
        private bool _disposed;

        public AudioAnalysisFrame? LatestReading { get; private set; }
        public Exception? Failure => Volatile.Read(ref _failure) ?? (!_disposed && !engine.Running
            ? new AudioDeviceUnavailableException(T("SystemMicrophoneUnavailable")) : null);

        internal void Capture(AVAudioPcmBuffer buffer, AVAudioTime time)
        {
            var length = (int)buffer.FrameLength;
            if (length == 0 || buffer.FloatChannelData == IntPtr.Zero)
                return;
            var generation = Volatile.Read(ref _generation);
            var firstSample = time.HostTimeValid ? AVAudioTime.SecondsForHostTime(time.HostTime)
                : Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - length / (double)sampleRate;
            var samples = new float[length];
            Marshal.Copy(Marshal.ReadIntPtr(buffer.FloatChannelData), samples, 0, length);
            _packets.Writer.TryWrite(new(samples, firstSample, time.SampleTimeValid ? time.SampleTime : null, generation));
        }

        internal void StartAnalysis() => _worker = Task.Run(AnalyzeAsync);

        private async Task AnalyzeAsync()
        {
            var generation = -1;
            long? nextPosition = null;
            try
            {
                await foreach (var packet in _packets.Reader.ReadAllAsync())
                {
                    if (packet.Generation != Volatile.Read(ref _generation))
                        continue;
                    var gap = generation == packet.Generation && nextPosition is not null && nextPosition != packet.SamplePosition;
                    if (generation != packet.Generation || gap)
                    {
                        _analyzer.Reset();
                        generation = packet.Generation;
                    }
                    if (gap)
                        _observations.Writer.TryWrite(new(++_sequence, null, packet.FirstSampleTime, generation, CaptureGap: true));
                    nextPosition = packet.SamplePosition + packet.Samples.Length;
                    var currentSettings = Volatile.Read(ref _settings);
                    var target = Volatile.Read(ref _target);
                    for (var index = 0; index < packet.Samples.Length; index++)
                    {
                        if (_analyzer.AddSample(packet.Samples[index], currentSettings, target?.Chord, target?.RingingNote, target?.BendMidi, target?.Harmonic) is not { } reading)
                            continue;
                        var capturedAt = packet.FirstSampleTime + index / (double)sampleRate;
                        double? attackAt = reading.SamplesSinceAttack is { } offset ? capturedAt - offset / (double)sampleRate : null;
                        _observations.Writer.TryWrite(new(++_sequence, reading, capturedAt, generation, attackAt));
                    }
                }
            }
            catch (Exception error)
            {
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
            if (_disposed)
                return;
            _disposed = true;
            engine.Stop();
            input.RemoveTapOnBus(0);
            _packets.Writer.TryComplete();
            await _worker;
            engine.Dispose();
            audioSession.Release();
        }
    }
}
