using Rts.Core.Math;
using Rts.Core.Simulation;

namespace Rts.Core.Missions;

/// <summary>
/// Deterministic, integer-only mission state machine owned by <see cref="SimWorld"/>.
/// Evaluates plain-data triggers and goals on every simulation tick without float, double, DateTime, or Random.
/// </summary>
public sealed class MissionRuntime
{
    public const int HumanPlayerId = 1;
    public const int EnemyPlayerId = 2;

    private readonly Dictionary<string, int> _taggedBuildingIds = new(StringComparer.Ordinal);
    private readonly List<string> _orderedTags = new();
    private readonly HashSet<string> _destroyedTags = new(StringComparer.Ordinal);
    private readonly Dictionary<(int PlayerId, string DefId), int> _builtBuildingCounts = new();
    private readonly List<(int PlayerId, string DefId)> _orderedBuiltKeys = new();
    private readonly Dictionary<int, int> _lowPowerTicksByPlayer = new();
    private readonly List<int> _orderedLowPowerPlayers = new();
    private readonly HashSet<int> _seenBuildingIds = new();
    private readonly bool[] _firedTriggers;
    private readonly MissionGoalStatus[] _goalStatuses;

    public MissionDefinition Definition { get; }
    public IReadOnlyList<bool> FiredTriggers => _firedTriggers;
    public IReadOnlyList<MissionGoalStatus> GoalStatuses => _goalStatuses;

    internal MissionRuntime(MissionDefinition definition)
    {
        Definition = definition;
        _firedTriggers = new bool[definition.Triggers.Count];
        _goalStatuses = new MissionGoalStatus[definition.Goals.Count];
    }

    internal void RegisterInitialState(SimWorld world)
    {
        // 1. Clear starts for any players that begin without a base (e.g., limited-force strike mission).
        for (int i = 0; i < Definition.ClearStartsForPlayers.Count; i++)
        {
            world.RemoveAllEntitiesForPlayer(Definition.ClearStartsForPlayers[i]);
        }

        // 2. Apply starting credit overrides in deterministic player ID order.
        foreach (var kv in Definition.StartingCredits.OrderBy(k => k.Key))
        {
            world.SetPlayerCredits(kv.Key, kv.Value);
        }

        // 3. Tag existing map buildings (e.g. Player 1's map ConYard).
        for (int i = 0; i < Definition.TagExistingBuildings.Count; i++)
        {
            var rule = Definition.TagExistingBuildings[i];
            int matchIndex = 0;
            int? foundId = null;
            for (int b = 0; b < world.Buildings.Count; b++)
            {
                var building = world.Buildings[b];
                if (building.IsDestroyed || building.OwnerId != rule.PlayerId ||
                    !string.Equals(building.DefId, rule.DefId, StringComparison.Ordinal))
                {
                    continue;
                }
                if (matchIndex == rule.OccurrenceIndex)
                {
                    foundId = building.Id;
                    break;
                }
                matchIndex++;
            }

            if (foundId is null)
            {
                throw new MissionValidationException(
                    $"Mission '{Definition.Id}': could not find existing building '{rule.DefId}' " +
                    $"(occurrence {rule.OccurrenceIndex}) for player {rule.PlayerId} to tag as '{rule.Tag}'.");
            }
            RegisterTag(rule.Tag, foundId.Value);
        }

        // 4. Spawn mission-specific initial placements in deterministic JSON order.
        for (int i = 0; i < Definition.InitialPlacements.Count; i++)
        {
            var p = Definition.InitialPlacements[i];
            if (p.IsBuilding)
            {
                var building = world.SpawnBuildingDirect(p.PlayerId, p.DefId, p.Tile, p.SpawnAttachedUnit);
                if (p.Tag is not null)
                {
                    RegisterTag(p.Tag, building.Id);
                }
            }
            else
            {
                world.SpawnUnitDirect(p.PlayerId, p.DefId, p.Tile);
            }
        }

        // 5. Record all starting buildings as already seen so building_built goals require newly constructed buildings
        //    (unless RequireAlive is true, which checks current alive buildings).
        for (int i = 0; i < world.Buildings.Count; i++)
        {
            _seenBuildingIds.Add(world.Buildings[i].Id);
        }
    }

    internal void Step(SimWorld world, int effectiveTick)
    {
        ObserveEntities(world);

        if (world.Match.Phase == MatchPhase.Ended)
        {
            return;
        }

        // 1. Evaluate triggers in deterministic declaration order.
        for (int i = 0; i < Definition.Triggers.Count; i++)
        {
            if (_firedTriggers[i]) continue;
            var trigger = Definition.Triggers[i];
            if (!EvaluateCondition(world, trigger.Condition, effectiveTick)) continue;

            _firedTriggers[i] = true;
            ExecuteTriggerActions(world, trigger);
        }

        // 2. Evaluate goals (fail conditions first, then win conditions).
        bool anyFailed = false;
        bool allWinsCompleted = true;

        for (int i = 0; i < Definition.Goals.Count; i++)
        {
            var goal = Definition.Goals[i];
            bool met = EvaluateCondition(world, goal.Condition, effectiveTick);

            if (goal.Role == MissionGoalRole.Fail)
            {
                if (met)
                {
                    _goalStatuses[i] = MissionGoalStatus.Failed;
                    anyFailed = true;
                }
                else
                {
                    _goalStatuses[i] = MissionGoalStatus.Pending;
                }
            }
            else
            {
                if (met)
                {
                    _goalStatuses[i] = MissionGoalStatus.Completed;
                }
                else
                {
                    _goalStatuses[i] = MissionGoalStatus.Pending;
                    allWinsCompleted = false;
                }
            }
        }

        if (anyFailed)
        {
            world.SetMatchEnded(EnemyPlayerId, effectiveTick);
        }
        else if (allWinsCompleted)
        {
            // Mark surviving fail goals as completed when victory is achieved.
            for (int i = 0; i < Definition.Goals.Count; i++)
            {
                if (Definition.Goals[i].Role == MissionGoalRole.Fail && _goalStatuses[i] == MissionGoalStatus.Pending)
                {
                    _goalStatuses[i] = MissionGoalStatus.Completed;
                }
            }
            world.SetMatchEnded(HumanPlayerId, effectiveTick);
        }
    }

    public bool IsTriggerFired(string triggerId)
    {
        for (int i = 0; i < Definition.Triggers.Count; i++)
        {
            if (string.Equals(Definition.Triggers[i].Id, triggerId, StringComparison.Ordinal))
            {
                return _firedTriggers[i];
            }
        }
        return false;
    }

    public int? GetTaggedBuildingId(string tag) =>
        _taggedBuildingIds.TryGetValue(tag, out int id) ? id : null;

    /// <summary>
    /// Creates a viewer-safe snapshot of mission goals.
    /// Never exposes hidden enemy unit counts, enemy building counts, or coordinates.
    /// </summary>
    public MissionSnapshot CreateSnapshot(SimWorld world, int viewerPlayerId)
    {
        var goals = new List<MissionGoalSnapshot>(Definition.Goals.Count);
        for (int i = 0; i < Definition.Goals.Count; i++)
        {
            var g = Definition.Goals[i];
            var status = _goalStatuses[i];
            int? current = null;
            int? target = null;

            if (g.ShowProgress)
            {
                ComputeViewerSafeProgress(world, viewerPlayerId, g.Condition, out current, out target);
            }

            goals.Add(new MissionGoalSnapshot(g.Id, g.Description, g.Role, status, current, target));
        }

        return new MissionSnapshot(Definition.Id, Definition.Name, Definition.Summary, world.CurrentTick, goals);
    }

    private void ComputeViewerSafeProgress(
        SimWorld world,
        int viewerPlayerId,
        MissionCondition condition,
        out int? current,
        out int? target)
    {
        current = null;
        target = null;

        switch (condition.Kind)
        {
            case MissionConditionKind.TimeReached:
                current = IntMath.Min(world.CurrentTick, condition.AtTick);
                target = condition.AtTick;
                break;

            case MissionConditionKind.BuildingBuilt when condition.PlayerId == viewerPlayerId:
                int built = GetBuildingCount(world, condition.PlayerId, condition.DefId!, condition.RequireAlive);
                current = IntMath.Min(built, condition.Count);
                target = condition.Count;
                break;

            case MissionConditionKind.UnitsLeft when condition.PlayerId == viewerPlayerId:
                int alive = CountAliveUnits(world, condition.PlayerId, condition.DefId, condition.ExcludeHarvesters);
                if (condition.MinCount is { } min)
                {
                    current = IntMath.Min(alive, min);
                    target = min;
                }
                else
                {
                    // For fail-when-zero-units goals, showing the viewer's own alive unit count is safe and helpful.
                    current = alive;
                    target = null;
                }
                break;

            case MissionConditionKind.UnitsInArea when condition.PlayerId == viewerPlayerId:
                int inArea = CountUnitsInArea(world, condition);
                current = IntMath.Min(inArea, condition.Count);
                target = condition.Count;
                break;

            case MissionConditionKind.BuildingsLeft when condition.PlayerId == viewerPlayerId:
                int aliveB = CountAliveBuildings(world, condition.PlayerId, condition.DefId);
                if (condition.MinCount is { } bMin)
                {
                    current = IntMath.Min(aliveB, bMin);
                    target = bMin;
                }
                else
                {
                    current = aliveB;
                    target = null;
                }
                break;

            // BuildingDestroyed, LowPower, and any enemy-owned condition intentionally omit numeric progress
            // so nothing about hidden enemy units/buildings is ever leaked.
        }
    }

    private void ObserveEntities(SimWorld world)
    {
        // Track newly built buildings (never double-counted).
        for (int i = 0; i < world.Buildings.Count; i++)
        {
            var b = world.Buildings[i];
            if (_seenBuildingIds.Add(b.Id))
            {
                IncrementBuiltCount(b.OwnerId, b.DefId);
            }
        }

        // Track destroyed tagged buildings (also handles buildings destroyed on the same tick they spawned).
        for (int i = 0; i < world.LastTickDestructions.Count; i++)
        {
            var d = world.LastTickDestructions[i];
            if (!d.IsBuilding) continue;

            if (_seenBuildingIds.Add(d.EntityId))
            {
                IncrementBuiltCount(d.OwnerId, d.DefId);
            }

            for (int t = 0; t < _orderedTags.Count; t++)
            {
                string tag = _orderedTags[t];
                if (_taggedBuildingIds[tag] == d.EntityId)
                {
                    _destroyedTags.Add(tag);
                }
            }
        }

        // Also mark a tagged building destroyed if it is no longer present in world.Buildings (e.g., sold).
        for (int t = 0; t < _orderedTags.Count; t++)
        {
            string tag = _orderedTags[t];
            if (_destroyedTags.Contains(tag)) continue;
            int id = _taggedBuildingIds[tag];
            var b = world.GetBuilding(id);
            if (b is null || b.IsDestroyed)
            {
                _destroyedTags.Add(tag);
            }
        }

        // Track consecutive low-power ticks deterministically for any player referenced by a LowPower condition.
        for (int i = 0; i < Definition.Goals.Count; i++)
        {
            var c = Definition.Goals[i].Condition;
            if (c.Kind == MissionConditionKind.LowPower)
            {
                EnsureLowPowerTracked(c.PlayerId);
            }
        }
        for (int i = 0; i < Definition.Triggers.Count; i++)
        {
            var c = Definition.Triggers[i].Condition;
            if (c.Kind == MissionConditionKind.LowPower)
            {
                EnsureLowPowerTracked(c.PlayerId);
            }
        }
        for (int i = 0; i < _orderedLowPowerPlayers.Count; i++)
        {
            int pid = _orderedLowPowerPlayers[i];
            if (world.TryGetPlayer(pid, out var p) && p is not null && p.IsLowPower)
            {
                _lowPowerTicksByPlayer[pid] = _lowPowerTicksByPlayer[pid] + 1;
            }
            else
            {
                _lowPowerTicksByPlayer[pid] = 0;
            }
        }
    }

    private bool EvaluateCondition(SimWorld world, MissionCondition c, int effectiveTick) => c.Kind switch
    {
        MissionConditionKind.TimeReached => effectiveTick >= c.AtTick,
        MissionConditionKind.BuildingBuilt => GetBuildingCount(world, c.PlayerId, c.DefId!, c.RequireAlive) >= c.Count,
        MissionConditionKind.UnitsLeft => EvaluateUnitsLeft(world, c),
        MissionConditionKind.BuildingDestroyed => c.BuildingTag is not null && _destroyedTags.Contains(c.BuildingTag),
        MissionConditionKind.UnitsInArea => CountUnitsInArea(world, c) >= c.Count,
        MissionConditionKind.LowPower => _lowPowerTicksByPlayer.TryGetValue(c.PlayerId, out int lp) && lp >= c.MinDurationTicks,
        MissionConditionKind.BuildingsLeft => EvaluateBuildingsLeft(world, c),
        _ => false
    };

    private static bool EvaluateUnitsLeft(SimWorld world, MissionCondition c)
    {
        int count = CountAliveUnits(world, c.PlayerId, c.DefId, c.ExcludeHarvesters);
        if (c.MinCount is { } min && count < min) return false;
        if (c.MaxCount is { } max && count > max) return false;
        return true;
    }

    private static bool EvaluateBuildingsLeft(SimWorld world, MissionCondition c)
    {
        int count = CountAliveBuildings(world, c.PlayerId, c.DefId);
        if (c.MinCount is { } min && count < min) return false;
        if (c.MaxCount is { } max && count > max) return false;
        return true;
    }

    private static int CountUnitsInArea(SimWorld world, MissionCondition c)
    {
        if (c.AreaMin is not { } min || c.AreaMax is not { } max) return 0;
        int milliPerTile = world.Rules.Sim.MilliPerTile;
        int count = 0;
        for (int i = 0; i < world.Units.Count; i++)
        {
            var u = world.Units[i];
            if (u.IsDestroyed || u.OwnerId != c.PlayerId) continue;
            if (c.ExcludeHarvesters && u.Harvester is not null) continue;
            if (c.DefId is not null && !string.Equals(u.DefId, c.DefId, StringComparison.Ordinal)) continue;
            Int2 tile = u.Pos.ToTile(milliPerTile);
            if (tile.X >= min.X && tile.X <= max.X && tile.Y >= min.Y && tile.Y <= max.Y)
            {
                count++;
            }
        }
        return count;
    }

    private static int CountAliveBuildings(SimWorld world, int playerId, string? defId)
    {
        int count = 0;
        for (int i = 0; i < world.Buildings.Count; i++)
        {
            var b = world.Buildings[i];
            if (b.IsDestroyed || b.OwnerId != playerId) continue;
            if (defId is not null && !string.Equals(b.DefId, defId, StringComparison.Ordinal)) continue;
            count++;
        }
        return count;
    }

    private int GetBuildingCount(SimWorld world, int playerId, string defId, bool requireAlive)
    {
        if (requireAlive)
        {
            return CountAliveBuildings(world, playerId, defId);
        }

        return _builtBuildingCounts.TryGetValue((playerId, defId), out int built) ? built : 0;
    }

    private static int CountAliveUnits(SimWorld world, int playerId, string? defId, bool excludeHarvesters)
    {
        int count = 0;
        for (int i = 0; i < world.Units.Count; i++)
        {
            var u = world.Units[i];
            if (u.IsDestroyed || u.OwnerId != playerId) continue;
            if (excludeHarvesters && u.Harvester is not null) continue;
            if (defId is not null && !string.Equals(u.DefId, defId, StringComparison.Ordinal)) continue;
            count++;
        }
        return count;
    }

    private void ExecuteTriggerActions(SimWorld world, MissionTriggerDefinition trigger)
    {
        for (int a = 0; a < trigger.Actions.Count; a++)
        {
            var action = trigger.Actions[a];
            if (action.Kind == MissionActionKind.GrantCredits)
            {
                var player = world.GetPlayer(action.PlayerId);
                world.SetPlayerCredits(action.PlayerId, player.Credits + action.CreditsAmount);
            }
            else if (action.Kind == MissionActionKind.SpawnWave && action.Units is not null && action.SpawnTile is { } spawnTile)
            {
                var spawnedIds = new List<int>();
                for (int u = 0; u < action.Units.Count; u++)
                {
                    var entry = action.Units[u];
                    for (int c = 0; c < entry.Count; c++)
                    {
                        var unit = world.SpawnUnitDirect(action.PlayerId, entry.DefId, spawnTile);
                        spawnedIds.Add(unit.Id);
                    }
                }

                if (spawnedIds.Count > 0 && action.AttackMoveTile is { } targetTile)
                {
                    world.EnqueueCommand(new AttackMoveCommand(action.PlayerId, spawnedIds.ToArray(), targetTile));
                }
            }
        }
    }

    private void RegisterTag(string tag, int buildingId)
    {
        _taggedBuildingIds[tag] = buildingId;
        _orderedTags.Add(tag);
        _orderedTags.Sort(StringComparer.Ordinal);
    }

    private void EnsureLowPowerTracked(int playerId)
    {
        if (!_lowPowerTicksByPlayer.ContainsKey(playerId))
        {
            _lowPowerTicksByPlayer[playerId] = 0;
            _orderedLowPowerPlayers.Add(playerId);
            _orderedLowPowerPlayers.Sort();
        }
    }

    private void IncrementBuiltCount(int playerId, string defId)
    {
        var key = (playerId, defId);
        if (_builtBuildingCounts.TryGetValue(key, out int cur))
        {
            _builtBuildingCounts[key] = cur + 1;
        }
        else
        {
            _builtBuildingCounts[key] = 1;
            _orderedBuiltKeys.Add(key);
            _orderedBuiltKeys.Sort((a, b) =>
            {
                int cmp = a.PlayerId.CompareTo(b.PlayerId);
                return cmp != 0 ? cmp : string.CompareOrdinal(a.DefId, b.DefId);
            });
        }
    }

    internal ulong MixIntoHash(ulong hash, ulong prime)
    {
        static ulong MixInt(ulong h, ulong p, int v)
        {
            uint u = unchecked((uint)v);
            for (int i = 0; i < 4; i++)
            {
                h ^= (byte)(u >> (i * 8));
                h *= p;
            }
            return h;
        }

        static ulong MixString(ulong h, ulong p, string s)
        {
            h = MixInt(h, p, s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                h = MixInt(h, p, s[i]);
            }
            return h;
        }

        hash = MixString(hash, prime, Definition.Id);

        hash = MixInt(hash, prime, _firedTriggers.Length);
        for (int i = 0; i < _firedTriggers.Length; i++)
        {
            hash = MixInt(hash, prime, _firedTriggers[i] ? 1 : 0);
        }

        hash = MixInt(hash, prime, _goalStatuses.Length);
        for (int i = 0; i < _goalStatuses.Length; i++)
        {
            hash = MixInt(hash, prime, (int)_goalStatuses[i]);
        }

        hash = MixInt(hash, prime, _orderedTags.Count);
        for (int i = 0; i < _orderedTags.Count; i++)
        {
            string tag = _orderedTags[i];
            hash = MixString(hash, prime, tag);
            hash = MixInt(hash, prime, _taggedBuildingIds[tag]);
            hash = MixInt(hash, prime, _destroyedTags.Contains(tag) ? 1 : 0);
        }

        hash = MixInt(hash, prime, _orderedBuiltKeys.Count);
        for (int i = 0; i < _orderedBuiltKeys.Count; i++)
        {
            var key = _orderedBuiltKeys[i];
            hash = MixInt(hash, prime, key.PlayerId);
            hash = MixString(hash, prime, key.DefId);
            hash = MixInt(hash, prime, _builtBuildingCounts[key]);
        }

        hash = MixInt(hash, prime, _orderedLowPowerPlayers.Count);
        for (int i = 0; i < _orderedLowPowerPlayers.Count; i++)
        {
            int pid = _orderedLowPowerPlayers[i];
            hash = MixInt(hash, prime, pid);
            hash = MixInt(hash, prime, _lowPowerTicksByPlayer[pid]);
        }

        return hash;
    }
}
