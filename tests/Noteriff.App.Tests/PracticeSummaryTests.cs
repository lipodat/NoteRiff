using Noteriff.App.Practice;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Tests;

public sealed class PracticeSummaryTests
{
    [Fact]
    public void SuggestsAdjacentWeakMeasuresAndExcludesInterruptedOrSparseRows()
    {
        var pass = new PracticePassResult(1, true,
        [
            new(0, 10, 4, 0, 0), new(1, 2, 3, 0, 0), new(2, 3, 1, 0, 0),
            new(3, 0, 6, 0, 1), new(4, 0, 1, 0, 0), new(5, 15, 5, 0, 0)
        ]);
        Assert.Equal((0, 2), pass.SuggestedRange());
        Assert.Null((pass with { Measures = [new(0, 2, 0, 0, 0)] }).SuggestedRange());
    }

    [Fact]
    public void GroupsByMeasureAndKeepsTheCompletedLoopWhenTheNextIsStopped()
    {
        var summary = new PracticeSummary(new TablatureTrack("Track", 3, [new(0, 6, 0, 1)]));
        summary.Record(8, PracticeOutcome.Missed);
        summary.Record(4, PracticeOutcome.Accepted);
        summary.Record(4, PracticeOutcome.Interrupted);
        summary.Record(5, PracticeOutcome.Unsupported);
        summary.Record(6, PracticeOutcome.Interrupted);

        summary.CompletePass();
        summary.Record(4, PracticeOutcome.Missed);

        var result = Assert.IsType<PracticePassResult>(summary.Finish(isComplete: false));
        Assert.Equal(1, result.Number);
        Assert.True(result.IsComplete);
        Assert.Equal([new PracticeMeasureResult(1, 1, 0, 1, 2), new PracticeMeasureResult(2, 0, 1, 0, 0)], result.Measures);
    }

    [Fact]
    public void ReplayingFromAnEarlierTargetReplacesItsOldResult()
    {
        var summary = new PracticeSummary(new TablatureTrack("Track", 2, [new(0, 6, 0, 1)]));
        Assert.Null(summary.Finish(isComplete: false));
        summary.Record(0, PracticeOutcome.Accepted);
        summary.Record(4, PracticeOutcome.Missed);
        summary.Record(5, PracticeOutcome.Interrupted);
        summary.Rewind(4);
        summary.Record(4, PracticeOutcome.Accepted);

        var result = Assert.IsType<PracticePassResult>(summary.Finish(isComplete: false));
        Assert.Equal(1, result.Number);
        Assert.False(result.IsComplete);
        Assert.Equal([new PracticeMeasureResult(0, 1, 0, 0, 0), new PracticeMeasureResult(1, 1, 0, 0, 0)], result.Measures);
    }

    [Fact]
    public void TimingCountsUseTheMeasuredAttackOffsetsOnly()
    {
        var summary = new PracticeSummary(new TablatureTrack("Track", 2, [new(0, 6, 0, 1)]));
        summary.Record(0, PracticeOutcome.Accepted, -.046);
        summary.Record(1, PracticeOutcome.Accepted, .010);
        summary.Record(2, PracticeOutcome.Accepted, .073);
        summary.Record(3, PracticeOutcome.Missed, .2);
        summary.Record(4, PracticeOutcome.Accepted);

        var result = Assert.IsType<PracticePassResult>(summary.Finish(isComplete: true));
        Assert.Equal(new PracticeTiming(1, 1, 1), result.Measures[0].Timing);
        Assert.Null(result.Measures[1].Timing);
    }
}
