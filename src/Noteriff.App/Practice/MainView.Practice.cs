using Avalonia;
using Avalonia.Controls;
using System.Diagnostics;
using static Noteriff.App.Localization.UiText;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Noteriff.App.Audio;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Practice;

public sealed partial class MainView
{
    private readonly DispatcherTimer _practiceTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(OperatingSystem.IsBrowser() ? 33 : 20)
    };
    private PracticeSession? _practiceSession;
    private PracticeAttemptKey? _attemptKey;
    private bool _practiceBusy;
    private bool _closeWhenPracticeStops;
    private bool _updatingSpeedControls;
    private double _speedPercent = 100;
    private double _originalBpm = 120;
    private double _shownBpm;

    private void InitializePracticeControls()
    {
        SizeChanged += (_, args) =>
        {
            var showListenCaption = args.NewSize.Width >= 700;
            PreviewCaption.IsVisible = showListenCaption;
            PreviewButton.Width = showListenCaption ? 124 : 44;
            UpdatePracticeToolbar(args.NewSize.Width);
            if (OperatingSystem.IsBrowser() || App.IsNativeMobile)
            {
                UpdateMobilePracticeFooter(args.NewSize);
            }
            PracticeControlsScroll.Width = Math.Min(400, Math.Max(200, args.NewSize.Width - 48));
            PracticeControlsScroll.MaxHeight = Math.Max(100, args.NewSize.Height - 90);
            TrackOptionsScroll.Width = Math.Clamp(args.NewSize.Width - 32, 120, 360);
            TrackOptionsScroll.MaxHeight = Math.Clamp(args.NewSize.Height - 96, 56, 320);
        };
        TrackHeading.SizeChanged += (_, args) => UpdateTrackHeadingWidth(args.NewSize.Width);
        _practiceTimer.Tick += PracticeTick;
        PracticeModePicker.SelectionChanged += async (_, _) =>
        {
            if (_practiceSession is not null && !_practiceBusy)
            {
                await StopPracticeAsync(T("Практику завершено."), showSummary: false);
                await StartDefaultListeningAsync();
            }
            UpdatePracticeControls();
        };
        AutoTempoEnabled.IsCheckedChanged += (_, _) => _practiceSession?.SetAutoTempo(AutoTempoEnabled.IsChecked == true);
        SpeedSlider.ValueChanged += (_, _) =>
        {
            if (!_updatingSpeedControls)
                SetPracticeSpeed(SpeedSlider.Value * 100 / _originalBpm);
        };
    }

    internal void UpdateMobilePracticeFooter(Size size)
    {
        var compact = size.Width > size.Height && size.Height <= 420;
        var sideBySide = compact && size.Height < 250 && size.Width >= 480;
        var statusLineHeight = new GridLength(compact ? 18 : 22);
        PracticePage.Margin = new Thickness(8, 8, 8, compact ? 2 : 8);
        RecognitionFooter.SetValue(TextBlock.FontSizeProperty, compact ? 13 : 15);
        RecognitionLines.RowDefinitions[0].Height = RecognitionLines.RowDefinitions[1].Height = statusLineHeight;
        PracticeFooter.RowDefinitions[1].Height = sideBySide ? new GridLength(0) : GridLength.Auto;
        PracticeFooter.ColumnDefinitions[1].Width = sideBySide ? GridLength.Star : new GridLength(0);
        PracticeFooter.RowSpacing = sideBySide ? 0 : compact ? 2 : 4;
        Grid.SetRow(RecognitionFooter, sideBySide ? 0 : 1);
        Grid.SetColumn(RecognitionFooter, sideBySide ? 1 : 0);
    }

    private void UpdatePracticeToolbar(double width)
    {
        var wrap = width < (TrackButton.IsVisible ? 620 : 460) &&
            (TrackButton.IsVisible || OperatingSystem.IsBrowser() || App.IsNativeMobile);
        Grid.SetRow(PracticeTransport, wrap ? 1 : 0);
        Grid.SetColumn(PracticeTransport, wrap ? 0 : 3);
        Grid.SetColumnSpan(PracticeTransport, wrap ? 6 : 1);
        PracticeTransport.Margin = wrap ? new Avalonia.Thickness(0, 4, 0, 0) : default;
        UpdateTrackHeadingWidth(TrackHeading.Bounds.Width);
    }

    private void UpdateTrackHeadingWidth(double width)
    {
        ExerciseTitle.MaxWidth = TrackButton.IsVisible ? width * .4 : Math.Max(0, width - 6);
        TrackButton.MaxWidth = Math.Clamp(width * .6, 44, 260);
    }

    private void SetPracticeSpeed(double percent)
    {
        _speedPercent = Math.Clamp(percent, TempoPractice.MinimumSpeedPercent, TempoPractice.MaximumSpeedPercent);
        AutoTempoEnabled.IsChecked = false;
        if (_practiceSession is { Tempo: { } tempo } session)
        {
            if (_attemptKey?.SpeedPercent != _speedPercent)
                _attemptKey = null;
            var previousIndex = _cursor?.Index ?? 0;
            session.TickTempo(ShowTempoResult, TabView.ClearResults);
            session.SetSpeed(_speedPercent);
            RefreshTempo(tempo, previousIndex);
        }
        else
            UpdateSpeedDisplay(_cursor?.Current.Beat ?? 0);
    }

    private void ResetTempoClicked(object? sender, RoutedEventArgs args) => SetPracticeSpeed(100);

    private void UpdateSpeedDisplay(double beat)
    {
        var originalBpm = _cursor?.Track.Tempo.BeatsPerMinuteAt(beat) ?? 120;
        var originalChanged = originalBpm != _originalBpm;
        _originalBpm = originalBpm;
        var bpm = RoundedBpm(_speedPercent);
        if (originalChanged || SpeedSlider.Value != bpm)
        {
            _updatingSpeedControls = true;
            if (originalChanged)
            {
                SpeedSlider.Minimum = RoundedBpm(TempoPractice.MinimumSpeedPercent);
                SpeedSlider.Maximum = RoundedBpm(TempoPractice.MaximumSpeedPercent);
            }
            SpeedSlider.Value = bpm;
            _updatingSpeedControls = false;
        }
        if (_shownBpm == bpm)
            return;

        _shownBpm = bpm;
        var caption = $"{bpm:0} BPM";
        SpeedValue.Text = caption;
        TempoSpeedButton.Content = caption;
    }

    private double RoundedBpm(double percent) =>
        Math.Max(1, Math.Round(_originalBpm * (percent / 100), MidpointRounding.AwayFromZero));

    private void OpenPracticeMenuClicked(object? sender, RoutedEventArgs args) =>
        PracticeOptionsButton.Flyout?.ShowAt(PracticeOptionsButton);

    private async void PracticeClicked(object? sender, RoutedEventArgs args) => await ActivatePracticeAsync();

    private Task ActivatePracticeAsync()
    {
        PracticeOptionsButton.Flyout?.Hide();
        if (_notePreview is { } preview)
        {
            preview.Cancel();
            return Task.CompletedTask;
        }
        if (_practiceSession is null)
            return StartPracticeAsync(PracticeModePicker.SelectedIndex == 1 ? _speedPercent : null);

        TogglePracticePause();
        return Task.CompletedTask;
    }

    private async Task StartPracticeAsync(double? speedPercent)
    {
        if (!PracticePage.IsVisible || !_tuningCompatible || _audioInput is not { } input || _audioLogger is not { } logger ||
            _cursor is not { HasPracticeSteps: true } cursor ||
            _practiceSession is not null || _practiceBusy || _importBusy)
        {
            return;
        }

        var previousBeat = cursor.Current.Beat;
        var range = SelectedLoopMeasures;
        if (LoopEnabled.IsChecked == true && !cursor.TrySetLoop(range.First, range.Last))
        {
            SetPracticeStatus(T("InvalidLoopRange"));
            return;
        }

        _practiceBusy = true;
        AudioRecoveryButton.IsVisible = false;
        UpdatePracticeControls();
        try
        {
            var setup = _preferences.ResolveAudio(input);
            ToolTip.SetTip(PracticeInputLevel, T("PracticeDeviceChannel", setup.Device.Name, setup.ChannelIndex + 1));
            var loopEnabled = LoopEnabled.IsChecked == true;
            var attemptKey = _currentSongId is { } id
                ? new PracticeAttemptKey(id, _loadedTrackIndex,
                    loopEnabled ? range.First : cursor.Track.MeasureAt(cursor.Current.Beat),
                    loopEnabled ? range.Last : cursor.Track.MeasureCount - 1,
                    cursor.Current.Beat, string.Join(",", cursor.Track.OpenPitches), speedPercent,
                    speedPercent is null ? 0 : setup.InputLatencyMs, FollowRepeats.IsChecked == true,
                    _stringMask == TablatureTrack.AllStringsMask ? 0 : _stringMask, SimplifiedTechniques.IsChecked == true)
                : null;
            var metronome = MetronomePicker.SelectedIndex switch
            {
                1 => MetronomeMode.CountIn,
                2 => MetronomeMode.Throughout,
                _ => MetronomeMode.Silent
            };
            var playParts = speedPercent is not null && PlayScoreParts.IsChecked == true;
            _practiceSession = await PracticeSession.StartAsync(input, cursor, setup, logger, speedPercent, metronome,
                loopEnabled && AutoTempoEnabled.IsChecked == true, _preferences.Mix, playParts, playParts ? BackingNotes() : null,
                SelectedProgram());
            _attemptKey = attemptKey;
            TabView.ClearResults();
            RefreshNote(cursor);
            if (_practiceSession.Tempo is { } tempo)
            {
                TabView.FollowTempo(tempo.DisplayBeatAt);
                RefreshTempo(tempo, cursor.Index);
            }
            else if (input is LayoutPreviewAudioInput)
                SetPracticeStatus(T("BrowserMicrophoneNeedsHttps"));
            else
                PracticeStatus.IsVisible = false;
            UpdateRecognitionFeedback(_practiceSession);
            if (input is not LayoutPreviewAudioInput || _practiceSession.Tempo is not null)
                _practiceTimer.Start();
        }
        catch (Exception error)
        {
            cursor.ClearLoop();
            cursor.SeekToBeat(previousBeat);
            RefreshNote(cursor);
            logger.LogWarning(error, "Could not start practice capture.");
            SetPracticeStatus(error is AudioDeviceUnavailableException
                ? error.Message
                : T("PracticeInputOpenFailed", error.HResult));
            AudioRecoveryButton.IsVisible = true;
        }
        finally
        {
            _practiceBusy = false;
            UpdatePracticeControls();
            if (_closeWhenPracticeStops && DesktopWindow is { } window)
                Dispatcher.UIThread.Post(window.Close);
        }
    }

    private async void PracticeTick(object? sender, EventArgs args)
    {
        if (_practiceSession is not { } session || _cursor is not { } cursor)
            return;

        if (session.Failure is { } error)
        {
            _audioLogger?.LogWarning(error, "Practice capture stopped unexpectedly.");
            await StopPracticeAsync(error is AudioDeviceUnavailableException
                ? error.Message : T("Аудіопотік перервано. Код 0x{0:X8}.", error.HResult));
            AudioRecoveryButton.IsVisible = true;
            return;
        }
        if (IsSeeking)
            return;

        if (session.Tempo is { } tempo)
        {
            if (!tempo.IsPaused)
            {
                var previousIndex = cursor.Index;
                session.TickTempo(ShowTempoResult, TabView.ClearResults);
                RefreshTempo(tempo, previousIndex);
                if (_audioInput is not LayoutPreviewAudioInput)
                    UpdateRecognitionFeedback(session);
                if (tempo.IsComplete)
                    await StopPracticeAsync(T("Вправу завершено. Зіграно: {0} · пропущено: {1}.", tempo.Accepted, tempo.Missed), completed: true);
            }
            return;
        }

        while (session.TryReadAccepted(out var hit))
        {
            if (hit.Looped)
            {
                TabView.ClearResults();
                RefreshNote(cursor);
                PracticeStatus.IsVisible = false;
                UpdateRecognitionFeedback(session);
                return;
            }
            TabView.SetResult(hit.Note.Beat, accepted: true);
            var accepted = hit.Chord switch
            {
                { AllowsMutedStrum: true } => T("приглушений удар"),
                { IsOctave: true } => T("октаву за нижньою нотою"),
                { IsPowerChord: true } => T("паверкорд"),
                { Pitches.Count: > 2 } => T("акорд"),
                { } => T("дві ноти"),
                _ when hit.Note.IsDead => T("приглушений удар"),
                _ when hit.Note.Bend is not null => T("бенд"),
                _ => cursor.Track.SoundingPitch(hit.Note)
            };
            if (session.IsComplete)
            {
                await StopPracticeAsync(T("Прийнято {0}. Вправу завершено.", accepted), completed: true);
                return;
            }

            RefreshNote(cursor, follow: true);
            PracticeStatus.IsVisible = false;
        }

        UpdateRecognitionFeedback(session);
        if (!session.IsPaused && session.InputHarmonicReading is { } harmonic)
        {
            SetPracticeStatus(DescribeHarmonic(harmonic));
        }
        else if (!session.IsPaused && cursor.Current.NaturalHarmonicMidi is not null &&
            session.HeardHarmonicPitch is { } harmonicPitch)
        {
            var status = DisplayAccidentals(T("Чую {0} · ціль {1}", harmonicPitch.NoteName, cursor.Track.SoundingPitch(cursor.Current)));
            if (PracticeStatus.Text != status)
                SetPracticeStatus(status);
        }
    }

    private void UpdateRecognitionFeedback(PracticeSession session)
    {
        UpdateBendFeedback(session.BendFeedback);
        var onnx = session.UsesBasicPitchForCurrentStep;
        var input = session.InputReading;
        PracticeInputLevel.Value = Math.Clamp(input?.LevelDbfs ?? -90, -90, 0);
        var heard = onnx ? session.HeardBasicPitch :
            input?.Chord is { } chord ? string.Join(" + ", chord.Pitches.Select(GuitarTuning.PitchName)) :
            input?.Pitch is { } reading && reading.Confidence >= _preferences.PitchSettings.MinimumConfidence ? reading.NoteName : null;
        if (!onnx && session.InputChordReading is { } voicing &&
            (voicing.Pitches.Any(pitch => pitch.HasPeak || pitch.HasWeakSupport) || voicing.UnexpectedOpenPitches.Count > 0))
        {
            var clear = voicing.Pitches.Count(pitch => pitch.HasIndependentEvidence);
            PracticeHeardPitch.Text = T("PracticeChordVoicesHeard", clear, voicing.Pitches.Sum(pitch => pitch.WrittenVoices));
            var unclear = voicing.Pitches.Where(pitch => !pitch.HasIndependentEvidence || pitch.WrittenVoices > 1)
                .Select(pitch => GuitarTuning.PitchName(pitch.Midi));
            var names = string.Join(", ", unclear);
            var unexpected = string.Join(", ", voicing.UnexpectedOpenPitches.Select(GuitarTuning.PitchName));
            var hint = string.Join('\n', new[]
            {
                names.Length == 0 ? null : T("PracticeChordVoicesUnclear", names),
                unexpected.Length == 0 ? null : T("PracticeUnexpectedOpenPitches", unexpected)
            }.Where(text => text is not null));
            ToolTip.SetTip(PracticeHeardPitch, hint.Length == 0 ? null : DisplayAccidentals(hint));
        }
        else
        {
            PracticeHeardPitch.Text = T("PracticeLastHeard", DisplayAccidentals(heard ?? "—"));
            ToolTip.SetTip(PracticeHeardPitch, session.InputHarmonicReading is { } harmonic ?
                DescribeHarmonic(harmonic) : null);
        }
        if (session.InputChordReading is { } diagramVoicing &&
            diagramVoicing.Pitches.Any(pitch => pitch.HasPeak || pitch.HasWeakSupport))
            UpdateChordDiagramEvidence(diagramVoicing);
        else
            ChordFingering.ShowVoiceEvidence(0, 0);
        PracticeEngine.IsVisible = true;
        var layoutPreview = _audioInput is LayoutPreviewAudioInput;
        PracticeEngine.Text = T(layoutPreview ? "LayoutPreviewAudio" :
            onnx ? "BasicPitchActive" : "ClassicRecognition");
        ToolTip.SetTip(PracticeEngine, layoutPreview ? T("BrowserMicrophoneNeedsHttps") :
            session.BasicPitchUnavailable ? T("BasicPitchUnavailable") : null);
        PracticeAttackPrompt.IsVisible = !layoutPreview && session.WaitingForAttack;
    }

    private static string DescribeHarmonic(HarmonicReading harmonic) => DisplayAccidentals(
        T(harmonic.MatchesWrittenPitch ? "PracticeHarmonicFeedback" : "PracticeHarmonicPitchMismatch",
            harmonic.Pitch.NoteName, T(harmonic.HasTechniqueEvidence ? "HarmonicTechniqueEvidence" :
                harmonic.HasModalEvidence ? "HarmonicSpectrumFits" : "HarmonicSpectrumUnclear")));

    private void UpdateBendFeedback(BendAttempt? attempt)
    {
        var compact = Bounds.Width < 700 || Bounds.Height < 500;
        var peak = attempt?.StablePeak();
        BendFeedbackCard.IsVisible = attempt is not null && (peak.HasValue || attempt.Finished) &&
            (!compact || attempt.Finished);
        if (!BendFeedbackCard.IsVisible || attempt is null)
        {
            BendPlot.ShowAttempt(null);
            return;
        }

        BendFeedbackCard.Width = compact ? 152 : 186;
        var peakText = peak is double observed
            ? T("PracticeBendPeak", 100 * (observed - attempt.Written.Max(point => point.Semitones)))
            : null;
        var assessment = attempt.Assessment;
        BendFeedbackLabel.Text = attempt.Accepted ? T("BendAccepted") :
            !attempt.Finished ? peakText : T(assessment?.Issue switch
            {
                BendIssue.Attack => "BendAttack",
                BendIssue.Opening => "BendOpening",
                BendIssue.TooLow => "BendTooLow",
                BendIssue.TooHigh => "BendTooHigh",
                BendIssue.Hold => "BendHold",
                BendIssue.Release => "BendRelease",
                BendIssue.Companion => "BendCompanion",
                _ => "BendUnclear"
            });
        var detail = attempt.Finished && !attempt.Accepted && assessment is
            { ErrorCents: double error, ToleranceCents: double tolerance, Issue: BendIssue.Opening or BendIssue.TooLow or BendIssue.TooHigh or BendIssue.Release }
            ? T("BendCheckpointError", error, tolerance) : peakText;
        if (attempt.Finished && !attempt.Accepted && assessment?.StringNumber is int course && course != attempt.Note.StringNumber)
            detail = T("BendFeedbackString", course, detail ?? "");
        BendFeedbackDetail.Text = detail;
        BendFeedbackDetail.IsVisible = attempt.Finished && !string.IsNullOrEmpty(detail);
        BendPlot.IsVisible = peak.HasValue;
        BendPlot.ShowAttempt(peak.HasValue ? attempt : null);
    }

    private void UpdateChordDiagramEvidence(ChordReading voicing)
    {
        var clear = 0;
        var unclear = 0;
        if (_cursor is { } cursor && _chordHints?.At(cursor.Index).Current is { } shape && !shape.IsArpeggio &&
            Equals(shape, _shownChordHints.Current))
            for (var index = 0; index < shape.Strings.Count; index++)
            {
                if (shape.Strings[index].Fret is not int fret)
                    continue;
                var stringIndex = shape.Strings.Count - 1 - index;
                var midi = cursor.Track.OpenPitches[stringIndex] + fret;
                var pitch = voicing.Pitches.FirstOrDefault(pitch => pitch.Midi == midi);
                if (pitch.WrittenVoices == 0)
                    continue;
                if (pitch is { HasIndependentEvidence: true, WrittenVoices: 1 })
                    clear |= 1 << index;
                else
                    unclear |= 1 << index;
            }
        ChordFingering.ShowVoiceEvidence(clear, unclear);
    }

    private void ShowTempoResult(TempoResult result)
    {
        if (result.Outcome is PracticeOutcome.Accepted or PracticeOutcome.Missed)
            TabView.SetResult(result.Beat, result.Outcome == PracticeOutcome.Accepted);
    }

    private void RefreshTempo(TempoPractice tempo, int previousIndex)
    {
        if (_cursor is not { } cursor)
            return;

        if (cursor.Index != previousIndex)
            RefreshNote(cursor);

        if (tempo.SpeedPercent != _speedPercent)
        {
            _attemptKey = null;
            _speedPercent = tempo.SpeedPercent;
        }

        var now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        var beat = tempo.DisplayBeatAt(now);
        if (cursor.Index == previousIndex && _notePreview is null)
            RefreshTempoChordHints(cursor, beat);
        if (tempo.IsPaused)
            TabView.FreezeTempo(beat);
        var measure = cursor.Track.MeasureAt(beat) + 1;
        if (SongPosition.Value != measure)
            UpdateTimeline(measure, cursor.Track.MeasureCount);
        UpdateSpeedDisplay(beat);

        var countIn = tempo.DisplayCountInAt(now);
        var status = countIn > 0 ? T("Приготуйтесь · {0}", countIn) :
            T("Гра в темпі · зіграно: {0} · пропущено: {1}", tempo.Accepted, tempo.Missed);
        if (_practiceSession?.MetronomeUnavailable == true)
            status += $" · {T("PracticeOutputUnavailable")}";
        if (PracticeStatus.Text != status || !PracticeStatus.IsVisible)
            SetPracticeStatus(status);
    }

    private void TogglePracticePause(bool showMenu = true)
    {
        if (_practiceSession is not { } session)
            return;

        if (session.IsPaused && session.Tempo is null && _cursor is { } cursor)
        {
            var (first, last) = SelectedLoopMeasures;
            (double, double)? requested = LoopEnabled.IsChecked == true
                ? (cursor.Track.MeasureBoundary(first), cursor.Track.MeasureBoundary(last + 1)) : null;
            if (requested != cursor.LoopBeats)
            {
                if (requested is null)
                    cursor.ClearLoop();
                else if (!cursor.TrySetLoop(first, last))
                {
                    SetPracticeStatus(T("InvalidLoopRange"));
                    PracticeOptionsButton.Flyout?.ShowAt(PracticeOptionsButton);
                    return;
                }

                _attemptKey = null;
                session.PositionChanged();
                TabView.ClearResults();
                RefreshNote(cursor);
            }
        }

        var previousIndex = _cursor?.Index ?? 0;
        if (session.Tempo is not null)
            session.TickTempo(ShowTempoResult, TabView.ClearResults);
        session.TogglePause();
        UpdatePracticeControls();
        UpdateRecognitionFeedback(session);
        if (session.Tempo is { } tempo)
        {
            if (!tempo.IsPaused)
                TabView.FollowTempo(tempo.DisplayBeatAt);
            RefreshTempo(tempo, previousIndex);
        }
        if (session.IsPaused)
        {
            SetPracticeStatus(T("Пауза."));
            if (showMenu)
                PracticeOptionsButton.Flyout?.ShowAt(PracticeOptionsButton);
        }
        else if (session.Tempo is null)
            SetPracticeStatus(T("Зіграйте підсвічену ноту заново."));
    }

    private void ManualPositionChanged(PracticeCursor cursor, bool rewind = false)
    {
        if (_practiceSession is { } session)
        {
            if (rewind)
                session.Summary.Rewind(cursor.Current.Beat);
            session.PositionChanged();
            if (!session.IsPaused)
                SetPracticeStatus(T("Зіграйте підсвічену ноту заново."));
        }

        RefreshNote(cursor);
    }

    private void TabTapped(object? sender, TappedEventArgs args)
    {
        if (_practiceSession is { IsPaused: false } && !_practiceBusy && !IsSeeking)
            TogglePracticePause();
    }

    private async Task RestartSessionAsync()
    {
        if (_practiceSession is not { IsPaused: true } session || _cursor is not { } cursor || _practiceBusy)
            return;
        PracticeOptionsButton.Flyout?.Hide();
        double? speed = session.Tempo is null ? null : _speedPercent;
        _attemptKey = null;
        await StopPracticeAsync(T("Практику завершено."), showSummary: false);
        if (_closeWhenPracticeStops)
            return;
        cursor.Restart();
        RefreshNote(cursor);
        await StartPracticeAsync(speed);
    }

    private async void ExitPracticeClicked(object? sender, RoutedEventArgs args)
    {
        if (_practiceSession is not { IsPaused: true } || _practiceBusy)
            return;
        PracticeOptionsButton.Flyout?.Hide();
        await StopPracticeAsync(T("Практику завершено."));
    }

    internal async void StopPracticeBeforeClosing(object? sender, WindowClosingEventArgs args)
    {
        SaveBookmark();
        if (_notePreview is { } preview)
        {
            args.Cancel = true;
            _closeWhenPracticeStops = true;
            preview.Cancel();
            return;
        }
        if (_practiceSession is null && !_practiceBusy)
            return;

        args.Cancel = true;
        _closeWhenPracticeStops = true;
        if (!_practiceBusy)
            await StopPracticeAsync(T("Практику завершено."));
    }

    private async Task StopPracticeAsync(string status, bool completed = false, bool showSummary = true)
    {
        if (_practiceSession is not { } session)
            return;

        _practiceBusy = true;
        _practiceSession = null;
        _cursor?.ClearLoop();
        _practiceTimer.Stop();
        if (session.Tempo is not null)
        {
            TabView.HideTempoPosition();
            if (_cursor is { } cursor)
                RefreshChordHints(cursor);
        }
        UpdatePracticeControls();
        SetPracticeStatus(status);
        try
        {
            await session.DisposeAsync();
        }
        catch (Exception error)
        {
            _audioLogger?.LogWarning(error, "Could not release practice capture.");
            SetPracticeStatus(T("Помилка під час завершення аудіосеансу. Код 0x{0:X8}.", error.HResult));
        }
        finally
        {
            _practiceBusy = false;
            UpdatePracticeControls();
        }

        var summary = session.Summary.Finish(completed);
        PracticeAttempt? previous = null;
        if (session.Failure is null && summary is not null && _attemptKey is { } key)
        {
            try
            {
                previous = new PracticeHistory(PracticeHistory.DefaultDirectory).Record(key, summary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _audioLogger?.LogWarning(error, "Could not save the practice attempt.");
            }
        }
        _attemptKey = null;
        UpdateBendFeedback(completed ? session.BendFeedback : null);
        if (_closeWhenPracticeStops)
        {
            if (DesktopWindow is { } window)
                Dispatcher.UIThread.Post(window.Close);
            return;
        }

        if (showSummary && session.Failure is null && summary is not null && DesktopWindow is { } owner)
        {
            PracticeOptionsButton.Flyout?.Hide();
            var dialog = new PracticeSummaryWindow(summary, timed: session.Tempo is not null, previous);
            owner.FitDialog(dialog);
            if (await dialog.ShowDialog<(int First, int Last)?>(owner) is { } range)
            {
                LoopStart.Value = range.First + 1;
                LoopEnd.Value = range.Last + 1;
                LoopEnabled.IsChecked = true;
                await StartPracticeAsync(session.Tempo is null ? null : _speedPercent);
            }
        }
    }

    private void UpdatePracticeControls()
    {
        var active = _practiceSession is not null;
        var paused = _practiceSession?.IsPaused == true;
        var timed = _practiceSession?.Tempo is not null;
        ResumeMenuButton.IsVisible = ExitPracticeButton.IsVisible = paused;
        PracticeActions.IsEnabled = !_practiceBusy && !_importBusy;
        LoopControls.IsEnabled = (!active || paused && !timed) && !_practiceBusy && !_importBusy && _cursor?.HasPracticeSteps == true;
        LoopRange.IsEnabled = LoopControls.IsEnabled;
        SectionStrip.IsEnabled = LoopControls.IsEnabled;
        TabView.IsEnabled = _cursor is not null && !_practiceBusy && !_importBusy;
        TabView.AllowSeeking = !active;
        SongPosition.IsEnabled = (!active || paused && !timed) && TabView.IsEnabled && _cursor?.Track.MeasureCount > 1;
        if (_isChordDrill)
            Avalonia.Automation.AutomationProperties.SetName(HomeButton, T("CloseSummary"));
        HomeButton.IsEnabled = !_importBusy && (!_practiceBusy || _notePreview is not null);
        PracticeModePicker.IsEnabled = PracticeSettingsButton.IsEnabled = TrackButton.IsEnabled = !_practiceBusy && !_importBusy;
        FollowRepeats.IsEnabled = TrackButton.IsEnabled && !active;
        SimplifiedTechniques.IsEnabled = FollowRepeats.IsEnabled && _sourceTrack is not null;
        PracticeButton.IsEnabled = !_practiceBusy && !_importBusy &&
            (active || _tuningCompatible && _audioInput is not null && _cursor?.HasPracticeSteps == true);
        SetIconAction(PracticeButton, PracticeIcon, active && !paused ? "IconPause" : "IconPlay",
            paused ? "Resume" : active ? "Pause" : "StartPractice");
        UpdatePreviewControls();
        SpeedControls.IsVisible = timed || !active && PracticeModePicker.SelectedIndex == 1;
        PracticeOptionsButton.IsEnabled = !_practiceBusy && !_importBusy || _notePreview is not null;
        TempoSpeedButton.IsVisible = SpeedControls.IsVisible;
        TempoSpeedButton.IsEnabled = PracticeOptionsButton.IsEnabled;
        MetronomePicker.IsVisible = SpeedControls.IsVisible && !App.IsNativeMobile;
        MetronomePicker.IsEnabled = FollowRepeats.IsEnabled;
        PlayScoreParts.IsVisible = SpeedControls.IsVisible && !App.IsNativeMobile;
        PlayScoreParts.IsEnabled = FollowRepeats.IsEnabled;
        UpdateAutoTempoControls();
        SpeedSlider.IsEnabled = !_practiceBusy && !_importBusy && (!active || timed);
        SlowerButton.IsEnabled = FasterButton.IsEnabled = ResetTempoButton.IsEnabled = SpeedSlider.IsEnabled;
        if (!active)
        {
            PracticeEngine.IsVisible = false;
            PracticeInputLevel.Value = -90;
            PracticeHeardPitch.Text = T("PracticeLastHeard", "—");
            ToolTip.SetTip(PracticeHeardPitch, null);
            ChordFingering.ShowVoiceEvidence(0, 0);
            PracticeAttackPrompt.IsVisible = false;
        }
        PreviousButton.IsEnabled = !timed && !_practiceBusy && _cursor?.CanMovePrevious == true;
        RestartButton.IsEnabled = paused || !timed && (active || _cursor?.CanMovePrevious == true);
        NextButton.IsEnabled = !timed && !_practiceBusy && (_cursor?.CanMoveNext == true || active);
        var nextLabel = T(active ? "SkipPracticeNote" : "NextNote");
        ToolTip.SetTip(NextButton, nextLabel);
        Avalonia.Automation.AutomationProperties.SetName(NextButton, nextLabel);
    }

    private void SetIconAction(Button button, TextBlock icon, string glyph, string label)
    {
        if (this.TryFindResource(glyph, out var resource))
            icon.Text = (string)resource!;
        var title = T(label);
        ToolTip.SetTip(button, title);
        Avalonia.Automation.AutomationProperties.SetName(button, title);
    }

    private void SetPracticeStatus(string text)
    {
        PracticeStatus.Text = DisplayAccidentals(text);
        PracticeStatus.IsVisible = true;
    }

    private void UpdateAutoTempoControls()
    {
        AutoTempoEnabled.IsVisible = PracticeModePicker.SelectedIndex == 1 && CanPreviewRange();
        AutoTempoEnabled.IsEnabled = !_practiceBusy && !_importBusy;
    }
}
