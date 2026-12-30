using System;
using System.Collections.Generic;
using System.Linq;
using AtlasCore.Api;
using RopeWerks;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace BridgeWerks
{
    /// <summary>
    /// Both posts of a bank in one piece: joined by a sill on the ground, or by a beam across the top like a door frame. One click sets it, and breaking any part of it takes all of it down.
    /// The outer blocks are bridge posts like any other. So ropes, towers, the load limit and a new rope for a torn one know nothing of it, and need not.
    /// </summary>
    public sealed class PostPair : BlockBehavior
    {
        public PostPair(Block block) : base(block) { }

        /// <summary>The parts of each kind: how far to the side of the middle they stand, and how high. The first one is what a player carries and gets back.</summary>
        static readonly Dictionary<string, (string Part, int Across, int Up)[]> Kinds = new()
        {
            ["doublepost"] = new[] { ("sill", 0, 0), ("left", -1, 0), ("right", 1, 0) },
            ["frame"] = new[] { ("beam", 0, 2), ("left", -1, 0), ("right", 1, 0), ("legleft", -1, 1), ("legright", 1, 1), ("cornerleft", -1, 2), ("cornerright", 1, 2) }
        };

        /// <summary>Which part of which kind a block is, and whether the way through it runs north and south. Its posts stand to the sides of that.</summary>
        static bool Read(Block b, out string kind, out (string Part, int Across, int Up) part, out bool northSouth)
        {
            (kind, part, northSouth) = (null, default, false);
            if (b?.Code is not { Domain: "bridgewerks" } || b.Variant?["part"] is not { } name || !Kinds.TryGetValue(b.FirstCodePart(), out var parts)) return false;
            kind = b.FirstCodePart(); part = parts.FirstOrDefault(p => p.Part == name); northSouth = b.Variant["way"] == "ns"; return part.Part != null;
        }

        static BlockPos Place(BlockPos middle, bool northSouth, int across, int up) => middle.AddCopy(northSouth ? across : 0, up, northSouth ? 0 : across);

        /// <summary>Every part of the piece that this block belongs to and that is still there, this one too. Nothing when it is no part of one.</summary>
        static List<(BlockPos At, string Part)> Parts(IBlockAccessor ba, BlockPos pos, Block b, out bool whole)
        {
            whole = false; var there = new List<(BlockPos, string)>(); if (!Read(b, out string kind, out var own, out bool ns)) return there;
            var middle = Place(pos, ns, -own.Across, -own.Up);
            foreach (var p in Kinds[kind]) { var at = Place(middle, ns, p.Across, p.Up); if (p.Part == own.Part || Read(ba.GetBlock(at), out string k, out var q, out bool way) && k == kind && q.Part == p.Part && way == ns) there.Add((at, p.Part)); }
            whole = there.Count == Kinds[kind].Length; return there;
        }

        /// <summary>The other post of the piece that a post belongs to.</summary>
        internal static BlockPos Other(IBlockAccessor ba, BlockPos post) =>
            ba.GetBlock(post) is BlockAnchor b && Read(b, out _, out var own, out _) ? Parts(ba, post, b, out _).FirstOrDefault(p => p.Part != own.Part && (p.Part == "left" || p.Part == "right")).At : null;

        /// <summary>The post that somebody means who looks at this block: the post itself, or the nearer one of the piece that it is a part of. Nothing for every other block.</summary>
        internal static BlockPos PostOf(IBlockAccessor ba, BlockSelection sel)
        {
            if (sel?.Position is not { } pos) return null; var b = ba.GetBlock(pos); if (b is BlockAnchor) return pos;
            if (!Read(b, out _, out var own, out bool ns)) return null;
            double side = own.Across != 0 ? own.Across : (ns ? sel.HitPosition?.X : sel.HitPosition?.Z) - .5 ?? -1; string near = side > 0 ? "right" : "left";
            var posts = Parts(ba, pos, b, out _).Where(p => p.Part is "left" or "right").ToArray(); return (posts.FirstOrDefault(p => p.Part == near).At ?? posts.FirstOrDefault().At)?.Copy();
        }

        /// <summary>Whether somebody has a post in hand, single or in one piece.</summary>
        internal static bool Carried(ItemStack stack) => stack?.Block is { } b && (b is BlockAnchor || Read(b, out _, out _, out _));

        // ------------------------------------------------------------ setting it

        public override bool TryPlaceBlock(IWorldAccessor world, IPlayer byPlayer, ItemStack itemstack, BlockSelection blockSel, ref EnumHandling handling, ref string failureCode)
        {
            handling = EnumHandling.PreventDefault; if (!Read(block, out string kind, out _, out _) || byPlayer?.Entity == null || blockSel?.Position is not { } middle) return false;
            // One walks through it the way one looks when it is set.
            double yaw = byPlayer.Entity.Pos.Yaw, dx = Math.Sin(yaw), dz = Math.Cos(yaw); bool ns = Math.Abs(dz) >= Math.Abs(dx); var ba = world.BlockAccessor;
            var parts = Kinds[kind].Select(p => (At: Place(middle, ns, p.Across, p.Up), p.Part, Block: world.GetBlock(new AssetLocation("bridgewerks", $"{kind}-{p.Part}-{(ns ? "ns" : "we")}")))).ToArray();
            foreach (var p in parts)
            {
                var there = blockSel.Clone(); there.Position = p.At;
                if (p.Block == null || !p.Block.CanPlaceBlock(world, byPlayer, there, ref failureCode)) return false;
            }
            // Its posts carry a bridge, so both of them stand on something. Left and right are said as the player sees them.
            bool Stands(string part) { var p = parts.First(q => q.Part == part); var under = p.At.DownCopy(); return ba.GetBlock(under).CanAttachBlockAt(ba, p.Block, under, BlockFacing.UP); }
            bool left = Stands("left"), right = Stands("right"), seenTurned = ns ? dz > 0 : dx < 0;
            if (!left || !right) { failureCode = "bridgewerks-ground-" + (!left && !right ? "both" : left == seenTurned ? "left" : "right"); return false; }
            foreach (var p in parts) ba.SetBlock(p.Block.BlockId, p.At, itemstack);
            return true;
        }

        // ------------------------------------------------------------ taking it down

        /// <summary>A whole piece comes back as one, from its first part. Of one that has lost a part, for instance to a landslide, each post that is left is a single post. So nothing is ever got twice.</summary>
        static ItemStack[] Back(IWorldAccessor world, string kind, string part, bool whole)
        {
            var what = whole ? part == Kinds[kind][0].Part ? Piece(world, kind) : null : part is "left" or "right" ? world.GetBlock(new AssetLocation("bridgewerks:anchor-north")) : null;
            return what == null ? Array.Empty<ItemStack>() : new[] { new ItemStack(what) };
        }

        static Block Piece(IWorldAccessor world, string kind) => world.GetBlock(new AssetLocation("bridgewerks", $"{kind}-{Kinds[kind][0].Part}-ns"));

        public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, ref float dropChanceMultiplier, ref EnumHandling handling)
        {
            handling = EnumHandling.PreventDefault; if (!Read(block, out string kind, out var own, out _)) return Array.Empty<ItemStack>();
            Parts(world.BlockAccessor, pos, block, out bool whole); return Back(world, kind, own.Part, whole);
        }

        /// <summary>What the game does with a reinforced block, or nothing when this place is not reinforced.</summary>
        BlockBehaviorReinforcable Reinforced(IWorldAccessor world, BlockPos at) => world.Api.ModLoader.GetModSystem<ModSystemBlockReinforcement>()?.IsReinforced(at) == true ? block.BlockBehaviors.OfType<BlockBehaviorReinforcable>().FirstOrDefault() : null;

        /// <summary>What a player may not break stays standing: the parts on land of somebody else. Aboard a ship nobody claims land.</summary>
        static bool MayBreak(IWorldAccessor world, IPlayer by, BlockPos at) => by == null || at.dimension != 0 || world.Claims.TestAccess(by, at, EnumBlockAccessFlags.BuildOrBreak) == EnumWorldAccessResponse.Granted;

        public override void OnBlockBroken(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier, ref EnumHandling handling)
        {
            // The game asks whether a block is reinforced only after this. So the part that is hit is left to it.
            if (byPlayer != null && Reinforced(world, pos) != null) return;
            handling = EnumHandling.PreventDefault; if (!Read(block, out string kind, out _, out _)) return; var ba = world.BlockAccessor;
            var parts = Parts(ba, pos, block, out bool whole); int all = parts.Count; parts.RemoveAll(p => !p.At.Equals(pos) && !MayBreak(world, byPlayer, p.At)); whole &= parts.Count == all;
            // Another part that is reinforced takes the blow for all of them.
            if (byPlayer != null) foreach (var p in parts) if (Reinforced(world, p.At) is { } strong) { strong.OnBlockBroken(world, p.At, byPlayer, dropQuantityMultiplier, ref handling); handling = EnumHandling.PreventDefault; ba.MarkBlockDirty(pos); return; }
            if (world.Side == EnumAppSide.Server)
            {
                if (byPlayer == null || byPlayer.WorldData.CurrentGameMode != EnumGameMode.Creative) foreach (var stack in parts.SelectMany(p => Back(world, kind, p.Part, whole))) world.SpawnItemEntity(stack, pos);
                if (block.Sounds != null) world.PlaySoundAt(block.Sounds.GetBreakSound(byPlayer), pos, 0, byPlayer);
            }
            foreach (var p in parts) { ba.GetBlock(p.At).SpawnBlockBrokenParticles(p.At, byPlayer); ba.SetBlock(0, p.At); }
        }

        /// <summary>
        /// What is blown up takes the rest with it, unless a part of it is reinforced: that one takes the blow, and then nothing falls. The first part alone may come back, like every block.
        /// The blocks ask this themselves. A behaviour cannot say no to powder: the next one in the row says yes again.
        /// </summary>
        internal static bool Spared(Block block, IWorldAccessor world, BlockPos pos, BlockPos explosionCenter, EnumBlastType blastType)
        {
            if (block.GetBehavior<PostPair>() is not { } own || own.Reinforced(world, pos) != null) return false; var parts = Parts(world.BlockAccessor, pos, block, out _);
            foreach (var p in parts) if (own.Reinforced(world, p.At) is { } strong) { var handling = EnumHandling.PassThrough; strong.OnBlockExploded(world, p.At, explosionCenter, blastType, ref handling); return true; }
            foreach (var p in parts) if (!p.At.Equals(pos)) world.BulkBlockAccessor.SetBlock(0, p.At);
            return false;
        }

        /// <summary>A ship that has turned is put down turned, and then every part has to say what it is there. The sides are named after west or north, so in half of the cases left and right change places.</summary>
        public override AssetLocation GetRotatedBlockCode(int angle, ref EnumHandling handling)
        {
            int turns = GameMath.Mod(angle / 90, 4); if (!Read(block, out string kind, out var own, out bool ns) || turns == 0) return base.GetRotatedBlockCode(angle, ref handling);
            // A quarter turn to the right takes west to north, and north to east.
            bool other = turns == 2 || turns == 1 && !ns || turns == 3 && ns, along = turns == 2 ? ns : !ns; string part = !other ? own.Part : own.Part.EndsWith("left") ? own.Part[..^4] + "right" : own.Part.EndsWith("right") ? own.Part[..^5] + "left" : own.Part;
            handling = EnumHandling.PreventDefault; return new AssetLocation("bridgewerks", $"{kind}-{part}-{(along ? "ns" : "we")}");
        }

        public override ItemStack OnPickBlock(IWorldAccessor world, BlockPos pos, ref EnumHandling handling)
        {
            if (!Read(block, out string kind, out _, out _) || Piece(world, kind) is not { } piece) return base.OnPickBlock(world, pos, ref handling);
            handling = EnumHandling.PreventDefault; return new ItemStack(piece);
        }

        // ------------------------------------------------------------ sill, legs and beam answer like the post beside them

        bool Post(IWorldAccessor world, BlockSelection sel, out BlockSelection at)
        {
            at = null; if (block is BlockAnchor || PostOf(world.BlockAccessor, sel) is not { } post) return false;
            at = sel.Clone(); at.Position = post; return true;
        }

        /// <summary>Ties the coil in the hand to the top of that post, as RopeWerks ties it anywhere: a fresh one, or the other end of one that is tied already.</summary>
        internal static void TieAt(ICoreAPI api, IServerPlayer by, BlockSelection post)
        {
            var at = post.Clone(); at.Face = BlockFacing.UP; at.HitPosition = new Vec3d(.5, .8, .5);
            if (by.InventoryManager.ActiveHotbarSlot is { Itemstack.Collectible: ItemCoil } slot) api.ModLoader.GetModSystem<RopeSystem>()?.Tie(by, slot, at);
        }

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel, ref EnumHandling handling)
        {
            if (!Post(world, blockSel, out var at)) return base.OnBlockInteractStart(world, byPlayer, blockSel, ref handling);
            handling = EnumHandling.PreventDefault; if (world.BlockAccessor.GetBlock(at.Position).OnBlockInteractStart(world, byPlayer, at)) return true;
            // The other end of a rope that is tied by hand goes to the post as well, for there a bridge looks for it. Its first end comes by BridgeView, for with Shift nobody asks this block.
            // With Shift it is thrown. Behind a grapnel the button hauls until that holds, and with Ctrl it is shaken loose. From afar, in creative mode, it is thrown too. All of that is for RopeWerks.
            if (ItemCoil.RopeOf(byPlayer?.InventoryManager?.ActiveHotbarSlot?.Itemstack) is not { } id || byPlayer.Entity?.Controls is not { } keys || keys.Sneak || keys.ShiftKey || world.Api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) == false || raw is not IAtlasPhysicsApi atlas) return false;
            if (atlas.GetRope(id) is { } rope && HookOps.HasToken(rope.Note, "grapnelA") && (rope.A.Tie == RopeTie.Loose || keys.CtrlKey || keys.Sprint && !keys.TriesToMove)) return false;
            var eye = (atlas.PosInWorld(byPlayer.Entity) ?? byPlayer.Entity.Pos).XYZ.Add(byPlayer.Entity.LocalEyePos.X, byPlayer.Entity.LocalEyePos.Y, byPlayer.Entity.LocalEyePos.Z); var hit = blockSel.HitPosition ?? new Vec3d(.5, .5, .5);
            var there = atlas.TryFindAboard(blockSel.Position, out var ship, out var cell) ? ship.LocalToWorld(new Vec3d(cell.X + hit.X, cell.Y + hit.Y, cell.Z + hit.Z)) : new Vec3d(blockSel.Position.X + hit.X, blockSel.Position.InternalY + hit.Y, blockSel.Position.Z + hit.Z);
            if (there.DistanceTo(eye) >= RopeSystem.Reach) return false;
            if (byPlayer is IServerPlayer by) TieAt(world.Api, by, at);
            return true;
        }

        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer forPlayer, ref EnumHandling handling)
        {
            if (!Post(world, selection, out var at)) return base.GetPlacedBlockInteractionHelp(world, selection, forPlayer, ref handling);
            handling = EnumHandling.PassThrough; return world.BlockAccessor.GetBlock(at.Position).GetPlacedBlockInteractionHelp(world, at, forPlayer);
        }

        public override string GetPlacedBlockInfo(IWorldAccessor world, BlockPos pos, IPlayer forPlayer) =>
            Post(world, new BlockSelection { Position = pos, HitPosition = new Vec3d(.5, .5, .5) }, out var at) ? world.BlockAccessor.GetBlock(at.Position).GetPlacedBlockInfo(world, at.Position, forPlayer) : "";

        public override string GetHeldBlockInfo(IWorldAccessor world, ItemSlot inSlot) => Read(block, out string kind, out _, out _) ? Lang.Get("bridgewerks:held-" + kind) + "\n" : "";
    }

    /// <summary>What joins the two posts of a piece: sill, legs, corners and beam.</summary>
    public sealed class BlockPairPart : Block
    {
        public override void OnBlockExploded(IWorldAccessor world, BlockPos pos, BlockPos explosionCenter, EnumBlastType blastType, string ignitedByPlayerUid) { if (!PostPair.Spared(this, world, pos, explosionCenter, blastType)) base.OnBlockExploded(world, pos, explosionCenter, blastType, ignitedByPlayerUid); }
    }
}
