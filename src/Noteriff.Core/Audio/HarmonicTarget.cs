using Noteriff.Core.Music;

namespace Noteriff.Core.Audio;

public sealed record HarmonicTarget(HarmonicArticulation Articulation, int BaseMidi, int? WrittenMidi,
    IReadOnlyList<int> OtherRingingPitches);

public readonly record struct HarmonicReading(HarmonicTarget Target, PitchEstimate Pitch, bool MatchesWrittenPitch,
    bool HasModalEvidence, bool HasCompetingSource)
{
    public bool HasTechniqueEvidence { get; init; }
}
