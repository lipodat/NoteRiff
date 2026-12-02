using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.Core.Tests;

public sealed class TunerTrackerTests
{
    [Fact]
    public void AutoConfirmsAStableStringAndSuggestsButDoesNotMisidentifyTheNextString()
    {
        var tracker = new TunerTracker(GuitarTuning.Find("drop-d")!.OpenPitches);
        long sequence = 0;
        for (var frame = 0; frame < 27; frame++)
            tracker.Observe(++sequence, frame * .02, Reading(38));

        Assert.Equal(6, tracker.DetectedString);
        Assert.False(tracker.IsConfirmed(6));
        tracker.Observe(++sequence, .54, Reading(38));
        Assert.True(tracker.IsConfirmed(6));
        Assert.Equal(5, tracker.SuggestedString);
        tracker.Observe(++sequence, .56, Reading(38));
        Assert.Equal(6, tracker.DetectedString);

        for (var frame = 0; frame < 30; frame++)
            tracker.Observe(++sequence, .58 + frame * .02, Reading(50, attack: frame == 0));
        Assert.Equal(4, tracker.DetectedString);
        Assert.True(tracker.IsConfirmed(4));
        Assert.False(tracker.IsConfirmed(5));
        tracker.Observe(++sequence, 1.18, Reading(50, cents: 6));
        Assert.True(tracker.IsConfirmed(4));
        for (var frame = 1; frame <= 25; frame++)
            tracker.Observe(++sequence, 1.18 + frame * .02, Reading(50, cents: 6));
        Assert.False(tracker.IsConfirmed(4));
    }

    [Theory]
    [InlineData(5, 45)]
    [InlineData(4, 50)]
    [InlineData(2, 59)]
    public void ABriefOffPitchReadingAsTheStringIsMutedKeepsTheCheckmark(int number, int midi)
    {
        var tracker = new TunerTracker(GuitarTuning.Standard.OpenPitches);
        for (var frame = 0; frame < 30; frame++)
            tracker.Observe(frame + 1, frame * .02, Reading(midi, attack: frame == 0));

        Assert.True(tracker.IsConfirmed(number));
        tracker.Observe(31, .6, Reading(midi, cents: -43));
        tracker.Observe(32, .62, null);
        tracker.ExpireSignal(.9);

        Assert.True(tracker.IsConfirmed(number));
        Assert.Null(tracker.Cents);
    }

    [Fact]
    public void SilenceWrongPitchAndMissingFramesResetTheHalfSecondHold()
    {
        var tracker = new TunerTracker(GuitarTuning.Standard.OpenPitches);
        tracker.SelectString(6);
        long sequence = 0;
        for (var frame = 0; frame < 20; frame++)
            tracker.Observe(++sequence, frame * .02, Reading(40));
        tracker.Observe(++sequence, .4, Reading(40, cents: 12));
        for (var frame = 0; frame < 20; frame++)
            tracker.Observe(++sequence, .42 + frame * .02, Reading(40));
        tracker.Observe(++sequence, .82, null);
        tracker.Observe(++sequence, .84, Reading(40));
        tracker.Observe(sequence += 2, .88, Reading(40));
        tracker.Observe(sequence, 1.4, Reading(40));
        Assert.Equal(0, tracker.Progress);
        Assert.False(tracker.IsConfirmed(6));

        tracker.ExpireSignal(1.4);
        Assert.Null(tracker.Cents);
        Assert.Equal(6, tracker.ManualString);
    }

    private static AudioAnalysisFrame Reading(int midi, double cents = 0, bool attack = false) =>
        new(-25, new PitchEstimate(440 * Math.Pow(2, (midi - 69 + cents / 100) / 12), .99), attack);
}
