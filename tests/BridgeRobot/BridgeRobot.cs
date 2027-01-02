using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using AtlasCore.Api;
using AtlasCore.Runtime;
using BridgeWerks;
using RopeWerks;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace BridgeRobot
{
    public class Pretend : DispatchProxy
    {
        readonly Dictionary<string, System.Func<object[], object>> says = new();
        protected override object Invoke(MethodInfo m, object[] a) =>
            says.TryGetValue(m.Name, out var f) ? f(a) : (m.ReturnType == typeof(void) || !m.ReturnType.IsValueType ? null : Activator.CreateInstance(m.ReturnType));
        public static T Of<T>(params (string Name, System.Func<object[], object> Says)[] all) where T : class
        {
            var p = Create<T, Pretend>();
            foreach (var (n, f) in all) ((Pretend)(object)p).says[n] = f;
            return p;
        }
    }

    /// <summary>
    /// Bridges on a bare server, with a stand-in for the player. Every check has a lane of its own, and all of them run at the same time,
    /// so one start of the server and one wait for the bridges to settle is enough. "all" builds and checks, "again" looks at what a restart left.
    /// </summary>
    public sealed partial class BridgeRobotMod : ModSystem
    {
        ICoreServerAPI sapi; IAtlasPhysicsApi atlas; BridgeSystem bridges;
        IEnumerator<double> active; double wait; long tick; int pass, fail; string mode = "";
        readonly List<EntityAgent> walkers = new(); double walkOwed; readonly Dictionary<EntityAgent, (ISpan Span, double U)> loads = new();
        int ox, oy, oz;                        // the first post of lane 0
        const int Lane = 9, Deep = 24;         // blocks between lanes, and free air below the posts
        const string Kept = "bridgerobot";

        sealed class Guest : Vintagestory.Server.ServerPlayer, IServerPlayer, IPlayer
        {
            readonly Somebody who; readonly IPlayerInventoryManager bag; readonly IWorldPlayerData world; readonly IPlayerRole role;
            public Guest(Somebody who, IPlayerInventoryManager bag, IWorldPlayerData world, IPlayerRole role) : base(null, null) => (this.who, this.bag, this.world, this.role) = (who, bag, world, role);
            protected override void Init() { }
            public override string PlayerUID => who.Name;
            public override IPlayerRole Role { get => role; set { } }
            public override bool HasPrivilege(string p) => p == Privilege.useblock || p == Privilege.buildblocks;
            string IPlayer.PlayerName => who.Name;
            EntityPlayer IPlayer.Entity => who.Body;
            IPlayerInventoryManager IPlayer.InventoryManager => bag;
            IWorldPlayerData IPlayer.WorldData => world;
            PlayerGroupMembership[] IPlayer.Groups => Array.Empty<PlayerGroupMembership>();
            string IServerPlayer.LanguageCode => "en";
            void IServerPlayer.SendMessage(int group, string message, EnumChatType type, string data) => who.Told.Add(message);
            void IServerPlayer.SendIngameError(string code, string message, params object[] with) => who.Told.Add(code);
        }

        sealed class Somebody
        {
            public string Name; public int Slots = 999; public IServerPlayer Player; public EntityPlayer Body; public InventoryGeneric Bar; public readonly List<string> Told = new();
            public ItemSlot Hand => Bar[0];
            public string Last => Told.Count == 0 ? "" : Told[^1];
        }

        Somebody Person(string name, long id)
        {
            var p = new Somebody { Name = name, Body = new EntityPlayer { EntityId = id, World = sapi.World }, Bar = new InventoryGeneric(60, "hotbar-" + name, sapi) };
            var bag = Pretend.Of<IPlayerInventoryManager>(
                ("get_ActiveHotbarSlot", _ => p.Bar[0]), ("get_OffhandHotbarSlot", _ => p.Bar[1]),
                ("GetOwnInventory", a => (string)a[0] == GlobalConstants.hotBarInvClassName ? p.Bar : null), ("GetHotbarInventory", _ => p.Bar),
                ("TryGiveItemstack", a =>
                {
                    // as the game does it: onto the piles that are there, then into free slots, and what does not fit stays in the stack it was given
                    var st = (ItemStack)a[0]; int had = st.StackSize;
                    foreach (var x in p.Bar.Where(x => !x.Empty && x.Itemstack.Equals(sapi.World, st, GlobalConstants.IgnoredStackAttributes)).Concat(p.Bar.Where(x => x.Empty).ToArray()).Take(p.Slots))
                    {
                        int n = Math.Min(st.StackSize, st.Collectible.MaxStackSize - x.StackSize); if (n <= 0) continue;
                        if (x.Empty) { x.Itemstack = st.Clone(); x.Itemstack.StackSize = n; } else x.Itemstack.StackSize += n;
                        st.StackSize -= n;
                    }
                    return st.StackSize < had;
                }));
            var world = Pretend.Of<IWorldPlayerData>(("get_CurrentGameMode", _ => EnumGameMode.Survival), ("get_PickingRange", _ => 4.5f));
            p.Player = new Guest(p, bag, world, Pretend.Of<IPlayerRole>(("get_PrivilegeLevel", _ => 0)));
            return p;
        }

        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

        public override void StartServerSide(ICoreServerAPI api)
        {
            if (Environment.GetEnvironmentVariable("BRIDGE_TEST_MODE") != "1") return;
            sapi = api;
            api.ChatCommands.Create("bridgetest").WithDescription("BridgeWerks checks on a throw-away server").RequiresPrivilege(Privilege.controlserver)
                .WithArgs(api.ChatCommands.Parsers.Word("mode")).HandleWith(a =>
                {
                    atlas = api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null; bridges = api.ModLoader.GetModSystem<BridgeSystem>();
                    if (atlas == null || bridges == null) return TextCommandResult.Error("Atlas Core or BridgeWerks is missing");
                    mode = (string)a[0]; pass = fail = 0; wait = 0; active = (mode == "again" ? Again() : mode == "cuts" ? Cuts() : mode == "steps" ? Steps() : mode == "rim" ? Rims() : mode == "pairs" ? Pairs() : mode == "old" ? Old() : mode == "upgraded" ? Upgraded() : mode == "oldtowers" ? OldTowers() : mode == "newtowers" ? NewTowers() : All()).GetEnumerator();
                    tick = api.Event.RegisterGameTickListener(Step, 20);
                    return TextCommandResult.Success("started " + mode);
                });
        }

        void Say(string s) => sapi.Logger.Notification("[bridgetest] {0}", s);
        void Check(string name, bool ok, FormattableString how) { if (ok) pass++; else fail++; Say($"{(ok ? "PASS" : "FAIL")} {name}: {FormattableString.Invariant(how)}"); }

        void Step(float dt)
        {
            if (active == null) return;
            // whoever stands on a bridge says so again in every tick, as the walking does it in the game
            foreach (var (e, on) in loads)
                if (atlas.GetSpan(on.Span.Id) is { State: SpanState.Intact } s && s.SampleSurface(on.U, 0, out var at, out _, out _))
                    AtlasGridRegistry.ForSide(EnumAppSide.Server).SpanCarriers[e.EntityId] = new SpanCarrierState { SpanId = s.Id, U = on.U, V = 0, LastSurfacePos = at, LastContactMs = sapi.World.ElapsedMilliseconds };
            // nobody is online, so nobody but us moves the animals
            walkers.RemoveAll(e => !e.Alive || e.State == EnumEntityState.Despawned); walkOwed = Math.Min(walkOwed + dt, .3);
            for (; walkOwed > 0; walkOwed -= 1 / 30.0) foreach (var e in walkers) foreach (var b in e.SidedProperties.Behaviors) if (b is IPhysicsTickable t) { t.OnPhysicsTick(1f / 30); t.AfterPhysicsTick(1f / 30); }
            if ((wait -= Math.Min(.05, dt)) > 0) return;
            try { if (active.MoveNext()) { wait = Math.Max(0, wait + active.Current); return; } }
            catch (Exception e) { Check("nothing is thrown", false, $"{e.ToString().Replace("\r", "").Replace("\n", " | ")}"); }
            active = null; sapi.Event.UnregisterGameTickListener(tick);
            Say($"DONE {mode} pass={pass} fail={fail}");
        }

        // ------------------------------------------------------------ two banks and a gap

        int Id(string code) => sapi.World.GetBlock(new AssetLocation(code))?.Id ?? throw new Exception("no block " + code);
        BlockPos A(int lane) => new(ox, oy, oz + lane * Lane, 0);
        BlockPos B(int lane, int gap, int up = 0) => new(ox + gap, oy + up, oz + lane * Lane, 0);
        void Set(string code, BlockPos at) => sapi.World.BlockAccessor.SetBlock(Id(code), at);

        IEnumerable<double> Ground(int lanes)
        {
            var sp = sapi.World.DefaultSpawnPosition.AsBlockPos; var ba = sapi.World.BlockAccessor; (ox, oz) = (sp.X + 8, sp.Z + 8);
            int cx0 = (ox - 60) >> 5, cx1 = (ox + 100) >> 5, cz0 = (oz - 8) >> 5, cz1 = (oz + lanes * Lane + 8) >> 5; bool there = false;
            sapi.WorldManager.LoadChunkColumnPriority(cx0, cz0, cx1, cz1, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => there = true });
            for (int i = 0; i < 300 && !there; i++) yield return .1;
            oy = ba.GetTerrainMapheightAt(new BlockPos(ox, 0, oz, 0)) + Deep;
        }

        /// <summary>The second post of a bank stands two blocks beside the first.</summary>
        static BlockPos Two(BlockPos post) => post.AddCopy(0, 0, 2);
        /// <summary>Two posts on each bank, or one. The bank is a pillar, so that nothing but the posts holds the bridge.</summary>
        void Posts(int lane, int gap, int up = 0, bool one = false)
        {
            foreach (var p in new[] { A(lane), B(lane, gap, up) }) { for (int i = 1; i < 4; i++) for (int x = -1; x <= 1; x++) for (int z = -1; z <= (one ? 1 : 3); z++) Set("game:rock-granite", p.AddCopy(x, -i, z)); Set("bridgewerks:anchor-east", p); if (!one) Set("bridgewerks:anchor-east", Two(p)); }
        }
        /// <summary>A post on a pillar of its own.</summary>
        void Post(BlockPos q) { for (int i = 1; i < 4; i++) Set("game:rock-granite", q.AddCopy(0, -i, 0)); Set("bridgewerks:anchor-east", q); }

        ItemStack Coil(string kind, double blocks, int strands = 1, bool spliced = false) => ((ItemCoil)sapi.World.GetItem(new AssetLocation("ropewerks:coil-" + kind))).Roll(blocks, strands, spliced);
        ItemStack Stack(string code, int n) => sapi.World.GetItem(new AssetLocation(code)) is { } i ? new ItemStack(i, n) : new ItemStack(sapi.World.GetBlock(new AssetLocation(code)) ?? throw new Exception("nothing called " + code), n);
        void Fill(Somebody p, params ItemStack[] what) { for (int i = 0; i < p.Bar.Count; i++) p.Bar[i].Itemstack = i < what.Length ? what[i] : null; }
        void Hold(Somebody p, string start) { var s = p.Bar.FirstOrDefault(x => x.Itemstack?.Collectible.Code.ToString().StartsWith(start) == true); if (s == null) { p.Bar[0].TryFlipWith(p.Bar.First(x => x.Empty)); return; } if (s != p.Bar[0]) (p.Bar[0].Itemstack, s.Itemstack) = (s.Itemstack, p.Bar[0].Itemstack); }
        static BlockSelection At(BlockPos p) => new() { Position = p, Face = BlockFacing.UP, HitPosition = new Vec3d(.5, .8, .5) };
        void Coils(Somebody p, BlockPos at, bool ctrl = false) { Hold(p, "ropewerks:coil"); p.Body.Pos.SetPos(at.X + .5, at.Y, at.Z + 1.5); bridges.OnAnchorCoil(p.Player, p.Hand, At(at), ctrl); }
        /// <summary>Ties a coil to one place and its other end to another, as RopeWerks does it for a click on any block.</summary>
        void TieByHand(Somebody p, string coil, params BlockPos[] at) { Hold(p, coil); foreach (var q in at) { p.Body.Pos.SetPos(q.X + .5, q.Y, q.Z + 1.5); sapi.ModLoader.GetModSystem<RopeSystem>().Tie(p.Player, p.Hand, At(q)); } }
        /// <summary>The ropes between two posts that belong to no bridge, by the kind of coil they came from.</summary>
        string[] Loose(BlockPos a, BlockPos b) => atlas.Ropes.Where(r => (r.A.Cell?.Equals(a) == true && r.B.Cell?.Equals(b) == true || r.A.Cell?.Equals(b) == true && r.B.Cell?.Equals(a) == true) && !atlas.Spans.Any(s => s.LeftRopeId == r.Id || s.RightRopeId == r.Id)).Select(r => r.Spec.Kind).ToArray();
        ItemStack Lamp(string material, string lining) { var s = Stack("game:lantern-large-up", 1); s.Attributes.SetString("material", material); s.Attributes.SetString("lining", lining); s.Attributes.SetString("glass", "quartz"); return s; }
        /// <summary>What a client of RopeWerks sends for Ctrl and a right click at a knot.</summary>
        void CoilUp(Somebody p, Guid rope) { if (atlas.GetRope(rope) is not { } r) return; var at = r.PointAt(0); p.Body.Pos.SetPos(at.X, at.Y - 1.5, at.Z); var sys = sapi.ModLoader.GetModSystem<RopeSystem>();
            sys.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).First(m => m.GetParameters() is { Length: 2 } a && a[0].ParameterType == typeof(IServerPlayer) && a[1].ParameterType == typeof(RopeDeed)).Invoke(sys, new object[] { p.Player, new RopeDeed { Rope = rope.ToString("N"), What = RopeAct.CoilUp } }); }
        /// <summary>The rope that went into a bridge, both sides together. A hand's breadth more than hangs there, where its ropes were strung a little flatter so that one gets off again.</summary>
        static double Paid(ISpan s) => 2 * SpanMeta.Unpack(s.Note).CoilBlocksPerSide;
        /// <summary>How much of something lies around a place: pieces, or blocks of rope.</summary>
        double Lying(BlockPos at, string code) => sapi.World.GetEntitiesAround(at.ToVec3d(), 6, 4, e => e is EntityItem i && i.Itemstack?.Collectible.Code.ToString().StartsWith(code) == true).Cast<EntityItem>().Sum(i => i.Itemstack.Collectible is ItemCoil ? ItemCoil.LengthOf(i.Itemstack) : i.Itemstack.StackSize);
        void Claim(string owner, BlockPos from, BlockPos to, bool open = false) { var c = LandClaim.CreateClaim(owner, 1); c.AllowUseEveryone = open; c.OwnedByPlayerUid = owner; c.Areas.Add(new Cuboidi(from, to)); sapi.World.Claims.Add(c); }
        ISpan SpanAt(BlockPos p) => BridgeSystem.FindSpansAt(atlas, p).FirstOrDefault();
        ISpan String(Somebody p, int lane, int gap, bool ctrl = false, int up = 0) { Coils(p, A(lane)); Coils(p, B(lane, gap, up), ctrl); return SpanAt(A(lane)); }

        /// <summary>What a person has with them, one line for each kind: rope by its length, everything else by the piece.</summary>
        static SortedDictionary<string, double> Has(Somebody p)
        {
            var all = new SortedDictionary<string, double>();
            foreach (var s in p.Bar) if (s.Itemstack is { } i) { string k = i.Collectible.Code + (i.Collectible is ItemCoil ? $" x{ItemCoil.StrandsOf(i)}{(ItemCoil.IsSpliced(i) ? " spliced" : "")}" : ""); all[k] = all.GetValueOrDefault(k) + (i.Collectible is ItemCoil ? ItemCoil.LengthOf(i) : i.StackSize); }
            return all;
        }
        static string Line(SortedDictionary<string, double> h) => h.Count == 0 ? "nothing" : string.Join(", ", h.Select(k => FormattableString.Invariant($"{k.Value:0.#} {k.Key}")));
        static bool Same(SortedDictionary<string, double> a, SortedDictionary<string, double> b, double rope = .35) => a.Keys.Union(b.Keys).All(k => Math.Abs(a.GetValueOrDefault(k) - b.GetValueOrDefault(k)) <= (k.Contains("coil") ? rope : .01));

        /// <summary>The hand of the client: a click on one bay of the deck.</summary>
        void Bay(Somebody p, ISpan s, int bay, BridgeAct what)
        {
            s.SampleSurface((bay + .5) / s.Stations, 0, out var at, out _, out _); p.Body.Pos.SetPos(at.X, at.Y, at.Z);
            typeof(BridgeSystem).GetMethod("OnClientAct", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(bridges, new object[] { p.Player, new BridgeActPacket { SpanId = s.Id.ToString("N"), What = what, SlatIndex = bay } });
        }
        /// <summary>The hand of the client: a click on a post. The place is told as the client tells it, with the dimension counted into the height, and the feet are where they are in the world.</summary>
        void Click(Somebody p, BlockPos post, Vec3d feet, BridgeAct what, bool flag = false)
        {
            p.Body.Pos.SetPos(feet.X, feet.Y, feet.Z);
            typeof(BridgeSystem).GetMethod("OnClientAct", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(bridges, new object[] { p.Player, new BridgeActPacket { What = what, Bx = post.X, By = post.InternalY, Bz = post.Z, Flag = flag } });
        }
        int Feed(Somebody p, BlockPos post, ISpan s, string with, int most = 999) { int n = 0; for (; n < most && s.Planks.Contains(false); n++) { Hold(p, with); int had = s.Planks.Count(x => x); bridges.OnAnchorFeedDeck(p.Player, p.Hand, At(post)); if (s.Planks.Count(x => x) == had) break; } return n; }

        EntityAgent Creature(string code, Vec3d at, double kg = 0)
        {
            var type = sapi.World.GetEntityType(new AssetLocation(code)) ?? throw new Exception("no creature " + code); var e = (EntityAgent)sapi.World.ClassRegistry.CreateEntity(type);
            e.Pos.SetPos(at); e.PositionBeforeFalling.Set(at); e.AlwaysActive = true; sapi.World.SpawnEntity(e); e.State = EnumEntityState.Active; if (kg > 0) e.Properties.Weight = (float)kg; return e;
        }
        /// <summary>So many kilograms on one spot of a bridge. The animal itself stays on the bank.</summary>
        /// <summary>Stands on the joint between two boards that is nearest to the spot, as in the check of the sums.</summary>
        EntityAgent Load(ISpan s, double kg, double u = .5) { u = Math.Round(u * s.Stations) / s.Stations; var e = Creature("game:chicken-hen", s.LeftPoints[0].AddCopy(-1, .3, 0), kg); loads[e] = (s, u); return e; }
        void Unload(EntityAgent e) { loads.Remove(e); e.Die(EnumDespawnReason.Removed); }

        /// <summary>What a rigger works out: the pull in one cable from the weights, the span and the sag as it hangs there.</summary>
        static (double Pull, double Sag) Textbook(ISpan s, double pointKg)
        {
            var l = s.LeftPoints; var r = s.RightPoints; int n = l.Count - 1; double Mid(IReadOnlyList<Vec3d> p) => n % 2 == 0 ? p[n / 2].Y : (p[n / 2].Y + p[n / 2 + 1].Y) / 2;
            double sag = ((l[0].Y + l[n].Y) / 2 - Mid(l) + (r[0].Y + r[n].Y) / 2 - Mid(r)) / 2, span = Math.Sqrt(Math.Pow(l[n].X - l[0].X, 2) + Math.Pow(l[n].Z - l[0].Z, 2));
            double laid = s.Planks.Count(x => x) * s.Length / s.Stations * s.Spec.SlatKgPerBlock + 2 * s.Length * s.Spec.Cable.KgPerBlock;
            double across = (laid * span / 8 + pointKg * span / 4) / sag, up = (laid + pointKg) / 2;
            return (Math.Sqrt(across * across + up * up) / 2 * 9.81, sag);
        }

        // ------------------------------------------------------------ the checks

        /// <summary>The weather of the game, by its own names. The commands for it want a player.</summary>
        void Blow(string how) { var w = sapi.ModLoader.GetModSystem<WeatherSystemServer>(); w.autoChangePatterns = false; w.OverridePrecipitation = -1; foreach (var r in w.weatherSimByMapRegion.Values) r.SetWindPattern(how, true); }
        double Wind() => sapi.World.BlockAccessor.GetWindSpeedAt(new Vec3d(ox + 5, oy, oz + 100)).Length() * 15;

        IEnumerable<double> All()
        {
            foreach (var w in Ground(76)) yield return w; Blow("still"); yield return 1;
            Recipes();
            int id = 900001; Somebody New(params ItemStack[] what) { var p = Person("robot" + id, id++); Fill(p, what); return p; }

            // --- lane 0: ten blocks, reed, planks by the feed and by hand, and everything back again
            Posts(0, 10); var p0 = New(Coil("reed", 10), Coil("reed", 10), Coil("reed", 10), Stack("game:plank-oak", 40), Stack("game:axe-felling-copper", 1)); var had0 = Has(p0);
            var s0 = String(p0, 0, 10); var rest0 = Has(p0);
            Check("three coils of reed rope make a bridge of ten blocks", s0 is { State: SpanState.Intact } && s0.Spec.Style == SpanStyle.Deck, $"{(s0 == null ? "no bridge, told: " + p0.Last : $"{s0.Length:0.0} blocks of cable a side, {s0.Stations} bays, left in the bag: {Line(rest0)}")}");
            if (s0 == null) yield break;
            Check("the rope it takes is the rope that hangs there", Math.Abs(30 - Paid(s0) - rest0.GetValueOrDefault("ropewerks:coil-reed x1")) < .3 && Paid(s0) - 2 * s0.Length is > -.05 and < .45, $"30 blocks before, {Paid(s0):0.0} in the bridge and {2 * s0.Length:0.0} of it between the posts, {rest0.GetValueOrDefault("ropewerks:coil-reed x1"):0.0} left");
            Feed(p0, A(0), s0, "game:plank", 3); Feed(p0, B(0, 10), s0, "game:plank", 3); bool ends = s0.Planks.Take(3).All(x => x) && s0.Planks.Reverse().Take(3).All(x => x) && s0.Planks.Count(x => x) == 6;
            Hold(p0, "game:plank"); for (int i = 0; i < s0.Stations; i++) Bay(p0, s0, i, BridgeAct.PlaceSlat);
            Check("planks go in from both posts and by hand", ends && s0.Planks.All(x => x), $"3 from each side {(ends ? "ok" : "wrong")}, {s0.Planks.Count(x => x)} of {s0.Stations} bays laid");
            Hold(p0, "game:axe"); Bay(p0, s0, 4, BridgeAct.PrySlat); Check("an axe takes a plank out and leaves a hole", !s0.Planks[4] && !s0.SampleSurface(4.5 / s0.Stations, 0, out _, out _, out _), $"bay 5 {(s0.Planks[4] ? "still there" : "open")}, told: {p0.Last}");

            // --- lane 1: a deck of different things comes back as those things
            Posts(1, 10); var p1 = New(Coil("flax", 30), Stack("game:firewood", 64), Stack("game:metalplate-iron", 2), Stack("game:plank-oak", 16)); var had1 = Has(p1);
            var s1 = String(p1, 1, 10); Feed(p1, A(1), s1, "game:firewood", 5); Feed(p1, A(1), s1, "game:plank", 4); Feed(p1, A(1), s1, "game:metalplate");
            double mixedKg = s1.Spec.SlatKgPerBlock;

            // --- lane 2: a suspension bridge gives all of its chain back
            Posts(2, 20); foreach (var p in new[] { A(2), B(2, 20) }) { for (int i = 1; i < 5; i++) { Set("game:log-placed-oak-ud", p.AddCopy(0, i, 0)); Set("game:log-placed-oak-ud", Two(p).AddCopy(0, i, 0)); } Set("game:log-placed-oak-ud", p.AddCopy(0, 4, 1)); Set("bridgewerks:saddle-east", p.AddCopy(0, 5, 1)); }
            var p2 = New(Coil("flax", 50)); var had2 = Has(p2); var s2 = String(p2, 2, 20);
            Check("one saddle over the middle of each bank makes it a suspension bridge", s2?.Spec.Style == SpanStyle.Suspension, $"{s2?.Spec.Style}, told: {p2.Last}");

            // --- lane 3: spliced ends stay spliced
            Posts(3, 10); var p3 = New(Coil("flax", 30, 1, true)); var had3 = Has(p3); var s3 = String(p3, 3, 10);

            // --- lane 4: one cable now, the other one later
            Posts(4, 30); var p4 = New(Coil("flax", 10), Coil("flax", 10), Coil("flax", 10), Coil("flax", 10)); String(p4, 4, 30); bool one = SpanAt(A(4)) == null && atlas.Ropes.Any(r => r.A.Cell != null && r.A.Cell.Equals(A(4))); string told4 = p4.Last;
            foreach (var k in Enumerable.Range(0, 3)) p4.Bar.First(x => x.Empty).Itemstack = Coil("flax", 10); var s4 = String(p4, 4, 30);
            Check("thirty blocks: the first cable, and with more rope the second", one && s4 is { State: SpanState.Intact } && Math.Abs(70 - Paid(s4) - Has(p4).Values.Sum()) < .3, $"first: {told4} Then {(s4 == null ? "no bridge, " + p4.Last : $"{s4.Length:0.0} blocks a side")}, {Line(Has(p4))} left of 70");

            // --- lanes 5 to 13: the pull follows from span, sag and load
            var sums = new List<(ISpan S, double Kg, int Gap)>(); int lane = 5;
            foreach (int gap in new[] { 10, 20, 30 }) foreach (double kg in new[] { 80.0, 300, 800 })
                { Posts(lane, gap); var p = New(Coil("flax", 80), Stack("game:plank-oak", 64), Stack("game:plank-oak", 64)); var s = String(p, lane, gap); Feed(p, A(lane), s, "game:plank"); Load(s, kg); sums.Add((s, kg, gap)); lane++; }

            // --- lane 14: overloaded; 15: cut on one side, then the other; 16: a post that goes; 17: an animal crosses; 18: three strands of rope; 19: uphill; 20: v-bridge; 21: twice as deep
            Posts(14, 10); var p14 = New(Coil("reed", 30), Stack("game:plank-oak", 40)); var s14 = String(p14, 14, 10); Feed(p14, A(14), s14, "game:plank"); int turns = 0; while (turns < 40 && p14.Last != "bridgewerks-taut-limit") { bridges.OnAnchorTune(p14.Player, At(A(14)), false); turns++; }
            Posts(15, 12); var p15 = New(Coil("flax", 30), Stack("game:plank-oak", 40)); var had15 = Has(p15); var s15 = String(p15, 15, 12); Feed(p15, A(15), s15, "game:plank");
            Posts(16, 12); var p16 = New(Coil("flax", 30), Stack("game:plank-oak", 40)); var s16 = String(p16, 16, 12); Feed(p16, A(16), s16, "game:plank");
            Posts(17, 12); var p17 = New(Coil("flax", 30), Stack("game:plank-oak", 40)); var s17 = String(p17, 17, 12); Feed(p17, A(17), s17, "game:plank");
            Posts(19, 12, up: 4); var p19 = New(Coil("flax", 40), Stack("game:plank-oak", 40)); var s19 = String(p19, 19, 12, up: 4); if (s19 != null) Feed(p19, A(19), s19, "game:plank");
            Posts(20, 10, one: true); var p20 = New(Coil("reed", 20)); var had20 = Has(p20); var s20 = String(p20, 20, 10, ctrl: true);
            Check("with Ctrl it is a bridge of three ropes, and it needs no planks", s20 is { State: SpanState.Intact } && s20.Spec.Style == SpanStyle.VBridge, $"{(s20 == null ? p20.Last : $"{s20.Length:0.0} blocks, {20 - Has(p20).Values.Sum():0.0} blocks of rope taken")}");
            Check("uphill, four blocks on twelve", s19 is { State: SpanState.Intact } && SpanMeta.Unpack(s19.Note).Stepped, $"{(s19 == null ? p19.Last : "cleats on the planks " + SpanMeta.Unpack(s19.Note).Stepped)}");

            // --- lanes 24 to 27: towers. The same twenty blocks and the same load with low ones and high ones, one whose saddles are taken away, and one on pillars of hay
            static double Reaches(ISpan s) => s.LeftPoints[0].DistanceTo(s.LeftPoints[^1]);
            static double BrinkOf(ISpan s, BlockPos post, double edge)
            {
                var (l, r) = (s.LeftPoints, s.RightPoints); int n = l.Count - 1; Vec3d Mid(int i) => (l[i] + r[i]) * .5; double Flat(Vec3d p, Vec3d q) => GameMath.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Z - q.Z) * (p.Z - q.Z)); var foot = new Vec3d(post.X + .5, post.InternalY, post.Z + .5); bool back = Flat(Mid(n), foot) < Flat(Mid(0), foot);
                var knots = Mid(back ? n : 0); for (int i = 0; i < n; i++) { var (a, b) = back ? (Mid(n - i), Mid(n - i - 1)) : (Mid(i), Mid(i + 1)); double from = Flat(a, knots), to = Flat(b, knots); if (to >= edge) return a.Y + (b.Y - a.Y) * (edge - from) / (to - from) + .06 - foot.Y; }
                return 99;
            }
            ISpan Towers(int lane, int high, string pillar, double kg)
            {
                Posts(lane, 20); foreach (var p in new[] { A(lane), Two(A(lane)), B(lane, 20), Two(B(lane, 20)) }) { for (int i = 1; i < high; i++) Set(pillar, p.AddCopy(0, i, 0)); Set("bridgewerks:saddle-east", p.AddCopy(0, high, 0)); }
                var who = New(Coil("flax", 50), Stack("game:plank-oak", 64)); var s = String(who, lane, 20); if (s != null) { Feed(who, A(lane), s, "game:plank"); if (kg > 0) Load(s, kg); } return s;
            }
            var s24 = Towers(24, 4, "game:log-placed-oak-ud", 800); var s25 = Towers(25, 12, "game:log-placed-oak-ud", 800); var s26 = Towers(26, 5, "game:log-placed-oak-ud", 0); var s27 = Towers(27, 10, "game:hay-normal-ud", 1500);
            // --- lanes 51 and 52: two posts on each bank with one saddle between them, and towers of stone bricks that give way long before the ropes do
            foreach (var q in new[] { A(51), B(51, 20) }) { for (int i = 1; i < 4; i++) for (int z = 0; z < 3; z++) Set("game:rock-granite", q.AddCopy(0, -i, z)); Set("bridgewerks:anchor-east", q); Set("bridgewerks:anchor-east", q.AddCopy(0, 0, 2)); for (int i = 0; i < 5; i++) Set("game:log-placed-oak-ud", q.AddCopy(0, i, 1)); Set("bridgewerks:saddle-east", q.AddCopy(0, 5, 1)); }
            var p51 = New(Coil("flax", 50), Stack("game:plank-oak", 64)); Coils(p51, A(51)); Coils(p51, B(51, 20)); var s51 = SpanAt(A(51)); if (s51 != null) Feed(p51, A(51), s51, "game:plank");
            var s52 = Towers(52, 10, "game:stonebricks-granite", 0);
            // --- lanes 70 and 71: posts at the very edge of the bank, level and four up on twelve. The other lanes have their edge one block further on. --- lane 72: eyebolts in the face of a cliff, whose top is a block higher
            void Brinks(int lane, int up) { Posts(lane, 12, up: up); for (int i = 1; i < 4; i++) for (int z = -1; z < 4; z++) foreach (var q in new[] { A(lane).AddCopy(1, -i, z), B(lane, 12, up).AddCopy(-1, -i, z) }) sapi.World.BlockAccessor.SetBlock(0, q); }
            ISpan Decked(int lane, int up) { var p = New(Coil("flax", 40), Stack("game:plank-oak", 40)); var s = String(p, lane, 12, up: up); if (s != null) Feed(p, A(lane), s, "game:plank"); return s; }
            Brinks(70, 0); var s70 = Decked(70, 0); Brinks(71, 4); var s71 = Decked(71, 4);
            foreach (var (q, way) in new[] { (A(72), -1), (B(72, 12), 1) }) { for (int x = 1; x < 4; x++) for (int y = -3; y < 1; y++) for (int z = -1; z < 4; z++) Set("game:rock-granite", q.AddCopy(way * x, y, z)); foreach (var e in new[] { q, Two(q) }) Set("bridgewerks:eyebolt-east", e); } var s72 = Decked(72, 0);
            // --- lanes 73 to 75: posts one block behind the edge, over 12 and over 20 blocks, where the deck gives most below somebody who steps off. The last one hangs on reed, which gives seven times as much as flax
            ISpan Back(int lane, int gap, string rope = "flax") { Posts(lane, gap); var p = New(Coil(rope, 50), Stack("game:plank-oak", 64)); var s = String(p, lane, gap); if (s != null) Feed(p, A(lane), s, "game:plank"); return s; }
            var s73 = Back(73, 12); var s74 = Back(74, 20); var s75 = Back(75, 12, "reed");
            { // One walks onto every bridge and off again without a jump. What is expected was worked out before: the deck above the ground at the post, and where the bank ends.
              yield return 3; var high = new List<string>(); int off = 0;
              void Brink(string what, ISpan s, BlockPos post, double atPost, double atEdge, double edge = 1.5, double by = .1)
              { double at = s == null ? 99 : new[] { s.LeftPoints[0], s.LeftPoints[^1] }.OrderBy(q => q.SquareDistanceTo(post.ToVec3d().Add(.5, .5, .5))).First().Y + .06 - post.InternalY, end = s == null ? 99 : BrinkOf(s, post, edge); bool ok = Math.Abs(at - atPost) < .05 && Math.Abs(end - atEdge) < by; if (!ok) off++;
                high.Add(FormattableString.Invariant($"{what} {at:0.00} {end:0.00}{(ok ? "" : $", expected {atPost:0.00} {atEdge:0.00}")}")); }
              Brink("at the edge", s70, A(70), .38, .04, .5, .06); Brink("other bank", s70, B(70, 12), .38, .04, .5, .06); Brink("at the edge uphill, below", s71, A(71), .39, .20, .5, .06); Brink("above", s71, B(71, 12, 4), .54, -.02, .5, .06); Brink("eyebolts, a block below the top of their cliff", s72, A(72), .84, .5, .5);
              Brink("a block behind the edge", s15, A(15), .74, -.14); Brink("other bank", s15, B(15, 12), .74, -.14); Brink("on reed", s75, A(75), .74, -.18); Brink("pulled tight", s14, A(14), .74, .18); Brink("uphill, below", s19, A(19), .68, .20); Brink("above", s19, B(19, 12, 4), .84, -.72);
              Brink("towers of 5, no deck yet", s2, A(2), .24, .2, by: .12); Brink("towers of 4", s24, A(24), .24, .2, by: .12); Brink("other bank", s24, B(24, 20), .24, .2, by: .12); Brink("towers of 12", s25, A(25), .24, .2, by: .12); Brink("towers of 5", s26, A(26), .24, .2, by: .12);
              Check("one walks onto every bridge and off without a jump", off == 0, $"above the ground at the post and where the bank ends: {string.Join("; ", high)}");
              Check("on a slope the rope keeps its slack", s71 != null && s71.Length / Reaches(s71) > 1.065, $"{(s71 == null ? "no bridge" : FormattableString.Invariant($"{100 * (s71.Length / Reaches(s71) - 1):0.0} % longer than the way between its ends, expected 7.1"))}");
              // Whoever steps off stands with half a body, .3, in front of the bank, and the deck gives below them. Worked out before with a chain of straight pieces that give a little under the pull, as the ropes do: .45 and .47 below the bank, and .52 on reed. The game steps .6.
              double Place(ISpan s, double far) { for (double u = 0; u < .5; u += .002) if (s.SampleSurface(u, 0, out var q, out _, out _) && Math.Abs(q.X - s.LeftPoints[0].X) >= far) return u; return .5; }
              double Under(ISpan s, int lane) => s != null && s.SampleSurface(Place(s, 1.8), 0, out var q, out _, out _) ? A(lane).InternalY - q.Y : 99;
              var on = new List<EntityAgent>(); double empty73 = Under(s73, 73), empty74 = Under(s74, 74), empty75 = Under(s75, 75); foreach (var s in new[] { s73, s74, s75 }) if (s != null) { var e = Load(s, 65); loads[e] = (s, Place(s, 1.8)); on.Add(e); } yield return 4;
              double step73 = Under(s73, 73), step74 = Under(s74, 74), step75 = Under(s75, 75); foreach (var e in on) Unload(e);
              Check("with somebody on it the deck behind the edge is no more than a step below the bank", Math.Abs(step73 - .45) < .05 && Math.Abs(step74 - .47) < .05 && Math.Abs(step75 - .52) < .05 && step73 > empty73 + .05 && step74 > empty74 + .05 && step75 > empty75 + .05, $"over 12 blocks {step73:0.00} below it, empty {empty73:0.00}, expected .45; over 20 blocks {step74:0.00}, empty {empty74:0.00}, expected .47; over 12 blocks on reed {step75:0.00}, empty {empty75:0.00}, expected .52; the game steps .6"); }

            // --- beside lanes 3 and 5: a deck needs two posts on each bank, far enough apart to walk through
            { BlockPos At3(int x, int z) => A(3).AddCopy(24 + x, 0, z); var p = New(Coil("flax", 40)); var had = Has(p); var told = new List<string>(); void Try() { Coils(p, At3(0, 0)); Coils(p, At3(8, 0)); told.Add(p.Last.Replace("bridgewerks-", "")); if (SpanAt(At3(0, 0)) == null) Coils(p, At3(0, 0)); }
              Post(At3(0, 0)); Post(At3(8, 0)); Try(); Post(At3(0, 2)); Try(); Post(At3(8, 1)); Try(); bool none = SpanAt(At3(0, 0)) == null && Same(had, Has(p)); Post(At3(8, 2)); Try(); var s = SpanAt(At3(0, 0));
              Check("a deck hangs from four posts and from no fewer", none && told.Take(3).SequenceEqual(new[] { "second-post-both", "second-post-here", "second-post-here" }) && s != null && new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Select(e => e.Cell).Distinct().Count() == 4 && Math.Abs(s.Spec.Width - 2) < .01, $"one and one: {told[0]}; two and one: {told[1]}; the second right beside the first: {told[2]}; two and two: {(s == null ? "no bridge, " + told[3] : $"{s.Spec.Width:0.0} wide")}; before that {(none ? "nothing" : "something")} was used up"); }
            { BlockPos At5(int x, int z) => A(5).AddCopy(24 + x, 0, z); foreach (var (x, z) in new[] { (0, 0), (0, 3), (3, 0), (3, 3) }) Post(At5(x, z)); var p = New(Coil("flax", 40)); Coils(p, At5(0, 0)); Coils(p, At5(3, 0)); var s = SpanAt(At5(0, 0)); bool across = s != null && s.ALeft.Cell.X == s.ARight.Cell.X && s.BLeft.Cell.X == s.BRight.Cell.X && s.ALeft.Cell.X != s.BLeft.Cell.X;
              Check("over a gap no wider than the posts stand apart, the ropes go across", across, $"{(s == null ? "no bridge, told: " + p.Last : string.Join(" ", new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Select(e => $"{e.Cell.X - At5(0, 0).X}/{e.Cell.Z - At5(0, 0).Z}")))}"); }

            // --- beside lanes 20 and 21: posts so close together that each side could be a bank
            { BlockPos Q(int x, int z) => A(20).AddCopy(24 + x, 0, z); foreach (var (x, z) in new[] { (0, 0), (0, 2), (3, 0), (3, 2) }) Post(Q(x, z)); var p = New(Coil("flax", 40)); var had = Has(p); Coils(p, Q(0, 0)); Coils(p, Q(0, 2)); string along = p.Last; bool none = SpanAt(Q(0, 0)) == null && Same(had, Has(p));
              Coils(p, Q(3, 2)); var s = SpanAt(Q(0, 0)); bool across = s != null && s.ALeft.Cell.X == s.ARight.Cell.X && s.BLeft.Cell.X == s.BRight.Cell.X && s.ALeft.Cell.X != s.BLeft.Cell.X; bridges.OnAnchorDismantle(p.Player, At(Q(0, 0))); bool back = Same(had, Has(p));
              BlockPos N(int x, int z) => A(21).AddCopy(24 + x, 0, z); foreach (var (x, z) in new[] { (0, 0), (0, 3), (2, 0), (2, 3) }) Post(N(x, z)); Coils(p, N(0, 0)); Coils(p, N(2, 0)); string narrow = p.Last; bool still = SpanAt(N(0, 0)) == null && Same(had, Has(p)); Coils(p, N(0, 0));
              Check("no bridge is wider than it is long", along == "bridgewerks-wider-than-long" && none && across && back && narrow == along && still, $"over a gap of 3 from the first post to the second of the same bank: {along}, {(none ? "nothing" : "something")} used; from there to the far corner: {(s == null ? "no bridge, told: " + p.Last : across ? "across the gap" : "along the gap")}, {(back ? "all" : "not all")} back; over a gap of 2 with posts 3 apart: {narrow}, {(still ? "nothing" : "something")} used"); }

            // --- beside lanes 28 to 31: no room for the second post where one wants it
            foreach (var (spot, what, deck, wide) in new[] { (28, "a tree two blocks beside the post, so the second one stands behind it", true, 3.0), (29, "a wall on one side, so it stands on the other", true, 2.0), (30, "walls on both sides, so three ropes", false, 0), (31, "a slope: one block higher is no second post, dug in to the same height it is one", true, 2.0) })
            { BlockPos Q(int x, int z, int y = 0) => A(spot).AddCopy(24 + x, y, z); void Tall(string code, int z) { for (int y = 0; y < 4; y++) Set(code, Q(0, z, y)); } var p = New(Coil("flax", 40)); var had = Has(p); string told = "nothing"; bool none = true; Post(Q(0, 0)); Post(Q(8, 0));
              if (spot == 28) { Tall("game:log-placed-oak-ud", 2); Post(Q(0, 3)); Post(Q(8, 3)); } if (spot == 29) { for (int z = 1; z < 5; z++) Tall("game:rock-granite", z); Post(Q(0, -2)); Post(Q(8, -2)); } if (spot == 30) { for (int z = 1; z < 5; z++) { Tall("game:rock-granite", z); Tall("game:rock-granite", -z); } Post(Q(8, 2)); } if (spot == 31) { Post(Q(0, 2, 1)); Post(Q(8, 2)); }
              Coils(p, Q(0, 0)); if (spot > 29) { Coils(p, Q(8, 0)); told = p.Last; none = told == "bridgewerks-second-post-there" && SpanAt(Q(0, 0)) == null && Same(had, Has(p)); } if (spot == 31) Post(Q(0, 2)); Coils(p, Q(8, 0), !deck);
              var s = SpanAt(Q(0, 0)); bool right = s != null && (deck ? s.Spec.Style == SpanStyle.Deck && Math.Abs(s.Spec.Width - wide) < .01 : s.Spec.Style == SpanStyle.VBridge); bridges.OnAnchorDismantle(p.Player, At(Q(0, 0))); Check(what, none && right && Same(had, Has(p)), $"told first: {told}; then {(s == null ? "no bridge, " + p.Last : $"{s.Spec.Style}, {s.Spec.Width:0.0} wide")}; before {Line(had)}; after {Line(Has(p))}"); }

            // --- lanes 28 to 30: nobody gets more out of a bridge than they put in
            { Posts(28, 10); var p = New(Coil("flax", 12)); String(p, 28, 10); var hung = atlas.Ropes.FirstOrDefault(r => r.A.Cell != null && r.A.Cell.Equals(A(28))); if (hung != null) { atlas.RemoveRope(hung.Id); p.Bar.First(x => x.Empty).Itemstack = Coil("flax", hung.Full); }
              foreach (var x in p.Bar.Where(x => !x.Empty).Skip(1).ToArray()) x.Itemstack = null; p.Bar[0].Itemstack = Coil("flax", 12); String(p, 28, 10); var s = SpanAt(A(28));
              Check("a first cable that was coiled up again does not count", s == null, $"{(s == null ? "one cable hangs, told: " + p.Last : $"a bridge with {2 * s.Length:0.0} blocks of rope, made of 12")}"); }
            { Posts(29, 10); var p = New(Coil("reed", 12), Coil("steel", 12)); var had = Has(p); String(p, 29, 10); Hold(p, "ropewerks:coil-steel"); p.Body.Pos.SetPos(ox, oy, oz); bridges.OnAnchorCoil(p.Player, p.Hand, At(A(29)), false); bridges.OnAnchorCoil(p.Player, p.Hand, At(B(29, 10)), false);
              string told = p.Last; bridges.OnAnchorDismantle(p.Player, At(A(29))); Check("one cable of reed and one of steel do not become two of steel", Same(had, Has(p)), $"told: {told}; before {Line(had)}; after {Line(Has(p))}"); }
            { Posts(30, 11); var p = New(Coil("flax", 40), Stack("game:plank-oak", 60)); var had = Has(p); var s = String(p, 30, 11); Feed(p, A(30), s, "game:plank"); int bays = s.Stations; Fill(p, p.Bar.Where(x => !x.Empty && x.Itemstack.Collectible is not ItemCoil).Select(x => x.Itemstack).Concat(p.Bar.Where(x => x.Itemstack?.Collectible is ItemCoil).Select(x => x.Itemstack)).ToArray());
              for (int i = 0; i < 12; i++) bridges.OnAnchorTune(p.Player, At(A(30)), true); int most = s.Stations, laid = s.Planks.Count(x => x); atlas.SetRopeLength(s.LeftRopeId, s.Length - 1.2, s.Length); atlas.SetRopeLength(s.LeftRopeId, s.Length + 1.2, s.Length + 1.2); for (int i = 0; i < 24; i++) bridges.OnAnchorTune(p.Player, At(A(30)), false); int least = s.Stations;
              bridges.OnAnchorDismantle(p.Player, At(A(30))); Check("letting out and pulling tight makes no planks and loses none", Same(had, Has(p)) && laid == bays && most > bays, $"{bays} bays, let out {most} with {laid} of them laid, tight {least}; before {Line(had)}; after {Line(Has(p))}"); }

            { Posts(32, 10); var p = New(Coil("flax", 40)); var had = Has(p); var s = String(p, 32, 10); for (int i = 0; i < 12; i++) bridges.OnAnchorTune(p.Player, At(A(32)), true); foreach (var side in new[] { s.LeftRopeId, s.RightRopeId }) { CoilUp(p, side); yield return .6; } bool left = atlas.GetSpan(s.Id) != null;
              if (left) bridges.OnAnchorDismantle(p.Player, At(A(32))); double lies = Lying(A(32), "ropewerks:coil"); var now = Has(p); Check("whoever coils up the cables of a bridge has the rope once", Math.Abs(now.Values.Sum() + lies - 40) < .5, $"before {Line(had)}; after {Line(now)}, and {lies:0.0} blocks of rope at the post"); }
            { Posts(33, 11); var p = New(Coil("flax", 40), Stack("game:metalplate-iron", 1)); var s = String(p, 33, 11); int bays = s.Stations; Feed(p, A(33), s, "game:metalplate"); double was = s.Length; for (int i = 0; i < 12; i++) { atlas.SetSpanLength(s.Id, was - 1.1); atlas.SetSpanLength(s.Id, was); } yield return .6;
              bridges.OnAnchorDismantle(p.Player, At(A(33))); Check("one iron plate stays one, however often a cable is hauled in and let out", Has(p).GetValueOrDefault("game:metalplate-iron") == 1, $"{bays} bays; after: {Line(Has(p))}"); }
            { Posts(34, 10); var p = New(Coil("flax", 40), Stack("game:plank-oak", 24), Lamp("copper", "plain"), Lamp("copper", "plain"), Lamp("copper", "gold")); string Lamps() => string.Join(", ", p.Bar.Where(x => DeckMaterial.IsLantern(x.Itemstack)).SelectMany(x => Enumerable.Repeat(x.Itemstack.Attributes.GetString("material") + "/" + x.Itemstack.Attributes.GetString("lining"), x.StackSize)).OrderBy(x => x));
              string had = Lamps(); var s = String(p, 34, 10); Feed(p, A(34), s, "game:plank"); foreach (int bay in new[] { 7, 2, 4 }) { var with = p.Bar.First(x => DeckMaterial.IsLantern(x.Itemstack)); if (with != p.Bar[0]) (p.Bar[0].Itemstack, with.Itemstack) = (with.Itemstack, p.Bar[0].Itemstack); Bay(p, s, bay, BridgeAct.ToggleLantern); }
              bool none = Lamps() == ""; Hold(p, "nothing"); Bay(p, s, 2, BridgeAct.ToggleLantern); string first = Lamps(); bridges.OnAnchorDismantle(p.Player, At(A(34))); Check("every lantern comes back as the one that was hung there", none && first == "copper/plain" && Lamps() == had, $"before {had}; bay 3 gave {first}; after {Lamps()}"); }
            { Posts(35, 10); var p = New(Coil("flax", 24), Stack("game:plank-oak", 48)); var s = String(p, 35, 10); Feed(p, A(35), s, "game:plank"); Fill(p, Stack("game:plank-oak", 60)); p.Slots = 1; var feet = A(35).AddCopy(-6, 0, 0); p.Body.Pos.SetPos(feet.X + .5, feet.Y + 1, feet.Z + .5); bridges.OnAnchorDismantle(p.Player, At(A(35))); double inBag = Has(p).GetValueOrDefault("game:plank-oak"), lies = Lying(feet, "game:plank-oak");
              Check("what does not fit into the bag lies at their feet", inBag == 64 && inBag + lies == 60 + 2 * s.Stations, $"60 planks in the bag and {2 * s.Stations} in the bridge, after: {inBag} in the bag and {lies} on the ground"); }

            // --- lanes 36 and 37: land that belongs to somebody else
            { foreach (var q in new[] { A(36), B(36, 10) }) foreach (int z in new[] { 0, -3, 2 }) Post(q.AddCopy(0, 0, z)); Claim("neighbour", A(36).AddCopy(-2, -4, 2), B(36, 10).AddCopy(2, 6, 4));
              var p = New(Coil("flax", 40)); var had = Has(p); var s = String(p, 36, 10); bool own = s != null && new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.All(e => e.Cell.Z == A(36).Z || e.Cell.Z == A(36).Z - 3); bridges.OnAnchorDismantle(p.Player, At(A(36)));
              Check("a bridge does not hang on a neighbour's post", own && Same(had, Has(p)), $"{(s == null ? "no bridge" : own ? "only on its own posts" : "on the neighbour's posts as well")}; before {Line(had)}; after {Line(Has(p))}");
              foreach (var q in new[] { A(36), B(36, 10) }) sapi.World.BlockAccessor.SetBlock(0, q.AddCopy(0, 0, -3)); s = String(p, 36, 10); Check("and says that the second post stands on somebody else's land", s == null && p.Last == "bridgewerks-second-post-not-yours" && Same(had, Has(p)), $"{(s == null ? "no bridge" : "a bridge")}, told: {p.Last}; after {Line(Has(p))}"); }
            { Posts(37, 10); var p = New(Coil("flax", 40), Stack("game:plank-oak", 40), Lamp("copper", "plain")); var s = String(p, 37, 10); Feed(p, A(37), s, "game:plank", 2); int laid = s.Planks.Count(x => x); var had = Has(p); double was = s.Length; Claim("neighbour", B(37, 10).AddCopy(-2, -4, -2), B(37, 10).AddCopy(2, 6, 2));
              bridges.OnAnchorTune(p.Player, At(A(37)), true); Hold(p, "game:plank"); Bay(p, s, 5, BridgeAct.PlaceSlat); Bay(p, s, 0, BridgeAct.PrySlat); Hold(p, "game:lantern"); Bay(p, s, 0, BridgeAct.ToggleLantern); Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(37))); bool same = atlas.GetSpan(s.Id) != null && s.Length == was && s.Planks.Count(x => x) == laid && Same(had, Has(p));
              var n = New(Stack("game:plank-oak", 4)); n.Name = "neighbour"; Hold(n, "nothing"); bridges.OnAnchorDismantle(n.Player, At(B(37, 10))); Check("with one bank on somebody's land only they can change the bridge", same && atlas.GetSpan(s.Id) == null, $"{(same ? "nothing changed" : $"{laid} bays and {was:0.0} blocks before, {s.Planks.Count(x => x)} and {s.Length:0.0} after, {Line(Has(p))}")}; for the owner of the land it {(atlas.GetSpan(s.Id) == null ? "comes down" : "stays")}"); }

            // --- lanes 40 to 45 and 50: ropes that somebody tied between two posts by hand, however they got across
            { Posts(40, 10); var p = New(Coil("flax", 40), Coil("flax", 11), Stack("game:plank-oak", 40)); var had = Has(p); TieByHand(p, "ropewerks:coil-flax", A(40), B(40, 10)); int hung = Loose(A(40), B(40, 10)).Length; bool none = SpanAt(A(40)) == null;
              var s = String(p, 40, 10); var rest = Has(p); Check("a rope tied by hand between two posts is the first cable", hung == 1 && none && s is { State: SpanState.Intact } && Loose(A(40), B(40, 10)).Length == 0, $"{hung} rope before, {(s == null ? "no bridge, told: " + p.Last : $"a bridge of {s.Length:0.0} blocks a side")}, {Loose(A(40), B(40, 10)).Length} loose ropes after");
              if (s != null) { Check("what is left over of its coil comes back at once", Math.Abs(51 - Paid(s) - rest.GetValueOrDefault("ropewerks:coil-flax x1")) < .3 && 2 * s.Length <= Paid(s) + .05, $"51 blocks before, {Paid(s):0.0} in the bridge, {rest.GetValueOrDefault("ropewerks:coil-flax x1"):0.0} in the bag"); Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(40))); Check("and taken down all of it is back", Same(had, Has(p)), $"before {Line(had)}; after {Line(Has(p))}"); } }
            { Posts(41, 10); var p = New(Coil("reed", 12), Coil("flax", 24)); TieByHand(p, "ropewerks:coil-reed", A(41), B(41, 10)); Hold(p, "ropewerks:coil-flax"); foreach (var q in new[] { A(41), B(41, 10) }) { p.Body.Pos.SetPos(q.X + .5, q.Y, q.Z + 1.5); bridges.OnAnchorCoil(p.Player, p.Hand, At(q), false); }
              var s = SpanAt(A(41)); var left = Loose(A(41), B(41, 10)); Check("a thinner rope that somebody came across on does not stand in the way", s is { State: SpanState.Intact } && s.Spec.Cable.Kind == "ropewerks:coil-flax" && left.SequenceEqual(new[] { "ropewerks:coil-reed" }), $"{(s == null ? "no bridge, told: " + p.Last : "a bridge of " + s.Spec.Cable.Kind)}, beside it: {(left.Length == 0 ? "nothing" : string.Join(", ", left))}");
              Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(41))); left = Loose(A(41), B(41, 10)); Check("taking down begins with the bridge and leaves the other rope", s != null && atlas.GetSpan(s.Id) == null && left.Length == 1, $"the bridge {(s != null && atlas.GetSpan(s.Id) == null ? "is down" : "still hangs")}, {left.Length} rope left"); }
            { Posts(42, 10); var p = New(Coil("flax", 12), Coil("flax", 14), Stack("game:plank-oak", 40)); var had = Has(p); TieByHand(p, "ropewerks:coil-flax", A(42), B(42, 10)); TieByHand(p, "ropewerks:coil-flax", B(42, 10), A(42)); int hung = Loose(A(42), B(42, 10)).Length; Hold(p, "game:plank"); bridges.OnAnchorFeedDeck(p.Player, p.Hand, At(A(42)));
              var s = SpanAt(A(42)); Check("two ropes tied by hand become a bridge with the first planks", hung == 2 && s is { State: SpanState.Intact } && s.Planks[0] && s.Planks.Count(x => x) == 1 && Loose(A(42), B(42, 10)).Length == 0, $"{hung} ropes before, {(s == null ? "no bridge, told: " + p.Last : $"{s.Planks.Count(x => x)} of {s.Stations} bays laid, the first one {(s.Planks[0] ? "at" : "not at")} this post")}");
              if (s != null) { yield return 3; Check("it stays up", atlas.GetSpan(s.Id) is { State: SpanState.Intact }, $"{s.State}, {s.Strain * 100:0} % used"); Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(42))); Check("and gives back both ropes and the planks", Same(had, Has(p), .15), $"before {Line(had)}; after {Line(Has(p))}"); } }
            { Posts(43, 10); var p = New(Coil("flax", 10.3), Coil("flax", 10.3), Stack("game:plank-oak", 40)); var had = Has(p); TieByHand(p, "ropewerks:coil-flax", A(43), B(43, 10)); TieByHand(p, "ropewerks:coil-flax", A(43), B(43, 10)); Hold(p, "game:plank"); bridges.OnAnchorFeedDeck(p.Player, p.Hand, At(A(43))); var s = SpanAt(A(43)); double length = s?.Length ?? 0; Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(43)));
              Check("short ropes make a flatter bridge and no rope out of nothing", length is > 10 and < 10.4 && Same(had, Has(p), .15), $"{length:0.00} blocks a side from coils of 10.3; before {Line(had)}; after {Line(Has(p))}"); }
            { Posts(44, 10); var p = New(Coil("flax", 24), Coil("flax", 24), Stack("game:plank-oak", 40)); var s = String(p, 44, 10); int spans = atlas.Spans.Count; var had = Has(p); Hold(p, "ropewerks:coil"); Coils(p, A(44)); Coils(p, B(44, 10)); var left = Loose(A(44), B(44, 10)); string toldDeck = p.Last;
              bool refusedDeck = s != null && atlas.GetSpan(s.Id) != null && atlas.Spans.Count == spans && left.Length == 0 && toldDeck == "bridgewerks-already-bridge" && Same(had, Has(p), .01);
              var p1c = New(Coil("flax", 12)); var had1c = Has(p1c); Coils(p1c, A(44)); Coils(p1c, B(44, 10)); string told1c = p1c.Last;
              bool refused1c = atlas.Spans.Count == spans && Loose(A(44), B(44, 10)).Length == 0 && told1c == "bridgewerks-already-bridge" && Same(had1c, Has(p1c), .01);
              var hadVx = Has(p); Coils(p, A(44)); Coils(p, B(44, 10), true); string toldVx = p.Last;
              bool refusedVx = atlas.Spans.Count == spans && toldVx == "bridgewerks-already-bridge" && Same(hadVx, Has(p), .01);
              Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(44)));
              var v = String(p, 44, 10, ctrl: true); int vSpans = atlas.Spans.Count; var hadV = Has(p); Coils(p, A(44)); Coils(p, B(44, 10), true); string toldV = p.Last;
              bool refusedV = v != null && atlas.GetSpan(v.Id) != null && atlas.Spans.Count == vSpans && toldV == "bridgewerks-already-bridge" && Same(hadV, Has(p), .01);
              var hadDx = Has(p); Coils(p, A(44)); Coils(p, B(44, 10), false); string toldDx = p.Last;
              bool refusedDx = atlas.Spans.Count == vSpans && Loose(A(44), B(44, 10)).Length == 0 && toldDx == "bridgewerks-already-bridge" && Same(hadDx, Has(p), .01);
              var ft = New(Coil("flax", 12), Coil("flax", 12), Stack("game:plank-oak", 10)); TieByHand(ft, "ropewerks:coil-flax", A(44), B(44, 10)); TieByHand(ft, "ropewerks:coil-flax", A(44), B(44, 10)); Hold(ft, "game:plank"); bridges.OnAnchorFeedDeck(ft.Player, ft.Hand, At(A(44))); string toldFt = ft.Last;
              bool refusedFt = atlas.Spans.Count == vSpans && toldFt == "bridgewerks-already-bridge" && Has(ft).GetValueOrDefault("game:plank-oak") == 10;
              foreach (var r in atlas.Ropes.Where(r => v != null && r.Id != v.LeftRopeId && (A(44).Equals(r.A.Cell) || A(44).Equals(r.B.Cell))).ToList()) atlas.RemoveRope(r.Id);
              Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(44)));
              Check("a rope over a whole bridge is refused and keeps the coil whole", refusedDeck && refused1c && refusedVx && refusedV && refusedDx && refusedFt, $"deck {refusedDeck} ({toldDeck}), 1-cable {refused1c} ({told1c}), v-over-deck {refusedVx} ({toldVx}), v {refusedV} ({toldV}), deck-over-v {refusedDx} ({toldDx}), two-ropes-over-v {refusedFt} ({toldFt})");
              var g = New(Coil("flax", 12)); TieByHand(g, "ropewerks:coil-flax", A(44), B(44, 10)); var fluked = atlas.Ropes.FirstOrDefault(r => A(44).Equals(r.A.Cell) || A(44).Equals(r.B.Cell));
              if (fluked != null) fluked.Note = HookOps.AddToken(fluked.Note, Fluke.A); var q = New(Coil("flax", 12)); Coils(q, A(44)); Coils(q, B(44, 10)); bool noJoin = SpanAt(A(44)) == null;
              foreach (var r in atlas.Ropes.Where(r => A(44).Equals(r.A.Cell) || A(44).Equals(r.B.Cell)).ToList()) atlas.RemoveRope(r.Id);
              var h = New(Coil("flax", 12)); TieByHand(h, "ropewerks:coil-flax", A(44), B(44, 10)); var hooked = atlas.Ropes.FirstOrDefault(r => A(44).Equals(r.A.Cell) || A(44).Equals(r.B.Cell));
              if (hooked != null) hooked.Note = HookOps.AddToken(hooked.Note, HookOps.HookAToken); Hold(h, "nothing"); bridges.OnAnchorDismantle(h.Player, At(A(44)));
              Check("a grapnel rope is no first cable, and a hand-tied rope comes back with its hook", noJoin && hooked != null && atlas.GetRope(hooked.Id) == null && Has(h).GetValueOrDefault("ropewerks:coil-flax x1") > 11.5 && Has(h).GetValueOrDefault("ropewerks:hook-down") == 1, $"grapnel skipped {noJoin}, after dismantle: {Line(Has(h))}"); }
            { Posts(45, 10); var tree = A(45).AddCopy(0, 0, 3); for (int i = 0; i < 4; i++) Set("game:rock-granite", tree.AddCopy(0, -i, 0)); var p = New(Coil("flax", 12), Coil("flax", 12), Stack("game:plank-oak", 40)); TieByHand(p, "ropewerks:coil-flax", tree, B(45, 10)); TieByHand(p, "ropewerks:coil-flax", tree, B(45, 10)); int tied = atlas.Ropes.Count(r => r.A.Cell?.Equals(tree) == true); Hold(p, "game:plank"); bridges.OnAnchorFeedDeck(p.Player, p.Hand, At(B(45, 10))); bool none = SpanAt(B(45, 10)) == null; p.Bar.First(x => x.Empty).Itemstack = Coil("flax", 12); var s = String(p, 45, 10); int still = atlas.Ropes.Count(r => r.A.Cell?.Equals(tree) == true);
              Check("a rope to something that is no post is no cable", tied == 2 && none && s == null && still == 2, $"{(none && s == null ? "no bridge" : "a bridge")}, {tied} ropes to the rock before and {still} after, told: {p.Last}"); }
            { Posts(50, 3); var p = New(Coil("flax", 5), Coil("flax", 5), Stack("game:plank-oak", 40)); var had = Has(p); TieByHand(p, "ropewerks:coil-flax", A(50), B(50, 3)); TieByHand(p, "ropewerks:coil-flax", A(50), B(50, 3)); Hold(p, "game:plank"); bridges.OnAnchorFeedDeck(p.Player, p.Hand, At(A(50))); var s = SpanAt(A(50));
              bool over = s != null && new[] { s.ALeft, s.ARight }.All(e => e.Cell.X == A(50).X) && new[] { s.BLeft, s.BRight }.All(e => e.Cell.X == B(50, 3).X); string how = s == null ? "no bridge, told: " + p.Last : $"{s.Length:0.0} blocks a side, {(over ? "from bank to bank" : "not from bank to bank")}"; Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(50)));
              Check("two ropes over a gap of three become a bridge from one side to the other", over && Same(had, Has(p)), $"{how}; before {Line(had)}; after {Line(Has(p))}"); }
            // --- lanes 46 to 49: a rope in tow, and what happens to the posts meanwhile. Each of them within one tick, because nobody here is online
            { Posts(46, 10, one: true); var p = New(Coil("flax", 40)); Coils(p, A(46)); foreach (var q in new[] { A(46), B(46, 10) }) Post(Two(q)); Coils(p, B(46, 10)); var s = SpanAt(A(46));
              bool both = s != null && new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Select(e => e.Cell).Distinct().Count() == 4; Check("a second post that is set while the rope is in tow counts", both && Math.Abs(s.Spec.Width - 2) < .01, $"{(s == null ? "no bridge, told: " + p.Last : $"{s.Spec.Width:0.0} wide, on {(both ? "four posts" : "fewer than four posts")}")}"); }
            { Posts(47, 10); var p = New(Coil("flax", 40)); var had = Has(p); Coils(p, A(47)); sapi.World.BlockAccessor.SetBlock(0, A(47)); int told = p.Told.Count; Coils(p, B(47, 10)); bool none = SpanAt(B(47, 10)) == null && !atlas.Ropes.Any(r => r.A.Cell?.Equals(B(47, 10)) == true || r.B.Cell?.Equals(B(47, 10)) == true);
              Set("bridgewerks:anchor-east", A(47)); Coils(p, A(47)); var s = SpanAt(A(47)); Check("a rope that was begun at a post that is gone hangs on nothing, and the next post is the first", none && s is { State: SpanState.Intact } && Math.Abs(had.Values.Sum() - Has(p).Values.Sum() - Paid(s)) < .3, $"{(none ? "nothing" : "a rope")} hung from the empty place, told {p.Told.Count - told} times, then {(s == null ? "no bridge: " + p.Last : "a bridge")}"); }
            { Posts(48, 10); var p = New(Coil("flax", 8)); Coils(p, A(48)); Coils(p, B(48, 10)); string told = p.Last; p.Bar.First(x => x.Empty).Itemstack = Coil("flax", 20); Coils(p, B(48, 10)); var s = SpanAt(A(48));
              Check("whoever comes with too little rope has not begun for nothing", told == "bridgewerks-too-short" && s is { State: SpanState.Intact }, $"told: {told}, and with another coil {(s == null ? "no bridge: " + p.Last : "a bridge")}");
              var near = A(48).AddCopy(24, 0, 0); var over = near.AddCopy(3, 0, 0); foreach (var q in new[] { near, over }) { Set("game:rock-granite", q.AddCopy(0, -1, 0)); Set("bridgewerks:anchor-east", q); } p = New(Coil("flax", 40)); var had = Has(p); Coils(p, near); Coils(p, over); string why = p.Last; bool none = SpanAt(near) == null && Same(had, Has(p)); int before = p.Told.Count; Coils(p, near);
              Check("two posts that count as one bank say so", why == "bridgewerks-same-bank" && none && p.Told.Count == before + 1 && SpanAt(near) == null && Same(had, Has(p)), $"told: {why}, {(none ? "nothing" : "something")} strung; back at the first post told: {p.Last}"); }
            { for (int x = -1; x <= 1; x++) for (int z = -1; z <= 3; z++) for (int i = 2; i < 5; i++) Set("game:rock-granite", A(49).AddCopy(x, -i, z)); Post(B(49, 10)); Post(Two(B(49, 10))); for (int z = 0; z < 3; z++) Set("game:planks-oak-ud", A(49).AddCopy(0, -1, z)); Set("bridgewerks:anchor-east", A(49)); Set("bridgewerks:anchor-east", Two(A(49)));
              var raft = atlas.Assemble("bridgerobot-raft", new[] { A(49), A(49).AddCopy(0, -1, 0), A(49).AddCopy(0, -1, 1), A(49).AddCopy(0, -1, 2), Two(A(49)) }); for (int i = 0; i < 40 && (atlas.LivePos(raft.Id, 0, 0, 0) is not { } q || sapi.World.BlockAccessor.GetBlock(q) is not BridgeWerks.BlockAnchor); i++) yield return .1;
              var aboard = atlas.LivePos(raft.Id, 0, 0, 0); var p = New(Coil("flax", 40), Stack("game:plank-oak", 20)); var had = Has(p); Vec3d Beside() => raft.LocalToWorld(new Vec3d(.5, 0, 1.5)); var shore = new Vec3d(B(49, 10).X + .5, oy, B(49, 10).Z + 1.5);
              Hold(p, "ropewerks:coil"); Click(p, aboard, Beside(), BridgeAct.AnchorCoil); Click(p, B(49, 10), shore, BridgeAct.AnchorCoil); var s = SpanAt(B(49, 10)); bool tied = s != null && new[] { s.ALeft, s.ARight }.All(e => e.Tie == RopeTie.Body && e.BodyId == raft.Id) && !s.ALeft.Cell.Equals(s.ARight.Cell);
              Hold(p, "game:plank"); Click(p, aboard, Beside(), BridgeAct.AnchorFeed); Click(p, B(49, 10), shore, BridgeAct.AnchorFeed); int laid = s?.Planks.Count(x => x) ?? 0; bool each = s != null && s.Planks[0] && s.Planks[^1]; Hold(p, "nothing"); double was = s?.Length ?? 0; Click(p, aboard, Beside(), BridgeAct.AnchorTune, true); bool deeper = s?.Length > was; Click(p, aboard, Beside(), BridgeAct.AnchorDismantle);
              Check("a post aboard a ship answers to every click", tied && laid == 2 && each && deeper && SpanAt(B(49, 10)) == null && Same(had, Has(p)), $"{(s == null ? "no bridge, told: " + p.Last : $"{(tied ? "tied to the ship" : "not tied to the ship")}, {laid} bays laid{(each ? ", one from each end" : "")}, let down {(deeper ? "yes" : "no")}")}; before {Line(had)}; after {Line(Has(p))}");
              p.Told.Clear(); var far = Beside().AddCopy(0, 0, 12); Hold(p, "ropewerks:coil"); Click(p, aboard, far, BridgeAct.AnchorCoil); Check("but not from twelve blocks off", p.Told.Count == 0, $"told: {(p.Last == "" ? "nothing" : p.Last)}"); atlas.RemoveBody(raft.Id); }

            { // from one ship to another, with the posts along the way in which ships lie beside each other out of sight
              var rafts = new List<ISubGridBody>(); foreach (int z in new[] { 0, 7 }) { BlockPos Q(int x, int y = 0) => A(49).AddCopy(24 + x, y, z); for (int x = 0; x < 3; x++) Set("game:planks-oak-ud", Q(x, -1)); Set("bridgewerks:anchor-east", Q(0)); Set("bridgewerks:anchor-east", Q(2)); rafts.Add(atlas.Assemble("bridgerobot-raft" + z, new[] { Q(0), Q(0, -1), Q(1, -1), Q(2, -1), Q(2) })); }
              BlockPos Aboard(ISubGridBody r) => atlas.LivePos(r.Id, 0, 0, 0); for (int i = 0; i < 40 && rafts.Any(r => Aboard(r) is not { } q || sapi.World.BlockAccessor.GetBlock(q) is not BridgeWerks.BlockAnchor); i++) yield return .1;
              var p = New(Coil("flax", 40)); var had = Has(p); foreach (var r in rafts) Click(p, Aboard(r), r.LocalToWorld(new Vec3d(.5, 0, 1.5)), BridgeAct.AnchorCoil); var s = SpanAt(Aboard(rafts[0])); bool four = s != null && new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Select(e => (e.BodyId, e.Cell.X, e.Cell.Z)).Distinct().Count() == 4 && new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.All(e => e.Tie == RopeTie.Body);
              if (s != null) bridges.OnAnchorDismantle(p.Player, At(Aboard(rafts[0]))); Check("a bridge hangs between two ships", four && Same(had, Has(p)), $"{(s == null ? "no bridge, told: " + p.Last : $"{s.Spec.Width:0.0} wide, on {(four ? "four posts" : "fewer than four posts")}")}; before {Line(had)}; after {Line(Has(p))}"); foreach (var r in rafts) atlas.RemoveBody(r.Id); }

            // --- lanes 53 to 57 (50 to 52 belong to other branches): what two readers found
            { Posts(53, 10); var p = New(Coil("flax", 40), Stack("game:plank-oak", 40)); var s = String(p, 53, 10); Feed(p, A(53), s, "game:plank", 2); int laid = s.Planks.Count(x => x); double was = s.Length; var had = Has(p); Claim("neighbour", A(53).AddCopy(-2, -4, -2), B(53, 10).AddCopy(2, 6, 2), open: true);
              bridges.OnAnchorTune(p.Player, At(A(53)), true); Hold(p, "game:plank"); Bay(p, s, 5, BridgeAct.PlaceSlat); Bay(p, s, 0, BridgeAct.PrySlat); Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(53))); Bay(p, s, 0, BridgeAct.SpanDismantle);
              bool same = atlas.GetSpan(s.Id) != null && s.Length == was && s.Planks.Count(x => x) == laid && Same(had, Has(p)); Check("on land where everybody may use things, only who may build there changes the bridge", same, $"{(atlas.GetSpan(s.Id) == null ? "it is gone" : $"{laid} bays and {was:0.0} blocks before, {s.Planks.Count(x => x)} and {s.Length:0.0} after")}; before {Line(had)}; after {Line(Has(p))}"); }
            { Posts(54, 10); var p = New(Coil("flax", 40)); var had = Has(p); var s = String(p, 54, 10); void Down(ISpan b, Vec3d feet) { p.Body.Pos.SetPos(feet.X, feet.Y, feet.Z); typeof(BridgeSystem).GetMethod("OnClientAct", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(bridges, new object[] { p.Player, new BridgeActPacket { What = BridgeAct.SpanDismantle, SpanId = b.Id.ToString("N") } }); }
              var feet = A(54).ToVec3d().Add(.5, 0, 1.5); Down(s, feet.AddCopy(-14, 0, 0)); bool stays = atlas.GetSpan(s.Id) != null; Down(s, feet); bool down = atlas.GetSpan(s.Id) == null && Same(had, Has(p));
              RopeEnd Tie(BlockPos q, double z) => RopeEnd.ToWorld(new Vec3d(q.X + .5, q.Y + .78, q.Z + z), q.Copy()); var other = atlas.AddSpan(new SpanSpec { Kind = "bridgerobot:other", Style = SpanStyle.Deck, Width = 1.4, SlatKgPerBlock = 18, MaxSlopeCos = .68, Cable = s.Spec.Cable }, Tie(A(54), -.2), Tie(A(54), 1.2), Tie(B(54, 10), -.2), Tie(B(54, 10), 1.2), 10.6);
              had = Has(p); Down(other, feet); bool left = atlas.GetSpan(other.Id) != null && Same(had, Has(p)); atlas.RemoveSpan(other.Id);
              Check("a bridge comes down for whoever stands at it, and not from afar", stays && down, $"from 14 blocks off it {(stays ? "stays" : "comes down")}, at the post it {(down ? "comes down and everything is back" : "does not, or something is missing")}"); Check("a bridge of another mod is left alone", left, $"{(left ? "it still hangs, and nothing was paid for it" : $"before {Line(had)}; after {Line(Has(p))}")}"); }
            { var far = B(55, 4); foreach (var q in new[] { A(55), A(55).AddCopy(0, 0, 3), far }) Post(q); var other = far.AddCopy(0, 0, 3); var p = New(Coil("flax", 40)); var had = Has(p); Coils(p, A(55)); Coils(p, far); string alone = p.Last; bool none = SpanAt(far) == null && Same(had, Has(p)); Coils(p, A(55)); Coils(p, far); Coils(p, A(55)); none &= SpanAt(far) == null && Same(had, Has(p)); Coils(p, far);
              Post(other); string Ends(ISpan b) => b == null ? "no bridge" : string.Join(" ", new[] { b.ALeft, b.ARight, b.BLeft, b.BRight }.Select(e => e.Cell.Equals(far) || e.Cell.Equals(other) ? "far" : "near")); Coils(p, A(55)); Coils(p, far); var s = SpanAt(far); string over = Ends(s); if (s != null) bridges.OnAnchorDismantle(p.Player, At(far));
              Coils(p, far); Coils(p, A(55)); string back = Ends(SpanAt(far)); Check("four blocks across, two posts here and one there: no rope runs back to its own bank, and with the fourth post all go across", none && alone == "bridgewerks-second-post-here" && over == "near near far far" && back == "far far near near", $"with three posts told: {alone}, {(none ? "nothing" : "something")} strung; with four from here: {over}; from there: {back}; last told: {p.Last}"); }
            { Posts(56, 10, one: true); var p = New(Coil("reed", 12)); double had = Has(p).Values.Sum(); var s = String(p, 56, 10, ctrl: true); double strung = s.Length; for (int i = 0; i < 12; i++) bridges.OnAnchorTune(p.Player, At(A(56)), true); string told = p.Last; double deep = s.Length; CoilUp(p, s.LeftRopeId); yield return .6; bool stays = atlas.GetSpan(s.Id) != null; bridges.OnAnchorDismantle(p.Player, At(A(56)));
              double now = Has(p).Where(k => k.Key.Contains("coil")).Sum(k => k.Value) + Lying(A(56), "ropewerks:coil") + Lying(B(56, 10), "ropewerks:coil"); Check("a bridge of three ropes hangs no deeper than there is rope for, and none comes of it", told == "bridgewerks-slack-needs-rope" && deep > strung && deep <= had + .05 && stays && Math.Abs(now - had) < .06, $"{had:0.0} blocks of rope, {strung:0.0} strung, let down to {deep:0.0}, told: {told}; its rope {(stays ? "cannot be coiled up while it hangs" : "was coiled up and the bridge is gone")}, taken down {now:0.0} are back"); }
            { // The bank that a rope was begun at is not loaded any more when the rope arrives: two posts and two saddles there still count
              int cx = ((ox + 160) >> 5) + 1, z = oz + 57 * Lane; bool there = false; sapi.WorldManager.LoadChunkColumnPriority(cx, (z - 1) >> 5, cx + 1, (z + 3) >> 5, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => there = true }); for (int i = 0; i < 300 && !there; i++) yield return .1;
              BlockPos here = new(cx * 32 + 2, oy, z, 0), over = new(cx * 32 + 36, oy, z, 0); foreach (var q in new[] { here, here.AddCopy(0, 0, 2), over, over.AddCopy(0, 0, 2) }) { Set("game:rock-granite", q.AddCopy(0, -1, 0)); Set("bridgewerks:anchor-east", q); Set("bridgewerks:saddle-east", q.AddCopy(0, 5, 0)); }
              var p = New(Coil("flax", 90)); Coils(p, here); for (int c = (z - 1) >> 5; c <= (z + 3) >> 5; c++) sapi.WorldManager.UnloadChunkColumn(cx, c); bool gone = sapi.World.BlockAccessor.GetChunkAtBlockPos(here) == null; Coils(p, over); var s = SpanAt(over);
              Check("a long bridge keeps both posts and both towers of a bank that is out of sight", there && gone && s is { Spec: { Style: SpanStyle.Suspension, Width: > 1.9 } }, $"{(gone ? "the first bank is not loaded" : "the first bank stayed loaded, so this shows nothing")}; {(s == null ? "no bridge, told: " + p.Last : $"{s.Spec.Style}, {s.Spec.Width:0.0} wide, {s.Length:0.0} long")}"); if (s != null) atlas.RemoveSpan(s.Id); }
            { // The same with one rope at a time: the first cable hangs already when its bank goes out of sight, and the second one still finds it. Then two ropes tied by hand, which say nothing of the towers over there
              int cx = ((ox + 160) >> 5) + 4, z = oz + 57 * Lane; bool there = false; sapi.WorldManager.LoadChunkColumnPriority(cx, (z - 1) >> 5, cx + 1, (z + 3) >> 5, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => there = true }); for (int i = 0; i < 300 && !there; i++) yield return .1;
              BlockPos here = new(cx * 32 + 2, oy, z, 0), over = new(cx * 32 + 36, oy, z, 0); foreach (var q in new[] { here, here.AddCopy(0, 0, 2), over, over.AddCopy(0, 0, 2) }) { Set("game:rock-granite", q.AddCopy(0, -1, 0)); Set("bridgewerks:anchor-east", q); Set("bridgewerks:saddle-east", q.AddCopy(0, 5, 0)); }
              List<IRope> Hang() => atlas.Ropes.Where(r => over.Equals(r.A.Cell) || over.Equals(r.B.Cell)).ToList(); var p = New(Coil("flax", 45)); Coils(p, here); Coils(p, over); var first = Hang(); double strung = first.Sum(r => r.Full), left = Has(p).Values.Sum(); var q2 = New(Coil("flax", 45)); Coils(q2, here);
              for (int c = (z - 1) >> 5; c <= (z + 3) >> 5; c++) sapi.WorldManager.UnloadChunkColumn(cx, c);
              // A rope that somebody has begun is forgotten when they leave the game, and nobody of the robot is in it. So the server gets this one into its list of players, and the mod looks twice whether they still are there.
              var players = ((Vintagestory.Server.ServerMain)sapi.World).PlayersByUid; players[q2.Name] = (Vintagestory.Server.ServerPlayer)q2.Player; yield return .7; bool online = sapi.World.PlayerByUid(q2.Name) == q2.Player;
              bool gone = sapi.World.BlockAccessor.GetChunkAtBlockPos(here) == null, stayed = Hang().Count == 1; Coils(q2, over); players.Remove(q2.Name); var s = SpanAt(over); int loose = Hang().Count(r => s == null || r.Id != s.LeftRopeId && r.Id != s.RightRopeId); double rest = Has(q2).Values.Sum();
              Check("a second rope finds the first one of a bank that is out of sight", there && gone && online && first.Count == 1 && stayed && loose == 0 && s is { Spec: { Style: SpanStyle.Suspension, Width: > 1.9 } } && Math.Abs(left + strung - 45) < .06 && rest < 45, $"{(gone ? "the first bank is not loaded" : "the first bank stayed loaded, so this shows nothing")}, {(online ? "the player is in the game" : "the player is not in the game, so this shows nothing")}; {first.Count} rope of {strung:0.0} blocks hung first and {(stayed ? "stayed" : "did not stay")}, {left:0.0} in the bag; {(s == null ? "no bridge, told: " + q2.Last : $"{s.Spec.Style}, {s.Spec.Width:0.0} wide, {s.Length:0.0} long")}, {loose} loose ropes beside it, {rest:0.0} of 45 left");
              if (s != null) atlas.RemoveSpan(s.Id); foreach (var r in Hang()) atlas.RemoveRope(r.Id); var spec = ((ItemCoil)Coil("flax", 40).Collectible).SpecOf(Coil("flax", 40)); foreach (int side in new[] { 0, 2 }) { RopeEnd At0(BlockPos q) => RopeEnd.ToWorld(new Vec3d(q.X + .5, q.Y + .78, q.Z + .5), q); atlas.AddRope(spec, At0(over.AddCopy(0, 0, side)), At0(here.AddCopy(0, 0, side)), 37, 37); }
              var pl = New(Stack("game:plank-oak", 20)); bridges.OnAnchorFeedDeck(pl.Player, pl.Hand, At(over)); Check("over two ropes tied by hand the first plank says that the other bank is out of sight", SpanAt(over) == null && pl.Last == "bridgewerks-bank-out-of-sight" && Has(pl).Values.Sum() == 20, $"told: {pl.Last}, {(SpanAt(over) == null ? "no bridge" : "a bridge")}, {Has(pl).Values.Sum():0} planks"); foreach (var r in Hang().Concat(atlas.Ropes.Where(r => over.AddCopy(0, 0, 2).Equals(r.A.Cell) || over.AddCopy(0, 0, 2).Equals(r.B.Cell))).ToList()) atlas.RemoveRope(r.Id); }

            // --- lane 58: a rest too short for a coil goes into the bridge and comes back with it. The deck takes 10.8 a side as well, and .08 of it lie round the posts, because it is strung flatter for the step off
            { Posts(58, 10); var said = new List<string>(); bool all = true; foreach (var (what, blocks, ctrl, hang) in new[] { ("three ropes", 11.0, true, 10.8), ("a first cable", 11.0, false, 10.8), ("a deck", 21.9, false, 10.72) })
              { var p = New(Coil("flax", blocks)); Coils(p, A(58)); Coils(p, B(58, 10), ctrl); double bag = Has(p).Values.Sum(), strung = SpanAt(A(58))?.Length ?? atlas.Ropes.FirstOrDefault(r => A(58).Equals(r.A.Cell) || A(58).Equals(r.B.Cell))?.Length ?? 0; bridges.OnAnchorDismantle(p.Player, At(A(58))); double back = Has(p).Values.Sum();
                all &= bag == 0 && Math.Abs(strung - hang) < .03 && Math.Abs(back - blocks) < .05; said.Add(FormattableString.Invariant($"{what}: {blocks:0.0} blocks taken along, {bag:0.0} left in the bag, {strung:0.00} hang, expected {hang:0.00}, {back:0.0} come back")); }
              Check("the last bit of a coil is not lost", all, $"{string.Join("; ", said)}"); }

            // --- lane 59: posts four apart here and two apart there, with a gap of four between them
            { var far = B(59, 4); foreach (var q in new[] { A(59), A(59).AddCopy(0, 0, 4), far, far.AddCopy(0, 0, 2) }) { for (int i = 1; i < 4; i++) Set("game:rock-granite", q.AddCopy(0, -i, 0)); Set("bridgewerks:anchor-east", q); }
              int On(ISpan b) => b == null ? 0 : new[] { b.ALeft, b.ARight, b.BLeft, b.BRight }.Select(e => e.Cell).Distinct().Count(); var p = New(Coil("flax", 40)); Coils(p, A(59)); Coils(p, far); int over = On(SpanAt(far)); bridges.OnAnchorDismantle(p.Player, At(far)); Coils(p, far); Coils(p, A(59)); int back = On(SpanAt(far)); bridges.OnAnchorDismantle(p.Player, At(far)); var wide = A(59).AddCopy(0, 0, 4); Coils(p, wide); Coils(p, far.AddCopy(0, 0, 2)); int outer = On(SpanAt(far));
              Check("a wide bank finds its second post past the ones across a narrow gap", over == 4 && back == 4 && outer == 4, $"on {over} posts strung from here, on {back} from there, on {outer} from the outer posts; last told: {p.Last}"); }

            // --- lanes 60 and 61: a bridge that lost one rope gets a new one
            { Posts(60, 10); var p = New(Coil("flax", 22), Stack("game:plank-oak", 40)); var first = Has(p); var s = String(p, 60, 10); Feed(p, A(60), s, "game:plank"); int laid = s.Planks.Count(x => x); void With(string kind, BlockPos at) { Hold(p, kind); p.Body.Pos.SetPos(at.X + .5, at.Y, at.Z + 1.5); bridges.OnAnchorCoil(p.Player, p.Hand, At(at), false); }
              double Askew() => Math.Abs(s.LeftPoints[s.LeftPoints.Count / 2].Y - s.RightPoints[s.RightPoints.Count / 2].Y); atlas.PartRope(s.RightRopeId, s.Length * .6); yield return 3; var hurt = s.State; double tilt = Askew(); var torn = s.RightRopeId;
              p.Bar.First(x => x.Empty).Itemstack = Coil("reed", 12); p.Bar.First(x => x.Empty).Itemstack = Coil("flax", 12); var had = Has(p); With("ropewerks:coil-reed", B(60, 10)); With("ropewerks:coil-reed", A(60)); bool refused = p.Last == "bridgewerks-mend-other-rope" && s.State == hurt && Same(had, Has(p), .05);
              With("ropewerks:coil-flax", A(60)); bool whole = s.State == SpanState.Intact && s.RightRopeId != torn && atlas.GetRope(torn) == null && atlas.GetRope(s.RightRopeId) != null; string told = p.Last; bool even = Same(had, Has(p), .05); int pieces = p.Bar.Count(x => x.Itemstack?.Collectible.Code.Path == "coil-flax"); yield return 8; double level = Askew();
              Check("a rope of another kind does not go in the place of a torn one", hurt == SpanState.RightCut && refused, $"{hurt}, told: {(refused ? "the reason" : told)}"); Check("a torn rope is replaced from the other side, and the deck comes level", whole && even && level < .1 && s.State == SpanState.Intact && s.Planks.Count(x => x) == laid, $"{tilt:0.00} askew when torn, {level:0.00} eight seconds after, {s.Planks.Count(x => x)} of {laid} bays, {pieces} coils of flax, before {Line(had)}; after {Line(Has(p))}; told: {told}");
              Hold(p, "nothing"); bridges.OnAnchorDismantle(p.Player, At(A(60))); double all = Has(p).Where(k => k.Key.Contains("flax")).Sum(k => k.Value); Check("and taken down, it gives back all of the rope and the deck", Math.Abs(all - 34) < .11 && Has(p).Where(k => k.Key.Contains("plank")).Sum(k => k.Value) == 40, $"22 and 12 blocks of flax and 40 planks went in, {Line(Has(p))}"); }
            { var near = A(61).AddCopy(0, 0, 2); foreach (var q in new[] { A(61), near, B(61, 10), B(61, 10).AddCopy(0, 0, 2) }) { for (int i = 1; i < 4; i++) Set("game:rock-granite", q.AddCopy(0, -i, 0)); Set("bridgewerks:anchor-east", q); }
              var p = New(Coil("flax", 34), Stack("game:plank-oak", 40)); var s = String(p, 61, 10); Feed(p, A(61), s, "game:plank"); double flax = Has(p).Where(k => k.Key.Contains("flax")).Sum(k => k.Value); sapi.World.BlockAccessor.SetBlock(0, near); yield return 3; var hurt = s.State; Coils(p, B(61, 10)); Coils(p, A(61)); string why = p.Last; bool still = s.State == hurt;
              Set("bridgewerks:anchor-east", near); Coils(p, A(61)); var now = s.State; double after = Has(p).Where(k => k.Key.Contains("flax")).Sum(k => k.Value); yield return 6;
              Check("a rope whose post had gone is tied to a new post", hurt is SpanState.LeftCut or SpanState.RightCut && why == "bridgewerks-mend-post" && still && now == SpanState.Intact && s.State == SpanState.Intact && Math.Abs(after - flax) < .11 && new[] { s.ALeft, s.ARight }.Any(e => near.Equals(e.Cell)), $"{hurt} without the post, told: {why}; with a new one {now}, six seconds after {s.State}; {flax:0.0} blocks of flax in the bag before, {after:0.0} after; last told: {p.Last}"); bridges.OnAnchorDismantle(p.Player, At(A(61))); }

            // --- lane 65: three posts in a row on each bank, two apart, and the bridge hangs on two of them. A new rope goes on the side where the lost one hung, also when it is strung from the post in the middle
            { BlockPos P(int bank, int k) => (bank == 0 ? A(65) : B(65, 10)).AddCopy(0, 0, 2 * k); for (int bank = 0; bank < 2; bank++) for (int k = -1; k < 2; k++) { for (int i = 1; i < 4; i++) Set("game:rock-granite", P(bank, k).AddCopy(0, -i, 0)); Set("bridgewerks:anchor-east", P(bank, k)); }
              var p = New(Coil("flax", 36)); Coils(p, P(0, 1)); Coils(p, P(1, 1)); var s = SpanAt(P(0, 1)); bool On(int bank, int k) => s != null && (bank == 0 ? new[] { s.ALeft, s.ARight } : new[] { s.BLeft, s.BRight }).Any(e => P(bank, k).Equals(e.Cell)); bool begun = On(0, 0) && On(0, 1) && On(1, 0) && On(1, 1);
              double flax = Has(p).Values.Sum(); sapi.World.BlockAccessor.SetBlock(0, P(0, 1)); yield return 3; var hurt = s?.State; Set("bridgewerks:anchor-east", P(0, 1)); Coils(p, P(0, 0)); Coils(p, P(1, 0)); string told = p.Last; yield return 4;
              bool straight = s != null && (s.LeftPoints[0] - s.RightPoints[0]).Dot(s.LeftPoints[^1] - s.RightPoints[^1]) > 0; double after = Has(p).Values.Sum();
              Check("with three posts in a row the new rope goes where the lost one was", begun && hurt is SpanState.LeftCut or SpanState.RightCut && s.State == SpanState.Intact && On(0, 0) && On(0, 1) && !On(0, -1) && straight && Math.Abs(after - flax) < .11, $"{(begun ? "on the posts 0 and 1" : "not on the posts it was meant for")}, {hurt} without one of them, then {s?.State}, {(On(0, -1) ? "tied to the wrong post" : On(0, 1) ? "tied to the right post" : "not tied")}, {(straight ? "side by side" : "crossed")}; {flax:0.0} blocks in the bag before, {after:0.0} after; told: {told}"); }
            // --- lane 66: somebody coils up the torn rope, and in the same moment another one strings the new one. RopeWerks from 0.1.0-rc.11 on refuses the first, and then the bridge is mended
            { Posts(66, 10); var p = New(Coil("flax", 34)); var q = New(); var s = String(p, 66, 10); atlas.PartRope(s.RightRopeId, s.Length * .5); yield return 2; var hurt = s.State; var torn = s.RightRopeId; Coils(p, B(66, 10)); CoilUp(q, torn); Coils(p, A(66)); yield return 1;
              double strung = atlas.GetSpan(s.Id) == null ? 0 : Paid(s), bags = Has(p).Values.Sum() + Has(q).Values.Sum(), lies = Lying(A(66), "ropewerks:coil") + Lying(B(66, 10), "ropewerks:coil"); Check("a torn rope that is coiled up just before the new one goes in comes back once", hurt == SpanState.RightCut && Math.Abs(bags + lies + strung - 34) < .15, $"{hurt}; 34 blocks before, after {Line(Has(p))} with one, {Line(Has(q))} with the other, {lies:0.0} at the posts and {strung:0.0} in the bridge, together {bags + lies + strung:0.0}; the bridge {(atlas.GetSpan(s.Id) == null ? "is down" : $"is {s.State}")}, told: {p.Last}"); }
            // --- lane 67: a torn rope comes back in two pieces without their splices, the other one whole
            { Posts(67, 10); var p = New(Coil("flax", 24, 1, true)); var s = String(p, 67, 10); double each = s.Length; var rest = Has(p); atlas.PartRope(s.LeftRopeId, each * .4); yield return 1.5; var hurt = s.State; bridges.OnAnchorDismantle(p.Player, At(A(67))); var now = Has(p);
              double Got(bool spliced) => now.Where(k => k.Key.EndsWith("spliced") == spliced).Sum(k => k.Value) - rest.Where(k => k.Key.EndsWith("spliced") == spliced).Sum(k => k.Value);
              Check("a bridge with one torn rope gives back that one without its splices", hurt == SpanState.LeftCut && Math.Abs(Got(true) - each) < .11 && Math.Abs(Got(false) - each) < .11, $"{hurt}, {each:0.0} blocks a side; before {Line(rest)}; after {Line(now)}"); }

            // --- lane 69: a bridge between towers loses a post and gets a new one. The towers stand outside the posts, so that they stay
            { Posts(69, 10); foreach (var q in new[] { A(69).AddCopy(0, 0, -1), Two(A(69)).AddCopy(0, 0, 1), B(69, 10).AddCopy(0, 0, -1), Two(B(69, 10)).AddCopy(0, 0, 1) }) { for (int i = -1; i < 4; i++) Set("game:rock-granite", q.AddCopy(0, i, 0)); Set("bridgewerks:saddle-east", q.AddCopy(0, 4, 0)); }
              var p = New(Coil("flax", 40)); var s = String(p, 69, 10); string Knots() => s == null ? "none" : string.Join(" ", new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Select(e => (e.At.Y - e.Cell.Y).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
              string before = Knots(); yield return 2; sapi.World.BlockAccessor.SetBlock(0, Two(A(69))); yield return 3; var hurt = s?.State; Set("bridgewerks:anchor-east", Two(A(69))); Coils(p, A(69)); Coils(p, B(69, 10)); yield return 5;
              Check("a new rope between towers is tied as high as the other one", s?.Spec.Style == SpanStyle.Suspension && hurt is SpanState.LeftCut or SpanState.RightCut && s.State == SpanState.Intact && before == Knots() && before.Split(' ').Distinct().Count() == 1, $"{s?.Spec.Style}, {hurt} without the post, then {s?.State}; the knots above the foot of their posts before {before}, after {Knots()}; told: {p.Last}"); }

            // --- lane 68: two ropes tied by hand from one post to one post. They wait for the second posts
            { Posts(68, 10, one: true); var p = New(Coil("flax", 12), Coil("flax", 12), Stack("game:plank-oak", 40)); TieByHand(p, "ropewerks:coil-flax", A(68), B(68, 10)); TieByHand(p, "ropewerks:coil-flax", A(68), B(68, 10)); var had = Has(p); Hold(p, "game:plank"); bridges.OnAnchorFeedDeck(p.Player, p.Hand, At(A(68))); string said = p.Last; bool none = SpanAt(A(68)) == null && Loose(A(68), B(68, 10)).Length == 2 && Same(had, Has(p));
              Post(Two(A(68))); bridges.OnAnchorFeedDeck(p.Player, p.Hand, At(A(68))); bool still = SpanAt(A(68)) == null; Post(Two(B(68, 10))); bridges.OnAnchorFeedDeck(p.Player, p.Hand, At(A(68))); var s = SpanAt(A(68));
              Check("two ropes tied by hand wait until each bank has two posts", none && said == "bridgewerks-two-ropes-four-posts" && still && s is { State: SpanState.Intact, Spec: { Width: > 1.9 } }, $"with one post on each bank: {(none ? "no bridge" : "a bridge, or something is gone")}, told: {said}; with two on one bank: {(still ? "no bridge" : "a bridge")}; with two on both: {(s == null ? "no bridge, told: " + p.Last : $"a bridge {s.Spec.Width:0.0} wide")}"); }

            // --- lanes 62 and 63: three posts on each bank, two apart, over a gap of ten and over one of four
            foreach (var (row, gap) in new[] { (62, 10), (63, 4) })
            { BlockPos P(int bank, int k) => (bank == 0 ? A(row) : B(row, gap)).AddCopy(0, 0, 2 * k); for (int bank = 0; bank < 2; bank++) for (int k = 0; k < 3; k++) { for (int i = 1; i < 4; i++) Set("game:rock-granite", P(bank, k).AddCopy(0, -i, 0)); Set("bridgewerks:anchor-east", P(bank, k)); }
              var p = New(Coil("flax", 60)); if (gap > 4)
              { double had = Has(p).Values.Sum(); var wrong = new List<string>(); for (int k = 0; k < 3; k++) for (int m = 0; m < 3; m++) if (k != m) { Coils(p, P(0, k)); Coils(p, P(0, m)); if (p.Last != "bridgewerks-same-bank" || SpanAt(P(0, k)) != null) wrong.Add($"{k + 1} to {m + 1}: {p.Last}"); Coils(p, P(0, k)); }
              Check("no rope is strung between two of three posts on one bank", wrong.Count == 0 && Math.Abs(Has(p).Values.Sum() - had) < .05, $"{(wrong.Count == 0 ? "all six ways are refused" : string.Join("; ", wrong))}, {Has(p).Values.Sum():0.0} of {had:0.0} blocks in the bag"); }
              string Posts4(ISpan b) => b == null ? "no bridge, told: " + p.Last : $"{new[] { b.ALeft, b.ARight }.Select(e => e.Cell).Distinct().Count(c => c.X == P(0, 0).X)} and {new[] { b.BLeft, b.BRight }.Select(e => e.Cell).Distinct().Count(c => c.X == P(1, 0).X)} posts, {b.Spec.Width:0.0} wide"; Coils(p, P(0, 0)); Coils(p, P(1, 0)); var left = SpanAt(P(0, 0)); Coils(p, P(0, 2)); Coils(p, P(1, 2)); var right = SpanAt(P(0, 2));
              Check($"two bridges side by side share the posts in the middle, over a gap of {gap}", Posts4(left) == "2 and 2 posts, 2.0 wide" && Posts4(right) == "2 and 2 posts, 2.0 wide" && left.Id != right.Id, $"the first on {Posts4(left)}; the second on {Posts4(right)}"); }

            // --- lane 31: what the post promises. A load that comes little by little up to a tenth less than that, it holds. With a quarter more it breaks
            Posts(31, 10); var p31 = New(Coil("reed", 24), Stack("game:plank-oak", 40)); var s31 = String(p31, 31, 10); Feed(p31, A(31), s31, "game:plank"); double says = Rigger.Limit(s31, SpanMeta.Unpack(s31.Note)); var on31 = Load(s31, says * .1);
            // --- lane 38: two posts on each bank, and the far bank two blocks aside
            foreach (var q in new[] { A(38), Two(A(38)), Two(B(38, 10)), B(38, 10).AddCopy(0, 0, 4) }) Post(q);
            var p38 = New(Coil("reed", 26), Stack("game:plank-oak", 40)); Coils(p38, A(38)); Coils(p38, B(38, 10).AddCopy(0, 0, 2)); var s38 = SpanAt(A(38)); if (s38 != null) Feed(p38, A(38), s38, "game:plank");
            var coil31 = (ItemCoil)sapi.World.GetItem(new AssetLocation("ropewerks:coil-reed"));
            Check("a bridge is as strong as the coil says it is with knots", Math.Abs(s31.Spec.Cable.Breaks - coil31.Spec.Breaks * RopeSystem.KnottedEfficiency) < 1 && Math.Abs(s3.Spec.Cable.Breaks / s4.Spec.Cable.Breaks - RopeSystem.SplicedEfficiency / RopeSystem.KnottedEfficiency) < .001, $"reed knotted {s31.Spec.Cable.Breaks / 9.81:0} kg, flax knotted {s4.Spec.Cable.Breaks / 9.81:0}, flax spliced {s3.Spec.Cable.Breaks / 9.81:0}");

            for (int i = 0; i < 60 && sums.Any(x => x.S.Tension < 1); i++) yield return .1; for (int i = 0; i <= 80; i++) { on31.Properties.Weight = (float)(says * (.1 + .01 * i)); yield return .1; } yield return 2;
            foreach (var (s, kg, gap) in sums)
            {
                var (pull, sag) = Textbook(s, kg); double was = s.Tension;
                // The physics alone is up to 4.4 % off this sum (tools/test.py sums). On a server the deck never lies quite still, which moves it by another one from run to run.
                Check($"{gap} blocks with {kg} kg in the middle pull as the sum says", s.State == SpanState.Intact && Math.Abs(was / pull - 1) < .07, $"{was / 9.81:0} kg in the cable, by hand {pull / 9.81:0} kg, off by {100 * (was / pull - 1):0.0} %, sag {sag:0.00}, {100 * s.Strain:0} % used");
            }

            { double used = s31.Strain; bool held = s31.State == SpanState.Intact; double deep = Rigger.Sag(s31), more = Rigger.Limit(s31, SpanMeta.Unpack(s31.Note)); on31.Properties.Weight = (float)(says * 1.25); yield return 4;
              Check("the post tells what the bridge bears", held && used > .8 && more < says * .25 && s31.State != SpanState.Intact, $"it says {says:0} kg. With {says * .9:0} kg it {(held ? "holds" : "broke")}, {100 * used:0} % used, {deep:0.0} deep, and says {more:0} kg more. With {says * 1.25:0} kg it is {s31.State}"); Unload(on31); }

            if (s38 == null) Check("a crooked bridge says that it bears less, and bears that", false, $"no bridge, told: {p38.Last}");
            else { double even = Rigger.Bears(Rigger.Look(s38)), own = s38.Strain, bears = Rigger.Limit(s38, SpanMeta.Unpack(s38.Note)); var on = Load(s38, bears * .1); for (int i = 0; i <= 90; i++) { on.Properties.Weight = (float)(bears * (.1 + .01 * i)); yield return .1; } yield return 2;
              Check("a crooked bridge says that it bears less, and bears that", bears > 20 && bears < even * .98 && s38.State == SpanState.Intact, $"it says {bears:0} kg, a square one {even:0}; {100 * own:0} % used when empty, {100 * s38.Strain:0} % with all of that on it, {s38.State}"); Unload(on); }
            double plain = sums.First(x => x.Gap == 20 && x.Kg == 800).S.Tension;
            Check("high towers let the ropes hang deeper, and that takes pull off them", s25.Tension < s24.Tension * .8, $"800 kg over 20 blocks: {plain / 9.81:0} kg pull without towers, {s24.Tension / 9.81:0} with towers of 4 blocks, {s25.Tension / 9.81:0} with towers of 12");
            // Newer versions of Atlas Core ask the towers. What they say, if they do.
            string Bear(ISpan b) => typeof(ISpan).GetProperty("TowerUse")?.GetValue(b) is IReadOnlyList<double> { Count: 4 } u ? "towers used " + string.Join(", ", u.Select((x, k) => FormattableString.Invariant($"{100 * x:0} %{((bool)typeof(ISpan).GetMethod("TowerHolds").Invoke(b, new object[] { k }) ? "" : " gone")}"))) : "nobody asks the towers";
            foreach (var (row, b) in new[] { (24, s24), (25, s25), (26, s26), (27, s27) }) sapi.Logger.Notification($"[bridgetest] towers of lane {row}: {Bear(b)}");
            // The posts are the thinnest part of a tower and its foot. Worked out before: with 800 kg they use 14 % under towers of 4 and 15 % under towers of 12, each block of a tower counted as a full one. Counted as thin as they are, .48, it was 137 and 161, and the towers fell.
            Check("the posts bear the towers that stand on them", Stand(s24) && Stand(s25) && s24.TowerUse.Max() is > .08 and < .21 && s25.TowerUse.Max() is > .08 and < .22, $"800 kg over 20 blocks: towers of 4 {Bear(s24)}; towers of 12 {Bear(s25)}, expected 14 and 15 %");
            { var (own, shared) = (SpanMeta.Unpack(s25.Note).Towers, SpanMeta.Unpack(s2.Note).Towers); bool Straight(double[] at, int row) => at is { Length: 12 } && Math.Abs(at[2] - A(row).Z - .5) < .02 && Math.Abs(at[5] - A(row).Z - 2.5) < .02 && Math.Abs(at[1] - at[4]) < .01;
              Check("both main cables hang straight over the edges of the deck", Straight(own, 25) && Straight(shared, 2), $"with a saddle for each {(own?[2] ?? 0) - A(25).Z:0.00} and {(own?[5] ?? 0) - A(25).Z:0.00}, with one for both {(shared?[2] ?? 0) - A(2).Z:0.00} and {(shared?[5] ?? 0) - A(2).Z:0.00}, the posts at 0.50 and 2.50"); }
            foreach (var p in new[] { A(26), Two(A(26)), B(26, 20), Two(B(26, 20)) }) for (int i = 1; i <= 5; i++) Set("air", p.AddCopy(0, i, 0)); double before26 = s26.LeftPoints[s26.LeftPoints.Count / 2].Y; yield return 3;
            Check("without its towers a suspension bridge comes down to its own sag", s26.State != SpanState.Intact || before26 - s26.LeftPoints[s26.LeftPoints.Count / 2].Y > .8, $"its middle sank by {before26 - s26.LeftPoints[s26.LeftPoints.Count / 2].Y:0.00} after both towers were taken away, {s26.State}, {Bear(s26)}");
            Check("a tower of hay does not bear a tonne and a half", s27.State != SpanState.Intact || Bear(s27).Contains("gone") || sapi.World.BlockAccessor.GetBlock(A(27).AddCopy(0, 5, 0)).Id == 0, $"{s27.State}, {s27.Tension / 9.81:0} kg in the rope over ten blocks of hay, {100 * s27.Strain:0} % of the rope used, {Bear(s27)}");
            // --- lane 64: the two towers of one bank stand aboard a ship
            { var post = A(64); var land = B(64, 10); for (int x = -1; x <= 1; x++) for (int z = -1; z <= 3; z++) for (int i = 2; i < 5; i++) Set("game:rock-granite", post.AddCopy(x, -i, z)); Post(land); Post(Two(land));
              for (int z = 0; z < 3; z++) Set("game:planks-oak-ud", post.AddCopy(0, -1, z)); foreach (var q in new[] { post, Two(post), land, Two(land) }) { Set("bridgewerks:anchor-east", q); for (int i = 1; i < 5; i++) Set("game:log-placed-oak-ud", q.AddCopy(0, i, 0)); Set("bridgewerks:saddle-east", q.AddCopy(0, 5, 0)); }
              var ship = atlas.Assemble("bridgerobot-mast", new[] { post }.Concat(Enumerable.Range(0, 3).Select(z => post.AddCopy(0, -1, z))).Concat(Enumerable.Range(1, 5).Select(i => post.AddCopy(0, i, 0))).Concat(Enumerable.Range(0, 6).Select(i => Two(post).AddCopy(0, i, 0))).ToList()); ship.IsAnchored = true;
              for (int i = 0; i < 40 && (atlas.LivePos(ship.Id, 0, 5, 0) is not { } q || sapi.World.BlockAccessor.GetBlock(q) is not BlockSaddle); i++) yield return .1;
              var p = New(Coil("flax", 40)); var had = Has(p); Hold(p, "ropewerks:coil"); Click(p, atlas.LivePos(ship.Id, 0, 0, 0), ship.LocalToWorld(new Vec3d(.5, 0, 1.5)), BridgeAct.AnchorCoil); Click(p, land, new Vec3d(land.X + .5, oy, land.Z + 1.5), BridgeAct.AnchorCoil);
              var s = SpanAt(land); yield return 1; var masts = new[] { .5, 2.5 }.Select(z => ship.LocalToWorld(new Vec3d(.5, 5.5, z))).ToArray(); double off = s?.TowerTops is { Count: >= 4 } tops ? new[] { tops[0], tops[1] }.Max(t => masts.Min(m => t.DistanceTo(m))) : 99; bool holds = s != null && s.Spec.Style == SpanStyle.Suspension && Stand(s) && off < 1.2; string told = p.Last;
              if (s != null) bridges.DismantleSpan(p.Player, s); Check("a tower aboard a ship holds a main cable too", holds && Same(had, Has(p)), $"{(s == null ? "no bridge" : $"{s.Spec.Style}, {(Stand(s) ? "both cables hold" : "a cable is off")}, {off:0.0} from the saddle on the ship to its tops")}, told: {told}; before {Line(had)}; after {Line(Has(p))}"); atlas.RemoveBody(ship.Id); }
            bool Stand(ISpan b) => Rigger.Slung(b) == (true, true); string Use(ISpan b) => string.Join(", ", b.TowerUse.Select(u => FormattableString.Invariant($"{100 * u:0}"))) + " %";
            Check("two cables on one saddle in the middle both stay on it", s51 != null && Stand(s51) && s51.TowerUse.All(u => u > 0), $"{(s51 == null ? "no bridge, told: " + p51.Last : $"{s51.Spec.Style}, {s51.Spec.Width:0.0} wide, {(Stand(s51) ? "both hold" : "one is off")}, towers used {Use(s51)}")}");
            // Nine stone bricks on each other bend at the lowest joint. Worked out before: 6 % at rest, where their own weight counts, 67 % with 2200 kg in the middle of the deck, and they give way at 2860. The ropes would bear 5175.
            { double Bears52() => Rigger.Limit(s52, SpanMeta.Unpack(s52.Note)); double Most() => s52.TowerUse.Max(); bool stood = Stand(s52); double says52 = Bears52(), rest52 = Most(); var on = Load(s52, 100); for (int kg = 200; kg <= 2200; kg += 200) { on.Properties.Weight = kg; yield return .5; } yield return 2;
              bool held = Stand(s52); double near = Most(); on.Properties.Weight = 3400; for (int i = 0; i < 60 && Stand(s52); i++) yield return .1; bool gave = !Stand(s52); Unload(on); yield return 2; double after = s52.State == SpanState.Intact ? Bears52() : 0;
              Check("a tower that is weaker than the ropes shows it before it gives way", stood && held && rest52 < .1 && near is > .5 and < .9 && gave && after < says52, $"it uses {100 * rest52:0} % at rest, expected 6, and {100 * near:0} % with 2200 kg, expected 67, and it {(held ? "holds" : "gave way")}; with 3400 kg it {(gave ? "gives way" : "still holds")}. The post says at most {says52:0} kg before and {after:0} after"); }

            // --- everything that is taken down
            bridges.OnAnchorDismantle(p1.Player, At(A(1))); var back1 = Has(p1);
            Check("a deck of firewood, planks and iron plates comes back as that", Same(had1, back1), $"before {Line(had1)}; after {Line(back1)}");
            bridges.OnAnchorDismantle(p2.Player, At(A(2))); Check("a suspension bridge gives its rope back", Same(had2, Has(p2)), $"before {Line(had2)}; after {Line(Has(p2))}");
            bridges.OnAnchorDismantle(p3.Player, At(A(3))); Check("rope with spliced ends comes back with spliced ends", Same(had3, Has(p3)), $"before {Line(had3)}; after {Line(Has(p3))}");
            bridges.OnAnchorDismantle(p20.Player, At(A(20))); Check("the bridge of three ropes comes back", Same(had20, Has(p20)), $"before {Line(had20)}; after {Line(Has(p20))}");
            Bay(p0, s0, 5, BridgeAct.SpanDismantle); Check("and so does the first bridge", Same(had0, Has(p0)) && atlas.GetSpan(s0.Id) == null && !atlas.Ropes.Any(r => r.A.Cell != null && r.A.Cell.Equals(A(0))), $"before {Line(had0)}; after {Line(Has(p0))}");

            // --- too much for it: kilogram by kilogram until it goes
            { var l = s14.LeftPoints; double kg = 40, creaks = 0; var (_, sag) = Textbook(s14, 0); double idle = s14.Strain; var on = Load(s14, kg); int snapped = -1; var used = new List<double>(); void Broke(ISpan b) { if (b.Id == s14.Id) snapped = 1; } atlas.SpanBroke += Broke;
              for (; kg < 3000 && snapped < 0; kg += 40) { on.Properties.Weight = (float)kg; yield return .4; if (snapped < 0) used.Add(s14.Strain); if (s14.Strain > BridgeSystem.Creaks && creaks == 0) creaks = kg; } atlas.SpanBroke -= Broke;
              Check("a tight bridge of reed rope breaks when it carries too much, and creaks before", snapped > 0 && creaks > 0 && creaks < kg - 40, $"sag {sag:0.00} when empty, {100 * idle:0} % used by its own weight; creaks from {creaks:0} kg, broke at {kg - 40:0} kg, now {s14.State}; used before, in %: {string.Join(" ", used.Select(x => (100 * x).ToString("0", System.Globalization.CultureInfo.InvariantCulture)))}"); Unload(on); }

            // --- cut, on one side and then on the other
            atlas.PartRope(s15.LeftRopeId, s15.Length * .7); yield return 1.5; var oneSide = s15.State; atlas.PartRope(s15.RightRopeId, s15.Length * .7); var fell = new List<double>(); for (int i = 0; i < 16; i++) { yield return .5; fell.Add(s15.LeftPoints[0].Y - s15.LeftPoints[^1].Y); } double hangs = fell[^1];
            Check("cut on one side it tilts, cut on both it hangs down", oneSide == SpanState.LeftCut && s15.State == SpanState.HangingFromA && hangs > 6, $"{oneSide}, then {s15.State}, its end below the post every half second: {string.Join(" ", fell.Select(x => x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))}");
            bridges.DismantleSpan(p15.Player, s15); Check("what is left of it can be taken down", atlas.GetSpan(s15.Id) == null && Has(p15).Any(k => k.Key.Contains("coil")), $"before {Line(had15)}; after {Line(Has(p15))}");
            sapi.World.BlockAccessor.BreakBlock(B(16, 12), null); yield return 2.5; var three = s16.State; sapi.World.BlockAccessor.BreakBlock(Two(B(16, 12)), null); yield return 2.5; Check("without one of its posts it tilts, without both of a bank it hangs from the other bank", three is SpanState.LeftCut or SpanState.RightCut && s16.State == SpanState.HangingFromA, $"{three}, then {s16.State}");

            // --- an animal finds its own way over
            { var from = A(17).ToVec3d().Add(-.5, 0, 1.5); var goat = Creature("game:sheep-bighorn-adult-female", from.AddCopy(0, .05, 0)); walkers.Add(goat); var ai = goat.GetBehavior<EntityBehaviorTaskAI>(); foreach (var t in ai.TaskManager.AllTasks.ToArray()) ai.TaskManager.StopTask(t.GetType()); ai.TaskManager.AllTasks.Clear();
              var to = B(17, 12).ToVec3d().Add(1.5, 0, 1.5); double low = 99, load = 0; bool stuck = false, done = false; ai.PathTraverser.NavigateTo(to, .02f, 1.2f, () => done = true, () => stuck = true, null, true, 9999, 1);
              for (double t = 0; t < 25 && !done && !stuck; t += .1) { ai.PathTraverser.OnGameTick(.1f); yield return .1; low = Math.Min(low, goat.Pos.Y - oy); load = Math.Max(load, s17.Strain); }
              Check("a sheep walks over by itself", done || goat.Pos.X > to.X - 2, $"{(done ? "arrived" : stuck ? "found no way" : "did not arrive")}, {goat.Pos.X - from.X:0.0} of {to.X - from.X:0.0} blocks, lowest {low:0.00}, {100 * load:0} % used"); walkers.Remove(goat); goat.Die(EnumDespawnReason.Removed); }

            // --- in a storm, along the bridge as all wind of the game blows
            { Posts(39, 14); var p = New(Coil("reed", 34), Stack("game:plank-oak", 40)); var s = String(p, 39, 14); Feed(p, A(39), s, "game:plank"); yield return 6; double before = Rigger.Limit(s, SpanMeta.Unpack(s.Note), Wind()), quiet = Wind(); Blow("storm"); for (int i = 0; i < 90 && Wind() < 17; i++) yield return .5; yield return 1; double least = before, most = 0; for (int i = 0; i < 20; i++) { yield return .2; least = Math.Min(least, Rigger.Limit(s, SpanMeta.Unpack(s.Note), Wind())); most = Math.Max(most, Wind()); }
              Check("in a storm the post says less", quiet < 3 && most > 8 && (least < before * .97 || most < 17 && least <= before) && s.State == SpanState.Intact, $"wind of {quiet:0} m/s and then {most:0}: it says {before:0} kg and then {least:0}, {s.State}"); Blow("still"); yield return 3; }

            // --- what has to be there after a restart
            Posts(21, 12); var p21 = New(Coil("flax", 30), Stack("game:plank-oak", 40), Stack("game:firewood", 20), Stack("game:axe-felling-copper", 1)); var s21 = String(p21, 21, 12); Feed(p21, A(21), s21, "game:plank", 5); Feed(p21, A(21), s21, "game:firewood"); Hold(p21, "game:axe"); Bay(p21, s21, 6, BridgeAct.PrySlat); for (int i = 0; i < 4; i++) bridges.OnAnchorTune(p21.Player, At(A(21)), true);
            Posts(22, 12); var p22 = New(Coil("flax", 15)); String(p22, 22, 12); Posts(23, 12); var p23 = New(Coil("flax", 30), Stack("game:plank-oak", 40)); var s23 = String(p23, 23, 12); Feed(p23, A(23), s23, "game:plank"); atlas.PartRope(s23.LeftRopeId, 4);
            yield return 4; foreach (var (e, _) in loads.ToArray()) Unload(e); yield return 1;
            sapi.WorldManager.SaveGame.StoreData(Kept, Encoding.UTF8.GetBytes(string.Join("\n", new[] { FormattableString.Invariant($"{ox} {oy} {oz}"), Digest(s21), Digest(s23), Digest(s4) })));
        }

        /// <summary>Different shapes of the post, and whether an animal gets over each: with a bridge behind it, and with nothing but level ground.</summary>
        IEnumerable<double> Steps()
        {
            foreach (var w in Ground(20)) yield return w; Blow("still"); int id = 930001; Cuboidf Box(double r, double y1, double y2) => new((float)r, (float)y1, (float)r, (float)(1 - r), (float)y2, (float)(1 - r)); int row = 0; const string who = "game:sheep-bighorn-adult-female";
            foreach (var (name, boxes) in new (string, Cuboidf[])[] { ("a block .68 wide, 1 high", new[] { Box(.16, 0, 1) }), ("post .48 wide, 1 high", new[] { Box(.26, 0, 1) }), ("post .48 wide, .8 high", new[] { Box(.26, 0, .8) }), ("post .48 wide, .6 high", new[] { Box(.26, 0, .6) }), ("post .48 wide, .45 high", new[] { Box(.26, 0, .45) }), ("step .92 wide, .45 high", new[] { Box(.04, 0, .45) }), ("step .45 and post 1", new[] { Box(.04, 0, .45), Box(.26, 0, 1) }), ("whole block wide, .5 high", new[] { Box(0, 0, .5) }) })
                foreach (bool bridge in new[] { true, false })
                {
                    foreach (var side in new[] { "north", "east", "south", "west" }) sapi.World.GetBlock(new AssetLocation("bridgewerks:anchor-" + side)).CollisionBoxes = boxes;
                    int at = row++; for (int x = -6; x <= (bridge ? 0 : 14); x++) for (int z = -1; z <= 1; z++) Set("game:rock-granite", A(at).AddCopy(x, -1, z)); for (int x = 12; x <= 16 && bridge; x++) for (int z = -1; z <= 1; z++) Set("game:rock-granite", A(at).AddCopy(x, -1, z));
                    if (bridge) { Posts(at, 12); var p = Person("robot" + id, id++); Fill(p, Coil("flax", 30), Stack("game:plank-oak", 40)); var s = String(p, at, 12); Feed(p, A(at), s, "game:plank"); } else Set("bridgewerks:anchor-east", A(at)); yield return 3;
                    var from = A(at).ToVec3d().Add(-2.5, 0, .5); var e = Creature(who, from.AddCopy(0, .05, 0)); walkers.Add(e); var ai = e.GetBehavior<EntityBehaviorTaskAI>(); foreach (var t in ai.TaskManager.AllTasks.ToArray()) ai.TaskManager.StopTask(t.GetType()); ai.TaskManager.AllTasks.Clear(); yield return .5;
                    var trail = new List<string>(); int n = 0; bool stuck = false, done = false; if (bridge) ai.PathTraverser.NavigateTo(B(at, 12).ToVec3d().Add(2.5, 0, .5), .02f, 1.2f, () => done = true, () => stuck = true, null, true, 9999, 1);
                    for (double t = 0; t < 25 && !done && !stuck; t += .1)
                    {
                        if (bridge) ai.PathTraverser.OnGameTick(.1f); else { e.Pos.Yaw = GameMath.PIHALF; e.Controls.Forward = e.ServerControls.Forward = true; e.Controls.WalkVector.Set(.02 * GlobalConstants.OverallSpeedMultiplier, 0, 0); done = e.Pos.X > A(at).X + 2.5; if (t > 8) stuck = true; }
                        yield return .1; double x = e.Pos.X - A(at).X; if (x > -.8 && x < 1.5 && trail.Count < 16 && n++ % 2 == 0) trail.Add(FormattableString.Invariant($"{x:0.00}/{e.Pos.Y - oy:0.00}{(e.OnGround ? "" : "~")}{(e.CollidedHorizontally ? "|" : "")}"));
                    }
                    Check($"{name}, {(bridge ? "with a bridge" : "on level ground")}", done, $"{(done ? "over it" : "stuck")} at {e.Pos.X - A(at).X:0.00}, stride {e.GetBehavior<EntityBehaviorControlledPhysics>()?.StepHeight:0.00}: {string.Join(" ", trail)}"); walkers.Remove(e); e.Die(EnumDespawnReason.Removed);
                }
        }

        /// <summary>Ten bridges cut on both sides, one after the other, five in still air and five in a storm. Each has to hang down from the bank that still holds it.</summary>
        IEnumerable<double> Cuts()
        {
            foreach (var w in Ground(10)) yield return w; Blow("still"); int id = 920001; var all = new List<ISpan>(); var told = new List<string>(); int hang = 0;
            for (int i = 0; i < 10; i++) { Posts(i, 12); var p = Person("robot" + id, id++); Fill(p, Coil("flax", 30), Stack("game:plank-oak", 40)); all.Add(String(p, i, 12)); Feed(p, A(i), all[i], "game:plank"); }
            yield return 6;
            for (int i = 0; i < 10; i++)
            {
                if (i == 5) { Blow("storm"); yield return 4; }
                var s = all[i]; double wind = Wind(); atlas.PartRope(s.LeftRopeId, s.Length * .7); yield return 1.2 + .13 * i; atlas.PartRope(s.RightRopeId, s.Length * .7); yield return 7; double low = 99; for (int k = 0; k < 10; k++) { yield return .2; low = Math.Min(low, s.LeftPoints[0].Y - s.LeftPoints[^1].Y); }
                if (s.State == SpanState.HangingFromA && low > 8) hang++; told.Add(FormattableString.Invariant($"{low:0.0} in {wind:0} m/s"));
            }
            Check("ten bridges that are cut on both sides hang down", hang == 10, $"{hang} of 10; the loose end below the post: {string.Join(", ", told)}");
        }

        static string Digest(ISpan s) => s == null ? "none" : FormattableString.Invariant($"{s.Id} {s.State} {s.Length:0.00} {string.Concat(s.Planks.Select(p => p ? 1 : 0))} {s.Spec.SlatKgPerBlock:0.0} {s.LeftPoints[s.LeftPoints.Count / 2].Y:0.0} {s.Note}");

        /// <summary>Four bridges, built with the published version, on one post a bank as it allowed. Nothing in here may ask for anything that version does not have.</summary>
        IEnumerable<double> Old()
        {
            foreach (var w in Ground(6)) yield return w; Blow("still"); int id = 940001; Somebody New(params ItemStack[] what) { var p = Person("robot" + id, id++); Fill(p, what); return p; }
            Posts(0, 10, one: true); var p0 = New(Coil("flax", 30), Stack("game:plank-oak", 64), Lamp("copper", "plain")); var s0 = String(p0, 0, 10); Feed(p0, A(0), s0, "game:plank"); Hold(p0, "game:lantern"); Bay(p0, s0, 4, BridgeAct.ToggleLantern); bool lit = !p0.Bar.Any(x => DeckMaterial.IsLantern(x.Itemstack));
            Posts(1, 20, one: true); foreach (var q in new[] { A(1), B(1, 20) }) { for (int i = 1; i < 5; i++) Set("game:log-placed-oak-ud", q.AddCopy(0, i, 0)); Set("bridgewerks:saddle-east", q.AddCopy(0, 5, 0)); } var p1 = New(Coil("flax", 50), Stack("game:plank-oak", 64)); var s1 = String(p1, 1, 20); Feed(p1, A(1), s1, "game:plank");
            Posts(2, 10, one: true); var p2 = New(Coil("reed", 20)); var s2 = String(p2, 2, 10, ctrl: true);
            Posts(3, 12, one: true); var p3 = New(Coil("flax", 30), Stack("game:plank-oak", 64)); var s3 = String(p3, 3, 12); Feed(p3, A(3), s3, "game:plank"); atlas.CutSpanCable(s3.Id, true, s3.Length * .4);
            Posts(4, 12, one: true); var p4 = New(Coil("flax", 30), Stack("game:plank-oak", 64)); var s4 = String(p4, 4, 12); Feed(p4, A(4), s4, "game:plank"); atlas.CutSpanCable(s4.Id, true, s4.Length * .4);
            yield return 5; var all = new[] { s0, s1, s2, s3, s4 }; Check("the published version builds five bridges", lit && all.All(s => s != null && atlas.GetSpan(s.Id) != null), $"{string.Join(", ", all.Select(s => s == null ? "none" : $"{s.Spec.Style} {s.State} {s.Length:0.0}"))}, the lantern {(lit ? "hangs" : "does not hang")}");
            sapi.WorldManager.SaveGame.StoreData(Kept, Encoding.UTF8.GetBytes(string.Join("\n", new[] { FormattableString.Invariant($"{ox} {oy} {oz}") }.Concat(all.Select(Digest)))));
        }

        /// <summary>The bridges with towers of a world from the published version, built with it and with an Atlas Core that asks the towers already: how much rope and deck went in, and how much of their strength the towers use.</summary>
        IEnumerable<double> OldTowers()
        {
            foreach (var w in Ground(6)) yield return w; Blow("still"); int id = 960001; var lines = new List<string> { FormattableString.Invariant($"{ox} {oy} {oz}") }; var all = new List<(ISpan S, string Deck, double Rope, double Pieces)>();
            foreach (var (lane, gap, high, pillar, deck) in OfTowers)
            {
                Posts(lane, gap); if (high > 0) foreach (var q in new[] { A(lane), Two(A(lane)), B(lane, gap), Two(B(lane, gap)) }) { for (int i = 1; i < high; i++) Set(pillar, q.AddCopy(0, i, 0)); Set("bridgewerks:saddle-east", q.AddCopy(0, high, 0)); }
                var p = Person("robot" + id, id++); Fill(p, Coil("flax", 50), Coil("flax", 50), Stack(deck, 64), Stack(deck, 64), Stack(deck, 64)); var had = Has(p); var s = String(p, lane, gap); if (s != null) Feed(p, A(lane), s, deck);
                var left = Has(p); double In(string what) => had.Where(k => k.Key.Contains(what)).Sum(k => k.Value) - left.Where(k => k.Key.Contains(what)).Sum(k => k.Value); all.Add((s, deck, In("coil"), In(deck)));
            }
            yield return 9; bool Up(ISpan s, int high) => s != null && atlas.GetSpan(s.Id) is { State: SpanState.Intact } && s.Planks.All(x => x) && (high == 0 || Enumerable.Range(0, 4).All(s.TowerHolds)); double Most(ISpan s) => s?.TowerUse is { Count: > 0 } u ? u.Max() : 0;
            Check("the published version builds bridges with towers, and they stand", all.Zip(OfTowers).All(k => Up(k.First.S, k.Second.High)), $"{string.Join("; ", all.Zip(OfTowers).Select(k => FormattableString.Invariant($"{k.Second.Gap} blocks, towers of {k.Second.High} of {k.Second.Pillar}: {k.First.S?.State}, {k.First.S?.Planks.Count(x => x)} of {k.First.S?.Stations} bays of {k.First.Deck}, {100 * Most(k.First.S):0} % of the towers used, {k.First.Rope:0.0} of rope and {k.First.Pieces:0} pieces went in")))}");
            foreach (var k in all) lines.Add(k.S == null ? "none" : FormattableString.Invariant($"{k.S.Id} {k.S.Length:0.00} {k.Rope:0.00} {k.Pieces:0} {Most(k.S):0.0000}"));
            sapi.WorldManager.SaveGame.StoreData(Kept, Encoding.UTF8.GetBytes(string.Join("\n", lines)));
        }

        static readonly (int Lane, int Gap, int High, string Pillar, string Deck)[] OfTowers = { (0, 20, 4, "game:log-placed-oak-ud", "game:plank-oak"), (1, 20, 12, "game:log-placed-oak-ud", "game:plank-oak"), (2, 20, 10, "game:stonebricks-granite", "game:plank-oak"), (3, 30, 12, "game:log-placed-oak-ud", "game:stonebricks-granite"), (4, 10, 0, "nothing", "game:plank-oak") };

        /// <summary>The same world with this version and its Atlas Core. Whoever updates finds every bridge standing, its towers use no more than before, they bear people and a load, and everything comes back.</summary>
        IEnumerable<double> NewTowers()
        {
            var kept = sapi.WorldManager.SaveGame.GetData(Kept) is { } raw ? Encoding.UTF8.GetString(raw).Split('\n') : Array.Empty<string>();
            foreach (var w in Ground(6)) yield return w; if (kept.Length != OfTowers.Length + 1) { Check("the published version left its bridges with towers", false, $"{kept.Length} lines"); yield break; }
            var o = kept[0].Split(' ').Select(int.Parse).ToArray(); (ox, oy, oz) = (o[0], o[1], o[2]); Blow("still"); yield return 9; int id = 970001; double Of(string t) => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture);
            foreach (var (lane, gap, high, pillar, deck) in OfTowers)
            {
                string name = $"from 0.1.0-rc.5: {gap} blocks, {(high > 0 ? $"towers of {high} of {pillar}" : "no towers")}, deck of {deck}"; var want = kept[lane + 1].Split(' '); var s = want.Length == 5 ? atlas.GetSpan(Guid.Parse(want[0])) : null; if (s == null) { Check(name, false, $"it is gone"); continue; }
                bool Up() => s.State == SpanState.Intact && (high == 0 || Rigger.Slung(s) == (true, true)); double Most() => s.TowerUse.Count > 0 ? s.TowerUse.Max() : 0;
                bool stood = Up() && Math.Abs(s.Length - Of(want[1])) < .25 && s.Planks.All(x => x); double rest = Most(), before = Of(want[4]), kg = gap == 30 ? 300 : 800; var on = Load(s, kg); yield return 5; bool bore = Up(); double laden = Most(); Unload(on); yield return .5;
                var p = Person("robot" + id, id++); Fill(p); p.Body.Pos.SetPos(A(lane).X - 2, oy, A(lane).Z); bridges.OnAnchorDismantle(p.Player, At(A(lane))); var got = Has(p); double back = got.Where(k => k.Key.Contains("coil")).Sum(k => k.Value), pieces = got.GetValueOrDefault(deck);
                Check(name, stood && rest < before + .06 && bore && laden < 1 && atlas.GetSpan(s.Id) == null && Math.Abs(back - Of(want[2])) < .6 && Math.Abs(pieces - Of(want[3])) < .01,
                    $"{(stood ? "stands as it was" : "NOT as it was, " + s.State)}, {100 * rest:0} % of the towers used, before {100 * before:0}; with {kg:0} kg it {(bore ? "holds" : "GAVE WAY")}, {100 * laden:0} %; {want[2]} of rope and {want[3]} pieces went in, back: {Line(got)}");
            }
        }

        /// <summary>The same world with this version: the bridges are what they were, and taken down they give back what went into them.</summary>
        IEnumerable<double> Upgraded()
        {
            var kept = sapi.WorldManager.SaveGame.GetData(Kept) is { } raw ? Encoding.UTF8.GetString(raw).Split('\n') : Array.Empty<string>();
            foreach (var w in Ground(6)) yield return w; if (kept.Length < 6) { Check("the published version left its bridges", false, $"{kept.Length} lines"); yield break; }
            var o = kept[0].Split(' ').Select(int.Parse).ToArray(); (ox, oy, oz) = (o[0], o[1], o[2]); yield return 4; int id = 950001;
            // The published version wrote down the length of the deck for a suspension bridge, not that of its longer main cables. More than it wrote down cannot come back.
            foreach (var (lane, name, rope, planks) in new[] { (0, "a rope bridge with a lantern", 21.6, 1), (1, "a suspension bridge", 40.8, 1), (2, "a bridge of three ropes", 10.8, 0), (3, "a bridge cut on one side", 25.8, 1) })
            {
                var want = kept[lane + 1].Split(' ', 7); var s = atlas.GetSpan(Guid.Parse(want[0])); if (s == null) { Check("from the published version: " + name, false, $"it is gone"); continue; }
                double was = double.Parse(want[2], System.Globalization.CultureInfo.InvariantCulture); string laid = string.Concat(s.Planks.Select(x => x ? 1 : 0)); int bays = s.Planks.Count(x => x); double bears = s.State == SpanState.Intact ? Rigger.Limit(s, SpanMeta.Unpack(s.Note)) : 0;
                bool same = s.State.ToString() == want[1] && Math.Abs(s.Length - was) < .25 && laid == want[3] && (s.State != SpanState.Intact || bears > 50);
                // Nobody lowers a bridge that hangs already: it stays where it was tied, at the top of its posts
                double knot = new[] { s.ALeft, s.ARight, s.BLeft, s.BRight }.Where(e => e?.Cell != null).Select(e => Math.Abs(e.At.Y - e.Cell.Y - .78)).DefaultIfEmpty(9).Max(); same &= knot < .01;
                var p = Person("robot" + id, id++); Fill(p); p.Body.Pos.SetPos(A(lane).X - 2, oy, A(lane).Z); bridges.OnAnchorDismantle(p.Player, At(A(lane))); var got = Has(p); double back = got.Where(k => k.Key.Contains("coil")).Sum(k => k.Value); int per = SpanMeta.Unpack(s.Note).ItemsPerSlat;
                bool all = atlas.GetSpan(s.Id) == null && Math.Abs(back - rope) < .6 && got.GetValueOrDefault("game:plank-oak") == planks * bays * per && (lane != 0 || p.Bar.Count(x => DeckMaterial.IsLantern(x.Itemstack)) == 1);
                Check("from the published version: " + name, same && all, $"was {want[1]} {was:0.0} {want[3]}, is {s.State} {s.Length:0.0} {laid}, tied {(knot < .01 ? "as high as before" : $"{knot:0.00} higher or lower than before")}, bears {bears:0} kg; {rope:0.0} blocks of rope and {planks * bays * per} planks went in, back: {Line(got)}");
            }
            { // Taken down and strung again between four posts, it begins just above the ground
              Post(Two(A(0))); Post(Two(B(0, 10))); var p = Person("robot" + id, id++); Fill(p, Coil("flax", 30)); var s = String(p, 0, 10); double at = s == null ? 99 : s.LeftPoints[0].Y + .06 - oy; Check("a bridge of an old world hangs low once it is strung again", s is { State: SpanState.Intact } && Math.Abs(at - .74) < .05, $"{(s == null ? "no bridge, told: " + p.Last : FormattableString.Invariant($"its deck begins {at:0.00} above the ground, expected .74 a block behind the edge, before .84"))}"); if (s != null) bridges.OnAnchorDismantle(p.Player, At(A(0))); }
            { // One of them has lost a rope and hangs from one post on each bank. A new rope goes in its place all the same
              var s = atlas.GetSpan(Guid.Parse(kept[5].Split(' ', 7)[0])); if (s == null) { Check("from the published version: a bridge on single posts that lost a rope gets a new one", false, $"it is gone"); yield break; } var p = Person("robot" + id, id++); Fill(p, Coil("flax", 14)); var hurt = s.State; Coils(p, A(4)); Coils(p, B(4, 12)); string told = p.Last; var now = s.State; yield return 4; bool holds = s.State == SpanState.Intact; int planks = s.Planks.Count(x => x) * SpanMeta.Unpack(s.Note).ItemsPerSlat;
              bridges.OnAnchorDismantle(p.Player, At(A(4))); var got = Has(p); double back = got.Where(k => k.Key.Contains("coil")).Sum(k => k.Value);
              Check("from the published version: a bridge on single posts that lost a rope gets a new one", hurt is SpanState.LeftCut or SpanState.RightCut && now == SpanState.Intact && holds && Math.Abs(back - 39.8) < .6 && got.GetValueOrDefault("game:plank-oak") == planks, $"{hurt}, then {now}, told: {told}; 25.8 blocks of rope in the bridge and 14 in the bag, taken down {back:0.0}; back: {Line(got)}"); }
        }

        IEnumerable<double> Again()
        {
            var kept = sapi.WorldManager.SaveGame.GetData(Kept) is { } raw ? Encoding.UTF8.GetString(raw).Split('\n') : Array.Empty<string>();
            foreach (var w in Ground(40)) yield return w; if (kept.Length < 4) { Check("the first run left its bridges", false, $"{kept.Length} lines"); yield break; }
            var o = kept[0].Split(' ').Select(int.Parse).ToArray(); (ox, oy, oz) = (o[0], o[1], o[2]); yield return 3;
            foreach (var (name, line) in new[] { ("a deck of two kinds with a hole, let down", kept[1]), ("a bridge cut on one side", kept[2]), ("the one of thirty blocks", kept[3]) })
            {
                var want = line.Split(' ', 7); var s = atlas.GetSpan(Guid.Parse(want[0])); var have = Digest(s).Split(' ', 7); bool same = s != null && Enumerable.Range(0, 5).All(i => want[i] == have[i]) && want[6] == have[6] && Math.Abs(double.Parse(want[5], System.Globalization.CultureInfo.InvariantCulture) - double.Parse(have[5], System.Globalization.CultureInfo.InvariantCulture)) < .25;
                Check($"after a restart: {name}", same, $"before {line[37..Math.Min(line.Length, 100)]}; after {(s == null ? "gone" : Digest(s)[37..Math.Min(Digest(s).Length, 100)])}");
            }
            int id = 910001; var p = Person("robot" + id, id); Fill(p, Coil("flax", 15)); var s22 = String(p, 22, 12);
            Check("a first cable from before the restart still gets its second one", s22 is { State: SpanState.Intact } && atlas.Ropes.Count(r => A(22).Equals(r.A.Cell) || Two(A(22)).Equals(r.A.Cell)) == 2, $"{(s22 == null ? "no bridge" : s22.State.ToString())}, {atlas.Ropes.Count(r => A(22).Equals(r.A.Cell) || Two(A(22)).Equals(r.A.Cell))} ropes at the two posts, told: {p.Last}");
            var s21 = SpanAt(A(21)); if (s21 != null) { Fill(p); bridges.OnAnchorDismantle(p.Player, At(A(21))); Check("and the deck of two kinds comes back as two kinds", Has(p).GetValueOrDefault("game:plank-oak") == 10 && Has(p).GetValueOrDefault("game:firewood") >= 2, $"{Line(Has(p))}"); }
        }

        /// <summary>Everything a bridge is built from can be made in survival, out of things that exist.</summary>
        void Recipes()
        {
            var mine = sapi.World.Blocks.Where(b => b?.Code?.Domain == "bridgewerks" && !Drawn.Any(d => b.FirstCodePart() == d.Key && b.Variant["part"] != d.Value[0].Part)).ToList(); var made = sapi.World.GridRecipes.Where(r => r.Output?.Code?.Domain == "bridgewerks").ToList(); string Kind(AssetLocation c) { string p = c.Path; foreach (var d in new[] { "-north", "-east", "-south", "-west", "-ns", "-we" }) if (p.EndsWith(d)) p = p[..^d.Length]; return p; }
            var kinds = mine.Select(b => Kind(b.Code)).Distinct().ToList(); var without = kinds.Where(k => !made.Any(r => Kind(r.Output.Code) == k)).ToList();
            var odd = new List<string>(); foreach (var r in made) foreach (var g in r.ResolvedIngredients ?? Array.Empty<CraftingRecipeIngredient>()) if (g?.Code != null && !(g.Type == EnumItemClass.Item ? sapi.World.Items.Any(i => i?.Code != null && WildcardUtil.Match(g.Code, i.Code)) : sapi.World.Blocks.Any(b => b?.Code != null && WildcardUtil.Match(g.Code, b.Code)))) odd.Add($"{r.Output.Code.Path} needs {g.Code}");
            Check("every block has a recipe of things that exist", kinds.Count > 0 && without.Count == 0 && odd.Count == 0, $"{kinds.Count} kinds, {made.Count} recipes; without one: {string.Join(" ", without)}; missing: {string.Join("; ", odd.Distinct().Take(6))}");
            string page = Lang.GetL("en", "bridgewerks:handbook-text"); var links = System.Text.RegularExpressions.Regex.Matches(page, "handbook://block-([^\"]+)").Select(m => m.Groups[1].Value).ToList(); var nowhere = links.Where(l => sapi.World.GetBlock(new AssetLocation(l)) == null).ToList();
            Check("the handbook page is there, and its links lead somewhere", page.Length > 200 && nowhere.Count == 0, $"{page.Length} letters, {links.Count} links, wrong: {string.Join(" ", nowhere)}");
        }
    }
}
