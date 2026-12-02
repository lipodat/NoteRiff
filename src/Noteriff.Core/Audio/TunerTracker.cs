using Noteriff.Core.Music;

namespace Noteriff.Core.Audio;

public sealed class TunerTracker(IReadOnlyList<int> pitches)
{
    public const double ToleranceCents = 5;
    private const double HoldSeconds = 0.5;
    private const double MaximumFrameGap = 0.12;
    private const double DetectionRangeCents = 220;
    private readonly bool[] _confirmed = new bool[TablatureTrack.StringCount];
    private double? _lastTime;
    private long? _lastSequence;
    private double? _inTuneSince;
    private double? _outOfTuneSince;
    private int? _candidate;
    private int _candidateFrames;

    public int? ManualString { get; private set; }
    public int? DetectedString { get; private set; }
    public double? Cents { get; private set; }
    public double Progress { get; private set; }
    public int? SuggestedString
    {
        get
        {
            for (var number = _confirmed.Length; number > 0; number--)
                if (!IsConfirmed(number))
                    return number;
            return null;
        }
    }

    public bool IsConfirmed(int stringNumber) => _confirmed[stringNumber - 1];

    public void SelectString(int? stringNumber)
    {
        ManualString = stringNumber;
        ClearSignal();
    }

    public void ExpireSignal(double time)
    {
        if (_lastTime is { } previous && time - previous > MaximumFrameGap)
            ClearSignal();
    }

    public void Observe(long sequence, double time, AudioAnalysisFrame? reading)
    {
        if (_lastSequence is { } mostRecent && sequence <= mostRecent)
            return;
        if (_lastSequence is { } previous && sequence != previous + 1 ||
            _lastTime is { } earlier && time - earlier > MaximumFrameGap)
            ClearSignal();
        _lastSequence = sequence;
        _lastTime = time;

        if (reading?.Pitch is not { } pitch || !double.IsFinite(pitch.FrequencyHz) || pitch.FrequencyHz <= 0)
        {
            ClearSignal();
            return;
        }

        if (reading.Value.HasAttack)
        {
            ResetConfirmation();
            if (ManualString is null)
                ClearSignal();
        }

        var target = ManualString ?? DetectedString ?? FindString(pitch);
        if (target is not { } number)
        {
            _candidate = null;
            _candidateFrames = 0;
            return;
        }

        var cents = pitch.CentsFromMidi(pitches[number - 1]);
        if (Math.Abs(cents) >= (ManualString is null ? DetectionRangeCents : 600))
        {
            ClearSignal();
            return;
        }

        if (ManualString is null && DetectedString is null)
        {
            _candidateFrames = _candidate == target ? _candidateFrames + 1 : 1;
            _candidate = target;
            if (_candidateFrames < 3)
                return;
        }

        DetectedString = number;
        Cents = cents;
        if (Math.Abs(cents) > ToleranceCents)
        {
            _inTuneSince = null;
            Progress = 0;
            _outOfTuneSince ??= time;
            if (time - _outOfTuneSince.Value + 1e-9 >= HoldSeconds)
                _confirmed[number - 1] = false;
            return;
        }

        _outOfTuneSince = null;
        _inTuneSince ??= time;
        var duration = time - _inTuneSince.Value;
        Progress = Math.Clamp(duration / HoldSeconds, 0, 1);
        if (duration + 1e-9 >= HoldSeconds)
        {
            _confirmed[number - 1] = true;
            Progress = 1;
        }
    }

    private int? FindString(PitchEstimate pitch)
    {
        int? closest = null;
        var distance = DetectionRangeCents;
        for (var index = 0; index < pitches.Count; index++)
        {
            var difference = Math.Abs(pitch.CentsFromMidi(pitches[index]));
            if (difference >= distance)
                continue;
            distance = difference;
            closest = index + 1;
        }
        return closest;
    }

    private void ClearSignal()
    {
        DetectedString = null;
        Cents = null;
        _candidate = null;
        _candidateFrames = 0;
        ResetConfirmation();
    }

    private void ResetConfirmation()
    {
        _inTuneSince = null;
        _outOfTuneSince = null;
        Progress = 0;
    }
}
