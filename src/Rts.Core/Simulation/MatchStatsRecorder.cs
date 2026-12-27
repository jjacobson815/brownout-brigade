using Rts.Core.Math;

namespace Rts.Core.Simulation;

/// <summary>
/// Per-player integer-only match counters recorded by <see cref="MatchStatsRecorder"/>.
/// </summary>
public sealed record PlayerMatchStats(
    int PlayerId,
    int UnitsBuilt,
    int UnitsLost,
    int BuildingsBuilt,
    int BuildingsLost,
    int OreUnitsGathered,
    int OreCreditsGathered,
    int AverageUnspentCash,
    int LowPowerTicks,
    int HighCashTicks,
    int EconomySampleTicks);

/// <summary>
/// Summary of the largest combat clash observed during a match, using integer-only coordinates and ticks.
/// </summary>
public sealed record BiggestFightStats(
    int StartTick,
    int EndTick,
    Int2 LocationTile,
    int TotalLosses,
    int TotalCreditValueLost,
    IReadOnlyDictionary<int, int> LossesByPlayer);

/// <summary>
/// Immutable viewer-scoped match report. Opponent numbers and fight totals are withheld until
/// <see cref="MatchPhase.Ended"/>.
/// </summary>
public sealed record MatchStatsReport(
    bool MatchEnded,
    int RecordedTick,
    IReadOnlyList<PlayerMatchStats> Players,
    BiggestFightStats? BiggestFight)
{
    public PlayerMatchStats? GetPlayer(int playerId)
    {
        for (int i = 0; i < Players.Count; i++)
        {
            if (Players[i].PlayerId == playerId) return Players[i];
        }
        return null;
    }
}

/// <summary>
/// Pure read-only, integer-only, deterministic observer for <see cref="SimWorld"/>.
/// Never mutates simulation state, RNG, or entity ordering, so matches with the recorder on or off
/// remain bit-for-bit identical on every tick.
/// </summary>
public sealed class MatchStatsRecorder
{
    /// <summary>Maximum ticks between destructions belonging to the same fight cluster (5s at 20 Hz).</summary>
    public const int FightWindowTicks = 100;

    /// <summary>Maximum Chebyshev tile distance from a fight's anchor tile to merge into the same fight.</summary>
    public const int FightRadiusTiles = 16;

    private sealed class MutablePlayerCounters
    {
        public int PlayerId { get; }
        public int UnitsBuilt;
        public int UnitsLost;
        public int BuildingsBuilt;
        public int BuildingsLost;
        public int OreUnitsGathered;
        public int OreCreditsGathered;
        public long CashSum;
        public int LowPowerTicks;
        public int HighCashTicks;
        public int EconomySampleTicks;

        public MutablePlayerCounters(int playerId) => PlayerId = playerId;

        public PlayerMatchStats ToSnapshot() => new(
            PlayerId,
            UnitsBuilt,
            UnitsLost,
            BuildingsBuilt,
            BuildingsLost,
            OreUnitsGathered,
            OreCreditsGathered,
            EconomySampleTicks == 0 ? 0 : (int)(CashSum / EconomySampleTicks),
            LowPowerTicks,
            HighCashTicks,
            EconomySampleTicks);
    }

    private sealed class MutableFightCluster
    {
        public int StartTick;
        public int EndTick;
        public Int2 AnchorTile;
        public int TotalLosses;
        public int TotalCreditValueLost;
        public readonly Dictionary<int, int> LossesByPlayer = new();

        public BiggestFightStats ToSnapshot()
        {
            var copy = new Dictionary<int, int>(LossesByPlayer.Count);
            foreach (var kv in LossesByPlayer)
            {
                copy[kv.Key] = kv.Value;
            }
            return new BiggestFightStats(
                StartTick,
                EndTick,
                AnchorTile,
                TotalLosses,
                TotalCreditValueLost,
                copy);
        }
    }

    private readonly Dictionary<int, MutablePlayerCounters> _counters = new();
    private readonly List<int> _orderedPlayerIds = new();
    private readonly HashSet<int> _seenUnitIds = new();
    private readonly HashSet<int> _seenBuildingIds = new();
    private readonly Dictionary<int, int> _prevHarvesterCargo = new();
    private readonly List<MutableFightCluster> _fights = new();
    private readonly SimWorld _world;
    private int _lastRecordedTick;
    private bool _matchEnded;

    /// <summary>
    /// Initializes the recorder against the starting state of <paramref name="world"/>.
    /// Existing starting units and buildings are registered so only entities built during the match
    /// increment built counters.
    /// </summary>
    public MatchStatsRecorder(SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
        _lastRecordedTick = world.CurrentTick;
        _matchEnded = world.Match.Phase == MatchPhase.Ended;

        for (int i = 0; i < world.Players.Count; i++)
        {
            int pid = world.Players[i].PlayerId;
            _counters[pid] = new MutablePlayerCounters(pid);
            _orderedPlayerIds.Add(pid);
        }

        for (int i = 0; i < world.Units.Count; i++)
        {
            var u = world.Units[i];
            _seenUnitIds.Add(u.Id);
            if (u.Harvester is { } h)
            {
                _prevHarvesterCargo[u.Id] = h.Cargo;
            }
        }

        for (int i = 0; i < world.Buildings.Count; i++)
        {
            _seenBuildingIds.Add(world.Buildings[i].Id);
        }
    }

    /// <summary>
    /// Observes the state of <paramref name="world"/> immediately after a <see cref="SimWorld.Step"/> call.
    /// Safe to call redundantly on the same tick (no-op if already recorded).
    /// </summary>
    /// <exception cref="ArgumentException">The world is not the one this recorder was made for. Nothing is recorded.</exception>
    public void RecordTick(SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!ReferenceEquals(world, _world))
        {
            throw new ArgumentException("The recorder follows one match and was given another world.", nameof(world));
        }
        if (world.CurrentTick <= _lastRecordedTick)
        {
            return;
        }
        // One post-Step sample per observed tick, including the terminal tick;
        // never add economy time after the match has ended. No interpolation
        // for an observer that deliberately skips ticks.
        if (!_matchEnded)
        {
            for (int i = 0; i < world.Players.Count; i++)
            {
                var player = world.Players[i];
                var counters = GetOrCreateCounters(player.PlayerId);
                counters.CashSum += player.Credits;
                counters.EconomySampleTicks++;
                if (player.IsLowPower) counters.LowPowerTicks++;
                if (player.Credits > MatchEconomyAdvice.HighCashThreshold) counters.HighCashTicks++;
            }
        }
        _lastRecordedTick = world.CurrentTick;
        _matchEnded = world.Match.Phase == MatchPhase.Ended;
        int eventTick = world.CurrentTick - 1;

        // 1. Process destructions first so a destroyed loaded harvester never counts as an unload,
        //    and an entity both built and destroyed within the same tick counts for both built & lost.
        var destructions = world.LastTickDestructions;
        for (int i = 0; i < destructions.Count; i++)
        {
            var d = destructions[i];
            var c = GetOrCreateCounters(d.OwnerId);
            if (d.IsBuilding)
            {
                if (_seenBuildingIds.Add(d.EntityId))
                {
                    c.BuildingsBuilt++;
                }
                c.BuildingsLost++;
            }
            else
            {
                if (_seenUnitIds.Add(d.EntityId))
                {
                    c.UnitsBuilt++;
                }
                c.UnitsLost++;
                _prevHarvesterCargo.Remove(d.EntityId);
            }

            int creditCost = LookupCost(world, d.DefId, d.IsBuilding);
            RecordDestructionInFight(eventTick, d.OriginTile, d.OwnerId, creditCost);
        }

        // 2. Track newly built buildings.
        var buildings = world.Buildings;
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (_seenBuildingIds.Add(b.Id))
            {
                GetOrCreateCounters(b.OwnerId).BuildingsBuilt++;
            }
        }

        // 3. Track newly built units and harvester ore unloads.
        int creditsPerUnit = world.Rules.Ore.CreditsPerUnit;
        var units = world.Units;
        for (int i = 0; i < units.Count; i++)
        {
            var u = units[i];
            if (_seenUnitIds.Add(u.Id))
            {
                GetOrCreateCounters(u.OwnerId).UnitsBuilt++;
            }

            if (u.Harvester is { } h)
            {
                if (_prevHarvesterCargo.TryGetValue(u.Id, out int prevCargo) && h.Cargo < prevCargo)
                {
                    int unloaded = prevCargo - h.Cargo;
                    var c = GetOrCreateCounters(u.OwnerId);
                    c.OreUnitsGathered += unloaded;
                    c.OreCreditsGathered += unloaded * creditsPerUnit;
                }
                _prevHarvesterCargo[u.Id] = h.Cargo;
            }
        }
    }

    /// <summary>
    /// Returns match stats visible to <paramref name="viewerPlayerId"/>.
    /// Opponent numbers and biggest-fight totals are only included once the last recorded tick
    /// showed the match as <see cref="MatchPhase.Ended"/>. The recorder decides this itself, so no caller can ask early.
    /// </summary>
    public MatchStatsReport GetReportForViewer(int viewerPlayerId)
    {
        bool ended = _matchEnded;
        var players = new List<PlayerMatchStats>(ended ? _orderedPlayerIds.Count : 1);

        if (ended)
        {
            for (int i = 0; i < _orderedPlayerIds.Count; i++)
            {
                int pid = _orderedPlayerIds[i];
                players.Add(_counters[pid].ToSnapshot());
            }
            return new MatchStatsReport(true, _lastRecordedTick, players, SelectBiggestFight());
        }

        if (_counters.TryGetValue(viewerPlayerId, out var self))
        {
            players.Add(self.ToSnapshot());
        }
        return new MatchStatsReport(false, _lastRecordedTick, players, null);
    }

    private MutablePlayerCounters GetOrCreateCounters(int playerId)
    {
        if (!_counters.TryGetValue(playerId, out var c))
        {
            c = new MutablePlayerCounters(playerId);
            _counters[playerId] = c;
            _orderedPlayerIds.Add(playerId);
            _orderedPlayerIds.Sort();
        }
        return c;
    }

    private static int LookupCost(SimWorld world, string defId, bool isBuilding)
    {
        if (isBuilding)
        {
            return world.Rules.TryGetBuilding(defId, out var bDef) && bDef is not null ? bDef.Cost : 0;
        }
        return world.Rules.TryGetUnit(defId, out var uDef) && uDef is not null ? uDef.Cost : 0;
    }

    private void RecordDestructionInFight(int tick, Int2 tile, int ownerId, int creditCost)
    {
        MutableFightCluster? best = null;
        int bestDist = int.MaxValue;

        for (int i = _fights.Count - 1; i >= 0; i--)
        {
            var f = _fights[i];
            if (tick - f.EndTick > FightWindowTicks) continue;

            int dist = IntMath.Max(IntMath.Abs(tile.X - f.AnchorTile.X), IntMath.Abs(tile.Y - f.AnchorTile.Y));
            if (dist <= FightRadiusTiles && dist < bestDist)
            {
                bestDist = dist;
                best = f;
            }
        }

        if (best is null)
        {
            best = new MutableFightCluster
            {
                StartTick = tick,
                EndTick = tick,
                AnchorTile = tile
            };
            _fights.Add(best);
        }
        else
        {
            if (tick > best.EndTick) best.EndTick = tick;
        }

        best.TotalLosses++;
        best.TotalCreditValueLost += creditCost;
        best.LossesByPlayer[ownerId] = best.LossesByPlayer.TryGetValue(ownerId, out int cur) ? cur + 1 : 1;
    }

    private BiggestFightStats? SelectBiggestFight()
    {
        MutableFightCluster? best = null;
        for (int i = 0; i < _fights.Count; i++)
        {
            var f = _fights[i];
            if (best is null
                || f.TotalLosses > best.TotalLosses
                || (f.TotalLosses == best.TotalLosses && f.TotalCreditValueLost > best.TotalCreditValueLost)
                || (f.TotalLosses == best.TotalLosses && f.TotalCreditValueLost == best.TotalCreditValueLost && f.StartTick < best.StartTick))
            {
                best = f;
            }
        }
        return best?.ToSnapshot();
    }
}
