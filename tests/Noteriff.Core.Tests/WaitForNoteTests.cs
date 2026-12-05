using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.Core.Tests;

public sealed class WaitForNoteTests
{
    [Fact]
    public void OneMeasureLoopWaitsForANewAttackAfterRestart()
    {
        var track = new TablatureTrack("Track", 4, [new(0, 6, 3, 1), new(4, 6, 0, 1), new(12, 6, 5, 1)]);
        var cursor = new PracticeCursor(track);
        Assert.False(cursor.TrySetLoop(2, 2));
        Assert.True(cursor.TrySetLoop(1, 1));
        Assert.False(cursor.SeekToBeat(0));
        Assert.False(cursor.SeekToMeasure(3));
        Assert.False(cursor.MovePreviousMeasure());

        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var note = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99));
        Assert.False(practice.Observe(note));
        Assert.True(practice.Observe(note));
        Assert.True(practice.IsComplete);
        Assert.True(practice.RestartLoop());
        Assert.False(practice.IsComplete);
        Assert.Equal(4, cursor.Current.Beat);
        Assert.False(practice.Observe(note));
        Assert.False(practice.Observe(note));
        Assert.False(practice.Observe(note with { HasAttack = true }));
        Assert.True(practice.Observe(note));

        cursor.ClearLoop();
        Assert.True(cursor.MoveNext());
        Assert.Equal(12, cursor.Current.Beat);
    }

    [Fact]
    public void FirstLoopNoteDoesNotDependOnStringsPlayedBeforeTheRange()
    {
        var track = new TablatureTrack("Track", [0, 4, 8], [64, 59, 55, 50, 45, 40],
        [
            new TabNote(3.5, 5, 4, 1) { IsLetRing = true },
            new(4, 4, 2, 1)
        ]);
        var cursor = new PracticeCursor(track);
        Assert.True(cursor.MoveNext());
        Assert.NotNull(cursor.RingingNote);

        Assert.True(cursor.TrySetLoop(1, 1));
        Assert.Null(cursor.RingingNote);
        cursor.ClearLoop();
        Assert.NotNull(cursor.RingingNote);
    }

    [Theory]
    [InlineData(false, 64)]
    [InlineData(true, 45)]
    public void UnisonAndMixedStrumRequireANewAttackAndTheSoundingPitch(bool mixed, int midi)
    {
        TabNote[] notes = mixed
            ? [new TabNote(0, 3, 0, 1) { IsDead = true }, new TabNote(0, 4, 0, 1) { IsDead = true }, new(0, 5, 0, 1)]
            : [new(0, 1, 0, 1), new(0, 2, 5, 1)];
        var track = new TablatureTrack("Strum", [0, 4], [64, 59, 55, 50, 45, 40], notes);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var sounding = ReadingAtMidi(midi);

        Assert.Null(cursor.UnsupportedTechnique);
        Assert.Null(cursor.Chord);
        Assert.Equal(mixed, cursor.IsMixedStrum);
        Assert.Equal(!mixed, cursor.IsUnison);
        Assert.False(practice.Observe(sounding));
        Assert.False(practice.Observe(sounding));
        Assert.False(practice.Observe(new AudioAnalysisFrame(-20, null, HasAttack: true)));
        Assert.False(practice.Observe(new AudioAnalysisFrame(-20, null)));
        Assert.False(practice.Observe(new AudioAnalysisFrame(-20, null)));
        Assert.False(practice.Observe(sounding with { HasAttack = true }));
        Assert.True(practice.Observe(sounding));
        Assert.True(practice.IsComplete);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void BendRequiresBaseThenTargetAndReleaseWhenWritten(int semitones, bool release)
    {
        var bend = new TabNote(0, 3, 9, 1) { Bend = new(semitones, release ? BendMotion.RiseAndRelease : BendMotion.Rise) };
        var (_, practice) = CreatePractice(bend);
        var root = ReadingAtMidi(64);
        var peak = ReadingAtMidi(64 + semitones);

        Assert.False(practice.Observe(peak));
        Assert.False(practice.Observe(peak));
        Assert.False(practice.Observe(root));
        Assert.False(practice.Observe(peak with { HasAttack = true }));
        Assert.False(practice.Observe(peak));
        Assert.False(practice.Observe(root with { HasAttack = true }));
        Assert.False(practice.Observe(ReadingAtMidi(64, cents: 46)));
        Assert.False(practice.Observe(peak));
        Assert.Equal(BendIssue.Hold, practice.CurrentBendAssessment?.Issue);
        Assert.Equal(!release, practice.Observe(peak));
        if (release)
        {
            Assert.Equal(BendIssue.Release, practice.CurrentBendAssessment?.Issue);
            Assert.False(practice.Observe(root));
            Assert.True(practice.Observe(root));
        }
        Assert.True(practice.IsComplete);
    }

    [Fact]
    public void AContinuousBendRiseSurvivesAttackFlagsDuringTheRise()
    {
        var (_, practice) = CreatePractice(new TabNote(0, 3, 5, 1) { Bend = new(2, BendMotion.Rise) });
        practice.RequireFreshAttack();

        Assert.False(practice.Observe(ReadingAtMidi(60)));
        Assert.True(practice.WaitingForAttack);
        Assert.False(practice.Observe(ReadingAtMidi(60) with { HasAttack = true }));
        Assert.False(practice.Observe(ReadingAtMidi(60, 25)));
        Assert.False(practice.Observe(ReadingAtMidi(61, -47)));
        Assert.False(practice.Observe(ReadingAtMidi(61, -25) with { HasAttack = true }));
        Assert.False(practice.Observe(ReadingAtMidi(61)));
        Assert.False(practice.Observe(ReadingAtMidi(61, 27)));
        Assert.False(practice.Observe(ReadingAtMidi(62, -44) with { HasAttack = true }));
        Assert.False(practice.Observe(ReadingAtMidi(62, -28)));
        Assert.True(practice.Observe(ReadingAtMidi(62, -20)));
    }

    [Fact]
    public void AdjacentBendsAcceptPassingPitchesAndRequireAReattackAndAWrittenHold()
    {
        var (cursor, practice) = CreatePractice(
            new TabNote(0, 3, 9, .25) { Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (1, 2)] },
            new TabNote(.25, 3, 9, .25) { Bend = new(2, BendMotion.RiseAndRelease), BendPlayback = [(0, 0), (.5, 2), (1, 0)] },
            new TabNote(.5, 3, 9, .5) { Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (.4, 2), (1, 2)] });
        practice.RequireFreshAttack();
        var movingStart = ReadingAtMidi(64, 65);
        var peak = ReadingAtMidi(66, -15);
        var release = ReadingAtMidi(64, 15);

        Assert.False(practice.Observe(movingStart with { HasAttack = true }));
        Assert.True(practice.Observe(peak));
        Assert.Equal(1, cursor.Index);
        Assert.False(practice.Observe(movingStart));
        Assert.False(practice.Observe(peak));
        Assert.False(practice.Observe(release));

        Assert.False(practice.Observe(movingStart with { HasAttack = true }));
        Assert.False(practice.Observe(peak));
        Assert.True(practice.Observe(release));
        Assert.Equal(2, cursor.Index);

        Assert.False(practice.Observe(movingStart with { HasAttack = true }));
        Assert.False(practice.Observe(peak));
        Assert.False(practice.Observe(peak));
        Assert.True(practice.Observe(peak));
        Assert.True(practice.IsComplete);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void ShortReleaseRejectsFlatUnderbentAndUnreleasedNotes(int height, bool returns)
    {
        var (_, practice) = CreatePractice(new TabNote(0, 3, 9, .25)
        {
            Bend = new(2, BendMotion.RiseAndRelease), BendPlayback = [(0, 0), (.5, 2), (1, 0)]
        });
        Assert.False(practice.Observe(ReadingAtMidi(64)));
        Assert.False(practice.Observe(ReadingAtMidi(64 + height)));
        Assert.False(practice.Observe(ReadingAtMidi(returns ? 64 : 66)));
        Assert.False(practice.IsComplete);
    }

    [Fact]
    public void AWrittenTieCanContinueTheBendWithoutAnotherAttack()
    {
        var (cursor, practice) = CreatePractice(
            new TabNote(0, 3, 9, .25)
            {
                SourceId = 1, Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (1, 2)]
            },
            new TabNote(.25, 3, 9, .25)
            {
                SourceId = 2, TieOriginId = 1, IsTieContinuation = true,
                Bend = new(2, BendMotion.Other), BendPlayback = [(0, 2), (1, 0)]
            });
        practice.RequireFreshAttack();
        Assert.Equal([0, 2, 0], cursor.BendTargets);
        Assert.False(practice.Observe(ReadingAtMidi(64, 60) with { HasAttack = true }));
        Assert.False(practice.Observe(ReadingAtMidi(66)));
        Assert.True(practice.Observe(ReadingAtMidi(64, 15)));
        Assert.True(practice.IsComplete);
    }

    [Fact]
    public void LinkedBendsCanShareThePitchWhereTheirCurvesMeet()
    {
        var (_, practice) = CreatePractice(
            new TabNote(0, 3, 9, .25) { SourceId = 1, Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (1, 2)] },
            new TabNote(.25, 3, 11, .25)
            {
                Legato = new(1, IsHammerOn: true), Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (1, 2)]
            });

        Assert.False(practice.Observe(ReadingAtMidi(64)));
        Assert.True(practice.Observe(ReadingAtMidi(66)));
        Assert.True(practice.Observe(ReadingAtMidi(68)));
        Assert.True(practice.IsComplete);
    }

    [Fact]
    public void AdjacentPrebendDipCanStartFromThePreviousBendWithoutASecondPick()
    {
        var (cursor, practice) = CreatePractice(
            new TabNote(0, 2, 13, 4)
            {
                Bend = new(2, BendMotion.Rise), BendPlayback = [(0, 0), (.25, 0), (.75, .5), (11d / 12, 1), (1, 2)]
            },
            new TabNote(4, 2, 13, 4)
            {
                Bend = new(2, BendMotion.Other), BendPlayback =
                    [(0, 2), (.0145833333333333, 2), (.0208333333333333, 0), (.0270833333333333, 0), (.03125, 2), (1, 2)]
            });
        practice.RequireFreshAttack();
        var root = ReadingAtMidi(72);
        Assert.False(practice.Observe(root with { HasAttack = true }));
        var peak = ReadingAtMidi(74);
        for (var i = 0; i < 30; i++)
            Assert.False(practice.Observe(root));
        Assert.True(practice.Observe(peak));
        Assert.Equal(1, cursor.Index);
        Assert.False(practice.WaitingForAttack);

        for (var i = 0; i < 100; i++)
            Assert.False(practice.Observe(peak));
        Assert.False(practice.Observe(root));
        for (var i = 0; i < 60 && !practice.IsComplete; i++)
            practice.Observe(peak);
        Assert.True(practice.IsComplete);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(15)]
    public void ThePitchAnalyzerCanHearAQuickBendAndReleaseWithoutADwellAtThePeak(int onsetShiftMs)
    {
        const int sampleRate = 48000;
        var (_, practice) = CreatePractice(new TabNote(0, 3, 9, .25)
        {
            Bend = new(2, BendMotion.RiseAndRelease),
            BendPlayback = [(0, 0), (.17, 0), (.58, 2), (1, 0)]
        });
        practice.RequireFreshAttack();
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var phase = 0d;
        for (var index = -sampleRate / 20 - onsetShiftMs * (sampleRate / 1000); index < sampleRate * .17; index++)
        {
            var time = index / (double)sampleRate;
            var bend = Math.Clamp(time < .073 ? (time - .021) / .052 : (.125 - time) / .052, 0, 1) * 2;
            phase += Math.Tau * 440 * Math.Pow(2, (64 + bend - 69) / 12) / sampleRate;
            var sample = time < 0 ? 0 : .3 * Math.Exp(-6 * time) * (Math.Sin(phase) + .2 * Math.Sin(2 * phase));
            if (analyzer.AddSample((float)sample, settings, bendMidi: 64) is { } frame)
                practice.Observe(frame);
        }
        Assert.True(practice.IsComplete);
    }

    private static readonly AudioAnalysisFrame E2 = ReadingAtMidi(40);

    [Fact]
    public void APrebendWithADipAndReturnRequiresTheWrittenPitchChange()
    {
        var (cursor, practice) = CreatePractice(new TabNote(0, 3, 9, 1)
        {
            Bend = new(2, BendMotion.Other),
            BendContour = [2, .5, 2]
        });
        var high = ReadingAtMidi(66);
        var dip = ReadingAtMidi(64, cents: 50);

        Assert.Equal([2, .5, 2], cursor.BendTargets);
        Assert.False(practice.Observe(ReadingAtMidi(64)));
        Assert.False(practice.Observe(high));
        Assert.False(practice.Observe(high));
        Assert.False(practice.Observe(dip));
        Assert.False(practice.Observe(high));
        Assert.True(practice.Observe(high));
    }

    [Fact]
    public void AHeldPrebendUsesTheRaisedPitch()
    {
        var (_, practice) = CreatePractice(new TabNote(0, 3, 9, 1)
        {
            Bend = new(2, BendMotion.Other),
            BendContour = [2]
        });

        Assert.False(practice.Observe(ReadingAtMidi(64)));
        Assert.False(practice.Observe(ReadingAtMidi(64)));
        Assert.False(practice.Observe(ReadingAtMidi(66)));
        Assert.True(practice.Observe(ReadingAtMidi(66)));
    }

    [Fact]
    public void ShortPalmMutedPitchStillNeedsTheCorrectNote()
    {
        const int sampleRate = 48000;
        var (_, practice) = CreatePractice(new TabNote(0, 6, 0, 1) { IsPalmMuted = true });
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var random = new Random(23);

        Feed(time => (random.NextDouble() * 2 - 1) * .2 * Math.Exp(-220 * time));
        Feed(time => .2 * Math.Sin(Math.Tau * 87.3071 * time) * Math.Exp(-32 * time));
        Assert.False(practice.IsComplete);
        Feed(time => .2 * Math.Sin(Math.Tau * 82.40689 * time) * Math.Exp(-32 * time));
        Assert.True(practice.IsComplete);

        void Feed(Func<double, double> signal)
        {
            for (var i = 0; i < sampleRate / 5; i++)
                if (analyzer.AddSample((float)signal(i / (double)sampleRate), settings) is { } frame)
                    practice.Observe(frame);
        }
    }

    [Fact]
    public void AChordWithABendUsesTheOpeningVoicingIncludingThePrebend()
    {
        var track = new TablatureTrack("Bent chord", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 3, 7, 1), new TabNote(0, 4, 7, 1) { Bend = new(2, BendMotion.Other), BendContour = [2, 0] }]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));

        Assert.True(cursor.IsBendChord);
        Assert.Equal([59, 62], cursor.Chord?.Pitches);
        Assert.Empty(cursor.BendTargets);
        Assert.False(practice.Observe(ReadingAtMidi(59)));
        Assert.False(practice.Observe(new AudioAnalysisFrame(-20, null) { Chord = new ChordTarget(57, 62) }));
        Assert.False(practice.Observe(new AudioAnalysisFrame(-20, null) { Chord = cursor.Chord }));
        Assert.True(practice.Observe(new AudioAnalysisFrame(-20, null) { Chord = cursor.Chord }));
    }

    [Theory]
    [InlineData(69)]
    [InlineData(71)]
    public void BentDoubleStopRecognizesAQuietGhostNoteAtTheOpeningOrPeak(int movingMidi)
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Hetfield bend", [0, 4], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 2, 15, 1) { Articulation = NoteArticulation.Ghost },
             new TabNote(0, 3, 14, 1) { Bend = new(2, BendMotion.Rise) }]);
        var cursor = new PracticeCursor(track);
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();

        Assert.True(cursor.Chord?.AcceptsBendPeak);
        Assert.False(Feed(0, 74));
        Assert.False(Feed(.025, 73));
        Assert.True(Feed(.025, 74));

        bool Feed(double companionLevel, int companionMidi)
        {
            var recognized = false;
            for (var i = 0; i < sampleRate / 5; i++)
            {
                double Tone(int midi) => Math.Sin(Math.Tau * 440 * Math.Pow(2, (midi - 69) / 12.0) * i / sampleRate);
                var sample = .30 * Tone(movingMidi) + companionLevel * Tone(companionMidi);
                if (analyzer.AddSample((float)sample, settings, cursor.Chord) is { } frame)
                    recognized |= frame.Chord == cursor.Chord;
            }
            return recognized;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScoresBentDoubleStopOnlyAfterHearingTheMotionAndRelease(bool release)
    {
        const int sampleRate = 16000;
        var track = new TablatureTrack("Release over a fixed voice", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 2, 15, 1),
             new TabNote(0, 3, 14, 1) { Bend = new(2, BendMotion.RiseAndRelease) }]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        double phase = 0;
        for (var i = 0; i < sampleRate * .62; i++)
        {
            var time = (double)i / sampleRate;
            var offset = time < .15 ? 0 : time < .26 ? 2 * (time - .15) / .11
                : !release || time < .39 ? 2 : Math.Max(0, 2 * (1 - (time - .39) / .12));
            phase += Math.Tau * 440 * Math.Pow(2, offset / 12.0) / sampleRate;
            var sample = .25 * Math.Sin(phase) + .08 * Math.Sin(2 * phase) +
                .14 * Math.Sin(Math.Tau * 587.3295 * time);
            if (analyzer.AddSample((float)sample, settings, cursor.Chord) is { } frame)
                practice.Observe(frame);
            if (time < .40)
                Assert.False(practice.IsComplete);
        }

        Assert.Equal(release, practice.IsComplete);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void FollowsAPrebendReleaseOrAnApproachToUnison(bool preBend, bool converging)
    {
        const int sampleRate = 16000;
        var bend = new TabNote(0, 3, 14, 1)
        {
            Bend = new(2, preBend ? BendMotion.Other : BendMotion.Rise),
            BendContour = preBend ? [2, 0] : null
        };
        var track = new TablatureTrack("Double stop", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 2, converging ? 12 : 15, 1), bend]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var readings = new List<string>();
        double phase = 0;
        for (var index = 0; index < sampleRate * .54; index++)
        {
            var time = (double)index / sampleRate;
            var progress = Math.Clamp((time - .16) / .16, 0, 1);
            var offset = 2 * (preBend ? 1 - progress : progress);
            var fixedHz = converging ? 493.8833 : 587.3295;
            phase += Math.Tau * 440 * Math.Pow(2, offset / 12d) / sampleRate;
            var sample = .25 * Math.Sin(phase) + .09 * Math.Sin(2 * phase) + .14 * Math.Sin(Math.Tau * fixedHz * time);
            if (analyzer.AddSample((float)sample, settings, cursor.Chord) is { } frame)
            {
                if (frame.ChordBend is { } heard)
                    readings.Add($"{time:F2}:{heard.Voices[0].Semitones}:{heard.HasStableVoices}:{heard.Voices[0].IsConverged}");
                practice.Observe(frame);
            }
            if (time < .27)
                Assert.False(practice.IsComplete);
        }

        Assert.True(practice.IsComplete, string.Join(" ", readings));
    }
    private static readonly AudioAnalysisFrame G2 = ReadingAtMidi(43);

    [Fact]
    public void AdvancesOnlyOnConsecutiveStableInTunePitches()
    {
        var (cursor, practice) = CreatePractice(new(0, 6, 0, 1), new(1, 6, 3, 1));

        Assert.False(practice.Observe(G2));
        Assert.False(practice.Observe(ReadingAtMidi(52)));
        Assert.False(practice.Observe(ReadingAtMidi(40, cents: 40)));
        Assert.False(practice.Observe(ReadingAtMidi(40, confidence: 0.6)));
        Assert.False(practice.Observe(ReadingAtMidi(40, cents: -25)));
        Assert.False(practice.Observe(ReadingAtMidi(40, cents: 25)));
        Assert.False(practice.Observe(new AudioAnalysisFrame(-100, null)));
        Assert.False(practice.Observe(E2));
        Assert.Equal(0, cursor.Index);
        Assert.True(practice.Observe(E2));
        Assert.Equal(1, cursor.Index);
        Assert.False(practice.IsComplete);
        Assert.False(practice.Observe(G2));
        Assert.True(practice.Observe(G2));
        Assert.True(practice.IsComplete);
        Assert.False(practice.Observe(G2));
    }

    [Fact]
    public void RepeatedNoteRequiresNewAttackAndStablePitch()
    {
        var (cursor, practice) = CreatePractice(new(0, 6, 0, 1), new(1, 6, 0, 1));
        Assert.False(practice.Observe(E2 with { HasAttack = true }));
        Assert.True(practice.Observe(E2));

        for (var i = 0; i < 15; i++)
            Assert.False(practice.Observe(E2));

        Assert.False(practice.IsComplete);
        Assert.Equal(1, cursor.Index);
        Assert.False(practice.Observe(new AudioAnalysisFrame(-30, null, HasAttack: true)));
        Assert.False(practice.Observe(E2));
        Assert.True(practice.Observe(E2));
        Assert.True(practice.IsComplete);
    }

    [Fact]
    public void NaturalHarmonicMatchesItsSoundingPitchInsteadOfTheFrettedNote()
    {
        const int sampleRate = 48000;
        var note = new TabNote(0, 1, 5, 1) { NaturalHarmonicMidi = 88 };
        var (_, practice) = CreatePractice(note, note with { Beat = 1 });
        var frettedNote = ReadingAtMidi(69);
        Assert.False(practice.Observe(frettedNote));
        Assert.False(practice.Observe(frettedNote));
        Assert.False(practice.Observe(ReadingAtMidi(88, cents: 12.2)));
        Assert.False(practice.Observe(frettedNote));

        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var frequency = 440 * Math.Pow(2, (88 - 69) / 12.0);
        for (var sample = 0; sample < sampleRate / 4; sample++)
        {
            var signal = (float)(.2 * Math.Sin(Math.Tau * frequency * sample / sampleRate));
            if (analyzer.AddSample(signal, settings) is { } frame)
                practice.Observe(frame);
        }

        Assert.True(practice.WaitingForAttack);
        Assert.False(practice.IsComplete);
        Assert.False(practice.Observe(ReadingAtMidi(88) with { HasAttack = true }));
        Assert.True(practice.Observe(ReadingAtMidi(88)));
        Assert.True(practice.IsComplete);
    }

    [Theory]
    [InlineData(true, 74)]
    [InlineData(false, 55)]
    public void ADoubleStopCanCountTheSupportedNoteAlongsideAnUnsupportedHarmonic(bool natural, int midi)
    {
        var optional = new TabNote(0, 1, 10, 1)
        {
            IsHarmonic = true, IsUnsupportedHarmonic = true, UnsupportedTechnique = "harmonic"
        };
        var target = new TabNote(0, 4, 5, 1)
        {
            IsHarmonic = natural, NaturalHarmonicMidi = natural ? midi : null
        };
        var track = new TablatureTrack("Double stop", [0, 4], [64, 59, 55, 50, 45, 40], [optional, target]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));

        Assert.True(cursor.IsPartialHarmonic);
        Assert.Null(cursor.UnsupportedTechnique);
        Assert.Null(cursor.Chord);
        Assert.Equal(target, cursor.Current);
        Assert.Equal(!natural, practice.SupportsBasicPitch);
        practice.RequireFreshAttack();
        var wrong = ReadingAtMidi(natural ? 55 : 74);
        Assert.False(practice.Observe(wrong with { HasAttack = true }));
        Assert.False(practice.Observe(wrong));
        var expected = ReadingAtMidi(midi);
        Assert.False(practice.Observe(expected with { HasAttack = true }));
        Assert.True(practice.Observe(expected));
        Assert.True(practice.IsComplete);
    }

    [Fact]
    public void TwoUnsupportedHarmonicsStillHaveNoPitchToScore()
    {
        var note = new TabNote(0, 1, 10, 1)
        {
            IsHarmonic = true, IsUnsupportedHarmonic = true, UnsupportedTechnique = "harmonic"
        };
        var track = new TablatureTrack("Double stop", [0, 4], [64, 59, 55, 50, 45, 40], [note, note with { StringNumber = 4 }]);
        var cursor = new PracticeCursor(track);

        Assert.False(cursor.IsPartialHarmonic);
        Assert.NotNull(cursor.UnsupportedTechnique);
    }

    [Fact]
    public void QuietReattackAdvancesOverRingingEvenBetweenAnalysisBlocks()
    {
        const int sampleRate = 48000;
        var (_, practice) = CreatePractice(new(0, 4, 4, .5), new(.5, 4, 4, .5));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var frequency = 440 * Math.Pow(2, (54 - 69) / 12.0);
        var sampleIndex = 0;

        Feed(.18, .263);
        Assert.True(practice.WaitingForAttack);
        Feed(.16, .2);
        Assert.False(practice.IsComplete);
        Feed(.267, .2);
        Assert.True(practice.IsComplete);

        void Feed(double amplitude, double seconds)
        {
            for (var i = 0; i < seconds * sampleRate; i++, sampleIndex++)
            {
                var sample = (float)(amplitude * Math.Sin(Math.Tau * frequency * sampleIndex / sampleRate));
                if (analyzer.AddSample(sample, settings) is { } reading)
                    practice.Observe(reading);
            }
        }
    }

    [Fact]
    public void MutedStringPairAcceptsAnUnpitchedStrumOrBothPitchesButNotOneRingingString()
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Muted D and G", [0, 4], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 3, 0, .25) { IsDead = true }, new TabNote(0, 4, 0, .25) { IsDead = true },
             new TabNote(.25, 3, 0, .25) { IsDead = true }, new TabNote(.25, 4, 0, .25) { IsDead = true }]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var random = new Random(17);
        const double d3 = 146.8324;
        const double g3 = 195.9977;

        Assert.Null(cursor.UnsupportedTechnique);
        Assert.Equal(new ChordTarget(50, 55) { AllowsMutedStrum = true }, cursor.Chord);
        Feed(_ => 0);
        Feed(time => .20 * Math.Sin(Math.Tau * d3 * time) + .07 * Math.Sin(Math.Tau * d3 * 2 * time));
        Assert.Equal(0, cursor.Index);
        Feed(_ => 0);
        Feed(time => .2 * Math.Sin(Math.Tau * g3 * time));
        Assert.Equal(0, cursor.Index);
        Feed(_ => 0);
        Feed(time => .18 * Math.Sin(Math.Tau * d3 * time) + .12 * Math.Sin(Math.Tau * g3 * time));
        Assert.Equal(2, cursor.Index);
        Assert.False(practice.IsComplete);
        Feed(_ => 0);
        Feed(time => (random.NextDouble() * 2 - 1) * .4 * Math.Exp(-160 * time));
        Assert.True(practice.IsComplete);

        void Feed(Func<double, double> signal)
        {
            for (var i = 0; i < sampleRate / 5; i++)
                if (analyzer.AddSample((float)signal(i / (double)sampleRate), settings, cursor.Chord) is { } frame)
                    practice.Observe(frame);
        }
    }

    [Fact]
    public void LetRingArpeggioAcceptsNewPitchOverLouderSustainedStrings()
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Let ring arpeggio", [0, 4], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 5, 4, .5) { IsLetRing = true }, new TabNote(.5, 4, 2, .5) { IsLetRing = true }]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var sampleIndex = 0;
        var matchedSpectralPitch = false;

        Assert.Null(cursor.RingingNote);
        Feed(.25, 0);
        Assert.Equal(1, cursor.Index);
        Assert.Equal(52, cursor.RingingNote?.Midi);

        Feed(.25, 0);
        Assert.False(practice.IsComplete);
        Feed(.25, .07, 53);
        Assert.False(practice.IsComplete);
        Feed(.25, .07);
        Assert.True(practice.IsComplete);
        Assert.True(matchedSpectralPitch);

        void Feed(double heldLevel, double targetLevel, int target = 52)
        {
            for (var i = 0; i < sampleRate / 5; i++, sampleIndex++)
            {
                var sample = heldLevel * (Tone(49) + .3 * Tone(61)) + targetLevel * Tone(target);
                if (analyzer.AddSample((float)sample, settings, cursor.Chord, cursor.RingingNote) is { } frame &&
                    practice.Observe(frame))
                {
                    matchedSpectralPitch |= frame.RingingNote is { Target.Midi: 52, Cents: not null };
                }
            }
        }

        double Tone(int midi) => Math.Sin(Math.Tau * 440 * Math.Pow(2, (midi - 69) / 12.0) * sampleIndex / sampleRate);
    }

    [Fact]
    public void WrittenSustainEnablesDetectionOfTheNextStringWithoutALetRingMarking()
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Overlapping arpeggio", [0, 3, 6], [64, 59, 55, 50, 45, 40],
            [new(2.5, 6, 0, 3), new(3.5, 3, 0, 1), new(4, 2, 0, 1)]);
        var cursor = new PracticeCursor(track);
        cursor.MoveNext();
        cursor.MoveNext();
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var spectralHit = false;

        Assert.False(cursor.Current.IsLetRing);
        Assert.Equal(59, cursor.RingingNote?.Midi);
        Assert.True(cursor.RingingNote?.RequiresNewPluck);
        for (var i = 0; i < sampleRate && !practice.IsComplete; i++)
        {
            var time = i / (double)sampleRate;
            var sample = .12 * Math.Sin(Math.Tau * 82.40689 * time) + .26 * Math.Sin(Math.Tau * 195.9977 * time) +
                .045 * Math.Sin(Math.Tau * 246.9417 * time);
            if (time >= .5)
                sample += .10 * Math.Sin(Math.Tau * 246.9417 * time);
            if (analyzer.AddSample((float)sample, settings, cursor.Chord, cursor.RingingNote) is { } frame &&
                practice.Observe(frame))
            {
                Assert.True(time >= .5);
                spectralHit = frame.Pitch?.Midi != 59 && frame.RingingNote is { Cents: not null };
            }
        }

        Assert.True(practice.IsComplete);
        Assert.True(spectralHit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyStillSoundingNotesEnableSpectralDetection(bool hasTie)
    {
        var notes = new List<TabNote> { new(2.5, 3, 0, .5) };
        if (hasTie)
            notes.Add(new TabNote(3, 3, 0, 1) { IsTieContinuation = true });
        notes.Add(new(3, 2, 0, .5));
        notes.Add(new(4, 1, 0, .5));
        var track = new TablatureTrack("Bar line", [0, 3, 6], [64, 59, 55, 50, 45, 40], notes);
        var cursor = new PracticeCursor(track);

        Assert.True(cursor.MoveNext());
        Assert.Equal(2, cursor.Current.StringNumber);
        Assert.Equal(hasTie, cursor.RingingNote is not null);
        Assert.True(cursor.MoveNext());
        Assert.Null(cursor.RingingNote);
    }

    [Fact]
    public void QuietDecayNearTheNoiseGateDoesNotProduceADyadMatch()
    {
        const int rate = 48000;
        var target = new ChordTarget(48, 64);
        Assert.Null(Measure(.0035));
        Assert.Same(target, Measure(.060));
        return;

        ChordTarget? Measure(double amplitude)
        {
            var analyzer = new PitchAnalyzer(rate);
            ChordTarget? chord = null;
            for (var i = 0; i < rate / 4; i++)
            {
                var time = i / (double)rate;
                var sample = amplitude * (Math.Sin(Math.Tau * 130.81278 * time) + Math.Sin(Math.Tau * 329.62756 * time));
                if (analyzer.AddSample((float)sample, new PitchSettings(), target) is { } reading)
                    chord = reading.Chord;
            }
            return chord;
        }
    }

    [Fact]
    public void AReleasedOpenBassDoesNotHideTheNextQuietArpeggioNote()
    {
        const int rate = 48000;
        var track = new TablatureTrack("Open string arpeggio", 1,
            [new TabNote(0, 6, 0, .5), new TabNote(.5, 3, 0, .5)]);
        var cursor = new PracticeCursor(track);
        Assert.True(cursor.MoveNext());
        Assert.True(cursor.RingingNote?.TailOnly);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(rate);
        var settings = new PitchSettings();
        for (var i = 0; i < rate && !practice.IsComplete; i++)
        {
            var time = i / (double)rate;
            var lowE = .24 * Math.Sin(Math.Tau * 82.40689 * time);
            var newG = time < .5 ? 0 : .065 * Math.Sin(Math.Tau * 195.99772 * time);
            if (analyzer.AddSample((float)(lowE + newG), settings, ringingNote: cursor.RingingNote) is { } reading &&
                practice.Observe(reading))
            {
                Assert.True(time >= .5);
                Assert.NotEqual(55, reading.Pitch?.Midi);
            }
        }
        Assert.True(practice.IsComplete);
    }

    [Fact]
    public void StrongDirectPitchWithAFreshAttackCanConfirmAStringWithoutLocalGrowth()
    {
        var track = new TablatureTrack("Fretted note over a ringing string", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 3, 0, 2), new(1, 4, 4, 1)]);
        var cursor = new PracticeCursor(track);
        Assert.True(cursor.MoveNext());
        Assert.True(cursor.RingingNote?.RequiresNewPluck);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var pitch = ReadingAtMidi(54);

        Assert.False(practice.Observe(pitch));
        Assert.False(practice.Observe(pitch));
        Assert.False(practice.Observe(pitch with { HasAttack = true }));
        Assert.True(practice.Observe(pitch));
    }

    [Fact]
    public void TheIntroDoesNotCountTheThirdHarmonicOfARecentlyEndedLowEAsB()
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Open strings", [0, 3, 6], [64, 59, 55, 50, 45, 40],
            [new(3, 6, 0, .5), new(3.5, 3, 0, 1), new(4, 2, 0, .5), new(4.5, 6, 0, .5)]);
        var cursor = new PracticeCursor(track);
        cursor.MoveNext();
        cursor.MoveNext();
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var sampleIndex = 0;

        Assert.Equal([40], cursor.RingingNote!.HarmonicSources);
        Feed(.12, 0);
        Feed(.30, 0);
        Assert.Equal(2, cursor.Index);
        Feed(.30, .12);
        Assert.Equal(3, cursor.Index);
        Assert.Null(cursor.RingingNote);
        Assert.False(practice.Observe(E2));
        Assert.False(practice.Observe(E2));
        Assert.False(practice.Observe(E2 with { HasAttack = true }));
        Assert.True(practice.Observe(E2));

        void Feed(double lowE, double b)
        {
            for (var i = 0; i < sampleRate * .4 && cursor.Index == 2; i++, sampleIndex++)
            {
                var time = sampleIndex / (double)sampleRate;
                var ePhase = Math.Tau * 82.40689 * time;
                var sample = lowE * (Math.Sin(ePhase) + .25 * Math.Sin(3 * ePhase)) +
                    .12 * Math.Sin(Math.Tau * 195.9977 * time) + b * Math.Sin(Math.Tau * 246.9417 * time);
                if (analyzer.AddSample((float)sample, settings, cursor.Chord, cursor.RingingNote) is { } frame)
                    practice.Observe(frame);
            }
        }
    }

    [Fact]
    public void LetRingDistinguishesANewA3FromTheOvertoneOfRingingA2()
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Overlapping pitches", [0, 4], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 5, 0, .5) { IsLetRing = true }, new TabNote(.5, 2, 1, .5), new TabNote(1, 3, 2, .5)]);
        var cursor = new PracticeCursor(track);
        cursor.MoveNext();
        cursor.MoveNext();
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var sampleIndex = 0;

        Assert.Equal(57, cursor.RingingNote?.Midi);
        Assert.Equal([45], cursor.RingingNote!.HarmonicSources);
        Assert.True(practice.RequiresAttack);
        Feed(.10, 0);
        Assert.False(practice.IsComplete);
        Feed(.26, 0);
        Assert.False(practice.IsComplete);
        Feed(.26, .08);
        Assert.True(practice.IsComplete);

        void Feed(double lowerLevel, double targetLevel)
        {
            for (var i = 0; i < sampleRate * .4; i++, sampleIndex++)
            {
                var time = sampleIndex / (double)sampleRate;
                var sample = lowerLevel * (Math.Sin(Math.Tau * 110 * time) + .28 * Math.Sin(Math.Tau * 220 * time)) +
                    targetLevel * Math.Sin(Math.Tau * 220 * time);
                if (analyzer.AddSample((float)sample, settings, cursor.Chord, cursor.RingingNote) is { } frame)
                    practice.Observe(frame);
            }
        }
    }

    [Theory]
    [InlineData(-10, 8, .24, .39)]
    [InlineData(-24, -12, .24, .39)]
    [InlineData(21, 16, .24, .39)]
    [InlineData(0, 8, 0, 0)]
    public void LetRingRecognizesRepeatedFSharpWithOrWithoutAdjacentG(int gCents, int fSharpCents, double gLevel, double louderG)
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("F sharp, G, F sharp", [0, 4], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 4, 4, .5) { IsLetRing = true }, new TabNote(.5, 3, 0, .5) { IsLetRing = true },
             new TabNote(1, 4, 4, .5) { IsLetRing = true }]);
        var cursor = new PracticeCursor(track);
        cursor.MoveNext();
        cursor.MoveNext();
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var sampleIndex = 0;
        var acceptedNewPluck = false;

        Assert.Equal(54, cursor.RingingNote?.Midi);
        Assert.True(cursor.RingingNote?.RequiresNewPluck);
        Feed(gLevel, .023);
        Feed(gLevel, .023);
        Assert.False(practice.IsComplete);
        Feed(louderG, .023); // Another attack on G is not a pluck of F sharp.
        Assert.False(practice.IsComplete);
        Feed(louderG, .09);
        Assert.True(practice.IsComplete);
        Assert.True(acceptedNewPluck);

        void Feed(double gLevel, double fSharpLevel)
        {
            for (var i = 0; i < sampleRate / 5; i++, sampleIndex++)
            {
                var sample = gLevel * (Tone(55 + gCents / 100.0) + .2 * Tone(67 + gCents / 100.0)) +
                    fSharpLevel * (Tone(54 + fSharpCents / 100.0) + .14 * Tone(66 + fSharpCents / 100.0));
                if (analyzer.AddSample((float)sample, settings, cursor.Chord, cursor.RingingNote) is { } frame && practice.Observe(frame))
                    acceptedNewPluck = frame.RingingNote is { HasNewPluck: true };
            }
        }

        double Tone(double midi) => Math.Sin(Math.Tau * 440 * Math.Pow(2, (midi - 69) / 12) * sampleIndex / sampleRate);
    }

    [Fact]
    public void FourStringFMajorRequiresAllThreeChordTonesAndANewStrumForEachRepeat()
    {
        const int sampleRate = 48000;
        var notes = Enumerable.Range(0, 2).SelectMany(beat => new TabNote[]
        {
            new(beat, 2, 10, 1), new(beat, 3, 10, 1), new(beat, 4, 10, 1), new(beat, 5, 8, 1)
        });
        var track = new TablatureTrack("F major", [0, 4], [64, 59, 55, 50, 45, 40], notes);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var sampleIndex = 0;

        Assert.Null(cursor.UnsupportedTechnique);
        var firstChord = Assert.IsType<ChordTarget>(cursor.Chord);
        Assert.Equal([53, 60, 69], firstChord.Pitches);
        Feed(53, 60, 65);
        Assert.Equal(0, cursor.Index);
        Feed();
        Feed(53, 65, 69);
        Assert.Equal(0, cursor.Index);
        Feed();
        Feed(60, 65, 69);
        Assert.Equal(0, cursor.Index);
        Feed();
        Feed(53, 60, 65, 69);
        Assert.Equal(4, cursor.Index);
        Assert.Equal(firstChord, cursor.Chord);
        Feed(53, 60, 65, 69);
        Assert.False(practice.IsComplete);
        Feed();
        Feed(53, 60, 65, 69);
        Assert.True(practice.IsComplete);

        void Feed(params int[] pitches)
        {
            var frequencies = pitches.Select(pitch => 440 * Math.Pow(2, (pitch - 69) / 12.0)).ToArray();
            for (var i = 0; i < sampleRate / 5; i++, sampleIndex++)
            {
                var sample = 0.0;
                foreach (var frequency in frequencies)
                    sample += .15 * Math.Sin(Math.Tau * frequency * sampleIndex / sampleRate);
                if (analyzer.AddSample((float)sample, settings, cursor.Chord) is { } frame)
                    practice.Observe(frame);
            }
        }
    }

    [Fact]
    public void DoubledRootMajorChordHearsAQuietThirdButRejectsTheBassOvertone()
    {
        const int sampleRate = 48000;
        var notes = Enumerable.Range(0, 2).SelectMany(beat => new TabNote[]
        {
            new(beat, 2, 9, 1), new(beat, 3, 9, 1), new(beat, 4, 9, 1), new(beat, 5, 7, 1)
        });
        var track = new TablatureTrack("E major", [0, 4], [64, 59, 55, 50, 45, 40], notes);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var bassFrequency = Frequency(40);
        var sampleIndex = 0;
        practice.RequireFreshAttack();

        Assert.Equal([52, 59, 68], cursor.Chord?.Pitches);
        Assert.False(practice.SupportsBasicPitch);
        Feed(openBass: false, third: 0);
        Assert.Equal(0, cursor.Index);
        Feed(openBass: true, third: 0);
        Assert.Equal(0, cursor.Index);
        Feed(openBass: false, third: .035);
        Assert.Equal(4, cursor.Index);
        Feed(openBass: false, third: .035, newAttack: false);
        Assert.False(practice.IsComplete);
        Feed(openBass: false, third: .035);
        Assert.True(practice.IsComplete);

        void Feed(bool openBass, double third, bool newAttack = true)
        {
            if (newAttack)
                for (var i = 0; i < sampleRate / 5; i++)
                    Observe(0);
            for (var i = 0; i < sampleRate / 4; i++)
            {
                var sample = .24 * Tone(Frequency(52)) + .15 * Tone(Frequency(59)) + .10 * Tone(Frequency(64)) +
                    third * Tone(Frequency(68));
                if (openBass)
                    sample += .18 * Tone(bassFrequency) + .09 * Tone(5 * bassFrequency);
                Observe(sample);
            }
        }

        void Observe(double sample)
        {
            sampleIndex++;
            if (analyzer.AddSample((float)sample, settings, cursor.Chord) is { } reading)
                practice.Observe(reading);
        }

        double Tone(double hz) => Math.Sin(Math.Tau * hz * sampleIndex / sampleRate);
        static double Frequency(int midi) => 440 * Math.Pow(2, (midi - 69) / 12d);
    }

    [Fact]
    public void SingleMutedNoteAcceptsAShortUnpitchedAttackAndRequiresTheNextNoteToBePlucked()
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Muted A string", 1,
            [new TabNote(0, 5, 0, .25) { IsDead = true }, new(.25, 6, 7, .5)]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var random = new Random(17);

        Assert.True(cursor.IsSingleMutedNote);
        Assert.Null(cursor.UnsupportedTechnique);
        Assert.Null(cursor.Chord);
        Feed(_ => 0);
        Feed(time => .2 * Math.Sin(Math.Tau * 110 * time));
        Assert.Equal(0, cursor.Index);
        Feed(_ => 0);
        Assert.Equal(0, cursor.Index);
        Feed(time => (random.NextDouble() * 2 - 1) * .4 * Math.Exp(-160 * time));
        Assert.Equal(1, cursor.Index);

        var nextPitch = ReadingAtMidi(47);
        Assert.False(practice.Observe(nextPitch));
        Assert.False(practice.Observe(nextPitch));
        Assert.False(practice.Observe(nextPitch with { HasAttack = true }));
        Assert.True(practice.Observe(nextPitch));
        Assert.True(practice.IsComplete);

        void Feed(Func<double, double> signal)
        {
            for (var i = 0; i < sampleRate / 5; i++)
                if (analyzer.AddSample((float)signal(i / (double)sampleRate), settings) is { } frame)
                    practice.Observe(frame);
        }
    }

    [Fact]
    public void ThreeMutedStringsUseTheSameAttackRecognitionAsAMutedPair()
    {
        var track = new TablatureTrack("Muted strum", [0, 4], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 2, 0, .5) { IsDead = true }, new TabNote(0, 3, 0, .5) { IsDead = true },
             new TabNote(0, 4, 0, .5) { IsDead = true }]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var unpitched = new AudioAnalysisFrame(-25, null);

        Assert.Null(cursor.UnsupportedTechnique);
        Assert.True(cursor.Chord!.AllowsMutedStrum);
        Assert.False(practice.Observe(unpitched));
        Assert.False(practice.Observe(unpitched with { HasAttack = true }));
        Assert.False(practice.Observe(unpitched));
        Assert.True(practice.Observe(unpitched));
    }

    [Fact]
    public void ChordRingingCannotAdvanceAnIndependentlyWrittenNoteAtTheSamePitch()
    {
        var exercise = new TablatureTrack("Chord to note", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 6, 0, 1), new(0, 5, 2, 1), new(0, 4, 2, 1), new(1, 4, 2, 1)]);
        var cursor = new PracticeCursor(exercise);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var chord = new AudioAnalysisFrame(-20, null) { Chord = cursor.Chord };
        var octave = ReadingAtMidi(52);

        Assert.False(practice.Observe(chord));
        Assert.True(practice.Observe(chord));
        Assert.False(practice.Observe(octave));
        Assert.False(practice.Observe(octave));
        Assert.False(practice.Observe(octave with { HasAttack = true }));
        Assert.True(practice.Observe(octave));
    }

    [Fact]
    public void ChordsWithASharedPitchRequireSeparateAttacks()
    {
        var track = new TablatureTrack("Shared pitch", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 6, 0, 1), new(0, 5, 2, 1), new(1, 5, 2, 1), new(1, 4, 4, 1)]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var first = new AudioAnalysisFrame(-20, null) { Chord = cursor.Chord };

        Assert.False(practice.Observe(first));
        Assert.True(practice.Observe(first));
        var second = new AudioAnalysisFrame(-20, null) { Chord = cursor.Chord };
        Assert.NotEqual(first.Chord, second.Chord);
        Assert.False(practice.Observe(second));
        Assert.False(practice.Observe(second with { HasAttack = true }));
        Assert.True(practice.Observe(second));
    }

    [Fact]
    public void ANewChordToneCanConfirmTheWholeChordWithoutATotalVolumeAttack()
    {
        const int sampleRate = 48000;
        var track = new TablatureTrack("Shared B3", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 3, 0, 1), new(0, 2, 0, 1), new(1, 3, 4, 1), new(1, 2, 3, 1)]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var sampleIndex = 0;
        var newToneAttack = false;
        var globalAttack = false;

        Feed(.16, 0);
        Assert.Equal(2, cursor.Index);
        Assert.Equal(62, cursor.RingingNote?.Midi);
        Feed(.16, 0);
        Assert.False(practice.IsComplete);
        Feed(.16, .09);
        Assert.True(practice.IsComplete);
        Assert.True(newToneAttack);
        Assert.False(globalAttack);

        void Feed(double gLevel, double dLevel)
        {
            for (var i = 0; i < sampleRate * .45; i++, sampleIndex++)
            {
                var sample = gLevel * Tone(55) + .21 * Tone(59) + dLevel * Tone(62);
                if (analyzer.AddSample((float)sample, settings, cursor.Chord, cursor.RingingNote) is not { } frame)
                    continue;
                if (cursor.Index == 2 && dLevel > 0)
                {
                    newToneAttack |= frame.RingingNote is { HasNewPluck: true };
                    globalAttack |= frame.HasAttack;
                }
                practice.Observe(frame);
            }
        }

        double Tone(int midi) => Math.Sin(Math.Tau * 440 * Math.Pow(2, (midi - 69) / 12.0) * sampleIndex / sampleRate);
    }

    [Fact]
    public void AddingAThirdChordToneAdvancesWithoutAnEnvelopeAttackButARepeatStillRequiresOne()
    {
        var track = new TablatureTrack("E voicing", [0, 4], [64, 59, 55, 50, 45, 40],
        [
            new(0, 4, 2, .25), new(0, 3, 1, .25),
            new(.25, 4, 2, .25), new(.25, 3, 1, .25), new(.25, 2, 0, .25),
            new(.5, 4, 2, .25), new(.5, 3, 1, .25), new(.5, 2, 0, .25)
        ]);
        var cursor = new PracticeCursor(track);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, .85));
        var pair = new AudioAnalysisFrame(-30, null) { Chord = cursor.Chord };
        Assert.False(practice.Observe(pair));
        Assert.True(practice.Observe(pair));

        Assert.False(practice.RequiresAttack);
        Assert.False(practice.Observe(pair));
        Assert.False(practice.Observe(pair));
        var full = pair with { Chord = cursor.Chord };
        Assert.False(practice.Observe(full));
        Assert.True(practice.Observe(full));

        Assert.True(practice.RequiresAttack);
        Assert.False(practice.Observe(full));
        Assert.False(practice.Observe(full with { HasAttack = true }));
        Assert.True(practice.Observe(full));
    }

    [Fact]
    public void PauseNavigationAndAudioGapsDiscardPendingEvidence()
    {
        var (cursor, practice) = CreatePractice(new(0, 6, 0, 1), new(1, 6, 3, 1));
        Assert.False(practice.Observe(E2));
        practice.ClearPendingAudio();
        Assert.False(practice.Observe(E2));
        practice.SetPaused(true);
        Assert.False(practice.Observe(E2 with { HasAttack = true }));
        Assert.Equal(0, cursor.Index);

        practice.SetPaused(false);
        cursor.MoveNext();
        practice.RequireFreshAttack();
        Assert.False(practice.Observe(G2));
        Assert.False(practice.Observe(G2 with { HasAttack = true }));
        practice.ClearPendingAudio();
        Assert.False(practice.Observe(G2));
        Assert.False(practice.Observe(G2 with { HasAttack = true }));
        Assert.True(practice.Observe(G2));
    }

    [Fact]
    public void PreviousMeasureLocatesFirstNoteAndSkipsEmptyMeasures()
    {
        var (cursor, _) = CreatePractice(new(4, 6, 0, 1), new(5, 6, 3, 1), new(12, 6, 0, 1));
        Assert.False(cursor.CanMovePreviousMeasure);
        Assert.False(cursor.MovePreviousMeasure());
        cursor.MoveNext();
        cursor.MoveNext();
        Assert.True(cursor.MovePreviousMeasure());
        Assert.Equal(0, cursor.Index);
    }

    [Fact]
    public void MovesPastTiedContinuationButStillRequiresAnAttackForARepeatedPitch()
    {
        var exercise = new TablatureTrack("Tie", [0, 4, 8], [64, 59, 55, 50, 45, 40],
            [new(3, 6, 0, 1), new TabNote(4, 6, 0, 1) { IsTieContinuation = true }, new(5, 6, 0, 1)]);
        var cursor = new PracticeCursor(exercise);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, 0.85));

        Assert.False(practice.Observe(E2));
        Assert.True(practice.Observe(E2));
        Assert.Equal(2, cursor.Index);
        Assert.False(practice.Observe(E2));
        Assert.False(practice.Observe(E2 with { HasAttack = true }));
        Assert.True(practice.Observe(E2));
        Assert.True(practice.IsComplete);
        Assert.True(cursor.MovePrevious());
        Assert.Equal(0, cursor.Index);
    }

    [Fact]
    public void ANewNoteSoundingAlongsideATieIsStillASingleAttack()
    {
        var exercise = new TablatureTrack("Tie and note", [0, 4], [64, 59, 55, 50, 45, 40],
            [new TabNote(0, 5, 2, 1) { IsTieContinuation = true }, new(0, 6, 0, 1)]);
        var cursor = new PracticeCursor(exercise);

        Assert.Null(cursor.UnsupportedTechnique);
        Assert.Null(cursor.Chord);
        Assert.Equal(6, cursor.Current.StringNumber);
    }

    [Fact]
    public void OrionOpeningOctaveUsesItsLowerNoteAndRequiresANewAttackForTheNextE()
    {
        var exercise = new TablatureTrack("Orion octave", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 5, 7, 1), new(0, 6, 0, 1), new(1, 6, 0, 1)]);
        var cursor = new PracticeCursor(exercise);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, 0.85));

        Assert.Equal(new ChordTarget(40, 52), cursor.Chord);
        Assert.False(practice.Observe(ReadingAtMidi(52)));
        Assert.False(practice.Observe(E2));
        Assert.True(practice.Observe(E2));
        Assert.Equal(2, cursor.Index);
        Assert.False(practice.Observe(E2));
        Assert.False(practice.Observe(E2 with { HasAttack = true }));
        Assert.True(practice.Observe(E2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PowerChordRequiresTheRootAndFifthAndASecondStrumForARepeat(bool withOctave)
    {
        const int sampleRate = 48000;
        const int root = 40;
        var notes = new List<TabNote>();
        for (var beat = 0; beat < 2; beat++)
        {
            notes.Add(new(beat, 5, 2, 1));
            notes.Add(new(beat, 6, 0, 1));
            if (withOctave)
                notes.Add(new(beat, 4, 2, 1));
        }

        var exercise = new TablatureTrack("E5", [0, 4], [64, 59, 55, 50, 45, 40], notes);
        var cursor = new PracticeCursor(exercise);
        var practice = new WaitForNote(cursor, new PitchMatcher(35, 0.85));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var sampleIndex = 0;
        Assert.Equal(new ChordTarget(root, root + 7), cursor.Chord);

        Feed((root, .24), (root + 12, .16), (root + 19, .12));
        Assert.Equal(0, cursor.Index);
        Feed();
        Feed((root + 7, .18));
        Assert.Equal(0, cursor.Index);
        Feed();
        Feed((root, .24), (root + 6, .14));
        Assert.Equal(0, cursor.Index);
        Feed();
        Feed((root, .24), (root + 7, .14), (root + 12, .07));
        Assert.True(cursor.Index > 0);
        Assert.False(practice.IsComplete);
        Feed((root, .24), (root + 7, .14), (root + 12, .07));
        Assert.False(practice.IsComplete);
        Feed();
        Feed((root, .24), (root + 7, .14), (root + 12, .07));
        Assert.True(practice.IsComplete);

        void Feed(params (int Midi, double Amplitude)[] tones)
        {
            var frequencies = tones.Select(tone => (Hz: 440 * Math.Pow(2, (tone.Midi - 69) / 12.0), tone.Amplitude)).ToArray();
            for (var i = 0; i < sampleRate / 4; i++, sampleIndex++)
            {
                double sample = 0;
                foreach (var (hz, amplitude) in frequencies)
                    sample += amplitude * Math.Sin(Math.Tau * hz * sampleIndex / sampleRate);
                if (analyzer.AddSample((float)sample, settings, cursor.Chord) is { } reading)
                    practice.Observe(reading);
            }
        }
    }

    [Fact]
    public void PluckedSignalDrivesManualTempoAndDoesNotAdvanceOnRinging()
    {
        const int sampleRate = 48000;
        var (cursor, practice) = CreatePractice(new(0, 6, 0, 0.5), new(0.5, 6, 0, 0.5), new(1, 6, 3, 1));
        var analyzer = new PitchAnalyzer(sampleRate);
        var settings = new PitchSettings();
        var samples = 0;

        Feed(0.1, 0, 0);
        Feed(0.8, 82.4069, 0.24);
        Assert.Equal(1, cursor.Index);
        Assert.False(practice.IsComplete);

        // The second pluck rises over residual ringing without a period of silence.
        Feed(0.45, 82.4069, 0.32);
        Assert.Equal(2, cursor.Index);
        Feed(0.35, 110, 0.24);
        Assert.False(practice.IsComplete);
        Feed(0.25, 97.9989, 0.27);
        Assert.True(practice.IsComplete);

        void Feed(double length, double frequency, double amplitude)
        {
            for (var index = 0; index < sampleRate * length; index++, samples++)
            {
                var phase = Math.Tau * frequency * samples / sampleRate;
                var envelope = amplitude * Math.Exp(-4d * index / sampleRate);
                var sample = (float)(envelope * (Math.Sin(phase) + 0.22 * Math.Sin(phase * 2)));
                if (analyzer.AddSample(sample, settings) is { } observation)
                    practice.Observe(observation);
            }
        }
    }

    private static (PracticeCursor, WaitForNote) CreatePractice(params TabNote[] notes)
    {
        var cursor = new PracticeCursor(new TablatureTrack("Exercise", 4, notes));
        return (cursor, new WaitForNote(cursor, new PitchMatcher(35, 0.85)));
    }

    private static AudioAnalysisFrame ReadingAtMidi(int midi, double cents = 0, double confidence = 0.98) =>
        new(-25, new PitchEstimate(440 * Math.Pow(2, (midi - 69 + cents / 100) / 12), confidence));
}
