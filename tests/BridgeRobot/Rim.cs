using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using BridgeWerks;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace BridgeRobot
{
    /// <summary>
    /// A bridge and the rim it stands on, when that rim comes down. Every case has its twin that stays, or a number that was worked out before anything ran:
    /// the rope is 1.06 times the gap and .15 longer, flax bears 2600 kg at a knot and is 8 % longer when it tears, the deck is 2 wide and weighs 26 kg a block, a post weighs 110 to 190 kg and rubs with half of what stands on it.
    ///
    /// | Case                                   | The two posts                       | The ropes                                   |
    /// | cave too narrow to fall, full deck      | stay                                | as before                                   |
    /// | cave falls, two ropes and no deck       | each by itself: lies 3 lower, or goes over the rim and hangs 17 below the other bank | below 2 %, or the weight of that post: 4 to 8 %. Hold |
    /// | cave falls, soil on the rock, no deck   | the same                            | the same                                    |
    /// | cave falls, full deck                   | 390 kg pull at them, 270 at most hold them: over the rim, hang 17 below the other bank, or lie at the bottom | weight of deck and posts, about 14 %. In the swing 44 to 83 %, so close to tearing that both can be |
    /// | rim of 125 t goes 3 down in one piece   | 3.0 lower, not aside                | about 7 %, hold                             |
    /// | the same, 21 down                       | go to the bottom                    | tight at 4.1, tear between 5.9 and 7.6      |
    ///
    /// The caves need Heavy World. Without it only the rims in one piece are looked at, and that is said.
    /// </summary>
    public sealed partial class BridgeRobotMod
    {
        sealed class Rim
        {
            public string Name; public int Gap; public bool Deck; public BlockPos A, B, Prop; public Somebody Who; public SortedDictionary<string, double> Had; public ISpan S; public Vec3d Was; public Vec3d[] Each;
            public double Kg, Before, Peak, ToreAt = -1, ToreAfter = -1;
            public Vec3d End => (S.LeftPoints[^1] + S.RightPoints[^1]) * .5;
            public double Drop => Was.Y - End.Y;
            /// <summary>Away from the other bank, or towards it when it is less than nothing.</summary>
            public double Aside => End.X - Was.X;
            public double Rope { get { double sum = 0; for (int i = 1; i < S.LeftPoints.Count; i++) sum += S.LeftPoints[i].DistanceTo(S.LeftPoints[i - 1]); return sum; } }
            public bool OnBlock => S.BLeft.Tie == RopeTie.World && S.BRight.Tie == RopeTie.World;
            /// <summary>The bodies that hold the two posts of this bank, when they are on the move.</summary>
            public Guid[] Loose => new[] { S.BLeft, S.BRight }.Where(e => e.Tie == RopeTie.Body).Select(e => e.BodyId).Distinct().ToArray();
            public double Bears => 2 * S.Spec.Cable.Breaks / 9.81;
            /// <summary>What a rigger works out: how much of its strength the rope uses with one end so much lower, from the weight, the gap and how much longer the rope is.</summary>
            public double Sum(double drop)
            {
                double chord = Math.Sqrt(Gap * Gap + drop * drop), sag = Math.Sqrt(.375 * chord * Math.Max(.01, S.Length - chord)) * chord / Gap, level = Kg * Gap / (8 * sag);
                return Math.Sqrt(level * level + Math.Pow(Kg / 2 + level * drop / Gap, 2)) / Bears;
            }
            public override string ToString() => FormattableString.Invariant($"{S.State}, post {Drop:0.00} lower and {Aside:0.00} aside, tied to {(OnBlock ? "blocks" : $"{S.BLeft.Tie} and {S.BRight.Tie}")}, rope {Rope:0.00} of {S.Length:0.00} long, {100 * S.Strain:0.0} % used, {100 * Peak:0} % at most, {100 * Before:0.0} % before");
        }

        void Rock(BlockPos at, int x0, int x1, int y0, int y1, int z0, int z1, string code = "game:rock-shale")
        {
            int id = Id(code); for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) sapi.World.BlockAccessor.SetBlock(id, at.AddCopy(x, y, z));
        }

        Rim Hang(string name, int lane, int gap, bool deck, int number)
        {
            var r = new Rim { Name = name, Gap = gap, Deck = deck, A = A(lane), B = B(lane, gap), Who = Person("robot" + number, number) };
            foreach (var q in new[] { r.A, Two(r.A), r.B, Two(r.B) }) Set("bridgewerks:anchor-east", q); Fill(r.Who, Coil("flax", 40), Stack("game:plank-oak", 48)); r.Had = Has(r.Who); r.S = String(r.Who, lane, gap);
            if (r.S == null) throw new Exception($"{name}: no bridge, told: {r.Who.Last}"); if (deck) Feed(r.Who, r.A, r.S, "game:plank"); return r;
        }

        /// <summary>
        /// A bank with a cave in it, open to the gorge, three high and five deep, with one block of shale over it and one prop in it, below the middle between the two posts. Shale holds a width of six, and the cave is five wide or nine.
        /// It is built from below, so that nothing is ever taken away before the prop is.
        /// </summary>
        BlockPos Cave(int lane, int fromEdge, bool wide, bool soil)
        {
            var o = B(lane, RimGap).AddCopy(-fromEdge, 0, 1); int roof = soil ? -2 : -1, floor = roof - 3, half = wide ? 4 : 2; const string prop = "game:log-placed-oak-ud";
            Rock(o, 0, 8, 1 - Deep, floor - 1, -6, 6); Rock(o, 5, 8, floor, roof - 1, -6, 6); Rock(o, 0, 4, floor, roof - 1, -6, -half - 1); Rock(o, 0, 4, floor, roof - 1, half + 1, 6);
            Rock(o, fromEdge, fromEdge, floor, roof - 1, 0, 0, prop); Rock(o, 0, 8, roof, roof, -6, 6); if (soil) Rock(o, 0, 8, -1, -1, -6, 6, "game:soil-medium-none");
            Rock(A(lane), -1, 1, 1 - Deep, -1, -1, 3, "game:rock-granite"); return o.AddCopy(fromEdge, floor + 1, 0);
        }

        const int RimGap = 16;

        IEnumerable<double> Rims()
        {
            foreach (var w in Ground(14)) yield return w; Blow("still"); bool heavy = sapi.ModLoader.IsModEnabled("heavyworld"); var all = new List<Rim>(); int id = 950001; var rules = sapi.World.Config;
            Rim stays = null, light = null, soil = null, decked = null;
            if (heavy)
            {
                foreach (string rule in new[] { "heavyWorldBuildings", "heavyWorldSlides", "heavyWorldMines" }) rules.SetBool(rule, true);
                var p = Cave(0, 0, false, false); yield return .1; all.Add(stays = Hang("a rim over a narrow cave", 0, RimGap, true, id++)); stays.Prop = p; yield return .1;
                p = Cave(2, 1, true, false); yield return .1; all.Add(light = Hang("a rim that falls, two ropes", 2, RimGap, false, id++)); light.Prop = p; yield return .1;
                p = Cave(4, 1, true, true); yield return .1; all.Add(soil = Hang("a rim with soil that falls, two ropes", 4, RimGap, false, id++)); soil.Prop = p; yield return .1;
                p = Cave(6, 0, true, false); yield return .1; all.Add(decked = Hang("a rim that falls, full deck", 6, RimGap, true, id++)); decked.Prop = p; yield return .1;
            }
            else Say("LEFT OUT the caves: Heavy World is not there");

            // rims in one piece: 45 blocks of granite under the two posts, and a ledge three below one of them
            foreach (int lane in new[] { 8, 10, 12 }) foreach (var at in new[] { A(lane), B(lane, 10) }) Rock(at, -1, 1, at == A(lane) || lane == 12 ? 1 - Deep : -3, -1, -1, 3, "game:rock-granite");
            Rock(B(8, 10), -3, 3, 1 - Deep, -7, -3, 5, "game:rock-granite"); var three = Hang("a rim in one piece, three down", 8, 10, true, id++); var deep = Hang("a rim in one piece, all the way down", 10, 10, true, id++); var firm = Hang("the same rim, firm", 12, 10, true, id++); all.AddRange(new[] { three, deep, firm });
            yield return 6;
            foreach (var r in all) { r.Was = r.End; r.Each = new[] { r.S.LeftPoints[^1].Clone(), r.S.RightPoints[^1].Clone() }; r.Before = r.S.Strain; r.Kg = 2 * r.S.Length * r.S.Spec.Cable.KgPerBlock + r.S.Planks.Count(x => x) * r.S.Length / r.S.Stations * r.S.Spec.SlatKgPerBlock; Say(FormattableString.Invariant($"{r.Name}: {r.Kg:0} kg, {r.S.Planks.Count(x => x)} of {r.S.Stations} bays, by hand {100 * r.Sum(0):0.0} %; {r}")); }
            Check("before anything moves every rope pulls what a rigger works out", all.All(r => r.S.State == SpanState.Intact && Math.Abs(r.Before - r.Sum(0)) < .003 + .2 * r.Sum(0)), $"{string.Join(", ", all.Select(r => FormattableString.Invariant($"{100 * r.Before:0.0} for {100 * r.Sum(0):0.0} %")))}");

            // now they go
            foreach (var r in all) if (r.Prop != null) sapi.World.BlockAccessor.BreakBlock(r.Prop, null);
            var pieces = new Dictionary<Rim, Guid>(); foreach (var r in new[] { three, deep }) { var cells = new List<BlockPos> { r.B, Two(r.B) }; for (int y = 1; y < 4; y++) for (int x = -1; x <= 1; x++) for (int z = -1; z <= 3; z++) cells.Add(r.B.AddCopy(x, -y, z)); pieces[r] = atlas.Assemble("bridgerobot-rim", cells).Id; }
            double massive = atlas.GetBody(pieces[deep]).Mass / 1000; long from = sapi.World.ElapsedMilliseconds; double Since() => (sapi.World.ElapsedMilliseconds - from) / 1000.0; double told = 0; bool set = false;
            // A jolt comes and goes between two looks. So the pull that tore a rope is taken in the step in which it tears, and every end or rope that goes is told with its time.
            void Told(ISpan b, string what) { if (all.Find(r => r.S.Id == b.Id) is { } r) Say(FormattableString.Invariant($"at {Since():0.00} s, {r.Name}: {what}, {100 * b.Strain:0} % of the rope, {b.State}, {r.Drop:0.0} lower")); }
            void Tore(ISpan b) { foreach (var r in all) if (r.S.Id == b.Id) r.Peak = Math.Max(r.Peak, b.Strain); Told(b, "a rope tore"); }
            void Cut(ISpan b, bool right) => Told(b, (right ? "the right" : "the left") + " rope was cut");
            void Off(ISpan b, int k) { var e = new[] { b.ALeft, b.ARight, b.BLeft, b.BRight }[k]; Told(b, $"the {new[] { "left end at A", "right end at A", "left end at B", "right end at B" }[k]} came off, tied to {e?.Tie} {(e?.Cell == null ? "without a block" : $"at {e.Cell}, there now {sapi.World.BlockAccessor.GetBlock(e.Cell).Code}")}"); }
            atlas.SpanBroke += Tore; atlas.SpanCableCut += Cut; atlas.SpanEndCameOff += Off;
            while (Since() < 90)
            {
                yield return .01;
                foreach (var r in all) { if (r.S.State == SpanState.Intact) r.Peak = Math.Max(r.Peak, r.S.Strain); else if (r.ToreAt < 0) (r.ToreAt, r.ToreAfter) = (r.Drop, Since()); }
                if (!set && Since() > 4 && atlas.GetBody(pieces[three]) is { IsSleeping: true } lies) set = atlas.Settle(lies.Id);
                if (Since() > told) { told += 5; foreach (var r in all) if (r != firm && r != stays) Say(FormattableString.Invariant($"after {Since():0} s, {r.Name}: {r}")); }
                if (Since() > 45 && set && (!heavy || light.OnBlock && soil.OnBlock)) break;
            }
            yield return 3; atlas.SpanBroke -= Tore; atlas.SpanCableCut -= Cut; atlas.SpanEndCameOff -= Off;

            bool Holds(Rim r) => r.S.State == SpanState.Intact && atlas.GetSpan(r.S.Id) != null;
            bool Post(Rim r) => r.OnBlock && new[] { r.S.BLeft, r.S.BRight }.All(e => sapi.World.BlockAccessor.GetBlock(e.Cell) is BridgeWerks.BlockAnchor);
            Check(firm.Name + " stays, and its rope pulls the same", Holds(firm) && Post(firm) && Math.Abs(firm.Drop) < .02 && Math.Abs(firm.S.Strain - firm.Before) < .005, $"{firm}");
            Check(three.Name + ": the bridge goes with it and holds", Holds(three) && Math.Abs(three.Drop - 3) < .15 && Math.Abs(three.Aside) < .3 && Math.Abs(three.S.Strain - three.Sum(3)) < .25 * three.Sum(3), $"by hand 3 lower and {100 * three.Sum(3):0.0} %; {three}");
            Check("and it is tied to the posts where those stand now", set && Post(three) && new[] { three.B, Two(three.B) }.All(q => new[] { three.S.BLeft, three.S.BRight }.Any(e => e.Cell.Equals(q.DownCopy(3))) && SpanAt(q.DownCopy(3)) == three.S), $"set down {set}, at {three.S.BLeft.Cell} and {three.S.BRight.Cell} for {three.B.DownCopy(3)} and the one beside it");
            Check(deep.Name + $": the rope tears", deep.S.State != SpanState.Intact && deep.ToreAt is > 5.7 and < 7.6, $"{massive:0} t, by hand tight at 4.1 and torn between 5.9 and 7.6 lower, torn at {deep.ToreAt:0.0}; {deep}");
            if (!heavy) yield break;

            Check(stays.Name + " stays, although its prop is gone", sapi.World.BlockAccessor.GetBlock(stays.Prop).Id == 0 && Holds(stays) && Post(stays) && Math.Abs(stays.Drop) < .02 && Math.Abs(stays.S.Strain - stays.Before) < .005, $"{stays}");
            // Below the other bank hangs what the posts and the deck weigh, straight down and still.
            bool Hangs(Rim r, double swing, out string how)
            {
                var posts = r.Loose.Select(id => atlas.GetBody(id)).Where(b => b != null).ToArray(); double weigh = posts.Sum(b => b.Mass), hung = (r.Kg + weigh) / r.Bears, aside = r.End.X - r.A.X - .5, under = Math.Sqrt(Math.Pow(r.S.Length, 2) - (r.Deck ? 1.74 * 1.74 : 0));
                how = FormattableString.Invariant($"by hand {under:0.0} lower, {(r.Deck ? 1.7 : 0):0.0} beside the other posts and {100 * hung:0.0} %, it is {aside:0.0} beside them, {posts.Length} pieces of {weigh:0} kg and {r.Kg:0} kg of bridge, move with {swing:0.00} m/s");
                return Holds(r) && r.S.BLeft.Tie == RopeTie.Body && r.S.BRight.Tie == RopeTie.Body && posts.Length > 0 && Math.Abs(r.Drop - under) < .8 && aside is > -.6 and < 2.8 && swing < .3 && Math.Abs(r.S.Strain - hung) < .25 * hung;
            }
            var caves = new[] { light, soil, decked }; var fast = caves.ToDictionary(r => r, r => 0.0); var speed = new Dictionary<Guid, double>(); for (int i = 0; i < 50; i++) { yield return .05; foreach (var r in caves) foreach (var b in r.Loose.Select(id => atlas.GetBody(id)).Where(b => b != null)) { double v = b.LinearVelocity.Length(); fast[r] = Math.Max(fast[r], v); speed[b.Id] = Math.Max(speed.GetValueOrDefault(b.Id), v); } }
            // Without a deck each of the two posts goes its own way. It lies in the cave and is a block again, or it went over the rim and hangs by its rope straight below the other bank. Which of the two is the affair of the rock.
            // There is a third way: the rope over the gorge is tight and pulls at a post that is wedged on the floor of the cave. It lies there, but it can never come to rest and be a block again. Then its rope is as long as the way over, or a little longer by the pull, and it stays where it is.
            // What the bridge has to do is known for all three. A loose piece that lies there and never becomes a block again is none of them, and fails. So does a post that was set down with nothing under it.
            // The other bank is a column, and its knots are 1.5 from every side of it. A post is .48 wide, so it hangs 1.74 beside its knot, 2.46 at a corner, and that much less deep. The floor of the cave is 4 below the bank, with soil on the rock 5.
            (bool Lies, bool Hangs, bool Held, double Load, string Text) Look(Rim r, int k)
            {
                var end = k == 0 ? r.S.BLeft : r.S.BRight; var line = k == 0 ? r.S.LeftPoints : r.S.RightPoints; Vec3d from = line[0], at = line[^1]; double lower = r.Each[k].Y - at.Y, aside = at.X - r.Each[k].X, beside = Math.Sqrt(Math.Pow(at.X - from.X, 2) + Math.Pow(at.Z - from.Z, 2));
                var body = end.Tie == RopeTie.Body ? atlas.GetBody(end.BodyId) : null; double load = body == null ? 0 : (body.Mass / (r.S.BLeft.Tie == r.S.BRight.Tie && r.S.BLeft.BodyId == r.S.BRight.BodyId ? 2 : 1) + r.Kg / 2) / (r.Bears / 2);
                var under = end.Tie == RopeTie.World ? sapi.World.BlockAccessor.GetBlock(end.Cell.DownCopy()) : null;
                bool lies = under is { Id: not 0 } && sapi.World.BlockAccessor.GetBlock(end.Cell) is BridgeWerks.BlockAnchor && lower > 1.4 && lower < (r == soil ? 5.4 : 4.6) && Math.Abs(aside) < 4, hangs = body != null && Math.Abs(from.Y - at.Y - Math.Sqrt(r.S.Length * r.S.Length - 1.74 * 1.74)) < .8 && beside is > 1.4 and < 2.8 && speed.GetValueOrDefault(body.Id) < .3;
                double over = from.DistanceTo(at) / r.S.Length; bool held = !hangs && body is { OnGround: true } && lower > 1.4 && lower < (r == soil ? 5.4 : 4.6) && Math.Abs(aside) < 4 && over is > .99 and < 1.06 && speed.GetValueOrDefault(body.Id) < 1;
                return (lies, hangs, held, load, FormattableString.Invariant($"{(lies ? "lies" : hangs ? "hangs" : held ? FormattableString.Invariant($"lies wedged, its rope is tight ({over:0.00} of its length)") : "NEITHER LIES NOR HANGS")}, {lower:0.0} lower and {aside:0.0} aside, {beside:0.0} beside the other bank, tied to {end.Tie}{(body == null ? $" at {end.Cell}, under it {under?.Code}" : $" of {body.Mass:0} kg, {(body.OnGround ? "on the ground" : "in the air")}, {(body.IsSleeping ? "asleep" : "awake")}, {speed.GetValueOrDefault(body.Id):0.00} m/s at most")}"));
            }
            foreach (var r in new[] { light, soil })
            {
                var posts = new[] { Look(r, 0), Look(r, 1) }; double most = posts.Max(q => q.Load); bool both = posts.All(q => q.Lies), wedged = posts.Any(q => q.Held);
                Check(r.Name + ": each post lies three lower or hangs below the other bank, and the ropes hold", Holds(r) && posts.All(q => q.Lies || q.Hangs || q.Held) && (both ? r.S.Strain < .02 : wedged ? r.S.Strain < .3 : Math.Abs(r.S.Strain - most) < .25 * most) && r.Peak < .6, $"{string.Join("; ", posts.Select(q => q.Text))}; by hand {(both ? "below 2" : wedged ? "below 30" : FormattableString.Invariant($"{100 * most:0.0}"))} %; {r}");
                // With both posts on the ground planks go in from there. With one in the air they go in from the other bank.
                var post = both ? r.S.BLeft.Cell : r.A; int laid = Feed(r.Who, post, r.S, "game:plank", 1);
                Check(r.Name + ": it is tied to the posts where those are, and planks go in", SpanAt(post) == r.S && laid == 1 && (both ? r.S.Planks[^1] : r.S.Planks[0]), $"from {(both ? "the posts that came down" : "the other bank")} at {post}, {laid} bay laid, told: {r.Who.Last}");
            }

            // Each of the two posts comes down by itself, and the deck that is left between them holds them together. Whether the ropes hold the swing is close: worked out with a chain it is 44 to 83 % of them, by how heavy the posts are, and the first run had 103.
            // So either they hang there, or the ropes are torn, and then because they were pulled as hard as they bear, and the posts lie at the bottom.
            bool torn = decked.S.State is SpanState.HangingFromA or SpanState.HangingFromB or SpanState.Collapsed; bool hangs = Hangs(decked, fast[decked], out string deckHangs);
            Check(decked.Name + ": the deck pulls both posts off the rim, and they hang below the other bank or tear off", torn ? decked.Peak >= 1 && decked.Drop > 15 : hangs, $"{(torn ? $"torn after {decked.ToreAfter:0.0} s, {decked.ToreAt:0.0} lower, pulled with {100 * decked.Peak:0} % of what the ropes bear" : deckHangs)}; {decked}");

            foreach (var r in new[] { light, soil, decked })
            {
                Hold(r.Who, "nothing"); Click(r.Who, r.A, r.A.ToVec3d().Add(-.5, 0, .5), BridgeAct.AnchorDismantle); yield return .5; var has = Has(r.Who);
                Check(r.Name + ": taken down from the other bank, and everything comes back", atlas.GetSpan(r.S.Id) == null && Same(r.Had, has), $"told: {r.Who.Last}; before {Line(r.Had)}; after {Line(has)}");
            }
        }
    }
}
