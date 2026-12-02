using System.Buffers.Binary;
using System.IO.Compression;
using AlphaTab.Exporter;
using AlphaTab.Importer;
using AlphaTab.Model;
using Noteriff.App.Library;
using Noteriff.App.Practice;

namespace Noteriff.App.Tests;

[Collection("Guitar Pro import")]
public sealed class SongLibraryTests
{
    [Fact]
    public void ReplacesOnlyTheChosenTabAndDeletesOnlyTheLibraryCopy()
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffLibraryTests");
        try
        {
            const string fileName = "Lesson.gp";
            var original = Path.Combine(directory.FullName, fileName);
            var storage = Path.Combine(directory.FullName, "Library");
            var library = new SongLibrary(storage);
            var firstBytes = ExportTab("3.1");
            var secondBytes = ExportTab("5.1");
            var thirdBytes = ExportTab("7.1");
            File.WriteAllBytes(original, firstBytes);
            var first = library.Add(firstBytes, fileName);
            var copy = library.Add(secondBytes, fileName);
            var target = library.List().Single(song => song.Id == first.SongId);
            var bookmark = new PracticeBookmark(target.Id, 0, 0, 0, 0, true);
            library.UpdatePractice(target.Id, _ => new(Bookmark: bookmark, Favorite: true, Clips: [new("Intro", bookmark)]));

            Assert.Throws<InvalidDataException>(() => library.Replace(target, [1, 2, 3], fileName));
            Assert.Equal(bookmark, library.ReadPractice(target.Id).Bookmark);
            Assert.Equal(2, library.List().Count);

            var updated = library.Replace(target, thirdBytes, fileName);
            Assert.True(updated.UpdatedExisting);
            Assert.True(library.FindDuplicate(thirdBytes)!.AlreadyInLibrary);
            Assert.Null(library.FindDuplicate(firstBytes));
            Assert.Equal(2, library.List().Count);
            var state = library.ReadPractice(updated.SongId!);
            Assert.True(state.Favorite);
            Assert.Null(state.Bookmark);
            Assert.Null(state.Clips);
            Assert.True(library.Delete(updated.SongId!));
            Assert.False(library.Delete(updated.SongId!));
            Assert.Equal(copy.SongId, Assert.Single(library.List()).Id);
            Assert.Equal(firstBytes, File.ReadAllBytes(original));
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        static byte[] ExportTab(string notes)
        {
            var score = ScoreLoader.LoadAlphaTex($"""\title "Lesson" \track "Lead" :4 {notes} 3.1 3.1 3.1""");
            var export = new Gp7Exporter().Export(score, new AlphaTab.Settings());
            return Enumerable.Range(0, (int)export.Length).Select(index => (byte)export[index]).ToArray();
        }
    }

    [Fact]
    public void KeepsResumeFavoritesAndClipsIndependentForDifferentFiles()
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffSongPractice");
        try
        {
            var first = new string('A', 64);
            var second = new string('B', 64);
            Directory.CreateDirectory(Path.Combine(directory.FullName, first));
            Directory.CreateDirectory(Path.Combine(directory.FullName, second));
            var library = new SongLibrary(directory.FullName);
            var bookmark = new PracticeBookmark(first, 1, 12, 3, 6, true, FollowRepeats: true, StringMask: 32);
            var clip = new PracticeClip("Verse", bookmark with { Beat = 10 });
            library.UpdatePractice(first, state => state with { Bookmark = bookmark, Favorite = true });
            library.UpdatePractice(first, state => state with { Clips = [clip] });
            library.UpdatePractice(second, state => state with { Bookmark = bookmark with { SongId = second, Beat = 2 } });

            var reopened = new SongLibrary(directory.FullName);
            var firstState = reopened.ReadPractice(first);
            Assert.Equal(bookmark, firstState.Bookmark);
            Assert.True(firstState.Favorite);
            Assert.Equal(clip, Assert.Single(firstState.Clips!));
            Assert.Equal(2, reopened.ReadPractice(second).Bookmark?.Beat);
            Assert.False(reopened.ReadPractice(second).Favorite);
            Assert.Null(reopened.ReadPractice("../missing").Bookmark);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(".gp")]
    [InlineData(".gpx")]
    public void ImportsModernScoresAndReopensTheCopyWithItsSections(string extension)
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffLibraryTests");
        try
        {
            var score = ScoreLoader.LoadAlphaTex("""\title "Section practice" \track "Lead" :4 3.1 5.1 7.1 8.1 | 3.1 5.1 7.1 8.1 \track "Rhythm" :1 (3.6 5.5) | (5.6 7.5)""");
            score.MasterBars[0].Section = new Section { Text = "Intro", Marker = "I" };
            score.MasterBars[1].Section = new Section { Marker = "B" };
            score.MasterBars[1].TempoAutomations.Add(new Automation { Value = 80, RatioPosition = 0 });
            var export = new Gp7Exporter().Export(score, new AlphaTab.Settings());
            var gp = Enumerable.Range(0, (int)export.Length).Select(index => (byte)export[index]).ToArray();
            var bytes = extension == ".gp" ? gp : WrapScoreAsGpx(gp);

            var first = new SongLibrary(directory.FullName).Add(bytes, "renamed.gp4");
            var reopened = new SongLibrary(directory.FullName);
            var entry = Assert.Single(reopened.List());
            var imported = reopened.Open(entry).Song;
            Assert.Equal(extension, first.Song.Extension);
            Assert.Equal(extension[1..].ToUpperInvariant(), entry.Format);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(directory.FullName, entry.Id, "score" + extension)));
            Assert.True(reopened.Add(bytes, "renamed again" + extension).AlreadyInLibrary);
            Assert.Equal("Section practice", imported.Title);
            Assert.Equal(2, imported.Tracks.Count);
            Assert.Equal(80, imported.Tracks[0].Tempo.BeatsPerMinuteAt(4));
            Assert.Collection(imported.Sections,
                intro => Assert.Equal(("Intro", 0, 0), (intro.Title, intro.FirstMeasure, intro.LastMeasure)),
                next => Assert.Equal(("B", 1, 1), (next.Title, next.FirstMeasure, next.LastMeasure)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static byte[] WrapScoreAsGpx(byte[] gp)
    {
        using var archive = new ZipArchive(new MemoryStream(gp), ZipArchiveMode.Read);
        using var score = archive.GetEntry("Content/score.gpif")!.Open();
        using var gpif = new MemoryStream();
        score.CopyTo(gpif);
        var xml = gpif.ToArray();

        // A BCFS header, one directory entry in sector 1, then the GPIF data from sector 2.
        const int sectorSize = 4096;
        var sectors = (xml.Length + sectorSize - 1) / sectorSize;
        var result = new byte[4 + (2 + sectors) * sectorSize];
        "BCFS"u8.CopyTo(result);
        var entry = result.AsSpan(4 + sectorSize, sectorSize);
        BinaryPrimitives.WriteInt32LittleEndian(entry, 2);
        "score.gpif"u8.CopyTo(entry[4..]);
        BinaryPrimitives.WriteInt32LittleEndian(entry[0x8c..], xml.Length);
        for (var i = 0; i < sectors; i++)
            BinaryPrimitives.WriteInt32LittleEndian(entry[(0x94 + i * 4)..], 2 + i);
        xml.CopyTo(result.AsSpan(4 + 2 * sectorSize));
        return result;
    }

    [Fact]
    public void ReopensLocalCopyWithoutOriginalAndDeduplicatesRenamedFiles()
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffLibraryTests");
        try
        {
            var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "repeated-note-and-tie.gp4");
            var original = Path.Combine(directory.FullName, "original.gp4");
            File.Copy(fixture, original);
            var bytes = File.ReadAllBytes(original);
            var storage = Path.Combine(directory.FullName, "Library");
            var first = new SongLibrary(storage).Add(bytes, "original.gp4");
            File.Delete(original);

            var reopened = new SongLibrary(storage);
            var entry = Assert.Single(reopened.List());
            var duplicate = reopened.Add(bytes, "renamed.gp4");
            Assert.False(first.AlreadyInLibrary);
            Assert.True(duplicate.AlreadyInLibrary);
            Assert.Equal(first.Song.Title, duplicate.Song.Title);
            Assert.Equal("original.gp4", entry.OriginalFileName);
            Assert.Equal("GP4", entry.Format);
            Assert.NotNull(entry.AddedAt);
            Assert.Equal(entry, Assert.Single(reopened.List()));
            Assert.Equal(first.Song.Tracks.Count, reopened.Open(entry).Song.Tracks.Count);
            Assert.Equal(first.Song.Tracks[0].Title, reopened.Open(entry).Song.Tracks[0].Title);
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(storage, entry.Id, "score.gp4")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void OlderEntriesShowTheSavedFormatsAndSortSameTitleVersionsByDate()
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffLibraryTests");
        try
        {
            var older = new string('A', 64);
            var newer = new string('B', 64);
            var addedAt = new DateTime(2025, 1, 2, 12, 0, 0, DateTimeKind.Utc);
            CreateOldEntry(newer, "gp3", addedAt.AddDays(1));
            CreateOldEntry(older, "gp5", addedAt);

            var entries = new SongLibrary(directory.FullName).List();
            Assert.Equal([older, newer], entries.Select(song => song.Id));
            Assert.Equal(["GP5", "GP3"], entries.Select(song => song.Format));
            Assert.Equal(new DateTimeOffset(addedAt), entries[0].AddedAt);
            Assert.All(entries, song => Assert.Null(song.OriginalFileName));

            void CreateOldEntry(string id, string extension, DateTime time)
            {
                var path = Directory.CreateDirectory(Path.Combine(directory.FullName, id)).FullName;
                File.WriteAllText(Path.Combine(path, "song.json"), $$"""{"Id":"{{id}}","Title":"Nothing Else Matters","Artist":"Metallica"}""");
                var score = Path.Combine(path, $"score.{extension}");
                File.WriteAllBytes(score, []);
                File.SetLastWriteTimeUtc(score, time);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("orion", true)]
    [InlineData("METALLICA", true)]
    [InlineData("metallica ori", true)]
    [InlineData("metallica master", false)]
    [InlineData(" ", true)]
    public void SearchesBothSongTitleAndArtist(string query, bool matches) =>
        Assert.Equal(matches, new LibrarySong("id", "Orion", "Metallica").Matches(query));
}
