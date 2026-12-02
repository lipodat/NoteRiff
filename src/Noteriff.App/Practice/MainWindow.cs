using Avalonia.Controls;

namespace Noteriff.App.Practice;

public sealed partial class MainWindow : Window
{
    internal MainView View { get; } = new();

    public MainWindow()
    {
        Title = "Noteriff";
        Width = 1120;
        Height = 700;
        MinWidth = 520;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = View;
        Closing += View.StopPracticeBeforeClosing;
    }
}
