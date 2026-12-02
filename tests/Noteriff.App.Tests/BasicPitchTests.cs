using Noteriff.App.Audio;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Tests;

public sealed class BasicPitchTests
{
    [Fact]
    public void BothDetectorsAnalyzeTheSameArpeggioAndTheModelSeparatesItsAttacks()
    {
        var audio = new float[BasicPitchModel.WindowSamples];
        for (var i = 0; i < audio.Length; i++)
        {
            var time = i / (double)BasicPitchModel.SampleRate;
            audio[i] = (float)(Pluck(time - .30, 82.40689, .26) + Pluck(time - .84, 195.99772, .12));
        }

        var classical = new PitchAnalyzer(BasicPitchModel.SampleRate);
        var settings = new PitchSettings();
        var baseline = audio
            .Select(sample => classical.AddSample(sample, settings))
            .OfType<AudioAnalysisFrame>().ToArray();
        Assert.Contains(baseline, frame => frame.Pitch?.Midi == 40);

        using var model = new BasicPitchModel();
        var frames = model.Predict(audio, 0, BasicPitchModel.FrameCount, 0);
        var lowE = UInt128.One << 40;
        var g = UInt128.One << 55;
        Assert.Contains(frames, f => (f.Onsets & lowE) != 0 && f.CapturedAt is > .20 and < .45);
        Assert.DoesNotContain(frames, f => (f.Onsets & g) != 0 && f.CapturedAt < .75);
        Assert.Contains(frames, f => (f.Onsets & g) != 0 && f.CapturedAt is > .75 and < 1.0);
        Assert.Contains(frames, f => (f.Active & (lowE | g)) == (lowE | g));
    }

    [Fact]
    public void ModelEvidenceRequiresAFreshTargetOnsetAndMatchesAllChordTones()
    {
        var track = new TablatureTrack("Reference", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 6, 0, .5), new(.5, 6, 0, .5), new(1, 5, 0, .5), new(1, 2, 5, .5)]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var e = UInt128.One << 40;
        var a = UInt128.One << 45;
        var highE = UInt128.One << 64;
        Assert.True(practice.SupportsBasicPitch);
        Assert.False(practice.ObserveBasicPitch(e, a));
        Assert.True(practice.ObserveBasicPitch(e, e));
        Assert.False(practice.ObserveBasicPitch(e, 0));
        Assert.True(practice.ObserveBasicPitch(e, e));
        Assert.False(practice.ObserveBasicPitch(a, a));
        Assert.True(practice.ObserveBasicPitch(a | highE, highE));
        Assert.True(practice.IsComplete);
    }

    [Fact]
    public void PullOffCanUseAFreshPitchTransitionWhileBassIsStillRinging()
    {
        var track = new TablatureTrack("Pull-off", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 1, 2, .25) { SourceId = 1 },
             new(.25, 1, 0, .25) { Legato = new LegatoLink(1, false) },
             new(.5, 2, 5, .5)]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var e = UInt128.One << 64;
        var fSharp = UInt128.One << 66;
        var bass = UInt128.One << 45;

        Assert.True(practice.ObserveBasicPitch(bass | fSharp, fSharp));
        Assert.True(practice.SupportsBasicPitch);
        Assert.False(practice.ObserveBasicPitch(bass | e, 0));
        Assert.False(practice.ObserveBasicPitch(bass | fSharp | e, 0, e));
        Assert.False(practice.ObserveBasicPitch(bass | e, 0, e));
        Assert.True(practice.ObserveBasicPitch(bass | e, 0));
        Assert.True(cursor.FollowsSamePitchOnDifferentString);
        Assert.False(practice.ObserveBasicPitch(bass | e, 0));
    }

    [Fact]
    public void APluckedLegatoDestinationCanUseTheModelWithoutPlayingTheOrigin()
    {
        var track = new TablatureTrack("Pull-off", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 1, 0, .25) { Legato = new LegatoLink(1, false) }]);
        var practice = new WaitForNote(new PracticeCursor(track), new PitchMatcher(35, .85));
        var e = UInt128.One << 64;
        Assert.False(practice.ObserveBasicPitch(e, 0, e));
        Assert.True(practice.ObserveBasicPitch(e, e));
    }

    private static double Pluck(double age, double frequency, double gain)
    {
        if (age < 0)
            return 0;
        var phase = Math.Tau * frequency * age;
        return gain * Math.Min(age / .005, 1) * Math.Exp(-2.2 * age) *
            (Math.Sin(phase) + .4 * Math.Sin(phase * 2) + .2 * Math.Sin(phase * 3));
    }
}
