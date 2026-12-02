using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;

namespace Noteriff.App.Practice;

public sealed partial class MainWindow
{
    internal void FitDialog(Window dialog)
    {
        var inset = dialog is MainWindow ? 0 : 16;
        var width = Math.Max(1, ClientSize.Width - inset);
        var height = Math.Max(1, ClientSize.Height - inset);
        dialog.MinWidth = Math.Min(dialog.MinWidth, width);
        dialog.MinHeight = Math.Min(dialog.MinHeight, height);
        dialog.MaxWidth = Math.Min(dialog.MaxWidth, width);
        dialog.MaxHeight = Math.Min(dialog.MaxHeight, height);
        if (double.IsFinite(dialog.Width))
            dialog.Width = Math.Min(dialog.Width, dialog.MaxWidth);
        if (double.IsFinite(dialog.Height))
            dialog.Height = Math.Min(dialog.Height, dialog.MaxHeight);
    }

    internal void RestoreWindowPlacement(string path, ILogger<MainWindow> logger)
    {
        var saved = MainWindowPlacement.Load(path);
        var lastState = saved?.State ?? WindowState.Normal;
        // Use the native frame if it is already available before the window opens.
        var frame = FrameSize is { } outer && outer.Width > ClientSize.Width && outer.Height > ClientSize.Height
            ? new Size(outer.Width - ClientSize.Width, outer.Height - ClientSize.Height)
            : new Size(16, 40);
        var defaultSize = new Size(Width, Height);
        var minimumSize = new Size(MinWidth, MinHeight);
        var requested = saved is { } placement ? new Size(placement.Width, placement.Height) : defaultSize;

        Size SizeOn(Screen screen)
        {
            var available = AvailableClientSize(screen);
            return new Size(Math.Min(Math.Max(minimumSize.Width, requested.Width), available.Width),
                Math.Min(Math.Max(minimumSize.Height, requested.Height), available.Height));
        }

        Size AvailableClientSize(Screen screen) => new(
            Math.Max(1, Math.Floor(screen.WorkingArea.Width / screen.Scaling - frame.Width)),
            Math.Max(1, Math.Floor(screen.WorkingArea.Height / screen.Scaling - frame.Height)));

        PixelSize FrameOn(Screen screen, Size client) => new(
            (int)Math.Ceiling((client.Width + frame.Width) * screen.Scaling),
            (int)Math.Ceiling((client.Height + frame.Height) * screen.Scaling));

        var savedScreen = saved is { } candidate ? Screens.All.FirstOrDefault(screen =>
            candidate.Fits(screen.WorkingArea, FrameOn(screen, SizeOn(screen)), screen.Scaling)) : null;
        if ((savedScreen ?? Screens.Primary ?? Screens.All.FirstOrDefault()) is { } startupScreen)
        {
            var available = AvailableClientSize(startupScreen);
            MinWidth = Math.Min(minimumSize.Width, available.Width);
            MinHeight = Math.Min(minimumSize.Height, available.Height);
            var size = SizeOn(startupScreen);
            Width = size.Width;
            Height = size.Height;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = savedScreen is not null && saved is { } restored ? new PixelPoint(restored.X, restored.Y)
                : MainWindowPlacement.Center(startupScreen.WorkingArea, FrameOn(startupScreen, size));
        }

        var normal = new MainWindowPlacement(Position.X, Position.Y, Width, Height, WindowState.Normal);
        void CaptureNormal()
        {
            if (IsVisible && WindowState == WindowState.Normal && ClientSize.Width > 0 && ClientSize.Height > 0)
                normal = new MainWindowPlacement(Position.X, Position.Y, ClientSize.Width, ClientSize.Height, WindowState.Normal);
        }

        // Native move and resize notifications can arrive before the window state changes.
        void QueueCapture() => Dispatcher.UIThread.Post(CaptureNormal, DispatcherPriority.Background);
        PositionChanged += (_, _) => QueueCapture();
        Resized += (_, _) => QueueCapture();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty && WindowState != WindowState.Minimized)
            {
                lastState = WindowState;
                QueueCapture();
            }
        };
        Opened += (_, _) =>
        {
            CaptureNormal();
            WindowState = lastState;
        };
        Closing += (_, args) =>
        {
            if (args.Cancel)
                return;

            CaptureNormal();
            if (WindowState is WindowState.Maximized or WindowState.FullScreen && Screens.ScreenFromWindow(this) is { } currentScreen)
            {
                var size = FrameOn(currentScreen, new Size(normal.Width, normal.Height));
                if (!normal.Fits(currentScreen.WorkingArea, size, currentScreen.Scaling))
                {
                    var center = MainWindowPlacement.Center(currentScreen.WorkingArea, size);
                    normal = normal with { X = center.X, Y = center.Y };
                }
            }

            try
            {
                (normal with { State = lastState }).Save(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(error, "Could not save the main window placement.");
            }
        };
    }
}

internal sealed record MainWindowPlacement(int X, int Y, double Width, double Height, WindowState State)
{
    internal static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noteriff", "window.json");

    internal bool Fits(PixelRect workArea, PixelSize frame, double scaling)
    {
        // Windows includes the invisible sizing border in the bounds of snapped windows.
        var border = (int)Math.Ceiling(8 * scaling);
        return X >= (long)workArea.X - border && Y >= (long)workArea.Y - border &&
            (long)X + frame.Width <= (long)workArea.Right + border &&
            (long)Y + frame.Height <= (long)workArea.Bottom + border;
    }

    internal static PixelPoint Center(PixelRect workArea, PixelSize frame) => new(
        workArea.X + Math.Max(0, (workArea.Width - frame.Width) / 2),
        workArea.Y + Math.Max(0, (workArea.Height - frame.Height) / 2));

    internal static MainWindowPlacement? Load(string path)
    {
        try
        {
            var placement = JsonSerializer.Deserialize<MainWindowPlacement>(File.ReadAllText(path));
            return placement is { Width: > 0 and < double.PositiveInfinity, Height: > 0 and < double.PositiveInfinity }
                ? placement with { State = placement.State is WindowState.Maximized or WindowState.FullScreen ? placement.State : WindowState.Normal }
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
