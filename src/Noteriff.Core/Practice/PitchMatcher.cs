using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.Core.Practice;

public sealed class PitchMatcher(double centsTolerance, double minimumConfidence)
{
    public bool Matches(PitchEstimate pitch, TabNote expected) => Matches(pitch, StandardGuitarTuning.MidiPitch(expected));

    internal bool Matches(PitchEstimate pitch, long expectedMidi) =>
        double.IsFinite(pitch.FrequencyHz) && pitch.FrequencyHz > 0 &&
        pitch.Confidence >= minimumConfidence &&
        pitch.Midi == expectedMidi &&
        Math.Abs(pitch.Cents) <= centsTolerance;

    internal bool TryGetMidi(PitchEstimate pitch, out double midi)
    {
        midi = 0;
        if (!double.IsFinite(pitch.FrequencyHz) || pitch.FrequencyHz <= 0 || !(pitch.Confidence >= minimumConfidence))
            return false;

        midi = 69 + 12 * Math.Log2(pitch.FrequencyHz / 440);
        return true;
    }

    internal bool IsWithinTolerance(double cents) => Math.Abs(cents) <= centsTolerance;
    internal double CentsTolerance => centsTolerance;
}
