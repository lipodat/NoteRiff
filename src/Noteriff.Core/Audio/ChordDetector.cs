using Noteriff.Core.Music;

namespace Noteriff.Core.Audio;

internal sealed class ChordDetector
{
    private readonly int _sampleRate;
    private readonly double[] _hann;
    private readonly double[] _samples;
    private readonly double _powerScale;
    private ChordTarget? _fitTarget;
    private ChordSpectrumFit? _fit;
    private double[] _previousPowers = [];
    private bool[] _attackEvidence = [];
    private long? _evidenceAttack;
    private ChordTarget? _bendTarget;
    private double?[] _lastBendOffsets = [];
    private HarmonicTarget? _harmonicTarget;
    private long? _harmonicAttack;
    private double _initialOffModeRatio;
    public int WindowLength => _samples.Length;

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
        => Matches(window, chord, signalPower, gatePower, out _);

    public void ResetEvidence()
    {
        _fitTarget = null;
        _bendTarget = null;
        _harmonicTarget = null;
    }

    public ChordBendReading ReadBend(ReadOnlySpan<float> window, ChordTarget chord, double signalPower,
        double gatePower, bool attack)
    {
        if (!ReferenceEquals(chord, _bendTarget))
        {
            _bendTarget = chord;
            _lastBendOffsets = new double?[chord.BendVoices.Count];
        }
        if (attack)
            Array.Clear(_lastBendOffsets);
        LoadWindow(window);
        var voices = new BendVoiceReading[chord.BendVoices.Count];
        var resolution = (double)_sampleRate / window.Length;
        var hasStableVoices = chord.FixedBendTones.All(tone =>
            HasFundamental(tone.Midi, Math.Max(gatePower, signalPower * (tone.IsQuiet ? .0025 : .025))));
        for (var index = 0; index < voices.Length; index++)
        {
            var voice = chord.BendVoices[index];
            var low = voice.Offsets.Min() - .5;
            var high = voice.Offsets.Max() + .5;
            if (_lastBendOffsets[index] is { } previous)
            {
                low = Math.Max(low, previous - .90);
                high = Math.Min(high, previous + .90);
            }

            double? bestOffset = null;
            double bestPower = 0;
            for (var offset = Math.Ceiling(low * 8) / 8; offset <= high; offset += .125)
            {
                var midi = voice.BaseMidi + offset;
                var frequency = Frequency(midi);
                var minimumPower = Math.Max(gatePower, signalPower * .005);
                var agrees = false;
                double power = 0;
                for (var harmonic = 1; harmonic <= 3; harmonic++)
                {
                    var partial = frequency * harmonic;
                    if (OverlapsFixedVoice(partial, chord, resolution))
                        continue;
                    var partialMidi = midi + 12 * Math.Log2(harmonic);
                    var measured = MeasurePower(partialMidi);
                    if (measured < minimumPower || !IsLocalBendPeak(partialMidi, partial, resolution, measured))
                        continue;
                    power += measured / harmonic;
                    agrees |= harmonic == 1 || OverlapsFixedVoice(frequency, chord, resolution);
                }
                if (!agrees)
                    continue;
                if (power > bestPower)
                {
                    bestOffset = offset;
                    bestPower = power;
                }
            }
            // The common peak at a unison cannot locate the moving voice. Preserve
            // that ambiguity and let the phase tracker use the preceding approach.
            var converged = bestOffset is null && hasStableVoices && _lastBendOffsets[index] is { } last &&
                voice.Offsets.Any(target => Math.Abs(target - last) <= 1 &&
                    chord.FixedBendTones.Any(tone => Math.Abs(tone.Midi - voice.BaseMidi - target) < .1));
            if (!converged)
                _lastBendOffsets[index] = bestOffset;
            voices[index] = new BendVoiceReading(voice.StringNumber, bestOffset, converged);
        }
        for (var first = 0; first < voices.Length; first++)
        for (var second = first + 1; second < voices.Length; second++)
            if (voices[first].Semitones is { } left && voices[second].Semitones is { } right &&
                Math.Abs(Frequency(chord.BendVoices[first].BaseMidi + left) -
                    Frequency(chord.BendVoices[second].BaseMidi + right)) < resolution)
            {
                voices[first] = voices[first] with { Semitones = null, IsConverged = true };
                voices[second] = voices[second] with { Semitones = null, IsConverged = true };
            }
        return new ChordBendReading(chord, Array.AsReadOnly(voices), hasStableVoices);
    }

    public HarmonicReading? ReadHarmonic(ReadOnlySpan<float> window, HarmonicTarget target, PitchEstimate? estimate,
        double gatePower, long? attackAt, long currentSample)
    {
        LoadWindow(window);
        var nearAttack = currentSample - attackAt <= .18 * _sampleRate;
        if (!ReferenceEquals(target, _harmonicTarget) || attackAt != _harmonicAttack)
        {
            _harmonicTarget = target;
            _harmonicAttack = attackAt;
            _initialOffModeRatio = 0;
        }
        if (nearAttack && (estimate is null || MeasurePower(69 + 12 * Math.Log2(estimate.Value.FrequencyHz / 440)) < gatePower))
        {
            double bestPower = 0;
            for (var mode = 2; mode <= 12; mode++)
            {
                var midi = target.BaseMidi + 12 * Math.Log2(mode);
                if (target.Articulation != HarmonicArticulation.Pinch && (int)Math.Round(midi) != target.WrittenMidi)
                    continue;
                var power = MeasurePower(midi);
                if (power > bestPower && HasFundamental(midi, gatePower * 4, power))
                {
                    estimate = new PitchEstimate(Frequency(midi), 1);
                    bestPower = power;
                }
            }
        }
        if (estimate is not { } pitch)
            return null;

        var partial = (int)Math.Round(pitch.FrequencyHz / Frequency(target.BaseMidi));
        var allowed = target.Articulation == HarmonicArticulation.Pinch || target.WrittenMidi == pitch.Midi;
        if (!allowed || partial is < 2 or > 12 ||
            Math.Abs(12 * Math.Log2(pitch.FrequencyHz / (partial * Frequency(target.BaseMidi)))) > .45)
            return new HarmonicReading(target, pitch, false, false, false);

        var sounding = target.BaseMidi + 12 * Math.Log2(partial);
        var competing = target.OtherRingingPitches.Any(midi => midi < pitch.Midi &&
            IsHarmonic(pitch.Midi, midi) && HasFundamental(midi, gatePower));
        var modePower = MeasurePower(sounding);
        double otherPower = 0;
        double offModePeak = 0;
        var earlyAttack = currentSample - attackAt is long age && age >= .020 * _sampleRate && age <= .08 * _sampleRate;
        for (var mode = 1; mode <= Math.Max(5, partial + 1); mode++)
            if (mode % partial != 0)
                CompareOffMode(target.BaseMidi + 12 * Math.Log2(mode));
        CompareOffMode(sounding + 12 * Math.Log2(1.5));

        var modalEvidence = nearAttack && !competing && modePower > Math.Max(gatePower, 4 * otherPower);
        var offModeRatio = otherPower / Math.Max(gatePower, modePower);
        if (earlyAttack)
            _initialOffModeRatio = Math.Max(_initialOffModeRatio, offModePeak / Math.Max(gatePower, modePower));
        // A fretted tone can have the same steady-state modes. An off-mode
        // transient that fades while the expected mode rings gives extra evidence.
        return new HarmonicReading(target, pitch, allowed, modalEvidence, competing)
        {
            HasTechniqueEvidence = modalEvidence && _initialOffModeRatio >= .03 && offModeRatio <= .3 * _initialOffModeRatio
        };

        void CompareOffMode(double midi)
        {
            var power = MeasurePower(midi);
            otherPower = Math.Max(otherPower, power);
            if (earlyAttack && HasFundamental(midi, gatePower, power))
                offModePeak = Math.Max(offModePeak, power);
        }
    }

    private static bool OverlapsFixedVoice(double frequency, ChordTarget chord, double resolution)
    {
        foreach (var tone in chord.FixedBendTones)
        {
            var fundamental = Frequency(tone.Midi);
            var harmonic = Math.Round(frequency / fundamental);
            if (harmonic >= 1 && Math.Abs(frequency - harmonic * fundamental) < 1.5 * resolution)
                return true;
        }
        return false;
    }

    private bool IsLocalBendPeak(double midi, double frequency, double resolution, double power)
    {
        var distance = 12 * Math.Log2(1 + .6 * resolution / frequency);
        return power >= MeasurePower(midi - distance) && power >= MeasurePower(midi + distance);
    }

    public bool Matches(ReadOnlySpan<float> window, ChordTarget chord, double signalPower, double gatePower,
        out ChordReading? reading, long? strumAttack = null)
    {
        reading = null;
        LoadWindow(window);

        const double minimumSignalShare = 0.025;
        if (chord.BendOpening is { } opening)
            return MatchesBentVoicing(opening, signalPower, gatePower) ||
                chord.BendPeak is { } peak && MatchesBentVoicing(peak, signalPower, gatePower);

        var minimumPower = signalPower * minimumSignalShare;
        var weakTonePower = Math.Max(gatePower, signalPower * .0075);
        if (_samples.Length >= _sampleRate * .1 && chord is { AllowsMutedStrum: false, WrittenPitches: { } written })
        {
            if (!ReferenceEquals(_fitTarget, chord))
            {
                var targets = written.Distinct().Concat(chord.UnplayedOpenPitches).ToArray();
                _fit = new ChordSpectrumFit(targets, chord.HeldPitches, (double)_sampleRate / window.Length);
                _previousPowers = new double[targets.Length];
                _attackEvidence = new bool[targets.Length];
                _evidenceAttack = null;
                _fitTarget = chord;
            }
            if (_evidenceAttack != strumAttack)
            {
                Array.Clear(_attackEvidence);
                _evidenceAttack = strumAttack;
            }
            var contributions = _fit!.Measure(MeasurePower);
            var pitches = new List<ChordPitchReading>();
            Span<double> powers = stackalloc double[written.Count];
            foreach (var group in written.GroupBy(pitch => pitch))
            {
                var index = pitches.Count;
                var midi = group.Key;
                powers[index] = MeasurePower(midi);
                var hasPeak = HasFundamental(midi,
                    midi == chord.MajorThirdOverDoubledRoot ? weakTonePower : minimumPower, powers[index]);
                var sharesHarmonic = pitches.Any(lower => lower.HasPeak && IsHarmonic(midi, lower.Midi)) ||
                    chord.HeldPitches.Any(held => held == midi || IsHarmonic(midi, held));
                var contribution = contributions[index] / signalPower;
                var weakSupport = !hasPeak && !sharesHarmonic && contribution >= .008 &&
                    HasFundamental(midi, Math.Max(gatePower, signalPower * .008), powers[index]);
                if (strumAttack.HasValue && sharesHarmonic && _previousPowers[index] >= gatePower &&
                    powers[index] >= 2.5 * _previousPowers[index] && !chord.HeldPitches.Any(held => held == midi || IsHarmonic(midi, held)))
                {
                    // Attribute growth at a shared frequency only while its lower sources stay steady.
                    var lowerGrew = false;
                    for (var lower = 0; lower < index; lower++)
                        if (IsHarmonic(midi, pitches[lower].Midi) && powers[lower] > 1.25 * _previousPowers[lower])
                            lowerGrew = true;
                    _attackEvidence[index] |= !lowerGrew;
                }
                pitches.Add(new ChordPitchReading(midi, group.Count(), hasPeak, sharesHarmonic)
                {
                    SpectrumContribution = contribution,
                    HasSeparateAttack = hasPeak && _attackEvidence[index],
                    HasWeakSupport = weakSupport
                });
            }
            powers[..pitches.Count].CopyTo(_previousPowers.AsSpan(0, pitches.Count));
            var unexpected = new List<int>();
            for (var index = 0; index < chord.UnplayedOpenPitches.Count; index++)
            {
                var midi = chord.UnplayedOpenPitches[index];
                if (contributions[pitches.Count + index] >= minimumPower &&
                    HasFundamental(midi, minimumPower) &&
                    !pitches.Any(pitch => pitch.HasPeak && IsHarmonic(midi, pitch.Midi)) &&
                    !chord.HeldPitches.Any(held => IsHarmonic(midi, held)))
                    unexpected.Add(midi);
            }
            reading = new ChordReading(chord, pitches.AsReadOnly()) { UnexpectedOpenPitches = unexpected.AsReadOnly() };
        }

        if (chord.MajorThirdOverDoubledRoot is int third)
        {
            // The fifth harmonic of an unnotated bass octave can land on the major third.
            if (HasFundamental(chord.LowerMidi - 12, weakTonePower) || !HasFundamental(third, weakTonePower))
                return false;
        }
        var canUseWeakEvidence = reading?.UnexpectedOpenPitches.Count == 0;
        foreach (var pitch in chord.Pitches)
            if (pitch != chord.MajorThirdOverDoubledRoot &&
                !(reading is null ? HasFundamental(pitch, minimumPower) : reading.Pitches.Any(result => result.Midi == pitch &&
                    (result.HasPeak || result.HasWeakSupport && canUseWeakEvidence))))
                return false;

        return true;
    }

    private void LoadWindow(ReadOnlySpan<float> window)
    {
        for (var i = 0; i < window.Length; i++)
            _samples[i] = window[i] * _hann[i];
    }

    private static bool IsHarmonic(int midi, int lowerMidi)
    {
        var semitones = midi - lowerMidi;
        var harmonic = Math.Round(Math.Pow(2, semitones / 12d));
        return harmonic >= 2 && Math.Abs(semitones - 12 * Math.Log2(harmonic)) <= .25;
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

    private bool HasFundamental(double midi, double minimumPower, double? measuredPower = null)
    {
        var center = measuredPower ?? MeasurePower(midi);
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
