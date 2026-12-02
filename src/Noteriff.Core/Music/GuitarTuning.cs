namespace Noteriff.Core.Music;

public sealed class GuitarTuning
{
    private GuitarTuning(string id, string name, IReadOnlyList<int> pitches)
    {
        Id = id;
        Name = name;
        OpenPitches = Array.AsReadOnly(pitches.ToArray());
    }

    public string Id { get; }
    public string Name { get; }
    // Starting with string 1, the thinnest string.
    public IReadOnlyList<int> OpenPitches { get; }

    public static GuitarTuning Standard { get; } = new("standard", "E Standard", StandardGuitarTuning.OpenStringPitches);
    public static IReadOnlyList<GuitarTuning> Presets { get; } = Array.AsReadOnly<GuitarTuning>(
    [
        Standard,
        new("half-step-down", "E♭ Standard", [63, 58, 54, 49, 44, 39]),
        new("d-standard", "D Standard", [62, 57, 53, 48, 43, 38]),
        new("drop-d", "Drop D", [64, 59, 55, 50, 45, 38]),
        new("drop-c", "Drop C", [62, 57, 53, 48, 43, 36]),
        new("drop-b", "Drop B", [61, 56, 52, 47, 42, 35]),
        new("dadgad", "DADGAD", [62, 57, 55, 50, 45, 38]),
        new("open-g", "Open G", [62, 59, 55, 50, 43, 38]),
        new("open-d", "Open D", [62, 57, 54, 50, 45, 38])
    ]);

    public static GuitarTuning? Find(string? id) => Presets.FirstOrDefault(preset => preset.Id == id);

    public static string Format(IReadOnlyList<int> pitches) =>
        string.Join(" – ", pitches.Reverse().Select(pitch => NotePitch.NameFromMidi(pitch)));

    public static string PitchName(int midi) => NotePitch.NameFromMidi(midi);
}
