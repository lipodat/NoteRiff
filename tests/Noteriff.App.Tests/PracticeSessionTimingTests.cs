using Microsoft.Extensions.Logging.Abstractions;
using Noteriff.App.Audio;
using Noteriff.App.Practice;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Tests;

public sealed class PracticeSessionTimingTests
{
    [Theory]
    [InlineData(-50, BendIssue.TooLow)]
    [InlineData(50, BendIssue.TooHigh)]
    public void ReportsWhyABendWasNotAcceptedAndIgnoresOneFrameInTheDisplayedPeak(int cents, BendIssue issue)
    {
        var audio = new QueuedInput();
        var cursor = new PracticeCursor(new TablatureTrack("Bend", 1,
            [new TabNote(0, 3, 9, 1) { Bend = new(2, BendMotion.Rise) }]));
        var setup = new AudioPracticeSetup(new("test", "Test input"), 0, new PitchSettings(), 35);
        var session = new PracticeSession(audio, cursor, new WaitForNote(cursor, new PitchMatcher(35, .85)),
            new PracticeSessionLog("Bend", setup, null), NullLogger.Instance, null);
        AudioAnalysisFrame Pitch(double midi, bool attack = false) =>
            new(-24, new PitchEstimate(440 * Math.Pow(2, (midi - 69) / 12), .99), attack);
        audio.Enqueue(new(1, Pitch(64, true), 1.0, 0));
        audio.Enqueue(new(2, Pitch(66 + cents / 100d), 1.02, 0));
        audio.Enqueue(new(3, Pitch(66 + cents / 100d), 1.04, 0));
        audio.Enqueue(new(4, Pitch(67), 1.06, 0));
        audio.Enqueue(new(5, Pitch(66 + cents / 100d), 1.08, 0));
        audio.Enqueue(new(6, new AudioAnalysisFrame(-100, null), 1.65, 0));

        Assert.False(session.TryReadAccepted(out _));
        var attempt = Assert.IsType<BendAttempt>(session.BendFeedback);
        Assert.True(attempt.Finished);
        Assert.False(attempt.Accepted);
        Assert.Equal(issue, attempt.Assessment?.Issue);
        Assert.Equal(cents, attempt.Assessment!.Value.ErrorCents!.Value, 5);
        Assert.Equal(35, attempt.Assessment.Value.ToleranceCents);
        Assert.Equal(2 + cents / 100d, attempt.StablePeak()!.Value, 5);
    }

    [Fact]
    public void ADelayedModelOnsetCannotAdvanceTheNextStringAfterClassicLegatoAcceptance()
    {
        var audio = new QueuedInput();
        var cursor = new PracticeCursor(new TablatureTrack("Unison", [0, 4], [64, 59, 55, 50, 45, 40],
            [new(0, 1, 0, .25) { Legato = new LegatoLink(1, false) }, new(.25, 2, 5, .25)]));
        var setup = new AudioPracticeSetup(new("test", "Test input"), 0, new PitchSettings(), 35, UseBasicPitch: true);
        var session = new PracticeSession(audio, cursor, new WaitForNote(cursor, new PitchMatcher(35, .85)),
            new PracticeSessionLog("Unison", setup, null), NullLogger.Instance, null, basicPitch: true);
        var e = UInt128.One << 64;
        var reading = new AudioAnalysisFrame(-24, new PitchEstimate(329.62756, .99));
        audio.Enqueue(new(1, reading with { HasAttack = true }, 1.0, 0));
        audio.Enqueue(new(2, reading, 1.02, 0));
        audio.EnqueueBasicPitch(new(1.01, e, e));
        audio.EnqueueBasicPitch(new(1.022, e, e));
        audio.EnqueueBasicPitch(new(1.034, e, 0));

        Assert.True(session.TryReadAccepted(out var open));
        Assert.Equal(1, open.Note.StringNumber);
        Assert.False(session.TryReadAccepted(out _));
        audio.EnqueueBasicPitch(new(1.1, e, e));
        Assert.True(session.TryReadAccepted(out var fretted));
        Assert.Equal(2, fretted.Note.StringNumber);
    }

    [Fact]
    public void BasicPitchDoesNotCountAdjacentFramesOfOneOnsetAsTwoPlucks()
    {
        var audio = new QueuedInput();
        var cursor = new PracticeCursor(new TablatureTrack("Open E twice", 1, [new(0, 6, 0, .5), new(.5, 6, 0, .5)]));
        var setup = new AudioPracticeSetup(new("test", "Test input"), 0, new PitchSettings(), 35, UseBasicPitch: true);
        var session = new PracticeSession(audio, cursor, new WaitForNote(cursor, new PitchMatcher(35, .85)),
            new PracticeSessionLog("Track", setup, null), NullLogger.Instance, null, basicPitch: true);
        var note = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99), HasAttack: true);
        audio.Enqueue(new(1, note, 1, 0));
        audio.Enqueue(new(2, note, 1.02, 0));
        Assert.False(session.TryReadAccepted(out _));
        Assert.Null(session.HeardBasicPitch);

        var e = UInt128.One << 40;
        audio.EnqueueBasicPitch(new(1.01, e, e));
        audio.EnqueueBasicPitch(new(1.02, e, e));
        audio.EnqueueBasicPitch(new(1.03, e, 0));
        Assert.True(session.TryReadAccepted(out _));
        Assert.Equal("E2", session.HeardBasicPitch);
        Assert.False(session.TryReadAccepted(out _));
        audio.EnqueueBasicPitch(new(1.2, e, e));
        Assert.True(session.TryReadAccepted(out _));
        Assert.True(session.IsComplete);
    }

    [Fact]
    public void RepeatedChordsConsumeOneAcousticAttackEvenWhenBasicPitchReportsSeveralOnsets()
    {
        var audio = new QueuedInput();
        var notes = Enumerable.Range(0, 3).SelectMany(beat => new TabNote[]
        {
            new(beat, 2, 1, 1), new(beat, 3, 2, 1), new(beat, 4, 2, 1)
        });
        var cursor = new PracticeCursor(new TablatureTrack("A minor repeated", [0, 4], [64, 59, 55, 50, 45, 40], notes));
        var setup = new AudioPracticeSetup(new("test", "Test input"), 0, new PitchSettings(), 35, UseBasicPitch: true);
        var session = new PracticeSession(audio, cursor, new WaitForNote(cursor, new PitchMatcher(35, .85)),
            new PracticeSessionLog("Track", setup, null), NullLogger.Instance, null, basicPitch: true);
        var e = UInt128.One << 52;
        var a = UInt128.One << 57;
        var c = UInt128.One << 60;
        var chord = e | a | c;
        long sequence = 0;

        audio.EnqueueBasicPitch(new(.90, chord, e));
        Assert.False(session.TryReadAccepted(out _));

        // Model and acoustic timestamps can differ, and offsets must not make the attack reusable.
        Strum(1.02);
        audio.EnqueueBasicPitch(new(1, chord, a));
        Assert.True(session.TryReadAccepted(out var first));
        Assert.Equal(0, first.Note.Beat);
        audio.EnqueueBasicPitch(new(1.03, chord, c));
        audio.EnqueueBasicPitch(new(1.05, chord, e | a));
        audio.EnqueueBasicPitch(new(1.09, chord, chord));
        Assert.False(session.TryReadAccepted(out _));
        Assert.Equal(1, cursor.Current.Beat);

        Strum(1.2);
        audio.EnqueueBasicPitch(new(1.18, chord, 0));
        audio.EnqueueBasicPitch(new(1.21, chord, e));
        Assert.True(session.TryReadAccepted(out var second));
        Assert.Equal(1, second.Note.Beat);
        audio.EnqueueBasicPitch(new(1.23, chord, a));
        Assert.False(session.TryReadAccepted(out _));

        Strum(1.32);
        audio.EnqueueBasicPitch(new(1.33, chord, c));
        Assert.True(session.TryReadAccepted(out var third));
        Assert.Equal(2, third.Note.Beat);
        Assert.True(session.IsComplete);

        void Strum(double time)
        {
            audio.Enqueue(new(++sequence, new AudioAnalysisFrame(-24, null, HasAttack: true), time + .01, 0, time));
        }
    }

    [Fact]
    public void RaisesAutoTempoAtTheSecondCleanLoopAndKeepsTheSameBoundary()
    {
        var audio = new QueuedInput();
        var session = CreateSession(audio, loop: true, autoTempo: true);
        var tempo = session.Tempo!;
        var note = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99));
        var quiet = new AudioAnalysisFrame(-80, null);
        long sequence = 0;

        CompletePass(1, 3.05);
        Assert.Equal(100, tempo.SpeedPercent);
        CompletePass(5, 7.05);
        Assert.Equal(105, tempo.SpeedPercent);
        Assert.Equal(2, tempo.CompletedLoops);
        Assert.Equal(7, tempo.PlaybackClock.AnchorTime, 8);
        Assert.Equal(4, tempo.DisplayCountInAt(7.05));
        return;

        void CompletePass(double onset, double end)
        {
            audio.Enqueue(new(++sequence, note with { HasAttack = true }, onset + .01, 0, onset));
            audio.Enqueue(new(++sequence, note, onset + .035, 0));
            audio.Enqueue(new(++sequence, quiet, end, 0));
            session.TickTempo(end, _ => { }, () => { });
        }
    }

    [Fact]
    public void AutoTempoRejectsIncompleteInterruptedOrMissedPassesAndCanBeLocked()
    {
        var clean = new PracticePassResult(1, true, [new(0, 4, 0, 0, 0)]);
        var auto = new AutoTempo(true);
        foreach (var failed in new[]
        {
            clean with { IsComplete = false },
            clean with { Measures = [new(0, 3, 1, 0, 0)] },
            clean with { Measures = [new(0, 3, 0, 0, 1)] }
        })
        {
            Assert.Equal(60, auto.CompletePass(clean, 60));
            Assert.Equal(60, auto.CompletePass(failed, 60));
        }
        Assert.Equal(118, auto.CompletePass(clean, 118));
        Assert.Equal(120, auto.CompletePass(clean, 118));
        auto.SetEnabled(false);
        Assert.Equal(80, auto.CompletePass(clean, 80));
        Assert.Equal(80, auto.CompletePass(clean, 80));
    }

    [Theory]
    [InlineData(480, 0.0)]
    [InlineData(2417, 0.24)]
    public void ScoresTheSameCapturedAttackAcrossPacketSizesAndDeliveryDelays(int packetSize, double deliveryDelay)
    {
        const int rate = 48_000;
        var analyzer = new PitchAnalyzer(rate);
        var settings = new PitchSettings();
        var audio = new QueuedInput();
        var session = CreateSession(audio);
        List<TempoResult> results = [];
        session.TickTempo(0, results.Add, () => { });
        var clientTime = 0.0;
        long sequence = 0;
        for (var start = 0; start < rate * 1.5; start += packetSize)
        {
            var end = Math.Min(start + packetSize, rate * 3 / 2);
            var deliveredAt = end / (double)rate + deliveryDelay;
            while (clientTime + .02 < deliveredAt)
            {
                clientTime += .02;
                session.TickTempo(clientTime, results.Add, () => { });
            }
            for (var index = start; index < end; index++)
            {
                var time = (index - rate) / (double)rate;
                var sample = time < 0 ? 0 : (float)(.25 * Math.Sin(2 * Math.PI * 82.40689 * time));
                if (analyzer.AddSample(sample, settings) is not { } reading)
                    continue;

                var capturedAt = start / (double)rate + (index - start) / (double)rate;
                double? attackAt = reading.SamplesSinceAttack is { } offset ? capturedAt - offset / (double)rate : null;
                audio.Enqueue(new(++sequence, reading, capturedAt, 0, attackAt));
            }
            session.TickTempo(deliveredAt, results.Add, () => { });
            clientTime = deliveredAt;
        }

        Assert.Equal(new TempoResult(0, PracticeOutcome.Accepted), Assert.Single(results));
        Assert.Equal((rate / 100 - 1) / (double)rate, session.Tempo!.AcceptedAttackOffsetSeconds!.Value, 8);
        Assert.Equal(0, session.Tempo.Missed);
    }

    [Fact]
    public void ManualCompensationShiftsTheAttackAndScoringButKeepsTheDisplayClock()
    {
        var audio = new QueuedInput();
        var session = CreateSession(audio, .22);
        List<TempoResult> results = [];
        var note = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99));
        audio.Enqueue(new(1, note with { HasAttack = true }, 1.24, 0, 1.22));
        audio.Enqueue(new(2, note, 1.26, 0));
        session.TickTempo(1.28, results.Add, () => { });

        Assert.Equal(new TempoResult(0, PracticeOutcome.Accepted), Assert.Single(results));
        Assert.Equal(0, session.Tempo!.AcceptedAttackOffsetSeconds!.Value, 8);
        Assert.Equal(.56, session.Tempo.DisplayBeatAt(1.28), 8);
        Assert.Equal(new PracticeTiming(0, 1, 0), Assert.Single(session.Summary.Finish(isComplete: false)!.Measures).Timing);
    }

    [Fact]
    public void AGapClearsThePendingAttackAndDoesNotPenalizeThePlayer()
    {
        var audio = new QueuedInput();
        var session = CreateSession(audio);
        List<TempoResult> results = [];
        var note = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99));
        audio.Enqueue(new(1, note with { HasAttack = true }, 1.02, 0, 1.01));
        audio.Enqueue(new(3, note, 1.06, 0));
        audio.Enqueue(new(4, note, 1.08, 0));
        session.TickTempo(1.1, results.Add, () => { });
        Assert.Empty(results);

        session.TickTempo(2, results.Add, () => { });
        Assert.Equal(new TempoResult(0, PracticeOutcome.Interrupted), Assert.Single(results));
        Assert.Equal(0, session.Tempo!.Missed);
        Assert.Null(session.Tempo.AcceptedAttackOffsetSeconds);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(12, false)]
    [InlineData(1, true)]
    public void WaitSummaryDistinguishesStartupAndRestartFromRealCaptureGaps(int firstSequence, bool captureGap)
    {
        var audio = new QueuedInput();
        var session = CreateSession(audio, timed: false);
        var note = new AudioAnalysisFrame(-20, new PitchEstimate(82.40689, .99));
        audio.Enqueue(new(firstSequence, null, 0, 0));
        audio.Enqueue(new(firstSequence + 1, new AudioAnalysisFrame(-100, null), .045, 0));
        audio.Enqueue(new(firstSequence + 5, null, .075, 1));
        if (captureGap)
            audio.Enqueue(new(firstSequence + 6, null, .095, 1, CaptureGap: true));
        var sequence = firstSequence + (captureGap ? 7 : 6);
        audio.Enqueue(new(sequence, note with { HasAttack = true }, .14, 1));
        audio.Enqueue(new(sequence + 1, note, .16, 1));

        Assert.True(session.TryReadAccepted(out _));
        var pass = Assert.IsType<PracticePassResult>(session.Summary.Finish(isComplete: true));
        var measure = Assert.Single(pass.Measures);
        Assert.Equal(1, measure.Accepted);
        Assert.Equal(captureGap ? 1 : 0, measure.Interrupted);
    }

    private static PracticeSession CreateSession(QueuedInput audio, double inputLatencySeconds = 0, bool loop = false,
        bool autoTempo = false, bool timed = true)
    {
        var cursor = new PracticeCursor(new TablatureTrack("Track", 1, [new(0, 6, 0, 1)]));
        if (loop)
            Assert.True(cursor.TrySetLoop(0, 0));
        var matcher = new PitchMatcher(35, .85);
        var setup = new AudioPracticeSetup(new("test", "Test input"), 0, new PitchSettings(), 35);
        return new PracticeSession(audio, cursor, new WaitForNote(cursor, matcher), new PracticeSessionLog("Track", setup, 100),
            NullLogger.Instance, timed ? new TempoPractice(cursor, matcher, 0, 100) : null, inputLatencySeconds, autoTempo);
    }

    private sealed class QueuedInput : IAudioInputSession
    {
        private readonly Queue<AudioObservation> _observations = [];
        private readonly Queue<BasicPitchFrame> _basicPitch = [];

        public AudioAnalysisFrame? LatestReading => null;
        public Exception? Failure => null;
        public void Enqueue(AudioObservation observation) => _observations.Enqueue(observation);
        public void EnqueueBasicPitch(BasicPitchFrame frame) => _basicPitch.Enqueue(frame);
        public bool TryReadBasicPitch(out BasicPitchFrame frame) => _basicPitch.TryDequeue(out frame);
        public bool TryReadObservation(out AudioObservation observation) => _observations.TryDequeue(out observation);
        public void UpdateSettings(PitchSettings settings) { }
        public void SetTarget(AudioTarget? target) { }
        public void ResetAnalysis() => _observations.Clear();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
