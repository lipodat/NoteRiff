using Noteriff.App.Import;
using AlphaTab.Exporter;
using AlphaTab.Importer;
using AlphaTab.Model;
using Noteriff.App.Audio;
using Noteriff.App.Tablature;
using Noteriff.Core.Music;
using Noteriff.Core.Practice;

namespace Noteriff.App.Tests;

[Collection("Guitar Pro import")]
public sealed class GuitarProImporterTests
{
    [Theory]
    [InlineData(HarmonicType.Artificial, HarmonicArticulation.Artificial)]
    [InlineData(HarmonicType.Pinch, HarmonicArticulation.Pinch)]
    public void ImportsTheWrittenHarmonicArticulationForPractice(HarmonicType type, HarmonicArticulation expected)
    {
        var score = ScoreLoader.LoadAlphaTex(":4 5.2 3.2 5.2 3.2");
        var note = score.Tracks[0].Staves[0].Bars[0].Voices[0].Beats[0].Notes[0];
        note.HarmonicType = type;
        note.HarmonicValue = 12;
        var export = new Gp7Exporter().Export(score, new AlphaTab.Settings());
        var bytes = Enumerable.Range(0, (int)export.Length).Select(index => (byte)export[index]).ToArray();

        var track = Assert.Single(GuitarProImporter.Read(bytes, "Harmonic").Tracks);
        var cursor = new PracticeCursor(track);
        Assert.Null(cursor.UnsupportedTechnique);
        Assert.Equal(expected, cursor.Harmonic?.Articulation);
        Assert.Equal(64, cursor.Harmonic?.BaseMidi);
        Assert.Equal(76, cursor.Harmonic?.WrittenMidi);
    }

    [Fact]
    public void AppliesTempoAutomationAtItsPositionWithinTheMeasure()
    {
        var score = new Score();
        var first = new MasterBar();
        first.TempoAutomations.Add(new Automation { Value = 120 });
        first.TempoAutomations.Add(new Automation { RatioPosition = .5, Value = 60 });
        score.MasterBars.Add(first);

        var tempo = GuitarProImporter.ReadTempo(score, [0, 4]);

        Assert.Equal(120, tempo.BeatsPerMinuteAt(1));
        Assert.Equal(60, tempo.BeatsPerMinuteAt(2));
        Assert.Equal(3, tempo.SecondsAt(4), 8);
    }

    [Fact]
    public void ExpandsRepeatsWithAlternateEndingsAndPreservesBothTimelines()
    {
        var score = ScoreLoader.LoadAlphaTex("""
            \tempo 120
            \ro :4 0.1 2.1{h} 4.1 5.1 |
            \ae 1 \rc 2 \ts 3 4 :4 7.1*3 |
            \ae 2 :4 9.1*3
            """);
        score.MasterBars[0].Section = new Section { Text = "Verse" };
        score.MasterBars[1].Section = new Section { Text = "First ending" };
        score.MasterBars[2].Section = new Section { Text = "Second ending" };
        score.MasterBars[1].TempoAutomations.Add(new Automation { RatioPosition = .5, Value = 90 });
        var export = new Gp7Exporter().Export(score, new AlphaTab.Settings());
        var bytes = Enumerable.Range(0, (int)export.Length).Select(index => (byte)export[index]).ToArray();

        var result = GuitarProImporter.Read(bytes, "Repeats");

        Assert.Empty(result.Warnings);
        Assert.Equal(3, Assert.Single(result.Tracks).MeasureCount);
        var playback = Assert.IsType<GuitarProPlayback>(result.Playback);
        var track = Assert.Single(playback.Tracks);
        Assert.Equal([0, 4, 7, 11, 14], Enumerable.Range(0, track.MeasureCount + 1).Select(track.MeasureBoundary));
        Assert.Equal([0, 7, 0, 9], track.Notes.GroupBy(note => track.MeasureAt(note.Beat)).Select(group => group.First().Fret));
        Assert.Equal(new MeasureMeter(3, 4), track.MeterAt(3));
        Assert.Equal(120, track.Tempo.BeatsPerMinuteAt(5));
        Assert.Equal(90, track.Tempo.BeatsPerMinuteAt(6));
        Assert.Equal(120, track.Tempo.BeatsPerMinuteAt(7));
        Assert.Equal(track.Notes.Count, track.Notes.Select(note => note.SourceId).Distinct().Count());
        foreach (var beat in new[] { 0.0, 7.0 })
        {
            var origin = track.Notes.Single(note => note.Beat == beat + 1);
            var destination = track.Notes.Single(note => note.Beat == beat + 2);
            Assert.Equal(origin.SourceId, destination.Legato?.SourceNoteId);
        }
        Assert.Equal([
            new GuitarProSection("Verse", 0, 0),
            new GuitarProSection("First ending", 1, 1),
            new GuitarProSection("Verse", 2, 2),
            new GuitarProSection("Second ending", 3, 3)
        ], playback.Sections);
    }

    [Fact]
    public void OverfilledMeasuresExtendBothTimelinesAndKeepBackingPartsInSync()
    {
        var score = ScoreLoader.LoadAlphaTex("""
            \track "Guitar"
            \ro :4 0.6*5 | \rc 2 :1 2.6
            \track "Bass" { instrument 33 }
            \tuning (G2 D2 A1 E1)
            :1 0.3 | 2.3
            """);
        var export = new Gp7Exporter().Export(score, new AlphaTab.Settings());
        var bytes = Enumerable.Range(0, (int)export.Length).Select(index => (byte)export[index]).ToArray();

        var result = GuitarProImporter.Read(bytes, "Overfilled");

        Assert.Single(result.Warnings);
        var track = Assert.Single(result.Tracks);
        Assert.Equal(5, track.MeasureBoundary(1));
        Assert.Equal([0, 1, 2, 3, 4, 5], track.Notes.Select(note => note.Beat));
        var written = Assert.IsAssignableFrom<IReadOnlyList<Noteriff.App.Audio.ScoreAudioPart>>(result.AudioParts);
        Assert.Single(written, part => part.PracticeTrackIndex == 0);
        var playback = Assert.IsType<GuitarProPlayback>(result.Playback);
        var expanded = Assert.Single(playback.Tracks);
        Assert.Equal(18, expanded.MeasureBoundary(4));
        var bass = Assert.Single(playback.AudioParts, part => part.PracticeTrackIndex == -1);
        Assert.Equal([0, 5, 9, 14], bass.Notes.Select(note => note.Beat));
        Assert.All(bass.Notes, note => Assert.Equal(33, note.Program));
    }

    [Fact]
    public void PercussionRemainsAvailableAsABackingPart()
    {
        var score = ScoreLoader.LoadAlphaTex("""
            \track "Guitar"
            :1 0.6
            \track "Drums" { instrument percussion }
            \articulation defaults
            :4 KickHit r SnareHit r
            """);
        var export = new Gp7Exporter().Export(score, new AlphaTab.Settings());
        var bytes = Enumerable.Range(0, (int)export.Length).Select(index => (byte)export[index]).ToArray();

        var result = GuitarProImporter.Read(bytes, "Percussion");

        Assert.Single(result.Tracks);
        var drums = Assert.Single(result.AudioParts!, part => part.PracticeTrackIndex == -1);
        Assert.Equal([0.0, 2.0], drums.Notes.Select(note => note.Beat));
        Assert.All(drums.Notes, note => Assert.True(note.Percussion));
        Assert.Contains(drums.Notes[0].Pitch, new long[] { 35, 36 });
        Assert.Equal(38, drums.Notes[1].Pitch);
    }

    [Fact]
    public void HammerPullLinksUseTheOriginAndTheDirectionOfTheFretChange()
    {
        var score = ScoreLoader.LoadAlphaTex(":8 5.2{h} 7.2 8.3{h} 5.3");
        var notes = score.Tracks[0].Staves[0].Bars[0].Voices[0].Beats
            .SelectMany(beat => beat.Notes).ToArray();

        Assert.Null(GuitarProImporter.ReadLegato(notes[0]));
        Assert.Equal(new LegatoLink((int)notes[0].Id, true), GuitarProImporter.ReadLegato(notes[1]));
        Assert.Null(GuitarProImporter.ReadLegato(notes[2]));
        Assert.Equal(new LegatoLink((int)notes[2].Id, false), GuitarProImporter.ReadLegato(notes[3]));
    }

    [Fact]
    public void SlideDirectionFollowsTheDestinationOrTheExplicitExit()
    {
        var up = new Note { Fret = 5, SlideOutType = SlideOutType.Legato, SlideTarget = new Note { Fret = 7 } };
        var down = new Note { Fret = 8, SlideOutType = SlideOutType.Shift, SlideTarget = new Note { Fret = 5 } };
        var exit = new Note { Fret = 8, SlideOutType = SlideOutType.OutDown };
        var sameFret = new Note { Fret = 8, SlideOutType = SlideOutType.Shift, SlideTarget = new Note { Fret = 8 } };

        Assert.Equal(SlideDirection.Up, GuitarProImporter.ReadSlideOut(up));
        Assert.Equal(SlideDirection.Down, GuitarProImporter.ReadSlideOut(down));
        Assert.Equal(SlideDirection.Down, GuitarProImporter.ReadSlideOut(exit));
        Assert.Equal(SlideDirection.Unspecified, GuitarProImporter.ReadSlideOut(sameFret));
    }

    [Fact]
    public void GuitarProPlaybackKeepsLegatoSlidesContinuousAndShiftSlidesPlucked()
    {
        var score = ScoreLoader.LoadAlphaTex("""
            \track "Lead" { instrument 29 }
            :4 5.2{sl} 9.2 9.2{ss} 5.2
            """);
        var export = new Gp7Exporter().Export(score, new AlphaTab.Settings());
        var bytes = Enumerable.Range(0, (int)export.Length).Select(index => (byte)export[index]).ToArray();
        var result = GuitarProImporter.Read(bytes, "Slides");
        var selected = ScoreAudio.SelectedNotes(Assert.Single(result.Tracks), 29).OrderBy(note => note.Beat).ToArray();
        var backing = Assert.Single(result.AudioParts!).Notes;

        foreach (var notes in new IReadOnlyList<ScoreAudioNote>[] { selected, backing })
        {
            Assert.Equal([0.0, 2.0, 3.0], notes.Select(note => note.Beat));
            Assert.Equal(2, notes[0].Duration);
            Assert.Equal(4, notes[0].PitchCurve!.At(.5));
            Assert.Equal(4, notes[0].PitchCurve!.At(.9));
            Assert.Equal(-4, notes[1].PitchCurve!.At(1));
            Assert.All(notes, note => Assert.Equal(29, note.Program));
        }
    }

    [Fact]
    public void BendPointsPreserveQuarterToneValuesAndRecognizeAReturn()
    {
        var quarter = GuitarProImporter.ReadBend([new BendPoint(0, 0), new BendPoint(60, 1)]);
        var half = GuitarProImporter.ReadBend([new BendPoint(0, 0), new BendPoint(60, 2)]);
        var release = GuitarProImporter.ReadBend(
            [new BendPoint(0, 0), new BendPoint(15, 0), new BendPoint(23, 4), new BendPoint(35, 0), new BendPoint(60, 0)]);
        Assert.Equal(new StringBend(.5, BendMotion.Rise), quarter);
        Assert.Equal("↑¼", BendNotation.Symbol(quarter!.Value));
        Assert.Equal(new StringBend(1, BendMotion.Rise), half);
        Assert.Equal("↑½", BendNotation.Symbol(half!.Value));
        Assert.Equal(new StringBend(2, BendMotion.RiseAndRelease), release);
        Assert.Equal("↑1↓", BendNotation.Symbol(release!.Value));
    }

    [Fact]
    public void ComplexBendContourPreservesInitialHeightAndEachChangeOfDirection()
    {
        var release = GuitarProImporter.ReadBendContour([new BendPoint(0, 4), new BendPoint(60, 0)]);
        var dip = GuitarProImporter.ReadBendContour(
            [new BendPoint(0, 4), new BendPoint(2, 4), new BendPoint(6, 1), new BendPoint(10, 4), new BendPoint(60, 4)]);

        Assert.Equal([2.0, 0.0], release);
        Assert.Equal([2.0, 0.5, 2.0], dip);
    }

    [Fact]
    public void ImportsValidTracksAndReportsAnInvalidOne()
    {
        // Original two-bar score with standard tuning, Drop D, and invalid tuning.
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "repeated-note-and-tie.gp4");
        var result = GuitarProImporter.Read(File.ReadAllBytes(path), "Fixture");

        Assert.Equal(".gp4", result.Extension);
        Assert.Equal(2, result.Tracks.Count);
        Assert.Contains("Invalid tuning", Assert.Single(result.Warnings));
        Assert.Equal("D2", result.Tracks[1].SoundingPitch(Assert.Single(result.Tracks[1].Notes)));
        Assert.Same(result.Tracks[1], result.Tracks[1].StandardizeHalfStepDown());

        var lead = result.Tracks[0];
        Assert.Equal(2, lead.MeasureCount);
        Assert.Equal(4, lead.MeasureBoundary(1));
        Assert.Equal(4, lead.Notes.Count);
        Assert.Equal(lead.Notes[2].SourceId, lead.Notes[3].TieOriginId);
        Assert.True(lead.Notes[3].IsTieContinuation);
        var display = new TablatureLayout(lead.Notes);
        Assert.Equal(3, display.Notes.Count);
        Assert.Equal(3, display.Notes[2].Duration);

        var cursor = new PracticeCursor(lead);
        Assert.True(cursor.MoveNext());
        Assert.Equal(1, cursor.Current.Beat);
        Assert.Equal(lead.MidiPitch(lead.Notes[0]), lead.MidiPitch(cursor.Current));
        Assert.True(cursor.MoveNext());
        Assert.False(cursor.MoveNext());
    }

    [Fact]
    public void StandardizingHalfStepDownRaisesTargetsWithoutChangingTablature()
    {
        var fretted = new TabNote(0, 4, 12, 0.5);
        var harmonic = new TabNote(0.5, 1, 5, 1) { NaturalHarmonicMidi = 87 };
        var track = new TablatureTrack("E-flat standard", [0, 3], [63, 58, 54, 49, 44, 39], [fretted, harmonic]);

        var standard = track.StandardizeHalfStepDown();

        Assert.Equal("D♯2", track.OpenStringPitch(6));
        Assert.Equal("E2", standard.OpenStringPitch(6));
        Assert.Equal("C♯4", track.SoundingPitch(fretted));
        Assert.Equal("D4", standard.SoundingPitch(standard.Notes[0]));
        Assert.Equal(88, standard.MidiPitch(standard.Notes[1]));
        Assert.Equal(fretted, standard.Notes[0]);
        Assert.Equal(harmonic with { NaturalHarmonicMidi = 88 }, standard.Notes[1]);
        Assert.Equal(3, standard.MeasureBoundary(1));
    }
}
