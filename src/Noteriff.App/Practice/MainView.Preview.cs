using Avalonia.Interactivity;
using MeltySynth;
using Microsoft.Extensions.Logging;
using Noteriff.App.Audio;
using Noteriff.Core.Practice;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Practice;

public sealed partial class MainView
{
    private CancellationTokenSource? _notePreview;
    private Task _previewPlayback = Task.CompletedTask;
    private bool _previewingRange;
    private static bool CanPlayReference => OperatingSystem.IsWindows() || App.ReferenceNoteOutput is not null;

    internal async Task SuspendMobileAudioAsync()
    {
        _notePreview?.Cancel();
        if (BrowserSettingsContent.Content is PracticeSettingsView settings)
            await settings.StopAsync();
        if (_practiceSession is not null)
            await StopPracticeAsync(T("Практику завершено."), showSummary: false);
    }

    private int SelectedProgram() => _openGuitarPro?.AudioParts?
        .FirstOrDefault(part => part.PracticeTrackIndex == _loadedTrackIndex)?.Notes[0].Program ?? 24;

    private ScoreAudioNote[] BackingNotes()
    {
        var parts = FollowRepeats.IsChecked == true
            ? _openGuitarPro?.Playback?.AudioParts : _openGuitarPro?.AudioParts;
        return parts?.Where(part => part.PracticeTrackIndex != _loadedTrackIndex)
            .SelectMany(part => part.Notes).ToArray() ?? [];
    }

    private async void PreviewClicked(object? sender, RoutedEventArgs args) => await PreviewAsync(range: false);
    private async void PreviewRangeClicked(object? sender, RoutedEventArgs args) => await PreviewAsync(range: true);

    private Task PreviewAsync(bool range)
    {
        if (_notePreview is { } current)
        {
            current.Cancel();
            return _previewPlayback;
        }
        return _previewPlayback = PlayPreviewAsync(range);
    }

    private async Task PlayPreviewAsync(bool range)
    {
        if (!CanPlayReference || _cursor is not { } cursor || _practiceBusy || _importBusy)
            return;

        var track = cursor.Track;
        var (first, last) = SelectedLoopMeasures;
        if (range ? !CanPreviewRange() : !CanPreviewFromCursor(cursor))
            return;

        if (!range)
            PracticeOptionsButton.Flyout?.Hide();
        if (_practiceSession is { IsPaused: false })
            TogglePracticePause(showMenu: false);
        var firstBeat = range ? track.MeasureBoundary(first) : cursor.Current.Beat;
        var endBeat = track.MeasureBoundary(range ? last + 1 : track.MeasureCount);
        var speed = PracticeModePicker.SelectedIndex == 1 ? _speedPercent : 100;
        var start = track.Tempo.SecondsAt(firstBeat);
        double BeatAt(double elapsed) => Math.Min(endBeat, track.Tempo.BeatAt(start + elapsed * speed / 100.0));
        var program = SelectedProgram();
        var backing = BackingNotes();
        using var cancellation = new CancellationTokenSource();
        _notePreview = cancellation;
        _previewingRange = range;
        _practiceBusy = true;
        RefreshChordHintsAtBeat(firstBeat, endBeat);
        UpdatePracticeControls();
        var preparing = T("PreparingReferenceAudio");
        try
        {
            NotePreview CreatePreview(int rate, SoundFont? soundFont = null) =>
                NotePreview.ForBeats(rate, track, firstBeat, endBeat, speed, backing, _preferences.Mix, program, soundFont);
            void Report(double elapsed)
            {
                var beat = BeatAt(elapsed);
                var measure = Math.Min(range ? last + 1 : track.MeasureCount, track.MeasureAt(beat) + 1);
                if (SongPosition.Value != measure)
                    UpdateTimeline(measure, track.MeasureCount);
                RefreshChordHintsAtBeat(beat, endBeat);
            }
            var output = App.ReferenceNoteOutput;
            if (OperatingSystem.IsWindows() && output is null)
            {
                await NotePreview.PlayAsync(
                    rate => CreatePreview(rate),
                    cancellation.Token, Report, position =>
                    {
                        if (position is null)
                            TabView.HideTempoPosition();
                        else
                            TabView.FollowTempo(_ => BeatAt(position()));
                    });
            }
            else if (output is not null)
            {
                SetPracticeStatus(preparing);
                TabView.FollowTempo(_ => BeatAt(output.Position));
                await output.PlayAsync(CreatePreview, cancellation.Token, elapsed =>
                {
                    if (PracticeStatus.IsVisible && PracticeStatus.Text == preparing)
                        PracticeStatus.IsVisible = false;
                    Report(elapsed);
                });
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _audioLogger?.LogWarning(error, "Could not play the reference notes.");
            SetPracticeStatus(T(OperatingSystem.IsBrowser() ? "ReferencePlaybackUnavailable" : "NotePreviewUnavailable"));
        }
        finally
        {
            if (PracticeStatus.Text == preparing)
                PracticeStatus.IsVisible = false;
            _notePreview = null;
            _previewingRange = false;
            _practiceBusy = false;
            TabView.HideTempoPosition();
            RefreshNote(cursor);
            if (_closeWhenPracticeStops)
                DesktopWindow?.Close();
        }
    }

    private static bool CanPreviewFromCursor(PracticeCursor cursor) =>
        cursor.Current.Beat < cursor.Track.MeasureBoundary(cursor.Track.MeasureCount);

    private bool CanPreviewRange()
    {
        var (first, last) = SelectedLoopMeasures;
        return LoopEnabled.IsChecked == true && _cursor is { } cursor &&
            first >= 0 && first <= last && last < cursor.Track.MeasureCount;
    }

    private void UpdatePreviewControls()
    {
        var idle = !_practiceBusy && !_importBusy && CanPlayReference;
        var stopping = _notePreview is not null && !_previewingRange;
        PreviewButton.IsVisible = CanPlayReference;
        PreviewButton.IsEnabled = stopping ||
            idle && _cursor is { } cursor && CanPreviewFromCursor(cursor);
        SetIconAction(PreviewButton, PreviewIcon, stopping ? "IconStop" : "IconHeadphones",
            stopping ? "StopNotePreview" : "PreviewNote");
        PreviewCaption.Text = T(stopping ? "StopNotePreview" : "ListenShort");
        PreviewRangeButton.IsVisible = PreviewButton.IsVisible && LoopEnabled.IsChecked == true;
        PreviewRangeButton.IsEnabled = _previewingRange || idle && CanPreviewRange();
        PreviewRangeButton.Content = T(_previewingRange ? "StopNotePreview" : "PreviewRange");
    }
}
