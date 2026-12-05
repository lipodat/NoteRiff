using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.Core.Practice;

internal sealed class ChordBendProgress(ChordTarget target)
{
    private readonly VoiceProgress[] _voices = target.BendVoices.Select(voice => new VoiceProgress(voice)).ToArray();
    private int _missingCompanionFrames;
    public bool HasStarted => _voices.Any(voice => voice.HasStarted);
    public BendAssessment? Assessment { get; private set; }

    public bool Observe(ChordBendReading? reading, PitchMatcher matcher, double speed)
    {
        Assessment = null;
        if (reading is null || !ReferenceEquals(reading.Target, target))
        {
            Assessment = new BendAssessment(0, BendIssue.Unclear);
            if (++_missingCompanionFrames >= 6)
                foreach (var voice in _voices)
                    voice.Reset();
            return false;
        }

        if (reading.HasStableVoices)
            _missingCompanionFrames = 0;
        else if (++_missingCompanionFrames >= 6)
        {
            Assessment = new BendAssessment(0, BendIssue.Companion);
            foreach (var voice in _voices)
                voice.Reset();
            return false;
        }
        var complete = true;
        for (var index = 0; index < _voices.Length; index++)
        {
            var voice = _voices[index];
            if (voice.Observe(reading.Voices[index], matcher, speed))
                continue;
            complete = false;
            Assessment ??= voice.Assessment;
        }
        if (complete && !reading.HasStableVoices)
            Assessment = new BendAssessment(int.MaxValue, BendIssue.Companion);
        return complete && reading.HasStableVoices;
    }

    private sealed class VoiceProgress(BendVoiceTarget target)
    {
        private int _stage;
        private int _withinTarget;
        private int _missing;
        private double? _previous;
        private bool _approached;
        public bool HasStarted => _stage > 0;
        public BendAssessment Assessment { get; private set; }

        public bool Observe(BendVoiceReading reading, PitchMatcher matcher, double speed)
        {
            var offsets = target.Offsets;
            if (_stage == offsets.Count)
                return true;

            var expected = offsets[_stage];
            var tolerance = _stage == 0 ? Math.Abs(expected - offsets[1]) * .45 : Math.Abs(expected - offsets[_stage - 1]) * .45;
            if (_stage + 1 < offsets.Count)
                tolerance = Math.Min(tolerance, Math.Abs(expected - offsets[_stage + 1]) * .45);
            var hold = target.HoldSeconds?[_stage] / speed;
            var required = hold >= PitchAnalyzer.PitchWindowSeconds
                ? Math.Max(2, (int)Math.Ceiling(hold.Value / (2 * PitchAnalyzer.FrameIntervalSeconds)))
                : _stage == 0 ? 1 : 2;
            if (reading.Semitones is double heard)
            {
                var error = heard - expected;
                var previous = _previous;
                _previous = heard;
                _missing = 0;
                _approached = _stage > 0 && Math.Abs(error) <= 1 && previous.HasValue &&
                    Math.Abs(error) + (_approached ? -.08 : .05) < Math.Abs(previous.Value - expected);
                var reached = Math.Abs(error) <= tolerance && matcher.IsWithinTolerance(error * 100);
                _withinTarget = reached ? _withinTarget + 1 : 0;
                Assessment = BendAssessment.AtPitch(_stage, offsets, error,
                    Math.Min(matcher.CentsTolerance, tolerance * 100), reached) with { StringNumber = target.StringNumber };
            }
            else
            {
                Assessment = new BendAssessment(_stage, BendIssue.Unclear, StringNumber: target.StringNumber);
                _missing++;
                // A plausible approach can support a short convergence, but
                // it cannot supply a sustained measurement of a common peak.
                if (reading.IsConverged && _approached && required <= 2 && _missing <= 2)
                    _withinTarget++;
                else
                    _withinTarget = 0;
                if (_missing >= 6)
                    Reset();
            }
            if (_withinTarget < required)
                return false;

            _stage++;
            _withinTarget = 0;
            _approached = false;
            if (_stage < offsets.Count)
                Assessment = new BendAssessment(_stage,
                    offsets[_stage] < offsets[_stage - 1] ? BendIssue.Release : BendIssue.TooLow, StringNumber: target.StringNumber);
            return _stage == offsets.Count;
        }

        public void Reset()
        {
            _stage = _withinTarget = _missing = 0;
            _previous = null;
            _approached = false;
        }
    }
}
