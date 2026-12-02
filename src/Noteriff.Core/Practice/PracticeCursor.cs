using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.Core.Practice;

public sealed class PracticeCursor
{
    private const double HarmonicTailBeats = 1;

    private readonly record struct Step(int Index, TabNote Note, long[] Pitches, ChordTarget? Chord, string? UnsupportedTechnique,
        bool IsUnison = false, bool IsMixedStrum = false, RingingNoteTarget? RingingNote = null, bool RepeatsRingingPitch = false,
        IReadOnlyList<double>? BendTargets = null, bool IsBendChord = false);
    private readonly Step[] _steps;
    private int _position;
    private int _firstStep;
    private int? _loopLastStep;
    private int LastStep => _loopLastStep ?? _steps.Length - 1;

    public PracticeCursor(TablatureTrack exercise)
    {
        Track = exercise;
        var steps = new List<Step>();
        var attacks = new List<TabNote>(3);
        var ringing = new TabNote?[TablatureTrack.StringCount];
        for (var index = 0; index < exercise.Notes.Count;)
        {
            var beat = exercise.Notes[index].Beat;
            var firstIndex = -1;
            attacks.Clear();
            do
            {
                var note = exercise.Notes[index++];
                if (firstIndex < 0 && !note.IsGraceNote)
                    firstIndex = index - 1;
                if (note.IsPracticeAttack)
                    attacks.Add(note);
                else if (note is { IsTieContinuation: true, IsGraceNote: false } &&
                    ringing[note.StringNumber - 1] is { } held &&
                    held.Fret == note.Fret && note.Beat <= held.Beat + held.Duration + 1e-9)
                {
                    var end = Math.Max(held.Beat + held.Duration, note.Beat + note.Duration);
                    ringing[note.StringNumber - 1] = held with { Duration = end - held.Beat };
                }
            } while (index < exercise.Notes.Count && exercise.Notes[index].Beat == beat);

            if (attacks.Count == 0)
                continue;

            var mutedOnly = attacks.All(note => note.IsDead);
            var mixed = !mutedOnly && attacks.Any(note => note.IsDead);
            IReadOnlyList<TabNote> targets = mixed ? attacks.Where(note => !note.IsDead).ToArray() : attacks;
            var bendChord = targets.Count > 1 && targets.Any(note => note.Bend is not null);
            // The chord detector checks the opening voicing at semitone resolution.
            var pitches = targets.Select(note => bendChord ? BendOpeningMidi(exercise, note) : exercise.MidiPitch(note))
                .Order().ToArray();
            var canMatchTogether = attacks.Count is >= 2 and <= TablatureTrack.StringCount && pitches[^1] <= 127 &&
                attacks.All(note => note.UnsupportedTechnique is null);
            var chord = canMatchTogether ? FindChord(pitches, mutedOnly) : null;
            if (bendChord && chord is { AllowsMutedStrum: false })
                chord = WithBentVoicings(chord, exercise, targets);
            var singleTarget = canMatchTogether && !mutedOnly && pitches.All(pitch => pitch == pitches[0]);
            var unsupported = attacks.Count > 1 && chord is null && !singleTarget ? "акорд" : targets[0].UnsupportedTechnique;
            var target = targets[0];
            RingingNoteTarget? ringingNote = null;
            var repeatsRingingPitch = false;
            if (attacks.Count == 1 && !mutedOnly && unsupported is null && target.Bend is null && target.NaturalHarmonicMidi is null)
            {
                var pitch = pitches[0];
                var otherStringRinging = false;
                var releasedLowerOpenString = false;
                var markedLetRing = target.IsLetRing;
                var harmonicSources = new HashSet<int>();
                var nearbyPitches = new HashSet<int>();
                foreach (var sounding in ringing)
                {
                    if (sounding is not { } held)
                        continue;

                    var heldPitch = exercise.MidiPitch(held);
                    var remaining = held.Beat + held.Duration - beat;
                    // A recently ended low string can still supply an overtone of the next note.
                    if ((held.IsLetRing || remaining >= -HarmonicTailBeats - 1e-9) && IsHarmonicOf(pitch, heldPitch))
                        harmonicSources.Add((int)heldPitch);
                    if (!held.IsLetRing && remaining <= 1e-9)
                    {
                        releasedLowerOpenString |= remaining >= -HarmonicTailBeats - 1e-9 &&
                            held.Fret == 0 && held.StringNumber >= 5 && held.StringNumber > target.StringNumber &&
                            heldPitch < pitch && steps.Count > 0 && steps[^1].Chord is null && steps[^1].Note.Beat == held.Beat;
                        continue;
                    }

                    otherStringRinging |= held.StringNumber != target.StringNumber;
                    markedLetRing |= held.IsLetRing;
                    repeatsRingingPitch |= pitch == heldPitch;
                    if (Math.Abs(pitch - heldPitch) is > 0 and <= 2)
                        nearbyPitches.Add((int)heldPitch);
                }

                if (otherStringRinging && pitch is >= 0 and <= 127)
                    ringingNote = new RingingNoteTarget((int)pitch, !markedLetRing || repeatsRingingPitch || harmonicSources.Count > 0,
                        nearbyPitches.ToArray(), harmonicSources.ToArray());
                else if (releasedLowerOpenString && pitch is >= 0 and <= 127)
                    ringingNote = new RingingNoteTarget((int)pitch, harmonicSources.Count > 0,
                        nearbyPitches.ToArray(), harmonicSources.ToArray(), TailOnly: true);
            }
            else if (!mixed && chord is { IsOctave: false, AllowsMutedStrum: false } &&
                steps.Count > 0 && steps[^1] is { IsMixedStrum: false, Chord: { IsOctave: false, AllowsMutedStrum: false } previous } &&
                chord.Pitches.Any(previous.Pitches.Contains))
            {
                // Detect an attack on a new chord tone even when the overall envelope is flat.
                var newPitch = chord.Pitches.FirstOrDefault(pitch =>
                    previous.Pitches.All(held => pitch != held && !IsHarmonicOf(pitch, held)), -1);
                if (newPitch >= 0)
                {
                    var neighbors = previous.Pitches.Where(pitch => Math.Abs(pitch - newPitch) <= 2).ToArray();
                    ringingNote = new RingingNoteTarget(newPitch, RequiresNewPluck: false, neighbors);
                }
            }

            steps.Add(new Step(firstIndex, targets[0], pitches, chord, unsupported,
                IsUnison: singleTarget && !mixed, IsMixedStrum: mixed && unsupported is null,
                RingingNote: ringingNote, RepeatsRingingPitch: repeatsRingingPitch,
                BendTargets: targets.Count == 1 && !mutedOnly ? GetBendTargets(target) : null,
                IsBendChord: bendChord && unsupported is null));
            foreach (var attack in attacks)
                ringing[attack.StringNumber - 1] = attack is { IsDead: false, Bend: null, UnsupportedTechnique: null }
                    ? attack : null;
        }

        HasPracticeSteps = steps.Count > 0 || !exercise.Notes.Any(note => note.IsGraceNote);
        // Keep a display position even for an excerpt without any new attacks.
        if (steps.Count == 0)
            steps.Add(new Step(0, exercise.Notes[0], [], null, "продовження попередньої ноти"));
        _steps = steps.ToArray();
    }

    public TablatureTrack Track { get; }
    public bool HasPracticeSteps { get; }
    public int Index => _steps[_position].Index;
    public TabNote Current => _steps[_position].Note;
    internal ReadOnlySpan<long> AttackPitches => _steps[_position].Pitches;
    public ChordTarget? Chord => _steps[_position].Chord;
    public bool IsSingleMutedNote => Current.IsDead && Chord is null && UnsupportedTechnique is null;
    public IReadOnlyList<double> BendTargets => _steps[_position].BendTargets ?? [];
    public bool IsBendChord => _steps[_position].IsBendChord;
    // The notes before A were not played in this pass.
    public RingingNoteTarget? RingingNote => LoopBeats is not null && _position == _firstStep ? null : _steps[_position].RingingNote;
    internal bool RepeatsRingingPitch => _steps[_position].RepeatsRingingPitch;
    public bool IsUnison => _steps[_position].IsUnison;
    public bool IsMixedStrum => _steps[_position].IsMixedStrum;
    public string? UnsupportedTechnique => _steps[_position].UnsupportedTechnique;
    public (double Start, double End)? LoopBeats { get; private set; }

    public bool CanMovePrevious => _position > _firstStep;
    public bool FollowsSamePitchOnDifferentString => CanMovePrevious &&
        _steps[_position - 1] is { Pitches.Length: 1 } previous && AttackPitches.Length == 1 &&
        previous.Note.StringNumber != Current.StringNumber && previous.Pitches[0] == AttackPitches[0];
    public bool CanMoveNext => _position < LastStep;
    internal double? NextBeat => CanMoveNext ? _steps[_position + 1].Note.Beat : null;
    internal double? PreviousBeat => CanMovePrevious ? _steps[_position - 1].Note.Beat : null;
    private double CurrentMeasureStart => Track.MeasureBoundary(Track.MeasureAt(Current.Beat));
    public bool CanMovePreviousMeasure => _steps[_firstStep].Note.Beat < CurrentMeasureStart;

    public bool MovePrevious() => CanMovePrevious && MoveTo(_position - 1);
    public bool MoveNext() => CanMoveNext && MoveTo(_position + 1);
    public bool Restart() => MoveTo(_firstStep);

    public bool TrySetLoop(int firstMeasure, int lastMeasure)
    {
        if (!HasPracticeSteps || firstMeasure < 0 || lastMeasure < firstMeasure || lastMeasure >= Track.MeasureCount)
            return false;

        var start = Track.MeasureBoundary(firstMeasure);
        var end = Track.MeasureBoundary(lastMeasure + 1);
        var first = FindStepAtOrAfter(start);
        var afterLast = FindStepAtOrAfter(end);
        if (first == afterLast)
            return false;

        _firstStep = first;
        _loopLastStep = afterLast - 1;
        LoopBeats = (start, end);
        Restart();
        return true;
    }

    public void ClearLoop()
    {
        _firstStep = 0;
        _loopLastStep = null;
        LoopBeats = null;
    }

    public bool SeekToBeat(double beat)
    {
        if (!double.IsFinite(beat))
            throw new ArgumentOutOfRangeException(nameof(beat));
        var next = FindStepAtOrAfter(beat);
        if (next == _steps.Length || (next > 0 &&
            beat - _steps[next - 1].Note.Beat < _steps[next].Note.Beat - beat))
        {
            next--;
        }

        return MoveTo(next);
    }

    public bool SeekToMeasure(int measure)
    {
        measure = Math.Clamp(measure, 0, Track.MeasureCount - 1);
        var next = FindStepAtOrAfter(Track.MeasureBoundary(measure));
        var hasStepInMeasure = next < _steps.Length && _steps[next].Note.Beat < Track.MeasureBoundary(measure + 1);
        if (!hasStepInMeasure && measure < Track.MeasureAt(Current.Beat))
            next--;

        return MoveTo(Math.Clamp(next, 0, _steps.Length - 1));
    }

    private int FindStepAtOrAfter(double beat)
    {
        var first = 0;
        var end = _steps.Length;
        while (first < end)
        {
            var middle = first + (end - first) / 2;
            if (_steps[middle].Note.Beat < beat)
                first = middle + 1;
            else
                end = middle;
        }

        return first;
    }

    public bool MovePreviousMeasure()
    {
        if (!CanMovePreviousMeasure)
            return false;

        var beforeCurrentMeasure = CurrentMeasureStart;
        var previous = _position - 1;
        while (_steps[previous].Note.Beat >= beforeCurrentMeasure)
            previous--;

        var previousMeasureStart = Track.MeasureBoundary(Track.MeasureAt(_steps[previous].Note.Beat));
        while (previous > _firstStep && _steps[previous - 1].Note.Beat >= previousMeasureStart)
            previous--;
        return MoveTo(previous);
    }

    private static ChordTarget? FindChord(long[] pitches, bool mutedOnly)
    {
        // A doubled note can share its fundamental with a harmonic from another string.
        var required = pitches.Length == 2
            ? pitches.Distinct()
            : pitches.DistinctBy(pitch => pitch % 12);
        var targetPitches = required.Select(pitch => (int)pitch).ToArray();
        return targetPitches.Length >= 2 ? new ChordTarget(targetPitches) { AllowsMutedStrum = mutedOnly } : null;
    }

    private static long BendOpeningMidi(TablatureTrack track, TabNote note) => track.MidiPitch(note) +
        (note.BendContour is { Count: > 0 } contour ? (long)Math.Ceiling(contour[0] - .5) : 0);

    private static ChordTarget WithBentVoicings(ChordTarget chord, TablatureTrack track, IReadOnlyList<TabNote> notes)
    {
        var opening = new ChordTone[chord.Pitches.Count];
        var peak = new ChordTone[chord.Pitches.Count];
        for (var index = 0; index < chord.Pitches.Count; index++)
        {
            var pitch = chord.Pitches[index];
            var note = notes.Where(note => BendOpeningMidi(track, note) == pitch)
                .MinBy(note => note.Articulation.HasFlag(NoteArticulation.Ghost));
            var quiet = note.Articulation.HasFlag(NoteArticulation.Ghost);
            opening[index] = new ChordTone(pitch, quiet);
            peak[index] = new ChordTone(note.Bend is { } bend ? track.MidiPitch(note) + bend.Semitones : pitch, quiet);
        }
        Array.Sort(peak, (left, right) => left.Midi.CompareTo(right.Midi));
        // If two voices converge on one pitch, a single sounding string is ambiguous.
        var canCheckPeak = !peak.SequenceEqual(opening) &&
            peak.Zip(peak.Skip(1), (lower, upper) => upper.Midi - lower.Midi).All(gap => gap >= 1);
        return chord with { BendOpening = opening, BendPeak = canCheckPeak ? peak : null };
    }

    private static bool IsHarmonicOf(long pitch, long lower)
    {
        var ratio = Math.Pow(2, (pitch - lower) / 12.0);
        var harmonic = Math.Round(ratio);
        return harmonic >= 2 && Math.Abs(12 * Math.Log2(ratio / harmonic)) <= 0.5;
    }

    private static IReadOnlyList<double>? GetBendTargets(TabNote note)
    {
        if (note.Bend is not { } bend)
            return null;
        if (note.BendContour is not { Count: > 0 } contour)
        {
            return bend.Motion switch
            {
                BendMotion.Rise => [0, bend.Semitones],
                BendMotion.RiseAndRelease => [0, bend.Semitones, 0],
                _ => null
            };
        }

        // Keep the entrance, the largest change from it, and the ending pitch.
        var start = contour[0];
        var end = contour[^1];
        var turningPoint = contour.MaxBy(offset => Math.Abs(offset - start));
        if (turningPoint == start)
            return [start];
        return turningPoint == end ? [start, end] : [start, turningPoint, end];
    }

    private bool MoveTo(int position)
    {
        position = Math.Clamp(position, _firstStep, LastStep);
        if (position == _position)
            return false;
        _position = position;
        return true;
    }
}
