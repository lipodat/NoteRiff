namespace Noteriff.Core.Music;

public static class StandardGuitarTuning
{
    private static readonly string[] StringLabels = ["e", "B", "G", "D", "A", "E"];
    internal static IReadOnlyList<int> OpenStringPitches { get; } = Array.AsReadOnly<int>([64, 59, 55, 50, 45, 40]);

    public static string StringLabel(int stringNumber) => StringLabels[stringNumber - 1];

    public static long MidiPitch(TabNote note) => (long)OpenStringPitches[note.StringNumber - 1] + note.Fret;

    public static string SoundingPitch(TabNote note) => NotePitch.NameFromMidi(MidiPitch(note));
}
