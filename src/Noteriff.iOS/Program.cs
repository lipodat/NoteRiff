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
public sealed partial class AppDelegate : UIResponder, IUIApplicationDelegate
{
    // UIKit creates this delegate. Construct Avalonia's generic delegate from managed code.
    private readonly AvaloniaBootstrap _avalonia = new();

    [Export("application:didFinishLaunchingWithOptions:")]
    public bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions) =>
        _avalonia.FinishedLaunching(application, launchOptions);

    [Export("application:configurationForConnectingSceneSession:options:")]
    public UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession session, UISceneConnectionOptions options) =>
        _avalonia.GetConfiguration(application, session, options);
}

internal sealed class AvaloniaBootstrap : AvaloniaAppDelegate<NoteriffApplication>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        var audioSession = new IosAudioSession();
        NoteriffApplication.SingleViewAudioInput = new IosAudioInput(audioSession);
        NoteriffApplication.ReferenceNoteOutput = new IosNoteOutput(audioSession);
        return NoteriffApplication.ConfigureBuilder(base.CustomizeAppBuilder(builder));
    }
}
