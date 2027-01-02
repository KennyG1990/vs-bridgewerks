using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using RopeWerks;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;

namespace BridgeWerks
{
    /// <summary>Client side: quad-atlas batched 3D slat/masonry/grate, cable, painted stiffening truss, cable clamp, backstay, and glowing deck-lantern renderer (with shadow maps & live catenary preview) plus slat/lantern aiming & input priority.</summary>
    public sealed class BridgeView : ModSystem, IRenderer
    {
        sealed class MeshSlot
        {
            public MeshRef Mesh;
            public int RoomV, RoomI;
            public int AtlasTexId;
            public void Drop() { Mesh?.Dispose(); Mesh = null; }
        }

        sealed class Track
        {
            /// <summary>The deck, one mesh for each page of the block atlas its materials are on.</summary>
            public readonly Dictionary<int, MeshSlot> Deck = new();
            public readonly MeshSlot Rope = new();
            public readonly MeshSlot Metal = new();
            public readonly MeshSlot Glow = new();
            public Vec3d Origin = new();
            public Vec4f Light = new(1, 1, 1, 1);
            public double LitAt = -9, LookAt;
            /// <summary>Within sight. One that is not is looked at twice a second, for every question about the shape of a bridge makes a new list of points.</summary>
            public bool Near;
            public long Sig;
            public bool HasAny => Deck.Values.Any(d => d.Mesh != null) || Rope.Mesh != null || Metal.Mesh != null || Glow.Mesh != null;
            public void Drop() { foreach (var d in Deck.Values) d.Drop(); Rope.Drop(); Metal.Drop(); Glow.Drop(); }
        }

        ICoreClientAPI capi;
        IAtlasPhysicsApi atlas;
        IClientNetworkChannel net;
        BridgeHint hint;
        readonly Dictionary<Guid, Track> tracks = new();
        readonly Dictionary<string, TextureAtlasPosition> skins = new();
        readonly Dictionary<int, MeshData> deckBufs = new();
        MeshData DeckOn(int atlas) => deckBufs.TryGetValue(atlas, out var m) ? m : deckBufs[atlas] = new(8192, 12288, false, true, true, true);
        readonly MeshData ropeBuf = new(16384, 24576, false, true, true, true);
        readonly MeshData metalBuf = new(16384, 24576, false, true, true, true);
        readonly MeshData glowBuf = new(2048, 3072, false, true, true, true);
        readonly float[] model = Mat4f.Create(), mvp = Mat4f.Create();

        // Live preview state while walking from Anchor A -> Anchor B
        BridgePreviewPacket preview;
        readonly Track previewTrack = new();

        // Aimed slat state
        ISpan aimedSpan;
        int aimedSlat = -1;
        bool aimedHasLantern;

        public double RenderOrder => 0.465;
        public int RenderRange => 512;

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;
        // Subscribe before RopeWerks RopeTouch (0.6) so Bridge Anchor Post and Ctrl+RMB dismantle clicks are never stolen by single-cable CoilUp.
        public override double ExecuteOrder() => 0.55;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (atlas == null) return;
            net = api.Network.GetChannel(BridgeSystem.ChannelName);
            net.SetMessageHandler<BridgePreviewPacket>(p => { preview = p?.Active == true ? p : null; outlook = default; if (preview == null) previewTrack.Drop(); });

            foreach (var s in new[] { EnumRenderStage.Opaque, EnumRenderStage.ShadowFar, EnumRenderStage.ShadowNear })
                api.Event.RegisterRenderer(this, s, "bridgewerks-spans");
            api.Event.MouseDown += OnMouseDown;
            api.Event.RegisterGameTickListener(TickAim, 40);
            api.Event.LevelFinalize += () => hint = new BridgeHint(capi);
        }

        // ------------------------------------------------------------ Client Aiming & Piece-by-Piece / Lantern / Anchor Priority

        void TickAim(float dt)
        {
            if (capi?.World?.Player?.Entity is not { } me || atlas == null || hint == null) return;
            (aimedSpan, aimedSlat, aimedHasLantern) = (null, -1, false);

            // With the rope in tow, but only while its owner has the coil or a post in hand. They may eat something on the way.
            if (preview != null && capi.World.Player.InventoryManager.ActiveHotbarSlot?.Itemstack is { } inHand && (inHand.Collectible is ItemCoil || PostPair.Carried(inHand)))
            {
                var pA = new Vec3d(preview.Ax, preview.Ay, preview.Az);
                var pB = PreviewTarget(me);
                double chord = pA.DistanceTo(pB);
                double needOne = Math.Round(chord * 1.06 + 0.15, 1);
                double needTwin = Math.Round(needOne * 2.0, 1);
                hint.Say(Lang.Get("bridgewerks:hint-preview", chord.ToString("0.#"), needOne.ToString("0.#"), needTwin.ToString("0.#")) + "\n" + (Mending(inHand, pB) ?? Outlook(pA, pB)));
                return;
            }

            var slot = capi.World.Player.InventoryManager?.ActiveHotbarSlot;
            var stack = slot?.Itemstack;
            bool holdsDeck = DeckMaterial.TryMatch(stack, out _);
            bool holdsAxe = stack?.Collectible?.GetTool(slot) == EnumTool.Axe;
            bool holdsLantern = DeckMaterial.IsLantern(stack);
            bool emptyHand = stack == null;
            if (!holdsDeck && !holdsAxe && !holdsLantern && !emptyHand) { hint.Say(""); return; }

            var eye = me.Pos.XYZ.AddCopy(me.LocalEyePos.X, me.LocalEyePos.Y, me.LocalEyePos.Z);
            var view = me.Pos.GetViewVector();
            var look = new Vec3d(view.X, view.Y, view.Z);
            double reach = Math.Min(BridgeSystem.Reach, capi.World.Player.WorldData.PickingRange);
            double bestAway = reach;

            foreach (var sp in atlas.Spans)
            {
                if (sp.Spec.Style == SpanStyle.VBridge || !BridgeSystem.Ours(sp)) continue;
                if (!sp.Nearest(eye, look, bestAway, out int slat, out _, out double away)) continue;

                var meta = SpanMeta.Unpack(sp.Note);
                bool hasLant = meta.Lanterns != null && meta.Lanterns.Contains(slat);

                if (holdsDeck && sp.Planks[slat]) continue;
                if (holdsAxe && !sp.Planks[slat]) continue;
                if (holdsLantern && !sp.Planks[slat] && !hasLant) continue;
                if (emptyHand && !hasLant) continue;

                bestAway = away;
                aimedSpan = sp;
                aimedSlat = slat;
                aimedHasLantern = hasLant;
            }

            if (aimedSpan != null && aimedSlat >= 0)
            {
                if (holdsDeck) hint.Say(Lang.Get("bridgewerks:hint-slat-place"));
                else if (holdsAxe) hint.Say(Lang.Get("bridgewerks:hint-slat-pry"));
                else if (holdsLantern || emptyHand) hint.Say(Lang.Get(aimedHasLantern ? "bridgewerks:hint-lantern-take" : "bridgewerks:hint-lantern-hang"));
            }
            else hint.Say("");
        }

        /// <summary>What to say when a bridge at the first post has lost a rope, or nothing when somebody looks at a post of another bank.</summary>
        string Mending(ItemStack inHand, Vec3d target)
        {
            if (preview.Mends <= 0 || PostPair.PostOf(capi.World.BlockAccessor, capi.World.Player.CurrentBlockSelection) != null
                && new Vec3d(preview.Mx, preview.My, preview.Mz).DistanceTo(target) > 4.5 && new Vec3d(preview.Ax, preview.Ay, preview.Az).DistanceTo(target) > 4.5) return null;
            bool same = inHand.Collectible is not ItemCoil coil || coil.Code.ToString() == preview.MendsKind && ItemCoil.StrandsOf(inHand) == preview.MendsStrands && ItemCoil.IsSpliced(inHand) == preview.MendsSpliced;
            return same || capi.World.GetItem(new AssetLocation(preview.MendsKind ?? "")) is not ItemCoil was ? Lang.Get("bridgewerks:hint-mend", preview.Mends.ToString("0.#"))
                : Lang.Get("bridgewerks:hint-mend-other", was.GetHeldItemName(was.Roll(preview.Mends, preview.MendsStrands, preview.MendsSpliced)));
        }

        (double Across, double Rise, BlockPos Post, string Says, long At) outlook;
        /// <summary>What the bridge would bear with this rope and a deck of planks, before any rope is spent on it.</summary>
        string Outlook(Vec3d a, Vec3d b)
        {
            double across = Math.Round(Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z)) * 2) / 2, rise = Math.Round((b.Y - a.Y) * 2) / 2;
            if (preview.Breaks <= 0 || across < 2) return "";
            var post = PostPair.PostOf(capi.World.BlockAccessor, capi.World.Player.CurrentBlockSelection);
            if (outlook.Says != null && outlook.Across == across && outlook.Rise == rise && Equals(outlook.Post, post) && capi.ElapsedMilliseconds - outlook.At < 500) return outlook.Says;

            // With a saddle over both banks it will be a suspension bridge, and that is as strong as its towers are tall. On the way over, the other tower is taken to be like this one.
            double main = 0, towerRise = 0; string says = "hint-outlook";
            var from = new BlockPos((int)Math.Floor(a.X), (int)Math.Floor(a.Y), (int)Math.Floor(a.Z), 0); var ba = capi.World.BlockAccessor;
            // A deck needs two posts on each bank. Where one is missing, that is what counts now.
            var fromTwo = BridgeSystem.SecondPost(ba, from, post); var postTwo = post == null ? null : BridgeSystem.SecondPost(ba, post, from, p => !p.Equals(fromTwo));
            bool fromPair = preview.Pair || fromTwo != null, postPair = post == null || postTwo != null, pairs = fromTwo != null && postPair;
            if (!fromPair || !postPair) { outlook = (across, rise, post?.Copy(), Lang.Get("bridgewerks:" + (fromTwo == null && !postPair && BridgeSystem.OneBank(from, post) ? "same-bank" : postPair ? "second-post-there" : fromPair ? "second-post-here" : "second-post-both")), capi.ElapsedMilliseconds); return outlook.Says; }
            if (pairs && post != null && BridgeSystem.WiderThanLong(post.dimension == 0 ? from.DistanceTo(post) : a.DistanceTo(b), from, fromTwo, post, postTwo)) { outlook = (across, rise, post.Copy(), Lang.Get("bridgewerks:wider-than-long"), capi.ElapsedMilliseconds); return outlook.Says; }
            double width = preview.Pair || fromTwo == null ? preview.Width : from.DistanceTo(fromTwo);
            // Over two posts both saddles count, and the lower one decides.
            if (TowerOver(from, pairs ? fromTwo : null) is { } here && (post == null ? here : TowerOver(post, pairs ? postTwo : null)) is { } there)
            {
                (main, towerRise) = (Rigger.MainSag(across, here, there), post == null ? 0 : rise + there - here);
                says = post == null ? "hint-outlook-towers" : "hint-outlook-main";
            }
            // Where the posts stand back from the edge the ropes are strung a little flatter, and then they bear less. That is what is said here, so nobody is promised too much.
            double chord = Math.Sqrt(across * across + rise * rise), length = main > 0 ? chord * 1.015 + .15 : chord + (chord * .06 + .15) * BridgeSystem.Flattest;
            double kg = Rigger.Bears(new Rigger.Hung(across, rise, length, 2, length * (18 * width / 1.4 + 2 * preview.KgPerBlock), preview.Breaks, preview.Stretch), main, towerRise);
            if (pairs && post != null && Rigger.Askew(from.ToVec3d(), fromTwo.ToVec3d(), post.ToVec3d(), postTwo.ToVec3d()) && Rigger.Askew(from.ToVec3d(), fromTwo.ToVec3d(), postTwo.ToVec3d(), post.ToVec3d())) says = "hint-outlook-askew";
            outlook = (across, rise, post?.Copy(), kg < 10 ? Lang.Get("bridgewerks:hint-outlook-none") : Lang.Get("bridgewerks:" + says, AnchorEntity.Kilos(Math.Floor(kg / 10) * 10), AnchorEntity.Kilos(Math.Floor(Rigger.Moving(kg, main > 0) / 10) * 10)), capi.ElapsedMilliseconds);
            return outlook.Says;
        }

        /// <summary>How high the saddle over a post holds the main cable over the knots of the deck. Where a bank has two posts, the lower one of their saddles. Nothing when one of them has none.</summary>
        double? TowerOver(BlockPos post, BlockPos beside)
        {
            var ba = capi.World.BlockAccessor; double? One(BlockPos p) => BridgeSystem.SaddleOver(ba, p) is { } at && ba.GetBlock(at) is BlockSaddle s ? at.Y + s.CableSeatY - p.Y - BridgeSystem.LowY : null;
            var first = One(post); return beside == null || first == null ? first : One(beside) is { } second ? Math.Min(first.Value, second) : null;
        }

        /// <summary>
        /// The bridge the crosshair is on, or no bridge when it is on another rope, together with the rope and whether it is on a knot.
        /// Nothing behind a block counts, and no bridge behind another rope. With something in the hand only the knots of a bridge count.
        /// </summary>
        (ISpan Bridge, IRope Rope, bool Knot) InView(EntityPlayer me, BlockSelection bsel, bool emptyHand)
        {
            var eye = me.Pos.XYZ.AddCopy(me.LocalEyePos.X, me.LocalEyePos.Y, me.LocalEyePos.Z);
            var view = me.Pos.GetViewVector();
            var look = new Vec3d(view.X, view.Y, view.Z);
            double wallBest = Math.Min(BridgeSystem.Reach, capi.World.Player.WorldData.PickingRange);
            if (bsel is { Position: { } wall, HitPosition: { } h } && !atlas.TryFindAboard(wall, out _, out _))
                wallBest = Math.Min(wallBest, new Vec3d(wall.X + h.X, wall.InternalY + h.Y, wall.Z + h.Z).DistanceTo(eye) + .35);
            double spanBest = wallBest;
            ISpan span = null;
            if (emptyHand) foreach (var sp in atlas.Spans) if (BridgeSystem.Ours(sp) && sp.Nearest(eye, look, spanBest, out _, out _, out double away)) { spanBest = away; span = sp; }
            IRope hit = null; double hitAlong = 0, close = 1;
            foreach (var rope in atlas.Ropes)
            {
                if (!rope.Nearest(eye, look, wallBest, out double along, out double near, out double beside)) continue;
                if (RopeSystem.OnWinch(rope) && along > rope.Length - .5) continue;
                double wide = (rope.Spec.Grip == RopeGrip.Ladder ? .28 : rope.Spec.Thickness / 2 + .05) + near * .025;
                if (along < .35 || along > rope.Length - .35) wide = Math.Max(wide, .25);
                if (beside / wide < close) (close, hit, hitAlong) = (beside / wide, rope, along);
            }
            if (hit == null) return (span, null, false);
            double nearEnd = hit.Length < 2 ? hit.Length * .3 : .55;
            bool knot = hitAlong < nearEnd || hitAlong > hit.Length - nearEnd;
            return (emptyHand || knot ? atlas.Spans.FirstOrDefault(sp => BridgeSystem.Ours(sp) && (sp.LeftRopeId == hit.Id || sp.RightRopeId == hit.Id)) : null, hit, knot);
        }

        void OnMouseDown(MouseEvent e)
        {
            if (e.Handled || e.Button != EnumMouseButton.Right || capi.World?.Player?.Entity is not { } me || atlas == null) return;
            if (!capi.Input.MouseGrabbed && capi.Gui.OpenedGuis.Any(g => g.IsOpened() && g.DialogType == EnumDialogType.Dialog && g.PrefersUngrabbedMouse && g.DebugName != "GuiDialogWorldMap")) return;

            var slot = capi.World.Player.InventoryManager?.ActiveHotbarSlot;
            var stack = slot?.Itemstack;
            bool ctrl = capi.Input.KeyboardKeyState[(int)GlKeys.ControlLeft] || capi.Input.KeyboardKeyState[(int)GlKeys.ControlRight]
                || capi.Input.KeyboardKeyStateRaw[(int)GlKeys.ControlLeft] || capi.Input.KeyboardKeyStateRaw[(int)GlKeys.ControlRight]
                || me.Controls.CtrlKey || me.Controls.Sprint;
            bool sneak = capi.Input.KeyboardKeyState[(int)GlKeys.ShiftLeft] || capi.Input.KeyboardKeyState[(int)GlKeys.ShiftRight]
                || capi.Input.KeyboardKeyStateRaw[(int)GlKeys.ShiftLeft] || capi.Input.KeyboardKeyStateRaw[(int)GlKeys.ShiftRight]
                || me.Controls.Sneak;

            // 1. Anchor Post priority: intercept coils, deck-feed, and empty-hand tune/dismantle before RopeTouch can grab a backing cable knot!
            var bsel = capi.World.Player.CurrentBlockSelection ?? me.BlockSelection;
            if (PostPair.PostOf(capi.World.BlockAccessor, bsel) is { } bp)
            {
                bool hasFreeCoil = stack?.Collectible is ItemCoil && ItemCoil.RopeOf(stack) == null;
                if (hasFreeCoil && sneak)
                {
                    // Tied like to any other block, that is for RopeWerks. Only what joins two posts hands it on to the post: with Shift the game asks the coil first and that block never.
                    if (capi.World.BlockAccessor.GetBlock(bsel.Position) is BlockAnchor || stack.Collectible is ItemCoil { Ladder: true } || ItemGrapnel.In(capi.World.Player)) return;
                    e.Handled = true;
                    net.SendPacket(new BridgeActPacket { What = BridgeAct.AnchorTie, Bx = bp.X, By = bp.InternalY, Bz = bp.Z });
                    return;
                }
                if (hasFreeCoil)
                {
                    e.Handled = true;
                    net.SendPacket(new BridgeActPacket { What = BridgeAct.AnchorCoil, Bx = bp.X, By = bp.InternalY, Bz = bp.Z, Flag = ctrl });
                    return;
                }
                bool hasDeck = DeckMaterial.TryMatch(stack, out _);
                if (hasDeck)
                {
                    e.Handled = true;
                    net.SendPacket(new BridgeActPacket { What = BridgeAct.AnchorFeed, Bx = bp.X, By = bp.InternalY, Bz = bp.Z });
                    return;
                }
                // Where no bridge hangs, an empty hand is for the rope that is tied here: take hold of it and climb across.
                // With Ctrl or Shift on the knot of another rope it is that one, and RopeWerks coils it up or opens the knot.
                bool other = false;
                if (stack == null && (ctrl || sneak) && atlas.Climbing == null && InView(me, bsel, true) is { Bridge: null, Rope: { } rope, Knot: true })
                {
                    other = ctrl
                        ? !RopeSystem.IsHarpoonRope(rope)
                        : !RopeSystem.IsHarpoonRope(rope) && rope.Spec.Grip != RopeGrip.Ladder && !rope.Spec.Straight && !RopeSystem.OnWinch(rope);
                }
                if (other) return;
                if (stack == null && (BridgeSystem.FindSpansAt(atlas, bp).Any() || ctrl && BridgeSystem.RopesAt(atlas, capi.World, bp).Any()))
                {
                    e.Handled = true;
                    net.SendPacket(new BridgeActPacket
                    {
                        What = ctrl ? BridgeAct.AnchorDismantle : BridgeAct.AnchorTune,
                        Bx = bp.X, By = bp.InternalY, Bz = bp.Z,
                        Flag = sneak
                    });
                    return;
                }
            }

            // 2. Protect bridge backing cables from accidental RopeWerks single-cable CoilUp: Ctrl+RMB on any span routes to clean bridge dismantle!
            // With something in the hand only at the knots, where RopeWerks would coil up a single cable.
            bool ctrlKey = capi.Input.KeyboardKeyStateRaw[(int)GlKeys.ControlLeft] || capi.Input.KeyboardKeyStateRaw[(int)GlKeys.ControlRight] || capi.Input.KeyboardKeyState[(int)GlKeys.ControlLeft] || capi.Input.KeyboardKeyState[(int)GlKeys.ControlRight] || me.Controls.CtrlKey;
            if ((stack == null ? ctrl : ctrlKey && aimedSpan == null) && InView(me, bsel, stack == null).Bridge is { } hitSpan)
            {
                e.Handled = true;
                net.SendPacket(new BridgeActPacket { What = BridgeAct.SpanDismantle, SpanId = hitSpan.Id.ToString("N") });
                return;
            }

            // 3. Piece-by-piece deck placement, axe prying, or deck-edge lantern hanging/taking
            if (aimedSpan == null || aimedSlat < 0) return;
            if (DeckMaterial.TryMatch(stack, out _) && !aimedSpan.Planks[aimedSlat])
            {
                e.Handled = true;
                net.SendPacket(new BridgeActPacket { SpanId = aimedSpan.Id.ToString("N"), What = BridgeAct.PlaceSlat, SlatIndex = aimedSlat });
            }
            else if (stack?.Collectible?.GetTool(slot) == EnumTool.Axe && aimedSpan.Planks[aimedSlat])
            {
                e.Handled = true;
                net.SendPacket(new BridgeActPacket { SpanId = aimedSpan.Id.ToString("N"), What = BridgeAct.PrySlat, SlatIndex = aimedSlat });
            }
            else if (DeckMaterial.IsLantern(stack) || (stack == null && aimedHasLantern))
            {
                e.Handled = true;
                net.SendPacket(new BridgeActPacket { SpanId = aimedSpan.Id.ToString("N"), What = BridgeAct.ToggleLantern, SlatIndex = aimedSlat });
            }
        }

        Vec3d PreviewTarget(EntityPlayer me)
        {
            var bsel = capi.World.Player.CurrentBlockSelection ?? me.BlockSelection;
            if (PostPair.PostOf(capi.World.BlockAccessor, bsel) is { } bp)
                return atlas.TryFindAboard(bp, out var ship, out var cell) ? ship.LocalToWorld(new Vec3d(cell.X + 0.5, cell.Y + BridgeSystem.KnotY, cell.Z + 0.5)) : new Vec3d(bp.X + 0.5, bp.InternalY + BridgeSystem.KnotY, bp.Z + 0.5);
            return me.Pos.XYZ.AddCopy(0, 1.0, 0);
        }

        // ------------------------------------------------------------ 3D Quad-Atlas Batched Renderer

        TextureAtlasPosition Skin(string path)
        {
            string key = string.IsNullOrEmpty(path) ? "game:block/wood/planks/oak1" : path;
            if (skins.TryGetValue(key, out var known)) return known;
            capi.BlockTextureAtlas.GetOrInsertTexture(new AssetLocation(key), out _, out var pos);
            return skins[key] = pos ?? capi.BlockTextureAtlas.UnknownTexturePosition;
        }

        static long ComputeSignature(ISpan sp, IReadOnlyList<Vec3d> lPts, IReadOnlyList<Vec3d> rPts)
        {
            unchecked
            {
                long h = 17;
                h = h * 31 + (int)sp.State;
                h = h * 31 + lPts.Count;
                h = h * 31 + (sp.Note?.GetHashCode() ?? 0);
                int n = lPts.Count;
                int[] probes = { 0, n / 4, n / 2, (3 * n) / 4, n - 1 };
                foreach (int idx in probes)
                {
                    var p = lPts[idx];
                    h = h * 31 + (long)Math.Round(p.X * 200);
                    h = h * 31 + (long)Math.Round(p.Y * 200);
                    h = h * 31 + (long)Math.Round(p.Z * 200);
                    if (rPts.Count == n)
                    {
                        var q = rPts[idx];
                        h = h * 31 + (long)Math.Round(q.X * 200);
                        h = h * 31 + (long)Math.Round(q.Y * 200);
                        h = h * 31 + (long)Math.Round(q.Z * 200);
                    }
                }
                for (int i = 0; i < sp.Planks.Length; i++) if (sp.Planks[i]) h = h * 31 + (i + 7);
                // A main cable that came off, and towers that a ship carries away.
                for (int k = 0; k < sp.TowerTops.Count; k++) { var top = sp.TowerTops[k]; h = h * 31 + (sp.TowerHolds(k) ? 1 : 0); h = h * 31 + (long)Math.Round((top.X + 3 * top.Y + 7 * top.Z) * 50); }
                return h;
            }
        }

        void BuildSpanMesh(ISpan sp, IReadOnlyList<Vec3d> lPts, IReadOnlyList<Vec3d> rPts, Track t)
        {
            var meta = SpanMeta.Unpack(sp.Note);
            var ropeSkin = Skin(sp.Spec.Cable?.Texture ?? "ropewerks:rope/flax");
            var metalSkin = Skin(SpanMeta.PaintTexture(meta.Paint));
            var glowSkin = Skin("bridgewerks:block/metal/lampglow");

            foreach (var m in deckBufs.Values) m.Clear();
            ropeBuf.Clear();
            metalBuf.Clear();
            glowBuf.Clear();

            t.Origin = lPts[0].Clone();
            t.Rope.AtlasTexId = ropeSkin.atlasTextureId;
            t.Metal.AtlasTexId = metalSkin.atlasTextureId;
            t.Glow.AtlasTexId = glowSkin.atlasTextureId;

            int n = lPts.Count - 1;
            bool isVBridge = sp.Spec.Style == SpanStyle.VBridge;
            bool isSuspension = sp.Spec.Style == SpanStyle.Suspension;
            bool isGrand = isSuspension && meta.Truss;

            // 1. Deck slats / masonry roadway / steel grate (one buffer for each atlas page) + cable lashings (ropeBuf)
            if (!isVBridge && rPts.Count == lPts.Count)
            {
                for (int i = 0; i < n; i++)
                {
                    if (meta.LotAt(i, sp.Planks) is not { } lot) continue;
                    var woodSkin = Skin(lot.Texture);
                    bool isLog = lot.Kind == "log", isBamboo = lot.Kind == "bamboo", isStone = lot.Kind == "stone", isGrate = lot.Kind == "grate";
                    double slatThick = isStone ? 0.17 : (isLog ? 0.14 : (isGrate ? 0.11 : (isBamboo ? 0.08 : 0.095)));
                    var woodBuf = DeckOn(woodSkin.atlasTextureId);
                    int boardsPerStation = (isStone || isGrate || isLog) ? 2 : 3;
                    for (int b = 0; b < boardsPerStation; b++)
                    {
                        double frac = (b + 0.5) / boardsPerStation;
                        var pL = Lerp(lPts[i], lPts[i + 1], frac) - t.Origin;
                        var pR = Lerp(rPts[i], rPts[i + 1], frac) - t.Origin;
                        var fwd = ((lPts[i + 1] + rPts[i + 1]) - (lPts[i] + rPts[i])) * 0.5;
                        double segLen = fwd.Length();
                        if (segLen < 1e-4) continue;
                        fwd *= 1.0 / segLen;

                        var right = pR - pL;
                        double w = right.Length();
                        if (w < 1e-4) continue;
                        right *= 1.0 / w;

                        var up = Cross(right, fwd);
                        double ul = up.Length();
                        up = ul > 1e-5 ? up * (1.0 / ul) : new Vec3d(0, 1, 0);
                        if (up.Y < 0) up *= -1;

                        double fillRatio = isStone ? 0.96 : (isGrate ? 0.94 : (isBamboo ? 0.72 : 0.80));
                        double boardDepth = (segLen / boardsPerStation) * fillRatio;
                        var center = (pL + pR) * 0.5 + up * (slatThick * 0.45);
                        double deckWidth = isGrand ? w + 0.04 : w + 0.16;
                        AddOrientedBox(woodBuf, center, right, up, fwd, deckWidth, slatThick, boardDepth, woodSkin);

                        // Cleat ridge on steep inclined cliff spans
                        if (meta.Stepped && b == 0)
                            AddOrientedBox(woodBuf, center + up * (slatThick * 0.65), right, up, fwd, w * 0.88, 0.045, 0.075, woodSkin);

                        // Rope lashings on classic rope bridges (grand suspension uses steel truss & curbs instead)
                        if (!isGrand && (b == 1 || (boardsPerStation == 2 && b == 0)))
                        {
                            AddOrientedBox(ropeBuf, pL + up * (slatThick * 0.35), right, up, fwd, 0.105, slatThick + 0.06, 0.105, ropeSkin);
                            AddOrientedBox(ropeBuf, pR + up * (slatThick * 0.35), right, up, fwd, 0.105, slatThick + 0.06, 0.105, ropeSkin);
                        }
                    }
                }
            }

            // 2. Under-Deck Painted Warren Stiffening Truss Girder & Architectural Curbs (Grand Suspension Bridges!)
            if (isGrand && sp.State == SpanState.Intact && rPts.Count == lPts.Count)
            {
                double trussDepth = Math.Clamp(0.65 + sp.Spec.Width * 0.12, 0.72, 1.15);
                double chordR = 0.095;
                double braceR = 0.058;
                var down = new Vec3d(0, -trussDepth, 0);

                for (int i = 0; i < n; i++)
                {
                    var tl0 = lPts[i] - t.Origin; var tl1 = lPts[i + 1] - t.Origin;
                    var tr0 = rPts[i] - t.Origin; var tr1 = rPts[i + 1] - t.Origin;
                    var bl0 = tl0 + down; var bl1 = tl1 + down;
                    var br0 = tr0 + down; var br1 = tr1 + down;

                    // Continuous painted steel top curb beam & lower stiffening chord along left and right edges
                    AddTubeSegment(metalBuf, tl0 + new Vec3d(0, 0.08, 0), tl1 + new Vec3d(0, 0.08, 0), chordR, metalSkin);
                    AddTubeSegment(metalBuf, tr0 + new Vec3d(0, 0.08, 0), tr1 + new Vec3d(0, 0.08, 0), chordR, metalSkin);
                    AddTubeSegment(metalBuf, bl0, bl1, chordR * 0.92, metalSkin);
                    AddTubeSegment(metalBuf, br0, br1, chordR * 0.92, metalSkin);

                    // Vertical truss posts at station joints
                    AddTubeSegment(metalBuf, tl0, bl0, braceR * 1.1, metalSkin);
                    AddTubeSegment(metalBuf, tr0, br0, braceR * 1.1, metalSkin);

                    // Alternating Warren-truss diagonal steel struts along both sides
                    if ((i & 1) == 0)
                    {
                        AddTubeSegment(metalBuf, bl0, tl1, braceR, metalSkin);
                        AddTubeSegment(metalBuf, br0, tr1, braceR, metalSkin);
                    }
                    else
                    {
                        AddTubeSegment(metalBuf, tl0, bl1, braceR, metalSkin);
                        AddTubeSegment(metalBuf, tr0, br1, braceR, metalSkin);
                    }

                    // Transverse under-deck cross floor-girders connecting left & right bottom chords every 2 bays
                    if (i % 2 == 0)
                    {
                        AddTubeSegment(metalBuf, bl0, br0, braceR * 1.15, metalSkin);
                        AddTubeSegment(metalBuf, tl0 - new Vec3d(0, 0.06, 0), tr0 - new Vec3d(0, 0.06, 0), braceR * 0.95, metalSkin);
                    }
                }
                // Closing vertical posts & transverse girder at far end
                var tlN = lPts[n] - t.Origin; var trN = rPts[n] - t.Origin;
                AddTubeSegment(metalBuf, tlN, tlN + down, braceR * 1.1, metalSkin);
                AddTubeSegment(metalBuf, trN, trN + down, braceR * 1.1, metalSkin);
                AddTubeSegment(metalBuf, tlN + down, trN + down, braceR * 1.15, metalSkin);
            }

            // 3. Handrails, Architectural Steel Balustrades (Grand) or Rope Handrails & V-Slings (Catenary / V-Bridge)
            double hRail = sp.Spec.HandrailHeight > 0 ? sp.Spec.HandrailHeight : (isGrand ? 1.15 : 1.05);
            if (sp.Spec.HasHandrails && sp.State == SpanState.Intact)
            {
                double sideSpread = isVBridge ? 0.54 : 0.0;
                double rRad = Math.Max(0.044, (sp.Spec.Cable?.Thickness ?? 0.07) * 0.65);
                double dropRad = Math.Max(0.028, rRad * 0.66);

                Vec3d HandL(int idx)
                {
                    var p = lPts[idx] - t.Origin;
                    if (!isVBridge) return p + new Vec3d(0, hRail, 0);
                    var dir = lPts[Math.Min(n, idx + 1)] - lPts[Math.Max(0, idx - 1)];
                    var side = new Vec3d(-dir.Z, 0, dir.X);
                    double sl = side.Length();
                    side = sl > 1e-5 ? side * (sideSpread / sl) : new Vec3d(sideSpread, 0, 0);
                    return p - side + new Vec3d(0, hRail, 0);
                }
                Vec3d HandR(int idx)
                {
                    var p = (isVBridge ? lPts[idx] : rPts[idx]) - t.Origin;
                    if (!isVBridge) return p + new Vec3d(0, hRail, 0);
                    var dir = lPts[Math.Min(n, idx + 1)] - lPts[Math.Max(0, idx - 1)];
                    var side = new Vec3d(-dir.Z, 0, dir.X);
                    double sl = side.Length();
                    side = sl > 1e-5 ? side * (sideSpread / sl) : new Vec3d(sideSpread, 0, 0);
                    return p + side + new Vec3d(0, hRail, 0);
                }

                if (isGrand)
                {
                    // Iconic Art Deco painted steel top rail, mid rail, and sturdy stanchions along both sides!
                    double railR = 0.056;
                    double midR = 0.032;
                    double postR = 0.048;
                    for (int i = 0; i < n; i++)
                    {
                        var hl0 = HandL(i); var hl1 = HandL(i + 1);
                        var hr0 = HandR(i); var hr1 = HandR(i + 1);
                        AddTubeSegment(metalBuf, hl0, hl1, railR, metalSkin);
                        AddTubeSegment(metalBuf, hr0, hr1, railR, metalSkin);
                        // Mid guardrail bar
                        AddTubeSegment(metalBuf, hl0 - new Vec3d(0, hRail * 0.48, 0), hl1 - new Vec3d(0, hRail * 0.48, 0), midR, metalSkin);
                        AddTubeSegment(metalBuf, hr0 - new Vec3d(0, hRail * 0.48, 0), hr1 - new Vec3d(0, hRail * 0.48, 0), midR, metalSkin);
                        // Vertical guardrail stanchions
                        AddTubeSegment(metalBuf, lPts[i] - t.Origin, hl0, postR, metalSkin);
                        AddTubeSegment(metalBuf, rPts[i] - t.Origin, hr0, postR, metalSkin);
                    }
                    AddTubeSegment(metalBuf, lPts[n] - t.Origin, HandL(n), postR, metalSkin);
                    AddTubeSegment(metalBuf, rPts[n] - t.Origin, HandR(n), postR, metalSkin);
                }
                else
                {
                    // Anchor end risers tying handrail endpoints cleanly down to Anchor A and Anchor B
                    AddTubeSegment(ropeBuf, lPts[0] - t.Origin, HandL(0), rRad * 0.9, ropeSkin);
                    AddTubeSegment(ropeBuf, (isVBridge ? lPts[0] : rPts[0]) - t.Origin, HandR(0), rRad * 0.9, ropeSkin);
                    AddTubeSegment(ropeBuf, lPts[n] - t.Origin, HandL(n), rRad * 0.9, ropeSkin);
                    AddTubeSegment(ropeBuf, (isVBridge ? lPts[n] : rPts[n]) - t.Origin, HandR(n), rRad * 0.9, ropeSkin);

                    for (int i = 0; i < n; i++)
                    {
                        AddTubeSegment(ropeBuf, HandL(i), HandL(i + 1), rRad, ropeSkin);
                        AddTubeSegment(ropeBuf, HandR(i), HandR(i + 1), rRad, ropeSkin);
                        if (isVBridge)
                        {
                            AddTubeSegment(ropeBuf, lPts[i] - t.Origin, lPts[i + 1] - t.Origin, Math.Max(0.055, rRad * 1.25), ropeSkin);
                            if (i > 0)
                            {
                                AddTubeSegment(ropeBuf, lPts[i] - t.Origin, HandL(i), dropRad, ropeSkin);
                                AddTubeSegment(ropeBuf, lPts[i] - t.Origin, HandR(i), dropRad, ropeSkin);
                            }
                        }
                        else if (i > 0)
                        {
                            AddTubeSegment(ropeBuf, lPts[i] - t.Origin, HandL(i), dropRad, ropeSkin);
                            AddTubeSegment(ropeBuf, rPts[i] - t.Origin, HandR(i), dropRad, ropeSkin);
                        }
                    }
                }
            }

            // 4. Sweeping Golden Gate Overhead Main Cables, Cable-Band Clamps, Vertical Suspenders & Diagonal Backstays
            // A cable that came off its tower is gone with its hangers and its stays.
            var slung = isSuspension ? Rigger.Slung(sp) : default;
            if ((slung.Left || slung.Right) && Rigger.Tops(sp, meta) is { } tw)
            {
                var tAL = tw[0] - t.Origin;
                var tAR = tw[1] - t.Origin;
                var tBL = tw[2] - t.Origin;
                var tBR = tw[3] - t.Origin;

                // The cable that is drawn is the one that is calculated. Between low towers it comes down to the deck, and there it runs past it on the outside.
                double overSag = sp.MainSag;

                double mainRad = isGrand
                    ? Math.Max(0.115, (sp.Spec.Cable?.Thickness ?? 0.08) * 1.50)
                    : Math.Max(0.068, (sp.Spec.Cable?.Thickness ?? 0.08) * 0.92);
                double hangRad = isGrand ? Math.Max(0.036, mainRad * 0.34) : Math.Max(0.032, mainRad * 0.50);

                Vec3d Over(Vec3d a, Vec3d b, double s, Vec3d edge, Vec3d other)
                {
                    var p = Lerp(a, b, s) - new Vec3d(0, 4.0 * s * (1.0 - s) * overSag, 0); double beside = GameMath.Clamp((0.7 - (p.Y - edge.Y + t.Origin.Y)) / 0.7, 0, 1) * (mainRad + 0.12);
                    var away = edge - other; away.Y = 0; double far = away.Length(); return beside <= 0 || far < 1e-4 ? p : p + away * (beside / far);
                }
                // One saddle for two cables: a beam across it holds them over the edges of the deck.
                foreach (var (l, r) in new[] { (tAL, tAR), (tBL, tBR) })
                {
                    bool Saddle(Vec3d p) => capi.World.BlockAccessor.GetBlock(new BlockPos((int)Math.Floor(p.X + t.Origin.X), (int)Math.Floor(p.Y + t.Origin.Y), (int)Math.Floor(p.Z + t.Origin.Z), 0)) is BlockSaddle;
                    if (!Saddle((l + r) * 0.5) || Saddle(l) && Saddle(r)) continue; var beam = isGrand ? metalSkin : Skin("game:block/wood/planks/oak1"); var past = r - l; past *= 0.12 / Math.Max(0.1, past.Length()); var under = new Vec3d(0, -mainRad - 0.06, 0);
                    AddTubeSegment(isGrand ? metalBuf : DeckOn(beam.atlasTextureId), l - past + under, r + past + under, 0.09, beam);
                }

                // Main span sweeping catenary cables + vertical suspenders + painted steel cable-band clamps!
                int clampStep = n > 28 ? 2 : 1;
                for (int i = 0; i < n; i++)
                {
                    double s0 = (double)i / n, s1 = (double)(i + 1) / n;
                    var oL0 = Over(tAL, tBL, s0, lPts[i], rPts[i]); var oL1 = Over(tAL, tBL, s1, lPts[i + 1], rPts[i + 1]);
                    var oR0 = Over(tAR, tBR, s0, rPts[i], lPts[i]); var oR1 = Over(tAR, tBR, s1, rPts[i + 1], lPts[i + 1]);
                    if (slung.Left) AddTubeSegment(ropeBuf, oL0, oL1, mainRad, ropeSkin);
                    if (slung.Right) AddTubeSegment(ropeBuf, oR0, oR1, mainRad, ropeSkin);

                    if (i > 0 && (i % clampStep == 0 || !isGrand))
                    {
                        var dL = lPts[i] - t.Origin;
                        var dR = rPts[i] - t.Origin;
                        if (slung.Left) AddTubeSegment(ropeBuf, dL, oL0, hangRad, ropeSkin);
                        if (slung.Right) AddTubeSegment(ropeBuf, dR, oR0, hangRad, ropeSkin);

                        // Painted riveted steel cable-band clamps wrapping the sweeping main cable at every suspender joint
                        if (isGrand)
                        {
                            var dirL = (oL1 - Over(tAL, tBL, Math.Max(0, (double)(i - 1) / n), lPts[i - 1], rPts[i - 1]));
                            if (dirL.Length() > 1e-4) dirL.Normalize(); else dirL = new Vec3d(0, 0, 1);
                            if (slung.Left) AddCollar(metalBuf, oL0, dirL, mainRad * 1.55, 0.26, metalSkin);
                            if (slung.Right) AddCollar(metalBuf, oR0, dirL, mainRad * 1.55, 0.26, metalSkin);
                        }
                    }
                }

                // Backstay cables: sweeping curved catenary down to Shoreline Anchorages (if built), or direct tower tie-backs!
                if (meta.Backstays is { Length: >= 12 } bs)
                {
                    // Aboard a ship a stay runs down to the end of the deck, wherever the ship is now.
                    Vec3d Foot(int k, RopeEnd end, Vec3d deck) => (end.Tie == RopeTie.Body ? deck : new Vec3d(bs[k], bs[k + 1], bs[k + 2])) - t.Origin;
                    var bAL = Foot(0, sp.ALeft, lPts[0]);
                    var bAR = Foot(3, sp.ARight, rPts[0]);
                    var bBL = Foot(6, sp.BLeft, lPts[n]);
                    var bBR = Foot(9, sp.BRight, rPts[n]);

                    if (slung.Left) AddSweepingBackstay(tAL, bAL, mainRad, hangRad, isGrand, ropeSkin, metalSkin, t.Origin, lPts[0].Y);
                    if (slung.Right) AddSweepingBackstay(tAR, bAR, mainRad, hangRad, isGrand, ropeSkin, metalSkin, t.Origin, rPts[0].Y);
                    if (slung.Left) AddSweepingBackstay(tBL, bBL, mainRad, hangRad, isGrand, ropeSkin, metalSkin, t.Origin, lPts[n].Y);
                    if (slung.Right) AddSweepingBackstay(tBR, bBR, mainRad, hangRad, isGrand, ropeSkin, metalSkin, t.Origin, rPts[n].Y);
                }
                else
                {
                    // Classic tower-to-anchor backstays when no separate shoreline anchorage was placed
                    if (slung.Left) AddTubeSegment(ropeBuf, lPts[0] - t.Origin, tAL, mainRad, ropeSkin);
                    if (slung.Right) AddTubeSegment(ropeBuf, rPts[0] - t.Origin, tAR, mainRad, ropeSkin);
                    if (slung.Left) AddTubeSegment(ropeBuf, lPts[n] - t.Origin, tBL, mainRad, ropeSkin);
                    if (slung.Right) AddTubeSegment(ropeBuf, rPts[n] - t.Origin, tBR, mainRad, ropeSkin);
                }
            }

            // 5. Hung Glowing Bridge Lanterns along left & right handrail posts (meta.Lanterns)
            if (meta.Lanterns is { Count: > 0 } && sp.State == SpanState.Intact && rPts.Count == lPts.Count)
            {
                var upAxis = new Vec3d(0, 1, 0);
                foreach (int idx in meta.Lanterns)
                {
                    if (idx < 0 || idx >= n) continue;
                    var pL = Lerp(lPts[idx], lPts[idx + 1], 0.5) - t.Origin;
                    var pR = Lerp(rPts[idx], rPts[idx + 1], 0.5) - t.Origin;
                    var right = pR - pL;
                    double rl = right.Length();
                    if (rl < 1e-4) continue;
                    right *= 1.0 / rl;
                    var fwd = Cross(upAxis, right);
                    if (fwd.Length() > 1e-4) fwd.Normalize(); else fwd = new Vec3d(0, 0, 1);

                    AddDeckLantern(pL + new Vec3d(0, hRail, 0), right, upAxis, fwd, metalSkin, glowSkin);
                    AddDeckLantern(pR + new Vec3d(0, hRail, 0), right * -1, upAxis, fwd, metalSkin, glowSkin);
                }
            }

            foreach (var (page, m) in deckBufs)
            {
                if (!t.Deck.TryGetValue(page, out var slot)) { if (m.VerticesCount == 0) continue; t.Deck[page] = slot = new MeshSlot { AtlasTexId = page }; }
                Upload(slot, m);
            }
            Upload(t.Rope, ropeBuf);
            Upload(t.Metal, metalBuf);
            Upload(t.Glow, glowBuf);
        }

        void AddSweepingBackstay(Vec3d towerTop, Vec3d shoreAnc, double mainRad, double hangRad, bool isGrand,
            TextureAtlasPosition ropeSkin, TextureAtlasPosition metalSkin, Vec3d origin, double deckWorldY)
        {
            double dist = towerTop.DistanceTo(shoreAnc);
            if (dist < 0.5) return;
            double horizDist = Math.Sqrt((towerTop.X - shoreAnc.X) * (towerTop.X - shoreAnc.X) + (towerTop.Z - shoreAnc.Z) * (towerTop.Z - shoreAnc.Z));
            int segs = GameMath.Clamp((int)Math.Ceiling(dist / 2.2), 4, 16);
            double sag = horizDist > 2.5 ? GameMath.Clamp(horizDist * 0.055, 0.25, 2.6) : 0.0;

            Vec3d Pt(double s) => Lerp(towerTop, shoreAnc, s) - new Vec3d(0, 4.0 * s * (1.0 - s) * sag, 0);
            var ba = capi?.World?.BlockAccessor;

            for (int i = 0; i < segs; i++)
            {
                double s0 = (double)i / segs, s1 = (double)(i + 1) / segs;
                var a = Pt(s0);
                var b = Pt(s1);
                AddTubeSegment(ropeBuf, a, b, mainRad, ropeSkin);

                if (isGrand && i > 0 && i < segs && i % 2 == 0)
                {
                    var dir = b - a;
                    if (dir.Length() > 1e-4) dir.Normalize();
                    AddCollar(metalBuf, a, dir, mainRad * 1.5, 0.24, metalSkin);

                    // If player built a solid approach viaduct/road beneath the backstay, drop a vertical approach suspender right down to it!
                    if (ba != null && horizDist > 3.5)
                    {
                        double wx = origin.X + a.X;
                        double wz = origin.Z + a.Z;
                        double wy = origin.Y + a.Y;
                        int bx = (int)Math.Floor(wx);
                        int bz = (int)Math.Floor(wz);
                        int topScan = Math.Min((int)Math.Floor(wy) - 1, (int)Math.Floor(deckWorldY) + 2);
                        int botScan = Math.Max(1, (int)Math.Floor(deckWorldY) - 4);
                        for (int y = topScan; y >= botScan; y--)
                        {
                            var blk = ba.GetBlock(bx, y, bz);
                            if (blk != null && blk.BlockId != 0 && blk.SideSolid[BlockFacing.UP.Index])
                            {
                                var roadPt = new Vec3d(a.X, (y + 1.0) - origin.Y, a.Z);
                                if (a.Y - roadPt.Y > 0.6)
                                    AddTubeSegment(ropeBuf, roadPt, a, hangRad, ropeSkin);
                                break;
                            }
                        }
                    }
                }
            }

            // Forged anchor clevis collar at the shoreline anchorage end
            if (isGrand)
            {
                var endDir = shoreAnc - Pt((double)(segs - 1) / segs);
                if (endDir.Length() > 1e-4) endDir.Normalize();
                AddCollar(metalBuf, shoreAnc, endDir, mainRad * 1.85, 0.38, metalSkin);
            }
        }

        void AddDeckLantern(Vec3d railTop, Vec3d inward, Vec3d up, Vec3d fwd, TextureAtlasPosition metalSkin, TextureAtlasPosition glowSkin)
        {
            // Forged Art Deco lamp post rising 0.95m above handrail with inward swan-neck bracket
            var postTop = railTop + up * 0.92;
            var armEnd = postTop + inward * 0.24;
            AddTubeSegment(metalBuf, railTop - up * 0.08, postTop, 0.042, metalSkin);
            AddTubeSegment(metalBuf, postTop, armEnd, 0.036, metalSkin);
            // Lantern cap + glowing amber glass globe + base finial
            var lampCenter = armEnd - up * 0.22;
            AddOrientedBox(metalBuf, lampCenter + up * 0.16, inward, up, fwd, 0.24, 0.07, 0.24, metalSkin);
            AddOrientedBox(glowBuf, lampCenter, inward, up, fwd, 0.19, 0.26, 0.19, glowSkin);
            AddOrientedBox(metalBuf, lampCenter - up * 0.15, inward, up, fwd, 0.22, 0.06, 0.22, metalSkin);
        }

        static void AddCollar(MeshData dst, Vec3d center, Vec3d axis, double rad, double length, TextureAtlasPosition skin)
        {
            var refUp = Math.Abs(axis.Y) < 0.9 ? new Vec3d(0, 1, 0) : new Vec3d(1, 0, 0);
            var right = Cross(axis, refUp); right.Normalize();
            var up = Cross(right, axis); up.Normalize();
            AddOrientedBox(dst, center, right, up, axis, rad * 2, rad * 2, length, skin);
        }

        void BuildPreviewMesh(EntityPlayer me)
        {
            if (preview == null) return;
            var pA = new Vec3d(preview.Ax, preview.Ay, preview.Az);
            var pB = PreviewTarget(me);
            double chord = pA.DistanceTo(pB);
            if (chord < 0.8) { previewTrack.Drop(); return; }

            var skin = Skin(preview.Texture);
            ropeBuf.Clear();
            previewTrack.Origin = pA.Clone();
            previewTrack.Rope.AtlasTexId = skin.atlasTextureId;

            var fwd = pB - pA;
            var side = new Vec3d(-fwd.Z, 0, fwd.X);
            double sl = side.Length();
            side = sl > 1e-5 ? side * (preview.Width * 0.5 / sl) : new Vec3d(0.7, 0, 0);
            double sag = Math.Sqrt(Math.Max(0, 0.375 * chord * (chord * 0.06)));
            int segs = GameMath.Clamp((int)Math.Ceiling(chord / 1.0), 4, 32);

            for (int i = 0; i < segs; i++)
            {
                double s0 = (double)i / segs, s1 = (double)(i + 1) / segs;
                var c0 = fwd * s0 - new Vec3d(0, 4 * s0 * (1 - s0) * sag, 0);
                var c1 = fwd * s1 - new Vec3d(0, 4 * s1 * (1 - s1) * sag, 0);
                AddTubeSegment(ropeBuf, c0 - side, c1 - side, 0.040, skin);
                AddTubeSegment(ropeBuf, c0 + side, c1 + side, 0.040, skin);
            }
            previewTrack.Metal.Drop();
            previewTrack.Glow.Drop();
            Upload(previewTrack.Rope, ropeBuf);
        }

        // ------------------------------------------------------------ Geometry Primitives

        static void AddTubeSegment(MeshData dst, Vec3d a, Vec3d b, double rad, TextureAtlasPosition skin)
        {
            var d = b - a;
            double len = d.Length();
            if (len < 1e-4) return;
            d *= 1.0 / len;
            var refUp = Math.Abs(d.Y) < 0.9 ? new Vec3d(0, 1, 0) : new Vec3d(1, 0, 0);
            var right = Cross(d, refUp); right.Normalize();
            var up = Cross(right, d); up.Normalize();
            AddOrientedBox(dst, (a + b) * 0.5, right, up, d, rad * 2, rad * 2, len + rad * 0.6, skin);
        }

        static void AddOrientedBox(MeshData dst, Vec3d c, Vec3d rx, Vec3d ry, Vec3d rz, double sx, double sy, double sz, TextureAtlasPosition skin)
        {
            double hx = sx * 0.5, hy = sy * 0.5, hz = sz * 0.5;
            Vec3d vx = rx * hx, vy = ry * hy, vz = rz * hz;
            var p000 = c - vx - vy - vz; var p100 = c + vx - vy - vz;
            var p110 = c + vx + vy - vz; var p010 = c - vx + vy - vz;
            var p001 = c - vx - vy + vz; var p101 = c + vx - vy + vz;
            var p111 = c + vx + vy + vz; var p011 = c - vx + vy + vz;

            AddQuad(dst, p010, p110, p111, p011, ry, skin);          // top
            AddQuad(dst, p001, p101, p100, p000, ry * -1, skin);     // bottom
            AddQuad(dst, p001, p011, p111, p101, rz, skin);          // front
            AddQuad(dst, p100, p110, p010, p000, rz * -1, skin);     // back
            AddQuad(dst, p101, p111, p110, p100, rx, skin);          // right
            AddQuad(dst, p000, p010, p011, p001, rx * -1, skin);     // left
        }

        static void AddQuad(MeshData dst, Vec3d a, Vec3d b, Vec3d c, Vec3d d, Vec3d n, TextureAtlasPosition skin)
        {
            int first = dst.VerticesCount;
            int flags = VertexFlags.PackNormal(n.X, n.Y, n.Z);
            float u0 = skin.x1, u1 = skin.x2, v0 = skin.y1, v1 = skin.y2;
            dst.AddVertexWithFlags((float)a.X, (float)a.Y, (float)a.Z, u0, v0, -1, flags);
            dst.AddVertexWithFlags((float)b.X, (float)b.Y, (float)b.Z, u1, v0, -1, flags);
            dst.AddVertexWithFlags((float)c.X, (float)c.Y, (float)c.Z, u1, v1, -1, flags);
            dst.AddVertexWithFlags((float)d.X, (float)d.Y, (float)d.Z, u0, v1, -1, flags);
            dst.AddIndex(first); dst.AddIndex(first + 1); dst.AddIndex(first + 2);
            dst.AddIndex(first); dst.AddIndex(first + 2); dst.AddIndex(first + 3);
        }

        void Upload(MeshSlot slot, MeshData src)
        {
            if (src.VerticesCount == 0) { slot.Drop(); return; }
            if (slot.Mesh == null || slot.Mesh.Disposed || src.VerticesCount > slot.RoomV || src.IndicesCount > slot.RoomI)
            {
                slot.Drop();
                slot.RoomV = Math.Max(256, src.VerticesCount);
                slot.RoomI = Math.Max(384, src.IndicesCount);
                slot.Mesh = capi.Render.UploadMesh(new MeshData(slot.RoomV, slot.RoomI, false, true, true, true)
                {
                    VerticesCount = slot.RoomV, IndicesCount = slot.RoomI,
                    XyzStatic = false, UvStatic = false, RgbaStatic = false, FlagsStatic = false, IndicesStatic = false
                });
            }
            capi.Render.UpdateMesh(slot.Mesh, src);
        }

        public void OnRenderFrame(float dt, EnumRenderStage stage)
        {
            if (capi?.World?.Player?.Entity is not { } me || atlas == null) return;
            var spans = atlas.Spans;
            if (spans.Count == 0 && preview == null) return;

            var cam = me.CameraPos;
            bool shadow = stage != EnumRenderStage.Opaque;
            var render = capi.Render;
            double now = capi.ElapsedMilliseconds / 1000.0;

            if (!shadow && tracks.Count > spans.Count)
            {
                var alive = new HashSet<Guid>(spans.Select(s => s.Id));
                foreach (var id in tracks.Keys.Where(k => !alive.Contains(k)).ToList())
                {
                    tracks[id].Drop();
                    tracks.Remove(id);
                }
            }

            var draw = new List<Track>();
            // The shadows come first in every picture. They take the bridges as they were in the one before.
            if (shadow) { foreach (var sp in spans) if (tracks.TryGetValue(sp.Id, out var t) && t.Near && t.HasAny) draw.Add(t); }
            else foreach (var sp in spans)
            {
                if (!tracks.TryGetValue(sp.Id, out var t)) tracks[sp.Id] = t = new Track();
                if (!t.Near && now < t.LookAt) continue;
                var lPts = sp.LeftPoints;
                if (lPts.Count < 2) continue;
                t.Near = lPts[lPts.Count / 2].SquareDistanceTo(cam.X, cam.Y, cam.Z) <= (double)RenderRange * RenderRange; t.LookAt = now + 0.5;
                if (!t.Near) continue;
                var rPts = sp.RightPoints;

                long sig = ComputeSignature(sp, lPts, rPts);
                if (sig != t.Sig || !t.HasAny)
                {
                    t.Sig = sig;
                    BuildSpanMesh(sp, lPts, rPts, t);
                }
                if (t.HasAny)
                {
                    if (now - t.LitAt > 0.6)
                    {
                        t.LitAt = now;
                        var mid = lPts[lPts.Count / 2];
                        var ba = capi.World.BlockAccessor;
                        t.Light = ba.GetLightRGBs((int)Math.Floor(mid.X), GameMath.Clamp((int)Math.Floor(mid.Y + 0.5), 1, ba.MapSizeY - 1), (int)Math.Floor(mid.Z));
                    }
                    draw.Add(t);
                }
            }

            if (!shadow && preview != null)
            {
                BuildPreviewMesh(me);
                if (previewTrack.Rope.Mesh != null) { previewTrack.Light = new Vec4f(0.85f, 1.0f, 0.85f, 1f); draw.Add(previewTrack); }
            }

            if (draw.Count == 0) return;

            IShaderProgram before = null, dark = null;
            IStandardShaderProgram prog = null;
            float[] vp = null;
            var noGlow = new Vec4f();
            var warmGlow = new Vec4f(1.0f, 0.82f, 0.42f, 0.95f);

            void DrawSlot(MeshSlot slot, Vec4f light, Vec3d origin, bool emissive)
            {
                if (slot.Mesh == null || slot.Mesh.Disposed) return;
                if (shadow && emissive) return;
                if (shadow)
                {
                    if (dark == null)
                    {
                        before = render.CurrentActiveShader; before?.Stop();
                        dark = capi.Shader.GetProgram(render.UseSSBOs ? (int)EnumShaderProgram.Chunkshadowmap_NoSSBOs : (int)EnumShaderProgram.Chunkshadowmap);
                        dark.Use();
                        dark.Uniform("origin", 0f, 0f, 0f);
                        vp = Mat4f.Mul(new float[16], (float[])render.CurrentProjectionMatrix.Clone(), render.CurrentModelviewMatrix);
                    }
                    dark.BindTexture2D("tex2d", slot.AtlasTexId, 0);
                    dark.UniformMatrix("mvpMatrix", Mat4f.Mul(mvp, vp, model));
                    render.RenderMesh(slot.Mesh);
                }
                else
                {
                    if (prog == null)
                    {
                        prog = render.PreparedStandardShader((int)origin.X, (int)origin.Y, (int)origin.Z);
                        prog.ViewMatrix = render.CameraMatrixOriginf;
                        prog.ProjectionMatrix = render.CurrentProjectionMatrix;
                        prog.AlphaTest = 0.05f;
                        prog.TempGlowMode = 0;
                    }
                    prog.RgbaLightIn = emissive ? new Vec4f(1f, 1f, 1f, 1f) : light;
                    prog.RgbaGlowIn = emissive ? warmGlow : noGlow;
                    prog.ModelMatrix = model;
                    prog.Tex2D = slot.AtlasTexId;
                    render.RenderMesh(slot.Mesh);
                }
            }

            foreach (var t in draw)
            {
                Mat4f.Identity(model);
                Mat4f.Translate(model, model, (float)(t.Origin.X - cam.X), (float)(t.Origin.Y - cam.Y), (float)(t.Origin.Z - cam.Z));
                foreach (var d in t.Deck.Values) DrawSlot(d, t.Light, t.Origin, false);
                DrawSlot(t.Rope, t.Light, t.Origin, false);
                DrawSlot(t.Metal, t.Light, t.Origin, false);
                DrawSlot(t.Glow, t.Light, t.Origin, true);
            }
            prog?.Stop();
            if (dark != null) { dark.Stop(); before?.Use(); }
        }

        static Vec3d Lerp(Vec3d a, Vec3d b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        static Vec3d Cross(Vec3d a, Vec3d b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public override void Dispose()
        {
            if (capi != null)
            {
                foreach (var s in new[] { EnumRenderStage.Opaque, EnumRenderStage.ShadowFar, EnumRenderStage.ShadowNear })
                    capi.Event.UnregisterRenderer(this, s);
                capi.Event.MouseDown -= OnMouseDown;
            }
            foreach (var t in tracks.Values) t.Drop();
            tracks.Clear();
            previewTrack.Drop();
            hint?.TryClose();
            base.Dispose();
        }
    }

    /// <summary>Subtle HUD line above hotbar matching RopeWerks RopeHint.</summary>
    internal sealed class BridgeHint : HudElement
    {
        public string Shown { get; private set; } = "";
        public BridgeHint(ICoreClientAPI capi) : base(capi)
        {
            var text = ElementBounds.Fixed(0, 0, 860, 56);
            SingleComposer = capi.Gui.CreateCompo("bridgewerks-hint", ElementBounds.Fixed(EnumDialogArea.CenterBottom, 0, -230, 860, 56))
                .AddDynamicText("", CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center).WithStroke(new double[] { 0, 0, 0, 0.8 }, 2), text, "line").Compose();
        }
        public override bool Focusable => false;
        public override bool ShouldReceiveKeyboardEvents() => false;
        public override bool ShouldReceiveMouseEvents() => false;
        public void Say(string s)
        {
            if (s == Shown) return;
            Shown = s;
            SingleComposer.GetDynamicText("line").SetNewText(s);
            if (string.IsNullOrEmpty(s)) TryClose();
            else if (!IsOpened()) TryOpen(false);
        }
    }
}
