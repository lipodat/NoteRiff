using Avalonia.Controls;
using Avalonia;
using Avalonia.Input;
using static Noteriff.App.Localization.UiText;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Noteriff.App.Exercises;
using Noteriff.App.Import;
using Noteriff.App.Practice;
using Noteriff.Core.Music;

namespace Noteriff.App.Library;

internal sealed record CatalogEntry(string Title, string Subtitle, LibrarySong? Song = null,
    GuitarExercise? Exercise = null, ChordEntry? Chord = null, string? ShortSubtitle = null,
    string? LastPlayedText = null)
{
    public string ListSubtitle => string.Join(" · ", new[] { ShortSubtitle ?? Subtitle, LastPlayedText }
        .Where(text => !string.IsNullOrEmpty(text)));
    public override string ToString() => Title;
}

public sealed partial class LibraryView : UserControl
{
    private enum Section { Songs, Favorites, Chords, Exercises }
    private sealed record VoicingOption(string Label, ChordShape Shape)
    {
        public override string ToString() => Label;
    }

    private static readonly CatalogEntry[] Chords = ChordDictionary.Entries
        .Select(entry => new CatalogEntry(entry.Name, entry.Family.Description, Chord: entry)).ToArray();
    private static readonly CatalogEntry[] BasicChords = ChordDictionary.BasicNames
        .Select(name => Chords.Single(entry => entry.Title == name)).ToArray();
    private static readonly CatalogEntry[] Exercises = ExerciseCatalog.Exercises
        .Select(entry => new CatalogEntry(entry.TitleKey, entry.DescriptionKey, Exercise: entry)).ToArray();
    private static readonly CatalogEntry DemoSong = new(ExerciseCatalog.DemoSong.TitleKey,
        ExerciseCatalog.DemoSong.DescriptionKey, Exercise: ExerciseCatalog.DemoSong);

    private readonly SongLibrary _library;
    private readonly Dictionary<ChordEntry, IReadOnlyList<ChordShape>> _voicings = [];
    private IReadOnlyList<CatalogEntry> _songs = [DemoSong];
    private Section _section;
    private bool _busy;
    private bool _initialized;
    private PracticeBookmark? _bookmark;
    private string? _openTrackTitle;
    private string? _openSongId;
    private TaskCompletionSource<(bool Cancelled, LibrarySong? Target)>? _importChoice;
    private Dictionary<string, SongPracticeState> _songPractice = new(StringComparer.Ordinal);

    public LibraryView() : this(new SongLibrary(OperatingSystem.IsBrowser() ? "/noteriff-library" : SongLibrary.DefaultDirectory))
    {
    }

    internal LibraryView(SongLibrary library)
    {
        _library = library;
        InitializeComponent();
        SizeChanged += (_, args) =>
        {
            UpdateLibraryToolbar(args.NewSize.Width);
            ContinueButton.MaxWidth = Math.Clamp(args.NewSize.Width * .43, 110, 300);
            UpdateCatalogLayout();
        };
        SelectedEntryPanel.SizeChanged += (_, args) =>
        {
            Diagram.Height = Math.Min(Math.Max(0, args.NewSize.Width - 18) * .46, Math.Max(52, args.NewSize.Height - 120));
            Diagram.MaxWidth = Diagram.Height * 2.5;
        };
        _initialized = true;
        CatalogList.DoubleTapped += OpenTapped;
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, LibraryDragOver);
        DragDrop.AddDropHandler(this, LibraryDrop);
        SongsNav.IsChecked = true;
        if (OperatingSystem.IsBrowser())
        {
            DragDrop.SetAllowDrop(this, false);
            return;
        }
        Loaded += async (_, _) =>
        {
            try
            {
                await ReloadSongsAsync();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                SetStatus(T("Не вдалося прочитати збережені пісні."));
            }
        };
    }

    internal event Action<TablatureTrack>? PracticeRequested;
    internal event Action<LibrarySelection, PracticeBookmark?>? SongOpened;
    internal event Action? ResumeOpenTrackRequested;
    internal event Action? SettingsRequested;
    internal event Action<bool>? BusyChanged;
    internal event Action<IReadOnlyCollection<string>>? SongsRemoved;

    internal void ShowResume(PracticeBookmark? bookmark, string? openTrackTitle, string? openSongId = null)
    {
        _bookmark = bookmark;
        _openTrackTitle = openTrackTitle;
        _openSongId = openSongId;
        UpdateResumePanel();
        if (_section is Section.Songs or Section.Favorites)
            ShowResults();
    }

    private LibrarySong? BookmarkedSong => _bookmark is { } bookmark
        ? _songs.FirstOrDefault(entry => entry.Song?.Id == bookmark.SongId)?.Song
        : null;

    private void UpdateResumePanel()
    {
        ResumeTitle.Text = _openTrackTitle ?? BookmarkedSong?.Title;
        ResumeTitle.IsVisible = ContinueButton.IsVisible = ResumeTitle.Text is not null;
    }

    private async void ContinueClicked(object? sender, RoutedEventArgs args)
    {
        if (_busy)
            return;
        if (_openTrackTitle is not null)
            ResumeOpenTrackRequested?.Invoke();
        else if (BookmarkedSong is { } song)
            await OpenSongAsync(() => Task.Run<LibrarySelection?>(() => _library.Open(song)),
                T("Не вдалося відкрити збережену табулатуру."), _bookmark);
    }

    private void SettingsClicked(object? sender, RoutedEventArgs args) => SettingsRequested?.Invoke();

    private void Navigate(object? sender, RoutedEventArgs args)
    {
        if (sender is not RadioButton { IsChecked: true, Tag: string tag } || !Enum.TryParse(tag, out _section))
            return;

        ChordTypePicker.IsVisible = _section == Section.Chords;
        SongFilter.IsVisible = _section == Section.Songs;
        UpdateLibraryToolbar(Bounds.Width);
        RefreshSearchPlaceholder();
        FindBox.Text = "";
        SetStatus("");
        ShowResults();
    }

    private void UpdateLibraryToolbar(double width)
    {
        var narrow = width < (_section == Section.Songs ? 680 : 520);
        Grid.SetColumnSpan(LibrarySections, narrow ? 3 : 1);
        LibrarySections.MaxWidth = Math.Max(0, width - 20);
        Grid.SetRow(FindBox, narrow ? 1 : 0);
        Grid.SetColumn(FindBox, narrow ? 0 : 1);
        Grid.SetColumnSpan(FindBox, narrow ? 2 : 1);
        Grid.SetRow(SongFilter, narrow ? 1 : 0);
        SongFilter.Width = narrow ? Math.Clamp(width * .42, 116, 184) : 184;
    }

    private void RefreshSearchPlaceholder() =>
        FindBox.PlaceholderText = _section switch
        {
            Section.Songs => T("SearchAllLibrary"),
            Section.Favorites => T("Search"),
            Section.Chords => T("Назва акорду або тип"),
            _ => T("Назва або тип вправи")
        };
    internal void RefreshLanguage()
    {
        var voicing = VoicingPicker.SelectedIndex;
        SetSongEntries(_songs.Select(entry => entry.Song).OfType<LibrarySong>());
        RefreshSearchPlaceholder();
        UpdateResumePanel();
        SetStatus("");
        ShowResults();
        ShowSelectedEntry();
        if (voicing >= 0 && voicing < VoicingPicker.ItemCount)
            VoicingPicker.SelectedIndex = voicing;
    }

    internal async Task HandleKeyAsync(KeyEventArgs args)
    {
        if (_importChoice is not null && args.Key == Key.Escape)
        {
            args.Handled = true;
            _importChoice.TrySetResult((true, null));
            return;
        }
        if (_busy)
            return;
        if (args.KeyModifiers == KeyModifiers.Control && args.Key == Key.F)
        {
            args.Handled = true;
            FindBox.Focus();
            FindBox.SelectAll();
        }
        else if (args.KeyModifiers == KeyModifiers.Control && args.Key == Key.O)
        {
            args.Handled = true;
            await ImportAsync();
        }
        else if (args.KeyModifiers == KeyModifiers.None && args.Key == Key.Enter &&
                 (CatalogList.IsKeyboardFocusWithin || FindBox.IsKeyboardFocusWithin))
        {
            args.Handled = true;
            await OpenSelectedAsync();
        }
    }

    private async Task ReloadSongsAsync(string? selectedId = null)
    {
        var (songs, practice) = await Task.Run(() =>
        {
            var songs = _library.List();
            return (songs, songs.ToDictionary(song => song.Id, song => _library.ReadPractice(song.Id), StringComparer.Ordinal));
        });
        _songPractice = practice;
        SetSongEntries(songs);
        UpdateResumePanel();
        if (selectedId is not null)
        {
            SongsNav.IsChecked = true;
            SongFilter.SelectedIndex = 0;
            FindBox.Text = "";
        }
        if (_section is Section.Songs or Section.Favorites)
            ShowResults();
        if (selectedId is not null)
        {
            CatalogList.SelectedItem = CatalogList.Items.OfType<CatalogEntry>().FirstOrDefault(entry => entry.Song?.Id == selectedId);
            if (CatalogList.SelectedItem is { } item)
                CatalogList.ScrollIntoView(item);
        }
    }

    private void SetSongEntries(IEnumerable<LibrarySong> songs) =>
        _songs = new[] { DemoSong }.Concat(songs
            .GroupBy(song => (song.Title.ToUpperInvariant(), song.Artist.ToUpperInvariant()))
            .SelectMany(group => group.Select((song, index) =>
            {
                var listSubtitle = song.ArtistLabel;
                if (group.Count() > 1)
                    listSubtitle += $" · {T("SongVersionNumber", index + 1)}";
                var subtitle = $"{listSubtitle} · {song.Format}";
                if (song.OriginalFileName is { Length: > 0 } fileName)
                    subtitle += $" · {fileName}";
                return new CatalogEntry(song.Title, subtitle, Song: song, ShortSubtitle: listSubtitle);
            }))).ToArray();

    private void ShowResults()
    {
        if (!_initialized)
            return;

        var query = FindBox.Text?.Trim() ?? "";
        IEnumerable<CatalogEntry> source = _section switch
        {
            Section.Songs when SongFilter.SelectedIndex == 1 => _songs
                .Where(entry => entry.Song is { } song && PracticeFor(song.Id).Bookmark is not null)
                .OrderByDescending(entry => PracticeFor(entry.Song!.Id).LastPracticed),
            Section.Favorites => _songs.Where(entry => entry.Song is { } song && PracticeFor(song.Id).Favorite),
            Section.Songs when query.Length > 0 => _songs.Concat(Exercises).Concat(Chords),
            Section.Songs => _songs,
            Section.Exercises => Exercises,
            _ => ChordEntries()
        };
        var terms = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var results = source.Select(entry => entry.Exercise is { } exercise
            ? entry with { Title = exercise.Title, Subtitle = exercise.Description }
            : entry.Chord is not null ? entry with { Subtitle = T(entry.Subtitle) } : entry)
            .Where(entry => entry.Song?.Matches(query) ?? terms.All(term =>
            Normalize(entry.Title).Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            Normalize(entry.Subtitle).Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .Select(entry => entry.Song is { } song && PracticeFor(song.Id).LastPracticed is { } date
                ? entry with { LastPlayedText = T("SongPracticedDate", date.ToLocalTime().ToString("d")) } : entry).ToArray();
        var selected = CatalogList.SelectedItem as CatalogEntry;
        CatalogList.ItemsSource = results;
        CatalogList.SelectedItem = (selected is { } previous
            ? results.FirstOrDefault(entry => previous.Song is { } song ? entry.Song?.Id == song.Id :
                previous.Exercise is not null ? entry.Exercise == previous.Exercise : entry.Chord == previous.Chord)
            : null) ?? results.FirstOrDefault();
        EmptyResults.IsVisible = results.Length == 0;
        EmptyResults.Text = T(_section == Section.Favorites && query.Length == 0
            ? "NoFavoriteTabs" : "За цим запитом нічого не знайдено.");
        UpdateCatalogLayout();
    }

    private void UpdateCatalogLayout()
    {
        var entry = CatalogList.SelectedItem as CatalogEntry;
        var showChord = entry?.Chord is not null;
        var stacked = showChord && Bounds.Width < 520 && Bounds.Height > Bounds.Width;
        SelectedEntryPanel.IsVisible = showChord;
        var hasSongActions = entry?.Song is not null;
        SongActions.IsVisible = hasSongActions;
        OpenEntryButton.IsVisible = entry is not null && !showChord;
        Grid.SetRow(OpenEntryButton, hasSongActions ? 2 : 1);
        OpenEntryButton.Margin = hasSongActions ? default : new Thickness(0, 0, 16, 6);
        CatalogList.Classes.Set("open-overlay", OpenEntryButton.IsVisible && !hasSongActions);
        CatalogLayout.ColumnDefinitions[1].Width = showChord && !stacked ? GridLength.Star : new GridLength(0);
        CatalogLayout.ColumnSpacing = showChord && !stacked ? 8 : 0;
        CatalogLayout.RowDefinitions[1].Height = stacked ? GridLength.Star : new GridLength(0);
        CatalogLayout.RowSpacing = stacked ? 6 : 0;
        Grid.SetRow(SelectedEntryPanel, stacked ? 1 : 0);
        Grid.SetColumn(SelectedEntryPanel, stacked ? 0 : 1);
    }

    private static string Normalize(string text) => text.Replace("♭", "b").Replace("♯", "#");

    private IEnumerable<CatalogEntry> ChordEntries()
    {
        var tag = (ChordTypePicker.SelectedItem as ComboBoxItem)?.Tag as string;
        if (tag == "Basic")
            return BasicChords;
        return Enum.TryParse<ChordCategory>(tag, out var category)
            ? Chords.Where(entry => entry.Chord!.Family.Category == category)
            : Chords;
    }

    private void SearchChanged(object? sender, TextChangedEventArgs args) => ShowResults();
    private void ChordTypeChanged(object? sender, SelectionChangedEventArgs args) => ShowResults();
    private void SongFilterChanged(object? sender, SelectionChangedEventArgs args) => ShowResults();

    private void EntryChanged(object? sender, SelectionChangedEventArgs args) => ShowSelectedEntry();

    private void ShowSelectedEntry()
    {
        var entry = CatalogList.SelectedItem as CatalogEntry;
        UpdateCatalogLayout();
        if (entry?.Chord is { } chord)
        {
            if (!_voicings.TryGetValue(chord, out var shapes))
                _voicings[chord] = shapes = ChordDictionary.Voicings(chord);
            VoicingPicker.ItemsSource = shapes.Select(shape => new VoicingOption(Describe(shape), shape)).ToArray();
            VoicingPicker.SelectedIndex = shapes.Count == 0 ? -1 : 0;
            Diagram.ShowShape((VoicingPicker.SelectedItem as VoicingOption)?.Shape);
        }
        else
        {
            VoicingPicker.ItemsSource = null;
            Diagram.ShowShape(null);
        }
        var song = entry?.Song;
        var state = song is null ? new SongPracticeState() : PracticeFor(song.Id);
        var continuedSongId = _openTrackTitle is null ? _bookmark?.SongId : _openSongId;
        ResumeSongButton.IsVisible = state.Bookmark is not null && song?.Id != continuedSongId;
        FavoriteSongButton.IsVisible = song is not null;
        FavoriteSongButton.Content = T(state.Favorite ? "RemoveFavoriteSong" : "AddFavoriteSong");
        SavedClipsPicker.ItemsSource = state.Clips;
        SavedClipsPicker.SelectedIndex = state.Clips is { Length: > 0 } ? 0 : -1;
        SavedClipsPicker.IsVisible = OpenClipButton.IsVisible = SavedClipsPicker.SelectedIndex >= 0;
        var openTitle = T(state.Bookmark is not null ? "OpenSongFromBeginning" :
            entry?.Exercise is not null ? "OpenExercise" : "OpenTablature");
        ToolTip.SetTip(OpenEntryButton, openTitle);
        Avalonia.Automation.AutomationProperties.SetName(OpenEntryButton, openTitle);
        UpdateOpenButton();
    }

    private static string Describe(ChordShape shape)
    {
        var position = shape.Strings.Any(course => course.Fret == 0) ? T("відкрита позиція") :
            T("{0}-й лад", shape.Strings.Min(course => course.Fret ?? int.MaxValue));
        var strings = shape.Strings.Count(course => course.Fret is not null);
        return T("ChordVoicingDetails", position, strings);
    }

    private void VoicingChanged(object? sender, SelectionChangedEventArgs args)
    {
        Diagram.ShowShape((VoicingPicker.SelectedItem as VoicingOption)?.Shape);
        UpdateOpenButton();
    }

    private void UpdateOpenButton()
    {
        OpenEntryButton.IsEnabled = !_busy && CatalogList.SelectedItem is CatalogEntry { Chord: null };
        OpenChordButton.IsEnabled = !_busy && VoicingPicker.SelectedItem is VoicingOption;
    }

    private async void OpenSelected(object? sender, RoutedEventArgs args) => await OpenSelectedAsync();

    private SongPracticeState PracticeFor(string id)
    {
        var state = _songPractice.GetValueOrDefault(id) ?? new SongPracticeState();
        return state.Bookmark is null && _bookmark is { } bookmark && bookmark.SongId == id
            ? state with { Bookmark = bookmark }
            : state;
    }

    internal void RememberSong(PracticeBookmark bookmark, string trackTitle) =>
        _songPractice[bookmark.SongId] = _library.UpdatePractice(bookmark.SongId, state =>
            state with { Bookmark = bookmark, TrackTitle = trackTitle, LastPracticed = DateTimeOffset.UtcNow });

    internal bool HasSavedBookmark(string id) => _songPractice.GetValueOrDefault(id)?.Bookmark is not null;

    internal void SaveClip(string songId, PracticeClip clip) =>
        _songPractice[songId] = _library.UpdatePractice(songId, state =>
            state with { Clips = [.. (state.Clips ?? []), clip] });

    private async void ResumeSelectedSong(object? sender, RoutedEventArgs args)
    {
        if (CatalogList.SelectedItem is CatalogEntry { Song: { } song } && PracticeFor(song.Id).Bookmark is { } bookmark)
            await OpenBookmarkAsync(song, bookmark);
    }

    private async void OpenSelectedClip(object? sender, RoutedEventArgs args)
    {
        if (CatalogList.SelectedItem is CatalogEntry { Song: { } song } && SavedClipsPicker.SelectedItem is PracticeClip clip)
            await OpenBookmarkAsync(song, clip.Bookmark);
    }

    private Task OpenBookmarkAsync(LibrarySong song, PracticeBookmark bookmark) =>
        OpenSongAsync(() => Task.Run<LibrarySelection?>(() => _library.Open(song)),
            T("Не вдалося відкрити збережену табулатуру."), bookmark);

    private void ToggleFavorite(object? sender, RoutedEventArgs args)
    {
        if (_busy || CatalogList.SelectedItem is not CatalogEntry { Song: { } song })
            return;
        try
        {
            _songPractice[song.Id] = _library.UpdatePractice(song.Id, state => state with { Favorite = !state.Favorite });
            ShowResults();
            ShowSelectedEntry();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SetStatus(T("CouldNotSaveSongPractice"));
        }
    }

    private async void OpenTapped(object? sender, TappedEventArgs args)
    {
        if (args.Source is Avalonia.Visual visual &&
            (visual is ListBoxItem || visual.FindAncestorOfType<ListBoxItem>() is not null))
            await OpenSelectedAsync();
    }

    private async Task OpenSelectedAsync()
    {
        if (_busy || CatalogList.SelectedItem is not CatalogEntry entry)
            return;

        if (entry.Exercise is { } exercise)
            PracticeRequested?.Invoke(exercise.CreateTrack());
        else if (entry.Chord is not null && VoicingPicker.SelectedItem is VoicingOption voicing)
            PracticeRequested?.Invoke(ExerciseCatalog.Chord(voicing.Shape));
        else if (entry.Song is { } song)
            await OpenSongAsync(() => Task.Run<LibrarySelection?>(() => _library.Open(song)),
                T("Не вдалося відкрити збережену табулатуру."));
    }

    private async void AddClicked(object? sender, RoutedEventArgs args) =>
        await ImportAsync();

    private Task ImportAsync() => OpenSongAsync(PickAndAddSongsAsync, T("Не вдалося додати табулатуру Guitar Pro."));

    private void LibraryDragOver(object? sender, DragEventArgs args)
    {
        args.DragEffects = !_busy && args.DataTransfer.Formats.Contains(DataFormat.File)
            ? args.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
    }

    private async void LibraryDrop(object? sender, DragEventArgs args)
    {
        args.Handled = true;
        var files = args.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().ToArray() ?? [];
        if (_busy || files.Length == 0 || (args.DragEffects & DragDropEffects.Copy) == 0)
        {
            args.DragEffects = DragDropEffects.None;
            return;
        }
        args.DragEffects = DragDropEffects.Copy;
        await OpenSongAsync(() => AddSongsAsync(files), T("Не вдалося додати табулатуру Guitar Pro."));
    }

    private async Task<LibrarySelection?> PickAndAddSongsAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
            return null;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("Додати табулатуру Guitar Pro"),
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Guitar Pro 3–8")
            {
                Patterns = GuitarProImporter.Extensions.Select(extension => "*" + extension).ToArray()
            }]
        });
        return await AddSongsAsync(files);
    }

    private async Task<LibrarySelection?> AddSongsAsync(IReadOnlyList<IStorageFile> files)
    {
        if (files.Count == 0)
            return null;

        if (files.Count == 1)
        {
            var song = await AddFileAsync(files[0]);
            if (song is not null)
                await ReloadSongsAsync(song.SongId);
            return song;
        }

        var added = 0;
        var updatedCount = 0;
        var duplicates = 0;
        var failed = 0;
        string? firstId = null;
        List<string> examples = [];
        foreach (var file in files)
        {
            try
            {
                var song = await AddFileAsync(file);
                if (song is null)
                    continue;
                firstId ??= song.SongId;
                if (song.AlreadyInLibrary)
                    duplicates++;
                else if (song.UpdatedExisting)
                    updatedCount++;
                else
                    added++;
            }
            catch (Exception error)
            {
                failed++;
                if (examples.Count < 5)
                    examples.Add($"{file.Name} · {(error is InvalidDataException ? error.Message : T("Не вдалося додати табулатуру Guitar Pro."))}");
            }
        }
        if (firstId is not null)
            await ReloadSongsAsync(firstId);
        examples.Insert(0, T("BatchImportSummary", added, duplicates, failed));
        if (updatedCount > 0)
            examples.Insert(1, T("UpdatedTabCount", updatedCount));
        SetStatus(string.Join(Environment.NewLine, examples));
        return null;
    }

    private async Task<LibrarySelection?> AddFileAsync(IStorageFile file)
    {
        await using var stream = await file.OpenReadAsync();
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        var bytes = copy.ToArray();
        var fileName = file.Name;
        var (duplicate, candidates) = await Task.Run(() =>
        {
            var duplicate = _library.FindDuplicate(bytes);
            var matches = duplicate is null ? _library.List().Where(song =>
                string.Equals(song.OriginalFileName, fileName, StringComparison.OrdinalIgnoreCase)).ToArray() : [];
            return (duplicate, matches);
        });
        if (duplicate is not null)
            return duplicate;
        if (candidates.Length == 0)
            return await Task.Run(() => _library.Add(bytes, fileName));

        var (cancelled, target) = await ChooseImportAsync(fileName, candidates);
        if (cancelled)
            return null;
        if (target is null)
            return await Task.Run(() => _library.Add(bytes, fileName));
        var updated = await Task.Run(() => _library.Replace(target, bytes, fileName));
        if (updated.UpdatedExisting)
            SongsRemoved?.Invoke([target.Id]);
        return updated;
    }

    private async Task<(bool Cancelled, LibrarySong? Target)> ChooseImportAsync(string fileName, LibrarySong[] candidates)
    {
        var choice = new TaskCompletionSource<(bool, LibrarySong?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _importChoice = choice;
        ImportChoiceTitle.Text = T("ExistingTabFound", fileName);
        ImportTarget.ItemsSource = candidates.Select((song, index) => new ImportTargetOption(song,
            candidates.Length == 1 ? song.Title : $"{song.Title} · {T("SongVersionNumber", index + 1)} · {song.Format}")).ToArray();
        ImportTarget.SelectedIndex = candidates.Length == 1 ? 0 : -1;
        ImportChoiceOverlay.IsVisible = true;
        LibraryContent.IsEnabled = false;
        CancelImportChoice.Focus();
        try
        {
            return await choice.Task;
        }
        finally
        {
            _importChoice = null;
            ImportChoiceOverlay.IsVisible = false;
            LibraryContent.IsEnabled = true;
        }
    }

    private sealed record ImportTargetOption(LibrarySong Song, string Label)
    {
        public override string ToString() => Label;
    }

    private void ImportTargetChanged(object? sender, SelectionChangedEventArgs args) =>
        UpdateExistingButton.IsEnabled = ImportTarget.SelectedItem is ImportTargetOption;

    private void UpdateExistingClicked(object? sender, RoutedEventArgs args)
    {
        if (ImportTarget.SelectedItem is ImportTargetOption target)
            _importChoice?.TrySetResult((false, target.Song));
    }

    private void CreateCopyClicked(object? sender, RoutedEventArgs args) => _importChoice?.TrySetResult((false, null));
    private void CancelImportChoiceClicked(object? sender, RoutedEventArgs args) => _importChoice?.TrySetResult((true, null));

    internal Task<IReadOnlyList<LibrarySong>> SavedSongsAsync() => Task.Run(_library.List);

    internal async Task<string[]> DeleteSongsAsync(IEnumerable<string> ids)
    {
        var failed = new List<string>();
        var removed = new List<string>();
        foreach (var id in ids)
        {
            try
            {
                await Task.Run(() => _library.Delete(id));
                removed.Add(id);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failed.Add(id);
            }
        }
        if (removed.Count > 0)
        {
            SongsRemoved?.Invoke(removed);
            await ReloadSongsAsync();
        }
        return failed.ToArray();
    }

    private async Task OpenSongAsync(Func<Task<LibrarySelection?>> operation, string errorMessage, PracticeBookmark? bookmark = null)
    {
        if (_busy)
            return;

        SetBusy(true);
        SetStatus("");
        LibrarySelection? result = null;
        try
        {
            result = await operation();
        }
        catch (Exception error)
        {
            SetStatus(error is InvalidDataException ? error.Message : errorMessage);
        }
        finally
        {
            SetBusy(false);
        }

        if (result is not null)
            SongOpened?.Invoke(result, bookmark);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ImportSongButton.IsEnabled = FindBox.IsEnabled = CatalogList.IsEnabled = !busy;
        ContinueButton.IsEnabled = LibrarySettingsButton.IsEnabled = !busy;
        ResumeSongButton.IsEnabled = FavoriteSongButton.IsEnabled = OpenClipButton.IsEnabled = !busy;
        UpdateOpenButton();
        BusyChanged?.Invoke(busy);
    }

    private void SetStatus(string message)
    {
        LibraryStatus.Text = message;
        LibraryStatus.IsVisible = message.Length > 0;
    }
}
