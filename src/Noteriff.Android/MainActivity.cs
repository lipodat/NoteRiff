using Android.App;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;
using Avalonia.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using Noteriff.App.Practice;

namespace Noteriff.Android;

[Activity(Name = "com.noteriff.app.MainActivity", MainLauncher = true, Exported = true,
    Theme = "@style/NoteriffTheme", ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden)]
public sealed class MainActivity : AvaloniaMainActivity
{
    private const int MicrophoneRequest = 1;
    private const string MicrophonePermission = global::Android.Manifest.Permission.RecordAudio;
    private TaskCompletionSource<bool>? _microphoneRequest;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (Content is MainView view)
        {
            if (TopLevel.GetTopLevel(view)?.InsetsManager is { } insets)
                insets.DisplayEdgeToEdgePreference = true;
            view.ConfigureAudio(new AndroidAudioInput(RequestMicrophoneAsync), NullLogger<PracticeSettingsWindow>.Instance);
        }
    }

    private Task<bool> RequestMicrophoneAsync()
    {
        if (CheckSelfPermission(MicrophonePermission) == Permission.Granted)
            return Task.FromResult(true);
        if (_microphoneRequest is not null)
            return _microphoneRequest.Task;

        var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _microphoneRequest = request;
        try
        {
            RequestPermissions([MicrophonePermission], MicrophoneRequest);
            return request.Task;
        }
        catch
        {
            _microphoneRequest = null;
            throw;
        }
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == MicrophoneRequest)
        {
            _microphoneRequest?.TrySetResult(grantResults is [Permission.Granted]);
            _microphoneRequest = null;
        }
    }

    protected override async void OnStop()
    {
        base.OnStop();
        if (Content is MainView view)
            await view.SuspendMobileAudioAsync();
    }

    protected override void OnDestroy()
    {
        _microphoneRequest?.TrySetResult(false);
        _microphoneRequest = null;
        base.OnDestroy();
    }
}
