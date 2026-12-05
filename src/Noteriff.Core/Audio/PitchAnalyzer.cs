using Noteriff.Core.Music;

namespace Noteriff.Core.Audio;

public sealed class PitchAnalyzer
{
    internal const double PitchWindowSeconds = 0.045;
    internal const double FrameIntervalSeconds = 0.020;
    internal const double BendFrameIntervalSeconds = 0.010;
    private const double MinimumHz = 50;
    private const double MaximumHz = 1500;
    private const double ChordGateMarginDb = 8;

    public static bool SupportsMidiPitch(double pitch) =>
        440 * Math.Pow(2, (pitch - 69) / 12.0) is >= MinimumHz and <= MaximumHz;
    private readonly int _sampleRate;
    private readonly float[] _window;
    private readonly int _pitchWindowLength;
    private readonly int _chordWindowLength;
    private readonly int _hopSize;
    private readonly int _bendHopSize;
    private readonly int _decimation;
    private readonly double _analysisRate;
    private readonly double[] _samples;
    private readonly double[] _difference;
    private readonly int _minLag;
    private readonly int _maxLag;
    private readonly AttackDetector _attackDetector;
    private readonly ChordDetector _chordDetector;
    private ChordDetector? _shortChordDetector;
    private RingingNoteTarget? _ringingNoteTarget;
    private RingingNoteDetector? _ringingNoteDetector;
    private long _sampleNumber;
    private long? _attackSample;
    private long? _lastAttackSample;
    private int _count;
    private int _bufferedSamples;

    public PitchAnalyzer(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);
        _sampleRate = sampleRate;
        _pitchWindowLength = (int)Math.Ceiling(sampleRate * PitchWindowSeconds);
        _chordWindowLength = (int)Math.Ceiling(sampleRate * 0.130);
        _window = new float[(int)Math.Ceiling(sampleRate * 0.180)];
        _count = _window.Length - _pitchWindowLength;
        _hopSize = (int)Math.Ceiling(sampleRate * FrameIntervalSeconds);
        _bendHopSize = (int)Math.Ceiling(sampleRate * BendFrameIntervalSeconds);
        _decimation = Math.Max(1, sampleRate / 12000);
        _analysisRate = (double)sampleRate / _decimation;
        _samples = new double[_pitchWindowLength / _decimation];
        _minLag = (int)Math.Floor(_analysisRate / MaximumHz);
        _maxLag = (int)Math.Ceiling(_analysisRate / MinimumHz) + 1;
        _difference = new double[_maxLag + 1];
        _attackDetector = new AttackDetector(sampleRate);
        _chordDetector = new ChordDetector(sampleRate, _chordWindowLength);
    }

    public void Reset()
    {
        _count = _window.Length - _pitchWindowLength;
        _bufferedSamples = 0;
        _sampleNumber = 0;
        _attackSample = null;
        _lastAttackSample = null;
        _chordDetector.ResetEvidence();
        _shortChordDetector?.ResetEvidence();
        _attackDetector.Reset();
        _ringingNoteTarget = null;
        _ringingNoteDetector = null;
    }

    public AudioAnalysisFrame? AddSample(float sample, PitchSettings settings, ChordTarget? expectedChord = null,
        RingingNoteTarget? ringingNote = null, long? bendMidi = null, HarmonicTarget? harmonic = null)
    {
        sample = float.IsFinite(sample) ? sample : 0;
        _sampleNumber++;
        if (_attackDetector.AddSample(sample, settings.NoiseGateDbfs))
            _attackSample = _lastAttackSample = _sampleNumber;
        _window[_count++] = sample;
        if (_bufferedSamples < _window.Length)
            _bufferedSamples++;
        if (_count < _window.Length)
            return null;

        var reading = AnalyzeWindow(settings, expectedChord, ringingNote, bendMidi, harmonic) with
        {
            HasAttack = _attackSample.HasValue,
            SamplesSinceAttack = _attackSample is { } attack ? (int)(_sampleNumber - attack) : null,
            UsesBendWindow = bendMidi.HasValue
        };
        _attackSample = null;
        var hopSize = bendMidi.HasValue ? _bendHopSize : _hopSize;
        _window.AsSpan(hopSize).CopyTo(_window);
        _count -= hopSize;
        return reading;
    }

    private AudioAnalysisFrame AnalyzeWindow(PitchSettings settings, ChordTarget? expectedChord,
        RingingNoteTarget? ringingNote, long? bendMidi, HarmonicTarget? harmonic)
    {
        var windowLength = _pitchWindowLength;
        var maxLag = _maxLag;
        if (bendMidi is long midi)
        {
            // Use a shorter window for moving pitch, with enough samples for low strings and octave errors.
            var frequency = 440 * Math.Pow(2, (midi - 69) / 12d);
            windowLength = (int)Math.Ceiling(Math.Clamp(3 / frequency, .015, PitchWindowSeconds) * _sampleRate);
            maxLag = (int)Math.Min(_maxLag, Math.Ceiling(2 * _analysisRate / frequency) + 1);
        }
        var pitchWindow = _window.AsSpan(^windowLength);
        double sum = 0;
        double sumOfSquares = 0;
        foreach (var sample in pitchWindow)
        {
            sum += sample;
            sumOfSquares += (double)sample * sample;
        }

        var mean = sum / pitchWindow.Length;
        var power = sumOfSquares / pitchWindow.Length - mean * mean;
        var levelDbfs = 10 * Math.Log10(Math.Max(1e-10, power));
        var gatePower = Math.Pow(10, settings.NoiseGateDbfs / 10);
        if (!ReferenceEquals(ringingNote, _ringingNoteTarget))
        {
            _ringingNoteTarget = ringingNote;
            _ringingNoteDetector = ringingNote is null ? null : new RingingNoteDetector(ringingNote, _sampleRate, _window.Length);
        }

        var ringing = _bufferedSamples == _window.Length
            ? _ringingNoteDetector?.Measure(_window, power, gatePower)
            : null;
        if (levelDbfs < settings.NoiseGateDbfs)
            return new AudioAnalysisFrame(levelDbfs, null) { RingingNote = ringing };

        if (expectedChord is { AllowsMutedStrum: false } chord && (!chord.IsOctave || chord.BendVoices.Count > 0))
        {
            // A quiet decay can briefly fit a two-tone template even though no chord was played.
            if (chord.Pitches.Count == 2 && levelDbfs < Math.Min(-42, settings.NoiseGateDbfs + ChordGateMarginDb))
                return new AudioAnalysisFrame(levelDbfs, null) { RingingNote = ringing };
            var shortMatch = (chord.CanUseShortWindow || chord.BendOpening is not null) && MatchesShortChord(chord, power, gatePower);
            ChordReading? chordReading = null;
            var strumAttack = _sampleNumber - _lastAttackSample <= .16 * _sampleRate ? _lastAttackSample : null;
            var longMatch = _bufferedSamples >= _chordWindowLength &&
                (!shortMatch || chord is { BendOpening: null, WrittenPitches: not null }) &&
                _chordDetector.Matches(_window.AsSpan(^_chordWindowLength), chord, power, gatePower, out chordReading, strumAttack);
            return new AudioAnalysisFrame(levelDbfs, null)
            {
                RingingNote = ringing,
                Chord = shortMatch || longMatch ? chord : null,
                ChordReading = chordReading,
                ChordBend = chord.BendVoices.Count > 0 && _shortChordDetector is { } bendDetector
                    ? bendDetector.ReadBend(_window.AsSpan(^bendDetector.WindowLength), chord,
                        power, gatePower, _attackSample.HasValue)
                    : null
            };
        }

        // Average adjacent samples before decimating to reduce high-frequency aliasing.
        var sampleCount = pitchWindow.Length / _decimation;
        for (var index = 0; index < sampleCount; index++)
        {
            double average = 0;
            for (var offset = 0; offset < _decimation; offset++)
                average += pitchWindow[index * _decimation + offset];
            _samples[index] = average / _decimation;
        }

        var reading = new AudioAnalysisFrame(levelDbfs, FindPitch(1 - settings.MinimumConfidence, sampleCount, maxLag)) { RingingNote = ringing };
        if (harmonic is not null)
        {
            var length = (int)Math.Ceiling(_sampleRate * .065);
            if (_bufferedSamples >= length)
            {
                _shortChordDetector ??= new ChordDetector(_sampleRate, length);
                reading = reading with
                {
                    Harmonic = _shortChordDetector.ReadHarmonic(_window.AsSpan(^length), harmonic, reading.Pitch,
                        gatePower, _lastAttackSample, _sampleNumber)
                };
            }
        }
        if (expectedChord is { AllowsMutedStrum: true, IsOctave: false } mutedChord && MatchesShortChord(mutedChord, power, gatePower))
            reading = reading with { Chord = mutedChord };
        return reading;
    }

    private bool MatchesShortChord(ChordTarget chord, double power, double gatePower)
    {
        // A short strum may end before the regular 130 ms window sees the chord clearly.
        var length = (int)Math.Ceiling(_sampleRate * 0.065);
        if (_bufferedSamples < length)
            return false;

        _shortChordDetector ??= new ChordDetector(_sampleRate, length);
        return _shortChordDetector.Matches(_window.AsSpan(^length), chord, power, gatePower);
    }

    private PitchEstimate? FindPitch(double maximumDifference, int sampleCount, int maxLag)
    {
        // YIN cumulative mean-normalized difference, using the same number of comparisons for every lag.
        _difference[0] = 1;
        var comparedSamples = sampleCount - maxLag;
        double runningSum = 0;
        for (var lag = 1; lag <= maxLag; lag++)
        {
            double difference = 0;
            for (var index = 0; index < comparedSamples; index++)
            {
                var delta = _samples[index] - _samples[index + lag];
                difference += delta * delta;
            }

            runningSum += difference;
            _difference[lag] = runningSum > 0 ? difference * lag / runningSum : 1;
        }

        for (var lag = _minLag; lag < maxLag; lag++)
        {
            var left = _difference[lag - 1];
            var center = _difference[lag];
            var right = _difference[lag + 1];
            if (center > maximumDifference || center > left || center > right)
                continue;

            var curvature = left - 2 * center + right;
            var offset = curvature > 0 ? (left - right) / (2 * curvature) : 0;
            var frequency = _analysisRate / (lag + offset);
            if (frequency is >= MinimumHz and <= MaximumHz)
                return new PitchEstimate(frequency, Math.Clamp(1 - center, 0, 1));
        }

        return null;
    }
}
