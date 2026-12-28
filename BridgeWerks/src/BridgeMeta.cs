using System;
using System.Collections.Generic;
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
