using Noteriff.Core.Music;

namespace Noteriff.Core.Tests;

public sealed class ChordShapeTests
{
    [Fact]
    public void NamesTheDmBarreAndSuggestsTheFingersOnItsActualFrets()
    {
        var shape = Read([new(0, 5, 5, 1), new(0, 4, 7, 1), new(0, 3, 7, 1), new(0, 2, 6, 1), new(0, 1, 5, 1)]);

        Assert.Equal("Dm", shape.Name);
        Assert.Equal(new int?[] { null, 5, 7, 7, 6, 5 }, shape.Strings.Select(course => course.Fret));
        Assert.Equal(new int?[] { null, 1, 3, 4, 2, 1 }, shape.Strings.Select(course => course.Finger));
    }

    [Theory]
    [InlineData(0, "E5", null, 1)]
    [InlineData(1, "F5", 1, 3)]
    public void NamesPowerChordsAndDistinguishesOpenAndStoppedStrings(int fret, string name, int? rootFinger, int fifthFinger)
    {
        var shape = Read([new(0, 6, fret, 1), new(0, 5, fret + 2, 1)]);

        Assert.Equal(name, shape.Name);
        Assert.Equal(new ChordString(fret, rootFinger), shape.Strings[0]);
        Assert.Equal(new ChordString(fret + 2, fifthFinger), shape.Strings[1]);
        Assert.All(shape.Strings.Skip(2), course => Assert.Null(course.Fret));
    }

    [Fact]
    public void UsesTheSoundingTuningForTheNameAndKeepsTheSameShape()
    {
        var track = new TablatureTrack("Chord", [0, 4], [63, 58, 54, 49, 44, 39],
            [new(0, 6, 1, 1), new(0, 5, 3, 1)]);

        var written = Assert.IsType<ChordShape>(ChordShape.Create(track, 0));
        var standard = Assert.IsType<ChordShape>(ChordShape.Create(track.StandardizeHalfStepDown(), 0));

        Assert.Equal("E5", written.Name);
        Assert.Equal("F5", standard.Name);
        Assert.Equal(written.Strings, standard.Strings);
    }

    [Fact]
    public void PreservesFileFingersWhenTheyDifferFromTheUsualShape()
    {
        var shape = Read([new(0, 6, 1, 1), new TabNote(0, 5, 3, 1) { LeftHandFinger = 4 }]);

        Assert.Equal("F5", shape.Name);
        Assert.Null(shape.Strings[0].Finger);
        Assert.Equal(4, shape.Strings[1].Finger);
    }

    private static ChordShape Read(TabNote[] notes) =>
        Assert.IsType<ChordShape>(ChordShape.Create(new TablatureTrack("Chord", [0, 4], [64, 59, 55, 50, 45, 40], notes), 0));
}
