# Technical Architecture & Simulation Invariants

## 1. Solution Structure

`ra2-proto.sln` contains three `.NET 8` projects, all compiled with `<Nullable>enable</Nullable>` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`:

| Project | Path | SDK / Dependencies | Role |
| :--- | :--- | :--- | :--- |
| `Rts.Core` | `src/Rts.Core/Rts.Core.csproj` | `Microsoft.NET.Sdk` (zero NuGet deps) | Authoritative headless 20 Hz deterministic simulation |
| `Rts.Core.Tests` | `tests/Rts.Core.Tests/Rts.Core.Tests.csproj` | `Microsoft.NET.Sdk` + `xUnit` 2.9.2 | Unit, integration, and determinism verification suite |
| `Rts.Godot` | `src/Rts.Godot/Rts.Godot.csproj` | `Godot.NET.Sdk/4.7.2` | Thin 3D graybox renderer, orthographic camera, box selector, and sidebar HUD |

### Build & Test Commands
- **Headless Core & Tests (works anywhere with `.NET 8` SDK, no Godot required):**
  ```bash
  dotnet test tests/Rts.Core.Tests/Rts.Core.Tests.csproj --nologo
  ```
- **Full Solution Build (requires `Godot.NET.Sdk/4.7.2` restore access):**
  ```bash
  dotnet build ra2-proto.sln --nologo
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
- `IntMath`: Exact `FloorDiv`, Newton-Raphson `ISqrt(long)`, `Abs`, `Min`, `Max`, `Clamp`.
- `SimRng`: Seeded `SplitMix64` PRNG with rejection-sampled `NextInt(min, max)` and exposed `State` for hashing.

### `Rules/`
- `SimRules.cs`: Immutable record definitions (`SimConfig`, `OreConfig`, `BaseConfig`, `MatchConfig`, `WarheadDef`, `BuildingDef`, `UnitDef`), `UnitCategories`, and `RulesValidationException`. `DamageAgainst(armorType)` on the defs is the only place damage is computed.
- `RulesDatabase.cs`: Loads `data/rules.json` (case-insensitive, comments/trailing commas allowed), validates numeric ranges, non-empty IDs, 2-element offsets/footprints, and cross-references (`prerequisites`, `spawnsUnitOnPlace`, warheads, and armor types), and exposes sorted `BuildingIds` / `UnitIds` (`StringComparer.Ordinal`).

### `World/`
- `GridMap.cs`: Flat 1D arrays (`Width * Height`, default `64x64`) for `_terrainBlocked`, `_buildingOccupancy` (`0` = empty, `>0` = building ID), and `_oreAmount`, plus a `TopologyVersion` counter incremented on passability changes. Note: `SetBuildingOccupancy` clears ore under the building footprint. `FindNearestOreTile` and `FindNearestPassableTile` scan row-major (`Y` then `X`) for deterministic tie-breaking.
- `SpatialHash.cs`: Fixed-grid deterministic spatial index (`4×4`-tile cells, flat intrusive linked lists, zero per-tick allocations) rebuilt in `SimWorld.Step()` for O(1)-cell combat acquisition, turret targeting, and unit collision resolution.
- `FlowField.cs`: Cached integer Dijkstra integration + 8-way direction field (`FlowFieldCache`, bounded LRU, buffer pooling) obeying strict no-corner-cutting and auto-invalidating whenever `GridMap.TopologyVersion` changes.
- `AStarPathfinder.cs`: Reusable 8-directional integer A* (`CardinalCost = 10`, `DiagonalCost = 14`, Octile heuristic). Uses generation counters (`_openGen`, `_closedGen`) to avoid clearing arrays each call, strict no-corner-cutting on diagonals, binary min-heap with deterministic tie-breaking `(F, H, Y, X)`, and `allowAdjacentToBlockedGoal` for approaching buildings.
- `BuildingEntity.cs`: Stores `Id`, `OwnerId`, `DefId`, `Def`, `OriginTile`, `Hp`. Helpers: `DockTile`, `RallyTile`, `CenterPos`, `NearestPointMilli`, `MinTileDistanceSquaredToFootprint`. Also holds repair, rally point, primary-producer, and turret state. `RallyTile` is the spawn exit; `RallyPoint` is the player-chosen destination.

### `Units/`
- `UnitEntity.cs`: Composition-based unit state: movement waypoints (`Waypoints`, `WaypointIndex`, `PathGoalTile`, `PathAdjacentToBlockedGoal`), shared flow-field navigation state (`FlowGoalTile`, `LastSettledFlowGoal`, `StuckTicks`), optional `HarvesterState` (created when `Def.CarryCapacity > 0`), and optional `CombatState` (created when `Def.AttackDamage > 0`).
- `UnitMover.cs`:
  - `AssignPath`: Runs A* from `unit.Pos.ToTile()` to `goalTile` (used for single-unit moves, harvesters, rally points, and explicit target chase).
  - `StepUnit`: Dispatches to `StepFlowUnit` for shared flow-field group orders (with local integer separation steering, outward-wave arrival settling, wall sliding, and anti-stuck recovery) or follows A* waypoints with automatic replanning.
  - `ResolveCollisions`: 3-iteration `SpatialHash`-accelerated integer circle-circle separation with rounded division that checks `map.IsPassable` so units are never pushed into buildings or blocked terrain.
- `HarvesterAgent.cs`: 5-state FSM (`Idle`, `MovingToOre`, `Harvesting`, `ReturningToRefinery`, `Unloading`). Picks nearest ore tile and nearest owned refinery (tie-breaking by `Y/X` or lowest `Id`).
- `CombatSystem.cs`:
  - `IssueMoveOrder` (move and attack-move): Deduplicates & sorts unit IDs, clears combat target, assigns shared flow-field goals for multi-unit orders (`Count > 1`) or A* paths for single-unit orders, and updates harvester state if directed onto ore.
  - `IssueAttackCommand`: Validates target exists and belongs to another player, sets `Combat.TargetEntityId`.
  - `StepCombat`: Decrements reload cooldowns, validates explicit targets, auto-acquires the nearest enemy unit (then buildings, armed first, when idle or attack-moving), pauses/resumes attack-moves, applies warhead-scaled damage when `distSq <= rangeSq`, records `AttackEventSnapshot`, or chases out-of-range explicit targets.
- `TurretSystem.cs`: Auto-fire for armed buildings, with a low-power cutoff for `requiresPower` turrets.

### `Progression/` (stub)
- `ITierable`, `TierDef`, `TierSystem`: placeholders for tier-leveling units and structures. All members are inert. `UpgradeTierCommand` reaches `TierSystem.TryBeginUpgrade`, which always rejects. Intended call sites are listed on `TierSystem`.

### `Simulation/`
- `ISimCommand.cs` & `CommandQueue.cs`: FIFO queue drained at start of `SimWorld.Step()`.
- `PlayerState.cs`: Tracks `PlayerId`, `Credits`, `PowerProduced`, `PowerConsumed`, `IsLowPower`, `BuildingQueue`, `VehicleQueue`, `InfantryQueue` (also as ordered `Queues`), and `IsDefeated`.
- `PowerGrid.cs`: Sums positive/negative `Def.Power` across non-destroyed buildings per player.
- `ProductionQueue.cs`: Continuous drip-spend queue (`TargetProgress = buildTicks * 100`; advances `+100`/tick normally or `+LowPowerBuildSpeedPct` under low power; integer ceiling drip spend; partial credit step on low funds; `IsReady` hold for buildings vs. immediate spawn at producer `RallyTile` for units; full `SpentCredits` refund on cancel or lost prerequisite, dropping only the items that can no longer be built).
- `SimWorld.cs`: Owns entities, map, RNG, pathfinder, command queue, `CurrentTick`, `CreateSnapshot()`, and `ComputeStateHash()`.
- `BaseManagement.cs`: Sell, repair, rally point, and primary-producer logic.
- `MatchSystem.cs`: `MatchState` (`Phase`, `WinnerPlayerId`, `EndedAtTick`) and end-of-tick elimination.
- `SimSnapshot.cs`: Immutable DTO graph consumed by `Rts.Godot` and tests.

---

## 4. Authoritative Tick Order (`SimWorld.Step()`)

All simulation logic executes in this exact deterministic sequence every tick:

1. **Clear transient tick events** (`_lastTickAttacks.Clear()`).
2. **Drain & execute `CommandQueue`** in FIFO order (`ExecuteCommand`).
3. **Record interpolation baseline** (`unit.PrevPos = unit.Pos` for all units).
4. **Step production queues, then repairs** for each player in ascending `PlayerId` order (`BuildingQueue`, `VehicleQueue`, `InfantryQueue`, then `BaseManagement.StepRepairs`).
5. **Step autonomous unit AI** (`HarvesterAgent.Step` for units with `Harvester != null`).
6. **Step combat** (`CombatSystem.StepCombat` — cooldowns, target resolution, auto-acquire, damage, chase repathing). Then `TurretSystem.StepTurrets` per player, so units fire before turrets.
7. **Step movement** (`UnitMover.StepUnit` for each unit).
8. **Resolve unit-unit collisions** (`UnitMover.ResolveCollisions`).
9. **Sweep destroyed entities** (remove dead units & buildings; clear building occupancy; if any building was destroyed, recalculate `PowerGrid` and run `ValidateAfterLoss` on player queues).
10. **Evaluate the match** (`MatchSystem.Evaluate`), sweeping again if a player was just defeated.
11. **Increment `CurrentTick`**.

---

## 5. Presentation Layer Architecture (`src/Rts.Godot`)

`Rts.Godot` strictly observes `SimSnapshot` and submits `ISimCommand`s:
- **`SimDriver.cs`**: Loads `data/rules.json`, initializes a 2-player 64x64 skirmish scenario (Player 1 ConYard + 4x4 ore patch; Player 2 idle base + 2 tanks), runs fixed-timestep accumulator (`delta` clamped to `0.25s`, stepping `SimWorld` at 20 Hz), interpolates unit visuals with `alpha = accumulator / tickInterval`, syncs graybox 3D meshes/HP bars/ore/tracers, and manages placement ghost preview via `CanPlaceBuilding`. Also owns selection (units or one building) and the `CursorMode` (`Select`, `AttackMove`, `Repair`, `Sell`), and draws turret aim, building status labels, and the rally flag.
- **`OrthoCamera.cs`**: 45° isometric `Camera3D` with WASD/arrow/edge pan (with right-edge delay near sidebar), middle-mouse drag, cursor-anchored smooth zoom, and `Space`/`Home` base snap. Letter keys pan only while no units are selected, because `A` and `S` are then orders.
- **`BoxSelector.cs`**: Screen-space drag rectangle, ground plane raycasting (`Y = 0`), single/multi selection, building placement click, and right-click move/attack command submission. Also handles the `A` / `S` / `Esc` hotkeys, repair/sell clicks, and right-click rally points.
- **`SidebarUI.cs`**: Fixed 240 px right-hand HUD showing credits, vertical color-coded power bar, `Buildings`/`Infantry`/`Vehicles` tabs, Repair/Sell/Primary tools, a context hint line, unlocked tech grid, progress/READY/`NO $` overlays, and left-click queue/place + right-click cancel.
- **`MatchOverlay.cs`**: Victory / Defeat / Draw banner driven by `SimSnapshot.Match`.

---

## 6. Known Baseline Gaps & Technical Debt

Documented deliberately so future milestones address them cleanly:
1. **Hash Coverage**: `SimWorld.ComputeStateHash()` currently hashes `Map.GetTotalOre()` (aggregate sum) rather than per-tile ore distribution and terrain passability; two maps with different ore layouts but equal total ore would hash identically.
2. **Determinism Test Depth**: `SimWorldDeterminismTests.TwoSimWorlds_SameSeedAndCommandStream_ProduceIdenticalStateHashesAfter500Ticks` does not spawn initial buildings/units before enqueuing commands (covered instead by `BattleDeterminismTests` and `FlowFieldAndSteeringTests`).
3. **Combat Auto-Acquisition**: Units never chase auto-acquired targets, so an attacker that outranges them is not pursued. Turrets do not fire on buildings.
4. **No Opponent AI or Fog of War**: Player 2 has no controller, and every unit can see the whole map.
