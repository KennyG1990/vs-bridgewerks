using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using ProtoBuf;
using RopeWerks;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace BridgeWerks
{
    public enum BridgeAct { PlaceSlat = 1, PrySlat = 2, CancelPreview = 3, AnchorFeed = 4, AnchorTune = 5, AnchorDismantle = 6, SpanDismantle = 7, AnchorCoil = 8 }

    [ProtoContract]
    public sealed class BridgeActPacket
    {
        [ProtoMember(1)] public string SpanId;
        [ProtoMember(2)] public BridgeAct What;
        [ProtoMember(3)] public int SlatIndex;
        [ProtoMember(4)] public int Bx;
        [ProtoMember(5)] public int By;
        [ProtoMember(6)] public int Bz;
        [ProtoMember(7)] public bool Flag;
    }

    /// <summary>Server -> Client live ghost catenary preview while a player walks from Anchor A to Anchor B with a RopeWerks coil.</summary>
    [ProtoContract]
    public sealed class BridgePreviewPacket
    {
        [ProtoMember(1)] public bool Active;
        [ProtoMember(2)] public double Ax;
        [ProtoMember(3)] public double Ay;
        [ProtoMember(4)] public double Az;
        [ProtoMember(5)] public double Width;
        [ProtoMember(6)] public double CoilLength;
        [ProtoMember(7)] public string Texture;
        [ProtoMember(8)] public bool HasSecondCablePending;
    }

    /// <summary>Server & shared BridgeWerks controller: diegetic coil stringing, piece-by-piece + anchor-feed decking, tuning, repair, audio, and safe dismantle.</summary>
    public sealed class BridgeSystem : ModSystem
    {
        public const string ChannelName = "bridgewerks";
        public const double Reach = 6.0;

        ICoreServerAPI sapi;
        IServerNetworkChannel serverNet;
        public IAtlasPhysicsApi Atlas { get; private set; }

        sealed class StringingSession
        {
            public BlockPos AnchorA;
            public BlockPos PairedA;
            public RopeEnd EndAL, EndAR;
            public string CoilCode;
            public int Strands;
            public double Width;
            public Vec3d WorldA;
            public double CoilLength;
            public string Texture;
        }

        sealed class PendingFirstCable
        {
            public BlockPos AnchorA, AnchorB;
            public RopeEnd EndAL, EndAR, EndBL, EndBR;
            public RopeSpec Spec;
            public string CoilCode;
            public int Strands;
            public double Length;
            public double Width;
            public Guid PreviewRopeId;
        }

        readonly Dictionary<string, StringingSession> activeStringing = new();
        readonly List<PendingFirstCable> pendingFirstCables = new();
        readonly Dictionary<Guid, long> lastCreakMs = new();

        public override double ExecuteOrder() => 0.6;

        public override void Start(ICoreAPI api)
        {
            api.RegisterBlockClass("BridgeWerks.Anchor", typeof(BlockAnchor));
            api.RegisterBlockEntityClass("BridgeWerks.Anchor", typeof(AnchorEntity));
            api.RegisterBlockClass("BridgeWerks.Saddle", typeof(BlockSaddle));
            api.Network.RegisterChannel(ChannelName)
                .RegisterMessageType<BridgeActPacket>()
                .RegisterMessageType<BridgePreviewPacket>();
        }

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            Atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (Atlas == null)
            {
                api.Logger.Error("[bridgewerks] Atlas Core (atlasphysics) is missing; rope bridges disabled.");
                return;
            }
            serverNet = api.Network.GetChannel(ChannelName);
            serverNet.SetMessageHandler<BridgeActPacket>(OnClientAct);
            api.Event.RegisterGameTickListener(ServerTick, 250);
            api.Event.PlayerDisconnect += p => { if (p != null) activeStringing.Remove(p.PlayerUID); };

            Atlas.SpanBroke += OnSpanBroke;
            Atlas.SpanCableCut += OnSpanCableCut;
            Atlas.SpanEndCameOff += OnSpanEndCameOff;
        }

        public override void Dispose()
        {
            if (Atlas != null)
            {
                Atlas.SpanBroke -= OnSpanBroke;
                Atlas.SpanCableCut -= OnSpanCableCut;
                Atlas.SpanEndCameOff -= OnSpanEndCameOff;
            }
            activeStringing.Clear();
            pendingFirstCables.Clear();
            base.Dispose();
        }

        // ------------------------------------------------------------ Helpers

        void Sound(string name, Vec3d at, float range = 20, float pitch = 1f) =>
            sapi.World.PlaySoundAt(new AssetLocation("game:sounds/" + name), at.X, at.Y, at.Z, null, pitch, range);

        static void Tell(IServerPlayer p, string key, params object[] args) =>
            p.SendMessage(GlobalConstants.InfoLogChatGroup, Lang.GetL(p.LanguageCode ?? "en", "bridgewerks:" + key, args), EnumChatType.Notification);

        static void Err(IServerPlayer p, string key, params object[] args) =>
            p.SendIngameError("bridgewerks-" + key, Lang.GetL(p.LanguageCode ?? "en", "bridgewerks:" + key, args));

        Vec3d WorldOf(RopeEnd e) => e?.Tie switch
        {
            RopeTie.World => e.At,
            RopeTie.Body when Atlas?.GetBody(e.BodyId) is { } b => b.LocalToWorld(e.At),
            _ => null
        };

        RopeEnd AnchorEnd(BlockPos pos, Vec3d offsetLocal = null)
        {
            var off = offsetLocal ?? new Vec3d(0.5, 0.78, 0.5);
            if (Atlas.TryFindAboard(pos, out var body, out var cell))
                return RopeEnd.ToBody(body.Id, new Vec3d(cell.X + off.X, cell.Y + off.Y, cell.Z + off.Z), cell);
            return RopeEnd.ToWorld(new Vec3d(pos.X + off.X, pos.InternalY + off.Y, pos.Z + off.Z), pos.Copy());
        }

        /// <summary>Finds a nearby sibling anchor post/eyebolt (1-3 blocks away) for custom bridge widths.</summary>
        BlockPos FindSiblingAnchor(BlockPos pos)
        {
            var ba = sapi.World.BlockAccessor;
            BlockPos best = null;
            double bestDist = double.MaxValue;
            var probe = new BlockPos(pos.dimension);
            for (int dx = -3; dx <= 3; dx++)
                for (int dz = -3; dz <= 3; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    double d = Math.Sqrt(dx * dx + dz * dz);
                    if (d < 0.9 || d > 3.2) continue;
                    probe.Set(pos.X + dx, pos.Y, pos.Z + dz);
                    if (ba.GetBlock(probe) is BlockAnchor && d < bestDist)
                    {
                        bestDist = d;
                        best = probe.Copy();
                    }
                }
            return best;
        }

        /// <summary>Finds a Suspension Tower Saddle directly above an anchor (2 to 18 blocks overhead).</summary>
        Vec3d FindOverheadSaddle(BlockPos anchorPos)
        {
            var ba = sapi.World.BlockAccessor;
            var probe = new BlockPos(anchorPos.dimension);
            for (int dy = 2; dy <= 18; dy++)
            {
                probe.Set(anchorPos.X, anchorPos.Y + dy, anchorPos.Z);
                if (ba.GetBlock(probe) is BlockSaddle)
                    return WorldOf(AnchorEnd(probe, new Vec3d(0.5, 0.65, 0.5)));
            }
            return null;
        }

        public static IEnumerable<ISpan> FindSpansAt(IAtlasPhysicsApi atlas, BlockPos pos)
        {
            if (atlas == null || pos == null) yield break;
            bool Matches(RopeEnd e) => e != null && e.Cell != null &&
                ((e.Tie == RopeTie.World && e.Cell.X == pos.X && e.Cell.Y == pos.Y && e.Cell.Z == pos.Z) ||
                 (e.Tie == RopeTie.Body && atlas.TryFindAboard(pos, out var b, out var c) && e.BodyId == b.Id && e.Cell.X == c.X && e.Cell.Y == c.Y && e.Cell.Z == c.Z));
            foreach (var s in atlas.Spans)
            {
                if (Matches(s.ALeft) || Matches(s.ARight) || Matches(s.BLeft) || Matches(s.BRight))
                    yield return s;
            }
        }

        void SendPreview(IServerPlayer p, StringingSession sess)
        {
            if (serverNet == null || p == null) return;
            if (sess == null) { serverNet.SendPacket(new BridgePreviewPacket { Active = false }, p); return; }
            bool hasPending = pendingFirstCables.Any(pc => pc.AnchorA.Equals(sess.AnchorA) || pc.AnchorB.Equals(sess.AnchorA));
            serverNet.SendPacket(new BridgePreviewPacket
            {
                Active = true,
                Ax = sess.WorldA.X, Ay = sess.WorldA.Y, Az = sess.WorldA.Z,
                Width = sess.Width,
                CoilLength = sess.CoilLength,
                Texture = sess.Texture,
                HasSecondCablePending = hasPending
            }, p);
        }

        // ------------------------------------------------------------ 1. Diegetic RopeWerks Coil Stringing

        public bool OnAnchorCoil(IServerPlayer by, ItemSlot slot, BlockSelection sel, bool sneak)
        {
            if (Atlas == null || slot?.Itemstack?.Collectible is not ItemCoil coil) return false;
            if (coil.Ladder) { Err(by, "need-coil"); return true; }
            if (sel.Position.dimension == 0 && !sapi.World.Claims.TryAccess(by, sel.Position, EnumBlockAccessFlags.Use)) return false;

            double coilLen = ItemCoil.LengthOf(slot.Itemstack);
            int strands = ItemCoil.StrandsOf(slot.Itemstack);
            var spec = coil.SpecOf(slot.Itemstack);

            if (!activeStringing.TryGetValue(by.PlayerUID, out var sess))
            {
                // Start stringing from Anchor A
                var sibA = FindSiblingAnchor(sel.Position);
                var endA = AnchorEnd(sel.Position);
                var worldA = WorldOf(endA);
                if (worldA == null) return false;

                double width = 1.4;
                RopeEnd endAL = endA, endAR = endA;
                if (sibA != null)
                {
                    endAR = AnchorEnd(sibA);
                    var wSib = WorldOf(endAR);
                    if (wSib != null) width = GameMath.Clamp(worldA.DistanceTo(wSib), 0.9, 3.2);
                }

                sess = new StringingSession
                {
                    AnchorA = sel.Position.Copy(),
                    PairedA = sibA,
                    EndAL = endAL,
                    EndAR = endAR,
                    CoilCode = coil.Code.ToString(),
                    Strands = strands,
                    Width = width,
                    WorldA = worldA,
                    CoilLength = coilLen,
                    Texture = spec.Texture
                };
                activeStringing[by.PlayerUID] = sess;
                SendPreview(by, sess);
                Sound("effect/ropestretch", worldA);
                Tell(by, "start-string");
                return true;
            }

            // Finish stringing at Anchor B
            activeStringing.Remove(by.PlayerUID);
            SendPreview(by, null);

            if (sel.Position.Equals(sess.AnchorA) || (sess.PairedA != null && sel.Position.Equals(sess.PairedA)))
            {
                Err(by, "same-anchor");
                return true;
            }

            var endB = AnchorEnd(sel.Position);
            var worldB = WorldOf(endB);
            var worldA2 = WorldOf(sess.EndAL);
            if (worldA2 == null || worldB == null) return false;

            double chord = worldA2.DistanceTo(worldB);
            if (chord < 2.0) { Err(by, "too-close"); return true; }

            // Dynamic procedural cable length (no arbitrary cap!): natural ~6% initial sag
            double neededOne = Math.Round(chord * 1.06 + 0.15, 1);
            if (coilLen + 0.05 < neededOne)
            {
                Err(by, "too-short", coilLen.ToString("0.#"), neededOne.ToString("0.#"));
                return true;
            }

            // Determine elevation slope (for stepped cleated cliff bridges)
            double dy = Math.Abs(worldB.Y - worldA2.Y);
            double horiz = Math.Max(0.1, Math.Sqrt((worldB.X - worldA2.X) * (worldB.X - worldA2.X) + (worldB.Z - worldA2.Z) * (worldB.Z - worldA2.Z)));
            bool stepped = dy / horiz > 0.28;

            // Option A: Sneak + RMB => Instant Tibetan 3-Rope V-Bridge (single foot-rope)
            if (sneak)
            {
                var meta = new SpanMeta
                {
                    DeckKind = "vbridge",
                    DeckTexture = spec.Texture,
                    CoilCode = coil.Code.ToString(),
                    CoilStrands = strands,
                    CoilBlocksPerSide = neededOne,
                    Stepped = stepped,
                    ItemsPerSlat = 0
                };
                var spanSpec = new SpanSpec
                {
                    Kind = "bridgewerks:vbridge",
                    Style = SpanStyle.VBridge,
                    Width = 0.42,
                    SlatKgPerBlock = 0,
                    MaxSlopeCos = stepped ? 0.55 : 0.68,
                    HasHandrails = true,
                    HandrailHeight = 1.1,
                    Cable = spec
                };
                var sp = Atlas.AddSpan(spanSpec, sess.EndAL, sess.EndAL, endB, endB, neededOne);
                if (sp != null)
                {
                    sp.Note = meta.Pack();
                    ConsumeCoil(by, slot, coil, coilLen, neededOne, strands);
                    Sound("effect/ropestretch", worldB);
                    Tell(by, "vbridge-created", neededOne.ToString("0.#"));
                }
                return true;
            }

            // Compute left & right anchors across width (either from paired anchors or perpendicular to span axis)
            ComputePairedEnds(sess.AnchorA, sess.PairedA, sel.Position, FindSiblingAnchor(sel.Position), worldA2, worldB, sess.Width,
                out var aL, out var aR, out var bL, out var bR, out double actualWidth);

            // Detect overhead Suspension Tower Saddles above Anchor A & Anchor B!
            var tA = FindOverheadSaddle(sess.AnchorA);
            var tB = FindOverheadSaddle(sel.Position);
            List<Vec3d> towers = null;
            if (tA != null && tB != null)
            {
                var wAL = WorldOf(aL); var wAR = WorldOf(aR);
                var wBL = WorldOf(bL); var wBR = WorldOf(bR);
                var offA = wAR - wAL; var offB = wBR - wBL;
                towers = new List<Vec3d> { tA.AddCopy(-offA.X * 0.5, 0, -offA.Z * 0.5), tA.AddCopy(offA.X * 0.5, 0, offA.Z * 0.5), tB.AddCopy(-offB.X * 0.5, 0, -offB.Z * 0.5), tB.AddCopy(offB.X * 0.5, 0, offB.Z * 0.5) };
            }

            // Suspension bridges hang on flatter decks (~1.5% slack) supported by overhead tower cables, whereas free catenary spans sag ~6%.
            double deckSpanLen = towers is { Count: >= 4 } ? Math.Round(chord * 1.015 + 0.08, 1) : neededOne;

            // Check if a first cable is already pending between these anchors
            var pending = pendingFirstCables.FirstOrDefault(pc =>
                (pc.AnchorA.Equals(sess.AnchorA) && pc.AnchorB.Equals(sel.Position)) ||
                (pc.AnchorA.Equals(sel.Position) && pc.AnchorB.Equals(sess.AnchorA)));

            if (pending != null)
            {
                pendingFirstCables.Remove(pending);
                if (pending.PreviewRopeId != Guid.Empty) Atlas.RemoveRope(pending.PreviewRopeId);
                double len = towers is { Count: >= 4 } ? deckSpanLen : Math.Max(pending.Length, neededOne);
                CreateDeckSpan(by, slot, coil, coilLen, neededOne, strands, spec, aL, aR, bL, bR, len, actualWidth, stepped, towers);
                return true;
            }

            // If single coil is long enough for BOTH twin cables, string both in one smooth gesture!
            double neededTwin = Math.Round(neededOne * 2.0, 1);
            if (coilLen + 0.05 >= neededTwin)
            {
                CreateDeckSpan(by, slot, coil, coilLen, neededTwin, strands, spec, aL, aR, bL, bR, deckSpanLen, actualWidth, stepped, towers);
                return true;
            }

            // Otherwise string the 1st cable and remember it until the player strings the 2nd coil!
            var previewRope = Atlas.AddRope(spec, aL, bL, neededOne, neededOne);
            pendingFirstCables.Add(new PendingFirstCable
            {
                AnchorA = sess.AnchorA,
                AnchorB = sel.Position.Copy(),
                EndAL = aL, EndAR = aR, EndBL = bL, EndBR = bR,
                Spec = spec,
                CoilCode = coil.Code.ToString(),
                Strands = strands,
                Length = neededOne,
                Width = actualWidth,
                PreviewRopeId = previewRope?.Id ?? Guid.Empty
            });
            ConsumeCoil(by, slot, coil, coilLen, neededOne, strands);
            Sound("effect/ropestretch", worldB);
            Tell(by, "first-cable-strung", neededOne.ToString("0.#"));
            return true;
        }

        void CreateDeckSpan(IServerPlayer by, ItemSlot slot, ItemCoil coil, double coilLen, double consumeBlocks, int strands, RopeSpec cableSpec,
            RopeEnd aL, RopeEnd aR, RopeEnd bL, RopeEnd bR, double spanLength, double width, bool stepped, List<Vec3d> towers)
        {
            bool isSuspension = towers is { Count: >= 4 };
            var spanSpec = new SpanSpec
            {
                Kind = isSuspension ? "bridgewerks:suspension" : "bridgewerks:catenary",
                Style = isSuspension ? SpanStyle.Suspension : SpanStyle.Deck,
                Width = width,
                SlatKgPerBlock = 18.0 * (width / 1.4),
                MaxSlopeCos = stepped ? 0.55 : 0.68,
                HasHandrails = true,
                HandrailHeight = 1.05,
                Cable = cableSpec
            };

            // Start unplanked so the player can tune sag first, then lash planks by hand OR feed from either anchor!
            int stations = Math.Max(3, (int)Math.Ceiling(spanLength / 0.95));
            var emptyPlanks = new bool[stations];
            var sp = Atlas.AddSpan(spanSpec, aL, aR, bL, bR, spanLength, emptyPlanks, towers);
            if (sp == null) return;

            var meta = new SpanMeta
            {
                DeckKind = "plank",
                DeckTexture = "game:block/wood/planks/oak1",
                DeckItemCode = "game:plank-oak",
                CoilCode = coil.Code.ToString(),
                CoilStrands = strands,
                CoilBlocksPerSide = spanLength,
                Stepped = stepped,
                ItemsPerSlat = width > 2.0 ? 3 : (width > 1.2 ? 2 : 1),
                Towers = towers?.SelectMany(t => new[] { t.X, t.Y, t.Z }).ToArray()
            };
            sp.Note = meta.Pack();

            ConsumeCoil(by, slot, coil, coilLen, consumeBlocks, strands);
            var endPos = WorldOf(bL) ?? by.Entity.Pos.XYZ;
            Sound("effect/ropestretch", endPos);
            Tell(by, isSuspension ? "suspension-created" : "deck-created", spanLength.ToString("0.#"), width.ToString("0.#"));
        }

        void ComputePairedEnds(BlockPos posA, BlockPos sibA, BlockPos posB, BlockPos sibB, Vec3d wA, Vec3d wB, double defaultWidth,
            out RopeEnd aL, out RopeEnd aR, out RopeEnd bL, out RopeEnd bR, out double width)
        {
            Vec3d fwd = wB - wA;
            Vec3d side = new Vec3d(-fwd.Z, 0, fwd.X);
            double sl = side.Length();
            side = sl > 1e-5 ? side * (1.0 / sl) : new Vec3d(1, 0, 0);

            if (sibA != null && sibB != null)
            {
                aL = AnchorEnd(posA); aR = AnchorEnd(sibA);
                var eB1 = AnchorEnd(posB); var eB2 = AnchorEnd(sibB);
                var vA = WorldOf(aR) - WorldOf(aL);
                var vB = WorldOf(eB2) - WorldOf(eB1);
                // Keep left/right uncrossed
                if (vA.Dot(vB) < 0) (bL, bR) = (eB2, eB1); else (bL, bR) = (eB1, eB2);
                width = GameMath.Clamp((vA.Length() + vB.Length()) * 0.5, 0.9, 3.2);
                return;
            }

            width = GameMath.Clamp(defaultWidth, 1.0, 3.0);
            double hw = width * 0.5;
            aL = AnchorEnd(posA, new Vec3d(0.5 - side.X * hw, 0.78, 0.5 - side.Z * hw));
            aR = AnchorEnd(posA, new Vec3d(0.5 + side.X * hw, 0.78, 0.5 + side.Z * hw));
            bL = AnchorEnd(posB, new Vec3d(0.5 - side.X * hw, 0.78, 0.5 - side.Z * hw));
            bR = AnchorEnd(posB, new Vec3d(0.5 + side.X * hw, 0.78, 0.5 + side.Z * hw));
        }

        void ConsumeCoil(IServerPlayer by, ItemSlot slot, ItemCoil coil, double hadLen, double usedLen, int strands)
        {
            if (by.WorldData.CurrentGameMode == EnumGameMode.Creative) return;
            double rem = Math.Round(hadLen - usedLen, 1);
            if (rem >= 0.5)
            {
                slot.Itemstack = coil.Roll(rem, strands);
            }
            else slot.Itemstack = null;
            slot.MarkDirty();
        }

        // ------------------------------------------------------------ 2. Anchor Feed Decking (Slide slats out from either anchor)

        public bool OnAnchorFeedDeck(IServerPlayer by, ItemSlot slot, BlockSelection sel)
        {
            if (Atlas == null || !DeckMaterial.TryMatch(slot?.Itemstack, out var mat)) return false;
            var span = FindSpansAt(Atlas, sel.Position).FirstOrDefault(s => s.Spec.Style != SpanStyle.VBridge && s.State == SpanState.Intact);
            if (span == null) return false;

            // Decide whether this anchor is end A (fill 0..N-1) or end B (fill N-1..0)
            bool fromA = (span.ALeft.Cell != null && span.ALeft.Cell.Equals(sel.Position)) ||
                         (span.ARight.Cell != null && span.ARight.Cell.Equals(sel.Position));
            int nextIdx = -1;
            if (fromA)
            {
                for (int i = 0; i < span.Stations; i++) if (!span.Planks[i]) { nextIdx = i; break; }
            }
            else
            {
                for (int i = span.Stations - 1; i >= 0; i--) if (!span.Planks[i]) { nextIdx = i; break; }
            }
            if (nextIdx < 0) { Tell(by, "bridge-full"); return true; }

            return LashSlat(by, slot, span, nextIdx, mat);
        }

        bool LashSlat(IServerPlayer by, ItemSlot slot, ISpan span, int slatIndex, DeckMaterial mat)
        {
            if (slatIndex < 0 || slatIndex >= span.Stations || span.Planks[slatIndex]) return false;
            var meta = SpanMeta.Unpack(span.Note);
            int cost = Math.Max(1, span.Spec.Width > 2.0 ? mat.BaseItemsPerSlat + 1 : mat.BaseItemsPerSlat);
            bool creative = by.WorldData.CurrentGameMode == EnumGameMode.Creative;
            if (!creative && (slot.Itemstack == null || slot.Itemstack.StackSize < cost))
            {
                Err(by, "need-planks");
                return true;
            }

            if (!creative)
            {
                slot.TakeOut(cost);
                slot.MarkDirty();
            }

            // Record placed wood/bamboo/log look in metadata
            meta.DeckKind = mat.Kind;
            meta.DeckTexture = mat.Texture;
            meta.DeckItemCode = mat.ItemCode;
            meta.ItemsPerSlat = cost;
            span.Note = meta.Pack();

            Atlas.SetSpanSlat(span.Id, slatIndex, true);
            span.SampleSurface((slatIndex + 0.5) / span.Stations, 0, out var at, out _, out _);
            Sound("block/planks", at, 16, 0.95f + (float)(sapi.World.Rand.NextDouble() * 0.12));

            int count = span.Planks.Count(p => p);
            Tell(by, "slat-placed", count, span.Stations);
            return true;
        }

        // ------------------------------------------------------------ 3. Sag Tuning & Safe Unoccupied Dismantle

        public bool OnAnchorTune(IServerPlayer by, BlockSelection sel, bool slacken)
        {
            if (Atlas == null) return false;
            var span = FindSpansAt(Atlas, sel.Position).FirstOrDefault(s => s.State == SpanState.Intact);
            if (span == null) return false;

            var wA = WorldOf(span.ALeft); var wB = WorldOf(span.BLeft);
            if (wA == null || wB == null) return false;
            double chord = wA.DistanceTo(wB);
            double step = Math.Max(0.25, chord * 0.015);
            double target = slacken ? span.Length + step : span.Length - step;

            if (!slacken && target < chord * 1.008) { Err(by, "taut-limit"); return true; }
            if (slacken && target > chord * 1.45) { Err(by, "slack-limit"); return true; }

            Atlas.SetSpanLength(span.Id, Math.Round(target, 2));
            Sound("effect/ropestretch", wA, 14);
            Tell(by, slacken ? "slackened" : "tightened", target.ToString("0.#"));
            return true;
        }

        public bool OnAnchorDismantle(IServerPlayer by, BlockSelection sel)
        {
            if (Atlas == null) return false;
            if (sel.Position.dimension == 0 && !sapi.World.Claims.TryAccess(by, sel.Position, EnumBlockAccessFlags.Use)) return false;

            // Cancel pending first cable if any
            var pending = pendingFirstCables.FirstOrDefault(pc => pc.AnchorA.Equals(sel.Position) || pc.AnchorB.Equals(sel.Position));
            if (pending != null)
            {
                pendingFirstCables.Remove(pending);
                if (pending.PreviewRopeId != Guid.Empty) Atlas.RemoveRope(pending.PreviewRopeId);
                GiveBackCoil(by, pending.CoilCode, pending.Length, pending.Strands);
                Tell(by, "dismantled");
                return true;
            }

            var span = FindSpansAt(Atlas, sel.Position).FirstOrDefault();
            if (span == null) return false;
            return DismantleSpan(by, span);
        }

        public bool DismantleSpan(IServerPlayer by, ISpan span)
        {
            if (Atlas == null || span == null) return false;
            foreach (var e in new[] { span.ALeft, span.ARight, span.BLeft, span.BRight })
                if (e is { Tie: RopeTie.World, Cell: { } c } && c.dimension == 0 && !sapi.World.Claims.TryAccess(by, c, EnumBlockAccessFlags.Use)) return false;

            // Safety check: refuse to delete a bridge while anyone is standing on it!
            if (IsSpanOccupied(span))
            {
                Err(by, "occupied-dismantle");
                return true;
            }

            var meta = SpanMeta.Unpack(span.Note);
            int plankCount = span.Spec.Style == SpanStyle.VBridge ? 0 : span.Planks.Count(p => p);
            int cables = span.Spec.Style == SpanStyle.VBridge ? 1 : 2;
            var dropAt = WorldOf(span.ALeft) ?? by.Entity.Pos.XYZ;

            Atlas.RemoveSpan(span.Id);

            if (by.WorldData.CurrentGameMode != EnumGameMode.Creative)
            {
                // Return coils
                for (int c = 0; c < cables; c++)
                    GiveBackCoil(by, meta.CoilCode, meta.CoilBlocksPerSide > 0 ? meta.CoilBlocksPerSide : span.Length, meta.CoilStrands);

                // Return lashed planks/bamboo/logs
                int totalItems = plankCount * Math.Max(1, meta.ItemsPerSlat);
                if (totalItems > 0 && !string.IsNullOrEmpty(meta.DeckItemCode))
                {
                    CollectibleObject obj = (CollectibleObject)sapi.World.GetItem(new AssetLocation(meta.DeckItemCode))
                        ?? sapi.World.GetBlock(new AssetLocation(meta.DeckItemCode));
                    if (obj != null)
                    {
                        while (totalItems > 0)
                        {
                            int take = Math.Min(totalItems, obj.MaxStackSize);
                            var st = new ItemStack(obj, take);
                            if (!by.InventoryManager.TryGiveItemstack(st, true))
                                sapi.World.SpawnItemEntity(st, dropAt.AddCopy(0, 0.5, 0));
                            totalItems -= take;
                        }
                    }
                }
            }

            Sound("effect/ropestretch", dropAt);
            Tell(by, "dismantled");
            return true;
        }

        void GiveBackCoil(IServerPlayer by, string code, double blocks, int strands)
        {
            if (string.IsNullOrEmpty(code) || blocks < 0.5) return;
            if (sapi.World.GetItem(new AssetLocation(code)) is not ItemCoil coil) return;
            var st = coil.Roll(Math.Min(ItemCoil.Longest, blocks), Math.Clamp(strands, 1, ItemCoil.MostStrands));
            if (!by.InventoryManager.TryGiveItemstack(st, true))
                sapi.World.SpawnItemEntity(st, by.Entity.Pos.XYZ.AddCopy(0, 0.5, 0));
        }

        bool IsSpanOccupied(ISpan span)
        {
            foreach (var p in sapi.World.AllOnlinePlayers)
            {
                if (p?.Entity is not { Alive: true } e) continue;
                var pts = span.LeftPoints;
                var rpts = span.RightPoints;
                for (int i = 0; i < pts.Count; i++)
                {
                    var mid = (pts[i] + rpts[i]) * 0.5;
                    if (mid.SquareDistanceTo(e.Pos.X, e.Pos.Y, e.Pos.Z) < 2.2 * 2.2) return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------ 4. Piece-by-Piece Slat Placement & Axe Pry (Client -> Server)

        void OnClientAct(IServerPlayer by, BridgeActPacket pkt)
        {
            if (by?.Entity == null || !by.Entity.Alive || Atlas == null || pkt == null) return;
            if (pkt.What == BridgeAct.CancelPreview)
            {
                activeStringing.Remove(by.PlayerUID);
                SendPreview(by, null);
                Tell(by, "cancelled");
                return;
            }
            if (pkt.What is BridgeAct.AnchorFeed or BridgeAct.AnchorTune or BridgeAct.AnchorDismantle or BridgeAct.AnchorCoil)
            {
                var pos = new BlockPos(pkt.Bx, pkt.By, pkt.Bz);
                if (pos.ToVec3d().Add(0.5, 0.5, 0.5).DistanceTo(by.Entity.Pos.XYZ.AddCopy(0, 1.5, 0)) > Math.Min(by.WorldData.PickingRange, Reach) + 2.5) return;
                if (sapi.World.BlockAccessor.GetBlock(pos) is not BlockAnchor) return;
                var sel = new BlockSelection { Position = pos, Face = BlockFacing.UP };
                if (pkt.What == BridgeAct.AnchorCoil) OnAnchorCoil(by, by.InventoryManager.ActiveHotbarSlot, sel, pkt.Flag);
                else if (pkt.What == BridgeAct.AnchorFeed) OnAnchorFeedDeck(by, by.InventoryManager.ActiveHotbarSlot, sel);
                else if (pkt.What == BridgeAct.AnchorTune) OnAnchorTune(by, sel, pkt.Flag);
                else OnAnchorDismantle(by, sel);
                return;
            }
            if (pkt.What == BridgeAct.SpanDismantle)
            {
                if (!Guid.TryParse(pkt.SpanId ?? "", out var dsid) || Atlas.GetSpan(dsid) is not { } dspan) return;
                DismantleSpan(by, dspan);
                return;
            }
            if (!Guid.TryParse(pkt.SpanId ?? "", out var sid) || Atlas.GetSpan(sid) is not { } span) return;
            if (pkt.SlatIndex < 0 || pkt.SlatIndex >= span.Stations) return;

            span.SampleSurface((pkt.SlatIndex + 0.5) / span.Stations, 0, out var at, out _, out _);
            var eye = by.Entity.Pos.XYZ.AddCopy(0, 1.5, 0);
            if (at.DistanceTo(eye) > Math.Min(by.WorldData.PickingRange, Reach) + 2.5) return;

            var slot = by.InventoryManager.ActiveHotbarSlot;
            if (pkt.What == BridgeAct.PlaceSlat)
            {
                if (span.Spec.Style == SpanStyle.VBridge || span.State != SpanState.Intact) return;
                if (DeckMaterial.TryMatch(slot?.Itemstack, out var mat))
                    LashSlat(by, slot, span, pkt.SlatIndex, mat);
            }
            else if (pkt.What == BridgeAct.PrySlat)
            {
                if (span.Spec.Style == SpanStyle.VBridge || !span.Planks[pkt.SlatIndex]) return;
                if (slot?.Itemstack?.Collectible?.GetTool(slot) != EnumTool.Axe) return;
                Atlas.SetSpanSlat(span.Id, pkt.SlatIndex, false);
                if (by.WorldData.CurrentGameMode != EnumGameMode.Creative)
                {
                    slot.Itemstack.Collectible.DamageItem(sapi.World, by.Entity, slot);
                    slot.MarkDirty();
                    var meta = SpanMeta.Unpack(span.Note);
                    if (!string.IsNullOrEmpty(meta.DeckItemCode))
                    {
                        CollectibleObject obj = (CollectibleObject)sapi.World.GetItem(new AssetLocation(meta.DeckItemCode))
                            ?? sapi.World.GetBlock(new AssetLocation(meta.DeckItemCode));
                        if (obj != null)
                        {
                            var st = new ItemStack(obj, Math.Max(1, meta.ItemsPerSlat));
                            if (!by.InventoryManager.TryGiveItemstack(st, true))
                                sapi.World.SpawnItemEntity(st, at.AddCopy(0, 0.4, 0));
                        }
                    }
                }
                Sound("block/planks", at, 16, 0.8f);
                Tell(by, "slat-removed", span.Planks.Count(p => p), span.Stations);
            }
        }

        // ------------------------------------------------------------ 5. Strain Audio & Physics Events

        void ServerTick(float dt)
        {
            if (Atlas == null) return;
            long now = sapi.World.ElapsedMilliseconds;
            foreach (var sp in Atlas.Spans)
            {
                if (sp.State != SpanState.Intact || sp.Strain < 0.62) continue;
                if (lastCreakMs.TryGetValue(sp.Id, out long prev) && now - prev < (sp.Strain > 0.85 ? 700 : 1600)) continue;
                lastCreakMs[sp.Id] = now;
                var pts = sp.LeftPoints;
                var mid = pts[pts.Count / 2];
                Sound("block/woodcreak_1", mid, 24, 0.85f + (float)Math.Min(0.4, (sp.Strain - 0.6) * 0.9));
            }
            // Cancel preview if player put away their RopeWerks coil
            foreach (var uid in activeStringing.Keys.ToList())
            {
                if (sapi.World.PlayerByUid(uid) is not IServerPlayer sp || sp.InventoryManager?.ActiveHotbarSlot?.Itemstack?.Collectible is not ItemCoil)
                {
                    activeStringing.Remove(uid);
                    if (sapi.World.PlayerByUid(uid) is IServerPlayer online) SendPreview(online, null);
                }
            }
        }

        void OnSpanBroke(ISpan sp)
        {
            var pts = sp.LeftPoints;
            var mid = pts[pts.Count / 2];
            Sound("effect/roperip", mid, 36);
            Sound("block/woodcreak_1", mid, 32, 0.7f);
        }

        void OnSpanCableCut(ISpan sp, bool rightSide)
        {
            var pts = rightSide ? sp.RightPoints : sp.LeftPoints;
            var mid = pts[pts.Count / 2];
            Sound(sp.Spec.Cable?.Chain == true ? "effect/anvilhit1" : "effect/roperip", mid, 32);
        }

        void OnSpanEndCameOff(ISpan sp, int corner)
        {
            var pts = sp.LeftPoints;
            if (pts.Count > 0) Sound("effect/ropestretch", pts[corner < 2 ? 0 : pts.Count - 1], 24);
        }
    }
}
