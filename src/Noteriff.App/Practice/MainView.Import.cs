using Avalonia.Controls;
using static Noteriff.App.Localization.UiText;
using Avalonia.Interactivity;
using Microsoft.Extensions.Logging;
using Noteriff.App.Audio;
using Noteriff.App.Import;
using Noteriff.App.Library;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Practice;

public sealed partial class MainView
{
    private bool _importBusy;
    private GuitarProImportResult? _openGuitarPro;
    private string? _currentSongId;
    private int _loadedTrackIndex;
    private bool _selectingImportedTrack;
    private bool _openedSavedCopy;
    private PracticeBookmark? _bookmark = OperatingSystem.IsBrowser() ? null : PracticeBookmark.Load(PracticeBookmark.DefaultPath);

    private async void HomeClicked(object? sender, RoutedEventArgs args)
    {
        if (_isChordDrill)
            DesktopWindow?.Close();
        else
        {
            if (_notePreview is { } preview)
            {
                HomeButton.IsEnabled = false;
                preview.Cancel();
                await _previewPlayback;
            }
            if (_practiceSession is not null)
                await StopPracticeAsync(T("Практику завершено."), showSummary: false);
            ShowLibrary();
        }
    }

    private void ShowLibrary()
    {
        SaveBookmark();
        LibraryPage.ShowResume(_bookmark, _sourceTrack is { } track ? TrackTitle(track) : null, _currentSongId);
        PracticePage.IsVisible = false;
        LibraryPage.IsVisible = true;
        UpdatePracticeControls();
    }

    private async void ResumeOpenTrack()
    {
        PracticePage.IsVisible = true;
        LibraryPage.IsVisible = false;
        UpdatePracticeControls();
        await StartDefaultListeningAsync();
    }

    private async void OpenBuiltIn(TablatureTrack track)
    {
        LoadBuiltIn(track);
        await StartDefaultListeningAsync();
    }

    private void LoadBuiltIn(TablatureTrack track)
    {
        _speedPercent = 100;
        _currentSongId = null;
        _stringMask = TablatureTrack.AllStringsMask;
        SimplifiedTechniques.IsChecked = false;
        _openGuitarPro = null;
        FollowRepeats.IsVisible = false;
        FollowRepeats.IsChecked = false;
        TrackOptions.Children.Clear();
        TrackButton.IsVisible = false;
        UpdatePracticeToolbar(Bounds.Width);
        SectionBar.Children.Clear();
        SectionStrip.IsVisible = false;
        ImportStatus.IsVisible = PracticeStatus.IsVisible = false;
        LoadTrack(new PracticeCursor(track));
    }

    internal async void OpenSong(LibrarySelection selection, PracticeBookmark? bookmark)
    {
        SimplifiedTechniques.IsChecked = false;
        var result = selection.Song;
        if (selection.SongId is { } id ? _currentSongId != id : !ReferenceEquals(_openGuitarPro, result))
            _speedPercent = 100;
        _currentSongId = selection.SongId;
        _openGuitarPro = result;
        if (bookmark is { TrackIndex: < 0 } || bookmark?.TrackIndex >= result.Tracks.Count ||
            bookmark?.FollowRepeats == true && result.Playback is null)
            bookmark = null;
        _stringMask = bookmark?.StringMask ?? TablatureTrack.AllStringsMask;
        _selectingImportedTrack = true;
        _loadedTrackIndex = bookmark?.TrackIndex ?? 0;
        TrackOptions.Children.Clear();
        TrackButton.IsVisible = result.Tracks.Count > 1;
        if (TrackButton.IsVisible)
        {
            for (var index = 0; index < result.Tracks.Count; index++)
            {
                var name = result.TrackName(index);
                var button = new Button
                {
                    Content = new TextBlock { Text = name, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    Tag = index
                };
                button.Click += TrackChanged;
                TrackOptions.Children.Add(button);
            }
        }
        UpdatePracticeToolbar(Bounds.Width);
        FollowRepeats.IsVisible = result.Playback is not null;
        FollowRepeats.IsChecked = bookmark?.FollowRepeats == true;
        _selectingImportedTrack = false;
        UpdateImportedSections(result);
        LoadImportedTrack(bookmark);
        _openedSavedCopy = selection.AlreadyInLibrary;
        RefreshImportWarnings();
        await StartDefaultListeningAsync();
    }

    private Task StartDefaultListeningAsync() => PracticeModePicker.SelectedIndex == 0 &&
        _audioInput is not (null or LayoutPreviewAudioInput) ? StartPracticeAsync(null) : Task.CompletedTask;

    private void RefreshImportWarnings()
    {
        if (_openGuitarPro is not { } result)
            return;

        IEnumerable<string> warnings = result.Warnings;
        if (_openedSavedCopy)
            warnings = warnings.Prepend(T("Цей файл уже є в бібліотеці. Відкрито збережену копію."));
        ImportStatus.Text = string.Join(Environment.NewLine, warnings);
        ImportStatus.IsVisible = ImportStatus.Text.Length > 0;
    }

    private void RepeatsChanged(object? sender, RoutedEventArgs args)
    {
        if (_selectingImportedTrack || _openGuitarPro is not { } result)
            return;

        UpdateImportedSections(result);
        LoadImportedTrack();
        SaveBookmark();
    }

    private void UpdateImportedSections(GuitarProImportResult result)
    {
        var sections = FollowRepeats.IsChecked == true && result.Playback is { } playback
            ? playback.Sections : result.Sections;
        SectionBar.Children.Clear();
        foreach (var section in sections)
        {
            var button = new Button { Content = section.ToString(), Padding = new Avalonia.Thickness(8, 4) };
            button.Click += (_, _) => SelectSection(section);
            SectionBar.Children.Add(button);
        }
        SectionStrip.IsVisible = sections.Count > 0;
    }

    private async void TrackChanged(object? sender, RoutedEventArgs args)
    {
        if (!TrackButton.IsEnabled || sender is not Button { Tag: int index } || index == _loadedTrackIndex)
        {
            TrackButton.Flyout?.Hide();
            return;
        }
        TrackButton.Flyout?.Hide();
        if (_practiceSession is not null)
            await StopPracticeAsync(T("Практику завершено."), showSummary: false);
        _loadedTrackIndex = index;
        LoadImportedTrack();
        SaveBookmark();
    }

    private void SelectSection(GuitarProSection section)
    {
        if (!LoopControls.IsEnabled || _cursor is not { } cursor)
            return;

        LoopStart.Value = section.FirstMeasure + 1;
        LoopEnd.Value = section.LastMeasure + 1;
        LoopEnabled.IsChecked = true;
        var previous = cursor.Index;
        cursor.SeekToMeasure(section.FirstMeasure);
        ManualPositionChanged(cursor, rewind: cursor.Index < previous);
    }

    private void LoadImportedTrack(PracticeBookmark? bookmark = null)
    {
        if (_openGuitarPro is not { } result)
            return;

        var tracks = FollowRepeats.IsChecked == true && result.Playback is { } playback
            ? playback.Tracks : result.Tracks;
        if (_loadedTrackIndex >= tracks.Count)
            return;

        var cursor = new PracticeCursor(tracks[_loadedTrackIndex]);
        if (bookmark is not null)
            cursor.SeekToBeat(bookmark.Beat);
        PracticeStatus.IsVisible = false;
        LoadTrack(cursor);
        if (bookmark is not null && bookmark.LastMeasure < cursor.Track.MeasureCount)
        {
            LoopStart.Value = bookmark.FirstMeasure + 1;
            LoopEnd.Value = bookmark.LastMeasure + 1;
            LoopEnabled.IsChecked = bookmark.LoopEnabled;
        }
    }

    private void SaveBookmark()
    {
        if (_currentSongId is not { } songId || _cursor is not { } cursor)
            return;

        var bookmark = CurrentBookmark(songId, cursor.Current.Beat);
        if (bookmark == _bookmark && LibraryPage.HasSavedBookmark(songId))
            return;

        try
        {
            LibraryPage.RememberSong(bookmark, _sourceTrack?.Title ?? cursor.Track.Title);
            if (!OperatingSystem.IsBrowser())
                bookmark.Save(PracticeBookmark.DefaultPath);
            _bookmark = bookmark;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _audioLogger?.LogWarning(error, "Could not save last tablature position.");
        }
    }

    private void LibrarySongsRemoved(IReadOnlyCollection<string> ids)
    {
        if (_bookmark is { } bookmark && ids.Contains(bookmark.SongId))
            _bookmark = null;
        if (!OperatingSystem.IsBrowser() && PracticeBookmark.Load(PracticeBookmark.DefaultPath) is { } saved &&
            ids.Contains(saved.SongId))
        {
            try
            {
                File.Delete(PracticeBookmark.DefaultPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _audioLogger?.LogWarning(error, "Could not remove the last position in a deleted tablature.");
            }
        }

        if (_currentSongId is { } currentId && ids.Contains(currentId))
        {
            _currentSongId = null;
            _openGuitarPro = null;
            _cursor = null;
            _sourceTrack = null;
            ShowLibrary();
        }
        else
            LibraryPage.ShowResume(_bookmark, _sourceTrack is { } track ? TrackTitle(track) : null, _currentSongId);
    }

    private PracticeBookmark CurrentBookmark(string songId, double beat)
    {
        var (first, last) = SelectedLoopMeasures;
        return new PracticeBookmark(songId, _loadedTrackIndex, beat, Math.Min(first, last), Math.Max(first, last),
            first <= last && LoopEnabled.IsChecked == true, FollowRepeats.IsChecked == true, _stringMask,
            SimplifiedTechniques.IsChecked == true);
    }

    private void SaveClipClicked(object? sender, RoutedEventArgs args)
    {
        if (_currentSongId is not { } songId || _cursor is not { } cursor || !LoopControls.IsEnabled)
            return;
        var (first, last) = SelectedLoopMeasures;
        if (first > last || LoopEnabled.IsChecked != true)
            return;

        var bookmark = CurrentBookmark(songId, cursor.Track.MeasureBoundary(first));
        var name = new TextBox { Text = T("CurrentPracticeRange", first + 1, last + 1), MaxLength = 100, MinWidth = 220 };
        Avalonia.Automation.AutomationProperties.SetName(name, T("PracticeClipName"));
        var save = new Button { Content = T("SavePracticeClip"), MinHeight = 44 };
        var panel = new StackPanel { Spacing = 8, Children = { name, save } };
        var flyout = new Flyout { Content = panel, Placement = PlacementMode.Top };
        flyout.Opened += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
        };
        name.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
                return;
            try
            {
                LibraryPage.SaveClip(songId, new PracticeClip(name.Text.Trim(), bookmark, cursor.Track.Title));
                SetPracticeStatus(T("PracticeClipSaved", name.Text.Trim()));
                flyout.Hide();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _audioLogger?.LogWarning(error, "Could not save the practice clip.");
                SetPracticeStatus(T("CouldNotSaveSongPractice"));
            }
        };
        flyout.ShowAt(SaveClipButton);
    }
}
