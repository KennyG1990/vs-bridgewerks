using System;
using System.Text.Json;
using Vintagestory.API.Common;

namespace BridgeWerks
{
    /// <summary>Compact metadata persisted inside ISpan.Note so wood/bamboo textures, coil recovery, and suspension towers survive saves & sync.</summary>
    public sealed class SpanMeta
    {
        public string DeckKind { get; set; } = "plank";       // "plank", "bamboo", "log"
        public string DeckTexture { get; set; } = "game:block/wood/planks/oak1";
        public string DeckItemCode { get; set; } = "game:plank-oak";
        public string CoilCode { get; set; } = "ropewerks:coil-flax";
        public int CoilStrands { get; set; } = 1;
        public double CoilBlocksPerSide { get; set; } = 10.0;
        public bool Stepped { get; set; }
        /// <summary>Optional 4 tower saddle world coords [ax,ay,az, arx,ary,arz, bx,by,bz, brx,bry,brz] for rendering overhead suspension cables & hangers.</summary>
        public double[] Towers { get; set; }
        /// <summary>Exact wood/material plank count consumed per lashed slat (for accurate recovery on pry/dismantle).</summary>
        public int ItemsPerSlat { get; set; } = 2;

        static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

        public string Pack() => JsonSerializer.Serialize(this, JsonOpts);

        public static SpanMeta Unpack(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw[0] != '{') return new SpanMeta();
            try { return JsonSerializer.Deserialize<SpanMeta>(raw, JsonOpts) ?? new SpanMeta(); }
            catch { return new SpanMeta(); }
        }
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

        /// <summary>Matches wood planks, bamboo stakes, or logs held by the player and maps them to authentic VS textures and weights.</summary>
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
            return false;
        }
    }
}
