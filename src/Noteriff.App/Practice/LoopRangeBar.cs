using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Noteriff.App.Practice;

public sealed class LoopRangeBar : Control
{
    private const double Inset = 22;
    private const double GripSize = 18;
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#7BE5B9"));
    private static readonly IBrush Label = new SolidColorBrush(Color.Parse("#10251E"));
    private static readonly Pen Rail = new(new SolidColorBrush(Color.Parse("#435363")), 2);
    private static readonly Pen Range = new(Accent, 2);
    private static readonly Cursor DragCursor = new(StandardCursorType.SizeWestEast);
    private int _first;
    private int _last;
    private int _lastMeasure;
    private IPointer? _pointer;
    private bool _draggingStart;
    private double _grabOffset;

    internal event Action<bool, int>? BoundaryDragged;

    internal void ShowRange(int first, int last, int measureCount)
    {
        _first = first;
        _last = last;
        _lastMeasure = measureCount - 1;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var center = Bounds.Height / 2;
        var first = MeasureX(_first);
        var last = MeasureX(_last);
        context.DrawLine(Rail, new Point(MeasureX(0), center), new Point(MeasureX(_lastMeasure), center));
        context.DrawLine(Range, new Point(first, center), new Point(last, center));
        DrawGrip(context, GripBounds(first, true), "A");
        DrawGrip(context, GripBounds(last, false), "B");
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (_pointer is not null || _lastMeasure <= 0 || (e.Pointer.Type != PointerType.Touch && !point.Properties.IsLeftButtonPressed))
            return;

        var hit = HitGrip(point.Position, e.Pointer.Type == PointerType.Touch ? 8 : 0);
        if (hit is null)
            return;

        _draggingStart = hit.Value;
        _grabOffset = point.Position.X - MeasureX(_draggingStart ? _first : _last);
        _pointer = e.Pointer;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        Cursor = _pointer is not null || HitGrip(point) is not null ? DragCursor : null;
        if (_pointer != e.Pointer)
            return;

        MoveBoundary(point.X);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer != e.Pointer || (e.Pointer.Type != PointerType.Touch && e.InitialPressMouseButton != MouseButton.Left))
            return;

        MoveBoundary(e.GetPosition(this).X);
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pointer == e.Pointer)
            _pointer = null;
    }

    private void MoveBoundary(double x)
    {
        var fraction = Math.Clamp((x - _grabOffset - Inset) / RailWidth, 0, 1);
        var measure = (int)Math.Round(fraction * _lastMeasure);
        measure = _draggingStart ? Math.Min(measure, _last) : Math.Max(measure, _first);
        if (measure != (_draggingStart ? _first : _last))
            BoundaryDragged?.Invoke(_draggingStart, measure);
    }

    private double RailWidth => Math.Max(1, Bounds.Width - 2 * Inset);
    private double MeasureX(int measure) => Inset + RailWidth * measure / Math.Max(1, _lastMeasure);
    private Rect GripBounds(double x, bool start) =>
        new(start ? x - GripSize - 1 : x + 1, (Bounds.Height - GripSize) / 2, GripSize, GripSize);

    private bool? HitGrip(Point point, double padding = 0)
    {
        var first = GripBounds(MeasureX(_first), true);
        var last = GripBounds(MeasureX(_last), false);
        var hitsFirst = first.Inflate(padding).Contains(point);
        var hitsLast = last.Inflate(padding).Contains(point);
        if (hitsFirst && hitsLast)
            return Math.Abs(point.X - first.Center.X) <= Math.Abs(point.X - last.Center.X);
        return hitsFirst ? true : hitsLast ? false : null;
    }

    private static void DrawGrip(DrawingContext context, Rect bounds, string label)
    {
        context.DrawRectangle(Accent, null, bounds, 4, 4);
        var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Label);
        context.DrawText(text, new Point(bounds.Center.X - text.Width / 2, bounds.Center.Y - text.Height / 2));
    }
}
