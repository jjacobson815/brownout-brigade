# Workspace Rules: RA2-Style Headless RTS Prototype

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
