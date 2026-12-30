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

        /// <summary>Whether a bridge with these four ends is no rectangle, seen from above: one bank a little aside, one post further back, or the posts closer together on one bank. Then the braces of its deck pull at the ropes.</summary>
        public static bool Askew(Vec3d aL, Vec3d aR, Vec3d bL, Vec3d bR)
        {
            return Math.Abs(Far(aL, bR) - Far(aR, bL)) > .1 || Math.Abs(Far(aL, bL) - Far(aR, bR)) > .1 || Math.Abs(Far(aL, aR) - Far(bL, bR)) > .1;
        }
        static double Far(Vec3d p, Vec3d q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Z - q.Z) * (p.Z - q.Z));
        /// <summary>How much longer a bridge is than the straight way between its banks, because they do not face each other.</summary>
        public static double Slant(Vec3d aL, Vec3d aR, Vec3d bL, Vec3d bR)
        {
            double ax = aR.X - aL.X + bR.X - bL.X, az = aR.Z - aL.Z + bR.Z - bL.Z, x = bL.X - aL.X + bR.X - aR.X, z = bL.Z - aL.Z + bR.Z - aR.Z;
            return Math.Sqrt((ax * ax + az * az) * (x * x + z * z)) / Math.Max(1e-6, Math.Abs(ax * z - az * x));
        }
        static bool Askew(ISpan s) => s.Spec.Style != SpanStyle.VBridge && s.RightPoints.Count == s.LeftPoints.Count && Askew(s.LeftPoints[0], s.RightPoints[0], s.LeftPoints[^1], s.RightPoints[^1]);

        static readonly Dictionary<Guid, (Hung Of, double MainSag, double Rise, double Harder, double Besides, double Twist, double Kg)> known = new();
        static readonly Dictionary<Guid, (double Kg, long At)> adrift = new();
        /// <summary>What it bears in the middle, on top of itself and of what pulls at it right now. Worked out again only when something has changed.</summary>
        /// <param name="wind">How hard it blows there, in metres a second.</param>
        public static double Limit(ISpan s, SpanMeta meta, double wind = 0)
        {
            double now = Now(s, meta, wind); bool ship = new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Any(e => e.Tie != RopeTie.World); if (!ship) return now;
            // A ship rocks, and with it what the bridge bears. What counts is the worst of the last ten seconds.
            lock (known)
            {
                long at = Environment.TickCount64; if (adrift.TryGetValue(s.Id, out var low) && low.Kg <= now && at - low.At < 10000) return low.Kg;
                if (adrift.Count > 64) adrift.Clear(); adrift[s.Id] = (now, at); return now;
            }
        }
        static double Now(ISpan s, SpanMeta meta, double wind)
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
            bool askew = Askew(s); if (askew && main <= 0) twist = Math.Round(Twist(Far(s.LeftPoints[0], s.LeftPoints[^1]), Far(s.RightPoints[0], s.RightPoints[^1]), s.Spec.Width, Slant(s.LeftPoints[0], s.RightPoints[0], s.LeftPoints[^1], s.RightPoints[^1])), 2);
            if (askew || main > 0 && new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Any(e => e.Tie != RopeTie.World))
                harder = Math.Clamp(Math.Ceiling(s.Tension / Math.Max(1, calm) * 10) / 10, 1, 100);
            else if (s.Tension - calm > h.Breaks * .03) besides = Math.Ceiling((s.Tension - calm) / h.Breaks * 50) / 50 * h.Breaks;
            double left = Math.Round(Blown(besides / h.Breaks, wind), 2);
            lock (known)
            {
                if (known.TryGetValue(s.Id, out var k) && (k.Of, k.MainSag, k.Rise, k.Harder, k.Besides, k.Twist) == (h, main, rise, harder, besides, twist)) return k.Kg * left;
                if (known.Count > 64) known.Clear();
                double kg = Bears(h, main, rise, harder, besides); if (twist > 1) kg = Math.Min(kg, Bears(h) / twist);
                known[s.Id] = (h, main, rise, harder, besides, twist, kg); return kg * left;
            }
        }
    }
}
