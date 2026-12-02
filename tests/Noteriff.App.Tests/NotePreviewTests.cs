using Noteriff.App.Audio;
using Noteriff.Core.Music;

namespace Noteriff.App.Tests;

public sealed class NotePreviewTests
{
    [Fact]
    public void RangeFollowsTempoAndKeepsTiesAndRestsBetweenItsBoundaries()
    {
        const int rate = 48_000;
        var track = new TablatureTrack("Range", [0, 4, 8, 12], [64, 59, 55, 50, 45, 40],
            [new(0, 6, 0, 1), new(4.5, 5, 0, .5) { SourceId = 1 },
                new(5, 5, 0, 1) { IsTieContinuation = true, TieOriginId = 1 },
                new(7, 6, 3, 1), new(8, 6, 0, 1)],
            new TempoMap(120, [new(6, 60)]));
        var source = NotePreview.ForBeats(rate, track, track.MeasureBoundary(1), track.MeasureBoundary(2), 50);
        var samples = new float[6 * rate + 1];
        Assert.Equal(6 * rate, source.Read(samples.AsSpan()));
        Assert.Equal(0, source.Read(samples.AsSpan()));
        Assert.DoesNotContain(samples.AsSpan(0, rate / 2).ToArray(), value => value != 0);
        Assert.Contains(samples.AsSpan(rate, rate / 10).ToArray(), value => Math.Abs(value) > .005);
        Assert.DoesNotContain(samples.AsSpan(3 * rate, rate).ToArray(), value => value != 0);
        Assert.Contains(samples.AsSpan(4 * rate, rate / 10).ToArray(), value => Math.Abs(value) > .005);
    }

    [Fact]
    public void PlaysFromTheCursorInsideAMeasureThroughTheLastNote()
    {
        const int rate = 48_000;
        var track = new TablatureTrack("From cursor", 1,
            [new(0, 6, 0, 1), new(1, 5, 2, .5), new(3, 4, 2, 1)]);
        var start = track.Notes[1].Beat;
        var end = track.MeasureBoundary(track.MeasureCount);
        var source = NotePreview.ForBeats(rate, track, start, end, 100);
        var samples = new float[2 * rate];
        var first = source.Read(samples.AsSpan(0, 731));
        var rest = source.Read(samples.AsSpan(first));
        Assert.Equal((int)((track.Tempo.SecondsAt(end) - track.Tempo.SecondsAt(start)) * rate), first + rest);
        Assert.Equal(0, source.Read(samples.AsSpan()));
        Assert.Contains(samples.AsSpan(0, rate / 10).ToArray(), sample => Math.Abs(sample) > .005);
        Assert.Contains(samples.AsSpan(rate, rate / 10).ToArray(), sample => Math.Abs(sample) > .005);

        var singleRead = new float[first + rest];
        NotePreview.ForBeats(rate, track, start, end, 100).Read(singleRead.AsSpan());
        Assert.True(singleRead.AsSpan().SequenceEqual(samples.AsSpan(0, first + rest)));
    }
}
