using System.Text.Json.Serialization;
using Noteriff.App.Library;
using Noteriff.App.Practice;

namespace Noteriff.App;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(LibrarySong))]
[JsonSerializable(typeof(SongPracticeState))]
[JsonSerializable(typeof(PracticeBookmark))]
[JsonSerializable(typeof(PracticePreferences))]
[JsonSerializable(typeof(PracticeAttemptKey))]
[JsonSerializable(typeof(PracticeAttempt))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
