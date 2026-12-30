using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Vintagestory.API.Common;

namespace BridgeWerks
{
    /// <summary>Compact metadata persisted inside ISpan.Note so deck materials, coil recovery, suspension towers, backstays, trusses, and lanterns survive saves & sync.</summary>
    public sealed class SpanMeta
    {
        public string DeckKind { get; set; } = "plank";       // "plank", "bamboo", "log", "stone", "grate", "vbridge"
        public string DeckTexture { get; set; } = "game:block/wood/planks/oak1";
        public string DeckItemCode { get; set; } = "game:plank-oak";
        public string CoilCode { get; set; } = "ropewerks:coil-flax";
        public int CoilStrands { get; set; } = 1;
        public double CoilBlocksPerSide { get; set; } = 10.0;
        public bool Stepped { get; set; }
        /// <summary>Optional 4 tower saddle world coords [ax,ay,az, arx,ary,arz, bx,by,bz, brx,bry,brz] for rendering overhead suspension cables & hangers.</summary>
        public double[] Towers { get; set; }
        /// <summary>Optional 4 shoreline ground anchorage world coords [bAL, bAR, bBL, bBR] for sweeping diagonal backstays.</summary>
        public double[] Backstays { get; set; }
        /// <summary>Monumental paint/material theme ("vermilion", "iron", "weathered", "timber") controlling stiffening truss & cable clamps.</summary>
        public string Paint { get; set; }
        /// <summary>True on grand suspension bridges to render the painted under-deck Warren stiffening truss & cable-band clamps.</summary>
        public bool Truss { get; set; }
        /// <summary>Station indices where players hung glowing Vintage Story lanterns along the handrails.</summary>
        public List<int> Lanterns { get; set; }
        /// <summary>Item/block code of the hung bridge lantern for clean recovery on take/dismantle.</summary>
        public string LanternItemCode { get; set; }
        /// <summary>Preserved VS lantern material/lining/glass attributes ("iron|plain|quartz") so returned lanterns render cleanly.</summary>
        public string LanternAttrs { get; set; }
        /// <summary>Exact item count consumed per lashed deck section (for accurate recovery on pry/dismantle).</summary>
        public int ItemsPerSlat { get; set; } = 2;
        /// <summary>The cables were strung with rope whose ends were spliced.</summary>
        public bool Spliced { get; set; }
        /// <summary>Everything the deck is made of, and for each bay one letter: 'a' for the first of them, 'b' for the second, '-' for a hole. Bridges from before have neither and are of one kind.</summary>
        public List<DeckLot> Lots { get; set; }
        public string Bays { get; set; }

        /// <summary>What lies in a bay, or nothing.</summary>
        public DeckLot LotAt(int bay, bool[] planks)
        {
            if (planks == null || bay < 0 || bay >= planks.Length || !planks[bay]) return null;
            if (Lots is not { Count: > 0 } || string.IsNullOrEmpty(Bays)) return new DeckLot { Kind = DeckKind, Texture = DeckTexture, Item = DeckItemCode, Per = ItemsPerSlat };
            int k = bay < Bays.Length ? Bays[bay] - 'a' : -1;
            return k >= 0 && k < Lots.Count ? Lots[k] : null;
        }

        /// <summary>Which bays were laid by somebody.</summary>
        public bool[] Laid() => Bays.Select(c => c != '-').ToArray();

        /// <summary>Writes down every bay of a bridge from before, which only knows one kind of deck. It weighs what the span says.</summary>
        public void Know(bool[] planks, double kgPerBlock)
        {
            if (Lots is { Count: > 0 } && !string.IsNullOrEmpty(Bays)) return;
            Lots = new List<DeckLot> { new() { Kind = DeckKind, Texture = DeckTexture, Item = DeckItemCode, Per = ItemsPerSlat, Kg = kgPerBlock } };
            Bays = string.Concat(planks.Select(p => p ? 'a' : '-'));
        }

        public void Lay(int bay, DeckLot lot)
        {
            int k = Lots.FindIndex(l => l.Item == lot.Item && l.Per == lot.Per);
            if (k < 0)
            {
                // Something new: in the place of a kind that no bay is made of any more, or behind the others.
                for (k = 0; k < Lots.Count && Bays.Contains((char)('a' + k)); k++) { }
                if (k < Lots.Count) Lots[k] = lot; else Lots.Add(lot);
            }
            Write(bay, (char)('a' + k));
        }

        public void Lift(int bay) => Write(bay, '-');
        void Write(int bay, char what) { var row = Bays.ToCharArray(); row[bay] = what; Bays = new string(row); }

        /// <summary>What a block of the laid deck weighs on average. The physics knows one weight for all bays, so the whole deck weighs what it should.</summary>
        public double MeanKg(bool[] planks)
        {
            double sum = 0; int n = 0;
            for (int i = 0; i < planks.Length; i++) if (LotAt(i, planks) is { } lot) { sum += lot.Kg; n++; }
            return n == 0 ? 0 : sum / n;
        }

        /// <summary>The kinds of lanterns that hang here, each as its code and its material, lining and glass, and for each of <see cref="Lanterns"/> which of them it is. Bridges from before have one kind.</summary>
        public List<string> LampKinds { get; set; }
        public List<int> LampKind { get; set; }

        public void HangLamp(int bay, string code, string attrs)
        {
            Lanterns ??= new List<int>(); Lamps();
            string kind = code + "\n" + attrs; int k = LampKinds.IndexOf(kind); if (k < 0) { k = LampKinds.Count; LampKinds.Add(kind); }
            int at = Lanterns.FindIndex(b => b > bay); if (at < 0) at = Lanterns.Count;
            Lanterns.Insert(at, bay); LampKind.Insert(at, k);
            (LanternItemCode, LanternAttrs) = (code, attrs);
        }

        /// <summary>Takes the lantern of a bay down and says which it was. Nothing if none hangs there.</summary>
        public (string Code, string Attrs)? TakeLamp(int bay)
        {
            int at = Lanterns?.IndexOf(bay) ?? -1; if (at < 0) return null;
            Lamps(); var kind = LampKinds[LampKind[at]].Split('\n');
            Lanterns.RemoveAt(at); LampKind.RemoveAt(at);
            if (Lanterns.Count == 0) (Lanterns, LampKinds, LampKind) = (null, null, null);
            return (kind[0], kind[1]);
        }

        void Lamps()
        {
            if (LampKinds != null && LampKind?.Count == Lanterns.Count) return;
            LampKinds = new List<string>(); LampKind = Lanterns.Select(_ => 0).ToList();
            if (Lanterns.Count > 0) LampKinds.Add(LanternItemCode + "\n" + LanternAttrs);
        }

        static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        };

        public string Pack() => JsonSerializer.Serialize(this, JsonOpts);

        public static SpanMeta Unpack(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw[0] != '{') return new SpanMeta();
            try { return JsonSerializer.Deserialize<SpanMeta>(raw, JsonOpts) ?? new SpanMeta(); }
            catch { return new SpanMeta(); }
        }

        public static string PaintTexture(string paint) => paint switch
        {
            "vermilion" => "bridgewerks:block/metal/vermilion",
            "weathered" => "bridgewerks:block/metal/weathered",
            "timber" => "game:block/wood/debarked/oak",
            _ => "bridgewerks:block/metal/gunmetal"
        };
    }

    /// <summary>One thing decks are laid with: how it looks, which item it is, how many of them lie in a bay, and what a block of it weighs at the width of this bridge.</summary>
    public sealed class DeckLot
    {
        public string Kind { get; set; }
        public string Texture { get; set; }
        public string Item { get; set; }
        public int Per { get; set; } = 1;
        public double Kg { get; set; }
    }

    public readonly struct DeckMaterial
    {
        public readonly string Kind;
        public readonly string Texture;
        public readonly string ItemCode;
        public readonly double KgPerBlock;
        public readonly int BaseItemsPerSlat;

        public DeckMaterial(string kind, string texture, string itemCode, double kgPerBlock, int baseItemsPerSlat)
            => (Kind, Texture, ItemCode, KgPerBlock, BaseItemsPerSlat) = (kind, texture, itemCode, kgPerBlock, baseItemsPerSlat);

        public static bool IsLantern(ItemStack stack)
        {
            string path = stack?.Collectible?.Code?.Path;
            return !string.IsNullOrEmpty(path) && path.StartsWith("lantern-", StringComparison.Ordinal);
        }

        /// <summary>Matches planks, bamboo, logs, firewood, stone masonry, or iron/steel plates held by the player and maps them to authentic VS textures and weights.</summary>
        public static bool TryMatch(ItemStack stack, out DeckMaterial mat)
        {
            mat = default;
            if (stack?.Collectible?.Code is not { } code) return false;
            string path = code.Path ?? "";
            string full = code.ToString();

            if (path.StartsWith("plank-", StringComparison.Ordinal))
            {
                string wood = path.Substring("plank-".Length);
                string tex = wood == "aged" ? "game:block/wood/planks/aged/generic1" : $"game:block/wood/planks/{wood}1";
                mat = new DeckMaterial("plank", tex, full, 18.0, 2);
                return true;
            }
            if (path.StartsWith("bamboostakes", StringComparison.Ordinal) || path.Contains("bamboo", StringComparison.Ordinal))
            {
                mat = new DeckMaterial("bamboo", "game:block/wood/bamboo/brown-side", full, 9.0, 2);
                return true;
            }
            if (path.StartsWith("log-", StringComparison.Ordinal) || path.StartsWith("debarkedlog-", StringComparison.Ordinal))
            {
                string[] parts = path.Split('-');
                string wood = parts.Length >= 3 ? parts[2] : (parts.Length >= 2 ? parts[1] : "oak");
                if (wood is "placed" or "grown" or "ud" or "ns" or "we" or "resin") wood = "oak";
                mat = new DeckMaterial("log", $"game:block/wood/debarked/{wood}", full, 32.0, 1);
                return true;
            }
            if (path == "firewood")
            {
                mat = new DeckMaterial("log", "game:block/wood/debarked/oak", full, 16.0, 2);
                return true;
            }
            // P05 Stone Masonry Roadways (stone bricks, cobblestone, polished rock, stone paths)
            if (path.StartsWith("stonebricks-", StringComparison.Ordinal))
            {
                string rock = path.Substring("stonebricks-".Length);
                mat = new DeckMaterial("stone", $"game:block/stone/brick/{rock}1", full, 40.0, 1);
                return true;
            }
            if (path.StartsWith("stonebrick-", StringComparison.Ordinal))
            {
                string rock = path.Substring("stonebrick-".Length);
                mat = new DeckMaterial("stone", $"game:block/stone/brick/{rock}1", full, 40.0, 2);
                return true;
            }
            if (path.StartsWith("cobblestone-", StringComparison.Ordinal))
            {
                string rock = path.Substring("cobblestone-".Length);
                mat = new DeckMaterial("stone", $"game:block/stone/cobblestone/{rock}1", full, 38.0, 1);
                return true;
            }
            if (path.StartsWith("rockpolished-", StringComparison.Ordinal))
            {
                string rock = path.Substring("rockpolished-".Length);
                mat = new DeckMaterial("stone", $"game:block/stone/polishedrock/{rock}", full, 42.0, 1);
                return true;
            }
            if (path.StartsWith("stonepath", StringComparison.Ordinal))
            {
                mat = new DeckMaterial("stone", "game:block/stone/path/normal1", full, 34.0, 1);
                return true;
            }
            // P05 Industrial Riveted Steel Deck Grating (iron/steel/metal plates)
            if (path.StartsWith("metalplate-", StringComparison.Ordinal))
            {
                mat = new DeckMaterial("grate", "bridgewerks:block/metal/grate", full, 24.0, 1);
                return true;
            }
            return false;
        }
    }
}
