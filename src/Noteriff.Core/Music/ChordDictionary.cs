namespace Noteriff.Core.Music;

public enum ChordCategory { Power, Triad, SixthOrSeventh, Extended }

public sealed record ChordEntry(int Root, ChordFamily Family)
{
    public string Name => ChordDictionary.PitchName(Root) + Family.Suffix;
}

public sealed class ChordFamily
{
    internal ChordFamily(string suffix, string description, int[] intervals, int[]? guitarIntervals)
    {
        Suffix = suffix;
        Description = description;
        FullMask = ChordDictionary.Mask(intervals);
        GuitarMask = guitarIntervals is null ? FullMask : ChordDictionary.Mask(guitarIntervals);
        Category = intervals.Length switch
        {
            2 => ChordCategory.Power,
            3 => ChordCategory.Triad,
            4 when suffix is not ("add9" or "m(add9)") => ChordCategory.SixthOrSeventh,
            _ => ChordCategory.Extended
        };
    }

    public string Suffix { get; }
    public string Description { get; }
    public ChordCategory Category { get; }
    internal int FullMask { get; }
    internal int GuitarMask { get; }
}

public static class ChordDictionary
{
    private static readonly string[] PitchNames = ["C", "C♯", "D", "E♭", "E", "F", "F♯", "G", "A♭", "A", "B♭", "B"];
    private static readonly ChordFamily[] Families =
    [
        new("5", "Паверкорд", [0, 7], null),
        new("", "Мажор", [0, 4, 7], null),
        new("m", "Мінор", [0, 3, 7], null),
        new("dim", "Зменшений", [0, 3, 6], null),
        new("aug", "Збільшений", [0, 4, 8], null),
        new("sus2", "Заміна терції секундою", [0, 2, 7], null),
        new("sus4", "Заміна терції квартою", [0, 5, 7], null),
        new("6", "Мажор із секстою", [0, 4, 7, 9], null),
        new("m6", "Мінор із секстою", [0, 3, 7, 9], null),
        new("7", "Домінантсептакорд", [0, 4, 7, 10], [0, 4, 10]),
        new("maj7", "Мажорний септакорд", [0, 4, 7, 11], [0, 4, 11]),
        new("m7", "Мінорний септакорд", [0, 3, 7, 10], [0, 3, 10]),
        new("m(maj7)", "Мінор із великою септимою", [0, 3, 7, 11], [0, 3, 11]),
        new("dim7", "Зменшений септакорд", [0, 3, 6, 9], null),
        new("m7♭5", "Напівзменшений септакорд", [0, 3, 6, 10], null),
        new("7sus4", "Септакорд із квартою", [0, 5, 7, 10], null),
        new("7♭5", "Домінантсептакорд зі зниженою квінтою", [0, 4, 6, 10], null),
        new("7♯5", "Домінантсептакорд із підвищеною квінтою", [0, 4, 8, 10], null),
        new("add9", "Мажор із ноною", [0, 2, 4, 7], null),
        new("m(add9)", "Мінор із ноною", [0, 2, 3, 7], null),
        new("6/9", "Мажор із секстою та ноною", [0, 2, 4, 7, 9], [0, 2, 4, 9]),
        new("9", "Домінантнонакорд", [0, 2, 4, 7, 10], [0, 2, 4, 10]),
        new("maj9", "Мажорний нонакорд", [0, 2, 4, 7, 11], [0, 2, 4, 11]),
        new("m9", "Мінорний нонакорд", [0, 2, 3, 7, 10], [0, 2, 3, 10]),
        new("7♭9", "Домінантсептакорд зі зниженою ноною", [0, 1, 4, 7, 10], [0, 1, 4, 10]),
        new("7♯9", "Домінантсептакорд із підвищеною ноною", [0, 3, 4, 7, 10], [0, 3, 4, 10]),
        new("11", "Домінантовий ундецимакорд", [0, 2, 4, 5, 7, 10], [0, 4, 5, 10]),
        new("m11", "Мінорний ундецимакорд", [0, 2, 3, 5, 7, 10], [0, 3, 5, 10]),
        new("13", "Домінантовий терцдецимакорд", [0, 2, 4, 5, 7, 9, 10], [0, 4, 9, 10]),
        new("maj13", "Мажорний терцдецимакорд", [0, 2, 4, 5, 7, 9, 11], [0, 4, 9, 11]),
        new("m13", "Мінорний терцдецимакорд", [0, 2, 3, 5, 7, 9, 10], [0, 3, 9, 10])
    ];

    public static IReadOnlyList<ChordEntry> Entries { get; } = Array.AsReadOnly(Enumerable.Range(0, 12)
        .SelectMany(root => Families.Select(family => new ChordEntry(root, family))).ToArray());
    public static IReadOnlyList<string> BasicNames => ChordVoicings.Basics;

    public static string PitchName(int pitchClass) => PitchNames[pitchClass % 12];

    public static string? Identify(IEnumerable<long> midiPitches)
    {
        var pitches = midiPitches.Order().Select(pitch => (int)(pitch % 12)).Distinct().ToArray();
        if (pitches.Length < 2)
            return null;

        var bass = pitches[0];
        foreach (var useShortForm in new[] { false, true })
        foreach (var root in pitches)
        {
            var mask = Mask(pitches.Select(pitch => (pitch - root + 12) % 12));
            foreach (var family in Families)
            {
                var matches = useShortForm
                    ? family.GuitarMask != family.FullMask && (mask & family.GuitarMask) == family.GuitarMask &&
                      (mask & ~family.FullMask) == 0
                    : mask == family.FullMask;
                if (matches)
                    return PitchName(root) + family.Suffix + (root == bass ? "" : $"/{PitchName(bass)}");
            }
        }
        return null;
    }

    public static IReadOnlyList<ChordShape> Voicings(ChordEntry entry) => ChordVoicings.Create(entry);

    internal static bool IsBasicName(string name)
    {
        var slash = name.IndexOf('/');
        var rootLength = name.Length > 1 && name[1] is '♯' or '♭' ? 2 : 1;
        var quality = name.AsSpan(rootLength, (slash < 0 ? name.Length : slash) - rootLength);
        return quality is "" or "m" or "5" or "7" or "maj7" or "m7" or "sus2" or "sus4";
    }

    internal static int Mask(IEnumerable<int> intervals)
    {
        var mask = 0;
        foreach (var interval in intervals)
            mask |= 1 << interval;
        return mask;
    }

}
