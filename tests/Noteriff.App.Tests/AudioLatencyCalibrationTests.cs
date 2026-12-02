using Noteriff.App.Audio;

namespace Noteriff.App.Tests;

public sealed class AudioLatencyCalibrationTests
{
    [Theory]
    [InlineData(22050, 0)]
    [InlineData(48000, 73)]
    [InlineData(96000, 193)]
    public void RecoversTheDelayFromSeveralReturns(int rate, int milliseconds)
    {
        double[] starts = [10.17, 10.61, 11.09];
        var capture = new LatencyCapture(rate);
        var noise = new Random(11);
        for (var sample = 0; sample < 1.5 * rate; sample++)
        {
            var time = 10 + sample / (double)rate;
            var signal = starts.Sum(start => AudioLatencyCalibration.ProbeAt(time - start - milliseconds / 1000.0));
            capture.Add((float)(-.6 * signal + .012 * (2 * noise.NextDouble() - 1)), time);
        }

        Assert.InRange(Assert.IsType<int>(capture.FindDelay(starts)), Math.Max(0, milliseconds - 1), milliseconds + 1);
    }

    [Fact]
    public void DoesNotSuggestCompensationFromOneBurst()
    {
        const int rate = 22050;
        var capture = new LatencyCapture(rate);
        for (var sample = 0; sample < 1.5 * rate; sample++)
        {
            var time = sample / (double)rate;
            capture.Add(AudioLatencyCalibration.ProbeAt(time - .24), time);
        }

        Assert.Null(capture.FindDelay([.18, .61, 1.09]));
    }
}
