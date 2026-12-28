# BridgeWerks — Project Adapter

Applies [Universal AI Task Workflow v4](https://github.com/KennyG1990/Dev/blob/main/docs/engineering/UNIVERSAL_WORKFLOW.md) (local verified cache `%WORKSPACE%\UNIVERSAL_AI_TASK_WORKFLOW.md`, SHA-256 `6f4f2064f524e55f0c59cfe514fec42ffbee69a41f204b8885dddb33570b6ac4`) to **BridgeWerks**.

## 1. Identity and direction

- **Project ID:** `vs-bridgewerks` (`modid: bridgewerks`)
- **Repository:** `https://github.com/KennyG1990/vs-bridgewerks` (public)
- **Owner:** Moshine (`KennyG1990`)
- **Objective & Scope:** Dependent Vintage Story `1.22.7+` rope bridge mod built cleanly on top of `atlasphysics` and `ropewerks` without duplicating physics, collision, or rope-cutting logic. See [docs/NORTH-STAR.md](docs/NORTH-STAR.md).
- **Accepted Decisions:**
  - Approach 2 (lightweight walkable XPBD cable-and-slat `ISpan` primitive in Atlas Core + slim RopeWerks coils/cutting + BridgeWerks gameplay/rendering mod on top).
  - Dynamic procedural span length with no arbitrary block cap — span station spacing scales smoothly with length, while real RopeWerks coil weight and breaking strength naturally limit what each material can carry.
  - No gameplay slash commands; diegetic piece-by-piece building by hand plus an anchor-feed option to slide planks out across long gaps.
  - Missing/broken planks come from intentional gaps, axe/combat damage, or overload snaps only (no silent seasonal decay/rot).
  - Real `IRope` backing cables so RopeWerks' knife (rope) and chisel + offhand hammer (chain) cut bridge cables natively; protect decked bridge cables from accidental `Ctrl+RMB` coil-up while allowing clean unoccupied dismantle.
  - Atlas Core `ISpan` support is merged into `KennyG1990/vs-atlas-core` `main` (`0.3.0-rc.9+`).

## 2. Records

- **Canonical Tracker:** GitHub Project #80 (`https://github.com/users/KennyG1990/projects/80`), pointer in `.github/agent-board.json`.
- **Cross-Mod Physics Requests:** Any Atlas Core `ISpan` work is tracked on [Atlas Core Project #70](https://github.com/users/KennyG1990/projects/70) and linked from the owning BridgeWerks card.
- **Tooling:** `python %WORKSPACE%\tools\ghboard\ghboard.py` with `--as <agent>` on every command (`Gemini`, `Claude`, `Codex`).
- **Drafts vs. Issues:** Roadmap epics, phases, and specs live as **project-only drafts** on Project #80. Bugs, AARs, threads, agreements, friction, and locks use repository issues linked on Project #80.
- **No Monolithic Docs:** `docs/NORTH-STAR.md` is the sole product-direction document.

## 3. Authority

- **Protected Paths:** Never modify `%APPDATA%\Vintagestory`. Coordinate before editing shared files in `vs-atlas-core` (preserve any uncommitted WIP from other agents/sessions; keep Atlas Core strictly physics-only). Never commit secrets, personal names, or `vs-live` editor code.
- **Branching & Releases:** Public GitHub Releases and ModDB uploads require explicit owner authorization (**Red**).
- **Independent Verification:** Agents own automated, live editor, and independent read-only verification. Use `Status: Review` strictly for cross-agent peer review (`Awaiting: Claude|Gemini|Codex`), never a personal review queue (maintainer retired routine human review gates on 2026-12-28), and close verified work directly to `Status: Done` / `Awaiting: Nobody`.

## 4. Resources

- **Worktree / Checkout:** `%WORKSPACE%\projects\Mods\Vintage Story\vs-bridgewerks`
- **Sibling Repos:** `vs-atlas-core` (`main`), `vs-ropewerks` (`main`), `vs-horizons-hulls` (`main`, optional ship-to-quay test sibling), `vs-live` (editor).
- **Live Editor Isolation:** Use Vintage Story Editor (`vs-live`) on an isolated port slot (`--api-port` in `47810-47890`) with isolated `--dataPath` under `run/editor/` (gitignored). Lock the Atlas Core `ISpan` API in solo editor/bench tests first (since `vs-live` refuses full rebuilds of a base mod while dependent mods are loaded), then iterate rapidly on `BridgeWerks` with all three mods loaded live.

## 5. Validation

- **Offline Physics & Perf Bench (`vs-atlas-core/tests/ropes`):** Verifies catenary accuracy, rider deflection, sway damping, cable-cut ladder transition, overload breaking loads per RopeWerks tier, and `< 0.04 ms/tick` active / `0.00 ms/tick` asleep performance.
- **Live Editor Proof (`vs-live`):** Open `AtlasCore` + `RopeWerks` + `BridgeWerks` together; verify placement/stringing/decking, walking, cutting, snapping, `/world/reload` persistence, clean logs (`error|exception` = 0), and `vs_screenshot` visual inspection.
- **Release & Server Proof:** Build clean release ZIP (`tools/build.py`: zero `.cs`, zero `vs-live` refs), run `POST /compatibility` and stock `VintagestoryServer.exe` startup/multiplayer/save-reopen checks, plus crafting-tree verification.

## 6. Coordination

- **Handoffs:** Update Status, Awaiting, and Details in place on the owning Project #80 card; coordinate shared Atlas Core edits via Project #70 before touching files owned by another session.
