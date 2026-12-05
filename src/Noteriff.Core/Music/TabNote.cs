namespace Noteriff.Core.Music;

public enum SlideDirection { None, Up, Down, Unspecified }
public enum StrokeMark { None, Up, Down, ArpeggioUp, ArpeggioDown }
public enum HarmonicArticulation { Natural, Artificial, Pinch }

[Flags]
public enum NoteArticulation { None = 0, Vibrato = 1, Ghost = 2, Staccato = 4, Accent = 8, HeavyAccent = 16 }

public readonly record struct TabNote(double Beat, int StringNumber, int Fret, double Duration)
{
    public string? UnsupportedTechnique { get; init; }
    public bool IsDead { get; init; }
    public bool IsPalmMuted { get; init; }
    public bool IsLetRing { get; init; }
    public bool IsGraceNote { get; init; }
    public int? LeftHandFinger { get; init; }
    public int? NaturalHarmonicMidi { get; init; }
    public HarmonicArticulation? HarmonicArticulation { get; init; }
    public int? WrittenHarmonicMidi { get; init; }
    public bool IsHarmonic { get; init; }
    public bool IsUnsupportedHarmonic { get; init; }
    public bool IsUnsupportedBend { get; init; }
    public StringBend? Bend { get; init; }
    public IReadOnlyList<double>? BendContour { get; init; }
    public IReadOnlyList<(double Progress, double Semitones)>? BendPlayback { get; init; }
    public SlideDirection SlideIn { get; init; }
    public SlideDirection SlideOut { get; init; }
    public int? SlideInterval { get; init; }
    public bool IsLegatoSlide { get; init; }
    public NoteArticulation Articulation { get; init; }
    public StrokeMark Stroke { get; init; }
    public LegatoLink? Legato { get; init; }
    public bool IsTieContinuation { get; init; }
    public bool IsPracticeAttack => !IsTieContinuation && !IsGraceNote;
    public int? SourceId { get; init; }
    public int? TieOriginId { get; init; }
}
