using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.Core.Tests;

public sealed class SimplifiedTechniqueTests
{
    [Fact]
    public void SimplificationRemovesHarmonicsAndChecksTheOpeningFretsOfADoubleStop()
    {
        var track = new TablatureTrack("Practice", [0, 4], [64, 59, 55, 50, 45, 40],
        [
            new TabNote(0, 1, 7, 1) { NaturalHarmonicMidi = 83, SourceId = 1 },
            new TabNote(1, 1, 7, 1) { IsTieContinuation = true, TieOriginId = 1 },
            new TabNote(2, 2, 5, 1) { Bend = new StringBend(2, BendMotion.Rise) },
            new TabNote(2, 3, 4, 1)
        ]);

        var simplified = Assert.IsType<TablatureTrack>(track.WithSimplifiedTechniques());
        Assert.Equal(4, simplified.MeasureBoundary(1));
        Assert.Same(track.Tempo, simplified.Tempo);
        Assert.Equal(4, track.Notes.Count);
        var cursor = new PracticeCursor(simplified);
        Assert.Equal(2, cursor.Current.Beat);
        Assert.Equal([59, 64], cursor.Chord!.Pitches);
        Assert.False(cursor.IsBendChord);
        Assert.Null(simplified.Notes[0].Bend);
        Assert.NotNull(track.Notes[2].Bend);
    }
}
