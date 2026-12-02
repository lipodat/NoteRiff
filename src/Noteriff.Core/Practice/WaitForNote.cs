using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.Core.Practice;

public sealed class WaitForNote(PracticeCursor cursor, PitchMatcher matcher)
{
    private const int ConfirmationFrames = 2;
    private const int AttackWindowFrames = 8;
    private const int BendGapFrames = 8;
    private const double BendContinuitySemitones = 0.35;
    private bool _requiresAttack;
    private int _attackFramesLeft;
    private int _matchingFrames;
    private double _lastCents;
    private int _bendStage;
    private int _missingBendFrames;
    private double? _lastBendMidi;
    private int _framesSinceMutedAttack;
    private bool _heardPitchAfterMutedAttack;
    private UInt128 _legatoSource;
    private int _legatoFrames;

    public bool IsPaused { get; private set; }
    public bool IsComplete { get; private set; } = !cursor.HasPracticeSteps;
    public bool RequiresAttack =>
        _requiresAttack || cursor.IsUnison || cursor.IsMixedStrum || cursor.RepeatsRingingPitch ||
        cursor.RingingNote?.RequiresNewPluck == true || cursor.IsSingleMutedNote || cursor.Chord?.AllowsMutedStrum == true;
    public bool WaitingForAttack => RequiresAttack && _bendStage == 0 && _attackFramesLeft == 0;

    public bool Observe(AudioAnalysisFrame reading)
    {
        if (!MatchesCurrent(reading))
            return false;

        Advance(matched: true);
        return true;
    }

    private UInt128 BasicPitchTarget
    {
        get
        {
            if (!cursor.HasPracticeSteps || cursor.UnsupportedTechnique is not null || cursor.Current.Bend is not null ||
                cursor.Current.NaturalHarmonicMidi is not null ||
                (cursor.Current.Legato is not null && cursor.AttackPitches.Length != 1) || cursor.IsBendChord ||
                cursor.IsSingleMutedNote || cursor.IsMixedStrum ||
                cursor.Chord is { AllowsMutedStrum: true } or { IsOctave: true })
                return 0;
            if (cursor.Chord is not { } chord)
                return PitchBit(cursor.Track.MidiPitch(cursor.Current));

            UInt128 target = 0;
            foreach (var pitch in chord.Pitches)
            {
                var bit = PitchBit(pitch);
                if (bit == 0)
                    return 0;
                target |= bit;
            }
            return target;
        }
    }

    public bool SupportsBasicPitch => BasicPitchTarget != 0;

    public bool ObserveBasicPitch(UInt128 active, UInt128 onsets, UInt128 freshPitches = default)
    {
        var target = BasicPitchTarget;
        if (IsPaused || IsComplete || target == 0)
            return false;

        if ((active & target) != target)
        {
            _legatoFrames = 0;
            return false;
        }

        if ((onsets & target) == 0)
        {
            // A linked pull-off or hammer-on can change pitch without producing a separate attack.
            if (_legatoSource == 0 || (active & _legatoSource) != 0)
            {
                _legatoFrames = 0;
                return false;
            }

            if (_legatoFrames == 0 && (freshPitches & target) == 0)
                return false;
            if (++_legatoFrames < ConfirmationFrames)
                return false;
        }

        Advance(matched: true);
        return true;
    }

    private static UInt128 PitchBit(long midi) => midi is >= 21 and <= 108 ? UInt128.One << (int)midi : 0;

    public void ClearBasicPitchTransition() => _legatoFrames = 0;

    public bool RestartLoop()
    {
        if (cursor.LoopBeats is null)
            return false;

        cursor.Restart();
        IsComplete = false;
        RequireFreshAttack();
        return true;
    }

    internal bool MatchesCurrent(AudioAnalysisFrame reading)
    {
        if (IsPaused || IsComplete || cursor.UnsupportedTechnique is not null)
            return false;

        if (cursor.IsSingleMutedNote || cursor.Chord is { AllowsMutedStrum: true })
            return ObserveMutedStrum(reading, cursor.Chord);

        var chord = cursor.Chord;
        var midi = chord?.LowerMidi ?? (cursor.IsBendChord ? cursor.AttackPitches[0] : cursor.Track.MidiPitch(cursor.Current));
        var targets = cursor.BendTargets;
        if (_bendStage > 0 && reading.HasAttack && !ContinuesBendRise(reading.Pitch, midi, targets))
            ClearPendingAudio();

        var spectral = reading.RingingNote;
        var spectralCents = spectral is { Cents: { } detectedCents } detected &&
            ReferenceEquals(detected.Target, cursor.RingingNote) && matcher.IsWithinTolerance(detectedCents)
            ? (double?)detectedCents : null;
        var freshSpectralPitch = spectralCents is not null && spectral is { HasNewPluck: true };

        if (cursor.RingingNote is { RequiresNewPluck: true } ringingTarget)
        {
            if (reading.HasAttack)
                _attackFramesLeft = AttackWindowFrames;
            var freshDirectPitch = _attackFramesLeft > 0 && !cursor.RepeatsRingingPitch &&
                ringingTarget.HarmonicSources is not { Count: > 0 } &&
                reading.Pitch is { } direct && matcher.Matches(direct, ringingTarget.Midi);
            _attackFramesLeft = Math.Max(0, _attackFramesLeft - 1);
            if (freshSpectralPitch)
                return Confirm(spectralCents!.Value);
            if (freshDirectPitch && reading.Pitch is { } pitch)
                return Confirm(pitch.CentsFromMidi(ringingTarget.Midi));

            _matchingFrames = 0;
            return false;
        }

        if (RequiresAttack && _bendStage == 0)
        {
            var ringingPluck = reading.RingingNote is { HasNewPluck: true, Cents: { } cents } ringing &&
                ReferenceEquals(ringing.Target, cursor.RingingNote) && matcher.IsWithinTolerance(cents);
            if (ringingPluck || reading.HasAttack)
                _attackFramesLeft = AttackWindowFrames;
            if (_attackFramesLeft == 0)
            {
                _matchingFrames = 0;
                return false;
            }

            _attackFramesLeft--;
        }

        var isPolyphonic = chord is { IsOctave: false };
        return targets.Count > 0
            ? ObserveBend(reading.Pitch, midi, targets)
            : ObservePitch(reading, chord, midi, isPolyphonic, freshSpectralPitch);
    }

    internal void Advance(bool matched)
    {
        var previousNote = cursor.Current;
        var previousChord = cursor.Chord;
        var previousWasMixed = cursor.IsMixedStrum;
        var previousWasSingleMuted = cursor.IsSingleMutedNote;
        var previousNeededLocalPluck = cursor.RingingNote?.RequiresNewPluck == true;
        var midi = previousChord?.LowerMidi ?? cursor.Track.MidiPitch(cursor.Current);
        var bendEnd = cursor.BendTargets is { Count: > 0 } bendTargets ? midi + bendTargets[^1] : midi;
        var previousPitches = cursor.AttackPitches;
        IsComplete = !cursor.MoveNext();
        var nextChord = cursor.Chord;
        ClearPendingAudio();
        if (matched && !IsComplete && previousPitches.Length == 1 && previousNote.SourceId is int origin &&
            cursor.Current.Legato?.SourceNoteId == origin && cursor.Current.StringNumber == previousNote.StringNumber &&
            cursor.Track.MidiPitch(cursor.Current) != midi)
            _legatoSource = PitchBit(midi);
        // A newly required pitch provides evidence when a chord grows over strings already ringing.
        if (matched && !IsComplete && !previousWasMixed && !cursor.IsMixedStrum &&
            previousChord is { IsOctave: false, AllowsMutedStrum: false } &&
            nextChord is { IsOctave: false, AllowsMutedStrum: false } &&
            previousChord.Pitches.Count < nextChord.Pitches.Count &&
            previousChord.Pitches.All(nextChord.Pitches.Contains))
        {
            _requiresAttack = false;
            return;
        }

        var nextMidi = nextChord?.LowerMidi ?? (cursor.IsBendChord ? cursor.AttackPitches[0] : cursor.Track.MidiPitch(cursor.Current));
        var nextPitch = nextMidi + (cursor.BendTargets is { Count: > 0 } nextTargets ? nextTargets[0] : 0);
        _requiresAttack = !IsComplete && (previousWasSingleMuted || previousNeededLocalPluck && cursor.RingingNote is null ||
            bendEnd == nextPitch ||
            nextPitch == Math.Truncate(nextPitch) && previousPitches.Contains((long)nextPitch));
        if (!IsComplete && !_requiresAttack && nextChord is { IsOctave: false })
        {
            foreach (var pitch in nextChord.Pitches)
            {
                if (!previousPitches.Contains(pitch) && bendEnd != pitch)
                    continue;

                _requiresAttack = true;
                break;
            }
        }
    }

    private bool ObservePitch(AudioAnalysisFrame reading, ChordTarget? chord, long midi, bool isPolyphonic, bool freshSpectralPitch = false)
    {
        if (isPolyphonic && reading.Chord == chord)
            return Confirm(0);
        if (!isPolyphonic)
        {
            if (reading.Pitch is { } pitch && matcher.Matches(pitch, midi))
                return Confirm(pitch.CentsFromMidi(midi));
            if (reading.RingingNote is { Cents: { } cents } spectral && ReferenceEquals(cursor.RingingNote, spectral.Target) &&
                matcher.IsWithinTolerance(cents) && (!spectral.Target.TailOnly || freshSpectralPitch))
            {
                return Confirm(cents);
            }
        }

        _matchingFrames = 0;
        return false;
    }

    private bool ObserveMutedStrum(AudioAnalysisFrame reading, ChordTarget? chord)
    {
        if (reading.HasAttack)
        {
            ClearPendingAudio();
            _attackFramesLeft = AttackWindowFrames;
        }
        if (_attackFramesLeft == 0)
            return false;

        _attackFramesLeft--;
        _framesSinceMutedAttack++;
        // Give a ringing string time to show a pitch after the noisy pick transient.
        if (_framesSinceMutedAttack > 1 && (reading.Pitch is not null || reading.Chord is not null))
            _heardPitchAfterMutedAttack = true;

        return chord is not null && ObservePitch(reading, chord, chord.LowerMidi, isPolyphonic: true) ||
            _framesSinceMutedAttack == 3 && !_heardPitchAfterMutedAttack;
    }

    private bool ContinuesBendRise(PitchEstimate? pitch, long midi, IReadOnlyList<double> targets)
    {
        // Level changes can trigger another attack while the same bend is still rising.
        return cursor.Current.Bend?.Motion == BendMotion.Rise && targets.Count == 2 &&
            _lastBendMidi is { } previous && pitch is { } estimate && matcher.TryGetMidi(estimate, out var sounding) &&
            Math.Abs(sounding - previous) <= BendContinuitySemitones &&
            sounding >= midi + targets[0] &&
            (sounding <= midi + targets[1] || matcher.IsWithinTolerance((sounding - midi - targets[1]) * 100));
    }

    private bool ObserveBend(PitchEstimate? pitch, long midi, IReadOnlyList<double> targets)
    {
        if (pitch is not { } estimate || !matcher.TryGetMidi(estimate, out var soundingMidi))
        {
            _matchingFrames = 0;
            _lastBendMidi = null;
            // A moving pitch can briefly be undetectable in the analysis window.
            if (_bendStage > 0 && ++_missingBendFrames >= BendGapFrames)
                ClearPendingAudio();
            return false;
        }

        _missingBendFrames = 0;
        _lastBendMidi = soundingMidi;
        var cents = (soundingMidi - midi - targets[_bendStage]) * 100;
        var hasPrevious = _bendStage > 0;
        var hasNext = _bendStage < targets.Count - 1;
        // Adjacent quarter-tone checkpoints must have distinct acceptance ranges.
        var distance = hasPrevious ? Math.Abs(targets[_bendStage] - targets[_bendStage - 1]) : double.PositiveInfinity;
        if (hasNext)
            distance = Math.Min(distance, Math.Abs(targets[_bendStage] - targets[_bendStage + 1]));
        if (!matcher.IsWithinTolerance(cents) || Math.Abs(cents) > distance * 45)
        {
            _matchingFrames = 0;
            return false;
        }

        var requireStablePitch = !hasNext || (hasPrevious && cursor.Current.Bend?.Motion != BendMotion.Other);
        if (requireStablePitch && !Confirm(cents))
            return false;
        if (!hasNext)
            return true;
        _bendStage++;
        _matchingFrames = 0;
        return false;
    }

    private bool Confirm(double cents)
    {
        _matchingFrames = _matchingFrames > 0 && Math.Abs(cents - _lastCents) <= 25 ? _matchingFrames + 1 : 1;
        _lastCents = cents;
        return _matchingFrames >= ConfirmationFrames;
    }

    public void SetPaused(bool paused)
    {
        IsPaused = paused;
        RequireFreshAttack();
    }

    public void RequireFreshAttack()
    {
        _requiresAttack = true;
        ClearPendingAudio();
    }

    public void ClearPendingAudio()
    {
        _matchingFrames = 0;
        _attackFramesLeft = 0;
        _bendStage = 0;
        _missingBendFrames = 0;
        _lastBendMidi = null;
        _framesSinceMutedAttack = 0;
        _heardPitchAfterMutedAttack = false;
        _legatoSource = 0;
        _legatoFrames = 0;
    }
}
