using System.Diagnostics;
using Android.Content.Res;
using Android.Media;
using MeltySynth;
using Noteriff.App.Audio;
using AudioEncoding = Android.Media.Encoding;

namespace Noteriff.Android;

internal sealed class AndroidNoteOutput(AssetManager assets) : IReferenceNoteOutput
{
    private const int SampleRate = 48_000;
    private const int FramesPerBlock = SampleRate / 50;
    private const string SoundFontPath = "Audio/GeneralUser-GS.sf2";
    private readonly Lazy<SoundFont> _soundFont = new(() =>
    {
        using var asset = assets.Open(SoundFontPath);
        using var stream = new MemoryStream();
        asset.CopyTo(stream);
        stream.Position = 0;
        return new SoundFont(stream);
    });
    private sealed record Playhead(long Frames, long WrittenFrames, long Timestamp);
    private Playhead? _playhead;
    private double _displayPosition;

    public double Position
    {
        get
        {
            if (Volatile.Read(ref _playhead) is not { } playhead)
                return 0;

            var elapsed = Math.Min(Stopwatch.GetElapsedTime(playhead.Timestamp).TotalSeconds,
                2.0 * FramesPerBlock / SampleRate);
            var frames = Math.Min(playhead.WrittenFrames, playhead.Frames + elapsed * SampleRate);
            return _displayPosition = Math.Max(_displayPosition, frames / SampleRate);
        }
    }

    public async Task PlayAsync(Func<int, SoundFont, NotePreview> createPreview, CancellationToken cancellation,
        Action<double> reportPosition)
    {
        Volatile.Write(ref _playhead, null);
        _displayPosition = 0;
        var playback = Task.Run(() => PlayOnWorkerAsync(createPreview, cancellation), cancellation);
        while (!playback.IsCompleted)
        {
            await Task.WhenAny(playback, Task.Delay(33));
            var position = Position;
            if (position > 0)
                reportPosition(position);
        }
        await playback;
    }

    private async Task PlayOnWorkerAsync(Func<int, SoundFont, NotePreview> createPreview, CancellationToken cancellation)
    {
        var preview = createPreview(SampleRate, _soundFont.Value);
        cancellation.ThrowIfCancellationRequested();
        var pcm = new short[FramesPerBlock];
        var samples = new float[pcm.Length];
        var minimum = AudioTrack.GetMinBufferSize(SampleRate, ChannelOut.Mono, AudioEncoding.Pcm16bit);
        if (minimum <= 0)
            throw new InvalidOperationException("Android audio output is unavailable.");

        using var attributesBuilder = new AudioAttributes.Builder();
        using var attributes = attributesBuilder.SetUsage(AudioUsageKind.Media)!.SetContentType(AudioContentType.Music)!.Build();
        using var formatBuilder = new AudioFormat.Builder();
        using var format = formatBuilder.SetEncoding(AudioEncoding.Pcm16bit)!.SetSampleRate(SampleRate)!
            .SetChannelMask(ChannelOut.Mono)!.Build();
        using var trackBuilder = new AudioTrack.Builder();
        using var track = trackBuilder.SetAudioAttributes(attributes!)!.SetAudioFormat(format!)!
            .SetTransferMode(AudioTrackMode.Stream)!
            .SetBufferSizeInBytes(Math.Max(minimum, SampleRate * sizeof(short) * 3 / 16))!.Build();

        long written = 0;
        try
        {
            if (track.State != AudioTrackState.Initialized)
                throw new InvalidOperationException("Android audio output is unavailable.");
            var read = preview.Read(samples);
            if (read == 0)
                return;
            track.Play();
            while (read > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                for (var index = 0; index < read; index++)
                    pcm[index] = (short)(samples[index] * short.MaxValue);
                for (var offset = 0; offset < read;)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var count = track.Write(pcm, offset, read - offset);
                    if (count <= 0)
                        throw new InvalidOperationException("Android playback stopped.");
                    offset += count;
                    written += count;
                    UpdatePosition(track, written);
                }
                read = preview.Read(samples);
            }

            var stalled = Stopwatch.StartNew();
            while ((_playhead?.Frames ?? 0) < written)
            {
                await Task.Delay(15, cancellation).ConfigureAwait(false);
                if (UpdatePosition(track, written))
                    stalled.Restart();
                if (stalled.Elapsed.TotalSeconds > 2)
                    throw new InvalidOperationException("Android playback stopped.");
            }
        }
        finally
        {
            track.Release();
        }
    }

    private bool UpdatePosition(AudioTrack track, long writtenFrames)
    {
        var frames = Math.Min(writtenFrames, unchecked((uint)track.PlaybackHeadPosition));
        if (frames <= (_playhead?.Frames ?? 0))
            return false;
        Volatile.Write(ref _playhead, new Playhead(frames, writtenFrames, Stopwatch.GetTimestamp()));
        return true;
    }
}
