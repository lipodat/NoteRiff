using Noteriff.App.Audio;
using Noteriff.App.Practice;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Tests;

public sealed class ScoreAudioTests
{
    [Fact]
    public void SoundFontRendersDifferentWaveformsForAcousticElectricAndPercussion()
    {
        var acoustic = Render(new ScoreAudioNote(0, 1, 64, 25));
        var electric = Render(new ScoreAudioNote(0, 1, 64, 30));
        var kick = Render(new ScoreAudioNote(0, 1, 36, Percussion: true));
        var snare = Render(new ScoreAudioNote(0, 1, 38, Percussion: true));

        foreach (var samples in new[] { acoustic, electric, kick, snare })
            Assert.Contains(samples, sample => Math.Abs(sample) > .01);
        Assert.False(acoustic.SequenceEqual(electric));
        Assert.False(kick.SequenceEqual(snare));
    }

    [Fact]
    public void BendChangesThePcmPitchWithoutBendingTheOtherNote()
    {
        var bend = ScorePitchCurve.Create([(0, 0), (.3, 2), (.6, 2), (.8, 0)], SlideDirection.None, SlideDirection.None, null);
        var bentNote = new ScoreAudioNote(0, 1, 64, 27, PitchCurve: bend);
        var plainNote = new ScoreAudioNote(0, 1, 59, 27);
        var bent = Render(bentNote);
        var plain = Render(plainNote);
        var chord = Render(bentNote, plainNote);

        Assert.True(Power(bent, 329.63, .05) > Power(bent, 369.99, .05));
        Assert.True(Power(bent, 369.99, .4) > Power(bent, 329.63, .4));
        Assert.True(Power(bent, 329.63, .84) > Power(bent, 369.99, .84));
        for (var i = 0; i < chord.Length; i++)
            Assert.InRange(Math.Abs(chord[i] - (bent[i] + plain[i])), 0, 1e-6f);
    }

    [Fact]
    public void SlidesUseTheLinkedFretAndDirectionalEntry()
    {
        var track = new TablatureTrack("Slide", 1,
            [new TabNote(0, 1, 5, 1) { SlideIn = SlideDirection.Up, SlideOut = SlideDirection.Down, SlideInterval = -5 }]);
        var note = Assert.Single(ScoreAudio.SelectedNotes(track, 29));
        var curve = Assert.IsType<ScorePitchCurve>(note.PitchCurve);

        Assert.Equal(29, note.Program);
        Assert.Equal(-2, curve.At(0));
        Assert.Equal(0, curve.At(.4));
        Assert.Equal(-5, curve.At(1));
    }

    private const int Rate = 48000;

    private static float[] Render(params ScoreAudioNote[] notes)
    {
        var synth = new ScoreSynth(notes, beat => beat, Rate);
        return Enumerable.Range(0, Rate).Select(frame => synth.Sample(frame / (double)Rate, 1)).ToArray();
    }

    private static double Power(float[] samples, double frequency, double start)
    {
        var real = 0.0;
        var imaginary = 0.0;
        var first = (int)(start * Rate);
        var length = Rate / 10;
        for (var i = 0; i < length; i++)
        {
            var phase = 2 * Math.PI * i * frequency / Rate;
            var window = .5 - .5 * Math.Cos(2 * Math.PI * i / (length - 1));
            real += samples[first + i] * window * Math.Cos(phase);
            imaginary += samples[first + i] * window * Math.Sin(phase);
        }
        return real * real + imaginary * imaginary;
    }

    [Fact]
    public void BackingUsesThePracticeClockAndStaysSilentDuringCountInAndPause()
    {
        var track = new TablatureTrack("Practice", 1, [new TabNote(0, 6, 0, 1)]);
        var notes = new[] { new ScoreAudioNote(0, 1, 36, 0, true) };
        var mix = new PracticeMix(Click: 0, Part: 0, Backing: 50);
        var synth = new ScoreSynth(notes, track.Tempo.SecondsAt, 48000);
        var source = new MetronomeSource(48000, track, MetronomeMode.Throughout, () => 0, mix, backing: synth);
        var clock = new TempoPlaybackClock(10, -1, .5, false, 0, 2, .5, 2, 4);
        var samples = new float[480];

        source.Update(clock);
        source.Render(samples, 11);
        Assert.All(samples, value => Assert.Equal(0, value));
        source.Render(samples, 12.10);
        var first = samples.ToArray();
        Assert.Contains(first, value => Math.Abs(value) > .01f);
        source.Update(clock with { IsPaused = true });
        source.Render(samples, 12.10);
        Assert.All(samples, value => Assert.Equal(0, value));

        source.Update(clock);
        source.Render(samples, 20.10);
        Assert.All(samples.Zip(first), pair => Assert.InRange(Math.Abs(pair.First - pair.Second), 0, 1e-6f));
        source.SetMix(mix with { Backing = 0 });
        source.Render(samples, 20.12);
        Assert.All(samples, value => Assert.Equal(0, value));
        source.SetMix(mix);
        source.Render(samples, 20.13);
        Assert.Contains(samples, value => Math.Abs(value) > .01f);
    }

    [Fact]
    public void AnIsolatedBackingPartCanBeHeardInARangeWithTheSelectedPartMuted()
    {
        var track = new TablatureTrack("Practice", 1, [new TabNote(0, 6, 0, 1)]);
        var samples = new float[8000];
        var preview = NotePreview.ForBeats(8000, track, 0, track.MeasureBoundary(1), 100,
            [new ScoreAudioNote(1, 1, 36, 0, true)], new PracticeMix(Part: 0, Backing: 100));
        Assert.Equal(samples.Length, preview.Read(samples));
        Assert.All(samples.Take(4000), value => Assert.Equal(0, value));
        Assert.Contains(samples.Skip(4000), value => Math.Abs(value) > .01);
    }

    [Fact]
    public void FilteredNotesKeepTheOriginalBeatsAndFormTheirOwnPracticeTargets()
    {
        var track = new TablatureTrack("Chord", [0, 3, 7], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 6, 0, 1), new TabNote(0, 5, 2, 1), new TabNote(4, 5, 3, 1)],
            new TempoMap(90, [new TempoChange(3, 120)]), [new(3, 4), new(4, 4)]);
        Assert.Same(track, track.OnStrings(TablatureTrack.AllStringsMask));
        Assert.Null(track.OnStrings(1));

        var selected = Assert.IsType<TablatureTrack>(track.OnStrings(1 << 4));
        Assert.Equal([0.0, 4.0], selected.Notes.Select(note => note.Beat));
        Assert.Equal(7, selected.MeasureBoundary(2));
        Assert.Same(track.Tempo, selected.Tempo);
        Assert.Null(new PracticeCursor(selected).Chord);
    }
}
