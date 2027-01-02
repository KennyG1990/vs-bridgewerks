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
    public enum BridgeAct { PlaceSlat = 1, PrySlat = 2, CancelPreview = 3, AnchorFeed = 4, AnchorTune = 5, AnchorDismantle = 6, SpanDismantle = 7, AnchorCoil = 8, ToggleLantern = 9, AnchorTie = 10 }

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
        /// <summary>What one cable bears made fast at both ends, how much it gives by then, and what a block of it weighs.</summary>
        [ProtoMember(9)] public double Breaks;
        [ProtoMember(10)] public double Stretch;
        [ProtoMember(11)] public double KgPerBlock;
        /// <summary>The bank it was begun at has both of its posts. Aboard a ship the client cannot look for itself.</summary>
        [ProtoMember(12)] public bool Pair;
        /// <summary>A bridge at the first post hangs on one of its ropes, and so many blocks of this one go in the place of the other.</summary>
        [ProtoMember(13)] public double Mends;
        /// <summary>Which rope that has to be, and where the bridge is tied on the other side.</summary>
        [ProtoMember(14)] public string MendsKind;
        [ProtoMember(15)] public int MendsStrands;
        [ProtoMember(16)] public bool MendsSpliced;
        [ProtoMember(17)] public double Mx;
        [ProtoMember(18)] public double My;
        [ProtoMember(19)] public double Mz;
    }

    /// <summary>Server & shared BridgeWerks controller: diegetic coil stringing (with multi-coil auto-splicing), grand suspension towers & backstays, piece-by-piece + anchor-feed decking, deck lanterns, tuning, repair, audio, and safe dismantle.</summary>
    public sealed class BridgeSystem : ModSystem
    {
        public const string ChannelName = "bridgewerks";
        public const double Reach = 6.0;
        const int MaxTowerScanHeight = 64;
        const int MinBackstayDist = 4;
        const int MaxBackstayDist = 48;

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
            public RopeSpec Cable;
            /// <summary>The saddles over the first bank. A long bridge arrives where that bank is not loaded any more.</summary>
            public readonly Dictionary<BlockPos, (BlockPos On, Vec3d At, bool Grand, string Paint)> Saddles = new();
        }

        /// <summary>Written on a rope that is the first cable of a bridge. The rope itself remembers it, so it is still known after a restart, and forgotten when somebody coils the rope up.</summary>
        const string FirstCable = "bridgewerks:first";

        readonly Dictionary<string, StringingSession> activeStringing = new();
        readonly Dictionary<Guid, long> lastCreakMs = new();

        public override double ExecuteOrder() => 0.6;

        public override void Start(ICoreAPI api)
        {
            api.RegisterBlockClass("BridgeWerks.Anchor", typeof(BlockAnchor));
            api.RegisterBlockEntityClass("BridgeWerks.Anchor", typeof(AnchorEntity));
            api.RegisterBlockBehaviorClass("BridgeWerks.PostPair", typeof(PostPair));
            api.RegisterBlockClass("BridgeWerks.PairPart", typeof(BlockPairPart));
            api.RegisterBlockClass("BridgeWerks.Saddle", typeof(BlockSaddle));
            api.RegisterBlockClass("BridgeWerks.GrandSaddle", typeof(BlockGrandSaddle));
            api.RegisterBlockClass("BridgeWerks.Anchorage", typeof(BlockAnchorage));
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
            Atlas.SpanTowerGaveWay += OnSpanTowerGaveWay;
        }

        public override void Dispose()
        {
            if (Atlas != null)
            {
                Atlas.SpanBroke -= OnSpanBroke;
                Atlas.SpanCableCut -= OnSpanCableCut;
                Atlas.SpanEndCameOff -= OnSpanEndCameOff;
                Atlas.SpanTowerGaveWay -= OnSpanTowerGaveWay;
            }
            activeStringing.Clear();
            watched.Clear();
            base.Dispose();
        }

        // ------------------------------------------------------------ Helpers

        void Sound(string name, Vec3d at, float range = 20, float pitch = 1f, float volume = 1f) =>
            sapi.World.PlaySoundAt(new AssetLocation("game:sounds/" + name), at.X, at.Y, at.Z, null, pitch, range, volume);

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

        /// <summary>How high above its foot a post holds a rope: a single one at its top, the stays of a tower just under its cleats, a level deck just above its base, and one that drops behind its post so that it begins no higher than a slab.</summary>
        internal const double KnotY = 0.78, CleatY = 0.54, LowY = 0.18, HighY = 0.45;

        /// <summary>The highest end of a deck that Atlas Core still lifts feet onto from the ground: with its planks .74. And how much of the drop behind it is left over for the step off: with the planks .45, and the game steps .6.</summary>
        internal const double MostY = 0.68, StepY = 0.51;
        /// <summary>How much of their slack the ropes of a deck keep at least when they are strung flatter for that step.</summary>
        internal const double Flattest = .75;
        /// <summary>How much higher than that the step off may still be, before the end goes back to the top of its post and one jumps both ways. Ropes of reed give more than those of flax and need it.</summary>
        internal const double Room = .1;

        /// <summary>
        /// How far below the end of a rope the deck hangs, that far on the way to the other bank, with a load there and its own weight all along. The rope has a length and gives a little, and the sag follows from that.
        /// On a slope the same rope hangs deeper below the line between its ends. Between towers a deck hangs from the main cable and is level.
        /// </summary>
        /// <param name="load">in blocks of this bridge</param>
        /// <param name="kg">what a block of this bridge weighs</param>
        /// <param name="give">how much longer its ropes get for every kilogram they pull with</param>
        internal static double Drop(double at, double load, double flat, double rise, double length, bool towers, double kg, double give)
        {
            double chord = Math.Sqrt(flat * flat + rise * rise), lean = flat / chord; at = Math.Min(at, flat / 2); if (towers) return -at * rise / flat;
            double m = at * (flat - at), shear = flat * flat * flat / 12 / (lean * lean) + load * load * m / flat + load * m / lean, pull = 1, now = length;
            for (int i = 0; i < 3; i++) { pull = Math.Sqrt(lean * lean * lean * shear / (2 * Math.Max(1e-6, now - chord))); now = length * (1 + give * kg * pull / lean); }
            return (m / 2 / lean + load * m / flat) / pull - at * rise / flat;
        }

        /// <summary>How far in front of a post the ground ends on the way to the other bank: half a block when it stands at the very edge. Nobody looks further than four.</summary>
        double Edge(BlockPos post, double x, double z)
        {
            if (Atlas.TryFindAboard(post, out var ship, out _)) { var way = ship.DirectionToLocal(new Vec3d(x, 0, z)); (x, z) = (way.X, way.Z); }
            double all = Math.Sqrt(x * x + z * z), far = .5; if (all < 1e-6 || !Loaded(post)) return far;
            while (far < 4 && Ground(new BlockPos(post.X + (int)Math.Floor(.5 + x / all * (far + .01)), post.Y - 1, post.Z + (int)Math.Floor(.5 + z / all * (far + .01)), post.dimension))) far += .25;
            return far;
        }

        bool Ground(BlockPos p) => sapi.World.BlockAccessor.GetBlock(p).GetCollisionBoxes(sapi.World.BlockAccessor, p)?.Any(b => b.Y2 > .9) == true;

        /// <summary>
        /// Takes the ends of a deck from the tops of their posts down to where nobody has to jump, neither onto it nor off again, and says how long its ropes are then. A rope that sags drops steeply behind its post, by about .3 to the edge of the bank half a block on,
        /// and there the planks still lie just above the ground. The further behind the edge the post stands, and the steeper it goes down, the more it drops. Whoever steps off there stands half a body in front of the bank and presses the deck down. So their step
        /// counts first. Where it would still be too high the ropes hang a little flatter, by up to a quarter of their slack. Where that is not enough either, the end stays at the top of its post, and there one jumps.
        /// </summary>
        /// <param name="kg">what a block of this bridge weighs, ropes and deck</param>
        double Lower(double length, bool towers, double kg, int ropes, RopeSpec cable, RopeEnd[] near, RopeEnd[] far)
        {
            var (a, b) = (WorldOf(near[0]), WorldOf(far[0])); double x = b.X - a.X, z = b.Z - a.Z, rise = b.Y - a.Y, flat = Math.Max(.1, Math.Sqrt(x * x + z * z)), chord = Math.Sqrt(flat * flat + rise * rise), full = length;
            // Somebody on foot weighs 65 kg in Atlas Core, and a bag adds nothing.
            double walker = 65 / kg, give = cable.Stretch * Rigger.Gravity / Math.Max(1, ropes * cable.Breaks);
            double? Ends(RopeEnd e, int way)
            {
                var post = e.Tie == RopeTie.Body ? Atlas.LivePos(e.BodyId, e.Cell.X, e.Cell.Y, e.Cell.Z) : e.Cell; if (post == null) return .5;
                // An eyebolt in the face of a cliff has no ground at its foot. One comes from the top of the cliff, a block higher.
                return Loaded(post) && sapi.World.BlockAccessor.GetBlock(post) is BlockAnchor { IsEyebolt: true } && !Ground(post.DownCopy()) ? null : Edge(post, way * x, way * z);
            }
            var ends = near.Select(e => (Way: 1, Edge: Ends(e, 1))).Concat(far.Select(e => (Way: -1, Edge: Ends(e, -1)))).ToArray();
            double Off(double edge, int way, double rope) => Drop(edge + .3, walker, flat, way * rise, rope, towers, kg, give) - StepY;
            foreach (var (way, edge) in ends)
            {
                double Slack(double part) => chord + (full - chord) * part; if (towers || edge is not { } bank || Off(bank, way, full) <= MostY || Off(bank, way, Slack(Flattest)) > MostY + Room) continue;
                double lo = Flattest, hi = 1; for (int i = 0; i < 12; i++) { double m = (lo + hi) / 2; if (Off(bank, way, Slack(m)) <= MostY) lo = m; else hi = m; }
                length = Math.Min(length, Slack(lo));
            }
            length = Math.Round(length, 2);
            double Held((int Way, double? Edge) e)
            {
                if (e.Edge is not { } bank) return KnotY; double off = Off(bank, e.Way, length);
                return off > MostY + Room ? KnotY : GameMath.Clamp(Math.Max(off, Math.Min(HighY, Drop(bank, 0, flat, e.Way * rise, length, towers, kg, give) - .01)), LowY, MostY);
            }
            double one = ends.Where(e => e.Way > 0).Max(Held), two = ends.Where(e => e.Way < 0).Max(Held);
            // The rope is as long as it takes from top to top. On a slope the way between the ends grows when the upper one comes down less, and then it would hang too tight.
            double most = .05 * chord / Math.Max(.01, Math.Abs(rise)); if (rise > 0) one = Math.Max(one, Math.Min(MostY, two - most)); else two = Math.Max(two, Math.Min(MostY, one - most));
            foreach (var e in near) e.At.Y += one - KnotY; foreach (var e in far) e.At.Y += two - KnotY;
            return length;
        }

        RopeEnd AnchorEnd(BlockPos pos, Vec3d offsetLocal = null)
        {
            var off = offsetLocal ?? new Vec3d(0.5, KnotY, 0.5);
            if (Atlas.TryFindAboard(pos, out var body, out var cell))
                return RopeEnd.ToBody(body.Id, new Vec3d(cell.X + off.X, cell.Y + off.Y, cell.Z + off.Z), cell);
            return RopeEnd.ToWorld(new Vec3d(pos.X + off.X, pos.InternalY + off.Y, pos.Z + off.Z), pos.Copy());
        }

        /// <summary>How far apart the two posts of a bank stand. Closer together nobody gets through between them.</summary>
        const double LeastApart = 2, MostApart = 4.2;

        /// <summary>The second post of a bank: the nearest one 2 to 4 blocks beside the first at the same height. Seen from a post on the other bank it stands beside this one and not behind it. A post of somebody who does not let this player build there is none.</summary>
        BlockPos SecondPost(IServerPlayer by, BlockPos pos, BlockPos over = null, BlockPos not = null) => SecondPost(sapi.World.BlockAccessor, pos, over, p => !p.Equals(not) && MayStand(by, p));
        bool MayStand(IServerPlayer by, BlockPos p) => p.dimension != 0 || sapi.World.Claims.TestAccess(by, p, EnumBlockAccessFlags.BuildOrBreak) == EnumWorldAccessResponse.Granted;

        /// <summary>Two posts with no third one beside either of them, as close as the two of one bank.</summary>
        internal static bool OneBank(BlockPos a, BlockPos b) => a.dimension == b.dimension && a.Y == b.Y && a.HorDistanceSqTo(b.X, b.Z) <= MostApart * MostApart;

        /// <summary>A deck is at least as long as it is wide. So of four posts close together the short sides are the banks, and no rope runs along one of them.</summary>
        internal static bool WiderThanLong(double away, BlockPos a, BlockPos a2, BlockPos b, BlockPos b2) => away < Math.Max(a.DistanceTo(a2), b.DistanceTo(b2)) - .01;

        internal static BlockPos SecondPost(IBlockAccessor ba, BlockPos pos, BlockPos over = null, System.Func<BlockPos, bool> may = null)
        {
            // From a ship to land the numbers say nothing about the way, and neither do they from one ship to another: each lies at a place of its own, far from the next.
            if (over != null && (over.dimension != pos.dimension || pos.dimension != 0 && over.HorDistanceSqTo(pos.X, pos.Z) > 1e6)) over = null;
            int ox = over == null ? 0 : over.X - pos.X, oz = over == null ? 0 : over.Z - pos.Z;
            // It stands beside the rope and not along it.
            bool Beside(int dx, int dz) => Math.Abs(dx * ox + dz * oz) <= Math.Abs(dx * oz - dz * ox);
            // Two posts in one piece belong together, whatever stands around them.
            if (PostPair.Other(ba, pos) is { } own && !own.Equals(over) && Beside(own.X - pos.X, own.Z - pos.Z) && may?.Invoke(own) != false) return own;
            BlockPos best = null; double bestDist = double.MaxValue; var probe = new BlockPos(pos.dimension);
            for (int dx = -4; dx <= 4; dx++)
                for (int dz = -4; dz <= 4; dz++)
                {
                    double d = Math.Sqrt(dx * dx + dz * dz);
                    if (d < LeastApart - .01 || d > MostApart || d >= bestDist || !Beside(dx, dz)) continue;
                    probe.Set(pos.X + dx, pos.Y, pos.Z + dz);
                    if (!probe.Equals(over) && ba.GetBlock(probe) is BlockAnchor && may?.Invoke(probe) != false) (bestDist, best) = (d, probe.Copy());
                }
            return best;
        }

        /// <summary>Scans 2..64 blocks above an anchor (checking exact column first, then +-1 block laterally for outer tower legs) for a Suspension or Grand Cable Saddle.</summary>
        bool TryFindOverheadSaddle(BlockPos anchorPos, out Vec3d saddleWorld, out bool isGrand, out string paint)
        {
            saddleWorld = null;
            isGrand = false;
            paint = null;
            if (SaddleOver(sapi.World.BlockAccessor, anchorPos) is not { } at || sapi.World.BlockAccessor.GetBlock(at) is not BlockSaddle sad) return false;
            saddleWorld = WorldOf(AnchorEnd(at, new Vec3d(0.5, sad.CableSeatY, 0.5)));
            isGrand = sad.IsGrand;
            paint = sad.Paint;
            return saddleWorld != null;
        }

        /// <summary>The highest saddle 2 to 64 blocks above a post, in its own column first and then one block beside it.</summary>
        internal static BlockPos SaddleOver(IBlockAccessor ba, BlockPos post)
        {
            if (post == null) return null;
            var probe = new BlockPos(post.dimension);
            // Aboard a ship the blocks stand in a space of their own, far higher than any map is.
            int top = post.dimension == 0 ? Math.Min(ba.MapSizeY - 2, post.Y + MaxTowerScanHeight) : post.Y + MaxTowerScanHeight;
            for (int beside = 0; beside < 2; beside++)
                for (int y = top; y >= post.Y + 2; y--)
                    for (int dx = -beside; dx <= beside; dx++)
                        for (int dz = -beside; dz <= beside; dz++)
                        {
                            if (beside == 1 && dx == 0 && dz == 0) continue;
                            probe.Set(post.X + dx, y, post.Z + dz);
                            if (ba.GetBlock(probe) is BlockSaddle) return probe;
                        }
            return null;
        }

        /// <summary>Finds the paint theme of nearby bridge tower pillars if a classic wooden saddle was placed on painted steel towers.</summary>
        string DetectTowerPaint(BlockPos anchorPos)
        {
            if (anchorPos == null) return null;
            var ba = sapi.World.BlockAccessor;
            var probe = new BlockPos(anchorPos.dimension);
            for (int dy = 1; dy <= 8; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        probe.Set(anchorPos.X + dx, anchorPos.Y + dy, anchorPos.Z + dz);
                        string path = ba.GetBlock(probe)?.Code?.Path;
                        if (path != null && path.StartsWith("towerpillar-", StringComparison.Ordinal))
                            return path.Substring("towerpillar-".Length);
                    }
            }
            return null;
        }

        /// <summary>Scans 4..48 blocks shoreward behind a tower saddle for a Shoreline Cable Anchorage block to anchor diagonal backstay cables.</summary>
        Vec3d FindShoreAnchorage(Vec3d legBase, Vec3d outDir, int dimension)
        {
            if (legBase == null || outDir == null) return null;
            var ba = sapi.World.BlockAccessor;
            var probe = new BlockPos(dimension);
            var side = new Vec3d(-outDir.Z, 0, outDir.X);
            int baseY = (int)Math.Floor(legBase.Y);
            int minY = Math.Max(1, baseY - 12);
            int maxY = Math.Min(ba.MapSizeY - 2, baseY + 18);

            Vec3d best = null;
            double bestScore = double.MaxValue;
            var seen = new HashSet<long>();

            for (int dist = MinBackstayDist; dist <= MaxBackstayDist; dist++)
            {
                for (int lat = -3; lat <= 3; lat++)
                {
                    int bx = (int)Math.Floor(legBase.X + outDir.X * dist + side.X * lat);
                    int bz = (int)Math.Floor(legBase.Z + outDir.Z * dist + side.Z * lat);
                    long key = ((long)bx << 32) ^ (uint)bz;
                    if (!seen.Add(key)) continue;

                    for (int y = maxY; y >= minY; y--)
                    {
                        probe.Set(bx, y, bz);
                        if (ba.GetBlock(probe) is BlockAnchorage)
                        {
                            // Prefer the nearest anchorage closest to the cable's straight lateral line
                            double score = Math.Abs(lat) * 4.0 + dist;
                            if (score < bestScore)
                            {
                                bestScore = score;
                                best = WorldOf(AnchorEnd(probe, new Vec3d(0.5, 0.62, 0.5)));
                            }
                            break;
                        }
                    }
                }
            }
            return best;
        }

        public static IEnumerable<ISpan> FindSpansAt(IAtlasPhysicsApi atlas, BlockPos pos)
        {
            if (atlas == null || pos == null) yield break;
            bool Matches(RopeEnd e) => e != null && e.Cell != null &&
                ((e.Tie == RopeTie.World && e.Cell.X == pos.X && e.Cell.Y == pos.Y && e.Cell.Z == pos.Z) ||
                 (e.Tie == RopeTie.Body && atlas.TryFindAboard(pos, out var b, out var c) && e.BodyId == b.Id && e.Cell.X == c.X && e.Cell.Y == c.Y && e.Cell.Z == c.Z));
            foreach (var s in atlas.Spans)
            {
                if (!Ours(s)) continue;
                if (Matches(s.ALeft) || Matches(s.ARight) || Matches(s.BLeft) || Matches(s.BRight))
                    yield return s;
            }
        }

        // ------------------------------------------------------------ Multi-Coil Inventory Auto-Splicing

        IEnumerable<ItemSlot> MatchingFreeCoilSlots(IServerPlayer by, ItemSlot activeSlot, string coilCode, int strands, bool spliced)
        {
            var yielded = new HashSet<ItemSlot>();
            bool Matches(ItemSlot s)
            {
                if (s?.Itemstack?.Collectible is not ItemCoil c || c.Ladder) return false;
                if (ItemCoil.RopeOf(s.Itemstack) != null) return false;
                return c.Code.ToString() == coilCode && ItemCoil.StrandsOf(s.Itemstack) == strands && ItemCoil.IsSpliced(s.Itemstack) == spliced;
            }

            if (activeSlot != null && Matches(activeSlot) && yielded.Add(activeSlot))
                yield return activeSlot;

            var invMgr = by.InventoryManager;
            if (invMgr == null) yield break;
            foreach (string cls in new[] { GlobalConstants.hotBarInvClassName, GlobalConstants.backpackInvClassName })
            {
                var inv = invMgr.GetOwnInventory(cls);
                if (inv == null) continue;
                foreach (var s in inv)
                {
                    if (Matches(s) && yielded.Add(s))
                        yield return s;
                }
            }
        }

        double TotalMatchingCoilLength(IServerPlayer by, ItemSlot activeSlot, string coilCode, int strands, bool spliced)
        {
            double sum = 0;
            foreach (var s in MatchingFreeCoilSlots(by, activeSlot, coilCode, strands, spliced))
                sum += ItemCoil.LengthOf(s.Itemstack);
            return sum;
        }

        /// <summary>Takes rope out of the bag and tells how much it was. A rest too short for a coil of its own goes along, so it has to be written down as rope that was used.</summary>
        double ConsumeMatchingCoils(IServerPlayer by, ItemSlot activeSlot, ItemCoil coil, double usedLen, int strands, bool spliced)
        {
            if (by.WorldData.CurrentGameMode == EnumGameMode.Creative) return usedLen;
            double remainingToTake = usedLen, taken = 0;
            string code = coil.Code.ToString();
            foreach (var s in MatchingFreeCoilSlots(by, activeSlot, code, strands, spliced).ToList())
            {
                if (remainingToTake < 0.05) break;
                double have = ItemCoil.LengthOf(s.Itemstack);
                if (have <= remainingToTake + 0.05)
                {
                    remainingToTake = Math.Max(0, remainingToTake - have);
                    taken += have;
                    s.Itemstack = null;
                }
                else
                {
                    double rem = Math.Round(have - remainingToTake, 1);
                    if (rem < 0.5) rem = 0;
                    taken += have - rem;
                    s.Itemstack = rem > 0 ? coil.Roll(rem, strands, spliced) : null;
                    remainingToTake = 0;
                }
                s.MarkDirty();
            }
            return Math.Round(taken, 1);
        }

        bool Loaded(BlockPos at) => sapi.World.BlockAccessor.GetChunkAtBlockPos(at) != null;

        /// <summary>Whether the post is still there that a rope was begun at. A place that is not loaded says nothing about that.</summary>
        bool StillTied(StringingSession s) => WorldOf(s.EndAL) != null
            && (!Loaded(s.AnchorA) || sapi.World.BlockAccessor.GetBlock(s.AnchorA) is BlockAnchor);

        /// <summary>The second post of the bank a rope was begun at. It can come and go while the rope is in tow, so it is looked up again when the rope arrives.</summary>
        void PairUp(IServerPlayer by, StringingSession s, BlockPos far = null)
        {
            // On the other side of a long gap that bank may not be loaded any more. Then what stood there last still counts.
            if (Loaded(s.AnchorA) && (s.PairedA == null || Loaded(s.PairedA))) s.PairedA = SecondPost(by, s.AnchorA, far);
            foreach (var post in new[] { s.AnchorA, s.PairedA })
                if (post != null && Loaded(post)) { if (TryFindOverheadSaddle(post, out var over, out bool grand, out string paint)) s.Saddles[post.Copy()] = (SaddleOver(sapi.World.BlockAccessor, post), over, grand, paint); else s.Saddles.Remove(post); }
            s.EndAR = s.PairedA == null ? s.EndAL : AnchorEnd(s.PairedA);
            s.Width = s.PairedA != null && WorldOf(s.EndAL) is { } l && WorldOf(s.EndAR) is { } r ? GameMath.Clamp(l.DistanceTo(r), 0.9, 4.0) : 0.42;
        }

        void SendPreview(IServerPlayer p, StringingSession sess)
        {
            if (serverNet == null || p == null) return;
            if (sess == null) { serverNet.SendPacket(new BridgePreviewPacket { Active = false }, p); return; }
            bool hasPending = FirstCableAt(sess.AnchorA) != null;
            sess.WorldA = WorldOf(sess.EndAL) ?? sess.WorldA;       // aboard a ship it has moved
            var hurt = Atlas.Spans.FirstOrDefault(s => Torn(s) && Both(s).Any(e => On(e.A, sess.AnchorA, sess.PairedA) || On(e.B, sess.AnchorA, sess.PairedA))); var was = hurt == null ? null : SpanMeta.Unpack(hurt.Note);
            var over = hurt == null ? null : Both(hurt).Select(e => On(e.A, sess.AnchorA, sess.PairedA) ? e.B : On(e.B, sess.AnchorA, sess.PairedA) ? e.A : null).Where(e => e != null).Select(WorldOf).FirstOrDefault(p => p != null) ?? sess.WorldA;
            serverNet.SendPacket(new BridgePreviewPacket
            {
                Active = true,
                Ax = sess.WorldA.X, Ay = sess.WorldA.Y, Az = sess.WorldA.Z,
                Width = sess.Width, Pair = sess.PairedA != null,
                CoilLength = sess.CoilLength,
                Texture = sess.Texture,
                HasSecondCablePending = hasPending,
                Mends = hurt == null ? 0 : PerSide(hurt, was), MendsKind = was?.CoilCode, MendsStrands = was?.CoilStrands ?? 0, MendsSpliced = was?.Spliced == true, Mx = over?.X ?? 0, My = over?.Y ?? 0, Mz = over?.Z ?? 0,
                Breaks = sess.Cable.Breaks, Stretch = sess.Cable.Stretch, KgPerBlock = sess.Cable.KgPerBlock
            }, p);
        }

        // ------------------------------------------------------------ The rope of a bridge

        static bool TiedTo(RopeEnd e, BlockPos pos, IAtlasPhysicsApi atlas) => e?.Cell != null &&
            (e.Tie == RopeTie.World && e.Cell.Equals(pos) || e.Tie == RopeTie.Body && atlas.TryFindAboard(pos, out var b, out var c) && e.BodyId == b.Id && e.Cell.Equals(c));

        /// <summary>Whether that end is tied to a post. Land that is not loaded reads as air, so nothing can be seen there, and <paramref name="unseen"/> is the answer.</summary>
        static bool OnPost(RopeEnd e, IAtlasPhysicsApi atlas, IWorldAccessor world, bool unseen = false) => e?.Cell is { } c && (e.Tie == RopeTie.World && world.BlockAccessor.GetChunkAtBlockPos(c) == null ? unseen : e.Tie switch
        {
            RopeTie.World => world.BlockAccessor.GetBlock(c),
            RopeTie.Body when atlas.GetBody(e.BodyId)?.GetBlockCode(c.X, c.Y, c.Z) is { } code => world.GetBlock(new AssetLocation(code)),
            _ => null
        } is BlockAnchor);

        /// <summary>
        /// The ropes that run from this post to another one and are no bridge yet: a first cable, and every rope that somebody tied between two posts with RopeWerks, no matter how it got across.
        /// One that runs on a winch or through a pulley, or that only a grapnel holds, is none. A first cable stays one while its other bank is out of sight. Of a rope that was tied by hand nobody knows then
        /// what is at its other end, unless whoever asks does: <paramref name="known"/>.
        /// </summary>
        internal static IEnumerable<IRope> RopesAt(IAtlasPhysicsApi atlas, IWorldAccessor world, BlockPos post, bool known = false)
        {
            if (atlas == null || post == null) yield break;
            foreach (var r in atlas.Ropes)
            {
                if (!TiedTo(r.A, post, atlas) && !TiedTo(r.B, post, atlas)) continue;
                if (r.Spec is not { Straight: false, Grip: RopeGrip.Rope } || r.Guides is { Count: > 0 } || RopeSystem.OnWinch(r) || Fluke.On(r)) continue;
                bool unseen = known || HookOps.HasToken(r.Note, FirstCable);
                if (OnPost(r.A, atlas, world, unseen) && OnPost(r.B, atlas, world, unseen) && !atlas.Spans.Any(s => s.LeftRopeId == r.Id || s.RightRopeId == r.Id)) yield return r;
            }
        }

        /// <summary>The first cable of a bridge that waits for its second one, at this post.</summary>
        IRope FirstCableAt(BlockPos post) => Atlas.Ropes.FirstOrDefault(r => HookOps.HasToken(r.Note, FirstCable) && (TiedTo(r.A, post, Atlas) || TiedTo(r.B, post, Atlas)) && StillOurs(r)) ?? RopesAt(Atlas, sapi.World, post).FirstOrDefault();

        /// <summary>What is left of a first cable is still one while its other end lies loose. Tied to anything else, or thrown with a grapnel, it is a rope like any other.</summary>
        bool StillOurs(IRope r) => !Fluke.On(r) && new[] { r.A, r.B }.All(e => e.Tie == RopeTie.Loose || OnPost(e, Atlas, sapi.World, unseen: true));

        /// <summary>The ropes between two banks. It does not matter which of the posts they are tied to. That these are posts is known, also of a bank that is out of sight by now.</summary>
        List<IRope> RopesBetween(BlockPos a, BlockPos a2, BlockPos b, BlockPos b2)
        {
            return RopesAt(Atlas, sapi.World, a, known: true).Concat(RopesAt(Atlas, sapi.World, a2, known: true)).Where(r => On(r.A, a, a2) && On(r.B, b, b2) || On(r.A, b, b2) && On(r.B, a, a2)).DistinctBy(r => r.Id).ToList();
        }

        bool On(RopeEnd e, BlockPos p, BlockPos q) => TiedTo(e, p, Atlas) || q != null && TiedTo(e, q, Atlas);

        bool SameBank(RopeEnd l, RopeEnd r, BlockPos p, BlockPos q) =>
            q != null && (TiedTo(l, p, Atlas) && TiedTo(r, q, Atlas) || TiedTo(l, q, Atlas) && TiedTo(r, p, Atlas));

        /// <summary>Whether this whole bridge already spans the same two banks (or shares a pair of posts with a bridge of three ropes).</summary>
        bool SameBridge(ISpan s, BlockPos a, BlockPos a2, BlockPos b, BlockPos b2, bool vbridge)
        {
            if (!Ours(s) || s.State != SpanState.Intact) return false;
            if (s.Spec.Style == SpanStyle.VBridge)
                return vbridge
                    ? TiedTo(s.ALeft, a, Atlas) && TiedTo(s.BLeft, b, Atlas) || TiedTo(s.ALeft, b, Atlas) && TiedTo(s.BLeft, a, Atlas)
                    : On(s.ALeft, a, a2) && On(s.BLeft, b, b2) || On(s.ALeft, b, b2) && On(s.BLeft, a, a2);
            if (vbridge)
                return (TiedTo(s.ALeft, a, Atlas) || TiedTo(s.ARight, a, Atlas)) && (TiedTo(s.BLeft, b, Atlas) || TiedTo(s.BRight, b, Atlas))
                    || (TiedTo(s.ALeft, b, Atlas) || TiedTo(s.ARight, b, Atlas)) && (TiedTo(s.BLeft, a, Atlas) || TiedTo(s.BRight, a, Atlas));
            return SameBank(s.ALeft, s.ARight, a, a2) && SameBank(s.BLeft, s.BRight, b, b2)
                || SameBank(s.ALeft, s.ARight, b, b2) && SameBank(s.BLeft, s.BRight, a, a2);
        }

        // ------------------------------------------------------------ A new rope for one that tore

        static bool Torn(ISpan s) => Ours(s) && s.State is SpanState.LeftCut or SpanState.RightCut;

        /// <summary>The ends of the rope that a torn bridge still hangs on. The torn one may have come off its post, so this one tells where the bridge is.</summary>
        static (RopeEnd A, RopeEnd B) Whole(ISpan s) => s.State == SpanState.LeftCut ? (s.ARight, s.BRight) : (s.ALeft, s.BLeft);

        /// <summary>The ends of both of its ropes, the whole one first. Where an old bridge has its posts right beside each other, they are no pair any more, and somebody may click the post of the torn one.</summary>
        static (RopeEnd A, RopeEnd B)[] Both(ISpan s) => new[] { (s.ALeft, s.BLeft), (s.ARight, s.BRight) }.OrderBy(e => e.Item1 == Whole(s).A ? 0 : 1).ToArray();

        /// <summary>How much rope was strung on each side, to the bit and as a coil measures it.</summary>
        static double Strung(ISpan s, SpanMeta meta) => meta.CoilBlocksPerSide > 0 ? meta.CoilBlocksPerSide : s.Length;
        static double PerSide(ISpan s, SpanMeta meta) => Math.Round(Strung(s, meta), 1);

        /// <summary>Whether the rope on that side is in two pieces. One that only came off its post is whole.</summary>
        static bool InTwo(ISpan s, bool right) => s.State != SpanState.Intact && s.State != (right ? SpanState.LeftCut : SpanState.RightCut) && s.Spec.Style != SpanStyle.VBridge
            && (right ? new[] { s.ARight, s.BRight } : new[] { s.ALeft, s.BLeft }).All(e => e.Tie != RopeTie.Loose);

        /// <summary>Gives back the rope of one side. A splice is made at both ends, and each piece of a torn rope has only one of them.</summary>
        void GiveBackSide(IServerPlayer by, SpanMeta meta, double blocks, bool inTwo, Vec3d at)
        {
            double piece = inTwo ? Math.Round(blocks / 2, 1) : blocks;
            GiveBackCoil(by, meta.CoilCode, piece, meta.CoilStrands, meta.Spliced && !inTwo, at);
            if (inTwo) GiveBackCoil(by, meta.CoilCode, blocks - piece, meta.CoilStrands, false, at);
        }

        /// <summary>The posts at end A and at end B of a torn bridge, if it hangs between these two banks. It does not matter from which side somebody comes.</summary>
        (BlockPos[] A, BlockPos[] B)? Between(ISpan s, BlockPos a, BlockPos a2, BlockPos b, BlockPos b2)
        {
            if (!Torn(s)) return null;
            foreach (var (x, y) in Both(s))
            {
                if (On(x, a, a2) && On(y, b, b2)) return (new[] { a, a2 }, new[] { b, b2 });
                if (On(x, b, b2) && On(y, a, a2)) return (new[] { b, b2 }, new[] { a, a2 });
            }
            return null;
        }

        /// <summary>Puts a new rope in the place of the torn one. The deck comes level by itself. The old rope comes back in two pieces, or whole when it only came off its post.</summary>
        bool Mend(IServerPlayer by, ItemSlot slot, ItemCoil coil, int strands, bool spliced, double carried, ISpan span, (BlockPos[] A, BlockPos[] B) posts)
        {
            // Somebody has the torn rope in the bag already, and the bridge comes down in the next moment. Nothing is left to mend.
            if (TakenFrom(span) > 0) { LookAfter(span); return false; }
            var meta = SpanMeta.Unpack(span.Note); double each = PerSide(span, meta); bool right = span.State == SpanState.RightCut;
            if (meta.CoilCode != coil.Code.ToString() || meta.CoilStrands != strands || meta.Spliced != spliced)
            {
                Err(by, "mend-other-rope", sapi.World.GetItem(new AssetLocation(meta.CoilCode ?? "")) is ItemCoil was ? was.GetHeldItemName(was.Roll(each, meta.CoilStrands, meta.Spliced)) : meta.CoilCode);
                return false;
            }
            if (!MayWork(by, span)) return false;
            if (by.WorldData.CurrentGameMode != EnumGameMode.Creative && carried + .05 < each) { Err(by, "too-short", carried.ToString("0.#"), each.ToString("0.#")); return false; }

            // Where the knot was, or round the post beside the one of the other rope, if its own post had gone.
            var (keepA, keepB) = Whole(span); var (oldA, oldB) = right ? (span.ARight, span.BRight) : (span.ALeft, span.BLeft);
            bool stoodA = OnPost(oldA, Atlas, sapi.World, unseen: true), stoodB = OnPost(oldB, Atlas, sapi.World, unseen: true);
            var side = stoodA ? Towards(keepA, oldA) : stoodB ? Towards(keepB, oldB) : null;
            var a = stoodA ? oldA : PostBeside(by, keepA, keepB, side, posts.A); if (a != null) side ??= Towards(keepA, a);
            var b = stoodB ? oldB : PostBeside(by, keepB, keepA, side, posts.B);
            if (a == null || b == null) { Err(by, "mend-post"); return false; }

            bool inTwo = InTwo(span, right); var gone = Atlas.GetRope(right ? span.RightRopeId : span.LeftRopeId);
            int hooks = gone == null ? 0 : (HookOps.HasHook(gone, false) ? 1 : 0) + (HookOps.HasHook(gone, true) ? 1 : 0);
            if (!Atlas.MendSpanCable(span.Id, right, a, b)) { Err(by, "no-bridge"); return false; }
            TakenFrom(span);            // the new rope is the one that is watched now
            // What went in new, less what comes back of the old one, on both sides alike.
            meta.CoilBlocksPerSide = Strung(span, meta) + (ConsumeMatchingCoils(by, slot, coil, each, strands, spliced) - each) / 2;
            span.Note = meta.Pack();
            var feet = by.Entity.Pos.XYZ;
            if (by.WorldData.CurrentGameMode != EnumGameMode.Creative) GiveBackSide(by, meta, each, inTwo, feet);
            HookOps.GiveHooks(sapi.World, Atlas, by, hooks);
            Sound("effect/ropestretch", WorldOf(b) ?? feet);
            Tell(by, inTwo ? "mended" : "mended-knot", each.ToString("0.#"));
            return true;
        }

        /// <summary>The way from one knot to the other, or nothing when one of them is nowhere.</summary>
        Vec3d Towards(RopeEnd from, RopeEnd to) => WorldOf(from) is { } p && WorldOf(to) is { } q ? q - p : null;

        /// <summary>Every place where the second post of a bank can stand, the nearest first. Bridges of older versions have them right beside each other too.</summary>
        static readonly (int X, int Z)[] Beside = Enumerable.Range(-4, 9).SelectMany(x => Enumerable.Range(-4, 9).Select(z => (X: x, Z: z))).Where(p => p.X * p.X + p.Z * p.Z is > 0 and <= 17).OrderBy(p => p.X * p.X + p.Z * p.Z).ThenBy(p => p.X).ThenBy(p => p.Z).ToArray();

        /// <summary>
        /// A knot on a post beside the rope that still holds, for the one that has lost its own post. It has to be on the side where that one hung, or the two ropes would cross. The post that was clicked comes first,
        /// then the nearest one. A post that is nearer to the other bank is none of this one.
        /// </summary>
        RopeEnd PostBeside(IServerPlayer by, RopeEnd kept, RopeEnd across, Vec3d side, BlockPos[] known)
        {
            if (kept.Cell is not { } cell || (kept.Tie == RopeTie.Body ? Atlas.LivePos(kept.BodyId, cell.X, cell.Y, cell.Z) : cell) is not { } post || WorldOf(kept) is not { } at || WorldOf(across) is not { } there) return null;
            // What was seen at the start still counts when that bank is out of sight.
            bool Fits(BlockPos p, bool seen) => p != null && !TiedTo(kept, p, Atlas) && (Loaded(p) ? sapi.World.BlockAccessor.GetBlock(p) is BlockAnchor && MayStand(by, p) : seen)
                && WorldOf(AnchorEnd(p)) is { } q && q.SquareDistanceTo(at) < q.SquareDistanceTo(there) && (side == null || (q - at).Dot(side) > .1);
            // As high up the post as the knot of the other rope: below a main cable the deck begins lower than without one.
            return (known.FirstOrDefault(p => Fits(p, true)) ?? Beside.Select(s => post.AddCopy(s.X, 0, s.Z)).FirstOrDefault(p => Fits(p, false))) is { } found ? AnchorEnd(found, new Vec3d(.5, kept.At.Y - cell.Y, .5)) : null;
        }

        /// <summary>Two ropes carry one bridge when they are of the same kind, equally thick and made fast in the same way.</summary>
        bool Alike(IRope r, ItemCoil coil, int strands, bool spliced) => CoilOf(r) is { } was && was == coil && was.StrandsOf(r) == strands && IsSpliced(r) == spliced;

        /// <summary>Somebody climbs on it, so it has to stay where it is.</summary>
        bool InUse(IServerPlayer by, IRope r)
        {
            if (sapi.ModLoader.GetModSystem<RopeSystem>()?.InUse(r) != true) return false;
            Err(by, "in-use");
            return true;
        }

        /// <summary>Whoever works on a bridge has to be allowed to build at both of its ends. A claim that lets everybody use things does not give its bridges away.</summary>
        bool MayWork(IServerPlayer by, params RopeEnd[] ends) => ends.All(e => e is not { Tie: RopeTie.World, Cell: { } c } || c.dimension != 0 || sapi.World.Claims.TryAccess(by, c, EnumBlockAccessFlags.BuildOrBreak));
        bool MayWork(IServerPlayer by, ISpan s) => MayWork(by, s.ALeft, s.ARight, s.BLeft, s.BRight);

        /// <summary>Takes a first cable away. A hook on its end goes back to whoever does it.</summary>
        void TakeUp(IServerPlayer by, IRope r)
        {
            Atlas.RemoveRope(r.Id);
            HookOps.GiveHooks(sapi.World, Atlas, by, (HookOps.HasHook(r, false) ? 1 : 0) + (HookOps.HasHook(r, true) ? 1 : 0));
        }

        ItemCoil CoilOf(IRope r) => string.IsNullOrEmpty(r?.Spec.Kind) ? null : sapi.World.GetItem(new AssetLocation(r.Spec.Kind)) as ItemCoil;
        static bool IsSpliced(IRope r) => HookOps.HasSplice(r, false) && HookOps.HasSplice(r, true);

        /// <summary>How much of its strength a rope keeps where it is made fast. The coil says the same.</summary>
        public static double AtItsEnds(bool chain, bool spliced) => chain ? 1 : spliced ? RopeSystem.SplicedEfficiency : RopeSystem.KnottedEfficiency;

        /// <summary>A rope as it bears when it is made fast at both ends. It gives as much for the same pull and breaks earlier.</summary>
        public static RopeSpec MadeFast(RopeSpec s, bool spliced)
        {
            double k = AtItsEnds(s.Chain, spliced);
            return new RopeSpec { Kind = s.Kind, Texture = s.Texture, Thickness = s.Thickness, KgPerBlock = s.KgPerBlock, Breaks = s.Breaks * k, Stretch = s.Stretch * k, Grip = s.Grip, Straight = s.Straight, Chain = s.Chain };
        }

        // ------------------------------------------------------------ 1. Diegetic RopeWerks Coil Stringing

        public bool OnAnchorCoil(IServerPlayer by, ItemSlot slot, BlockSelection sel, bool sneak)
        {
            if (Atlas == null || slot?.Itemstack?.Collectible is not ItemCoil coil) return false;
            if (coil.Ladder) { Err(by, "need-coil"); return true; }
            if (sel.Position.dimension == 0 && !sapi.World.Claims.TryAccess(by, sel.Position, EnumBlockAccessFlags.BuildOrBreak)) return false;

            int strands = ItemCoil.StrandsOf(slot.Itemstack);
            string coilCode = coil.Code.ToString();
            bool spliced = ItemCoil.IsSpliced(slot.Itemstack);
            double totalCoilLen = TotalMatchingCoilLength(by, slot, coilCode, strands, spliced);
            var spec = coil.SpecOf(slot.Itemstack);
            var cable = MadeFast(spec, spliced);

            // The post it was begun at is gone, and the knot with it. So this is the first post again.
            if (activeStringing.TryGetValue(by.PlayerUID, out var sess) && !StillTied(sess)) { activeStringing.Remove(by.PlayerUID); sess = null; }
            if (sess == null)
            {
                // Start stringing from Anchor A
                var endA = AnchorEnd(sel.Position);
                var worldA = WorldOf(endA);
                if (worldA == null) return false;

                sess = new StringingSession
                {
                    AnchorA = sel.Position.Copy(),
                    EndAL = endA,
                    CoilCode = coilCode,
                    Strands = strands,
                    WorldA = worldA,
                    CoilLength = totalCoilLen,
                    Texture = spec.Texture,
                    Cable = cable
                };
                PairUp(by, sess);
                activeStringing[by.PlayerUID] = sess;
                SendPreview(by, sess);
                Sound("effect/ropestretch", worldA);
                Tell(by, sess.PairedA == null ? "start-string-one" : "start-string");
                return true;
            }

            // Finish stringing at Anchor B. Whatever does not work here leaves the rope begun: the first post may be on the other side of a gorge.
            void Arrived() { activeStringing.Remove(by.PlayerUID); SendPreview(by, null); }
            if (sel.Position.Equals(sess.AnchorA))
            {
                Arrived();
                Tell(by, "cancelled");
                return true;
            }
            PairUp(by, sess, sel.Position);
            (sess.CoilCode, sess.Strands, sess.Texture, sess.Cable) = (coilCode, strands, spec.Texture, cable);      // what they arrive with is what it is built from
            sess.CoilLength = totalCoilLen;
            SendPreview(by, sess);

            var endB = AnchorEnd(sel.Position);
            var worldB = WorldOf(endB);
            var worldA2 = WorldOf(sess.EndAL);
            if (worldA2 == null || worldB == null) return false;

            double chord = worldA2.DistanceTo(worldB);
            if (chord < 2.0) { Err(by, "too-close"); return true; }

            var sibB = SecondPost(by, sel.Position, sess.AnchorA, sess.PairedA);
            // The bridge here has lost one of its two ropes: this one goes in its place.
            if (!sneak && Atlas.Spans.FirstOrDefault(s => Between(s, sess.AnchorA, sess.PairedA, sel.Position, sibB) != null) is { } torn)
            {
                if (Mend(by, slot, coil, strands, spliced, totalCoilLen, torn, Between(torn, sess.AnchorA, sess.PairedA, sel.Position, sibB).Value)) Arrived();
                return true;
            }

            // A deck hangs between two posts on each bank, and one walks through between them. Three ropes hang from one post.
            if (!sneak && (sess.PairedA == null || sibB == null))
            {
                // A post on land of somebody else is there to be seen, so it is not called missing.
                var ba = sapi.World.BlockAccessor; bool theirs = sess.PairedA == null && SecondPost(ba, sess.AnchorA, sel.Position) != null || sibB == null && SecondPost(ba, sel.Position, sess.AnchorA, q => !q.Equals(sess.PairedA)) != null;
                Err(by, theirs ? "second-post-not-yours" : sess.PairedA == null && sibB == null && OneBank(sess.AnchorA, sel.Position) ? "same-bank" : sibB != null ? "second-post-there" : sess.PairedA != null ? "second-post-here" : "second-post-both");
                return true;
            }

            if (!sneak && WiderThanLong(chord, sess.AnchorA, sess.PairedA, sel.Position, sibB)) { Err(by, "wider-than-long"); return true; }

            if (Atlas.Spans.Any(s => SameBridge(s, sess.AnchorA, sess.PairedA, sel.Position, sibB, sneak)))
            {
                Arrived();
                Err(by, "already-bridge");
                return true;
            }

            // Dynamic procedural cable length (no arbitrary cap!): natural ~6% initial sag (auto-splices matching coils across inventory!)
            double neededOne = CableFor(chord);
            if (by.WorldData.CurrentGameMode != EnumGameMode.Creative && totalCoilLen + 0.05 < neededOne)
            {
                Err(by, "too-short", totalCoilLen.ToString("0.#"), neededOne.ToString("0.#"));
                return true;
            }

            // Determine elevation slope (for stepped cleated cliff bridges)
            double dy = Math.Abs(worldB.Y - worldA2.Y);
            double horiz = Math.Max(0.1, Math.Sqrt((worldB.X - worldA2.X) * (worldB.X - worldA2.X) + (worldB.Z - worldA2.Z) * (worldB.Z - worldA2.Z)));
            bool stepped = dy / horiz > 0.28;

            // Option A: Ctrl + RMB => Instant Tibetan 3-Rope V-Bridge (single foot-rope)
            if (sneak)
            {
                var meta = new SpanMeta
                {
                    DeckKind = "vbridge",
                    DeckTexture = spec.Texture,
                    CoilCode = coilCode,
                    CoilStrands = strands,
                    CoilBlocksPerSide = neededOne,
                    Spliced = spliced,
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
                    Cable = cable
                };
                Arrived(); double hangs = Lower(neededOne, false, Math.Max(.05, cable.KgPerBlock), 1, cable, new[] { sess.EndAL }, new[] { endB });
                var sp = Atlas.AddSpan(spanSpec, sess.EndAL, sess.EndAL, endB, endB, hangs);
                if (sp != null)
                {
                    TakenFrom(sp);      // from the first moment on, or a cable that is coiled up at once would be paid for twice
                    meta.CoilBlocksPerSide = ConsumeMatchingCoils(by, slot, coil, neededOne, strands, spliced);
                    sp.Note = meta.Pack();
                    Sound("effect/ropestretch", worldB);
                    Tell(by, "vbridge-created", neededOne.ToString("0.#"));
                }
                else Err(by, "no-bridge");
                return true;
            }

            var lay = LayOut(sess.AnchorA, sess.PairedA, sel.Position, sibB, worldA2, worldB, cable, sess.Saddles);

            // A first cable already hangs here, strung before or tied by hand, and this is the second. A thinner rope that only helped somebody across may stay.
            var hang = RopesBetween(sess.AnchorA, sess.PairedA, sel.Position, sibB);
            if ((hang.FirstOrDefault(r => Alike(r, coil, strands, spliced)) ?? hang.FirstOrDefault(r => HookOps.HasToken(r.Note, FirstCable))) is { } first)
            {
                if (!Alike(first, coil, strands, spliced))
                {
                    var was = CoilOf(first);
                    Err(by, "other-rope", was == null ? first.Spec.Kind : was.GetHeldItemName(was.Roll(first.Full, was.StrandsOf(first), IsSpliced(first))));
                    return true;
                }
                if (!MayWork(by, first.A, first.B) || InUse(by, first)) return true;
                if (Join(by, slot, coil, neededOne, strands, spliced, cable, lay, neededOne, first) != null) Arrived();
                return true;
            }

            Arrived();
            // If inventory has enough spliced matching coil length for BOTH twin cables, string both in one smooth gesture!
            double neededTwin = Math.Round(neededOne * 2.0, 1);
            if (by.WorldData.CurrentGameMode == EnumGameMode.Creative || totalCoilLen + 0.05 >= neededTwin)
            {
                CreateDeckSpan(by, slot, coil, neededTwin, neededOne, strands, spliced, cable, lay);
                return true;
            }

            // Otherwise string the 1st cable. It is an ordinary rope until the second one hangs beside it.
            double fast = AtItsEnds(spec.Chain, spliced); lay.AL.KnotFactor = fast; lay.BL.KnotFactor = fast;
            if (Atlas.AddRope(spec, lay.AL, lay.BL, neededOne, neededOne) is not { } rope) { Err(by, "no-bridge"); return true; }
            rope.Note = spliced ? HookOps.AddToken(HookOps.AddToken(FirstCable, HookOps.SpliceAToken), HookOps.SpliceBToken) : FirstCable;
            double used = ConsumeMatchingCoils(by, slot, coil, neededOne, strands, spliced);
            if (used > neededOne) Atlas.SetRopeLength(rope.Id, neededOne, used);
            Sound("effect/ropestretch", worldB);
            Tell(by, "first-cable-strung", neededOne.ToString("0.#"));
            return true;
        }

        /// <summary>Where a bridge between two banks runs: the four ends of its deck, the tops of its towers and the stays behind them.</summary>
        sealed class Lay
        {
            public RopeEnd AL, AR, BL, BR;
            public double Width, Length, Chord;
            public bool Stepped, Grand;
            public string Paint;
            public List<Vec3d> Towers, Backstays;
            /// <summary>The same tops, each with the saddle its cable lies on. So Atlas Core knows which tower has to bear it, also when two cables share a saddle.</summary>
            public List<RopeEnd> Tops;
        }

        /// <summary>One cable of a rope bridge, with the sag that it begins with.</summary>
        static double CableFor(double chord) => Math.Round(chord * 1.06 + 0.15, 1);

        Lay LayOut(BlockPos a, BlockPos a2, BlockPos b, BlockPos b2, Vec3d worldA, Vec3d worldB, RopeSpec cable, Dictionary<BlockPos, (BlockPos On, Vec3d At, bool Grand, string Paint)> seen = null)
        {
            double chord = worldA.DistanceTo(worldB);

            // Determine elevation slope (for stepped cleated cliff bridges)
            double dy = Math.Abs(worldB.Y - worldA.Y);
            double horiz = Math.Max(0.1, Math.Sqrt((worldB.X - worldA.X) * (worldB.X - worldA.X) + (worldB.Z - worldA.Z) * (worldB.Z - worldA.Z)));
            bool stepped = dy / horiz > 0.28;

            ComputePairedEnds(a, a2, b, b2, out var aL, out var aR, out var bL, out var bR, out double actualWidth);

            // Detect overhead Suspension / Grand Cable Saddles above Anchor A & Anchor B (up to 64 blocks high!)
            var wAL = WorldOf(aL); var wAR = WorldOf(aR);
            var wBL = WorldOf(bL); var wBR = WorldOf(bR);
            // The knot on a post aboard knows its place in the ship. What stands over the post is looked for where the ship's blocks are.
            BlockPos Post(RopeEnd e, BlockPos or) => e.Tie == RopeTie.Body && e.Cell is { } c ? Atlas.LivePos(e.BodyId, c.X, c.Y, c.Z) ?? or : e.Cell ?? or;
            BlockPos posAL = Post(aL, a);
            BlockPos posAR = Post(aR, a2 ?? a);
            BlockPos posBL = Post(bL, b);
            BlockPos posBR = Post(bR, b2 ?? b);

            bool Over(BlockPos post, out Vec3d at, out bool grand, out string tint)
            {
                if (Loaded(post) || seen?.TryGetValue(post, out _) != true) return TryFindOverheadSaddle(post, out at, out grand, out tint);
                var last = seen[post]; (at, grand, tint) = (last.At.Clone(), last.Grand, last.Paint); return true;
            }
            bool hasAL = Over(posAL, out var tAL, out bool gAL, out var pAL);
            bool hasAR = Over(posAR, out var tAR, out bool gAR, out var pAR);
            bool hasBL = Over(posBL, out var tBL, out bool gBL, out var pBL);
            bool hasBR = Over(posBR, out var tBR, out bool gBR, out var pBR);

            List<Vec3d> towers = null;
            List<Vec3d> backstays = null;
            List<RopeEnd> tops = null;
            bool isGrand = false;
            string paint = null;

            // A tower counts when there is a saddle over every post: over each its own, or one that both can reach.
            if (hasAL && hasAR && hasBL && hasBR)
            {
                var offA = wAR - wAL;
                var offB = wBR - wBL;
                // Two cables on one saddle hang straight over the edges of the deck, and so do the hangers. From a cable further in they would lean and pull harder.
                static void Apart(ref Vec3d l, ref Vec3d r, Vec3d across)
                {
                    if (l.SquareDistanceTo(r) >= 0.04) return; var mid = l;
                    (l, r) = (mid.AddCopy(-across.X * 0.5, 0, -across.Z * 0.5), mid.AddCopy(across.X * 0.5, 0, across.Z * 0.5));
                }
                Apart(ref tAL, ref tAR, offA); Apart(ref tBL, ref tBR, offB);
                var on = new[] { posAL, posAR, posBL, posBR }.Select(p => !Loaded(p) && seen?.TryGetValue(p, out var last) == true ? last.On : SaddleOver(sapi.World.BlockAccessor, p)).ToArray();

                // Keep tower left/right aligned with deck left/right (never crossed)
                if ((tAR - tAL).Dot(offA) < 0) (tAL, tAR, on[0], on[1]) = (tAR, tAL, on[1], on[0]);
                if ((tBR - tBL).Dot(offB) < 0) (tBL, tBR, on[2], on[3]) = (tBR, tBL, on[3], on[2]);

                towers = new List<Vec3d> { tAL, tAR, tBL, tBR };
                tops = towers.Select((at, k) => Atlas.TryFindAboard(on[k], out var ship, out var cell) ? RopeEnd.ToBody(ship.Id, ship.WorldToLocal(at), cell) : RopeEnd.ToWorld(at, on[k].Copy())).ToList();

                double avgTowerH = ((tAL.Y + tAR.Y) * 0.5 - (wAL.Y + wAR.Y) * 0.5 + (tBL.Y + tBR.Y) * 0.5 - (wBL.Y + wBR.Y) * 0.5) * 0.5;
                isGrand = gAL || gAR || gBL || gBR || avgTowerH >= 6.0;
                paint = pAL ?? pAR ?? pBL ?? pBR ?? DetectTowerPaint(posAL) ?? DetectTowerPaint(posBL) ?? "iron";

                // Scan shoreward behind Tower A and Tower B for Shoreline Ground Cable Anchorages!
                var midDeckA = (wAL + wAR) * 0.5;
                var midDeckB = (wBL + wBR) * 0.5;
                var outA = new Vec3d(midDeckA.X - midDeckB.X, 0, midDeckA.Z - midDeckB.Z);
                double oLen = outA.Length();
                if (oLen > 1e-4)
                {
                    outA *= 1.0 / oLen;
                    var outB = outA * -1.0;
                    // A ship is held by nothing ashore. Its towers are stayed to the posts on its deck.
                    Vec3d Ashore(RopeEnd e, Vec3d leg, Vec3d outwards) => e.Tie == RopeTie.Body ? null : FindShoreAnchorage(leg, outwards, 0);
                    var ancAL = Ashore(aL, wAL, outA);
                    var ancAR = Ashore(aR, wAR, outA);
                    var ancBL = Ashore(bL, wBL, outB);
                    var ancBR = Ashore(bR, wBR, outB);

                    if (ancAL != null || ancAR != null || ancBL != null || ancBR != null)
                    {
                        var tOffA = tAR - tAL;
                        var tOffB = tBR - tBL;
                        if (ancAL == null && ancAR != null) ancAL = ancAR.AddCopy(-tOffA.X, 0, -tOffA.Z);
                        if (ancAR == null && ancAL != null) ancAR = ancAL.AddCopy(tOffA.X, 0, tOffA.Z);
                        if (ancBL == null && ancBR != null) ancBL = ancBR.AddCopy(-tOffB.X, 0, -tOffB.Z);
                        if (ancBR == null && ancBL != null) ancBR = ancBL.AddCopy(tOffB.X, 0, tOffB.Z);

                        if (ancAL != null && ancAR != null && ancAL.SquareDistanceTo(ancAR) < 0.04)
                        {
                            var m = ancAL.Clone();
                            ancAL = m.AddCopy(-tOffA.X * 0.5, 0, -tOffA.Z * 0.5);
                            ancAR = m.AddCopy(tOffA.X * 0.5, 0, tOffA.Z * 0.5);
                        }
                        if (ancBL != null && ancBR != null && ancBL.SquareDistanceTo(ancBR) < 0.04)
                        {
                            var m = ancBL.Clone();
                            ancBL = m.AddCopy(-tOffB.X * 0.5, 0, -tOffB.Z * 0.5);
                            ancBR = m.AddCopy(tOffB.X * 0.5, 0, tOffB.Z * 0.5);
                        }

                        backstays = new List<Vec3d>
                        {
                            ancAL ?? wAL.AddCopy(0, CleatY - KnotY, 0),
                            ancAR ?? wAR.AddCopy(0, CleatY - KnotY, 0),
                            ancBL ?? wBL.AddCopy(0, CleatY - KnotY, 0),
                            ancBR ?? wBR.AddCopy(0, CleatY - KnotY, 0)
                        };
                    }
                }
            }

            // Grand suspension spans hang razor-flat (~0.8% slack) under overhead cables + stiffening truss; standard suspension ~1.5%; catenary ~6%.
            double deckSpanLen = towers is { Count: >= 4 }
                ? (isGrand ? Math.Round(chord * 1.008 + 0.06, 2) : Math.Round(chord * 1.015 + 0.08, 1))
                : CableFor(chord);
            deckSpanLen = Lower(deckSpanLen, towers != null, 18 * actualWidth / 1.4 + 2 * cable.KgPerBlock, 2, cable, new[] { aL, aR }, new[] { bL, bR });
            return new Lay { AL = aL, AR = aR, BL = bL, BR = bR, Width = actualWidth, Length = deckSpanLen, Chord = Math.Max(chord, WorldOf(aL).DistanceTo(WorldOf(bL))), Stepped = stepped, Grand = isGrand, Paint = paint, Towers = towers, Tops = tops, Backstays = backstays };
        }

        /// <summary>Makes a bridge of ropes that hang there already, and of what comes from the bag. What is left over of them comes back at once.</summary>
        ISpan Join(IServerPlayer by, ItemSlot slot, ItemCoil coil, double fromBag, int strands, bool spliced, RopeSpec cable, Lay lay, double needed, params IRope[] hang)
        {
            double all = hang.Sum(r => r.Full) + fromBag, over = Math.Round(all - 2 * needed, 1); if (over < .5) over = 0;
            double side = (all - over) / 2;
            // With less rope than usual it hangs flatter.
            lay.Length = Math.Min(lay.Length, Math.Max(Math.Round(lay.Chord * 1.005, 2), Math.Round(side, 2)));
            if (CreateDeckSpan(by, slot, coil, fromBag, side, strands, spliced, cable, lay) is not { } span) return null;
            foreach (var r in hang) TakeUp(by, r);
            if (over > 0 && by.WorldData.CurrentGameMode != EnumGameMode.Creative) GiveBackCoil(by, coil.Code.ToString(), over, strands, spliced, by.Entity.Pos.XYZ);
            return span;
        }

        /// <summary>Two ropes of one kind that somebody tied between the posts of two banks are all that a bridge hangs on. The first board makes one of them.</summary>
        ISpan FromTwoRopes(IServerPlayer by, BlockPos post)
        {
            foreach (var one in RopesAt(Atlas, sapi.World, post, known: true).ToList())
            {
                var end = TiedTo(one.A, post, Atlas) ? one.B : one.A; var far = end.Tie == RopeTie.Body ? Atlas.LivePos(end.BodyId, end.Cell.X, end.Cell.Y, end.Cell.Z) : end.Cell;
                if (far == null || CoilOf(one) is not { } coil || WorldOf(AnchorEnd(post)) is not { } here || WorldOf(AnchorEnd(far)) is not { } there || here.DistanceTo(there) < 2) continue;
                int strands = coil.StrandsOf(one); bool spliced = IsSpliced(one);
                if (end.Tie == RopeTie.World && !Loaded(far))
                {
                    // Nobody can see which posts and towers stand over there. Whoever walks over with a rope has seen them at the start.
                    if (!RopesAt(Atlas, sapi.World, post, known: true).Concat(RopesAt(Atlas, sapi.World, SecondPost(by, post), known: true)).Any(r => r.Id != one.Id && Alike(r, coil, strands, spliced)
                        && new[] { r.A, r.B }.Any(e => e.Tie == RopeTie.World && e.Cell.Y == far.Y && e.Cell.HorizontalManhattenDistance(far) <= 5))) continue;
                    Err(by, "bank-out-of-sight");
                    return null;
                }
                var post2 = SecondPost(by, post, far); var far2 = SecondPost(by, far, post, post2);
                if (RopesBetween(post, post2, far, far2).FirstOrDefault(r => r.Id != one.Id && Alike(r, coil, strands, spliced)) is not { } two) continue;
                if (post2 == null || far2 == null) { Err(by, "two-ropes-four-posts"); return null; }
                if (WiderThanLong(here.DistanceTo(there), post, post2, far, far2)) { Err(by, "wider-than-long"); return null; }
                if (Atlas.Spans.Any(s => SameBridge(s, post, post2, far, far2, false))) { Err(by, "already-bridge"); return null; }
                if (!MayWork(by, one.A, one.B, two.A, two.B) || InUse(by, one) || InUse(by, two)) return null;
                var cable = MadeFast(coil.SpecOf(coil.Roll(one.Full, strands)), spliced); var lay = LayOut(post, post2, far, far2, here, there, cable);
                return Join(by, null, coil, 0, strands, spliced, cable, lay, CableFor(lay.Chord), one, two);
            }
            return null;
        }

        ISpan CreateDeckSpan(IServerPlayer by, ItemSlot slot, ItemCoil coil, double consumeBlocks, double blocksPerSide, int strands, bool spliced, RopeSpec cableSpec, Lay lay)
        {
            var (towers, backstays, isGrand, width) = (lay.Towers, lay.Backstays, lay.Grand, lay.Width);
            bool isSuspension = towers is { Count: >= 4 };
            var spanSpec = new SpanSpec
            {
                Kind = isSuspension ? "bridgewerks:suspension" : "bridgewerks:catenary",
                Style = isSuspension ? SpanStyle.Suspension : SpanStyle.Deck,
                Width = width,
                SlatKgPerBlock = 18.0 * (width / 1.4),
                MaxSlopeCos = lay.Stepped ? 0.55 : 0.68,
                HasHandrails = true,
                HandrailHeight = isGrand ? 1.15 : 1.05,
                Cable = cableSpec
            };

            // Start unplanked so the player can tune sag first, then lay planks/stone/grate by hand OR feed from either anchor!
            int stations = Math.Max(3, (int)Math.Ceiling(lay.Length / 0.95));
            var emptyPlanks = new bool[stations];
            var sp = isSuspension ? Atlas.AddSpan(spanSpec, lay.AL, lay.AR, lay.BL, lay.BR, lay.Length, emptyPlanks, lay.Tops) : Atlas.AddSpan(spanSpec, lay.AL, lay.AR, lay.BL, lay.BR, lay.Length, emptyPlanks);
            if (sp == null) { Err(by, "no-bridge"); return null; }
            TakenFrom(sp);              // from the first moment on, or a cable that is coiled up at once would be paid for twice

            var meta = new SpanMeta
            {
                DeckKind = "plank",
                DeckTexture = "game:block/wood/planks/oak1",
                DeckItemCode = "game:plank-oak",
                CoilCode = coil.Code.ToString(),
                CoilStrands = strands,
                CoilBlocksPerSide = blocksPerSide,
                Spliced = spliced,
                Stepped = lay.Stepped,
                ItemsPerSlat = width > 2.6 ? 3 : (width > 1.2 ? 2 : 1),
                Towers = towers?.SelectMany(t => new[] { t.X, t.Y, t.Z }).ToArray(),
                Backstays = backstays?.SelectMany(b => new[] { b.X, b.Y, b.Z }).ToArray(),
                Paint = isSuspension ? (lay.Paint ?? "iron") : null,
                Truss = isSuspension && isGrand
            };
            meta.CoilBlocksPerSide += (ConsumeMatchingCoils(by, slot, coil, consumeBlocks, strands, spliced) - consumeBlocks) / 2;
            sp.Note = meta.Pack();
            var endPos = WorldOf(lay.BL) ?? by.Entity.Pos.XYZ;
            Sound("effect/ropestretch", endPos);
            string msgKey = isSuspension
                ? (backstays != null ? "grand-suspension-created" : "suspension-created")
                : "deck-created";
            Tell(by, msgKey, lay.Length.ToString("0.#"), width.ToString("0.#"));
            return sp;
        }

        void ComputePairedEnds(BlockPos posA, BlockPos sibA, BlockPos posB, BlockPos sibB, out RopeEnd aL, out RopeEnd aR, out RopeEnd bL, out RopeEnd bR, out double width)
        {
            aL = AnchorEnd(posA); aR = AnchorEnd(sibA);
            var eB1 = AnchorEnd(posB); var eB2 = AnchorEnd(sibB);
            var vA = WorldOf(aR) - WorldOf(aL);
            var vB = WorldOf(eB2) - WorldOf(eB1);
            // Keep left/right uncrossed
            if (vA.Dot(vB) < 0) (bL, bR) = (eB2, eB1); else (bL, bR) = (eB1, eB2);
            width = GameMath.Clamp((vA.Length() + vB.Length()) * 0.5, 0.9, 4.0);
        }

        // ------------------------------------------------------------ 2. Anchor Feed Decking (Slide slats/roadway out from either anchor)

        public bool OnAnchorFeedDeck(IServerPlayer by, ItemSlot slot, BlockSelection sel)
        {
            if (Atlas == null || !DeckMaterial.TryMatch(slot?.Itemstack, out var mat)) return false;
            var span = FindSpansAt(Atlas, sel.Position).FirstOrDefault(s => s.Spec.Style != SpanStyle.VBridge && s.State == SpanState.Intact) ?? FromTwoRopes(by, sel.Position);
            if (span == null) return false;
            if (!MayWork(by, span)) return true;

            // Decide whether this anchor is end A (fill 0..N-1) or end B (fill N-1..0)
            bool fromA = TiedTo(span.ALeft, sel.Position, Atlas) || TiedTo(span.ARight, sel.Position, Atlas);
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
            var meta = DeckOf(by, span, by.Entity.Pos.XYZ);
            if (slatIndex >= span.Stations || span.Planks[slatIndex]) return true;
            int widthBonus = span.Spec.Width > 2.8 ? 2 : (span.Spec.Width > 2.0 ? 1 : 0);
            int cost = Math.Max(1, mat.BaseItemsPerSlat + (mat.Kind is "stone" or "grate" ? (span.Spec.Width > 2.6 ? 1 : 0) : widthBonus));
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

            // Every bay knows what lies in it
            double kg = mat.KgPerBlock * (span.Spec.Width / 1.4);
            meta.Lay(slatIndex, new DeckLot { Kind = mat.Kind, Texture = mat.Texture, Item = mat.ItemCode, Per = cost, Kg = kg });
            meta.DeckKind = mat.Kind;
            meta.DeckTexture = mat.Texture;
            meta.DeckItemCode = mat.ItemCode;
            meta.ItemsPerSlat = cost;
            span.Note = meta.Pack();

            Atlas.SetSpanSlat(span.Id, slatIndex, true);
            Atlas.SetSpanSlatMass(span.Id, meta.MeanKg(span.Planks));
            span.SampleSurface((slatIndex + 0.5) / span.Stations, 0, out var at, out _, out _);
            string snd = mat.Kind == "stone" ? "block/rock-hit-pickaxe" : (mat.Kind == "grate" ? "block/anvil" : "block/planks");
            Sound(snd, at, 16, 0.95f + (float)(sapi.World.Rand.NextDouble() * 0.12));

            int count = span.Planks.Count(p => p);
            Tell(by, "slat-placed", count, span.Stations);
            return true;
        }

        // ------------------------------------------------------------ 3. Deck-Edge Lantern Hanging

        void ToggleBridgeLantern(IServerPlayer by, ItemSlot slot, ISpan span, int slatIndex, Vec3d at)
        {
            if (span.Spec.Style == SpanStyle.VBridge || span.State != SpanState.Intact) return;
            var meta = SpanMeta.Unpack(span.Note);
            bool creative = by.WorldData.CurrentGameMode == EnumGameMode.Creative;

            if (meta.TakeLamp(slatIndex) is { } lamp)
            {
                span.Note = meta.Pack();
                if (!creative) GiveBackLantern(by, lamp, at);
                Sound("block/anvil", at, 14, 1.15f);
                Tell(by, "lantern-removed", slatIndex + 1);
                return;
            }

            if (!DeckMaterial.IsLantern(slot?.Itemstack)) return;
            string code = slot.Itemstack.Collectible.Code.ToString();
            string mat = slot.Itemstack.Attributes?.GetString("material", "iron") ?? "iron";
            string lining = slot.Itemstack.Attributes?.GetString("lining", "plain") ?? "plain";
            string glass = slot.Itemstack.Attributes?.GetString("glass", "quartz") ?? "quartz";
            if (!creative)
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }
            meta.HangLamp(slatIndex, code, $"{mat}|{lining}|{glass}");
            span.Note = meta.Pack();
            Sound("block/anvil", at, 16, 1.05f);
            Tell(by, "lantern-hung", slatIndex + 1);
        }

        // ------------------------------------------------------------ 4. Sag Tuning & Safe Unoccupied Dismantle

        public bool OnAnchorTune(IServerPlayer by, BlockSelection sel, bool slacken)
        {
            if (Atlas == null) return false;
            var span = FindSpansAt(Atlas, sel.Position).FirstOrDefault(s => s.State == SpanState.Intact);
            if (span == null) return false;

            var wA = WorldOf(span.ALeft); var wB = WorldOf(span.BLeft);
            if (wA == null || wB == null) return false;
            if (!MayWork(by, span)) return true;
            double chord = wA.DistanceTo(wB);
            double step = Math.Max(0.25, chord * 0.015);
            double target = slacken ? span.Length + step : span.Length - step;

            if (!slacken && target < chord * 1.005) { Err(by, "taut-limit"); return true; }
            if (slacken && target > chord * 1.45) { Err(by, "slack-limit"); return true; }

            // A bridge of three ropes hangs no deeper than its rope is long. What it lacks comes out of the bag, for coiled up it is a rope of that length.
            if (slacken && span.Spec.Style == SpanStyle.VBridge)
            {
                var of = SpanMeta.Unpack(span.Note); double strung = of.CoilBlocksPerSide > 0 ? of.CoilBlocksPerSide : span.Length, more = Math.Ceiling((target - strung) * 10 - .01) / 10;
                if (more > 0)
                {
                    var hand = by.InventoryManager.ActiveHotbarSlot; bool creative = by.WorldData.CurrentGameMode == EnumGameMode.Creative;
                    if (sapi.World.GetItem(new AssetLocation(of.CoilCode ?? "")) is not ItemCoil kind || !creative && TotalMatchingCoilLength(by, hand, of.CoilCode, of.CoilStrands, of.Spliced) + .01 < more) { Err(by, "slack-needs-rope", more.ToString("0.#")); return true; }
                    of.CoilBlocksPerSide = Math.Round(strung + ConsumeMatchingCoils(by, hand, kind, more, of.CoilStrands, of.Spliced), 1); span.Note = of.Pack();
                }
            }
            span.Note = DeckOf(by, span, wA).Pack();
            Atlas.SetSpanLength(span.Id, Math.Round(target, 2));
            DeckOf(by, span, wA);
            Sound("effect/ropestretch", wA, 14);
            Tell(by, slacken ? "slackened" : "tightened", target.ToString("0.#"));
            return true;
        }

        /// <summary>
        /// What lies in every bay of a bridge. With more rope there is room for another bay at the far end, and with less one has to come out and goes to whoever is at work, or lies at the post.
        /// The physics spreads its planks over the new number of bays; what somebody laid is what counts, and it is put back here.
        /// </summary>
        SpanMeta DeckOf(IServerPlayer by, ISpan span, Vec3d at)
        {
            var meta = SpanMeta.Unpack(span.Note); if (span.Spec.Style == SpanStyle.VBridge) return meta;
            meta.Know(span.Planks, span.Spec.SlatKgPerBlock);
            int n = span.Stations, was = meta.Bays.Length; var laid = meta.Laid(); if (n == was && laid.SequenceEqual(span.Planks)) return meta;

            bool creative = by?.WorldData.CurrentGameMode == EnumGameMode.Creative;
            for (int i = n; i < was; i++)
            {
                if (meta.LotAt(i, laid) is { } lot && !creative) GiveBackItem(by, lot.Item, Math.Max(1, lot.Per), at);
                if (meta.TakeLamp(i) is { } lamp && !creative) GiveBackLantern(by, lamp, at);
            }
            if (n != was) meta.Bays = n < was ? meta.Bays[..n] : meta.Bays.PadRight(n, '-');
            span.Note = meta.Pack();
            Atlas.SetSpanPlanks(span.Id, meta.Laid());
            if (span.Planks.Contains(true)) Atlas.SetSpanSlatMass(span.Id, meta.MeanKg(span.Planks));
            return meta;
        }

        // ------------------------------------------------------------ Cables that somebody else coils up

        sealed class Watch { public IRope Left, Right; public double Taken; public string Note, Bays; }
        readonly Dictionary<Guid, Watch> watched = new();

        /// <summary>With RopeWerks a cable of a bridge can be coiled up like any other rope. How much rope of this bridge somebody already has in the bag that way.</summary>
        double TakenFrom(ISpan span)
        {
            if (!watched.TryGetValue(span.Id, out var w)) watched[span.Id] = w = new Watch();
            void See(Guid now, ref IRope was)
            {
                if (now != Guid.Empty) { if (was?.Id != now) was = Atlas.GetRope(now) ?? was; }
                else if (was != null) { w.Taken += Math.Round(was.Full, 1); was = null; }
            }
            See(span.LeftRopeId, ref w.Left); See(span.RightRopeId, ref w.Right);
            return w.Taken;
        }

        /// <summary>Another mod can hang bridges of its own in Atlas Core. What they are made of is not known here.</summary>
        internal static bool Ours(ISpan span) => span?.Spec.Kind?.StartsWith("bridgewerks:", StringComparison.Ordinal) == true;

        /// <summary>Looks after the bridges of this mod: who coils up one of the cables has taken the bridge down, and a cable that was hauled in or let out does not change what was laid.</summary>
        void LookAfter(ISpan span)
        {
            if (!Ours(span)) return;
            var post = WorldOf(span.ALeft) ?? WorldOf(span.BLeft) ?? span.LeftPoints[0];
            if (TakenFrom(span) > 0)
            {
                // Who did it is not told. The rest of the bridge lies at the end that somebody is nearest to, and not across the gorge.
                var near = sapi.World.AllOnlinePlayers.Where(p => p?.Entity != null).Select(p => p.Entity.Pos.XYZ).ToList(); double Off(Vec3d at) => near.Count == 0 ? 0 : near.Min(q => q.SquareDistanceTo(at));
                TakeDown(null, span, WorldOf(span.BLeft) is { } other && Off(other) < Off(post) ? other : post); return;
            }
            if (span.Spec.Style == SpanStyle.VBridge) return;
            var w = watched[span.Id];
            if (!ReferenceEquals(w.Note, span.Note)) (w.Note, w.Bays) = (span.Note, SpanMeta.Unpack(span.Note).Bays);
            bool same = w.Bays?.Length == span.Stations; for (int i = 0; same && i < w.Bays.Length; i++) same = w.Bays[i] != '-' == span.Planks[i];
            if (!same) span.Note = DeckOf(null, span, post).Pack();
        }

        /// <summary>Takes a bridge down and gives everything back: rope, deck and lanterns, to a player or on the ground.</summary>
        void TakeDown(IServerPlayer by, ISpan span, Vec3d at)
        {
            double taken = TakenFrom(span); var meta = DeckOf(by, span, at); bool single = span.Spec.Style == SpanStyle.VBridge;
            var deck = single ? new List<DeckLot>() : Enumerable.Range(0, span.Stations).Select(i => meta.LotAt(i, span.Planks)).Where(l => l != null).ToList();
            bool leftGone = span.LeftRopeId == Guid.Empty, left = InTwo(span, false), right = InTwo(span, true);
            int hooks = new[] { span.LeftRopeId, span.RightRopeId }.Select(Atlas.GetRope).Sum(r => (HookOps.HasHook(r, false) ? 1 : 0) + (HookOps.HasHook(r, true) ? 1 : 0));
            Atlas.RemoveSpan(span.Id); watched.Remove(span.Id); lastCreakMs.Remove(span.Id);
            if (by?.WorldData.CurrentGameMode == EnumGameMode.Creative) return;

            double each = meta.CoilBlocksPerSide > 0 ? meta.CoilBlocksPerSide : span.Length, rope = Math.Round((single ? each : each * 2) - taken, 1);
            // In as many pieces as it was strung, and together never more than was taken for it.
            if (single) GiveBackSide(by, meta, rope, false, at);
            else if (taken > 0) GiveBackSide(by, meta, rope, leftGone ? right : left, at);
            else { double one = Math.Round(rope / 2, 1); GiveBackSide(by, meta, one, left, at); GiveBackSide(by, meta, rope - one, right, at); }
            foreach (var kind in deck.GroupBy(l => l.Item)) GiveBackItem(by, kind.Key, kind.Sum(l => Math.Max(1, l.Per)), at);
            HookOps.GiveHooks(sapi.World, Atlas, by, hooks, at);
            while (meta.Lanterns is { Count: > 0 } && meta.TakeLamp(meta.Lanterns[0]) is { } lamp) GiveBackLantern(by, lamp, at);
        }

        public bool OnAnchorDismantle(IServerPlayer by, BlockSelection sel)
        {
            if (Atlas == null) return false;
            if (sel.Position.dimension == 0 && !sapi.World.Claims.TryAccess(by, sel.Position, EnumBlockAccessFlags.BuildOrBreak)) return false;

            // The bridge first, as the hint says. Another rope that is tied here as well is coiled up at its own knot.
            if (FindSpansAt(Atlas, sel.Position).FirstOrDefault() is { } span) return DismantleSpan(by, span);
            if (FirstCableAt(sel.Position) is { } first)
            {
                if (!MayWork(by, first.A, first.B) || InUse(by, first)) return true;
                if (!HookOps.HasToken(first.Note, FirstCable))
                {
                    sapi.ModLoader.GetModSystem<RopeSystem>()?.CoilUp(by, first, TiedTo(first.B, sel.Position, Atlas));
                    return true;
                }
                TakeUp(by, first);
                if (CoilOf(first) is { } kind && by.WorldData.CurrentGameMode != EnumGameMode.Creative) GiveBackCoil(by, first.Spec.Kind, first.Full, kind.StrandsOf(first), IsSpliced(first), by.Entity.Pos.XYZ);
                Tell(by, "cancelled");
                return true;
            }
            return false;
        }

        public bool DismantleSpan(IServerPlayer by, ISpan span)
        {
            if (Atlas == null || span == null) return false;
            if (!MayWork(by, span)) return false;

            // Safety check: refuse to delete a bridge while anyone is standing on it!
            if (IsSpanOccupied(span))
            {
                Err(by, "occupied-dismantle");
                return true;
            }

            var at = WorldOf(span.ALeft) ?? by.Entity.Pos.XYZ;
            TakeDown(by, span, by.Entity.Pos.XYZ);       // what does not fit into the bag lies where they stand, not across the gorge
            Sound("effect/ropestretch", at);
            Tell(by, "dismantled");
            return true;
        }

        /// <summary>Into the bag, and what does not fit there on the ground.</summary>
        void Give(IServerPlayer by, ItemStack stack, Vec3d at)
        {
            by?.InventoryManager.TryGiveItemstack(stack, true);
            if (stack.StackSize > 0) sapi.World.SpawnItemEntity(stack, at.AddCopy(0, 0.5, 0));
        }

        void GiveBackLantern(IServerPlayer by, (string Code, string Attrs) lamp, Vec3d at)
        {
            var obj = sapi.World.GetBlock(new AssetLocation(string.IsNullOrEmpty(lamp.Code) ? "game:lantern-large-up" : lamp.Code));
            if (obj == null) return;
            var parts = (string.IsNullOrEmpty(lamp.Attrs) ? "iron|plain|quartz" : lamp.Attrs).Split('|'); var st = new ItemStack(obj, 1);
            string Part(int i, string or) => parts.Length > i && parts[i].Length > 0 ? parts[i] : or;
            st.Attributes.SetString("material", Part(0, "iron"));
            st.Attributes.SetString("lining", Part(1, "plain"));
            st.Attributes.SetString("glass", Part(2, "quartz"));
            Give(by, st, at);
        }

        void GiveBackItem(IServerPlayer by, string itemCode, int count, Vec3d dropAt)
        {
            if (count <= 0 || string.IsNullOrEmpty(itemCode)) return;
            CollectibleObject obj = (CollectibleObject)sapi.World.GetItem(new AssetLocation(itemCode))
                ?? sapi.World.GetBlock(new AssetLocation(itemCode));
            if (obj == null) return;
            while (count > 0)
            {
                int take = Math.Min(count, obj.MaxStackSize);
                Give(by, new ItemStack(obj, take), dropAt);
                count -= take;
            }
        }

        void GiveBackCoil(IServerPlayer by, string code, double blocks, int strands, bool spliced, Vec3d at)
        {
            if (string.IsNullOrEmpty(code)) return;
            if (sapi.World.GetItem(new AssetLocation(code)) is not ItemCoil coil) return;
            int clampedStrands = Math.Clamp(strands, 1, ItemCoil.MostStrands);
            double rem = Math.Round(blocks, 1);     // in tenths, or a last piece could round to nothing and never end
            while (rem > 0.05)
            {
                double chunk = Math.Min(ItemCoil.Longest, Math.Round(rem, 1));
                Give(by, coil.Roll(chunk, clampedStrands, spliced), at);
                rem -= chunk;
            }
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

        // ------------------------------------------------------------ 5. Piece-by-Piece Decking, Lanterns & Axe Pry (Client -> Server)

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
            if (pkt.What is BridgeAct.AnchorFeed or BridgeAct.AnchorTune or BridgeAct.AnchorDismantle or BridgeAct.AnchorCoil or BridgeAct.AnchorTie)
            {
                var pos = new BlockPos(pkt.Bx, pkt.By % BlockPos.DimensionBoundary, pkt.Bz, pkt.By / BlockPos.DimensionBoundary);
                // A post aboard a ship is a block in the ship's berth. How far off it is, is measured from where the ship is.
                var mid = Atlas.TryFindAboard(pos, out var ship, out var cell) ? ship.LocalToWorld(new Vec3d(cell.X + 0.5, cell.Y + 0.5, cell.Z + 0.5)) : pos.ToVec3d().Add(0.5, 0.5, 0.5);
                if (mid.DistanceTo(by.Entity.Pos.XYZ.AddCopy(0, 1.5, 0)) > Math.Min(by.WorldData.PickingRange, Reach) + 2.5) return;
                if (sapi.World.BlockAccessor.GetBlock(pos) is not BlockAnchor) return;
                var sel = new BlockSelection { Position = pos, Face = BlockFacing.UP };
                if (pkt.What == BridgeAct.AnchorTie) PostPair.TieAt(sapi, by, sel);
                else if (pkt.What == BridgeAct.AnchorCoil) OnAnchorCoil(by, by.InventoryManager.ActiveHotbarSlot, sel, pkt.Flag);
                else if (pkt.What == BridgeAct.AnchorFeed) OnAnchorFeedDeck(by, by.InventoryManager.ActiveHotbarSlot, sel);
                else if (pkt.What == BridgeAct.AnchorTune) OnAnchorTune(by, sel, pkt.Flag);
                else OnAnchorDismantle(by, sel);
                return;
            }
            if (pkt.What == BridgeAct.SpanDismantle)
            {
                if (!Guid.TryParse(pkt.SpanId ?? "", out var dsid) || Atlas.GetSpan(dsid) is not { } dspan || !Ours(dspan)) return;
                var from = by.Entity.Pos.XYZ.AddCopy(0, 1.5, 0); double reach = Math.Min(by.WorldData.PickingRange, Reach) + 2.5;
                if (dspan.LeftPoints.Concat(dspan.RightPoints).All(q => q.DistanceTo(from) > reach)) return;
                DismantleSpan(by, dspan);
                return;
            }
            if (!Guid.TryParse(pkt.SpanId ?? "", out var sid) || Atlas.GetSpan(sid) is not { } span || !Ours(span)) return;
            if (pkt.SlatIndex < 0 || pkt.SlatIndex >= span.Stations) return;

            span.SampleSurface((pkt.SlatIndex + 0.5) / span.Stations, 0, out var at, out _, out _);
            var eye = by.Entity.Pos.XYZ.AddCopy(0, 1.5, 0);
            if (at.DistanceTo(eye) > Math.Min(by.WorldData.PickingRange, Reach) + 2.5) return;
            if (!MayWork(by, span)) return;

            var slot = by.InventoryManager.ActiveHotbarSlot;
            if (pkt.What == BridgeAct.ToggleLantern)
            {
                ToggleBridgeLantern(by, slot, span, pkt.SlatIndex, at);
                return;
            }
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
                var meta = DeckOf(by, span, at);
                if (pkt.SlatIndex >= span.Stations || !span.Planks[pkt.SlatIndex]) return;
                var lot = meta.LotAt(pkt.SlatIndex, span.Planks);
                meta.Lift(pkt.SlatIndex);
                span.Note = meta.Pack();
                Atlas.SetSpanSlat(span.Id, pkt.SlatIndex, false);
                if (span.Planks.Contains(true)) Atlas.SetSpanSlatMass(span.Id, meta.MeanKg(span.Planks));
                if (by.WorldData.CurrentGameMode != EnumGameMode.Creative)
                {
                    slot.Itemstack.Collectible.DamageItem(sapi.World, by.Entity, slot);
                    slot.MarkDirty();
                    if (lot != null) GiveBackItem(by, lot.Item, Math.Max(1, lot.Per), at);
                }
                Sound("block/planks", at, 16, 0.8f);
                Tell(by, "slat-removed", span.Planks.Count(p => p), span.Stations);
            }
        }

        // ------------------------------------------------------------ 6. Strain Audio & Physics Events

        /// <summary>From this share of its strength on a bridge creaks, and from the second on single strands part.</summary>
        public const double Creaks = .7, Parts = .9;

        void ServerTick(float dt)
        {
            if (Atlas == null) return;
            long now = sapi.World.ElapsedMilliseconds;
            foreach (var sp in Atlas.Spans.ToList()) LookAfter(sp);
            if (watched.Count > Atlas.Spans.Count) foreach (var id in watched.Keys.Where(k => Atlas.GetSpan(k) == null).ToList()) { watched.Remove(id); lastCreakMs.Remove(id); }
            foreach (var sp in Atlas.Spans)
            {
                if (sp.State != SpanState.Intact || sp.Strain < Creaks) continue;
                if (lastCreakMs.TryGetValue(sp.Id, out long prev) && now - prev < (sp.Strain > Parts ? 600 : 1600)) continue;
                lastCreakMs[sp.Id] = now;
                var pts = sp.LeftPoints;
                Sound("block/woodcreak_1", pts[pts.Count / 2], 24, 0.85f + (float)Math.Min(0.4, (sp.Strain - 0.6) * 0.9));
                // The pull is hardest at the posts, so that is where the first strands part.
                if (sp.Strain > Parts) Sound(sp.Spec.Cable?.Chain == true ? "effect/anvilhit1" : "effect/roperip", sapi.World.Rand.Next(2) == 0 ? pts[0] : pts[^1], 24, 1.5f, .35f);
            }
            // A begun rope stays begun while a coil of it is in the hotbar and nobody walks off with it. So the post on the other side can be set with the rope in tow.
            foreach (var uid in activeStringing.Keys.ToList())
            {
                string of = activeStringing[uid].CoilCode;
                if (sapi.World.PlayerByUid(uid) is not IServerPlayer sp || sp.InventoryManager?.GetHotbarInventory()?.Any(s => s?.Itemstack?.Collectible is ItemCoil c && c.Code.ToString() == of) != true || sp.Entity == null || sp.Entity.Pos.XYZ.DistanceTo(activeStringing[uid].WorldA) > 300)
                {
                    activeStringing.Remove(uid);
                    if (sapi.World.PlayerByUid(uid) is IServerPlayer online) SendPreview(online, null);
                }
                else if (!StillTied(activeStringing[uid])) { activeStringing.Remove(uid); SendPreview(sp, null); Tell(sp, "cancelled"); }
                // The second post is often set after the rope was begun. It is looked for while that bank is in sight, because at the end of a long way over it may not be.
                else if (activeStringing[uid] is { PairedA: null } alone && Loaded(alone.AnchorA) && SecondPost(sp, alone.AnchorA) != null) { PairUp(sp, alone); SendPreview(sp, alone); }
                else if (activeStringing[uid] is { EndAL.Tie: RopeTie.Body } adrift && WorldOf(adrift.EndAL).DistanceTo(adrift.WorldA) > .25) SendPreview(sp, adrift);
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
            // Coiled up and not cut: then the whole bridge comes down, and not only a quarter of a second later.
            if ((rightSide ? sp.RightRopeId : sp.LeftRopeId) == Guid.Empty) { sapi.Event.EnqueueMainThreadTask(() => { if (Atlas.GetSpan(sp.Id) is { } there) LookAfter(there); }, "bridgewerks-cable"); return; }
            Sound(sp.Spec.Cable?.Chain == true ? "effect/anvilhit1" : "effect/roperip", mid, 32);
        }

        readonly Dictionary<(Guid Bridge, bool Far, BlockPos Block), long> towerTold = new();

        /// <summary>A tower has let go of its main cable. It is heard, and whoever is near reads which block did not hold. The blocks stay where they are.</summary>
        void OnSpanTowerGaveWay(ISpan sp, int top, BlockPos weakest)
        {
            if (!Ours(sp)) return;
            var at = sp.TowerTops.Count > top ? sp.TowerTops[top] : sp.LeftPoints[top < 2 ? 0 : sp.LeftPoints.Count - 1];
            // Two cables on one tower come off together, and that is one message. Another tower that goes with it is one more.
            var tower = (sp.Id, top > 1, weakest?.Copy()); long now = sapi.World.ElapsedMilliseconds; if (towerTold.TryGetValue(tower, out long last) && now - last < 1000) return;
            if (towerTold.Count > 64) towerTold.Clear(); towerTold[tower] = now;
            Sound("effect/roperip", at, 48); Sound("block/woodcreak_1", at, 48, .6f);
            var post = WorldOf(top switch { 0 => sp.ALeft, 1 => sp.ARight, 2 => sp.BLeft, _ => sp.BRight }); int high = weakest == null || post == null ? 0 : weakest.Y - (int)Math.Floor(post.Y);
            string block = weakest == null ? null : sapi.World.BlockAccessor.GetBlock(weakest).GetPlacedBlockName(sapi.World, weakest);
            foreach (var p in sapi.World.AllOnlinePlayers)
                if (p is IServerPlayer near && near.Entity is { } e && Atlas.PosInWorld(e).XYZ.DistanceTo(at) < 64)
                    if (block == null) Tell(near, "tower-gone"); else Tell(near, high > 0 ? "tower-gave-way" : "tower-gave-way-foot", block, high);
        }

        void OnSpanEndCameOff(ISpan sp, int corner)
        {
            var pts = sp.LeftPoints;
            if (pts.Count > 0) Sound("effect/ropestretch", pts[corner < 2 ? 0 : pts.Count - 1], 24);
        }
    }
}
