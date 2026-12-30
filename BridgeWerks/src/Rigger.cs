using System;

namespace BridgeWerks
{
    /// <summary>
    /// What a rigger works out about a hanging bridge before anything heavy goes over it: the pull in its ropes from span, sag and weight, and how much more they bear.
    /// The laid deck counts as spread evenly over the span, a load as standing on one spot. The rope has a length and gives a little, and the sag follows from that.
    /// </summary>
    public static partial class Rigger
    {
        public const double Gravity = 9.81;

        /// <summary>A bridge as it hangs there. Lengths in blocks, weights in kilograms, strength in newtons for one rope.</summary>
        public readonly record struct Hung(double Span, double Rise, double RopeLength, int Ropes, double DeadKg, double Breaks, double Stretch);

        /// <summary>The hardest pull anywhere in one rope, in newtons, and how far below the straight line between its ends the rope hangs where the load stands.</summary>
        public static (double Pull, double Sag) With(Hung b, double loadKg, double at = .5)
        {
            double s = Math.Max(.5, b.Span), a = Math.Clamp(at, .02, .98) * s, q = b.DeadKg * Gravity / b.Ropes / s, p = loadKg * Gravity / b.Ropes, lean = b.Rise / s;
            // How steep a rope with the sideways pull h runs at x: the shear of a beam under the same weights, divided by h.
            double left = q * s / 2 + p * (s - a) / s, right = q * s / 2 + p * a / s;
            double Length(double h, out double pull)
            {
                double sum = 0, mean = 0; pull = 0;
                for (int part = 0; part < 2; part++)
                {
                    double from = part == 0 ? 0 : a, to = part == 0 ? a : s; const int n = 8; double step = (to - from) / n;
                    for (int i = 0; i <= n; i++)
                    {
                        double x = from + step * i, up = part == 0 ? left - q * x : q * (s - x) - right, tilt = lean - up / h, run = Math.Sqrt(1 + tilt * tilt), w = step / 3 * (i == 0 || i == n ? 1 : i % 2 == 1 ? 4 : 2);
                        sum += w * run; mean += w * run * run * h; pull = Math.Max(pull, h * run);
                    }
                }
                return sum - b.RopeLength * (1 + b.Stretch * mean / Math.Max(1e-9, sum) / b.Breaks);
            }
            if (q + p <= 0) return (0, 0);
            double lo = 1e-3, hi = 1e9, most = 0;
            for (int i = 0; i < 60; i++) { double h = Math.Sqrt(lo * hi); if (Length(h, out most) > 0) lo = h; else hi = h; }
            return (most, (left * a - q * a * a / 2) / Math.Sqrt(lo * hi));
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
        public static double Slung(Hung b, double sag, double loadKg, double at = .5, double towerRise = 0)
        {
            double s = Math.Max(.5, b.Span), slope = towerRise / s, q = b.DeadKg * Gravity / b.Ropes, p = loadKg * Gravity / b.Ropes, a = Math.Clamp(at, .02, .98), longer = Math.Sqrt(1 + slope * slope);
            double level = (q * s / 8 + p * s * Math.Min(a, 1 - a) / 2) * longer / sag, left = q / 2 + p * (1 - a) - level * slope, right = q / 2 + p * a + level * slope;
            return Math.Max(p + q * .95 / s, Math.Sqrt(level * level + Math.Max(left * left, right * right)));
        }

        /// <summary>
        /// What moves pulls harder than what stands still: the deck gives way and has to stop it again. This much of the resting load a bridge bears at least when it runs over, or lands on it all at once.
        /// Measured in the physics for reed, flax and chain, tight and slack, 10 to 50 blocks; the check of the sums measures it again. The hangers of a suspension bridge let the deck gather no speed.
        /// </summary>
        public static double Moving(double restingKg, bool suspension) => suspension ? restingKg : restingKg * .6;

        /// <summary>How many kilograms more it bears at rest, on the middle line of the deck, wherever along the bridge they stand. Nothing if the deck alone is too much.</summary>
        public static double Bears(Hung b, double mainSag = 0, double towerRise = 0)
        {
            double Worst(Hung w, double kg) => mainSag > 0 ? Math.Max(Slung(w, mainSag, kg, .5, towerRise), Slung(w, mainSag, kg, towerRise > 0 ? .94 : .06, towerRise)) : Math.Max(With(w, kg).Pull, Math.Max(With(w, kg, .2).Pull, With(w, kg, .06).Pull));
            if (Worst(b, 0) >= b.Breaks) return 0;
            double lo = 0, hi = b.Breaks * b.Ropes / Gravity * 2;
            for (int i = 0; i < 30; i++) { double m = (lo + hi) / 2; if (Worst(b, m) < b.Breaks) lo = m; else hi = m; }
            return lo;
        }
    }
}
