namespace Noteriff.Core.Practice;

public readonly record struct TempoPlaybackClock(double AnchorTime, double AnchorPosition, double Speed,
    bool IsPaused, double Start, double End, double CountInPulseSeconds, int CountInPulses, int LoopCountInPulses)
{
    public (double Position, int CountInPulses) At(double time)
    {
        var position = IsPaused ? AnchorPosition : AnchorPosition + (time - AnchorTime) * Speed;
        if (LoopCountInPulses == 0 || position < End)
            return (position, CountInPulses);

        var loopStart = Start - LoopCountInPulses * CountInPulseSeconds;
        return (loopStart + (position - End) % (End - loopStart), LoopCountInPulses);
    }
}
