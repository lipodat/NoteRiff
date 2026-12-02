using System.Runtime.Versioning;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Audio;

internal sealed class MetronomePlayer : IAsyncDisposable
{
    private readonly WasapiPlayer _player;
    private readonly MetronomeSource _source;
    private Exception? _failure;

    [SupportedOSPlatform("windows")]
    private MetronomePlayer(WasapiPlayer player, MetronomeSource source)
    {
        _player = player;
        _source = source;
        StartLeadSeconds = player.AverageLatency.TotalSeconds + .04;
        player.PlaybackStopped += OnPlaybackStopped;
    }

    internal Exception? Failure => Volatile.Read(ref _failure);
    internal double StartLeadSeconds { get; }

    [SupportedOSPlatform("windows")]
    internal static async Task<MetronomePlayer> StartAsync(TablatureTrack track, MetronomeMode mode,
        PracticeMix mix, Func<int, ScoreSynth?> createPart, Func<int, ScoreSynth?> createBacking)
    {
        var player = new WasapiPlayerBuilder().WithLatency(30).WithLowLatency().Build();
        try
        {
            var rate = player.DeviceMixFormat.SampleRate;
            var source = new MetronomeSource(rate, track, mode,
                () => MetronomeSource.WallTime + player.CurrentLatency.TotalSeconds, mix, createPart(rate), createBacking(rate));
            player.Init(new SampleToWaveProvider(source));
            var metronome = new MetronomePlayer(player, source);
            player.Play();
            return metronome;
        }
        catch
        {
            await player.DisposeAsync();
            throw;
        }
    }

    internal void Update(TempoPlaybackClock clock) => _source.Update(clock);
    internal void SetMix(PracticeMix mix) => _source.SetMix(mix);

    private void OnPlaybackStopped(object? sender, StoppedEventArgs args) =>
        Volatile.Write(ref _failure, args.Exception ?? new InvalidOperationException("The metronome output stopped."));

    public async ValueTask DisposeAsync()
    {
        if (!OperatingSystem.IsWindows())
            return;
        _player.PlaybackStopped -= OnPlaybackStopped;
        await _player.DisposeAsync();
    }
}
