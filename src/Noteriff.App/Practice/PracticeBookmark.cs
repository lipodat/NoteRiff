using System.Text.Json;
using Noteriff.Core.Music;

namespace Noteriff.App.Practice;

internal sealed record PracticeBookmark(string SongId, int TrackIndex, double Beat,
    int FirstMeasure, int LastMeasure, bool LoopEnabled, bool FollowRepeats = false,
    int StringMask = TablatureTrack.AllStringsMask, bool SimplifiedTechniques = false)
{
    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noteriff", "resume.json");

    internal static bool IsValid(PracticeBookmark? bookmark) =>
        bookmark is { SongId.Length: 64, TrackIndex: >= 0, Beat: >= 0, FirstMeasure: >= 0 } &&
        bookmark.SongId.All(char.IsAsciiHexDigit) && double.IsFinite(bookmark.Beat) && bookmark.LastMeasure >= bookmark.FirstMeasure;

    internal static PracticeBookmark? Load(string path)
    {
        try
        {
            var bookmark = JsonSerializer.Deserialize(File.ReadAllText(path), AppJsonContext.Default.PracticeBookmark);
            return IsValid(bookmark)
                ? bookmark! with { StringMask = bookmark!.StringMask is >= 1 and <= TablatureTrack.AllStringsMask
                    ? bookmark.StringMask : TablatureTrack.AllStringsMask }
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, AppJsonContext.Default.PracticeBookmark));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
