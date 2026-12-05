namespace Noteriff.Core.Audio;

internal sealed class ChordSpectrumFit
{
    // Broad power envelopes for generic guitar notes. Fit their levels independently
    // because the strings in one strum can have very different amplitudes.
    private static readonly double[] PartialWeights = [1, .5, .28, .17, .11, .08];
    private readonly double[] _bins;
    private readonly int[][] _templates;
    private static readonly double TemplateNorm = PartialWeights.Sum(value => value * value);
    private readonly double[] _observed;
    private readonly double[] _residual;
    private readonly double[] _levels;
    private readonly int _targetCount;

    public ChordSpectrumFit(int[] pitches, IReadOnlyList<int> heldPitches, double resolutionHz)
    {
        _targetCount = pitches.Length;
        var candidates = pitches.Concat(heldPitches).Distinct().ToArray();
        var frequencies = candidates.Select(midi => 440 * Math.Pow(2, (midi - 69) / 12d)).ToList();
        _templates = new int[candidates.Length][];
        for (var voice = 0; voice < candidates.Length; voice++)
        {
            var template = new int[PartialWeights.Length];
            for (var partial = 0; partial < PartialWeights.Length; partial++)
            {
                var frequency = frequencies[voice] * (partial + 1);
                var bin = partial == 0 ? voice : frequencies.FindIndex(candidate =>
                    Math.Abs(candidate - frequency) < resolutionHz / 2);
                if (bin < 0)
                {
                    bin = frequencies.Count;
                    frequencies.Add(frequency);
                }
                template[partial] = bin;
            }
            _templates[voice] = template;
        }
        _bins = frequencies.Select(frequency => 69 + 12 * Math.Log2(frequency / 440)).ToArray();
        _observed = new double[_bins.Length];
        _residual = new double[_bins.Length];
        _levels = new double[candidates.Length];
    }

    public double[] Measure(Func<double, double> measurePower)
    {
        for (var bin = 0; bin < _bins.Length; bin++)
            _observed[bin] = Math.Max(0, measurePower(_bins[bin]));

        var fullError = Fit(-1);
        var evidence = new double[_targetCount];
        for (var voice = 0; voice < evidence.Length; voice++)
            evidence[voice] = Math.Sqrt(Math.Max(0, Fit(voice) - fullError));
        return evidence;
    }

    private double Fit(int excluded)
    {
        _observed.CopyTo(_residual, 0);
        Array.Clear(_levels);
        for (var pass = 0; pass < 12; pass++)
        {
            for (var voice = 0; voice < _templates.Length; voice++)
            {
                if (voice == excluded)
                    continue;
                var template = _templates[voice];
                double projection = 0;
                for (var partial = 0; partial < template.Length; partial++)
                    projection += PartialWeights[partial] * _residual[template[partial]];
                var delta = Math.Max(-_levels[voice], projection / TemplateNorm);
                _levels[voice] += delta;
                for (var partial = 0; partial < template.Length; partial++)
                    _residual[template[partial]] -= delta * PartialWeights[partial];
            }
        }

        return _residual.Sum(value => value * value);
    }
}
