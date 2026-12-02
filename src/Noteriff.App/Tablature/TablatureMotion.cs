namespace Noteriff.App.Tablature;

internal readonly record struct TablatureMotion(double From, double To, double StartedAt)
{
    private const double WaitSpeed = 1.4;
    private const double MaxTravelSeconds = .32;

    public double At(double time)
    {
        var duration = Math.Min(MaxTravelSeconds, (To - From) / WaitSpeed);
        return duration <= 0 ? To : From + (To - From) * Math.Clamp((time - StartedAt) / duration, 0, 1);
    }

    public static double SnapPixel(double position, double scale) => Math.Round(position * scale) / scale;
}
