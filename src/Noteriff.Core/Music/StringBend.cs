namespace Noteriff.Core.Music;

public enum BendMotion
{
    Rise,
    RiseAndRelease,
    Other
}

public readonly record struct StringBend(double Semitones, BendMotion Motion);
