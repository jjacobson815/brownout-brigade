using System.Globalization;
using System.Text;
using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.Core.Replay;

/// <summary>
/// Kind of state divergence found between a reference snapshot and a candidate snapshot.
/// </summary>
public enum DiffKind
{
    Added = 0,
    Removed = 1,
    Changed = 2
}

/// <summary>
/// Single structured difference between two simulation states at the first divergent tick.
/// </summary>
public sealed record StateDiffEntry(
    string Category,
    string Key,
    DiffKind Kind,
    string Expected,
    string Actual);

/// <summary>
/// Structured diff of players, buildings, units, bombs, ore tiles, and match state at a specific tick.
/// </summary>
public sealed record StateDiff(
    int Tick,
    ulong ReferenceHash,
    ulong CandidateHash,
    IReadOnlyList<StateDiffEntry> Entries)
{
    public bool HasDifferences => Entries.Count > 0;

    /// <summary>
    /// Formats a compact, human-readable diagnostic summary of the state divergence.
    /// </summary>
    public string FormatSummary(int maxEntries = 25)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture,
            $"Desync at tick {Tick}: ref=0x{ReferenceHash:X16}, cand=0x{CandidateHash:X16}, diffs={Entries.Count}");

        int limit = maxEntries > 0 && maxEntries < Entries.Count ? maxEntries : Entries.Count;
        for (int i = 0; i < limit; i++)
        {
            var e = Entries[i];
            sb.AppendLine();
            sb.Append(CultureInfo.InvariantCulture,
                $"  [{e.Category}] {e.Key} ({e.Kind}): expected={e.Expected} | actual={e.Actual}");
        }

        if (limit < Entries.Count)
        {
            sb.AppendLine();
            sb.Append(CultureInfo.InvariantCulture, $"  ... ({Entries.Count - limit} more entries omitted)");
        }

        return sb.ToString();
    }
}

/// <summary>
/// Result of comparing two simulation runs tick by tick.
/// </summary>
public sealed record DesyncResult(
    bool IsDesynced,
    int? FirstDivergentTick,
    ulong ReferenceHash,
    ulong CandidateHash,
    StateDiff? Diff,
    int TicksCompared);

/// <summary>
/// Finds the first tick where two deterministic runs differ and describes the difference as a <see cref="StateDiff"/>.
/// Every tick is compared in one forward pass. A binary search would be wrong here: two runs can differ for a few
/// ticks and then agree again, so a matching tick says nothing about the ticks before it.
/// </summary>
public static class DesyncFinder
{
    /// <summary>
    /// Plays a <see cref="ReplayData"/> into a reference world and a candidate world and compares them.
    /// The reference world must fit the replay. The candidate may differ, since a difference is what is being looked for.
    /// Optional <paramref name="afterReferenceStep"/> / <paramref name="afterCandidateStep"/> hooks run immediately
    /// after each <see cref="SimWorld.Step"/> (with the post-step tick) so tests or instrumentation can inject faults.
    /// </summary>
    public static DesyncResult Find(
        ReplayData replay,
        RulesDatabase rules,
        Func<SimWorld> createReferenceWorld,
        Func<SimWorld> createCandidateWorld,
        Action<SimWorld, int>? afterReferenceStep = null,
        Action<SimWorld, int>? afterCandidateStep = null)
    {
        ArgumentNullException.ThrowIfNull(replay);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(createReferenceWorld);
        ArgumentNullException.ThrowIfNull(createCandidateWorld);

        var player = new ReplayPlayer(replay, rules);

        SimWorld CreateReference()
        {
            var world = createReferenceWorld();
            player.ValidateWorld(world);
            player.ThrowIfStartDiffers(world);
            return world;
        }

        void StepReference(SimWorld world, int _)
        {
            player.EnqueueCommandsForCurrentTick(world);
            world.Step();
            afterReferenceStep?.Invoke(world, world.CurrentTick);
        }

        void StepCandidate(SimWorld world, int _)
        {
            player.EnqueueCommandsForCurrentTick(world);
            world.Step();
            afterCandidateStep?.Invoke(world, world.CurrentTick);
        }

        return FindInWorlds(replay.TotalTicks, CreateReference, createCandidateWorld, StepReference, StepCandidate);
    }

    /// <summary>
    /// Compares any two deterministic runs (e.g., AI-vs-AI or custom command harnesses). Both worlds must stand at the
    /// same tick, which may be later than 0. All ticks, <paramref name="totalTicks"/> included, count from the match start.
    /// </summary>
    public static DesyncResult FindInWorlds(
        int totalTicks,
        Func<SimWorld> createReferenceWorld,
        Func<SimWorld> createCandidateWorld,
        Action<SimWorld, int> stepReference,
        Action<SimWorld, int> stepCandidate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalTicks);
        ArgumentNullException.ThrowIfNull(createReferenceWorld);
        ArgumentNullException.ThrowIfNull(createCandidateWorld);
        ArgumentNullException.ThrowIfNull(stepReference);
        ArgumentNullException.ThrowIfNull(stepCandidate);

        var reference = createReferenceWorld();
        var candidate = createCandidateWorld();

        int startTick = reference.CurrentTick;
        if (candidate.CurrentTick != startTick)
        {
            throw new ArgumentException(
                $"The worlds start at different ticks: reference {startTick}, candidate {candidate.CurrentTick}.",
                nameof(createCandidateWorld));
        }
        if (startTick > totalTicks)
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalTicks), $"The worlds start at tick {startTick}, after the last tick {totalTicks}.");
        }

        for (int tick = startTick; ; tick++)
        {
            ulong referenceHash = reference.ComputeStateHash();
            ulong candidateHash = candidate.ComputeStateHash();
            if (referenceHash != candidateHash)
            {
                var diff = DiffSnapshots(reference.CreateSnapshot(), candidate.CreateSnapshot(), referenceHash, candidateHash);
                return new DesyncResult(true, tick, referenceHash, candidateHash, diff, tick - startTick + 1);
            }
            if (tick == totalTicks)
            {
                return new DesyncResult(false, null, referenceHash, candidateHash, null, tick - startTick + 1);
            }
            stepReference(reference, tick);
            stepCandidate(candidate, tick);
        }
    }

    /// <summary>
    /// Compares two <see cref="SimSnapshot"/> instances and returns a deterministic, ordered <see cref="StateDiff"/>.
    /// </summary>
    public static StateDiff DiffSnapshots(
        SimSnapshot reference,
        SimSnapshot candidate,
        ulong referenceHash,
        ulong candidateHash)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(candidate);

        var entries = new List<StateDiffEntry>();

        // 1. Match state
        if (reference.Match != candidate.Match)
        {
            entries.Add(new StateDiffEntry(
                "Match",
                "Match",
                DiffKind.Changed,
                FormatMatch(reference.Match),
                FormatMatch(candidate.Match)));
        }

        // 2. Players
        DiffPlayers(reference.Players, candidate.Players, entries);

        // 3. Buildings
        DiffBuildings(reference.Buildings, candidate.Buildings, entries);

        // 4. Units
        DiffUnits(reference.Units, candidate.Units, entries);

        // 5. Bombs
        DiffBombs(reference.Bombs, candidate.Bombs, entries);

        // 6. Ore tiles
        DiffOreTiles(reference.OreTiles, candidate.OreTiles, entries);

        return new StateDiff(reference.CurrentTick, referenceHash, candidateHash, entries.AsReadOnly());
    }

    private static void DiffPlayers(
        IReadOnlyList<PlayerSnapshot> reference,
        IReadOnlyList<PlayerSnapshot> candidate,
        List<StateDiffEntry> entries)
    {
        var refById = reference.ToDictionary(p => p.PlayerId);
        var candById = candidate.ToDictionary(p => p.PlayerId);
        int[] allIds = refById.Keys.Union(candById.Keys).OrderBy(id => id).ToArray();

        foreach (int id in allIds)
        {
            bool inRef = refById.TryGetValue(id, out var rp);
            bool inCand = candById.TryGetValue(id, out var cp);
            string key = $"Player#{id}";

            if (inRef && !inCand)
            {
                entries.Add(new StateDiffEntry("Player", key, DiffKind.Removed, FormatPlayer(rp!), "<missing>"));
                continue;
            }
            if (!inRef && inCand)
            {
                entries.Add(new StateDiffEntry("Player", key, DiffKind.Added, "<missing>", FormatPlayer(cp!)));
                continue;
            }

            var r = rp!;
            var c = cp!;
            CompareField(entries, "Player", $"{key}.Credits", r.Credits, c.Credits);
            CompareField(entries, "Player", $"{key}.PowerProduced", r.PowerProduced, c.PowerProduced);
            CompareField(entries, "Player", $"{key}.PowerConsumed", r.PowerConsumed, c.PowerConsumed);
            CompareField(entries, "Player", $"{key}.IsDefeated", r.IsDefeated, c.IsDefeated);
            CompareField(entries, "Player", $"{key}.AircraftCount", r.AircraftCount, c.AircraftCount);
            CompareField(entries, "Player", $"{key}.AircraftPads", r.AircraftPads, c.AircraftPads);
            CompareQueue(entries, $"{key}.BuildingQueue", r.BuildingQueue, c.BuildingQueue);
            CompareQueue(entries, $"{key}.VehicleQueue", r.VehicleQueue, c.VehicleQueue);
            CompareQueue(entries, $"{key}.InfantryQueue", r.InfantryQueue, c.InfantryQueue);
            CompareQueue(entries, $"{key}.DefenseQueue", r.DefenseQueue, c.DefenseQueue);
            CompareQueue(entries, $"{key}.AircraftQueue", r.AircraftQueue, c.AircraftQueue);
        }
    }

    private static void DiffBuildings(
        IReadOnlyList<BuildingSnapshot> reference,
        IReadOnlyList<BuildingSnapshot> candidate,
        List<StateDiffEntry> entries)
    {
        var refById = reference.ToDictionary(b => b.Id);
        var candById = candidate.ToDictionary(b => b.Id);
        int[] allIds = refById.Keys.Union(candById.Keys).OrderBy(id => id).ToArray();

        foreach (int id in allIds)
        {
            bool inRef = refById.TryGetValue(id, out var rb);
            bool inCand = candById.TryGetValue(id, out var cb);
            string key = $"Building#{id}";

            if (inRef && !inCand)
            {
                entries.Add(new StateDiffEntry("Building", key, DiffKind.Removed, FormatBuilding(rb!), "<missing>"));
                continue;
            }
            if (!inRef && inCand)
            {
                entries.Add(new StateDiffEntry("Building", key, DiffKind.Added, "<missing>", FormatBuilding(cb!)));
                continue;
            }

            var r = rb!;
            var c = cb!;
            CompareField(entries, "Building", $"{key}.OwnerId", r.OwnerId, c.OwnerId);
            CompareField(entries, "Building", $"{key}.DefId", r.DefId, c.DefId);
            CompareField(entries, "Building", $"{key}.OriginTile", r.OriginTile, c.OriginTile);
            CompareField(entries, "Building", $"{key}.Hp", r.Hp, c.Hp);
            CompareField(entries, "Building", $"{key}.IsRepairing", r.IsRepairing, c.IsRepairing);
            CompareField(entries, "Building", $"{key}.IsPrimary", r.IsPrimary, c.IsPrimary);
            CompareField(entries, "Building", $"{key}.RallyPoint", r.RallyPoint, c.RallyPoint);
            CompareField(entries, "Building", $"{key}.IsWeaponOnline", r.IsWeaponOnline, c.IsWeaponOnline);
            CompareField(entries, "Building", $"{key}.TargetEntityId", r.TargetEntityId, c.TargetEntityId);
            CompareField(entries, "Building", $"{key}.AimHeading", r.AimHeading, c.AimHeading);
        }
    }

    private static void DiffUnits(
        IReadOnlyList<UnitSnapshot> reference,
        IReadOnlyList<UnitSnapshot> candidate,
        List<StateDiffEntry> entries)
    {
        var refById = reference.ToDictionary(u => u.Id);
        var candById = candidate.ToDictionary(u => u.Id);
        int[] allIds = refById.Keys.Union(candById.Keys).OrderBy(id => id).ToArray();

        foreach (int id in allIds)
        {
            bool inRef = refById.TryGetValue(id, out var ru);
            bool inCand = candById.TryGetValue(id, out var cu);
            string key = $"Unit#{id}";

            if (inRef && !inCand)
            {
                entries.Add(new StateDiffEntry("Unit", key, DiffKind.Removed, FormatUnit(ru!), "<missing>"));
                continue;
            }
            if (!inRef && inCand)
            {
                entries.Add(new StateDiffEntry("Unit", key, DiffKind.Added, "<missing>", FormatUnit(cu!)));
                continue;
            }

            var r = ru!;
            var c = cu!;
            CompareField(entries, "Unit", $"{key}.OwnerId", r.OwnerId, c.OwnerId);
            CompareField(entries, "Unit", $"{key}.DefId", r.DefId, c.DefId);
            CompareField(entries, "Unit", $"{key}.Pos", r.Pos, c.Pos);
            CompareField(entries, "Unit", $"{key}.Hp", r.Hp, c.Hp);
            CompareField(entries, "Unit", $"{key}.HarvesterState", r.HarvesterState, c.HarvesterState);
            CompareField(entries, "Unit", $"{key}.Cargo", r.Cargo, c.Cargo);
            CompareField(entries, "Unit", $"{key}.TargetEntityId", r.TargetEntityId, c.TargetEntityId);
            CompareField(entries, "Unit", $"{key}.AttackMoveGoal", r.AttackMoveGoal, c.AttackMoveGoal);
            CompareField(entries, "Unit", $"{key}.Heading", r.Heading, c.Heading);
            CompareField(entries, "Unit", $"{key}.AimHeading", r.AimHeading, c.AimHeading);
            CompareField(entries, "Unit", $"{key}.AltitudeMilli", r.AltitudeMilli, c.AltitudeMilli);
            CompareField(entries, "Unit", $"{key}.Aircraft", r.Aircraft, c.Aircraft);
            if (!(r.QueuedOrders ?? []).SequenceEqual(c.QueuedOrders ?? []))
                CompareField(entries, "Unit", $"{key}.QueuedOrders",
                    string.Join(", ", r.QueuedOrders ?? []), string.Join(", ", c.QueuedOrders ?? []));
        }
    }

    private static void DiffBombs(
        IReadOnlyList<BombSnapshot> reference,
        IReadOnlyList<BombSnapshot> candidate,
        List<StateDiffEntry> entries)
    {
        var refById = reference.ToDictionary(b => b.Id);
        var candById = candidate.ToDictionary(b => b.Id);
        int[] allIds = refById.Keys.Union(candById.Keys).OrderBy(id => id).ToArray();

        foreach (int id in allIds)
        {
            bool inRef = refById.TryGetValue(id, out var rb);
            bool inCand = candById.TryGetValue(id, out var cb);
            string key = $"Bomb#{id}";

            if (inRef && !inCand)
            {
                entries.Add(new StateDiffEntry("Bomb", key, DiffKind.Removed, FormatBomb(rb!), "<missing>"));
                continue;
            }
            if (!inRef && inCand)
            {
                entries.Add(new StateDiffEntry("Bomb", key, DiffKind.Added, "<missing>", FormatBomb(cb!)));
                continue;
            }

            var r = rb!;
            var c = cb!;
            CompareField(entries, "Bomb", $"{key}.OwnerId", r.OwnerId, c.OwnerId);
            CompareField(entries, "Bomb", $"{key}.Pos", r.Pos, c.Pos);
            CompareField(entries, "Bomb", $"{key}.AltitudeMilli", r.AltitudeMilli, c.AltitudeMilli);
        }
    }

    private static void DiffOreTiles(
        IReadOnlyList<OreTileSnapshot> reference,
        IReadOnlyList<OreTileSnapshot> candidate,
        List<StateDiffEntry> entries)
    {
        var refByTile = reference.ToDictionary(o => o.Tile);
        var candByTile = candidate.ToDictionary(o => o.Tile);
        Int2[] allTiles = refByTile.Keys
            .Union(candByTile.Keys)
            .OrderBy(t => t.Y)
            .ThenBy(t => t.X)
            .ToArray();

        foreach (var tile in allTiles)
        {
            bool inRef = refByTile.TryGetValue(tile, out var ro);
            bool inCand = candByTile.TryGetValue(tile, out var co);
            string key = $"Ore({tile.X},{tile.Y})";

            if (inRef && !inCand)
            {
                entries.Add(new StateDiffEntry("Ore", key, DiffKind.Removed, ro!.Amount.ToString(CultureInfo.InvariantCulture), "0"));
                continue;
            }
            if (!inRef && inCand)
            {
                entries.Add(new StateDiffEntry("Ore", key, DiffKind.Added, "0", co!.Amount.ToString(CultureInfo.InvariantCulture)));
                continue;
            }

            if (ro!.Amount != co!.Amount)
            {
                entries.Add(new StateDiffEntry(
                    "Ore",
                    key,
                    DiffKind.Changed,
                    ro.Amount.ToString(CultureInfo.InvariantCulture),
                    co.Amount.ToString(CultureInfo.InvariantCulture)));
            }
        }
    }

    private static void CompareQueue(
        List<StateDiffEntry> entries,
        string key,
        ProductionQueueSnapshot r,
        ProductionQueueSnapshot c)
    {
        bool sameQueued = r.QueuedDefIds.Count == c.QueuedDefIds.Count &&
                          r.QueuedDefIds.SequenceEqual(c.QueuedDefIds, StringComparer.Ordinal);
        if (r.ActiveDefId == c.ActiveDefId &&
            r.ProgressPct == c.ProgressPct &&
            r.SpentCredits == c.SpentCredits &&
            r.IsReady == c.IsReady &&
            r.IsPausedNoCredits == c.IsPausedNoCredits &&
            r.IsWaitingForPad == c.IsWaitingForPad &&
            sameQueued)
        {
            return;
        }

        entries.Add(new StateDiffEntry("Player", key, DiffKind.Changed, FormatQueue(r), FormatQueue(c)));
    }

    private static void CompareField<T>(List<StateDiffEntry> entries, string category, string key, T expected, T actual)
    {
        if (EqualityComparer<T>.Default.Equals(expected, actual))
        {
            return;
        }
        entries.Add(new StateDiffEntry(
            category,
            key,
            DiffKind.Changed,
            expected?.ToString() ?? "<null>",
            actual?.ToString() ?? "<null>"));
    }

    private static string FormatMatch(MatchSnapshot m) =>
        $"Phase={m.Phase},Winner={m.WinnerPlayerId?.ToString(CultureInfo.InvariantCulture) ?? "none"},EndedAt={m.EndedAtTick?.ToString(CultureInfo.InvariantCulture) ?? "none"}";

    private static string FormatPlayer(PlayerSnapshot p) =>
        $"Credits={p.Credits},Power={p.PowerProduced}/{p.PowerConsumed},Defeated={p.IsDefeated}";

    private static string FormatQueue(ProductionQueueSnapshot q) =>
        $"Active={q.ActiveDefId ?? "none"},Pct={q.ProgressPct},Spent={q.SpentCredits},Ready={q.IsReady},Paused={q.IsPausedNoCredits},WaitPad={q.IsWaitingForPad},Queued=[{string.Join(",", q.QueuedDefIds)}]";

    private static string FormatBuilding(BuildingSnapshot b) =>
        $"{b.DefId} P{b.OwnerId} @({b.OriginTile.X},{b.OriginTile.Y}) HP={b.Hp}/{b.MaxHp}";

    private static string FormatUnit(UnitSnapshot u) =>
        $"{u.DefId} P{u.OwnerId} @({u.Pos.X},{u.Pos.Y}) HP={u.Hp}/{u.MaxHp}";

    private static string FormatBomb(BombSnapshot b) =>
        $"P{b.OwnerId} @({b.Pos.X},{b.Pos.Y}) Alt={b.AltitudeMilli}";
}
