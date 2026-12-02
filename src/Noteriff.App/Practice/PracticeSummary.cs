using System.Text.Json.Serialization;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Practice;

internal sealed record PracticeMeasureResult(int Measure, int Accepted, int Missed, int Unsupported, int Interrupted,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PracticeTiming? Timing = null)
{
    public int Number => Measure + 1;
    [JsonIgnore]
    public bool HasTiming => Timing is not null;
    [JsonIgnore]
    public string? TimingText => Timing is { } timing ? T("MeasureTimingCounts", timing.Early, timing.OnTime, timing.Late) : null;
}
internal sealed record PracticeTiming(int Early, int OnTime, int Late);
internal sealed record PracticePassResult(int Number, bool IsComplete, IReadOnlyList<PracticeMeasureResult> Measures)
{
    internal (int First, int Last)? SuggestedRange()
    {
        var candidates = Measures.Where(measure => measure.Interrupted == 0 && measure.Accepted + measure.Missed >= 3 &&
                measure.Missed > 0).OrderByDescending(measure => measure.Missed / (double)(measure.Accepted + measure.Missed))
            .ThenByDescending(measure => measure.Missed).ThenBy(measure => measure.Measure).ToArray();
        if (candidates.FirstOrDefault() is not { } weakest)
            return null;

        var nearby = candidates.Where(measure => 4L * measure.Missed >= measure.Accepted + (long)measure.Missed)
            .Select(measure => measure.Measure).ToHashSet();
        var first = weakest.Measure;
        var last = first;
        while (last - first < 3 && nearby.Contains(last + 1))
            last++;
        while (last - first < 3 && nearby.Contains(first - 1))
            first--;
        return (first, last);
    }
}

internal sealed class PracticeSummary(TablatureTrack track)
{
    private const double OnTimeSeconds = .030;
    private readonly Dictionary<double, (PracticeOutcome? Outcome, bool Interrupted, double? Offset)> _targets = [];
    private PracticePassResult? _lastCompleted;
    private int _pass = 1;

    public void Record(double beat, PracticeOutcome outcome, double? attackOffsetSeconds = null)
    {
        var previous = _targets.GetValueOrDefault(beat);
        _targets[beat] = outcome == PracticeOutcome.Interrupted
            ? (previous.Outcome, true, previous.Offset)
            : (outcome, previous.Interrupted, outcome == PracticeOutcome.Accepted ? attackOffsetSeconds : null);
    }

    public void Rewind(double beat)
    {
        foreach (var target in _targets.Keys.Where(target => target >= beat).ToArray())
            _targets.Remove(target);
    }

    public PracticePassResult? CompletePass()
    {
        _lastCompleted = BuildPass(isComplete: true);
        _pass++;
        _targets.Clear();
        return _lastCompleted;
    }

    public PracticePassResult? Finish(bool isComplete) =>
        isComplete || _lastCompleted is null ? BuildPass(isComplete) : _lastCompleted;

    private PracticePassResult? BuildPass(bool isComplete)
    {
        if (_targets.Count == 0)
            return null;

        var measures = _targets.GroupBy(target => track.MeasureAt(target.Key), target => target.Value)
            .OrderBy(group => group.Key)
            .Select(group => new PracticeMeasureResult(group.Key,
                group.Count(target => target.Outcome == PracticeOutcome.Accepted),
                group.Count(target => target.Outcome == PracticeOutcome.Missed),
                group.Count(target => target.Outcome == PracticeOutcome.Unsupported),
                group.Count(target => target.Interrupted), ReadTiming(group.Select(target => target.Offset))))
            .ToArray();
        return new PracticePassResult(_pass, isComplete, measures);
    }

    private static PracticeTiming? ReadTiming(IEnumerable<double?> offsets)
    {
        var observed = offsets.OfType<double>().Where(double.IsFinite).ToArray();
        return observed.Length == 0 ? null : new PracticeTiming(
            observed.Count(offset => offset < -OnTimeSeconds),
            observed.Count(offset => Math.Abs(offset) <= OnTimeSeconds),
            observed.Count(offset => offset > OnTimeSeconds));
    }
}
