using Noteriff.App.Audio;
using Noteriff.App.Practice;
using Noteriff.Core.Audio;

namespace Noteriff.App.Tests;

public sealed class PracticeSessionLogTests
{
    [Fact]
    public async Task PreservesThePreviousSessionAndReplacesOlderLogs()
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffLogTests");
        try
        {
            var setup = new AudioPracticeSetup(new AudioInputDevice("test", "Test"), 0, new PitchSettings(), 35);
            var latest = Path.Combine(directory.FullName, "practice.log");
            var previous = Path.Combine(directory.FullName, "practice.previous.log");
            File.WriteAllText(latest, "Log from an older build");
            await new PracticeSessionLog("Second practice", setup, 41).SaveAsync(directory.FullName);
            Assert.Equal("Log from an older build", File.ReadAllText(previous));
            Assert.Contains("Second practice | mode=tempo (41%)", File.ReadAllText(latest));

            await new PracticeSessionLog("Third practice", setup, null).SaveAsync(directory.FullName);
            Assert.Contains("Second practice", File.ReadAllText(previous));
            Assert.Contains("Third practice | mode=wait", File.ReadAllText(latest));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
