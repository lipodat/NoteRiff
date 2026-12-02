using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Noteriff.App.Practice;

internal sealed record PracticeAttemptKey(string SongId, int TrackIndex, int FirstMeasure, int LastMeasure,
    double StartBeat, string Tuning, double? SpeedPercent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int InputLatencyMs = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FollowRepeats = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int StringMask = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool SimplifiedTechniques = false);

internal sealed record PracticeAttempt(PracticeAttemptKey Key, DateTimeOffset RecordedAt, PracticePassResult Pass)
{
    public int Accepted => Pass.Measures.Sum(measure => measure.Accepted);
    public int Missed => Pass.Measures.Sum(measure => measure.Missed);
    public bool IsComparable => Pass.IsComplete && Accepted + Missed > 0 &&
        Pass.Measures.All(measure => measure.Interrupted == 0);
}

internal sealed class PracticeHistory(string directory)
{
    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noteriff", "History");

    internal PracticeAttempt? Record(PracticeAttemptKey key, PracticePassResult pass)
    {
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(key, AppJsonContext.Default.PracticeAttemptKey)));
        var group = Path.Combine(directory, hash);
        Directory.CreateDirectory(group);
        var attempt = new PracticeAttempt(key, DateTimeOffset.UtcNow, pass);
        var previous = attempt.IsComparable ? FindPrevious(group, attempt) : null;
        var file = Path.Combine(group, $"{attempt.RecordedAt.UtcTicks:D19}-{Guid.NewGuid():N}");
        var temporaryPath = file + ".tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, JsonSerializer.SerializeToUtf8Bytes(attempt, AppJsonContext.Default.PracticeAttempt));
            File.Move(temporaryPath, file + ".json");
        }
        finally
        {
            File.Delete(temporaryPath);
        }
        return previous;
    }

    private static PracticeAttempt? FindPrevious(string group, PracticeAttempt current)
    {
        foreach (var path in Directory.EnumerateFiles(group, "*.json").OrderDescending(StringComparer.Ordinal))
        {
            try
            {
                var previous = JsonSerializer.Deserialize(File.ReadAllBytes(path), AppJsonContext.Default.PracticeAttempt);
                if (previous?.Pass?.Measures is { Count: > 0 } && previous.Key == current.Key && previous.IsComparable &&
                    TargetsPerMeasure(previous.Pass).SequenceEqual(TargetsPerMeasure(current.Pass)))
                    return previous;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // A damaged entry leaves earlier attempts available.
            }
        }
        return null;
    }

    private static IEnumerable<(int Measure, int Targets)> TargetsPerMeasure(PracticePassResult pass) =>
        pass.Measures.Select(row => (row.Measure, row.Accepted + row.Missed));
}
