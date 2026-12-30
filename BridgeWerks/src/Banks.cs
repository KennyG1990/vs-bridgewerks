using System;
using System.Collections.Generic;
using System.Linq;

namespace BridgeWerks
{
    /// <summary>
    /// Which posts stand on one bank. Only places at one height are looked at, and <c>post</c> says where one stands. Over a narrow gap the posts of the other bank are near too. So whoever knows both ends of a
    /// rope says so, and every post belongs to the end that it is reached from in shorter steps, from post to post. That is right wherever the gap is wider than the posts of one bank stand apart.
    /// </summary>
    internal static class Banks
    {
        const double Least = .9, Most = 4.2, Same = .01;
        const int Enough = 16;

        /// <summary>Every place beside a post where the second one of its bank can stand, the nearest first.</summary>
        public static readonly (int X, int Z)[] Round = Enumerable.Range(-4, 9).SelectMany(x => Enumerable.Range(-4, 9).Select(z => (X: x, Z: z))).Where(p => Apart((0, 0), p) is >= Least and <= Most).OrderBy(p => Apart((0, 0), p)).ThenBy(p => p.X).ThenBy(p => p.Z).ToArray();

        /// <summary>The second post of a bank: the nearest one beside the first that does not belong to the other end of the rope. Nothing when there is none.</summary>
        public static (int X, int Z)? Beside((int X, int Z) at, (int X, int Z)? other, Func<(int X, int Z), bool> post)
        {
            var from = Steps(at, post); var there = other is { } far && from.ContainsKey(far) ? Steps(far, post) : null;
            bool Nearer((int X, int Z) p) => there == null || !there.TryGetValue(p, out double w) || from[p] < w - Same || from[p] < w + Same && Apart(at, p) < Apart(other.Value, p) - Same;
            foreach (var p in from.Keys.Where(p => p != at && p != other && Apart(at, p) <= Most && Nearer(p)).OrderBy(p => Apart(at, p)).ThenBy(p => p.X).ThenBy(p => p.Z)) return p;
            return null;
        }

        /// <summary>
        /// Whether two posts stand on one bank: there are posts all the way from one to the other, and none of the two has one that is nearer than the widest step between them. Further apart than two steps in a
        /// straight line they are two banks, even if the posts go all round what lies between.
        /// </summary>
        public static bool One((int X, int Z) a, (int X, int Z) b, Func<(int X, int Z), bool> post)
        {
            if (Apart(a, b) > 2 * Most) return false;
            var from = Steps(a, post);
            return from.TryGetValue(b, out double widest) && !from.Concat(Steps(b, post)).Any(p => p.Value > 0 && p.Value < widest - Same);
        }

        /// <summary>The posts that can be reached from this one in steps of 1 to 4 blocks, and how wide the widest step on the way is. The shortest steps are taken first, and 16 posts are enough.</summary>
        static Dictionary<(int X, int Z), double> Steps((int X, int Z) from, Func<(int X, int Z), bool> post)
        {
            var steps = new Dictionary<(int X, int Z), double>(); var next = new List<(double Wide, double Off, (int X, int Z) At, double Widest)> { (0, 0, from, 0) };
            while (next.Count > 0 && steps.Count < Enough)
            {
                var (_, _, at, widest) = next.MinBy(n => (n.Wide, n.Off));
                next.RemoveAll(n => n.At == at); steps[at] = widest;
                for (int dx = -4; dx <= 4; dx++)
                    for (int dz = -4; dz <= 4; dz++)
                    {
                        var to = (X: at.X + dx, Z: at.Z + dz); double wide = Apart(at, to);
                        if (wide is >= Least and <= Most && !steps.ContainsKey(to) && post(to)) next.Add((wide, Apart(from, to), to, Math.Max(widest, wide)));
                    }
            }
            return steps;
        }

        static double Apart((int X, int Z) a, (int X, int Z) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
    }
}
