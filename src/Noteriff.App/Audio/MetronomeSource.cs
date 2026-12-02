using System.Diagnostics;
using NAudio.Wave;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Audio;

internal enum MetronomeMode { Silent, CountIn, Throughout }

internal sealed class MetronomeSource(int sampleRate, TablatureTrack track, MetronomeMode mode, Func<double> estimateOutputTime,
    PracticeMix? mix = null, ScoreSynth? part = null, ScoreSynth? backing = null)
    : ISampleProvider
{
    private const double ClickDuration = .028;
    internal const double ClickFrequency = 3000;
    private sealed record ClockSnapshot(TempoPlaybackClock Clock);
    private readonly (double[] Times, bool[] Accents) _pulses = BuildPulses(track);
    private PracticeMix _mix = mix ?? new PracticeMix(Backing: 100);
    internal void SetMix(PracticeMix value) => Volatile.Write(ref _mix, value);
    private ClockSnapshot? _snapshot;
    private double _nextSampleTime;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
    internal static double WallTime => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    internal void Update(TempoPlaybackClock clock)
    {
        if (_snapshot?.Clock != clock)
            Volatile.Write(ref _snapshot, new ClockSnapshot(clock));
    }

    public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> samples)
    {
        var estimated = estimateOutputTime();
        var first = estimated - _nextSampleTime > .025 ? estimated : _nextSampleTime;
        _nextSampleTime = first + samples.Length / (double)sampleRate;
        Render(samples, first);
        return samples.Length;
    }

    internal void Render(Span<float> samples, double firstSampleTime)
    {
        if (Volatile.Read(ref _snapshot)?.Clock is not { IsPaused: false } clock)
        {
            samples.Clear();
            return;
        }

        var levels = Volatile.Read(ref _mix);
        var clickGain = levels.ClickGain;
        var partGain = levels.PartGain;
        var backingGain = levels.BackingGain;
        for (var i = 0; i < samples.Length; i++)
        {
            var (position, countInPulses) = clock.At(firstSampleTime + i / (double)sampleRate);
            var sample = 0f;
            if (clickGain > 0)
            {
                var (time, accent) = PreviousPulse(position, clock, countInPulses);
                var age = (position - time) / clock.Speed;
                if (age is >= 0 and < ClickDuration)
                    sample = Click(age, accent) * clickGain;
            }
            if (position >= clock.Start && position < clock.End)
            {
                var score = (part?.Sample(position, clock.Speed) ?? 0) * partGain +
                    (backing?.Sample(position, clock.Speed) ?? 0) * backingGain;
                sample += score * (float)Math.Min(1, (clock.End - position) / (.008 * clock.Speed));
            }
            samples[i] = Math.Clamp(sample, -1f, 1f);
        }
    }

    private (double Time, bool Accented) PreviousPulse(double position, TempoPlaybackClock clock, int countInPulses)
    {
        if (mode == MetronomeMode.Silent || position >= clock.End)
            return (double.NegativeInfinity, false);
        if (position < clock.Start)
        {
            var first = clock.Start - countInPulses * clock.CountInPulseSeconds;
            var index = (int)Math.Floor((position - first) / clock.CountInPulseSeconds + 1e-9);
            return index >= 0 ? (first + index * clock.CountInPulseSeconds, index == 0) : (double.NegativeInfinity, false);
        }
        if (mode == MetronomeMode.CountIn)
            return (double.NegativeInfinity, false);

        var indexInTrack = Array.BinarySearch(_pulses.Times, position);
        if (indexInTrack < 0)
            indexInTrack = ~indexInTrack - 1;
        return indexInTrack >= 0 && _pulses.Times[indexInTrack] >= clock.Start - 1e-9
            ? (_pulses.Times[indexInTrack], _pulses.Accents[indexInTrack])
            : (double.NegativeInfinity, false);
    }

    private static float Click(double age, bool accented)
    {
        var envelope = .5 - .5 * Math.Cos(2 * Math.PI * age / ClickDuration);
        return (float)((accented ? .18 : .105) * envelope * Math.Sin(2 * Math.PI * ClickFrequency * age));
    }

    private static (double[], bool[]) BuildPulses(TablatureTrack track)
    {
        List<double> times = [];
        List<bool> accents = [];
        for (var measure = 0; measure < track.MeasureCount; measure++)
        {
            var start = track.MeasureBoundary(measure);
            var end = track.MeasureBoundary(measure + 1);
            var meter = track.MeterAt(measure);
            for (var beat = start; beat < end - 1e-9; beat += meter.PulseLength)
            {
                times.Add(track.Tempo.SecondsAt(beat));
                accents.Add(beat == start);
            }
        }
        return (times.ToArray(), accents.ToArray());
    }
}
