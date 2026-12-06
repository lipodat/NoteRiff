using Noteriff.App.Tablature;
using Noteriff.Core.Music;

namespace Noteriff.App.Tests;

public sealed class TablatureLayoutTests
{
    [Fact]
    public void ShortNoteLabelsCanUseTheGapUpToTheNextNoteOnTheirOwnString()
    {
        var layout = new TablatureLayout([
            new TabNote(0, 1, 12, .0625), new TabNote(.125, 2, 7, .125), new TabNote(.25, 1, 10, .125)]);

        Assert.Equal(.25, layout.NextBeatOnString(0));
        Assert.Equal(double.PositiveInfinity, layout.NextBeatOnString(1));
    }

    [Fact]
    public void AShortNoteKeepsEnoughWidthForItsFretLabel()
    {
        var layout = new TablatureLayout([new(0, 6, 12, .03125), new(.03125, 6, 7, .125)]);

        var body = layout.NoteBody(0, 100, 3.125, 62, 24, minimumWidth: 20);
        Assert.Equal(20, body.Width);
        Assert.InRange(body.Left, 100, 101);
    }

    [Theory]
    [InlineData(90, 28)]
    [InlineData(212, 62)]
    [InlineData(380, 94)]
    public void TheSixthStringHasRoomForVibratoBelowTheNote(double height, double top)
    {
        var layout = new TablatureLayout([new(0, 6, 7, 1)]);
        var (firstStringY, gap) = TablatureLayout.StringSpacing(height, top);
        var body = layout.NoteBody(0, 100, 50, firstStringY, gap);

        Assert.True(body.Bottom + 8 < height);
    }

    [Fact]
    public void AGraceNoteSlideConnectsToTheMatchingFretOnItsOwnString()
    {
        var layout = new TablatureLayout(
        [
            new TabNote(3.875, 3, 10, .125) { IsGraceNote = true, SlideOut = SlideDirection.Up, SlideInterval = 2, IsLegatoSlide = true },
            new(4, 2, 12, 1),
            new TabNote(4, 3, 12, 1) { SlideOut = SlideDirection.Down },
            new(5, 3, 10, 1)
        ]);

        Assert.Equal(2, layout.SlideTargetIndex(0));
        Assert.Null(layout.SlideTargetIndex(2));
    }

    [Fact]
    public void TechniqueSpansFollowWrittenNotesAcrossSimultaneousStringsWithoutBridgingRests()
    {
        var layout = new TablatureLayout(
        [
            new TabNote(0, 6, 0, .5) { IsPalmMuted = true },
            new TabNote(0, 5, 2, 1) { IsPalmMuted = true },
            new TabNote(.75, 3, 2, 1) { IsLetRing = true },
            new TabNote(1, 6, 0, .25) { IsPalmMuted = true },
            new(1.25, 6, 0, .25),
            new TabNote(1.5, 6, 0, .5) { IsPalmMuted = true, IsLetRing = true }
        ]);

        Assert.Equal([new TechniqueSpan(0, 1.25), new TechniqueSpan(1.5, 2)], layout.PalmMuteSpans);
        Assert.Equal(new TechniqueSpan(.75, 2), Assert.Single(layout.LetRingSpans));
    }

    [Fact]
    public void LegatoConnectorsJoinAdjacentNotesAndLeaveRestsOpen()
    {
        var layout = new TablatureLayout(
        [
            new TabNote(0, 3, 5, .5) { SourceId = 1 },
            new TabNote(.5, 3, 7, .5) { SourceId = 2, Legato = new(1, true) },
            new TabNote(1.5, 3, 5, .5) { SourceId = 3, Legato = new(2, false) }
        ]);

        Assert.True(layout.JoinsLegatoOrigin(1));
        Assert.False(layout.JoinsLegatoOrigin(2));
    }

    [Fact]
    public void TiesFollowTheirSourceNoteEvenWhenAnotherVoicePlaysTheSameFret()
    {
        var layout = new TablatureLayout(
        [
            new TabNote(0, 5, 7, 2) { SourceId = 1 },
            new TabNote(1, 5, 7, 1) { SourceId = 2 },
            new TabNote(2, 5, 7, 1) { SourceId = 3, IsTieContinuation = true, TieOriginId = 1 },
            new TabNote(3, 5, 7, 1) { SourceId = 4, IsTieContinuation = true, TieOriginId = 3 }
        ]);

        Assert.Equal(2, layout.Notes.Count);
        Assert.Equal(4, layout.Notes[0].Duration);
        Assert.Equal(1, layout.Notes[1].Duration);
        var first = layout.NoteBody(0, 0, 480, 0, 42);
        var overlapping = layout.NoteBody(1, 120, 120, 0, 42);
        Assert.True(first.Bottom < overlapping.Top);
    }

    [Fact]
    public void AGraceNoteAtTheEndOfATiedBendLeavesBothNotesAtFullHeight()
    {
        var layout = new TablatureLayout(
        [
            new TabNote(0, 3, 5, 2) { SourceId = 1, Bend = new(2, BendMotion.Rise) },
            new TabNote(2, 3, 5, 2) { SourceId = 2, IsTieContinuation = true, TieOriginId = 1 },
            new TabNote(3.875, 3, 10, .125) { IsGraceNote = true },
            new(4, 3, 12, 1)
        ]);

        Assert.Equal(4, layout.Notes[0].Duration);
        Assert.Equal(3.875, layout.DisplayEnd(0));
        var followingNote = layout.NoteBody(2, 480, 120, 94, 31);
        Assert.Equal(followingNote.Height, layout.NoteBody(0, 0, 465, 94, 31).Height);
        Assert.Equal(followingNote.Height, layout.NoteBody(1, 465, 15, 94, 31).Height);
    }

    [Fact]
    public void NotesUseTheSameTimeScaleAndLeaveSpaceForRests()
    {
        var layout = new TablatureLayout([new(0, 4, 4, .25), new(.75, 4, 5, 2)]);
        var sixteenth = layout.NoteBody(0, 0, 30, 0, 42);
        var half = layout.NoteBody(1, 90, 240, 0, 42);

        Assert.Equal(27, sixteenth.Width);
        Assert.Equal(237, half.Width);
        Assert.Equal(63, half.Left - sixteenth.Right);
    }
}
