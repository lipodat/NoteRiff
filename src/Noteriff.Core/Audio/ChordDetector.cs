using Noteriff.Core.Music;

namespace Noteriff.Core.Audio;

internal sealed class ChordDetector
{
    private readonly int _sampleRate;
    private readonly double[] _hann;
    private readonly double[] _samples;
    private readonly double _powerScale;

    public ChordDetector(int sampleRate, int length)
    {
        _sampleRate = sampleRate;
        _hann = new double[length];
        _samples = new double[length];
        for (var i = 0; i < length; i++)
            _hann[i] = 0.5 - 0.5 * Math.Cos(Math.Tau * i / (length - 1));

        var gain = _hann.Sum();
        _powerScale = 2 / (gain * gain);
    }

    public bool Matches(ReadOnlySpan<float> window, ChordTarget chord, double signalPower, double gatePower)
    {
        for (var i = 0; i < window.Length; i++)
            _samples[i] = window[i] * _hann[i];

        const double minimumSignalShare = 0.025;
        if (chord.BendOpening is { } opening)
            return MatchesBentVoicing(opening, signalPower, gatePower) ||
                chord.BendPeak is { } peak && MatchesBentVoicing(peak, signalPower, gatePower);

        var minimumPower = signalPower * minimumSignalShare;
        if (chord.MajorThirdOverDoubledRoot is int third)
        {
            // The fifth harmonic of an unnotated bass octave can land on the major third.
            var weakTonePower = Math.Max(gatePower, signalPower * .0075);
            if (HasFundamental(chord.LowerMidi - 12, weakTonePower) || !HasFundamental(third, weakTonePower))
                return false;
        }
        foreach (var pitch in chord.Pitches)
            if (pitch != chord.MajorThirdOverDoubledRoot && !HasFundamental(pitch, minimumPower))
                return false;

        return true;
    }

    private bool MatchesBentVoicing(ChordTone[] tones, double signalPower, double gatePower)
    {
        for (var index = 0; index < tones.Length; index++)
        {
            var tone = tones[index];
            if (index > 0 && _samples.Length < _sampleRate * .1 &&
                Frequency(tone.Midi) - Frequency(tones[index - 1].Midi) < 40)
                return false;
            var minimumPower = tone.IsQuiet ? Math.Max(gatePower, signalPower * .0025) : signalPower * .025;
            if (!HasFundamental(tone.Midi, minimumPower))
                return false;
        }
        return true;
    }

    private bool HasFundamental(double midi, double minimumPower)
    {
        var center = MeasurePower(midi);
        if (center < minimumPower)
            return false;

        var lower = MeasurePower(midi - 1);
        var upper = MeasurePower(midi + 1);
        // Interpolate the local spectral peak to reject neighboring notes.
        var curvature = 2 * center - lower - upper;
        return curvature > 0 && Math.Abs(upper - lower) <= curvature;
    }

    private static double Frequency(double midi) => 440 * Math.Pow(2, (midi - 69) / 12.0);

    private double MeasurePower(double midi)
    {
        var hz = Frequency(midi);
        if (hz >= _sampleRate / 2.0)
            return 0;

        var coefficient = 2 * Math.Cos(Math.Tau * hz / _sampleRate);
        double previous = 0;
        double older = 0;
        foreach (var sample in _samples)
        {
            var current = sample + coefficient * previous - older;
            older = previous;
            previous = current;
        }

        return (older * older + previous * previous - coefficient * previous * older) * _powerScale;
    }
}
