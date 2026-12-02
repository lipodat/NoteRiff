using System.Globalization;
using static Noteriff.App.Localization.UiText;
using Noteriff.Core.Music;

namespace Noteriff.App.Tablature;

internal static class BendNotation
{
    public static string Symbol(StringBend bend) => bend.Motion switch
    {
        BendMotion.Rise => "↑" + Tones(bend),
        BendMotion.RiseAndRelease => "↑" + Tones(bend) + "↓",
        _ => "↕" + Tones(bend)
    };

    public static string Amount(StringBend bend) =>
        T(bend.Semitones == 2 ? "{0} тон" : "{0} тону", Tones(bend));

    internal static string Tones(StringBend bend) => bend.Semitones switch
    {
        0.5 => "¼",
        1 => "½",
        1.5 => "¾",
        3 => "1½",
        _ => (bend.Semitones / 2).ToString("0.##", CultureInfo.GetCultureInfo("uk-UA"))
    };
}
