using Noteriff.Core.Music;

namespace Noteriff.Core.Tests;

public sealed class ChordDictionaryTests
{
    [Fact]
    public void IdentifiesUnnamedVoicingsAndInversionsFromMidi()
    {
        Assert.Equal("Dm", ChordDictionary.Identify([50, 57, 62, 65, 69]));
        Assert.Equal("C/E", ChordDictionary.Identify([52, 55, 60, 64]));
        Assert.Equal("E5/B", ChordDictionary.Identify([47, 52, 59]));
        Assert.Equal("Cmaj9", ChordDictionary.Identify([48, 52, 59, 62]));
        Assert.Null(ChordDictionary.Identify([48, 49, 50]));
    }

    [Fact]
    public void GeneratesPlayableVoicingsInEveryKeyForEveryFamily()
    {
        foreach (var entry in ChordDictionary.Entries)
        {
            var shapes = ChordDictionary.Voicings(entry);
            Assert.True(shapes.Count > 0, $"No diagrams for {entry.Name}.");
            foreach (var shape in shapes)
            {
                Assert.Equal(6, shape.Strings.Count);
                Assert.All(shape.Strings.Where(course => course.Fret > 0),
                    course => Assert.InRange(course.Finger.GetValueOrDefault(), 1, 4));
            }
        }

        var f5 = ChordDictionary.Entries.Single(entry => entry.Name == "F5");
        var powerShapes = ChordDictionary.Voicings(f5);
        Assert.Contains(powerShapes, shape => shape.Name == "F5/C");
        Assert.Contains(powerShapes, shape => shape.Name == "F5" && shape.Strings.Count(course => course.Fret is not null) == 2);
        Assert.Contains(powerShapes, shape => shape.Name == "F5" && shape.Strings.Count(course => course.Fret is not null) == 3);
    }
}
