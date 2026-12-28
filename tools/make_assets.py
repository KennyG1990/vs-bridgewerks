"""Generates BridgeWerks custom 32x32 textures, block shapes, blocktypes, survival grid recipes, lang entries, and Handbook guide.
Run after changing dimensions, materials, or recipes: python tools/make_assets.py"""
import json, math, struct, zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
A = ROOT / "BridgeWerks" / "assets" / "bridgewerks"

def write_json(rel, obj):
    p = A / rel
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(obj, indent=2) + "\n", encoding="utf-8")

def write_png(rel, width, height, pixels):
    """Pure-Python 32-bit RGBA PNG writer so asset generation has zero third-party dependencies."""
    p = A / rel
    p.parent.mkdir(parents=True, exist_ok=True)
    raw = bytearray()
    for y in range(height):
        raw.append(0)
        for x in range(width):
            r, g, b, a = pixels[y * width + x]
            raw.extend((max(0, min(255, int(r))), max(0, min(255, int(g))), max(0, min(255, int(b))), max(0, min(255, int(a)))))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b"")
    p.write_bytes(png)

def noise2(x, y, seed):
    n = (x * 374761393 + y * 668265263 + seed * 1442695041) & 0xFFFFFFFF
    n = ((n ^ (n >> 13)) * 1274126177) & 0xFFFFFFFF
    return ((n ^ (n >> 16)) & 0xFFFF) / 65535.0

def make_riveted_plate(base, hi, lo, seam, rivet, seed, patina=None):
    """Creates a weathered 32x32 Vintage Story-style riveted structural steel plate texture."""
    w = h = 32
    px = []
    rivet_pts = {(4, 4), (27, 4), (4, 27), (27, 27), (15, 4), (16, 4), (15, 27), (16, 27), (4, 15), (4, 16), (27, 15), (27, 16)}
    for y in range(h):
        for x in range(w):
            # Subtle vertical rolled-steel brush grain + mottled weather
            n = (noise2(x, y, seed) - 0.5) * 18.0 + (noise2(x // 2, y // 4, seed + 7) - 0.5) * 14.0
            r, g, b = base[0] + n, base[1] + n * 0.85, base[2] + n * 0.75

            # Center seam + outer panel bevel frame
            if x == 0 or y == 0:
                r, g, b = hi[0] + n * 0.4, hi[1] + n * 0.4, hi[2] + n * 0.4
            elif x == w - 1 or y == h - 1:
                r, g, b = lo[0] + n * 0.3, lo[1] + n * 0.3, lo[2] + n * 0.3
            elif x == 1 or y == 1:
                r = (r + hi[0]) * 0.5
                g = (g + hi[1]) * 0.5
                b = (b + hi[2]) * 0.5
            elif x == w - 2 or y == h - 2 or y == 15 or y == 16:
                r = (r * 0.65 + seam[0] * 0.35)
                g = (g * 0.65 + seam[1] * 0.35)
                b = (b * 0.65 + seam[2] * 0.35)

            # Optional verdigris/salt streaks for weathered bronze-steel
            if patina is not None:
                streak = noise2(x // 2, y // 6, seed + 41)
                if streak > 0.62:
                    t = min(0.75, (streak - 0.62) * 2.1)
                    r = r * (1 - t) + patina[0] * t
                    g = g * (1 - t) + patina[1] * t
                    b = b * (1 - t) + patina[2] * t

            # Rivet heads & recessed shadow underneath
            if (x, y) in rivet_pts:
                r, g, b = rivet
            elif (x, y - 1) in rivet_pts:
                r, g, b = seam
            px.append((r, g, b, 255))
    return px

def make_steel_grate():
    """Creates a crisp 32x32 riveted steel bridge deck grating texture."""
    w = h = 32
    px = []
    for y in range(h):
        for x in range(w):
            n = (noise2(x, y, 91) - 0.5) * 14.0
            in_frame = x < 2 or x >= 30 or y < 2 or y >= 30
            on_bar = (x % 8 in (0, 1)) or (y % 8 in (0, 1))
            on_diag = ((x + y) % 8 == 4) or ((x - y) % 8 == 4)
            if in_frame:
                r, g, b = 88 + n, 94 + n, 102 + n
            elif on_bar:
                hi = 14 if (x % 8 == 0 or y % 8 == 0) else -10
                r, g, b = 78 + hi + n, 84 + hi + n, 92 + hi + n
            elif on_diag:
                r, g, b = 64 + n, 69 + n, 76 + n
            else:
                # Deep iron tread pocket
                r, g, b = 34 + n * 0.5, 38 + n * 0.5, 44 + n * 0.5
            px.append((r, g, b, 255))
    return px

def make_lamp_glow():
    """Creates a warm Art Deco amber leaded beacon glass texture."""
    w = h = 32
    px = []
    for y in range(h):
        for x in range(w):
            dx = (x - 15.5) / 15.5
            dy = (y - 15.5) / 15.5
            dist = math.sqrt(dx * dx + dy * dy)
            mullion = (x in (0, 1, 15, 16, 30, 31)) or (y in (0, 1, 15, 16, 30, 31))
            if mullion:
                r, g, b = 52, 42, 34
            else:
                glow = max(0.0, 1.0 - dist * 0.65)
                n = (noise2(x, y, 133) - 0.5) * 10.0
                r = 215 + glow * 40 + n
                g = 138 + glow * 88 + n * 0.8
                b = 46 + glow * 92 + n * 0.5
            px.append((r, g, b, 255))
    return px

# Generate custom 32x32 monumental textures
write_png(
    "textures/block/metal/vermilion.png", 32, 32,
    make_riveted_plate(
        base=(194, 68, 40),   # Golden Gate International Orange
        hi=(226, 104, 70),
        lo=(122, 36, 20),
        seam=(96, 28, 16),
        rivet=(228, 118, 84),
        seed=17
    )
)
write_png(
    "textures/block/metal/gunmetal.png", 32, 32,
    make_riveted_plate(
        base=(76, 82, 92),    # Forged dark bridge steel
        hi=(112, 120, 132),
        lo=(44, 48, 56),
        seam=(32, 36, 42),
        rivet=(124, 132, 144),
        seed=29
    )
)
write_png(
    "textures/block/metal/weathered.png", 32, 32,
    make_riveted_plate(
        base=(104, 88, 70),   # Aged bronze/copper bridge steel with verdigris patina
        hi=(136, 118, 94),
        lo=(62, 52, 42),
        seam=(48, 40, 34),
        rivet=(148, 134, 104),
        seed=53,
        patina=(82, 132, 116)
    )
)
write_png("textures/block/metal/grate.png", 32, 32, make_steel_grate())
write_png("textures/block/metal/lampglow.png", 32, 32, make_lamp_glow())

def box(name, a, b, tex, rot=None, glow=0):
    size = [b[i] - a[i] for i in range(3)]
    uv = dict(north=(0, 1), south=(0, 1), east=(2, 1), west=(2, 1), up=(0, 2), down=(0, 2))
    faces = {}
    for f, (u, v) in uv.items():
        fd = {"texture": "#" + tex, "uv": [0, 0, min(16, round(max(0.5, size[u]), 2)), min(16, round(max(0.5, size[v]), 2))]}
        if glow > 0:
            fd["glow"] = glow
        faces[f] = fd
    e = {"name": name, "from": a, "to": b, "faces": faces}
    if rot:
        e["rotationOrigin"] = rot[0]
        e["rotation" + rot[1]] = rot[2]
    return e

PAINT = {
    "wood": "game:block/wood/debarked/oak",
    "plank": "game:block/wood/planks/oak1",
    "iron": "game:block/metal/sheet/iron1"
}

MONUMENT_TEX = {
    "iron": {"frame": "bridgewerks:block/metal/gunmetal", "trim": "game:block/metal/sheet/iron1", "core": "bridgewerks:block/metal/gunmetal"},
    "vermilion": {"frame": "bridgewerks:block/metal/vermilion", "trim": "bridgewerks:block/metal/vermilion", "core": "bridgewerks:block/metal/vermilion"},
    "weathered": {"frame": "bridgewerks:block/metal/weathered", "trim": "bridgewerks:block/metal/gunmetal", "core": "bridgewerks:block/metal/weathered"},
    "timber": {"frame": "game:block/wood/debarked/oak", "trim": "bridgewerks:block/metal/gunmetal", "core": "game:block/wood/planks/oak1"},
}

# 1. Bridge Anchor Post shape (unchanged for backward compatibility)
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

# 2. Cliff / Hull Eyebolt shape (unchanged)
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

# 3. Suspension Tower Saddle shape (unchanged)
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

# 4. P05 Art Deco Suspension Tower Pillar (fluted cellular steel / braced column, stackable 0..16)
pillar_elems = [
    # Heavy Art Deco cellular core
    box("core", [3.6, 0.0, 3.6], [12.4, 16.0, 12.4], "core"),
    # 4 corner structural I-beam flanges giving iconic Golden Gate vertical ribs
    box("flange_nw", [1.0, 0.0, 1.0], [4.6, 16.0, 4.6], "frame"),
    box("flange_ne", [11.4, 0.0, 1.0], [15.0, 16.0, 4.6], "frame"),
    box("flange_sw", [1.0, 0.0, 11.4], [4.6, 16.0, 15.0], "frame"),
    box("flange_se", [11.4, 0.0, 11.4], [15.0, 16.0, 15.0], "frame"),
    # Bottom and top riveted collar diaphragms
    box("collar_bot", [0.6, 0.0, 0.6], [15.4, 2.0, 15.4], "trim"),
    box("collar_mid", [2.2, 7.2, 2.2], [13.8, 8.8, 13.8], "trim"),
    box("collar_top", [0.6, 14.0, 0.6], [15.4, 16.0, 15.4], "trim"),
    # Diagonal X-brace webs inset along North/South & East/West faces
    box("brace_n1", [7.1, 1.5, 2.2], [8.9, 14.5, 3.6], "trim", ([8.0, 8.0, 2.9], "Z", 34)),
    box("brace_n2", [7.1, 1.5, 2.2], [8.9, 14.5, 3.6], "trim", ([8.0, 8.0, 2.9], "Z", -34)),
    box("brace_s1", [7.1, 1.5, 12.4], [8.9, 14.5, 13.8], "trim", ([8.0, 8.0, 13.1], "Z", 34)),
    box("brace_s2", [7.1, 1.5, 12.4], [8.9, 14.5, 13.8], "trim", ([8.0, 8.0, 13.1], "Z", -34)),
    box("brace_w1", [2.2, 1.5, 7.1], [3.6, 14.5, 8.9], "trim", ([2.9, 8.0, 8.0], "X", 34)),
    box("brace_w2", [2.2, 1.5, 7.1], [3.6, 14.5, 8.9], "trim", ([2.9, 8.0, 8.0], "X", -34)),
    box("brace_e1", [12.4, 1.5, 7.1], [13.8, 14.5, 8.9], "trim", ([13.1, 8.0, 8.0], "X", 34)),
    box("brace_e2", [12.4, 1.5, 7.1], [13.8, 14.5, 8.9], "trim", ([13.1, 8.0, 8.0], "X", -34)),
]
write_json("shapes/block/towerpillar.json", {"textureWidth": 16, "textureHeight": 16, "textures": MONUMENT_TEX["vermilion"], "elements": pillar_elems})

# 5. P05 Suspension Tower Portal Cross-Beam (runs X=0..16 when placed facing north/south, bridging twin tower legs)
beam_elems = [
    box("chord_top", [0.0, 11.5, 2.2], [16.0, 15.6, 13.8], "frame"),
    box("chord_bot", [0.0, 2.4, 2.2], [16.0, 6.2, 13.8], "frame"),
    box("web", [0.0, 6.2, 5.2], [16.0, 11.5, 10.8], "core"),
    # Art Deco vertical flange stiffeners
    box("rib_1", [1.2, 6.0, 3.0], [3.0, 11.8, 13.0], "trim"),
    box("rib_2", [7.1, 6.0, 3.0], [8.9, 11.8, 13.0], "trim"),
    box("rib_3", [13.0, 6.0, 3.0], [14.8, 11.8, 13.0], "trim"),
    # Recessed lower Art Deco stepped portal arch soffit
    box("knee_l", [0.0, 0.0, 3.4], [3.8, 2.6, 12.6], "frame"),
    box("knee_r", [12.2, 0.0, 3.4], [16.0, 2.6, 12.6], "frame"),
    box("cap_lip", [0.0, 15.2, 1.6], [16.0, 16.0, 14.4], "trim"),
]
write_json("shapes/block/towerbeam.json", {"textureWidth": 16, "textureHeight": 16, "textures": MONUMENT_TEX["vermilion"], "elements": beam_elems})

# 6. P05 Grand Suspension Cable Saddle (massive riveted twin-cheek cable saddle with deep groove & clamp cap)
grandsaddle_elems = [
    box("plinth", [0.4, 0.0, 0.4], [15.6, 3.6, 15.6], "frame"),
    box("pedestal", [1.6, 3.6, 1.2], [14.4, 6.2, 14.8], "core"),
    # Towering twin curved-profile cheek walls along Z (cable runs N<->S when facing north)
    box("cheek_l", [1.4, 6.2, 0.8], [5.0, 14.4, 15.2], "frame"),
    box("cheek_r", [11.0, 6.2, 0.8], [14.6, 14.4, 15.2], "frame"),
    box("buttress_l", [0.4, 3.6, 4.0], [2.2, 11.6, 12.0], "trim"),
    box("buttress_r", [13.8, 3.6, 4.0], [15.6, 11.6, 12.0], "trim"),
    # Heavy forged cable cradle trough & clamping arch
    box("trough", [5.0, 6.0, 0.0], [11.0, 9.8, 16.0], "trim"),
    box("clamp_cap", [2.6, 13.4, 4.2], [13.4, 16.0, 11.8], "trim"),
    box("bolt_nw", [2.4, 14.4, 2.0], [4.2, 15.8, 3.8], "trim"),
    box("bolt_ne", [11.8, 14.4, 2.0], [13.6, 15.8, 3.8], "trim"),
    box("bolt_sw", [2.4, 14.4, 12.2], [4.2, 15.8, 14.0], "trim"),
    box("bolt_se", [11.8, 14.4, 12.2], [13.6, 15.8, 14.0], "trim"),
]
write_json("shapes/block/grandsaddle.json", {"textureWidth": 16, "textureHeight": 16, "textures": MONUMENT_TEX["vermilion"], "elements": grandsaddle_elems})

# 7. P05 Shoreline Ground Cable Anchorage (sloped granite masonry block + forged iron eyebar shackles)
anchorage_elems = [
    box("footing", [0.0, 0.0, 0.0], [16.0, 8.5, 16.0], "stone"),
    box("buttress_mid", [0.6, 8.5, 3.2], [15.4, 13.0, 16.0], "stone"),
    box("cap_rear", [1.0, 13.0, 7.2], [15.0, 16.0, 16.0], "stone"),
    # Forged iron anchor housing bolted into the sloped front face (facing north = Z=0 toward bridge)
    box("housing", [3.0, 5.5, 0.8], [13.0, 12.8, 5.2], "iron"),
    box("plate_top", [2.4, 12.2, 2.0], [13.6, 13.8, 7.6], "iron"),
    # Twin projecting forged eyebar shackles receiving the sweeping diagonal backstay cable
    box("shackle_l", [4.2, 7.8, 0.0], [6.4, 11.2, 3.0], "iron", ([5.3, 9.5, 1.5], "X", -28)),
    box("shackle_r", [9.6, 7.8, 0.0], [11.8, 11.2, 3.0], "iron", ([10.7, 9.5, 1.5], "X", -28)),
    box("pin", [3.6, 8.8, 0.2], [12.4, 10.4, 1.8], "trim"),
]
write_json("shapes/block/anchorage.json", {
    "textureWidth": 16, "textureHeight": 16,
    "textures": {
        "stone": "game:block/stone/brick/granite1",
        "iron": "bridgewerks:block/metal/gunmetal",
        "trim": "game:block/metal/sheet/iron1"
    },
    "elements": anchorage_elems
})

# 8. P05 Art Deco Tower Beacon Lamp Finial (glowing warm navigation beacon crowning suspension towers)
lamp_elems = [
    box("base", [2.6, 0.0, 2.6], [13.4, 2.8, 13.4], "frame"),
    box("neck", [4.2, 2.8, 4.2], [11.8, 5.6, 11.8], "trim"),
    # Glowing amber glass chamber
    box("glass", [4.8, 5.6, 4.8], [11.2, 12.4, 11.2], "glow", glow=190),
    # 4 Art Deco vertical steel cage mullions
    box("rib_nw", [4.2, 5.4, 4.2], [5.4, 12.8, 5.4], "frame"),
    box("rib_ne", [10.6, 5.4, 4.2], [11.8, 12.8, 5.4], "frame"),
    box("rib_sw", [4.2, 5.4, 10.6], [5.4, 12.8, 11.8], "frame"),
    box("rib_se", [10.6, 5.4, 10.6], [11.8, 12.8, 11.8], "frame"),
    # Stepped Art Deco crown spire
    box("crown1", [3.6, 12.4, 3.6], [12.4, 14.0, 12.4], "frame"),
    box("crown2", [5.6, 14.0, 5.6], [10.4, 15.4, 10.4], "trim"),
    box("spire", [7.1, 15.4, 7.1], [8.9, 16.0, 8.9], "trim"),
]
write_json("shapes/block/towerlamp.json", {
    "textureWidth": 16, "textureHeight": 16,
    "textures": {**MONUMENT_TEX["vermilion"], "glow": "bridgewerks:block/metal/lampglow"},
    "elements": lamp_elems
})

# ------------------------------------------------------------ Blocktypes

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

def paint_textures_by_type(extra=None):
    out = {}
    for p, m in MONUMENT_TEX.items():
        entry = {k: {"base": v} for k, v in m.items()}
        if extra:
            for k, v in extra.items():
                entry[k] = {"base": v}
        out[f"*-{p}"] = entry
        out[f"*-{p}-*"] = entry
    return out

# P05 Monumental Blocktypes
write_json("blocktypes/towerpillar.json", {
    "code": "towerpillar",
    "variantgroups": [{"code": "paint", "states": ["iron", "vermilion", "weathered", "timber"]}],
    "creativeinventory": {"general": ["*"], "construction": ["*"], "bridgewerks": ["*"]},
    "shape": {"base": "bridgewerks:block/towerpillar"},
    "texturesByType": {f"*-{p}": {k: {"base": v} for k, v in m.items()} for p, m in MONUMENT_TEX.items()},
    "blockmaterialByType": {"*-timber": "Wood", "*": "Metal"},
    "drawtype": "json",
    "lightAbsorption": 0,
    "sidesolid": {"all": False, "up": True, "down": True},
    "sideopaque": {"all": False},
    "resistanceByType": {"*-timber": 4.0, "*": 8.0},
    "soundsByType": {
        "*-timber": {"place": "game:block/planks", "hit": "game:block/planks", "break": "game:block/planks", "walk": "game:walk/wood"},
        "*": {"place": "game:block/anvil", "hit": "game:block/anvil", "break": "game:block/anvil", "walk": "game:walk/stone"}
    },
    "collisionbox": {"x1": 0.06, "y1": 0, "z1": 0.06, "x2": 0.94, "y2": 1.0, "z2": 0.94},
    "selectionbox": {"x1": 0.05, "y1": 0, "z1": 0.05, "x2": 0.95, "y2": 1.0, "z2": 0.95}
})

write_json("blocktypes/towerbeam.json", {
    "code": "towerbeam",
    "behaviors": [{"name": "HorizontalOrientable"}],
    "variantgroups": [
        {"code": "paint", "states": ["iron", "vermilion", "weathered", "timber"]},
        {"code": "side", "loadFromProperties": "abstract/horizontalorientation"}
    ],
    "creativeinventory": {"general": ["*-north"], "construction": ["*-north"], "bridgewerks": ["*-north"]},
    "shapeByType": {
        "*-north": {"base": "bridgewerks:block/towerbeam", "rotateY": 0},
        "*-east": {"base": "bridgewerks:block/towerbeam", "rotateY": 270},
        "*-south": {"base": "bridgewerks:block/towerbeam", "rotateY": 180},
        "*-west": {"base": "bridgewerks:block/towerbeam", "rotateY": 90}
    },
    "texturesByType": {f"*-{p}-*": {k: {"base": v} for k, v in m.items()} for p, m in MONUMENT_TEX.items()},
    "blockmaterialByType": {"*-timber-*": "Wood", "*": "Metal"},
    "drawtype": "json",
    "lightAbsorption": 0,
    "sidesolid": {"all": False, "up": True},
    "sideopaque": {"all": False},
    "resistanceByType": {"*-timber-*": 4.0, "*": 8.0},
    "soundsByType": {
        "*-timber-*": {"place": "game:block/planks", "hit": "game:block/planks", "break": "game:block/planks", "walk": "game:walk/wood"},
        "*": {"place": "game:block/anvil", "hit": "game:block/anvil", "break": "game:block/anvil", "walk": "game:walk/stone"}
    },
    "collisionbox": {"x1": 0, "y1": 0.15, "z1": 0.14, "x2": 1, "y2": 1.0, "z2": 0.86},
    "selectionbox": {"x1": 0, "y1": 0.12, "z1": 0.12, "x2": 1, "y2": 1.0, "z2": 0.88}
})

write_json("blocktypes/grandsaddle.json", {
    "code": "grandsaddle",
    "class": "BridgeWerks.GrandSaddle",
    "behaviors": [{"name": "HorizontalOrientable"}],
    "variantgroups": [
        {"code": "paint", "states": ["iron", "vermilion", "weathered", "timber"]},
        {"code": "side", "loadFromProperties": "abstract/horizontalorientation"}
    ],
    "creativeinventory": {"general": ["*-north"], "construction": ["*-north"], "bridgewerks": ["*-north"]},
    "shapeByType": {
        "*-north": {"base": "bridgewerks:block/grandsaddle", "rotateY": 0},
        "*-east": {"base": "bridgewerks:block/grandsaddle", "rotateY": 270},
        "*-south": {"base": "bridgewerks:block/grandsaddle", "rotateY": 180},
        "*-west": {"base": "bridgewerks:block/grandsaddle", "rotateY": 90}
    },
    "texturesByType": {f"*-{p}-*": {k: {"base": v} for k, v in m.items()} for p, m in MONUMENT_TEX.items()},
    "blockmaterialByType": {"*-timber-*": "Wood", "*": "Metal"},
    "drawtype": "json",
    "lightAbsorption": 0,
    "sidesolid": {"all": False, "up": True, "down": True},
    "sideopaque": {"all": False},
    "resistanceByType": {"*-timber-*": 5.0, "*": 9.0},
    "soundsByType": {
        "*-timber-*": {"place": "game:block/planks", "hit": "game:block/planks", "break": "game:block/planks", "walk": "game:walk/wood"},
        "*": {"place": "game:block/anvil", "hit": "game:block/anvil", "break": "game:block/anvil", "walk": "game:walk/stone"}
    },
    "collisionbox": {"x1": 0.04, "y1": 0, "z1": 0.04, "x2": 0.96, "y2": 1.0, "z2": 0.96},
    "selectionbox": {"x1": 0.04, "y1": 0, "z1": 0.04, "x2": 0.96, "y2": 1.0, "z2": 0.96}
})

write_json("blocktypes/anchorage.json", {
    "code": "anchorage",
    "class": "BridgeWerks.Anchorage",
    "behaviors": [{"name": "HorizontalOrientable"}],
    "variantgroups": [{"code": "side", "loadFromProperties": "abstract/horizontalorientation"}],
    "creativeinventory": {"general": ["*-north"], "construction": ["*-north"], "bridgewerks": ["*-north"]},
    "shapeByType": {
        "*-north": {"base": "bridgewerks:block/anchorage", "rotateY": 0},
        "*-east": {"base": "bridgewerks:block/anchorage", "rotateY": 270},
        "*-south": {"base": "bridgewerks:block/anchorage", "rotateY": 180},
        "*-west": {"base": "bridgewerks:block/anchorage", "rotateY": 90}
    },
    "blockmaterial": "Stone",
    "drawtype": "json",
    "lightAbsorption": 0,
    "sidesolid": {"all": False, "down": True},
    "sideopaque": {"all": False},
    "resistance": 10.0,
    "sounds": {"place": "game:block/rock-hit-pickaxe", "hit": "game:block/rock-hit-pickaxe", "break": "game:block/rock-break-pickaxe", "walk": "game:walk/stone"},
    "collisionbox": {"x1": 0, "y1": 0, "z1": 0, "x2": 1, "y2": 1.0, "z2": 1},
    "selectionbox": {"x1": 0, "y1": 0, "z1": 0, "x2": 1, "y2": 1.0, "z2": 1}
})

write_json("blocktypes/towerlamp.json", {
    "code": "towerlamp",
    "variantgroups": [{"code": "paint", "states": ["iron", "vermilion", "weathered", "timber"]}],
    "creativeinventory": {"general": ["*"], "construction": ["*"], "bridgewerks": ["*"]},
    "shape": {"base": "bridgewerks:block/towerlamp"},
    "texturesByType": {
        f"*-{p}": {**{k: {"base": v} for k, v in m.items()}, "glow": {"base": "bridgewerks:block/metal/lampglow"}}
        for p, m in MONUMENT_TEX.items()
    },
    "blockmaterial": "Metal",
    "drawtype": "json",
    "lightAbsorption": 0,
    "lightHsv": [7, 4, 18],
    "sidesolid": {"all": False, "down": True},
    "sideopaque": {"all": False},
    "resistance": 4.0,
    "sounds": {"place": "game:block/anvil", "hit": "game:block/anvil", "break": "game:block/anvil"},
    "collisionbox": {"x1": 0.16, "y1": 0, "z1": 0.16, "x2": 0.84, "y2": 1.0, "z2": 0.84},
    "selectionbox": {"x1": 0.14, "y1": 0, "z1": 0.14, "x2": 0.86, "y2": 1.0, "z2": 0.86}
})

# ------------------------------------------------------------ Survival Grid Recipes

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

monumental_recipes = [
    # --- Tower Pillars (x4 per craft so tall towers are realistic in survival!) ---
    {
        "name": "towerpillar-iron",
        "ingredientPattern": "RHR,PIP,RNR",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 6),
            "R": {"type": "item", "code": "game:rod-iron"},
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "I": {"type": "item", "code": "game:ingot-iron"},
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2}
        },
        "output": {"type": "block", "code": "bridgewerks:towerpillar-iron", "quantity": 4}
    },
    {
        "name": "towerpillar-vermilion-clay",
        "ingredientPattern": "CC,TT",
        "width": 2, "height": 2,
        "ingredients": {
            "C": {"type": "item", "code": "game:clay-red", "quantity": 2},
            "T": {"type": "block", "code": "bridgewerks:towerpillar-iron"}
        },
        "output": {"type": "block", "code": "bridgewerks:towerpillar-vermilion", "quantity": 2}
    },
    {
        "name": "towerpillar-vermilion-cinnabar",
        "ingredientPattern": "_C_,TTT",
        "width": 3, "height": 2,
        "ingredients": {
            "C": {"type": "item", "code": "game:crushed-cinnabar"},
            "T": {"type": "block", "code": "bridgewerks:towerpillar-iron"}
        },
        "output": {"type": "block", "code": "bridgewerks:towerpillar-vermilion", "quantity": 3}
    },
    {
        "name": "towerpillar-weathered",
        "ingredientPattern": "RHR,CPC,RNR",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 6),
            "R": {"type": "item", "code": "game:rod-iron"},
            "C": {"type": "item", "code": "game:metalplate-copper"},
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2}
        },
        "output": {"type": "block", "code": "bridgewerks:towerpillar-weathered", "quantity": 4}
    },
    {
        "name": "towerpillar-timber",
        "ingredientPattern": "LAL,PNP,L_L",
        "width": 3, "height": 3,
        "ingredients": {
            "A": tool("axe", 5),
            "L": {"type": "block", "code": "game:log-placed-*-ud"},
            "P": {"type": "item", "code": "game:plank-*", "quantity": 2},
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2}
        },
        "output": {"type": "block", "code": "bridgewerks:towerpillar-timber", "quantity": 4}
    },

    # --- Tower Portal Cross-Beams (x4 per craft) ---
    {
        "name": "towerbeam-iron",
        "ingredientPattern": "PPP,RHR,NNN",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 6),
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "R": {"type": "item", "code": "game:rod-iron"},
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2}
        },
        "output": {"type": "block", "code": "bridgewerks:towerbeam-iron-north", "quantity": 4}
    },
    {
        "name": "towerbeam-vermilion",
        "ingredientPattern": "CC,BB",
        "width": 2, "height": 2,
        "ingredients": {
            "C": {"type": "item", "code": "game:clay-red", "quantity": 2},
            "B": {"type": "block", "code": "bridgewerks:towerbeam-iron-north"}
        },
        "output": {"type": "block", "code": "bridgewerks:towerbeam-vermilion-north", "quantity": 2}
    },
    {
        "name": "towerbeam-weathered",
        "ingredientPattern": "CPC,RHR,NNN",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 6),
            "C": {"type": "item", "code": "game:metalplate-copper"},
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "R": {"type": "item", "code": "game:rod-iron"},
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2}
        },
        "output": {"type": "block", "code": "bridgewerks:towerbeam-weathered-north", "quantity": 4}
    },
    {
        "name": "towerbeam-timber",
        "ingredientPattern": "LLL,PAP,NNN",
        "width": 3, "height": 3,
        "ingredients": {
            "A": tool("axe", 5),
            "L": {"type": "block", "code": "game:log-placed-*-ud"},
            "P": {"type": "item", "code": "game:plank-*", "quantity": 2},
            "N": {"type": "item", "code": "game:metalnailsandstrips-*", "quantity": 2}
        },
        "output": {"type": "block", "code": "bridgewerks:towerbeam-timber-north", "quantity": 4}
    },

    # --- Grand Suspension Saddles (x2 per craft) ---
    {
        "name": "grandsaddle-iron",
        "ingredientPattern": "PHP,III,TTT",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 8),
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "I": {"type": "item", "code": "game:ingot-iron"},
            "T": {"type": "block", "code": "bridgewerks:towerpillar-iron"}
        },
        "output": {"type": "block", "code": "bridgewerks:grandsaddle-iron-north", "quantity": 2}
    },
    {
        "name": "grandsaddle-vermilion",
        "ingredientPattern": "CC,SS",
        "width": 2, "height": 2,
        "ingredients": {
            "C": {"type": "item", "code": "game:clay-red", "quantity": 2},
            "S": {"type": "block", "code": "bridgewerks:grandsaddle-iron-north"}
        },
        "output": {"type": "block", "code": "bridgewerks:grandsaddle-vermilion-north", "quantity": 2}
    },
    {
        "name": "grandsaddle-weathered",
        "ingredientPattern": "PHP,ICI,TTT",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 8),
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "I": {"type": "item", "code": "game:ingot-iron"},
            "C": {"type": "item", "code": "game:metalplate-copper"},
            "T": {"type": "block", "code": "bridgewerks:towerpillar-weathered"}
        },
        "output": {"type": "block", "code": "bridgewerks:grandsaddle-weathered-north", "quantity": 2}
    },
    {
        "name": "grandsaddle-timber",
        "ingredientPattern": "PHP,ILI,TTT",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 8),
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "I": {"type": "item", "code": "game:ingot-iron"},
            "L": {"type": "block", "code": "game:log-placed-*-ud"},
            "T": {"type": "block", "code": "bridgewerks:towerpillar-timber"}
        },
        "output": {"type": "block", "code": "bridgewerks:grandsaddle-timber-north", "quantity": 2}
    },

    # --- Shoreline Ground Cable Anchorage (x2 per craft) ---
    {
        "name": "anchorage",
        "ingredientPattern": "IHI,SPS,SSS",
        "width": 3, "height": 3,
        "ingredients": {
            "H": tool("hammer", 8),
            "I": {"type": "item", "code": "game:ingot-iron"},
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "S": {"type": "block", "code": "game:stonebricks-*"}
        },
        "output": {"type": "block", "code": "bridgewerks:anchorage-north", "quantity": 2}
    },

    # --- Art Deco Tower Beacon Lamps (x2 per craft) ---
    {
        "name": "towerlamp-iron",
        "ingredientPattern": "_P_,QLQ,P_P",
        "width": 3, "height": 3,
        "ingredients": {
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "Q": {"type": "item", "code": "game:clearquartz", "quantity": 2},
            "L": {"type": "block", "code": "game:lantern-*-up"}
        },
        "output": {"type": "block", "code": "bridgewerks:towerlamp-iron", "quantity": 2}
    },
    {
        "name": "towerlamp-vermilion",
        "ingredientPattern": "CC,LL",
        "width": 2, "height": 2,
        "ingredients": {
            "C": {"type": "item", "code": "game:clay-red", "quantity": 2},
            "L": {"type": "block", "code": "bridgewerks:towerlamp-iron"}
        },
        "output": {"type": "block", "code": "bridgewerks:towerlamp-vermilion", "quantity": 2}
    },
    {
        "name": "towerlamp-weathered",
        "ingredientPattern": "_C_,QLQ,P_P",
        "width": 3, "height": 3,
        "ingredients": {
            "C": {"type": "item", "code": "game:metalplate-copper"},
            "P": {"type": "item", "code": "game:metalplate-iron"},
            "Q": {"type": "item", "code": "game:clearquartz", "quantity": 2},
            "L": {"type": "block", "code": "game:lantern-*-up"}
        },
        "output": {"type": "block", "code": "bridgewerks:towerlamp-weathered", "quantity": 2}
    },
    {
        "name": "towerlamp-timber",
        "ingredientPattern": "_W_,QLQ,W_W",
        "width": 3, "height": 3,
        "ingredients": {
            "W": {"type": "item", "code": "game:plank-*", "quantity": 2},
            "Q": {"type": "item", "code": "game:clearquartz", "quantity": 2},
            "L": {"type": "block", "code": "game:lantern-*-up"}
        },
        "output": {"type": "block", "code": "bridgewerks:towerlamp-timber", "quantity": 2}
    }
]
write_json("recipes/grid/monumental.json", monumental_recipes)

# ------------------------------------------------------------ Translations

lang = {
    "game:tabname-bridgewerks": "BridgeWerks",
    "block-anchor-*": "Bridge Anchor Post",
    "block-eyebolt-*": "Cliff Bridge Eyebolt",
    "block-saddle-*": "Suspension Tower Saddle",
    "block-towerpillar-iron": "Forged Iron Tower Pillar",
    "block-towerpillar-vermilion": "Vermilion Steel Tower Pillar",
    "block-towerpillar-weathered": "Weathered Bronze Tower Pillar",
    "block-towerpillar-timber": "Heavy Timber Tower Pillar",
    "block-towerbeam-iron-*": "Forged Iron Tower Cross-Beam",
    "block-towerbeam-vermilion-*": "Vermilion Steel Tower Cross-Beam",
    "block-towerbeam-weathered-*": "Weathered Bronze Tower Cross-Beam",
    "block-towerbeam-timber-*": "Heavy Timber Tower Cross-Beam",
    "block-grandsaddle-iron-*": "Forged Iron Grand Cable Saddle",
    "block-grandsaddle-vermilion-*": "Vermilion Grand Cable Saddle",
    "block-grandsaddle-weathered-*": "Weathered Bronze Grand Cable Saddle",
    "block-grandsaddle-timber-*": "Heavy Timber Grand Cable Saddle",
    "block-anchorage-*": "Shoreline Cable Anchorage",
    "block-towerlamp-iron": "Forged Iron Tower Beacon",
    "block-towerlamp-vermilion": "Vermilion Tower Beacon",
    "block-towerlamp-weathered": "Weathered Bronze Tower Beacon",
    "block-towerlamp-timber": "Timber Tower Beacon",
    "start-string": "Anchored bridge line — walk to the far Bridge Anchor Post (or Eyebolt) and right-click with the coil. Hold Ctrl for a 3-rope V-bridge.",
    "cancelled": "Bridge line cancelled.",
    "same-anchor": "Pick a different anchor across the gap.",
    "too-close": "Anchors must be at least 2 blocks apart.",
    "too-short": "Not enough coil length in inventory ({0} blocks available; needs {1} blocks of matching coil).",
    "first-cable-strung": "First cable strung ({0} blocks). String a matching RopeWerks coil between the same anchors to complete the twin deck cables.",
    "deck-created": "Bridge cables strung ({0} blocks, {1} m wide). Lash planks, bamboo, logs, stone masonry, or iron/steel plates onto the cables — or right-click an anchor post to feed them across.",
    "vbridge-created": "Tibetan V-bridge strung ({0} blocks). Mind your footing!",
    "suspension-created": "Suspension bridge strung across tower saddles ({0} blocks, {1} m wide).",
    "grand-suspension-created": "Grand suspension bridge strung across towers & shoreline anchorages ({0} blocks, {1} m wide)!",
    "need-coil": "Use a RopeWerks rope or chain coil (not a ladder) to string bridge cables.",
    "need-planks": "Hold planks, bamboo, firewood, logs, stone bricks, cobblestone, or iron/steel plates to deck this bridge.",
    "slat-placed": "Lashed deck section ({0}/{1}).",
    "slat-removed": "Removed deck section ({0}/{1} remaining).",
    "lantern-hung": "Hung bridge lantern on station {0}.",
    "lantern-removed": "Removed bridge lantern from station {0}.",
    "bridge-full": "All deck sections are already laid on this bridge.",
    "occupied-dismantle": "Cannot dismantle while someone is on the bridge.",
    "dismantled": "Bridge dismantled cleanly; materials returned.",
    "taut-limit": "Cables cannot be pulled tighter than the span.",
    "slack-limit": "No extra slack left on this cable.",
    "tightened": "Pulled bridge tighter ({0} blocks).",
    "slackened": "Let out more sag ({0} blocks).",
    "hint-slat-place": "Right-click to lay deck section",
    "hint-slat-pry": "Right-click with axe to pry off deck section",
    "hint-lantern-hang": "Right-click to hang lantern on bridge rail",
    "hint-lantern-take": "Right-click to take bridge lantern",
    "hint-anchor-feed": "Right-click with planks, logs, stone bricks, or metal plates to feed deck across",
    "hint-anchor-string": "Right-click with RopeWerks coil to string bridge cables (auto-splices matching coils for mega-spans)",
    "hint-anchor-tune": "Right-click to tighten / Shift+RMB to add sag",
    "hint-anchor-dismantle": "Ctrl+RMB to dismantle empty bridge",
    "hint-anchorage-info": "Shoreline Cable Anchorage — place 4 to 48 blocks behind a suspension tower to automatically anchor sweeping diagonal backstay cables.",
    "hint-grandsaddle-info": "Grand Cable Saddle ({0}) — place 2 to 64 blocks directly above a Bridge Anchor Post to carry sweeping Golden Gate main cables and paint the under-deck truss.",
    "hint-preview": "Bridge span: {0} blocks (needs {1} blocks per cable · {2} blocks for twin cables) · Hold Ctrl for V-bridge",
    "hint-span-info": "{0} · {1} blocks · {2}/{3} decked · {4} kg ({5}%)",
    "handbook-title": "BridgeWerks — Rope & Grand Suspension Bridges",
    "handbook-text": "<strong>BridgeWerks</strong> builds flexible, sagging rope bridges and monumental Golden Gate suspension spans on top of <strong>Atlas Core</strong> and <strong>RopeWerks</strong>. Everything is built diegetically with hands, coils, masonry, timber, steel, and anchor blocks — no commands.<br><br><strong>1. Rope, Catenary & Tibetan V-Bridges</strong><br>Set a <strong>Bridge Anchor Post</strong> (craftable from Day 1 with logs, firewood, rope, and an axe) or bolt a <strong>Cliff Bridge Eyebolt</strong> into rock or a ship hull on each bank. Place paired anchors 1–4 blocks apart for a custom width (up to 4 blocks wide!). Right-click Anchor A with any RopeWerks coil, walk to Anchor B, and right-click:<br>• <strong>Twin-cable deck bridge:</strong> Strings both cables automatically (splicing multiple matching coils from your inventory for mega-spans over 100 blocks!).<br>• <strong>Tibetan 3-rope V-bridge:</strong> Hold <strong>Ctrl</strong> when clicking Anchor B.<br>• <strong>Tune sag:</strong> Empty-hand RMB on an anchor tightens; Shift+RMB adds sag.<br><br><strong>2. Monumental Golden Gate Suspension Bridges</strong><br>Build towering Art Deco suspension spans in <strong>Vermilion (International Orange)</strong>, <strong>Forged Iron</strong>, <strong>Weathered Bronze</strong>, or <strong>Heavy Timber</strong>:<br>• <strong>Build Twin Towers:</strong> Stack <strong>Tower Pillars</strong> directly above your left and right Bridge Anchor Posts (up to 64 blocks high!), link the legs at stepped levels with <strong>Tower Cross-Beams</strong>, crown each leg with a <strong>Grand Cable Saddle</strong>, and top them with glowing <strong>Tower Beacons</strong>.<br>• <strong>Anchor the Backstays:</strong> Place <strong>Shoreline Cable Anchorages</strong> on solid ground 4–48 blocks behind each tower. When you string steel or iron chain between your anchors, BridgeWerks automatically sweeps massive catenary main cables over the Grand Saddles, anchors diagonal backstays down to your shoreline blocks, hangs vertical suspenders with cable-band clamps, and adds a painted under-deck stiffening truss!<br><br><strong>3. Decking & Deck Lanterns</strong><br>Lay decks piece-by-piece or feed them across from any anchor post using:<br>• <strong>Wood planks, bamboo stakes, firewood, or logs</strong> (classic flexible timber decks)<br>• <strong>Stone bricks, cobblestone, polished stone, or stone paths</strong> (heavy masonry suspension roadways)<br>• <strong>Iron or steel metal plates</strong> (industrial riveted steel deck grating)<br>• <strong>Bridge Lanterns:</strong> Right-click any decked bay while holding a Vintage Story lantern to hang glowing warm lamps along the handrails!<br><br><strong>4. Repair, Cut, or Dismantle</strong><br>• <strong>Axe:</strong> Right-click a deck section to pry it off.<br>• <strong>RopeWerks Knife (rope) or Chisel + Hammer (chain):</strong> Hold right-click on a main cable to cut it. Cutting one side tilts the deck; cutting both ends drops the bridge into a climbable vertical ladder.<br>• <strong>Ctrl + Right-click on an anchor or bridge:</strong> Cleanly dismantles an unoccupied bridge and returns all coils, deck materials, and hung lanterns."
}
write_json("lang/en.json", lang)

# ------------------------------------------------------------ Handbook entry
write_json("config/handbook/19-bridgewerks.json", {
    "pageCode": "bridgewerks:guide",
    "title": "bridgewerks:handbook-title",
    "text": "bridgewerks:handbook-text",
    "categoryCode": "mechanics"
})

print("Generated BridgeWerks P05 textures, shapes, blocktypes, recipes, lang, and handbook.")
