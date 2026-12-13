# RA2-Style Headless RTS Prototype

A Command & Conquer: Red Alert 2–inspired RTS prototype built as a strictly decoupled headless .NET 8 simulation paired with a thin Godot 4 (.NET) orthographic 3D shell inside `ra2-proto.sln`.

## Architecture & Invariants

- **Strict Core/Presentation Split**:
  - `src/Rts.Core` (`net8.0`): Pure deterministic simulation library with zero references to `Godot` or `GodotSharp`.
  - `src/Rts.Godot` (`Godot.NET.Sdk/4.7.2`, `net8.0`): Thin view and input adapter that steps `SimWorld`, reads `SimSnapshot`, interpolates visual transforms, and submits `ISimCommand` instances.
- **Fixed 20 Hz Integer Simulation**:
  - `SimWorld.Step()` advances exactly 50 ms per tick (`20` ticks/second).
  - Spatial math uses integer milli-tiles (`1000 = 1.0 tile`) via `Int2`, `MilliPos`, `IntMath`, and seeded deterministic `SimRng` (no `float`, `double`, `DateTime`, or `System.Random` in `src/Rts.Core`).
  - Entity IDs increment monotonically starting at `1`.
- **Command-Driven Boundary**:
  - Player actions enqueue immutable `ISimCommand` records (`QueueBuildCommand`, `CancelBuildCommand`, `PlaceBuildingCommand`, `MoveUnitsCommand`, `AttackTargetCommand`, `AttackMoveCommand`, `StopCommand`, `SellBuildingCommand`, `RepairBuildingCommand`, `SetRallyPointCommand`, `SetPrimaryBuildingCommand`, and the stubbed `UpgradeTierCommand`), drained at the start of `SimWorld.Step()`.
- **Data-Driven Gameplay Stats**:
  - All costs, build times, HP, footprints, power draw/output, ore harvest rates, unit speeds, and weapon stats are loaded and validated from `data/rules.json` via `RulesDatabase.LoadFromFile`.

## Repository Layout

```text
.
├── AGENTS.md                   # Workspace architectural rules and invariants
├── ra2-proto.sln               # Solution containing Core, Godot, and Tests
├── docs/
│   ├── GAME_DESIGN.md          # Game design vision, roster, and target mechanics
│   ├── ARCHITECTURE.md         # Technical architecture, tick order, and hard invariants
│   └── ROADMAP.md              # 7-milestone Core + Godot development roadmap
├── data/
│   └── rules.json              # Single source of truth for gameplay rules/stats
├── src/
│   ├── Rts.Core/               # Pure .NET 8 deterministic simulation
│   │   ├── Math/               # Int2, MilliPos, IntMath, SimRng
│   │   ├── Rules/              # RulesDatabase, SimRules
│   │   ├── World/              # GridMap, AStarPathfinder, BuildingEntity
│   │   ├── Units/              # UnitEntity, UnitMover, HarvesterAgent, CombatSystem, TurretSystem
│   │   ├── Progression/        # STUB: tier-leveling (ITierable, TierDef, TierSystem)
│   │   └── Simulation/         # SimWorld, SimSnapshot, PowerGrid, ProductionQueue, BaseManagement, MatchSystem, commands
│   └── Rts.Godot/              # Godot 4.7.2 (.NET 8) thin 3D shell & sidebar UI
│       ├── project.godot
│       ├── Scenes/             # Main.tscn, Sidebar.tscn, UnitVisual.tscn
│       └── Scripts/            # SimDriver.cs, OrthoCamera.cs, BoxSelector.cs, SidebarUI.cs, MatchOverlay.cs
└── tests/
    └── Rts.Core.Tests/         # xUnit headless simulation test suite
```

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download) (`net8.0`)
- [Godot Engine 4.7.2 (.NET / Mono)](https://godotengine.org/) (`Godot.NET.Sdk/4.7.2`) — only required for building/running `src/Rts.Godot`

## Build & Test

Run the headless simulation tests (works with `.NET 8` SDK alone, no Godot SDK required):

```powershell
dotnet test tests/Rts.Core.Tests/Rts.Core.Tests.csproj --nologo
```

Build the full solution (Core, Tests, and Godot assembly):

```powershell
dotnet build ra2-proto.sln --nologo
```

Launch the prototype from the Godot editor by opening `src/Rts.Godot/project.godot` and pressing **F5** (`Main.tscn`), or run directly from the CLI:

```powershell
godot --path src/Rts.Godot
```

## Controls & Gameplay Flow

| Input | Action |
| :--- | :--- |
| **Arrow Keys / Screen Edges / Middle-Drag** | Pan the 45° orthographic camera |
| **WASD** | Pan the camera while no units are selected |
| **Mouse Wheel** | Zoom orthographic camera in/out |
| **Left-Click / Drag** | Select a friendly unit or building, or box-select multiple units |
| **Right-Click (Ground)** | Issue `MoveUnitsCommand` to selected units |
| **Right-Click (Enemy)** | Issue `AttackTargetCommand` to selected units |
| **Right-Click (Barracks / War Factory selected)** | Set its rally point |
| **A, then Left-Click** (units selected) | Attack-move to the ground, or attack the clicked enemy |
| **S** (units selected) | Stop |
| **Sidebar Repair / Sell** | Toggle the tool, then left-click your buildings; right-click or Esc to finish |
| **Sidebar Primary** | Make the selected Barracks / War Factory the one that spawns new units |
| **Sidebar Left-Click** | Queue building/unit, or enter placement ghost when building is `READY` |
| **Sidebar Right-Click** | Cancel active/queued production and refund spent credits |
| **Playfield Left-Click (Placement)** | Place `READY` building when ghost is green (within 6-tile build radius) |
| **Playfield Right-Click (Placement)** | Exit building placement mode |

> The match ends with a Victory, Defeat, or Draw banner. The opponent has no AI yet, so it only defends itself.

### Quick Skirmish Smoke Test

1. Queue and place a **Power Plant** (`Buildings` tab) within the build radius of your Construction Yard.
2. Queue and place an **Ore Refinery** near the yellow ore patch; an **Ore Miner** (`harvester`) spawns automatically and begins gathering credits.
3. Queue and place a **War Factory** (or build **Pillboxes** / **Gun Turrets** from the **Defenses** tab once you have a **Barracks**), then switch to the **Vehicles** tab and train **Grizzly Tanks** (`light_tank`) or **Rhino Tanks** (`heavy_tank`). Extra War Factories or Barracks speed up production by `+25%` each (up to `+100%`).
4. Box-select your tanks, pan south-east across the 64×64 map, and right-click the enemy tanks to engage.
