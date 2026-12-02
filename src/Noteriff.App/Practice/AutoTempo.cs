using Noteriff.Core.Practice;

namespace Noteriff.App.Practice;

internal sealed class AutoTempo(bool enabled)
{
    private bool _enabled = enabled;
    private bool _interrupted;
    private int _cleanPasses;

    public void SetEnabled(bool enabled)
    {
        if (_enabled == enabled)
            return;
        _enabled = enabled;
        Interrupt();
    }

    public void Interrupt()
    {
        _interrupted = true;
        _cleanPasses = 0;
    }

    public double CompletePass(PracticePassResult? pass, double speed)
    {
        var clean = _enabled && !_interrupted && pass?.IsComplete == true &&
            pass.Measures.Any(measure => measure.Accepted > 0) &&
            pass.Measures.All(measure => measure is { Missed: 0, Unsupported: 0, Interrupted: 0 });
        _interrupted = false;
        _cleanPasses = clean ? _cleanPasses + 1 : 0;
        if (_cleanPasses < 2)
            return speed;

        _cleanPasses = 0;
        return Math.Min(speed + 5, TempoPractice.MaximumSpeedPercent);
    }
}
