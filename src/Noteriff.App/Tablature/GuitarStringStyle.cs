using Avalonia.Media;

namespace Noteriff.App.Tablature;

internal static class GuitarStringStyle
{
    private static readonly Pen[] Strings =
    [
        new(Brush.Parse("#647589"), 1.3),
        new(Brush.Parse("#718196"), 1.65),
        new(Brush.Parse("#7D8DA0"), 1.9),
        new(Brush.Parse("#8F8578"), 2.5),
        new(Brush.Parse("#9C907D"), 3.2),
        new(Brush.Parse("#AC9D86"), 4.0)
    ];

    private static readonly Pen[] TablatureStrings = Strings.Select(pen => new Pen(pen.Brush, pen.Thickness + 0.35)).ToArray();
    private static readonly IBrush MutedStroke = Brush.Parse("#7D3441");
    private static readonly Pen[] MutedStrings = Strings.Select(pen => new Pen(MutedStroke, pen.Thickness)).ToArray();

    internal static IBrush CrossBrush { get; } = Brush.Parse("#BE5A6B");
    internal static Pen PenFor(int stringNumber, bool muted = false) => (muted ? MutedStrings : Strings)[stringNumber - 1];
    internal static Pen TablaturePenFor(int stringNumber) => TablatureStrings[stringNumber - 1];
}
