using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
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
public sealed partial class AppDelegate : UIApplicationDelegate, IAvaloniaAppDelegate
{
    public event EventHandler<ActivatedEventArgs>? Activated;
    public event EventHandler<ActivatedEventArgs>? Deactivated;

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        var audioSession = new IosAudioSession();
        NoteriffApplication.SingleViewAudioInput = new IosAudioInput(audioSession);
        NoteriffApplication.ReferenceNoteOutput = new IosNoteOutput(audioSession);
        NoteriffApplication.ConfigureBuilder(AppBuilder.Configure<NoteriffApplication>().UseiOS(this))
            .SetupWithoutStarting();
        return true;
    }

    public override UISceneConfiguration GetConfiguration(UIApplication application, UISceneSession session, UISceneConnectionOptions options)
    {
        var configuration = session.Configuration;
        if (session.Role == UIWindowSceneSessionRole.Application)
            configuration.DelegateType = typeof(SceneDelegate);
        return configuration;
    }

    internal void OnEnteringForeground() => Activated?.Invoke(this, new ActivatedEventArgs(ActivationKind.Background));
    internal void OnEnteredBackground() => Deactivated?.Invoke(this, new ActivatedEventArgs(ActivationKind.Background));
}

[Register("NoteriffSceneDelegate")]
public sealed partial class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    private AvaloniaView? _view;

    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions options)
    {
        if (scene is not UIWindowScene windowScene || session.Role != UIWindowSceneSessionRole.Application)
            return;

        var content = NoteriffApplication.CreateIosView();
        if (Environment.GetEnvironmentVariable("NOTERIFF_IOS_SMOKE_TEST") == "1")
            content.Loaded += (_, _) => Console.WriteLine("NoteRiff main view loaded");

        var view = new AvaloniaView { Content = content };
        var controller = new DefaultAvaloniaViewController { View = view };
        view.InitWithController(controller);
        Window = new UIWindow(windowScene) { RootViewController = controller };
        _view = view;
        Window.MakeKeyAndVisible();
    }

    [Export("sceneWillEnterForeground:")]
    public void WillEnterForeground(UIScene scene) => (UIApplication.SharedApplication.Delegate as AppDelegate)?.OnEnteringForeground();

    [Export("sceneDidEnterBackground:")]
    public void DidEnterBackground(UIScene scene) => (UIApplication.SharedApplication.Delegate as AppDelegate)?.OnEnteredBackground();

    [Export("sceneDidDisconnect:")]
    public void DidDisconnect(UIScene scene)
    {
        Window = null;
        if (_view is not null)
        {
            _view.Content = null;
            _view.Dispose();
            _view = null;
        }
    }
}
