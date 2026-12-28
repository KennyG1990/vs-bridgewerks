"""Generates BridgeWerks block shapes, blocktypes, survival grid recipes, lang entries, and Handbook guide.
Run after changing dimensions, materials, or recipes: python tools/make_assets.py"""
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
A = ROOT / "BridgeWerks" / "assets" / "bridgewerks"

def write_json(rel, obj):
    p = A / rel
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(obj, indent=2) + "\n", encoding="utf-8")

def box(name, a, b, tex, rot=None):
    size = [b[i] - a[i] for i in range(3)]
    uv = dict(north=(0, 1), south=(0, 1), east=(2, 1), west=(2, 1), up=(0, 2), down=(0, 2))
    e = {
        "name": name,
        "from": a,
        "to": b,
        "faces": {
            f: {"texture": "#" + tex, "uv": [0, 0, min(16, round(max(0.5, size[u]), 2)), min(16, round(max(0.5, size[v]), 2))]}
            for f, (u, v) in uv.items()
        }
    }
    if rot:
        e["rotationOrigin"] = rot[0]
        e["rotation" + rot[1]] = rot[2]
    return e

PAINT = {
    "wood": "game:block/wood/debarked/oak",
    "plank": "game:block/wood/planks/oak1",
    "iron": "game:block/metal/sheet/iron1"
}

# 1. Bridge Anchor Post shape (sturdy iron-banded bollard with side cleat & diagonal brace, facing north)
anchor_elems = [
    box("base", [2.5, 0, 2.5], [13.5, 2.2, 13.5], "plank"),
    box("post", [4.5, 2.2, 4.5], [11.5, 16.0, 11.5], "wood"),
    box("cap", [4.0, 15.2, 4.0], [12.0, 16.5, 12.0], "iron"),
    box("band_low", [4.2, 4.2, 4.2], [11.8, 5.4, 11.8], "iron"),
    box("band_high", [4.2, 11.4, 4.2], [11.8, 12.8, 11.8], "iron"),
    box("ring_n", [6.6, 11.6, 2.8], [9.4, 13.0, 4.4], "iron"),
    box("ring_s", [6.6, 11.6, 11.6], [9.4, 13.0, 13.2], "iron"),
    box("cleat_l", [2.2, 9.2, 7.2], [4.5, 10.6, 8.8], "iron"),
    box("cleat_r", [11.5, 9.2, 7.2], [13.8, 10.6, 8.8], "iron"),
    box("strut_back", [6.8, 1.5, 11.2], [9.2, 11.5, 13.0], "wood", ([8.0, 1.5, 12.0], "X", -22)),
]
write_json("shapes/block/anchor.json", {"textureWidth": 16, "textureHeight": 16, "textures": PAINT, "elements": anchor_elems})

# 2. Cliff / Hull Eyebolt shape (heavy forged iron plate & ring anchored flush to a wall face, facing north)
eyebolt_elems = [
    box("plate", [4.0, 4.0, 13.8], [12.0, 12.0, 16.0], "iron"),
    box("bolt1", [4.6, 10.4, 13.2], [5.8, 11.4, 14.0], "iron"),
    box("bolt2", [10.2, 10.4, 13.2], [11.4, 11.4, 14.0], "iron"),
    box("bolt3", [4.6, 4.6, 13.2], [5.8, 5.6, 14.0], "iron"),
    box("bolt4", [10.2, 4.6, 13.2], [11.4, 5.6, 14.0], "iron"),
    box("shank", [6.8, 6.8, 10.8], [9.2, 9.2, 14.0], "iron"),
    box("ring_top", [6.2, 9.4, 8.2], [9.8, 10.6, 11.4], "iron"),
    box("ring_bot", [6.2, 5.4, 8.2], [9.8, 6.6, 11.4], "iron"),
    box("ring_l", [6.2, 6.6, 8.2], [7.4, 9.4, 9.4], "iron"),
    box("ring_r", [8.6, 6.6, 8.2], [9.8, 9.4, 9.4], "iron"),
]
write_json("shapes/block/eyebolt.json", {"textureWidth": 16, "textureHeight": 16, "textures": {"iron": PAINT["iron"]}, "elements": eyebolt_elems})

# 3. Suspension Tower Saddle shape (timber cradle + grooved iron cable trough atop a tower)
saddle_elems = [
    box("base", [1.5, 0, 1.5], [14.5, 3.0, 14.5], "wood"),
    box("cheek_l", [2.5, 3.0, 2.0], [5.0, 12.5, 14.0], "plank"),
    box("cheek_r", [11.0, 3.0, 2.0], [13.5, 12.5, 14.0], "plank"),
    box("trough", [5.0, 3.0, 1.2], [11.0, 8.5, 14.8], "iron"),
    box("lip_l", [4.5, 8.5, 1.2], [5.8, 13.2, 14.8], "iron"),
    box("lip_r", [10.2, 8.5, 1.2], [11.5, 13.2, 14.8], "iron"),
    box("strap_n", [2.2, 11.8, 2.2], [13.8, 13.4, 3.8], "iron"),
    box("strap_s", [2.2, 11.8, 12.2], [13.8, 13.4, 13.8], "iron"),
]
write_json("shapes/block/saddle.json", {"textureWidth": 16, "textureHeight": 16, "textures": PAINT, "elements": saddle_elems})

# 4. Blocktypes
write_json("blocktypes/anchor.json", {
    "code": "anchor",
    "class": "BridgeWerks.Anchor",
    "entityClass": "BridgeWerks.Anchor",
    "behaviors": [{"name": "HorizontalOrientable"}],
    "variantgroups": [{"code": "side", "loadFromProperties": "abstract/horizontalorientation"}],
    "creativeinventory": {"general": ["*-north"], "construction": ["*-north"], "bridgewerks": ["*-north"]},
    "shapeByType": {
        "*-north": {"base": "bridgewerks:block/anchor", "rotateY": 0},
        "*-east": {"base": "bridgewerks:block/anchor", "rotateY": 270},
        "*-south": {"base": "bridgewerks:block/anchor", "rotateY": 180},
        "*-west": {"base": "bridgewerks:block/anchor", "rotateY": 90}
    },
    "blockmaterial": "Wood",
    "drawtype": "json",
    "lightAbsorption": 0,
    "sidesolid": {"all": False},
    "sideopaque": {"all": False},
    "resistance": 3.5,
    "sounds": {"place": "game:block/planks", "hit": "game:block/planks", "break": "game:block/planks", "walk": "game:walk/wood"},
    "collisionbox": {"x1": 0.16, "y1": 0, "z1": 0.16, "x2": 0.84, "y2": 1.0, "z2": 0.84},
    "selectionbox": {"x1": 0.14, "y1": 0, "z1": 0.14, "x2": 0.86, "y2": 1.04, "z2": 0.86}
})

write_json("blocktypes/eyebolt.json", {
    "code": "eyebolt",
    "class": "BridgeWerks.Anchor",
    "entityClass": "BridgeWerks.Anchor",
    "behaviors": [{"name": "HorizontalOrientable"}],
    "variantgroups": [{"code": "side", "loadFromProperties": "abstract/horizontalorientation"}],
    "creativeinventory": {"general": ["*-north"], "construction": ["*-north"], "bridgewerks": ["*-north"]},
    "shapeByType": {
        "*-north": {"base": "bridgewerks:block/eyebolt", "rotateY": 0},
        "*-east": {"base": "bridgewerks:block/eyebolt", "rotateY": 270},
        "*-south": {"base": "bridgewerks:block/eyebolt", "rotateY": 180},
        "*-west": {"base": "bridgewerks:block/eyebolt", "rotateY": 90}
    },
    "blockmaterial": "Metal",
    "drawtype": "json",
    "lightAbsorption": 0,
    "sidesolid": {"all": False},
    "sideopaque": {"all": False},
    "resistance": 5.0,
    "sounds": {"place": "game:block/anvil", "hit": "game:block/anvil", "break": "game:block/anvil"},
    "collisionbox": {"x1": 0.25, "y1": 0.25, "z1": 0.25, "x2": 0.75, "y2": 0.75, "z2": 0.75},
    "selectionbox": {"x1": 0.2, "y1": 0.2, "z1": 0.2, "x2": 0.8, "y2": 0.8, "z2": 0.8}
})

write_json("blocktypes/saddle.json", {
    "code": "saddle",
    "class": "BridgeWerks.Saddle",
    "behaviors": [{"name": "HorizontalOrientable"}],
    "variantgroups": [{"code": "side", "loadFromProperties": "abstract/horizontalorientation"}],
    "creativeinventory": {"general": ["*-north"], "construction": ["*-north"], "bridgewerks": ["*-north"]},
    "shapeByType": {
        "*-north": {"base": "bridgewerks:block/saddle", "rotateY": 0},
        "*-east": {"base": "bridgewerks:block/saddle", "rotateY": 270},
        "*-south": {"base": "bridgewerks:block/saddle", "rotateY": 180},
        "*-west": {"base": "bridgewerks:block/saddle", "rotateY": 90}
    },
    "blockmaterial": "Wood",
    "drawtype": "json",
    "lightAbsorption": 0,
    "sidesolid": {"all": False},
    "sideopaque": {"all": False},
    "resistance": 4.0,
    "sounds": {"place": "game:block/planks", "hit": "game:block/planks", "break": "game:block/planks", "walk": "game:walk/wood"},
    "collisionbox": {"x1": 0.1, "y1": 0, "z1": 0.1, "x2": 0.9, "y2": 0.85, "z2": 0.9},
    "selectionbox": {"x1": 0.08, "y1": 0, "z1": 0.08, "x2": 0.92, "y2": 0.88, "z2": 0.92}
})

# 5. Survival Grid Recipes
def tool(what, wear):
    return {"type": "item", "tags": ["tool-" + what], "isTool": True, "toolDurabilityCost": wear}

anchor_recipes = [
    {
        "name": "anchor-primitive",
        "ingredientPattern": "RAR,FLF,_L_",
        "width": 3, "height": 3,
        "ingredients": {
            "R": {"type": "item", "code": "game:rope"},
            "A": tool("axe", 4),
            "F": {"type": "item", "code": "game:firewood", "quantity": 2},
            "L": {"type": "block", "code": "game:log-placed-*-ud"}
        },
        "output": {"type": "block", "code": "bridgewerks:anchor-north", "quantity": 2}
    },
    {
        "name": "anchor-reinforced",
        "ingredientPattern": "NHN,PLP,_L_",
        "width": 3, "height": 3,
        "ingredients": {
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2},
            "H": tool("hammer", 4),
            "P": {"type": "item", "code": "game:plank-*", "quantity": 2},
            "L": {"type": "block", "code": "game:log-placed-*-ud"}
        },
        "output": {"type": "block", "code": "bridgewerks:anchor-north", "quantity": 2}
    },
    {
        "ingredientPattern": "_H_,NNN,_I_",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 6),
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2},
            "I": {"type": "item", "code": "game:ingot-iron"}
        },
        "output": {"type": "block", "code": "bridgewerks:eyebolt-north", "quantity": 2}
    },
    {
        "ingredientPattern": "NHN,PIP,LLL",
        "width": 3, "height": 3,
        "ingredients": {
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2},
            "H": tool("hammer", 6),
            "P": {"type": "item", "code": "game:plank-*", "quantity": 2},
            "I": {"type": "item", "code": "game:metalplate-iron"},
            "L": {"type": "block", "code": "game:log-placed-*-ud"}
        },
        "output": {"type": "block", "code": "bridgewerks:saddle-north", "quantity": 2}
    }
]
write_json("recipes/grid/anchors.json", anchor_recipes)

# 6. Translations
lang = {
    "game:tabname-bridgewerks": "BridgeWerks",
    "block-anchor-*": "Bridge Anchor Post",
    "block-eyebolt-*": "Cliff Bridge Eyebolt",
    "block-saddle-*": "Suspension Tower Saddle",
    "start-string": "Anchored bridge line — walk to the far Bridge Anchor Post (or Eyebolt) and right-click with the coil. Hold Ctrl for a 3-rope V-bridge.",
    "cancelled": "Bridge line cancelled.",
    "same-anchor": "Pick a different anchor across the gap.",
    "too-close": "Anchors must be at least 2 blocks apart.",
    "too-short": "Coil is too short ({0} blocks; needs {1} blocks).",
    "first-cable-strung": "First cable strung ({0} blocks). String a matching RopeWerks coil between the same anchors to complete the twin deck cables.",
    "deck-created": "Bridge cables strung ({0} blocks, {1} m wide). Lash planks, bamboo, or logs onto the cables — or right-click an anchor post with planks to feed them out across the gap.",
    "vbridge-created": "Tibetan V-bridge strung ({0} blocks). Mind your footing!",
    "suspension-created": "Suspension bridge strung across tower saddles ({0} blocks).",
    "need-coil": "Use a RopeWerks rope or chain coil (not a ladder) to string bridge cables.",
    "need-planks": "Hold planks, bamboo stakes, firewood, or logs to deck this bridge.",
    "slat-placed": "Lashed slat ({0}/{1}).",
    "slat-removed": "Pried off slat ({0}/{1} remaining).",
    "bridge-full": "All slats are already lashed on this bridge.",
    "occupied-dismantle": "Cannot dismantle while someone is on the bridge.",
    "dismantled": "Bridge dismantled cleanly; materials returned.",
    "taut-limit": "Cables cannot be pulled tighter than the span.",
    "slack-limit": "No extra slack left on this cable.",
    "tightened": "Pulled bridge tighter ({0} blocks).",
    "slackened": "Let out more sag ({0} blocks).",
    "hint-slat-place": "Right-click to lash slat",
    "hint-slat-pry": "Right-click with axe to pry off slat",
    "hint-anchor-feed": "Right-click with planks, bamboo, firewood, or logs to slide slats across",
    "hint-anchor-string": "Right-click with RopeWerks coil to string bridge cables",
    "hint-anchor-tune": "Right-click to tighten / Shift+RMB to add sag",
    "hint-anchor-dismantle": "Ctrl+RMB to dismantle empty bridge",
    "hint-preview": "Bridge span: {0} blocks (needs {1} blocks per cable · {2} blocks for twin cables) · Hold Ctrl for V-bridge",
    "hint-span-info": "{0} · {1} blocks · {2}/{3} slats · {4} kg ({5}%)",
    "handbook-title": "BridgeWerks — Rope & Suspension Bridges",
    "handbook-text": "<strong>BridgeWerks</strong> builds flexible, sagging rope bridges on top of <strong>Atlas Core</strong> and <strong>RopeWerks</strong>. Everything is done with hands, RopeWerks coils, planks, and anchor blocks — no commands.<br><br><strong>1. Place Anchors</strong><br>Set a <strong>Bridge Anchor Post</strong> (craftable from Day 1 with logs, firewood, rope, and an axe — or with nails and planks) or bolt a <strong>Cliff Bridge Eyebolt</strong> into rock or a ship hull on each side of the gap. Place a pair of anchors 1–3 blocks apart on each bank for a custom width, or a single anchor per bank for a standard 1.4-block span. Place <strong>Suspension Tower Saddles</strong> directly above your anchors to build a flatter overhead-cable suspension bridge.<br><br><strong>2. String RopeWerks Coils</strong><br>Right-click the near anchor with any RopeWerks coil (reed, leather, flax, iron chain, or steel chain — spliced to any length you need), then walk to the far anchor and right-click:<br>• <strong>Twin-cable plank bridge:</strong> Use one long coil (at least twice the span) to string both cables at once, or string two separate coils one after the other.<br>• <strong>Tibetan 3-rope V-bridge:</strong> Hold <strong>Ctrl</strong> when clicking the far anchor to string a light single foot-rope V-bridge right away (Day-1 craftable from reed rope).<br>• <strong>Tune sag:</strong> Right-click an anchor with an empty hand to pull the cables tighter, or Shift + right-click to let out more sag. Remember: a flatter bridge puts much higher tension on the cables than a deeper sag!<br><br><strong>3. Lash Planks (By Hand or Anchor Feed)</strong><br>Hold wood planks, bamboo stakes, firewood, or logs:<br>• Walk out and right-click any open bay to lash slats piece by piece (leaving intentional gaps if you like).<br>• Or stand safely by either anchor post and right-click it with planks to slide and lash slats out across long ravines.<br><br><strong>4. Repair, Cut, or Dismantle</strong><br>• <strong>Axe:</strong> Right-click a slat to pry it off.<br>• <strong>RopeWerks Knife (rope) or Chisel + Hammer (chain):</strong> Hold right-click on a main cable to cut it. Cutting one side tilts the deck; cutting both cables at one end drops the bridge into a swinging climbable ladder.<br>• <strong>Ctrl + Right-click on an anchor:</strong> Cleanly dismantles an unoccupied bridge and returns your planks and coils."
}
write_json("lang/en.json", lang)

# 7. Handbook entry
write_json("config/handbook/19-bridgewerks.json", {
    "pageCode": "bridgewerks:guide",
    "title": "bridgewerks:handbook-title",
    "text": "bridgewerks:handbook-text",
    "categoryCode": "mechanics"
})

print("Generated BridgeWerks shapes, blocktypes, recipes, lang, and handbook.")
