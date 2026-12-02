using MeltySynth;
using System.Runtime.Versioning;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Noteriff.Core.Music;

namespace Noteriff.App.Audio;

internal sealed class NotePreview : ISampleProvider
{
    private readonly ScoreSynth _selected;
    private readonly ScoreSynth? _backing;
    private readonly float _partGain;
    private readonly float _backingGain;
    private readonly long _length;
    private readonly int _sampleRate;
    private long _position;
    private NotePreview(int sampleRate, double duration, ScoreSynth selected, float partGain,
        ScoreSynth? backing = null, float backingGain = 0)
    {
        _sampleRate = sampleRate;
        _length = (long)Math.Round(duration * sampleRate);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
        _selected = selected;
        _partGain = partGain;
        _backing = backing;
        _backingGain = backingGain;
    }

    public WaveFormat WaveFormat { get; }

    internal static NotePreview ForBeats(int sampleRate, TablatureTrack track, double firstBeat, double lastBeat,
        double speedPercent, IEnumerable<ScoreAudioNote>? backing = null, PracticeMix? mix = null, int program = 24,
        SoundFont? soundFont = null)
    {
        var start = track.Tempo.SecondsAt(firstBeat);
        var speed = speedPercent / 100.0;
        double TimeAt(double beat) => (track.Tempo.SecondsAt(beat) - start) / speed;
        mix ??= new PracticeMix();
        return new NotePreview(sampleRate, TimeAt(lastBeat),
            new ScoreSynth(ScoreAudio.SelectedNotes(track, program), TimeAt, sampleRate, firstBeat, lastBeat, soundFont), mix.PartGain,
            backing is null || mix.BackingGain == 0 ? null : new ScoreSynth(backing, TimeAt, sampleRate, firstBeat, lastBeat, soundFont), mix.BackingGain);
    }

    public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> samples)
    {
        var count = (int)Math.Min(samples.Length, _length - _position);
        for (var i = 0; i < count; i++, _position++)
        {
            var position = _position / (double)_sampleRate;
            var sample = (_partGain == 0 ? 0 : _selected.Sample(position, 1) * _partGain) +
                (_backing?.Sample(position, 1) ?? 0) * _backingGain;
            var fade = Math.Min(1f, (_length - _position) / (.008f * _sampleRate));
            samples[i] = Math.Clamp(sample * fade, -1f, 1f);
        }
        return count;
    }

    [SupportedOSPlatform("windows")]
    public static async Task PlayAsync(Func<int, ISampleProvider> createSource, CancellationToken cancellation,
        Action<double>? reportPosition = null, Action<Func<double>?>? followPosition = null)
    {
        await using var player = new WasapiPlayerBuilder().WithLatency(30).WithLowLatency().Build();
        var source = createSource(player.DeviceMixFormat.SampleRate);
        player.Init(new SampleToWaveProvider(source));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is { } error)
                finished.TrySetException(error);
            else
                finished.TrySetResult();
        };
        player.Play();
        var lastPosition = 0.0;
        double Position()
        {
            if (finished.Task.IsCompleted)
                return lastPosition;
            try
            {
                lastPosition = Math.Max(lastPosition, player.GetPosition() / (double)player.OutputWaveFormat.AverageBytesPerSecond);
            }
            catch (Exception error)
            {
                finished.TrySetException(error);
            }
            return lastPosition;
        }
        try
        {
            followPosition?.Invoke(Position);
            while (reportPosition is not null && !finished.Task.IsCompleted && !cancellation.IsCancellationRequested)
            {
                reportPosition(Position());
                await Task.WhenAny(finished.Task, Task.Delay(20, cancellation));
            }
            await finished.Task.WaitAsync(cancellation);
        }
        finally
        {
            followPosition?.Invoke(null);
        }
    }
}
