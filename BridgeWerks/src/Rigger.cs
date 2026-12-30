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

        /// <summary>How deep the main cable of a suspension bridge hangs between its towers. Atlas Core gives it a tenth of the span, however tall the towers are.</summary>
        public static double MainSag(double span) => Math.Clamp(span * .1, .4, 8);

        /// <summary>The hardest pull in one main cable of a suspension bridge, in newtons. Its many hangers keep it in shape, so the sag stays what it is.</summary>
        public static double Slung(Hung b, double sag, double loadKg, double at = .5)
        {
            double s = Math.Max(.5, b.Span), a = Math.Clamp(at, .02, .98) * s, q = b.DeadKg * Gravity / b.Ropes / s, p = loadKg * Gravity / b.Ropes;
            double level = (q * s * s / 8 + p * Math.Min(a, s - a) / 2) / sag, up = q * s / 2 + p * Math.Max(a, s - a) / s;
            return Math.Sqrt(level * level + up * up);
        }

        /// <summary>How many kilograms more it bears, on the middle line of the deck, wherever along the bridge they stand. Nothing if the deck alone is too much.</summary>
        public static double Bears(Hung b, double mainSag = 0)
        {
            double Worst(Hung w, double kg) => mainSag > 0 ? Math.Max(Slung(w, mainSag, kg), Slung(w, mainSag, kg, .06)) : Math.Max(With(w, kg).Pull, Math.Max(With(w, kg, .2).Pull, With(w, kg, .06).Pull));
            if (Worst(b, 0) >= b.Breaks) return 0;
            double lo = 0, hi = b.Breaks * b.Ropes / Gravity * 2;
            for (int i = 0; i < 30; i++) { double m = (lo + hi) / 2; if (Worst(b, m) < b.Breaks) lo = m; else hi = m; }
            return lo;
        }
    }
}
