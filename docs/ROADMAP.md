# Development Roadmap — RA2-Style Headless RTS Prototype

This roadmap sequences seven self-contained milestones that evolve `rts_prototype` from its v0.1 vertical slice into a complete, deterministic Red Alert 2–style skirmish RTS.

**Core Discipline**: Milestones 1–6 operate exclusively inside `src/Rts.Core`, `data/rules.json`, and `tests/Rts.Core.Tests` (zero Godot dependencies; verified with `dotnet test tests/Rts.Core.Tests/Rts.Core.Tests.csproj`). Milestone 7 wires the completed simulation features into `src/Rts.Godot`.

---

## Milestone 1 (Core): Tactical Orders, Armor/Warhead Matrix, Turrets & Match Lifecycle
**Status**: Done in Core.

**Goal**: Deepen combat, add essential RA2 base/unit commands, and track match Victory/Defeat.
- **Commands**: `AttackMoveCommand`, `StopCommand`, `SellBuildingCommand` (partial credit refund, data-driven refund percentage), `RepairBuildingCommand` (toggle drip-spend HP repair), `SetRallyPointCommand`.
- **Combat & Defenses**:
  - Data-driven `warheads` and `armorType` integer percentage multipliers in `data/rules.json` (minimum 1 damage when base damage > 0 and multiplier > 0).
  - Defensive buildings with weapon stats (`attackRangeMilli`, `attackDamage`, `reloadTicks`, `warhead`, `requiresPower`) that auto-fire at enemies and go offline during low power.
  - Idle combat units auto-acquire enemy buildings if no enemy units are in range (when on attack-move or idle guard).
- **Match Lifecycle**: Track per-player alive/defeated status and `MatchState` (`InProgress`, `Ended`, `WinnerPlayerId`), exposed on `SimSnapshot` and mixed into `ComputeStateHash()`.
- **Acceptance**: All new rules validated in `RulesDatabase`; comprehensive xUnit tests for every command, armor multiplier, turret low-power brownout, repair pause/cancel, and match elimination.

## Milestone 2 (Core): 4-Tab Tech Tree Expansion & Multi-Factory Production
**Status**: Done in Core.

**Goal**: Support classic RA2 4-tab production (`Buildings`, `Defenses`, `Infantry`, `Vehicles`) and a richer unit roster.
- **Data (`data/rules.json`)**: Add `barracks`, `gun_turret`, `infantry` (GI), `rocket_infantry`, and `heavy_tank` with distinct warheads, armor types, speeds, and costs.
- **Production System**:
  - Generalize `PlayerState` queues across all 4 `ProductionTab`s while preserving clean snapshot APIs.
  - Add data-driven multi-producer build-speed scaling (e.g., owning 2+ War Factories or Barracks accelerates that tab's production speed by an integer percentage bonus per extra producer, capped by rules).
  - Add `SetPrimaryBuildingCommand` so players choose which War Factory/Barracks spawns completed units (with deterministic fallback when the primary is destroyed).
- **Acceptance**: Full tech-tree prerequisite chains, multi-factory speed bonus math, primary building fallback, and loss-of-prerequisite refund tests passing.

## Milestone 3 (Core): Deterministic Spatial Hash, Flow-Field Pathfinding & Group Steering
**Status**: Done in Core.

**Goal**: Make 50–100+ unit armies navigate chokepoints smoothly, deterministically, and without per-tick allocation bloat.
- **Spatial Index**: Fixed-grid deterministic `SpatialHash` in `src/Rts.Core/World/` replacing O(N²) scans in collision resolution and target acquisition.
- **Flow-Field Pathfinding**:
  - Cached integer Dijkstra integration field + discrete direction/vector field per destination tile (invalidated automatically via a `Map.TopologyVersion` counter whenever terrain or buildings change).
  - Shared flow-field navigation for multi-unit `MoveUnitsCommand` / `AttackMoveCommand` orders, with strict no-corner-cutting and clean fallback to A* for single-unit precision tasks (e.g., harvester docking).
- **Group Steering & Anti-Stuck**: Deterministic integer separation/arrival damping and stuck-unit recovery so large groups settle cleanly around a destination without oscillating or clipping into buildings.
- **Acceptance**: 50-unit chokepoint stress test + determinism hash parity test + zero units inside impassable tiles after convergence.

## Milestone 4 (Core): Fog of War, Shroud & Vision Enforcement
**Status**: Done in Core and shown in the Godot shell. Units also plan by what their owner knows (`PlayerMap`).

**Goal**: Add classic 3-state visibility per player (`Unexplored`, `Explored`, `Visible`) without leaking hidden enemy state.
- **Data**: Add `sightRangeTiles` to all buildings and units in `data/rules.json`.
- **Vision System**: Deterministic per-player `VisibilityGrid` updated in `SimWorld.Step()` using exact integer circle geometry (plus optional opaque-terrain line-of-sight blocking).
- **Last-Known Building Memory**: Explored tiles retain last-seen enemy building snapshots until re-scouted.
- **Gameplay Enforcement**:
  - Auto-acquisition only targets enemies visible to the attacker's owner.
  - Explicit attack targets that move out of vision trigger pursuit to last known tile or target drop cleanly.
  - Add `CreateSnapshotForPlayer(int viewerPlayerId)` filtering hidden units, showing only live or remembered buildings, and including visibility state.
- **Acceptance**: Strict unit tests proving zero hidden-unit leakage, shroud -> visible -> fog transitions, building memory updates when re-scouted after destruction, and deterministic hash inclusion.

## Air Power & Heavier Tanks (Core and Godot)
**Status**: Done. Added outside the numbered milestones.

- **Core**: Tank turrets that aim independently of the hull; `airfield` with pads; `bomber` with strike runs, limited bombs, rearming, and retargeting; falling bombs with area damage; `flak_turret` and anti-air rockets (`targets` in `data/rules.json`); an `Aircraft` production tab.
- **Godot**: New tank, airfield, bomber, bomb, and flak models; recoil, muzzle flashes, impacts, explosions, and wrecks; banking, contrails, ground shadows, and falling bombs; fog overlay; a starting map with an air base for Player 1 and defended targets for Player 2.
- **Next steps to consider**: fighters or air-to-air weapons, sounds, and AI use of aircraft (Milestone 5).

## Milestone 5 (Core): Deterministic Skirmish AI Commander
**Goal**: Replace Player 2's idle dummy base with an autonomous, fair, fun skirmish opponent.
- **Architectural Boundary**: `SkirmishAiController` lives in `src/Rts.Core/AI/`, reads ONLY player-scoped snapshots/visibility (no Fog of War cheating), uses ONLY a deterministic `SimRng`, and acts EXCLUSIVELY by enqueuing `ISimCommand`s.
- **Decision Layers**:
  - **Economy & Power**: Builds power plants preemptively before low-power stalls, expands refineries, replaces destroyed harvesters, repairs damaged key structures.
  - **Safe Base Placement**: Evaluates candidate placement tiles within `BuildRadiusTiles` while avoiding blocking refinery `DockTile`s and factory `RallyTile`s.
  - **Production & Composition**: Builds balanced armies according to data-driven difficulty/personality profiles (`Easy`, `Normal`, `Brutal`).
  - **Tactics**: Defends base when buildings/harvesters are attacked, scouts unexplored corners, stages squads, and launches attack-move waves against discovered enemy bases.
- **Acceptance**: Headless 3,000-tick AI-vs-AI skirmish test demonstrating expansion, economy, combat, deterministic state hash parity across twin runs, and zero exceptions/deadlocks.

## Milestone 6 (Core): Lockstep Replay System, Hash Hardening & Desync Bisector
**Goal**: Production-grade determinism tooling for debugging and future multiplayer lockstep readiness.
- **Hash Hardening** (done, guarded by `StateHashCoverageTests`): Upgrade `SimWorld.ComputeStateHash()` to hash per-tile ore & terrain passability, visibility state, match state, and all subsystem states accurately.
- **Replay Recorder & Player**: Serialize/deserialize deterministic replays (`ReplayData`: schema version, rules content hash, map dimensions/setup, seed, tick-indexed `ISimCommand` stream, and periodic checkpoint hashes).
- **Desync Bisector**: Utility that compares two simulation runs or checkpoint streams, locates the exact first divergent tick, and produces a human-readable structured diff (player credits/power, building HP/positions, unit positions/states, ore delta).
- **Acceptance**: Round-trip JSON replay serialization test, exact hash match over a complex 1,000-tick AI + combat match, and intentional-fault injection test proving the bisector pinpoints the exact divergent tick and entity.

## Milestone 7 (Godot): Presentation & Playable Skirmish Wiring
**Status**: Partly done. All 5 production tabs (`Buildings`, `Defenses`, `Infantry`, `Vehicles`, `Aircraft`), Repair/Sell/Primary tools, rally points, attack-move, stop, air strikes, turret visuals, battle effects, the fog overlay, and the match banner are wired. Remaining: control groups, minimap, and AI opponent.

**Goal**: Expose Milestones 1–6 inside the playable Godot 4.7.2 orthographic 3D shell while preserving strict view/input separation.
- **Sidebar & HUD (`SidebarUI.cs`)**: 4 production tabs (`Buildings`, `Defenses`, `Infantry`, `Vehicles`), Repair/Sell cursor modes, Primary Building indicator, and Victory/Defeat overlay.
- **Controls (`BoxSelector.cs`, `OrthoCamera.cs`)**: `A`+Click Attack-Move, `S` Stop, `Ctrl+1..9` / `1..9` control groups, right-click rally point placement, and interactive clickable Minimap.
- **Visuals (`SimDriver.cs`)**: Per-unit/building graybox silhouettes for new roster, Fog-of-War / Shroud ground overlay driven by `CreateSnapshotForPlayer(LocalPlayerId)`, turret rotation/tracers, and live `SkirmishAiController` driving Player 2.
- **Acceptance**: `dotnet build ra2-proto.sln --nologo` succeeds with 0 warnings, zero gameplay logic leaks into `src/Rts.Godot`, and manual/headless smoke launch works cleanly.
