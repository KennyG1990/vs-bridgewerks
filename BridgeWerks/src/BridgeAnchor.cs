using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AtlasCore.Api;
using RopeWerks;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace BridgeWerks
{
    /// <summary>Bridge Anchor Post and Cliff/Hull Eyebolt block: right-click with RopeWerks coils to string cables, with deck materials to feed across, or Ctrl+RMB to dismantle empty bridges.
    /// A tower stands on its posts, and Atlas Core takes a post as thin as it is, .48. What its foot bears is said in the block types, as "atlasStrength": 545 there is 240 kNm,
    /// what a post bore before Atlas Core asked how thick it is, so that no tower falls that stood. It is more than a steel chain of 25 t tied to its top asks for, 191 kNm, and 22 % of what solid timber of this thickness bears.</summary>
    public sealed class BlockAnchor : Block
    {
        public bool IsEyebolt => Code?.Path?.StartsWith("eyebolt", StringComparison.Ordinal) == true;

        /// <summary>A post that belongs to a piece takes the rest of it along, or is spared with it.</summary>
        public override void OnBlockExploded(IWorldAccessor world, BlockPos pos, BlockPos explosionCenter, EnumBlastType blastType, string ignitedByPlayerUid) { if (!PostPair.Spared(this, world, pos, explosionCenter, blastType)) base.OnBlockExploded(world, pos, explosionCenter, blastType, ignitedByPlayerUid); }

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer by, BlockSelection sel)
        {
            if (sel?.Position == null || by?.Entity == null) return false;
            var slot = by.InventoryManager?.ActiveHotbarSlot;
            var stack = slot?.Itemstack;

            // Allow regular RopeWerks ropes that are already tied to another block to tie onto an anchor post normally.
            bool hasFreeCoil = stack?.Collectible is ItemCoil && ItemCoil.RopeOf(stack) == null;
            // With Shift a fresh coil is tied here as RopeWerks ties it anywhere, and its other end stays in the hand.
            if (hasFreeCoil && (by.Entity.Controls.ShiftKey || by.Entity.Controls.Sneak)) return false;
            bool hasDeck = DeckMaterial.TryMatch(stack, out _);
            bool emptyHand = stack == null;
            if (!hasFreeCoil && !hasDeck && !emptyHand) return false;

            if (world.Side == EnumAppSide.Server && by is IServerPlayer sp)
            {
                var sys = world.Api.ModLoader.GetModSystem<BridgeSystem>();
                if (sys == null) return false;
                bool ctrl = by.Entity.Controls.CtrlKey || by.Entity.Controls.Sprint;
                bool sneak = by.Entity.Controls.Sneak;
                if (hasFreeCoil) return sys.OnAnchorCoil(sp, slot, sel, ctrl);
                if (hasDeck) return sys.OnAnchorFeedDeck(sp, slot, sel);
                if (ctrl) return sys.OnAnchorDismantle(sp, sel);
                return sys.OnAnchorTune(sp, sel, sneak);
            }
            return true;
        }

        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection sel, IPlayer by)
        {
            return new[]
            {
                new WorldInteraction { ActionLangCode = "bridgewerks:hint-anchor-string", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "bridgewerks:hint-anchor-tie", HotKeyCode = "shift", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "bridgewerks:hint-anchor-feed", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "bridgewerks:hint-anchor-tune", MouseButton = EnumMouseButton.Right, RequireFreeHand = true },
                new WorldInteraction { ActionLangCode = "bridgewerks:hint-anchor-dismantle", HotKeyCode = "ctrl", MouseButton = EnumMouseButton.Right, RequireFreeHand = true }
            };
        }
    }

    /// <summary>Anchor block entity: says what hangs at the post and how much it bears.</summary>
    public sealed class AnchorEntity : BlockEntity
    {
        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
        {
            base.GetBlockInfo(forPlayer, dsc);
            if (Api == null) return;
            var atlas = Api.ObjectCache.TryGetValue("atlasphysics.api", out var raw) ? raw as IAtlasPhysicsApi : null;
            if (atlas == null) return;

            var attached = BridgeSystem.FindSpansAt(atlas, Pos).ToList();
            if (attached.Count == 0)
            {
                var ropes = BridgeSystem.RopesAt(atlas, Api.World, Pos).ToList();
                foreach (var r in ropes) if (Api.World.GetItem(new AssetLocation(r.Spec.Kind)) is ItemCoil c) dsc.AppendLine(c.GetHeldItemName(c.Roll(r.Full, c.StrandsOf(r), HookOps.HasSplice(r, false) && HookOps.HasSplice(r, true))));
                // The second one may be tied to the other post of this bank.
                var beside = BridgeSystem.SecondPost(Api.World.BlockAccessor, Pos);
                int all = ropes.Concat(BridgeSystem.RopesAt(atlas, Api.World, beside)).DistinctBy(r => r.Id).Count();
                dsc.AppendLine(Lang.Get(ropes.Count == 0 ? "bridgewerks:hint-anchor-string" : all == 1 ? "bridgewerks:info-one-rope" : "bridgewerks:info-more-ropes"));
                if (beside == null) dsc.AppendLine(Lang.Get("bridgewerks:info-one-post"));
                return;
            }
            foreach (var sp in attached) Describe(sp, dsc);
        }

        internal static string Kilos(double kg) => kg < 1000 ? Lang.Get("bridgewerks:kg", kg.ToString("0")) : Lang.Get("bridgewerks:tonnes", (kg / 1000).ToString("0.0#"));

        /// <summary>What a rigger wants to know: how far, how deep it hangs, what the deck weighs, how hard the ropes pull, and how much it bears.</summary>
        void Describe(ISpan sp, StringBuilder dsc)
        {
            var meta = SpanMeta.Unpack(sp.Note);
            string style = sp.Spec.Style switch { SpanStyle.VBridge => "vbridge", SpanStyle.Suspension => meta.Truss ? "grand" : "suspension", _ => "deck" };
            var hung = Rigger.Look(sp);
            // Down at one bank it spans nothing, and what is left of its towers bears nothing of it.
            bool down = sp.State is SpanState.HangingFromA or SpanState.HangingFromB or SpanState.Collapsed;
            dsc.AppendLine(down ? Lang.Get("bridgewerks:info-down", Lang.Get("bridgewerks:style-" + style)) : Lang.Get("bridgewerks:info-span", Lang.Get("bridgewerks:style-" + style), hung.Span.ToString("0.#"), Rigger.Sag(sp).ToString("0.0")));
            if (sp.Spec.Style != SpanStyle.VBridge) dsc.AppendLine(Lang.Get("bridgewerks:info-deck", sp.Planks.Count(p => p), sp.Stations, Kilos(hung.DeadKg)));
            if (sp.MainSag > 0 && !down) dsc.AppendLine(Lang.Get("bridgewerks:info-main", sp.MainSag.ToString("0.0")));
            if (sp.TowerUse.Count == 4 && !down)
            {
                if (Rigger.Slung(sp) != (true, true)) dsc.AppendLine(Lang.Get("bridgewerks:info-tower-gone"));
                double used = Enumerable.Range(0, 4).Where(sp.TowerHolds).Select(k => sp.TowerUse[k]).DefaultIfEmpty(0).Max(); if (used > .005) dsc.AppendLine(Lang.Get("bridgewerks:info-towers", Math.Ceiling(Math.Min(used, 1) * 100).ToString("0")));
            }
            string rope = sp.Spec.Cable?.Chain == true ? "chain" : meta.Spliced ? "spliced" : "knotted";
            dsc.AppendLine(Lang.Get("bridgewerks:info-pull-" + rope, Kilos(sp.Tension / Rigger.Gravity), Kilos(hung.Breaks / Rigger.Gravity), Math.Round(sp.Strain * 100).ToString("0")));
            if (down) return;
            if (sp.State != SpanState.Intact) { dsc.AppendLine(Lang.Get(sp.State is SpanState.LeftCut or SpanState.RightCut && sp.Spec.Style != SpanStyle.VBridge ? "bridgewerks:info-torn-one" : "bridgewerks:info-torn")); return; }
            double bears = Math.Floor(Rigger.Limit(sp, meta, Api.World.BlockAccessor.GetWindSpeedAt(sp.LeftPoints[sp.LeftPoints.Count / 2]).Length() * 15) / 10) * 10;
            dsc.AppendLine(bears < 10 ? Lang.Get("bridgewerks:info-bears-nothing") : Lang.Get("bridgewerks:info-bears" + (Rigger.Slung(sp) == (true, true) ? "-towers" : ""), Kilos(bears), Kilos(Math.Floor(Rigger.Moving(bears, Rigger.Slung(sp) == (true, true)) / 10) * 10)));
        }
    }

    /// <summary>Suspension Tower Saddle placed atop cliff or pier towers above bridge anchors to carry overhead main cables.</summary>
    public class BlockSaddle : Block
    {
        public virtual bool IsGrand => false;
        public virtual string Paint => "iron";
        public virtual double CableSeatY => 0.65;
    }

    /// <summary>Monumental Grand Cable Saddle crowning Art Deco suspension towers (supports 2..64 block tower height, painted trusses, and sweeping backstays).</summary>
    public sealed class BlockGrandSaddle : BlockSaddle
    {
        public override bool IsGrand => true;
        public override string Paint => Variant != null && Variant.TryGetValue("paint", out var p) ? p : "iron";
        public override double CableSeatY => 0.72;

        public override string GetPlacedBlockInfo(IWorldAccessor world, BlockPos pos, IPlayer forPlayer)
        {
            string baseInfo = base.GetPlacedBlockInfo(world, pos, forPlayer);
            return string.IsNullOrEmpty(baseInfo)
                ? Lang.Get("bridgewerks:hint-grandsaddle-info", Paint)
                : baseInfo + "\n" + Lang.Get("bridgewerks:hint-grandsaddle-info", Paint);
        }
    }

    /// <summary>Massive shoreline granite & iron ground cable anchorage receiving sweeping diagonal suspension backstays.</summary>
    public sealed class BlockAnchorage : Block
    {
        public override string GetPlacedBlockInfo(IWorldAccessor world, BlockPos pos, IPlayer forPlayer)
        {
            string baseInfo = base.GetPlacedBlockInfo(world, pos, forPlayer);
            return string.IsNullOrEmpty(baseInfo)
                ? Lang.Get("bridgewerks:hint-anchorage-info")
                : baseInfo + "\n" + Lang.Get("bridgewerks:hint-anchorage-info");
        }
    }
}
