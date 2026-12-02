using Noteriff.Core.Music;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Exercises;

internal sealed record GuitarExercise(string TitleKey, string DescriptionKey, Func<TablatureTrack> CreateTrack)
{
    internal string Title => T(TitleKey);
    internal string Description => T(DescriptionKey);
}

internal static class ExerciseCatalog
{
    private static readonly int[] StandardTuning = [64, 59, 55, 50, 45, 40];
    internal static GuitarExercise DemoSong { get; } = new("RiffInEMinor", "NoteriffBuiltInSong", SampleExercise.Create);

    internal static IReadOnlyList<GuitarExercise> Exercises { get; } =
    [
        new("Spider1234", "CoordinationAllSixStrings", () => Spider("Spider1234", [1, 2, 3, 4])),
        new("Spider1324", "FingerIndependenceAllSixStrings", () => Spider("Spider1324", [1, 3, 2, 4])),
        new("CMajorScale", "ScalesOneOctave", () => Scale("CMajorScale",
            [(5, 3), (5, 5), (4, 2), (4, 3), (4, 5), (3, 2), (3, 4), (3, 5)])),
        new("AMinorScale", "ScalesNaturalMinor", () => Scale("AMinorScale",
            [(5, 0), (5, 2), (5, 3), (4, 0), (4, 2), (4, 3), (3, 0), (3, 2)])),
        new("AMinorPentatonic", "PentatonicsFifthPosition", () => Scale("AMinorPentatonic",
            [(6, 5), (6, 8), (5, 5), (5, 7), (4, 5), (4, 7), (3, 5), (3, 7), (2, 5), (2, 8), (1, 5), (1, 8)])),
        new("EMinorPentatonic", "PentatonicsOpenStrings", () => Scale("EMinorPentatonic",
            [(6, 0), (6, 3), (5, 0), (5, 2), (4, 0), (4, 2), (3, 0), (3, 2), (2, 0), (2, 3), (1, 0), (1, 3)])),
        new("MinorArpeggioExercise", "MinorArpeggioDescription", () => EighthNotes("MinorArpeggioExercise",
            [(6, 0), (5, 2), (4, 2), (3, 0), (2, 0), (1, 0), (2, 0), (3, 0),
             (4, 2), (3, 0), (2, 0), (1, 0), (2, 0), (3, 0), (4, 2), (5, 2)])),
        new("AlternatingBassExercise", "AlternatingBassDescription", () => EighthNotes("AlternatingBassExercise",
            [(5, 3), (3, 0), (2, 1), (1, 0), (4, 2), (3, 0), (2, 1), (1, 0),
             (5, 0), (3, 2), (2, 1), (1, 0), (4, 2), (3, 2), (2, 1), (1, 0)]))
    ];

    internal static TablatureTrack Chord(ChordShape shape)
    {
        var notes = Enumerable.Range(0, 4).SelectMany(beat => shape.Strings.Select((course, index) => (course, index))
            .Where(item => item.course.Fret is not null)
            .Select(item => new TabNote(beat, TablatureTrack.StringCount - item.index, item.course.Fret!.Value, 1)
            {
                LeftHandFinger = item.course.Finger
            }));
        return new TablatureTrack(shape.Name!, [0, 4], StandardTuning, notes, new TempoMap(80, []));
    }

    internal static TablatureTrack ChordTransitions(TablatureTrack source, IReadOnlyList<ChordShape> shapes, double startBeat)
    {
        var notes = shapes.SelectMany((shape, chordIndex) => shape.Strings.Select((course, stringIndex) => (course, stringIndex))
            .Where(item => item.course.Fret is not null)
            .Select(item => new TabNote(chordIndex * 2, TablatureTrack.StringCount - item.stringIndex, item.course.Fret!.Value, 2)
            {
                LeftHandFinger = item.course.Finger
            }));
        var boundaries = Enumerable.Range(0, (shapes.Count + 1) / 2 + 1).Select(bar => bar * 4.0).ToArray();
        return new TablatureTrack(T("ChordTransitionsFor", source.Title), boundaries, source.OpenPitches, notes,
            new TempoMap(source.Tempo.BeatsPerMinuteAt(startBeat), []));
    }

    private static TablatureTrack Spider(string title, int[] frets) =>
        Scale(title, Enumerable.Range(1, 6).Reverse().SelectMany(number => frets.Select(fret => (number, fret))).ToArray());

    private static TablatureTrack Scale(string title, (int String, int Fret)[] ascending) =>
        EighthNotes(title, ascending.Concat(ascending.Reverse().Skip(1)).ToArray());

    private static TablatureTrack EighthNotes(string title, IReadOnlyList<(int String, int Fret)> sequence)
    {
        var notes = sequence.Select((note, index) => new TabNote(index * .5, note.String, note.Fret, .5));
        var boundaries = Enumerable.Range(0, (sequence.Count + 7) / 8 + 1).Select(bar => bar * 4.0).ToArray();
        return new TablatureTrack(title, boundaries, StandardTuning, notes, new TempoMap(75, []));
    }
}
