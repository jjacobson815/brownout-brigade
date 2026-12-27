# Brownout Brigade

[![CI](https://github.com/jjacobson815/brownout-brigade/actions/workflows/ci.yml/badge.svg)](https://github.com/jjacobson815/brownout-brigade/actions/workflows/ci.yml)

A base-building real-time strategy game in the style of the early-2000s classics: harvest ore, keep the power on, and flatten the other base. It is an early prototype, built as a strictly decoupled headless .NET 8 simulation paired with a thin Godot 4 (.NET) orthographic 3D shell inside `BrownoutBrigade.sln`.

## Architecture & Invariants

- **Strict Core/Presentation Split**:
  - `src/Rts.Core` (`net8.0`): Pure deterministic simulation library with zero references to `Godot` or `GodotSharp`.
  - `src/Rts.Godot` (`Godot.NET.Sdk/4.7.2`, `net8.0`): Thin view and input adapter that steps `SimWorld`, reads `SimSnapshot`, interpolates visual transforms, and submits `ISimCommand` instances.
- **Fixed 20 Hz Integer Simulation**:
  - `SimWorld.Step()` advances exactly 50 ms per tick (`20` ticks/second).
  - Spatial math uses integer milli-tiles (`1000 = 1.0 tile`) via `Int2`, `MilliPos`, `IntMath`, and seeded deterministic `SimRng` (no `float`, `double`, `DateTime`, or `System.Random` in `src/Rts.Core`).
  - Entity IDs increment per player (player 1 gets odd IDs, player 2 even ones).
- **Command-Driven Boundary**:
  - Player actions enqueue immutable `ISimCommand` records (`QueueBuildCommand`, `CancelBuildCommand`, `PlaceBuildingCommand`, `MoveUnitsCommand`, `AttackTargetCommand`, `AttackMoveCommand`, `AirStrikeCommand`, `StopCommand`, `SellBuildingCommand`, `RepairBuildingCommand`, `SetRallyPointCommand`, `SetPrimaryBuildingCommand`, and the stubbed `UpgradeTierCommand`), drained at the start of `SimWorld.Step()`.
- **Data-Driven Gameplay Stats**:
  - All costs, build times, HP, footprints, power draw/output, ore harvest rates, unit speeds, and weapon stats are loaded and validated from `data/rules.json` via `RulesDatabase.LoadFromFile`.

## Repository Layout

```text
.
├── AGENTS.md                   # Workspace architectural rules and invariants
├── BrownoutBrigade.sln               # Solution containing Core, Godot, and Tests
├── docs/
│   ├── GAME_DESIGN.md          # Game design vision, roster, and target mechanics
│   ├── ARCHITECTURE.md         # Technical architecture, tick order, and hard invariants
│   └── ROADMAP.md              # 7-milestone Core + Godot development roadmap
├── data/
│   └── rules.json              # Single source of truth for gameplay rules/stats
├── src/
│   ├── Rts.Core/               # Pure .NET 8 deterministic simulation
│   │   ├── Math/               # Int2, MilliPos, Heading, IntMath, SimRng
│   │   ├── Rules/              # RulesDatabase, SimRules
│   │   ├── World/              # GridMap, AStarPathfinder, BuildingEntity
│   │   ├── Units/              # UnitEntity, UnitMover, HarvesterAgent, CombatSystem, TurretSystem, AircraftSystem, BombSystem
│   │   ├── Vision/             # Fog of war: VisibilityGrid, VisionSystem, PlayerMap
│   │   ├── Progression/        # STUB: tier-leveling (ITierable, TierDef, TierSystem)
│   │   └── Simulation/         # SimWorld, SimSnapshot, PowerGrid, ProductionQueue, BaseManagement, MatchSystem, commands
│   └── Rts.Godot/              # Godot 4.7.2 (.NET 8) thin 3D shell & sidebar UI
│       ├── project.godot
│       ├── Rts.Godot.sln          # Needed by Godot to export; use BrownoutBrigade.sln for everything else
│       ├── Scenes/             # Main.tscn, Sidebar.tscn, UnitVisual.tscn
│       ├── Shaders/            # Fire, smoke, fog, ground and other effect shaders
│       └── Scripts/            # SimDriver.cs, SkirmishLaunch.cs, StartScreen.cs, UnitView.cs, BattleEffects.cs, FogOverlay.cs, BoxSelector.cs, MouseCursors.cs, SidebarUI.cs, DisplaySettings.cs, ...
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
dotnet build BrownoutBrigade.sln --nologo
```

Launch the prototype from the Godot editor by opening `src/Rts.Godot/project.godot` and pressing **F5** (`Main.tscn`), or run directly from the CLI:

```powershell
godot --path src/Rts.Godot
```

## Manual Test Cases

`docs/test-cases.csv` lists the checks a person runs by hand. A change a player can see, hear or do updates it in the same pull request; the rules are in [AGENTS.md](AGENTS.md#manual-test-cases).

## Continuous Integration & Releases

`.github/workflows/ci.yml` runs on every push and pull request:

1. Builds the solution and runs the simulation tests on Linux and Windows.
2. Exports the game for Windows and Linux, then starts the Linux package without a screen to check that it runs.
3. Saves both zips on the run's page for 14 days (GitHub sign-in needed).

Pushing a tag that starts with `v`, such as `v0.1.0`, also publishes a GitHub release with both zips. The Windows build is not signed, so Windows may show a SmartScreen warning.

## Art Assets

Models and sidebar icons are generated by `art/build_assets.py` and written to `src/Rts.Godot/Assets/`. Edit the script, then regenerate (append `-- heavy_tank` to rebuild just one):

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.2\blender.exe" --background --factory-startup --python art/build_assets.py
```

## Color accessibility

Team colors can be changed on the Settings page from the start screen or the pause menu. Two alternate pairs use Masataka Okabe and Kei Ito's [Color Universal Design palette](https://jfly.uni-koeln.de/color/#pallet): sky blue (#56B4E9) / orange (#E69F00) and yellow (#F0E442) / deep blue (#0072B2). RGB codes are also tabulated by the [NYU Siegal Lab](https://siegal.bio.nyu.edu/color-palette/). On the map preview and minimap, enemy diamonds differ from friendly circles/squares; alternate health bars use a constant light fill with the same proportional length. The setting is cosmetic and remembered. Color simulations are approximations, not a guarantee of individual accessibility.

## Power shortage

When your power use exceeds generation, the sidebar shows the missing amount, the build-speed percentage from the rules (before any producer bonus), and that powered defenses are off. Your offline armed buildings already display a text sign; it stays visible during repairs and clears when power returns. Pillboxes do not require power.

## Controls & Gameplay Flow

Choose a map using its preview and an Easy, Normal or Brutal computer opponent, then Start Match.
The map and opponent are loaded from `data/maps` and `data/ai.json`. Play again starts a fresh
match with the same choices and a fresh random seed; Change map returns to the menu. Escape
opens the pause menu after canceling any active placement, tool or selection drag. Resume
continues the match, Restart starts a fresh world, and Quit exits. For automated runs, pass
`-- --map switchyard --difficulty normal --seed 2026` (map and difficulty required, seed optional).
The seed printed in SKIRMISH READY lets you replay the same starting randomness; an explicit
seed is retained on restart.

In Mission 1, First Shift, the goal panel teaches one current objective at a
time: queue, ready and place the Power Plant, refinery and Barracks, then train
three Rifle Infantry. If power runs short, the lesson explains why and points
to the Power Plant. **Skip hints** hides the teaching line and card highlights
using the same Hints switch in Settings; the mission goals remain available.
All missions and skirmish remain selectable from the start.

Results show average unspent cash and time with too little power, plus the
local best winning time for this map and difficulty (or mission). A faster
win sets a new best; losses and watching or returning from a replay never
set one. If power was low for at least 30 seconds, the result recommends more
power; otherwise, if cash exceeded $3,000 for most recorded ticks, it suggests
building more production. These are observations, not a score.

After a match ends, **Watch replay** on its results screen plays the last recorded
match from its beginning with the whole map revealed, including previously hidden
units and ore. It is read-only: use the replay sidebar to pause/resume, select
0.5×, 1×, 1.5× or 2× speed, or return to the original results (Esc also works).
The watched match does not change the saved match, mission progress or live speed
preference. Replay is this completed match only; no saved replay files or seeking.

In skirmish, an opponent with no yard, unit producer, armed structure, fighting
unit, in-flight bomb or queued production for twenty match seconds can offer to
surrender instead of making you search for its last building. Accept victory
ends the match normally; Not yet, let me finish dismisses the offer for the
current live session. Missions retain their own victory conditions. Watch replay
reproduces an accepted surrender at the recorded tick.

The live match clock shows elapsed simulation minutes and seconds next to the speed
badge. It stops when paused and follows the chosen speed. With units selected,
Attack-move (A) and Stop (S) appear at the bottom of the playfield, use exactly the
keyboard actions, and do not move the production cards. Shift on the subsequent
ground click queues the attack-move exactly as with A.


| Input | Action |
| :--- | :--- |
| **Arrow Keys / Screen Edges / Middle-Drag** | Pan the 45° orthographic camera (edge-panning uses a narrow screen-edge strip) |
| **WASD** | Pan the camera while no units are selected |
| **Mouse Wheel** | Zoom orthographic camera in/out |
| **Space / Home** | Return to starting view / center the living own Construction Yard (starting view if none) |
| **L** | Center the last own building or Ore Miner attack alert, if any |
| **Minimap Left-Click / Drag** | Move the camera to a map location; ground and known ore, own forces, and currently visible enemies only |
| **Ctrl+1–9** | Save the selected living units to a control group (overwrites that group) |
| **1–9** | Recall a nonempty group (dead units are removed); press the same number twice quickly to center the camera on the group |
| **F11 / Alt+Enter / Settings or Sidebar Full Screen** | Toggle full screen (remembered between launches) |
| **Esc** | Cancel placement, cursor tool or selection drag first; otherwise pause / resume the match; in a replay, back to results |
| **F10** | Trap or free the mouse inside the window. Full screen traps the mouse by default; windowed mode leaves it free until toggled; Alt-Tab always frees it |
| **[ / ]** | Slower / faster speed (0.5×, 1×, 1.5×, 2×; live match speed remembered, replay speed local) |
| **Left-Click (own unit / building)** | Select it |
| **Left-Drag** | Box-select units. The box stays anchored to the map while you pan or zoom; an empty box keeps the current selection |
| **Double-click (own unit)** | Select living own units of that type in the visible playfield |
| **Shift+Left-click (own unit) / Shift+Left-drag** | Add or remove one unit / add box members to the selection |
| **F** | Select all living fighting units (not Ore Miners) |
| **I** | Select and center the next standing-idle Ore Miner (or click the sidebar Miners count) |
| **Left-Click (Ground)** | Issue `MoveUnitsCommand` to selected units (green cursor) |
| **Left-Click (Enemy)** | Issue `AttackTargetCommand` to selected units (red cursor, shown if any of them can hurt it) |
| **Left-Click (Ground, Barracks / War Factory selected)** | Set its rally point |
| **Left-Click** (only jets selected) | Bomb the ground point or enemy (red cursor). Next to one of your own buildings, call the jets home instead (green cursor) |
| **Right-Click** | Deselect, or cancel the selection box |
| **Shift+Left-click ground/enemy** (ground units selected) | Queue move/attack; up to 32 pending per unit. Select units to see their numbered line; ordinary move/attack or Stop clears it. |
| **A, then Shift+Left-Click** | Queue attack-move or attack for ground units only, including after Attack-move (A); jets do not queue or strike. |
| **A, then Left-Click** (units selected) | Attack-move to the ground, or attack the clicked enemy. Jets bomb the spot, even next to your own base. Attack-move (A) button is identical |
| **S** (units selected) | Stop. Jets return to base. Stop (S) button is identical |
| **Sidebar Repair / Sell** | Toggle the tool, then left-click your buildings; right-click or Esc to finish |
| **Sidebar Primary** | Make the selected Barracks / War Factory the one that spawns new units |
| **F1–F5** | Choose Buildings, Defenses, Infantry, Vehicles, Aircraft in screen order |
| **Z X C V B N M ,** | Press the corresponding visible production card just like a left-click |
| **Shift + card key** | Queue five of a unit; structures use the ordinary card action |
| **H** | Select and center the next own production building |
| **Sidebar Left-Click** | Queue building/unit, or enter placement ghost when building is `READY` |
| **Sidebar Right-Click** | Cancel active/queued production and refund spent credits |
| **Playfield Left-Click (Placement)** | Place `READY` building when ghost is green (within 6-tile build radius) |
| **Playfield Right-Click (Placement)** | Exit building placement mode |

The production shortcuts use the labels printed on the current keyboard layout (not physical US-key positions) and do nothing while the pause menu or its pages are open. Card positions and keys stay fixed as prerequisites unlock or are lost; the early-tech path is listed first.

Order feedback on currently visible ground uses a brief arrow for move, diamond-arrow for attack-move,
and crossed ring for attack. A selected Barracks or War Factory shows its rally flag and straight indicator
(not a predicted path). A selected or placing defense shows its rules-based range measured from the footprint edge.
These are local indicators, not guarantees that an order or shot will succeed.

> The match ends with a Victory, Defeat, or Draw banner. The selected computer opponent plays the match at its chosen difficulty.

### Quick Skirmish Smoke Test

1. Queue and place a **Power Plant** (`Buildings` tab) within the build radius of your Construction Yard.
2. Queue and place an **Ore Refinery** near the yellow ore patch; an **Ore Miner** (`harvester`) spawns automatically and begins gathering credits.
3. Queue and place a **War Factory** (or build **Pillboxes** / **Gun Turrets** from the **Defenses** tab once you have a **Barracks**), then switch to the **Vehicles** tab and train **Lancer Tanks** (`light_tank`) or **Mauler Tanks** (`heavy_tank`). Extra War Factories or Barracks speed up production by `+25%` each (up to `+100%`).
4. Box-select your tanks, pan south-east across the 64×64 map, and left-click the enemy tanks to engage.

### Try the Bombers and Tanks

On **Proving Ground**, you start with an airfield, two armed **Vulture Bombers**, and three tanks.

1. Drag a box around the two jets on the airfield. Left-click a spot about 25 tiles to the south-east (straight down the screen): a small enemy outpost without anti-air sits there, hidden in the dark. The jets take off, bomb the spot, return, and rearm.
2. Box-select your tanks, press **A**, and left-click toward the outpost. They fight whatever they meet on the way.
3. The main enemy base in the far south-east corner is covered by two **Flak Turrets** and two **Rocket Infantry**. Two bombers can hit it, but will hardly make it home. Knock out the flak or its power plants with tanks first, or send more jets.
4. To build more jets, you need a **Power Plant**, an **Ore Refinery**, and a free airfield pad (4 per **Airfield**). They are in the **Aircraft** tab. The **Flak Turret** is in the **Defenses** tab and needs a **Barracks**.

### Battle aftermath

Wrecks and ruins sink and fade near the end of their cosmetic lifetime. Damaged buildings emit smoke below
half health; scorch marks decay. Vehicle wrecks (48), building remains (24), and bodies (48) have fixed caps,
with the oldest removed first. Existing particle pools keep their own caps (scorch 240, pocks 400, smoke/fire
1,400 each, chunks 500). Persistent remains and aftermath particles are shown only at currently visible
locations from the local player's snapshot; they never affect the simulation.

### Sound effects

The Settings page (from the start screen or pause menu) holds Sound volume, Mute,
Hints, Reduced effects, Game speed, Team colors, Text size (Normal / Large 125%) and Full screen (F11). Text size is remembered; only interface fonts and scrollable layouts change, not the match view. Esc or Back returns to the previous menu.
The Sound volume slider and Mute switch are remembered in the local
`user://settings.cfg` audio section. All audio is generated in `art/build_sounds.py`
(Python standard library); no recorded sound, voice lines or music. Regenerate with
`python art/build_sounds.py`. Sound cues use only the local player's filtered
snapshot (a masked shooter is silent), plus acknowledgements of local input.
The playback pool has six combat voices and two UI voices, with per-event
tick cooldowns. Warnings duck combat by 6 dB only while a warning voice is
playing. Simultaneous cues still obey the two-UI-voice limit; extra cues are
dropped rather than queued. Pausing stops all active audio instead of queuing it.
Cooldowns use unpaused normal-rate presentation time, not the match-speed multiplier.

| Event | File in Assets/Sounds |
|---|---|
| Rifle / rocket / cannon / flak | rifle.wav / rocket.wav / cannon.wav / flak.wav |
| Visible or own bomb detonation | bomb.wav |
| Known destroyed building | building_destroyed.wav |
| New own building / unit | building_placed.wav / unit_ready.wav |
| Local order submitted | order.wav |
| Low power transition / own base damaged (15 s / 8 s) | low_power.wav / base_attack.wav |
| Own structure newly READY to place (2 s; card and tab say READY) | building_ready.wav |
| Own production newly paused for lack of credits (1.5 s; card and tab say NO $) | not_enough_cash.wav |
| Own power restored (5 s; warning clears and power bar returns to normal) | power_restored.wav |
| Mission goal completed or failed (2 s; objective list/result shows status) | mission_goal_changed.wav |
| Known own ore miner damaged or destroyed (10 s; existing amber victim alert and minimap ping) | miner_attack.wav |
| Match victory / defeat | victory.wav / defeat.wav |
