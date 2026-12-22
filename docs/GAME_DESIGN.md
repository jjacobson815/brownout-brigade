# Game Design Document — RA2-Style Headless RTS Prototype

## 1. Vision & Core Pillars

An isometric, base-building real-time strategy game inspired by **Command & Conquer: Red Alert 2**, engineered around four non-negotiable pillars:

1. **Classic Sidebar Macro + Snappy Tactical Micro**: Continuous drip-spend production via a right-hand tabbed sidebar, power-grid management, ore harvesting loops, and responsive unit control.
2. **Bit-Exact Determinism**: Every tick runs at a fixed `20 Hz` (`50 ms`) using pure integer milli-tile math (`1000 = 1.0 tile`) and a seeded `SplitMix64` PRNG (`SimRng`). Two runs with the same seed and `ISimCommand` stream produce identical 64-bit FNV-1a state hashes on every tick.
3. **Data-Driven Balance**: All economic, combat, tech-tree, and timing parameters live in `data/rules.json` and are validated on load by `RulesDatabase`. Zero hardcoded gameplay constants exist in C#.
4. **Strict Headless Core / Thin Presentation Split**: The entire game runs headless in `src/Rts.Core` (`.NET 8`, zero engine dependencies) for rapid automated testing, replay verification, and AI-vs-AI simulation; `src/Rts.Godot` renders immutable snapshots and forwards player input as commands.

---

## 2. Current Playable Vertical Slice (v0.1 Baseline)

The prototype already implements a working end-to-end economy, production, harvesting, and combat loop on a `64x64` tile skirmish map:

### Economy & Power Loop
- **Starting State**: Players start with `5,000` credits (`sim.startingCredits`) and a `Construction Yard` (`conyard`).
- **Drip-Spend Production**: Credits drain smoothly proportional to progress per tick rather than upfront. If credits hit `0`, active production pauses (`IsPausedNoCredits = true`) and resumes automatically once a harvester unloads. Canceling refunds exact `SpentCredits`.
- **Multi-Factory Scaling**: Owning additional Barracks or War Factories speeds up that tab's unit production by `+25%` per extra producer (`sim.extraProducerSpeedBonusPct`), capped at `+100%` (`sim.maxProducerSpeedBonusPct`), stacking multiplicatively with low power.
- **Power Grid**: Net power is recalculated whenever buildings are placed or destroyed (`PowerProduced` vs. `PowerConsumed`). When `PowerConsumed > PowerProduced` (`IsLowPower`), production speed drops to `50%` (`sim.lowPowerBuildSpeedPct`).
- **Build Radius**: Structures can only be placed within `6` tiles (`sim.buildRadiusTiles`) of a friendly building with `providesBuildRadius: true` (currently `conyard`), on clear passable tiles unoccupied by units.
- **Ore Harvesting**: Placing an `Ore Refinery` auto-spawns an `Ore Miner` (`harvester`) at its dock tile. Harvesters autonomously cycle through `Idle -> MovingToOre -> Harvesting -> ReturningToRefinery -> Unloading` (`25` ore/tick, `1000` carry capacity, `40`-tick unload, `1` credit/ore).

### Current Entity Roster (`data/rules.json`)

| Type | ID | Display Name | Cost | Build Ticks | HP | Footprint / Speed | Power | Prerequisites | Special Behavior |
| :--- | :--- | :--- | :---: | :---: | :---: | :---: | :---: | :--- | :--- |
| Building | `conyard` | Construction Yard | 2500 | 200 | 1000 | 3x3 | 0 | — | `providesBuildRadius: true` |
| Building | `power_plant` | Power Plant | 600 | 100 | 500 | 2x2 | +100 | `conyard` | Powers base & removes low-power penalty |
| Building | `refinery` | Ore Refinery | 2000 | 180 | 900 | 3x2 | -50 | `power_plant` | Auto-spawns `harvester`; dock offset `[1, 2]` |
| Building | `barracks` | Barracks | 500 | 100 | 600 | 2x2 | -10 | `power_plant` | Produces `infantry`; rally offset `[0, 2]` |
| Building | `war_factory` | War Factory | 2000 | 180 | 1000 | 3x3 | -50 | `refinery` | Produces `vehicle`; rally offset `[1, 3]` |
| Building | `pillbox` | Pillbox | 500 | 80 | 400 | 1x1 | 0 | `barracks` | Defense tab; range `5000m`, `20` `small_arms`, `10`-tick reload; needs no power |
| Building | `gun_turret` | Gun Turret | 800 | 120 | 450 | 1x1 | -25 | `barracks` | Defense tab; range `6500m`, `45` `ap_shell`, `35`-tick reload; offline in low power |
| Building | `flak_turret` | Flak Turret | 700 | 100 | 400 | 1x1 | -25 | `barracks` | Defense tab; anti-air only; range `8000m`, `26` `flak`, `10`-tick reload; offline in low power |
| Building | `airfield` | Airfield | 1200 | 160 | 800 | 5x3 | -40 | `refinery` | Produces `aircraft`; 4 pads, one jet each |
| Unit | `harvester` | Ore Miner | 1400 | 160 | 600 | 75 m/tick, r=420 | — | `refinery` | Carry `1000`, unload `40` ticks |
| Unit | `light_tank` | Grizzly Tank | 700 | 100 | 300 | 110 m/tick, r=380 | — | `war_factory` | Range `5000m` (5 tiles), `44` `ap_shell`, `30`-tick reload; turret |
| Unit | `heavy_tank` | Rhino Tank | 900 | 130 | 450 | 85 m/tick, r=420 | — | `war_factory` | Heavy armor; range `5500m`, `70` `ap_shell`, `40`-tick reload; slower turret |
| Unit | `infantry` | Rifle Infantry | 200 | 50 | 125 | 60 m/tick, r=200 | — | `barracks` | Range `4000m`, `15` `small_arms`, `15`-tick reload |
| Unit | `rocket_infantry` | Rocket Infantry | 300 | 70 | 100 | 50 m/tick, r=200 | — | `barracks` | Range `5500m`, `40` `rocket`, `50`-tick reload; hits ground and air |
| Unit | `bomber` | Vulture Bomber | 1200 | 180 | 240 | 300 m/tick, flies | — | `airfield` | 4 bombs: `130` `bomb` each, `1700m` blast radius, `35%` at the edge; `40` ticks to rearm each |

### Current Commands & Combat
- **Supported `ISimCommand`s**: `QueueBuildCommand`, `CancelBuildCommand`, `PlaceBuildingCommand`, `MoveUnitsCommand`, `AttackTargetCommand`, `AttackMoveCommand`, `AirStrikeCommand`, `StopCommand`, `SellBuildingCommand`, `RepairBuildingCommand`, `SetRallyPointCommand`, `SetPrimaryBuildingCommand`, `UpgradeTierCommand` (stub, always rejected).
- **Movement & Collisions**: 8-directional integer A* with strict no-corner-cutting, goal tile spreading for multi-unit move orders, and 2-pass integer circle-circle separation.
- **Combat**: Hitscan single-target attacks with per-unit reload cooldowns. Damage is scaled by a warhead-vs-armor percentage matrix. Combat units auto-acquire the nearest enemy *unit* in range (deterministic tie-break by lowest entity ID); idle and attack-moving units fall back to enemy buildings, armed ones first. Explicit `AttackTargetCommand` chases moving targets or approaches building footprints until in range.

- **Tank Turrets**: Tanks aim independently of the hull. The turret swings at `turretTurnRate`, and the gun fires only once it points at the target.
- **Turrets**: Armed buildings auto-fire at the nearest enemy unit they can damage. `requiresPower` turrets go offline while their owner is in low power.
- **Base Management**: Selling refunds `base.sellRefundPct` of cost. Repair toggles a drip-spend heal (`base.repairHpPerTick`, `base.repairCostPct` of cost for a full bar) that pauses at insufficient credits.

### Air Power
- **Strike runs**: Order jets onto a ground point or an enemy. They take off one after another, fly over terrain and buildings, drop their bombs in a line across the target, return, land, and rearm. A jet that still has bombs can be sent again at once.
- **Pads**: Each jet needs its own pad. A finished bomber waits in production until one is free. If its airfield is destroyed or sold, a jet moves to a free pad elsewhere; without one it circles and goes down after `maxHomelessTicks`.
- **Orders mid-flight**: `StopCommand` calls jets home with the bombs they have left. A new target redirects them, even in the middle of a run. A target that dies in view ends the strike; one that slips into fog is bombed where it was last seen.
- **Blasts hurt everyone on the ground**, including your own forces. Bombs do full damage to infantry and light armor, 80% to heavy armor, and 60% to structures.
- **Counterplay**: Only weapons whose `targets` include `air` (flak turret, rocket infantry) can hit a flying jet. A parked jet is a ground target: tanks and rifles can hit it, flak cannot.

### Fog of War
- Every unit and building sees `sightRangeTiles` around it, and jets reveal the ground they fly over. Enemies are shown only while in view. Buildings are remembered as last seen.
- Units go by what their owner knows. Harvesters look only for ore you have seen, paths avoid only buildings you have seen, and a new building must be placed entirely in view.

### Win Conditions
- `match.defeatCondition` in `data/rules.json` selects the elimination rule:
  - `all_buildings` (default): losing your last building eliminates you, and your leftover units are destroyed.
  - `all_buildings_and_units`: you are eliminated only when you own nothing.
- A player who only ever had units is eliminated when the last one dies. Slots that never owned anything are not contenders.
- The match ends when one contender remains. If the last contenders fall on the same tick, it is a draw (no winner). The result is final, and defeated players' commands are ignored.

---

## 3. Target Skirmish Experience (Design Goals)

To grow the vertical slice into a complete, replayable RA2-style skirmish game, the design targets six core systems:

1. **Tactical Orders & Base Management**:
   - `AttackMove`, `Stop`, `SetRallyPoint`, `SellBuilding` (partial credit refund + footprint clear), and `RepairBuilding` (continuous drip-spend HP restoration).
   - **Warhead vs. Armor Matrix**: Integer percentage multipliers in `data/rules.json` (e.g., `small_arms`, `ap_shell`, `rocket`, `explosive` vs. `infantry`, `light_armor`, `heavy_armor`, `structure`) so unit composition matters.
   - **Victory / Defeat Conditions**: Explicit match lifecycle tracking player elimination and match winner.
2. **Classic 4-Tab Tech Tree & Base Defenses**:
   - Four production tabs: `Buildings`, `Defenses`, `Infantry`, `Vehicles`.
   - New units & buildings: `barracks`, `infantry` (GI), `rocket_infantry`, `heavy_tank`, and power-dependent defensive turrets (`gun_turret` / `pillbox`) that auto-fire at enemies and go offline during low power if marked `requiresPower`.
   - Multiple production structures accelerate build speed (data-driven bonus) and support designating a Primary Producer.
3. **Scalable Group Locomotion**:
   - Large armies (30–100+ units) move smoothly through chokepoints via cached integer flow-fields, spatial-hash neighbor queries, and anti-oscillation local steering without losing determinism or leaking allocations.
4. **Fog of War & Shroud**:
   - Per-player 3-state visibility (`Unexplored`, `Explored`, `Visible`) driven by data-driven sight ranges, with last-known enemy structure snapshots and strict anti-cheat filtering (units/AI only react to visible threats).
5. **Autonomous Skirmish AI Opponent**:
   - A fair, deterministic `SkirmishAiController` that plays strictly through `ISimCommand` records and respects Fog of War: expands base economy, manages power, replaces lost harvesters, defends against raids, scouts, and launches coordinated attack waves across selectable difficulty profiles.
6. **Lockstep Replay & Desync Diagnostics**:
   - Deterministic command-stream recording/playback with checkpoint hashes and automated first-divergent-tick bisection for instant regression debugging.

---

## 4. Controls & Presentation Spec (`src/Rts.Godot`)

| Input | Current Behavior | Planned Extensions |
| :--- | :--- | :--- |
| **WASD / Arrows / Screen Edges / Mid-Drag** | Pan 45° orthographic camera (WASD only while no units are selected) | Minimap click-to-pan |
| **Mouse Wheel** | Cursor-anchored orthographic zoom | — |
| **Space / Home** | Snap camera to home base | — |
| **F11 / Alt+Enter / Sidebar Full Screen** | Borderless full screen, remembered between launches. The UI scales with the window | — |
| **F10** | Free or trap the mouse. Trapped inside the window by default, and always free while another window has focus | — |
| **Left-Click (own unit / building) / Drag** | Single select or green box-select. The box is anchored to the map; an empty one keeps the selection | Double-click select same type; `Ctrl+1..9` / `1..9` control groups |
| **Left-Click (Ground / Enemy)** | `MoveUnitsCommand` (green cursor) / `AttackTargetCommand` (red cursor, only on enemies the selection can hurt); sets the rally point when a producer is selected | — |
| **Left-Click (only jets selected)** | `AirStrikeCommand` on the ground, `AttackTargetCommand` on an enemy; `StopCommand` (return to base) near your own buildings, so a slip does not bomb them. The cursor and the hint line show which one a click would do | — |
| **Right-Click** | Deselect; cancels a selection box, building placement or an active tool | — |
| **Hotkeys (`A`, `S`)** | `A` + Left-Click Attack-Move, or air strike for jets; `S` Stop, or return to base for jets | — |
| **Sidebar L-Click / R-Click** | Queue/Place building or unit; Cancel & refund; 5 tabs (`Buildings`, `Defenses`, `Infantry`, `Vehicles`, `Aircraft`); Repair/Sell/Primary tools | — |
