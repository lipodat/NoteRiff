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
    private ChordBendProgress? _chordBend;
    public BendAssessment? CurrentBendAssessment { get; private set; }
    internal double BendSpeed { get; set; } = 1;
    private int _framesSinceMutedAttack;
    private bool _heardPitchAfterMutedAttack;
    private UInt128 _legatoSource;
    private int _legatoFrames;

    public bool IsPaused { get; private set; }
    public bool IsComplete { get; private set; } = !cursor.HasPracticeSteps;
    public bool RequiresAttack =>
        _requiresAttack || cursor.IsUnison || cursor.IsMixedStrum || cursor.RepeatsRingingPitch ||
        cursor.RingingNote?.RequiresNewPluck == true || cursor.IsSingleMutedNote || cursor.Chord?.AllowsMutedStrum == true;
    public bool WaitingForAttack => RequiresAttack && _bendStage == 0 && _attackFramesLeft == 0 &&
        _chordBend?.HasStarted != true && (cursor.BendTargets.Count == 0 || _matchingFrames == 0);
    internal bool IsFinishingBendRelease
    {
        get
        {
            var targets = cursor.BendTargets;
            return _bendStage > 0 && _bendStage == targets.Count - 1 &&
                targets[^2] > targets[^1] && BendFramesRequired(targets.Count) == 1 &&
                _lastBendMidi is double sounding &&
                sounding - cursor.Track.MidiPitch(cursor.Current) <= (targets[^2] + targets[^1]) / 2;
        }
    }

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
                cursor.Current.NaturalHarmonicMidi is not null || cursor.Harmonic is not null ||
                (cursor.Current.Legato is not null && cursor.AttackPitches.Length != 1) || cursor.IsBendChord ||
                cursor.IsSingleMutedNote || cursor.IsMixedStrum ||
                cursor.Chord is { AllowsMutedStrum: true } or { IsOctave: true } or { MajorThirdOverDoubledRoot: not null })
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
    public bool RequiresAcousticChordAttack => cursor.IsRepeatedChord;

    public bool ObserveBasicPitch(UInt128 active, UInt128 onsets, UInt128 freshPitches = default, bool hasAcousticAttack = false)
    {
        var target = BasicPitchTarget;
        if (IsPaused || IsComplete || target == 0 || RequiresAcousticChordAttack && !hasAcousticAttack)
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
        CurrentBendAssessment = null;
        if (IsPaused || IsComplete || cursor.UnsupportedTechnique is not null)
            return false;

        if (cursor.IsSingleMutedNote || cursor.Chord is { AllowsMutedStrum: true })
            return ObserveMutedStrum(reading, cursor.Chord);

        var chord = cursor.Chord;
        var midi = chord?.LowerMidi ?? (cursor.IsBendChord ? cursor.AttackPitches[0] : cursor.Track.MidiPitch(cursor.Current));
        var targets = cursor.BendTargets;
        if (_bendStage > 0 && reading.HasAttack && !ContinuesBend(reading.Pitch, midi, targets))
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
            // A confirmed onset can lead into a written hold longer than the attack window.
            if (_chordBend?.HasStarted != true && (targets.Count == 0 || _matchingFrames == 0))
            {
                if (_attackFramesLeft == 0)
                {
                    if (targets.Count > 0 || chord?.BendVoices.Count > 0)
                        CurrentBendAssessment = new BendAssessment(0, BendIssue.Attack);
                    _matchingFrames = 0;
                    return false;
                }
                _attackFramesLeft--;
            }
        }

        var isPolyphonic = chord is { IsOctave: false };
        if (chord is { BendVoices.Count: > 0 } &&
            (reading.ChordBend is not null || _chordBend is not null))
        {
            if (reading.HasAttack && _chordBend?.HasStarted == true &&
                reading.ChordBend is { } bent && bent.Voices.Zip(chord.BendVoices)
                    .All(pair => pair.First.Semitones is double offset &&
                        matcher.IsWithinTolerance((offset - pair.Second.Offsets[0]) * 100)))
                _chordBend = null;
            _chordBend ??= new ChordBendProgress(chord);
            var matched = _chordBend.Observe(reading.ChordBend, matcher, BendSpeed);
            CurrentBendAssessment = _chordBend.Assessment;
            return matched;
        }
        if (cursor.Harmonic is { } harmonic && (reading.Harmonic is not null || harmonic.Articulation != HarmonicArticulation.Natural))
        {
            if (reading.Harmonic is { MatchesWrittenPitch: true, HasCompetingSource: false } heard &&
                ReferenceEquals(heard.Target, harmonic) &&
                (harmonic.Articulation == HarmonicArticulation.Natural || heard.HasModalEvidence) &&
                matcher.Matches(heard.Pitch, heard.Pitch.Midi))
                return Confirm(heard.Pitch.Cents);
            _matchingFrames = 0;
            return false;
        }
        return targets.Count > 0
            ? ObserveBend(reading, midi, targets)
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
        var bendTargets = cursor.BendTargets;
        var bendEnd = bendTargets.Count > 0 ? midi + bendTargets[^1] : midi;
        var lastBendMidi = _lastBendMidi;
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
        var nextTargets = cursor.BendTargets;
        var nextPitch = nextMidi + (nextTargets.Count > 0 ? nextTargets[0] : 0);
        if (!IsComplete && bendTargets.Count > 0 && nextTargets.Count > 0 &&
            previousNote.StringNumber == cursor.Current.StringNumber)
        {
            var linked = previousNote.SourceId is int source && cursor.Current.Legato?.SourceNoteId == source;
            // A new prebend can release the pitch already ringing across the beat boundary.
            var releasesHeldBend = previousNote.Fret == cursor.Current.Fret && bendEnd == nextPitch &&
                Math.Abs(previousNote.Beat + previousNote.Duration - cursor.Current.Beat) < 1e-9 &&
                nextTargets.Count > 1 && nextTargets[0] > nextTargets[1];
            var continues = matched && (linked || releasesHeldBend);
            _requiresAttack = !continues;
            if (continues && nextTargets.Count > 1 && lastBendMidi is double sounding &&
                BendFramesRequired(nextTargets.Count) == 1 &&
                IsNearBendTarget(sounding - nextPitch, Math.Abs(nextTargets[1] - nextTargets[0])))
            {
                _bendStage = 1;
                _lastBendMidi = sounding;
            }
            return;
        }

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

    private bool ContinuesBend(PitchEstimate? pitch, long midi, IReadOnlyList<double> targets)
    {
        // Level changes can trigger another attack while the string is still bending.
        if (_lastBendMidi is not { } previous || pitch is not { } estimate || !matcher.TryGetMidi(estimate, out var sounding))
            return false;
        if (cursor.BendHolds is not null || IsShortBend())
        {
            return Math.Abs(sounding - previous) <= 2 * BendContinuitySemitones &&
                IsInsideBendRange(sounding - midi, targets);
        }
        return cursor.Current.Bend?.Motion == BendMotion.Rise && targets.Count == 2 &&
            Math.Abs(sounding - previous) <= BendContinuitySemitones && sounding >= midi + targets[0] &&
            (sounding <= midi + targets[1] || matcher.IsWithinTolerance((sounding - midi - targets[1]) * 100));
    }

    private bool ObserveBend(AudioAnalysisFrame reading, long midi, IReadOnlyList<double> targets)
    {
        if (reading.Pitch is not { } estimate || !matcher.TryGetMidi(estimate, out var soundingMidi))
        {
            var stage = _bendStage;
            _matchingFrames = 0;
            _lastBendMidi = null;
            // A moving pitch can briefly be undetectable in the analysis window.
            if (_bendStage > 0 && ++_missingBendFrames >= BendGapFrames)
                ClearPendingAudio();
            CurrentBendAssessment = new BendAssessment(stage, BendIssue.Unclear);
            return false;
        }

        _missingBendFrames = 0;
        var offset = soundingMidi - midi;
        var adaptive = cursor.BendHolds is not null || IsShortBend();
        if (adaptive && !IsInsideBendRange(offset, targets))
        {
            CurrentBendAssessment = BendAssessment.AtPitch(_bendStage, targets,
                offset - targets[_bendStage], matcher.CentsTolerance, matched: false);
            _bendStage = 0;
            _matchingFrames = 0;
            _lastBendMidi = null;
            return false;
        }
        var previousPitch = _lastBendMidi;
        _lastBendMidi = soundingMidi;
        var error = offset - targets[_bendStage];
        var hasPrevious = _bendStage > 0;
        var hasNext = _bendStage < targets.Count - 1;
        // Adjacent quarter-tone checkpoints must have distinct acceptance ranges.
        var distance = hasPrevious ? Math.Abs(targets[_bendStage] - targets[_bendStage - 1]) : double.PositiveInfinity;
        if (hasNext)
            distance = Math.Min(distance, Math.Abs(targets[_bendStage] - targets[_bendStage + 1]));
        var interval = reading.UsesBendWindow ? PitchAnalyzer.BendFrameIntervalSeconds : PitchAnalyzer.FrameIntervalSeconds;
        var required = BendFramesRequired(targets.Count, interval);
        // The first resolvable pitch can already be on the way up from the fret.
        var heardRisingEntrance = adaptive && !hasPrevious && hasNext && required == 1 &&
            targets[0] == 0 && error > 0 && error <= (targets[1] - targets[0]) * .45;
        // A release can finish between observations, including just before the next pick.
        var heardRelease = adaptive && hasPrevious && !hasNext && required == 1 &&
            targets[_bendStage - 1] > targets[_bendStage] &&
            error > 0 && error <= Math.Min(.60, distance * .30) &&
            previousPitch is double previous && previous > soundingMidi &&
            IsNearBendTarget(Math.Max(0, error - (previous - soundingMidi)), distance);
        var reached = IsNearBendTarget(error, distance) || heardRisingEntrance || heardRelease;
        CurrentBendAssessment = BendAssessment.AtPitch(_bendStage, targets, error,
            Math.Min(matcher.CentsTolerance, distance * 45), reached);
        if (!reached)
        {
            _matchingFrames = 0;
            return false;
        }

        if (required > 1 && !Confirm(error * 100, required))
            return false;
        if (!hasNext)
            return true;
        _bendStage++;
        CurrentBendAssessment = new BendAssessment(_bendStage,
            targets[_bendStage] < targets[_bendStage - 1] ? BendIssue.Release : BendIssue.TooLow);
        _matchingFrames = 0;
        return false;
    }

    private bool IsNearBendTarget(double error, double distance) =>
        matcher.IsWithinTolerance(error * 100) && Math.Abs(error) <= distance * .45;

    private bool IsInsideBendRange(double offset, IReadOnlyList<double> targets)
    {
        var low = targets.Min();
        var high = targets.Max();
        return offset >= low && offset <= high ||
            matcher.IsWithinTolerance((offset - Math.Clamp(offset, low, high)) * 100);
    }

    private bool IsShortBend()
    {
        var note = cursor.Current;
        var tempo = cursor.Track.Tempo;
        return (tempo.SecondsAt(note.Beat + note.Duration) - tempo.SecondsAt(note.Beat)) / BendSpeed <=
            3 * PitchAnalyzer.PitchWindowSeconds;
    }

    private int BendFramesRequired(int count, double interval = PitchAnalyzer.FrameIntervalSeconds)
    {
        if (cursor.BendHolds is { } holds)
        {
            var hold = holds[_bendStage] / BendSpeed;
            if (hold < PitchAnalyzer.PitchWindowSeconds)
                return 1;

            // Confirm part of the plateau and give its edges room to fall inside moving analysis windows.
            return Math.Max(ConfirmationFrames, 1 + (int)((hold - PitchAnalyzer.PitchWindowSeconds) / (2 * interval)));
        }
        if (count > 1 && IsShortBend())
            return 1;

        return _bendStage == count - 1 || (_bendStage > 0 && cursor.Current.Bend?.Motion != BendMotion.Other)
            ? ConfirmationFrames : 1;
    }

    private bool Confirm(double cents) => Confirm(cents, ConfirmationFrames);

    private bool Confirm(double cents, int required)
    {
        _matchingFrames = _matchingFrames > 0 && Math.Abs(cents - _lastCents) <= 25 ? _matchingFrames + 1 : 1;
        _lastCents = cents;
        return _matchingFrames >= required;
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
        CurrentBendAssessment = null;
        _matchingFrames = 0;
        _attackFramesLeft = 0;
        _bendStage = 0;
        _missingBendFrames = 0;
        _lastBendMidi = null;
        _chordBend = null;
        _framesSinceMutedAttack = 0;
        _heardPitchAfterMutedAttack = false;
        _legatoSource = 0;
        _legatoFrames = 0;
    }
}
