namespace Noteriff.App.Audio;

internal sealed class NoiseFloorMeasurement(double requestedAt)
{
    private const double RequiredSeconds = 2;
    private const double TimeoutSeconds = 5;
    private readonly List<double> _levels = [];
    private double _firstFrameTime;
    private long? _lastSequence;

    internal bool IsExpired(double now) => now >= requestedAt + TimeoutSeconds;

    internal double? Observe(AudioObservation observation)
    {
        if (observation.CapturedAt < requestedAt)
            return null;

        if ((_lastSequence is { } last && observation.Sequence != last + 1) || observation.Reading is null)
            _levels.Clear();
        _lastSequence = observation.Sequence;
        if (observation.Reading is not { } reading)
            return null;

        if (_levels.Count == 0)
            _firstFrameTime = observation.CapturedAt;
        _levels.Add(reading.LevelDbfs);
        if (observation.CapturedAt - _firstFrameTime < RequiredSeconds)
            return null;

        _levels.Sort();
        return _levels[(int)Math.Ceiling(.9 * _levels.Count) - 1];
    }

    internal static int SuggestedGate(double noiseFloor) => Math.Clamp((int)Math.Ceiling(noiseFloor + 10), -90, -15);
}
