namespace Noteriff.Core.Music;

internal static class NotePitch
{
    private static readonly string[] PitchClasses =
        ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];

    public static string NameFromMidi(long midiPitch) => $"{PitchClasses[midiPitch % 12]}{midiPitch / 12 - 1}";
}
