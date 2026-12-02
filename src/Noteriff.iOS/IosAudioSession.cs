using AVFoundation;

namespace Noteriff.iOS;

// Capture may remain active while practice is paused for reference playback.
// In that case both audio engines use the existing play-and-record session.
internal sealed class IosAudioSession
{
    private readonly object _gate = new();
    private int _users;

    internal void Acquire(bool recording)
    {
        lock (_gate)
        {
            if (_users == 0)
            {
                var session = AVAudioSession.SharedInstance();
                var error = recording
                    ? session.SetCategory(AVAudioSessionCategory.PlayAndRecord, AVAudioSessionCategoryOptions.DefaultToSpeaker)
                    : session.SetCategory(AVAudioSessionCategory.Playback);
                if (error is not null)
                    throw new InvalidOperationException(error.LocalizedDescription);
                if (!session.SetActive(true, out error))
                    throw new InvalidOperationException(error?.LocalizedDescription ?? "Could not activate audio.");
            }
            _users++;
        }
    }

    internal void Release()
    {
        lock (_gate)
        {
            if (--_users == 0)
                AVAudioSession.SharedInstance().SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
        }
    }
}
