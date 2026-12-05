namespace Noteriff.Core.Music;

public sealed class PracticeChordHints
{
    private const int LookAheadMeasures = 3;
    private readonly TablatureTrack _track;
    private readonly SortedList<int, ChordShape> _shapes = [];
    private readonly SortedList<double, ChordShape> _positions = [];
    private readonly Dictionary<double, int> _singleFingers = [];
    private readonly PlaybackAttack[] _attacks;

    private readonly record struct PlaybackAttack(double Beat, double EndBeat, ChordShape? Shape);

    public PracticeChordHints(TablatureTrack track)
    {
        _track = track;
        double? previousBeat = null;
        for (var index = 0; index < track.Notes.Count; index++)
        {
            var note = track.Notes[index];
            if (note.IsGraceNote || previousBeat == note.Beat)
                continue;
            previousBeat = note.Beat;
            if (ChordShape.ForPractice(track, index) is { } shape)
            {
                _shapes.Add(index, shape);
                _positions.Add(note.Beat, shape);
            }
        }

        foreach (var measure in track.Notes.Where(note => note.IsPracticeAttack)
                     .GroupBy(note => track.MeasureAt(note.Beat)))
        {
            var attacks = measure.GroupBy(note => note.Beat).Select(group => group.ToArray()).ToArray();
            if (AddArpeggioPosition(attacks))
                continue;

            var start = 0;
            var foundPosition = false;
            for (var index = 1; index < attacks.Length; index++)
            {
                // A new bass note after the upper strings can start another chord in the same measure.
                if (attacks[index] is not [{ StringNumber: >= 4 }] ||
                    !attacks[index - 1].All(note => note.StringNumber <= 3))
                    continue;
                foundPosition |= AddArpeggioPosition(attacks[start..index]);
                start = index;
            }
            if (start > 0)
                foundPosition |= AddArpeggioPosition(attacks[start..]);
            if (!foundPosition && attacks.All(attack => attack.Length == 1) && measure.All(CanSuggestFingers))
                SuggestMelodyFingers(measure.ToArray());
        }

        _attacks = track.Notes.Where(note => note.IsPracticeAttack)
            .GroupBy(note => note.Beat)
            .Select(group => new PlaybackAttack(group.Key, group.Key + group.Max(note => note.Duration),
                _positions.GetValueOrDefault(group.Key)))
            .ToArray();
    }

    public int? FingerAt(TabNote note)
    {
        if (note is { Fret: 0 } or { IsDead: true } or { IsTieContinuation: true })
            return null;
        if (note.LeftHandFinger is { } finger)
            return finger;
        if (_positions.TryGetValue(note.Beat, out var position))
        {
            var course = position.Strings[TablatureTrack.StringCount - note.StringNumber];
            if (course.Fret == note.Fret)
                return course.Finger;
        }
        return note.IsPracticeAttack && _singleFingers.TryGetValue(note.Beat, out var suggested) ? suggested : null;
    }

    private void SuggestMelodyFingers(TabNote[] notes)
    {
        var fretted = notes.Where(note => note.Fret > 0).ToArray();
        if (fretted.Select(note => note.Fret).Distinct().Count() < 2)
            return;
        var anchors = fretted.Where(note => note.LeftHandFinger.HasValue)
            .Select(note => note.LeftHandFinger is >= 1 and <= 4 ? note.Fret - note.LeftHandFinger.Value + 1 : 0)
            .Distinct().ToArray();
        var anchor = anchors.Length == 0 ? fretted.Min(note => note.Fret) : anchors[0];
        if (anchors.Length > 1 || anchor < 1 || fretted.Any(note => note.Fret - anchor is < 0 or > 3))
            return;
        foreach (var note in fretted)
            _singleFingers.Add(note.Beat, note.Fret - anchor + 1);
    }

    private static bool CanSuggestFingers(TabNote note) =>
        !note.IsDead && !note.IsHarmonic && !note.NaturalHarmonicMidi.HasValue &&
        note.Bend is null && note.Legato is null && note.SlideIn == SlideDirection.None &&
        note.SlideOut == SlideDirection.None && note.UnsupportedTechnique is null;

    private bool AddArpeggioPosition(TabNote[][] attacks)
    {
        if (attacks.Length < 2 || !attacks.Any(attack => attack.Length == 1))
            return false;
        var notes = attacks.SelectMany(attack => attack).ToArray();
        if (!notes.All(CanSuggestFingers))
            return false;

        var strings = new ChordString[TablatureTrack.StringCount];
        foreach (var group in notes.GroupBy(note => note.StringNumber))
        {
            var frets = group.Select(note => note.Fret).Distinct().ToArray();
            var fingers = group.Select(note => note.LeftHandFinger).OfType<int>().Distinct().ToArray();
            if (frets.Length != 1 || fingers.Length > 1)
                return false;
            strings[TablatureTrack.StringCount - group.Key] = new ChordString(frets[0], fingers.Length == 1 ? fingers[0] : null);
        }

        var pitches = notes.Select(_track.MidiPitch).ToArray();
        var pitchCount = pitches.Select(pitch => pitch % 12).Distinct().Count();
        // A two-pitch riff needs overlapping strings before we infer a power chord.
        if (pitchCount == 2 && !notes.Any(note => note.Beat < attacks[^1][0].Beat &&
                note.Beat + note.Duration > attacks[^1][0].Beat))
            return false;
        var name = ChordDictionary.Identify(pitches);
        if (name is null || !ChordDictionary.IsBasicName(name))
            return false;

        ChordShape.FillPracticeFingers(strings, name);
        if (strings.Any(course => course.Fret is > 0 && course.Finger is null))
            return false;
        var position = new ChordShape(name, strings, isArpeggio: true);
        foreach (var attack in attacks)
            _positions[attack[0].Beat] = position;
        return true;
    }

    public (ChordShape? Current, ChordShape? Next) At(int noteIndex)
    {
        var beat = _track.Notes[noteIndex].Beat;
        var first = 0;
        var end = _positions.Count;
        while (first < end)
        {
            var middle = (first + end) / 2;
            if (_positions.Keys[middle] < beat)
                first = middle + 1;
            else
                end = middle;
        }

        ChordShape? current = null;
        if (first < _positions.Count && _positions.Keys[first] == beat)
            current = _positions.Values[first++];

        var previewUntil = beat + 2;
        for (var index = first; index < _positions.Count && _positions.Keys[index] <= previewUntil; index++)
        {
            var next = _positions.Values[index];
            if (current is null || !current.Strings.SequenceEqual(next.Strings))
                return (current, next);
        }
        return (current, null);
    }

    public (ChordShape? Current, ChordShape? Next) AtBeat(double beat, double endBeat)
    {
        if (beat >= endBeat)
            return (null, null);

        var first = 0;
        var end = _attacks.Length;
        while (first < end)
        {
            var middle = (first + end) / 2;
            if (_attacks[middle].Beat <= beat)
                first = middle + 1;
            else
                end = middle;
        }

        var current = first > 0 && beat < _attacks[first - 1].EndBeat ? _attacks[first - 1].Shape : null;
        var previewMeasure = Math.Min(_track.MeasureCount, _track.MeasureAt(beat) + LookAheadMeasures + 1);
        var previewUntil = Math.Min(endBeat, _track.MeasureBoundary(previewMeasure));
        for (var index = first; index < _attacks.Length && _attacks[index].Beat < previewUntil; index++)
        {
            if (_attacks[index].Shape is { } next && (current is null || !current.Strings.SequenceEqual(next.Strings)))
                return (current, next);
        }
        return (current, null);
    }

    public IEnumerable<ChordShape> Transitions(double firstBeat, double lastBeat)
    {
        ChordShape? previous = null;
        foreach (var (noteIndex, shape) in _shapes)
        {
            var beat = _track.Notes[noteIndex].Beat;
            if (beat < firstBeat)
                continue;
            if (beat >= lastBeat)
                yield break;
            if (previous is not null && previous.Strings.Select(course => course.Fret)
                    .SequenceEqual(shape.Strings.Select(course => course.Fret)))
                continue;

            yield return shape;
            previous = shape;
        }
    }
}
