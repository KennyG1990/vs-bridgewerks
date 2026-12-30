<div align="center">

# BRIDGEWERKS

### Flexible rope bridges and monumental Golden Gate suspension spans that carry real weight, sway in the wind, and snap or drop into a ladder if cut.

![Monumental Vermilion Golden Gate suspension bridge with Art Deco lattice towers, sweeping steel main cables, shoreline backstays, stiffening truss, and stone roadway](docs/media/goldengate-overview.png)

**[Build a bridge in five minutes](#build-a-bridge-in-five-minutes)** · **[Golden Gate suspension bridges](#monumental-golden-gate-suspension-bridges)** · **[What a bridge bears](#what-a-bridge-bears)** · **[Bridge styles](#bridge-styles)** · **[Controls & crafting](#controls--crafting)** · **[Dependencies](#dependencies)**

</div>

**BridgeWerks** is a Vintage Story `1.22.8+` mod built directly on top of **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** and **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)**. It reuses RopeWerks' coils, strengths, and cutting mechanics without duplicating physics or rigging code.

- **Real catenary sag & live footing:** Bridges dip under every step, sway gently in wind, and hold both players and villagers/traders.
- **No arbitrary length cap (auto-splicing coils):** Span whatever gap your RopeWerks coils can reach — matching coils in your inventory automatically splice together for 100+ block crossings, governed naturally by real material weight and breaking strength.
- **From Day-1 reed bridges to Golden Gate monuments:** Build narrow reed Tibetan V-bridges, classic oak rope bridges, or towering 64-block Art Deco steel suspension spans in **Vermilion (International Orange)**, **Forged Iron**, **Weathered Bronze**, or **Heavy Timber** with sweeping main cables, diagonal shoreline backstays, under-deck Warren stiffening trusses, stone/steel roadways, and glowing bridge lanterns.
- **Built by hand, zero commands:** Place anchors, string RopeWerks coils with a live preview, lay planks/stone/steel plates piece by piece (or feed them out from either anchor), hang lanterns, and tune tension before crossing.
- **You know what it bears before you step on it:** Look at a post and it tells how deep the bridge hangs, how hard each rope pulls, and how many kilograms more it bears, at rest and in motion. The hint says it already while you walk the first rope across, before any rope is spent. The numbers are a rigger's sums, and [you can check them by hand](#what-a-bridge-bears).
- **Real RopeWerks cutting & overloads:** Cut one main cable with a RopeWerks knife (or chisel + hammer for iron/steel chain) and the deck tilts; cut both cables at one end and the bridge swings down against the cliff as a climbable rope ladder. Overload a reed-rope bridge and it creaks from 70 % of its strength on, single strands part from 90 % on, and then it goes.

| | |
|---|---|
| ![First-person view walking through a Vermilion Art Deco suspension tower portal](docs/media/goldengate-deck.png) | ![Golden Gate suspension bridge at twilight with glowing tower beacons and hung deck lanterns](docs/media/goldengate-dusk.png) |
| ![Weathered Bronze suspension bridge with riveted steel deck grating and Warren truss](docs/media/weathered-steel-grate.png) | ![Oak catenary rope bridge in front of a redwood iron-chain suspension bridge](docs/media/bridges-overview.png) |

*All screenshots captured directly in Vintage Story 1.22 with Atlas Core, RopeWerks, and BridgeWerks.*

---

## Build a bridge in five minutes

1. **Set four posts, two on each bank:** Set two **Bridge Anchor Posts** side by side (or bolt two **Cliff Bridge Eyebolts** into rock or a ship hull) on each side of the gap. One stands at each corner of the bridge, and you walk on between them.
   - One piece can be both posts of a bank: the **Double Bridge Post**, joined on the ground, or the **Bridge Frame**, joined at the top like a door frame. One click sets it, and the way through points where you look.
   - The two of a bank stand `2–4` blocks apart at the same height. The deck is as wide as they stand.
   - A Tibetan 3-rope bridge has no deck and needs only one post on each bank.
   - Optional: place a **Suspension Tower Saddle** or **Grand Cable Saddle** on towers `2–64` blocks above your anchors to automatically build an overhead-cable suspension bridge.
2. **String RopeWerks coils:** Hold any RopeWerks coil (`reed`, `leather`, `flax`, `iron` chain, or `steel` chain — matching coils in your hotbar/backpack splice automatically for mega-spans!).
   - Right-click a post of the near bank, walk across (a live catenary preview tracks length and required coil), and right-click a post of the far bank. The rope finds the other two by itself.
   - If you have enough total coil length for both cables (`2×` the span), both deck cables string in one click; otherwise string the first cable, then string a matching coil for the second.
   - **Any rope that is tied between the two posts counts as the first cable,** no matter how it got across. `Shift` + right-click ties a coil to the near post and leaves its other end in your hand: throw it to somebody on the other side, or climb across on it once it is fast, and string the second one beside it. Two ropes of the same kind tied by hand become a bridge with the first plank you lay at a post, and what is left over of the coils comes back to you.
   - Hold **`Ctrl` + Right-click** on the far anchor for an instant **Tibetan 3-rope V-bridge** (1 foot-rope + 2 handrails, no planks required).
3. **Tune sag (optional):** Right-click an anchor with an empty hand to pull cables tighter, or **`Shift` + Right-click** to let out more sag. A tight bridge pulls much harder on its ropes than one that hangs deep; the post tells how hard. With more rope there is room for another bay at the far end, and a bay that no longer fits is handed back to you.
4. **Lay the deck (two ways):** Hold **wood planks**, **bamboo stakes**, **firewood**, **logs**, **stone bricks**, **cobblestone**, **polished stone**, **stone paths**, or **iron/steel metal plates**:
   - **By hand:** Aim at any open bay and right-click to lay sections piece by piece (leave intentional gaps wherever you like, and mix materials: every bay stays what you laid in it and comes back as that).
   - **Anchor feed:** Stand safely by either anchor post and right-click it with deck materials to feed sections out across long ravines.

---

## Monumental Golden Gate suspension bridges

Build full Art Deco suspension architecture directly in survival:

1. **Build twin Art Deco towers (up to 64 blocks tall):** Stack **Tower Pillars** (`vermilion`, `iron`, `weathered`, or `timber`) directly above or 1 block outside your paired Bridge Anchor Posts, link the tower legs at stepped levels with **Tower Cross-Beams**, crown each leg with a **Grand Cable Saddle**, and top them with glowing **Tower Beacons**.
2. **Anchor the diagonal backstays:** Place **Shoreline Cable Anchorages** on solid ground `4–48` blocks behind each tower (add a stone or timber approach viaduct between the anchorage and tower if you want automatic vertical approach suspenders down to your approach road!).
3. **String steel or iron chain:** Right-click Anchor A -> Anchor B with RopeWerks steel or iron chain coils (multiple matching coils in your inventory splice automatically). BridgeWerks detects your Grand Saddles and Shoreline Anchorages and automatically builds:
   - Sweeping Golden Gate catenary main cables dipping gracefully down to midspan with painted **cable-band clamps**
   - Diagonal sweeping **backstay cables** anchored into your shoreline blocks
   - A continuous painted under-deck **Warren stiffening truss** with transverse cross floor-girders and Art Deco steel balustrades
4. **Pave & light the roadway:** Feed granite **stone bricks**, **cobblestone**, **polished stone**, or **iron/steel plates** (riveted steel deck grating) across the 4-block-wide span, then right-click any decked bay holding a Vintage Story **lantern** to hang warm glowing lamps along the handrails!

---

## What a bridge bears

Each of the two ropes pulls with

> **(deck ÷ 8 + load ÷ 4) × distance ÷ sag ÷ 2**

in kilograms and blocks, with the load in the middle. A bridge of 20 blocks that hangs 3 deep, with a deck of 400 kg and a load of 600 kg: (50 + 150) × 20 ÷ 3 ÷ 2 = 667 kg in each rope. At the posts it is a little more, for there the ropes also hold the whole weight up.

- **Twice as deep, half the pull.** A flat bridge is comfortable and weak.
- **Tall towers make a suspension bridge strong.** Its sag is that of the main cable, from the saddles down to a little above the deck, at least a tenth and at most a third of the distance. Towers of 12 instead of 4 blocks over a gap of 20 halve the pull. Under low towers the deck hangs shallower and bears less than without them. Every post needs a saddle over it: its own, or one that both can reach.
- **What moves pulls harder than what stands still.** A rope bridge bears half of its load when it runs over or lands on the deck at once, and the post tells both numbers. A suspension bridge does not mind, its hangers let the deck gather no speed.
- **People and animals weigh on it,** walking by themselves or on a rope. A ridden animal does not yet, and sleds and carts fall through: do not drive one over.
- **Wind pulls as well,** hardest from the side and at a long, weak bridge: a storm can take half of what 20 blocks of reed rope bear. The post counts it, and whoever is on the bridge already.
- **Hang it square.** A bridge whose two pairs of posts do not face each other squarely bears less, and when one post stands further back than the one beside it, one rope carries nearly everything. The post tells how much is left.
- **Knots cost a third of a rope, spliced ends next to nothing, chain nothing at all.** A bridge is as strong as the coil says.
- **At one edge of the deck a single rope carries nearly everything.** Walk in the middle.

| Rope, one strand | knotted | spliced |
|---|---|---|
| Reed | 0.33 t | 0.48 t |
| Leather | 0.65 t | 0.95 t |
| Flax | 2.6 t | 3.8 t |
| Iron chain | 10 t | |
| Steel chain | 25 t | |

Two or three strands bear nearly two or three times as much.

| Deck, a block of it at the usual width | |
|---|---|
| Bamboo | 9 kg |
| Firewood, planks | 16 and 18 kg |
| Metal plates | 24 kg |
| Logs | 32 kg |
| Stone | 34 to 42 kg |

---

## Bridge styles

- **Grand Monumental Suspension Bridges:** Tall Art Deco lattice towers (`vermilion`, `iron`, `weathered`, `timber`), Grand Cable Saddles, Shoreline Anchorages with diagonal backstays, under-deck Warren stiffening trusses, stone/steel-grate roadways (up to 4 blocks wide), and hangable deck lanterns.
- **Catenary Plank / Bamboo / Log Bridges:** Classic flexible hanging bridges with handrails, side droppers, and rope lashings.
- **Tibetan 3-Rope V-Bridges:** Single braided foot-rope with V-slings up to dual handrails — Day-1 craftable from reed rope.
- **Classic Timber Suspension Bridges:** Auto-detected when **Suspension Tower Saddles** sit above the posts of both banks for flatter crossings across wide chasms.
- **Inclined & Stepped Cliff Bridges:** Anchoring between uneven cliff heights automatically adds grip cleats to slats for steeper climbs.
- **Ship-to-Ship & Ship-to-Quay Hanging Bridges:** Anchor posts and eyebolts attach to moving Atlas Core bodies automatically (compatible with [Horizons & Hulls](https://github.com/KennyG1990/vs-horizons-hulls) with no hard dependency).

| | |
|---|---|
| ![First-person survival crossing on a sagging oak rope bridge](docs/media/crossing-first-person.png) | ![Humanoid trader standing on a sagging oak rope bridge in front of a suspension tower span](docs/media/trader-on-bridge.png) |

---

## Controls & crafting

| Action | How |
|---|---|
| **String twin deck cables** | Right-click near anchor, then far anchor with a RopeWerks coil (auto-splices matching coils across inventory) |
| **String Tibetan V-bridge** | Right-click near anchor, then **`Ctrl` + Right-click** far anchor with a coil |
| **Lay deck by hand** | Right-click an open bay holding planks, bamboo, firewood, logs, stone masonry, or metal plates |
| **Feed deck from bank** | Right-click either anchor holding planks, bamboo, firewood, logs, stone masonry, or metal plates |
| **Hang / take bridge lantern** | Right-click any decked bay holding a Vintage Story lantern (empty-hand RMB takes it back) |
| **Pry off a deck section** | Right-click any decked bay with an axe (returns material; leaves a real fall-through gap) |
| **Tune sag** | Empty-hand Right-click an anchor to tighten; **`Shift` + Right-click** to add sag |
| **Dismantle cleanly** | Empty-hand **`Ctrl` + Right-click** an anchor or bridge (refuses if anyone is on the bridge; returns spliced coils, deck materials, and hung lanterns) |
| **Cut a main cable** | Hold Right-click on a cable with a knife (rope) or chisel + offhand hammer (iron/steel chain) |

### Survival recipes

All blocks and the full in-game guide (`BridgeWerks — Rope & Grand Suspension Bridges`) appear in the Handbook (`H`):

- **Bridge Anchor Post (×2):**
  - *Day-1 primitive:* 2 logs, 4 firewood, 2 reed ropes, axe
  - *Reinforced:* 2 logs, 4 planks, 4 nails & strips, hammer
- **Double Bridge Post:** 2 Bridge Anchor Posts, 1 log below them, 2 reed ropes, axe
- **Bridge Frame:** 2 Bridge Anchor Posts, 1 log above them, 2 reed ropes, axe
- **Cliff Bridge Eyebolt (×2):** 1 iron ingot, 6 nails & strips, hammer
- **Suspension Tower Saddle (×2):** 3 logs, 4 planks, 4 nails & strips, 1 iron plate, hammer
- **Tower Pillar (×4):**
  - *Forged Iron:* 4 iron rods, 2 iron plates, 1 iron ingot, 2 nails & strips, hammer
  - *Vermilion (International Orange):* Forged Iron Tower Pillars + red clay or crushed cinnabar
  - *Weathered Bronze:* 4 iron rods, 2 copper plates, 1 iron plate, 2 nails & strips, hammer
  - *Heavy Timber:* 4 logs, 4 planks, 2 nails & strips, axe
- **Tower Cross-Beam (×4):** Matching iron/copper plates + iron rods (or logs + planks for Timber) + nails & strips + hammer/axe (paint Iron beams Vermilion with red clay)
- **Grand Cable Saddle (×2):** 3 matching Tower Pillars + iron plates & ingots + hammer (paint Iron saddles Vermilion with red clay)
- **Shoreline Cable Anchorage (×2):** 5 stone bricks, 2 iron ingots, 1 iron plate, hammer
- **Tower Beacon Lamp (×2):** 1 Vintage Story lantern, 4 clear quartz, 3 metal plates (or planks for Timber; paint Iron beacons Vermilion with red clay)

Cable strengths come directly from **RopeWerks**, with 1–3 laid strands and with knotted or spliced ends: [what a bridge bears](#what-a-bridge-bears).

---

## Dependencies

- **Vintage Story** `1.22.8+`
- **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics` `0.3.0-rc.13+` with `ISpan` support)
- **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks` `0.1.0-rc.11+`)

---

## Direction & tracking

- Product direction: [docs/NORTH-STAR.md](docs/NORTH-STAR.md)
- Workflow adapter: [PROJECT-ADAPTER.md](PROJECT-ADAPTER.md)
- Project board: [Project 80](https://github.com/users/KennyG1990/projects/80)

## Licence

Copyright (c) 2026 Moshine (KennyG1990 on GitHub). All rights reserved. See [LICENSE](LICENSE).
