using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Noteriff.Core.Audio;

namespace Noteriff.App.Audio;

[SupportedOSPlatform("windows")]
internal sealed class WasapiInputSession : IAudioInputSession
{
    private readonly record struct AudioPacket(byte[] Buffer, int Length, long Position, AudioClientBufferFlags Flags,
        int Generation, double FirstSampleTime, bool HasCaptureTimestamp);
    private sealed record Snapshot(AudioAnalysisFrame Reading);
    private delegate float ReadSample(ReadOnlySpan<byte> sample);

    private readonly MMDevice _endpoint;
    private readonly WasapiRecorder _recorder;
    private readonly PitchAnalyzer _analyzer;
    private readonly MetronomeNotch _metronomeNotch;
    private readonly int _frameSize;
    private readonly int _sampleRate;
    private readonly int _channelOffset;
    private readonly ReadSample _readSample;
    private readonly Channel<AudioPacket> _packets;
    private readonly Channel<AudioObservation> _observations = Channel.CreateBounded<AudioObservation>(
        new BoundedChannelOptions(12) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task _worker;
    private PitchSettings _settings;
    private Snapshot? _snapshot;
    private Exception? _failure;
    private long _observationSequence;
    private int _generation;
    private AudioTarget? _target;
    private bool _suppressMetronome;
    private DiagnosticAudioBuffer? _diagnosticAudio;
    private BasicPitchStream? _basicPitch;
    private LatencyCapture? _latencyCapture;

    public WasapiInputSession(MMDevice endpoint, WasapiRecorder recorder, int channelIndex, PitchSettings settings)
    {
        var format = recorder.WaveFormat;
        var standardFormat = format is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat() : format;
        ArgumentOutOfRangeException.ThrowIfNegative(channelIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channelIndex, format.Channels);

        _readSample = (standardFormat.Encoding, format.BitsPerSample) switch
        {
            (WaveFormatEncoding.IeeeFloat, 32) => BinaryPrimitives.ReadSingleLittleEndian,
            (WaveFormatEncoding.Pcm, 8) => bytes => (bytes[0] - 128) / 128f,
            (WaveFormatEncoding.Pcm, 16) => bytes => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768f,
            (WaveFormatEncoding.Pcm, 24) => bytes => ((bytes[0] << 8) | (bytes[1] << 16) | (bytes[2] << 24)) / 2147483648f,
            (WaveFormatEncoding.Pcm, 32) => bytes => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648f,
            _ => throw new NotSupportedException($"Unsupported WASAPI mix format: {format}")
        };

        _endpoint = endpoint;
        _recorder = recorder;
        _frameSize = format.BlockAlign;
        _sampleRate = format.SampleRate;
        _channelOffset = channelIndex * (format.BitsPerSample / 8);
        _analyzer = new PitchAnalyzer(format.SampleRate);
        _metronomeNotch = new MetronomeNotch(format.SampleRate);
        _settings = settings;
        _packets = Channel.CreateBounded<AudioPacket>(new BoundedChannelOptions(4)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest
        }, packet => ArrayPool<byte>.Shared.Return(packet.Buffer));
        _worker = Task.Run(RunAnalysisAsync);

        recorder.DataAvailable += OnDataAvailable;
        recorder.RecordingStopped += OnRecordingStopped;
    }

    public AudioAnalysisFrame? LatestReading => Volatile.Read(ref _snapshot)?.Reading;
    public Exception? Failure => Volatile.Read(ref _failure);
    public bool TryReadObservation(out AudioObservation observation)
    {
        while (_observations.Reader.TryRead(out observation))
        {
            if (observation.Generation == Volatile.Read(ref _generation))
                return true;
        }

        return false;
    }
    public void UpdateSettings(PitchSettings settings) => Volatile.Write(ref _settings, settings);
    public void SetTarget(AudioTarget? target) => Volatile.Write(ref _target, target);
    public void SuppressMetronome()
    {
        Volatile.Write(ref _suppressMetronome, true);
        ResetAnalysis();
    }
    public void ResetAnalysis() => Interlocked.Increment(ref _generation);
    public void EnableDiagnosticAudio() => Volatile.Write(ref _diagnosticAudio, new DiagnosticAudioBuffer(_sampleRate));

    public LatencyCapture BeginLatencyCapture()
    {
        var capture = new LatencyCapture(_sampleRate);
        Volatile.Write(ref _latencyCapture, capture);
        return capture;
    }

    public bool EnableBasicPitch()
    {
        Volatile.Write(ref _basicPitch, new BasicPitchStream(_sampleRate));
        return true;
    }

    public Exception? BasicPitchFailure => Volatile.Read(ref _basicPitch)?.Failure;

    public bool TryReadBasicPitch(out BasicPitchFrame frame)
    {
        frame = default;
        return Volatile.Read(ref _basicPitch)?.TryRead(out frame) == true;
    }

    public Task SaveDiagnosticAudioAsync(string path) =>
        Volatile.Read(ref _diagnosticAudio) is { } recording ? Task.Run(() => recording.Save(path)) : Task.CompletedTask;

    private void OnDataAvailable(ReadOnlySpan<byte> data, AudioClientBufferFlags flags, long position, long qpcPosition)
    {
        if (data.IsEmpty)
            return;

        var generation = Volatile.Read(ref _generation);
        var hasTimestamp = qpcPosition > 0 && (flags & AudioClientBufferFlags.TimestampError) == 0;
        // WASAPI expresses the performance counter for the packet's first frame in 100 ns units.
        var firstSampleTime = hasTimestamp ? qpcPosition / (double)TimeSpan.TicksPerSecond
            : Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - (data.Length / _frameSize) / (double)_sampleRate;
        var buffer = ArrayPool<byte>.Shared.Rent(data.Length);
        data.CopyTo(buffer);
        if (!_packets.Writer.TryWrite(new AudioPacket(buffer, data.Length, position, flags, generation, firstSampleTime, hasTimestamp)))
            ArrayPool<byte>.Shared.Return(buffer);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args)
    {
        Interlocked.CompareExchange(ref _failure,
            args.Exception ?? new InvalidOperationException("The WASAPI stream stopped."), null);
        _packets.Writer.TryComplete();
    }

    private void Publish(AudioAnalysisFrame? reading, AudioPacket packet, int frame, bool captureGap = false)
    {
        Volatile.Write(ref _snapshot, reading is { } value ? new Snapshot(value) : null);
        var capturedAt = packet.FirstSampleTime + frame / (double)_sampleRate;
        double? attackAt = packet.HasCaptureTimestamp && reading?.SamplesSinceAttack is { } offset
            ? capturedAt - offset / (double)_sampleRate
            : null;
        _observations.Writer.TryWrite(new AudioObservation(++_observationSequence, reading, capturedAt, packet.Generation,
            attackAt, captureGap));
    }

    private async Task RunAnalysisAsync()
    {
        try
        {
            await AnalyzePacketsAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Interlocked.CompareExchange(ref _failure, error, null);
            _packets.Writer.TryComplete();
            while (_packets.Reader.TryRead(out var packet))
                ArrayPool<byte>.Shared.Return(packet.Buffer);
        }
    }

    private async Task AnalyzePacketsAsync()
    {
        long? nextPosition = null;
        var generation = 0;
        bool? hadTimestamp = null;
        await foreach (var packet in _packets.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                if (packet.Generation != Volatile.Read(ref _generation))
                    continue;

                var positionIsValid = (packet.Flags & AudioClientBufferFlags.TimestampError) == 0;
                var recording = Volatile.Read(ref _diagnosticAudio);
                var calibration = packet.HasCaptureTimestamp ? Volatile.Read(ref _latencyCapture) : null;
                var basicPitch = Volatile.Read(ref _basicPitch);
                var generationChanged = packet.Generation != generation;
                // Continuity is defined between packets in the same capture generation.
                var packetGap = !generationChanged && hadTimestamp is bool previousClock &&
                    ((packet.Flags & AudioClientBufferFlags.DataDiscontinuity) != 0 ||
                     packet.HasCaptureTimestamp != previousClock ||
                     (positionIsValid && nextPosition is long expected && packet.Position != expected));
                if (packetGap)
                    recording?.Clear();
                if (generationChanged || packetGap)
                {
                    generation = packet.Generation;
                    _analyzer.Reset();
                    _metronomeNotch.Reset();
                    basicPitch?.Reset();
                    Publish(null, packet, 0, captureGap: packetGap);
                }
                hadTimestamp = packet.HasCaptureTimestamp;

                var frames = packet.Length / _frameSize;
                var silent = (packet.Flags & AudioClientBufferFlags.Silent) != 0;
                var settings = Volatile.Read(ref _settings);
                var target = Volatile.Read(ref _target);
                var suppressMetronome = Volatile.Read(ref _suppressMetronome);
                for (var frame = 0; frame < frames; frame++)
                {
                    var sample = silent ? 0 : _readSample(packet.Buffer.AsSpan(frame * _frameSize + _channelOffset));
                    recording?.Add(sample);
                    calibration?.Add(sample, packet.FirstSampleTime + frame / (double)_sampleRate);
                    if (suppressMetronome)
                        sample = _metronomeNotch.Filter(sample);
                    basicPitch?.Add(sample, packet.FirstSampleTime + frame / (double)_sampleRate);
                    if (_analyzer.AddSample(sample, settings, target?.Chord, target?.RingingNote, target?.BendMidi, target?.Harmonic) is { } reading)
                        Publish(reading, packet, frame);
                }

                nextPosition = positionIsValid ? packet.Position + frames : null;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(packet.Buffer);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _recorder.DataAvailable -= OnDataAvailable;
        _recorder.RecordingStopped -= OnRecordingStopped;
        try
        {
            await _recorder.DisposeAsync();
        }
        finally
        {
            _packets.Writer.TryComplete();
            try
            {
                await _worker;
            }
            finally
            {
                try
                {
                    if (_basicPitch is not null)
                        await _basicPitch.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    _endpoint.Dispose();
                }
            }
        }
    }
}
