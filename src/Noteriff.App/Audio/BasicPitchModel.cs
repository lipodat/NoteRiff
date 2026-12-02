using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Noteriff.App.Audio;

internal readonly record struct BasicPitchFrame(double CapturedAt, UInt128 Active, UInt128 Onsets);

internal sealed class BasicPitchModel : IDisposable
{
    public const int SampleRate = 22050;
    public const int Hop = 256;
    public const int WindowSamples = 2 * SampleRate - Hop;
    public const int FrameCount = 172;
    private const int FirstMidi = 21;
    private const int PitchCount = 88;
    private const string AudioInput = "serving_default_input_2:0";
    private const string NoteOutput = "StatefulPartitionedCall:1";
    private const string OnsetOutput = "StatefulPartitionedCall:2";
    private readonly InferenceSession _session;

    public BasicPitchModel()
    {
        using var resource = typeof(BasicPitchModel).Assembly
            .GetManifestResourceStream("Noteriff.App.Audio.basic-pitch.onnx")!;
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _session = new InferenceSession(bytes.ToArray(), options);
    }

    public BasicPitchFrame[] Predict(float[] audio, int firstFrame, int frameCount, double windowStart)
    {
        var input = new DenseTensor<float>(audio.AsMemory(0, WindowSamples), [1, WindowSamples, 1]);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(AudioInput, input)], [NoteOutput, OnsetOutput]);
        var notes = results.First(result => result.Name == NoteOutput).AsTensor<float>();
        var onsets = results.First(result => result.Name == OnsetOutput).AsTensor<float>();
        var frames = new BasicPitchFrame[frameCount];
        for (var i = 0; i < frames.Length; i++)
        {
            var index = firstFrame + i;
            UInt128 active = 0;
            UInt128 attacks = 0;
            for (var pitch = 0; pitch < PitchCount; pitch++)
            {
                var bit = UInt128.One << (pitch + FirstMidi);
                if (notes[0, index, pitch] >= .30f)
                    active |= bit;
                if (onsets[0, index, pitch] >= .50f)
                    attacks |= bit;
            }
            frames[i] = new BasicPitchFrame(windowStart + index * Hop / (double)SampleRate, active, attacks);
        }
        return frames;
    }

    public void Dispose() => _session.Dispose();
}
