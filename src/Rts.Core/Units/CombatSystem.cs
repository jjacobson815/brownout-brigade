using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;

namespace Rts.Core.Units;

public sealed record AttackEventSnapshot(
    int AttackerId,
    int AttackerOwnerId,
    MilliPos FromPos,
    MilliPos ToPos,
    int Damage);

/// <summary>
/// Handles combat unit target acquisition, chasing, firing, and reload cooldowns.
/// </summary>
public static class CombatSystem
{
    /// <summary>
    /// Sends units toward a tile, spreading their destinations. With <paramref name="attackMove"/>, combat units stop to
    /// fight along the way; units without weapons just move.
    /// </summary>
    public static void IssueMoveOrder(
        int playerId,
        IReadOnlyList<int> unitIds,
        Int2 targetTile,
        bool attackMove,
        IReadOnlyList<UnitEntity> units,
        GridMap map,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        var ownedUnits = CollectOwnedUnits(playerId, unitIds, units);
        if (ownedUnits.Count == 0) return;

        Int2 baseGoal = map.FindNearestPassableTile(targetTile) ?? targetTile;

        // Multi-unit orders share a single cached flow field for scalable chokepoint navigation.
        if (ownedUnits.Count > 1)
        {
            bool goalPassable = map.IsPassable(baseGoal);
            for (int i = 0; i < ownedUnits.Count; i++)
            {
                var unit = ownedUnits[i];
                unit.Combat?.ClearOrders();

                if (unit.Harvester is { } h)
                {
                    h.IsHalted = false;
                    if (map.GetOre(baseGoal) > 0)
                    {
                        h.TargetOreTile = baseGoal;
                        h.State = HarvesterFsmState.MovingToOre;
                    }
                    else
                    {
                        h.TargetOreTile = null;
                        h.State = HarvesterFsmState.Idle;
                    }
                }

                if (!goalPassable)
                {
                    unit.ClearPath();
                    continue;
                }

                unit.SetFlowGoal(baseGoal);
                if (attackMove && unit.Combat is not null)
                {
                    unit.Combat.AttackMoveGoal = baseGoal;
                    unit.Combat.AttackMoveUseFlowField = true;
                }
            }
            return;
        }

        // Single-unit orders retain exact A* pathing (harvesters, micro-moves, tight docking).
        var singleUnit = ownedUnits[0];
        singleUnit.Combat?.ClearOrders();

        if (singleUnit.Harvester is { } sh)
        {
            sh.IsHalted = false;
            if (map.GetOre(baseGoal) > 0)
            {
                sh.TargetOreTile = baseGoal;
                sh.State = HarvesterFsmState.MovingToOre;
            }
            else
            {
                sh.TargetOreTile = null;
                sh.State = HarvesterFsmState.Idle;
            }
        }

        UnitMover.AssignPath(singleUnit, baseGoal, map, pathfinder, milliPerTile, scratchWaypoints);

        if (attackMove && singleUnit.Combat is not null && singleUnit.HasPath)
        {
            singleUnit.Combat.AttackMoveGoal = baseGoal;
        }
    }

    public static void IssueStopCommand(StopCommand cmd, IReadOnlyList<UnitEntity> units)
    {
        foreach (var unit in CollectOwnedUnits(cmd.PlayerId, cmd.UnitIds, units))
        {
            unit.ClearPath();
            unit.Combat?.ClearOrders();

            if (unit.Harvester is { } h)
            {
                h.State = HarvesterFsmState.Idle;
                h.TargetOreTile = null;
                h.TargetRefineryId = null;
                h.UnloadTicksRemaining = 0;
                h.IsHalted = true;
            }
        }
    }

    /// <summary>
    /// Sends a freshly produced unit to its producer's rally point, picking a nearby tile no other unit holds or is bound for.
    /// </summary>
    public static void SendToRallyPoint(
        UnitEntity unit,
        Int2 rallyPoint,
        IReadOnlyList<UnitEntity> units,
        GridMap map,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        if (map.FindNearestPassableTile(rallyPoint) is not { } baseGoal)
        {
            return;
        }

        var taken = new HashSet<Int2>();
        for (int i = 0; i < units.Count; i++)
        {
            var other = units[i];
            if (!other.IsDestroyed && other.Id != unit.Id)
            {
                taken.Add(other.PathGoalTile ?? other.Pos.ToTile(milliPerTile));
            }
        }

        Int2 goal = PickSpreadGoalTile(baseGoal, 0, map, taken);
        UnitMover.AssignPath(unit, goal, map, pathfinder, milliPerTile, scratchWaypoints);
    }

    private static List<UnitEntity> CollectOwnedUnits(
        int playerId,
        IReadOnlyList<int> unitIds,
        IReadOnlyList<UnitEntity> units)
    {
        var wanted = new HashSet<int>(unitIds);
        var owned = new List<UnitEntity>(wanted.Count);
        for (int i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (!unit.IsDestroyed && unit.OwnerId == playerId && wanted.Contains(unit.Id))
            {
                owned.Add(unit);
            }
        }

        owned.Sort((a, b) => a.Id.CompareTo(b.Id));
        return owned;
    }

    public static void IssueAttackCommand(
        AttackTargetCommand cmd,
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings)
    {
        ResolveTarget(cmd.PlayerId, cmd.TargetEntityId, units, buildings, out var targetUnit, out var targetBuilding);
        string? armorType = targetUnit?.Def.ArmorType ?? targetBuilding?.Def.ArmorType;
        if (armorType is null)
        {
            return;
        }

        foreach (var unit in CollectOwnedUnits(cmd.PlayerId, cmd.UnitIds, units))
        {
            // Ignore the order for units whose weapon cannot hurt this target at all.
            if (unit.Combat is null || unit.Def.DamageAgainst(armorType) == 0)
            {
                continue;
            }

            unit.Combat.ClearOrders();
            unit.Combat.TargetEntityId = cmd.TargetEntityId;
        }
    }

    public static void StepCombat(
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        GridMap map,
        AStarPathfinder pathfinder,
        RulesDatabase rules,
        List<Int2> scratchWaypoints,
        List<AttackEventSnapshot> tickAttacks,
        SpatialHash? spatialHash = null,
        List<UnitEntity>? scratchNeighbors = null)
    {
        int milliPerTile = rules.Sim.MilliPerTile;

        for (int i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.IsDestroyed || unit.Combat is not { } combat)
            {
                continue;
            }

            if (combat.ReloadCooldownTicks > 0)
            {
                combat.ReloadCooldownTicks--;
            }

            UnitEntity? targetUnit = null;
            BuildingEntity? targetBuilding = null;

            if (combat.TargetEntityId is { } targetId)
            {
                ResolveTarget(unit.OwnerId, targetId, units, buildings, out targetUnit, out targetBuilding);
                if (targetUnit is null && targetBuilding is null)
                {
                    combat.TargetEntityId = null;
                }
            }

            bool hasExplicitTarget = targetUnit is not null || targetBuilding is not null;
            if (!hasExplicitTarget)
            {
                targetUnit = AcquireNearestEnemyUnit(unit, units, spatialHash, scratchNeighbors);

                // Buildings are only worth engaging when idle or attack-moving, not during a plain move.
                if (targetUnit is null && (combat.AttackMoveGoal is not null || !unit.HasPath))
                {
                    targetBuilding = AcquireEnemyBuilding(unit, buildings, milliPerTile);
                }
            }

            if (targetUnit is null && targetBuilding is null)
            {
                ContinueAttackMove(unit, combat, map, pathfinder, milliPerTile, scratchWaypoints);
                continue;
            }

            if (combat.AttackMoveGoal is not null && unit.HasPath)
            {
                unit.ClearPath();
                combat.IsAttackMovePaused = true;
            }

            MilliPos targetPos = targetUnit is not null
                ? targetUnit.Pos
                : targetBuilding!.NearestPointMilli(unit.Pos, milliPerTile);

            long distSq = unit.Pos.DistanceSquared(targetPos);
            long rangeSq = (long)unit.Def.AttackRangeMilli * unit.Def.AttackRangeMilli;

            if (distSq <= rangeSq)
            {
                if (hasExplicitTarget && unit.HasPath)
                {
                    unit.ClearPath();
                }

                if (combat.ReloadCooldownTicks == 0)
                {
                    int damage;
                    if (targetUnit is not null)
                    {
                        damage = unit.Def.DamageAgainst(targetUnit.Def.ArmorType);
                        targetUnit.Hp = IntMath.Max(0, targetUnit.Hp - damage);
                    }
                    else
                    {
                        damage = unit.Def.DamageAgainst(targetBuilding!.Def.ArmorType);
                        targetBuilding.Hp = IntMath.Max(0, targetBuilding.Hp - damage);
                    }

                    combat.ReloadCooldownTicks = unit.Def.ReloadTicks;
                    tickAttacks.Add(new AttackEventSnapshot(
                        unit.Id,
                        unit.OwnerId,
                        unit.Pos,
                        targetPos,
                        damage));
                }
            }
            else if (hasExplicitTarget)
            {
                Int2 goalTile;
                bool allowAdjacent;
                if (targetUnit is not null)
                {
                    goalTile = targetUnit.Pos.ToTile(milliPerTile);
                    allowAdjacent = false;
                }
                else
                {
                    goalTile = FindClosestFootprintTile(targetBuilding!, unit.Pos, milliPerTile);
                    allowAdjacent = true;
                }

                if (!unit.HasPath || unit.PathGoalTile != goalTile || unit.PathAdjacentToBlockedGoal != allowAdjacent)
                {
                    UnitMover.AssignPath(unit, goalTile, map, pathfinder, milliPerTile, scratchWaypoints, allowAdjacent);
                }
            }
        }
    }

    /// <summary>
    /// With nothing left to shoot, resumes a paused attack-move, or ends it once the mover has finished the path.
    /// </summary>
    private static void ContinueAttackMove(
        UnitEntity unit,
        CombatState combat,
        GridMap map,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        if (combat.AttackMoveGoal is not { } goal || unit.HasPath)
        {
            return;
        }

        if (combat.IsAttackMovePaused)
        {
            combat.IsAttackMovePaused = false;
            Int2 reachableGoal = map.FindNearestPassableTile(goal) ?? goal;
            if (combat.AttackMoveUseFlowField)
            {
                if (map.IsPassable(reachableGoal))
                {
                    unit.SetFlowGoal(reachableGoal);
                    return;
                }
            }
            else if (UnitMover.AssignPath(unit, reachableGoal, map, pathfinder, milliPerTile, scratchWaypoints) && unit.HasPath)
            {
                return;
            }
        }

        combat.AttackMoveGoal = null;
        combat.AttackMoveUseFlowField = false;
    }

    private static void ResolveTarget(
        int attackerOwnerId,
        int targetEntityId,
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        out UnitEntity? targetUnit,
        out BuildingEntity? targetBuilding)
    {
        targetUnit = null;
        targetBuilding = null;

        for (int i = 0; i < units.Count; i++)
        {
            var u = units[i];
            if (!u.IsDestroyed && u.Id == targetEntityId && u.OwnerId != attackerOwnerId)
            {
                targetUnit = u;
                return;
            }
        }

        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (!b.IsDestroyed && b.Id == targetEntityId && b.OwnerId != attackerOwnerId)
            {
                targetBuilding = b;
                return;
            }
        }
    }

    private static UnitEntity? AcquireNearestEnemyUnit(
        UnitEntity attacker,
        IReadOnlyList<UnitEntity> units,
        SpatialHash? spatialHash,
        List<UnitEntity>? scratchNeighbors)
    {
        IReadOnlyList<UnitEntity> candidates;
        if (spatialHash is not null && scratchNeighbors is not null)
        {
            spatialHash.QueryCircle(attacker.Pos, attacker.Def.AttackRangeMilli, scratchNeighbors);
            candidates = scratchNeighbors;
        }
        else
        {
            candidates = units;
        }

        long rangeSq = (long)attacker.Def.AttackRangeMilli * attacker.Def.AttackRangeMilli;
        UnitEntity? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (candidate.IsDestroyed ||
                candidate.OwnerId == attacker.OwnerId ||
                attacker.Def.DamageAgainst(candidate.Def.ArmorType) == 0)
            {
                continue;
            }

            long distSq = attacker.Pos.DistanceSquared(candidate.Pos);
            if (distSq <= rangeSq && (distSq < bestDistSq || (distSq == bestDistSq && best is not null && candidate.Id < best.Id)))
            {
                bestDistSq = distSq;
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>
    /// Nearest enemy building in range, preferring armed buildings over everything else.
    /// </summary>
    private static BuildingEntity? AcquireEnemyBuilding(
        UnitEntity attacker,
        IReadOnlyList<BuildingEntity> buildings,
        int milliPerTile)
    {
        long rangeSq = (long)attacker.Def.AttackRangeMilli * attacker.Def.AttackRangeMilli;
        BuildingEntity? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < buildings.Count; i++)
        {
            var candidate = buildings[i];
            if (candidate.IsDestroyed ||
                candidate.OwnerId == attacker.OwnerId ||
                attacker.Def.DamageAgainst(candidate.Def.ArmorType) == 0)
            {
                continue;
            }

            long distSq = attacker.Pos.DistanceSquared(candidate.NearestPointMilli(attacker.Pos, milliPerTile));
            if (distSq > rangeSq)
            {
                continue;
            }

            bool better = best is null ||
                          (candidate.Def.IsArmed != best.Def.IsArmed
                              ? candidate.Def.IsArmed
                              : distSq < bestDistSq || (distSq == bestDistSq && candidate.Id < best.Id));
            if (better)
            {
                bestDistSq = distSq;
                best = candidate;
            }
        }

        return best;
    }

    private static Int2 FindClosestFootprintTile(BuildingEntity building, MilliPos from, int milliPerTile)
    {
        Int2 best = building.OriginTile;
        long bestDistSq = long.MaxValue;

        for (int dy = 0; dy < building.Def.Footprint.Y; dy++)
        {
            for (int dx = 0; dx < building.Def.Footprint.X; dx++)
            {
                var tile = new Int2(building.OriginTile.X + dx, building.OriginTile.Y + dy);
                long distSq = from.DistanceSquared(MilliPos.FromTileCenter(tile, milliPerTile));
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    best = tile;
                }
            }
        }

        return best;
    }

    private static Int2 PickSpreadGoalTile(Int2 baseGoal, int index, GridMap map, HashSet<Int2> taken)
    {
        if (index == 0 && map.IsPassable(baseGoal) && !taken.Contains(baseGoal))
        {
            return baseGoal;
        }

        for (int r = 0; r <= 6; r++)
        {
            for (int dy = -r; dy <= r; dy++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    var candidate = new Int2(baseGoal.X + dx, baseGoal.Y + dy);
                    if (map.IsPassable(candidate) && !taken.Contains(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        return baseGoal;
    }
}
