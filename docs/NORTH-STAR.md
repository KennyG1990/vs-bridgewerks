# BridgeWerks: North Star

## What We Are Building

**BridgeWerks** (`modid: bridgewerks`) is a standalone Vintage Story `1.22.7+` gameplay mod built on top of **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics`) and **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks`). It lets players construct flexible, physically sagging rope bridges in a wide range of shapes and sizes — from precarious Day-1 reed V-bridges to sprawling steel-chain suspension bridges and swaying ship-to-quay crossings — without modifying Atlas Core or RopeWerks.

- **GitHub Repository:** [KennyG1990/vs-bridgewerks](https://github.com/KennyG1990/vs-bridgewerks)
- **GitHub Project Board:** [Project 80 (`vs-bridgewerks`)](https://github.com/users/KennyG1990/projects/80)

## Non-Negotiable Principles

1. **Zero Modifications to Atlas Core or RopeWerks:** BridgeWerks lives entirely in its own repository and assembly (`BridgeWerks.dll`). It consumes only the public APIs of `atlasphysics` (`IAtlasPhysicsApi`) and `ropewerks` (`ItemCoil`), so it works cleanly alongside both released and newer local versions of both mods.
2. **Real Material Physics, Zero Cost at Rest:** Every bridge inherits real weight, stretch, sag, and breaking load directly from the RopeWerks coils used to string it (`reed`, `leather`, `flax`, `iron` chain, `steel` chain, 1–3 strands). Active spans simulate a lightweight XPBD cable-and-slat ribbon (~0.04 ms/tick active); idle spans sleep at 0.00 ms/tick.
3. **No Commands — Purely Diegetic Craft:** Everything is built, tuned, repaired, cut, and dismantled with hands, tools, coils, planks, and anchor blocks. No slash commands required in gameplay.
4. **Consequential, Playable Physics:** Stepping on a bridge dips and sways it; overloading a reed bridge groans and snaps it; cutting one cable with a knife (or chisel + hammer for chains) tilts/spills the deck; cutting both cables at one end turns the hanging bridge into a climbable vertical ladder; missing slats leave real holes you must step or jump across.
5. **100% Standalone & Dedicated-Server Transferable:** The packaged release ZIP depends solely on stock Vintage Story `1.22.7+`, `atlasphysics`, `ropewerks`, and bundled/game `0Harmony.dll` — zero `.cs` source files and zero references to Vintage Story Editor (`vs-live`).
6. **Strict Side Isolation & Clean Hot-Reload Teardown:** Server and client span registries remain strictly separated by `EnumAppSide`. `ModSystem.Dispose()` unpatches `bridgewerks.runtime` Harmony hooks and disposes GPU meshes cleanly so `vs-live` hot-reloads never leak state.

## Architecture Boundary

| Mod | Owns |
|---|---|
| **Atlas Core (`atlasphysics`)** | Unmodified Layer-0 foundation: `ISubGridBody` moving poses/forces (`LocalToWorld`, `VelocityAt`, `AddForce`), `IRope` / `RopeEnd` / `RopeSpec`, existing world & ship physics. |
| **RopeWerks (`ropewerks`)** | Unmodified rope craft mod: `ItemCoil` (`SpecOf`, `LengthOf`, `StrandsOf`, `Roll`), all 5 material tiers, coil joining/halving/strand-laying, and drawbridges. |
| **BridgeWerks (`bridgewerks`)** | Lightweight walkable XPBD cable-and-slat `Ribbon` / `Span` physics, `bridgewerks.runtime` Harmony walkable collision/carry & NPC bridge crossing, anchor/tower blocks, diegetic stringing & decking UX, cable cutting & ladder-hang transition, `BridgeView` rendering & audio, ProtoBuf sync, `.vcdbs` save persistence, survival recipes, and illustrated Handbook guide. |

## Core Bridge Archetypes

1. **Catenary Plank Bridge (1–3 blocks wide):** Paired main cables + optional handrails, lashed wood planks / bamboo / half-logs, tunable slack, optional missing/damaged slats.
2. **Tibetan / V-Bridge (3-Rope):** 1 foot-rope + 2 upper handrail ropes, narrow-tread precarious balance feel, Day-1 reed craftable.
3. **Suspension Bridge:** Modular tower saddles carrying draped overhead main cables + backstays and vertical suspender lines down to a flatter heavy deck.
4. **Inclined / Stepped Cliff Spans:** Cleated slats for crossings between mismatched cliff elevations.
5. **Ship-to-Ship & Ship-to-Quay Hanging Bridges:** Anchored via `RopeEnd.ToBody` / `RopeEnd.ToWorld`, reacting to hull motion and pulling back on moored bodies automatically whenever Horizons & Hulls (or any Atlas Core body) is present.

## Phases

| Phase | Outcome |
|---|---|
| **P00 Setup** | Public repo, linked Project 80 board, North Star, adapter, and roadmap draft cards. |
| **P01 Span Physics** | Standalone XPBD cable-and-slat `Ribbon` solver, offline physics & perf bench (< 0.04 ms/tick active, 0.00 ms asleep), Harmony walkable surface/carry/climb-on-cut hooks, sync & `.vcdbs` persistence. |
| **P02 Catenary MVP** | Anchor posts & eyebolts, diegetic RopeWerks coil stringing with live preview, plank/bamboo/log decking (1–3 wide), `BridgeView` opaque+shadow renderer, knife/chisel cutting -> climbable dangling ladder, verified live in `vs-live`. |
| **P03 Styles and Anchors** | Tibetan V-bridge, overhead-cable suspension towers + suspenders, inclined/stepped spans, missing/repairable slats, moving ship/quay anchors, and NPC/villager crossing. |
| **P04 Polish and Release** | Survival recipes, strain creak/snap audio, illustrated Handbook guide, server compatibility check, clean release ZIP verified on stock `VintagestoryServer.exe` with multiplayer & save/reopen proof. |
