using AlphaTab.Importer;
using System.IO.Compression;
using static Noteriff.App.Localization.UiText;
using AlphaTab.Model;
using AlphaTab.Midi;
using Noteriff.App.Audio;
using Noteriff.Core.Audio;
using Noteriff.Core.Music;

namespace Noteriff.App.Import;

internal sealed record GuitarProImportResult(string Title, string Artist, string Extension,
    IReadOnlyList<TablatureTrack> Tracks, IReadOnlyList<(string Key, object?[] Arguments)> WarningMessages,
    IReadOnlyList<GuitarProSection> Sections, GuitarProPlayback? Playback = null, IReadOnlyList<ScoreAudioPart>? AudioParts = null)
{
    internal IReadOnlyList<string> Warnings => WarningMessages.Select(warning => T(warning.Key, warning.Arguments)).ToArray();

    internal string TrackName(int index)
    {
        var title = Tracks[index].Title;
        var prefix = $"{Title} — ";
        return title.StartsWith(prefix, StringComparison.Ordinal) ? title[prefix.Length..] : title;
    }
}

internal sealed record GuitarProPlayback(IReadOnlyList<TablatureTrack> Tracks, IReadOnlyList<GuitarProSection> Sections,
    IReadOnlyList<ScoreAudioPart> AudioParts);

internal sealed record GuitarProSection(string Title, int FirstMeasure, int LastMeasure)
{
    public override string ToString() => $"{Title} · {FirstMeasure + 1}–{LastMeasure + 1}";
}

internal static class GuitarProImporter
{
    private const double TicksPerQuarter = 960;
    internal static IReadOnlyList<string> Extensions { get; } = [".gp3", ".gp4", ".gp5", ".gpx", ".gp"];

    public static GuitarProImportResult Read(byte[] data, string fallbackTitle)
    {
        var extension = ReadExtension(data);

        var score = ReadScore(data, extension);
        if (score.MasterBars.Count == 0)
            throw new InvalidDataException(T("У файлі немає тактів."));

        var boundaries = ReadBoundaries(score, out var extendedMeasures);
        var tempo = ReadTempo(score, boundaries);
        var meters = score.MasterBars.Select(bar => new MeasureMeter(
            (int)bar.TimeSignatureNumerator, (int)bar.TimeSignatureDenominator)).ToArray();
        var title = string.IsNullOrWhiteSpace(score.Title) ? fallbackTitle.Trim() : score.Title.Trim();
        if (title.Length == 0)
            title = T("Без назви");
        var tracks = new List<TablatureTrack>();
        var practiceStaves = new List<Staff>();
        var warnings = new List<(string Key, object?[] Arguments)>();
        if (extendedMeasures > 0)
            warnings.Add(("OverfilledMeasuresExtended", [extendedMeasures]));
        foreach (var track in score.Tracks)
        {
            // General MIDI programs 24–31 are guitars (zero-based).
            if (track.PlaybackInfo.Program is < 24 or > 31)
                continue;

            foreach (var staff in track.Staves)
            {
                if (staff.IsPercussion || staff.Tuning.Count != TablatureTrack.StringCount)
                    continue;

                var name = string.IsNullOrWhiteSpace(track.Name) ? T("Доріжка {0}", track.Index + 1) : track.Name.Trim();
                try
                {
                    var notes = ReadNotes(staff, boundaries).OrderBy(note => note.Beat).ToArray();
                    if (notes.Length == 0)
                        continue;

                    var tuning = staff.Tuning.Select(pitch => checked((int)(pitch + staff.Capo))).ToArray();
                    tracks.Add(new TablatureTrack($"{title} — {name}", boundaries, tuning, notes, tempo, meters));
                    practiceStaves.Add(staff);
                }
                catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException)
                {
                    warnings.Add(("CouldNotImport", [name, error.Message]));
                }
            }
        }

        if (tracks.Count == 0)
            throw new InvalidDataException(warnings.Count > 0
                ? string.Join(Environment.NewLine, warnings.Select(warning => T(warning.Key, warning.Arguments))) :
                T("У файлі немає шестиструнних гітарних доріжок із нотами."));

        var sections = ReadSections(score);
        var audioParts = ReadAudioParts(score, boundaries, practiceStaves);
        GuitarProPlayback? playback = null;
        if (score.MasterBars.Any(bar => bar.RepeatCount > 1 || bar.AlternateEndings != 0))
        {
            try
            {
                playback = ReadPlayback(score, tracks, sections, audioParts);
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException)
            {
                warnings.Add(("RepeatImportFailed", [error.Message]));
            }
        }

        return new GuitarProImportResult(title, score.Artist?.Trim() ?? "", extension, tracks.AsReadOnly(),
            warnings.AsReadOnly(), sections, playback, audioParts);
    }

    private static GuitarProPlayback? ReadPlayback(Score score, IReadOnlyList<TablatureTrack> tracks,
        IReadOnlyList<GuitarProSection> sections, IReadOnlyList<ScoreAudioPart> audioParts)
    {
        var generator = new MidiFileGenerator(score, new AlphaTab.Settings(),
            new AlphaSynthMidiFileHandler(new MidiFile(), true));
        generator.Generate();
        var bars = generator.TickLookup.MasterBars.ToArray();
        var order = bars.Select(bar => (int)bar.MasterBar.Index).ToArray();
        if (order.Length == 0 || order.SequenceEqual(Enumerable.Range(0, score.MasterBars.Count)))
            return null;

        var boundaries = new double[order.Length + 1];
        for (var i = 0; i < order.Length; i++)
            boundaries[i + 1] = boundaries[i] + tracks[0].MeasureBoundary(order[i] + 1) - tracks[0].MeasureBoundary(order[i]);
        var tempo = new TempoMap(score.Tempo > 0 ? score.Tempo : 120, bars.SelectMany((bar, index) =>
            bar.TempoChanges.Select(change => new TempoChange(boundaries[index] + (change.Tick - bar.Start) / TicksPerQuarter, change.Tempo))));
        var playedSections = new List<GuitarProSection>();
        var sectionsByMeasure = new GuitarProSection?[score.MasterBars.Count];
        foreach (var section in sections)
            Array.Fill(sectionsByMeasure, section, section.FirstMeasure, section.LastMeasure - section.FirstMeasure + 1);
        for (var i = 0; i < order.Length; i++)
        {
            var section = sectionsByMeasure[order[i]];
            if (section is null)
                continue;

            var start = i;
            while (i + 1 < order.Length && order[i + 1] == order[i] + 1 &&
                sectionsByMeasure[order[i + 1]] == section)
                i++;
            playedSections.Add(new GuitarProSection(section.Title, start, i));
        }

        var runEnd = new double[order.Length];
        for (var i = order.Length - 1; i >= 0; i--)
            runEnd[i] = i + 1 < order.Length && order[i + 1] == order[i] + 1
                ? runEnd[i + 1]
                : boundaries[i + 1];

        return new GuitarProPlayback(tracks.Select(track =>
            new TablatureTrack(track.Title, boundaries, track.OpenPitches, ExpandNotes(track, order, boundaries, runEnd),
                tempo, order.Select(track.MeterAt).ToArray())).ToArray(), playedSections.AsReadOnly(),
            audioParts.Select(part =>
            {
                var byMeasure = part.Notes.ToLookup(note => tracks[0].MeasureAt(note.Beat));
                var notes = order.SelectMany((measure, index) => byMeasure[measure].Select(note =>
                {
                    var beat = boundaries[index] + (note.Beat - tracks[0].MeasureBoundary(measure));
                    var duration = Math.Min(note.Duration, runEnd[index] - beat);
                    var curve = note.PitchCurve;
                    return note with
                    {
                        Beat = beat,
                        Duration = duration,
                        PitchCurve = curve is not null && duration < note.Duration
                            ? new ScorePitchCurve(progress => curve.At(progress * duration / note.Duration))
                            : curve
                    };
                }));
                return part with { Notes = notes.Where(note => note.Duration > 0).ToArray() };
            }).ToArray());
    }

    private static IReadOnlyList<ScoreAudioPart> ReadAudioParts(Score score, double[] boundaries, List<Staff> practiceStaves)
    {
        var parts = new List<ScoreAudioPart>();
        foreach (var track in score.Tracks)
        foreach (var staff in track.Staves)
        {
            var notes = new List<(ScoreAudioNote Note, int String, int? SlideInterval)>();
            var ties = new Dictionary<double, int>();
            foreach (var bar in staff.Bars)
            foreach (var voice in bar.Voices)
            foreach (var beat in voice.Beats)
            foreach (var note in beat.Notes)
            {
                if (note.IsDead)
                    continue;
                var articulation = note.PercussionArticulation;
                var pitch = !staff.IsPercussion ? note.CalculateRealValue(false, true)
                    : articulation >= 0 && articulation < track.PercussionArticulations.Count
                        ? track.PercussionArticulations[(int)articulation].OutputMidiNumber
                        : articulation;
                var beatStart = boundaries[(int)bar.MasterBar.Index] + beat.PlaybackStart / TicksPerQuarter;
                var start = Math.Max(0, beatStart);
                var end = Math.Min(boundaries[^1], beatStart + beat.PlaybackDuration / TicksPerQuarter);
                if (end <= start || !double.IsFinite(pitch) || pitch is < 0 or > 127)
                    continue;
                if (note.TieOrigin is { } origin && ties.TryGetValue(origin.Id, out var tie))
                {
                    var previous = notes[tie];
                    previous.Note = previous.Note with { Duration = Math.Max(previous.Note.Duration, end - previous.Note.Beat) };
                    notes[tie] = previous;
                    ties[note.Id] = tie;
                }
                else
                {
                    ties[note.Id] = notes.Count;
                    var interval = staff.IsPercussion ? null : ReadSlideInterval(note);
                    var curve = staff.IsPercussion ? null : ScorePitchCurve.Create(ReadBendPlayback(note.BendPoints),
                        ReadSlideIn(note), ReadSlideOut(note), interval);
                    var audio = new ScoreAudioNote(start, end - start, (long)pitch, (int)track.PlaybackInfo.Program, staff.IsPercussion, curve);
                    notes.Add((audio, (int)note.String, note.SlideOutType == SlideOutType.Legato ? interval : null));
                }
            }

            if (notes.Count > 0)
                parts.Add(new ScoreAudioPart(practiceStaves.IndexOf(staff), ScoreAudio.JoinLegatoSlides(notes)
                    .OrderBy(note => note.Beat).ToArray()));
        }
        return parts.AsReadOnly();
    }

    private static IEnumerable<TabNote> ExpandNotes(TablatureTrack track, int[] order, double[] boundaries, double[] runEnd)
    {
        var notesByMeasure = track.Notes.ToLookup(note => track.MeasureAt(note.Beat));
        var ids = new Dictionary<int, int>();
        var nextId = 0;
        for (var i = 0; i < order.Length; i++)
        {
            var measure = order[i];
            if (i > 0 && measure <= order[i - 1])
                ids.Clear();

            var sourceStart = track.MeasureBoundary(measure);
            foreach (var note in notesByMeasure[measure])
            {
                var beat = boundaries[i] + (note.Beat - sourceStart);
                var duration = Math.Min(note.Duration, runEnd[i] - beat);
                if (duration <= 0)
                    continue;

                int? tie = note.TieOriginId is int origin && ids.TryGetValue(origin, out var tieId) ? tieId : null;
                var legato = note.Legato is { } link && ids.TryGetValue(link.SourceNoteId, out var legatoId)
                    ? link with { SourceNoteId = legatoId }
                    : (LegatoLink?)null;
                var id = nextId++;
                if (note.SourceId is int sourceId)
                    ids[sourceId] = id;

                yield return note with
                {
                    Beat = beat,
                    Duration = duration,
                    SourceId = id,
                    TieOriginId = tie,
                    IsTieContinuation = note.IsTieContinuation && (note.TieOriginId is null || tie.HasValue),
                    Legato = legato
                };
            }
        }
    }

    private static string ReadExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 31)
        {
            if (data[1..].StartsWith("FICHIER GUITAR PRO v3."u8))
                return ".gp3";
            if (data[1..].StartsWith("FICHIER GUITAR PRO v4."u8))
                return ".gp4";
            if (data[1..].StartsWith("FICHIER GUITAR PRO v5."u8))
                return ".gp5";
        }
        if (data.StartsWith("BCFS"u8) || data.StartsWith("BCFZ"u8))
            return ".gpx";
        if (data.StartsWith("PK\u0003\u0004"u8))
            return ".gp";

        throw new InvalidDataException(T("ChooseGuitarProTablature"));
    }

    private static Score ReadScore(byte[] data, string extension)
    {
        if (extension == ".gp")
        {
            using var archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            if (!archive.Entries.Any(entry => entry.Name == "score.gpif" && entry.Length > 0))
                throw new InvalidDataException(T("ChooseGuitarProTablature"));
        }

        try
        {
            return ScoreLoader.LoadScoreFromBytes(data);
        }
        catch (UnsupportedFormatError error)
        {
            throw new InvalidDataException(T("ChooseGuitarProTablature"), error);
        }
    }

    internal static TempoMap ReadTempo(Score score, IReadOnlyList<double> boundaries) =>
        new(score.Tempo > 0 ? score.Tempo : 120,
            score.MasterBars.SelectMany((bar, index) => bar.TempoAutomations.Select(change =>
                new TempoChange(boundaries[index] +
                    Math.Min(boundaries[index + 1] - boundaries[index], bar.CalculateDuration() / TicksPerQuarter) *
                    Math.Clamp(change.RatioPosition, 0, 1),
                    change.Value))));

    private static double[] ReadBoundaries(Score score, out int extendedMeasures)
    {
        var nominalLengths = score.MasterBars.Select(bar => bar.CalculateDuration()).ToArray();
        var lengths = nominalLengths.ToArray();
        foreach (var track in score.Tracks)
        foreach (var staff in track.Staves)
        foreach (var bar in staff.Bars)
        foreach (var voice in bar.Voices)
        foreach (var beat in voice.Beats)
        {
            if (beat.GraceType == GraceType.None && beat.Notes.Count > 0)
            {
                var index = (int)bar.MasterBar.Index;
                lengths[index] = Math.Max(lengths[index], beat.DisplayStart + beat.DisplayDuration);
            }
        }

        var boundaries = new double[lengths.Length + 1];
        extendedMeasures = 0;
        var totalTicks = 0.0;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (lengths[i] > nominalLengths[i] + 1e-6)
                extendedMeasures++;
            totalTicks += lengths[i];
            boundaries[i + 1] = totalTicks / TicksPerQuarter;
        }
        return boundaries;
    }

    private static GuitarProSection[] ReadSections(Score score)
    {
        var markers = score.MasterBars.Select((bar, index) =>
            (Title: bar.Section is { } section ? (string.IsNullOrWhiteSpace(section.Text) ? section.Marker : section.Text)?.Trim() : null,
                Index: index))
            .Where(marker => !string.IsNullOrEmpty(marker.Title))
            .ToArray();
        return markers.Select((marker, index) => new GuitarProSection(marker.Title!, marker.Index,
            (index + 1 < markers.Length ? markers[index + 1].Index : score.MasterBars.Count) - 1)).ToArray();
    }

    private static IEnumerable<TabNote> ReadNotes(Staff staff, double[] boundaries)
    {
        foreach (var bar in staff.Bars)
        foreach (var voice in bar.Voices)
        foreach (var beat in voice.Beats)
        {
            var isGraceNote = beat.GraceType != GraceType.None;
            var offset = isGraceNote ? beat.PlaybackStart : beat.DisplayStart;
            var ticks = isGraceNote ? beat.PlaybackDuration : beat.DisplayDuration;
            var start = Math.Clamp(boundaries[(int)bar.MasterBar.Index] + offset / TicksPerQuarter, 0, boundaries[^1]);
            var duration = Math.Min(ticks / TicksPerQuarter, boundaries[^1] - start);
            foreach (var note in beat.Notes)
            {
                if (duration <= 0 || note.String is < 1 or > TablatureTrack.StringCount || note.Fret < 0)
                    throw new InvalidDataException(T("Доріжка містить ноти поза межами табулатури."));

                var harmonicMidi = NaturalHarmonicMidi(note);
                var writtenHarmonic = ReadWrittenHarmonicMidi(note);
                var isSingleHarmonic = beat.Notes.Count == 1 && (note.HarmonicType == HarmonicType.Pinch ||
                    writtenHarmonic.HasValue && note.HarmonicType is HarmonicType.Artificial or HarmonicType.Tap);
                var unsupportedHarmonic = note.HarmonicType != HarmonicType.None && harmonicMidi is null && !isSingleHarmonic;
                var bend = ReadBend(note.BendPoints);
                var bendSkipReason = BendSkipReason(note, bend);
                yield return new TabNote(start, TablatureTrack.StringCount + 1 - (int)note.String, (int)note.Fret, duration)
                {
                    IsGraceNote = isGraceNote,
                    UnsupportedTechnique = TechniqueRequiringSkip(note, unsupportedHarmonic, bendSkipReason),
                    IsDead = note.IsDead,
                    IsPalmMuted = note.IsPalmMute,
                    IsLetRing = note.IsLetRing,
                    LeftHandFinger = note.LeftHandFinger switch
                    {
                        Fingers.Thumb => 0,
                        Fingers.IndexFinger => 1,
                        Fingers.MiddleFinger => 2,
                        Fingers.AnnularFinger => 3,
                        Fingers.LittleFinger => 4,
                        _ => null
                    },
                    NaturalHarmonicMidi = harmonicMidi,
                    HarmonicArticulation = note.HarmonicType switch
                    {
                        HarmonicType.Natural => HarmonicArticulation.Natural,
                        HarmonicType.Artificial or HarmonicType.Tap => HarmonicArticulation.Artificial,
                        HarmonicType.Pinch => HarmonicArticulation.Pinch,
                        _ => null
                    },
                    WrittenHarmonicMidi = writtenHarmonic,
                    IsHarmonic = note.HarmonicType != HarmonicType.None,
                    IsUnsupportedHarmonic = unsupportedHarmonic && bendSkipReason is null && note.Beat.WhammyBarType == WhammyType.None,
                    IsUnsupportedBend = bendSkipReason is not null && note.Beat.WhammyBarType == WhammyType.None,
                    Bend = bend,
                    BendPlayback = ReadBendPlayback(note.BendPoints),
                    BendContour = bend is { Motion: BendMotion.Other } && note.BendPoints is { } points
                        ? ReadBendContour(points)
                        : null,
                    SlideIn = ReadSlideIn(note),
                    SlideOut = ReadSlideOut(note),
                    SlideInterval = ReadSlideInterval(note),
                    IsLegatoSlide = note.SlideOutType == SlideOutType.Legato,
                    Articulation = ReadArticulation(note),
                    Stroke = note.Index == 0 ? ReadStroke(beat) : StrokeMark.None,
                    Legato = ReadLegato(note),
                    IsTieContinuation = note.IsTieDestination,
                    SourceId = (int)note.Id,
                    TieOriginId = note.TieOrigin is { } origin ? (int)origin.Id : null
                };
            }
        }
    }

    internal static LegatoLink? ReadLegato(Note note) =>
        note.HammerPullOrigin is { } origin && origin.String == note.String && origin.Fret != note.Fret
            ? new LegatoLink((int)origin.Id, note.Fret > origin.Fret)
            : null;

    private static SlideDirection ReadSlideIn(Note note) => note.SlideInType switch
    {
        SlideInType.IntoFromBelow => SlideDirection.Up,
        SlideInType.IntoFromAbove => SlideDirection.Down,
        _ => SlideDirection.None
    };

    private static int? ReadSlideInterval(Note note) =>
        (note.SlideOutType is SlideOutType.Shift or SlideOutType.Legato) && note.SlideTarget is { } target
            ? (int)(target.Fret - note.Fret)
            : null;

    private static IReadOnlyList<(double Progress, double Semitones)>? ReadBendPlayback(IList<BendPoint>? points) =>
        points is { Count: > 0 }
            ? points.OrderBy(point => point.Offset)
                .Select(point => (Math.Clamp(point.Offset / 60, 0, 1), point.Value / 2)).ToArray()
            : null;

    internal static SlideDirection ReadSlideOut(Note note) => note.SlideOutType switch
    {
        SlideOutType.OutUp or SlideOutType.PickSlideUp => SlideDirection.Up,
        SlideOutType.OutDown or SlideOutType.PickSlideDown => SlideDirection.Down,
        SlideOutType.Shift or SlideOutType.Legato when note.SlideTarget is { } target && target.Fret != note.Fret =>
            target.Fret > note.Fret ? SlideDirection.Up : SlideDirection.Down,
        SlideOutType.Shift or SlideOutType.Legato => SlideDirection.Unspecified,
        _ => SlideDirection.None
    };

    private static NoteArticulation ReadArticulation(Note note)
    {
        var flags = note.Accentuated switch
        {
            AccentuationType.Normal => NoteArticulation.Accent,
            AccentuationType.Heavy => NoteArticulation.HeavyAccent,
            _ => NoteArticulation.None
        };
        if (note.Vibrato != VibratoType.None || note.Beat.Vibrato != VibratoType.None)
            flags |= NoteArticulation.Vibrato;
        if (note.IsGhost)
            flags |= NoteArticulation.Ghost;
        if (note.IsStaccato)
            flags |= NoteArticulation.Staccato;
        return flags;
    }

    private static StrokeMark ReadStroke(Beat beat) => beat.BrushType switch
    {
        BrushType.BrushUp => StrokeMark.Up,
        BrushType.BrushDown => StrokeMark.Down,
        BrushType.ArpeggioUp => StrokeMark.ArpeggioUp,
        BrushType.ArpeggioDown => StrokeMark.ArpeggioDown,
        _ => beat.PickStroke switch
        {
            PickStroke.Up => StrokeMark.Up,
            PickStroke.Down => StrokeMark.Down,
            _ => StrokeMark.None
        }
    };

    private static int? NaturalHarmonicMidi(Note note)
    {
        if (note.HarmonicType != HarmonicType.Natural)
            return null;

        var pitch = (int)note.CalculateRealValue(false, true);
        return PitchAnalyzer.SupportsMidiPitch(pitch) ? pitch : null;
    }

    private static int? ReadWrittenHarmonicMidi(Note note)
    {
        if (note.HarmonicType is not (HarmonicType.Artificial or HarmonicType.Tap or HarmonicType.Pinch) ||
            note.HarmonicPitch <= 0)
            return null;
        var pitch = (int)note.CalculateRealValue(false, true);
        return PitchAnalyzer.SupportsMidiPitch(pitch) ? pitch : null;
    }

    internal static StringBend? ReadBend(IList<BendPoint>? points)
    {
        if (points is not { Count: > 0 })
            return null;

        var peak = points.Max(point => point.Value);
        if (peak <= 0)
            return null;

        var descending = false;
        var singleRise = points[0].Value == 0;
        for (var i = 1; i < points.Count && singleRise; i++)
        {
            if (points[i].Value < points[i - 1].Value)
                descending = true;
            else if (descending && points[i].Value > points[i - 1].Value)
                singleRise = false;
        }

        var motion = BendMotion.Other;
        if (singleRise && !descending)
            motion = BendMotion.Rise;
        else if (singleRise && points[^1].Value == 0)
            motion = BendMotion.RiseAndRelease;

        return new StringBend(peak / 2, motion);
    }

    internal static IReadOnlyList<double> ReadBendContour(IList<BendPoint> points)
    {
        var turns = new List<double>();
        foreach (var point in points)
        {
            var semitones = point.Value / 2;
            if (turns.Count > 0 && semitones == turns[^1])
                continue;

            if (turns.Count > 1 && (semitones > turns[^1]) == (turns[^1] > turns[^2]))
                turns[^1] = semitones;
            else
                turns.Add(semitones);
        }

        return turns.AsReadOnly();
    }

    private static string? BendSkipReason(Note note, StringBend? bend)
    {
        if (note.BendType != BendType.None && bend is null)
            return T("складний бенд");
        if (bend is { } target && !PitchAnalyzer.SupportsMidiPitch(note.CalculateRealValue(false, true) + target.Semitones))
            return T("цільова висота поза діапазоном розпізнавання");
        return null;
    }

    private static string? TechniqueRequiringSkip(Note note, bool unsupportedHarmonic, string? bendSkipReason)
    {
        if (note.Beat.WhammyBarType != WhammyType.None)
            return T("тремоло-важіль");
        if (bendSkipReason is not null)
            return bendSkipReason;
        if (unsupportedHarmonic)
            return T("флажолет");
        return null;
    }
}
