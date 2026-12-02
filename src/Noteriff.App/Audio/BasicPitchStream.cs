using System.Buffers;
using System.Threading.Channels;

namespace Noteriff.App.Audio;

internal sealed class BasicPitchStream : IAsyncDisposable
{
    private const int BlockFrames = 12;
    private const int LookAheadFrames = 12;
    private readonly record struct Window(float[] Samples, double Start, double FirstCapturedAt, int Epoch);
    private readonly float[] _history = new float[BasicPitchModel.WindowSamples];
    private readonly int _sourceRate;
    private readonly BasicPitchModel _model;
    private readonly Channel<Window> _windows = Channel.CreateBounded<Window>(
        new BoundedChannelOptions(1) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest },
        window => ArrayPool<float>.Shared.Return(window.Samples));
    private readonly Channel<(BasicPitchFrame Frame, int Epoch)> _output = Channel.CreateBounded<(BasicPitchFrame, int)>(
        new BoundedChannelOptions(128) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task _worker;
    private int _next;
    private int _samplesSinceWindow;
    private int _epoch;
    private int _weight;
    private double _sum;
    private double? _firstCapturedAt;
    private Exception? _failure;

    public BasicPitchStream(int sourceRate)
    {
        _sourceRate = sourceRate;
        _model = new BasicPitchModel();
        _worker = Task.Run(PredictAsync);
    }

    public Exception? Failure => Volatile.Read(ref _failure);

    public void Reset()
    {
        Interlocked.Increment(ref _epoch);
        Array.Clear(_history);
        _next = _samplesSinceWindow = _weight = 0;
        _sum = 0;
        _firstCapturedAt = null;
    }

    public void Add(float sample, double capturedAt)
    {
        var remaining = BasicPitchModel.SampleRate;
        sample = float.IsFinite(sample) ? sample : 0;
        while (remaining > 0)
        {
            var take = Math.Min(remaining, _sourceRate - _weight);
            _sum += sample * take;
            remaining -= take;
            _weight += take;
            if (_weight != _sourceRate)
                continue;

            Record((float)(_sum / _sourceRate),
                capturedAt - remaining / (double)_sourceRate / BasicPitchModel.SampleRate);
            _weight = 0;
            _sum = 0;
        }
    }

    public bool TryRead(out BasicPitchFrame evidence)
    {
        while (_output.Reader.TryRead(out var item))
        {
            if (item.Epoch == Volatile.Read(ref _epoch))
            {
                evidence = item.Frame;
                return true;
            }
        }

        evidence = default;
        return false;
    }

    private void Record(float sample, double capturedAt)
    {
        _firstCapturedAt ??= capturedAt;
        _history[_next] = sample;
        _next = (_next + 1) % _history.Length;
        if (++_samplesSinceWindow < BlockFrames * BasicPitchModel.Hop)
            return;
        _samplesSinceWindow = 0;
        var copy = ArrayPool<float>.Shared.Rent(_history.Length);
        _history.AsSpan(_next).CopyTo(copy);
        _history.AsSpan(0, _next).CopyTo(copy.AsSpan(_history.Length - _next));
        var start = capturedAt - (_history.Length - 1) / (double)BasicPitchModel.SampleRate;
        if (!_windows.Writer.TryWrite(new Window(copy, start, _firstCapturedAt.Value, Volatile.Read(ref _epoch))))
            ArrayPool<float>.Shared.Return(copy);
    }

    private async Task PredictAsync()
    {
        try
        {
            await foreach (var window in _windows.Reader.ReadAllAsync())
            {
                try
                {
                    if (window.Epoch != Volatile.Read(ref _epoch))
                        continue;
                    var first = BasicPitchModel.FrameCount - LookAheadFrames - BlockFrames;
                    foreach (var frame in _model.Predict(window.Samples, first, BlockFrames, window.Start))
                    {
                        if (frame.CapturedAt >= window.FirstCapturedAt)
                            _output.Writer.TryWrite((frame, window.Epoch));
                    }
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(window.Samples);
                }
            }
        }
        catch (Exception error)
        {
            Volatile.Write(ref _failure, error);
            _windows.Writer.TryComplete();
            while (_windows.Reader.TryRead(out var window))
                ArrayPool<float>.Shared.Return(window.Samples);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _windows.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
        _model.Dispose();
    }
}
