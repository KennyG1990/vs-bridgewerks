using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using Vintagestory.API.MathTools;

namespace BridgeWerks
{
    /// <summary>The rigger looks at a bridge that hangs there. Only on the side of whoever looks, and only when they do.</summary>
    public static partial class Rigger
    {
        public static Hung Look(ISpan s)
        {
            var a = Middle(s, 0); var b = Middle(s, s.LeftPoints.Count - 1); int ropes = s.Spec.Style == SpanStyle.VBridge ? 1 : 2; var c = s.Spec.Cable;
            double span = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
            double deck = ropes == 1 ? 0 : s.Planks.Count(p => p) * s.Length / s.Stations * s.Spec.SlatKgPerBlock;
            string laid = ropes == 2 && s.Planks.Contains(true) && s.Planks.Contains(false) ? string.Concat(s.Planks.Select(p => p ? '1' : '0')) : null;
            return new Hung(span, b.Y - a.Y, s.Length, ropes, deck + ropes * s.Length * c.KgPerBlock, c.Breaks, c.Stretch, laid, ropes * s.Length * c.KgPerBlock);
        }

        /// <summary>How far the middle hangs below the straight line between the posts, right now.</summary>
        public static double Sag(ISpan s)
        {
            int n = s.LeftPoints.Count - 1; var m = n % 2 == 0 ? Middle(s, n / 2) : (Middle(s, n / 2) + Middle(s, n / 2 + 1)) * .5;
            return Math.Max(0, (Middle(s, 0).Y + Middle(s, n).Y) / 2 - m.Y);
        }

        static Vec3d Middle(ISpan s, int i) => s.Spec.Style == SpanStyle.VBridge || s.RightPoints.Count != s.LeftPoints.Count ? s.LeftPoints[i] : (s.LeftPoints[i] + s.RightPoints[i]) * .5;

        /// <summary>Whether a bridge with these four ends is no rectangle, seen from above: one bank a little aside, or one post further back. Then the braces of its deck pull at the ropes.</summary>
        public static bool Askew(Vec3d aL, Vec3d aR, Vec3d bL, Vec3d bR)
        {
            return Math.Abs(Far(aL, bR) - Far(aR, bL)) > .1 || Math.Abs(Far(aL, bL) - Far(aR, bR)) > .1;
        }
        static double Far(Vec3d p, Vec3d q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Z - q.Z) * (p.Z - q.Z));
        static bool Askew(ISpan s) => s.Spec.Style != SpanStyle.VBridge && s.RightPoints.Count == s.LeftPoints.Count && Askew(s.LeftPoints[0], s.RightPoints[0], s.LeftPoints[^1], s.RightPoints[^1]);

        static readonly Dictionary<Guid, (Hung Of, double MainSag, double Rise, double Harder, double Besides, double Twist, double Kg)> known = new();
        /// <summary>What it bears in the middle, on top of itself and of what pulls at it right now. Worked out again only when something has changed.</summary>
        public static double Limit(ISpan s, SpanMeta meta)
        {
            var h = Look(s); h = h with { Span = Math.Round(h.Span, 2), Rise = Math.Round(h.Rise, 2) }; double main = s.MainSag, rise = 0, harder = 1, besides = 0, twist = 1;
            if (main > 0 && meta.Towers is { Length: >= 12 } t)
            {
                // Between towers that are not alike on the left and on the right, the flatter cable goes first.
                double Side(double topA, double topB, IReadOnlyList<Vec3d> deck) => MainSag(h.Span, topA - deck[0].Y, topB - deck[^1].Y);
                double l = Side(t[1], t[7], s.LeftPoints), r = Side(t[4], t[10], s.RightPoints); main *= Math.Round(2 * Math.Min(l, r) / (l + r), 2);
                rise = Math.Round(Math.Abs(t[7] - t[1]) > Math.Abs(t[10] - t[4]) ? t[7] - t[1] : t[10] - t[4], 2);
            }
            // What the ropes really pull tells what else is at work. The braces of a crooked deck, or a ship that has drifted off with one end, multiply every load. Wind and people only add to it.
            double calm = main > 0 ? Slung(h, main, 0, .5, rise) : With(h, 0).Pull;
            bool askew = Askew(s); if (askew && main <= 0) twist = Math.Round(Twist(Far(s.LeftPoints[0], s.LeftPoints[^1]), Far(s.RightPoints[0], s.RightPoints[^1]), s.Spec.Width), 2);
            if (askew || main > 0 && new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Any(e => e.Tie != RopeTie.World))
                harder = Math.Clamp(Math.Round(s.Tension / Math.Max(1, calm) * 10) / 10, 1, 100);
            else if (s.Tension - calm > h.Breaks * .03) besides = Math.Round((s.Tension - calm) / h.Breaks * 50) / 50 * h.Breaks;
            lock (known)
            {
                if (known.TryGetValue(s.Id, out var k) && (k.Of, k.MainSag, k.Rise, k.Harder, k.Besides, k.Twist) == (h, main, rise, harder, besides, twist)) return k.Kg;
                if (known.Count > 64) known.Clear();
                double kg = Bears(h, main, rise, harder, besides); if (twist > 1) kg = Math.Min(kg, Bears(h) / twist);
                known[s.Id] = (h, main, rise, harder, besides, twist, kg); return kg;
            }
        }
    }
}
