namespace Noteriff.Core.Audio;

internal sealed class AttackDetector(int sampleRate)
{
    private readonly int _blockSize = (int)Math.Ceiling(sampleRate * 0.010);
    private int _count;
    private int _cooldown;
    private double _squares;
    private double? _envelope;
    private double? _previousEnvelope;

    public bool AddSample(float sample, double gateDbfs)
    {
        _squares += (double)sample * sample;
        if (++_count < _blockSize)
            return false;

        var power = _squares / _count;
        _count = 0;
        _squares = 0;

        // Longer blocks reduce the variation from individual cycles on the lower strings.
        // Compare against the envelope before the previous block in case the pluck straddles a boundary.
        var previous = _envelope ?? power;
        var baseline = _previousEnvelope ?? previous;
        var attack = _cooldown == 0 && power >= Math.Pow(10, gateDbfs / 10) && power > baseline * 2;
        _previousEnvelope = previous;
        _envelope = Math.Max(power, previous * 0.72);
        _cooldown = attack ? 5 : Math.Max(0, _cooldown - 1);
        return attack;
    }

    public void Reset()
    {
        _count = 0;
        _cooldown = 0;
        _squares = 0;
        _envelope = null;
        _previousEnvelope = null;
    }
}
