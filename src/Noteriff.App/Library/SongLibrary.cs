using System.Security.Cryptography;
using static Noteriff.App.Localization.UiText;
using System.Text.Json;
using System.Text.Json.Serialization;
using Noteriff.App.Import;
using Noteriff.App.Practice;

namespace Noteriff.App.Library;

internal sealed record LibrarySong(string Id, string Title, string Artist)
{
    public string? OriginalFileName { get; init; }
    public DateTimeOffset? AddedAt { get; init; }

    [JsonIgnore]
    public string Format { get; init; } = "";

    [JsonIgnore]
    public string ArtistLabel => string.IsNullOrWhiteSpace(Artist) ? T("Виконавець невідомий") : Artist;

    public bool Matches(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .All(term => Title.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                     Artist.Contains(term, StringComparison.CurrentCultureIgnoreCase));
}

internal sealed record LibrarySelection(GuitarProImportResult Song, bool AlreadyInLibrary = false, string? SongId = null,
    bool UpdatedExisting = false);
internal sealed record PracticeClip(string Name, PracticeBookmark Bookmark, string? TrackTitle = null)
{
    public override string ToString() => $"{Name} · {Bookmark.FirstMeasure + 1}–{Bookmark.LastMeasure + 1}";
}

internal sealed record SongPracticeState(PracticeBookmark? Bookmark = null, DateTimeOffset? LastPracticed = null,
    string? TrackTitle = null, bool Favorite = false, PracticeClip[]? Clips = null);

internal sealed class SongLibrary(string directory)
{
    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noteriff", "Library");

    private static readonly string[] ScoreFiles = GuitarProImporter.Extensions.Select(extension => "score" + extension).ToArray();
    private const string MetadataFile = "song.json";
    private const string PracticeFile = "practice.json";

    internal SongPracticeState ReadPractice(string id)
    {
        if (!ValidId(id))
            return new();
        try
        {
            var state = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(directory, id, PracticeFile)),
                AppJsonContext.Default.SongPracticeState);
            if (state is null)
                return new();
            return state with
            {
                Bookmark = PracticeBookmark.IsValid(state.Bookmark) && state.Bookmark!.SongId == id ? state.Bookmark : null,
                Clips = state.Clips?.Where(clip => clip is not null && !string.IsNullOrWhiteSpace(clip.Name) &&
                    PracticeBookmark.IsValid(clip.Bookmark) && clip.Bookmark.SongId == id).ToArray()
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    internal SongPracticeState UpdatePractice(string id, Func<SongPracticeState, SongPracticeState> change)
    {
        if (!ValidId(id))
            throw new ArgumentException("Invalid library song ID.", nameof(id));
        var state = change(ReadPractice(id));
        var path = Path.Combine(directory, id, PracticeFile);
        var staged = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            File.WriteAllText(staged, JsonSerializer.Serialize(state, AppJsonContext.Default.SongPracticeState));
            File.Move(staged, path, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
        return state;
    }

    private static bool ValidId(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigit);

    public IReadOnlyList<LibrarySong> List()
    {
        if (!Directory.Exists(directory))
            return [];

        return Directory.EnumerateDirectories(directory)
            .Select(path => Path.GetFileName(path))
            .Where(ValidId)
            .Select(ReadSong)
            .OfType<LibrarySong>()
            .OrderBy(song => song.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(song => song.Artist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(song => song.AddedAt)
            .ThenBy(song => song.Id, StringComparer.Ordinal)
            .ToArray();
    }

    public LibrarySelection Add(byte[] bytes, string fileName)
    {
        var id = Convert.ToHexString(SHA256.HashData(bytes));
        if (ReadSong(id) is { } existing)
            return Open(existing) with { AlreadyInLibrary = true };

        var result = GuitarProImporter.Read(bytes, Path.GetFileNameWithoutExtension(fileName));
        var song = new LibrarySong(id, result.Title, result.Artist)
        {
            OriginalFileName = Path.GetFileName(fileName),
            AddedAt = DateTimeOffset.UtcNow
        };
        Directory.CreateDirectory(directory);
        var staging = Path.Combine(directory, $".adding-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var stagedScore = Path.Combine(staging, "score" + result.Extension);
        try
        {
            File.WriteAllBytes(stagedScore, bytes);
            File.WriteAllText(Path.Combine(staging, MetadataFile), JsonSerializer.Serialize(song, AppJsonContext.Default.LibrarySong));
            try
            {
                Directory.Move(staging, Path.Combine(directory, id));
            }
            catch (IOException) when (ReadSong(id) is { } duplicate)
            {
                return Open(duplicate) with { AlreadyInLibrary = true };
            }
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                File.Delete(stagedScore);
                File.Delete(Path.Combine(staging, MetadataFile));
                Directory.Delete(staging);
            }
        }

        return new LibrarySelection(result, SongId: id);
    }

    internal LibrarySelection? FindDuplicate(byte[] bytes)
    {
        var id = Convert.ToHexString(SHA256.HashData(bytes));
        return ReadSong(id) is { } song ? Open(song) with { AlreadyInLibrary = true } : null;
    }

    internal LibrarySelection Replace(LibrarySong existing, byte[] bytes, string fileName)
    {
        if (!ValidId(existing.Id) || ReadSong(existing.Id) is null)
            throw new FileNotFoundException(T("Збережений файл табулатури відсутній."));

        var added = Add(bytes, fileName);
        if (added.AlreadyInLibrary)
            return added;

        try
        {
            if (ReadPractice(existing.Id).Favorite)
                UpdatePractice(added.SongId!, state => state with { Favorite = true });
            if (!Delete(existing.Id))
                throw new FileNotFoundException(T("Збережений файл табулатури відсутній."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Delete(added.SongId!);
            throw;
        }
        return added with { UpdatedExisting = true };
    }

    internal bool Delete(string id)
    {
        if (!ValidId(id))
            throw new ArgumentException("Invalid library song ID.", nameof(id));
        var root = Path.GetFullPath(directory);
        var path = Path.GetFullPath(Path.Combine(root, id));
        if (Directory.GetParent(path)?.FullName != Path.TrimEndingDirectorySeparator(root))
            throw new IOException("The song is outside the library.");
        if (!Directory.Exists(path))
            return false;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The song directory is a link.");
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (DirectoryNotFoundException) when (!Directory.Exists(path))
        {
            return false;
        }
        return true;
    }

    public LibrarySelection Open(LibrarySong song)
    {
        var score = FindScoreFile(Path.Combine(directory, song.Id))
            ?? throw new FileNotFoundException(T("Збережений файл табулатури відсутній."));
        return new LibrarySelection(GuitarProImporter.Read(File.ReadAllBytes(score), song.Title), SongId: song.Id);
    }

    private static string? FindScoreFile(string path) =>
        ScoreFiles.Select(file => Path.Combine(path, file)).FirstOrDefault(File.Exists);

    private LibrarySong? ReadSong(string id)
    {
        var path = Path.Combine(directory, id);
        if (FindScoreFile(path) is not { } score)
            return null;

        try
        {
            var song = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(path, MetadataFile)), AppJsonContext.Default.LibrarySong);
            if (song?.Id != id || string.IsNullOrWhiteSpace(song.Title) || song.Artist is null)
                return null;

            return song with
            {
                Format = Path.GetExtension(score)[1..].ToUpperInvariant(),
                AddedAt = song.AddedAt ?? File.GetLastWriteTimeUtc(score)
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
