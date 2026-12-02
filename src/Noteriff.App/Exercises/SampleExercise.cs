using Noteriff.Core.Music;

namespace Noteriff.App.Exercises;

internal static class SampleExercise
{
    public static TablatureTrack Create() => new("RiffInEMinor", 6,
    [
        new(0, 6, 0, 0.5), new(0.5, 6, 0, 0.5), new(1, 6, 3, 0.5), new(1.5, 6, 5, 0.5),
        new(2, 5, 2, 1), new(3, 5, 5, 1),
        new(4, 4, 2, 1), new(5, 4, 5, 0.5), new(5.5, 3, 2, 0.5),
        new(6, 3, 4, 1), new(7, 4, 2, 1),
        new(8, 6, 0, 1), new(9, 6, 3, 0.5), new(9.5, 6, 5, 0.5),
        new(10, 5, 2, 1), new(11.5, 4, 2, 0.5),
        new(12, 3, 4, 1), new(13, 2, 3, 0.5), new(13.5, 2, 5, 0.5),
        new(14, 1, 3, 1), new(15, 2, 5, 1),
        new(16, 2, 3, 1), new(17, 3, 4, 1), new(18, 4, 5, 1),
        new(19, 4, 2, 1),
        new(20, 5, 5, 0.5), new(20.5, 5, 2, 0.5), new(21, 6, 3, 1),
        new(22, 6, 0, 2)
    ]);
}
