using NAudio.Wave;
using Noteriff.App.Audio;

namespace Noteriff.App.Tests;

public sealed class DiagnosticAudioBufferTests
{
    [Fact]
    public void WritesOnlyTheMostRecentContiguousSamplesInTimeOrder()
    {
        var path = Path.Combine(Path.GetTempPath(), $"noteriff-audio-{Guid.NewGuid():N}.wav");
        try
        {
            var buffer = new DiagnosticAudioBuffer(8000, seconds: 1);
            buffer.Add(.12f);
            buffer.Clear();
            for (var i = 0; i < 8100; i++)
                buffer.Add(i / 10000f);
            buffer.Save(path);
            using var wave = new WaveFileReader(path);
            Assert.Equal(8000, wave.SampleCount);
            var bytes = new byte[8000 * 4];
            Assert.Equal(bytes.Length, wave.Read(bytes, 0, bytes.Length));
            Assert.Equal(.01f, BitConverter.ToSingle(bytes, 0));
            Assert.Equal(.8099f, BitConverter.ToSingle(bytes, bytes.Length - 4));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
