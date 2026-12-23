# Technical Architecture & Simulation Invariants

## 1. Solution Structure

`BrownoutBrigade.sln` contains three `.NET 8` projects, all compiled with `<Nullable>enable</Nullable>` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`:

| Project | Path | SDK / Dependencies | Role |
| :--- | :--- | :--- | :--- |
| `Rts.Core` | `src/Rts.Core/Rts.Core.csproj` | `Microsoft.NET.Sdk` (zero NuGet deps) | Authoritative headless 20 Hz deterministic simulation |
| `Rts.Core.Tests` | `tests/Rts.Core.Tests/Rts.Core.Tests.csproj` | `Microsoft.NET.Sdk` + `xUnit` 2.9.2 | Unit, integration, and determinism verification suite |
| `Rts.Godot` | `src/Rts.Godot/Rts.Godot.csproj` | `Godot.NET.Sdk/4.7.2` | Thin 3D renderer and effects, orthographic camera, box selector, and sidebar HUD |

### Build & Test Commands
- **Headless Core & Tests (works anywhere with `.NET 8` SDK, no Godot required):**
  ```bash
  dotnet test tests/Rts.Core.Tests/Rts.Core.Tests.csproj --nologo
  ```
- **Full Solution Build (requires `Godot.NET.Sdk/4.7.2` restore access):**
  ```bash
  dotnet build BrownoutBrigade.sln --nologo
  ```
- **Run Playable Godot Prototype:**
  ```bash
  godot --path src/Rts.Godot
  ```

---

## 2. Hard Invariants (`AGENTS.md` Contract)

Every modification to this repository MUST uphold these invariants:

1. **Zero Engine Coupling in Core**: `src/Rts.Core` MUST NEVER reference `Godot`, `GodotSharp`, or any presentation/UI types.
2. **Command-Only Mutation Boundary**: Outside initial scenario setup (`SpawnBuildingDirect`, `SpawnUnitDirect`, `Map.SetOre`, `Map.SetTerrainBlocked`), all gameplay state mutations happen inside `SimWorld.Step()` driven by immutable `ISimCommand` records drained at tick start.
3. **Strict Integer Determinism in Core**:
   - Spatial coordinates use integer milli-tiles (`1000 = 1.0 tile`) via `Int2` and `MilliPos`.
   - Time uses integer ticks (`20 ticks = 1 second`).
   - **FORBIDDEN in `src/Rts.Core`**: `float`, `double`, `decimal`, `DateTime`, `TimeSpan`, `Stopwatch`, `Environment.TickCount`, `System.Random`, `Guid.NewGuid()`, and nondeterministic iteration over unordered `Dictionary`/`HashSet` when order affects state.
   - Use `IntMath` (`Abs`, `Min`, `Max`, `Clamp`, `FloorDiv`, `ISqrt`) and `SimWorld.Rng` (`SimRng`, SplitMix64).
   - Break all spatial/entity ties deterministically (e.g., `Y` then `X` via `Int2.CompareTo`, or ascending `Entity.Id`).
4. **Data-Driven Stats**: Never hardcode gameplay numbers (costs, HP, damage, range, build ticks, footprints, speeds, armor multipliers, sight ranges) in C#. Define them in `data/rules.json` and validate them strictly in `RulesDatabase`.
5. **State Hash Completeness**: Any new simulation state that affects future ticks MUST be mixed into `SimWorld.ComputeStateHash()` in deterministic order.
6. **Hot-Loop Allocation Discipline**: Reuse scratch buffers (like `_scratchWaypoints`, `_tickCommands`, generation-stamped pathfinder arrays) inside `SimWorld.Step()` rather than allocating per-unit collections every tick.
7. **Core vs. Godot Scope Separation**: Keep Core simulation changes and Godot presentation changes in separate turns/commits unless explicitly instructed otherwise.

---

## 3. Core Module Map (`src/Rts.Core`)

### `Math/`
- `Int2` (`readonly record struct`): Tile coordinate `(X, Y)` with Manhattan, Chebyshev, squared Euclidean distance (`long`), and deterministic `Y`-then-`X` `IComparable<Int2>`.
- `MilliPos` (`readonly record struct`): Sub-tile position in milli-tiles. `FromTileCenter` places a unit at `(tile.X * 1000 + 500, tile.Y * 1000 + 500)`. `ToTile` uses `IntMath.FloorDiv` to handle negative coordinates safely.
- `Heading` (`readonly record struct`): Integer direction vector of length `4096`. `FromVector`, `TurnToward` (bounded turn per tick), and `TurnRadiusMilli` replace angles, so no trigonometry is needed.
- `IntMath`: Exact `FloorDiv`, Newton-Raphson `ISqrt(long)`, `Abs`, `Min`, `Max`, `Clamp`.
- `SimRng`: Seeded `SplitMix64` PRNG with rejection-sampled `NextInt(min, max)` and exposed `State` for hashing.

### `Rules/`
- `SimRules.cs`: Immutable record definitions (`SimConfig`, `OreConfig`, `BaseConfig`, `MatchConfig`, `WarheadDef`, `BuildingDef`, `UnitDef`, `AircraftDef`, `BombDef`), `UnitCategories`, and `RulesValidationException`. `DamageAgainst(armorType)` on the defs is the only place damage is computed.
- `RulesDatabase.cs`: Loads `data/rules.json` (case-insensitive, comments/trailing commas allowed), validates numeric ranges, non-empty IDs, 2-element offsets/footprints, and cross-references (`prerequisites`, `spawnsUnitOnPlace`, warheads, and armor types), and exposes sorted `BuildingIds` / `UnitIds` (`StringComparer.Ordinal`).

### `World/`
- `IPassabilityMap.cs`: What pathfinding needs to know about a map. Implemented by `GridMap` (the truth) and by `PlayerMap` (what one player knows).
- `GridMap.cs`: Flat 1D arrays (`Width * Height`, default `64x64`) for `_terrainBlocked`, `_buildingOccupancy` (`0` = empty, `>0` = building ID), and `_oreAmount`, plus a `TopologyVersion` counter incremented on passability changes and an `OreLayoutVersion`. Note: `SetBuildingOccupancy` clears ore under the building footprint.
- `SpatialHash.cs`: Fixed-grid deterministic spatial index (`4×4`-tile cells, flat intrusive linked lists, zero per-tick allocations) rebuilt in `SimWorld.Step()` for O(1)-cell combat acquisition, turret targeting, and unit collision resolution.
- `FlowField.cs`: Cached integer Dijkstra integration + 8-way direction field (`FlowFieldCache`, bounded LRU, buffer pooling) obeying strict no-corner-cutting and auto-invalidating whenever the map's `TopologyVersion` changes. Each player has their own cache, because each knows a different map.
- `AStarPathfinder.cs`: Reusable 8-directional integer A* (`CardinalCost = 10`, `DiagonalCost = 14`, Octile heuristic). Uses generation counters (`_openGen`, `_closedGen`) to avoid clearing arrays each call, strict no-corner-cutting on diagonals, binary min-heap with deterministic tie-breaking `(F, H, Y, X)`, and `allowAdjacentToBlockedGoal` for approaching buildings.
- `BuildingEntity.cs`: Stores `Id`, `OwnerId`, `DefId`, `Def`, `OriginTile`, `Hp`. Helpers: `DockTile`, `RallyTile`, `CenterPos`, `NearestPointMilli`, `MinTileDistanceSquaredToFootprint`. Also holds repair, rally point, primary-producer, turret, and aircraft pad state. `RallyTile` is the spawn exit; `RallyPoint` is the player-chosen destination.

### `Units/`
- `UnitEntity.cs`: Composition-based unit state: movement waypoints (`Waypoints`, `WaypointIndex`, `PathGoalTile`, `PathAdjacentToBlockedGoal`), shared flow-field navigation state (`FlowGoalTile`, `LastSettledFlowGoal`, `StuckTicks`), optional `HarvesterState` (created when `Def.CarryCapacity > 0`), optional `CombatState` (created when `Def.AttackDamage > 0`; holds the turret's `AimHeading`), and optional `AircraftState` (created for aircraft).
- `UnitMover.cs`:
  - `AssignPath`: Runs A* from `unit.Pos.ToTile()` to `goalTile` (used for single-unit moves, harvesters, rally points, and explicit target chase).
  - `StepUnit`: Plans on the owner's `PlayerMap` and checks every actual step against the real `GridMap`, so a unit can bump into a building its owner has not seen but never reacts to it beforehand. Dispatches to `StepFlowUnit` for shared flow-field group orders (with local integer separation steering, outward-wave arrival settling, wall sliding, and anti-stuck recovery) or follows A* waypoints with automatic replanning.
  - `ResolveCollisions`: 3-iteration `SpatialHash`-accelerated integer circle-circle separation with rounded division that checks `map.IsPassable` so units are never pushed into buildings or blocked terrain.
- `HarvesterAgent.cs`: 5-state FSM (`Idle`, `MovingToOre`, `Harvesting`, `ReturningToRefinery`, `Unloading`). Picks the nearest ore its owner has seen and the nearest owned refinery (tie-breaking by `Y/X` or lowest `Id`).
- `CombatSystem.cs`:
  - `IssueMoveOrder` (move and attack-move): Deduplicates & sorts unit IDs, clears combat target, assigns shared flow-field goals for multi-unit orders (`Count > 1`) or A* paths for single-unit orders, and updates harvester state if directed onto ore.
  - `IssueAttackCommand`: Validates target exists and belongs to another player, sets `Combat.TargetEntityId`.
  - `StepCombat`: Decrements reload cooldowns, swings turrets toward their target (`turretTurnRate`; a shot waits until the gun points at it), validates explicit targets, auto-acquires the nearest enemy unit (then buildings, armed first, when idle or attack-moving), pauses/resumes attack-moves, applies warhead-scaled damage when `distSq <= rangeSq`, records `AttackEventSnapshot`, or chases out-of-range explicit targets. Attacks resolve in ascending unit ID, so in an exactly even duel the lower ID fires first.
  - `TrackTargets`: At the end of the tick, notes where explicit targets were last seen and drops those that visibly died. A target that dies in fog is chased to its last known tile, as if it were alive.
- `TurretSystem.cs`: Auto-fire for armed buildings, with a low-power cutoff for `requiresPower` turrets.
- `AircraftState.cs` / `AircraftSystem.cs`: Jets. Phases are `Parked`, `TakingOff`, `Inbound`, `BombRun`, `Returning`, `Landing`, and `Holding` (no pad to go to). Jets ignore terrain, buildings, and unit collisions, and turn on a real radius. `AssignStrike` handles orders, retargeting, and staggered take-offs; `UpdateHome` finds a new pad when an airfield is lost, and a jet without one goes down after `maxHomelessTicks`. A strike on a target that slips into fog goes to where it was last seen.
- `BombEntity.cs` / `BombSystem.cs`: Falling bombs and their blast. Damage falls off linearly to `edgeDamagePct` at the rim and hurts everyone on the ground, including the owner's own units.

### `Vision/`
- `VisibilityGrid.cs`: One player's `Unexplored` / `Explored` / `Visible` state per tile, plus `RememberedBuilding`s.
- `VisionSystem.cs`: Rebuilds visibility from sight ranges (integer circles, optional opaque terrain; aircraft see over it), and updates building memory.
- `PlayerMap.cs`: The map as one player knows it: terrain, own and remembered buildings, and the ore amounts last seen. Orders, paths, flow fields, harvesters, and rally points go by it, so what a unit does never gives away something its owner has not seen.

### `Progression/` (stub)
- `ITierable`, `TierDef`, `TierSystem`: placeholders for tier-leveling units and structures. All members are inert. `UpgradeTierCommand` reaches `TierSystem.TryBeginUpgrade`, which always rejects. Intended call sites are listed on `TierSystem`.

### `Simulation/`
- `ISimCommand.cs` & `CommandQueue.cs`: FIFO queue drained at start of `SimWorld.Step()`.
- `PlayerState.cs`: Tracks `PlayerId`, `Credits`, `PowerProduced`, `PowerConsumed`, `IsLowPower`, `BuildingQueue`, `VehicleQueue`, `InfantryQueue`, `DefenseQueue`, `AircraftQueue` (also as ordered `Queues`), and `IsDefeated`.
- `PowerGrid.cs`: Sums positive/negative `Def.Power` across non-destroyed buildings per player.
- `ProductionQueue.cs`: Continuous drip-spend queue (`TargetProgress = buildTicks * 100`; advances `+100`/tick normally or `+LowPowerBuildSpeedPct` under low power; integer ceiling drip spend; partial credit step on low funds; `IsReady` hold for buildings vs. immediate spawn at producer `RallyTile` for units; a finished aircraft waits until a pad is free; full `SpentCredits` refund on cancel or lost prerequisite, dropping only the items that can no longer be built).
- `SimWorld.cs`: Owns entities, map, RNG, pathfinder, command queue, `CurrentTick`, `CreateSnapshot()` (sees everything; for tests and tools), `CreateSnapshotForPlayer(id)` (what that player may know; for the view and for AI), and `ComputeStateHash()`. Entity IDs are counted per player (player 1 gets 1, 3, 5…, player 2 gets 2, 4, 6…), so your own IDs do not reveal how much the enemy has built.
- `BaseManagement.cs`: Sell, repair, rally point, and primary-producer logic.
- `MatchSystem.cs`: `MatchState` (`Phase`, `WinnerPlayerId`, `EndedAtTick`) and end-of-tick elimination.
- `SimSnapshot.cs`: Immutable DTO graph consumed by `Rts.Godot` and tests.

---

## 4. Authoritative Tick Order (`SimWorld.Step()`)

All simulation logic executes in this exact deterministic sequence every tick:

1. **Clear transient tick events** (attacks, explosions, destructions) and make sure vision is current.
2. **Drain & execute `CommandQueue`** in FIFO order (`ExecuteCommand`).
3. **Record interpolation baseline** (`PrevPos`, `PrevHeading`, `PrevAimHeading`, `PrevAltitudeMilli`).
4. **Step production queues, then repairs** for each player in ascending `PlayerId` order (`Queues`, then `BaseManagement.StepRepairs`).
5. **Step autonomous unit AI** (`HarvesterAgent.Step` for units with `Harvester != null`).
6. **Step combat** (`CombatSystem.StepCombat` — cooldowns, turret traverse, target resolution, auto-acquire, damage, chase repathing). Then `TurretSystem.StepTurrets` per player, so units fire before turrets.
7. **Step ground movement** (`UnitMover.StepUnit` for each unit).
8. **Step aircraft, then bombs** (`AircraftSystem.Step`, `BombSystem.Step`).
9. **Resolve ground unit collisions** (`UnitMover.ResolveCollisions`).
10. **Sweep destroyed entities** (remove dead units & buildings; clear building occupancy; if any building was destroyed, recalculate `PowerGrid` and run `ValidateAfterLoss` on player queues).
11. **Evaluate the match** (`MatchSystem.Evaluate`), sweeping again if a player was just defeated.
12. **Refresh vision** (visibility, building memory, `PlayerMap`), then **track targets** (`CombatSystem.TrackTargets`, `AircraftSystem.TrackTargets`) against what is visible now.
13. **Increment `CurrentTick`**.

---

## 5. Presentation Layer Architecture (`src/Rts.Godot`)

`Rts.Godot` strictly observes `SimSnapshot` and submits `ISimCommand`s:
- **`SimDriver.cs`**: Loads `data/rules.json`, sets up the skirmish, runs the fixed-timestep accumulator (`delta` clamped to `0.25s`, stepping `SimWorld` at 20 Hz), and passes each tick's `CreateSnapshotForPlayer(LocalPlayerId)` to the views, interpolated with `alpha = accumulator / tickInterval`. Turns attack, explosion, and destruction events into effects. Manages the placement ghost via `CanPlaceBuilding`, and owns selection (units or one building) and the `CursorMode` (`Select`, `AttackMove`, `Repair`, `Sell`).
- **`SkirmishMap.cs`**: The starting position of both players.
- **`UnitView.cs`** / **`HealthBar.cs`**: One unit's model: hull and turret heading, recoil, banking, altitude and ground shadow, ammo pips, selection ring, HP bar.
- **`BattleEffects.cs`** / **`ParticleLayer.cs`** / `Shaders/`: Muzzle flashes, projectiles, impacts, explosions, smoke, contrails, scorch marks, and wrecks. Particles are drawn as a few multimeshes. Purely cosmetic; they never talk to the simulation.
- **`FogOverlay.cs`**: Darkens the ground from the snapshot's visibility: black where unexplored, dim where explored.
- **`ModelLibrary.cs`**: Loads the models and tints them in the owner's color.
- **`OrthoCamera.cs`**: 45° isometric `Camera3D` with WASD/arrow/edge pan (with right-edge delay near sidebar), middle-mouse drag, cursor-anchored smooth zoom, and `Space`/`Home` base snap. Confines the mouse to the focused window (`F10` toggles). Letter keys pan only while no units are selected, because `A` and `S` are then orders.
- **`BoxSelector.cs`**: Ground plane raycasting (`Y = 0`) and everything the left button does on the playfield: selecting, move/attack/air strike/rally orders, building placement, repair/sell clicks, and the drag rectangle, whose start is a ground point re-projected every frame. A click is resolved when the button goes down (`SimDriver.ResolveClick`) and carried out when it comes up. Right-click cancels or deselects. Also handles the `A` / `S` / `Esc` hotkeys.
- **`MouseCursors.cs`**: The green move and red attack cursors. They follow `SimDriver.HoveredClick`, the same decision a click uses.
- **`DisplaySettings.cs`**: Full Screen setting (sidebar toggle, `F11`, `Alt+Enter`), saved in `user://settings.cfg`. Full screen is borderless; the mouse trap works the same in both modes.
- **`SidebarUI.cs`**: Fixed 240 px right-hand HUD showing credits, vertical color-coded power bar, `Buildings`/`Defenses`/`Infantry`/`Vehicles`/`Aircraft` tabs, Repair/Sell/Primary tools, a context hint line, unlocked tech grid, progress/READY/`NO $` overlays, and left-click queue/place + right-click cancel.
- **`MatchOverlay.cs`**: Victory / Defeat / Draw banner driven by `SimSnapshot.Match`.

---

## 6. Known Baseline Gaps & Technical Debt

Documented deliberately so future milestones address them cleanly:
1. **Determinism Test Depth**: `SimWorldDeterminismTests.TwoSimWorlds_SameSeedAndCommandStream_ProduceIdenticalStateHashesAfter500Ticks` does not spawn initial buildings/units before enqueuing commands (covered instead by `BattleDeterminismTests`, `FlowFieldAndSteeringTests`, and the air strike determinism test). `StateHashCoverageTests` fails when a new mutable field on a unit, building, or player is missing from the hash.
2. **Combat Auto-Acquisition**: Units never chase auto-acquired targets, so an attacker that outranges them is not pursued. Turrets do not fire on buildings.
3. **No Opponent AI**: Player 2 has no controller. Its units and turrets only defend themselves.
4. **Enemy IDs**: The ID of an enemy unit in view still shows roughly how many things that enemy has created.
