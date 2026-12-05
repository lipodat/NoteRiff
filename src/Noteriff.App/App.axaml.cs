using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Noteriff.App.Audio;
using Noteriff.App.Localization;
using Noteriff.App.Practice;

namespace Noteriff.App;

public sealed partial class App : Application
{
    internal static IAudioInput? SingleViewAudioInput { get; set; }
    internal static IReferenceNoteOutput? ReferenceNoteOutput { get; set; }
    internal static bool IsNativeMobile => OperatingSystem.IsIOS() || OperatingSystem.IsAndroid();

    internal static AppBuilder CreateBuilder() => ConfigureBuilder(AppBuilder.Configure<App>());

    internal static AppBuilder ConfigureBuilder(AppBuilder builder) => builder
        .WithInterFont()
        .With(new FontManagerOptions
        {
            DefaultFamilyName = "fonts:Inter#Inter",
            FontFallbacks =
            [
                new FontFallback
                {
                    FontFamily = new FontFamily("avares://Noteriff.App/Assets/Fonts#Noto Music"),
                    UnicodeRange = UnicodeRange.Parse("U+266D-266F")
                }
            ]
        });

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            UiText.SetLanguage(PracticePreferences.Load(PracticePreferences.SettingsPath).Language);
            var registrations = new ServiceCollection()
                .AddLogging(logging => logging.AddDebug())
                .AddSingleton<MainWindow>();
            if (OperatingSystem.IsWindows())
                registrations.AddSingleton<IAudioInput, WasapiAudioInput>();

            var services = registrations.BuildServiceProvider();

            var window = services.GetRequiredService<MainWindow>();
            if (services.GetService<IAudioInput>() is { } input)
                window.View.ConfigureAudio(input, services.GetRequiredService<ILogger<PracticeSettingsWindow>>());
            window.RestoreWindowPlacement(MainWindowPlacement.SettingsPath, services.GetRequiredService<ILogger<MainWindow>>());

            desktop.Exit += (_, _) => services.Dispose();
            desktop.MainWindow = window;
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            UiText.SetLanguage(PracticePreferences.Load(PracticePreferences.SettingsPath).Language);
            activity.MainViewFactory = CreatePortableView;
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            if (IsNativeMobile)
                UiText.SetLanguage(PracticePreferences.Load(PracticePreferences.SettingsPath).Language);
            singleView.MainView = CreatePortableView();
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static MainView CreateIosView()
    {
        UiText.SetLanguage(PracticePreferences.Load(PracticePreferences.SettingsPath).Language);
        return CreatePortableView();
    }

    private static MainView CreatePortableView()
    {
        var view = new MainView();
        if (SingleViewAudioInput is { } input)
            view.ConfigureAudio(input, NullLogger<PracticeSettingsWindow>.Instance);
        else if (OperatingSystem.IsBrowser())
            view.ConfigureAudio(new LayoutPreviewAudioInput(), NullLogger<PracticeSettingsWindow>.Instance);
        view.OpenPreview();
        return view;
    }
}
