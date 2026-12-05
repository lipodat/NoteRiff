using Noteriff.Core.Music;

namespace Noteriff.Core.Tests;

public sealed class PracticeChordHintsTests
{
    [Fact]
    public void NamesAndFingersEachChordInAMixedPickingPattern()
    {
        var track = new TablatureTrack("Mixed picking", [0, 4, 8, 12], [64, 59, 55, 50, 45, 40],
        [
            new(0, 5, 5, 1.25), new(.75, 4, 7, 1.25), new(1.5, 3, 7, .5), new(1.5, 2, 7, .5),
            new(2, 5, 3, 1.25), new(2.75, 4, 5, 1.25), new(3.5, 3, 5, .5), new(3.5, 2, 5, .5),
            new(4, 6, 3, 1.25), new(4.75, 4, 5, 1.25), new(5.5, 3, 4, .5), new(5.5, 2, 3, .5),
            new(6, 5, 2, 1.25), new(6.75, 4, 4, 1.25), new(7.5, 3, 2, .5), new(7.5, 2, 4, .5),
            new(8, 6, 0, 4), new(9, 5, 7, .5), new(9.5, 4, 9, .5),
            new(10, 3, 9, 2), new(10.5, 2, 8, 1.5), new(10.5, 1, 7, 1.5)
        ]);
        var hints = new PracticeChordHints(track);

        Assert.Equal("D", hints.At(0).Current?.Name);
        Assert.Equal("C", hints.At(0).Next?.Name);
        Assert.Equal("C", hints.At(6).Current?.Name);
        Assert.Equal("G", hints.At(8).Current?.Name);
        Assert.Equal("B7", hints.At(12).Current?.Name);
        Assert.Equal("Em", hints.At(16).Current?.Name);
        Assert.Equal("Em", hints.AtBeat(10.5, 12).Current?.Name);
        Assert.Equal(new int?[] { 1, 3, 1, 4 }, track.Notes.Skip(12).Take(4).Select(hints.FingerAt));
        Assert.Equal(new int?[] { null, 1, 3, 4, 2, 1 }, track.Notes.Skip(16).Select(hints.FingerAt));
        Assert.All(track.Notes.Take(16), note => Assert.InRange(hints.FingerAt(note) ?? 0, 1, 4));
    }

    [Theory]
    [InlineData(1, "F5")]
    [InlineData(5, "A5")]
    public void NamesAndFingersPowerChordsAtDifferentPositions(int fret, string name)
    {
        var track = new TablatureTrack("Power chords", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 6, fret, 1), new(0, 5, fret + 2, 1), new(2, 6, fret, 2), new(3, 5, fret + 2, 1)]);
        var hints = new PracticeChordHints(track);

        Assert.All(Enumerable.Range(0, 4), index => Assert.Equal(name, hints.At(index).Current?.Name));
        Assert.Equal(new int?[] { 1, 3, 1, 3 }, track.Notes.Select(hints.FingerAt));
    }

    [Fact]
    public void DoesNotLabelTwoSeparatedMelodyNotesAsAPowerChord()
    {
        var track = new TablatureTrack("Melody", 1, [new(0, 6, 1, 1), new(1, 5, 3, 1)]);
        var hints = new PracticeChordHints(track);

        Assert.Equal((null, null), hints.At(0));
        Assert.Equal((null, null), hints.At(1));
    }

    [Fact]
    public void PreviewsAnArpeggioPositionAndKeepsItThroughTheMeasure()
    {
        var track = new TablatureTrack("Arpeggio", 2,
        [
            new(3, 6, 0, .5),
            new(4, 5, 0, .5), new(4.5, 4, 2, .5),
            new(5, 3, 2, .5), new(5.5, 2, 1, .5), new(6, 1, 0, .5)
        ]);

        var hints = new PracticeChordHints(track);
        var position = Assert.IsType<ChordShape>(hints.At(0).Next);
        Assert.True(position.IsArpeggio);
        Assert.Equal("Am", position.Name);
        Assert.Same(position, hints.At(4).Current);
        Assert.Equal(2, hints.FingerAt(track.Notes[2]));
        Assert.Equal(1, hints.FingerAt(track.Notes[4]));
        Assert.Null(hints.FingerAt(track.Notes[5]));
        Assert.Empty(hints.Transitions(0, 8));
    }

    [Fact]
    public void ChangingAFretOnOneStringPreventsASingleArpeggioPosition()
    {
        var track = new TablatureTrack("Melody over arpeggio", 1,
        [
            new(0, 5, 0, .5), new(1, 4, 2, .5), new(1.5, 3, 2, .5),
            new TabNote(2, 2, 1, .5) { LeftHandFinger = 3 }, new(3, 2, 3, .5)
        ]);
        var hints = new PracticeChordHints(track);

        Assert.Null(hints.At(0).Next);
        Assert.Null(hints.At(1).Current);
        Assert.Equal(3, hints.FingerAt(track.Notes[3]));
        Assert.Null(hints.FingerAt(track.Notes[4]));
    }

    [Fact]
    public void ShowsAnUpcomingChordWithoutShowingTiedOrUnrecognizedPairs()
    {
        var track = new TablatureTrack("Practice", [0, 4, 8], [64, 59, 55, 50, 45, 40],
        [
            new TabNote(0, 5, 2, 1) { IsTieContinuation = true }, new(0, 6, 0, 1),
            new(1, 6, 3, .5), new(1, 5, 2, .5),
            new(1.5, 6, 0, .5), new(1.5, 5, 2, .5),
            new(2, 6, 0, .5), new(2, 5, 2, .5),
            new(2.5, 6, 1, .5), new(2.5, 5, 3, .5),
            new(3, 6, 0, .5),
            new(6, 6, 1, .5), new(6, 5, 3, .5)
        ]);

        var hints = new PracticeChordHints(track);
        Assert.Null(hints.At(0).Current);
        Assert.Null(hints.At(2).Current);
        Assert.Equal("E5", hints.At(2).Next!.Name);
        Assert.Equal("E5", hints.At(4).Current!.Name);
        Assert.Equal("F5", hints.At(4).Next!.Name);
        Assert.Null(hints.At(10).Current);
        Assert.Null(hints.At(10).Next);
    }

    [Fact]
    public void PlaybackChangesShapesAtTheirAttacksAndClearsTheCurrentShapeDuringRests()
    {
        var track = new TablatureTrack("Playback", [0, 4, 8], [64, 59, 55, 50, 45, 40],
        [
            new(0, 6, 0, 1), new(0, 5, 2, 1),
            new(1, 6, 0, .5), new(1, 5, 2, .5),
            new(2, 6, 1, 1), new(2, 5, 3, 1),
            new(4, 6, 3, 1), new(4, 5, 5, 1)
        ]);
        var hints = new PracticeChordHints(track);

        Assert.Equal("E5", hints.AtBeat(.75, 8).Current?.Name);
        Assert.Equal("F5", hints.AtBeat(.75, 8).Next?.Name);
        Assert.Null(hints.AtBeat(1.75, 8).Current);
        Assert.Equal("F5", hints.AtBeat(1.75, 8).Next?.Name);
        Assert.Equal("F5", hints.AtBeat(2, 8).Current?.Name);
        Assert.Equal("G5", hints.AtBeat(2, 8).Next?.Name);
        Assert.Null(hints.AtBeat(2, 4).Next);
        Assert.Equal("G5", hints.AtBeat(4, 8).Current?.Name);
        Assert.Equal((null, null), hints.AtBeat(4, 4));
    }

    [Fact]
    public void PlaybackLooksAheadByActualMeasures()
    {
        var track = new TablatureTrack("Mixed meter", [0, 2, 5, 6, 8, 12], [64, 59, 55, 50, 45, 40],
        [
            new(0, 6, 0, 1),
            new(8, 6, 1, 1), new(8, 5, 3, 1)
        ]);
        var hints = new PracticeChordHints(track);

        Assert.Null(hints.AtBeat(1.99, 12).Next);
        Assert.Equal("F5", hints.AtBeat(2, 12).Next?.Name);
    }

    [Fact]
    public void TheBasicChordReferenceStartsWithTheFamiliarOpenCShape()
    {
        var entry = ChordDictionary.Entries.Single(chord => chord.Name == "C");
        Assert.Contains("C", ChordDictionary.BasicNames);
        var first = ChordDictionary.Voicings(entry)[0];
        Assert.Equal(new int?[] { null, 3, 2, 0, 1, 0 }, first.Strings.Select(course => course.Fret));
        Assert.Equal(new int?[] { null, 3, 2, null, 1, null }, first.Strings.Select(course => course.Finger));
    }
}
