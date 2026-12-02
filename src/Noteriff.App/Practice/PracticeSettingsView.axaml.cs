using Avalonia.Controls;
using System.Diagnostics;
using static Noteriff.App.Localization.UiText;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Noteriff.App.Audio;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.App.Practice;

internal enum SettingsPage { General, TrackTuning, Audio }

public sealed partial class PracticeSettingsView : UserControl
{
    private readonly DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private IAudioInput? _input;
    private ILogger<PracticeSettingsWindow>? _logger;
    private IAudioInputSession? _session;
    private bool _busy;
    private PracticePreferences _preferences = new();
    private bool _soundOpened;
    private TablatureTrack? _track;
    private AudioInputDevice? _selectedDevice;
    private NoiseFloorMeasurement? _noiseMeasurement;
    private int? _suggestedGate;
    private readonly TranslateTransform _tunerOffset = new();
    private readonly Button[] _stringButtons = new Button[TablatureTrack.StringCount];
    private TunerTracker _tracker = new(GuitarTuning.Standard.OpenPitches);
    private IReadOnlyList<int> _tunerPitches = GuitarTuning.Standard.OpenPitches;

    private sealed record TuningChoice(string? Id, string Label)
    {
        public override string ToString() => Label;
    }

    internal event Action<PracticePreferences?>? CloseRequested;
    internal int StringMask { get; private set; } = TablatureTrack.AllStringsMask;
    private int _playableStrings;

    public PracticeSettingsView()
    {
        InitializeComponent();
        if (App.IsNativeMobile)
            RecordDiagnosticAudio.IsVisible = false;
        if (OperatingSystem.IsIOS())
            UseBasicPitch.IsVisible = false;
        if (OperatingSystem.IsBrowser())
            SettingsSections.Children.Move(SettingsSections.Children.IndexOf(DisplaySettings), 1);
        for (var number = TablatureTrack.StringCount; number >= 1; number--)
        {
            var button = new Button { Tag = number, Margin = new Avalonia.Thickness(2, 0) };
            button.Classes.Add("tuner-choice");
            button.Click += TunerStringClicked;
            _stringButtons[number - 1] = button;
            TunerStrings.Children.Add(button);
        }
        TunerMarker.RenderTransform = _tunerOffset;
        _meterTimer.Tick += MeterTick;
        NormalizeTuning.IsCheckedChanged += (_, _) => ShowTuning();
        SoundSettings.PropertyChanged += (_, args) =>
        {
            if (args.Property == Expander.IsExpandedProperty && SoundSettings.IsExpanded && InputSettings.IsVisible &&
                _input is not null && !_soundOpened)
            {
                _soundOpened = true;
                RefreshDevices();
            }
        };
    }

    internal void Configure(IAudioInput? input, ILogger<PracticeSettingsWindow>? logger,
        PracticePreferences preferences, TablatureTrack? track, SettingsPage page,
        int stringMask = TablatureTrack.AllStringsMask, bool editTrack = true)
    {
        _input = input;
        _logger = logger;
        _preferences = preferences;
        _track = track;
        _playableStrings = track?.Notes.Where(note => note.IsPracticeAttack)
            .Aggregate(0, (mask, note) => mask | (1 << (note.StringNumber - 1))) ?? 0;
        StringMask = stringMask;
        var trackTuning = page == SettingsPage.TrackTuning;
        CloseManageTabs();
        ManageTabsButton.IsVisible = Library is not null && page == SettingsPage.General;
        LanguagePicker.SelectedIndex = preferences.Language switch { "uk" => 0, "pl" => 2, _ => 1 };
        LanguageSettings.IsVisible = !trackTuning;
        DisplaySettings.IsVisible = MixerSettings.IsVisible = !trackTuning;
        MixerSettings.IsExpanded = false;
        TrackSettings.IsEnabled = editTrack;
        TrackSettings.IsExpanded = trackTuning;
        StringSettings.IsVisible = track is not null && !trackTuning;
        StringSettings.IsEnabled = editTrack;
        StringSettings.IsExpanded = false;
        StringChoices.Children.Clear();
        if (track is not null)
        {
            for (var number = 1; number <= TablatureTrack.StringCount; number++)
            {
                var choice = new CheckBox
                {
                    Content = T("PracticeStringNumber", number, DisplayAccidentals(track.StringLabel(number))),
                    Tag = 1 << (number - 1),
                    IsChecked = (stringMask & (1 << (number - 1))) != 0
                };
                choice.IsCheckedChanged += (_, _) => UpdateControls();
                StringChoices.Children.Add(choice);
            }
        }
        SoundSettings.IsVisible = !trackTuning;
        SoundSettings.IsEnabled = input is not null;
        DetectionSettings.IsExpanded = false;
        SoundSettings.Header = T(OperatingSystem.IsBrowser() && input is null ? "SoundUnavailableInPreview" :
            input is null ? "SoundAfterPractice" : "SoundSettings");
        InputSettings.IsVisible = InputFeedback.IsVisible = TunerControls.IsVisible = DetectionSettings.IsVisible = !trackTuning;
        GateInput.Value = (decimal)preferences.PitchSettings.NoiseGateDbfs;
        RecordDiagnosticAudio.IsChecked = preferences.RecordDiagnosticAudio;
        UseBasicPitch.IsChecked = preferences.BasicPitchEnabled;
        ShowTabNoteNames.IsChecked = preferences.ShowTabNoteNames;
        HideChordHints.IsChecked = preferences.HideChordHints;
        ClickVolume.Value = preferences.Mix.Click;
        PartVolume.Value = preferences.Mix.Part;
        BackingVolume.Value = preferences.Mix.Backing;
        ConfidenceInput.Value = (decimal)(preferences.PitchSettings.MinimumConfidence * 100);
        ToleranceInput.Value = (decimal)preferences.CentsTolerance;
        InputLatency.Maximum = PracticePreferences.MaximumInputLatencyMs;
        NormalizeTuning.IsChecked = preferences.NormalizeHalfStepDown;
        var tunings = new[] { new TuningChoice(null, T("FollowTrackTuning")) }
            .Concat(GuitarTuning.Presets.Select(tuning => new TuningChoice(tuning.Id, tuning.Name))).ToArray();
        TuningPresetPicker.ItemsSource = tunings;
        TuningPresetPicker.SelectedItem = tunings.FirstOrDefault(choice => choice.Id == preferences.TuningPresetId) ?? tunings[0];
        ShowTuning();
        SoundSettings.IsExpanded = page == SettingsPage.Audio;
        UpdateControls();
        SettingsScroll.Offset = default;
    }

    private void ShowTuning()
    {
        var tuningPreferences = _preferences with
        {
            NormalizeHalfStepDown = NormalizeTuning.IsChecked == true,
            TuningPresetId = (TuningPresetPicker.SelectedItem as TuningChoice)?.Id
        };
        NormalizeTuning.IsEnabled = tuningPreferences.TuningPresetId is null ||
            tuningPreferences.TuningPresetId == GuitarTuning.Standard.Id;
        var pitches = tuningPreferences.ResolveTunerPitches(_track);
        TunerTuningText.Text = DisplayAccidentals(GuitarTuning.Format(pitches));
        if (_track is { } track)
        {
            SourceTuningText.Text = T("Стрій доріжки: {0}", DisplayAccidentals(GuitarTuning.Format(track.OpenPitches)));
            PracticeTuningText.Text = T("Стрій для практики: {0}", DisplayAccidentals(GuitarTuning.Format(pitches)));
        }
        var incompatible = _track is not null && tuningPreferences.ResolveTrack(_track) is null;
        TuningCompatibilityText.IsVisible = incompatible;
        TuningCompatibilityText.Text = incompatible ? T("PracticeTuningIncompatible",
            GuitarTuning.Find(tuningPreferences.TuningPresetId)?.Name) : null;

        if (!_tunerPitches.SequenceEqual(pitches))
        {
            _tunerPitches = pitches;
            _tracker = new TunerTracker(pitches);
            DiscardTunerFrames();
        }
        DisplayTuner();
    }

    private void TuningPresetChanged(object? sender, SelectionChangedEventArgs args) => ShowTuning();

    private void RefreshDevices()
    {
        if (_input is null)
            return;

        var previousDevice = (DevicePicker.SelectedItem as AudioInputDevice)?.Id ?? _preferences.AudioDeviceId ?? "";
        var previousChannel = ChannelPicker.SelectedIndex >= 0 ? ChannelPicker.SelectedIndex : _preferences.AudioChannel;
        try
        {
            var devices = _input.GetDevices().Prepend(new AudioInputDevice("", T("SystemDefaultAudioInput"))).ToList();
            var selection = devices.FirstOrDefault(device => device.Id == previousDevice);
            if (selection is null)
            {
                selection = new AudioInputDevice(previousDevice, T("Збережений аудіовхід недоступний"));
                devices.Add(selection);
            }
            DevicePicker.SelectedIndex = -1;
            DevicePicker.ItemsSource = devices;
            DevicePicker.SelectedItem = selection;
            if (previousChannel >= 0 && previousChannel < ChannelPicker.ItemCount)
                ChannelPicker.SelectedIndex = previousChannel;
        }
        catch (Exception error)
        {
            DevicePicker.ItemsSource = null;
            ShowError(T("Не вдалося отримати список аудіовходів."), error);
        }

        UpdateControls();
    }

    private void DeviceChanged(object? sender, SelectionChangedEventArgs args)
    {
        ChannelPicker.ItemsSource = null;
        FormatText.Text = "";
        _selectedDevice = null;
        if (_input is not null && DevicePicker.SelectedItem is AudioInputDevice choice)
        {
            try
            {
                var device = choice.Id.Length == 0 ? _input.GetDefaultDevice() : choice;
                if (device is null)
                {
                    StatusText.Text = T("У Windows немає аудіовходу за замовчуванням.");
                    UpdateControls();
                    return;
                }

                var format = _input.GetFormat(device);
                _selectedDevice = device;
                ChannelPicker.ItemsSource = Enumerable.Range(1, format.ChannelCount).ToArray();
                ChannelPicker.SelectedIndex = 0;
                FormatText.Text = T("{0} Гц · каналів: {1}", format.SampleRate, format.ChannelCount);
                StatusText.Text = T("Вхід: {0}", device.Name);
            }
            catch (Exception error)
            {
                ShowError(T("Не вдалося прочитати формат вибраного аудіовходу."), error);
            }
        }

        UpdateControls();
    }

    private void ChannelChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_soundOpened && _selectedDevice is { } device && ChannelPicker.SelectedIndex >= 0)
        {
            InputLatency.Value = _preferences.InputLatencyMs(device, ChannelPicker.SelectedIndex);
            _suggestedGate = null;
            NoiseMeasurementStatus.Text = null;
            LatencyStatus.Text = null;
        }
        UpdateControls();
    }
    private void RefreshClicked(object? sender, RoutedEventArgs args) => RefreshDevices();

    private void CancelClicked(object? sender, RoutedEventArgs args) => CloseRequested?.Invoke(null);

    private async void SaveClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy)
            return;
        if (_session is not null)
            await StopAsync();

        if (StringSettings.IsVisible && StringSettings.IsEnabled)
            StringMask = ReadStringMask();
        var choice = ChannelPicker.SelectedIndex >= 0 ? DevicePicker.SelectedItem as AudioInputDevice : null;
        var preferences = _preferences;
        if (_soundOpened && _selectedDevice is { } device && ChannelPicker.SelectedIndex >= 0)
            preferences = preferences.WithInputLatency(device, ChannelPicker.SelectedIndex, (int)(InputLatency.Value ?? 0));
        CloseRequested?.Invoke(preferences with
        {
            Language = (LanguagePicker.SelectedItem as ComboBoxItem)?.Tag as string ?? DefaultLanguage,
            TuningPresetId = (TuningPresetPicker.SelectedItem as TuningChoice)?.Id,
            AudioDeviceId = choice is null ? _preferences.AudioDeviceId : choice.Id.Length == 0 ? null : choice.Id,
            AudioChannel = ChannelPicker.SelectedIndex >= 0 ? ChannelPicker.SelectedIndex : _preferences.AudioChannel,
            PitchSettings = ReadSettings(),
            RecordDiagnosticAudio = RecordDiagnosticAudio.IsChecked == true,
            UseBasicPitch = !App.IsNativeMobile ? UseBasicPitch.IsChecked == true : preferences.UseBasicPitch,
            UseAndroidBasicPitch = OperatingSystem.IsAndroid() ? UseBasicPitch.IsChecked == true : preferences.UseAndroidBasicPitch,
            ShowTabNoteNames = ShowTabNoteNames.IsChecked == true,
            HideChordHints = HideChordHints.IsChecked == true,
            Mix = new PracticeMix((int)(ClickVolume.Value ?? _preferences.Mix.Click),
                (int)(PartVolume.Value ?? _preferences.Mix.Part), (int)(BackingVolume.Value ?? _preferences.Mix.Backing)),
            CentsTolerance = (double)Math.Clamp(ToleranceInput.Value ?? 35, ToleranceInput.Minimum, ToleranceInput.Maximum),
            NormalizeHalfStepDown = NormalizeTuning.IsChecked == true
        });
    }

    private async void CaptureClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy)
            return;
        if (_session is not null)
        {
            await StopAsync();
            return;
        }
        if (_input is null || _selectedDevice is not { } device || ChannelPicker.SelectedIndex < 0)
            return;

        _busy = true;
        UpdateControls();
        try
        {
            _session = await _input.StartAsync(device, ChannelPicker.SelectedIndex, ReadSettings());
            _session.UpdateSettings(ReadSettings());
            var manual = _tracker.ManualString;
            _tracker = new TunerTracker(_tunerPitches);
            _tracker.SelectString(manual);
            DisplayTuner();
            StatusText.Text = T("Прослуховування активне. Зіграйте одну ноту.");
            _meterTimer.Start();
        }
        catch (Exception error)
        {
            ShowError(T("Не вдалося почати прослуховування."), error);
        }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private async void MeterTick(object? sender, EventArgs args)
    {
        if (_session is null)
            return;

        if (_session.Failure is { } error)
        {
            await StopAsync();
            ShowError(T("Аудіопотік перервано. Перевірте пристрій або оновіть список."), error);
            return;
        }

        var now = TunerClock(Stopwatch.GetTimestamp());
        while (_session.TryReadObservation(out var observation))
        {
            _tracker.Observe(observation.Sequence, observation.CapturedAt, observation.Reading);
            if (_noiseMeasurement?.Observe(observation) is { } noiseFloor)
            {
                _noiseMeasurement = null;
                _suggestedGate = NoiseFloorMeasurement.SuggestedGate(noiseFloor);
                NoiseMeasurementStatus.Text = T("NoiseFloorMeasured", noiseFloor, _suggestedGate);
                UpdateControls();
            }
        }
        if (_noiseMeasurement?.IsExpired(now) == true)
        {
            _noiseMeasurement = null;
            NoiseMeasurementStatus.Text = T("NoiseMeasurementIncomplete");
            UpdateControls();
        }
        _tracker.ExpireSignal(now);
        DisplayTuner();
        DisplayReading(_session.LatestReading);
    }

    private void DisplayReading(AudioAnalysisFrame? reading)
    {
        var level = reading?.LevelDbfs;
        LevelText.Text = level is null ? "—" : T("{0:0.0} дБFS", level);
        LevelMeter.Value = Math.Clamp(level ?? -90, -90, 0);
        if (_session is not null)
        {
            var settings = ReadSettings();
            StatusText.Text = level is null || level < settings.NoiseGateDbfs ? T("SoundCheckNoSignal") :
                reading?.Pitch is not { } heard || heard.Confidence < settings.MinimumConfidence ? T("SoundCheckUnclear") : "";
        }
        if (reading?.Pitch is { } pitch)
        {
            PitchText.Text = T("Нота {0}", DisplayAccidentals(pitch.NoteName));
            PitchDetails.Text = T("{0:0.00} Гц    {1:+0.0;-0.0;0.0} центів    Упевненість {2:P0}", pitch.FrequencyHz, pitch.Cents, pitch.Confidence);
        }
        else
        {
            PitchText.Text = T("Нота —");
            PitchDetails.Text = T("Частота —    Відхилення —    Упевненість —");
        }
    }

    private static double TunerClock(long timestamp) => timestamp / (double)Stopwatch.Frequency;

    private async void MeasureLatencyClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy || _session is not null || !OperatingSystem.IsWindows() || _input is null ||
            _selectedDevice is not { } device || ChannelPicker.SelectedIndex < 0)
            return;

        _busy = true;
        LatencyStatus.Text = T("LatencyMeasurementRunning");
        UpdateControls();
        try
        {
            await using var session = await _input.StartAsync(device, ChannelPicker.SelectedIndex, ReadSettings());
            if (await AudioLatencyCalibration.MeasureAsync(session) is { } milliseconds)
            {
                InputLatency.Value = milliseconds;
                LatencyStatus.Text = T("LatencyMeasurementReady", milliseconds);
            }
            else
                LatencyStatus.Text = T("LatencyMeasurementNoReturn");
        }
        catch (Exception error)
        {
            _logger?.LogWarning(error, "Could not measure the audio return latency.");
            LatencyStatus.Text = T("LatencyMeasurementFailed");
        }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private void MeasureNoiseClicked(object? sender, RoutedEventArgs args)
    {
        if (_session is null)
            return;
        _noiseMeasurement = new NoiseFloorMeasurement(TunerClock(Stopwatch.GetTimestamp()));
        _suggestedGate = null;
        NoiseMeasurementStatus.Text = T("RemainQuietToMeasure");
        UpdateControls();
    }

    private void ApplyNoiseGateClicked(object? sender, RoutedEventArgs args)
    {
        if (_suggestedGate is not { } gate)
            return;
        GateInput.Value = gate;
        _suggestedGate = null;
        NoiseMeasurementStatus.Text = T("NoiseGateApplied", gate);
        UpdateControls();
    }

    private void TunerAutoClicked(object? sender, RoutedEventArgs args) => SelectTunerString(null);

    private void TunerStringClicked(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: int number })
            SelectTunerString(number);
    }

    private void SelectTunerString(int? number)
    {
        _tracker.SelectString(number);
        DiscardTunerFrames();
        DisplayTuner();
    }

    private void DiscardTunerFrames()
    {
        while (_session?.TryReadObservation(out _) == true)
        {
        }
    }

    private void DisplayTuner()
    {
        var suggested = _tracker.SuggestedString;
        var selected = _tracker.ManualString ?? _tracker.DetectedString;
        TunerAutoButton.Classes.Set("selected", _tracker.ManualString is null);
        TunerProgress.Value = _tracker.Progress;
        for (var index = 0; index < _stringButtons.Length; index++)
        {
            var number = index + 1;
            var button = _stringButtons[index];
            var confirmed = _tracker.IsConfirmed(number);
            var pitch = DisplayAccidentals(GuitarTuning.PitchName(_tunerPitches[index]));
            button.Content = $"{number} {pitch}{(confirmed ? " ✓" : "")}";
            button.Classes.Set("selected", selected == number);
            button.Classes.Set("suggested", _tracker.ManualString is null && suggested == number);
            button.Classes.Set("confirmed", confirmed);
        }

        TunerMarker.IsVisible = _tracker.Cents is not null;
        if (_tracker.Cents is not { } cents)
        {
            TunerStatus.Text = _session is null ? T("Почніть прослуховування") :
                (_tracker.ManualString ?? suggested) is { } number
                    ? T("Зіграйте відкриту струну {0}", number)
                    : T("AllStringsInTune");
            return;
        }

        if (_tracker.Progress == 1 && _tracker.ManualString is null)
        {
            TunerStatus.Text = suggested is { } next
                ? T("TuneNextString", selected, next) : T("AllStringsInTune");
            _tunerOffset.X = Math.Clamp(cents, -50, 50) * 2.4;
            return;
        }

        var direction = cents switch
        {
            < -TunerTracker.ToleranceCents => T("Підтягніть струну"),
            > TunerTracker.ToleranceCents => T("Послабте струну"),
            _ when _tracker.Progress == 1 => T("Струна налаштована"),
            _ => T("HoldTuning")
        };
        _tunerOffset.X = Math.Clamp(cents, -50, 50) * 2.4;
        TunerStatus.Text = T("{0:+0.0;-0.0;0.0} цента · {1}", cents, direction);
    }

    internal async Task StopAsync()
    {
        if (_session is not { } session)
            return;

        _busy = true;
        _session = null;
        if (_noiseMeasurement is not null)
        {
            _noiseMeasurement = null;
            NoiseMeasurementStatus.Text = T("NoiseMeasurementIncomplete");
        }
        _meterTimer.Stop();
        UpdateControls();
        try
        {
            await session.DisposeAsync();
            StatusText.Text = T("Прослуховування зупинено.");
        }
        catch (Exception error)
        {
            ShowError(T("Помилка під час завершення аудіосеансу."), error);
        }
        finally
        {
            _tracker.SelectString(_tracker.ManualString);
            DisplayTuner();
            DisplayReading(null);
            _busy = false;
            UpdateControls();
        }
    }

    internal async void StopBeforeClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_busy || _changingLibrary)
        {
            args.Cancel = true;
            return;
        }
        if (_session is not null)
        {
            args.Cancel = true;
            await StopAsync();
            Dispatcher.UIThread.Post(() => CloseRequested?.Invoke(null));
        }
    }

    private void UpdateControls()
    {
        var canSelect = !_busy && _session is null;
        ManageTabsButton.IsEnabled = !_busy;
        DevicePicker.IsEnabled = canSelect && DevicePicker.ItemCount > 0;
        ChannelPicker.IsEnabled = canSelect && ChannelPicker.ItemCount > 0;
        InputLatency.IsEnabled = !_busy && _selectedDevice is not null && ChannelPicker.SelectedIndex >= 0;
        MeasureLatencyButton.IsEnabled = canSelect && _selectedDevice is not null && ChannelPicker.SelectedIndex >= 0 &&
            OperatingSystem.IsWindows();
        MeasureNoiseButton.IsEnabled = !_busy && _session is not null && _noiseMeasurement is null;
        ApplyNoiseGateButton.IsVisible = _suggestedGate is not null;
        RefreshButton.IsEnabled = canSelect && _input is not null;
        CaptureButton.IsEnabled = !_busy && (_session is not null || ChannelPicker.SelectedIndex >= 0);
        SaveButton.IsEnabled = !_busy && (!StringSettings.IsVisible || !StringSettings.IsEnabled ||
            _playableStrings == 0 || (ReadStringMask() & _playableStrings) != 0);
        CaptureButton.Content = T(_session is null ? "ListenToInput" : "Зупинити");
        ToolTip.SetTip(CaptureButton, _session is null ? T("StartListening") : null);
    }

    private int ReadStringMask() => StringChoices.Children.OfType<CheckBox>().Where(choice => choice.IsChecked == true)
        .Aggregate(0, (mask, choice) => mask | (int)choice.Tag!);

    private PitchSettings ReadSettings() =>
        new((double)Math.Clamp(GateInput.Value ?? -55, GateInput.Minimum, GateInput.Maximum),
            (double)Math.Clamp(ConfidenceInput.Value ?? 85, ConfidenceInput.Minimum, ConfidenceInput.Maximum) / 100);

    private void SettingsChanged(object? sender, NumericUpDownValueChangedEventArgs args) =>
        _session?.UpdateSettings(ReadSettings());

    private void ShowError(string message, Exception error)
    {
        StatusText.Text = T("{0} Код 0x{1:X8}.", message, error.HResult);
        _logger?.LogWarning(error, "{Message}", message);
    }
}
