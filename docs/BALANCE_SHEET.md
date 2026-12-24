# Brownout Brigade — Combat & Economy Balance Sheet (BB-G02 / NEON-6 Part A)

Base repository commit: `46d3f14b916593dd135bd2445877d7b1fd9e0d03` (`data/rules.json`, `src/Rts.Core/Rules/SimRules.cs`, `src/Rts.Core/Units/CombatSystem.cs`, `src/Rts.Core/Units/HarvesterAgent.cs`).  
**Proposal only:** `data/rules.json` is NOT modified in this delivery.

---

## 1. Exact Simulation Formulas (from `src/Rts.Core`)

1. **Per-shot damage** (`SimRules.cs:85-93`, `WarheadDef.ComputeDamage`):
   - `Damage = 0` if `baseDamage <= 0` or `multiplierPct <= 0` (immune).
   - Otherwise `Damage = max(1, floor(baseDamage * multiplierPct / 100))` using integer division.
2. **Direct-hit bomb damage** (`SimRules.cs:120-129`, `BombDef.DamageAt` at `distanceMilli = 0`):
   - `BombDirectDamage = Warhead.ComputeDamage(bomb.damage, armorType)`.
   - Linear blast falloff to `edgeDamagePct` (35%) at `blastRadiusMilli` (`1700` milli-tiles = `1.7` tiles).
3. **Shots to kill & Time to kill (TTK)** (`CombatSystem.cs:342-345, 517-530` & `TurretSystem.cs:37-61`):
   - `ShotsToKill = ceil(TargetMaxHp / Damage)`.
   - Because shot #1 fires immediately at `t = 0` (assuming pre-aimed turret and `ReloadCooldownTicks == 0`) and each subsequent shot fires every `ReloadTicks` ticks:
     - `TTK_ticks = (ShotsToKill - 1) * ReloadTicks`
     - `TTK_seconds = TTK_ticks / 20` (`sim.tickRateHz = 20`)
     - `SustainedDPS = Damage * 20 / ReloadTicks`
   - Note: `light_tank` (`turretTurnRate = 300`) and `heavy_tank` (`turretTurnRate = 200`) add turret swing ticks if not already facing the target; `CombatSystem` resolves in ascending `Unit.Id` order, so exact TTK ties go to the lower ID.
4. **Equal-cost 1:1 trade efficiency** (for two mutually damaging units `A` and `B`):
   - `EqCostTrade(A vs B) = ((DPS_A_to_B / HP_B) / (DPS_B_to_A / HP_A)) * (Cost_B / Cost_A)`.
   - Values `> 1.00x` favor `A`; values `< 1.00x` favor `B`.
5. **Harvester cycle & Refinery payback** (`HarvesterAgent.cs:159-243`, `data/rules.json`):
   - `HarvestTicks = ceil(carryCapacity / harvestRatePerTick) = ceil(1000 / 25) = 40` ticks (`2.00s`).
   - `UnloadTicks = unloadTicks + 1 = 40 + 1 = 41` ticks (`2.05s`, because `StepUnloading` decrements `40..1` over 40 ticks and pays credits on the 41st tick when `UnloadTicksRemaining == 0`).
   - `OneWayTravelTicks(D) = ceil((D * 1000) / speedMilliPerTick) = ceil(1000 * D / 75)` for straight-line dock-to-ore distance `D` tiles.
   - `CycleTicks(D) = 40 + 41 + 2 * OneWayTravelTicks(D) + 2` (2 arrival-transition ticks).
   - Because `refinery.cost = 2000` and each full load pays `1000 * creditsPerUnit = 1000` credits, **2 full cycles** pay back the refinery (`2000` credits):
     - `PaybackPostPlace(D) = 2 * CycleTicks(D)`
     - `PaybackIncludingBuild(D) = refinery.buildTicks + 2 * CycleTicks(D) = 180 + 2 * CycleTicks(D)`.

---

## 2. Three Hand-Worked Examples (Reviewer Check)

### Example 1: Mauler Tank (`heavy_tank`) vs. Lancer Tank (`light_tank`)
- **Inputs (`data/rules.json`):**
  - `heavy_tank`: `cost = 900`, `maxHp = 450`, `armorType = "heavy"`, `attackDamage = 70`, `reloadTicks = 40`, `warhead = "ap_shell"`.
  - `light_tank`: `cost = 700`, `maxHp = 300`, `armorType = "light"`, `attackDamage = 44`, `reloadTicks = 30`, `warhead = "ap_shell"`.
  - `warheads.ap_shell`: `light = 100%`, `heavy = 85%`.
- **Heavy firing at Light:**
  - `Damage = floor(70 * 100 / 100) = 70`.
  - `ShotsToKill = ceil(300 / 70) = 5` shots (`4 * 70 = 280 < 300`, `5 * 70 = 350 >= 300`).
  - `TTK = (5 - 1) * 40 = 160` ticks (`160 / 20 = 8.00s`).
  - `SustainedDPS = 70 * 20 / 40 = 35.0 DPS`.
- **Light firing at Heavy:**
  - `Damage = floor(44 * 85 / 100) = floor(37.4) = 37`.
  - `ShotsToKill = ceil(450 / 37) = 13` shots (`12 * 37 = 444 < 450`, `13 * 37 = 481 >= 450`).
  - `TTK = (13 - 1) * 30 = 360` ticks (`360 / 20 = 18.00s`).
  - `SustainedDPS = 37 * 20 / 30 = 24.67 DPS`.
- **1v1 & Cost Traded:**
  - Light dies at `t = 160` ticks. Before `t = 160`, Light fires at ticks `0, 30, 60, 90, 120, 150` = **6 shots** (`6 * 37 = 222` damage).
  - Heavy survives with `450 - 222 = 228 / 450 HP` (`50.7%` HP remaining).
  - Equivalent HP cost lost by Heavy = `900 * (222 / 450) = 444` credits vs. `700` credits destroyed -> **1.58x 1v1 trade** (and **1.66x equal-cost DPS/HP trade**: `((35.0/300) / (24.67/450)) * (700/900) = (0.1167 / 0.0548) * 0.7778 = 1.66x`).

### Example 2: Rocket Infantry (`rocket_infantry`) vs. Mauler Tank (`heavy_tank`)
- **Inputs (`data/rules.json`):**
  - `rocket_infantry`: `cost = 300`, `maxHp = 100`, `armorType = "infantry"`, `attackDamage = 40`, `reloadTicks = 50`, `warhead = "rocket"`.
  - `heavy_tank`: `cost = 900`, `maxHp = 450`, `armorType = "heavy"`, `attackDamage = 70`, `reloadTicks = 40`, `warhead = "ap_shell"`.
  - `warheads.rocket["heavy"] = 110%`; `warheads.ap_shell["infantry"] = 40%`.
- **Rocket firing at Heavy:**
  - `Damage = floor(40 * 110 / 100) = 44`.
  - `ShotsToKill = ceil(450 / 44) = 11` shots (`10 * 44 = 440`, `11 * 44 = 484`).
  - `TTK = (11 - 1) * 50 = 500` ticks (`25.00s`). `SustainedDPS = 44 * 20 / 50 = 17.6 DPS`.
- **Heavy firing at Rocket:**
  - `Damage = floor(70 * 40 / 100) = 28`.
  - `ShotsToKill = ceil(100 / 28) = 4` shots (`3 * 28 = 84`, `4 * 28 = 112`).
  - `TTK = (4 - 1) * 40 = 120` ticks (`6.00s`). `SustainedDPS = 28 * 20 / 40 = 14.0 DPS`.
- **Cost Traded:**
  - Equal-cost linear trade for Rocket vs Heavy: `((17.6/450) / (14.0/100)) * (900/300) = (0.03911 / 0.14) * 3.0 = 0.84x` (**Heavy Tank wins on equal-cost DPS/HP against its supposed counter!**).
  - In an equal-cost **3v1** (`900 cr` vs `900 cr`), 3 Rocket Infantry deal `3 * 44 = 132` at `t=0`, `264` at `t=50`, `396` at `t=100`; Heavy kills Rocket #1 at `t=120`, and the 2 surviving rockets fire at `t=150` for `+88 = 484 >= 450`, leaving 2 rockets (600 cr) alive—so Rockets only beat Heavy Tanks when massed with perfect focus-fire and zero tank kiting.

### Example 3: Ore Refinery Payback at `D = 7` Tiles
- **Inputs (`data/rules.json`):** `refinery.cost = 2000`, `refinery.buildTicks = 180`, `harvester.speedMilliPerTick = 75`, `harvester.carryCapacity = 1000`, `harvester.unloadTicks = 40`, `ore.harvestRatePerTick = 25`, `ore.creditsPerUnit = 1`.
- **Step-by-step cycle:**
  1. Dock to ore (`7` tiles = `7000` milli-tiles): `ceil(7000 / 75) = 94` ticks (`+1` tick state transition = `95` ticks).
  2. Harvest `1000` ore at `25/tick`: `1000 / 25 = 40` ticks.
  3. Ore back to dock (`7` tiles): `ceil(7000 / 75) = 94` ticks (`+1` tick transition = `95` ticks).
  4. Unload (`40` countdown ticks + `1` payout tick): `41` ticks.
  5. **Total cycle:** `95 + 40 + 95 + 41 = 271` ticks (`13.55s`) for `1,000` credits (`73.8 cr/s`).
- **Payback (`2,000` credits = 2 cycles):**
  - Post-placement: `2 * 271 = 542` ticks (**27.1 seconds**).
  - Including `180`-tick build time: `180 + 542 = 722` ticks (**36.1 seconds**).

---

## 3. Armed Unit vs. Unit Matrix

| Attacker | Target | Dmg/Shot | Shots | TTK | 1v1 Outcome & Cost Trade |
| :--- | :--- | :---: | :---: | :---: | :--- |
| `infantry` | `infantry` | 15 | 9 | 120t (6.00s) | 1v1 TIE (120t; lower ID fires first); eq-cost 1.00x |
| `infantry` | `rocket_infantry` | 15 | 7 | 90t (4.50s) | 1v1 WIN (105/125 HP left; 300:32 cr = 9.38x); eq-cost 9.38x |
| `infantry` | `light_tank` | 6 | 50 | 735t (36.75s) | 1v1 LOSS (dies at 210t vs 735t); eq-cost 1.03x |
| `infantry` | `heavy_tank` | 3 | 150 | 2235t (111.75s) | 1v1 LOSS (dies at 160t vs 2235t); eq-cost 0.36x |
| `infantry` | `harvester` | 3 | 200 | 2985t (149.25s) | Unarmed target (1400 cr / 200 cr = 7.00x value) |
| `infantry` | `bomber` | 0 | — | — | Cannot target `air` |
| `rocket_infantry` | `infantry` | 10 | 13 | 600t (30.00s) | 1v1 LOSS (dies at 90t vs 600t); eq-cost 0.11x |
| `rocket_infantry` | `rocket_infantry` | 10 | 10 | 450t (22.50s) | 1v1 TIE (450t; lower ID fires first); eq-cost 1.00x |
| `rocket_infantry` | `light_tank` | 48 | 7 | 300t (15.00s) | 1v1 LOSS (dies at 150t vs 300t); eq-cost 1.32x |
| `rocket_infantry` | `heavy_tank` | 44 | 11 | 500t (25.00s) | 1v1 LOSS (dies at 120t vs 500t); eq-cost 0.84x |
| `rocket_infantry` | `harvester` | 44 | 14 | 650t (32.50s) | Unarmed target (1400 cr / 300 cr = 4.67x value) |
| `rocket_infantry` | `bomber` | 48 | 5 | 200t (10.00s) | AA trade (1200 cr / 300 cr = 4.00x; bomber cannot shoot air) |
| `light_tank` | `infantry` | 17 | 8 | 210t (10.50s) | 1v1 WIN (216/300 HP left; 200:196 cr = 1.02x); eq-cost 0.97x |
| `light_tank` | `rocket_infantry` | 17 | 6 | 150t (7.50s) | 1v1 WIN (156/300 HP left; 300:336 cr = 0.89x); eq-cost 0.76x |
| `light_tank` | `light_tank` | 44 | 7 | 180t (9.00s) | 1v1 TIE (180t; lower ID fires first); eq-cost 1.00x |
| `light_tank` | `heavy_tank` | 37 | 13 | 360t (18.00s) | 1v1 LOSS (dies at 160t vs 360t); eq-cost 0.60x |
| `light_tank` | `harvester` | 37 | 17 | 480t (24.00s) | Unarmed target (1400 cr / 700 cr = 2.00x value) |
| `light_tank` | `bomber` | 0 | — | — | Cannot target `air` |
| `heavy_tank` | `infantry` | 28 | 5 | 160t (8.00s) | 1v1 WIN (417/450 HP left; 200:66 cr = 3.03x); eq-cost 2.80x |
| `heavy_tank` | `rocket_infantry` | 28 | 4 | 120t (6.00s) | 1v1 WIN (318/450 HP left; 300:264 cr = 1.14x); eq-cost 1.19x |
| `heavy_tank` | `light_tank` | 70 | 5 | 160t (8.00s) | 1v1 WIN (228/450 HP left; 700:444 cr = 1.58x); eq-cost 1.66x |
| `heavy_tank` | `heavy_tank` | 59 | 8 | 280t (14.00s) | 1v1 TIE (280t; lower ID fires first); eq-cost 1.00x |
| `heavy_tank` | `harvester` | 59 | 11 | 400t (20.00s) | Unarmed target (1400 cr / 900 cr = 1.56x value) |
| `heavy_tank` | `bomber` | 0 | — | — | Cannot target `air` |

---

## 4. Armed Unit vs. Building Matrix

| Attacker | Building | Dmg/Shot | Shots | TTK | Trade / Matchup Note |
| :--- | :--- | :---: | :---: | :---: | :--- |
| `infantry` | `conyard` | 3 | 334 | 4995t (249.75s) | Unarmed vs ground (2500 cr / 200 cr = 12.50x) |
| `infantry` | `power_plant` | 3 | 167 | 2490t (124.50s) | Unarmed vs ground (600 cr / 200 cr = 3.00x) |
| `infantry` | `refinery` | 3 | 300 | 4485t (224.25s) | Unarmed vs ground (2000 cr / 200 cr = 10.00x) |
| `infantry` | `barracks` | 3 | 200 | 2985t (149.25s) | Unarmed vs ground (500 cr / 200 cr = 2.50x) |
| `infantry` | `war_factory` | 3 | 334 | 4995t (249.75s) | Unarmed vs ground (2000 cr / 200 cr = 10.00x) |
| `infantry` | `airfield` | 3 | 267 | 3990t (199.50s) | Unarmed vs ground (1200 cr / 200 cr = 6.00x) |
| `infantry` | `pillbox` | 3 | 134 | 1995t (99.75s) | Turret wins 1v1 (unit dies at 60t vs 1995t; range 5.0 vs 4.0t) |
| `infantry` | `gun_turret` | 3 | 150 | 2235t (111.75s) | Turret wins 1v1 (unit dies at 210t vs 2235t; range 6.5 vs 4.0t) |
| `infantry` | `flak_turret` | 3 | 134 | 1995t (99.75s) | Unarmed vs ground (700 cr / 200 cr = 3.50x) |
| `rocket_infantry` | `conyard` | 30 | 34 | 1650t (82.50s) | Unarmed vs ground (2500 cr / 300 cr = 8.33x) |
| `rocket_infantry` | `power_plant` | 30 | 17 | 800t (40.00s) | Unarmed vs ground (600 cr / 300 cr = 2.00x) |
| `rocket_infantry` | `refinery` | 30 | 30 | 1450t (72.50s) | Unarmed vs ground (2000 cr / 300 cr = 6.67x) |
| `rocket_infantry` | `barracks` | 30 | 20 | 950t (47.50s) | Unarmed vs ground (500 cr / 300 cr = 1.67x) |
| `rocket_infantry` | `war_factory` | 30 | 34 | 1650t (82.50s) | Unarmed vs ground (2000 cr / 300 cr = 6.67x) |
| `rocket_infantry` | `airfield` | 30 | 27 | 1300t (65.00s) | Unarmed vs ground (1200 cr / 300 cr = 4.00x) |
| `rocket_infantry` | `pillbox` | 30 | 14 | 650t (32.50s) | Turret wins 1v1 (unit dies at 40t vs 650t; range 5.0 vs 5.5t) |
| `rocket_infantry` | `gun_turret` | 30 | 15 | 700t (35.00s) | Turret wins 1v1 (unit dies at 175t vs 700t; range 6.5 vs 5.5t) |
| `rocket_infantry` | `flak_turret` | 30 | 14 | 650t (32.50s) | Unarmed vs ground (700 cr / 300 cr = 2.33x) |
| `light_tank` | `conyard` | 26 | 39 | 1140t (57.00s) | Unarmed vs ground (2500 cr / 700 cr = 3.57x) |
| `light_tank` | `power_plant` | 26 | 20 | 570t (28.50s) | Unarmed vs ground (600 cr / 700 cr = 0.86x) |
| `light_tank` | `refinery` | 26 | 35 | 1020t (51.00s) | Unarmed vs ground (2000 cr / 700 cr = 2.86x) |
| `light_tank` | `barracks` | 26 | 24 | 690t (34.50s) | Unarmed vs ground (500 cr / 700 cr = 0.71x) |
| `light_tank` | `war_factory` | 26 | 39 | 1140t (57.00s) | Unarmed vs ground (2000 cr / 700 cr = 2.86x) |
| `light_tank` | `airfield` | 26 | 31 | 900t (45.00s) | Unarmed vs ground (1200 cr / 700 cr = 1.71x) |
| `light_tank` | `pillbox` | 26 | 16 | 450t (22.50s) | Turret wins 1v1 (unit dies at 370t vs 450t; range 5.0 vs 5.0t) |
| `light_tank` | `gun_turret` | 26 | 18 | 510t (25.50s) | Turret wins 1v1 (unit dies at 210t vs 510t; range 6.5 vs 5.0t) |
| `light_tank` | `flak_turret` | 26 | 16 | 450t (22.50s) | Unarmed vs ground (700 cr / 700 cr = 1.00x) |
| `heavy_tank` | `conyard` | 42 | 24 | 920t (46.00s) | Unarmed vs ground (2500 cr / 900 cr = 2.78x) |
| `heavy_tank` | `power_plant` | 42 | 12 | 440t (22.00s) | Unarmed vs ground (600 cr / 900 cr = 0.67x) |
| `heavy_tank` | `refinery` | 42 | 22 | 840t (42.00s) | Unarmed vs ground (2000 cr / 900 cr = 2.22x) |
| `heavy_tank` | `barracks` | 42 | 15 | 560t (28.00s) | Unarmed vs ground (500 cr / 900 cr = 0.56x) |
| `heavy_tank` | `war_factory` | 42 | 24 | 920t (46.00s) | Unarmed vs ground (2000 cr / 900 cr = 2.22x) |
| `heavy_tank` | `airfield` | 42 | 20 | 760t (38.00s) | Unarmed vs ground (1200 cr / 900 cr = 1.33x) |
| `heavy_tank` | `pillbox` | 42 | 10 | 360t (18.00s) | Unit wins 1v1 (306/450 HP left; 500:288 cr) |
| `heavy_tank` | `gun_turret` | 42 | 11 | 400t (20.00s) | Turret wins 1v1 (unit dies at 385t vs 400t; range 6.5 vs 5.5t) |
| `heavy_tank` | `flak_turret` | 42 | 10 | 360t (18.00s) | Unarmed vs ground (700 cr / 900 cr = 0.78x) |

---

## 5. Vulture Bomber (`bomber`) Salvo Matrix (Direct Hits)

`bomber` drops up to 4 bombs per pass (`130` base damage, `releaseIntervalTicks = 3`, `fallTicks = 14`, `rearmTicksPerBomb = 40` = `160` ticks / `8.0s` full rearm on pad, plus flight time).

| Attacker | Target | Direct Dmg | Bombs / Passes | Drop + Rearm | Cost Ratio |
| :--- | :--- | :---: | :---: | :---: | :--- |
| `bomber` | `infantry` | 130 / bomb (520 / 4-bomb salvo) | 1 bombs (1 pass) | 14t drop (+40t rearm/pass) | 200:1200 (0.17x if bomber survives) |
| `bomber` | `rocket_infantry` | 130 / bomb (520 / 4-bomb salvo) | 1 bombs (1 pass) | 14t drop (+40t rearm/pass) | 300:1200 (0.25x if bomber survives) |
| `bomber` | `light_tank` | 130 / bomb (520 / 4-bomb salvo) | 3 bombs (1 pass) | 20t drop (+120t rearm/pass) | 700:1200 (0.58x if bomber survives) |
| `bomber` | `heavy_tank` | 104 / bomb (416 / 4-bomb salvo) | 5 bombs (2 passes) | 23t drop (+160t rearm/pass) | 900:1200 (0.75x if bomber survives) |
| `bomber` | `harvester` | 104 / bomb (416 / 4-bomb salvo) | 6 bombs (2 passes) | 23t drop (+160t rearm/pass) | 1400:1200 (1.17x if bomber survives) |
| `bomber` | `conyard` | 78 / bomb (312 / 4-bomb salvo) | 13 bombs (4 passes) | 23t drop (+160t rearm/pass) | 2500:1200 (2.08x if bomber survives) |
| `bomber` | `power_plant` | 78 / bomb (312 / 4-bomb salvo) | 7 bombs (2 passes) | 23t drop (+160t rearm/pass) | 600:1200 (0.50x if bomber survives) |
| `bomber` | `refinery` | 78 / bomb (312 / 4-bomb salvo) | 12 bombs (3 passes) | 23t drop (+160t rearm/pass) | 2000:1200 (1.67x if bomber survives) |
| `bomber` | `barracks` | 78 / bomb (312 / 4-bomb salvo) | 8 bombs (2 passes) | 23t drop (+160t rearm/pass) | 500:1200 (0.42x if bomber survives) |
| `bomber` | `war_factory` | 78 / bomb (312 / 4-bomb salvo) | 13 bombs (4 passes) | 23t drop (+160t rearm/pass) | 2000:1200 (1.67x if bomber survives) |
| `bomber` | `airfield` | 78 / bomb (312 / 4-bomb salvo) | 11 bombs (3 passes) | 23t drop (+160t rearm/pass) | 1200:1200 (1.00x if bomber survives) |
| `bomber` | `pillbox` | 78 / bomb (312 / 4-bomb salvo) | 6 bombs (2 passes) | 23t drop (+160t rearm/pass) | 500:1200 (0.42x if bomber survives) |
| `bomber` | `gun_turret` | 78 / bomb (312 / 4-bomb salvo) | 6 bombs (2 passes) | 23t drop (+160t rearm/pass) | 800:1200 (0.67x if bomber survives) |
| `bomber` | `flak_turret` | 78 / bomb (312 / 4-bomb salvo) | 6 bombs (2 passes) | 23t drop (+160t rearm/pass) | 700:1200 (0.58x if bomber survives) |

---

## 6. Defensive Turret vs. Unit Matrix

| Turret | Target | Dmg/Shot | Shots | TTK | DPS & Cost Ratio |
| :--- | :--- | :---: | :---: | :---: | :--- |
| `pillbox` | `infantry` | 20 | 7 | 60t (3.00s) | 40.0 DPS; 200:500 cr (0.40x per kill) |
| `pillbox` | `rocket_infantry` | 20 | 5 | 40t (2.00s) | 40.0 DPS; 300:500 cr (0.60x per kill) |
| `pillbox` | `light_tank` | 8 | 38 | 370t (18.50s) | 16.0 DPS; 700:500 cr (1.40x per kill) |
| `pillbox` | `heavy_tank` | 4 | 113 | 1120t (56.00s) | 8.0 DPS; 900:500 cr (1.80x per kill) |
| `pillbox` | `harvester` | 4 | 150 | 1490t (74.50s) | 8.0 DPS; 1400:500 cr (2.80x per kill) |
| `pillbox` | `bomber` | 0 | — | — | Cannot target `air` |
| `gun_turret` | `infantry` | 18 | 7 | 210t (10.50s) | 10.3 DPS; 200:800 cr (0.25x per kill) |
| `gun_turret` | `rocket_infantry` | 18 | 6 | 175t (8.75s) | 10.3 DPS; 300:800 cr (0.38x per kill) |
| `gun_turret` | `light_tank` | 45 | 7 | 210t (10.50s) | 25.7 DPS; 700:800 cr (0.88x per kill) |
| `gun_turret` | `heavy_tank` | 38 | 12 | 385t (19.25s) | 21.7 DPS; 900:800 cr (1.12x per kill) |
| `gun_turret` | `harvester` | 38 | 16 | 525t (26.25s) | 21.7 DPS; 1400:800 cr (1.75x per kill) |
| `gun_turret` | `bomber` | 0 | — | — | Cannot target `air` |
| `flak_turret` | `infantry` | 0 | — | — | Cannot target `ground` |
| `flak_turret` | `rocket_infantry` | 0 | — | — | Cannot target `ground` |
| `flak_turret` | `light_tank` | 0 | — | — | Cannot target `ground` |
| `flak_turret` | `heavy_tank` | 0 | — | — | Cannot target `ground` |
| `flak_turret` | `harvester` | 0 | — | — | Cannot target `ground` |
| `flak_turret` | `bomber` | 26 | 10 | 90t (4.50s) | 52.0 DPS; 1200:700 cr (1.71x per kill) |

---

## 7. Refinery Payback Table (Single Auto-Spawned Harvester)

| Dock-to-Ore Dist | One-Way Travel | Full Cycle | Income Rate | Payback (Post-Place) | Payback (Incl. 180t Build) |
| :---: | :---: | :---: | :---: | :---: | :---: |
| 5 tiles | 67t (3.35s) | 217t (10.85s) | 92.2 cr/s | 434t (21.7s) | 614t (30.7s) |
| 6 tiles | 80t (4.00s) | 243t (12.15s) | 82.3 cr/s | 486t (24.3s) | 666t (33.3s) |
| 7 tiles | 94t (4.70s) | 271t (13.55s) | 73.8 cr/s | 542t (27.1s) | 722t (36.1s) |
| 8 tiles | 107t (5.35s) | 297t (14.85s) | 67.3 cr/s | 594t (29.7s) | 774t (38.7s) |
| 10 tiles | 134t (6.70s) | 351t (17.55s) | 57.0 cr/s | 702t (35.1s) | 882t (44.1s) |
| 12 tiles | 160t (8.00s) | 403t (20.15s) | 49.6 cr/s | 806t (40.3s) | 986t (49.3s) |

---

## 8. Flagged Balance Issues & Proposed Changes (Proposal Only)

| # | Flagged Issue | Evidence from Current `data/rules.json` | Proposed Change (Before -> After) | Expected Impact |
| :-: | :--- | :--- | :--- | :--- |
| 1 | **Refinery Sell Exploit (Free 400-cr Discount on Harvesters)** | `refinery` costs `2000`, spawns a `1400`-cr `harvester`, and sells back for `50% = 1000`. Building and immediately selling a refinery produces a Harvester for **1,000 cr net** (cheaper than buying a `1400`-cr Harvester at the War Factory, and needs no War Factory). | `harvester.cost`: `1400 -> 1000` (or `base.sellRefundPct`: `50 -> 35` for structures with `spawnsUnitOnPlace`, or raise `refinery.cost`: `2000 -> 2400`). Cleanest data-only fix: `harvester.cost`: `1400 -> 1000` and `refinery.cost`: `2000 -> 2200` (sell refund `1100` > `1000` harvester cost). | Eliminates build-and-sell refinery spam while making replacement harvesters slightly less punishing to rebuild after raids. |
| 2 | **Mauler Tank (`heavy_tank`) Outclasses Lancer Tank (`light_tank`)** | At `900` vs `700` (+29% cost), `heavy_tank` has +50% HP, Heavy armor (`85%` AP, `20%` small arms), +10% range (`5.5` vs `5.0`), and wins equal-cost trades by **1.66x**. Lancer Tank has no clear combat niche once War Factory is up. | `heavy_tank.cost`: `900 -> 1100`, `heavy_tank.buildTicks`: `130 -> 150`; `light_tank.cost`: `700 -> 600`. | Shifts equal-cost Heavy-vs-Light trade from `1.66x` down to `~1.16x`, giving Lancers a real raiding and early-skirmish role. |
| 3 | **Rocket Infantry Too Weak vs. Heavy Armor** | `rocket_infantry` (`300` cr, `100` HP, `50t` reload) loses equal-cost linear trade to `heavy_tank` (`0.84x`) and takes `25.0s` (`11` shots) to kill one Heavy Tank alone. | `rocket_infantry.reloadTicks`: `50 -> 40` (DPS vs heavy `17.6 -> 22.0`), `rocket_infantry.maxHp`: `100 -> 115`. | Raises Rocket Infantry equal-cost trade vs Heavy Tank from `0.84x` to `1.20x`, restoring rock-paper-scissors (`infantry > rocket > tank > infantry`). |
| 4 | **Gun Turret Underperforms for Cost + Power Risk** | `gun_turret` (`800` cr + `-25` power ≈ `950` cr effective, immobile, shuts off in low power) has only `450` HP and `21.7` DPS vs Heavy (`385t` TTK vs Heavy's `400t` TTK) — it barely survives 1v1 against a single `900`-cr tank. | `gun_turret.maxHp`: `450 -> 600`, `gun_turret.attackDamage`: `45 -> 55` (vs heavy: `46` dmg, `10` shots = `315t`). | Makes a Gun Turret a genuine defensive anchor that beats a lone Heavy Tank decisively while still dying to focused groups or power-plant sniping. |
| 5 | **Single Flak Turret Cannot Stop a Lone Bomber Pass** | A `bomber` (`300` m/t, `240` HP) crossing a single `flak_turret`'s `16`-tile diameter takes ~`6` shots (`156` dmg) and escapes alive, whereas `2` Flak Turrets (`1400` cr + `-50` power) reliably kill it. | Keep 1v1 non-lethal (encourages layered AA) OR tune `flak_turret.cost`: `700 -> 600` so pairing two Flaks (`1200` cr) matches the `1200`-cr Bomber they counter. | Makes AA defense cost-parity (`2 Flaks = 1 Bomber`) instead of requiring `1400+` cr to deter one `1200`-cr jet. |
| 6 | **Rifle Infantry vs. Pillbox Hard Wall (Healthy)** | `pillbox` (`500` cr, `0` power) kills `infantry` in `3.0s` (`60t`) and `rocket_infantry` in `2.0s` (`40t`), while `light_tank` kills `pillbox` in `12.0s` (`240t`, taking only `168/300` HP). | **No change recommended** — `pillbox` is well-tuned as an early anti-infantry bunker that forces vehicle tech. | Preserves clean early-game counterplay. |
