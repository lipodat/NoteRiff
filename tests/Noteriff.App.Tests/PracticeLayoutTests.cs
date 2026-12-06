using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeltySynth;
using Noteriff.App.Audio;
using Noteriff.App.Exercises;
using Noteriff.App.Import;
using Noteriff.App.Library;
using Noteriff.App.Localization;
using Noteriff.App.Practice;
using Noteriff.App.Tablature;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Tests;

public sealed class PracticeLayoutTests
{
    [Fact]
    public void WaitScrollMovesForwardFromItsCurrentPositionWhenAnotherNoteArrives()
    {
        var first = new TablatureMotion(2, 2.25, 10);
        var midway = first.At(10.08);
        Assert.InRange(midway, 2.11, 2.12);
        var next = new TablatureMotion(midway, 2.5, 10.08);
        Assert.Equal(midway, next.At(10.08));
        Assert.InRange(next.At(10.16), 2.22, 2.23);
        Assert.Equal(2.5, next.At(11));
    }

    [Fact]
    public void WaitScrollAcrossARestFinishesWithinOneThirdOfASecond()
    {
        var motion = new TablatureMotion(0, 3, 1);
        Assert.InRange(motion.At(1.16), 1.49, 1.51);
        Assert.Equal(3, motion.At(1.33));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void FretLabelsSnapToWholePhysicalPixelsAtDifferentWindowsScaling(double scale)
    {
        const double position = 87.36;
        var aligned = TablatureMotion.SnapPixel(position, scale);
        Assert.Equal(Math.Round(position * scale), aligned * scale, 8);
        Assert.InRange(Math.Abs(position - aligned), 0, .5 / scale);
    }

    [Fact]
    public void LayoutFitsAndReflowsFromPhoneLandscapeToDesktop()
    {
        Noteriff.App.App.CreateBuilder()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions())
            .SetupWithoutStarting();
        var window = new MainWindow { Width = 568, Height = 320 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(window.Icon);
            var library = window.View.FindControl<Noteriff.App.Library.LibraryView>("LibraryPage")!;
            AssertFits(library.FindControl<ListBox>("CatalogList")!, window, minimumHeight: 88);
            AssertFits(library.FindControl<Button>("OpenEntryButton")!, window, minimumHeight: 44);
            AssertFits(library.FindControl<Button>("LibrarySettingsButton")!, window, minimumHeight: 44);

            var libraryTabs = library.FindControl<WrapPanel>("LibrarySections")!.Children.OfType<RadioButton>().ToArray();
            foreach (var width in new[] { 568, 1024 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                foreach (var tabButton in libraryTabs.Skip(1).Append(libraryTabs[0]))
                {
                    var padding = tabButton.TranslatePoint(new Point(3, tabButton.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(padding, MouseButton.Left);
                    window.MouseUp(padding, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(tabButton.IsChecked, $"{tabButton.Tag} at width {width}");
                }
            }
            window.Width = 568;
            Dispatcher.UIThread.RunJobs();

            window.View.LoadTrack(new PracticeCursor(ExerciseCatalog.DemoSong.CreateTrack()));
            Dispatcher.UIThread.RunJobs();
            var tab = window.View.FindControl<TablatureView>("TabView")!;
            var startButton = window.View.FindControl<Button>("PracticeButton")!;
            var preview = window.View.FindControl<Button>("PreviewButton")!;
            var settingsButton = window.View.FindControl<Button>("PracticeSettingsButton")!;
            var measureSlider = window.View.FindControl<MeasureSlider>("SongPosition")!;
            var chord = window.View.FindControl<Border>("ChordCard")!;
            var nextChord = window.View.FindControl<Border>("NextChordCard")!;
            var chordHints = window.View.FindControl<StackPanel>("ChordHintsPanel")!;
            var original = AssertFits(tab, window, minimumHeight: 150);
            var transport = AssertFits(startButton, window, minimumHeight: 44);
            AssertFits(measureSlider, window, minimumHeight: 24);

            tab.SetShowNoteNames(true);
            var mode = window.View.FindControl<ComboBox>("PracticeModePicker")!;
            Assert.Equal(T("WaitForNote"), Assert.IsType<LocalizedLabel>(mode.SelectionBoxItem).Value);
            Assert.Equal(T("PlayInTempo"), Assert.IsType<LocalizedLabel>(((ComboBoxItem)mode.Items[1]!).Content).Value);
            var speed = window.View.FindControl<Button>("TempoSpeedButton")!;
            Assert.Equal(0, mode.SelectedIndex);
            Assert.False(speed.IsVisible);
            mode.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            AssertFits(speed, window, minimumHeight: 44);
            Assert.Equal(original, AssertFits(tab, window, minimumHeight: 150));
            Assert.Equal(transport, AssertFits(startButton, window, minimumHeight: 44));

            var actions = window.View.FindControl<Button>("PracticeOptionsButton")!;
            var controls = window.View.FindControl<ScrollViewer>("PracticeControlsScroll")!;
            actions.Flyout!.ShowAt(actions);
            Dispatcher.UIThread.RunJobs();
            var actionRow = window.View.FindControl<WrapPanel>("PracticeActions")!;
            var actionBody = Assert.IsType<StackPanel>(actionRow.Parent);
            var toolbarButtons = actionRow.Children.OfType<Button>().ToArray();
            using var iconAsset = AssetLoader.Open(new Uri("avares://Noteriff.App/Assets/Fonts/BootstrapIcons.ttf"));
            using var iconFont = SkiaSharp.SKTypeface.FromStream(iconAsset);
            Assert.NotNull(iconFont);
            Assert.All(toolbarButtons, button =>
                Assert.True(iconFont.ContainsGlyphs(Assert.IsType<TextBlock>(button.Content).Text), button.Name));

            var actionButtons = toolbarButtons.Where(button => button.IsVisible).ToArray();
            Assert.Equal(new[] { "RestartButton", "PreviousButton", "NextButton" },
                actionButtons.Select(button => button.Name));
            Assert.All(actionButtons, button =>
            {
                Assert.Equal(44, button.Bounds.Width);
                Assert.Equal(actionButtons[0].Bounds.Top, button.Bounds.Top);
            });
            for (var index = 1; index < actionButtons.Length; index++)
                Assert.Equal(6, actionButtons[index].Bounds.Left - actionButtons[index - 1].Bounds.Right);
            Assert.InRange(actionBody.Bounds.Width - actionRow.Bounds.Right, 0, 1);
            Assert.False(window.View.FindControl<CheckBox>("SimplifiedTechniques")!.IsVisible);
            Assert.InRange(controls.Viewport.Height, 120, window.ClientSize.Height - 44);
            Assert.InRange(controls.Extent.Width, 0, controls.Viewport.Width + 1);
            Assert.True(controls.Extent.Height > controls.Viewport.Height);
            Assert.Equal(original, AssertFits(tab, window, minimumHeight: 150));
            actions.Flyout.Hide();

            CheckDialog(new PracticeSettingsWindow(), "SaveButton");
            var settings = new PracticeSettingsWindow();
            settings.Configure(null, null, new PracticePreferences(), ExerciseCatalog.DemoSong.CreateTrack(), SettingsPage.TrackTuning);
            CheckDialog(settings, "SaveButton");

            var result = new PracticePassResult(1, true, [new(0, 2, 3, 0, 0, new(1, 1, 0)), new(1, 6, 0, 0, 0)]);
            CheckDialog(new PracticeSummaryWindow(result, timed: true), "RecommendedRepeatButton");

            window.Width = 520;
            window.Height = 300;
            Dispatcher.UIThread.RunJobs();
            AssertFits(tab, window, minimumHeight: 135);
            AssertFits(actions, window, minimumHeight: 44);
            var drill = new MainWindow();
            drill.View.LoadTrack(new PracticeCursor(ExerciseCatalog.DemoSong.CreateTrack()));
            CheckDialog(drill, "PracticeOptionsButton");

            window.Width = 1024;
            window.Height = 650;
            Dispatcher.UIThread.RunJobs();
            var tabHeightLimit = OperatingSystem.IsWindows() ? MainView.WindowsTablatureMaxHeight : double.PositiveInfinity;
            var larger = AssertFits(tab, window, minimumHeight: Math.Min(400, tabHeightLimit - 2));
            Assert.True(larger.Height <= tabHeightLimit, $"Tab height {larger.Height} exceeds {tabHeightLimit}.");
            Assert.InRange(Math.Abs(original.Top - larger.Top), 0, 1);
            Assert.True(larger.Width > original.Width);

            var frameReads = 0;
            tab.FollowTempo(_ => ++frameReads * .02);
            var initialReads = frameReads;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            Dispatcher.UIThread.RunJobs();
            Assert.True(frameReads > initialReads);

            tab.FreezeTempo(1);
            var pausedReads = frameReads;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(pausedReads, frameReads);
            Assert.Equal(larger, AssertFits(tab, window, minimumHeight: Math.Min(400, tabHeightLimit - 2)));

            var loop = window.View.FindControl<CheckBox>("LoopEnabled")!;
            var previewRange = window.View.FindControl<Button>("PreviewRangeButton")!;
            loop.IsChecked = true;
            foreach (var viewport in new Size[]
            {
                new(640, 360), new(853, 480), new(1024, 768),
                new(1280, 720), new(1920, 1080), new(2560, 1440), new(568, 320)
            })
            {
                window.Width = viewport.Width;
                window.Height = viewport.Height;
                Dispatcher.UIThread.RunJobs();
                AssertFits(startButton, window, minimumHeight: 44);
                AssertFits(mode, window, minimumHeight: 44);
                AssertFits(actions, window, minimumHeight: 44);
                AssertFits(measureSlider, window, minimumHeight: 24);
                var bounds = AssertFits(tab, window, minimumHeight: Math.Min(viewport.Height - 170, tabHeightLimit - 2));
                Assert.True(bounds.Height <= tabHeightLimit, $"Tab height {bounds.Height} exceeds {tabHeightLimit}.");
                var footer = window.View.FindControl<Grid>("PracticeFooter")!;
                var footerBounds = AssertFits(footer, window, minimumHeight: 44);
                Assert.InRange(footerBounds.Top - bounds.Bottom, 0, 6);
                Assert.InRange(Math.Abs(original.Top - bounds.Top), 0, 1);
                Assert.Equal(1, mode.SelectedIndex);
                Assert.True(loop.IsChecked);

                AssertFits(settingsButton, window, minimumHeight: 44);
                if (OperatingSystem.IsWindows())
                    AssertFits(preview, window, minimumHeight: 44);
                Assert.Equal(OperatingSystem.IsWindows(), previewRange.IsEnabled);

                if (viewport.Width is 853 or 2560)
                {
                    CheckDialog(new PracticeSettingsWindow(), "SaveButton");
                    CheckDialog(new PracticeSummaryWindow(result, timed: true), "RecommendedRepeatButton");
                }
            }
            Assert.Equal(original, AssertFits(tab, window, minimumHeight: 150));

            var shapes = new[] { "C", "Am" }
                .Select(name => ChordDictionary.Voicings(ChordDictionary.Entries.Single(entry => entry.Name == name))[0])
                .ToArray();
            var chordTrack = ExerciseCatalog.ChordTransitions(ExerciseCatalog.DemoSong.CreateTrack(), shapes, 0);
            window.View.LoadTrack(new PracticeCursor(chordTrack));
            var diagrams = new[] { "ChordFingering", "NextChordFingering" }
                .Select(name => window.View.FindControl<ChordDiagram>(name)!).ToArray();
            Size previousDiagram = default;
            foreach (var viewport in new Size[] { new(568, 320), new(1024, 768), new(1920, 1080) })
            {
                window.Width = viewport.Width;
                window.Height = viewport.Height;
                Dispatcher.UIThread.RunJobs();
                var tabBounds = AssertFits(tab, window, minimumHeight: 150);
                var currentBounds = AssertFits(chord, window, minimumHeight: 45);
                var nextBounds = AssertFits(nextChord, window, minimumHeight: 45);
                var playhead = TablatureView.PlayheadOffset(tabBounds.Width);
                Assert.Equal(tabBounds.Width / 3, playhead);
                Assert.True(currentBounds.Bottom <= nextBounds.Top);
                Assert.True(currentBounds.Left > tabBounds.Left + TablatureView.LabelWidth);
                Assert.True(nextBounds.Right < tabBounds.Left + playhead);
                chordHints.IsVisible = false;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(tabBounds, AssertFits(tab, window, minimumHeight: 150));
                chordHints.IsVisible = true;
                Dispatcher.UIThread.RunJobs();
                var currentDiagram = AssertFits(diagrams[0], window, minimumHeight: 35).Size;
                Assert.Equal(currentDiagram, AssertFits(diagrams[1], window, minimumHeight: 35).Size);
                Assert.True(currentDiagram.Width > previousDiagram.Width);
                Assert.True(currentDiagram.Height > previousDiagram.Height);
                previousDiagram = currentDiagram;
            }
            window.Width = 568;
            window.Height = 320;
            Dispatcher.UIThread.RunJobs();
            Assert.True(diagrams[0].Bounds.Height < previousDiagram.Height);

            window.View.FindControl<Button>("HomeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            library.GetVisualDescendants().OfType<RadioButton>().Single(button => Equals(button.Tag, "Chords")).IsChecked = true;
            var libraryDiagram = library.FindControl<ChordDiagram>("Diagram")!;
            var catalog = library.FindControl<ListBox>("CatalogList")!;
            catalog.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            var phoneDiagram = libraryDiagram.Bounds.Size;
            Assert.True(phoneDiagram.Width > 0 && phoneDiagram.Height > 0);
            foreach (var viewport in new Size[] { new(568, 320), new(853, 480), new(1024, 768), new(2560, 1440), new(568, 320) })
            {
                window.Width = viewport.Width;
                window.Height = viewport.Height;
                Dispatcher.UIThread.RunJobs();
                AssertFits(catalog, window, minimumHeight: 100);
                Assert.False(library.FindControl<Button>("OpenEntryButton")!.IsVisible);
                AssertFits(library.FindControl<Button>("OpenChordButton")!, window, minimumHeight: 44);
                AssertFits(library.FindControl<Button>("LibrarySettingsButton")!, window, minimumHeight: 44);
                if (viewport.Width == 2560)
                {
                    Assert.True(libraryDiagram.Bounds.Width > phoneDiagram.Width);
                    Assert.True(libraryDiagram.Bounds.Height > phoneDiagram.Height);
                }
            }

            var favorites = library.FindControl<RadioButton>("FavoritesNav")!;
            var librarySongFilter = library.FindControl<ComboBox>("SongFilter")!;
            library.FindControl<RadioButton>("SongsNav")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            AssertFits(favorites, window, minimumHeight: 44);
            var openEntry = library.FindControl<Button>("OpenEntryButton")!;
            Assert.False(library.FindControl<WrapPanel>("SongActions")!.IsVisible);
            var listBounds = AssertFits(catalog, window, minimumHeight: 100);
            var openBounds = AssertFits(openEntry, window, minimumHeight: 44);
            Assert.Equal(openBounds, openBounds.Intersect(listBounds));
            Assert.InRange(listBounds.Right - openBounds.Right, 12, 20);
            Assert.InRange(listBounds.Bottom - openBounds.Bottom, 0, 10);
            var labels = catalog.GetVisualDescendants().OfType<StackPanel>()
                .First(panel => panel.Classes.Contains("catalog-labels"));
            Assert.True(labels.Margin.Right >= openBounds.Width);

            var savedSong = new CatalogEntry("Saved song", "Test artist", new LibrarySong(new string('A', 64), "Saved song", "Test artist"));
            catalog.ItemsSource = new[] { savedSong };
            catalog.SelectedItem = savedSong;
            Dispatcher.UIThread.RunJobs();
            var favoriteBounds = AssertFits(library.FindControl<Button>("FavoriteSongButton")!, window, minimumHeight: 44);
            var songPlayBounds = AssertFits(openEntry, window, minimumHeight: 44);
            Assert.Equal(favoriteBounds.Top, songPlayBounds.Top);
            Assert.True(songPlayBounds.Left > favoriteBounds.Right);
            Assert.DoesNotContain("open-overlay", catalog.Classes);

            library.GetVisualDescendants().OfType<RadioButton>().Single(button => Equals(button.Tag, "Exercises")).IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(library.FindControl<WrapPanel>("SongActions")!.IsVisible);
            var exerciseList = AssertFits(catalog, window, minimumHeight: 100);
            var exercisePlay = AssertFits(openEntry, window, minimumHeight: 44);
            Assert.Equal(exercisePlay, exercisePlay.Intersect(exerciseList));

            favorites.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(librarySongFilter.IsVisible);

            var tracks = new[]
            {
                new TablatureTrack("Orion — Lead", [0, 4, 8, 12], [64, 59, 55, 50, 45, 40],
                    [new TabNote(0, 6, 0, 1), new TabNote(8, 6, 0, 1)], new TempoMap(137, [])),
                new TablatureTrack($"Orion — Rhythm — {new string('W', 120)}", 3,
                    [new TabNote(0, 6, 2, 1), new TabNote(8, 6, 2, 1)])
            };
            window.View.OpenSong(new LibrarySelection(new GuitarProImportResult("Orion", "Metallica", ".gp", tracks, [], [])), null);
            Dispatcher.UIThread.RunJobs();
            var trackButton = window.View.FindControl<Button>("TrackButton")!;
            var trackLabel = window.View.FindControl<TextBlock>("TrackButtonLabel")!;
            Assert.Equal("Orion", window.View.FindControl<TextBlock>("ExerciseTitle")!.Text);
            Assert.Equal("Lead", trackLabel.Text);
            mode.SelectedIndex = 1;
            var speedValue = window.View.FindControl<TextBlock>("SpeedValue")!;
            var faster = window.View.FindControl<Button>("FasterButton")!;
            var slower = window.View.FindControl<Button>("SlowerButton")!;
            var resetTempo = window.View.FindControl<Button>("ResetTempoButton")!;
            Assert.Equal("137 BPM", speedValue.Text);
            faster.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("142 BPM", speedValue.Text);
            slower.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            slower.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("132 BPM", speedValue.Text);
            resetTempo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("137 BPM", speedValue.Text);
            measureSlider.Value = 3;
            Assert.Equal(3, measureSlider.Value);
            var selectorBounds = AssertFits(trackButton, window, minimumHeight: 44);
            AssertFits(tab, window, minimumHeight: 100);
            trackButton.Flyout!.ShowAt(trackButton);
            Dispatcher.UIThread.RunJobs();
            var choices = window.View.FindControl<StackPanel>("TrackOptions")!.Children.OfType<Button>().ToArray();
            Assert.Equal(2, choices.Length);
            Assert.All(choices, choice => Assert.True(choice.Bounds.Height >= 52));
            Assert.Contains("current-track", choices[0].Classes);
            choices[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("Rhythm — ", trackLabel.Text);
            Assert.Equal(1, measureSlider.Value);
            Assert.Equal("120 BPM", speedValue.Text);
            Assert.Contains("current-track", choices[1].Classes);
            Assert.DoesNotContain("current-track", choices[0].Classes);
            Assert.True(AssertFits(trackButton, window, minimumHeight: 44).Width >= selectorBounds.Width);

            slower.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("115 BPM", speedValue.Text);
            window.View.OpenSong(new LibrarySelection(new GuitarProImportResult("Another song", "", ".gp", [tracks[0]], [], [])), null);
            Assert.Equal("137 BPM", speedValue.Text);

            window.Width = 716;
            window.Height = 390;
            Dispatcher.UIThread.RunJobs();
            var regularTab = AssertFits(tab, window, minimumHeight: 200);
            window.View.UpdateMobilePracticeFooter(window.ClientSize);
            Dispatcher.UIThread.RunJobs();
            var compactTab = AssertFits(tab, window, minimumHeight: regularTab.Height + 16);
            Assert.Equal(regularTab.Top, compactTab.Top);
            AssertFits(measureSlider, window, minimumHeight: 44);
            var recognition = window.View.FindControl<Grid>("RecognitionFooter")!;
            var recognitionBounds = AssertFits(recognition, window, minimumHeight: 36);
            Assert.Equal(2, window.ClientSize.Height - recognitionBounds.Bottom);

            var home = window.View.FindControl<Button>("HomeButton")!;
            var previousOutput = Noteriff.App.App.ReferenceNoteOutput;
            try
            {
                foreach (var range in new[] { false, true })
                {
                    var output = new ControlledReferenceOutput();
                    Noteriff.App.App.ReferenceNoteOutput = output;
                    window.View.LoadTrack(new PracticeCursor(ExerciseCatalog.DemoSong.CreateTrack()));
                    loop.IsChecked = true;
                    (range ? previewRange : preview).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(output.Token.CanBeCanceled);
                    Assert.True(home.IsEnabled);
                    Assert.False(settingsButton.IsEnabled);

                    home.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(output.Token.IsCancellationRequested);
                    Assert.False(library.IsVisible);

                    output.Stopped.SetResult();
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(library.IsVisible);
                    Assert.False(tab.IsEffectivelyVisible);
                }
            }
            finally
            {
                Noteriff.App.App.ReferenceNoteOutput = previousOutput;
            }
        }
        finally
        {
            window.Close();
        }

        void CheckDialog(Window dialog, string action)
        {
            window.FitDialog(dialog);
            _ = dialog.ShowDialog(window);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.InRange(dialog.ClientSize.Width, 400, window.ClientSize.Width);
                Assert.InRange(dialog.ClientSize.Height, 160, window.ClientSize.Height);
                Control content = dialog switch
                {
                    MainWindow player => player.View,
                    PracticeSettingsWindow settingsWindow => settingsWindow.View,
                    _ => dialog
                };
                AssertFits(content.FindControl<Button>(action)!, dialog, minimumHeight: 44);
                if (content.FindControl<ComboBox>("LanguagePicker") is { IsEffectivelyVisible: true } language)
                {
                    var width = language.Bounds.Width;
                    Assert.Equal(Assert.IsType<StackPanel>(language.Parent).Bounds.Width, width);
                    var sections = content.FindControl<StackPanel>("SettingsSections")!;
                    Assert.Same(language.Parent, sections.Children[0]);
                    language.SelectedIndex = language.SelectedIndex == 1 ? 2 : 1;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(width, language.Bounds.Width);
                }
                if (content is PracticeSettingsView settings)
                {
                    var track = ExerciseCatalog.DemoSong.CreateTrack();
                    var preferences = new PracticePreferences { Language = "pl", ShowTabNoteNames = true };
                    settings.Configure(null, null, preferences, track, SettingsPage.General);
                    var sections = new[] { "TrackSettings", "StringSettings", "SoundSettings", "MixerSettings", "DetectionSettings" }
                        .Select(name => settings.FindControl<Expander>(name)!).ToArray();
                    foreach (var section in sections)
                        section.IsExpanded = true;
                    Dispatcher.UIThread.RunJobs();
                    var scroll = settings.FindControl<ScrollViewer>("SettingsScroll")!;
                    scroll.ScrollToEnd();
                    Assert.True(scroll.Offset.Y > 0);

                    settings.Configure(null, null, preferences, track, SettingsPage.General);
                    Dispatcher.UIThread.RunJobs();
                    Assert.All(sections, section => Assert.False(section.IsExpanded));
                    Assert.Equal(default, scroll.Offset);
                    Assert.True(settings.FindControl<CheckBox>("ShowTabNoteNames")!.IsChecked);
                }
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
    }

    private sealed class ControlledReferenceOutput : IReferenceNoteOutput
    {
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource Stopped { get; } = new();
        public double Position => 0;

        public async Task PlayAsync(Func<int, SoundFont, NotePreview> createPreview, CancellationToken cancellation,
            Action<double> reportPosition)
        {
            Token = cancellation;
            await Stopped.Task;
            cancellation.ThrowIfCancellationRequested();
        }
    }

    private static Rect AssertFits(Control control, Window window, double minimumHeight)
    {
        Assert.True(control.IsVisible, control.Name);
        var origin = control.TranslatePoint(default, window);
        Assert.NotNull(origin);
        var bounds = new Rect(origin.Value, control.Bounds.Size);
        Assert.InRange(bounds.Height, minimumHeight, window.ClientSize.Height);
        Assert.InRange(bounds.Left, 0, window.ClientSize.Width);
        Assert.InRange(bounds.Top, 0, window.ClientSize.Height);
        Assert.True(bounds.Right <= window.ClientSize.Width + 0.01,
            $"{control.Name} ends at {bounds.Right} in a window {window.ClientSize.Width} wide.");
        Assert.InRange(bounds.Bottom, 0, window.ClientSize.Height + 0.01);
        return bounds;
    }
}
