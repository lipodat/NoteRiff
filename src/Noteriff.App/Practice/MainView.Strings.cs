using Avalonia.Interactivity;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Practice;

public sealed partial class MainView
{
    private int _stringMask = TablatureTrack.AllStringsMask;

    private void SimplifiedTechniquesClicked(object? sender, RoutedEventArgs args)
    {
        if (_sourceTrack is not { } source || _cursor is not { } current)
            return;

        var cursor = new PracticeCursor(source);
        cursor.SeekToBeat(current.Current.Beat);
        LoadTrack(cursor);
        SaveBookmark();
    }

    private TablatureTrack FilterStrings(TablatureTrack track)
    {
        var filtered = track.OnStrings(_stringMask);
        if (filtered is null)
            _stringMask = TablatureTrack.AllStringsMask;

        return filtered ?? track;
    }
}
