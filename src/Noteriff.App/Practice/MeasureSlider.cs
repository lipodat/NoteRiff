using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Noteriff.App.Practice;

public sealed class MeasureSlider : Slider
{
    private IPointer? _pointer;
    private double _grabOffset;

    public MeasureSlider()
    {
        AddHandler(PointerPressedEvent, StartSeek, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, MoveSeek, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, ReleaseSeek, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(Slider);
    internal bool IsSeeking => _pointer is not null;
    internal event Action? SeekCompleted;

    private void StartSeek(object? sender, PointerPressedEventArgs e)
    {
        if (IsSeeking || Maximum <= Minimum || Track is not { } track ||
            (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
            return;

        var thumbWidth = track.Thumb?.Bounds.Width ?? 0;
        var center = thumbWidth / 2 + (Value - Minimum) / (Maximum - Minimum) * (track.Bounds.Width - thumbWidth);
        var distance = e.GetPosition(track).X - center;
        _grabOffset = Math.Abs(distance) <= thumbWidth / 2 ? distance : 0;
        _pointer = e.Pointer;
        Focus();
        e.Pointer.Capture(this);
        MoveSeek(sender, e);
        e.Handled = true;
    }

    private void MoveSeek(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _pointer || Track is not { } track)
            return;

        var thumbWidth = track.Thumb?.Bounds.Width ?? 0;
        var length = track.Bounds.Width - thumbWidth;
        if (length > 0)
        {
            var fraction = Math.Clamp((e.GetPosition(track).X - _grabOffset - thumbWidth / 2) / length, 0, 1);
            SetCurrentValue(ValueProperty, Math.Round(Minimum + fraction * (Maximum - Minimum)));
        }
        e.Handled = true;
    }

    private void ReleaseSeek(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _pointer || (e.Pointer.Type != PointerType.Touch && e.InitialPressMouseButton != MouseButton.Left))
            return;

        MoveSeek(sender, e);
        CompleteSeek();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _pointer)
            CompleteSeek();
    }

    private void CompleteSeek()
    {
        _pointer = null;
        SeekCompleted?.Invoke();
    }
}
