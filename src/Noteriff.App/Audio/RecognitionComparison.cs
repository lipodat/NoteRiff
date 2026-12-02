using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Noteriff.Core.Audio;

namespace Noteriff.App.Audio;

internal static class RecognitionComparison
{
    public static void WriteCsv(string wavePath, string reportPath)
    {
        using var input = new WaveFileReader(wavePath);
        if (input.WaveFormat.Channels != 1)
            throw new InvalidDataException("The diagnostic WAV must be mono.");

        var native = input.ToSampleProvider();
        var source = native.WaveFormat.SampleRate == BasicPitchModel.SampleRate
            ? native : new WdlResamplingSampleProvider(native, BasicPitchModel.SampleRate);
        var samples = new List<float>();
        var buffer = new float[4096];
        int read;
        while ((read = source.Read(buffer)) > 0)
            samples.AddRange(buffer.Take(read));

        using var model = new BasicPitchModel();
        using var writer = new StreamWriter(File.Open(reportPath, FileMode.CreateNew));
        writer.WriteLine("seconds,classic_midi,classic_attack,basic_pitch_active,basic_pitch_onsets");
        var analyzer = new PitchAnalyzer(BasicPitchModel.SampleRate);
        var settings = new PitchSettings();
        var window = new float[BasicPitchModel.WindowSamples];
        const int margin = 16;
        const int framesPerWindow = BasicPitchModel.FrameCount - 2 * margin;
        const int step = framesPerWindow * BasicPitchModel.Hop;
        var nextClassicSample = 0;
        int? classicPitch = null;
        var hadAttack = false;
        for (var start = 0; start < samples.Count; start += step)
        {
            var origin = start - margin * BasicPitchModel.Hop;
            Array.Clear(window);
            var first = Math.Max(0, origin);
            var count = Math.Min(window.Length - (first - origin), samples.Count - first);
            samples.CopyTo(first, window, first - origin, count);
            var frames = model.Predict(window, margin, framesPerWindow, origin / (double)BasicPitchModel.SampleRate);
            foreach (var frame in frames)
            {
                var through = (int)Math.Round(frame.CapturedAt * BasicPitchModel.SampleRate);
                if (through >= samples.Count)
                    break;
                while (nextClassicSample <= through)
                {
                    if (analyzer.AddSample(samples[nextClassicSample++], settings) is not { } classic)
                        continue;
                    classicPitch = classic.Pitch?.Midi;
                    hadAttack |= classic.HasAttack;
                }
                writer.WriteLine(FormattableString.Invariant(
                    $"{frame.CapturedAt:F6},{classicPitch},{(hadAttack ? 1 : 0)},{Pitches(frame.Active)},{Pitches(frame.Onsets)}"));
                hadAttack = false;
            }
        }
    }

    private static string Pitches(UInt128 bits) =>
        string.Join(' ', Enumerable.Range(21, 88).Where(midi => (bits & (UInt128.One << midi)) != 0));
}
