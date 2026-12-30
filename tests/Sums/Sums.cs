// The sums of the rigger against the span physics of Atlas Core, without the game.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using AtlasCore.Physics;
using BridgeWerks;

static class Sums
{
    static int bad;
    static void Check(string name, bool ok, FormattableString how) { if (!ok) bad++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {FormattableString.Invariant(how)}"); }

    /// <summary>A bridge in the physics of Atlas Core, loaded until it is still.</summary>
    static Ribbon Hang(double span, double length, double rise, double ropeKg, double deckKg, double breaks, double stretch)
    {
        var r = new Ribbon(0, 1.4, length, ropeKg, deckKg, breaks, stretch); r.Lay(new V3(0, 0, 0), new V3(0, 0, 1.4), new V3(span, rise, 0), new V3(span, rise, 1.4)); return r;
    }
    /// <summary>The joint between two boards that is nearest to a spot. Whoever walks over stands on every one of them once, and there the load is not shared between two.</summary>
    static double Joint(Ribbon r, double at) => Math.Round(at * r.N) / r.N;
    static double Still(Ribbon r, double kg, double at, double seconds = 14) { double sum = 0; int n = 0; for (double t = 0; t < seconds && r.State == 0; t += .025) { if (kg > 0) r.AddRiderLoad(at, 0, kg); r.Step(.025, default); if (t > seconds - 2) { sum += r.Tension; n++; } } return n == 0 ? double.NaN : sum / n; }

    /// <summary>One to three posts on each bank, 1 to 4 apart, a gap of 2 to 12 that is wider than that, and the banks shifted against each other. Every rope from any post here to any post there.</summary>
    static void Posts()
    {
        var banks = new List<int[]> { new[] { 0 } }; for (int a = 1; a <= 4; a++) { banks.Add(new[] { 0, a }); for (int b = 1; b <= 4; b++) banks.Add(new[] { 0, a, a + b }); }
        int layouts = 0, ropes = 0, alone = 0, across = 0, refused = 0, inside = 0; string first = ""; static double Off((int X, int Z) a, (int X, int Z) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));
        static double Widest(int[] s) => s.Length == 1 ? 0 : s.Zip(s.Skip(1), (x, y) => y - x).Max(); static bool Even(int[] s) => s.Length < 3 || s[1] - s[0] == s[2] - s[1];
        foreach (int gap in new[] { 2, 3, 4, 5, 6, 7, 8, 12 }) foreach (var here in banks) foreach (var there in banks) for (int shift = -6; shift <= 6; shift++)
        {
            var a = here.Select(z => (X: 0, Z: z)).ToArray(); var b = there.Select(z => (X: gap, Z: z + shift)).ToArray(); double near = a.Min(p => b.Min(q => Off(p, q)));
            // Two single posts up to 4 apart are one bank, and a gap has to be wider than the posts of a bank stand apart. The handbook says both.
            if (near <= Math.Max(Widest(here), Widest(there)) || near <= 4.2 && a.Length + b.Length == 2) continue;
            var all = a.Concat(b).ToHashSet(); layouts++; void Wrong(ref int n, string what) { n++; if (first == "") first = $"; first: {what}, posts at {string.Join(" ", all)}"; }
            foreach (var p in a) foreach (var q in b)
            {
                ropes++; if (Banks.One(p, q, all.Contains) || Banks.One(q, p, all.Contains)) Wrong(ref refused, $"{p} to {q} refused");
                foreach (var (at, far, own) in new[] { (p, q, a), (q, p, b) })
                {
                    var best = own.Where(o => o != at && Off(o, at) <= 4.2).Select(o => Off(o, at)).DefaultIfEmpty(-1).Min(); var got = Banks.Beside(at, far, all.Contains);
                    if (got is { } g && !own.Contains(g)) Wrong(ref across, $"{at} gets {g} on the way to {far}"); else if ((got is { } h ? Off(at, h) : -1) != best) Wrong(ref alone, $"{at} gets {got} on the way to {far}");
                }
            }
            foreach (var (own, evenly) in new[] { (a, Even(here)), (b, Even(there)) }) if (evenly) foreach (var p in own) foreach (var q in own) if (p != q && !Banks.One(p, q, all.Contains)) Wrong(ref inside, $"{p} to {q} on one bank");
        }
        Check("every post finds its neighbour on its own bank", layouts > 25000 && alone == 0 && across == 0, $"{ropes} ropes over {layouts} layouts of posts, {alone} times not the nearest one, {across} times one of the other bank{first}");
        Check("no rope is strung inside one bank, and none across is refused", refused == 0 && inside == 0, $"{refused} refused across, {inside} let through on banks with even steps{first}");
        var row = Enumerable.Range(0, 20).Select(z => (X: 0, Z: z)).ToHashSet(); int odd = row.Count(p => Banks.Beside(p, (40, 0), row.Contains) is not { } n || Off(n, p) != 1) + row.Count(p => p.Z < 18 && !Banks.One(p, (0, p.Z + 2), row.Contains));
        Check("and in a row of twenty posts too", odd == 0, $"{odd} posts wrong");
        // posts all round a basin, three apart, and single posts on piers that stand four apart
        var ring = Enumerable.Range(0, 4).SelectMany(k => new[] { (X: 0, Z: 3 * k), (X: 9, Z: 3 * k), (X: 3 * k, Z: 0), (X: 3 * k, Z: 9) }).ToHashSet(); var piers = Enumerable.Range(0, 4).Select(k => (X: 4 * k, Z: 0)).ToHashSet();
        var (left, right) = (Banks.Beside((0, 3), (9, 3), ring.Contains), Banks.Beside((9, 3), (0, 3), ring.Contains));
        Check("a rope goes straight over a basin with posts all round it", !Banks.One((0, 3), (9, 3), ring.Contains) && left is { X: 0 } && right is { X: 9 } && left.Value.Z == right.Value.Z, $"beside the first {left}, beside the second {right}");
        Check("and over piers from one shore to the other", !Banks.One((0, 0), (12, 0), piers.Contains) && Banks.One((0, 0), (4, 0), piers.Contains), $"{piers.Count} posts four apart");
    }

    static int Main()
    {
        Posts();
        double worst = 0, deep = 0, side = 0; string where = "", whereDeep = "", whereSide = "";
        foreach (var (span, slack, rise) in new[] { (10.0, 1.06, 0.0), (20, 1.06, 0), (30, 1.06, 0), (10, 1.02, 0), (20, 1.25, 0), (12, 1.10, 4) })
            foreach (double kg in new[] { 80.0, 300, 800 }) foreach (double at in new[] { .5, .25 })
            {
                double chord = Math.Sqrt(span * span + rise * rise), len = chord * slack; const double rope = .35, deck = 18, breaks = 39240, give = .08; var hung = new Rigger.Hung(span, rise, len, 2, len * (deck + 2 * rope), breaks, give);
                var r = Hang(span, len, rise, rope, deck, breaks, give); double spot = Joint(r, at), real = Still(r, kg, spot), sum = Rigger.With(hung, kg, spot).Pull, off = 100 * (sum / real - 1); string what = FormattableString.Invariant($"{span} blocks, {slack} times as much rope, {rise} up, {kg} kg at {spot:0.00}: {real / 9.81:0} kg in the physics, {sum / 9.81:0} by the sum"); if (slack < 1.2 && at != .5 && Math.Abs(off) > Math.Abs(side)) (side, whereSide) = (off, what); if (slack < 1.2 && at == .5 && Math.Abs(off) > Math.Abs(worst)) (worst, where) = (off, what); if (slack >= 1.2 && Math.Abs(off) > Math.Abs(deep)) (deep, whereDeep) = (off, what);
            }
        Check("the pull in the rope with the load in the middle", Math.Abs(worst) < 5, $"farthest off {worst:0.0} %, {where}");
        // The physics hangs the outermost half board on the post and not on the rope, so there the rope pulls a little less than it really would.
        Check("and with the load nearer to one end", side > -2 && side < 7, $"farthest off {side:0.0} %, {whereSide}");

        Check("on a very slack bridge the sum is a little on the safe side", deep > -2 && deep < 8, $"farthest off {deep:0.0} %, {whereDeep}");

        // the limit: a little less holds, a little more breaks
        foreach (var (name, span, slack, ropeKg, breaks, give, deck) in new[] { ("reed", 10.0, 1.06, .25, 4905.0, .07, 18.0), ("flax", 20, 1.06, .35, 39240, .08, 18), ("reed pulled tight", 10, 1.012, .25, 4905, .07, 9), ("iron chain and stone", 30, 1.06, 2.4, 98100, .02, 40) })
        {
            double len = span * slack; var hung = new Rigger.Hung(span, 0, len, 2, len * (deck + 2 * ropeKg), breaks, give); double kg = Rigger.Bears(hung);
            // With many tonnes the ropes of the physics give a little more than their numbers say, so it bears up to a seventh more than the sum. The sum stays on the safe side.
            // slowly more and more, on the joint in the middle, until it goes
            var r = Hang(span, len, 0, ropeKg, deck, breaks, give); double spot = Joint(r, .5), on = kg * .7, sag = 0; for (double t = 0; t < 4; t += .025) r.Step(.025, default);
            for (double t = 0; t < 5; t += .025) { r.AddRiderLoad(spot, 0, on * t / 5); r.Step(.025, default); } while (r.State == 0 && on < kg * 1.6) { on += kg * .0005; sag = -r.L[(int)Math.Round(spot * r.N)].Y; r.AddRiderLoad(spot, 0, on); r.Step(.025, default); }
            Check($"what it bears, {name}", kg > 0 && on > kg * .97 && on < kg * 1.16, $"{kg:0} kg more in the middle by the sum, {on:0} in the physics; sag there {sag:0.00}, by the sum {Rigger.With(hung, on, spot).Sag:0.00}");
        }
        // A suspension bridge: the cable over the towers carries the deck by its hangers and keeps its shape.
        double slung = 0, guess = 0; string whereOff = "";
        foreach (var (span, tall, more) in new[] { (20.0, 4.0, 0.0), (20, 12, 0), (40, 8, 0), (60, 20, 0), (40, 10, 8), (60, 24, -12) }) foreach (double kg in new[] { 0.0, 300, 2000 })
        {
            double len = span * 1.015; var r = new Ribbon(2, 1.4, len, .35, 18, 39240, .08);
            r.Lay(new V3(0, 0, 0), new V3(0, 0, 1.4), new V3(span, 0, 0), new V3(span, 0, 1.4), null, new[] { new V3(0, tall, 0), new V3(0, tall, 1.4), new V3(span, tall + more, 0), new V3(span, tall + more, 1.4) });
            double spot = Joint(r, .5), real = Still(r, kg, spot), sum = Rigger.Slung(new Rigger.Hung(span, 0, len, 2, len * (18 + .7), 39240, .08), r.MainSag, kg, spot, more); var p = Hang(span, span * 1.06, 0, .35, 18, 39240, .08);
            guess = Math.Max(guess, Math.Abs(r.MainSag - Rigger.MainSag(span, tall, tall + more)));
            string what = FormattableString.Invariant($"{span:0} blocks, towers {tall:0} and {tall + more:0}, {kg:0} kg: {real / 9.81:0} kg in the physics, {sum / 9.81:0} by the sum, {Still(p, kg, spot) / 9.81:0} on a plain bridge with 6 % more rope"); if (kg == 2000) Console.WriteLine("     " + what);
            if (Math.Abs(100 * (sum / real - 1)) > Math.Abs(slung)) { slung = 100 * (sum / real - 1); whereOff = what; }
        }
        Check("the hint takes the same sag for the main cable as the physics", guess < .01, $"farthest apart {guess:0.000} blocks");
        Check("the pull in the main cable of a suspension bridge", Math.Abs(slung) < 8, $"farthest off {slung:0.0} %, {whereOff}");
        // What it bears, with its deck laid bay by bay from both ends as somebody does it, and then a load that grows slowly until something parts. Low towers as well, whose main cable runs down beside the deck.
        double over = 0, under = 0; string whereOver = "", whereUnder = "";
        foreach (var (span, tall, more) in new[] { (20.0, 2.0, 0.0), (20, 4, 0), (20, 12, 0), (40, 3, 0), (40, 8, 0), (40, 10, 8), (60, 3, 0), (60, 24, -12), (80, 4, 0) }) foreach (double at in new[] { .5, .25 })
        {
            double len = span * 1.015 + .15; var r = new Ribbon(2, 1.4, len, .35, 18, 39240, .08); var deck = new bool[r.N];
            r.Lay(new V3(0, 0, 0), new V3(0, 0, 1.4), new V3(span, 0, 0), new V3(span, 0, 1.4), deck, new[] { new V3(0, tall, 0), new V3(0, tall, 1.4), new V3(span, tall + more, 0), new V3(span, tall + more, 1.4) });
            void Wait(double seconds) { for (double t = 0; t < seconds; t += .025) r.Step(.025, default); }
            Wait(4); for (int i = 0; i < (r.N + 1) / 2; i++) { deck[i] = deck[r.N - 1 - i] = true; r.SetPlanks(deck); Wait(.5); } Wait(6);
            double on = 0, spot = Joint(r, at), says = Rigger.Bears(new Rigger.Hung(span, 0, len, 2, len * 18.7, 39240, .08), r.MainSag, more); while (r.State == 0 && on < 12000) { on += 4; r.AddRiderLoad(spot, 0, on); r.Step(.025, default); }
            string what = FormattableString.Invariant($"{span:0} blocks, towers {tall:0} and {tall + more:0}, load at {at:0.00}: {on:0} kg in the physics, {says:0} by the sum"); double off = 100 * (says / on - 1);
            if (off > over || whereOver == "") (over, whereOver) = (off, what); if (at == .5 && off < under) (under, whereUnder) = (off, what);
        }
        Check("a suspension bridge never bears less than the post says", over < 1, $"at most {over:0.0} % too much, {whereOver}");
        Check("and in the middle hardly more", under > -10, $"at most {-under:0.0} % too little, {whereUnder}");
        // In motion: the same load put down all at once, and run over at 6 blocks a second.
        double least = 9, leastTowers = 9; string whereLeast = "", whereTowers = "";
        foreach (var (span, slack, breaks, give, rope, plank, tall) in new[] { (10.0, 1.06, 5000.0, .08, .35, 18.0, 0.0), (20, 1.06, 5000, .08, .35, 18, 0), (10, 1.02, 5000, .08, .35, 18, 0), (30, 1.06, 25506, .08, .35, 18, 0), (20, 1.02, 25506, .08, .35, 18, 0), (20, 1.2, 25506, .08, .35, 18, 0), (50, 1.06, 25506, .08, .35, 18, 0), (10, 1.06, 3240, .05, .35, 40, 0), (20, 1.04, 98100, .01, 4, 90, 0), (20, 1.015, 25506, .08, .35, 18, 12), (40, 1.015, 25506, .08, .35, 18, 3) })
        {
            double len = span * slack, says = 0; Ribbon Laid()
            {
                var r = new Ribbon(tall > 0 ? 2 : 0, 1.4, len, rope, plank, breaks, give); var deck = new bool[r.N]; void Wait(double seconds) { for (double t = 0; t < seconds; t += .025) r.Step(.025, default); }
                r.Lay(new V3(0, 0, 0), new V3(0, 0, 1.4), new V3(span, 0, 0), new V3(span, 0, 1.4), deck, tall > 0 ? new[] { new V3(0, tall, 0), new V3(0, tall, 1.4), new V3(span, tall, 0), new V3(span, tall, 1.4) } : null);
                Wait(3); for (int i = 0; i < (r.N + 1) / 2; i++) { deck[i] = deck[r.N - 1 - i] = true; r.SetPlanks(deck); Wait(.4); } Wait(8); says = Rigger.Bears(new Rigger.Hung(span, 0, len, 2, len * (plank + 2 * rope), breaks, give), r.MainSag); return r;
            }
            foreach (var (way, holds) in new (string, Func<Ribbon, double, bool>)[] {
                ("at once in the middle", (b, kg) => { double u = Joint(b, .5); for (double t = 0; t < 5 && b.State == 0; t += .025) { b.AddRiderLoad(u, 0, kg); b.Step(.025, default); } return b.State == 0; }),
                ("at once at a quarter", (b, kg) => { double u = Joint(b, .25); for (double t = 0; t < 5 && b.State == 0; t += .025) { b.AddRiderLoad(u, 0, kg); b.Step(.025, default); } return b.State == 0; }),
                ("running", (b, kg) => { for (double u = .02; u < .98 && b.State == 0; u += 6 * .025 / span) { b.AddRiderLoad(u, 0, kg); b.Step(.025, default); } return b.State == 0; }) })
            {
                Laid(); double lo = 0, hi = says * 1.1; for (int i = 0; i < 7; i++) { double m = (lo + hi) / 2; if (holds(Laid(), m)) lo = m; else hi = m; }
                double part = lo / Rigger.Moving(says, tall > 0); string what = FormattableString.Invariant($"{span:0} blocks, towers {tall:0}, {way}: {lo:0} kg in the physics, {Rigger.Moving(says, tall > 0):0} by the sum");
                if (tall > 0 && part < leastTowers) (leastTowers, whereTowers) = (part, what); if (tall == 0 && part < least) (least, whereLeast) = (part, what);
            }
        }
        Check("a bridge bears in motion what the post says", least >= 1, $"at least {100 * least:0} % of it, {whereLeast}");
        Check("and a suspension bridge too", leastTowers > .97, $"at least {100 * leastTowers:0} % of it, {whereTowers}");
        // Not finished, crooked, in the wind, or with towers that are not alike on both sides. Left out here: hopping in the beat of the bridge.
        double thin = 9; string whereThin = "";
        foreach (var (name, span, breaks, plank, laid, aside, back, tallL, tallR) in new (string, double, double, double, Func<int, int, bool>, double, double, double, double)[] {
            ("reed, 15 m/s along", 20, 3240, 18, (i, n) => true, 0, 0, 0, 0), ("reed, 15 m/s across", 20, 3240, 18, (i, n) => true, 0, 0, 0, 0), ("reed, 20 m/s across", 20, 3240, 18, (i, n) => true, 0, 0, 0, 0), ("reed, 20 m/s across", 10, 3240, 18, (i, n) => true, 0, 0, 0, 0), ("bamboo on reed, 15 m/s across", 20, 3240, 9, (i, n) => true, 0, 0, 0, 0), ("bamboo on reed, 17 m/s across", 20, 3240, 9, (i, n) => true, 0, 0, 0, 0), ("bamboo on reed, 20 m/s across", 20, 3240, 9, (i, n) => true, 0, 0, 0, 0), ("flax, 8 aside", 20, 25506, 18, (i, n) => true, 8, 0, 0, 0), ("flax, 15 aside", 15, 25506, 18, (i, n) => true, 15, 0, 0, 0), ("leather, 15 aside", 15, 6350, 18, (i, n) => true, 15, 0, 0, 0), ("flax, posts 2 and 4 apart", 20, 25506, 18, (i, n) => true, 0, 0, 0, 0), ("flax, 15 m/s across", 40, 25506, 18, (i, n) => true, 0, 0, 0, 0),
            ("leather, stone half way", 40, 12700, 90, (i, n) => i < n / 2, 0, 0, 0, 0), ("leather, stone half way", 20, 6350, 90, (i, n) => i < n / 2, 0, 0, 0, 0), ("flax, stone half way", 40, 25506, 90, (i, n) => i < n / 2, 0, 0, 0, 0), ("flax, every other plank", 20, 25506, 18, (i, n) => i % 2 == 0, 0, 0, 0, 0), ("flax, only the middle", 20, 25506, 90, (i, n) => i > n / 3 && i < 2 * n / 3, 0, 0, 0, 0),
            ("flax, 1 aside", 20, 25506, 18, (i, n) => true, 1, 0, 0, 0), ("flax, 4 aside", 20, 25506, 18, (i, n) => true, 4, 0, 0, 0), ("flax, one post back", 20, 25506, 18, (i, n) => true, 0, 1, 0, 0), ("flax, one post back", 10, 25506, 18, (i, n) => true, 0, 1, 0, 0), ("flax, one post 2 back", 40, 25506, 18, (i, n) => true, 0, 2, 0, 0), ("flax, one post back and 2 aside", 20, 25506, 18, (i, n) => true, 2, 1, 0, 0), ("reed, 1 aside", 10, 3240, 18, (i, n) => true, 1, 0, 0, 0), ("reed, 3 aside", 10, 3240, 18, (i, n) => true, 3, 0, 0, 0),
            ("flax, saddles 12 and 4", 40, 25506, 18, (i, n) => true, 0, 0, 12, 4) })
        {
            double chord = Math.Sqrt(span * span + aside * aside), len = Math.Max(chord, Math.Sqrt((span + back) * (span + back) + aside * aside)) * (tallL > 0 ? 1.015 : 1.06) + .15, says = 0; bool towers = tallL > 0; bool wedge = name.Contains("posts 2 and 4"); double near = wedge ? 2 : 1.4, wide = wedge ? 3 : 1.4, wider = wedge ? 2 : 0; double blow = name.Contains("m/s") ? double.Parse(name.Split(", ")[1].Split(' ')[0]) : 0; var wind = name.EndsWith("across") ? new V3(0, 0, blow) : new V3(blow, 0, 0);
            Ribbon Laid()
            {
                var r = new Ribbon(towers ? 2 : 0, wide, len, .35, plank, breaks, .05); var deck = new bool[r.N]; void Wait(double seconds) { for (double t = 0; t < seconds; t += .025) r.Step(.025, wind); }
                r.Lay(new V3(0, 0, 0), new V3(0, 0, near), new V3(span, 0, aside - wider / 2), new V3(span + back, 0, aside + near + wider / 2), deck, towers ? new[] { new V3(0, tallL, 0), new V3(0, tallR, 1.4), new V3(span, tallL, 0), new V3(span, tallR, 1.4) } : null);
                Wait(3); for (int i = 0; i < r.N; i++) if (laid(i, r.N)) { deck[i] = true; r.SetPlanks(deck); Wait(.3); } Wait(10);
                double dead = 0; string bays = ""; foreach (bool x in deck) { dead += x ? plank * len / r.N : 0; bays += x ? '1' : '0'; } double flat = towers ? Math.Min(Rigger.MainSag(span, tallL, tallL), Rigger.MainSag(span, tallR, tallR)) : 0;
                var hung = new Rigger.Hung(Math.Sqrt((span + back / 2) * (span + back / 2) + aside * aside), 0, len, 2, dead + 2 * .35 * len, breaks, .05, bays.Contains('0') ? bays : null, 2 * .35 * len);
                double calm = Rigger.With(hung, 0).Pull; bool crooked = aside > 0 || back > 0 || wider > 0; double besides = crooked || towers ? 0 : Math.Max(0, r.Tension - calm); says = r.State != 0 ? 0 : Rigger.Bears(hung, flat, 0, crooked ? Math.Max(1, Math.Ceiling(r.Tension / calm * 10) / 10) : 1, besides) * Rigger.Blown(besides / breaks, blow); if (crooked && says > 0) says = Math.Min(says, Rigger.Bears(hung) / Rigger.Twist(Math.Sqrt(span * span + aside * aside), Math.Sqrt((span + back) * (span + back) + aside * aside), wide, Math.Sqrt(span * span + aside * aside) / span)); return r;
            }
            string line = ""; foreach (double at in new[] { .5, .25, .8, .9 }) { var r = Laid(); double on = 0, u = Joint(r, at); while (r.State == 0 && on < 20000) { on += breaks / 9.81 / 1500; r.AddRiderLoad(u, 0, on); r.Step(.025, wind); } if (says > 0) { line += FormattableString.Invariant($" {on:0} at {at:0.00},"); if (on / says < thin) (thin, whereThin) = (on / says, FormattableString.Invariant($"{name}, {span:0} blocks, at {at:0.00}: {on:0} kg in the physics, {says:0} by the sum")); } }
            double run = 0; if (says > 0) { double lo = 0, hi = says; for (int i = 0; i < 7; i++) { double m = (lo + hi) / 2; var r = Laid(); for (double u = .02; u < .98 && r.State == 0; u += 6 * .025 / span) { r.AddRiderLoad(u, 0, m); r.Step(.025, wind); } if (r.State == 0) lo = m; else hi = m; } run = lo; double part = run / Rigger.Moving(says, towers); if (part < thin) (thin, whereThin) = (part, FormattableString.Invariant($"{name}, {span:0} blocks, running: {run:0} kg in the physics, {Rigger.Moving(says, towers):0} by the sum")); }
            Console.WriteLine(FormattableString.Invariant($"     {name}, {span:0} blocks: says {says:0} and {Rigger.Moving(says, towers):0}, holds{line} {run:0} running"));
        }
        Check("an odd bridge bears what the post says as well", thin > .95, $"at least {100 * thin:0} % of it, {whereThin}");
        double Mid(double slack) => Rigger.Bears(new Rigger.Hung(20, 0, 20 * slack, 2, 390, 39240, .08));
        Check("more sag bears more", Mid(1.12) > Mid(1.06) && Mid(1.06) > Mid(1.02), $"{Mid(1.02):0}, {Mid(1.06):0}, {Mid(1.12):0} kg with 2, 6 and 12 % more rope than span");
        var clock = Stopwatch.StartNew(); for (int i = 0; i < 200; i++) Mid(1.06 + i * 1e-4); Check("it costs nothing to look at a post", clock.Elapsed.TotalMilliseconds / 200 < 2, $"{clock.Elapsed.TotalMilliseconds / 200:0.00} ms for one sum");
        return bad == 0 ? 0 : 1;
    }
}
