using Avalonia;
using Avalonia.iOS;
using Foundation;
using UIKit;
using NoteriffApplication = Noteriff.App.App;

namespace Noteriff.iOS;

internal static class Program
{
    private static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
}

[Register("AppDelegate")]
public sealed partial class AppDelegate : AvaloniaAppDelegate<NoteriffApplication>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        var audioSession = new IosAudioSession();
        NoteriffApplication.SingleViewAudioInput = new IosAudioInput(audioSession);
        NoteriffApplication.ReferenceNoteOutput = new IosNoteOutput(audioSession);
        return NoteriffApplication.ConfigureBuilder(base.CustomizeAppBuilder(builder));
    }
}
