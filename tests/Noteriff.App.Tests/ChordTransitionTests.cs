using Noteriff.App.Exercises;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Tests;

public sealed class ChordTransitionTests
{
    [Fact]
    public void PracticesChangesInTheSelectedSegmentWithItsOriginalVoicingsAndTuning()
    {
        int[] tuning = [64, 59, 55, 50, 45, 38];
        var source = new TablatureTrack("Drop D", [0, 4, 8], tuning,
            [new(0, 6, 3, 1), new(0, 5, 3, 1), new(4, 5, 0, 1), new(4, 6, 0, 1),
             new(5, 5, 0, 1), new(5, 6, 0, 1), new(6, 6, 2, 1), new(7, 5, 2, 1), new(7, 6, 2, 1)],
            new TempoMap(120, [new(4, 90)]));
        var chords = new PracticeChordHints(source).Transitions(4, 8).ToArray();
        Assert.Equal(["D5", "E5"], chords.Select(chord => chord.Name));

        var exercise = ExerciseCatalog.ChordTransitions(source, chords, 4);
        Assert.Equal(tuning, exercise.OpenPitches);
        Assert.Equal(90, exercise.Tempo.BeatsPerMinuteAt(0));
        var cursor = new PracticeCursor(exercise);
        Assert.Equal([38, 45], cursor.Chord?.Pitches);
        Assert.True(cursor.MoveNext());
        Assert.Equal([40, 47], cursor.Chord?.Pitches);
        Assert.False(cursor.MoveNext());
    }
}
