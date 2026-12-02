using Avalonia;
using Noteriff.App.Audio;

namespace Noteriff.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--compare-recognition", var wave, var report])
        {
            RecognitionComparison.WriteCsv(wave, report);
            return;
        }

        App.CreateBuilder()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
    }
}
