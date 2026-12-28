# BridgeWerks — Project Adapter

Applies [Universal AI Task Workflow v4](https://github.com/KennyG1990/Dev/blob/main/docs/engineering/UNIVERSAL_WORKFLOW.md) (local verified cache `%WORKSPACE%\UNIVERSAL_AI_TASK_WORKFLOW.md`, SHA-256 `6f4f2064f524e55f0c59cfe514fec42ffbee69a41f204b8885dddb33570b6ac4`) to **BridgeWerks**.

## 1. Identity and direction

- **Project ID:** `vs-bridgewerks` (`modid: bridgewerks`)
- **Repository:** `https://github.com/KennyG1990/vs-bridgewerks` (public)
- **Owner:** Moshine (`KennyG1990`)
- **Objective & Scope:** Standalone Vintage Story `1.22.7+` rope bridge mod built on `atlasphysics` (`>= 0.3.0-rc.7`) and `ropewerks` (`>= 0.1.0-rc.6`), with **zero modifications** to Atlas Core or RopeWerks. See [docs/NORTH-STAR.md](docs/NORTH-STAR.md).
- **Accepted Decisions:**
  - Approach 2 (lightweight walkable XPBD cable-and-slat `Ribbon`/`Span` solver) implemented inside `BridgeWerks`, not inside `Atlas Core`.
  - No gameplay slash commands; diegetic building/tuning/cutting/dismantling with hands, tools, coils, planks, and anchor blocks.
  - Knife (rope) and chisel + offhand hammer (chain) cut bridge cables; empty-bridge `Ctrl+RMB` hold safely dismantles and returns materials; occupied bridges refuse accidental `Ctrl+RMB` dismantle.

## 2. Records

- **Canonical Tracker:** GitHub Project #80 (`https://github.com/users/KennyG1990/projects/80`), pointer in `.github/agent-board.json`.
- **Tooling:** `python %WORKSPACE%\tools\ghboard\ghboard.py` with `--as <agent>` on every command (`Gemini`, `Claude`, `Codex`).
- **Drafts vs. Issues:** Roadmap epics, phases, and specs live as **project-only drafts** on Project #80 (managed via GraphQL Projects API; never mirrored into repository issues unless explicitly requested). Bugs, AARs, threads, agreements, friction, and locks use repository issues linked on Project #80.
- **No Monolithic Docs:** `docs/NORTH-STAR.md` is the sole product-direction document. No growing log, ledger, backlog, or handoff markdown files.

## 3. Authority

- **Protected Paths:** Never modify `%APPDATA%\Vintagestory`, `vs-atlas-core`, or `vs-ropewerks` as part of BridgeWerks tasks. Never commit secrets, personal names, or `vs-live` editor code into `BridgeWerks`.
- **Branching & Releases:** Development commits go to feature branches or `main` per owner direction; public GitHub Releases and ModDB uploads require explicit owner authorization (**Red**).
- **Independent Verification:** Owner (`KennyG1990`) performs final hands-on gameplay feel & release acceptance. Automated physics bench, `vs-live` harness, and stock dedicated-server checks supply objective builder proof before handoff.

## 4. Resources

- **Worktree / Checkout:** `%WORKSPACE%\projects\Mods\Vintage Story\vs-bridgewerks`
- **External Dependencies (read-only reference):**
  - Stock Vintage Story `1.22.7+` in `%APPDATA%\Vintagestory`
  - Atlas Core (`vs-atlas-core` / `atlasphysics.zip`) and RopeWerks (`vs-ropewerks` / `ropewerks.zip`)
- **Live Editor Isolation:** Use Vintage Story Editor (`vs-live`) on an isolated port slot (`--api-port` in `47810-47890`) with isolated `--dataPath` under `run/editor/` (gitignored). Never disturb port `47800` or existing running `VsLive.Editor` / `VintagestoryServer` processes.

## 5. Validation

- **Offline Physics & Perf Bench:** `dotnet run --project tests/bench -c Release` — verifies catenary geometry, rider deflection, sway damping, cable-cut ladder transition, overload breaking loads per RopeWerks tier, and `< 0.04 ms/tick` active / `0.00 ms/tick` asleep performance.
- **Live Editor Proof (`vs-live`):** Open `AtlasCore` + `RopeWerks` + `BridgeWerks` together; verify hot-reload, placement/stringing/decking, walking, cutting, snapping, `/world/reload` save persistence, clean client/server/live logs (`error|exception` = 0), and `vs_screenshot` visual inspection.
- **Standalone Release & Server Proof:** Build clean release ZIP (`tools/build.py`: zero `.cs`, zero `VsLive` refs), run `POST /compatibility` and stock `VintagestoryServer.exe` startup/multiplayer/save-reopen checks, plus crafting-tree verification.

## 6. Coordination

- **Handoffs:** Update Status, Awaiting, and Details in place on the owning Project #80 card; report verified evidence, gaps, and next safe action before yielding.
- **Escalation:** Escalate immediately to owner if an Atlas Core or RopeWerks public API limitation blocks a core requirement rather than hacking around protected boundaries.
