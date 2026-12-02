using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using Noteriff.App.Audio;
using Noteriff.Core.Music;
using static Noteriff.App.Localization.UiText;

namespace Noteriff.App.Practice;

public sealed class PracticeSettingsWindow : Window
{
    internal PracticeSettingsView View { get; } = new();

    public PracticeSettingsWindow()
    {
        Title = T("SettingsNoteriff");
        Width = 590;
        MaxHeight = 680;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Content = View;
        Closing += View.StopBeforeClosing;
        View.CloseRequested += preferences => Close(preferences);
    }

    internal void Configure(IAudioInput? input, ILogger<PracticeSettingsWindow>? logger,
        PracticePreferences preferences, TablatureTrack? track, SettingsPage page,
        int stringMask = TablatureTrack.AllStringsMask, bool editTrack = true)
    {
        Title = T(page == SettingsPage.TrackTuning ? "Tuning" : "SettingsNoteriff");
        View.Configure(input, logger, preferences, track, page, stringMask, editTrack);
    }
}
