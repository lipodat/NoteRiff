using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Noteriff.App.Audio;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Practice;

internal readonly record struct AcceptedPracticeNote(TabNote Note, ChordTarget? Chord, bool Looped);

internal sealed class PracticeSession(
    IAudioInputSession audio, PracticeCursor cursor, WaitForNote practice, PracticeSessionLog log, ILogger logger,
    TempoPractice? tempo, double inputLatencySeconds = 0, bool autoTempo = false, bool basicPitch = false)
    : IAsyncDisposable
{
    private const double CaptureStallSeconds = 0.5;
    private long? _lastObservation;
    private int _lastGeneration;
    private int? _previousHarmonicMidi;
    private double? _tempoScoredThrough;
    private MetronomePlayer? _metronome;
    private bool _metronomeUnavailable;
    private readonly AutoTempo _autoTempo = new(autoTempo);
    private bool _basicPitchRequested;
    private double _basicPitchAfter = double.NegativeInfinity;
    private double _lastBasicPitchFrame = double.NegativeInfinity;
    private UInt128 _previousBasicPitchOnsets;
    private UInt128 _previousBasicPitchActive;
    private UInt128 _heardBasicPitch;
    private readonly Queue<BasicPitchFrame> _recentOnsets = [];
    private readonly Queue<double> _acousticAttacks = [];
    private BendAttempt? _bendAttempt;
    public BendAttempt? BendFeedback => _bendAttempt;

    public Exception? Failure => audio.Failure;
    public AudioAnalysisFrame? InputReading => audio.LatestReading;
    public ChordReading? InputChordReading => InputReading?.ChordReading is { } reading &&
        ReferenceEquals(reading.Target, cursor.Chord) ? reading : null;
    public HarmonicReading? InputHarmonicReading => InputReading?.Harmonic is { } reading &&
        ReferenceEquals(reading.Target, cursor.Harmonic) ? reading : null;
    public bool IsPaused => tempo?.IsPaused ?? practice.IsPaused;
    public bool IsComplete => practice.IsComplete;
    public bool WaitingForAttack => !IsPaused && (tempo?.WaitingForAttack ?? practice.WaitingForAttack);
    public PitchEstimate? HeardHarmonicPitch { get; private set; }
    public TempoPractice? Tempo => tempo;
    public bool MetronomeUnavailable => _metronomeUnavailable || _metronome?.Failure is not null;
    public bool BasicPitchUnavailable => _basicPitchRequested && !BasicPitchActive;
    public bool BasicPitchActive => basicPitch && audio.BasicPitchFailure is null;
    public bool UsesBasicPitchForCurrentStep => BasicPitchActive && practice.SupportsBasicPitch;
    public string? HeardBasicPitch { get; private set; }
    internal void SetMix(PracticeMix mix) => _metronome?.SetMix(mix);
    public PracticeSummary Summary { get; } = new(cursor.Track);
    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    private static AudioTarget? TargetFor(PracticeCursor cursor) =>
        cursor.Harmonic is { } harmonic ? new(null, null, Harmonic: harmonic)
        : cursor.Chord is not null || cursor.RingingNote is not null ? new(cursor.Chord, cursor.RingingNote)
        : cursor.BendTargets.Count > 0 && !cursor.IsMixedStrum ? new(null, null, cursor.Track.MidiPitch(cursor.Current))
        : null;

    public static async Task<PracticeSession> StartAsync(
        IAudioInput input, PracticeCursor cursor, AudioPracticeSetup setup, ILogger logger, double? speedPercent,
        MetronomeMode metronomeMode = MetronomeMode.Silent, bool autoTempo = false, PracticeMix? mix = null,
        bool playParts = false, IReadOnlyList<ScoreAudioNote>? backingNotes = null, int selectedProgram = 24)
    {
        var matcher = new PitchMatcher(setup.CentsTolerance, setup.Settings.MinimumConfidence);
        var practice = new WaitForNote(cursor, matcher);
        practice.RequireFreshAttack();
        var log = new PracticeSessionLog(cursor.Track.Title, setup, speedPercent);
        var audio = await input.StartAsync(setup.Device, setup.ChannelIndex, setup.Settings);
        if (setup.RecordDiagnosticAudio)
            audio.EnableDiagnosticAudio();
        var wantsBasicPitch = setup.UseBasicPitch && speedPercent is null;
        var basicPitchEnabled = false;
        if (wantsBasicPitch)
        {
            try
            {
                basicPitchEnabled = await Task.Run(audio.EnableBasicPitch);
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Could not start Basic Pitch.");
            }
        }
        audio.SetTarget(TargetFor(cursor));
        MetronomePlayer? metronome = null;
        mix ??= new PracticeMix();
        var wantsClick = metronomeMode != MetronomeMode.Silent;
        var wantsPart = playParts;
        var wantsBacking = playParts && backingNotes is { Count: > 0 };
        var wantsMetronome = speedPercent is not null && (wantsClick || wantsPart || wantsBacking);
        if (wantsMetronome && OperatingSystem.IsWindows())
        {
            try
            {
                var track = cursor.Track;
                var from = cursor.LoopBeats?.Start ?? (cursor.CanMovePrevious ? cursor.Current.Beat : 0);
                var to = cursor.LoopBeats?.End ?? track.MeasureBoundary(track.MeasureCount);
                metronome = await MetronomePlayer.StartAsync(track, metronomeMode, mix,
                    rate => wantsPart ? new ScoreSynth(ScoreAudio.SelectedNotes(track, selectedProgram), track.Tempo.SecondsAt, rate, from, to) : null,
                    rate => wantsBacking ? new ScoreSynth(backingNotes!, track.Tempo.SecondsAt, rate, from, to) : null);
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Could not start metronome output.");
            }
        }
        var start = Now + (metronome?.StartLeadSeconds ?? 0);
        var timed = speedPercent is { } speed ? new TempoPractice(cursor, matcher, start, speed) : null;
        if (timed is not null)
            metronome?.Update(timed.PlaybackClock);
        if (metronome is not null && wantsClick)
            audio.SuppressMetronome();
        return new PracticeSession(audio, cursor, practice, log, logger, timed, setup.InputLatencyMs / 1000.0, autoTempo, basicPitchEnabled)
        {
            _tempoScoredThrough = start,
            _metronome = metronome,
            _metronomeUnavailable = wantsMetronome && metronome is null,
            _basicPitchRequested = wantsBasicPitch,
            _basicPitchAfter = start
        };
    }

    public bool TryReadAccepted(out AcceptedPracticeNote accepted)
    {
        while (audio.TryReadObservation(out var observation))
        {
            var (reset, interrupted) = ReadAudioContinuity(observation);
            if (reset)
            {
                practice.ClearPendingAudio();
                _bendAttempt = null;
                _acousticAttacks.Clear();
                _previousHarmonicMidi = null;
                if (!practice.IsPaused && interrupted)
                    Summary.Record(cursor.Current.Beat, PracticeOutcome.Interrupted);
            }

            var expected = cursor.Current;
            var expectedIndex = cursor.Index;
            var expectedChord = cursor.Chord;
            RecordBend(observation);
            var basicPitchCurrent = BasicPitchActive && practice.SupportsBasicPitch;
            if (BasicPitchActive && observation.Reading is { HasAttack: true })
            {
                var attackAt = observation.AttackAt ?? observation.CapturedAt;
                _acousticAttacks.Enqueue(attackAt);
                // Keep enough history for the model's buffered frames.
                while (_acousticAttacks.TryPeek(out var oldest) && attackAt - oldest > 2)
                    _acousticAttacks.Dequeue();
            }
            var matched = (!BasicPitchActive || observation.CapturedAt > _basicPitchAfter) &&
                (!basicPitchCurrent || expected.Legato is not null) &&
                observation.Reading is { } reading && practice.Observe(reading);
            ReviewBend(expectedIndex, matched, observation.CapturedAt);
            if (!practice.IsPaused)
            {
                if (!matched && expected.NaturalHarmonicMidi is not null && cursor.UnsupportedTechnique is null)
                {
                    var heard = observation.Reading?.Pitch;
                    if (heard is { } pitch && pitch.Midi == _previousHarmonicMidi)
                        HeardHarmonicPitch = pitch;
                    _previousHarmonicMidi = heard?.Midi;
                }
                log.Record(observation, expectedIndex, cursor.Track.MeasureAt(expected.Beat) + 1, expected,
                    cursor.Track.MidiPitch(expected), expectedChord, !matched && practice.WaitingForAttack, matched);
            }

            if (matched)
            {
                accepted = AcceptWait(expected, expectedChord, observation.CapturedAt);
                return true;
            }
        }

        while (BasicPitchActive && audio.TryReadBasicPitch(out var frame))
        {
            if (frame.CapturedAt <= _lastBasicPitchFrame)
                continue;
            var frameGap = double.IsFinite(_lastBasicPitchFrame) && frame.CapturedAt - _lastBasicPitchFrame > .040;
            if (frameGap)
            {
                _recentOnsets.Clear();
                practice.ClearBasicPitchTransition();
            }
            _lastBasicPitchFrame = frame.CapturedAt;
            var freshOnsets = frame.Onsets & ~_previousBasicPitchOnsets;
            var freshPitches = frame.Active & ~_previousBasicPitchActive;
            _previousBasicPitchOnsets = frame.Onsets;
            _previousBasicPitchActive = frame.Active;
            if (practice.IsPaused || frame.CapturedAt <= _basicPitchAfter)
                continue;
            var heard = frame.Active | frame.Onsets;
            if (heard != 0 && heard != _heardBasicPitch)
            {
                _heardBasicPitch = heard;
                var pitches = Enumerable.Range(0, 128).Where(midi => (heard & (UInt128.One << midi)) != 0).Take(6);
                HeardBasicPitch = string.Join(" + ", pitches.Select(GuitarTuning.PitchName));
            }
            if (freshOnsets != 0)
                _recentOnsets.Enqueue(frame with { Onsets = freshOnsets });
            while (_recentOnsets.TryPeek(out var first) && frame.CapturedAt - first.CapturedAt > .10)
                _recentOnsets.Dequeue();

            UInt128 onsets = 0;
            foreach (var onset in _recentOnsets)
                onsets |= onset.Onsets;

            var expected = cursor.Current;
            var expectedChord = cursor.Chord;
            var acousticAttack = practice.RequiresAcousticChordAttack ? FindAcousticAttack(frame.CapturedAt) : null;
            var matched = practice.ObserveBasicPitch(frame.Active, onsets,
                !frameGap && frame.CapturedAt - _basicPitchAfter <= .75 ? freshPitches : 0,
                hasAcousticAttack: acousticAttack.HasValue);
            if (frame.Onsets != 0 || matched)
                log.RecordBasicPitch(frame, cursor.Track.MeasureAt(expected.Beat) + 1, expected, matched);
            if (matched)
            {
                accepted = AcceptWait(expected, expectedChord, Math.Max(frame.CapturedAt, acousticAttack ?? frame.CapturedAt));
                return true;
            }
        }

        accepted = default;
        return false;
    }

    private double? FindAcousticAttack(double frameTime)
    {
        foreach (var attack in _acousticAttacks)
            if (attack > _basicPitchAfter && frameTime - attack is >= -.035 and <= .12)
                return attack;
        return null;
    }

    private AcceptedPracticeNote AcceptWait(TabNote note, ChordTarget? chord, double capturedAt)
    {
        _basicPitchAfter = capturedAt;
        _recentOnsets.Clear();
        Summary.Record(note.Beat, PracticeOutcome.Accepted);
        ClearHarmonicFeedback();
        var looped = practice.IsComplete && RestartWaitLoop();
        if (!looped)
            audio.SetTarget(practice.IsComplete ? null : TargetFor(cursor));
        return new AcceptedPracticeNote(note, chord, looped);
    }

    public void TogglePause()
    {
        DiscardQueuedObservations();
        _bendAttempt = null;
        if (tempo is not null)
        {
            var now = Now;
            tempo.TogglePause(now);
            _autoTempo.Interrupt();
            _metronome?.Update(tempo.PlaybackClock);
            _tempoScoredThrough = now;
            audio.ResetAnalysis();
        }
        else
        {
            practice.SetPaused(!practice.IsPaused);
            _basicPitchAfter = Now;
            _recentOnsets.Clear();
        }
    }

    public void SetSpeed(double percent)
    {
        if (tempo is null)
            return;

        var now = Now;
        tempo.SetSpeed(now, percent);
        _autoTempo.Interrupt();
        _metronome?.Update(tempo.PlaybackClock);
        _tempoScoredThrough = now;
        audio.ResetAnalysis();
    }

    public void TickTempo(Action<TempoResult> report, Action looped) => TickTempo(Now, report, looped);
    public void SetAutoTempo(bool enabled) => _autoTempo.SetEnabled(enabled);

    internal void TickTempo(double tickTime, Action<TempoResult> report, Action looped)
    {
        if (tempo is null || tempo.IsPaused)
            return;

        void Report(TempoResult result)
        {
            if (result.Outcome == PracticeOutcome.Missed)
                FinishBend(cursor.Index);
            Summary.Record(result.Beat, result.Outcome);
            report(result);
        }

        bool Advance(double time, bool audioGap = false, double? attackTime = null)
        {
            if (audioGap)
                _autoTempo.Interrupt();
            var previousIndex = cursor.Index;
            var wasScoring = tempo.IsScoring;
            var previousLoops = tempo.CompletedLoops;
            tempo.AdvanceTo(time, Report, audioGap, attackTime);
            if (tempo.CompletedLoops != previousLoops)
            {
                var pass = ResetAtLoopStart();
                tempo.SetSpeedAtRepeat(_autoTempo.CompletePass(pass, tempo.SpeedPercent));
                _metronome?.Update(tempo.PlaybackClock);
                looped();
                return true;
            }
            if (cursor.Index != previousIndex || tempo.IsScoring != wasScoring)
                audio.SetTarget(tempo.IsScoring ? TargetFor(cursor) : null);
            return false;
        }

        while (audio.TryReadObservation(out var observation))
        {
            var (reset, interrupted) = ReadAudioContinuity(observation);
            var capturedAt = observation.CapturedAt - inputLatencySeconds;
            if (capturedAt < _tempoScoredThrough)
                continue;
            if (reset)
            {
                tempo.ClearPendingAudio();
                _bendAttempt = null;
            }
            _tempoScoredThrough = capturedAt;
            var attackTime = observation.AttackAt - inputLatencySeconds;
            if (Advance(capturedAt, interrupted, attackTime))
                continue;

            if (!tempo.IsScoring)
                continue;

            var expected = cursor.Current;
            RecordBend(observation);
            var matched = observation.Reading is { } reading && tempo.Observe(reading, attackTime);
            ReviewBend(cursor.Index, matched, observation.CapturedAt);
            if (matched)
            {
                Summary.Record(expected.Beat, PracticeOutcome.Accepted, tempo.AcceptedAttackOffsetSeconds);
                report(new TempoResult(expected.Beat, PracticeOutcome.Accepted));
            }
            log.Record(observation, cursor.Index, cursor.Track.MeasureAt(expected.Beat) + 1, expected,
                cursor.Track.MidiPitch(expected), cursor.Chord, tempo.WaitingForAttack, matched,
                matched ? tempo.AcceptedAttackOffsetSeconds : observation.AttackAt is { } attack
                    ? tempo.AttackOffsetAt(attack - inputLatencySeconds) : null);
        }

        // Keep scoring behind the device while audio is in flight. If capture stops delivering
        // observations, mark the missing interval without counting the affected targets as misses.
        var stallBoundary = tickTime - CaptureStallSeconds - inputLatencySeconds;
        _tempoScoredThrough ??= tickTime;
        if (stallBoundary > _tempoScoredThrough)
        {
            _tempoScoredThrough = stallBoundary;
            tempo.ClearPendingAudio();
            Advance(stallBoundary, audioGap: true);
        }
    }

    private void RecordBend(AudioObservation observation)
    {
        if (IsPaused || IsComplete || observation.Reading is not { } reading)
            return;

        var index = cursor.Index;
        if (_bendAttempt?.Index != index || reading.HasAttack && _bendAttempt is { Accepted: false } previous &&
            (previous.Finished || observation.CapturedAt - previous.Start > previous.Duration))
        {
            if (cursor.BendTargets.Count == 0 && cursor.Chord?.BendVoices.Count is not > 0)
                return;
            var note = cursor.Current.Bend is not null ? cursor.Current :
                cursor.Track.Notes.Skip(index).TakeWhile(note => note.Beat == cursor.Current.Beat)
                    .FirstOrDefault(note => note.Bend is not null);
            if (note.Bend is null || reading.Pitch is null && reading.ChordBend is null && !reading.HasAttack)
                return;
            var map = cursor.Track.Tempo;
            var duration = (map.SecondsAt(note.Beat + note.Duration) - map.SecondsAt(note.Beat)) / ((tempo?.SpeedPercent ?? 100) / 100);
            _bendAttempt = new BendAttempt(index, note, observation.AttackAt ?? observation.CapturedAt, duration);
        }

        if (_bendAttempt is not { Finished: false } attempt)
            return;
        var progress = (observation.CapturedAt - attempt.Start) / attempt.Duration;
        if (progress is < 0 or > 1.25 || attempt.Heard.Count >= 300)
            return;
        var baseMidi = cursor.Track.MidiPitch(attempt.Note);
        var offset = reading.ChordBend is { } chord && ReferenceEquals(chord.Target, cursor.Chord)
            ? chord.Voices.FirstOrDefault(voice => voice.StringNumber == attempt.Note.StringNumber).Semitones
            : reading.Pitch?.CentsFromMidi(baseMidi) / 100;
        attempt.Heard.Add((progress, offset));
    }

    private void FinishBend(int index)
    {
        if (_bendAttempt is { } attempt && attempt.Index == index)
            attempt.Finished = true;
    }

    private void ReviewBend(int index, bool matched, double capturedAt)
    {
        if (_bendAttempt is not { } attempt || attempt.Index != index || attempt.Accepted)
            return;
        if (matched)
        {
            attempt.Accepted = true;
            attempt.Finished = true;
            return;
        }
        if (!attempt.Finished)
            attempt.Observe(tempo is null ? practice.CurrentBendAssessment : tempo.CurrentBendAssessment);
        if (tempo is null && capturedAt - attempt.Start >= 1.25 * attempt.Duration)
            attempt.Finished = true;
    }

    public bool RestartWaitLoop()
    {
        if (!practice.RestartLoop())
            return false;

        ResetAtLoopStart();
        return true;
    }

    private PracticePassResult? ResetAtLoopStart()
    {
        var pass = Summary.CompletePass();
        ClearHarmonicFeedback();
        audio.SetTarget(TargetFor(cursor));
        audio.ResetAnalysis();
        _basicPitchAfter = Now;
        _recentOnsets.Clear();
        _acousticAttacks.Clear();
        return pass;
    }

    public void PositionChanged()
    {
        _bendAttempt = null;
        audio.SetTarget(TargetFor(cursor));
        DiscardQueuedObservations();
        practice.RequireFreshAttack();
        _basicPitchAfter = Now;
        _recentOnsets.Clear();
    }

    private void DiscardQueuedObservations()
    {
        ClearHarmonicFeedback();
        _acousticAttacks.Clear();
        _heardBasicPitch = 0;
        HeardBasicPitch = null;
        while (audio.TryReadObservation(out var observation))
        {
            _lastObservation = observation.Sequence;
            _lastGeneration = observation.Generation;
        }
    }

    private (bool Reset, bool Interrupted) ReadAudioContinuity(AudioObservation observation)
    {
        var generationChanged = observation.Generation != _lastGeneration;
        // Starting or resetting analysis can discard queued observations before the first frame we score.
        var sequenceGap = !generationChanged && _lastObservation is { } previous &&
            observation.Sequence != previous + 1;
        var interrupted = observation.CaptureGap || sequenceGap;
        _lastObservation = observation.Sequence;
        _lastGeneration = observation.Generation;
        return (generationChanged || observation.Reading is null || interrupted, interrupted);
    }

    private void ClearHarmonicFeedback()
    {
        _previousHarmonicMidi = null;
        HeardHarmonicPitch = null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            try
            {
                if (_metronome is not null)
                    await _metronome.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await audio.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            if (!OperatingSystem.IsBrowser())
            {
                try
                {
                    await Task.WhenAll(log.SaveAsync(),
                        audio.SaveDiagnosticAudioAsync(Path.Combine(PracticeSessionLog.LogDirectory, "practice-audio.wav"))).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(error, "Could not save practice diagnostics.");
                }
            }
        }
    }
}
