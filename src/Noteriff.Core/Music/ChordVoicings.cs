using System.Numerics;

namespace Noteriff.Core.Music;

internal static class ChordVoicings
{
    private static readonly int[] OpenStrings = StandardGuitarTuning.OpenStringPitches.Reverse().ToArray();
    private static readonly Dictionary<string, string> BasicFrets = new()
    {
        ["A"] = "x02220", ["Am"] = "x02210", ["C"] = "x32010",
        ["D"] = "xx0232", ["Dm"] = "xx0231", ["E"] = "022100",
        ["Em"] = "022000", ["F"] = "133211", ["G"] = "320003"
    };

    internal static IReadOnlyList<string> Basics { get; } = Array.AsReadOnly(BasicFrets.Keys.ToArray());

    internal static IReadOnlyList<ChordShape> Create(ChordEntry entry)
    {
        var best = new Dictionary<(int Position, int Bass, int PowerStrings), (int Score, ChordShape Shape)>();
        var frets = new int[OpenStrings.Length];
        var powerChord = entry.Family.Suffix == "5";
        for (var position = 0; position <= 12; position++)
            FindShapes(0, 0, 0, -1, position);

        var ranked = best.OrderBy(candidate => candidate.Value.Score).ToArray();
        var rootPositions = ranked.Where(candidate => candidate.Key.Bass == 0);
        var firstChoices = powerChord
            ? rootPositions.DistinctBy(candidate => candidate.Key.PowerStrings).Concat(rootPositions)
                .DistinctBy(candidate => candidate.Key).Take(3)
            : rootPositions.Take(2);
        var shapes = firstChoices
            .Concat(ranked.Where(candidate => candidate.Key.Bass != 0).DistinctBy(candidate => candidate.Key.Bass).Take(3))
            .Concat(ranked).DistinctBy(candidate => candidate.Key).Take(5).Select(candidate => candidate.Value.Shape).ToArray();
        if (!BasicFrets.TryGetValue(entry.Name, out var basic))
            return shapes;

        var fretsForBasic = basic.Select(fret => new ChordString(fret == 'x' ? null : fret - '0', null)).ToArray();
        var fingers = ChordShape.SuggestFingers(fretsForBasic, entry.Name)!;
        for (var index = 0; index < fretsForBasic.Length; index++)
            if (fretsForBasic[index].Fret is > 0)
                fretsForBasic[index] = fretsForBasic[index] with { Finger = fingers[index] - '0' };
        return new[] { new ChordShape(entry.Name, fretsForBasic) }.Concat(shapes.Where(shape =>
            !shape.Strings.Select(course => course.Fret).SequenceEqual(fretsForBasic.Select(course => course.Fret))))
            .Take(5).ToArray();

        void FindShapes(int index, int mask, int count, int bass, int position)
        {
            if (index == frets.Length)
            {
                if ((mask & entry.Family.GuitarMask) != entry.Family.GuitarMask ||
                    (powerChord && count > 3) || !TryFingers(frets, out var strings))
                    return;

                var firstFret = frets.Where(fret => fret > 0).DefaultIfEmpty(0).Min();
                var span = frets.Max() - firstFret;
                var key = (firstFret, bass, powerChord ? count : 0);
                var fullTones = BitOperations.PopCount((uint)mask);
                var gaps = frets.SkipWhile(fret => fret < 0).Reverse().SkipWhile(fret => fret < 0).Count(fret => fret < 0);
                var score = gaps * 12 + span * 4 + firstFret + (bass == 0 ? 0 : 8) - fullTones * 6 - count;
                if (best.TryGetValue(key, out var previous) && previous.Score <= score)
                    return;

                var name = bass == 0 ? entry.Name : $"{entry.Name}/{ChordDictionary.PitchName(entry.Root + bass)}";
                if (ChordShape.SuggestFingers(strings, name) is { } suggested)
                {
                    for (var stringIndex = 0; stringIndex < strings.Length; stringIndex++)
                        if (strings[stringIndex].Fret is > 0)
                            strings[stringIndex] = strings[stringIndex] with { Finger = suggested[stringIndex] - '0' };
                }
                best[key] = (score, new ChordShape(name, strings));
                return;
            }

            frets[index] = -1;
            FindShapes(index + 1, mask, count, bass, position);
            var lastFret = position == 0 ? 3 : position + 3;
            for (var fret = position; fret <= lastFret; fret++)
            {
                var interval = (OpenStrings[index] + fret - entry.Root) % 12;
                var pitch = 1 << interval;
                if ((entry.Family.FullMask & pitch) == 0)
                    continue;

                frets[index] = fret;
                FindShapes(index + 1, mask | pitch, count + 1, bass < 0 ? interval : bass, position);
            }
        }
    }

    internal static bool TryFingers(int[] frets, out ChordString[] strings)
    {
        strings = frets.Select(fret => new ChordString(fret < 0 ? null : fret, null)).ToArray();
        var finger = 0;
        foreach (var fret in frets.Where(fret => fret > 0).Distinct().Order())
        {
            var previousAtFret = -1;
            for (var index = 0; index < frets.Length; index++)
            {
                if (frets[index] != fret)
                    continue;

                // A finger can barre at this fret when no intervening played string needs a lower fret.
                if (previousAtFret == -1 || frets.Skip(previousAtFret + 1).Take(index - previousAtFret - 1)
                        .Any(between => between >= 0 && between < fret))
                    finger++;
                if (finger > 4)
                    return false;

                strings[index] = new ChordString(fret, finger);
                previousAtFret = index;
            }
        }
        return true;
    }
}
