using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Noteriff.App.Library;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Practice;

public sealed partial class PracticeSettingsView
{
    private bool _changingLibrary;
    internal LibraryView? Library { private get; set; }

    private async void ManageTabsClicked(object? sender, RoutedEventArgs args)
    {
        if (Library is not { } library)
            return;

        SettingsContent.IsVisible = false;
        ManageTabsPage.IsVisible = true;
        CancelDeleteTabsButton.Focus();
        await StopAsync();
        await RefreshTabRowsAsync(library);
    }

    private async Task RefreshTabRowsAsync(LibraryView library, string[]? failed = null)
    {
        _changingLibrary = true;
        CancelDeleteTabsButton.IsEnabled = false;
        DeleteTabsButton.IsEnabled = false;
        DeleteTabRows.Children.Clear();
        ManageTabsStatus.Text = "";
        try
        {
            var songs = await library.SavedSongsAsync();
            var entries = songs.GroupBy(song => (song.Title.ToUpperInvariant(), song.Artist.ToUpperInvariant()))
                .SelectMany(group => group.Select((song, index) =>
                    (Song: song, Version: group.Count() > 1 ? T("SongVersionNumber", index + 1) : null)));
            foreach (var (song, version) in entries)
            {
                var row = new CheckBox
                {
                    Tag = song.Id,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                    Content = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = song.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                            new TextBlock
                            {
                                Text = string.Join(" · ", new[] { song.OriginalFileName ?? song.Format, version,
                                    song.AddedAt?.ToLocalTime().ToString("g") }.Where(value => !string.IsNullOrEmpty(value))),
                                TextWrapping = TextWrapping.Wrap
                            }
                        }
                    },
                    IsChecked = failed?.Contains(song.Id) == true
                };
                row.IsCheckedChanged += (_, _) => UpdateDeleteButton();
                var surface = new Border { Background = Brushes.Transparent, Child = row };
                surface.Tapped += (_, args) =>
                {
                    if (args.Source == surface)
                        row.IsChecked = row.IsChecked != true;
                };
                DeleteTabRows.Children.Add(surface);
            }
            ManageTabsStatus.Text = failed is { Length: > 0 } ? T("CouldNotDeleteTabs", failed.Length) :
                songs.Count == 0 ? T("NoSavedTabsToDelete") : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ManageTabsStatus.Text = T("Не вдалося прочитати збережені пісні.");
        }
        finally
        {
            _changingLibrary = false;
            CancelDeleteTabsButton.IsEnabled = true;
            UpdateDeleteButton();
        }
    }

    private string[] SelectedTabIds() => DeleteTabRows.Children.OfType<Border>().Select(surface => surface.Child).OfType<CheckBox>()
        .Where(row => row.IsChecked == true).Select(row => (string)row.Tag!).ToArray();

    private void UpdateDeleteButton() => DeleteTabsButton.IsEnabled = !_changingLibrary && SelectedTabIds().Length > 0;

    private void LeaveManageTabsClicked(object? sender, RoutedEventArgs args) => CloseManageTabs();

    private void CloseManageTabs()
    {
        ConfirmDeleteOverlay.IsVisible = ManageTabsPage.IsVisible = false;
        ManageTabsContent.IsEnabled = SettingsContent.IsVisible = true;
    }

    private void RequestDeletionClicked(object? sender, RoutedEventArgs args)
    {
        var count = SelectedTabIds().Length;
        if (_changingLibrary || count == 0)
            return;
        ConfirmDeleteText.Text = T("ConfirmDeleteTabCount", count);
        ManageTabsContent.IsEnabled = false;
        ConfirmDeleteOverlay.IsVisible = true;
        DeclineDeleteButton.Focus();
    }

    private void DeclineDeleteClicked(object? sender, RoutedEventArgs args) => CloseDeleteConfirmation();

    private void CloseDeleteConfirmation()
    {
        ConfirmDeleteOverlay.IsVisible = false;
        ManageTabsContent.IsEnabled = true;
        DeleteTabsButton.Focus();
    }

    private async void ConfirmDeleteClicked(object? sender, RoutedEventArgs args)
    {
        if (!ConfirmDeleteOverlay.IsVisible || _changingLibrary || Library is not { } library)
            return;
        var selected = SelectedTabIds();
        ConfirmDeleteOverlay.IsVisible = false;
        _changingLibrary = true;
        try
        {
            var failed = await library.DeleteSongsAsync(selected);
            await RefreshTabRowsAsync(library, failed);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ManageTabsStatus.Text = T("Не вдалося прочитати збережені пісні.");
        }
        finally
        {
            _changingLibrary = false;
            ManageTabsContent.IsEnabled = true;
            UpdateDeleteButton();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && HandleLibraryEscape())
            e.Handled = true;
        base.OnKeyDown(e);
    }

    internal bool HandleLibraryEscape()
    {
        if (!ManageTabsPage.IsVisible)
            return false;
        if (!_changingLibrary)
        {
            if (ConfirmDeleteOverlay.IsVisible)
                CloseDeleteConfirmation();
            else
                CloseManageTabs();
        }
        return true;
    }
}
