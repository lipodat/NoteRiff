using System.Runtime.InteropServices;
using AVFoundation;
using Foundation;
using MeltySynth;
using Noteriff.App.Audio;

namespace Noteriff.iOS;

internal sealed class IosNoteOutput(IosAudioSession audioSession) : IReferenceNoteOutput
{
    private readonly Lazy<SoundFont> _soundFont = new(() =>
        new SoundFont(Path.Combine(NSBundle.MainBundle.ResourcePath!, "Audio", "GeneralUser-GS.sf2")));
    private double _position;

    public double Position => Volatile.Read(ref _position);

    public async Task PlayAsync(Func<int, SoundFont, NotePreview> createPreview, CancellationToken cancellation,
        Action<double> reportPosition)
    {
        Volatile.Write(ref _position, 0);
        audioSession.Acquire(recording: false);
        try
        {
            var playback = Task.Run(() => PlayOnEngineAsync(createPreview, cancellation), cancellation);
            while (!playback.IsCompleted)
            {
                await Task.WhenAny(playback, Task.Delay(33));
                if (Position > 0)
                    reportPosition(Position);
            }
            await playback;
        }
        finally
        {
            audioSession.Release();
        }
    }

    private async Task PlayOnEngineAsync(Func<int, SoundFont, NotePreview> createPreview, CancellationToken cancellation)
    {
        var sampleRate = (int)AVAudioSession.SharedInstance().SampleRate;
        var preview = createPreview(sampleRate, _soundFont.Value);
        var samples = new float[sampleRate / 8];
        using var format = new AVAudioFormat(sampleRate, 1);
        using var engine = new AVAudioEngine();
        using var player = new AVAudioPlayerNode();
        engine.AttachNode(player);
        // These overloads also work with the Xcode 26.6 SDK.
#pragma warning disable CA1422
        engine.Connect(player, engine.MainMixerNode, format);
#pragma warning restore CA1422
        engine.Prepare();
        if (!engine.StartAndReturnError(out var error))
            throw new InvalidOperationException(error?.LocalizedDescription ?? "Could not start playback.");

        long queued = 0;
        var endOfScore = false;
        void FillBuffer(long rendered)
        {
            while (!endOfScore && queued - rendered < samples.Length * 3)
            {
                cancellation.ThrowIfCancellationRequested();
                var count = preview.Read(samples);
                endOfScore = count < samples.Length;
                if (count == 0)
                    break;
                var buffer = new AVAudioPcmBuffer(format, (uint)count) { FrameLength = (uint)count };
                try
                {
                    Marshal.Copy(samples, 0, Marshal.ReadIntPtr(buffer.FloatChannelData), count);
                    player.ScheduleBuffer(buffer, buffer.Dispose);
                }
                catch
                {
                    buffer.Dispose();
                    throw;
                }
                queued += count;
            }
        }

        try
        {
            FillBuffer(0);
            if (queued == 0)
                return;
#pragma warning disable CA1422
            player.Play();
#pragma warning restore CA1422
            var stalled = System.Diagnostics.Stopwatch.StartNew();
            long rendered = 0;
            while (!endOfScore || rendered < queued)
            {
                await Task.Delay(15, cancellation).ConfigureAwait(false);
                using var renderTime = player.LastRenderTime;
                using var playerTime = renderTime is null ? null : player.GetPlayerTimeFromNodeTime(renderTime);
                if (playerTime is { } time && time.SampleTime > rendered)
                {
                    rendered = time.SampleTime;
                    Volatile.Write(ref _position, Math.Min(rendered, queued) / (double)sampleRate);
                    stalled.Restart();
                }
                if (!engine.Running || stalled.Elapsed.TotalSeconds > 2)
                    throw new InvalidOperationException("The audio output stopped.");
                FillBuffer(rendered);
            }
            await Task.Delay(TimeSpan.FromSeconds(AVAudioSession.SharedInstance().OutputLatency), cancellation)
                .ConfigureAwait(false);
        }
        finally
        {
            player.Stop();
            engine.Stop();
        }
    }
}
