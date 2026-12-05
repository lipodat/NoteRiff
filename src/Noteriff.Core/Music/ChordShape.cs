namespace Noteriff.Core.Music;

public readonly record struct ChordString(int? Fret, int? Finger);

public sealed class ChordShape
{
    private static readonly (string Frets, string Fingers)[] OpenShapes =
    [
        ("x32010", "x32010"), ("xx0232", "xx0132"), ("xx0231", "xx0231"),
        ("022100", "023100"), ("022000", "023000"), ("320003", "210003"),
        ("x02220", "x01230"), ("x02210", "x02310")
    ];
    private static readonly (string Frets, string Fingers)[] BarreShapes =
    [
        ("022100", "134211"), ("022000", "134111"),
        ("x02210", "x13421"), ("x02220", "x12341"), ("x0222x", "x1234x"),
        ("x0202x", "x1314x")
    ];

    internal ChordShape(string? name, ChordString[] strings, bool isArpeggio = false)
    {
        Name = name;
        Strings = Array.AsReadOnly(strings);
        IsArpeggio = isArpeggio;
    }

    public string? Name { get; }
    public bool IsArpeggio { get; }
    // From the thickest string to the thinnest.
    public IReadOnlyList<ChordString> Strings { get; }

    public static ChordShape? Create(TablatureTrack track, int firstNoteIndex) =>
        Create(track, firstNoteIndex, attacksOnly: false);

    internal static ChordShape? ForPractice(TablatureTrack track, int firstNoteIndex) =>
        Create(track, firstNoteIndex, attacksOnly: true);

    private static ChordShape? Create(TablatureTrack track, int firstNoteIndex, bool attacksOnly)
    {
        var beat = track.Notes[firstNoteIndex].Beat;
        if (firstNoteIndex + 1 == track.Notes.Count || track.Notes[firstNoteIndex + 1].Beat != beat)
            return null;

        var strings = new ChordString[TablatureTrack.StringCount];
        var pitches = new List<long>(TablatureTrack.StringCount);
        for (var index = firstNoteIndex; index < track.Notes.Count && track.Notes[index].Beat == beat; index++)
        {
            var note = track.Notes[index];
            if (note.IsDead || note.IsGraceNote || attacksOnly && !note.IsPracticeAttack)
                continue;

            strings[TablatureTrack.StringCount - note.StringNumber] = new ChordString(note.Fret, note.LeftHandFinger);
            if (note.Bend is null && note.UnsupportedTechnique is null)
                pitches.Add(track.MidiPitch(note));
        }

        var playedCount = strings.Count(course => course.Fret is not null);
        if (playedCount < 2)
            return null;

        var name = pitches.Count == playedCount ? ChordDictionary.Identify(pitches) : null;
        if (attacksOnly && name is null)
            return null;
        FillPracticeFingers(strings, name);
        return new ChordShape(name, strings);
    }

    internal static void FillPracticeFingers(ChordString[] strings, string? name)
    {
        var suggestion = SuggestFingers(strings, name);
        if (suggestion is null && name is not null && ChordDictionary.IsBasicName(name))
        {
            var frets = strings.Select(course => course.Fret ?? -1).ToArray();
            var stopped = frets.Where(fret => fret > 0).ToArray();
            if (stopped.Length > 0 && stopped.Max() - stopped.Min() <= 3)
            {
                var lowest = stopped.Min();
                // A movable shape can omit strings or keep an open bass outside its barre.
                if (stopped.Length >= 3)
                {
                    foreach (var (pattern, fingers) in BarreShapes)
                    {
                        if (!frets.Select((fret, index) => fret switch
                            {
                                0 => pattern[index] == 'x',
                                > 0 => pattern[index] != 'x' && fret == lowest + pattern[index] - '0',
                                _ => true
                            }).All(matches => matches))
                            continue;
                        suggestion = fingers;
                        break;
                    }
                }
                if (suggestion is null && ChordVoicings.TryFingers(frets, out var playable))
                    suggestion = new string(playable.Select(course => (char)('0' + (course.Finger ?? 0))).ToArray());
            }
        }
        FillMissingFingers(strings, suggestion);
    }

    internal static void FillMissingFingers(ChordString[] strings, string? suggestion)
    {
        // A complete suggested fingering should agree with any fingers explicitly given in the file.
        if (suggestion is not null && strings.Select((course, index) => (course, index))
                .All(item => item.course.Fret is not > 0 || item.course.Finger is null ||
                    item.course.Finger == suggestion[item.index] - '0'))
        {
            for (var index = 0; index < strings.Length; index++)
                if (strings[index].Fret is > 0 && strings[index].Finger is null)
                    strings[index] = strings[index] with { Finger = suggestion[index] - '0' };
        }
    }

    internal static string? SuggestFingers(ChordString[] strings, string? name)
    {
        var firstFret = strings.Min(course => course.Fret ?? int.MaxValue);
        var patterns = firstFret == 0 ? OpenShapes : BarreShapes;
        foreach (var (frets, fingers) in patterns)
        {
            if (strings.Select((course, index) => (course, index)).All(item =>
                    item.course.Fret == (frets[item.index] == 'x' ? (int?)null : firstFret + frets[item.index] - '0')))
                return fingers;
        }

        var root = Array.FindIndex(strings, course => course.Fret is not null);
        var count = strings.Count(course => course.Fret is not null);
        if (name?.EndsWith('5') != true || root > 2 || count is < 2 or > 3 || strings[root + 1].Fret != firstFret + 2 ||
            (count == 3 && strings[root + 2].Fret != firstFret + 2) || strings[root].Fret != firstFret)
            return null;

        // Usual movable power-chord shape on the bass strings.
        var powerFingers = "xxxxxx".ToCharArray();
        powerFingers[root] = firstFret == 0 ? '0' : '1';
        powerFingers[root + 1] = firstFret == 0 ? '1' : '3';
        if (count == 3)
            powerFingers[root + 2] = firstFret == 0 ? '1' : '4';
        return new string(powerFingers);
    }
}
