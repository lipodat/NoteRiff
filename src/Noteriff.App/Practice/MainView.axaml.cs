using Avalonia.Controls;
using System.Diagnostics;
using static Noteriff.App.Localization.UiText;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Noteriff.App.Audio;
using Noteriff.App.Exercises;
using Noteriff.App.Localization;
using Noteriff.App.Tablature;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Practice;

public sealed partial class MainView : UserControl
{
    internal const double WindowsTablatureMaxHeight = 380;
    private const int MinimumZoom = 75;
    private const int MaximumZoom = 175;
    private const int ZoomStep = 25;
    private PracticeCursor? _cursor;
    private IAudioInput? _audioInput;
    private ILogger<PracticeSettingsWindow>? _audioLogger;
    private PracticePreferences _preferences = OperatingSystem.IsBrowser()
        ? new PracticePreferences { UseBasicPitch = false, Language = UiText.Language }
        : PracticePreferences.Load(PracticePreferences.SettingsPath);
    private TablatureTrack? _sourceTrack;
    private bool _tuningCompatible = true;
    private PracticeChordHints? _chordHints;
    private (ChordShape? Current, ChordShape? Next, string Language, bool Hidden) _shownChordHints;
    private int _zoom = 100;
    private bool _updatingTimeline;
    private bool IsSeeking => TabView.IsDragging || SongPosition.IsSeeking;
    private MainWindow? DesktopWindow => TopLevel.GetTopLevel(this) as MainWindow;

    public MainView()
    {
        InitializeComponent();
        if (OperatingSystem.IsWindows())
            PracticePage.RowDefinitions[1].MaxHeight = WindowsTablatureMaxHeight;
        if (App.IsNativeMobile)
            _preferences = _preferences with { RecordDiagnosticAudio = false };
        UpdateLanguageLayout();
        const double chordHintGap = 5;
        ChordHintsPanel.Margin = new Avalonia.Thickness(TablatureView.LabelWidth + chordHintGap, 4, 0, 0);
        TabView.SizeChanged += (_, args) =>
        {
            var (width, height) = (args.NewSize.Width, args.NewSize.Height);
            var hintRoom = TablatureView.PlayheadOffset(width) - ChordHintsPanel.Margin.Left - 8;
            var cardWidth = Math.Max(0, Math.Min(hintRoom, Math.Clamp(Math.Min(width * .21, height * 1.2), 76, 340)));
            var headerSize = Math.Clamp(cardWidth / 12, 10, 20);
            ChordHintsPanel.Width = cardWidth;
            ChordHintsPanel.SetValue(TextBlock.FontSizeProperty, headerSize);
            ChordFingering.Height = NextChordFingering.Height =
                Math.Max(0, Math.Min((cardWidth - 12) * .46, height / 2 - headerSize * 1.35 - 10));
        };
        if (OperatingSystem.IsBrowser())
            TopLevel.SetAutoSafeAreaPadding(this, false);
        if (OperatingSystem.IsBrowser() || App.IsNativeMobile)
            Loaded += (_, _) => Dispatcher.UIThread.Post(() => _ = GetBrowserSettingsView(), DispatcherPriority.Background);
        PracticeStatus.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty)
                NoteStatusRow.ColumnDefinitions[1].Width = PracticeStatus.IsVisible ? GridLength.Star : GridLength.Auto;
        };
        AddHandler(KeyDownEvent, HandleNavigationKey, RoutingStrategies.Tunnel);
        TabView.SeekPreviewed += PreviewTabPosition;
        TabView.SeekRequested += SeekToNote;
        SongPosition.ValueChanged += (_, _) => TimelineValueChanged();
        SongPosition.SeekCompleted += SeekToSelectedMeasure;
        LoopEnabled.IsCheckedChanged += (_, _) => UpdateLoopHighlight();
        LoopStart.ValueChanged += (_, _) => UpdateLoopHighlight();
        LoopEnd.ValueChanged += (_, _) => UpdateLoopHighlight();
        LoopRange.BoundaryDragged += (start, measure) =>
        {
            if (start)
                LoopStart.Value = measure + 1;
            else
                LoopEnd.Value = measure + 1;
        };
        LibraryPage.PracticeRequested += OpenBuiltIn;
        LibraryPage.SongOpened += OpenSong;
        LibraryPage.SongsRemoved += LibrarySongsRemoved;
        LibraryPage.ResumeOpenTrackRequested += ResumeOpenTrack;
        LibraryPage.SettingsRequested += async () => await ShowSettingsAsync(SettingsPage.General);
        LibraryPage.ShowResume(_bookmark, null);
        LibraryPage.BusyChanged += busy =>
        {
            _importBusy = busy;
            UpdatePracticeControls();
        };
        InitializePracticeControls();
        UpdatePracticeControls();
        UpdateZoom(0);
    }

    internal void LoadTrack(PracticeCursor cursor)
    {
        PracticePage.IsVisible = true;
        LibraryPage.IsVisible = false;
        if (!ReferenceEquals(_sourceTrack, cursor.Track))
        {
            LoopEnabled.IsChecked = false;
            LoopStart.Maximum = LoopEnd.Maximum = cursor.Track.MeasureCount;
            LoopStart.Value = 1;
            LoopEnd.Value = cursor.Track.MeasureCount;
        }
        _sourceTrack = cursor.Track;
        TabView.SetShowNoteNames(_preferences.ShowTabNoteNames);
        var filtered = FilterStrings(cursor.Track);
        if (SimplifiedTechniques.IsChecked == true)
        {
            if (filtered.WithSimplifiedTechniques() is { } simplified)
                filtered = simplified;
            else
            {
                SimplifiedTechniques.IsChecked = false;
                SetPracticeStatus(T("SimplifiedTechniquesEmpty"));
            }
        }
        var effective = _preferences.ResolveTrack(filtered);
        var wasTuningCompatible = _tuningCompatible;
        _tuningCompatible = effective is not null;
        effective ??= filtered;
        if (!ReferenceEquals(effective, cursor.Track))
        {
            var beat = cursor.Current.Beat;
            cursor = new PracticeCursor(effective);
            cursor.SeekToBeat(beat);
        }

        _cursor = cursor;
        AudioRecoveryButton.IsVisible = false;
        _chordHints = new PracticeChordHints(cursor.Track);
        TabView.SetFingeringHints(_chordHints);
        UpdateLoopHighlight();
        UpdateTrackHeading(cursor.Track);
        if (!_tuningCompatible)
            SetPracticeStatus(T("PracticeTuningIncompatible", GuitarTuning.Find(_preferences.TuningPresetId)?.Name));
        else if (!wasTuningCompatible)
            PracticeStatus.IsVisible = false;
        RefreshNote(cursor);
    }

    internal void ConfigureAudio(IAudioInput input, ILogger<PracticeSettingsWindow> logger)
    {
        _audioInput = input;
        _audioLogger = logger;
        UpdatePracticeControls();
    }

    internal void OpenPreview() => LoadBuiltIn(ExerciseCatalog.DemoSong.CreateTrack());

    private string TrackTitle(TablatureTrack track) =>
        _chordDrillSourceTitle is not null ? T("ChordTransitionsFor", _chordDrillSourceTitle()) :
        _openGuitarPro is null ? T(track.Title) : track.Title;

    private void UpdateTrackHeading(TablatureTrack track)
    {
        ExerciseTitle.Text = TrackButton.IsVisible && _openGuitarPro is { } song ? song.Title : TrackTitle(track);
        if (TrackButton.IsVisible && _openGuitarPro is { } imported)
        {
            TrackButtonLabel.Text = imported.TrackName(_loadedTrackIndex);
            for (var index = 0; index < TrackOptions.Children.Count; index++)
                TrackOptions.Children[index].Classes.Set("current-track", index == _loadedTrackIndex);
        }
    }

    private void UpdateLanguageLayout() => PracticeModePicker.Width = UiText.Language == "uk" ? 148 : 170;

    private async void SettingsClicked(object? sender, RoutedEventArgs args) => await ShowSettingsAsync(SettingsPage.General);
    private async void AudioSettingsClicked(object? sender, RoutedEventArgs args) => await ShowSettingsAsync(SettingsPage.Audio);

    private void SpeedStepClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var step))
            SpeedSlider.Value = Math.Clamp(SpeedSlider.Value + step, SpeedSlider.Minimum, SpeedSlider.Maximum);
    }

    private async Task ShowSettingsAsync(SettingsPage page)
    {
        PracticeOptionsButton.Flyout?.Hide();
        if (_practiceSession is not null)
        {
            await StopPracticeAsync(T("Практику завершено."), showSummary: false);
            PracticeStatus.IsVisible = false;
        }
        if (OperatingSystem.IsBrowser() || App.IsNativeMobile)
        {
            var view = GetBrowserSettingsView();
            view.Configure(_practiceSession is null && _audioInput is not LayoutPreviewAudioInput ? _audioInput : null,
                _audioLogger, _preferences, _sourceTrack, page, _stringMask, _practiceSession is null);
            BrowserSettingsTitle.Text = T(page == SettingsPage.TrackTuning ? "Tuning" : "SettingsNoteriff");
            BrowserSettingsOverlay.IsVisible = true;
            PracticePage.IsEnabled = LibraryPage.IsEnabled = false;
            return;
        }
        if (DesktopWindow is not { } owner)
            return;
        var dialog = new PracticeSettingsWindow();
        dialog.View.Library = LibraryPage;
        dialog.Configure(_practiceSession is null ? _audioInput : null, _audioLogger, _preferences, _sourceTrack, page,
            _stringMask, _practiceSession is null);
        owner.FitDialog(dialog);
        if (await dialog.ShowDialog<PracticePreferences?>(owner) is not { } preferences)
            return;

        if (SaveSettings(preferences))
            ApplyPreferences(preferences, dialog.View.StringMask);
    }

    private bool SaveSettings(PracticePreferences preferences)
    {
        try
        {
            preferences.Save(PracticePreferences.SettingsPath);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _audioLogger?.LogWarning(error, "Could not save practice preferences.");
            SetPracticeStatus(T("Не вдалося зберегти налаштування."));
            return false;
        }
    }

    private PracticeSettingsView GetBrowserSettingsView()
    {
        if (BrowserSettingsContent.Content is PracticeSettingsView existing)
            return existing;

        var view = new PracticeSettingsView { Library = LibraryPage };
        view.CloseRequested += preferences =>
        {
            CloseBrowserSettings();
            if (preferences is not null && (!App.IsNativeMobile || SaveSettings(preferences)))
                ApplyPreferences(preferences, view.StringMask);
        };
        BrowserSettingsContent.Content = view;
        return view;
    }

    private void CloseBrowserSettings()
    {
        BrowserSettingsOverlay.IsVisible = false;
        PracticePage.IsEnabled = LibraryPage.IsEnabled = true;
    }

    private void ApplyPreferences(PracticePreferences preferences, int? stringMask = null)
    {
        var languageChanged = _preferences.Language != preferences.Language;
        var tuningChanged = preferences.NormalizeHalfStepDown != _preferences.NormalizeHalfStepDown ||
            preferences.TuningPresetId != _preferences.TuningPresetId;
        var stringsChanged = stringMask is { } mask && mask != _stringMask;
        _stringMask = stringMask ?? _stringMask;
        _preferences = preferences;
        if (languageChanged)
        {
            UiText.SetLanguage(preferences.Language);
            UpdateLanguageLayout();
            if (_isChordDrill && DesktopWindow is { } drillWindow)
                drillWindow.Title = T("ChordTransitions");
            if (_cursor is { } currentTrack)
                UpdateTrackHeading(currentTrack.Track);
            RefreshImportWarnings();
            LibraryPage.RefreshLanguage();
            LibraryPage.ShowResume(_bookmark, _sourceTrack is { } source ? TrackTitle(source) : null, _currentSongId);
            UpdatePracticeControls();
        }
        _practiceSession?.SetMix(preferences.Mix);
        TabView.SetShowNoteNames(preferences.ShowTabNoteNames);
        if (_practiceSession is not null)
        {
            if (_cursor is { } pausedCursor)
            {
                if (languageChanged)
                {
                    RefreshNote(pausedCursor);
                    UpdateRecognitionFeedback(_practiceSession);
                    SetPracticeStatus(T("Paused"));
                }
                else
                    RefreshChordHints(pausedCursor);
            }
            return;
        }
        PracticeStatus.IsVisible = false;
        AudioRecoveryButton.IsVisible = false;
        if ((tuningChanged || stringsChanged) && _sourceTrack is { } track && _cursor is { } current)
        {
            var cursor = new PracticeCursor(track);
            cursor.SeekToBeat(current.Current.Beat);
            var showingPractice = PracticePage.IsVisible;
            LoadTrack(cursor);
            if (!showingPractice)
                ShowLibrary();
            else if (stringsChanged)
                SaveBookmark();
        }
        else if (_cursor is { } cursor)
            RefreshNote(cursor);
    }

    private void RefreshChordHints(PracticeCursor cursor)
    {
        if (_notePreview is not null)
            return;

        if (_practiceSession?.Tempo is { } tempo)
        {
            var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            RefreshTempoChordHints(cursor, tempo.DisplayBeatAt(now));
        }
        else
            ShowChordHints(_chordHints?.At(cursor.Index) ?? (null, null));
    }

    private void RefreshTempoChordHints(PracticeCursor cursor, double beat) => RefreshChordHintsAtBeat(
        Math.Max(beat, cursor.LoopBeats?.Start ?? 0),
        cursor.LoopBeats?.End ?? cursor.Track.MeasureBoundary(cursor.Track.MeasureCount));

    private void RefreshChordHintsAtBeat(double beat, double endBeat) =>
        ShowChordHints(_chordHints?.AtBeat(beat, endBeat) ?? (null, null));

    private void ShowChordHints((ChordShape? Current, ChordShape? Next) hints)
    {
        var (shape, nextShape) = hints;
        var display = (shape, nextShape, Language, _preferences.HideChordHints);
        if (_shownChordHints == display)
            return;
        _shownChordHints = display;

        ChordCard.IsVisible = shape is not null && !_preferences.HideChordHints;
        ChordName.Text = shape?.Name is { } currentName ? DisplayAccidentals(currentName) : null;
        ChordFingering.ShowShape(shape);
        NextChordCard.IsVisible = nextShape is not null && !_preferences.HideChordHints;
        ChordHintsPanel.IsVisible = ChordCard.IsVisible || NextChordCard.IsVisible;
        NextChordName.Text = nextShape?.Name is { } nextName ? DisplayAccidentals(nextName) : null;
        NextChordFingering.ShowShape(nextShape, shape);
    }

    private void RefreshNote(PracticeCursor cursor, bool follow = false)
    {
        RefreshChordHints(cursor);
        var note = cursor.Current;
        var measure = cursor.Track.MeasureAt(note.Beat) + 1;
        var fret = note.Fret == 0 ? T("відкрита") : T("лад {0}", note.Fret);
        CurrentNote.Text = (cursor.UnsupportedTechnique, cursor.Chord) switch
        {
            _ when !cursor.HasPracticeSteps => T("NoPracticeNotes"),
            ({ } technique, _) when note.Bend is { } bend && note.BendContour is [> 0, ..] =>
                T("Почніть із підтяжки на {0} · пропустіть: {1}", BendNotation.Amount(bend with { Semitones = note.BendContour[0] }), T(technique)),
            ({ } technique, _) when note.Bend is { } bend =>
                T("{0} · пропустіть: {1}", BendNotation.Symbol(bend), T(technique)),
            ({ } technique, _) => T("У цьому режимі пропустіть: {0}", T(technique)),
            _ when cursor.IsPartialHarmonic && note.NaturalHarmonicMidi is not null =>
                T("PartialHarmonicPrompt", cursor.Track.SoundingPitch(note), note.StringNumber, note.Fret),
            _ when cursor.IsPartialHarmonic =>
                T("PartialHarmonicNotePrompt", cursor.Track.SoundingPitch(note), note.StringNumber, fret),
            (_, { AcceptsBendPeak: true }) when cursor.IsBendChord => T("BendChordOpeningOrPeak"),
            _ when cursor.IsBendChord => T("BendChordOpening"),
            _ when cursor.IsUnison => T("UnisonPrompt", cursor.Track.SoundingPitch(note)),
            (_, null) when cursor.IsMixedStrum => T("MixedSingleStrumPrompt", cursor.Track.SoundingPitch(note)),
            _ when cursor.IsMixedStrum => T("MixedChordStrumPrompt"),
            (_, { AllowsMutedStrum: true }) => T("Приглушений удар · зіграйте підсвічені струни"),
            _ when cursor.IsSingleMutedNote => T("MutedSingleString", note.StringNumber),
            (_, { IsOctave: true }) => T("Октава · перевіряється нижня нота"),
            (_, { IsPowerChord: true }) => T("Паверкорд · зіграйте підсвічені ноти"),
            (_, { Pitches.Count: > 2 }) => T("Акорд · зіграйте підсвічені струни"),
            (_, { }) => T("Дві ноти · зіграйте їх разом"),
            _ when note.Bend is { Motion: BendMotion.Other } && cursor.BendTargets.Count > 0 =>
                T("BendPitchSequence", string.Join(" → ", cursor.BendTargets.Select(offset =>
                    BendNotation.Tones(new StringBend(offset, BendMotion.Other)))), note.StringNumber, fret),
            _ when note.Bend is { } bend => bend.Motion == BendMotion.RiseAndRelease
                ? T("Бенд {0} і назад · струна {1}, {2}", BendNotation.Amount(bend), note.StringNumber, fret)
                : T("Бенд {0} вгору · струна {1}, {2}", BendNotation.Amount(bend), note.StringNumber, fret),
            _ when note.NaturalHarmonicMidi is not null =>
                T("Флажолет {0} · легко торкніться струни {1} над ладом {2}", cursor.Track.SoundingPitch(note), note.StringNumber, note.Fret),
            _ when note.Legato is { } legato =>
                T("{0} · струна {1}, {2}", legato.IsHammerOn ? "H · Hammer-on" : "P · Pull-off", note.StringNumber, fret),
            _ => T("{0}  ·  струна {1}  ·  {2}", cursor.Track.SoundingPitch(note), note.StringNumber, fret)
        };
        if (cursor.Chord is null && _chordHints?.FingerAt(note) is { } finger)
            CurrentNote.Text += $" · {T(note.LeftHandFinger.HasValue ? "LeftHandFinger" : "SuggestedLeftHandFinger", ChordDiagram.FingerName(finger))}";
        var palmMuted = false;
        var letRing = false;
        for (var index = cursor.Index; index < cursor.Track.Notes.Count && cursor.Track.Notes[index].Beat == note.Beat; index++)
        {
            if (cursor.Track.Notes[index].IsGraceNote)
                continue;
            palmMuted |= cursor.Track.Notes[index].IsPalmMuted;
            letRing |= cursor.Track.Notes[index].IsLetRing;
        }
        if (palmMuted)
            CurrentNote.Text += " · PM";
        if (letRing)
            CurrentNote.Text += " · let ring";
        if (cursor.FollowsSamePitchOnDifferentString)
            CurrentNote.Text += $" · {T("SamePitchDifferentString")}";
        if (cursor.HasPracticeSteps && cursor.UnsupportedTechnique is null)
        {
            CurrentNote.Text = cursor.Chord is { } chord && note.Bend is null && !cursor.IsMixedStrum
                ? $"{T("PracticeExpected", string.Join(" + ", chord.Pitches.Select(GuitarTuning.PitchName)))} · {CurrentNote.Text}"
                : T("PracticeExpected", CurrentNote.Text);
        }
        CurrentNote.Text = DisplayAccidentals(CurrentNote.Text ?? "");
        PositionText.Text = T("NotePosition", cursor.Index + 1, cursor.Track.Notes.Count);
        UpdateTimeline(measure, cursor.Track.MeasureCount);
        UpdateSpeedDisplay(note.Beat);
        UpdatePracticeControls();
        TabView.ShowNote(cursor.Track, cursor.Index, follow);
    }

    private void UpdateTimeline(int measure, int measureCount)
    {
        _updatingTimeline = true;
        SongPosition.Maximum = measureCount;
        SongPosition.Value = measure;
        SongPositionText.Text = $"{measure} / {measureCount}";
        _updatingTimeline = false;
    }

    private (int First, int Last) SelectedLoopMeasures =>
        ((int)(LoopStart.Value ?? 1) - 1, (int)(LoopEnd.Value ?? 1) - 1);

    private void UpdateLoopHighlight()
    {
        var range = SelectedLoopMeasures;
        var activeRange = LoopEnabled.IsChecked == true && range.First <= range.Last;
        SaveClipButton.IsVisible = activeRange && _currentSongId is not null;
        TabView.ShowLoopMeasures(activeRange ? range : null);
        LoopRange.IsVisible = activeRange;
        if (activeRange && _cursor is { } cursor)
            LoopRange.ShowRange(range.First, range.Last, cursor.Track.MeasureCount);
        UpdatePreviewControls();
        UpdateAutoTempoControls();
        UpdateChordDrillButton();
    }

    private void SetLoopStartHere(object? sender, RoutedEventArgs args)
    {
        LoopStart.Value = (int)SongPosition.Value;
        if (LoopStart.Value > LoopEnd.Value)
            LoopEnd.Value = LoopStart.Value;
        LoopEnabled.IsChecked = true;
    }

    private void SetLoopEndHere(object? sender, RoutedEventArgs args)
    {
        LoopEnd.Value = (int)SongPosition.Value;
        if (LoopEnd.Value < LoopStart.Value)
            LoopStart.Value = LoopEnd.Value;
        LoopEnabled.IsChecked = true;
    }

    private void PreviewTabPosition(double beat)
    {
        if (_cursor is { } cursor)
            UpdateTimeline(cursor.Track.MeasureAt(beat) + 1, cursor.Track.MeasureCount);
    }

    private void SeekToNote(double beat)
    {
        if (_cursor is not { } cursor || _practiceBusy || _importBusy)
            return;

        var previous = cursor.Index;
        cursor.SeekToBeat(beat);
        if (cursor.Index > previous)
            _attemptKey = null;
        ManualPositionChanged(cursor, rewind: cursor.Index < previous);
    }

    private void TimelineValueChanged()
    {
        if (_updatingTimeline || _cursor is not { } cursor || TabView.IsDragging || _practiceBusy || _importBusy)
            return;

        if (SongPosition.IsSeeking)
        {
            var measure = (int)SongPosition.Value;
            SongPositionText.Text = $"{measure} / {cursor.Track.MeasureCount}";
            TabView.PreviewBeat(cursor.Track.MeasureBoundary(measure - 1));
        }
        else
            SeekToSelectedMeasure();
    }

    private void SeekToSelectedMeasure()
    {
        if (_cursor is not { } cursor || _practiceBusy || _importBusy || TabView.IsDragging)
            return;

        var previous = cursor.Index;
        cursor.SeekToMeasure((int)SongPosition.Value - 1);
        if (cursor.Index > previous)
            _attemptKey = null;
        ManualPositionChanged(cursor, rewind: cursor.Index < previous);
    }

    private void UpdateZoom(int change)
    {
        _zoom = Math.Clamp(_zoom + change, MinimumZoom, MaximumZoom);
        ZoomValue.Text = $"{_zoom}%";
        ZoomOutButton.IsEnabled = _zoom > MinimumZoom;
        ZoomInButton.IsEnabled = _zoom < MaximumZoom;
        TabView.SetZoom(_zoom / 100.0);
    }

    private void MovePrevious()
    {
        if (_cursor is { } cursor && cursor.MovePrevious())
            ManualPositionChanged(cursor, rewind: true);
    }

    private async Task MoveNextAsync()
    {
        if (_cursor is not { } cursor || _practiceBusy)
            return;
        if (_practiceSession is { } session)
        {
            var outcome = cursor.UnsupportedTechnique is null ? PracticeOutcome.Missed : PracticeOutcome.Unsupported;
            session.Summary.Record(cursor.Current.Beat, outcome);
            if (outcome == PracticeOutcome.Missed)
                TabView.SetResult(cursor.Current.Beat, accepted: false);
        }

        if (cursor.MoveNext())
            ManualPositionChanged(cursor);
        else if (_practiceSession?.RestartWaitLoop() == true)
        {
            TabView.ClearResults();
            RefreshNote(cursor);
            SetPracticeStatus(T("LoopRestarted"));
        }
        else if (_practiceSession is not null)
            await StopPracticeAsync(T("Останню ноту пропущено. Практику завершено."), completed: true);
    }

    private void MovePreviousMeasure()
    {
        if (_cursor is { } cursor && cursor.MovePreviousMeasure())
            ManualPositionChanged(cursor, rewind: true);
    }

    private void Restart()
    {
        TabView.ClearResults();
        if (_cursor is { } cursor && (cursor.Restart() || _practiceSession is not null))
            ManualPositionChanged(cursor, rewind: true);
    }

    private async void HandleNavigationKey(object? sender, KeyEventArgs e)
    {
        if (BrowserSettingsOverlay.IsVisible)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (BrowserSettingsContent.Content is not PracticeSettingsView view || !view.HandleLibraryEscape())
                    CloseBrowserSettings();
            }
            return;
        }
        if (LibraryPage.IsVisible && !_practiceBusy)
        {
            await LibraryPage.HandleKeyAsync(e);
            return;
        }

        if (!PracticePage.IsVisible || e.KeyModifiers != KeyModifiers.None || _practiceBusy || IsSeeking ||
            SongPosition.IsKeyboardFocusWithin || SpeedControls.IsKeyboardFocusWithin || LoopControls.IsKeyboardFocusWithin ||
            PracticeModePicker.IsKeyboardFocusWithin || MetronomePicker.IsKeyboardFocusWithin ||
            AutoTempoEnabled.IsKeyboardFocusWithin || TrackButton.IsKeyboardFocusWithin || FollowRepeats.IsKeyboardFocusWithin ||
            SectionStrip.IsKeyboardFocusWithin || PlayScoreParts.IsKeyboardFocusWithin ||
            SimplifiedTechniques.IsKeyboardFocusWithin)
            return;

        if (e.Key == Key.Space && PracticeButton.IsEnabled && e.Source is not (Button or TextBox or ComboBox))
        {
            e.Handled = true;
            await ActivatePracticeAsync();
            return;
        }

        if (_practiceSession?.Tempo is not null ||
            e.Key is not (Key.Left or Key.Right or Key.Home or Key.PageUp))
            return;

        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left: MovePrevious(); break;
            case Key.Right: await MoveNextAsync(); break;
            case Key.Home: Restart(); break;
            case Key.PageUp: MovePreviousMeasure(); break;
        }
    }

    private void PreviousClicked(object? sender, RoutedEventArgs e) => MovePrevious();
    private async void NextClicked(object? sender, RoutedEventArgs e) => await MoveNextAsync();
    private async void RestartClicked(object? sender, RoutedEventArgs e)
    {
        if (_practiceSession is { IsPaused: true })
            await RestartSessionAsync();
        else
            Restart();
    }
    private void ZoomInClicked(object? sender, RoutedEventArgs e) => UpdateZoom(ZoomStep);
    private void ZoomOutClicked(object? sender, RoutedEventArgs e) => UpdateZoom(-ZoomStep);
}
