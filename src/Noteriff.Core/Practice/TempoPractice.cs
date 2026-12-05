using Noteriff.Core.Audio;

namespace Noteriff.Core.Practice;

public enum PracticeOutcome { Accepted, Missed, Unsupported, Interrupted }

public readonly record struct TempoResult(double Beat, PracticeOutcome Outcome);

public sealed class TempoPractice
{
    public const int MinimumSpeedPercent = 30;
    public const int MaximumSpeedPercent = 120;
    private readonly PracticeCursor _cursor;
    private readonly WaitForNote _recognizer;
    private readonly double _end;
    private readonly double _startBeat;
    private readonly double _startSeconds;
    private readonly double _countInBeatSeconds;
    private readonly double _countInPulseLength;
    private readonly int _loopCountInPulses;
    private int _countInPulses = 2;
    private double _anchorTime;
    private double _anchorPosition;
    private double Speed => SpeedPercent / 100;
    private double _position;
    private bool _matched;
    private bool _interrupted;
    private double? _pendingAttackOffset;
    public BendAssessment? CurrentBendAssessment => _recognizer.CurrentBendAssessment;

    public TempoPractice(PracticeCursor cursor, PitchMatcher matcher, double time, double speedPercent)
    {
        _cursor = cursor;
        _recognizer = new WaitForNote(cursor, matcher);
        _recognizer.RequireFreshAttack();
        _end = SecondsAt(cursor.LoopBeats?.End ?? cursor.Track.MeasureBoundary(cursor.Track.MeasureCount));
        _startBeat = cursor.LoopBeats?.Start ?? (cursor.CanMovePrevious ? cursor.Current.Beat : 0);
        _startSeconds = SecondsAt(_startBeat);
        var meter = cursor.Track.MeterAt(cursor.Track.MeasureAt(_startBeat));
        _countInPulseLength = meter.PulseLength;
        _countInBeatSeconds = _countInPulseLength * 60 / cursor.Track.Tempo.BeatsPerMinuteAt(_startBeat);
        _loopCountInPulses = cursor.LoopBeats is null ? 0 : meter.Numerator;
        _anchorPosition = _startSeconds - _countInPulses * _countInBeatSeconds;
        _position = _anchorPosition;
        _anchorTime = time;
        SetSpeedAtRepeat(speedPercent);
    }

    public bool IsPaused { get; private set; }
    public bool IsComplete => _recognizer.IsComplete && _position >= _end;
    public bool IsScoring => !_recognizer.IsComplete;
    public bool WaitingForAttack => IsScoring && !_matched && _position >= EarliestOnset() && _recognizer.WaitingForAttack;
    public int Accepted { get; private set; }
    public int Missed { get; private set; }
    public int CompletedLoops { get; private set; }
    public double SpeedPercent { get; private set; }
    public double? AcceptedAttackOffsetSeconds { get; private set; }
    public double AttackOffsetAt(double time) => (PositionAt(time) - SecondsAt(_cursor.Current.Beat)) / Speed;
    public TempoPlaybackClock PlaybackClock => new(_anchorTime, _anchorPosition, Speed, IsPaused,
        _startSeconds, _end, _countInBeatSeconds, _countInPulses, _loopCountInPulses);
    public double Beat => BeatAtPosition(_position);
    public int CountIn => CountInAtPosition(_position);
    public double DisplayBeatAt(double time) => BeatAtPosition(PlaybackClock.At(time).Position);
    public int DisplayCountInAt(double time)
    {
        var (position, pulses) = PlaybackClock.At(time);
        return CountInAtPosition(position, pulses);
    }

    public void AdvanceTo(double time, Action<TempoResult> report, bool audioGap = false, double? attackTime = null)
    {
        if (IsPaused)
            return;

        _position = Math.Max(_position, PositionAt(time));
        while (!_recognizer.IsComplete)
        {
            if (audioGap && _position >= EarliestOnset())
                _interrupted = true;
            if (_position < Deadline(attackTime))
                break;

            if (!_matched)
            {
                var outcome = _cursor.UnsupportedTechnique is not null ? PracticeOutcome.Unsupported
                    : _interrupted ? PracticeOutcome.Interrupted : PracticeOutcome.Missed;
                if (outcome == PracticeOutcome.Missed)
                    Missed++;
                report(new TempoResult(_cursor.Current.Beat, outcome));
            }

            _recognizer.Advance(_matched);
            _pendingAttackOffset = null;
            _matched = false;
            _interrupted = false;
        }

        if (_position >= _end && _recognizer.RestartLoop())
        {
            CompletedLoops++;
            _anchorTime = time - (PositionAt(time) - _end) / Speed;
            _countInPulses = _loopCountInPulses;
            _anchorPosition = _position = _startSeconds - _countInPulses * _countInBeatSeconds;
        }
    }

    public bool Observe(AudioAnalysisFrame reading, double? attackTime = null)
    {
        if (IsPaused || _recognizer.IsComplete || _matched)
            return false;

        var earliest = EarliestOnset();
        if (_position < earliest)
            return false;

        if (reading.HasAttack)
        {
            _pendingAttackOffset = null;
            if (attackTime is { } capturedAttack)
            {
                var position = PositionAt(capturedAttack);
                if (position >= earliest && position < Deadline())
                    _pendingAttackOffset = AttackOffsetAt(capturedAttack);
                else
                    reading = reading with { HasAttack = false };
            }
        }
        if (!_recognizer.MatchesCurrent(reading))
            return false;

        _matched = true;
        Accepted++;
        AcceptedAttackOffsetSeconds = _pendingAttackOffset;
        return true;
    }

    public void ClearPendingAudio()
    {
        _recognizer.ClearPendingAudio();
        _pendingAttackOffset = null;
    }

    public void SetSpeed(double time, double speedPercent)
    {
        Anchor(time);
        SetSpeedAtRepeat(speedPercent);
        ClearPendingAudio();
    }

    public void SetSpeedAtRepeat(double speedPercent)
    {
        SpeedPercent = Math.Clamp(speedPercent, MinimumSpeedPercent, MaximumSpeedPercent);
        _recognizer.BendSpeed = Speed;
    }

    public void TogglePause(double time)
    {
        Anchor(time);
        IsPaused = !IsPaused;
        _recognizer.RequireFreshAttack();
        _pendingAttackOffset = null;
    }

    private double Deadline(double? attackTime = null)
    {
        var note = _cursor.Current;
        var onset = SecondsAt(note.Beat);
        var bend = _cursor.BendTargets.Count > 0 || _cursor.Chord?.BendVoices.Count > 0;
        var deadline = bend
            ? SecondsAt(note.Beat + note.Duration) + 0.08 * Speed
            : onset + (_cursor.Chord is null ? 0.16 : 0.20) * TimingWindowSpeed;
        if (_cursor.LoopBeats is not null)
            deadline = Math.Min(deadline, _end);
        if (_cursor.NextBeat is not { } nextBeat)
            return deadline;

        var next = SecondsAt(nextBeat);
        var nextWindow = next - EarlyAllowance(next - onset);
        if (!bend || _matched ||
            attackTime is double attack && PositionAt(attack) >= nextWindow)
            return Math.Min(deadline, nextWindow);

        // Without a new attack, a window can still contain the end of the release after the next beat starts.
        var tail = _recognizer.IsFinishingBendRelease ? PitchAnalyzer.BendFrameIntervalSeconds * Speed : 0;
        return Math.Min(deadline, next + tail);
    }

    // Give players more time to strike and settle a note at reduced practice speed.
    // Cap real-time allowances at twice the normal windows, even at the lowest tempo.
    private double TimingWindowSpeed => Math.Max(Speed, Math.Min(1, Speed * 2));
    private double EarlyAllowance(double spacing) => Math.Min(0.075 * TimingWindowSpeed, spacing / 3);
    private double EarliestOnset()
    {
        var onset = SecondsAt(_cursor.Current.Beat);
        var early = _cursor.PreviousBeat is { } previous ? EarlyAllowance(onset - SecondsAt(previous)) : 0.075 * TimingWindowSpeed;
        return onset - early;
    }

    private double SecondsAt(double beat) => _cursor.Track.Tempo.SecondsAt(beat);
    private double PositionAt(double time) => IsPaused ? _anchorPosition : _anchorPosition + (time - _anchorTime) * Speed;
    private double BeatAtPosition(double position) => position < _startSeconds
        ? _startBeat + (position - _startSeconds) / _countInBeatSeconds * _countInPulseLength
        : _cursor.Track.Tempo.BeatAt(Math.Min(position, _end));
    private int CountInAtPosition(double position) => CountInAtPosition(position, _countInPulses);
    private int CountInAtPosition(double position, int pulses) =>
        Math.Clamp((int)Math.Ceiling((_startSeconds - position) / _countInBeatSeconds - 1e-9), 0, pulses);

    private void Anchor(double time)
    {
        _anchorPosition = _position = Math.Max(_position, PositionAt(time));
        _anchorTime = time;
    }
}
