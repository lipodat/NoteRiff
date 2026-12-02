using Avalonia.Media;

namespace Noteriff.App.Tablature;

internal static class GuitarStringStyle
{
    private static readonly Pen[] Strings =
    [
        new(Brush.Parse("#647589"), 0.9),
        new(Brush.Parse("#718196"), 1.15),
        new(Brush.Parse("#7D8DA0"), 1.5),
        new(Brush.Parse("#8F8578"), 2.1),
        new(Brush.Parse("#9C907D"), 2.8),
        new(Brush.Parse("#AC9D86"), 3.6)
    ];

    private static readonly IBrush MutedStroke = Brush.Parse("#7D3441");
    private static readonly Pen[] MutedStrings = Strings.Select(pen => new Pen(MutedStroke, pen.Thickness)).ToArray();

    internal static IBrush CrossBrush { get; } = Brush.Parse("#BE5A6B");
    internal static Pen PenFor(int stringNumber, bool muted = false) => (muted ? MutedStrings : Strings)[stringNumber - 1];
}
