using Noteriff.Core.Audio;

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
