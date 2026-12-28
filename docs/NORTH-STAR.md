# BridgeWerks: North Star

## What We Are Building

**BridgeWerks** (`modid: bridgewerks`) is a dependent Vintage Story `1.22.7+` gameplay mod built directly on top of **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics`) and **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks`). It lets players build flexible, physically sagging rope bridges in a wide range of shapes and sizes — from precarious Day-1 reed V-bridges to sprawling steel-chain suspension bridges and swaying ship-to-quay crossings — without duplicating any physics, collision, or rope-cutting machinery.

- **GitHub Repository:** [KennyG1990/vs-bridgewerks](https://github.com/KennyG1990/vs-bridgewerks)
- **GitHub Project Board:** [Project 80 (`vs-bridgewerks`)](https://github.com/users/KennyG1990/projects/80)

## Non-Negotiable Principles

1. **Never Do the Same Thing Twice:** Atlas Core owns shared physics, walkable collision, NPC pathfinding, sync, and saves. RopeWerks owns rope coils, material specs, and cutting. BridgeWerks builds cleanly on top of both — what BridgeWerks needs from the physics engine goes into Atlas Core as one small reusable primitive, never a duplicated physics engine or workaround here.
2. **Real Material Physics, Dynamic Length, Zero Cost at Rest:** Every bridge consumes RopeWerks coils (`reed`, `leather`, `flax`, `iron` chain, `steel` chain, 1–3 strands) and runs on Atlas Core's lightweight walkable `ISpan` ribbon primitive (~0.04 ms/tick active, 0.00 ms/tick asleep) backed by real `IRope` cables. Bridge length has **no arbitrary block cap** — spans are procedurally sized to the connection and coil length, governed naturally by material weight and breaking strength.
3. **No Commands — Purely Diegetic Craft:** Everything is built, tuned, repaired, cut, and dismantled with hands, tools, coils, planks, and anchor blocks (supporting both hand-lashed piece-by-piece building and feeding planks from the near anchor post across long gaps). No slash commands required in gameplay.
4. **Consequential, Playable Physics (No Silent Decay):** Stepping on a bridge dips and sways it; overloading a reed bridge groans and snaps it; cutting a cable with a RopeWerks knife (or chisel + hammer for chains) drops that side or turns the severed bridge into a climbable vertical ladder; missing slats (intentional gaps or axe/combat damage) leave real holes you must step or jump across. Bridges do not silently rot away over time.
5. **100% Standalone & Dedicated-Server Transferable:** The packaged release ZIP depends solely on stock Vintage Story `1.22.7+`, `atlasphysics`, and `ropewerks` — zero `.cs` source files and zero references to Vintage Story Editor (`vs-live`).
6. **Strict Side Isolation & Clean Hot-Reload Teardown:** BridgeWerks disposes GPU meshes, event handlers, and client renderers cleanly in `ModSystem.Dispose()` so `vs-live` hot-reloads never leak state.

## Architecture Split Across the Three Mods

| Mod | Owns |
|---|---|
| **Atlas Core (`atlasphysics`)** | One small, reusable Layer-0 walkable cable-deck ribbon primitive (`ISpan` / `SpanYard`, modeled on `Sheet` / `Cloth`), coupled with real `IRope` cables, hooked into `CollisionPatches` + `WayFinder` + `AtlasPackets` + `AtlasSaveStore`. Zero bridge recipes, blocks, or lore. |
| **RopeWerks (`ropewerks`)** | Stays slim — exposes `ItemCoil` (`SpecOf`, `LengthOf`, `StrandsOf`, `Roll`), all 5 material tiers, multi-strand laying, and knife/chisel cutting + crosshair strain HUD on real `IRope`s. (At most a tiny guard if needed so `Ctrl+RMB` does not coil up a cable claimed by a decked bridge.) |
| **BridgeWerks (`bridgewerks`)** | Bridge anchor posts, cliff/hull eyebolts, suspension tower saddles, diegetic coil-stringing & plank-laying UX, all bridge styles/shapes, batched slat/handrail/lashing client rendering (`BridgeView`), strain audio, survival recipes, and illustrated Handbook guide. |

## Core Bridge Archetypes

1. **Catenary Plank Bridge (1–3 blocks wide):** Paired main cables + optional handrails, lashed wood planks / bamboo / half-logs, tunable slack, optional missing/damaged slats.
2. **Tibetan / V-Bridge (3-Rope):** 1 foot-rope + 2 upper handrail ropes, narrow-tread precarious balance feel, Day-1 reed craftable.
3. **Suspension & Grand Monumental Bridges (Golden Gate Architecture):** Modular steel/timber lattice towers (`towerpillar`, `towerbeam`, `towerlamp`), heavy twin-groove `grandsaddle`s (up to 64 blocks above deck), shoreline granite-and-iron `anchorage`s carrying sweeping diagonal backstays, 1–4 block wide timber/stone/steel-grate roadways with under-deck stiffening trusses, multi-coil auto-splicing for >100-block crossings, and hangable deck-edge lanterns — all built 100% inside BridgeWerks on top of Atlas Core's `ISpan` primitive.
4. **Inclined / Stepped Cliff Spans:** Cleated slats for crossings between mismatched cliff elevations.
5. **Ship-to-Ship & Ship-to-Quay Hanging Bridges:** Anchored via `RopeEnd.ToBody` / `RopeEnd.ToWorld`, reacting to hull motion and pulling back on moored bodies automatically whenever Horizons & Hulls (or any Atlas Core body) is present.

## Phases

| Phase | Outcome |
|---|---|
| **P00 Setup** | Public repo, linked Project 80 board, North Star, adapter, and roadmap draft cards. |
| **P01 Span Physics** | Reusable walkable `ISpan` ribbon primitive in Atlas Core (coupled to real `IRope`s), `CollisionPatches` + `WayFinder` hooks, sync & `.vcdbs` saves, offline perf bench (< 0.04 ms/tick active, 0.00 ms asleep). |
| **P02 Catenary MVP** | BridgeWerks anchor posts & eyebolts, diegetic RopeWerks coil stringing with live preview, plank/bamboo/log decking (1–3 wide), `BridgeView` opaque+shadow renderer, RopeWerks knife/chisel cutting -> climbable dangling ladder, verified live in `vs-live`. |
| **P03 Styles and Anchors** | Tibetan V-bridge, overhead-cable suspension towers + suspenders, inclined/stepped spans, missing/repairable slats, moving ship/quay anchors, and NPC/villager crossing. |
| **P04 Polish and Release** | Survival recipes, strain creak/snap audio, illustrated Handbook guide, server compatibility check, clean release ZIP verified on stock `VintagestoryServer.exe` with multiplayer & save/reopen proof. |
| **P05 Grand Suspension** | Monumental Golden Gate bridge architecture 100% inside BridgeWerks (zero Atlas Core / RopeWerks changes): lattice tower pillars & portal cross-beams (`iron`, `vermilion`, `weathered`, `timber`), grand twin-groove saddles (up to 64 blocks tall), shoreline ground anchorages & sweeping diagonal backstays, 4-block wide timber/stone/steel-grate decks with under-deck stiffening trusses, cable-band clamps, multi-coil inventory splicing (>100-block spans), hangable deck lanterns, and Art Deco tower beacon lamps. |
