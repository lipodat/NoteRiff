using Avalonia;
using Avalonia.Controls;
using Noteriff.App.Practice;

namespace Noteriff.App.Tests;

public sealed class MainWindowPlacementTests
{
    [Theory]
    [InlineData(-1928, 0, true)]
    [InlineData(-1200, 40, true)]
    [InlineData(-1929, 0, false)]
    [InlineData(-1000, 250, false)]
    public void KeepsOnScreenPositionsIncludingWindowsSnappedToTheLeft(int x, int y, bool visible)
    {
        var leftMonitor = new PixelRect(-1920, 0, 1920, 1040);
        var placement = new MainWindowPlacement(x, y, 850, 950, WindowState.Normal);
        var frame = new PixelSize(866, 990);

        Assert.Equal(visible, placement.Fits(leftMonitor, frame, 1));
        Assert.False(placement.Fits(new PixelRect(0, 0, 1920, 1040), frame, 1));
        Assert.Equal(new PixelPoint(-1393, 25), MainWindowPlacement.Center(leftMonitor, frame));
    }

    [Theory]
    [InlineData(WindowState.Maximized, WindowState.Maximized)]
    [InlineData(WindowState.FullScreen, WindowState.FullScreen)]
    [InlineData(WindowState.Minimized, WindowState.Normal)]
    public void SavesNormalBoundsAndRestoresTheLastUsableState(WindowState saved, WindowState restored)
    {
        var directory = Directory.CreateTempSubdirectory("NoteriffWindowTests");
        try
        {
            var path = Path.Combine(directory.FullName, "window.json");
            Assert.Null(MainWindowPlacement.Load(path));
            var placement = new MainWindowPlacement(-900, 15, 850, 955, saved);

            placement.Save(path);

            Assert.Equal(placement with { State = restored }, MainWindowPlacement.Load(path));
            File.WriteAllText(path, "{");
            Assert.Null(MainWindowPlacement.Load(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
