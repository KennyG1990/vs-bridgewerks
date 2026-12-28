# BridgeWerks

**Flexible, sagging rope bridges, Tibetan 3-rope V-bridges, and suspension spans with real weight, sway, tension, and cutting.** A Vintage Story gameplay mod built on top of [Atlas Core](https://github.com/KennyG1990/vs-atlas-core) and [RopeWerks](https://github.com/KennyG1990/vs-ropewerks).

> **Status:** Architecture and setup stage — tracking work on [Project 80](https://github.com/users/KennyG1990/projects/80).

## What BridgeWerks Adds

- **True sagging rope bridges (1–3 blocks wide):** Catenary plank, bamboo, and half-log spans that bounce and sway under footsteps, with optional missing or weathered slats.
- **Tibetan / V-Bridges (3-rope):** One foot-rope and two handrail ropes — Day-1 craftable from reed rope.
- **Suspension Bridges:** Timber or stone tower saddles carrying overhead main cables, backstays, and vertical suspender lines down to a flatter heavy deck.
- **Inclined & Stepped Spans:** Cleated crossings between uneven cliff heights.
- **Ship-to-Ship & Ship-to-Quay Hanging Bridges:** Anchor either end to world blocks or moving Atlas Core bodies (works automatically alongside [Horizons & Hulls](https://github.com/KennyG1990/vs-horizons-hulls) with no hard dependency).
- **Built directly on Atlas Core + RopeWerks:** Consumes RopeWerks coils (`reed`, `leather`, `flax`, `iron` chain, `steel` chain; 1–3 strands) and backs bridges with real Atlas Core physics spans and `IRope` cables — so RopeWerks' knife/chisel cutting, tension readouts, and overload snapping work directly without duplicating physics or rigging code.

## Dependencies

- **Vintage Story** `1.22.7+`
- **[Atlas Core](https://github.com/KennyG1990/vs-atlas-core)** (`atlasphysics`) — owns the shared walkable cable-deck physics primitive (`ISpan`), collision, pathfinding, sync, and saves.
- **[RopeWerks](https://github.com/KennyG1990/vs-ropewerks)** (`ropewerks`) — owns rope coils, material strengths, and cutting mechanics.

## Direction & Tracking

- Product direction: [docs/NORTH-STAR.md](docs/NORTH-STAR.md)
- Workflow adapter: [PROJECT-ADAPTER.md](PROJECT-ADAPTER.md)
- Project board: [Project 80](https://github.com/users/KennyG1990/projects/80)

## Licence

Copyright (c) 2026 Moshine (KennyG1990 on GitHub). All rights reserved. See [LICENSE](LICENSE).
