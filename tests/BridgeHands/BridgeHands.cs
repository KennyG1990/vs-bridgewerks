using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using AtlasCore.Api;
using BridgeWerks;
using BlockAnchor = BridgeWerks.BlockAnchor;
using HarmonyLib;
using RopeWerks;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace BridgeHands
{
    /// <summary>The server's side of the same game: the canyon, the animals and what the player is given. It never strings, decks, cuts or moves anything.</summary>
    public sealed class Yard : ModSystem
    {
        public static ICoreServerAPI Sapi;
        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;
        public override double ExecuteOrder() => 0;
        public override void StartServerSide(ICoreServerAPI api) => Sapi = api;
        public override void Dispose() => Sapi = null;
        public static int Id(string code) => Sapi.World.GetBlock(new AssetLocation(code))?.Id ?? throw new Exception("no block " + code);
        public static IServerPlayer Player => (IServerPlayer)Sapi.World.AllOnlinePlayers[0];
        public static IAtlasPhysicsApi Known => Sapi.ObjectCache["atlasphysics.api"] as IAtlasPhysicsApi;

        /// <summary>A plateau with a canyon through it. At the back the banks are joined, so that a person can walk round.</summary>
        public static void Canyon(int x0, int z0, int gap, int ground, int top)
        {
            var ba = Sapi.World.BulkBlockAccessor; int rock = Id("game:rock-granite"), soil = Id("game:soil-medium-normal");
            for (int x = x0 - 9; x <= x0 + gap + 9; x++) for (int z = z0 - 11; z <= z0 + 7; z++)
            {
                bool open = x > x0 && x < x0 + gap && z > z0 - 7;
                for (int y = ground; y <= top + 9; y++) ba.SetBlock(y > top || (open && y > ground) ? 0 : y == top ? soil : rock, new BlockPos(x, y, z, 0));
            }
            ba.Commit();
        }
        public static EntityAgent Animal(string code, Vec3d at, int generation)
        {
            var type = Sapi.World.GetEntityType(new AssetLocation(code)) ?? throw new Exception("no creature " + code); var e = (EntityAgent)Sapi.World.ClassRegistry.CreateEntity(type);
            e.Pos.SetPos(at); e.PositionBeforeFalling.Set(at); e.WatchedAttributes.SetInt("generation", generation); Sapi.World.SpawnEntity(e); return e;
        }
        /// <summary>The hotbar from slot 1 on, and nothing else in the bags. "off:" goes into the other hand. A coil is written with its length, "ropewerks:coil-reed*10".</summary>
        public static void Give(params (string Code, int Count)[] what)
        {
            var inv = Player.InventoryManager; var bar = inv.GetHotbarInventory(); foreach (var s in inv.GetOwnInventory(GlobalConstants.backpackInvClassName)) { s.Itemstack = null; s.MarkDirty(); } inv.OffhandHotbarSlot.Itemstack = null; inv.OffhandHotbarSlot.MarkDirty(); int i = 0; for (int k = 0; k < 10; k++) { bar[k].Itemstack = null; bar[k].MarkDirty(); }
            foreach (var (c, n) in what)
            {
                if (c == null) { i++; continue; } bool off = c.StartsWith("off:"); string code = off ? c[4..] : c; double len = 0; if (code.Contains('*')) { len = double.Parse(code[(code.IndexOf('*') + 1)..], System.Globalization.CultureInfo.InvariantCulture); code = code[..code.IndexOf('*')]; }
                var at = new AssetLocation(code); var item = Sapi.World.GetItem(at); var stack = item is ItemCoil coil && len > 0 ? coil.Roll(len) : item != null ? new ItemStack(item, n) : new ItemStack(Sapi.World.GetBlock(at) ?? throw new Exception("nothing called " + code), n);
                var slot = off ? inv.OffhandHotbarSlot : bar[i++]; slot.Itemstack = stack; slot.MarkDirty();
            }
        }
    }

    /// <summary>Plays like a person: looks around and presses the same keys and mouse buttons, through the game's own input handlers.</summary>
    public sealed class Hands : ModSystem
    {
        ICoreClientAPI capi; object game; MethodInfo down, up, mouse; Harmony harmony; static Hands me; IEnumerator<double> run; double wait; readonly HashSet<string> held = new(); readonly List<string> told = new();
        IAtlasPhysicsApi Seen => capi.ObjectCache["atlasphysics.api"] as IAtlasPhysicsApi; EntityPlayer Me => capi.World.Player.Entity; ItemSlot Hand => capi.World.Player.InventoryManager.ActiveHotbarSlot;
        public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;
        public override double ExecuteOrder() => 1;
        void Log(FormattableString s) => capi.Logger.Notification("[hands] " + FormattableString.Invariant(s).Replace("\n", " / "));
        void Check(string name, bool ok, FormattableString what) => capi.Logger.Notification($"[hands] {(ok ? "PASS" : "FAIL")} {name}: " + FormattableString.Invariant(what).Replace("\n", " / "));

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api; me = this; game = api.World; var t = game.GetType(); down = t.GetMethod("OnKeyDown", new[] { typeof(KeyEvent) }); up = t.GetMethod("OnKeyUp", new[] { typeof(KeyEvent) }); mouse = t.GetMethod("UpdateMouseButtonState", new[] { typeof(EnumMouseButton), typeof(bool) });
            api.Event.RegisterGameTickListener(dt =>
            {
                if (run != null) Centre(); if (run == null || (wait -= dt) > 0) return;
                try { if (run.MoveNext()) wait = run.Current; else { run = null; Log($"DONE"); } } catch (Exception e) { capi.Logger.Notification("[hands] FAIL exception " + e); run = null; LetGo(); Log($"DONE"); }
            }, 10);
            api.Event.InGameError += (_, code, text) => { if (run != null) { told.Add(text ?? code); Log($"the game says: {text ?? code}"); } };
            api.Event.ChatMessage += (_, text, _, _) => { if (run != null && !text.StartsWith("[hands]")) { told.Add(text); Log($"the chat says: {text}"); } };
            api.Event.RegisterRenderer(frames, EnumRenderStage.Before, "bridgehands-frames");
            // A window without a screen never holds the mouse. For the player's hands it has to look as if it did.
            harmony = new Harmony("bridgehands"); var clicks = AccessTools.TypeByName("Vintagestory.Client.NoObf.SystemMouseInWorldInteractions"); foreach (var name in new[] { "OnFinalizeFrame", "OnGameTick" }) harmony.Patch(AccessTools.Method(clicks, name), prefix: new HarmonyMethod(typeof(Hands), nameof(ClicksReachTheWorld)));
            harmony.Patch(AccessTools.Method("Vintagestory.Client.NoObf.SystemPlayerControl:SendServerPackets"), prefix: new HarmonyMethod(typeof(Hands), nameof(KeysReachThePlayer))); harmony.Patch(AccessTools.PropertyGetter(capi.Input.GetType(), "MouseGrabbed"), postfix: new HarmonyMethod(typeof(Hands), nameof(HoldsTheMouse)));
            api.ChatCommands.Create("hands").WithArgs(api.ChatCommands.Parsers.Word("part")).HandleWith(a =>
            {
                capi.Settings.Bool["immersiveMouseMode"] = true; capi.Input.MouseWorldInteractAnyway = true; told.Clear(); LetGo();
                run = ((string)a[0] switch { "make" => Make(), "ten" => Ten(), "thirty" => Thirty(), "lead" => Lead(), "snap" => Snap(), "cut" => Cut(), "mend" => Mend(), "gives" => Gives(), "pairs" => Pairs(), "edge" => Behind(), "chain" => ChainCut(), "after" => After(), "hangs" => Hangs(), "down" => Down(), "towers" => Towers(), "light" => Light(), "across" => Across(), var x => throw new Exception("no part called " + x) }).GetEnumerator(); wait = 0; return TextCommandResult.Success();
            });
        }
        public override void Dispose() { harmony?.UnpatchAll("bridgehands"); me = null; }
        static void HoldsTheMouse(ref bool __result) { if (me?.run != null && !me.window) __result = true; }
        static void ClicksReachTheWorld() { if (me?.run == null || me.window) return; me.Centre(); me.capi.Input.MouseWorldInteractAnyway = true; }
        /// <summary>Jumping, sneaking and sprinting only count while the game holds the mouse. Set them just before they are sent, so that the server hears the same.</summary>
        static void KeysReachThePlayer(EntityControls now) { if (me?.run == null || me.Me.MountedOn != null) return; now.Jump = me.held.Contains("jump") && me.Me.PrevFrameCanStandUp; now.Sneak = me.held.Contains("sneak"); now.Sprint = me.held.Contains("sprint"); }
        bool window;
        /// <summary>Hands off everything: no key is held and the inventory is shut. So a part that breaks off does not spoil the ones after it.</summary>
        void LetGo()
        {
            window = false; frames.Each = null; foreach (string k in held.ToArray()) Key(k, false); mouse.Invoke(game, new object[] { EnumMouseButton.Right, false });
            foreach (var g in capi.Gui.OpenedGuis.ToArray()) if (g.GetType().Name == "GuiDialogInventory") g.TryClose();
        }
        void Centre()
        {
            if (window) return;
            foreach (var (name, v) in new[] { ("MouseCurrentX", capi.Render.FrameWidth / 2), ("MouseCurrentY", capi.Render.FrameHeight / 2) })
            { var t = game.GetType(); var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic; if (t.GetField(name, flags) is { } f) f.SetValue(game, v); else t.GetProperty(name, flags)?.SetValue(game, v); }
        }

        // ------------------------------------------------------------ eyes, hands and feet

        void Key(string hotkey, bool press) { if (press == held.Contains(hotkey)) return; if (press) held.Add(hotkey); else held.Remove(hotkey); (press ? down : up).Invoke(game, new object[] { new KeyEvent { KeyCode = capi.Input.GetHotKeyByCode(hotkey).CurrentMapping.KeyCode } }); }
        void Look(Vec3d at)
        {
            var eye = Me.Pos.XYZ.Add(0, Me.LocalEyePos.Y, 0); double dx = at.X - eye.X, dy = at.Y - eye.Y, dz = at.Z - eye.Z; float yaw = (float)Math.Atan2(dx, dz), pitch = (float)(Math.PI - Math.Atan2(dy, Math.Sqrt(dx * dx + dz * dz)));
            Me.Pos.Yaw = yaw; Me.Pos.Pitch = pitch; capi.Input.MouseYaw = yaw; capi.Input.MousePitch = pitch;
        }
        IEnumerable<double> Press(double hold) { mouse.Invoke(game, new object[] { EnumMouseButton.Right, true }); yield return hold; mouse.Invoke(game, new object[] { EnumMouseButton.Right, false }); yield return .35; }
        /// <summary>A click with a key held down. The key goes down first and comes up last, as fingers do it.</summary>
        IEnumerable<double> Click(string with = null) { if (with != null) { Key(with, true); yield return .15; } foreach (var w in Press(.1)) yield return w; if (with != null) { Key(with, false); yield return .1; } }
        IEnumerable<double> Take(int slot) { capi.World.Player.InventoryManager.ActiveHotbarSlotNumber = slot; yield return .3; }
        IEnumerable<double> Go(Vec3d to, bool sprint = false, double near = .3, double most = 20, bool dodge = true)
        {
            Key("sprint", sprint); var was = Me.Pos.XYZ; bool left = true; double since = 0; var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < most)
            {
                double dx = to.X - Me.Pos.X, dz = to.Z - Me.Pos.Z; if (Math.Sqrt(dx * dx + dz * dz) < near) break;
                // Down in the canyon nothing that follows can tell anything. No bridge sags that deep.
                if (Me.Pos.Y < top - 7) throw new Exception($"the player fell into the canyon at {Me.Pos.X - x0:0.0} / {Me.Pos.Z - z0:0.0}, on the way to {to.X - x0:0.0} / {to.Z - z0:0.0}");
                // against something: a step aside, now to one side and now to the other
                if (clock.Elapsed.TotalSeconds - since > 1.2) { since = clock.Elapsed.TotalSeconds; if (dodge && was.DistanceTo(Me.Pos.XYZ) < .25) { stuck++; Log($"  held at {Me.Pos.X - x0:0.00} along, {Me.Pos.Z - z0:0.00} across, {Me.Pos.Y - top - 1:0.00} high, on the way to {to.X - x0:0.0} / {to.Z - z0:0.00}"); string side = left ? "walkleft" : "walkright"; left = !left; Key(side, true); yield return .35; Key(side, false); } was = Me.Pos.XYZ; }
                Look(new Vec3d(to.X, Me.Pos.Y + Me.LocalEyePos.Y - .3, to.Z)); Key("walkforward", true); yield return .02;
            }
            Key("walkforward", false); Key("sprint", false); yield return .25;
        }
        int stuck;
        IEnumerable<double> Way(params Vec3d[] by) { foreach (var p in by) foreach (var w in Go(p)) yield return w; }
        IEnumerable<double> Shot(string n, bool text = false) { var f = game.GetType().GetField("ShouldRender2DOverlays"); f.SetValue(game, text); yield return .3; Log($"SHOT {n}"); yield return 1.2; f.SetValue(game, true); }
        IEnumerable<double> Server(Action what) { bool done = false; Exception why = null; Yard.Sapi.Event.EnqueueMainThreadTask(() => { try { what(); } catch (Exception e) { why = e; } done = true; }, "bridgehands"); while (!done) yield return .05; if (why != null) throw why; }
        IEnumerable<double> Give(params (string, int)[] what) { foreach (var w in Server(() => Yard.Give(what))) yield return w; yield return .7; }
        void Tidy() { capi.Settings.Int["viewDistance"] = 160; foreach (var g in capi.Gui.OpenedGuis.ToArray()) if (g.GetType().Name is var gn && new[] { "Chat", "Map", "Tutorial", "Help", "Discovery", "FirstLaunch" }.Any(gn.Contains)) g.TryClose(); }
        string Hint => string.Join(" | ", capi.Gui.OpenedGuis.Where(g => g.GetType().Name is "BridgeHint" or "RopeHint").Select(g => AccessTools.Property(g.GetType(), "Shown").GetValue(g)));
        string Aim => capi.World.Player.CurrentBlockSelection?.Block?.Code?.ToString() ?? "nothing";
        float Health() => Me.WatchedAttributes.GetTreeAttribute("health")?.GetFloat("currenthealth") ?? 0;
        string Post(BlockPos p) { var sb = new StringBuilder(); capi.World.BlockAccessor.GetBlockEntity(p)?.GetBlockInfo(capi.World.Player, sb); return string.Join(" / ", sb.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); }
        double Rope => capi.World.Player.InventoryManager.GetHotbarInventory().Concat(capi.World.Player.InventoryManager.GetOwnInventory(GlobalConstants.backpackInvClassName)).Where(s => s.Itemstack?.Collectible is ItemCoil).Sum(s => ItemCoil.LengthOf(s.Itemstack));
        int Count(string start) => capi.World.Player.InventoryManager.GetHotbarInventory().Concat(capi.World.Player.InventoryManager.GetOwnInventory(GlobalConstants.backpackInvClassName)).Where(s => s.Itemstack?.Collectible.Code.ToString().StartsWith(start) == true).Sum(s => s.StackSize);

        // ------------------------------------------------------------ the canyons, always at the same places, so that they are found again after loading

        int x0, z0, top, gap, rim;
        /// <summary>Where one looks at a post.</summary>
        Vec3d Head(BlockPos p) => new(p.X + .5, p.Y + .6, p.Z + .5);
        // two posts on each bank, one block to each side of the line that is walked
        BlockPos West => new(x0, top + 1, z0 - 1, 0); BlockPos East => new(x0 + gap, top + 1, z0 - 1, 0); static BlockPos Two(BlockPos post) => post.AddCopy(0, 0, 2);
        Vec3d P(double x, double z, double up = 1) => new(x0 + x, top + up, z0 + z);
        ISpan Bridge => BridgeSystem.FindSpansAt(Seen, West).FirstOrDefault();
        /// <summary>Round the back of the canyon, from one bank to the other.</summary>
        IEnumerable<double> Round(bool east) => east ? Way(P(-2, -4), P(-2, -9), P(gap + 3, -9), P(gap + 3, -4), P(gap + 2.2, .5)) : Way(P(gap + 3, -4), P(gap + 3, -9), P(-2, -9), P(-2, -4), P(-1.2, .5));

        /// <summary>To the canyon of this part. With "dig" it is made first, and the player stands on its west bank.</summary>
        IEnumerable<double> Site(int row, int wide, bool dig = true)
        {
            Tidy(); rim = 0; var sp = Yard.Sapi.World.DefaultSpawnPosition.XYZInt; (x0, z0, gap) = (sp.X + 16, sp.Z + row * 24, wide); bool there = false;
            foreach (var w in Server(() => Yard.Sapi.WorldManager.LoadChunkColumnPriority((x0 - 40) >> 5, (z0 - 40) >> 5, (x0 + wide + 40) >> 5, (z0 + 40) >> 5, new ChunkLoadOptions { KeepLoaded = true, OnLoaded = () => there = true }))) yield return w; for (int i = 0; i < 300 && !there; i++) yield return .1;
            foreach (var w in Server(() =>
            {
                int ground = Yard.Sapi.World.BlockAccessor.GetTerrainMapheightAt(new BlockPos(x0 - 20, 0, z0, 0)); top = ground + 12; if (dig) Yard.Canyon(x0, z0, wide, ground, top);
                var c = Yard.Sapi.World.Calendar; c.Add((float)GameMath.Mod(11 - c.HourOfDay, c.HoursPerDay));
            })) yield return w;
            // Nobody is put on ground that their game has not received yet: they would fall through it.
            bool Stands() => Math.Abs(Me.Pos.X - x0 + 1.7) < 1 && Math.Abs(Me.Pos.Z - z0 - .5) < 1 && Math.Abs(Me.Pos.Y - top - 1) < .3 && Me.OnGround; bool Ground() { foreach (int x in new[] { -3, -2, -1, 0, wide, wide + 2 }) if (capi.World.BlockAccessor.GetBlock(new BlockPos(x0 + x, top, z0, 0)).Id == 0) return false; return true; }
            for (int turn = 0; turn < 6 && !Stands(); turn++)
            {
                // First high above the place, held in the air, until the ground is there.
                foreach (var w in Server(() => Yard.Player.Entity.TeleportToDouble(x0 - 1.7, top + (Ground() ? 1.1 : 3), z0 + .5))) yield return w;
                for (int i = 0; i < 300 && !Ground(); i++) { Me.Pos.Motion.Set(0, 0, 0); Me.Pos.SetPos(x0 - 1.7, top + 3, z0 + .5); yield return .05; }
                for (int i = 0; i < 50 && !Stands(); i++) yield return .1; if (!Stands()) Log($"  not on the bank yet: {Me.Pos.X - x0:0.0} along, {Me.Pos.Z - z0:0.0} across, {Me.Pos.Y - top - 1:0.0} high, the ground is {(Ground() ? "there" : "not there")}");
            }
            if (!Stands()) throw new Exception("the player does not get onto the bank"); foreach (var w in Server(() => Yard.Player.Entity.GetBehavior<EntityBehaviorHealth>().Health = 15)) yield return w; yield return .8; if (!Stands()) throw new Exception($"the player does not stay on the bank: {Me.Pos.X - x0:0.0} along, {Me.Pos.Z - z0:0.0} across, {Me.Pos.Y - top - 1:0.0} high");
        }

        /// <summary>A post at the edge of the bank, set with a click on the ground.</summary>
        IEnumerable<double> SetPost(BlockPos at, int slot)
        {
            foreach (var w in Take(slot)) yield return w; for (int k = 0; k < 4 && capi.World.BlockAccessor.GetBlock(at) is not BlockAnchor; k++) { Look(new Vec3d(at.X + .5, at.Y - .02, at.Z + .5)); yield return .25; foreach (var w in Click()) yield return w; }
            Check("a click sets the post", capi.World.BlockAccessor.GetBlock(at) is BlockAnchor, $"{capi.World.BlockAccessor.GetBlock(at).Code}, looking at {Aim}");
        }
        IEnumerable<double> OnPost(BlockPos at, string with = null) { Look(Head(at)); yield return .25; if (Aim != capi.World.BlockAccessor.GetBlock(at).Code.ToString()) Log($"  not looking at the post but at {Aim}"); foreach (var w in Click(with)) yield return w; yield return .3; }

        /// <summary>Posts on both banks and the coil from one to the other, with a walk round the canyon in between.
        /// With "single" each bank has one post at first, and the second one comes after the game has said that it is missing.</summary>
        IEnumerable<double> StringIt(int posts, int coil, string shot = null, string with = null, bool single = false)
        {
            foreach (var w in SetPost(West, posts)) yield return w; if (!single) foreach (var w in SetPost(Two(West), posts)) yield return w; foreach (var w in Take(coil)) yield return w; foreach (var w in OnPost(West)) yield return w; string start = Hint;
            if (single)
            {
                yield return .4; Check("at a bank with one post it says that a deck needs two", told.LastOrDefault() == Lang.Get("bridgewerks:start-string-one"), $"told: {told.LastOrDefault()}; the hint: {Hint}"); foreach (var w in Shot(shot + "-one-post", true)) yield return w;
                foreach (var w in SetPost(Two(West), posts)) yield return w; foreach (var w in Take(coil)) yield return w; yield return .3; Check("the rope stays begun while the second post is set", Hint.Contains("One cable takes"), $"{(Hint == "" ? "no hint" : Hint)}");
            }
            foreach (var w in Round(true)) yield return w; Look(P(1, .5, 1.2)); yield return .3; Log($"on the way over it says: {Hint} (at first: {start})"); if (shot != null) foreach (var w in Shot(shot + "-line", true)) yield return w;
            // the other post is set while the line is held. A player puts the rope away for that, or not?
            foreach (var w in SetPost(East, posts)) yield return w;
            if (single)
            {
                foreach (var w in Take(coil)) yield return w; double had = Rope; Look(Head(East)); yield return .7; string hint = Hint; foreach (var w in OnPost(East)) yield return w; yield return .4;
                Check("with one post on the other bank nothing hangs and no rope is gone", Bridge == null && Math.Abs(Rope - had) < .01 && told.LastOrDefault() == Lang.Get("bridgewerks:second-post-here"), $"{(Bridge == null ? "no bridge" : "a bridge")}, {had - Rope:0.0} blocks of rope used, told: {told.LastOrDefault()}; the hint before: {hint}"); foreach (var w in Shot(shot + "-one-post-there", true)) yield return w;
            }
            foreach (var w in SetPost(Two(East), posts)) yield return w; foreach (var w in Take(coil)) yield return w; bool kept = Hint.Contains("One cable takes"); Log($"with the coil back in the hand: {(Hint == "" ? "nothing" : Hint)}");
            if (!kept) { Log($"  the line was lost while the post was set, so it is begun again from this side"); foreach (var w in OnPost(East)) yield return w; foreach (var w in Round(false)) yield return w; foreach (var w in OnPost(West, with)) yield return w; }
            else foreach (var w in OnPost(East, with)) yield return w;
            for (int i = 0; i < 30 && Bridge == null; i++) yield return .1;
        }

        IEnumerable<double> FeedAll(BlockPos post, int slot, int most = 60) { foreach (var w in Take(slot)) yield return w; for (int k = 0; k < most && Bridge is { State: SpanState.Intact } b && b.Planks.Contains(false) && !Hand.Empty; k++) { Look(Head(post)); if (k == 0) yield return .3; foreach (var w in Press(.05)) yield return w; } }

        sealed class Trip { public double Time, Lowest = 99, Rough, Fastest, Strain, Off, Step; public bool Over; public int Stuck, Air, Pictures; public float Hurt; }
        readonly Trip trip = new();
        /// <summary>From one bank to the other over the bridge, looking at every picture on the way: how high above the planks the feet are, and how evenly the eye moves.
        /// Straight through between the posts, on foot. Only who stands on the ground again behind the bridge is over.</summary>
        IEnumerable<double> Over(bool east, bool sprint, Trip t, System.Func<double, IEnumerable<double>> half = null, double z = .5, double end = 0)
        {
            double a = east ? -1.4 : gap + 2.4, b = east ? gap + 3.4 : -2.4, s = east ? 1 : -1; (t.Time, t.Lowest, t.Rough, t.Fastest, t.Strain, t.Off, t.Step, t.Over, t.Stuck, t.Air, t.Pictures) = (0, 99, 0, 0, 0, 0, 0, false, 0, 0, 0); float hp = Health(); stuck = 0;
            double first = east ? .5 : gap + .5; foreach (var w in Go(P(a, z))) yield return w; double was = Me.Pos.Y, wasV = 0; long at = capi.World.ElapsedMilliseconds; var clock = Stopwatch.StartNew(); double lastX = Me.Pos.X;
            frames.Each = dt =>
            {
                var br = Bridge; if (br == null || dt <= 0) return; double v = (Me.Pos.Y - was) / dt; double x = Me.Pos.X - x0 - .5; if (x > -1.5 && x <= 1 + rim || x >= gap - 1 - rim && x < gap + 1.5) t.Step = Math.Max(t.Step, Me.Pos.Y - was); if (x > 1 && x < gap - 1) { t.Pictures++; t.Lowest = Math.Min(t.Lowest, Me.Pos.Y - top - 1); if (!Me.OnGround) t.Air++; t.Rough = Math.Max(t.Rough, Math.Abs(v - wasV)); t.Fastest = Math.Max(t.Fastest, Math.Abs(Me.Pos.X - lastX) / dt); if (br.SampleSurface(x / gap, 0, out var deck, out _, out _)) { double off = Math.Abs(Me.Pos.Y - deck.Y); if (off > 1.6 && t.Off <= 1.6) Log($"  off the deck at {x + .5:0.0} along and {Me.Pos.Z - z0:0.00} across, the planks are {off:0.0} away, {(Me.OnGround ? "on the ground" : "in the air")}, {100 * br.Strain:0} % used"); t.Off = Math.Max(t.Off, off); } } t.Strain = Math.Max(t.Strain, br.Strain); (was, wasV, lastX) = (Me.Pos.Y, v, Me.Pos.X);
            };
            foreach (var w in Go(P(first + s * 1.7, z), sprint)) yield return w; double up = Me.Pos.Y - top - 1;
            foreach (var w in Go(P(gap / 2.0 + .5, z), sprint, 1)) yield return w; if (half != null) foreach (var w in half(s)) yield return w;
            foreach (var w in Go(P(b, z), sprint)) yield return w; for (int i = 0; i < 20 && !Me.OnGround; i++) yield return .05; frames.Each = null; Log($"  {up:0.00} high just behind the first posts, {Me.Pos.Y - top - 1:0.00} on the other bank");
            t.Time = clock.Elapsed.TotalSeconds; t.Over = (Me.Pos.X - x0 - gap / 2.0) * s > gap / 2.0 && Math.Abs(Me.Pos.Y - top - 1 - end) < .2; t.Stuck = stuck; t.Hurt = hp - Health();
        }
        /// <summary>From the ground onto the deck and back is no more than a low step, and nobody is lifted higher at once.</summary>
        static bool Low(Trip t) => t.Step < .45;
        string Told(Trip t) => FormattableString.Invariant($"{t.Time:0.0} s, {t.Step:0.00} up at once at the banks, down to {t.Lowest:0.00}, {t.Off:0.00} at most off the planks, in the air in {t.Air} of {t.Pictures} pictures, unevenness {t.Rough:0.0}, stuck {t.Stuck} times, hurt {t.Hurt:0.0}, {100 * t.Strain:0} % used");

        // ------------------------------------------------------------ the parts

        GuiElementItemSlotGridBase Grid(IInventory of, int slot) => capi.Gui.OpenedGuis.SelectMany(g => g.Composers.Values).SelectMany(c => ((IDictionary<string, GuiElement>)AccessTools.Field(typeof(GuiComposer), "interactiveElements").GetValue(c)).Values).OfType<GuiElementItemSlotGridBase>().FirstOrDefault(g => AccessTools.Field(typeof(GuiElementItemSlotGridBase), "inventory").GetValue(g) == of && g.availableSlots.ContainsKey(slot));
        IEnumerable<double> Slot(IInventory of, int slot, bool one = false, int times = 1) { for (int i = 0; i < times; i++) { var g = Grid(of, slot) ?? throw new Exception($"slot {slot} of {of.ClassName} is not on the screen"); g.SlotClick(capi, slot, one ? EnumMouseButton.Right : EnumMouseButton.Left, false, false, false); yield return .06; } foreach (var w in Agreed()) yield return w; }

        /// <summary>Waits until the server has the same in the hotbar, in the table and at the mouse as the screen shows. On a busy computer it falls behind the clicks, and then the next one meets something else.</summary>
        IEnumerable<double> Agreed()
        {
            static string In(ItemSlot s) => s?.Itemstack is { } i ? $"{i.StackSize} {i.Collectible.Code.Path}" : "-";
            static string All(IPlayerInventoryManager m) => string.Join(", ", Enumerable.Range(0, 10).Select(i => In(m.GetHotbarInventory()[i]))) + " | " + string.Join(", ", Enumerable.Range(0, 10).Select(i => In(m.GetOwnInventory("craftinggrid")[i]))) + " | " + In(m.MouseItemSlot);
            var (mine, theirs) = (capi.World.Player.InventoryManager, Yard.Player.InventoryManager); int same = 0; for (int i = 0; i < 100 && same < 2; i++) { same = All(mine) == All(theirs) ? same + 1 : 0; yield return .04; }
            if (same < 2) Log($"  the screen shows {All(mine)}, and the server has {All(theirs)}");
        }

        /// <summary>From what grows and what is felled to a bridge in the bag, in the crafting grid.</summary>
        IEnumerable<double> Make()
        {
            foreach (var w in Site(14, 10)) yield return w; var inv = capi.World.Player.InventoryManager; var bar = inv.GetHotbarInventory(); var table = inv.GetOwnInventory("craftinggrid");
            foreach (var w in Give(("game:cattailtops", 64), ("game:log-placed-oak-ud", 8), ("game:axe-flint", 1), ("game:saw-copper", 1))) yield return w;
            window = true; Key("inventorydialog", true); yield return .1; Key("inventorydialog", false); yield return .8; int shot = 0;
            // what lies in which slot of the table and how many of it; what comes out goes to a slot of the hotbar
            IEnumerable<double> Craft(string want, int times, int to, params (string Code, int[] Slots, int Each)[] lay)
            {
                for (int n = 0; n < times; n++)
                {
                    foreach (var (code, slots, each) in lay) { int from = Enumerable.Range(0, 10).FirstOrDefault(i => bar[i].Itemstack?.Collectible.Code.Path.StartsWith(code) == true, -1); if (from < 0) { Check($"there is {code} for {want}", false, $"no"); yield break; } foreach (var w in Slot(bar, from)) yield return w; foreach (int s in slots) foreach (var w in Slot(table, s, true, each)) yield return w; if (!inv.MouseItemSlot.Empty) foreach (var w in Slot(bar, from)) yield return w; }
                    bool Offered() => table[9].Itemstack?.Collectible.Code.ToString() == want; for (int t = 0; t < 40 && !Offered(); t++) yield return .05; bool ok = Offered(); if (n == 0 || !ok) { Check($"the grid offers {want}{(n == 0 ? "" : $", {n + 1} times")}", ok, $"{table[9].StackSize} {table[9].Itemstack?.Collectible.Code}, laid {string.Join(" ", Enumerable.Range(0, 9).Where(i => !table[i].Empty).Select(i => $"{table[i].StackSize} {table[i].Itemstack.Collectible.Code.Path}"))}"); if (shot++ is 1 or 4) foreach (var w in Shot("m" + shot + "-grid", true)) yield return w; }
                    if (!ok) { for (int i = 0; i < 9; i++) if (!table[i].Empty) { int free = Enumerable.Range(0, 10).FirstOrDefault(k => bar[k].Empty, -1); if (free < 0) { Log($"  the {table[i].Itemstack.Collectible.Code.Path} stays in the table, nothing is free"); continue; } foreach (var w in Slot(table, i)) yield return w; foreach (var w in Slot(bar, free)) yield return w; } yield break; }
                    foreach (var w in Slot(table, 9)) yield return w; foreach (var w in Slot(bar, to)) yield return w; yield return .15;
                    // what is left in the table, tools above all, goes back
                    for (int i = 0; i < 9; i++) if (!table[i].Empty) { string c = table[i].Itemstack.Collectible.Code.Path; int back = -1; for (int t = 0; t < 20 && back < 0; t++) { back = Enumerable.Range(0, 10).FirstOrDefault(k => k != to && (bar[k].Empty || (bar[k].Itemstack.Collectible.Code.Path == c && bar[k].Itemstack.Collectible.MaxStackSize > 1)), -1); if (back < 0) yield return .1; } if (back < 0) throw new Exception($"no room for {c} in: {string.Join(", ", Enumerable.Range(0, 10).Select(k => bar[k].Itemstack?.Collectible.Code.Path ?? "-"))}"); foreach (var w in Slot(table, i)) yield return w; foreach (var w in Slot(bar, back)) yield return w; }
                }
            }
            foreach (var w in Craft("game:rope", 10, 4, ("cattailtops", new[] { 0, 1, 2 }, 2))) yield return w;
            foreach (var w in Craft("ropewerks:coil-reed", 1, 5, ("rope", new[] { 0, 1, 2 }, 1))) yield return w; foreach (var w in Craft("ropewerks:coil-reed", 1, 6, ("rope", new[] { 0, 1, 2 }, 1))) yield return w;
            foreach (var w in Craft("game:firewood", 2, 7, ("axe", new[] { 0 }, 1), ("log", new[] { 3 }, 1))) yield return w;
            foreach (var w in Craft("bridgewerks:anchor-north", 2, 8, ("rope", new[] { 0, 2 }, 1), ("axe", new[] { 1 }, 1), ("firewood", new[] { 3, 5 }, 2), ("log", new[] { 4, 7 }, 1))) yield return w;
            foreach (var w in Craft("game:plank-oak", 2, 9, ("saw", new[] { 0 }, 1), ("log", new[] { 1 }, 1))) yield return w;
            LetGo(); yield return .5;
            Check("reeds, logs, an axe and a saw become posts, rope and planks", Count("bridgewerks:anchor") == 4 && Math.Abs(Rope - 20) < .1 && Count("game:plank") == 24, $"{Count("bridgewerks:anchor")} posts, {Rope:0} blocks of reed rope, {Count("game:plank")} planks, left {Count("game:cattailtops")} reeds and {Count("game:log")} logs");
        }

        /// <summary>Ten blocks with reed rope: the way of a first evening.</summary>
        IEnumerable<double> Ten()
        {
            foreach (var w in Site(0, 10)) yield return w; foreach (var w in Give(("bridgewerks:anchor-north", 4), ("ropewerks:coil-reed*10", 1), ("ropewerks:coil-reed*10", 1), ("ropewerks:coil-reed*10", 1), ("game:plank-oak", 40), ("game:axe-flint", 1))) yield return w; double had = Rope;
            foreach (var w in StringIt(0, 1, "t0", single: true)) yield return w; var b = Bridge;
            Check("two clicks string a bridge over ten blocks", b is { State: SpanState.Intact } && b.Planks.All(p => !p), $"{(b == null ? "nothing hangs there" : $"{b.Length:0.0} blocks a side, {b.Stations} bays")}, told: {told.LastOrDefault()}, {had - Rope:0.0} blocks of rope used"); if (b == null) yield break;
            Look(P(5, .5, .5)); foreach (var w in Shot("t1-cables", true)) yield return w;
            // by hand, from the bank, as far as the arm reaches. While only a few bays lie they hang down steeply from the posts, and two of them end one block out
            bool fromEast = Me.Pos.X > x0 + gap / 2.0; foreach (var w in Take(4)) yield return w; int laid = 0, clicks = 0; double side = fromEast ? gap + .5 : .5, step = fromEast ? -1 : 1; foreach (var w in Go(P(side - step * .3, .5), near: .15)) yield return w;
            for (int i = 0; i < 3; i++)
            {
                int bay = fromEast ? b.Stations - 1 - i : i; for (int k = 0; k < 4 && (b = Bridge) != null && !b.Planks[bay]; k++) { b.SampleSurface((bay + .5) / b.Stations, 0, out var at, out _, out _); Look(at); yield return .25; if (k == 0) Log($"  bay {bay + 1}: {(Hint == "" ? "no hint" : Hint)}, {at.DistanceTo(Me.Pos.XYZ.Add(0, Me.LocalEyePos.Y, 0)):0.0} away"); foreach (var w in Click()) yield return w; clicks++; yield return .3; }
                if ((b = Bridge)?.Planks[bay] == true) laid++; else break;
            }
            Check("planks go down by hand, one bay after another", laid == 3, $"{laid} of 3 with {clicks} clicks from the bank, {Count("game:plank")} planks left"); foreach (var w in Shot("t2-by-hand", true)) yield return w;
            foreach (var w in Way(P(side - step * 1.6, .5))) yield return w; foreach (var w in FeedAll(fromEast ? East : West, 4)) yield return w; b = Bridge;
            Check("and the rest from the post", b.Planks.All(p => p), $"{b.Planks.Count(p => p)} of {b.Stations}, {Count("game:plank")} planks left of 40, told: {told.LastOrDefault()}"); foreach (var w in Take(9)) yield return w; { var near = fromEast ? East : West; Look(new Vec3d(near.X + .5, near.Y + .6, near.Z + .5)); yield return .8; Log($"the post says: {Post(near)}"); } foreach (var w in Shot("t3-the-post", true)) yield return w;
            foreach (var w in Way(P(fromEast ? gap + 3 : -2, -4))) yield return w; foreach (var w in Go(P(fromEast ? gap + 3 : -2, -8))) yield return w; Look(P(5, .5, 0)); foreach (var w in Shot("t4-ten-blocks")) yield return w; foreach (var w in Way(P(fromEast ? gap + 3 : -2, -4))) yield return w; Look(P(fromEast ? gap + .8 : .2, .5, 1.1)); foreach (var w in Shot("t6-from-the-ground-onto-it")) yield return w;
            var t = new Trip(); foreach (var w in Over(!fromEast, false, t, _ => Half("t5-in-the-middle"))) yield return w; Check("walking onto it from the ground and over", t.Over && Low(t) && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}"); foreach (var w in Over(fromEast, true, t)) yield return w; Check("running back", t.Over && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}, {t.Fastest:0.0} blocks a second at most");
            foreach (var w in Over(!fromEast, false, t, _ => Hop())) yield return w; Check("jumping in the middle and landing on it", t.Over && t.Hurt <= 0, $"{Told(t)}");
        }
        IEnumerable<double> Half(string shot) { Key("walkforward", false); yield return .8; Look(P(gap + .5, .5, 1.2)); foreach (var w in Shot(shot, true)) yield return w; }
        IEnumerable<double> Hop() { for (int i = 0; i < 3; i++) { Key("jump", true); yield return .12; Key("jump", false); yield return .9; } }

        /// <summary>Off the bridge between its posts, and to the side at once.</summary>
        IEnumerable<double> Aside()
        {
            bool west = Me.Pos.X < x0 + gap / 2.0; double end = west ? .5 : gap + .5, s = west ? 1 : -1; foreach (var w in Way(P(end - s * 1.9, .5), P(end + s * 1.6, .5))) yield return w; foreach (var w in Go(P(end - s * .8, .5), near: .15)) yield return w;
            foreach (var w in Go(P(end - s * .8, 4), most: 3, dodge: false)) yield return w; bool off = Me.Pos.Z - z0 > 2.5; Check("no rail holds whoever turns aside behind the posts", off, $"after 3 seconds at {Me.Pos.X - x0:0.00} along, {Me.Pos.Z - z0:0.00} across, {Me.Pos.Y - top - 1:0.00} high, the deck ends at {end:0.0}");
            if (!off) foreach (var w in Way(P(end - s * 1.2, .5), P(end - s * 2.9, .5))) yield return w;
        }

        /// <summary>Thirty blocks with flax, and an animal on a rope.</summary>
        IEnumerable<double> Thirty()
        {
            foreach (var w in Site(2, 30)) yield return w; foreach (var w in Give(("bridgewerks:anchor-north", 4), ("ropewerks:coil-flax*40", 1), ("ropewerks:coil-flax*30", 1), ("game:plank-oak", 64), ("game:plank-oak", 64))) yield return w;
            foreach (var w in StringIt(0, 1)) yield return w; var b = Bridge; Check("thirty blocks of flax", b is { State: SpanState.Intact }, $"{(b == null ? "nothing" : $"{b.Length:0.0} blocks a side, {b.Stations} bays")}, {Rope:0.0} of 70 left, told: {told.LastOrDefault()}"); if (b == null) yield break;
            bool east = Me.Pos.X > x0 + gap / 2.0; foreach (var w in FeedAll(east ? East : West, 3)) yield return w; foreach (var w in FeedAll(east ? East : West, 4)) yield return w; b = Bridge; Check("fed from one post to the other end", b.Planks.All(p => p), $"{b.Planks.Count(p => p)} of {b.Stations}, {128 - Count("game:plank")} planks"); Log($"the post says: {Post(West)}");
            foreach (var w in Way(P(east ? gap + 3 : -2, -4), P(east ? gap + 3 : -2, -8))) yield return w; Look(P(12, 1, -2)); foreach (var w in Shot("h1-thirty-blocks")) yield return w; foreach (var w in Way(P(east ? gap + 3 : -2, -4))) yield return w;
            var t = new Trip(); foreach (var w in Over(!east, false, t, _ => Half("h2-in-the-middle"))) yield return w; Check("walking over thirty blocks", t.Over && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}"); foreach (var w in Over(east, true, t)) yield return w; Check("running back over thirty blocks", t.Over && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}"); foreach (var w in Aside()) yield return w;
        }

        /// <summary>A tame sheep on a rope, led over the bridge of thirty blocks.</summary>
        IEnumerable<double> Lead()
        {
            foreach (var w in Site(2, 30, dig: false)) yield return w; if (Bridge == null) { Check("the bridge of thirty blocks is there", false, $"play the part thirty first"); yield break; } foreach (var w in Give(("game:rope", 1))) yield return w; EntityAgent sheep = null; foreach (var w in Server(() => sheep = Yard.Animal("game:sheep-bighorn-adult-female", P(-3, 2.5, 1.1), 10))) yield return w; yield return 1.5;
            Vec3d At() => capi.World.GetEntityById(sheep.EntityId)?.Pos.XYZ ?? sheep.Pos.XYZ; bool Held() => Hand.Itemstack?.Attributes.HasAttribute("clothId") == true; foreach (var w in Take(0)) yield return w;
            for (int k = 0; k < 8 && !Held(); k++) { foreach (var w in Go(At(), near: 2.2, most: 4)) yield return w; for (int i = 0; i < 60 && capi.World.Player.CurrentEntitySelection?.Entity?.EntityId != sheep.EntityId; i++) { Look(At().Add(0, .7, 0)); yield return .02; } foreach (var w in Click()) yield return w; }
            Check("a rope ties to the sheep", Held(), $"{told.LastOrDefault()}"); if (!Held()) yield break; foreach (var w in Way(P(-1.4, .5))) yield return w; double lowest = 99, strain = 0, far = 0; frames.Each = _ => { double x = At().X - x0; if (x > 1.5 && x < gap - .5) lowest = Math.Min(lowest, At().Y - top - 1); far = Math.Max(far, At().DistanceTo(Me.Pos.XYZ)); strain = Math.Max(strain, Bridge?.Strain ?? 0); };
            foreach (var w in Way(P(8, .5))) yield return w; for (int i = 0; i < 40 && At().DistanceTo(Me.Pos.XYZ) > 5; i++) yield return .1; foreach (var w in Way(P(14, .5))) yield return w; yield return 1.5; Look(At().Add(0, .5, 0)); foreach (var w in Shot("l1-led-over")) yield return w; Log($"half way: the sheep is at {At().X - x0:0.0} / {At().Y - top - 1:0.00}, the player at {Me.Pos.X - x0:0.0}");
            foreach (var w in Way(P(22, .5), P(gap + 2.4, .5), P(gap + 6, .5))) yield return w; for (int i = 0; i < 80 && At().X < x0 + gap + .6; i++) yield return .1; frames.Each = null;
            Check("the sheep comes along to the other bank", At().X > x0 + gap && At().Y > top + .8, $"it stands at {At().X - x0:0.0} of {gap}, {At().Y - top - 1:0.00} high, lowest {lowest:0.00} on the way, at most {far:0.0} behind, {100 * strain:0} % of the rope used"); Look(At().Add(0, .5, 0)); foreach (var w in Shot("l2-on-the-other-bank")) yield return w; foreach (var w in Server(() => sheep.Die(EnumDespawnReason.Removed))) yield return w;
        }

        /// <summary>Reed rope pulled tight and paved with stone. Over 24 blocks that is too much long before the deck is whole.</summary>
        IEnumerable<double> Snap()
        {
            foreach (var w in Site(4, 24)) yield return w; foreach (var w in Give(("bridgewerks:anchor-north", 4), ("ropewerks:coil-reed*30", 1), ("game:stonebricks-granite", 40), ("ropewerks:coil-reed*30", 1))) yield return w; foreach (var w in StringIt(0, 1)) yield return w; var b = Bridge; if (b == null) { Check("a bridge to overload", false, $"{told.LastOrDefault()}"); yield break; } bool east = Me.Pos.X > x0 + gap / 2.0; var post = east ? East : West;
            foreach (var w in Take(9)) yield return w; int pulls = 0; for (; pulls < 25 && !told.LastOrDefault("").Contains("any tighter"); pulls++) foreach (var w in OnPost(post)) yield return w; b = Bridge; Log($"pulled {pulls} times, {b.Length:0.00} blocks of rope over {gap}");
            var heard = new List<string>(); int bays = 0; double used = 0; float hp = Health(); foreach (var w in Take(2)) yield return w;
            for (int k = 0; k < 26 && Bridge is { State: SpanState.Intact } s; k++) { used = Math.Max(used, s.Strain); bays = s.Planks.Count(p => p); foreach (var w in OnPost(post)) yield return w; yield return .3; Log($"  {bays} bays of stone, {100 * s.Strain:0} % used: {Post(post)}"); if (bays == 5) foreach (var w in Shot("s1-stone-on-reed", true)) yield return w; }
            yield return .4; foreach (var w in Shot("s2-it-goes", true)) yield return w; yield return 2.5; b = Bridge ?? Seen.Spans.FirstOrDefault(); Check("stone on tight reed rope is too much", Bridge?.State != SpanState.Intact && bays is >= 8 and < 25, $"held {bays} bays with {100 * used:0} % used, broke with the next; {b?.State}, told: {told.LastOrDefault()}"); foreach (var w in Way(P(east ? gap + 3 : -2, -4))) yield return w; Look(P(5, .5, -3)); foreach (var w in Shot("s3-what-is-left", true)) yield return w;
        }

        /// <summary>To the edge of the bank, and the knife through the cable on that side of the deck.</summary>
        IEnumerable<double> Slice(bool right, bool east)
        {
            var b = Bridge; double edge = east ? gap + .5 : .5, step = east ? -1 : 1;
            foreach (var w in Go(P(edge - step * .2, right ? .9 : .1), near: .15)) yield return w; var line = right ? b.RightPoints : b.LeftPoints; bool mine = Math.Abs(line[0].Z - Me.Pos.Z) < .9; if (!mine) line = right ? b.LeftPoints : b.RightPoints; Vec3d Spot() { var l = Bridge is { } q ? (Math.Abs(q.LeftPoints[0].Z - Me.Pos.Z) < Math.Abs(q.RightPoints[0].Z - Me.Pos.Z) ? q.LeftPoints : q.RightPoints) : line; int n = l.Count - 1; var p = east ? l[n - 1] : l[1]; var r = east ? l[n - 2] : l[2]; return (p + r) * .5; }
                Look(Spot()); yield return .4; Log($"  the knife at the {(right ? "right" : "left")} cable: {(Hint == "" ? "no hint" : Hint)}"); foreach (var w in Press(1.1)) yield return w; yield return 1.6;
        }

        /// <summary>One of the two ropes is cut, and a new one from post to post goes in its place. Nothing is taken down for it.</summary>
        IEnumerable<double> Mend()
        {
            foreach (var w in Site(18, 10)) yield return w; foreach (var w in Give(("bridgewerks:anchor-north", 4), ("ropewerks:coil-flax*22", 1), ("game:plank-oak", 40), ("game:knife-generic-flint", 1), ("ropewerks:coil-flax*14", 1))) yield return w;
            foreach (var w in StringIt(0, 1)) yield return w; if (Bridge == null) { Check("a bridge to mend", false, $"{told.LastOrDefault()}"); yield break; }
            bool east = Me.Pos.X > x0 + gap / 2.0; var here = east ? East : West; var there = east ? West : East; double edge = east ? gap + .5 : .5, step = east ? -1 : 1;
            foreach (var w in FeedAll(here, 2)) yield return w; int laid = Bridge.Planks.Count(p => p); double had = Rope; foreach (var w in Take(3)) yield return w; foreach (var w in Slice(true, east)) yield return w;
            double Askew() { var b = Bridge; return b == null ? 99 : Math.Abs(b.LeftPoints[b.LeftPoints.Count / 2].Y - b.RightPoints[b.RightPoints.Count / 2].Y); }
            double tilt = Askew(); Check("with one rope cut it hangs askew", Bridge?.State is SpanState.LeftCut or SpanState.RightCut && tilt > .5, $"{Bridge?.State}, {tilt:0.00} askew"); foreach (var w in Way(P(edge - step * 1.8, .5))) yield return w; Look(Head(here)); yield return .6; Log($"the post says: {Post(here)}"); foreach (var w in Shot("m1-one-rope", true)) yield return w;
            foreach (var w in Take(4)) yield return w; foreach (var w in OnPost(here)) yield return w; foreach (var w in Round(!east)) yield return w; Look(Head(there)); yield return .8; string hint = Hint; foreach (var w in Shot("m2-the-new-rope", true)) yield return w; told.Clear();
            foreach (var w in OnPost(there)) yield return w; for (int i = 0; i < 30 && Bridge?.State != SpanState.Intact; i++) yield return .1; yield return 8; double level = Askew();
            Check("a new rope goes in the place of the cut one, and the deck comes level", Bridge is { State: SpanState.Intact } m && level < .1 && m.Planks.Count(p => p) == laid, $"{Bridge?.State}, {tilt:0.00} askew before and {level:0.00} after, {Bridge?.Planks.Count(p => p)} of {laid} bays, at the post it said: {hint}, told: {string.Join(" | ", told)}");
            Check("the old rope comes back in pieces", Math.Abs(Rope - had) < .3, $"{had:0.0} blocks of rope in the bag before, {Rope:0.0} after"); foreach (var w in Take(9)) yield return w; foreach (var w in Shot("m3-mended", true)) yield return w;
            var t = new Trip(); foreach (var w in Over(!east, false, t, _ => Half("m4-deck"))) yield return w; Check("and one walks over it", t.Over && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}");
        }

        /// <summary>Posts one block behind the edge on both banks. The deck comes down to the ground before the bank ends and goes over the edge a little below it, so the last step is up onto the bank.
        /// Worked out before: .74 above the ground at the post, and .12 below it where the bank ends. With the player on it, half a body before the edge, .48 below it, and the game steps .6. Nobody presses the jump key here.</summary>
        IEnumerable<double> Behind()
        {
            foreach (var w in Site(24, 10)) yield return w; rim = 1;
            foreach (var w in Server(() => { var ba = Yard.Sapi.World.BlockAccessor; for (int z = -6; z < 8; z++) foreach (int x in new[] { x0 + 1, x0 + gap - 1 }) { ba.SetBlock(Yard.Id("game:soil-medium-normal"), new BlockPos(x, top, z0 + z, 0)); for (int y = 1; y < 4; y++) ba.SetBlock(Yard.Id("game:rock-granite"), new BlockPos(x, top - y, z0 + z, 0)); } })) yield return w; yield return .6;
            foreach (var w in Give(("bridgewerks:anchor-north", 4), ("ropewerks:coil-flax*30", 1), ("game:plank-oak", 40))) yield return w; foreach (var w in StringIt(0, 1)) yield return w; if (Bridge == null) { Check("a bridge with its posts behind the edge", false, $"{told.LastOrDefault()}"); yield break; }
            bool east = Me.Pos.X > x0 + gap / 2.0; foreach (var w in FeedAll(east ? East : West, 2)) yield return w; foreach (var w in Take(9)) yield return w; yield return 1; var b = Bridge; double High(double x) => b.SampleSurface(x / gap, 0, out var at, out _, out _) ? at.Y - top - 1 : 99; double[] is_ = { High(0), High(1.5), High(gap - 1.5), High(gap) };
            Check("behind the edge the deck shares the step between the post and the edge", b.Planks.All(p => p) && Math.Abs(is_[0] - .74) < .06 && Math.Abs(is_[3] - .74) < .06 && Math.Abs(is_[1] + .12) < .1 && Math.Abs(is_[2] + .12) < .1, $"{b.Planks.Count(p => p)} of {b.Stations} bays, above the ground {is_[0]:0.00} and {is_[3]:0.00} at the posts, expected .74, and {is_[1]:0.00} and {is_[2]:0.00} where the banks end, expected -.12");
            // Close to the place, from beside it and from where one walks.
            foreach (var w in Way(P(east ? gap + 3 : -2, -4), P(east ? gap + .4 : .6, -2.6))) yield return w; Look(P(east ? gap - .6 : 1.6, .5, .9)); foreach (var w in Shot("e1-behind-the-edge")) yield return w;
            foreach (var w in Way(P(east ? gap + 3 : -2, -4), P(east ? gap + 2.4 : -1.4, .5))) yield return w; Look(P(east ? gap - .8 : 1.8, .5, 1)); foreach (var w in Shot("e2-onto-it")) yield return w;
            foreach (bool way in new[] { !east, east }) { var t = new Trip(); foreach (var w in Over(way, false, t, way == east ? null : _ => Half("e3-in-the-middle"))) yield return w; Check($"onto it behind the edge, over it and up onto the bank, {(way == east ? "back" : "there")}", t.Over && t.Step < .8 && t.Hurt <= 0 && t.Stuck == 0, $"{Told(t)}"); }
        }

        /// <summary>A double post on one bank and a frame on the other, each set with one click, and a bridge between them that one walks over, in through the one and out through the other.</summary>
        IEnumerable<double> Pairs()
        {
            foreach (var w in Site(22, 10)) yield return w; foreach (var w in Give(("bridgewerks:doublepost-sill-ns", 1), ("bridgewerks:frame-beam-ns", 1), ("ropewerks:coil-flax*30", 1), ("game:plank-oak", 40))) yield return w;
            IEnumerable<double> SetPair(BlockPos post, int slot, string kind)
            {
                foreach (var w in Take(slot)) yield return w; Look(new Vec3d(post.X + .5, post.Y - .02, post.Z + 1.5)); yield return .3; foreach (var w in Click()) yield return w; yield return .3; var ba = capi.World.BlockAccessor;
                Check($"one click sets both posts of a {kind}", ba.GetBlock(post) is BlockAnchor && ba.GetBlock(Two(post)) is BlockAnchor && Count("bridgewerks:" + kind) == 0, $"{ba.GetBlock(post).Code.Path}, {ba.GetBlock(post.AddCopy(0, 0, 1)).Code.Path}, {ba.GetBlock(Two(post)).Code.Path}, {Count("bridgewerks:" + kind)} left in the hand, told: {told.LastOrDefault()}");
            }
            foreach (var w in Shot("d0-in-the-bar", true)) yield return w; foreach (var w in SetPair(West, 0, "doublepost")) yield return w; foreach (var w in Shot("d1-double-post", true)) yield return w;
            // The rope is tied with a click on what joins the posts: here the sill, over there a leg of the frame.
            foreach (var w in Take(2)) yield return w; Look(new Vec3d(West.X + .5, West.Y + .06, West.Z + 1.5)); yield return .3; string aim = Aim; foreach (var w in Click()) yield return w; yield return .3; string begun = Hint; foreach (var w in Round(true)) yield return w;
            foreach (var w in SetPair(East, 1, "frame")) yield return w; foreach (var w in Take(2)) yield return w; Look(new Vec3d(East.X + .5, East.Y + 1.6, East.Z + .5)); yield return .7; string hint = Hint, leg = Aim; foreach (var w in Shot("d2-frame", true)) yield return w; foreach (var w in Click()) yield return w; for (int i = 0; i < 30 && Bridge == null; i++) yield return .1;
            Check("a click on the sill and one on a leg string the bridge", Bridge is { State: SpanState.Intact, Spec: { Style: SpanStyle.Deck } } s && Math.Abs(s.Spec.Width - 2) < .01, $"at {aim} it said: {begun}, at {leg}: {hint}, told: {told.LastOrDefault()}"); if (Bridge == null) yield break;
            foreach (var w in FeedAll(East, 3)) yield return w; Check("and it gets its deck", Bridge.Planks.All(p => p), $"{Bridge.Planks.Count(p => p)} of {Bridge.Stations}"); foreach (var w in Take(9)) yield return w;
            foreach (var w in Way(P(gap + 3, -4), P(gap + 3, -7))) yield return w; Look(P(5, .5, 1)); foreach (var w in Shot("d3-the-bridge")) yield return w; foreach (var w in Way(P(gap + 3, -4), P(gap + 2.4, .5))) yield return w;
            foreach (var (east, sprint) in new[] { (false, false), (true, true) }) { var t = new Trip(); foreach (var w in Over(east, sprint, t, east ? null : _ => Half("d4-out-through-it"))) yield return w; Check($"{(sprint ? "running" : "walking")} through one and out through the other", t.Over && Low(t) && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}"); }
            // The bank on this side is overgrown, the one over there half a block higher. Close beside a post of the frame onto the deck, off at the higher bank, and back.
            foreach (var w in Server(() => { var ba = Yard.Sapi.World.BlockAccessor; for (int k = 1; k < 6; k++) for (int z = -1; z < 3; z++) { ba.SetBlock(Yard.Id("game:tallgrass-tall-free"), new BlockPos(x0 + gap + k, top + 1, z0 + z, 0)); ba.SetBlock(Yard.Id("game:plankslab-oak-down-free"), new BlockPos(x0 - k, top + 1, z0 + z, 0)); } })) yield return w; yield return 1;
            Look(P(gap + .8, .5, 1.1)); foreach (var w in Shot("d5-through-the-grass")) yield return w;
            { var t = new Trip(); foreach (var w in Over(false, false, t, null, .9, .5)) yield return w; Check("from the grass beside the post of a frame onto it, and off at a bank half a block higher", t.Over && Low(t) && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}"); foreach (var w in Way(P(-3, -4))) yield return w; Look(P(.2, .5, 1.1)); foreach (var w in Shot("d6-from-half-a-block-higher")) yield return w; }
            { var t = new Trip(); foreach (var w in Over(true, false, t)) yield return w; Check("from the higher bank onto it and off into the grass", t.Over && Low(t) && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}"); }

            // Down with it, by a click on a leg. Then two ropes tied by hand: each first end with Shift at a leg or at the sill, and the other end with a plain click.
            Vec3d Leg(BlockPos post) => new(post.X + .5, post.Y + 1.6, post.Z + .5); Vec3d Sill(bool two) => new(West.X + .5, West.Y + .16, West.Z + (two ? 1.7 : 1.3)); IRope[] Tied(BlockPos post) => Seen.Ropes.Where(r => r.A.Cell?.Equals(post) == true || r.B.Cell?.Equals(post) == true).ToArray();
            foreach (var w in Way(P(gap + 2.2, .5))) yield return w; foreach (var w in Take(9)) yield return w; Look(Leg(East)); yield return .4; foreach (var w in Click("sprint")) yield return w; for (int i = 0; i < 30 && Bridge != null; i++) yield return .1; Check("Ctrl and an empty hand on a leg take the bridge down", Bridge == null, $"{(Bridge == null ? "gone" : "still there")}, told: {told.LastOrDefault()}");
            foreach (var w in Give(("ropewerks:coil-flax*25", 1), ("ropewerks:coil-flax*25", 1), ("game:plank-oak", 40))) yield return w; foreach (var w in Take(0)) yield return w; Look(Leg(East)); yield return .4; foreach (var w in Click("sneak")) yield return w; yield return .8; bool one = Tied(East).Length == 1; string first = Aim;
            foreach (var w in Round(false)) yield return w; Look(Sill(false)); yield return .4; foreach (var w in Click()) yield return w; yield return .8; bool across = Tied(East).Any(r => Tied(West).Contains(r));
            foreach (var w in Take(1)) yield return w; Look(Sill(true)); yield return .4; string second = Aim; foreach (var w in Click("sneak")) yield return w; yield return .8; bool two = Tied(Two(West)).Length == 1; foreach (var w in Round(true)) yield return w; Look(Leg(Two(East))); yield return .4; foreach (var w in Click()) yield return w; yield return .8; bool both = Tied(Two(East)).Any(r => Tied(Two(West)).Contains(r));
            foreach (var w in Take(2)) yield return w; Look(Leg(East)); yield return .4; foreach (var w in Click()) yield return w; for (int i = 0; i < 30 && Bridge == null; i++) yield return .1;
            Check("two ropes tied by hand at a leg and at the sill become a bridge with the first plank", one && across && two && both && Bridge is { State: SpanState.Intact } made && made.Planks.Any(p => p), $"with Shift at {first}: {(one ? "tied to its post" : "not tied to its post")}, {(across ? "and to the post over there" : "not to the post over there")}; with Shift at {second}: {(two ? "tied to its post" : "not tied to its post")}, {(both ? "and to the post over there" : "not to the post over there")}; {(Bridge == null ? "no bridge" : $"a bridge, {Bridge.Planks.Count(p => p)} bays laid")}, told: {told.LastOrDefault()}");
        }

        /// <summary>Four towers, one of them of hay. A deck of stone is laid until that one gives way. Hay tears at 40 kPa, and the full deck bends its foot with more than 100.</summary>
        IEnumerable<double> Gives()
        {
            foreach (var w in Site(20, 20)) yield return w;
            foreach (var w in Server(() => { var ba = Yard.Sapi.World.BlockAccessor; foreach (var p in new[] { West, Two(West), East, Two(East) }) { ba.SetBlock(Yard.Id("bridgewerks:anchor-east"), p); for (int i = 1; i < 5; i++) ba.SetBlock(Yard.Id(p.Equals(Two(East)) ? "game:hay-normal-ud" : "game:log-placed-oak-ud"), p.UpCopy(i)); ba.SetBlock(Yard.Id("bridgewerks:saddle-east"), p.UpCopy(5)); } })) yield return w;
            foreach (var w in Give(("ropewerks:coil-flax*30", 1), ("ropewerks:coil-flax*30", 1), ("game:stonebricks-granite", 64), ("game:stonebricks-granite", 64))) yield return w; foreach (var w in Take(0)) yield return w; foreach (var w in OnPost(West)) yield return w; foreach (var w in Round(true)) yield return w; foreach (var w in OnPost(East)) yield return w; for (int i = 0; i < 30 && Bridge == null; i++) yield return .1;
            if (Bridge is not { Spec.Style: SpanStyle.Suspension }) { Check("a bridge between towers, one of them of hay", false, $"{Bridge?.Spec.Style.ToString() ?? "nothing hangs there"}, told: {told.LastOrDefault()}"); yield break; }
            int Up() => Bridge is { } b ? Enumerable.Range(0, 4).Count(b.TowerHolds) : 0; int gave = -1; int stood = Up(); foreach (var slot in new[] { 2, 3 }) { foreach (var w in Take(slot)) yield return w; for (int k = 0; k < 40 && Bridge is { State: SpanState.Intact } b && b.Planks.Contains(false) && !Hand.Empty; k++) { Look(Head(East)); if (k == 0) yield return .3; foreach (var w in Press(.05)) yield return w; yield return .5; if (gave < 0 && Up() < 4) { gave = Bridge.Planks.Count(p => p); foreach (var w in Shot("g1-it-gives-way", true)) yield return w; } } }
            yield return 3; string said = told.FirstOrDefault(t => t.Contains("has given way")); Check("the tower of hay gives way, and the game says which block", stood == 4 && gave > 0 && Up() == 3 && said != null, $"{stood} towers held at first, one went at {gave} bays of stone, {Up()} hold now, told: {said ?? "nothing"}");
            Check("the bridge still hangs, on that side on its own ropes", Bridge is { State: SpanState.Intact } h && h.Planks.All(p => p), $"{Bridge?.State}, {Bridge?.Planks.Count(p => p)} of {Bridge?.Stations} bays, {100 * (Bridge?.Strain ?? 0):0} % of the ropes used"); foreach (var w in Take(9)) yield return w; Look(Head(East)); yield return .8; Log($"the post says: {Post(East)}"); foreach (var w in Shot("g2-the-post", true)) yield return w;
            foreach (var w in Way(P(gap + 3, -4), P(gap + 3, -8))) yield return w; Look(P(9, .5, 1)); foreach (var w in Shot("g3-one-cable-less")) yield return w; foreach (var w in Way(P(gap + 3, -4), P(gap + 2.2, .5))) yield return w;
            var t = new Trip(); foreach (var w in Over(false, false, t)) yield return w; Check("and one still walks over it", t.Over && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}");
        }

        /// <summary>A knife on one cable, then on the other; then up what hangs down, and the rest taken home.</summary>
        IEnumerable<double> Cut()
        {
            foreach (var w in Site(6, 10)) yield return w; foreach (var w in Give(("bridgewerks:anchor-north", 4), ("ropewerks:coil-flax*30", 1), ("game:plank-oak", 40), ("game:knife-generic-flint", 1), ("game:firewood", 8))) yield return w; foreach (var w in StringIt(0, 1)) yield return w; if (Bridge == null) { Check("a bridge to cut", false, $"{told.LastOrDefault()}"); yield break; } bool east = Me.Pos.X > x0 + gap / 2.0; double edge = east ? gap + .5 : .5, step = east ? -1 : 1; foreach (var w in FeedAll(east ? East : West, 4, 4)) yield return w; foreach (var w in FeedAll(east ? East : West, 2)) yield return w; Look(P(5, .5, .4)); foreach (var w in Shot("c0-two-kinds")) yield return w; foreach (var w in Take(3)) yield return w;
            var after = new List<SpanState>();
            foreach (bool right in new[] { true, false })
            {
                if (Bridge == null) break; foreach (var w in Slice(right, east)) yield return w; after.Add(Bridge?.State ?? SpanState.Collapsed); foreach (var w in Shot(right ? "c1-one-side" : "c2-both-sides", right)) yield return w;
            }
            Check("a knife cuts one cable, then the other", after.Count == 2 && after[0] is SpanState.LeftCut or SpanState.RightCut && after[1] is SpanState.HangingFromA or SpanState.HangingFromB, $"{string.Join(", then ", after)}, told: {told.LastOrDefault()}"); foreach (var w in Way(P(edge - step * 1.8, .5), P(east ? gap + 3 : -2, -4))) yield return w; Look(P(east ? 1 : gap, .5, -4)); foreach (var w in Shot("c3-hanging")) yield return w;
        }

        /// <summary>Iron chain: a chisel, with a hammer in the other hand.</summary>
        IEnumerable<double> ChainCut()
        {
            foreach (var w in Site(8, 10)) yield return w; foreach (var w in Give(("bridgewerks:anchor-north", 4), ("ropewerks:coil-iron*30", 1), ("game:plank-oak", 40), ("game:chisel-copper", 1), ("off:game:hammer-copper", 1))) yield return w; foreach (var w in StringIt(0, 1)) yield return w; if (Bridge == null) { Check("a bridge of chain", false, $"{told.LastOrDefault()}"); yield break; } bool east = Me.Pos.X > x0 + gap / 2.0; double edge = east ? gap + .5 : .5, step = east ? -1 : 1; foreach (var w in FeedAll(east ? East : West, 2)) yield return w; foreach (var w in Take(3)) yield return w; foreach (var w in Go(P(edge - step * .2, .9), near: .15)) yield return w;
            var l = Bridge.LeftPoints[0].Z > Bridge.RightPoints[0].Z ? Bridge.LeftPoints : Bridge.RightPoints; int n = l.Count - 1; Look(((east ? l[n - 1] : l[1]) + (east ? l[n - 2] : l[2])) * .5); yield return .4; Log($"  the chisel at the chain: {(Hint == "" ? "no hint" : Hint)}"); foreach (var w in Press(2.8)) yield return w; yield return 1.5; Check("chisel and hammer cut a chain", Bridge?.State is SpanState.LeftCut or SpanState.RightCut, $"{Bridge?.State}, told: {told.LastOrDefault()}"); foreach (var w in Shot("i1-chain-cut")) yield return w;
        }

        /// <summary>Two suspension bridges over twenty blocks, one between low towers and one between tall ones. The towers stand already.</summary>
        IEnumerable<double> Towers()
        {
            foreach (var (row, high, shot) in new[] { (10, 3, "w1-low-towers"), (12, 9, "w2-tall-towers") })
            {
                foreach (var w in Site(row, 20)) yield return w;
                // the second post stands two blocks beside the first, or three
                int apart = high < 5 ? 2 : 3; bool single = high < 5;
                void Tower(int z) { var ba = Yard.Sapi.World.BlockAccessor; foreach (var bank in new[] { West, East }) { var p = bank.AddCopy(0, 0, z); ba.SetBlock(Yard.Id("bridgewerks:anchor-east"), p); for (int i = 1; i < high; i++) ba.SetBlock(Yard.Id("game:log-placed-oak-ud"), p.UpCopy(i)); ba.SetBlock(Yard.Id("bridgewerks:saddle-east"), p.UpCopy(high)); } }
                foreach (var w in Server(() => { Tower(0); if (!single) Tower(apart); })) yield return w;
                foreach (var w in Give(("ropewerks:coil-flax*30", 1), ("ropewerks:coil-flax*30", 1), ("game:plank-oak", 64), ("game:plank-oak", 64))) yield return w; foreach (var w in Take(0)) yield return w; foreach (var w in OnPost(West)) yield return w; foreach (var w in Round(true)) yield return w; Look(P(1, .5, 1.2)); yield return .3; string walking = Hint;
                Look(Head(East)); yield return .5; string there = Hint; foreach (var w in Shot(shot + "-hint", true)) yield return w;
                if (single)
                {
                    double had = Rope; foreach (var w in OnPost(East)) yield return w; yield return .4; Check("with one tower on each bank nothing hangs and no rope is gone", Bridge == null && Math.Abs(Rope - had) < .01 && told.LastOrDefault() == Lang.Get("bridgewerks:second-post-both"), $"{(Bridge == null ? "no bridge" : "a bridge")}, {had - Rope:0.0} blocks of rope used, told: {told.LastOrDefault()}");
                    foreach (var w in Server(() => Tower(apart))) yield return w; yield return .8; there = Hint;
                }
                foreach (var w in OnPost(East)) yield return w; for (int i = 0; i < 30 && Bridge == null; i++) yield return .1;
                Check($"towers of {high} make a suspension bridge", Bridge is { Spec.Style: SpanStyle.Suspension }, $"{Bridge?.Spec.Style.ToString() ?? "nothing hangs there"}, told: {told.LastOrDefault()}, on the way over: {walking}, at the other post: {there}"); if (Bridge == null) continue;
                foreach (var w in FeedAll(East, 2)) yield return w; foreach (var w in FeedAll(East, 3)) yield return w; Check("its deck is fed from the post", Bridge.Planks.All(p => p), $"{Bridge.Planks.Count(p => p)} of {Bridge.Stations}, {Bridge.Spec.Width:0.0} wide, {128 - Count("game:plank")} planks"); foreach (var w in Take(9)) yield return w; yield return 2; Look(Head(East)); yield return .8; Log($"the post says: {Post(East)}"); foreach (var w in Shot(shot + "-post", true)) yield return w;
                foreach (var w in Go(P(gap + 1.3, .5), near: .15)) yield return w; foreach (var w in Go(P(gap + 3.4, .5), most: 3, dodge: false)) yield return w; Check("one steps back from the posts onto the bank", Me.Pos.X - x0 > gap + 3 && Math.Abs(Me.Pos.Y - top - 1) < .05, $"{Me.Pos.X - x0:0.00} of {gap + 3.4:0.0} along, {Me.Pos.Z - z0:0.00} across, {Me.Pos.Y - top - 1:0.00} high");
                foreach (var w in Way(P(gap + 3, -4), P(gap + 3, -8))) yield return w; Look(P(9, .5, high < 5 ? .5 : 3)); foreach (var w in Shot(shot)) yield return w; foreach (var w in Go(P(gap + 3, -4))) yield return w; Look(P(gap + .8, .5, 1.1)); foreach (var w in Shot(shot + "-onto-it")) yield return w; foreach (var w in Go(P(gap + 2.2, .5))) yield return w;
                var t = new Trip(); foreach (var w in Over(false, false, t, _ => Half(shot + "-deck"))) yield return w; Check($"onto it on foot and over it, towers of {high}", t.Over && Low(t) && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}");
            }
        }

        /// <summary>From one bank only: a grapnel over the gap, hand over hand across with the bridge rope in tow, and the bridge hangs. Nobody goes round and nobody touches the ground below.</summary>
        IEnumerable<double> Across()
        {
            foreach (var w in Site(16, 16)) yield return w; if (capi.World.GetItem(new AssetLocation("ropewerks:grapnel")) == null) { Log($"SKIP across: this RopeWerks has no grapnel yet"); yield break; }
            foreach (var w in Server(() => { for (int z = -4; z <= 7; z++) Yard.Sapi.World.BlockAccessor.SetBlock(Yard.Id("game:stonebricks-granite"), new BlockPos(x0 + gap + 3, top + 1, z0 + z, 0)); })) yield return w;
            foreach (var w in Give(("ropewerks:coil-leather*28", 1), ("bridgewerks:anchor-north", 4), ("ropewerks:coil-flax*40", 1), ("game:plank-oak", 64), ("off:ropewerks:grapnel", 1))) yield return w;
            foreach (var w in SetPost(West, 1)) yield return w; foreach (var w in SetPost(Two(West), 1)) yield return w; foreach (var w in Take(2)) yield return w; foreach (var w in OnPost(West)) yield return w; Log($"the bridge rope is begun: {Hint}");
            // The grapnel goes over a little to the side, so that its rope is not in the way of the posts over there.
            foreach (var w in Take(0)) yield return w; foreach (var w in Go(P(-1.2, 2.6))) yield return w; Look(P(gap + 3, 4.5, 17)); yield return .4; mouse.Invoke(game, new object[] { EnumMouseButton.Right, true }); yield return 1.4; mouse.Invoke(game, new object[] { EnumMouseButton.Right, false }); yield return 4;
            IRope R() => ItemCoil.RopeOf(Hand.Itemstack) is { } id ? Seen.GetRope(id) : null; var r = R(); var p = r?.PointAt(0); Check("the grapnel flies over the gap", p != null && p.X - x0 > gap + 3.6, $"{(p == null ? "no rope" : $"it lies {p.X - x0:0.0} over and {p.Y - top - 1:0.0} high")}, told: {told.LastOrDefault()}"); if (r == null) yield break;
            Look(P(gap + 3, 4.5, 1.5)); yield return .2; mouse.Invoke(game, new object[] { EnumMouseButton.Right, true }); for (int i = 0; i < 200 && R()?.A.Tie == RopeTie.Loose; i++) yield return .1; yield return 1.2; mouse.Invoke(game, new object[] { EnumMouseButton.Right, false }); yield return .4;
            r = R(); Check("hauled back it holds behind the wall", r?.A.Tie == RopeTie.World, $"{r?.A.Tie}, {r?.Tension / 9.81:0} kg"); if (r?.A.Tie != RopeTie.World) yield break; var line = r.Id; foreach (var w in OnPost(Two(West))) yield return w; yield return .6; IRope Line() => Seen.GetRope(line);
            Check("its other end is tied to the near post", Line()?.B.Tie == RopeTie.World && Hand.Empty, $"{Line()?.B.Tie}, in the hand: {Hand.Itemstack?.Collectible.Code}"); foreach (var w in Shot("x1-the-line", true)) yield return w;
            // With an empty hand onto the rope and across, looking where one goes.
            foreach (var w in Take(6)) yield return w; foreach (var w in Go(P(.35, 2.3), near: .2)) yield return w; Vec3d Near() { var h = Line(); Vec3d best = h.PointAt(h.Length - 2); for (double s = .8; s < 4; s += .1) { var q = h.PointAt(h.Length - s); if (Math.Abs(q.X - x0 - 2.2) < Math.Abs(best.X - x0 - 2.2)) best = q; } return best; }
            for (int k = 0; k < 6 && Seen.Climbing == null; k++) { for (int i = 0; i < 6; i++) { Look(Near()); yield return .05; } if (k == 0) Log($"  at the rope: {Hint}"); foreach (var w in Click()) yield return w; yield return .4; }
            Check("an empty hand takes hold of the rope beside the post", Seen.Climbing != null, $"{(Seen.Climbing == null ? "not" : "on it")}, told: {told.LastOrDefault()}"); if (Seen.Climbing == null) yield break;
            double low = 99, strain = 0; frames.Each = _ => { low = Math.Min(low, Me.Pos.Y - top - 1); strain = Math.Max(strain, Line()?.Strain ?? 0); }; var clock = Stopwatch.StartNew(); bool seen = false; Key("walkforward", true);
            while (clock.Elapsed.TotalSeconds < 60 && Seen.Climbing != null) { Look(P(gap + 4, 4.8, 2.4)); yield return .05; if (!seen && Me.Pos.X - x0 > gap / 2.0) { seen = true; Key("walkforward", false); foreach (var w in Shot("x2-hand-over-hand")) yield return w; Key("walkforward", true); } }
            yield return .4; Key("walkforward", false); yield return .8; frames.Each = null;
            Check("and climbs across to the other bank", Me.Pos.X - x0 > gap && Me.Pos.Y > top + .8, $"{Me.Pos.X - x0:0.0} of {gap} over and {Me.Pos.Y - top - 1:0.0} high after {clock.Elapsed.TotalSeconds:0} s, lowest {low:0.0}, {100 * strain:0} % of the rope used"); if (Me.Pos.X - x0 < gap) yield break;
            foreach (var w in Go(P(gap + 2.2, .5))) yield return w; foreach (var w in SetPost(East, 1)) yield return w; foreach (var w in SetPost(Two(East), 1)) yield return w; foreach (var w in Take(2)) yield return w; yield return .4; string still = Hint; foreach (var w in OnPost(East)) yield return w; for (int i = 0; i < 30 && Bridge == null; i++) yield return .1;
            Check("the bridge rope came along and hangs", Bridge is { State: SpanState.Intact }, $"{(Bridge == null ? "no bridge" : $"{Bridge.Length:0.0} blocks a side")}, at the other post it said: {still}, told: {told.LastOrDefault()}"); if (Bridge == null) yield break;
            foreach (var w in FeedAll(East, 3)) yield return w; Check("and gets its deck", Bridge.Planks.All(q => q), $"{Bridge.Planks.Count(q => q)} of {Bridge.Stations}"); foreach (var w in Shot("x3-bridge-and-line", true)) yield return w;
            // The line has done its work.
            foreach (var w in Take(6)) yield return w; var foot = Line().PointAt(0); foreach (var w in Go(new Vec3d(foot.X - 2.2, 0, foot.Z + .8))) yield return w; Key("sprint", true); yield return .2; for (int k = 0; k < 6 && Line() != null; k++) { for (int i = 0; i < 5; i++) { Look(Line()?.PointAt(.1) ?? foot); yield return .05; } foreach (var w in Click()) yield return w; yield return .5; } Key("sprint", false); yield return .4;
            Check("rope and grapnel come back into the bag", Line() == null && Rope > 28 && Count("ropewerks:grapnel") + (capi.World.Player.InventoryManager.OffhandHotbarSlot.Itemstack?.Collectible.Code.Path == "grapnel" ? 1 : 0) == 1, $"{(Line() == null ? "" : "the line still hangs, ")}{Rope:0.0} blocks of rope in the bag, told: {told.LastOrDefault()}");
            var t = new Trip(); foreach (var w in Over(false, false, t)) yield return w; Check("home over the new bridge", t.Over && t.Hurt <= 0 && t.Stuck <= 1, $"{Told(t)}");
        }

        /// <summary>The place on a bridge that lies over or under a spot. Steep bays reach less far than level ones, so it is looked for.</summary>
        static double Along(ISpan br, double x)
        {
            var (l, r) = (br.LeftPoints, br.RightPoints); int n = l.Count - 1; double At(int i) => (l[i].X + r[i].X) / 2;
            for (int i = 0; i < n; i++) { double a = At(i), b = At(i + 1); if ((x - a) * (x - b) <= 0 && Math.Abs(b - a) > 1e-6) return (i + (x - a) / (b - a)) / n; }
            return Math.Abs(x - At(0)) < Math.Abs(x - At(n)) ? 0 : 1;
        }
        /// <summary>Where the feet are ten times a second, how high the deck is under them and how steep, and every picture that took long.</summary>
        void Trace()
        {
            double t = 0, last = -1; frames.Each = dt =>
            {
                t += dt; if (t - last < .1 && dt < .2) return; last = t; double x = Me.Pos.X - x0, z = Me.Pos.Z - z0; var br = Bridge; Vec3d deck = null, up = null; bool laid = br != null && br.SampleSurface(Along(br, Me.Pos.X), GameMath.Clamp(z - .5, -1, 1), out deck, out up, out _);
                Log($"  {t:0.00} s ({1000 * dt:0} ms): {x:0.00} along {z:0.00} across {Me.Pos.Y - top - 1:0.00} high, {(Me.OnGround ? "stands" : "in the air")}, {(laid ? $"deck {deck.Y - top - 1:0.00}, {Math.Acos(Math.Min(1, up.Y)) * GameMath.RAD2DEG:0} degrees" : "no deck here")}, keys {string.Join("+", held)}");
            };
        }
        /// <summary>A light deck of three bays, as many as one lays from the bank: does it carry a person who steps onto it, near the posts and further out?</summary>
        IEnumerable<double> Light()
        {
            foreach (var w in Site(14, 10)) yield return w; foreach (var w in Give(("bridgewerks:anchor-north", 4), ("ropewerks:coil-reed*30", 1), ("game:plank-oak", 40))) yield return w; foreach (var w in StringIt(0, 1)) yield return w; if (Bridge == null) { Check("three bays for a person", false, $"no bridge, told: {told.LastOrDefault()}"); yield break; }
            bool fromEast = Me.Pos.X > x0 + gap / 2.0; double side = fromEast ? gap + .5 : .5, step = fromEast ? -1 : 1; foreach (var w in FeedAll(fromEast ? East : West, 2, 3)) yield return w; yield return .5; int bays = Bridge.Planks.Count(p => p); double End() { var br = Bridge; int i = fromEast ? br.Stations - bays : bays; return ((br.LeftPoints[i].X + br.RightPoints[i].X) / 2 - x0 - side) * step; } Log($"{bays} bays laid, they end {End():0.00} from the posts");
            foreach (var w in Way(P(side - step * .9, .5))) yield return w; foreach (double far in new[] { .42, 1.1 })
            {
                Trace(); foreach (var w in Go(P(side + step * far, .5), near: .15)) yield return w; yield return 1.5; frames.Each = null; double x = (Me.Pos.X - x0 - side) * step;
                Check($"a deck of three bays carries a person {far:0.0} from the posts", Me.Pos.Y > top - 1.5 && Me.OnGround && x > -.2 && x < End(), $"{x:0.00} from the posts, {Me.Pos.Z - z0:0.00} across, {Me.Pos.Y - top - 1:0.00} high after 1.5 seconds without a key, the deck ends {End():0.00} out");
            }
            foreach (var w in Shot("b1-three-bays", true)) yield return w;
        }

        /// <summary>The world has been loaded again: is it all still there, and does it still bear?</summary>
        IEnumerable<double> After()
        {
            foreach (var w in Site(0, 10, dig: false)) yield return w; var b = Bridge; Check("after loading the bridge of ten blocks is there", b is { State: SpanState.Intact } && b.Planks.All(p => p), $"{(b == null ? "gone" : $"{b.State}, {b.Planks.Count(p => p)} of {b.Stations} bays, {b.Length:0.0} blocks")}"); if (b == null || !b.Planks.All(p => p)) Log($"nobody walks on it, the deck was not whole before"); else { var t = new Trip(); foreach (var w in Over(true, false, t, _ => Half("a1-loaded-again"))) yield return w; Check("and it still bears", t.Over && t.Hurt <= 0, $"{Told(t)}"); }
        }
        /// <summary>The one that was cut before the world was loaded again.</summary>
        IEnumerable<double> Hangs()
        {
            foreach (var w in Site(6, 10, dig: false)) yield return w; var b = Bridge; Check("the cut one still hangs", b?.State is SpanState.HangingFromA or SpanState.HangingFromB, $"{b?.State.ToString() ?? "gone"}"); Look(P(5, .5, -3)); foreach (var w in Shot("a2-cut-and-loaded")) yield return w;
        }

        /// <summary>Taken down: refused while somebody stands on it, and everything back in the bag afterwards.</summary>
        IEnumerable<double> Down()
        {
            foreach (var w in Site(0, 10, dig: false)) yield return w; if (Bridge is not { } b || !b.Planks.All(p => p)) { Check("there is a whole bridge to take down", false, $"{(Bridge == null ? "none" : $"{Bridge.Planks.Count(p => p)} of {Bridge.Stations} bays")}"); yield break; } int bays = b.Planks.Count(p => p); double rope = b.Length * 2; foreach (var w in Give()) yield return w; foreach (var w in Take(9)) yield return w;
            foreach (var w in Way(P(-1.4, .5), P(4, .5))) yield return w; Look(P(6, .5, .3)); yield return .3; foreach (var w in Click("sprint")) yield return w; yield return .5; Check("not while somebody stands on it", Bridge != null, $"told: {told.LastOrDefault()}");
            foreach (var w in Way(P(-2.4, .5))) yield return w; foreach (var w in OnPost(West, "sprint")) yield return w; yield return .8; Check("from the bank it comes down, and everything is in the bag", Bridge == null && Math.Abs(Rope - rope) < .5 && Count("game:plank") == bays * 2, $"{Rope:0.0} of {rope:0.0} blocks of rope, {Count("game:plank")} of {bays * 2} planks, told: {told.LastOrDefault()}"); foreach (var w in Shot("d1-taken-down", true)) yield return w;
        }

        readonly Counter frames = new();
        sealed class Counter : IRenderer { public Action<float> Each; public double RenderOrder => 0; public int RenderRange => 1; public void Dispose() { } public void OnRenderFrame(float dt, EnumRenderStage stage) => Each?.Invoke(dt); }
    }
}
