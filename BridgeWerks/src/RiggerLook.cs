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
            return new Hung(span, b.Y - a.Y, s.Length, ropes, deck + ropes * s.Length * c.KgPerBlock, c.Breaks, c.Stretch);
        }

        /// <summary>How far the middle hangs below the straight line between the posts, right now.</summary>
        public static double Sag(ISpan s)
        {
            int n = s.LeftPoints.Count - 1; var m = n % 2 == 0 ? Middle(s, n / 2) : (Middle(s, n / 2) + Middle(s, n / 2 + 1)) * .5;
            return Math.Max(0, (Middle(s, 0).Y + Middle(s, n).Y) / 2 - m.Y);
        }

        static Vec3d Middle(ISpan s, int i) => s.Spec.Style == SpanStyle.VBridge || s.RightPoints.Count != s.LeftPoints.Count ? s.LeftPoints[i] : (s.LeftPoints[i] + s.RightPoints[i]) * .5;

        static readonly Dictionary<Guid, (Hung Of, double Kg)> known = new();
        /// <summary>What it bears in the middle, on top of itself. Worked out again only when the bridge has changed.</summary>
        public static double Limit(ISpan s, SpanMeta meta)
        {
            var h = Look(s); h = h with { Span = Math.Round(h.Span, 2), Rise = Math.Round(h.Rise, 2) };
            lock (known)
            {
                if (known.TryGetValue(s.Id, out var k) && k.Of == h) return k.Kg;
                if (known.Count > 64) known.Clear();
                double kg = Bears(h, s.Spec.Style == SpanStyle.Suspension && meta.Towers is { Length: >= 12 } t ? MainSag(Math.Sqrt((t[6] - t[0]) * (t[6] - t[0]) + (t[7] - t[1]) * (t[7] - t[1]) + (t[8] - t[2]) * (t[8] - t[2]))) : 0);
                known[s.Id] = (h, kg); return kg;
            }
        }
    }
}
