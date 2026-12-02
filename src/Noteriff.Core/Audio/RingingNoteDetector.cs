namespace Noteriff.Core.Audio;

public sealed record RingingNoteTarget(int Midi, bool RequiresNewPluck, IReadOnlyList<int> NearbyPitches,
    IReadOnlyList<int>? HarmonicSources = null, bool TailOnly = false);

public readonly record struct RingingNoteReading(
    RingingNoteTarget Target, double? Cents, double LevelDbfs, double PluckGrowthDb, bool HasNewPluck);

internal sealed class RingingNoteDetector
{
    private const int OffsetStep = 25;
    private const int CenterCandidate = 2;
    private readonly record struct Candidate(double[] Cos, double[] Sin, double CosGain, double SinGain, double CrossGain);

    private readonly RingingNoteTarget _target;
    private readonly int _stride;
    private readonly double[] _weights;
    private readonly double[] _signal;
    private readonly double _weightPower;
    private readonly Candidate[] _candidates;
    private readonly Candidate[] _harmonicSources;
    private readonly (double Power, double Share, double SourcePower)[] _recent;
    private int _frames;

    public RingingNoteDetector(RingingNoteTarget target, int sampleRate, int length)
    {
        _target = target;
        _stride = Math.Max(1, sampleRate / 6000);
        _weights = new double[length / _stride];
        _signal = new double[_weights.Length];
        for (var i = 0; i < _weights.Length; i++)
        {
            var edge = Math.Min(i, _weights.Length - 1 - i);
            _weights[i] = Math.Sin(Math.PI / 2 * Math.Min(1, edge / (0.20 * _weights.Length)));
        }
        _weightPower = Dot(_weights, _weights);

        var background = new List<double[]>();
        foreach (var pitch in target.NearbyPitches)
        {
            var (cos, sin) = Basis(pitch);
            // Changes in amplitude and phase cover decay and small tuning differences.
            var cosSlope = Slope(cos);
            var sinSlope = Slope(sin);
            foreach (var vector in new[] { cos, sin, cosSlope, sinSlope, Slope(cosSlope), Slope(sinSlope) })
            {
                RemoveBackground(vector);
                Normalize(vector);
                background.Add(vector);
            }
        }

        _candidates = new Candidate[2 * CenterCandidate + 1];
        for (var i = 0; i < _candidates.Length; i++)
            _candidates[i] = BuildCandidate(target.Midi + (i - CenterCandidate) * OffsetStep / 100.0, removeBackground: true);
        _harmonicSources = target.HarmonicSources?.Select(pitch => BuildCandidate(pitch, removeBackground: false)).ToArray() ?? [];
        _recent = new (double, double, double)[_harmonicSources.Length > 0 ? 6 : 4];

        Candidate BuildCandidate(double pitch, bool removeBackground)
        {
            var (cos, sin) = Basis(pitch);
            if (removeBackground)
            {
                RemoveBackground(cos);
                RemoveBackground(sin);
            }
            var cosGain = Normalize(cos);
            var crossGain = Dot(sin, cos);
            Subtract(sin, cos, crossGain);
            var sinGain = Normalize(sin);
            return new Candidate(cos, sin, cosGain, sinGain, crossGain);
        }

        (double[] Cos, double[] Sin) Basis(double midi)
        {
            var step = Math.Tau * 440 * Math.Pow(2, (midi - 69) / 12) * _stride / sampleRate;
            var cos = new double[_weights.Length];
            var sin = new double[_weights.Length];
            for (var i = 0; i < _weights.Length; i++)
            {
                var phase = (i - (_weights.Length - 1) / 2.0) * step;
                cos[i] = _weights[i] * Math.Cos(phase);
                sin[i] = _weights[i] * Math.Sin(phase);
            }
            return (cos, sin);
        }

        void RemoveBackground(double[] vector)
        {
            foreach (var component in background)
                Subtract(vector, component, Dot(vector, component));
        }
    }

    public RingingNoteReading Measure(ReadOnlySpan<float> samples, double signalPower, double gatePower)
    {
        for (var i = 0; i < _signal.Length; i++)
        {
            double sum = 0;
            for (var j = 0; j < _stride; j++)
                sum += samples[i * _stride + j];
            _signal[i] = sum * _weights[i] / _stride;
        }

        var peak = 0;
        Span<double> scores = stackalloc double[_candidates.Length];
        double cosResponse = 0, sinResponse = 0, centerPower = 0;
        for (var i = 0; i < _candidates.Length; i++)
        {
            var (cos, sin, _, _, _) = _candidates[i];
            var x = Dot(_signal, cos);
            var y = Dot(_signal, sin);
            if (i == CenterCandidate)
                centerPower = Power(_candidates[i], x, y);
            scores[i] = x * x + y * y;
            if (scores[i] >= scores[peak])
            {
                peak = i;
                cosResponse = x;
                sinResponse = y;
            }
        }

        var power = Power(_candidates[peak], cosResponse, sinResponse);
        double? cents = null;
        if (peak > 0 && peak < scores.Length - 1 && signalPower >= gatePower && power >= signalPower * 0.0075 &&
            scores[peak] / _weightPower >= gatePower * 0.10 && power >= gatePower * 0.2)
        {
            var lower = scores[peak - 1];
            var upper = scores[peak + 1];
            var curvature = 2 * scores[peak] - lower - upper;
            var offset = curvature > 0 ? (upper - lower) / (2 * curvature) : 0;
            cents = (peak - CenterCandidate + offset) * OffsetStep;
        }

        // Compare with the same pitch before the pluck. A louder neighboring string
        // or a steady note left ringing should not count as a fresh pluck.
        var share = centerPower / Math.Max(gatePower, signalPower);
        double sourcePower = 0;
        foreach (var source in _harmonicSources)
            sourcePower += Power(source, Dot(_signal, source.Cos), Dot(_signal, source.Sin));
        var older = _recent[_frames % _recent.Length];
        var newer = _recent[(_frames + 1) % _recent.Length];
        _recent[_frames++ % _recent.Length] = (centerPower, share, sourcePower);
        var absoluteGrowthDb = Decibels(centerPower) - Decibels(Math.Max(older.Power, newer.Power));
        var growthDb = _frames < _recent.Length ? 0 : share >= 0.6
            ? absoluteGrowthDb
            : Decibels(share) - Decibels(Math.Max(older.Share, newer.Share));
        if (_harmonicSources.Length > 0 && _frames >= _recent.Length)
        {
            // A fresh pluck of the lower string can raise the target's overtone too.
            // Look for an absolute rise at the target while its possible sources stay level or decay.
            growthDb = absoluteGrowthDb;
            if (sourcePower > Math.Max(gatePower, Math.Max(older.SourcePower, newer.SourcePower) * 1.5))
                growthDb = 0;
        }
        var minimumTargetPower = _target.RequiresNewPluck ? gatePower : gatePower * 0.2;
        var hasNewPluck = cents is not null && centerPower >= minimumTargetPower && growthDb >= 4 && absoluteGrowthDb >= 1.5;
        return new RingingNoteReading(_target, cents, Decibels(power), growthDb, hasNewPluck);
    }

    private static double Decibels(double power) => 10 * Math.Log10(Math.Max(1e-10, power));

    private static double Power(Candidate candidate, double cosResponse, double sinResponse)
    {
        var sinAmplitude = sinResponse / candidate.SinGain;
        var cosAmplitude = (cosResponse - sinAmplitude * candidate.CrossGain) / candidate.CosGain;
        return (cosAmplitude * cosAmplitude + sinAmplitude * sinAmplitude) / 2;
    }

    private static double[] Slope(double[] vector)
    {
        var slope = new double[vector.Length];
        for (var i = 0; i < slope.Length; i++)
            slope[i] = vector[i] * (2.0 * i / (slope.Length - 1) - 1);
        return slope;
    }

    private static double Normalize(double[] vector)
    {
        var norm = Math.Sqrt(Dot(vector, vector));
        for (var i = 0; i < vector.Length; i++)
            vector[i] /= norm;
        return norm;
    }

    private static double Dot(double[] left, double[] right)
    {
        double sum = 0;
        for (var i = 0; i < left.Length; i++)
            sum += left[i] * right[i];
        return sum;
    }

    private static void Subtract(double[] vector, double[] component, double scale)
    {
        for (var i = 0; i < vector.Length; i++)
            vector[i] -= scale * component[i];
    }
}
