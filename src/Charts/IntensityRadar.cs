using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace StageTourEnhanced.Charts
{
    /// Difficulty ratings ("intensity radars") on the game's own 0-15 scale.
    ///
    /// How the game does it (build 3057d8c1, RebirthCommon.Parsing.*IntensityRadar and RadarFinalization):
    /// - Guitar and drums radars are computed from the chart. Density = log10(1 + 0.075 T) × N / T, with N notes over
    ///   T seconds (first to last note). Peak = the densest 10-second window, as N/t × sqrt(t / 10) for the N notes of
    ///   the window spanning t seconds. The other three categories follow the same windowed form.
    /// - RadarFinalization.Finalize: each category above 15 is squeezed to 15 + sqrt((x - 15) / 5); the rating is the
    ///   root mean square of Density, Peak and the categories above zero.
    /// - Arcade (pad) and vocal radars have no code in the game: in the official song list they're set by hand in
    ///   steps of 0.5, with the rating the plain average of the five categories, and only for Expert on the pads.
    ///
    /// Guitar Density and Peak here are the game's formulas. Strumming, tapping and chording, the drum categories and
    /// the pad model are approximations, the pad one fitted on the four official pad charts we could measure
    /// (Bite Me, Bittersweet, Baccarat, ABC: off by 1.7 on average on those).
    public static class IntensityRadar
    {
        public struct Radar
        {
            public double Rating, Density, Peak, C3, C4, C5;
        }

        // ---- the game's own pieces ----

        /// RadarFinalization.Normalize: values above 15 grow slowly past it.
        public static double Normalize(double x) => x <= 15 ? x : 15 + Math.Sqrt((x - 15) / 5);

        /// RadarFinalization.Finalize: root mean square of Density, Peak and the other categories that are above zero.
        public static double Finalize(ref Radar r)
        {
            r.Density = Normalize(r.Density); r.Peak = Normalize(r.Peak);
            r.C3 = Normalize(r.C3); r.C4 = Normalize(r.C4); r.C5 = Normalize(r.C5);
            int n = 2 + (r.C3 > 0 ? 1 : 0) + (r.C4 > 0 ? 1 : 0) + (r.C5 > 0 ? 1 : 0);
            double sum = r.Density * r.Density + r.Peak * r.Peak + r.C3 * r.C3 + r.C4 * r.C4 + r.C5 * r.C5;
            return r.Rating = Math.Sqrt(sum / n);
        }

        /// GuitarIntensityRadar: log10(1 + 0.075 T) × N / T.
        public static double Density(IReadOnlyList<long> micros)
        {
            if (micros.Count < 2) return 0;
            double t = (micros[^1] - micros[0]) / 1e6;
            return t <= 0 ? 0 : Math.Log10(t * 0.075 + 1) * micros.Count / t;
        }

        /// GuitarIntensityRadar: the best 10-second window, N/t × sqrt(t / 10). With weights, N is their sum
        /// (the game weighs notes this way for strumming, tapping and chording).
        public static double Peak(IReadOnlyList<long> micros, IReadOnlyList<double> weights = null, double scale = 10)
        {
            double best = 0;
            int j = 0;
            double sum = 0;
            for (int i = 0; i < micros.Count; i++)
            {
                if (j < i) { j = i; sum = 0; }
                while (j < micros.Count && micros[j] < micros[i] + 10_000_000) { sum += weights?[j] ?? 1; j++; }
                if (j - 1 > i)
                {
                    double t = (micros[j - 1] - micros[i]) / 1e6;
                    best = Math.Max(best, sum / t * Math.Sqrt(t / scale));
                }
                sum -= weights?[i] ?? 1;
            }
            return best;
        }

        private static List<long> Times(IEnumerable<GuitarNoteOut> notes) => notes.Select(n => n.Micros).Distinct().OrderBy(x => x).ToList();

        // ---- guitar and bass (computed in the game) ----

        /// Density and Peak as the game computes them; strumming, tapping and chording as the same windowed peak over
        /// strummed notes, hammer-ons/pull-offs/taps and chords (weighted by how many frets change).
        public static Radar Guitar(List<GuitarNoteOut> notes)
        {
            var r = new Radar();
            var t = Times(notes);
            if (t.Count < 2) return r;
            r.Density = Density(t);
            r.Peak = Peak(t);
            var strum = notes.Where(n => n.Style == GameBits.StyleStrum).Select(n => n.Micros).ToList();
            var taps = notes.Where(n => n.Style != GameBits.StyleStrum).Select(n => n.Micros).ToList();
            var chords = new List<long>();
            var chordWeights = new List<double>();
            byte prev = 0;
            foreach (var n in notes)
            {
                if (BitOperations.PopCount(n.Mask) > 1)
                {
                    chords.Add(n.Micros);
                    chordWeights.Add(n.Mask == prev ? 0.5 : 1 + 0.5 * BitOperations.PopCount((uint)(n.Mask ^ prev)));
                }
                prev = n.Mask;
            }
            r.C3 = Peak(strum);
            r.C4 = Peak(taps) * 1.2;
            r.C5 = Peak(chords, chordWeights);
            Finalize(ref r);
            return r;
        }

        // ---- drums (computed in the game; categories here approximate) ----

        public static Radar Drums(List<DrumNoteOut> notes, int fills)
        {
            var r = new Radar();
            var t = notes.Select(n => n.Micros).Distinct().OrderBy(x => x).ToList();
            if (t.Count < 2) return r;
            // Each extra lane hit at the same time counts half: the official drum ratings sit between counting
            // hits and counting beats.
            double hitsPerNote = notes.Count == 0 ? 1 : notes.Average(n => 1 + 0.5 * Math.Max(0, BitOperations.PopCount((uint)n.Lanes) - 1));
            r.Density = Density(t) * hitsPerNote;
            r.Peak = Peak(t) * hitsPerNote;
            var kicks = notes.Where(n => (n.Lanes & GameBits.Kick) != 0).Select(n => n.Micros).ToList();
            r.C3 = Density(t);                       // beat: the steady groove
            r.C4 = Math.Min(15, fills / Math.Max(1, (t[^1] - t[0]) / 60e6) * 0.8); // fills per minute
            r.C5 = Peak(kicks) * 1.3;                 // kicks
            Finalize(ref r);
            return r;
        }

        // ---- arcade pads (set by hand in the game; this is a model of those values) ----

        /// The pad's Expert radar in the official style: categories in steps of 0.5, rating their average.
        /// Base = 3.33 × notes per second − 8.56 (least squares on the official pad charts), then each category moves
        /// with what it measures: sustains, chords, rhythm (uneven gaps) and the densest stretch.
        public static Radar Pad(List<GuitarNoteOut> notes)
        {
            var r = new Radar();
            var t = Times(notes);
            if (t.Count < 2) return r;
            double secs = Math.Max(1, (t[^1] - t[0]) / 1e6);
            double nps = t.Count / secs;
            double baseline = 3.33 * nps - 8.56;
            double chordShare = notes.Count(n => BitOperations.PopCount(n.Mask) > 1) / (double)notes.Count;
            double sustainShare = notes.Count(n => n.Sustains.Count > 0) / (double)notes.Count;
            var gaps = t.Zip(t.Skip(1), (a, b) => (double)(b - a)).Where(g => g > 0).ToList();
            double cv = 0;
            if (gaps.Count > 1)
            {
                double mean = gaps.Average();
                cv = Math.Sqrt(gaps.Sum(g => (g - mean) * (g - mean)) / gaps.Count) / mean;
            }
            // Steps of 0.5 like the official values; the easiest official pad chart is rated 1.6, so nothing goes under 1.
            double Step(double x) => Math.Round(Math.Clamp(Normalize(Math.Max(1, x)), 1, 16) * 2) / 2;
            r.Density = Step(baseline);
            // Peak: how much the densest 10 s stand out from the whole song (both in the game's own form).
            r.Peak = Step(baseline + Math.Clamp(1.5 * (Peak(t) - Density(t)) - 3, -1.5, 1.5));
            r.C3 = Step(baseline + Math.Clamp((sustainShare - 0.18) * 6, -1.5, 1.5));
            r.C4 = Step(baseline + Math.Clamp((chordShare - 0.12) * 15, -3, 2));
            r.C5 = Step(baseline + Math.Clamp((cv - 0.67) * 6, -1.5, 1.5));
            r.Rating = Math.Round((r.Density + r.Peak + r.C3 + r.C4 + r.C5) / 5, 1);
            return r;
        }
    }
}
