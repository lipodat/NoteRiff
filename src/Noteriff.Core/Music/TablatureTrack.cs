namespace Noteriff.Core.Music;

public readonly record struct MeasureMeter(int Numerator, int Denominator)
{
    public static MeasureMeter CommonTime => new(4, 4);
    public double PulseLength => 4.0 / Denominator;
}

public sealed class TablatureTrack
{
    public const int StringCount = 6;
    public const int BeatsPerMeasure = 4;

    public TablatureTrack(string title, int measureCount, IEnumerable<TabNote> notes)
        : this(title, StandardMeasures(measureCount), StandardGuitarTuning.OpenStringPitches, notes, true)
    {
    }

    public TablatureTrack(string title, IReadOnlyList<double> measureBoundaries, IReadOnlyList<int> tuning,
        IEnumerable<TabNote> notes, TempoMap? tempo = null, IReadOnlyList<MeasureMeter>? meters = null)
        : this(title, measureBoundaries, tuning, notes, false, tempo, meters)
    {
    }

    private TablatureTrack(string title, IReadOnlyList<double> measureBoundaries, IReadOnlyList<int> tuning,
        IEnumerable<TabNote> notes, bool monophonic, TempoMap? tempo = null, IReadOnlyList<MeasureMeter>? meters = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(notes);

        _measureBoundaries = measureBoundaries.ToArray();
        _tuning = tuning.ToArray();
        if (_tuning.Length != StringCount || _tuning.Any(pitch => pitch is < 0 or > 127))
            throw new ArgumentException("A track requires six valid MIDI string pitches.", nameof(tuning));
        OpenPitches = Array.AsReadOnly(_tuning);
        if (_measureBoundaries.Length < 2 || _measureBoundaries[0] != 0)
            throw new ArgumentException("A track must start at beat zero.", nameof(measureBoundaries));
        for (var i = 1; i < _measureBoundaries.Length; i++)
            if (!double.IsFinite(_measureBoundaries[i]) || _measureBoundaries[i] <= _measureBoundaries[i - 1])
                throw new ArgumentException("Measure boundaries must increase.", nameof(measureBoundaries));
        _meters = meters?.ToArray();
        if (_meters is not null && (_meters.Length != MeasureCount ||
            _meters.Any(meter => meter.Numerator is < 1 or > 64 || meter.Denominator is < 1 or > 64)))
            throw new ArgumentException("Each measure requires a valid meter.", nameof(meters));

        var orderedNotes = notes.ToArray();
        if (orderedNotes.Length == 0)
            throw new ArgumentException("A track requires at least one note.", nameof(notes));

        double earliestBeat = 0;
        foreach (var note in orderedNotes)
        {
            if (!double.IsFinite(note.Beat) || !double.IsFinite(note.Duration) ||
                note.Beat < earliestBeat || note.Duration <= 0 ||
                note.Beat + note.Duration > _measureBoundaries[^1] + 1e-9 ||
                note.StringNumber is < 1 or > StringCount || note.Fret < 0)
            {
                throw new ArgumentException("Notes must be ordered and within the track.", nameof(notes));
            }

            earliestBeat = monophonic ? note.Beat + note.Duration : note.Beat;
        }

        Title = title;
        Notes = Array.AsReadOnly(orderedNotes);
        Tempo = tempo ?? new TempoMap(120, []);
    }

    private readonly double[] _measureBoundaries;
    private readonly MeasureMeter[]? _meters;
    private readonly int[] _tuning;
    public string Title { get; }
    public int MeasureCount => _measureBoundaries.Length - 1;
    public IReadOnlyList<TabNote> Notes { get; }
    public TempoMap Tempo { get; }
    public IReadOnlyList<int> OpenPitches { get; }
    public bool IsHalfStepDown => _tuning.Zip(StandardGuitarTuning.OpenStringPitches)
        .All(pair => pair.First == pair.Second - 1);

    public TablatureTrack StandardizeHalfStepDown()
    {
        if (!IsHalfStepDown)
            return this;

        return new TablatureTrack(Title, _measureBoundaries, StandardGuitarTuning.OpenStringPitches,
            Notes.Select(note => note with
            {
                NaturalHarmonicMidi = note.NaturalHarmonicMidi + 1,
                WrittenHarmonicMidi = note.WrittenHarmonicMidi + 1
            }), Tempo, _meters);
    }

    public string OpenStringPitch(int stringNumber) => NotePitch.NameFromMidi(_tuning[stringNumber - 1]);

    public TablatureTrack? InTuning(GuitarTuning tuning)
    {
        if (_tuning.SequenceEqual(tuning.OpenPitches))
            return this;

        var offsets = _tuning.Zip(tuning.OpenPitches, (original, target) => original - target).ToArray();
        var notes = new TabNote[Notes.Count];
        for (var index = 0; index < notes.Length; index++)
        {
            var note = Notes[index];
            var offset = offsets[note.StringNumber - 1];
            if (note.IsDead)
            {
                notes[index] = note;
                continue;
            }

            var fret = (long)note.Fret + offset;
            if (fret < 0 || fret > Math.Max(24, note.Fret) || note.NaturalHarmonicMidi is not null && offset != 0)
                return null;

            notes[index] = offset == 0 ? note : note with { Fret = (int)fret, LeftHandFinger = null };
        }
        return new TablatureTrack(Title, _measureBoundaries, tuning.OpenPitches, notes, Tempo, _meters);
    }

    public double MeasureBoundary(int index) => _measureBoundaries[index];
    public const int AllStringsMask = (1 << StringCount) - 1;

    public TablatureTrack? OnStrings(int mask)
    {
        if (mask == AllStringsMask)
            return this;

        var notes = Notes.Where(note => (mask & (1 << (note.StringNumber - 1))) != 0).ToArray();
        return notes.Any(note => note.IsPracticeAttack)
            ? new TablatureTrack(Title, _measureBoundaries, _tuning, notes, Tempo, _meters)
            : null;
    }
    public MeasureMeter MeterAt(int measure) => _meters?[measure] ?? MeasureMeter.CommonTime;

    public TablatureTrack? WithSimplifiedTechniques()
    {
        if (!Notes.Any(note => note.IsHarmonic || note.NaturalHarmonicMidi.HasValue || note.Bend.HasValue || note.IsUnsupportedBend))
            return this;

        var omitted = new HashSet<int>();
        var notes = new List<TabNote>(Notes.Count);
        foreach (var note in Notes)
        {
            if (note.IsHarmonic || note.NaturalHarmonicMidi.HasValue ||
                note.TieOriginId is int origin && omitted.Contains(origin))
            {
                if (note.SourceId is int source)
                    omitted.Add(source);
                continue;
            }

            notes.Add(note with
            {
                Bend = null,
                BendContour = null,
                BendPlayback = null,
                IsUnsupportedBend = false,
                UnsupportedTechnique = note.IsUnsupportedBend ? null : note.UnsupportedTechnique,
                Legato = note.Legato is { } link && omitted.Contains(link.SourceNoteId) ? null : note.Legato
            });
        }

        return notes.Any(note => note.IsPracticeAttack)
            ? new TablatureTrack(Title, _measureBoundaries, _tuning, notes, Tempo, _meters)
            : null;
    }

    public int MeasureAt(double beat)
    {
        var index = Array.BinarySearch(_measureBoundaries, beat);
        return Math.Clamp(index >= 0 ? index : ~index - 1, 0, MeasureCount - 1);
    }

    public long MidiPitch(TabNote note) =>
        (note.NaturalHarmonicMidi ?? note.WrittenHarmonicMidi) is int harmonic
            ? harmonic : (long)_tuning[note.StringNumber - 1] + note.Fret;
    public string SoundingPitch(TabNote note) => NotePitch.NameFromMidi(MidiPitch(note));
    public string StringLabel(int stringNumber) => _tuning[stringNumber - 1] == StandardGuitarTuning.OpenStringPitches[stringNumber - 1]
        ? StandardGuitarTuning.StringLabel(stringNumber)
        : OpenStringPitch(stringNumber);

    private static double[] StandardMeasures(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        return Enumerable.Range(0, count + 1).Select(i => (double)i * BeatsPerMeasure).ToArray();
    }
}
