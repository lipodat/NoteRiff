using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Practice;

internal sealed class BendAttempt(int index, TabNote note, double start, double duration)
{
    public int Index { get; } = index;
    public TabNote Note { get; } = note;
    public double Start { get; } = start;
    public double Duration { get; } = Math.Max(.05, duration);
    public List<(double Progress, double? Semitones)> Heard { get; } = [];
    public bool Finished { get; set; }
    public bool Accepted { get; set; }
    public BendAssessment? Assessment { get; private set; }

    public IReadOnlyList<(double Progress, double Semitones)> Written { get; } = WrittenCurve(note);

    public double? StablePeak()
    {
        double? peak = null;
        for (var index = 2; index < Heard.Count; index++)
        {
            if (Heard[index - 2].Semitones is not double first || Heard[index - 1].Semitones is not double middle ||
                Heard[index].Semitones is not double last)
                continue;
            var median = Math.Max(Math.Min(first, middle), Math.Min(Math.Max(first, middle), last));
            peak = Math.Max(peak ?? median, median);
        }
        return peak ?? Heard.Max(point => point.Semitones);
    }

    public void Observe(BendAssessment? assessment)
    {
        if (assessment is not { } next)
            return;
        if (Assessment is not { } previous || next.Stage > previous.Stage ||
            next.Stage == previous.Stage && (Priority(next) > Priority(previous) ||
                Priority(next) == Priority(previous) && next.ErrorCents is double error &&
                Math.Abs(error) < Math.Abs(previous.ErrorCents ?? double.PositiveInfinity)))
            Assessment = next;
    }

    private static int Priority(BendAssessment assessment) => assessment.Issue switch
    {
        BendIssue.Unclear => 0,
        BendIssue.Attack => 1,
        BendIssue.Hold => 3,
        _ => 2
    };

    private static IReadOnlyList<(double, double)> WrittenCurve(TabNote note)
    {
        if (note.BendPlayback is { Count: > 0 } playback)
            return playback;
        if (note.BendContour is { Count: > 1 } contour)
            return contour.Select((offset, index) => ((double)index / (contour.Count - 1), offset)).ToArray();
        return note.Bend is { Motion: BendMotion.RiseAndRelease } release
            ? [(0, 0), (.5, release.Semitones), (1, 0)]
            : [(0, 0), (1, note.Bend!.Value.Semitones)];
    }
}
