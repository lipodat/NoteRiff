using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Noteriff.Core.Music;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Tablature;

public sealed class TablatureView : Control
{
    internal const double LabelWidth = 64;
    private const double BaseScrollScale = 200;
    private const double DragThreshold = 4;
    private const float MinimumFretFontSize = 11;
    private const double FretLabelPadding = 6;
    private static readonly IBrush CanvasBrush = Brush.Parse("#10151B");
    private static readonly IBrush HeaderBrush = Brush.Parse("#151C24");
    private static readonly IBrush AlternateMeasure = Brush.Parse("#131A22");
    private static readonly IBrush LoopMeasureBrush = Brush.Parse("#213D37");
    private static readonly IBrush TextBrush = Brush.Parse("#E7EDF5");
    private static readonly IBrush FretOutline = Brush.Parse("#0E141A");
    private static readonly IBrush MutedBrush = Brush.Parse("#9CAABD");
    private static readonly IBrush PastBrush = Brush.Parse("#B8C5D3");
    private static readonly IBrush PastNoteBrush = Brush.Parse("#293747");
    private static readonly IBrush FretBrush = Brush.Parse("#40536B");
    private static readonly IBrush CurrentNoteBrush = Brush.Parse("#566F88");
    private static readonly IBrush AcceptedBrush = Brush.Parse("#246A51");
    private static readonly IBrush SkippedBrush = Brush.Parse("#8E3D4B");
    private static readonly IBrush AccentBrush = Brush.Parse("#73E6BA");
    private static readonly IBrush ActiveBand = Brush.Parse("#29394C");
    private static readonly IBrush PlayheadBrush = Brush.Parse("#BCD0E5");
    private static readonly IBrush TechniqueBadgeBrush = Brush.Parse("#243951");
    private static readonly IBrush PalmMuteBrush = Brush.Parse("#F5BE75");
    private static readonly IBrush LetRingBrush = Brush.Parse("#90C6ED");
    private static readonly Pen PalmMutePen = new(PalmMuteBrush, 1.5, DashStyle.Dash);
    private static readonly Pen LetRingPen = new(LetRingBrush, 1, DashStyle.Dash);
    private static readonly Pen BeatPen = new(Brush.Parse("#222D39"), 1);
    private static readonly Pen MeasurePen = new(Brush.Parse("#425162"), 1);
    private static readonly Pen PlayheadPen = new(PlayheadBrush, 1.5);
    private static readonly Pen CurrentNotePen = new(Brush.Parse("#DCE9F7"), 1.5);
    private static readonly Pen CurrentFingerNotePen = new(FretOutline, 1.5);
    private static readonly Pen TechniqueLinePen = new(TextBrush, 1.8, lineCap: PenLineCap.Round);
    private static readonly Pen PastTechniqueLinePen = new(PastBrush, 1.8, lineCap: PenLineCap.Round);
    private static readonly Typeface LabelTypeface = Typeface.Default;
    private static readonly Typeface StrongLabelTypeface = new(FontFamily.Default, weight: FontWeight.SemiBold);
    private static readonly Typeface FretTypeface = new(FontFamily.Default, weight: FontWeight.Bold);

    private TablatureTrack? _exercise;
    private readonly Dictionary<double, bool> _results = [];
    private TablatureLayout? _layout;
    private PracticeChordHints? _fingering;
    private readonly Dictionary<(string Text, float Size, bool Muted, bool DarkInk), (FormattedText Face, FormattedText Outline)> _fretLabels = [];
    private readonly Dictionary<(string Text, float Size, Typeface Typeface, IBrush Brush), FormattedText> _labels = [];
    private bool _showNoteNames;
    private (double Beat, string Text)[]? _noteNames;
    private int _activeIndex;
    private double _zoom = 1;
    private double? _seekBeat;
    private double? _tempoBeat;
    private Func<double, double>? _tempoClock;
    private TablatureMotion? _waitMotion;
    private bool _framePending;
    private double _lastAnimationFrame;
    private (int First, int Last)? _loopMeasures;
    private IPointer? _dragPointer;
    private double _dragStartX;
    private double _dragStartSeconds;

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    private double PixelsPerSecond => BaseScrollScale * _zoom;
    // Keep room for compact chord hints when the viewport is narrow.
    internal static double PlayheadOffset(double width) =>
        Math.Max(width / 3, Math.Min(LabelWidth + 84, width * .44));

    internal bool IsDragging { get; private set; }
    internal bool AllowSeeking { get; set; } = true;
    internal event Action<double>? SeekPreviewed;
    internal event Action<double>? SeekRequested;

    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    internal void SetShowNoteNames(bool enabled)
    {
        if (_showNoteNames == enabled)
            return;

        _showNoteNames = enabled;
        InvalidateVisual();
    }

    internal void SetFingeringHints(PracticeChordHints hints)
    {
        _fingering = hints;
        InvalidateVisual();
    }

    public void ShowNote(TablatureTrack exercise, int noteIndex, bool follow = false)
    {
        var changedExercise = !ReferenceEquals(_exercise, exercise);
        var targetBeat = exercise.Notes[noteIndex].Beat;
        var time = Now;
        var from = changedExercise ? 0 : VisibleSeconds(exercise, time);
        if (changedExercise)
        {
            _results.Clear();
            _layout = new TablatureLayout(exercise.Notes);
            _noteNames = null;
            _fretLabels.Clear();
            _labels.Clear();
            _tempoBeat = null;
            _tempoClock = null;
        }
        else if (noteIndex < _activeIndex)
        {
            foreach (var beat in _results.Keys.Where(beat => beat >= targetBeat).ToArray())
                _results.Remove(beat);
        }

        _exercise = exercise;
        _activeIndex = noteIndex;
        _seekBeat = null;
        var target = exercise.Tempo.SecondsAt(targetBeat);
        _waitMotion = follow && !changedExercise && _tempoBeat is null && target > from
            ? new TablatureMotion(from, target, time)
            : null;
        if (_waitMotion.HasValue)
            RequestFrame();
        InvalidateVisual();
    }

    internal void SetResult(double beat, bool accepted)
    {
        _results[beat] = accepted;
        InvalidateVisual();
    }

    internal void ClearResults()
    {
        _results.Clear();
        InvalidateVisual();
    }

    internal void ShowLoopMeasures((int First, int Last)? range)
    {
        _loopMeasures = range;
        InvalidateVisual();
    }

    public void SetZoom(double zoom)
    {
        _zoom = zoom;
        InvalidateVisual();
    }

    internal void PreviewBeat(double beat)
    {
        _waitMotion = null;
        _seekBeat = beat;
        InvalidateVisual();
    }

    internal void FollowTempo(Func<double, double> clock)
    {
        _tempoClock = clock;
        _waitMotion = null;
        _seekBeat = null;
        _tempoBeat = clock(Now);
        InvalidateVisual();
        RequestFrame();
    }

    internal void FreezeTempo(double beat)
    {
        _tempoClock = null;
        _seekBeat = null;
        _tempoBeat = beat;
        InvalidateVisual();
    }

    internal void HideTempoPosition()
    {
        _tempoClock = null;
        _tempoBeat = null;
        _seekBeat = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!AllowSeeking || _exercise is not { } track || _dragPointer is not null || (e.Pointer.Type != PointerType.Touch && !point.Properties.IsLeftButtonPressed) ||
            point.Position.X < LabelWidth)
        {
            return;
        }

        _dragPointer = e.Pointer;
        _dragStartX = point.Position.X;
        _dragStartSeconds = VisibleSeconds(track, Now);
        e.Pointer.Capture(this);
        e.PreventGestureRecognition();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer != _dragPointer)
            return;

        UpdateDrag(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _dragPointer || (e.Pointer.Type != PointerType.Touch && e.InitialPressMouseButton != MouseButton.Left))
            return;

        UpdateDrag(e.GetPosition(this).X);
        EndDrag();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _dragPointer)
            EndDrag();
    }

    private void UpdateDrag(double x)
    {
        var distance = x - _dragStartX;
        if (_exercise is not { } track || (!IsDragging && Math.Abs(distance) < DragThreshold))
            return;

        IsDragging = true;
        var beat = Math.Clamp(track.Tempo.BeatAt(_dragStartSeconds - distance / PixelsPerSecond),
            0, track.MeasureBoundary(track.MeasureCount));
        PreviewBeat(beat);
        SeekPreviewed?.Invoke(beat);
    }

    private void EndDrag()
    {
        _dragPointer = null;
        if (!IsDragging)
            return;

        IsDragging = false;
        if (_seekBeat is { } beat)
            SeekRequested?.Invoke(beat);
    }

    private double VisibleSeconds(TablatureTrack track, double time) =>
        _seekBeat is { } seek ? track.Tempo.SecondsAt(seek) :
        _tempoBeat is { } playback ? track.Tempo.SecondsAt(playback) :
        _waitMotion?.At(time) ?? track.Tempo.SecondsAt(track.Notes[_activeIndex].Beat);

    private void RequestFrame()
    {
        if (_framePending || TopLevel.GetTopLevel(this) is not { } topLevel)
            return;
        _framePending = true;
        topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan _)
    {
        _framePending = false;
        var time = Now;
        if (OperatingSystem.IsBrowser() && _tempoClock is not null && time - _lastAnimationFrame < .03)
        {
            RequestFrame();
            return;
        }
        _lastAnimationFrame = time;
        if (_tempoClock is { } clock)
            _tempoBeat = clock(time);
        if (_waitMotion is { } motion && motion.At(time) >= motion.To)
            _waitMotion = null;

        InvalidateVisual();
        if (_tempoClock is not null || _waitMotion.HasValue)
            RequestFrame();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_exercise is not { } track || _layout is not { } layout || Bounds.Width <= LabelWidth || Bounds.Height < 48)
            return;

        var width = Bounds.Width;
        var height = Bounds.Height;
        var topLevel = TopLevel.GetTopLevel(this);
        var scale = topLevel?.RenderScaling ?? 1;
        var localOrigin = topLevel is null ? default : this.TranslatePoint(default, topLevel) ?? default;
        var playheadX = TablatureMotion.SnapPixel(PlayheadOffset(width), scale);
        var seconds = VisibleSeconds(track, Now);
        var pixelsPerSecond = PixelsPerSecond;
        var firstBeat = track.Tempo.BeatAt(seconds + (LabelWidth - playheadX) / pixelsPerSecond);
        var activeBeat = track.Notes[_activeIndex].Beat;
        var compact = height < 245;
        var shortStaff = height < 120;
        var rulerHeight = shortStaff ? 18 : compact ? 24 : 36;
        var techniqueRowHeight = compact ? 11 : 15;
        var desktopStaff = OperatingSystem.IsWindows() && !compact;
        var (firstStringY, stringGap) = TablatureLayout.StringSpacing(height, shortStaff ? 28 : compact ? 62 : 94);
        var hasPalmMute = layout.PalmMuteSpans.Count > 0;
        var hasLetRing = layout.LetRingSpans.Count > 0;
        var techniqueY = rulerHeight + 8.0;
        if (desktopStaff)
            techniqueY = Math.Max(techniqueY, firstStringY - 24 - (_showNoteNames ? 12 : 0)
                - (hasPalmMute && hasLetRing ? techniqueRowHeight : 0));
        double BeatX(double beat) => playheadX + (track.Tempo.SecondsAt(beat) - seconds) * pixelsPerSecond;
        Rect NoteBodyAt(int index, double x, string label)
        {
            var durationWidth = BeatX(layout.DisplayEnd(index)) - x;
            // Give short notes room for the label wherever the string has space.
            var labelRoom = Math.Min(25, BeatX(layout.NextBeatOnString(index)) - x);
            var minimumWidth = GetFretText(label, MinimumFretFontSize).Face.Width + FretLabelPadding;
            return layout.NoteBody(index, x, Math.Max(durationWidth, labelRoom), firstStringY, stringGap, minimumWidth);
        }

        context.FillRectangle(CanvasBrush, new Rect(Bounds.Size));
        context.FillRectangle(HeaderBrush, new Rect(0, 0, width, rulerHeight));

        var activeStrings = 0;
        using (context.PushClip(new Rect(LabelWidth, 0, width - LabelWidth, height)))
        {
            var firstMeasure = track.MeasureAt(firstBeat);
            for (var measure = firstMeasure; measure < track.MeasureCount; measure++)
            {
                var start = track.MeasureBoundary(measure);
                var end = track.MeasureBoundary(measure + 1);
                var x = BeatX(start);
                if (x >= width)
                    break;

                var measureWidth = BeatX(end) - x;
                if (measure % 2 != 0)
                    context.FillRectangle(AlternateMeasure,
                        new Rect(x, rulerHeight, measureWidth, height - rulerHeight));
                var inLoop = _loopMeasures is { } range && measure >= range.First && measure <= range.Last;
                if (inLoop)
                    context.FillRectangle(LoopMeasureBrush, new Rect(x, 0, measureWidth, rulerHeight));

                for (var beat = start + 1; beat < end; beat++)
                {
                    var subdivision = BeatX(beat);
                    if (subdivision > width)
                        break;
                    context.DrawLine(BeatPen, new Point(subdivision, rulerHeight), new Point(subdivision, height));
                }

                context.DrawLine(MeasurePen, new Point(x, 0), new Point(x, height));
                DrawText(context, $"{measure + 1:00}", x + 26, rulerHeight / 2, inLoop ? AccentBrush : MutedBrush, 13, LabelTypeface);
            }

            var endX = BeatX(track.MeasureBoundary(track.MeasureCount));
            context.DrawLine(MeasurePen, new Point(endX, 0), new Point(endX, height));

            for (var row = 0; row < TablatureTrack.StringCount; row++)
            {
                var y = firstStringY + row * stringGap;
                context.DrawLine(GuitarStringStyle.TablaturePenFor(row + 1), new Point(LabelWidth, y), new Point(width, y));
            }

            context.FillRectangle(ActiveBand, new Rect(playheadX - 2, rulerHeight, 4, height - rulerHeight));
            context.DrawLine(PlayheadPen, new Point(playheadX, rulerHeight - 3), new Point(playheadX, height));
            context.FillRectangle(PlayheadBrush, new Rect(playheadX - 8, rulerHeight - 4, 16, 4), 2);

            if (hasPalmMute)
                DrawTechniqueSpans(context, layout.PalmMuteSpans, BeatX, width, techniqueY,
                    "PM", 22, PalmMuteBrush, PalmMutePen, desktopStaff ? 12 : 10);
            if (hasLetRing)
                DrawTechniqueSpans(context, layout.LetRingSpans, BeatX, width, techniqueY + (hasPalmMute ? techniqueRowHeight : 0),
                    "let ring", 48, LetRingBrush, LetRingPen, repeatAtMeasures: track, firstVisibleBeat: firstBeat);

            if (_showNoteNames)
                DrawNoteNames(context, track, BeatX, firstBeat, width, firstStringY - (compact ? 12 : 16), activeBeat);

            var slides = new List<(Point Start, Point End, bool Legato, bool Muted)>();
            var foregroundNotes = new List<(int Index, string Label, Rect Body, Rect? Target)>();
            void DrawNoteAt(int index, string label, Rect body, Rect? target, bool active)
            {
                var note = layout.Notes[index];
                DrawNote(context, note, label, body, stringGap, active,
                    past: note.Beat < activeBeat || note.IsTieContinuation,
                    legatoJoinsOrigin: layout.JoinsLegatoOrigin(index), scale, localOrigin, target, slides);
            }

            for (var index = 0; index < layout.Notes.Count; index++)
            {
                var note = layout.Notes[index];
                var x = BeatX(note.Beat);
                if (x >= width)
                    break;
                var displayEnd = layout.DisplayEnd(index);
                var slideTargetIndex = layout.SlideTargetIndex(index);
                var slideTargetBeat = slideTargetIndex is int target ? layout.Notes[target].Beat : (double?)null;
                if (displayEnd <= firstBeat && !(slideTargetBeat > firstBeat))
                    continue;

                var active = note.Beat == activeBeat && note.IsPracticeAttack;
                if (active)
                    activeStrings |= 1 << (note.StringNumber - 1);
                var label = FretLabel(note);
                var body = NoteBodyAt(index, x, label);
                var targetBody = slideTargetIndex is int targetIndex
                    ? NoteBodyAt(targetIndex, BeatX(layout.Notes[targetIndex].Beat), FretLabel(layout.Notes[targetIndex]))
                    : (Rect?)null;
                if (body.Right <= LabelWidth && !(targetBody?.Right > LabelWidth))
                    continue;

                // Keep the active fret legible when extremely close attacks share screen space.
                if (active && body.Right > BeatX(layout.NextBeatOnString(index)))
                    foregroundNotes.Add((index, label, body, targetBody));
                else
                    DrawNoteAt(index, label, body, targetBody, active);
            }
            foreach (var (index, label, body, target) in foregroundNotes)
                DrawNoteAt(index, label, body, target, active: true);

            foreach (var (start, end, legato, muted) in slides)
            {
                context.DrawLine(muted ? PastTechniqueLinePen : TechniqueLinePen, start, end);
                if (legato)
                    DrawText(context, "⌒", (start.X + end.X) / 2, (start.Y + end.Y) / 2 - 8,
                        muted ? PastBrush : TextBrush, 10, LabelTypeface);
            }
        }

        context.DrawLine(MeasurePen, new Point(LabelWidth, 0), new Point(LabelWidth, height));
        DrawText(context, "TAB", LabelWidth / 2, rulerHeight / 2, MutedBrush, 13, StrongLabelTypeface);
        var compactLabelSize = (float)Math.Clamp(stringGap - 1, 7, 12);
        for (var row = 0; row < TablatureTrack.StringCount; row++)
        {
            var isActive = (activeStrings & (1 << row)) != 0;
            var y = firstStringY + row * stringGap;
            DrawText(context, (row + 1).ToString(CultureInfo.InvariantCulture), 17, y,
                isActive ? AccentBrush : MutedBrush, shortStaff ? compactLabelSize : 12, LabelTypeface);
            DrawText(context, DisplayAccidentals(track.StringLabel(row + 1)), 43, y,
                isActive ? AccentBrush : TextBrush, shortStaff ? compactLabelSize : compact ? 13 : 16, StrongLabelTypeface);
        }
    }

    private void DrawTechniqueSpans(DrawingContext context, IReadOnlyList<TechniqueSpan> spans,
        Func<double, double> beatX, double visibleRight, double y, string label, double labelWidth,
        IBrush brush, Pen pen, float labelSize = 10, TablatureTrack? repeatAtMeasures = null, double firstVisibleBeat = 0)
    {
        var nextLabelX = LabelWidth;
        foreach (var span in spans)
        {
            var start = beatX(span.Start);
            if (start >= visibleRight)
                break;
            var end = Math.Min(beatX(span.End), visibleRight);
            if (end <= LabelWidth)
                continue;

            var left = Math.Max(LabelWidth, start);
            context.DrawLine(pen, new Point(left, y + 5), new Point(end, y + 5));
            var measure = repeatAtMeasures is null ? 0
                : repeatAtMeasures.MeasureAt(Math.Max(span.Start, firstVisibleBeat)) + 1;
            for (var labelX = left; labelX < end;)
            {
                if (labelX >= nextLabelX)
                {
                    DrawText(context, label, labelX + labelWidth / 2 + 3, y - 1, brush, labelSize, StrongLabelTypeface);
                    nextLabelX = labelX + labelWidth + 8;
                }

                if (repeatAtMeasures is null || measure >= repeatAtMeasures.MeasureCount)
                    break;
                labelX = beatX(repeatAtMeasures.MeasureBoundary(measure++));
            }
        }
    }

    private void DrawNoteNames(DrawingContext context, TablatureTrack track, Func<double, double> beatX,
        double firstBeat, double width, double y, double activeBeat)
    {
        _noteNames ??= track.Notes.Where(note => note.IsPracticeAttack && !note.IsDead)
            .GroupBy(note => note.Beat)
            .Select(group => (group.Key, DisplayAccidentals(string.Join(" ", group.Select(track.SoundingPitch).Distinct())))).ToArray();

        var previousRight = LabelWidth;
        var activeX = beatX(activeBeat) + 4;
        foreach (var (beat, label) in _noteNames)
        {
            if (beat < firstBeat)
                continue;

            var x = beatX(beat) + 4;
            if (x >= width)
                break;
            if (x < previousRight)
                continue;

            var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                LabelTypeface, 11, beat == activeBeat ? AccentBrush : MutedBrush);
            var right = x + text.Width + 6;
            if (activeX >= LabelWidth && activeX < width && beat < activeBeat && right > activeX)
                continue;

            context.DrawText(text, new Point(x, y - text.Height / 2));
            previousRight = right;
        }
    }

    private static string FretLabel(TabNote note)
    {
        var label = note.IsDead ? "×" : note.Fret.ToString(CultureInfo.InvariantCulture);
        return note.NaturalHarmonicMidi is not null || note.IsUnsupportedHarmonic ? $"‹{label}›" : label;
    }

    private void DrawNote(DrawingContext context, TabNote note, string label, Rect body, double stringGap, bool active, bool past,
        bool legatoJoinsOrigin, double scale, Point localOrigin, Rect? slideTargetBody,
        List<(Point Start, Point End, bool Legato, bool Muted)> slides)
    {
        if (body.Height <= 0)
            return;

        var hasResult = _results.TryGetValue(note.Beat, out var accepted) && note.IsPracticeAttack && !note.IsUnsupportedHarmonic;
        var finger = hasResult ? null : _fingering?.FingerAt(note);
        var fill = hasResult ? (accepted ? AcceptedBrush : SkippedBrush)
            : finger is not null ? ChordDiagram.FingerBrush(finger)
            : active ? CurrentNoteBrush : past ? PastNoteBrush : FretBrush;
        var radius = Math.Min(body.Width, body.Height) / 2;
        context.FillRectangle(fill, body, (float)radius);
        var border = active ? (finger is not null ? CurrentFingerNotePen : CurrentNotePen) : null;
        if (border is not null && body.Width > border.Thickness && body.Height > border.Thickness)
        {
            var inset = border.Thickness / 2;
            context.DrawRectangle(null, border, body.Deflate(inset), radius - inset, radius - inset);
        }

        var muted = past && !active && !hasResult;
        var minimumTextWidth = GetFretText(label, MinimumFretFontSize).Face.Width;
        var showResultMark = hasResult && body.Height >= 10 &&
            body.Width >= Math.Max(42, minimumTextWidth + FretLabelPadding + 18);
        if (showResultMark)
            DrawText(context, accepted ? "✓" : "×", body.Right - 9, body.Center.Y,
                TextBrush, 11, FretTypeface);
        // Keep the number near the onset on long notes, and fit it inside short notes.
        var labelWidth = showResultMark ? body.Width - 18 : body.Width;
        if (note.Articulation.HasFlag(NoteArticulation.Ghost))
        {
            var ghostLabel = $"({label})";
            var ghostWidth = GetFretText(ghostLabel, MinimumFretFontSize).Face.Width;
            if (labelWidth >= ghostWidth + FretLabelPadding)
            {
                label = ghostLabel;
                minimumTextWidth = ghostWidth;
            }
        }
        var size = (float)Math.Floor(Math.Min(19, Math.Min(body.Height * 0.79,
            (labelWidth - FretLabelPadding / 2) * MinimumFretFontSize / minimumTextWidth)));
        var text = size >= 7 ? GetFretText(label, size, muted, finger is not null) : default;
        var labelHalfWidth = size >= 7 ? text.Face.Width / 2 : 0;
        var labelInset = Math.Max(16, labelHalfWidth + 3);
        var labelX = body.Left + Math.Min(labelWidth / 2, labelInset);
        if (size >= 7)
        {
            using var clip = context.PushClip(body);
            DrawFretLabel(context, text, labelX, body.Center.Y, finger is not null, scale, localOrigin);
        }

        if (note.Bend is { } bend)
            DrawBend(context, bend, note.BendContour, body, labelX + labelHalfWidth + 2,
                showResultMark ? body.Right - 18 : body.Right - 4, muted);
        if (note.Legato is { } legato && body.Width >= 10 && body.Height >= 9)
            DrawLegato(context, legato, body, stringGap, legatoJoinsOrigin, muted);
        if (slideTargetBody is { } target)
        {
            var direction = note.SlideInterval > 0 ? 1 : -1;
            // Stay near the rounded corners so the slash clears the fret numbers.
            var start = new Point(body.Right - Math.Min(6, body.Width / 4),
                body.Center.Y + direction * Math.Min(8, body.Height * .36));
            var end = new Point(target.Left + Math.Min(6, target.Width / 4),
                target.Center.Y - direction * Math.Min(8, target.Height * .36));
            if (end.X > start.X)
                slides.Add((start, end, note.IsLegatoSlide && target.Left - body.Right >= 8, muted));
        }
        DrawArticulation(context, note, body, radius, muted, hasSlideTarget: slideTargetBody.HasValue);
    }

    private (FormattedText Face, FormattedText Outline) GetFretText(string label, float size, bool muted = false, bool darkInk = false)
    {
        var key = (label, size, muted, darkInk);
        if (!_fretLabels.TryGetValue(key, out var text))
        {
            var face = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                FretTypeface, size, darkInk ? FretOutline : muted ? PastBrush : TextBrush);
            var outline = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                FretTypeface, size, FretOutline);
            _fretLabels[key] = text = (face, outline);
        }
        return text;
    }

    private static void DrawFretLabel(DrawingContext context, (FormattedText Face, FormattedText Outline) text,
        double x, double y, bool darkInk, double scale, Point localOrigin)
    {
        var left = TablatureMotion.SnapPixel(x - text.Face.Width / 2 + localOrigin.X, scale) - localOrigin.X;
        var top = TablatureMotion.SnapPixel(y - text.Face.Height / 2 + localOrigin.Y, scale) - localOrigin.Y;
        var pixel = 1 / scale;
        if (!darkInk)
        {
            context.DrawText(text.Outline, new Point(left - pixel, top));
            context.DrawText(text.Outline, new Point(left + pixel, top));
            context.DrawText(text.Outline, new Point(left, top - pixel));
            context.DrawText(text.Outline, new Point(left, top + pixel));
        }
        context.DrawText(text.Face, new Point(left, top));
    }

    private void DrawArticulation(DrawingContext context, TabNote note, Rect body, double radius,
        bool muted, bool hasSlideTarget)
    {
        var pen = muted ? PastTechniqueLinePen : TechniqueLinePen;
        var vibrato = note.Articulation.HasFlag(NoteArticulation.Vibrato);
        if (vibrato)
            DrawVibrato(context, body, radius, pen);

        if (body.Width < 8 || body.Height < 12)
            return;

        var brush = muted ? PastBrush : TextBrush;
        var width = Math.Min(10, body.Width / 2);
        var y = body.Top - 2;
        if (note.SlideIn != SlideDirection.None)
        {
            var dy = note.SlideIn == SlideDirection.Up ? 4 : -4;
            context.DrawLine(pen, new Point(body.Left, y + dy), new Point(body.Left + width, y - dy));
        }
        if (note.SlideOut == SlideDirection.Unspecified)
            DrawText(context, "sl.", body.Right - Math.Min(10, body.Width / 2), y - 3, brush, 10, LabelTypeface);
        else if (!hasSlideTarget && note.SlideOut != SlideDirection.None)
        {
            var dy = note.SlideOut == SlideDirection.Up ? 4 : -4;
            context.DrawLine(pen, new Point(body.Right - width, y + dy), new Point(body.Right, y - dy));
            if (note.IsLegatoSlide && body.Width >= 19)
                DrawText(context, "⌒", body.Right - width / 2, y - 5, brush, 10, LabelTypeface);
        }

        var flags = note.Articulation;
        var marks = (flags.HasFlag(NoteArticulation.HeavyAccent) ? "^" : flags.HasFlag(NoteArticulation.Accent) ? ">" : "") +
            (flags.HasFlag(NoteArticulation.Staccato) ? "·" : "");
        if (marks.Length > 0)
            DrawText(context, marks, body.Center.X, vibrato ? body.Top - 4 : body.Bottom + 3, brush, 10, LabelTypeface);

        var stroke = note.Stroke switch
        {
            StrokeMark.Up => "↑",
            StrokeMark.Down => "↓",
            StrokeMark.ArpeggioUp => "arp. ↑",
            StrokeMark.ArpeggioDown => "arp. ↓",
            _ => ""
        };
        if (stroke.Length > 0)
            DrawText(context, stroke, body.Left + Math.Min(body.Width / 2, stroke.Length * 3), body.Top - 5, brush, 10, LabelTypeface);
    }

    private static void DrawVibrato(DrawingContext context, Rect body, double radius, Pen pen)
    {
        var flatWidth = body.Width - 2 * radius;
        // Keep a small centered mark when the rounded ends leave no room for the wave.
        var width = (flatWidth > pen.Thickness ? flatWidth : Math.Min(6, body.Width / 2)) - pen.Thickness;
        if (width <= 0)
            return;

        var startX = body.Center.X - width / 2;
        var cycles = Math.Max(1, (int)Math.Round(width / 12));
        var halfWaveWidth = width / (cycles * 2);
        var amplitude = Math.Min(3, halfWaveWidth * .6);
        var y = body.Bottom + 4;
        var path = new StreamGeometry();
        using (var wave = path.Open())
        {
            wave.BeginFigure(new Point(startX, y), false);
            for (var half = 0; half < cycles * 2; half++)
            {
                var x = startX + half * halfWaveWidth;
                var crest = y + (half % 2 == 0 ? -amplitude : amplitude);
                wave.CubicBezierTo(new Point(x + halfWaveWidth / 3, crest),
                    new Point(x + halfWaveWidth * 2 / 3, crest), new Point(x + halfWaveWidth, y));
            }
            wave.EndFigure(false);
        }
        context.DrawGeometry(null, pen, path);
    }

    private void DrawBend(DrawingContext context, StringBend bend, IReadOnlyList<double>? contour,
        Rect body, double startX, double endX, bool muted)
    {
        IReadOnlyList<double> pitches = contour is { Count: > 0 } ? contour
            : bend.Motion == BendMotion.RiseAndRelease ? [0, bend.Semitones, 0] : [0, bend.Semitones];
        var inset = Math.Min(4, body.Height / 3);
        var baseline = body.Bottom - inset;
        var height = body.Height - 2 * inset;
        if (endX - startX < 12)
        {
            startX = body.Left + 1;
            endX = body.Right - 1;
            baseline = body.Top - 1;
            height = Math.Min(8, height);
        }
        if (endX <= startX)
            return;

        var peakIndex = 0;
        for (var index = 1; index < pitches.Count; index++)
        {
            if (pitches[index] > pitches[peakIndex])
                peakIndex = index;
        }
        var pitchRange = Math.Max(bend.Semitones, pitches.Max(Math.Abs));
        double BendY(double pitch) => baseline - pitch * height / pitchRange;
        var releaseOnly = pitches.Count == 2 && pitches[0] > pitches[1];
        var span = endX - startX;
        var releaseTail = releaseOnly ? Math.Min(5, span / 4) : 0;
        var step = Math.Min(20, (span - releaseTail) / Math.Max(1, pitches.Count - 1));
        var handle = step * (releaseOnly ? 0.8 : 0.5);

        var path = new StreamGeometry();
        using (var curve = path.Open())
        {
            var current = new Point(startX, BendY(pitches[0]));
            curve.BeginFigure(current, false);
            for (var index = 1; index < pitches.Count; index++)
            {
                var next = new Point(startX + index * step, BendY(pitches[index]));
                curve.CubicBezierTo(new Point(current.X + handle, current.Y),
                    new Point(next.X - handle, next.Y), next);
                current = next;
            }
            if (current.X < endX)
                curve.LineTo(new Point(endX, current.Y));
            curve.EndFigure(false);
        }

        context.DrawGeometry(null, muted ? PastTechniqueLinePen : TechniqueLinePen, path);
        var amount = BendNotation.Tones(bend);
        var badgeWidth = Math.Max(20, amount.Length * 7 + 8);
        if (body.Width >= badgeWidth)
        {
            var peakX = startX + peakIndex * step;
            var badgeX = Math.Clamp(peakX - badgeWidth / 2.0, body.Left, body.Right - badgeWidth);
            const double badgeHeight = 13;
            const double badgeGap = 4;
            var badge = new Rect(badgeX, BendY(pitches[peakIndex]) - badgeHeight - badgeGap, badgeWidth, badgeHeight);
            DrawTechniqueBadge(context, badge, amount, 10);
        }
    }

    private void DrawLegato(DrawingContext context, LegatoLink legato, Rect body, double stringGap,
        bool joinsOrigin, bool muted)
    {
        var width = Math.Min(16, body.Width);
        var seam = body.Left - 1.5;
        var badgeX = joinsOrigin ? seam - width / 2 : body.Left;
        var protrusion = Math.Clamp(stringGap - body.Height - 2, 0, 7);
        var badge = new Rect(badgeX, body.Top - protrusion, width, Math.Min(15, body.Height));
        DrawTechniqueBadge(context, badge, legato.IsHammerOn ? "H" : "P", Math.Min(width >= 14 ? 11 : 9, (float)badge.Height));

        if (joinsOrigin)
        {
            var y = Math.Min(body.Bottom - 2, Math.Max(body.Center.Y + 1, badge.Bottom + 5));
            var path = new StreamGeometry();
            using (var curve = path.Open())
            {
                curve.BeginFigure(new Point(seam - 5, y), false);
                curve.CubicBezierTo(new Point(seam - 2, y - 5), new Point(seam + 2, y - 5),
                    new Point(seam + 5, y));
                curve.EndFigure(false);
            }
            context.DrawGeometry(null, muted ? PastTechniqueLinePen : TechniqueLinePen, path);
        }
    }

    private void DrawTechniqueBadge(DrawingContext context, Rect badge, string text, float fontSize)
    {
        context.FillRectangle(TechniqueBadgeBrush, badge, 5);
        DrawText(context, text, badge.Center.X, badge.Center.Y, TextBrush, fontSize, FretTypeface);
    }

    private void DrawText(DrawingContext context, string text, double x, double y, IBrush brush,
        float size, Typeface typeface)
    {
        var key = (text, size, typeface, brush);
        if (!_labels.TryGetValue(key, out var formatted))
        {
            if (_labels.Count >= 512)
                _labels.Clear();
            _labels[key] = formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, size, brush);
        }
        context.DrawText(formatted, new Point(x - formatted.Width / 2, y - formatted.Height / 2));
    }
}
