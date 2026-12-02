using System.Runtime.Versioning;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Noteriff.App.Audio;

internal sealed class LatencyCapture(int sampleRate)
{
    internal const int MaximumMilliseconds = 250;
    // Capture timestamps and the estimated output presentation time share the same QPC clock.
    private const double MinimumDelay = -.025;
    private const double MaximumDelay = MaximumMilliseconds / 1000.0;
    private readonly float[] _samples = new float[sampleRate * 3];
    private readonly double[] _times = new double[sampleRate * 3];
    private int _count;

    public void Add(float sample, double time)
    {
        var index = _count;
        if (index == _samples.Length || index > 0 && time <= _times[index - 1])
            return;
        _samples[index] = sample;
        _times[index] = time;
        Volatile.Write(ref _count, index + 1);
    }

    public int? FindDelay(IEnumerable<double> probeTimes)
    {
        var stride = Math.Max(1, sampleRate / 9000);
        var length = (int)(AudioLatencyCalibration.ProbeDuration * sampleRate);
        var reference = Enumerable.Range(0, (length + stride - 1) / stride)
            .Select(index => (double)AudioLatencyCalibration.ProbeAt(index * stride / (double)sampleRate)).ToArray();
        var referencePower = reference.Sum(value => value * value);
        var count = Volatile.Read(ref _count);
        var matches = new List<double>();
        foreach (var time in probeTimes)
        {
            var first = Array.BinarySearch(_times, 0, count, time + MinimumDelay);
            if (first < 0)
                first = ~first;
            var best = .48;
            var delay = double.NaN;
            for (var i = first; i + length <= count && _times[i] <= time + MaximumDelay; i += stride)
            {
                if (Math.Abs(_times[i + length - 1] - _times[i] - (length - 1) / (double)sampleRate) > .002)
                    continue;
                var signalPower = 0.0;
                var product = 0.0;
                for (var j = 0; j < reference.Length; j++)
                {
                    var sample = _samples[i + j * stride];
                    signalPower += sample * sample;
                    product += sample * reference[j];
                }
                if (signalPower < reference.Length * 1e-6)
                    continue;
                var correlation = Math.Abs(product / Math.Sqrt(signalPower * referencePower));
                if (correlation > best)
                {
                    best = correlation;
                    delay = _times[i] - time;
                }
            }
            if (double.IsFinite(delay))
                matches.Add(delay);
        }

        if (matches.Count < 2)
            return null;
        matches.Sort();
        var median = matches[matches.Count / 2];
        var agreeing = matches.Where(delay => Math.Abs(delay - median) <= .015).ToArray();
        return agreeing.Length >= 2 ? Math.Max(0, (int)Math.Round(1000 * agreeing.Average())) : null;
    }
}

internal static class AudioLatencyCalibration
{
    internal const double ProbeDuration = .045;
    private static readonly double[] ProbeStarts = [.18, .61, 1.09];
    private const double PlaybackDuration = 1.5;

    internal static float ProbeAt(double seconds)
    {
        if (seconds < 0 || seconds >= ProbeDuration)
            return 0;
        var window = .5 - .5 * Math.Cos(2 * Math.PI * seconds / ProbeDuration);
        return (float)(.22 * window * Math.Sin(2 * Math.PI * (750 * seconds + 1000 * seconds * seconds / ProbeDuration)));
    }

    [SupportedOSPlatform("windows")]
    internal static async Task<int?> MeasureAsync(IAudioInputSession session)
    {
        if (session.BeginLatencyCapture() is not { } capture)
            return null;

        await using var player = new WasapiPlayerBuilder().WithLatency(30).WithLowLatency().Build();
        var source = new ProbeSource(player.DeviceMixFormat.SampleRate,
            () => MetronomeSource.WallTime + player.CurrentLatency.TotalSeconds);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is { } error)
                stopped.TrySetException(error);
            else
                stopped.TrySetResult();
        };
        player.Init(new SampleToWaveProvider(source));
        player.Play();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(4));
        if (session.Failure is { } failure)
            throw failure;
        return capture.FindDelay(ProbeStarts.Select(start => source.StartedAt + start));
    }

    private sealed class ProbeSource(int sampleRate, Func<double> estimateTime) : ISampleProvider
    {
        private int _position;
        private double _startedAt;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
        public double StartedAt => Volatile.Read(ref _startedAt);

        public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            if (_position == 0)
                Volatile.Write(ref _startedAt, estimateTime());
            var count = Math.Min(buffer.Length, (int)(PlaybackDuration * sampleRate) - _position);
            for (var i = 0; i < count; i++)
            {
                var seconds = _position++ / (double)sampleRate;
                buffer[i] = ProbeAt(seconds - ProbeStarts[0]) + ProbeAt(seconds - ProbeStarts[1]) + ProbeAt(seconds - ProbeStarts[2]);
            }
            return count;
        }
    }
}
