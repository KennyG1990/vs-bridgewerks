using System;
using System.Collections.Generic;

namespace BridgeWerks
{
    /// <summary>
    /// What a rigger works out about a hanging bridge before anything heavy goes over it: the pull in its ropes from span, sag and weight, and how much more they bear.
    /// The deck counts where it lies, spread evenly over its bays, a load as standing on one spot. The rope has a length and gives a little, and the sag follows from that.
    /// </summary>
    public static partial class Rigger
    {
        public const double Gravity = 9.81;

        /// <summary>
        /// A bridge as it hangs there. Lengths in blocks, weights in kilograms, strength in newtons for one rope. While the deck is not finished, <paramref name="Laid"/> says bay by bay where some lies (1) and where not (0),
        /// and <paramref name="RopeKg"/> how much of the dead weight is rope and hangs everywhere.
        /// </summary>
        public readonly record struct Hung(double Span, double Rise, double RopeLength, int Ropes, double DeadKg, double Breaks, double Stretch, string Laid = null, double RopeKg = 0);

        /// <summary>The dead weight along the span, for one rope: from where to where, and how many newtons lie on a block of it.</summary>
        static List<(double From, double To, double Q)> Weights(Hung b, double s)
        {
            double even(double kg) => kg * Gravity / b.Ropes / s; int laid = 0; if (b.Laid != null) foreach (char c in b.Laid) if (c == '1') laid++;
            if (laid == 0 || laid == b.Laid.Length) return new() { (0, s, even(b.DeadKg)) };
            double bay = s / b.Laid.Length, rope = even(b.RopeKg), deck = even(b.DeadKg - b.RopeKg) * b.Laid.Length / laid; var parts = new List<(double, double, double)>();
            for (int i = 0, from = 0; i < b.Laid.Length; i++) if (i + 1 == b.Laid.Length || b.Laid[i + 1] != b.Laid[i]) { parts.Add((from * bay, (i + 1) * bay, rope + (b.Laid[i] == '1' ? deck : 0))); from = i + 1; }
            return parts;
        }

        /// <summary>The hardest pull anywhere in one rope, in newtons, and how far below the straight line between its ends the rope hangs where the load stands.</summary>
        public static (double Pull, double Sag) With(Hung b, double loadKg, double at = .5)
        {
            double s = Math.Max(.5, b.Span), a = Math.Clamp(at, .02, .98) * s, p = loadKg * Gravity / b.Ropes, lean = b.Rise / s, all = p, left = p * (s - a) / s, bend = 0;
            var lies = Weights(b, s); foreach (var (from, to, q) in lies) { all += q * (to - from); left += q * (to - from) * (s - (from + to) / 2) / s; }
            var parts = new List<(double From, double To, double Q, double Before)>(); double before = 0;       // cut in two where the load stands
            foreach (var (from, to, q) in lies)
            {
                if (from < a) { double end = Math.Min(a, to); parts.Add((from, end, q, before)); bend += q * (end - from) * (a - (from + end) / 2); before += q * (end - from); }
                if (to > a) { double start = Math.Max(a, from); if (from <= a) before += p; parts.Add((start, to, q, before)); before += q * (to - start); }
            }
            int n = parts.Count > 12 ? 2 : parts.Count > 2 ? 4 : 8;
            // How steep a rope with the sideways pull h runs at x: the shear of a beam under the same weights, divided by h.
            double Length(double h, out double pull)
            {
                double sum = 0, mean = 0; pull = 0;
                foreach (var (from, to, q, over) in parts)
                {
                    double step = (to - from) / n;
                    for (int i = 0; i <= n; i++)
                    {
                        double tilt = lean - (left - over - q * step * i) / h, run = Math.Sqrt(1 + tilt * tilt), w = step / 3 * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
                        sum += w * run; mean += w * run * run * h; pull = Math.Max(pull, h * run);
                    }
                }
                return sum - b.RopeLength * (1 + b.Stretch * mean / Math.Max(1e-9, sum) / b.Breaks);
            }
            if (all <= 0) return (0, 0);
            double lo = 1e-3, hi = 1e9, most = 0;
            for (int i = 0; i < 26; i++) { double h = Math.Sqrt(lo * hi); if (Length(h, out most) > 0) lo = h; else hi = h; }
            return (most, (left * a - bend) / Math.Sqrt(lo * hi));
        }

        /// <summary>
        /// How deep the main cable of a suspension bridge will hang that is not built yet, from how high its two tower tops stand over the deck: as deep as fits, a short hanger above the deck at its lowest,
        /// at most a third of the span and at least a tenth of it. One that hangs tells it itself. The same rule as in Atlas Core; the check of the sums compares them.
        /// </summary>
        public static double MainSag(double span, double overA, double overB)
        {
            double a = Math.Sqrt(Math.Max(0, overA - 1.3)), b = Math.Sqrt(Math.Max(0, overB - 1.3));
            return Math.Max(Math.Clamp(span * .1, .4, 8), Math.Min((a + b) * (a + b) / 4, span / 3));
        }

        /// <summary>The hardest pull in one main cable of a suspension bridge, in newtons. Its many hangers keep it in shape, so the sag stays what it is. From towers of different height it pulls harder at the higher one. A heavy load near a tall tower hangs on a single hanger, and that is a rope of the same kind.</summary>
        public static double Slung(Hung b, double sag, double loadKg, double at = .5, double towerRise = 0) =>
            Math.Max((loadKg + b.DeadKg * .95 / Math.Max(.5, b.Span)) * Gravity / b.Ropes, AtTheTop(b, sag, loadKg, at, towerRise));

        /// <summary>The same for the cable alone, without its hangers: with this it pulls at the higher one of its two towers.</summary>
        public static double AtTheTop(Hung b, double sag, double loadKg, double at = .5, double towerRise = 0)
        {
            double s = Math.Max(.5, b.Span), slope = towerRise / s, q = b.DeadKg * Gravity / b.Ropes, p = loadKg * Gravity / b.Ropes, a = Math.Clamp(at, .02, .98), longer = Math.Sqrt(1 + slope * slope);
            double level = (q * s / 8 + p * s * Math.Min(a, 1 - a) / 2) * longer / sag, left = q / 2 + p * (1 - a) - level * slope, right = q / 2 + p * a + level * slope;
            return Math.Sqrt(level * level + Math.Max(left * left, right * right));
        }

        /// <summary>
        /// What moves pulls harder than what stands still. A load that lands on a rope all at once pulls up to twice as hard as when it lies there, so in motion a bridge bears half. The check of the sums tries it
        /// in the physics, all at once and running. The hangers of a suspension bridge let the deck gather no speed.
        /// </summary>
        public static double Moving(double restingKg, bool suspension) => suspension ? restingKg : restingKg / 2;

        /// <summary>
        /// How many times as hard a load pulls at the worse of the two ropes when a bridge is no rectangle seen from above. One post further back than the one beside it twists the deck, and that rope carries more than its half:
        /// all of it when it stands as far back as the bridge is wide. A bank that lies aside costs a twelfth, and more the steeper the bridge runs across. The check of the sums compares it with the physics.
        /// </summary>
        /// <param name="slant">How much longer the bridge is than the straight way between its banks: 1 when they face each other squarely.</param>
        public static double Twist(double spanLeft, double spanRight, double width, double slant = 1) => 1.08 * Math.Pow(Math.Clamp(slant, 1, 3), 1.4) * Math.Min(2, 1 + Math.Abs(spanLeft - spanRight) / Math.Max(.5, width));

        /// <summary>
        /// How much is left of what it bears when the wind already pulls at its ropes. A wind that lifts a light deck sideways turns it over a little, and then one rope carries more of a load than the other.
        /// </summary>
        /// <param name="besides">What the wind pulls, as a part of what a rope bears.</param>
        /// <param name="wind">In metres a second.</param>
        public static double Blown(double besides, double wind) => 1 - Math.Clamp(besides, 0, 1) * Math.Clamp((wind - 6) / 6, 0, 1);

        /// <summary>How many kilograms more it bears at rest, on the middle line of the deck, wherever along the bridge they stand. Nothing if the deck alone is too much.</summary>
        /// <param name="harder">How many times as hard its ropes pull as they should with that deck, because it hangs crooked and pulls at itself.</param>
        /// <param name="besides">What pulls at each rope besides the deck, in newtons: the wind, or somebody who is on it already.</param>
        /// <param name="towers">How hard one main cable may pull at its towers before the weaker one gives way, in newtons.</param>
        public static double Bears(Hung b, double mainSag = 0, double towerRise = 0, double harder = 1, double besides = 0, double towers = double.PositiveInfinity)
        {
            double hold = (b.Breaks - besides) / Math.Max(1, harder); var spots = mainSag > 0 ? new[] { .5, towerRise > 0 ? .94 : .06 } : b.Laid == null ? new[] { .5, .2, .06 } : new[] { .5, .06, .2, .35, .65, .8, .94 };
            bool Holds(double kg) { foreach (double at in spots) if (mainSag > 0 && AtTheTop(b, mainSag, kg, at, towerRise) >= towers || (mainSag > 0 ? Slung(b, mainSag, kg, at, towerRise) : With(b, kg, at).Pull) >= hold) return false; return true; }
            if (!Holds(0)) return 0;
            double lo = 0, hi = b.Breaks * b.Ropes / Gravity * 2;
            for (int i = 0; i < 17; i++) { double m = (lo + hi) / 2; if (Holds(m)) lo = m; else hi = m; }
            return lo;
        }
    }
}
