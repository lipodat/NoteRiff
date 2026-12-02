namespace Noteriff.App.Audio;

internal sealed class MetronomeNotch(int sampleRate)
{
    private readonly double _b0 = 1 / (1 + Alpha(sampleRate));
    private readonly double _b1 = -2 * Math.Cos(Angle(sampleRate)) / (1 + Alpha(sampleRate));
    private readonly double _a2 = (1 - Alpha(sampleRate)) / (1 + Alpha(sampleRate));
    private Section _first;
    private Section _second;

    private struct Section
    {
        public double Delay1;
        public double Delay2;
    }

    // Cascading the sections also suppresses the short envelope's sidebands around the click tone.
    internal float Filter(float sample) =>
        float.IsFinite(sample) ? (float)Apply(Apply(sample, ref _first), ref _second) : 0;

    internal void Reset() => _first = _second = default;

    private double Apply(double input, ref Section section)
    {
        var output = _b0 * input + section.Delay1;
        section.Delay1 = _b1 * (input - output) + section.Delay2;
        section.Delay2 = _b0 * input - _a2 * output;
        return output;
    }

    private static double Angle(int rate) => 2 * Math.PI * MetronomeSource.ClickFrequency / rate;
    private static double Alpha(int rate) => Math.Sin(Angle(rate)) / 3;
}
