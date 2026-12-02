using Noteriff.App.Audio;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Tests;

public sealed class MetronomeSourceTests
{
    private const int Rate = 48_000;
    private static readonly int[] Tuning = [64, 59, 55, 50, 45, 40];

    [Fact]
    public void AccentsBarStartsAndFollowsTheWrittenPulseAcrossMeterAndTempoChanges()
    {
        var track = new TablatureTrack("Mixed meter", [0, 3, 6], Tuning, [new(0, 6, 0, 1)],
            new TempoMap(120, [new(3, 60)]), [new(3, 4), new(6, 8)]);
        var tempo = Start(track);
        var source = new MetronomeSource(Rate, track, MetronomeMode.Throughout, () => 0);
        source.Update(tempo.PlaybackClock);

        Assert.True(Peak(source, 0) > Peak(source, .5));
        Assert.True(Peak(source, 1) > Peak(source, 1.5));
        Assert.True(Peak(source, 2.5) > Peak(source, 3));
        Assert.True(Peak(source, 4.5) > 0);
        Assert.Equal(0, Peak(source, 4.75));
        Assert.Equal(0, Peak(source, 5.5));
    }

    [Fact]
    public void SuppressesDirectClickLeakageWhileKeepingTheGuitarAttackAndPitch()
    {
        var track = new TablatureTrack("Click leakage", 1, [new(0, 6, 0, 1)]);
        var tempo = Start(track);
        var source = new MetronomeSource(Rate, track, MetronomeMode.Throughout, () => 0);
        source.Update(tempo.PlaybackClock);
        var samples = new float[Rate / 2];
        source.Render(samples, .8);
        var clickOnly = Analyze(samples, withGuitar: false);
        var guitar = Analyze(samples, withGuitar: true);
        Assert.DoesNotContain(clickOnly, frame => frame.HasAttack || frame.Pitch is not null);
        Assert.Contains(guitar, frame => frame.HasAttack);
        Assert.Contains(guitar, frame => frame.Pitch?.Midi == 40);
    }

    private static IReadOnlyList<AudioAnalysisFrame> Analyze(float[] samples, bool withGuitar)
    {
        var filter = new MetronomeNotch(Rate);
        var analyzer = new PitchAnalyzer(Rate);
        var settings = new PitchSettings();
        var frames = new List<AudioAnalysisFrame>();
        for (var index = 0; index < samples.Length; index++)
        {
            var timeSinceBeat = index / (double)Rate - .2;
            var note = withGuitar && timeSinceBeat >= 0 ? .2 * Math.Sin(2 * Math.PI * 82.40689 * timeSinceBeat) : 0;
            var sample = filter.Filter((float)(samples[index] + note));
            if (analyzer.AddSample(sample, settings) is { } frame)
                frames.Add(frame);
        }
        return frames;
    }

    [Fact]
    public void CountInUsesTheLocalMeterAndKeepsItsPhaseAcrossPauseSpeedAndLoop()
    {
        var track = new TablatureTrack("Three eighths", [0, 1.5], Tuning, [new(0, 6, 0, .25)],
            new TempoMap(120, []), [new(3, 8)]);
        var tempo = Start(track, loop: true);
        var source = new MetronomeSource(Rate, track, MetronomeMode.CountIn, () => 0);
        source.Update(tempo.PlaybackClock);
        Assert.True(Peak(source, .25) > 0);
        Assert.Equal(0, Peak(source, .5));

        tempo.TogglePause(.125);
        source.Update(tempo.PlaybackClock);
        Assert.Equal(0, Peak(source, .25));
        tempo.SetSpeed(.5, 50);
        tempo.TogglePause(1);
        source.Update(tempo.PlaybackClock);
        Assert.Equal(0, Peak(source, 1.125));
        Assert.True(Peak(source, 1.25) > 0);

        Assert.Equal(3, tempo.DisplayCountInAt(3.25));
        Assert.True(Peak(source, 3.25) > 0);
        Assert.True(Peak(source, 3.75) > 0);
        Assert.True(Peak(source, 4.25) > 0);
        Assert.Equal(0, Peak(source, 4.75));
        tempo.AdvanceTo(3.28, _ => { });
        source.Update(tempo.PlaybackClock);
        Assert.Equal(1, tempo.CompletedLoops);
        Assert.True(Peak(source, 3.75) > 0);
    }

    private static TempoPractice Start(TablatureTrack track, bool loop = false)
    {
        var cursor = new PracticeCursor(track);
        if (loop)
            Assert.True(cursor.TrySetLoop(0, 0));
        return new TempoPractice(cursor, new PitchMatcher(35, .85), 0, 100);
    }

    private static float Peak(MetronomeSource source, double start)
    {
        var samples = new float[Rate / 100];
        source.Render(samples, start);
        return samples.Max(sample => Math.Abs(sample));
    }
}
