using Noteriff.App.Practice;

namespace Noteriff.App.Tests;

public sealed class PracticeHistoryTests
{
    [Fact]
    public void ComparesOnlyCompletePassesUnderTheSameConditions()
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffHistoryTests");
        try
        {
            var key = new PracticeAttemptKey("song", 1, 3, 4, 12, "64,59,55,50,45,40", 60);
            var previous = new PracticePassResult(1, true, [new(3, 1, 2, 0, 0), new(4, 2, 0, 0, 0)]);
            Assert.Null(new PracticeHistory(directory.FullName).Record(key, previous));
            var history = new PracticeHistory(directory.FullName);
            Assert.Null(history.Record(key with { SpeedPercent = 100 }, previous));
            Assert.Null(history.Record(key with { SpeedPercent = null }, previous));
            Assert.Null(history.Record(key with { InputLatencyMs = 30 }, previous));
            Assert.Null(history.Record(key with { FollowRepeats = true }, previous));
            Assert.Null(history.Record(key with { StringMask = 16 }, previous));
            Assert.Null(history.Record(key with { Tuning = "64,59,55,50,45,38" }, previous));
            Assert.Null(history.Record(key, previous with { IsComplete = false }));
            Assert.Null(history.Record(key, previous with { Measures = [new(3, 1, 2, 0, 1)] }));
            Assert.Null(history.Record(key, previous with { Measures = [new(3, 5, 0, 0, 0)] }));

            var latest = previous with { Measures = [new(3, 3, 0, 0, 0), new(4, 2, 0, 0, 0)] };
            var comparison = Assert.IsType<PracticeAttempt>(history.Record(key, latest));
            Assert.Equal(3, comparison.Accepted);
            Assert.Equal(2, comparison.Missed);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
