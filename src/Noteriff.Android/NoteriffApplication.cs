using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using SharedApp = Noteriff.App.App;

namespace Noteriff.Android;

[global::Android.App.Application]
public sealed class NoteriffApplication(nint handle, JniHandleOwnership ownership)
    : AvaloniaAndroidApplication<SharedApp>(handle, ownership)
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        SharedApp.ReferenceNoteOutput = new AndroidNoteOutput(Assets!);
        return SharedApp.ConfigureBuilder(base.CustomizeAppBuilder(builder));
    }
}
