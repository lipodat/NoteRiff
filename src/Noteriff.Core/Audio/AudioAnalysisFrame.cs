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
    public ChordReading? ChordReading { get; init; }
    public ChordBendReading? ChordBend { get; init; }
    public HarmonicReading? Harmonic { get; init; }
    public RingingNoteReading? RingingNote { get; init; }
}

public sealed record ChordReading(ChordTarget Target, IReadOnlyList<ChordPitchReading> Pitches)
{
    public IReadOnlyList<int> UnexpectedOpenPitches { get; init; } = [];
}
public sealed record ChordBendReading(ChordTarget Target, IReadOnlyList<BendVoiceReading> Voices, bool HasStableVoices);
public readonly record struct BendVoiceReading(int StringNumber, double? Semitones, bool IsConverged = false);

public readonly record struct ChordPitchReading(int Midi, int WrittenVoices, bool HasPeak, bool SharesHarmonic)
{
    public double SpectrumContribution { get; init; }
    public bool HasSeparateAttack { get; init; }
    public bool HasWeakSupport { get; init; }
    public bool HasIndependentEvidence => HasWeakSupport || HasPeak && (!SharesHarmonic || HasSeparateAttack);
}

public sealed record PitchSettings(double NoiseGateDbfs = -55, double MinimumConfidence = 0.85);
