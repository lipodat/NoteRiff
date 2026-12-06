using Avalonia;
using Noteriff.Core.Music;

namespace Noteriff.App.Tablature;

internal readonly record struct TechniqueSpan(double Start, double End);

internal sealed class TablatureLayout
{
    private readonly (int Lane, int Count)[] _lanes;
    private readonly Dictionary<int, int> _bySourceId;
    private readonly int[] _nextOnString;
    private readonly double[] _displayEnds;

    public TablatureLayout(IReadOnlyList<TabNote> notes)
    {
        Notes = MergeTiedNotes(notes, out _bySourceId);
        _nextOnString = new int[Notes.Count];
        _displayEnds = new double[Notes.Count];
        var nextOnString = Enumerable.Repeat(-1, TablatureTrack.StringCount).ToArray();
        for (var index = Notes.Count - 1; index >= 0; index--)
        {
            var note = Notes[index];
            var row = note.StringNumber - 1;
            var nextIndex = nextOnString[row];
            var next = nextIndex >= 0 ? Notes[nextIndex] : (TabNote?)null;
            var end = note.Beat + note.Duration;
            _nextOnString[index] = nextIndex;
            // A before-beat grace note can borrow the tail of a written sustain.
            _displayEnds[index] = !note.IsGraceNote && next is { IsGraceNote: true } grace &&
                grace.Beat > note.Beat && grace.Beat < end && Math.Abs(grace.Beat + grace.Duration - end) <= 1e-9
                ? grace.Beat : end;
            nextOnString[row] = index;
        }
        _lanes = AssignLanes(Notes, _displayEnds);
        PalmMuteSpans = BuildTechniqueSpans(notes.Where(note => note.IsPalmMuted));
        LetRingSpans = BuildTechniqueSpans(notes.Where(note => note.IsLetRing));
    }

    public IReadOnlyList<TabNote> Notes { get; }
    public IReadOnlyList<TechniqueSpan> PalmMuteSpans { get; }
    public IReadOnlyList<TechniqueSpan> LetRingSpans { get; }
    public double NextBeatOnString(int index)
    {
        var next = _nextOnString[index];
        return next >= 0 ? Notes[next].Beat : double.PositiveInfinity;
    }
    public double DisplayEnd(int index) => _displayEnds[index];

    public int? SlideTargetIndex(int index)
    {
        var note = Notes[index];
        if (note.SlideInterval is not int interval || interval == 0 || _nextOnString[index] < 0)
            return null;

        var nextIndex = _nextOnString[index];
        var next = Notes[nextIndex];
        return next.Beat > note.Beat && next.Fret - note.Fret == interval ? nextIndex : null;
    }

    private static IReadOnlyList<TechniqueSpan> BuildTechniqueSpans(IEnumerable<TabNote> notes)
    {
        var spans = new List<TechniqueSpan>();
        foreach (var note in notes)
        {
            var end = note.Beat + note.Duration;
            if (spans.Count > 0 && note.Beat <= spans[^1].End + 1e-9)
                spans[^1] = spans[^1] with { End = Math.Max(spans[^1].End, end) };
            else
                spans.Add(new TechniqueSpan(note.Beat, end));
        }
        return spans;
    }

    public bool JoinsLegatoOrigin(int index)
    {
        var note = Notes[index];
        if (note.Legato is not { } link || !_bySourceId.TryGetValue(link.SourceNoteId, out var originIndex) ||
            originIndex >= index)
            return false;

        var origin = Notes[originIndex];
        return origin.StringNumber == note.StringNumber && _lanes[originIndex] == _lanes[index] &&
            Math.Abs(origin.Beat + origin.Duration - note.Beat) <= 1e-9;
    }

    internal static (double FirstStringY, double Gap) StringSpacing(double height, double firstStringY)
    {
        // Leave room for the bottom half of the note capsule and its articulation.
        const double articulationSpace = 9;
        const double maxNoteHalfHeight = 16;
        var intervals = TablatureTrack.StringCount - 1;
        var span = height - firstStringY - articulationSpace;
        var gap = Math.Clamp(Math.Max(span / (intervals + .5), (span - maxNoteHalfHeight) / intervals), 1, 52);
        var unused = span - intervals * gap - Math.Min(gap / 2, maxNoteHalfHeight);
        return (firstStringY + Math.Max(0, unused) / 2, gap);
    }

    public Rect NoteBody(int index, double x, double durationWidth, double linesTop, double stringGap, double minimumWidth = 0)
    {
        var (lane, count) = _lanes[index];
        var rowHeight = Math.Min(32, Math.Max(stringGap * 0.78, Math.Min(18, stringGap)));
        var laneHeight = rowHeight / Math.Max(1, count);
        var y = linesTop + (Notes[index].StringNumber - 1) * stringGap - rowHeight / 2 + lane * laneHeight;
        // Small end caps separate adjacent attacks while rests stay on the same beat scale.
        var gap = Math.Min(3, durationWidth * 0.12);
        return new Rect(x + gap / 2, y + 1, Math.Max(durationWidth - gap, minimumWidth), Math.Max(0, laneHeight - 2));
    }

    internal static IReadOnlyList<TabNote> MergeTiedNotes(IReadOnlyList<TabNote> notes, out Dictionary<int, int> bySourceId)
    {
        var merged = new List<TabNote>(notes.Count);
        bySourceId = [];
        foreach (var note in notes)
        {
            var index = merged.Count;
            if (note is { IsTieContinuation: true, TieOriginId: { } originId } &&
                bySourceId.TryGetValue(originId, out var originIndex))
            {
                var origin = merged[originIndex];
                var end = origin.Beat + origin.Duration;
                // Account for fractional tick conversion while keeping actual rests visible.
                if (origin.StringNumber == note.StringNumber && origin.Fret == note.Fret && note.Beat <= end + 1e-9)
                {
                    merged[originIndex] = origin with { Duration = Math.Max(end, note.Beat + note.Duration) - origin.Beat };
                    index = originIndex;
                }
            }

            if (note.SourceId is int sourceId)
                bySourceId[sourceId] = index;
            if (index == merged.Count)
                merged.Add(note);
        }

        return merged;
    }

    private static (int Lane, int Count)[] AssignLanes(IReadOnlyList<TabNote> notes, double[] displayEnds)
    {
        var lanes = new (int Lane, int Count)[notes.Count];
        foreach (var row in notes.Select((note, index) => (Note: note, Index: index)).GroupBy(item => item.Note.StringNumber))
        {
            var items = row.ToArray();
            for (var first = 0; first < items.Length;)
            {
                var end = displayEnds[items[first].Index];
                var last = first + 1;
                while (last < items.Length && items[last].Note.Beat < end - 1e-9)
                {
                    end = Math.Max(end, displayEnds[items[last].Index]);
                    last++;
                }

                if (last > first + 1)
                {
                    // A grace note or another voice can overlap a sustain on the same string.
                    var laneEnds = new List<double>();
                    for (var i = first; i < last; i++)
                    {
                        var (note, index) = items[i];
                        var lane = laneEnds.FindIndex(laneEnd => laneEnd <= note.Beat + 1e-9);
                        var noteEnd = displayEnds[index];
                        if (lane < 0)
                        {
                            lane = laneEnds.Count;
                            laneEnds.Add(noteEnd);
                        }
                        else
                            laneEnds[lane] = noteEnd;

                        lanes[index].Lane = lane;
                    }

                    for (var i = first; i < last; i++)
                        lanes[items[i].Index].Count = laneEnds.Count;
                }

                first = last;
            }
        }

        return lanes;
    }
}
