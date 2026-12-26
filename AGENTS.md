# Workspace Rules: Brownout Brigade

## Architecture Boundaries
1. `src/Rts.Core` MUST remain pure .NET 8 with ZERO references to `GodotSharp` or Godot namespaces.
2. All simulation state mutations happen exclusively inside `SimWorld.Step()` via `ISimCommand` records.
3. Use integer milli-tiles (`1000 = 1.0 tile`) and integer ticks (`20 ticks = 1 second`) in `src/Rts.Core`. Never use `float`, `double`, `DateTime`, or `System.Random` inside simulation logic (use a seeded deterministic `SimRng`).
4. Never hardcode unit/building costs, HP, speeds, power draw, or build times in C#. Load all gameplay stats from `data/rules.json`.

## Scope Discipline
- Never modify `src/Rts.Core` and `src/Rts.Godot` in the same turn unless explicitly instructed.
- Keep `src/Rts.Godot` strictly a view/input adapter: read snapshots from `SimWorld`, submit `ISimCommand` instances, and render graybox meshes/UI.

## Definition of Done
- Every change to `src/Rts.Core` MUST include xUnit tests in `tests/Rts.Core.Tests`.
- Before finishing any turn, run `dotnet test` and fix all warnings or failures.
- Manual test cases: every change that adds, alters or removes something a player can see, hear or do MUST update `docs/test-cases.csv` in the same pull request (rules below). If nothing needs updating, say so in the pull request.

## Manual Test Cases
`docs/test-cases.csv` is the source of the test cases the owner runs by hand. Their copy, with the results, is the Google Sheet "Brownout Brigade test cases" in the Drive folder "Test cases" (private).
- New feature: add a row with the next free `BRB-` number. Never reuse or renumber an ID.
- Changed behavior, key, button name or number: correct the steps and "What you should see". Fixed a fault that a row names as known: remove that sentence.
- Removed feature: delete its row.
- Set `Changed` to the day of the change (YYYY-MM-DD) on each row you touch, and list those IDs in the pull request.
- Keep one thing per case, in plain words with the exact button names, runnable on its own. `Priority` is Must, Should or Extra; all Must cases together stay within about 45 minutes.
- After the merge, whoever has Google Drive access copies the changed rows into the sheet by ID (columns A to H). Columns I to K (Result, Tested on, Notes) belong to the owner: never overwrite or move them away from their ID. When a case is deleted, mark it "Removed" in the sheet's Test column and keep the row.
