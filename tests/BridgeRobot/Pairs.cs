using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using BridgeWerks;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace BridgeRobot
{
    /// <summary>
    /// Both posts of a bank in one piece, joined on the ground or at the top. What it has to do: be set as a whole or not at all, come back exactly once whichever way it goes, and carry the same bridge as four
    /// single posts. Which block belongs where is written down here a second time, from the drawing and not from the code.
    /// </summary>
    public sealed partial class BridgeRobotMod
    {
        static readonly Dictionary<string, (string Part, int Side, int Up)[]> Drawn = new()
        {
            ["doublepost"] = new[] { ("sill", 0, 0), ("left", -1, 0), ("right", 1, 0) },
            ["frame"] = new[] { ("beam", 0, 2), ("left", -1, 0), ("right", 1, 0), ("legleft", -1, 1), ("legright", 1, 1), ("cornerleft", -1, 2), ("cornerright", 1, 2) }
        };
        const double South = 0, East = Math.PI / 2, North = Math.PI, West = -Math.PI / 2;

        IEnumerable<double> Pairs()
        {
            foreach (var w in Ground(14)) yield return w; Blow("still"); int id = 960001; Somebody New(params ItemStack[] what) { var p = Person("robot" + id, id++); Fill(p, what); return p; }
            var ba = sapi.World.BlockAccessor; string Piece(string kind) => $"bridgewerks:{kind}-{Drawn[kind][0].Part}-ns";
            BlockPos Cell(BlockPos middle, bool ns, int side, int up) => middle.AddCopy(ns ? side : 0, up, ns ? 0 : side);
            string Put(Somebody p, string kind, BlockPos middle, double looks)
            {
                p.Body.Pos.Yaw = (float)looks; p.Body.Pos.SetPos(middle.X + .5 - 2 * Math.Sin(looks), middle.Y, middle.Z + .5 - 2 * Math.Cos(looks)); var block = ba.GetBlock(Id(Piece(kind))); string why = "";
                return block.TryPlaceBlock(sapi.World, p.Player, new ItemStack(block), new BlockSelection { Position = middle.Copy(), Face = BlockFacing.UP, HitPosition = new Vec3d(.5, 0, .5) }, ref why) ? "set" : why;
            }
            string There(string kind, BlockPos middle, bool ns)
            {
                var seen = Drawn[kind].Select(d => ba.GetBlock(Cell(middle, ns, d.Side, d.Up))).ToArray(); int right = seen.Zip(Drawn[kind]).Count(x => x.First.Code.Path == $"{kind}-{x.Second.Part}-{(ns ? "ns" : "we")}");
                return right == seen.Length ? "whole" : seen.All(b => b.Id == 0) ? "nothing" : $"{right} of {seen.Length}";
            }
            void Break(Somebody p, BlockPos at) => ba.GetBlock(at).OnBlockBroken(sapi.World, at, p.Player);
            Entity[] Items(BlockPos at) => sapi.World.GetEntitiesAround(at.ToVec3d().Add(.5, .5, .5), 6, 6, e => e is EntityItem { Alive: true });
            string Taken(BlockPos at) { var all = Items(at); string s = string.Join(", ", all.Cast<EntityItem>().GroupBy(e => e.Itemstack.Collectible.Code.ToString()).OrderBy(g => g.Key).Select(g => $"{g.Sum(e => e.Itemstack.StackSize)} {g.Key}")); foreach (var e in all) e.Die(EnumDespawnReason.Removed); return s == "" ? "nothing" : s; }
            void Click(Somebody p, BlockPos at, string with, bool right = false, bool shift = false) { p.Body.Controls.ShiftKey = p.Body.Controls.Sneak = shift; Hold(p, with); p.Body.Pos.SetPos(at.X + .5, oy, at.Z + .5); ba.GetBlock(at).OnBlockInteractStart(sapi.World, p.Player, new BlockSelection { Position = at.Copy(), Face = BlockFacing.UP, HitPosition = new Vec3d(.5, .5, right ? .7 : .3) }); p.Body.Controls.ShiftKey = p.Body.Controls.Sneak = false; }
            BlockPos Between(BlockPos post) => post.AddCopy(0, 0, 1);

            // --- lane 0: set in all four directions, and taken away at each of its parts
            var wrong = new List<string>(); int turn = 0, tried = 0; var hands = New(); var at0 = A(0); Rock(at0, -4, 4, -3, -1, -3, 3, "game:rock-granite");
            foreach (var (kind, parts) in Drawn) foreach (var part in parts)
            {
                double looks = new[] { South, East, North, West }[turn++ % 4]; bool ns = looks is South or North; string put = Put(hands, kind, at0, looks), there = There(kind, at0, ns); if (There(kind, at0, !ns) == "whole") there += ", and the other way round too";
                var one = Cell(at0, ns, part.Side, part.Up); string name = ba.GetBlock(one).GetPlacedBlockName(sapi.World, one); Break(hands, one); yield return .3; string left = There(kind, at0, ns), got = Taken(at0); tried++;
                if (put != "set" || there != "whole" || left != "nothing" || got != "1 " + Piece(kind)) wrong.Add($"{kind} at its {part.Part}: {put}, {there}, then {left}, back: {got} ({name})");
            }
            Check("a piece is set as a whole and comes back once, whichever part is broken", wrong.Count == 0, $"{tried} tries{(wrong.Count == 0 ? "" : ": " + string.Join("; ", wrong))}");

            // --- lane 1: no room, no ground, no right
            wrong.Clear(); var at1 = A(1); Rock(at1, -4, 4, -3, -1, -3, 3, "game:rock-granite"); int stone = Id("game:rock-granite");
            string Refused(string kind, double looks, string want) { string why = Put(hands, kind, at1, looks), there = There(kind, at1, looks is South or North); if (why != want || there == "whole") wrong.Add($"{kind}: {why} instead of {want}, {there}"); return why; }
            ba.SetBlock(stone, at1.AddCopy(0, 1, 1)); Refused("frame", East, "notreplaceable"); if (Put(hands, "doublepost", at1, East) != "set") wrong.Add("a double post fits below that stone"); else Break(hands, at1); ba.SetBlock(0, at1.AddCopy(0, 1, 1));
            void Hole(int z, bool dig) => ba.SetBlock(dig ? 0 : stone, at1.AddCopy(0, -1, z));
            foreach (string kind in Drawn.Keys)
            {
                // Looking east, the left hand is to the north, where z is smaller. Looking west it is to the south.
                Hole(-1, true); Refused(kind, East, "bridgewerks-ground-left"); Refused(kind, West, "bridgewerks-ground-right"); Hole(1, true); Refused(kind, East, "bridgewerks-ground-both"); Hole(-1, false); Refused(kind, East, "bridgewerks-ground-right"); Refused(kind, West, "bridgewerks-ground-left"); Hole(1, false);
                // The middle one may hang over a hole: nothing stands on it.
                Hole(0, true); string over = Put(hands, kind, at1, East); if (over != "set") wrong.Add($"{kind} over a hole between its posts: {over}"); else Break(hands, at1.AddCopy(0, 0, 1)); Hole(0, false);
            }
            yield return .3; Taken(at1); var strange = A(8); Rock(strange, -4, 4, -3, -1, -3, 3, "game:rock-granite"); Claim("neighbour", strange.AddCopy(-2, -4, 1), strange.AddCopy(2, 6, 2));
            foreach (string kind in Drawn.Keys) { string why = Put(hands, kind, strange, East), there = There(kind, strange, false); if (why != "claimed" || there != "nothing") wrong.Add($"{kind} with one post on land of somebody else: {why}, {there}"); }
            Check("it is not set without room, without ground under both posts, or half on land of somebody else", wrong.Count == 0, $"{(wrong.Count == 0 ? "nothing was left standing" : string.Join("; ", wrong))}");

            // --- lane 0 again: a piece that has lost a part
            Put(hands, "doublepost", at0, East); ba.SetBlock(0, at0); Break(hands, at0.AddCopy(0, 0, -1)); yield return .3; string half = Taken(at0) + $", {There("doublepost", at0, false)}";
            Put(hands, "frame", at0, East); ba.SetBlock(0, at0.AddCopy(0, 0, -1)); Break(hands, at0.AddCopy(0, 2, 0)); yield return .3; string legless = Taken(at0) + $", {There("frame", at0, false)}";
            Check("of a piece that has lost a part only the posts come back, as single ones", half == "2 bridgewerks:anchor-north, nothing" && legless == "1 bridgewerks:anchor-north, nothing", $"without its sill: {half}; without one post: {legless}");

            // --- lanes 2 to 5: the same bridge on four single posts and on every pairing, strung and decked by a click on what joins the posts
            const int gap = 12; var hung = new List<(string What, ISpan S, Somebody P, SortedDictionary<string, double> Had, int Lane)>(); wrong.Clear();
            foreach (var (lane, near, far) in new[] { (2, "", ""), (3, "frame", "doublepost"), (4, "doublepost", "doublepost"), (5, "frame", "frame") })
            {
                var p = New(Coil("flax", 30), Stack("game:plank-oak", 64)); var had = Has(p); ISpan s;
                if (near == "") { Posts(lane, gap); s = String(p, lane, gap); if (s != null) Feed(p, A(lane), s, "game:plank"); }
                else
                {
                    foreach (var q in new[] { A(lane), B(lane, gap) }) Rock(q, -1, 1, -3, -1, -1, 3, "game:rock-granite"); BlockPos Join(BlockPos post, string kind) => Between(post).AddCopy(0, kind == "frame" ? 2 : 0, 0);
                    string one = Put(p, near, Between(A(lane)), East), two = Put(p, far, Between(B(lane, gap)), West); Click(p, Join(A(lane), near), "ropewerks:coil"); Click(p, Join(B(lane, gap), far), "ropewerks:coil"); s = SpanAt(A(lane));
                    if (s == null) wrong.Add($"{near} and {far}: {one}, {two}, no bridge, told: {string.Join(" | ", p.Told)}"); else for (int k = 0; k < 40 && s.Planks.Contains(false); k++) Click(p, Join(A(lane), near), "game:plank");
                    if (s != null && !new[] { A(lane), Two(A(lane)), B(lane, gap), Two(B(lane, gap)) }.All(q => new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Any(e => q.Equals(e.Cell)))) wrong.Add($"{near} and {far}: not tied to its four posts");
                }
                hung.Add((near == "" ? "four single posts" : $"{near} and {far}", s, p, had, lane));
            }
            yield return 5; var like = hung[0].S; double Limit(ISpan s) => Rigger.Limit(s, SpanMeta.Unpack(s.Note)); double bears = like == null ? 0 : Limit(like);
            foreach (var h in hung) if (h.S != null) { h.Had["bears"] = Limit(h.S); h.Had["empty"] = h.S.Strain; }
            bool Alike(ISpan s, double kg, double empty) => s.State == SpanState.Intact && s.Planks.All(x => x) && Math.Abs(s.Length - like.Length) < .01 && Math.Abs(s.Spec.Width - like.Spec.Width) < .01 && Math.Abs(kg / bears - 1) < .02 && Math.Abs(empty - like.Strain) < .05 * like.Strain;
            Check("every pairing makes the same bridge as four single posts", wrong.Count == 0 && like != null && hung.All(h => h.S != null && Alike(h.S, h.Had["bears"], h.Had["empty"])), $"{string.Join("; ", hung.Select(h => h.S == null ? h.What + ": none" : FormattableString.Invariant($"{h.What}: {h.S.Spec.Width:0.0} wide, {h.S.Length:0.0} a side, bears {h.Had["bears"]:0} kg, {100 * h.Had["empty"]:0.0} % used")))}{(wrong.Count == 0 ? "" : "; " + string.Join("; ", wrong))}");
            if (like == null || hung.Any(h => h.S == null)) yield break; var kept = hung.Select(h => (Kg: h.Had["bears"], Empty: h.Had["empty"])).ToArray(); foreach (var h in hung) { h.Had.Remove("bears"); h.Had.Remove("empty"); }
            var on = hung.Select(h => Load(h.S, bears * .1)).ToArray(); for (int i = 0; i <= 80; i++) { foreach (var e in on) e.Properties.Weight = (float)(bears * (.1 + .01 * i)); yield return .1; } yield return 2;
            Check("with nine tenths of what four posts bear on it, each of them holds and pulls the same", hung.All(h => h.S.State == SpanState.Intact && Math.Abs(h.S.Strain / like.Strain - 1) < .05), $"{bears * .9:0} kg: {string.Join("; ", hung.Select(h => FormattableString.Invariant($"{h.What} {h.S.State}, {100 * h.S.Strain:0.0} %")))}"); foreach (var e in on) Unload(e); yield return 3;

            // --- lane 3: the frame is broken at a leg while the bridge hangs on it, as two single posts are taken away beside it
            { var (_, s, p, had, lane) = hung[1]; var (_, plain, other, before, row) = hung[0]; Break(hands, A(lane).AddCopy(0, 1, 0)); yield return .3; string back = Taken(A(lane)); foreach (var q in new[] { A(row), Two(A(row)) }) Break(hands, q); yield return 4; Taken(A(row)); var (now, then) = (s.State, plain.State);
              Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(B(lane, gap))); yield return .5; double lies = Lying(B(lane, gap), "ropewerks:coil") + Lying(B(lane, gap), "game:plank"); var has = Has(p);
              Check("a frame that is broken under a bridge lets go at both posts, and all of it comes back once", now == then && now is SpanState.HangingFromB or SpanState.Collapsed && back == "1 " + Piece("frame") && atlas.GetSpan(s.Id) == null && Same(had, has), $"{now}, with single posts {then}; back: {back}; before {Line(had)}; after {Line(has)}{(lies > 0 ? $", {lies:0.0} on the ground" : "")}"); }

            // --- lane 6: a saddle on the middle of the beam of two frames
            { foreach (var q in new[] { A(6), B(6, 20) }) { Rock(q, -1, 1, -3, -1, -1, 3, "game:rock-granite"); Put(hands, "frame", Between(q), East); Set("bridgewerks:saddle-east", Between(q).AddCopy(0, 3, 0)); }
              var p = New(Coil("flax", 50), Stack("game:plank-oak", 64)); Click(p, Between(A(6)).AddCopy(0, 2, 0), "ropewerks:coil"); Click(p, Between(B(6, 20)).AddCopy(0, 2, 0), "ropewerks:coil"); var s = SpanAt(A(6)); if (s != null) Feed(p, A(6), s, "game:plank"); yield return 6;
              Check("one saddle on the beam of each frame makes a suspension bridge, and both legs bear it", s is { State: SpanState.Intact, Spec: { Style: SpanStyle.Suspension } } && Rigger.Slung(s) == (true, true) && s.TowerUse.All(u => u is > 0 and < .8), $"{(s == null ? "no bridge, told: " + p.Last : FormattableString.Invariant($"{s.Spec.Style}, {s.State}, both cables hold: {Rigger.Slung(s) == (true, true)}, towers used {string.Join(", ", s.TowerUse.Select(u => $"{100 * u:0}"))} %"))}"); }

            // --- lane 7: two double posts side by side on each bank. The posts of one piece belong together, also when a strange one stands as near
            { foreach (var q in new[] { A(7), B(7, 10) }) { Rock(q, -1, 1, -3, -1, -1, 7, "game:rock-granite"); Put(hands, "doublepost", Between(q), East); Put(hands, "doublepost", Between(q).AddCopy(0, 0, 4), East); }
              var p = New(Coil("flax", 30)); var a = A(7).AddCopy(0, 0, 4); var b = B(7, 10).AddCopy(0, 0, 4); Coils(p, a); Coils(p, b); var s = SpanAt(a); var ends = s == null ? Array.Empty<int>() : new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Select(e => e.Cell.Z - A(7).Z).OrderBy(z => z).ToArray();
              Check("the posts of one piece belong together", ends.SequenceEqual(new[] { 4, 4, 6, 6 }), $"{(s == null ? "no bridge, told: " + p.Last : "tied at " + string.Join(", ", ends))}"); }

            // --- lane 9: one half of a piece stands on land of somebody else, who set it across the edge. A stranger gets what stands outside, and the owner the rest
            { var at9 = A(9); Rock(at9, -4, 4, -3, -1, -3, 3, "game:rock-granite"); Claim("neighbour", at9.AddCopy(-2, -4, 1), at9.AddCopy(2, 6, 2)); var owner = Person("neighbour", id++);
              foreach (string kind in Drawn.Keys)
              {
                  string set = Put(owner, kind, at9, East); Break(hands, at9.AddCopy(0, 0, -1)); yield return .3; string first = Taken(at9); bool stands = Drawn[kind].All(d => (ba.GetBlock(Cell(at9, false, d.Side, d.Up)).Id != 0) == (d.Side == 1)) && ba.GetBlock(at9.AddCopy(0, 0, 1)) is BlockAnchor;
                  Break(owner, at9.AddCopy(0, 0, 1)); yield return .3; string second = Taken(at9), left = There(kind, at9, false);
                  Check($"a stranger takes down only what stands outside the land of somebody else: {kind}", set == "set" && stands && first == "1 bridgewerks:anchor-north" && second == first && left == "nothing", $"{set}; the stranger gets {first}, the half inside {(stands ? "stands" : "does not stand alone")}; the owner gets {second}, {left} is left");
              } }

            // --- lane 10: one reinforced leg holds the whole frame, wherever it is hit, and also against powder
            { var at10 = A(10); Rock(at10, -4, 4, -3, -1, -3, 3, "game:rock-granite"); var iron = sapi.ModLoader.GetModSystem<ModSystemBlockReinforcement>(); var leg = at10.AddCopy(0, 1, -1); int Left() => iron.GetReinforcment(leg)?.Strength ?? 0; Put(hands, "frame", at10, East); bool strong = iron.StrengthenBlock(leg, hands.Player, 5);
              var held = new List<string>(); void Hit(string what, Action blow) { blow(); held.Add($"{what} {Left()} {There("frame", at10, false)}"); }
              void Blast(BlockPos q) { ba.GetBlock(q).OnBlockExploded(sapi.World, q, q, EnumBlastType.RockBlast, null); sapi.World.BulkBlockAccessor.Commit(); }
              Hit("at the leg", () => Break(hands, leg)); Hit("at the beam", () => Break(hands, at10.AddCopy(0, 2, 0))); Hit("by powder", () => Blast(at10.AddCopy(0, 0, 1))); Hit("at the other post", () => Break(hands, at10.AddCopy(0, 0, 1))); yield return .3; string none = Taken(at10); Break(hands, at10.AddCopy(0, 0, 1)); yield return .3; string got = Taken(at10), rest = There("frame", at10, false);
              Check("one reinforced part holds the whole piece", strong && held.SequenceEqual(new[] { "at the leg 4 whole", "at the beam 3 whole", "by powder 1 whole", "at the other post 0 whole" }) && none == "nothing" && got == "1 " + Piece("frame") && rest == "nothing", $"{(strong ? "" : "not reinforced; ")}{string.Join(", ", held)}; dropped {none}; then broken: {rest} is left, back: {got}");
              // On ground of its own, so that nothing that went wrong before counts here.
              var bare = at10.AddCopy(24, 0, 0); Rock(bare, -4, 4, -3, -1, -3, 3, "game:rock-granite"); string stood = Put(hands, "frame", bare, East) + ", " + There("frame", bare, false); Blast(bare.AddCopy(0, 1, 1)); yield return .3; string gone = There("frame", bare, false), blown = Taken(bare); Check("powder takes all of it", stood == "set, whole" && gone == "nothing" && blown == "nothing", $"{stood}; after that {gone} is left, back: {blown}"); }

            // --- lane 11: two ropes tied by hand, with Shift, at the beam of a frame and at the sill of a double post. The first piece of deck makes them a bridge
            { foreach (var q in new[] { A(11), B(11, 10) }) Rock(q, -1, 1, -3, -1, -1, 3, "game:rock-granite"); var p = New(Coil("flax", 12), Coil("flax", 12), Stack("game:plank-oak", 40)); Put(p, "frame", Between(A(11)), East); Put(p, "doublepost", Between(B(11, 10)), East); var beam = Between(A(11)).AddCopy(0, 2, 0); var sill = Between(B(11, 10));
              // With Shift the game never asks the block. So the first end goes by the message that the click sends, and the other end by the block.
              foreach (bool right in new[] { false, true }) { Hold(p, "ropewerks:coil"); this.Click(p, right ? Two(A(11)) : A(11), beam.ToVec3d().Add(-1, -2, .5), BridgeAct.AnchorTie); Click(p, sill, "ropewerks:coil", right); } int ropes = Loose(A(11), B(11, 10)).Length + Loose(Two(A(11)), Two(B(11, 10))).Length; bool early = SpanAt(A(11)) != null; Click(p, beam, "game:plank"); var s = SpanAt(A(11));
              Check("ropes tied by hand at the beam and at the sill are ropes of the bridge", ropes == 2 && !early && s is { State: SpanState.Intact, Spec: { Width: > 1.9 } } && s.Planks.Any(x => x), $"{ropes} ropes from post to post; {(s == null ? "no bridge, told: " + string.Join(" | ", p.Told) : $"a bridge {s.Spec.Width:0.0} wide with {s.Planks.Count(x => x)} planks")}"); }

            // --- beside lane 11: behind a grapnel that holds nowhere yet the button hauls. The beam leaves that click to the coil
            { var q = A(11).AddCopy(24, 0, 0); Rock(q, -1, 1, -3, -1, -1, 3, "game:rock-granite"); var p = New(Coil("flax", 12)); Put(p, "frame", Between(q), East); var beam = Between(q).AddCopy(0, 2, 0); Hold(p, "ropewerks:coil"); this.Click(p, q, beam.ToVec3d().Add(-1, -2, .5), BridgeAct.AnchorTie);
              var rope = atlas.Ropes.FirstOrDefault(r => r.A.Cell?.Equals(q) == true); bool tied = rope is { B.Tie: RopeTie.Hand } && Math.Abs(rope.A.At.Y - q.InternalY - .78) < .15; bool taken = true, free = false;
              if (rope != null) { atlas.TieRope(rope.Id, false, RopeEnd.Loose()); rope.Note = RopeWerks.HookOps.AddToken(rope.Note, "grapnelA"); p.Body.Pos.SetPos(beam.X - .5, oy, beam.Z + .5); taken = ba.GetBlock(beam).OnBlockInteractStart(sapi.World, p.Player, new BlockSelection { Position = beam, Face = BlockFacing.WEST, HitPosition = new Vec3d(0, .9, .3) }); free = atlas.GetRope(rope.Id) is { B.Tie: RopeTie.Hand }; atlas.RemoveRope(rope.Id); }
              Check("behind a grapnel in the air the beam takes no rope", tied && !taken && free, $"{(tied ? "tied to the top of the post with Shift" : "not tied with Shift")}; {(taken ? "the beam took the click" : "the click is for the coil")}, its end is {(free ? "still in the hand" : "gone from the hand")}"); }

            // --- lane 12: turned as a ship is when it is put down, a piece is still one
            { var at12 = A(12); Rock(at12, -4, 4, -3, -1, -3, 3, "game:rock-granite"); wrong.Clear();
              foreach (string kind in Drawn.Keys) foreach (bool ns in new[] { true, false }) foreach (int angle in new[] { 90, 180, 270 })
              {
                  foreach (var d in Drawn[kind]) { var (x, z) = ns ? (d.Side, 0) : (0, d.Side); for (int k = 0; k < angle / 90; k++) (x, z) = (-z, x); ba.SetBlock(sapi.World.GetBlock(ba.GetBlock(Id($"bridgewerks:{kind}-{d.Part}-{(ns ? "ns" : "we")}")).GetRotatedBlockCode(angle)).Id, at12.AddCopy(x, d.Up, z)); }
                  bool now = angle == 180 ? ns : !ns; string there = There(kind, at12, now); Break(hands, at12.AddCopy(now ? 1 : 0, 0, now ? 0 : 1)); yield return .3; string got = Taken(at12), left = There(kind, at12, now); if (there != "whole" || got != "1 " + Piece(kind) || left != "nothing") wrong.Add($"{kind} {(ns ? "ns" : "we")} by {angle}: {there}, back: {got}, left: {left}");
              }
              Check("a piece that was turned with its ship is still one piece", wrong.Count == 0, $"{(wrong.Count == 0 ? "12 turns" : string.Join("; ", wrong))}"); }

            // --- lane 13: a real load, a piece on a deck of planks, that lies crooked and is laid down by Atlas Core. That turns it to the nearest right angle, and only then its blocks are asked what they are now
            { var at13 = A(13); Rock(at13, -4, 4, -3, -1, -3, 3, "game:rock-granite"); wrong.Clear(); var foot = at13.UpCopy(); int done = 0;
              foreach (var (kind, ns, angle) in new[] { ("doublepost", true, 90), ("doublepost", false, 270), ("frame", true, 180), ("frame", false, 90) })
              {
                  var cells = new List<BlockPos>(); for (int x = -1; x < 2; x++) for (int z = -1; z < 2; z++) { Set("game:planks-oak-ud", at13.AddCopy(x, 0, z)); cells.Add(at13.AddCopy(x, 0, z)); }
                  string set = Put(hands, kind, foot, ns ? South : East); cells.AddRange(Drawn[kind].Select(d => Cell(foot, ns, d.Side, d.Up))); cells.RemoveAll(q => q.Equals(foot)); cells.Insert(0, foot.Copy()); if (ba.GetBlock(foot).Id == 0) cells.RemoveAt(0);
                  var load = atlas.Assemble($"bridgerobot-load{done++}", cells, new Dictionary<string, string> { ["atlasLoose"] = "1" }); if (load == null) { wrong.Add($"{kind} by {angle}: {set}, no body"); continue; }
                  double crooked = -(angle + 7) * Math.PI / 360; load.SetPose(load.Position.AddCopy(0, .05, 0), new AtlasQuatD(0, Math.Sin(crooked), 0, Math.Cos(crooked))); load.Wake(); double waited = 0; while (atlas.GetBody(load.Id) != null && waited < 8) { waited += .25; yield return .25; }
                  bool lies = atlas.GetBody(load.Id) == null, now = angle == 180 ? ns : !ns; string there = There(kind, foot, now); Break(hands, Cell(foot, now, 1, 0)); yield return .3; string got = Taken(foot), left = There(kind, foot, now);
                  if (set != "set" || !lies || there != "whole" || got != "1 " + Piece(kind) || left != "nothing") wrong.Add($"{kind} {(ns ? "ns" : "we")} by {angle}: {set}, {(lies ? $"laid down after {waited:0.0} seconds" : "still a body after eight seconds")}, {there}, back: {got}, left: {left}");
                  if (!lies) atlas.RemoveBody(load.Id); foreach (int y in new[] { 0, 1, 2, 3 }) for (int x = -2; x < 3; x++) for (int z = -2; z < 3; z++) ba.SetBlock(0, at13.AddCopy(x, y, z)); Taken(foot);
              }
              Check("a load with a piece on it that is laid down turned still has one piece", wrong.Count == 0, $"{(wrong.Count == 0 ? $"{done} loads" : string.Join("; ", wrong))}"); }

            foreach (string kind in Drawn.Keys)
            {
                var made = sapi.World.GridRecipes.Where(r => r.Output?.Code?.ToString() == Piece(kind)).ToList(); var needs = made.Select(r => string.Join(", ", (r.ResolvedIngredients ?? Array.Empty<CraftingRecipeIngredient>()).Where(g => g?.Code != null).GroupBy(g => g.Code.Path.Split('-')[0]).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}"))).Distinct().ToList();
                Check($"a {kind} is made from two posts, a log and two ropes", made.Count > 0 && needs.All(n => n.Contains("2 anchor") && n.Contains("1 log") && n.Contains("2 rope")), $"{made.Count} recipes: {string.Join("; ", needs.Take(3))}");
            }
        }
    }
}
