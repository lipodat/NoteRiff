using System.Runtime.InteropServices.JavaScript;
using Avalonia.Browser;
using Noteriff.App;
using Noteriff.App.Localization;
using Noteriff.Browser;

UiText.SetLanguage(BrowserLanguage.Get());
BrowserLanguage.SetRotateDeviceMessage(UiText.T("RotateDevice"));
UiText.LanguageChanged += language =>
{
    BrowserLanguage.Save(language);
    BrowserLanguage.SetRotateDeviceMessage(UiText.T("RotateDevice"));
};
App.SingleViewAudioInput = BrowserAudio.CaptureAvailable() ? new BrowserAudioInput() : null;
App.ReferenceNoteOutput = new BrowserNoteOutput();
await App.CreateBuilder().StartBrowserAppAsync("noteriff", new BrowserPlatformOptions { PreferFileDialogPolyfill = true });

internal static partial class BrowserLanguage
{
    [JSImport("getLanguage", "noteriff")]
    internal static partial string? Get();

    [JSImport("saveLanguage", "noteriff")]
    internal static partial void Save(string language);

    [JSImport("setRotateDeviceMessage", "noteriff")]
    internal static partial void SetRotateDeviceMessage(string message);
}
