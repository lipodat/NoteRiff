namespace Noteriff.Core.Music;

public readonly record struct TempoChange(double Beat, double BeatsPerMinute);

public sealed class TempoMap
{
    private readonly record struct Segment(double Beat, double Seconds, double BeatsPerMinute);
    private readonly Segment[] _segments;

    public TempoMap(double initialBeatsPerMinute, IEnumerable<TempoChange> changes)
    {
        if (!double.IsFinite(initialBeatsPerMinute) || initialBeatsPerMinute <= 0)
            throw new ArgumentOutOfRangeException(nameof(initialBeatsPerMinute));

        var segments = new List<Segment> { new(0, 0, initialBeatsPerMinute) };
        foreach (var change in changes.Where(change => double.IsFinite(change.Beat) && change.Beat >= 0 &&
                     double.IsFinite(change.BeatsPerMinute) && change.BeatsPerMinute > 0).OrderBy(change => change.Beat))
        {
            var previous = segments[^1];
            if (change.Beat == previous.Beat)
                segments[^1] = previous with { BeatsPerMinute = change.BeatsPerMinute };
            else if (change.BeatsPerMinute != previous.BeatsPerMinute)
                segments.Add(new(change.Beat,
                    previous.Seconds + (change.Beat - previous.Beat) * 60 / previous.BeatsPerMinute, change.BeatsPerMinute));
        }

        _segments = segments.ToArray();
    }

    public double BeatsPerMinuteAt(double beat) => _segments[FindSegment(beat, byTime: false)].BeatsPerMinute;

    public double SecondsAt(double beat)
    {
        var segment = _segments[FindSegment(beat, byTime: false)];
        return segment.Seconds + (beat - segment.Beat) * 60 / segment.BeatsPerMinute;
    }

    public double BeatAt(double seconds)
    {
        var segment = _segments[FindSegment(seconds, byTime: true)];
        return segment.Beat + (seconds - segment.Seconds) * segment.BeatsPerMinute / 60;
    }

    private int FindSegment(double value, bool byTime)
    {
        var first = 0;
        var end = _segments.Length;
        while (first + 1 < end)
        {
            var middle = (first + end) / 2;
            var position = byTime ? _segments[middle].Seconds : _segments[middle].Beat;
            if (position <= value)
                first = middle;
            else
                end = middle;
        }
        return first;
    }
}
