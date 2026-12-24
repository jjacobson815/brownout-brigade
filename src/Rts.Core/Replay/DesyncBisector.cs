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
/// Result of bisecting two simulation runs to locate the exact first tick of divergence.
/// </summary>
public sealed record DesyncBisectionResult(
    bool IsDesynced,
    int? FirstDivergentTick,
    ulong ReferenceHash,
    ulong CandidateHash,
    StateDiff? Diff,
    int ProbesExecuted);

/// <summary>
/// Automated desync bisector for deterministic lockstep simulations.
/// Uses checkpoint narrowing (when available) and binary search to locate the exact first divergent tick
/// and emits a structured <see cref="StateDiff"/> of players, buildings, units, bombs, ore tiles, and match state.
/// </summary>
public static class DesyncBisector
{
    /// <summary>
    /// Bisects a <see cref="ReplayData"/> playback between a reference world factory and a candidate world factory.
    /// Optional <paramref name="afterReferenceStep"/> / <paramref name="afterCandidateStep"/> hooks run immediately
    /// after each <see cref="SimWorld.Step"/> (with the post-step tick) so tests or instrumentation can inject faults.
    /// </summary>
    public static DesyncBisectionResult Bisect(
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

        var player = new ReplayPlayer(replay, rules, verifyRulesHash: true);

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

        return BisectInternal(
            replay.TotalTicks,
            replay.Checkpoints,
            createReferenceWorld,
            createCandidateWorld,
            StepReference,
            StepCandidate);
    }

    /// <summary>
    /// General-purpose bisector for any two deterministic simulation runners (e.g., AI-vs-AI or custom command harnesses).
    /// </summary>
    public static DesyncBisectionResult BisectWorlds(
        int totalTicks,
        Func<SimWorld> createReferenceWorld,
        Func<SimWorld> createCandidateWorld,
        Action<SimWorld, int> stepReference,
        Action<SimWorld, int> stepCandidate)
    {
        if (totalTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalTicks), "Total ticks cannot be negative.");
        }
        ArgumentNullException.ThrowIfNull(createReferenceWorld);
        ArgumentNullException.ThrowIfNull(createCandidateWorld);
        ArgumentNullException.ThrowIfNull(stepReference);
        ArgumentNullException.ThrowIfNull(stepCandidate);

        return BisectInternal(
            totalTicks,
            Array.Empty<ReplayCheckpoint>(),
            createReferenceWorld,
            createCandidateWorld,
            stepReference,
            stepCandidate);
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

    private static DesyncBisectionResult BisectInternal(
        int totalTicks,
        IReadOnlyList<ReplayCheckpoint> checkpoints,
        Func<SimWorld> createReferenceWorld,
        Func<SimWorld> createCandidateWorld,
        Action<SimWorld, int> stepReference,
        Action<SimWorld, int> stepCandidate)
    {
        int probes = 0;

        (ulong RefHash, ulong CandHash, SimWorld RefWorld, SimWorld CandWorld) ProbeAt(int targetTick)
        {
            probes++;
            var refWorld = createReferenceWorld();
            var candWorld = createCandidateWorld();

            for (int t = 0; t < targetTick; t++)
            {
                stepReference(refWorld, t);
                stepCandidate(candWorld, t);
            }

            return (refWorld.ComputeStateHash(), candWorld.ComputeStateHash(), refWorld, candWorld);
        }

        // Fast path: check final tick first (and narrow via checkpoints in a single forward pass if checkpoints exist).
        int low = 0;
        int high = totalTicks;

        if (checkpoints.Count > 0)
        {
            probes++;
            var refWorld = createReferenceWorld();
            var candWorld = createCandidateWorld();
            var cpSet = new HashSet<int>(checkpoints.Select(c => c.Tick)) { 0, totalTicks };

            int lastMatchingTick = -1;
            int firstMismatchTick = -1;

            if (cpSet.Contains(0))
            {
                ulong r0 = refWorld.ComputeStateHash();
                ulong c0 = candWorld.ComputeStateHash();
                if (r0 != c0)
                {
                    var diff0 = DiffSnapshots(refWorld.CreateSnapshot(), candWorld.CreateSnapshot(), r0, c0);
                    return new DesyncBisectionResult(true, 0, r0, c0, diff0, probes);
                }
                lastMatchingTick = 0;
            }

            for (int t = 0; t < totalTicks; t++)
            {
                stepReference(refWorld, t);
                stepCandidate(candWorld, t);

                int postTick = t + 1;
                if (cpSet.Contains(postTick))
                {
                    ulong rh = refWorld.ComputeStateHash();
                    ulong ch = candWorld.ComputeStateHash();
                    if (rh != ch)
                    {
                        firstMismatchTick = postTick;
                        break;
                    }
                    lastMatchingTick = postTick;
                }
            }

            if (firstMismatchTick < 0)
            {
                ulong finalRef = refWorld.ComputeStateHash();
                ulong finalCand = candWorld.ComputeStateHash();
                if (finalRef == finalCand)
                {
                    return new DesyncBisectionResult(false, null, finalRef, finalCand, null, probes);
                }
                firstMismatchTick = totalTicks;
            }

            low = lastMatchingTick >= 0 ? lastMatchingTick + 1 : 0;
            high = firstMismatchTick;
        }
        else
        {
            var endProbe = ProbeAt(totalTicks);
            if (endProbe.RefHash == endProbe.CandHash)
            {
                return new DesyncBisectionResult(false, null, endProbe.RefHash, endProbe.CandHash, null, probes);
            }

            // Check tick 0 before binary search so low >= 1 when tick 0 matches.
            var zeroProbe = ProbeAt(0);
            if (zeroProbe.RefHash != zeroProbe.CandHash)
            {
                var diff0 = DiffSnapshots(
                    zeroProbe.RefWorld.CreateSnapshot(),
                    zeroProbe.CandWorld.CreateSnapshot(),
                    zeroProbe.RefHash,
                    zeroProbe.CandHash);
                return new DesyncBisectionResult(true, 0, zeroProbe.RefHash, zeroProbe.CandHash, diff0, probes);
            }

            low = 1;
            high = totalTicks;
        }

        // Binary search on [low, high] to find the exact first tick where hashes diverge.
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            var midProbe = ProbeAt(mid);
            if (midProbe.RefHash != midProbe.CandHash)
            {
                high = mid;
            }
            else
            {
                low = mid + 1;
            }
        }

        var exactProbe = ProbeAt(low);
        var diff = DiffSnapshots(
            exactProbe.RefWorld.CreateSnapshot(),
            exactProbe.CandWorld.CreateSnapshot(),
            exactProbe.RefHash,
            exactProbe.CandHash);

        return new DesyncBisectionResult(
            IsDesynced: true,
            FirstDivergentTick: low,
            ReferenceHash: exactProbe.RefHash,
            CandidateHash: exactProbe.CandHash,
            Diff: diff,
            ProbesExecuted: probes);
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
