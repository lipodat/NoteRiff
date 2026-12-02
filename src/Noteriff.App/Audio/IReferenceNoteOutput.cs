using MeltySynth;

namespace Noteriff.App.Audio;

internal interface IReferenceNoteOutput
{
    Task PlayAsync(Func<int, SoundFont, NotePreview> createPreview, CancellationToken cancellation, Action<double> reportPosition);
    double Position { get; }
}
