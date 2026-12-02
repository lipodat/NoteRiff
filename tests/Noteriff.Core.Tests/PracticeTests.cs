using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.Core.Tests;

public sealed class PracticeTests
{
    [Fact]
    public void PracticeSkipsGraceNotesAndKeepsTheMainChordAndItsFingering()
    {
        var track = new TablatureTrack("Grace notes", [0, 4, 8], [64, 59, 55, 50, 45, 40],
        [
            new(0, 6, 0, 1),
            new TabNote(4, 6, 1, .125) { IsGraceNote = true },
            new TabNote(4.25, 5, 3, .125) { IsGraceNote = true },
            new(4.25, 6, 0, 1), new(4.25, 5, 2, 1),
            new TabNote(6, 4, 1, .125) { IsGraceNote = true }
        ]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var opening = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99), HasAttack: true);
        Assert.False(practice.Observe(opening));
        Assert.True(practice.Observe(opening));
        Assert.Equal(3, cursor.Index);
        Assert.Equal(new ChordTarget(40, 47), cursor.Chord);
        Assert.Equal("E5", new PracticeChordHints(track).At(cursor.Index).Current?.Name);
        Assert.False(cursor.CanMoveNext);
        Assert.True(cursor.Restart());
        Assert.True(cursor.SeekToMeasure(1));
        Assert.Equal(3, cursor.Index);
        Assert.Equal(3, track.Notes.Count(note => note.IsGraceNote));
    }

    [Fact]
    public void ATrackWithOnlyGraceNotesHasNoPracticeSteps()
    {
        var track = new TablatureTrack("Only grace notes", 1, [new TabNote(0, 6, 1, .125) { IsGraceNote = true }]);
        var cursor = new PracticeCursor(track);

        Assert.False(cursor.HasPracticeSteps);
        Assert.True(cursor.Current.IsGraceNote);
        Assert.True(new WaitForNote(cursor, new PitchMatcher(35, .85)).IsComplete);
    }

    [Fact]
    public void SeekingByBeatSelectsTheClosestAttackAndIgnoresTiedSustain()
    {
        var track = new TablatureTrack("Seek", [0, 4, 8], [64, 59, 55, 50, 45, 40],
            [new(0, 4, 4, 2), new TabNote(2, 4, 4, 2) { IsTieContinuation = true }, new(5, 4, 5, 1)]);
        var cursor = new PracticeCursor(track);

        Assert.False(cursor.SeekToBeat(2));
        Assert.True(cursor.SeekToBeat(2.5));
        Assert.Equal(2, cursor.Index);
        Assert.False(cursor.SeekToBeat(999));
        Assert.True(cursor.SeekToBeat(-10));
        Assert.Equal(0, cursor.Index);
    }

    [Fact]
    public void SeekingByMeasureSelectsItsFirstAttackAndSkipsEmptyBarsInTheTravelDirection()
    {
        var track = new TablatureTrack("Seek by bar", [0, 3, 7, 8, 12, 16], [64, 59, 55, 50, 45, 40],
            [new(2.75, 4, 4, .25), new(7.5, 4, 5, .25), new(7.75, 4, 7, .25), new(13, 4, 5, 1)]);
        var cursor = new PracticeCursor(track);

        Assert.True(cursor.SeekToMeasure(1));
        Assert.Equal(7.5, cursor.Current.Beat);
        Assert.True(cursor.SeekToMeasure(1));
        Assert.Equal(2.75, cursor.Current.Beat);
        Assert.True(cursor.SeekToMeasure(4));
        Assert.Equal(13, cursor.Current.Beat);
        Assert.True(cursor.SeekToMeasure(2));
        Assert.Equal(7.5, cursor.Current.Beat);
    }

    [Fact]
    public void CursorNavigatesWithoutWrappingOrChangingMusic()
    {
        var exercise = new TablatureTrack("Exercise", 2, [new(0, 6, 0, 1), new(4.5, 1, 3, 0.5)]);
        var cursor = new PracticeCursor(exercise);

        Assert.False(cursor.MovePrevious());
        Assert.True(cursor.MoveNext());
        Assert.Equal(4.5, cursor.Current.Beat);
        Assert.False(cursor.CanMoveNext);
        Assert.False(cursor.MoveNext());
        Assert.True(cursor.MovePrevious());
        Assert.True(cursor.MoveNext());
        Assert.True(cursor.Restart());
        Assert.Equal(exercise.Notes[0], cursor.Current);
        Assert.False(cursor.Restart());
        Assert.Equal(2, exercise.Notes.Count);
    }

    [Fact]
    public void ExerciseOwnsItsNotes()
    {
        TabNote[] notes = [new(0, 6, 0, 1)];
        var exercise = new TablatureTrack("Exercise", 1, notes);
        notes[0] = new(0, 1, 4, 1);

        Assert.Equal(new TabNote(0, 6, 0, 1), exercise.Notes[0]);
    }

    [Fact]
    public void PrototypeRejectsOverlappingNotes()
    {
        Assert.Throws<ArgumentException>(() =>
            new TablatureTrack("Exercise", 1, [new(0, 6, 0, 2), new(1, 5, 2, 1)]));
    }

    [Theory]
    [InlineData(6, 0, "E2")]
    [InlineData(6, 12, "E3")]
    [InlineData(1, 3, "G4")]
    public void PitchRespectsTuningAndOctave(int stringNumber, int fret, string pitch)
    {
        Assert.Equal(pitch, StandardGuitarTuning.SoundingPitch(new(0, stringNumber, fret, 1)));
    }

    [Fact]
    public void ImportedChordsNavigateAsOneEventAndSingleNotesUseTheImportedTuning()
    {
        var exercise = new TablatureTrack("Drop D", [0, 3, 4], [64, 59, 55, 50, 45, 38],
            [new(0, 6, 0, 1), new(0, 5, 0, 1), new(3, 6, 0, 1)]);
        var cursor = new PracticeCursor(exercise);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, 0.85));
        var dropD = new AudioAnalysisFrame(-20, new PitchEstimate(73.416, 0.95));

        Assert.False(practice.Observe(dropD));
        Assert.False(practice.Observe(dropD));
        Assert.True(cursor.MoveNext());
        Assert.Equal(2, cursor.Index);
        Assert.Equal(1, exercise.MeasureAt(cursor.Current.Beat));
        Assert.True(cursor.MovePreviousMeasure());
        Assert.Equal(0, cursor.Index);
        Assert.True(cursor.MoveNext());
        Assert.False(practice.Observe(dropD));
        Assert.True(practice.Observe(dropD));
        Assert.True(practice.IsComplete);
    }
}
