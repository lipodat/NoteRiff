using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Noteriff.App.Practice;

public sealed class BendFeedbackPlot : Control
{
    private static readonly Pen Target = new(Brush.Parse("#A9B6C7"), 1.5, DashStyle.Dash);
    private static readonly Pen Heard = new(Brush.Parse("#73E6BA"), 2);
    private static readonly Pen ReleaseMarker = new(Brush.Parse("#64768B"), 1, DashStyle.Dot);
    private BendAttempt? _attempt;
    private int _samples;

    internal void ShowAttempt(BendAttempt? attempt)
    {
        if (ReferenceEquals(_attempt, attempt) && _samples == (attempt?.Heard.Count ?? 0))
            return;
        _attempt = attempt;
        _samples = attempt?.Heard.Count ?? 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_attempt is not { } attempt || Bounds.Width <= 8 || Bounds.Height <= 8)
            return;
        var target = attempt.Written;
        var heard = attempt.Heard;
        var limit = Math.Max(.5, target.Max(point => point.Semitones));
        var lowest = Math.Min(0, target.Min(point => point.Semitones)) - .25;
        var highest = Math.Max(limit, heard.Max(point => point.Semitones) ?? limit) + .25;
        Point PointAt(double progress, double offset) => new(4 + Math.Clamp(progress, 0, 1.25) / 1.25 * (Bounds.Width - 8),
            Bounds.Height - 4 - Math.Clamp((offset - lowest) / (highest - lowest), 0, 1) * (Bounds.Height - 8));

        for (var index = 1; index < target.Count; index++)
        {
            context.DrawLine(Target, PointAt(target[index - 1].Progress, target[index - 1].Semitones),
                PointAt(target[index].Progress, target[index].Semitones));
            if (target[index].Semitones < target[index - 1].Semitones &&
                (index == 1 || target[index - 1].Semitones >= target[index - 2].Semitones))
                context.DrawLine(ReleaseMarker, PointAt(target[index - 1].Progress, lowest),
                    PointAt(target[index - 1].Progress, target[index - 1].Semitones));
        }
        for (var index = 1; index < heard.Count; index++)
        {
            if (heard[index - 1].Semitones is double start && heard[index].Semitones is double end)
                context.DrawLine(Heard, PointAt(heard[index - 1].Progress, start), PointAt(heard[index].Progress, end));
        }
    }
}
