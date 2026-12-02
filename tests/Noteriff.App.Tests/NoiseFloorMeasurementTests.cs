using Noteriff.App.Audio;
using Noteriff.Core.Audio;

namespace Noteriff.App.Tests;

public sealed class NoiseFloorMeasurementTests
{
    [Fact]
    public void IgnoresOldFramesAndIsolatedSpikes()
    {
        var measurement = new NoiseFloorMeasurement(10);
        Assert.Null(measurement.Observe(Frame(1, 9.99, -12)));
        for (var i = 0; i < 20; i++)
            Assert.Null(measurement.Observe(Frame(i + 2, 10 + i / 10.0, i == 10 ? -15 : -67)));

        var measured = measurement.Observe(Frame(22, 12, -66));
        Assert.Equal(-67, measured);
        Assert.Equal(-57, NoiseFloorMeasurement.SuggestedGate(measured!.Value));
        Assert.Equal(-90, NoiseFloorMeasurement.SuggestedGate(-100));
    }

    [Fact]
    public void StartsOverAfterDroppedObservations()
    {
        var measurement = new NoiseFloorMeasurement(1);
        Assert.Null(measurement.Observe(Frame(1, 1, -55)));
        Assert.Null(measurement.Observe(Frame(2, 2, -55)));
        Assert.Null(measurement.Observe(Frame(5, 3, -70)));
        Assert.Null(measurement.Observe(Frame(6, 4, -70)));
        Assert.Equal(-70, measurement.Observe(Frame(7, 5, -70)));
        Assert.True(measurement.IsExpired(6));
    }

    private static AudioObservation Frame(long sequence, double timestamp, double level) =>
        new(sequence, new AudioAnalysisFrame(level, null), timestamp, 0);
}
