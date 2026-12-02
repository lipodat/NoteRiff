using Avalonia.Controls;
using Avalonia.Interactivity;
using Noteriff.App.Exercises;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Practice;

public sealed partial class MainView
{
    private bool _isChordDrill;
    private Func<string>? _chordDrillSourceTitle;

    private IEnumerable<ChordShape> ChordTransitions()
    {
        if (_isChordDrill || !CanPreviewRange() || _cursor is not { } cursor || _chordHints is null)
            return [];
        var (first, last) = SelectedLoopMeasures;
        return _chordHints.Transitions(cursor.Track.MeasureBoundary(first), cursor.Track.MeasureBoundary(last + 1));
    }

    private void UpdateChordDrillButton() =>
        ChordDrillButton.IsVisible = !OperatingSystem.IsBrowser() && !App.IsNativeMobile &&
            ChordTransitions().Skip(1).Any();

    private async void ChordDrillClicked(object? sender, RoutedEventArgs args)
    {
        if (DesktopWindow is not { } owner || _practiceSession is not null || _practiceBusy || _importBusy || _cursor is not { } cursor)
            return;
        var shapes = ChordTransitions().ToArray();
        if (shapes.Length < 2)
            return;

        var start = cursor.Track.MeasureBoundary(SelectedLoopMeasures.First);
        var drill = ExerciseCatalog.ChordTransitions(cursor.Track, shapes, start);
        var dialog = new MainWindow
        {
            Title = T("ChordTransitions"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.View._isChordDrill = true;
        dialog.View._chordDrillSourceTitle = () => TrackTitle(cursor.Track);
        dialog.View._preferences = _preferences;
        if (_audioInput is not null && _audioLogger is not null)
            dialog.View.ConfigureAudio(_audioInput, _audioLogger);
        dialog.View.LoadTrack(new PracticeCursor(drill));
        PracticeOptionsButton.Flyout?.Hide();
        owner.FitDialog(dialog);
        await dialog.ShowDialog(owner);
        if (!ReferenceEquals(_preferences, dialog.View._preferences))
            ApplyPreferences(dialog.View._preferences);
    }
}
