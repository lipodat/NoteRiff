using Noteriff.Core.Music;

namespace Noteriff.Core.Audio;

public readonly record struct PitchEstimate(double FrequencyHz, double Confidence)
{
    private double FractionalMidi => 69 + 12 * Math.Log2(FrequencyHz / 440);
    public int Midi => (int)Math.Round(FractionalMidi);
    public double Cents => CentsFromMidi(Midi);
    public double CentsFromMidi(long targetMidi) => (FractionalMidi - targetMidi) * 100;
    public string NoteName => NotePitch.NameFromMidi(Midi);
}

public readonly record struct AudioAnalysisFrame(double LevelDbfs, PitchEstimate? Pitch, bool HasAttack = false)
{
    internal bool UsesBendWindow { get; init; }
    public int? SamplesSinceAttack { get; init; }
    public ChordTarget? Chord { get; init; }
    public RingingNoteReading? RingingNote { get; init; }
}

public sealed record PitchSettings(double NoiseGateDbfs = -55, double MinimumConfidence = 0.85);
