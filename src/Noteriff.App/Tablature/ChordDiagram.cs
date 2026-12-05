using System.Globalization;
using static Noteriff.App.Localization.UiText;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Noteriff.Core.Music;

namespace Noteriff.App.Tablature;

public sealed class ChordDiagram : Control
{
    private const double Left = 30;
    private static readonly Pen FretLine = new(Brush.Parse("#46566A"));
    private static readonly Pen Nut = new(Brush.Parse("#B7C5D6"), 2);
    private static readonly IBrush Text = Brush.Parse("#B9C8D9");
    private static readonly IBrush FingerFill = Brush.Parse("#73E6BA");
    private static readonly IBrush UnclearVoice = Brush.Parse("#FFBD55");
    private static readonly Pen UpcomingFinger = new(Brush.Parse("#E5EDF6"), 1.2);
    public static IBrush IndexBrush { get; } = Brush.Parse("#FFBD55");
    public static IBrush MiddleBrush { get; } = Brush.Parse("#D99BFF");
    public static IBrush RingBrush { get; } = Brush.Parse("#6AC7FF");
    public static IBrush LittleBrush { get; } = Brush.Parse("#FF8B74");
    private ChordShape? _shape;
    private int _movingFingers;
    private int _clearVoices;
    private int _unclearVoices;

    public bool IsCompact { get; set; } = true;

    internal void ShowShape(ChordShape? shape, ChordShape? previous = null)
    {
        _shape = shape;
        _movingFingers = 0;
        _clearVoices = _unclearVoices = 0;
        if (shape is not null && previous is not null)
            for (var index = 0; index < shape.Strings.Count; index++)
                if (shape.Strings[index] is { Fret: > 0, Finger: not null } course && course != previous.Strings[index])
                    _movingFingers |= 1 << index;
        AutomationProperties.SetName(this, shape is null ? null : string.Join(", ", shape.Strings.Select((course, index) =>
            $"{TablatureTrack.StringCount - index}: {course.Fret?.ToString(CultureInfo.InvariantCulture) ?? "×"}" +
            (course.Fret is > 0 && course.Finger is { } finger ? $" · {FingerName(finger)}" : ""))));
        InvalidateVisual();
    }

    internal void ShowVoiceEvidence(int clear, int unclear)
    {
        if (clear == _clearVoices && unclear == _unclearVoices)
            return;
        _clearVoices = clear;
        _unclearVoices = unclear;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_shape is not { } shape || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var scale = Math.Min(Bounds.Width / 106, Bounds.Height / 36);
        var width = Bounds.Width / scale;
        var height = Bounds.Height / scale;
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale));

        var fretted = shape.Strings.Select((course, index) => (String: course, Index: index))
            .Where(entry => entry.String.Fret is > 0).ToArray();
        var firstFret = fretted.Length == 0 ? 1 : fretted.Min(entry => entry.String.Fret!.Value);
        if (firstFret <= 3 && shape.Strings.Any(course => course.Fret == 0))
            firstFret = 1;
        var lastFret = fretted.Length == 0 ? 4 : fretted.Max(entry => entry.String.Fret!.Value);
        var columns = Math.Max(4, lastFret - firstFret + 1);
        var fretWidth = (width - Left - 6) / columns;
        var top = Math.Min(17, height * .28);
        var stringSpacing = (height - top - Math.Min(8, height * .14)) / (shape.Strings.Count - 1);
        if (fretWidth <= 0 || stringSpacing <= 0)
            return;
        var bottom = top + (shape.Strings.Count - 1) * stringSpacing;
        var right = Left + columns * fretWidth;
        var fretLabelSpace = new Size(fretWidth * .9, top * .9);
        var stringLabelSpace = new Size(12, stringSpacing * .9);
        var firstFretLine = firstFret == 1 ? Nut : FretLine;
        double FretX(int fret) => Left + (fret - firstFret + .5) * fretWidth;
        double StringY(int index) => top + (shape.Strings.Count - 1 - index) * stringSpacing;

        for (var column = 0; column <= columns; column++)
        {
            var x = Left + column * fretWidth;
            if (column > 0 || IsCompact)
                context.DrawLine(column == 0 ? firstFretLine : FretLine, new Point(x, top), new Point(x, bottom));
            if (column < columns && (fretWidth >= 16 || column == 0 || column == columns - 1))
                DrawText(context, (firstFret + column).ToString(CultureInfo.InvariantCulture), x + fretWidth / 2,
                    top / 2, Text, 10, fretLabelSpace);
        }

        var crossPen = IsCompact ? null : new Pen(GuitarStringStyle.CrossBrush, Math.Min(1.35, 2 / scale), lineCap: PenLineCap.Round);
        for (var index = 0; index < shape.Strings.Count; index++)
        {
            var y = StringY(index);
            var stringNumber = shape.Strings.Count - index;
            var fret = shape.Strings[index].Fret;
            var stringPen = GuitarStringStyle.PenFor(stringNumber, muted: fret is null);
            if (IsCompact)
                context.DrawLine(stringPen, new Point(Left, y), new Point(right, y));
            else
            {
                var thickness = stringPen.Thickness * .72 / Math.Max(1, scale);
                var stroke = new Pen(stringPen.Brush, thickness, lineCap: PenLineCap.Round);
                context.DrawLine(stroke, new Point(Left + thickness / 2, y), new Point(right - thickness / 2, y));
            }
            if (fret == 0)
                DrawText(context, "○", 20, y, Text, 11, stringLabelSpace);
            else if (fret is null)
            {
                if (crossPen is null)
                    DrawText(context, "×", 20, y, GuitarStringStyle.CrossBrush, 11, stringLabelSpace);
                else
                {
                    var half = Math.Min(4.5, stringSpacing * .36);
                    context.DrawLine(crossPen, new Point(20 - half, y - half), new Point(20 + half, y + half));
                    context.DrawLine(crossPen, new Point(20 - half, y + half), new Point(20 + half, y - half));
                }
            }
            DrawText(context, stringNumber.ToString(CultureInfo.InvariantCulture), 7, y, Text, 9, stringLabelSpace);
            if ((_clearVoices & (1 << index)) != 0)
                DrawText(context, "✓", width - 5, y, FingerFill, 10, stringLabelSpace);
            else if ((_unclearVoices & (1 << index)) != 0)
                DrawText(context, "?", width - 5, y, UnclearVoice, 10, stringLabelSpace);
        }

        if (!IsCompact)
            context.DrawLine(firstFretLine, new Point(Left, top), new Point(Left, bottom));

        var radius = Math.Min(8, Math.Min(stringSpacing, fretWidth) * .43);
        foreach (var group in fretted.Where(entry => entry.String.Finger is > 0)
                     .GroupBy(entry => (entry.String.Fret, entry.String.Finger)))
        {
            var first = group.First().Index;
            var last = group.Last().Index;
            var fret = group.Key.Fret!.Value;
            if (first != last && shape.Strings.Skip(first + 1).Take(last - first - 1)
                    .All(course => course.Fret is null || course.Fret >= fret))
            {
                var x = FretX(fret);
                var barre = new Pen(FingerBrush(group.Key.Finger), radius * 2, lineCap: PenLineCap.Round);
                context.DrawLine(barre, new Point(x, StringY(first)), new Point(x, StringY(last)));
            }
        }

        foreach (var (course, index) in fretted)
        {
            var center = new Point(FretX(course.Fret!.Value), StringY(index));
            context.DrawEllipse(FingerBrush(course.Finger), (_movingFingers & (1 << index)) == 0 ? null : UpcomingFinger,
                center, radius, radius);
        }
    }

    internal static IBrush FingerBrush(int? finger) => finger switch
    {
        1 => IndexBrush,
        2 => MiddleBrush,
        3 => RingBrush,
        4 => LittleBrush,
        _ => FingerFill
    };
    internal static string FingerName(int finger) => finger switch
    {
        0 => T("Thumb"),
        1 => T("IndexFinger"),
        2 => T("MiddleFinger"),
        3 => T("RingFinger"),
        4 => T("LittleFinger"),
        _ => ""
    };

    private static void DrawText(DrawingContext context, string text, double x, double y, IBrush brush, double size, Size space)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);
        var scale = Math.Min(1, Math.Min(space.Width / formatted.Width, space.Height / formatted.Height));
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y));
        context.DrawText(formatted, new Point(-formatted.Width / 2, -formatted.Height / 2));
    }
}
