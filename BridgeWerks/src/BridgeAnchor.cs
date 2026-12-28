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
    /// <summary>Bridge Anchor Post and Cliff/Hull Eyebolt block: right-click with RopeWerks coils to string cables, with planks to feed slats across, or Ctrl+RMB to dismantle empty bridges.</summary>
    public sealed class BlockAnchor : Block
    {
        public bool IsEyebolt => Code?.Path?.StartsWith("eyebolt", StringComparison.Ordinal) == true;

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer by, BlockSelection sel)
        {
            if (sel?.Position == null || by?.Entity == null) return false;
            var slot = by.InventoryManager?.ActiveHotbarSlot;
            var stack = slot?.Itemstack;

            // Allow regular RopeWerks ropes that are already tied to another block to tie onto an anchor post normally.
            bool hasFreeCoil = stack?.Collectible is ItemCoil && ItemCoil.RopeOf(stack) == null;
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
                new WorldInteraction { ActionLangCode = "bridgewerks:hint-anchor-feed", MouseButton = EnumMouseButton.Right },
                new WorldInteraction { ActionLangCode = "bridgewerks:hint-anchor-tune", MouseButton = EnumMouseButton.Right, RequireFreeHand = true },
                new WorldInteraction { ActionLangCode = "bridgewerks:hint-anchor-dismantle", HotKeyCode = "ctrl", MouseButton = EnumMouseButton.Right, RequireFreeHand = true }
            };
        }
    }

    /// <summary>Anchor block entity: displays attached span info (length, slat count, load kg, strain %) in the block info HUD.</summary>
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
                dsc.AppendLine(Lang.Get("bridgewerks:hint-anchor-string"));
                return;
            }
            foreach (var sp in attached)
            {
                int planked = sp.Planks.Count(p => p);
                string styleName = sp.Spec.Style switch
                {
                    SpanStyle.VBridge => "Tibetan V-Bridge",
                    SpanStyle.Suspension => "Suspension Bridge",
                    _ => "Rope Bridge"
                };
                dsc.AppendLine(Lang.Get("bridgewerks:hint-span-info",
                    styleName,
                    sp.Length.ToString("0.#"),
                    planked,
                    sp.Stations,
                    (sp.Tension / 9.81).ToString("0"),
                    Math.Round(sp.Strain * 100).ToString("0")));
            }
        }
    }

    /// <summary>Suspension Tower Saddle placed atop cliff or pier towers directly above bridge anchors to carry overhead main cables.</summary>
    public sealed class BlockSaddle : Block
    {
    }
}
