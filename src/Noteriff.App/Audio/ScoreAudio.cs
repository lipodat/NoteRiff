using Noteriff.App.Tablature;
using Noteriff.Core.Music;

namespace Noteriff.App.Audio;

internal readonly record struct ScoreAudioNote(double Beat, double Duration, long Pitch, int Program = 24, bool Percussion = false,
    ScorePitchCurve? PitchCurve = null);

internal sealed record ScoreAudioPart(int PracticeTrackIndex, IReadOnlyList<ScoreAudioNote> Notes);

internal sealed record PracticeMix(int Click = 100, int Part = 100, int Backing = 45)
{
    public float ClickGain => Math.Clamp(Click, 0, 100) / 100f;
    public float PartGain => Math.Clamp(Part, 0, 100) / 100f;
    public float BackingGain => Math.Clamp(Backing, 0, 100) / 100f;
}

internal sealed class ScorePitchCurve(Func<double, double> offsetAt)
{
    public static ScorePitchCurve? Create(IReadOnlyList<(double Progress, double Semitones)>? bend,
        SlideDirection slideIn, SlideDirection slideOut, int? slideInterval)
    {
        var entry = slideIn switch { SlideDirection.Up => -2, SlideDirection.Down => 2, _ => 0 };
        var exit = slideInterval ?? (slideOut switch { SlideDirection.Up => 3, SlideDirection.Down => -3, _ => 0 });
        return bend is { Count: > 0 } || entry != 0 || exit != 0
            ? new ScorePitchCurve(progress => BendAt(bend, progress) +
                entry * Math.Max(0, 1 - progress / .25) + exit * Math.Max(0, (progress - .65) / .35))
            : null;
    }

    public double At(double progress) => offsetAt(progress);

    private static double BendAt(IReadOnlyList<(double Progress, double Semitones)>? bend, double progress)
    {
        if (bend is not { Count: > 0 })
            return 0;

        var previous = bend[0];
        for (var i = 1; i < bend.Count; i++)
        {
            var point = bend[i];
            if (progress < point.Progress)
            {
                var fraction = Math.Max(0, (progress - previous.Progress) / (point.Progress - previous.Progress));
                return previous.Semitones + fraction * (point.Semitones - previous.Semitones);
            }
            previous = point;
        }
        return previous.Semitones;
    }
}

internal static class ScoreAudio
{
    public static IEnumerable<ScoreAudioNote> SelectedNotes(TablatureTrack track, int program) =>
        JoinLegatoSlides(TablatureLayout.MergeTiedNotes(track.Notes, out _)
            .Where(note => !note.IsDead && !note.IsTieContinuation)
            .Select(note => (SelectedNote(track, note, program), note.StringNumber, note.IsLegatoSlide ? note.SlideInterval : null)));

    public static ScoreAudioNote SelectedNote(TablatureTrack track, TabNote note, int program)
    {
        var bend = note.BendPlayback;
        if (bend is null && note.Bend is { } simple)
        {
            bend = simple.Motion switch
            {
                BendMotion.RiseAndRelease => [(0, 0), (.5, simple.Semitones), (1, 0)],
                BendMotion.Other when note.BendContour is { Count: > 1 } contour =>
                    contour.Select((value, index) => (index / (double)(contour.Count - 1), value)).ToArray(),
                _ => [(0, 0), (.8, simple.Semitones)]
            };
        }
        return new ScoreAudioNote(note.Beat, note.Duration, track.MidiPitch(note), program,
            PitchCurve: ScorePitchCurve.Create(bend, note.SlideIn, note.SlideOut, note.SlideInterval));
    }

    public static IEnumerable<ScoreAudioNote> JoinLegatoSlides(IEnumerable<(ScoreAudioNote Note, int String, int? SlideInterval)> notes)
    {
        foreach (var group in notes.GroupBy(note => note.String))
        {
            ScoreAudioNote? next = null;
            foreach (var (note, _, interval) in group.OrderByDescending(item => item.Note.Beat))
            {
                if (interval is int offset && next is { } destination && destination.Pitch == note.Pitch + offset &&
                    destination.Beat > note.Beat && Math.Abs(destination.Beat - (note.Beat + note.Duration)) < 1e-6)
                {
                    var duration = destination.Beat + destination.Duration - note.Beat;
                    var transition = (destination.Beat - note.Beat) / duration;
                    next = note with
                    {
                        Duration = duration,
                        PitchCurve = new ScorePitchCurve(progress => progress < transition
                            ? note.PitchCurve?.At(progress / transition) ?? 0
                            : offset + (destination.PitchCurve?.At((progress - transition) / (1 - transition)) ?? 0))
                    };
                }
                else
                {
                    if (next is { } previous)
                        yield return previous;
                    next = note;
                }
            }
            if (next is { } first)
                yield return first;
        }
    }
}
