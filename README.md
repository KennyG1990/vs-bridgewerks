<div align="center">

# BRIDGEWERKS

### Flexible rope bridges that sag under your boots, sway in the wind, and drop into a ladder if someone cuts the line.

![Oak catenary rope bridge in front of a redwood iron-chain suspension bridge](docs/media/bridges-overview.png)

**[Build a bridge in five minutes](#build-a-bridge-in-five-minutes)** · **[Bridge styles](#bridge-styles)** · **[Controls & crafting](#controls--crafting)** · **[Dependencies](#dependencies)**

</div>

**BridgeWerks** is a Vintage Story `1.22.7+` mod built directly on top of **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** and **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)**. It reuses RopeWerks' coils, strengths, and cutting mechanics without duplicating physics or rigging code.

- **Real catenary sag & live footing:** Bridges dip under every step, sway gently in wind, and hold both players and villagers/traders.
- **No arbitrary length cap:** Span whatever gap your RopeWerks coils can reach — real rope weight and breaking load decide what holds and what snaps.
- **Built by hand, zero commands:** Place anchors, string RopeWerks coils with a live preview, lash slats piece by piece (or feed them out from either anchor), and tune tension before crossing.
- **Real RopeWerks cutting & overloads:** Cut one main cable with a RopeWerks knife (or chisel + hammer for iron/steel chain) and the deck tilts; cut both cables at one end and the bridge swings down against the cliff as a climbable rope ladder. Overload a reed-rope bridge and it creaks, groans, and snaps.

| | |
|---|---|
| ![First-person survival crossing on a sagging oak rope bridge](docs/media/crossing-first-person.png) | ![Humanoid trader standing on a sagging oak rope bridge in front of a suspension tower span](docs/media/trader-on-bridge.png) |

*All screenshots captured directly in Vintage Story 1.22 with Atlas Core, RopeWerks, and BridgeWerks.*

---

## Build a bridge in five minutes

1. **Place anchors on both banks:** Set a **Bridge Anchor Post** (or bolt a **Cliff Bridge Eyebolt** into rock or a ship hull) on each side of the gap.
   - Single anchor per bank = standard `1.4`-block deck width.
   - Two anchors `1–3` blocks apart on each bank = custom wide or narrow bridge.
   - Optional: place a **Suspension Tower Saddle** on a pillar `2–18` blocks directly above each anchor to automatically build a flatter overhead-cable suspension bridge.
2. **String RopeWerks coils:** Hold any RopeWerks coil (`reed`, `leather`, `flax`, `iron` chain, or `steel` chain — spliced as long as you need).
   - Right-click the near anchor, walk across to the far anchor (a live catenary preview tracks length and required coil), and right-click the far anchor.
   - One long coil (at least `2×` the span) strings both deck cables in a single click; shorter coils string the first cable, then string a matching coil for the second.
   - Hold **`Ctrl` + Right-click** on the far anchor for an instant **Tibetan 3-rope V-bridge** (1 foot-rope + 2 handrails, no planks required).
3. **Tune sag (optional):** Right-click an anchor with an empty hand to pull cables tighter, or **`Shift` + Right-click** to let out more sag. Tighter spans pull much harder on their cables than deeper sags.
4. **Lash slats (two ways):** Hold wood planks, bamboo stakes, firewood, or logs:
   - **By hand:** Aim at any open bay and right-click to lash slats piece by piece (leave intentional gaps wherever you like).
   - **Anchor feed:** Stand safely by either anchor post and right-click it with planks/bamboo/firewood/logs to slide and lash slats across long ravines.

---

## Bridge styles

- **Catenary Plank / Bamboo / Log Bridges:** Classic flexible hanging bridges with handrails, side droppers, and rope lashings.
- **Tibetan 3-Rope V-Bridges:** Single braided foot-rope with V-slings up to dual handrails — Day-1 craftable from reed rope.
- **Overhead Suspension Bridges:** Auto-detected when **Suspension Tower Saddles** sit above both anchors — heavy overhead cables and vertical hangers carry a much flatter deck across wide chasms.
- **Inclined & Stepped Cliff Bridges:** Anchoring between uneven cliff heights automatically adds grip cleats to slats for steeper climbs.
- **Ship-to-Ship & Ship-to-Quay Hanging Bridges:** Anchor posts and eyebolts attach to moving Atlas Core bodies automatically (compatible with [Horizons & Hulls](https://github.com/KennyG1990/vs-horizons-hulls) with no hard dependency).

---

## Controls & crafting

| Action | How |
|---|---|
| **String twin deck cables** | Right-click near anchor, then far anchor with a RopeWerks coil |
| **String Tibetan V-bridge** | Right-click near anchor, then **`Ctrl` + Right-click** far anchor with a coil |
| **Lash slat by hand** | Right-click an open bay holding planks, bamboo stakes, firewood, or logs |
| **Slide slats from bank** | Right-click either anchor holding planks, bamboo stakes, firewood, or logs |
| **Pry off a slat** | Right-click any slat with an axe (returns material; leaves a real fall-through gap) |
| **Tune sag** | Empty-hand Right-click an anchor to tighten; **`Shift` + Right-click** to add sag |
| **Dismantle cleanly** | Empty-hand **`Ctrl` + Right-click** an anchor (refuses if anyone is on the bridge; returns coils and slats) |
| **Cut a main cable** | Hold Right-click on a cable with a knife (rope) or chisel + offhand hammer (iron/steel chain) |

### Survival recipes

All three anchor blocks and the full in-game guide (`BridgeWerks — Rope & Suspension Bridges`) appear in the Handbook (`H`):

- **Bridge Anchor Post (×2):**
  - *Day-1 primitive:* 2 logs, 4 firewood, 2 reed ropes, axe
  - *Reinforced:* 2 logs, 4 planks, 4 nails & strips, hammer
- **Cliff Bridge Eyebolt (×2):** 1 iron ingot, 6 nails & strips, hammer
- **Suspension Tower Saddle (×2):** 3 logs, 4 planks, 4 nails & strips, 1 iron plate, hammer

Cable strengths come directly from **RopeWerks**: Reed (`0.5 t`), Leather (`1 t`), Flax (`4 t`), Iron chain (`10 t`), and Steel chain (`25 t`), with 1–3 laid strands.

---

## Dependencies

- **Vintage Story** `1.22.7+`
- **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics`, `bridgewerks` branch / `0.3.0-rc.8+` with `ISpan` support)
- **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks` `0.1.0-rc.6+`)

---

## Direction & tracking

- Product direction: [docs/NORTH-STAR.md](docs/NORTH-STAR.md)
- Workflow adapter: [PROJECT-ADAPTER.md](PROJECT-ADAPTER.md)
- Project board: [Project 80](https://github.com/users/KennyG1990/projects/80)

## Licence

Copyright (c) 2026 Moshine (KennyG1990 on GitHub). All rights reserved. See [LICENSE](LICENSE).
