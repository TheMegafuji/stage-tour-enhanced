using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using StageTourEnhanced.Charts;

namespace StageTourEnhanced
{
    /// Difficulty ratings for custom songs, on the game's 0-15 scale (see Charts.IntensityRadar for how the game
    /// computes them and what is approximated here).
    internal static class Ratings
    {
        private static readonly string[] DiffNames = { "Easy", "Medium", "Hard", "Expert" };

        public static JsonObject Build(ProcessedChart pc)
        {
            var root = new JsonObject();
            var bandParts = new List<double>();

            if (pc.Frets.TryGetValue(Part.Guitar, out var lead))
            {
                var g = Guitar(lead); if (g.Count > 0) { root["LeadGuitar"] = g; bandParts.Add(ExpertRating(g)); }
            }
            var groove = pc.Frets.TryGetValue(Part.Rhythm, out var r) ? r : pc.Frets.TryGetValue(Part.Bass, out var b) ? b : null;
            if (groove != null)
            {
                var g = Guitar(groove); if (g.Count > 0) { root["RhythmGuitar"] = g; bandParts.Add(ExpertRating(g)); }
            }
            if (pc.Drums != null)
            {
                var d = Drums(pc.Drums);
                if (d.Count > 0)
                {
                    root["Drums"] = d;
                    root["ProDrums"] = JsonNode.Parse(d.ToJsonString());
                    bandParts.Add(ExpertRating(d));
                }
            }
            if (pc.FourPad != null) { var g = Pad(pc.FourPad); if (g.Count > 0) root["FourLanePad"] = g; }
            if (pc.FivePad != null) { var g = Pad(pc.FivePad); if (g.Count > 0) root["FiveLanePad"] = g; }
            if (pc.Vocals != null && pc.Vocals.HasPitchedLead)
            {
                var notes = pc.Vocals.Parts[0].Notes.Where(n => n.End > n.Start).OrderBy(n => n.Start).ToList();
                if (notes.Count > 1)
                {
                    double secs = Math.Max(1, (notes[^1].End - notes[0].Start) / 1e6);
                    var pitched = notes.Where(n => !n.Talkie && n.Pitch > 0).Select(n => n.Pitch).ToList();
                    double range = pitched.Count > 1 ? pitched.Max() - pitched.Min() : 0;
                    double jumps = pitched.Count > 1 ? pitched.Zip(pitched.Skip(1), (a, b) => Math.Abs(a - b)).Average() : 0;
                    double talkie = notes.Count(n => n.Talkie) / (double)notes.Count;
                    double sung = notes.Sum(n => (n.End - n.Start) / 1e6) / secs;
                    // Official vocal ratings are set by hand: five categories on 0-15, the rating their average.
                    var start = notes.Select(n => n.Start).ToList();
                    double vDensity = Math.Min(15, IntensityRadar.Density(start) * 1.6);
                    double vPeak = Math.Min(15, IntensityRadar.Peak(start) * 1.3);
                    double vPitch = Math.Min(15, range / 2.0 + jumps * 0.5);
                    double vBreath = Math.Min(15, sung * 14);
                    double vTalkie = Math.Min(15, 3 + talkie * 12);
                    double rating = (vDensity + vPeak + vPitch + vBreath + vTalkie) / 5;
                    root["Vocals"] = new JsonObject
                    {
                        ["Rating"] = Math.Round(rating, 1),
                        ["Density"] = Round(vDensity),
                        ["Peak"] = Round(vPeak),
                        ["Pitch"] = Round(vPitch),
                        ["Breath"] = Round(vBreath),
                        ["Talkie"] = Round(vTalkie),
                    };
                    bandParts.Add(rating);
                }
            }
            root["Band"] = Round(bandParts.Count > 0 ? bandParts.Average() : 0);
            return root;
        }

        private static double ExpertRating(JsonObject group)
        {
            var top = group.LastOrDefault().Value as JsonObject;
            return top?["Rating"]?.GetValue<double>() ?? 0;
        }

        private static JsonObject Guitar(FretPartOut part)
        {
            var group = new JsonObject();
            for (int d = 0; d < 4; d++)
            {
                if (part.Diffs[d].Count < 2) continue;
                var r = IntensityRadar.Guitar(part.Diffs[d]);
                group[DiffNames[d]] = new JsonObject
                {
                    ["Rating"] = Round(r.Rating),
                    ["Density"] = Round(r.Density),
                    ["Peak"] = Round(r.Peak),
                    ["Strumming"] = Round(r.C3),
                    ["Tapping"] = Round(r.C4),
                    ["Chording"] = Round(r.C5),
                };
            }
            return group;
        }

        /// Pads: Expert only, like the official songs (the game shows the same rating for every pad difficulty).
        private static JsonObject Pad(FretPartOut part)
        {
            var group = new JsonObject();
            if (part.Diffs[3].Count < 2) return group;
            var r = IntensityRadar.Pad(part.Diffs[3]);
            group["Expert"] = new JsonObject
            {
                ["Rating"] = Round(r.Rating),
                ["Density"] = Round(r.Density),
                ["Peak"] = Round(r.Peak),
                ["Sustains"] = Round(r.C3),
                ["Chords"] = Round(r.C4),
                ["Rhythms"] = Round(r.C5),
            };
            return group;
        }

        private static JsonObject Drums(DrumPartOut part)
        {
            var group = new JsonObject();
            for (int d = 0; d < 4; d++)
            {
                if (part.Diffs[d].Count < 2) continue;
                var r = IntensityRadar.Drums(part.Diffs[d], part.Fills.Count);
                group[DiffNames[d]] = new JsonObject
                {
                    ["Rating"] = Round(r.Rating),
                    ["Density"] = Round(r.Density),
                    ["Peak"] = Round(r.Peak),
                    ["Beat"] = Round(r.C3),
                    ["Fills"] = Round(r.C4),
                    ["Kicks"] = Round(r.C5),
                };
            }
            return group;
        }

        private static double Round(double v) => Math.Round(v, 2);
    }
}
