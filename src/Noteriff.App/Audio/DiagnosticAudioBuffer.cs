using NAudio.Wave;

namespace Noteriff.App.Audio;

internal sealed class DiagnosticAudioBuffer(int sampleRate, int seconds = 30)
{
    private readonly float[] _samples = new float[sampleRate * seconds];
    private int _next;
    private int _count;

    public void Add(float sample)
    {
        _samples[_next] = float.IsFinite(sample) ? sample : 0;
        _next = (_next + 1) % _samples.Length;
        _count = Math.Min(_samples.Length, _count + 1);
    }

    public void Clear() => _next = _count = 0;

    public void Save(string path)
    {
        if (_count == 0)
            return;

        var first = (_next - _count + _samples.Length) % _samples.Length;
        var beforeWrap = Math.Min(_count, _samples.Length - first);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new WaveFileWriter(temporary, WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1)))
            {
                writer.WriteSamples(_samples, first, beforeWrap);
                if (beforeWrap < _count)
                    writer.WriteSamples(_samples, 0, _count - beforeWrap);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
