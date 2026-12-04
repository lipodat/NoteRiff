using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.Core.Tests;

public sealed class TempoPracticeTests
{
    private static readonly int[] Tuning = [64, 59, 55, 50, 45, 40];

    [Fact]
    public void AShortBendCanReleaseNearItsWrittenEndBeforeTheNextAttack()
    {
        var cursor = new PracticeCursor(new TablatureTrack("Fast bends", 1,
        [
            new TabNote(0, 3, 9, .25) { Bend = new(2, BendMotion.RiseAndRelease), BendPlayback = [(0, 0), (.5, 2), (1, 0)] },
            new TabNote(.25, 3, 9, .25) { Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (1, 2)] }
        ]));
        var tempo = new TempoPractice(cursor, new PitchMatcher(35, .85), 0, 100);
        List<TempoResult> results = [];

        Assert.False(Observe(1.02, 64.5, attack: 1));
        Assert.False(Observe(1.08, 65.8));
        Assert.True(Observe(1.11, 64.2));
        Assert.False(Observe(1.14, 64.5, attack: 1.125));
        Assert.True(Observe(1.22, 65.9));
        Assert.Empty(results);
        Assert.Equal(2, tempo.Accepted);

        bool Observe(double time, double midi, double? attack = null)
        {
            tempo.AdvanceTo(time, results.Add);
            return tempo.Observe(new AudioAnalysisFrame(-25,
                new PitchEstimate(440 * Math.Pow(2, (midi - 69) / 12), .98), attack.HasValue), attack);
        }
    }

    [Fact]
    public void TheNextPickDoesNotFinishAnUnreleasedBend()
    {
        var cursor = new PracticeCursor(new TablatureTrack("Fast bends", 1,
        [
            new TabNote(0, 3, 9, .25) { Bend = new(2, BendMotion.RiseAndRelease), BendPlayback = [(0, 0), (.5, 2), (1, 0)] },
            new TabNote(.25, 3, 9, .25) { Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (1, 2)] }
        ]));
        var tempo = new TempoPractice(cursor, new PitchMatcher(35, .85), 0, 100);
        List<TempoResult> results = [];

        Assert.False(Observe(1.02, 64, attack: 1));
        Assert.False(Observe(1.07, 66));
        Assert.False(Observe(1.11, 64, attack: 1.10));
        Assert.True(Observe(1.17, 66));
        Assert.Equal([new TempoResult(0, PracticeOutcome.Missed)], results);

        bool Observe(double time, double midi, double? attack = null)
        {
            tempo.AdvanceTo(time, results.Add, attackTime: attack);
            return tempo.Observe(new AudioAnalysisFrame(-24, new PitchEstimate(440 * Math.Pow(2, (midi - 69) / 12), .99),
                HasAttack: attack.HasValue), attack);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void ThreeBendsCanBePlayedInTempoWithoutPausingBetweenThem(int onsetShiftMs)
    {
        const int sampleRate = 48000;
        var cursor = new PracticeCursor(new TablatureTrack("Fast bends", 1,
        [
            new TabNote(0, 3, 9, .25) { Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (1, 2)] },
            new TabNote(.25, 3, 9, .25)
            {
                Bend = new(2, BendMotion.RiseAndRelease), BendPlayback = [(0, 0), (.17, 0), (.58, 2), (1, 0)]
            },
            new TabNote(.5, 3, 9, .5) { Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (.4, 2), (1, 2)] }
        ]));
        var practice = new TempoPractice(cursor, new PitchMatcher(35, .85), 0, 100);
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        List<TempoResult> results = [];
        var phase = 0d;
        var readings = new List<string>();
        for (var index = -sampleRate / 20 - onsetShiftMs * (sampleRate / 1000); index < sampleRate * .58; index++)
        {
            var time = index / (double)sampleRate;
            var sincePluck = time - (time < .125 ? 0 : time < .25 ? .125 : .25);
            var bend = time is >= .125 and < .25
                ? Math.Clamp(sincePluck < .073 ? (sincePluck - .021) / .052 : (.125 - sincePluck) / .052, 0, 1)
                : Math.Clamp((sincePluck - .015) / .075, 0, 1);
            phase += Math.Tau * 440 * Math.Pow(2, (64 + 2 * bend - 69) / 12) / sampleRate;
            var sample = time < 0 ? 0 : .3 * Math.Exp(-9 * sincePluck) * (Math.Sin(phase) + .2 * Math.Sin(2 * phase));
            if (analyzer.AddSample((float)sample, settings, bendMidi: 64) is not { } frame)
                continue;

            var capturedAt = 1 + time;
            var attackTime = capturedAt - frame.SamplesSinceAttack / (double)sampleRate;
            practice.AdvanceTo(capturedAt, results.Add, attackTime: attackTime);
            var accepted = practice.Observe(frame, attackTime);
            readings.Add($"{time:F3} {frame.Pitch?.Midi} {frame.Pitch?.Cents:F0} {frame.HasAttack} {cursor.Index} {accepted}");
        }

        Assert.True(results.Count == 0, string.Join(Environment.NewLine, readings));
        Assert.Equal(3, practice.Accepted);
    }

    [Fact]
    public void SlowTempoKeepsTheDoubleStopTargetWhileItsPitchesSettle()
    {
        var track = new TablatureTrack("Double stop", [0, 4], Tuning,
            [new(0, 4, 5, 1), new(0, 3, 7, 1), new(1, 4, 5, 1), new(1, 3, 7, 1)]);
        var cursor = new PracticeCursor(track);
        var tempo = new TempoPractice(cursor, new PitchMatcher(35, .85), 0, 39);
        var chord = new AudioAnalysisFrame(-24, null) { Chord = cursor.Chord };
        var onset = 1 / .39;
        List<TempoResult> results = [];
        var attackTime = onset + .164;

        tempo.AdvanceTo(onset + .18, results.Add);
        Assert.False(tempo.Observe(new AudioAnalysisFrame(-24, null, HasAttack: true), attackTime));
        foreach (var offset in new[] { .20, .22, .24, .26 })
        {
            tempo.AdvanceTo(onset + offset, results.Add);
            Assert.False(tempo.Observe(new AudioAnalysisFrame(-24, null)));
        }
        tempo.AdvanceTo(onset + .28, results.Add);
        Assert.False(tempo.Observe(chord));
        tempo.AdvanceTo(onset + .30, results.Add);
        Assert.True(tempo.Observe(chord));
        Assert.Equal(.164, tempo.AcceptedAttackOffsetSeconds!.Value, 8);

        tempo.AdvanceTo(onset + .5 / .39, results.Add);
        Assert.Equal(1, cursor.Current.Beat);
        Assert.False(tempo.Observe(chord));
        Assert.False(tempo.Observe(chord));
        Assert.Empty(results);
        Assert.Equal(1, tempo.Accepted);
    }

    [Fact]
    public void TempoChangesAreContinuousAndSurviveTuningNormalization()
    {
        var tempo = new TempoMap(120, [new(2, 90), new(4, 60)]);
        var track = new TablatureTrack("Track", [0, 4, 8], Tuning.Select(pitch => pitch - 1).ToArray(),
            [new TabNote(0, 6, 0, 1)], tempo);
        var normalized = track.StandardizeHalfStepDown();

        Assert.Same(tempo, normalized.Tempo);
        Assert.Equal(1, tempo.SecondsAt(2), 8);
        Assert.Equal(5, tempo.BeatAt(tempo.SecondsAt(4) + 1), 8);
        Assert.Equal(90, tempo.BeatsPerMinuteAt(3));
        Assert.Equal(60, tempo.BeatsPerMinuteAt(4));
    }

    [Fact]
    public void CountsInAndChangesSpeedWithoutLosingPosition()
    {
        var cursor = new PracticeCursor(new TablatureTrack("Track", 2, [new TabNote(4, 6, 0, 1)]));
        var session = new TempoPractice(cursor, new PitchMatcher(35, .85), 0, 30);

        Assert.Equal(2, session.CountIn);
        session.AdvanceTo(2, _ => { });
        Assert.Equal(-.8, session.Beat, 8);
        session.SetSpeed(2, 120);
        session.AdvanceTo(2.5, _ => { });
        Assert.Equal(.4, session.Beat, 8);
        session.TogglePause(2.5);
        session.AdvanceTo(10, _ => { });
        Assert.Equal(.4, session.Beat, 8);
        session.TogglePause(10);
        session.AdvanceTo(10.5, _ => { });
        Assert.Equal(1.6, session.Beat, 8);
    }

    [Fact]
    public void PlaysAtTheRequestedBpmEvenWhenItNeedsAFractionalPercentage()
    {
        var track = new TablatureTrack("Track", [0, 4], Tuning, [new TabNote(0, 6, 0, 1)], new TempoMap(137, []));
        var session = new TempoPractice(new PracticeCursor(track), new PitchMatcher(35, .85), 0, 100);
        var start = 2 * 60.0 / 137;

        session.SetSpeed(start, 142 * 100.0 / 137);
        Assert.Equal(1, session.DisplayBeatAt(start + 60.0 / 142), 8);

        session.SetSpeed(start + 60.0 / 142, 100);
        Assert.Equal(2, session.DisplayBeatAt(start + 60.0 / 142 + 60.0 / 137), 8);
    }

    [Fact]
    public void MarksMissedNotesAndDoesNotCountAHeldNoteTwice()
    {
        var track = new TablatureTrack("Track", 1,
            [new TabNote(0, 6, 0, .5), new TabNote(.5, 6, 0, .5), new TabNote(2, 6, 3, 1)]);
        var session = new TempoPractice(new PracticeCursor(track), new PitchMatcher(35, .85), 0, 100);
        List<TempoResult> results = [];
        var pitch = new PitchEstimate(82.40689, .99);

        session.AdvanceTo(1, results.Add);
        Assert.False(session.Observe(new AudioAnalysisFrame(-20, pitch, HasAttack: true)));
        Assert.True(session.Observe(new AudioAnalysisFrame(-20, pitch)));
        session.AdvanceTo(1.24, results.Add);
        Assert.False(session.Observe(new AudioAnalysisFrame(-20, pitch)));
        session.AdvanceTo(1.42, results.Add);
        session.AdvanceTo(3, results.Add);

        Assert.Equal([new TempoResult(.5, PracticeOutcome.Missed), new TempoResult(2, PracticeOutcome.Missed)], results);
        Assert.Equal(1, session.Accepted);
        Assert.Equal(2, session.Missed);
        Assert.True(session.IsComplete);
    }

    [Fact]
    public void GraceNotesDoNotShortenThePreviousNotesTimingWindowOrCountAsMisses()
    {
        var track = new TablatureTrack("Grace notes", 1,
        [
            new(0, 6, 0, .25),
            new TabNote(.25, 6, 1, .125) { IsGraceNote = true },
            new(1, 6, 3, 1)
        ]);
        var session = new TempoPractice(new PracticeCursor(track), new PitchMatcher(35, .85), 0, 100);
        List<TempoResult> results = [];
        var opening = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99), HasAttack: true);

        session.AdvanceTo(1.12, results.Add);
        Assert.False(session.Observe(opening));
        Assert.True(session.Observe(opening));
        session.AdvanceTo(3, results.Add);

        Assert.Equal([new TempoResult(1, PracticeOutcome.Missed)], results);
        Assert.Equal(1, session.Accepted);
        Assert.Equal(1, session.Missed);
        Assert.True(session.IsComplete);
    }

    [Fact]
    public void ScoresASingleMutedNoteInTempo()
    {
        var track = new TablatureTrack("Muted notes", 1,
            [new TabNote(0, 5, 0, .25) { IsDead = true }, new TabNote(.25, 5, 0, .25) { IsDead = true }]);
        var session = new TempoPractice(new PracticeCursor(track), new PitchMatcher(35, .85), 0, 100);
        List<TempoResult> results = [];
        var unpitched = new AudioAnalysisFrame(-20, null);

        session.AdvanceTo(1, results.Add);
        Assert.False(session.Observe(unpitched with { HasAttack = true }));
        Assert.False(session.Observe(unpitched));
        Assert.True(session.Observe(unpitched));
        session.AdvanceTo(3, results.Add);

        Assert.Equal(1, session.Accepted);
        Assert.Equal([new TempoResult(.25, PracticeOutcome.Missed)], results);
        Assert.Equal(1, session.Missed);
    }

    [Fact]
    public void LeavesUnsupportedTechniquesUnscored()
    {
        var track = new TablatureTrack("Track", 1,
            [new TabNote(0, 6, 0, 1) { UnsupportedTechnique = "складний бенд" }]);
        var session = new TempoPractice(new PracticeCursor(track), new PitchMatcher(35, .85), 0, 100);
        List<TempoResult> results = [];
        session.AdvanceTo(3, results.Add);

        Assert.True(session.IsComplete);
        Assert.Equal([new TempoResult(0, PracticeOutcome.Unsupported)], results);
        Assert.Equal(0, session.Missed);
    }

    [Fact]
    public void AGapMarksAffectedTargetsWithoutCountingAMissOrAffectingLaterNotes()
    {
        var track = new TablatureTrack("Track", 1, [new(0, 6, 0, .5), new(2, 6, 3, 1)]);
        var session = new TempoPractice(new PracticeCursor(track), new PitchMatcher(35, .85), 0, 100);
        List<TempoResult> results = [];

        session.AdvanceTo(1.10, results.Add, audioGap: true);
        session.AdvanceTo(3, results.Add);

        Assert.Equal([new TempoResult(0, PracticeOutcome.Interrupted), new TempoResult(2, PracticeOutcome.Missed)], results);
        Assert.Equal(1, session.Missed);
    }

    [Fact]
    public void LoopIncludesTheEndOfTheLastMeasureAndCountsInAgain()
    {
        var track = new TablatureTrack("Track", [0, 4, 8, 12, 16], Tuning,
            [new(0, 6, 3, 1), new(4, 6, 0, 1), new(12, 6, 3, 1)], new TempoMap(120, [new(6, 60)]));
        var cursor = new PracticeCursor(track);
        Assert.True(cursor.TrySetLoop(1, 2));
        var session = new TempoPractice(cursor, new PitchMatcher(35, .85), 0, 100);
        List<TempoResult> results = [];
        var note = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99));

        session.AdvanceTo(1, results.Add);
        Assert.False(session.Observe(note with { HasAttack = true }));
        Assert.True(session.Observe(note));
        session.AdvanceTo(7.99, results.Add);
        Assert.Equal(0, session.CompletedLoops);
        Assert.False(session.IsScoring);
        Assert.Equal(4, cursor.Current.Beat);

        Assert.Equal(4, session.DisplayCountInAt(8));
        session.AdvanceTo(8.02, results.Add);
        Assert.Equal(1, session.CompletedLoops);
        Assert.Equal(4, session.CountIn);
        Assert.False(session.IsComplete);
        session.AdvanceTo(10, results.Add);
        Assert.Equal(4, session.Beat, 8);
        Assert.False(session.Observe(note));
        Assert.False(session.Observe(note with { HasAttack = true }));
        Assert.True(session.Observe(note));
        Assert.Equal(2, session.Accepted);
        Assert.Empty(results);
    }
}
