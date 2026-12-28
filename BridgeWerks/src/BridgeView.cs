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
    /// <summary>Client side: dual-atlas batched 3D slat, lashing, handrail, V-sling, and suspension cable renderer (with shadow maps & live catenary preview) plus slat aiming & input priority.</summary>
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
            public readonly MeshSlot Wood = new();
            public readonly MeshSlot Rope = new();
            public Vec3d Origin = new();
            public Vec4f Light = new(1, 1, 1, 1);
            public double LitAt = -9;
            public long Sig;
            public void Drop() { Wood.Drop(); Rope.Drop(); }
        }

        ICoreClientAPI capi;
        IAtlasPhysicsApi atlas;
        IClientNetworkChannel net;
        BridgeHint hint;
        readonly Dictionary<Guid, Track> tracks = new();
        readonly Dictionary<string, TextureAtlasPosition> skins = new();
        readonly MeshData woodBuf = new(8192, 12288, false, true, true, true);
        readonly MeshData ropeBuf = new(8192, 12288, false, true, true, true);
        readonly float[] model = Mat4f.Create(), mvp = Mat4f.Create();

        // Live preview state while walking from Anchor A -> Anchor B
        BridgePreviewPacket preview;
        readonly Track previewTrack = new();

        // Aimed slat state
        ISpan aimedSpan;
        int aimedSlat = -1;

        public double RenderOrder => 0.465;
        public int RenderRange => 256;

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;
        // Subscribe before RopeWerks RopeTouch (0.6) so Bridge Anchor Post and Ctrl+RMB dismantle clicks are never stolen by single-cable CoilUp.
        public override double ExecuteOrder() => 0.55;

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (atlas == null) return;
            net = api.Network.GetChannel(BridgeSystem.ChannelName);
            net.SetMessageHandler<BridgePreviewPacket>(p => { preview = p?.Active == true ? p : null; if (preview == null) previewTrack.Drop(); });

            foreach (var s in new[] { EnumRenderStage.Opaque, EnumRenderStage.ShadowFar, EnumRenderStage.ShadowNear })
                api.Event.RegisterRenderer(this, s, "bridgewerks-spans");
            api.Event.MouseDown += OnMouseDown;
            api.Event.RegisterGameTickListener(TickAim, 40);
            api.Event.LevelFinalize += () => hint = new BridgeHint(capi);
        }

        // ------------------------------------------------------------ Client Aiming & Piece-by-Piece / Anchor Priority

        void TickAim(float dt)
        {
            if (capi?.World?.Player?.Entity is not { } me || atlas == null || hint == null) return;
            (aimedSpan, aimedSlat) = (null, -1);

            if (preview != null)
            {
                var pA = new Vec3d(preview.Ax, preview.Ay, preview.Az);
                var pB = PreviewTarget(me);
                double chord = pA.DistanceTo(pB);
                double needOne = Math.Round(chord * 1.06 + 0.15, 1);
                double needTwin = Math.Round(needOne * 2.0, 1);
                hint.Say(Lang.Get("bridgewerks:hint-preview", chord.ToString("0.#"), needOne.ToString("0.#"), needTwin.ToString("0.#")));
                return;
            }

            var slot = capi.World.Player.InventoryManager?.ActiveHotbarSlot;
            bool holdsDeck = DeckMaterial.TryMatch(slot?.Itemstack, out _);
            bool holdsAxe = slot?.Itemstack?.Collectible?.GetTool(slot) == EnumTool.Axe;
            if (!holdsDeck && !holdsAxe) { hint.Say(""); return; }

            var eye = me.Pos.XYZ.AddCopy(me.LocalEyePos.X, me.LocalEyePos.Y, me.LocalEyePos.Z);
            var view = me.Pos.GetViewVector();
            var look = new Vec3d(view.X, view.Y, view.Z);
            double reach = Math.Min(BridgeSystem.Reach, capi.World.Player.WorldData.PickingRange);
            double bestAway = reach;

            foreach (var sp in atlas.Spans)
            {
                if (sp.Spec.Style == SpanStyle.VBridge) continue;
                if (!sp.Nearest(eye, look, bestAway, out int slat, out _, out double away)) continue;
                if (holdsDeck && sp.Planks[slat]) continue;
                if (holdsAxe && !sp.Planks[slat]) continue;
                bestAway = away;
                aimedSpan = sp;
                aimedSlat = slat;
            }

            if (aimedSpan != null && aimedSlat >= 0)
                hint.Say(Lang.Get(holdsDeck ? "bridgewerks:hint-slat-place" : "bridgewerks:hint-slat-pry"));
            else hint.Say("");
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

            // 1. Anchor Post priority: intercept coils, plank-feed, and empty-hand tune/dismantle before RopeTouch can grab a backing cable knot!
            var bsel = capi.World.Player.CurrentBlockSelection ?? me.BlockSelection;
            if (bsel?.Position is { } bp && capi.World.BlockAccessor.GetBlock(bp) is BlockAnchor)
            {
                bool hasFreeCoil = stack?.Collectible is ItemCoil && ItemCoil.RopeOf(stack) == null;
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
                if (stack == null)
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
                // Tied coils, knives, chisels fall through natively to BlockAnchor / RopeTouch.
            }

            // 2. Protect bridge backing cables from accidental RopeWerks single-cable CoilUp: Ctrl+RMB on any span routes to clean bridge dismantle!
            if (ctrl && stack == null)
            {
                var eye = me.Pos.XYZ.AddCopy(me.LocalEyePos.X, me.LocalEyePos.Y, me.LocalEyePos.Z);
                var view = me.Pos.GetViewVector();
                var look = new Vec3d(view.X, view.Y, view.Z);
                double reach = Math.Min(BridgeSystem.Reach, capi.World.Player.WorldData.PickingRange);
                ISpan hitSpan = null;
                double best = reach;
                foreach (var sp in atlas.Spans)
                {
                    if (sp.Nearest(eye, look, best, out _, out _, out double away)) { best = away; hitSpan = sp; }
                }
                if (hitSpan != null)
                {
                    e.Handled = true;
                    net.SendPacket(new BridgeActPacket { What = BridgeAct.SpanDismantle, SpanId = hitSpan.Id.ToString("N") });
                    return;
                }
            }

            // 3. Piece-by-piece slat placement or axe prying on open/planked bays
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
        }

        Vec3d PreviewTarget(EntityPlayer me)
        {
            var bsel = capi.World.Player.CurrentBlockSelection ?? me.BlockSelection;
            if (bsel?.Position is { } bp && capi.World.BlockAccessor.GetBlock(bp) is BlockAnchor)
                return new Vec3d(bp.X + 0.5, bp.InternalY + 0.78, bp.Z + 0.5);
            return me.Pos.XYZ.AddCopy(0, 1.0, 0);
        }

        // ------------------------------------------------------------ 3D Dual-Atlas Batched Renderer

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
                return h;
            }
        }

        void BuildSpanMesh(ISpan sp, IReadOnlyList<Vec3d> lPts, IReadOnlyList<Vec3d> rPts, Track t)
        {
            var meta = SpanMeta.Unpack(sp.Note);
            var woodSkin = Skin(meta.DeckTexture);
            var ropeSkin = Skin(sp.Spec.Cable?.Texture ?? "ropewerks:rope/flax");
            woodBuf.Clear();
            ropeBuf.Clear();
            t.Origin = lPts[0].Clone();
            t.Wood.AtlasTexId = woodSkin.atlasTextureId;
            t.Rope.AtlasTexId = ropeSkin.atlasTextureId;

            int n = lPts.Count - 1;
            bool isVBridge = sp.Spec.Style == SpanStyle.VBridge;
            bool isLog = meta.DeckKind == "log";
            bool isBamboo = meta.DeckKind == "bamboo";
            double slatThick = isLog ? 0.14 : (isBamboo ? 0.08 : 0.095);

            // 1. Deck slats (woodBuf) + cable lashings (ropeBuf) for every intact planked station
            if (!isVBridge && rPts.Count == lPts.Count)
            {
                for (int i = 0; i < n; i++)
                {
                    if (!sp.Planks[i]) continue;
                    int boardsPerStation = isLog ? 2 : 3;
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

                        double boardDepth = (segLen / boardsPerStation) * (isBamboo ? 0.72 : 0.80);
                        var center = (pL + pR) * 0.5 + up * (slatThick * 0.45);
                        AddOrientedBox(woodBuf, center, right, up, fwd, w + 0.16, slatThick, boardDepth, woodSkin);

                        // Cleat ridge on steep inclined cliff spans
                        if (meta.Stepped && b == 0)
                            AddOrientedBox(woodBuf, center + up * (slatThick * 0.65), right, up, fwd, w * 0.88, 0.045, 0.075, woodSkin);

                        // Rope lashings at left and right cable tie points
                        if (b == 1 || (boardsPerStation == 2 && b == 0))
                        {
                            AddOrientedBox(ropeBuf, pL + up * (slatThick * 0.35), right, up, fwd, 0.105, slatThick + 0.06, 0.105, ropeSkin);
                            AddOrientedBox(ropeBuf, pR + up * (slatThick * 0.35), right, up, fwd, 0.105, slatThick + 0.06, 0.105, ropeSkin);
                        }
                    }
                }
            }

            // 2. Handrail ropes, end-post tie-ins, & vertical side-dropper cords (both catenary & Tibetan V-bridge!)
            if (sp.Spec.HasHandrails && sp.State == SpanState.Intact)
            {
                double hRail = sp.Spec.HandrailHeight > 0 ? sp.Spec.HandrailHeight : 1.05;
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
                        // Thick braided foot-rope & iconic V-slings every station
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

            // 3. Overhead Suspension Main Cables & Vertical Suspender Hangers (SpanStyle.Suspension)
            if (sp.Spec.Style == SpanStyle.Suspension && meta.Towers is { Length: >= 12 } tw)
            {
                var tAL = new Vec3d(tw[0], tw[1], tw[2]) - t.Origin;
                var tAR = new Vec3d(tw[3], tw[4], tw[5]) - t.Origin;
                var tBL = new Vec3d(tw[6], tw[7], tw[8]) - t.Origin;
                var tBR = new Vec3d(tw[9], tw[10], tw[11]) - t.Origin;
                double spanDist = tAL.DistanceTo(tBL);
                double overSag = GameMath.Clamp(spanDist * 0.10, 0.4, 8.0);
                double mainRad = Math.Max(0.068, (sp.Spec.Cable?.Thickness ?? 0.08) * 0.90);
                double hangRad = Math.Max(0.032, mainRad * 0.50);

                Vec3d Over(Vec3d a, Vec3d b, int idx)
                {
                    double s = (double)idx / n;
                    return Lerp(a, b, s) - new Vec3d(0, 4 * s * (1 - s) * overSag, 0);
                }

                // Tower-to-anchor backstays
                AddTubeSegment(ropeBuf, lPts[0] - t.Origin, tAL, mainRad, ropeSkin);
                AddTubeSegment(ropeBuf, rPts[0] - t.Origin, tAR, mainRad, ropeSkin);
                AddTubeSegment(ropeBuf, lPts[n] - t.Origin, tBL, mainRad, ropeSkin);
                AddTubeSegment(ropeBuf, rPts[n] - t.Origin, tBR, mainRad, ropeSkin);

                for (int i = 0; i < n; i++)
                {
                    var oL0 = Over(tAL, tBL, i); var oL1 = Over(tAL, tBL, i + 1);
                    var oR0 = Over(tAR, tBR, i); var oR1 = Over(tAR, tBR, i + 1);
                    AddTubeSegment(ropeBuf, oL0, oL1, mainRad, ropeSkin);
                    AddTubeSegment(ropeBuf, oR0, oR1, mainRad, ropeSkin);
                    if (i > 0)
                    {
                        AddTubeSegment(ropeBuf, lPts[i] - t.Origin, oL0, hangRad, ropeSkin);
                        AddTubeSegment(ropeBuf, rPts[i] - t.Origin, oR0, hangRad, ropeSkin);
                    }
                }
            }

            Upload(t.Wood, woodBuf);
            Upload(t.Rope, ropeBuf);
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
            previewTrack.Wood.Drop();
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
            foreach (var sp in spans)
            {
                var lPts = sp.LeftPoints;
                if (lPts.Count < 2) continue;
                var rPts = sp.RightPoints;
                if (lPts[lPts.Count / 2].SquareDistanceTo(cam.X, cam.Y, cam.Z) > RenderRange * RenderRange) continue;

                if (!tracks.TryGetValue(sp.Id, out var t)) tracks[sp.Id] = t = new Track();
                long sig = ComputeSignature(sp, lPts, rPts);
                if (sig != t.Sig || (t.Wood.Mesh == null && t.Rope.Mesh == null))
                {
                    t.Sig = sig;
                    BuildSpanMesh(sp, lPts, rPts, t);
                }
                if (t.Wood.Mesh != null || t.Rope.Mesh != null)
                {
                    if (!shadow && now - t.LitAt > 0.6)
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

            void DrawSlot(MeshSlot slot, Vec4f light, Vec3d origin)
            {
                if (slot.Mesh == null || slot.Mesh.Disposed) return;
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
                        prog.RgbaGlowIn = new Vec4f();
                    }
                    prog.RgbaLightIn = light;
                    prog.ModelMatrix = model;
                    prog.Tex2D = slot.AtlasTexId;
                    render.RenderMesh(slot.Mesh);
                }
            }

            foreach (var t in draw)
            {
                Mat4f.Identity(model);
                Mat4f.Translate(model, model, (float)(t.Origin.X - cam.X), (float)(t.Origin.Y - cam.Y), (float)(t.Origin.Z - cam.Z));
                DrawSlot(t.Wood, t.Light, t.Origin);
                DrawSlot(t.Rope, t.Light, t.Origin);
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
