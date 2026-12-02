using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Noteriff.Core.Audio;

namespace Noteriff.App.Audio;

[SupportedOSPlatform("windows")]
internal sealed class WasapiAudioInput(ILogger<WasapiAudioInput> logger) : IAudioInput
{
    public AudioInputDevice? GetDefaultDevice()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia, out var endpoint) || endpoint is null)
            return null;

        using (endpoint)
            return new AudioInputDevice(endpoint.ID, endpoint.FriendlyName);
    }

    public IReadOnlyList<AudioInputDevice> GetDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        var devices = new List<AudioInputDevice>(endpoints.Count);
        foreach (var endpoint in endpoints)
        {
            using (endpoint)
                devices.Add(new AudioInputDevice(endpoint.ID, endpoint.FriendlyName));
        }

        return devices;
    }

    public AudioInputFormat GetFormat(AudioInputDevice device)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var endpoint = enumerator.GetDevice(device.Id);
        using var client = endpoint.CreateAudioClient();
        var format = client.MixFormat;
        return new AudioInputFormat(format.SampleRate, format.Channels);
    }

    public async Task<IAudioInputSession> StartAsync(AudioInputDevice device, int channelIndex, PitchSettings settings)
    {
        using var enumerator = new MMDeviceEnumerator();
        var endpoint = enumerator.GetDevice(device.Id);
        WasapiRecorder? recorder = null;
        WasapiInputSession? session = null;
        try
        {
            recorder = new WasapiRecorderBuilder().WithDevice(endpoint).WithLowLatency().Build();
            session = new WasapiInputSession(endpoint, recorder, channelIndex, settings);
            recorder.StartRecording();
            logger.LogInformation(
                "WASAPI started on {Device}, channel {Channel}/{Channels}, {SampleRate} Hz, {Bits} bits, low latency {LowLatency}",
                device.Name, channelIndex + 1, recorder.WaveFormat.Channels, recorder.WaveFormat.SampleRate,
                recorder.WaveFormat.BitsPerSample, recorder.LowLatencyActive);
            return session;
        }
        catch
        {
            if (session is not null)
                await session.DisposeAsync();
            else
            {
                try
                {
                    if (recorder is not null)
                        await recorder.DisposeAsync();
                }
                finally
                {
                    endpoint.Dispose();
                }
            }

            throw;
        }
    }
}
