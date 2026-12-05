namespace Noteriff.Core.Music;

internal readonly record struct ChordTone(double Midi, bool IsQuiet);
public sealed record BendVoiceTarget(int StringNumber, double BaseMidi, IReadOnlyList<double> Offsets,
    IReadOnlyList<double>? HoldSeconds);

public sealed record ChordTarget
{
    public ChordTarget(int lowerMidi, int upperMidi) : this([lowerMidi, upperMidi])
    {
    }

    internal ChordTarget(int[] pitches)
    {
        Pitches = Array.AsReadOnly(pitches);
        CanUseShortWindow = pitches.Length > 2 &&
            pitches.Zip(pitches.Skip(1), (lower, upper) => upper - lower).All(interval => interval >= 4);
    }

    public IReadOnlyList<int> Pitches { get; }
    public int LowerMidi => Pitches[0];
    public int UpperMidi => Pitches[^1];
    public bool AllowsMutedStrum { get; init; }
    internal IReadOnlyList<int>? WrittenPitches { get; init; }
    internal IReadOnlyList<int> HeldPitches { get; init; } = [];
    internal IReadOnlyList<int> UnplayedOpenPitches { get; init; } = [];
    internal ChordTone[]? BendOpening { get; init; }
    internal ChordTone[]? BendPeak { get; init; }
    public IReadOnlyList<BendVoiceTarget> BendVoices { get; internal init; } = [];
    internal ChordTone[] FixedBendTones { get; init; } = [];
    internal int? MajorThirdOverDoubledRoot { get; init; }
    public bool AcceptsBendPeak => !IsOctave && BendPeak is not null;
    internal bool CanUseShortWindow { get; }
    public bool IsOctave => Pitches.Count == 2 && UpperMidi - LowerMidi == 12;
    public bool IsPowerChord => Pitches.Count == 2 && UpperMidi - LowerMidi is 5 or 7;

    public bool Equals(ChordTarget? other) => other is not null &&
        AllowsMutedStrum == other.AllowsMutedStrum && MajorThirdOverDoubledRoot == other.MajorThirdOverDoubledRoot &&
        Pitches.SequenceEqual(other.Pitches) &&
        (BendOpening ?? []).SequenceEqual(other.BendOpening ?? []) &&
        (BendPeak ?? []).SequenceEqual(other.BendPeak ?? []);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(AllowsMutedStrum);
        hash.Add(MajorThirdOverDoubledRoot);
        foreach (var pitch in Pitches)
            hash.Add(pitch);
        foreach (var tone in BendOpening ?? [])
            hash.Add(tone);
        foreach (var tone in BendPeak ?? [])
            hash.Add(tone);
        return hash.ToHashCode();
    }

    public override string ToString() => string.Join("+", Pitches);
}
