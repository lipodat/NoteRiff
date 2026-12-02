using System.Text.Json;
using System.Text.Json.Serialization;
using static Noteriff.App.Localization.UiText;
using Noteriff.App.Audio;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.App.Practice;

internal sealed record PracticePreferences
{
    public string Language { get; init; } = DefaultLanguage;
    internal static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noteriff", "settings.json");

    public bool NormalizeHalfStepDown { get; init; } = true;
    public string? TuningPresetId { get; init; }
    public string? AudioDeviceId { get; init; }
    public int AudioChannel { get; init; }
    public PitchSettings PitchSettings { get; init; } = new();
    public double CentsTolerance { get; init; } = 35;
    public bool RecordDiagnosticAudio { get; init; }
    public bool UseBasicPitch { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseAndroidBasicPitch { get; init; }
    internal bool BasicPitchEnabled => OperatingSystem.IsAndroid() ? UseAndroidBasicPitch ?? true :
        !OperatingSystem.IsIOS() && UseBasicPitch;
    public bool ShowTabNoteNames { get; init; }
    public bool HideChordHints { get; init; }
    public PracticeMix Mix { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? InputLatenciesMs { get; init; }

    internal const int MaximumInputLatencyMs = LatencyCapture.MaximumMilliseconds;

    public int InputLatencyMs(AudioInputDevice device, int channel) =>
        InputLatenciesMs?.TryGetValue(LatencyKey(device, channel), out var latency) == true
            ? Math.Clamp(latency, 0, MaximumInputLatencyMs) : 0;

    public PracticePreferences WithInputLatency(AudioInputDevice device, int channel, int latency)
    {
        var values = InputLatenciesMs is null
            ? new Dictionary<string, int>(StringComparer.Ordinal)
            : new Dictionary<string, int>(InputLatenciesMs, StringComparer.Ordinal);
        var key = LatencyKey(device, channel);
        if (latency <= 0)
            values.Remove(key);
        else
            values[key] = Math.Min(latency, MaximumInputLatencyMs);
        return this with { InputLatenciesMs = values.Count == 0 ? null : values };
    }

    private static string LatencyKey(AudioInputDevice device, int channel) =>
        FormattableString.Invariant($"{channel}:{device.Id}");

    public TablatureTrack? ResolveTrack(TablatureTrack source)
    {
        var preset = GuitarTuning.Find(TuningPresetId);
        var track = Normalize(source, preset);
        return preset is null ? track : track.InTuning(preset);
    }

    public IReadOnlyList<int> ResolveTunerPitches(TablatureTrack? source)
    {
        var preset = GuitarTuning.Find(TuningPresetId);
        return preset?.OpenPitches ?? (source is null ? GuitarTuning.Standard.OpenPitches : Normalize(source, null).OpenPitches);
    }

    private TablatureTrack Normalize(TablatureTrack source, GuitarTuning? preset) =>
        NormalizeHalfStepDown && (preset is null || preset == GuitarTuning.Standard)
            ? source.StandardizeHalfStepDown() : source;

    public AudioPracticeSetup ResolveAudio(IAudioInput input)
    {
        var device = AudioDeviceId is null
            ? input.GetDefaultDevice() ?? throw new AudioDeviceUnavailableException(T("У Windows немає аудіовходу за замовчуванням."))
            : input.GetDevices().FirstOrDefault(device => device.Id == AudioDeviceId)
                ?? throw new AudioDeviceUnavailableException(T("Збережений аудіовхід недоступний."));
        var format = input.GetFormat(device);
        var channel = AudioChannel >= 0 && AudioChannel < format.ChannelCount ? AudioChannel : 0;
        return new AudioPracticeSetup(device, channel, PitchSettings, CentsTolerance, InputLatencyMs(device, channel),
            RecordDiagnosticAudio, BasicPitchEnabled);
    }

    public static PracticePreferences Load(string path)
    {
        try
        {
            var settings = JsonSerializer.Deserialize(File.ReadAllText(path), AppJsonContext.Default.PracticePreferences);
            if (settings?.PitchSettings is { NoiseGateDbfs: >= -90 and <= -15, MinimumConfidence: >= 0.6 and <= 0.99 } &&
                settings.CentsTolerance is >= 10 and <= 49)
            {
                return settings with { Mix = settings.Mix ?? new PracticeMix() };
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // A missing or unreadable preferences file leaves the defaults available.
        }

        return new PracticePreferences();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, AppJsonContext.Default.PracticePreferences));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}

internal sealed class AudioDeviceUnavailableException(string message) : InvalidOperationException(message);
