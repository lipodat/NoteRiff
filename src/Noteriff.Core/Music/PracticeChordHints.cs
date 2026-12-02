namespace Noteriff.Core.Music;

public sealed class PracticeChordHints
{
    private const int LookAheadMeasures = 3;
    private readonly TablatureTrack _track;
    private readonly SortedList<int, ChordShape> _shapes = [];
    private readonly SortedList<int, ChordShape> _positions = [];
    private readonly Dictionary<double, ChordShape> _byBeat = [];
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
                _positions.Add(index, shape);
                _byBeat.Add(note.Beat, shape);
            }
        }

        foreach (var measure in track.Notes.Select((note, index) => (Note: note, Index: index))
                     .GroupBy(item => track.MeasureAt(item.Note.Beat)))
        {
            var notes = measure.Where(item => item.Note.IsPracticeAttack).ToArray();
            var phrase = notes.Select(item => item.Note).ToArray();
            if (phrase.Length < 2 || phrase.Any(note => note.IsDead || note.IsHarmonic || note.NaturalHarmonicMidi.HasValue ||
                    note.Bend is not null || note.Legato is not null || note.SlideIn != SlideDirection.None ||
                    note.SlideOut != SlideDirection.None || note.UnsupportedTechnique is not null) ||
                phrase.Select(note => note.Beat).Distinct().Count() != phrase.Length)
                continue;
            if (ArpeggioPosition(phrase) is not { } position)
            {
                SuggestMelodyFingers(phrase);
                continue;
            }
            foreach (var (note, index) in notes)
            {
                _positions.Add(index, position);
                _byBeat.Add(note.Beat, position);
            }
        }

        _attacks = track.Notes.Where(note => note.IsPracticeAttack)
            .GroupBy(note => note.Beat)
            .Select(group => new PlaybackAttack(group.Key, group.Key + group.Max(note => note.Duration),
                _byBeat.GetValueOrDefault(group.Key)))
            .ToArray();
    }

    public int? FingerAt(TabNote note)
    {
        if (note is { Fret: 0 } or { IsDead: true } or { IsTieContinuation: true })
            return null;
        if (note.LeftHandFinger is { } finger)
            return finger;
        if (_byBeat.TryGetValue(note.Beat, out var position))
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

    private ChordShape? ArpeggioPosition(TabNote[] notes)
    {
        if (notes.Length < 3)
            return null;
        var strings = new ChordString[TablatureTrack.StringCount];
        foreach (var group in notes.GroupBy(note => note.StringNumber))
        {
            var frets = group.Select(note => note.Fret).Distinct().ToArray();
            var fingers = group.Select(note => note.LeftHandFinger).OfType<int>().Distinct().ToArray();
            if (frets.Length != 1 || fingers.Length > 1)
                return null;
            strings[TablatureTrack.StringCount - group.Key] = new ChordString(frets[0], fingers.Length == 1 ? fingers[0] : null);
        }

        var pitches = notes.Select(_track.MidiPitch).Distinct().ToArray();
        if (strings.Count(course => course.Fret.HasValue) < 3 || pitches.Select(pitch => pitch % 12).Distinct().Count() < 3)
            return null;
        var name = ChordDictionary.Identify(pitches);
        if (name is null)
            return null;

        ChordShape.FillMissingFingers(strings, ChordShape.SuggestFingers(strings, name));
        var fretted = strings.Where(course => course.Fret is > 0).Select(course => course.Fret!.Value).ToArray();
        if (fretted.Length > 0 && fretted.Distinct().Count() == fretted.Length && fretted.Max() - fretted.Min() <= 3)
            ChordShape.FillMissingFingers(strings, new string(strings.Select(course => course.Fret is > 0
                ? (char)('1' + course.Fret.Value - fretted.Min()) : '0').ToArray()));

        return new ChordShape(name, strings, isArpeggio: true);
    }

    public (ChordShape? Current, ChordShape? Next) At(int noteIndex)
    {
        var first = 0;
        var end = _positions.Count;
        while (first < end)
        {
            var middle = (first + end) / 2;
            if (_positions.Keys[middle] < noteIndex)
                first = middle + 1;
            else
                end = middle;
        }

        ChordShape? current = null;
        if (first < _positions.Count && _positions.Keys[first] == noteIndex)
            current = _positions.Values[first++];

        var previewUntil = _track.Notes[noteIndex].Beat + 2;
        for (var index = first; index < _positions.Count && _track.Notes[_positions.Keys[index]].Beat <= previewUntil; index++)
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
