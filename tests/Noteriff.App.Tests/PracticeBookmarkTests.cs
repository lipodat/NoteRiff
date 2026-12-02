using Noteriff.App.Practice;

namespace Noteriff.App.Tests;

public sealed class PracticeBookmarkTests
{
    [Fact]
    public void ReopensTheLatestPositionAndLoopFromDisk()
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffBookmarkTests");
        try
        {
            var path = Path.Combine(directory.FullName, "resume.json");
            Assert.Null(PracticeBookmark.Load(path));

            var first = new PracticeBookmark(new string('A', 64), 0, 0, 0, 8, false);
            File.WriteAllText(path, $$"""{"SongId":"{{first.SongId}}","TrackIndex":0,"Beat":0,"FirstMeasure":0,"LastMeasure":8,"LoopEnabled":false}""");
            Assert.Equal(first, PracticeBookmark.Load(path));
            var latest = first with
            {
                TrackIndex = 2, Beat = 23.5, FirstMeasure = 4, LastMeasure = 7, LoopEnabled = true, FollowRepeats = true,
                StringMask = 16, SimplifiedTechniques = true
            };
            latest.Save(path);

            Assert.Equal(latest, PracticeBookmark.Load(path));
            Assert.Single(directory.GetFiles());

            (latest with { SongId = ".." }).Save(path);
            Assert.Null(PracticeBookmark.Load(path));
            File.WriteAllText(path, "{");
            Assert.Null(PracticeBookmark.Load(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
