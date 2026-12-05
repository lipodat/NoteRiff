using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.Core.Tests;

public sealed class PitchAnalyzerTests
{
    private static readonly PitchSettings Defaults = new();

    [Theory]
    [InlineData(-65)]
    [InlineData(0)]
    [InlineData(65)]
    public void MeasuresDeviationFromSelectedPitchAcrossSemitoneBoundary(double cents)
    {
        var pitch = new PitchEstimate(110 * Math.Pow(2, cents / 1200), 1);

        Assert.Equal(cents, pitch.CentsFromMidi(45), 6);
    }

    [Theory]
    [InlineData(48000, 61.7354, "B1")]
    [InlineData(48000, 65.4064, "C2")]
    [InlineData(48000, 82.4069, "E2")]
    [InlineData(48000, 110, "A2")]
    [InlineData(48000, 146.8324, "D3")]
    [InlineData(48000, 195.9977, "G3")]
    [InlineData(48000, 246.9417, "B3")]
    [InlineData(48000, 329.6276, "E4")]
    [InlineData(44100, 92.4986, "F♯2")]
    [InlineData(44100, 1318.5102, "E6")]
    public void ReportsGuitarPitch(int sampleRate, double frequency, string note)
    {
        var reading = FeedWindow(new PitchAnalyzer(sampleRate), sampleRate,
            time => 0.08 * Math.Sin(Math.Tau * frequency * time), Defaults);

        var pitch = Assert.IsType<PitchEstimate>(reading.Pitch);
        Assert.Equal(note, pitch.NoteName);
        Assert.InRange(pitch.Cents, -12, 12);
        Assert.InRange(pitch.Confidence, 0.95, 1);
        Assert.InRange(reading.LevelDbfs, -26, -24);
    }

    [Fact]
    public void FindsFundamentalWhenSecondHarmonicIsLouder()
    {
        const int sampleRate = 48000;
        const double frequency = 110 * 1.014;
        var reading = FeedWindow(new PitchAnalyzer(sampleRate), sampleRate, time =>
        {
            var phase = Math.Tau * frequency * time;
            return Math.Exp(-10 * time) * (0.08 * Math.Sin(phase) + 0.18 * Math.Sin(2 * phase) + 0.04 * Math.Sin(3 * phase));
        }, Defaults);

        var pitch = Assert.IsType<PitchEstimate>(reading.Pitch);
        Assert.Equal("A2", pitch.NoteName);
        Assert.InRange(pitch.Cents, 20, 30);
    }

    [Fact]
    public void RejectsSilenceDcAndNoise()
    {
        const int sampleRate = 48000;
        var random = new Random(123);
        var silence = FeedWindow(new PitchAnalyzer(sampleRate), sampleRate, _ => 0, Defaults);
        var dc = FeedWindow(new PitchAnalyzer(sampleRate), sampleRate, _ => 0.1, Defaults);
        var noise = FeedWindow(new PitchAnalyzer(sampleRate), sampleRate, _ => random.NextDouble() * 0.12 - 0.06, Defaults);

        Assert.Equal(-100, silence.LevelDbfs, 6);
        Assert.Null(silence.Pitch);
        Assert.Null(dc.Pitch);
        Assert.True(noise.LevelDbfs > Defaults.NoiseGateDbfs);
        Assert.Null(noise.Pitch);
    }

    [Fact]
    public void AppliesNoiseGateAndRequiresFreshWindowAfterReset()
    {
        const int sampleRate = 48000;
        var analyzer = new PitchAnalyzer(sampleRate);
        static double WeakTone(double time) => 0.001 * Math.Sin(Math.Tau * 440 * time);

        Assert.Null(FeedWindow(analyzer, sampleRate, WeakTone, Defaults).Pitch);
        analyzer.Reset();
        Assert.Null(analyzer.AddSample(0, Defaults));
        var reading = FeedWindow(analyzer, sampleRate, WeakTone, new PitchSettings(NoiseGateDbfs: -70));
        Assert.Equal("A4", reading.Pitch?.NoteName);
    }

    [Fact]
    public void ReplacesPitchWithSilenceAsSignalFades()
    {
        const int sampleRate = 48000;
        var analyzer = new PitchAnalyzer(sampleRate);
        Assert.NotNull(FeedWindow(analyzer, sampleRate, time => 0.1 * Math.Sin(Math.Tau * 110 * time), Defaults).Pitch);

        AudioAnalysisFrame? latest = null;
        for (var index = 0; index < sampleRate / 10; index++)
            latest = analyzer.AddSample(0, Defaults) ?? latest;

        Assert.Equal(-100, latest!.Value.LevelDbfs, 6);
        Assert.Null(latest.Value.Pitch);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReportsWrittenChordVoicesAndFlagsSharedHarmonics(bool playThird)
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Open A", [0, 4], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 5, 0, 1), new TabNote(0, 4, 2, 1), new TabNote(0, 3, 2, 1),
             new TabNote(0, 2, 2, 1), new TabNote(0, 1, 0, 1)]);
        var chord = Assert.IsType<ChordTarget>(new PracticeCursor(track).Chord);
        var analyzer = new PitchAnalyzer(sampleRate);
        var third = 440 * Math.Pow(2, (61 - 69) / 12d);
        var fifth = 440 * Math.Pow(2, (52 - 69) / 12d);
        AudioAnalysisFrame? reading = null;
        for (var index = 0; index < sampleRate / 5; index++)
        {
            var phase = Math.Tau * index / sampleRate;
            var sample = .1 * (Math.Sin(110 * phase) + Math.Sin(220 * phase) +
                Math.Sin(fifth * phase) + Math.Sin(2 * fifth * phase) + (playThird ? Math.Sin(third * phase) : 0));
            reading = analyzer.AddSample((float)sample, Defaults, chord) ?? reading;
        }

        var result = Assert.IsType<ChordReading>(reading?.ChordReading);
        Assert.Same(chord, result.Target);
        Assert.Equal(new[]
        {
            new ChordPitchReading(45, 1, true, false),
            new ChordPitchReading(52, 1, true, false),
            new ChordPitchReading(57, 1, true, true),
            new ChordPitchReading(61, 1, playThird, false),
            new ChordPitchReading(64, 1, true, true)
        }, result.Pitches.Select(pitch => pitch with { SpectrumContribution = 0 }));
        var thirdEvidence = result.Pitches.Single(pitch => pitch.Midi == 61).SpectrumContribution;
        if (playThird)
            Assert.True(thirdEvidence > .05, $"Third contribution was {thirdEvidence}");
        else
            Assert.True(thirdEvidence < .01, $"Absent third contribution was {thirdEvidence}");
        Assert.Equal(playThird, reading?.Chord is not null);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void UsesTheJointSpectrumForAQuietChordTone(bool bass, bool extra, bool matches)
    {
        const int sampleRate = 16000;
        var track = new TablatureTrack("G triad", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 6, 3, 1), new(0, 5, 2, 1), new(0, 4, 0, 1), new(0, 3, 0, 1)]);
        var chord = Assert.IsType<ChordTarget>(new PracticeCursor(track).Chord);
        var analyzer = new PitchAnalyzer(sampleRate);
        AudioAnalysisFrame? result = null;
        for (var index = 0; index < sampleRate / 5; index++)
        {
            double Tone(int midi) => Math.Sin(Math.Tau * 440 * Math.Pow(2, (midi - 69) / 12d) * index / sampleRate);
            var sample = (extra ? .034 : .030) * Tone(47) + .13 * Tone(50) + .10 * Tone(55) +
                (bass ? .12 * Tone(43) : 0) + (extra ? .12 * Tone(64) : 0);
            result = analyzer.AddSample((float)sample, Defaults, chord) ?? result;
        }

        var reading = Assert.IsType<ChordReading>(result?.ChordReading);
        var third = reading.Pitches.Single(voice => voice.Midi == 47);
        if (bass)
        {
            Assert.False(third.HasPeak);
            Assert.True(third.HasWeakSupport, $"Third reading was {third}; level was {result?.LevelDbfs}");
        }
        Assert.Equal(bass, reading.Pitches.Single(voice => voice.Midi == 43).HasPeak);
        Assert.Equal(extra ? [64] : Array.Empty<int>(), reading.UnexpectedOpenPitches);
        Assert.Equal(matches, result?.Chord is not null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SeparatesAnOctaveAttackFromAnIncreaseInItsLowerSource(bool upperAttack)
    {
        const int sampleRate = 16000;
        var track = new TablatureTrack("Open A", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 5, 0, 1), new(0, 4, 2, 1), new(0, 3, 2, 1), new(0, 2, 2, 1)]);
        var chord = Assert.IsType<ChordTarget>(new PracticeCursor(track).Chord);
        var analyzer = new PitchAnalyzer(sampleRate);
        var found = false;
        for (var index = 0; index < sampleRate * .49; index++)
        {
            var time = (double)index / sampleRate;
            var change = time > .30;
            var baseAmplitude = change && !upperAttack ? .30 : .12;
            var octaveAmplitude = change ? .24 : .038;
            var sample = baseAmplitude * Math.Sin(Math.Tau * 110 * time) + octaveAmplitude * Math.Sin(Math.Tau * 220 * time);
            if (analyzer.AddSample((float)sample, Defaults, chord)?.ChordReading is { } result)
                found |= result.Pitches.Single(voice => voice.Midi == 57).HasSeparateAttack;
        }

        Assert.Equal(upperAttack, found);
    }

    [Fact]
    public void ReportsOnePitchForTwoWrittenUnisonVoices()
    {
        const int sampleRate = 16000;
        var track = new TablatureTrack("Unison in C", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 5, 3, 1), new(0, 3, 0, 1), new(0, 2, 5, 1), new(0, 1, 0, 1)]);
        var chord = Assert.IsType<ChordTarget>(new PracticeCursor(track).Chord);
        var analyzer = new PitchAnalyzer(sampleRate);
        ChordReading? result = null;
        for (var index = 0; index < sampleRate / 5; index++)
        {
            double Tone(int midi) => Math.Sin(Math.Tau * 440 * Math.Pow(2, (midi - 69) / 12d) * index / sampleRate);
            var sample = .13 * (Tone(48) + Tone(55) + Tone(64));
            result = analyzer.AddSample((float)sample, Defaults, chord)?.ChordReading ?? result;
        }

        var pitch = Assert.Single(Assert.IsType<ChordReading>(result).Pitches, voice => voice.Midi == 64);
        Assert.True(pitch.HasPeak);
        Assert.Equal(2, pitch.WrittenVoices);
        Assert.False(pitch.HasSeparateAttack);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void ChecksPinchHarmonicModesAndCompetingRingingNotes(int partial, bool competing)
    {
        const int sampleRate = 16000;
        var analyzer = new PitchAnalyzer(sampleRate);
        var target = new HarmonicTarget(HarmonicArticulation.Pinch, 45, null, competing ? [45] : []);
        AudioAnalysisFrame? result = null;
        for (var index = 0; index < sampleRate * .19; index++)
        {
            var time = (double)index / sampleRate;
            var sample = time < .05 ? 0 : .20 * Math.Sin(Math.Tau * 110 * partial * time) +
                (competing ? .015 * Math.Sin(Math.Tau * 110 * time) : 0);
            result = analyzer.AddSample((float)sample, Defaults, harmonic: target) ?? result;
        }

        var reading = Assert.IsType<HarmonicReading>(result?.Harmonic);
        Assert.True(reading.MatchesWrittenPitch);
        Assert.Equal(competing, reading.HasCompetingSource);
        Assert.Equal(!competing, reading.HasModalEvidence);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SeparatesACompatibleHarmonicPitchFromTechniqueEvidence(bool hasDampedMode)
    {
        const int sampleRate = 16000;
        var target = new HarmonicTarget(HarmonicArticulation.Natural, 45, 57, []);
        var analyzer = new PitchAnalyzer(sampleRate);
        var heard = false;
        var evidence = false;
        for (var index = 0; index < sampleRate * .20; index++)
        {
            var time = (double)index / sampleRate - .04;
            var sample = time < 0 ? 0 : .25 * Math.Sin(Math.Tau * 220 * time) +
                (hasDampedMode && time < .05 ? .075 * Math.Sin(Math.Tau * 330 * time) : 0);
            if (analyzer.AddSample((float)sample, Defaults, harmonic: target)?.Harmonic is not { } reading)
                continue;
            heard |= reading.MatchesWrittenPitch && reading.HasModalEvidence;
            evidence |= reading.HasTechniqueEvidence;
        }

        Assert.True(heard);
        Assert.Equal(hasDampedMode, evidence);
    }

    private static AudioAnalysisFrame FeedWindow(PitchAnalyzer analyzer, int sampleRate, Func<double, double> signal,
        PitchSettings settings)
    {
        for (var sample = 0; sample < sampleRate / 10; sample++)
        {
            if (analyzer.AddSample((float)signal((double)sample / sampleRate), settings) is { } reading)
                return reading;
        }

        throw new InvalidOperationException("The analyzer did not emit a reading within 100 ms of samples.");
    }
}
