using Noteriff.App.Audio;
using Noteriff.Core.Music;

namespace Noteriff.App.Practice;

internal sealed class PracticeSessionLog(string title, AudioPracticeSetup setup, double? speedPercent)
{
    private const int MaximumObservations = 30_000;
    private readonly Queue<string> _observations = new(MaximumObservations);
    private readonly string _header = FormattableString.Invariant(
        $"Started {DateTimeOffset.Now:O} | {title} | mode={(speedPercent is { } speed ? $"tempo ({speed}%)" : "wait")} | input={setup.Device.Name} | channel={setup.ChannelIndex + 1} | gate={setup.Settings.NoiseGateDbfs:F1} dBFS | confidence={setup.Settings.MinimumConfidence:F2} | tolerance={setup.CentsTolerance:F1} cents | inputLatencyMs={setup.InputLatencyMs} | diagnosticAudio={setup.RecordDiagnosticAudio}");

    public void Record(AudioObservation observation, int index, int measure, TabNote expected,
        long expectedMidi, ChordTarget? expectedChord, bool waitingForAttack, bool accepted, double? attackOffset = null)
    {
        if (_observations.Count == MaximumObservations)
            _observations.Dequeue();

        var reading = observation.Reading;
        var pitch = reading?.Pitch;
        var ringing = reading?.RingingNote;
        _observations.Enqueue(FormattableString.Invariant(
            $"seq={observation.Sequence} capturedAt={observation.CapturedAt:F6} attackAt={observation.AttackAt:F6} attackOffsetMs={attackOffset * 1000:F1} note={index + 1} bar={measure} beat={expected.Beat:F3} string={expected.StringNumber} fret={expected.Fret} expectedMidi={expectedChord?.LowerMidi ?? expectedMidi} expectedUpperMidi={expectedChord?.UpperMidi} expectedChord={expectedChord} detectedMidi={pitch?.Midi} hz={pitch?.FrequencyHz:F2} cents={pitch?.Cents:F1} confidence={pitch?.Confidence:F3} levelDbfs={reading?.LevelDbfs:F1} detectedChord={reading?.Chord} attack={reading?.HasAttack} waitingForAttack={waitingForAttack} accepted={accepted} letRingTarget={ringing?.Target.Midi} letRingRequiresPluck={ringing?.Target.RequiresNewPluck} letRingCents={ringing?.Cents:F1} letRingLevelDbfs={ringing?.LevelDbfs:F1} letRingGrowthDb={ringing?.PluckGrowthDb:F1} letRingPluck={ringing?.HasNewPluck}"));
    }

    internal static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noteriff");

    public Task SaveAsync() => SaveAsync(LogDirectory);

    public void RecordBasicPitch(BasicPitchFrame frame, int measure, TabNote expected, bool accepted)
    {
        if (_observations.Count == MaximumObservations)
            _observations.Dequeue();
        _observations.Enqueue(FormattableString.Invariant(
            $"engine=basic-pitch capturedAt={frame.CapturedAt:F6} bar={measure} beat={expected.Beat:F3} string={expected.StringNumber} fret={expected.Fret} active={frame.Active:X} onsets={frame.Onsets:X} accepted={accepted}"));
    }

    internal async Task SaveAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var latest = Path.Combine(directory, "practice.log");
        var previous = Path.Combine(directory, "practice.previous.log");
        var temporary = Path.Combine(directory, $".practice-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllLinesAsync(temporary, _observations.Prepend(_header));
            if (File.Exists(latest))
                File.Replace(temporary, latest, previous);
            else
                File.Move(temporary, latest);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
