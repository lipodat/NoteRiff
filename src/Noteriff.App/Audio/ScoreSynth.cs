using MeltySynth;

namespace Noteriff.App.Audio;

internal sealed class ScoreSynth
{
    private const int BlockSize = 32;
    private const int DrumChannel = 9;
    private const int MelodicChannels = 15;
    private const int BendRange = 24;
    private static readonly Lazy<SoundFont> Bank = new(() =>
        new SoundFont(Path.Combine(AppContext.BaseDirectory, "Audio", "GeneralUser-GS.sf2")));

    private readonly record struct Voice(ScoreAudioNote Note, double Start, double End, double CurveStart, double CurveEnd,
        int Synth, int Channel);

    private readonly Voice[] _voices;
    private readonly List<Voice> _active;
    private readonly Synthesizer[] _synths;
    private readonly float[] _block = new float[BlockSize];
    private readonly float[] _left;
    private readonly float[] _right;
    private readonly int _framesPerSample;
    private int _blockOffset = BlockSize;
    private int _next;
    private double _previousPosition = double.NegativeInfinity;

    public ScoreSynth(IEnumerable<ScoreAudioNote> notes, Func<double, double> secondsAt, int sampleRate,
        double from = 0, double to = double.MaxValue, SoundFont? bank = null)
    {
        // Keep lower-rate outputs usable with the synthesizer's 16 kHz minimum.
        _framesPerSample = (16000 + sampleRate - 1) / sampleRate;
        _left = new float[BlockSize * _framesPerSample];
        _right = new float[BlockSize * _framesPerSample];
        var slots = new PriorityQueue<int, double>();
        var slotCount = 0;
        _voices = notes.Where(note => note.Pitch is >= 0 and <= 127 && note.Beat < to && note.Beat + note.Duration > from)
            .OrderBy(note => note.Beat)
            .Select(note =>
            {
                var start = secondsAt(Math.Max(from, note.Beat));
                var end = secondsAt(Math.Min(to, note.Beat + note.Duration));
                if (note.Percussion)
                    return new Voice(note, start, end, start, end, 0, DrumChannel);

                // Each sounding note has its own pitch wheel, even for unisons.
                var slot = slots.TryPeek(out _, out var freeAt) && freeAt <= start ? slots.Dequeue() : slotCount++;
                slots.Enqueue(slot, end + .15);
                var channel = slot % MelodicChannels;
                return new Voice(note, start, end, secondsAt(note.Beat), secondsAt(note.Beat + note.Duration),
                    slot / MelodicChannels, channel < DrumChannel ? channel : channel + 1);
            }).ToArray();
        _active = new List<Voice>(slotCount);
        _synths = _voices.Length == 0 ? [] : Enumerable.Range(0, Math.Max(1, (slotCount + MelodicChannels - 1) / MelodicChannels))
            .Select(_ => new Synthesizer(bank ?? Bank.Value, new SynthesizerSettings(sampleRate * _framesPerSample)
            {
                BlockSize = BlockSize,
                EnableReverbAndChorus = false
            }))
            .ToArray();
    }

    public float Sample(double position, double speed)
    {
        if (_synths.Length == 0)
            return 0;

        if (position < _previousPosition || position - _previousPosition > .03 * speed)
        {
            if (_next != 0)
                foreach (var synth in _synths)
                    synth.Reset();
            _next = 0;
            _active.Clear();
            _blockOffset = BlockSize;
        }
        _previousPosition = position;

        if (_blockOffset == BlockSize)
            RenderBlock(position);
        return _block[_blockOffset++];
    }

    private void RenderBlock(double position)
    {
        for (var i = _active.Count - 1; i >= 0; i--)
        {
            var voice = _active[i];
            if (voice.End > position)
                UpdatePitch(voice, position);
            else
            {
                _synths[voice.Synth].NoteOff(voice.Channel, (int)voice.Note.Pitch);
                _active.RemoveAt(i);
            }
        }

        while (_next < _voices.Length && _voices[_next].Start <= position)
        {
            var voice = _voices[_next++];
            if (voice.End <= position)
                continue;

            var synth = _synths[voice.Synth];
            if (!voice.Note.Percussion)
            {
                synth.NoteOffAll(voice.Channel, immediate: true);
                synth.ProcessMidiMessage(voice.Channel, 0xC0, Math.Clamp(voice.Note.Program, 0, 127), 0);
                synth.ProcessMidiMessage(voice.Channel, 0xB0, 101, 0);
                synth.ProcessMidiMessage(voice.Channel, 0xB0, 100, 0);
                synth.ProcessMidiMessage(voice.Channel, 0xB0, 6, BendRange);
                UpdatePitch(voice, position);
                _active.Add(voice);
            }
            // Drum presets play their own decay and handle closed/open hi-hat muting.
            synth.NoteOn(voice.Channel, (int)voice.Note.Pitch, 88);
        }

        Array.Clear(_block);
        foreach (var synth in _synths)
        {
            if (synth.ActiveVoiceCount == 0)
                continue;

            synth.Render(_left, _right);
            var gain = .5f / _framesPerSample;
            for (var i = 0; i < _left.Length; i++)
                _block[i / _framesPerSample] += (_left[i] + _right[i]) * gain;
        }
        _blockOffset = 0;
    }

    private void UpdatePitch(Voice voice, double position)
    {
        var progress = Math.Clamp((position - voice.CurveStart) / (voice.CurveEnd - voice.CurveStart), 0, 1);
        var bend = voice.Note.PitchCurve?.At(progress) ?? 0;
        var wheel = Math.Clamp((int)Math.Round(8192 + 8192 * bend / BendRange), 0, 16383);
        _synths[voice.Synth].ProcessMidiMessage(voice.Channel, 0xE0, wheel & 127, wheel >> 7);
    }
}
