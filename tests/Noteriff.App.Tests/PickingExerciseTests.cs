using Noteriff.App.Exercises;
using Noteriff.Core.Music;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Tests;

public sealed class PickingExerciseTests
{
    [Fact]
    public void PickingExercisesHaveTwoPlayableMeasuresAndTheExpectedBass()
    {
        var arpeggio = OpenExercise("MinorArpeggioExercise");
        Assert.Equal(2, arpeggio.MeasureCount);
        Assert.Equal(16, arpeggio.Notes.Count);
        Assert.Equal("E2", arpeggio.SoundingPitch(arpeggio.Notes[0]));
        Assert.Equal(6, arpeggio.Notes.Select(note => note.StringNumber).Distinct().Count());

        var fingerpicking = OpenExercise("AlternatingBassExercise");
        Assert.Equal(2, fingerpicking.MeasureCount);
        Assert.Equal(16, fingerpicking.Notes.Count);
        Assert.Equal(["C3", "E3", "A2", "E3"],
            fingerpicking.Notes.Where(note => note.Beat % 2 == 0).Select(fingerpicking.SoundingPitch));
    }

    private static TablatureTrack OpenExercise(string key) =>
        Assert.Single(ExerciseCatalog.Exercises, exercise => exercise.Title == T(key)).CreateTrack();
}
