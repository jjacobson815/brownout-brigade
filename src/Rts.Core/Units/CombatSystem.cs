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
    public static void IssueMoveCommand(
        MoveUnitsCommand cmd,
        IReadOnlyList<UnitEntity> units,
        GridMap map,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        var ownedUnits = new List<UnitEntity>(cmd.UnitIds.Count);
        var seen = new HashSet<int>();

        for (int i = 0; i < cmd.UnitIds.Count; i++)
        {
            int uid = cmd.UnitIds[i];
            if (!seen.Add(uid)) continue;

            for (int u = 0; u < units.Count; u++)
            {
                var unit = units[u];
                if (!unit.IsDestroyed && unit.Id == uid && unit.OwnerId == cmd.PlayerId)
                {
                    ownedUnits.Add(unit);
                    break;
                }
            }
        }

        ownedUnits.Sort((a, b) => a.Id.CompareTo(b.Id));
        if (ownedUnits.Count == 0) return;

        Int2 baseGoal = map.IsPassable(cmd.TargetTile)
            ? cmd.TargetTile
            : (map.FindNearestPassableTile(cmd.TargetTile) ?? cmd.TargetTile);

        var assignedGoals = new HashSet<Int2>();

        for (int i = 0; i < ownedUnits.Count; i++)
        {
            var unit = ownedUnits[i];
            if (unit.Combat is not null)
            {
                unit.Combat.TargetEntityId = null;
            }

            Int2 goal = PickSpreadGoalTile(baseGoal, i, map, assignedGoals);
            assignedGoals.Add(goal);

            if (unit.Harvester is { } h)
            {
                if (map.GetOre(goal) > 0)
                {
                    h.TargetOreTile = goal;
                    h.State = HarvesterFsmState.MovingToOre;
                }
                else
                {
                    h.TargetOreTile = null;
                    h.State = HarvesterFsmState.Idle;
                }
            }

            UnitMover.AssignPath(unit, goal, map, pathfinder, milliPerTile, scratchWaypoints);
        }
    }

    public static void IssueAttackCommand(
        AttackTargetCommand cmd,
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings)
    {
        int targetOwnerId = -1;
        bool targetExists = false;

        for (int i = 0; i < units.Count; i++)
        {
            var u = units[i];
            if (!u.IsDestroyed && u.Id == cmd.TargetEntityId)
            {
                targetOwnerId = u.OwnerId;
                targetExists = true;
                break;
            }
        }

        if (!targetExists)
        {
            for (int i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                if (!b.IsDestroyed && b.Id == cmd.TargetEntityId)
                {
                    targetOwnerId = b.OwnerId;
                    targetExists = true;
                    break;
                }
            }
        }

        if (!targetExists || targetOwnerId == cmd.PlayerId)
        {
            return;
        }

        var seen = new HashSet<int>();
        for (int i = 0; i < cmd.UnitIds.Count; i++)
        {
            int uid = cmd.UnitIds[i];
            if (!seen.Add(uid)) continue;

            for (int u = 0; u < units.Count; u++)
            {
                var unit = units[u];
                if (!unit.IsDestroyed && unit.Id == uid && unit.OwnerId == cmd.PlayerId && unit.Combat is not null)
                {
                    unit.Combat.TargetEntityId = cmd.TargetEntityId;
                    break;
                }
            }
        }
    }

    public static void StepCombat(
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        GridMap map,
        AStarPathfinder pathfinder,
        RulesDatabase rules,
        List<Int2> scratchWaypoints,
        List<AttackEventSnapshot> tickAttacks)
    {
        int milliPerTile = rules.Sim.MilliPerTile;

        for (int i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.IsDestroyed || unit.Combat is not { } combat || unit.Def.AttackDamage <= 0)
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
                targetUnit = AcquireNearestEnemyUnit(unit, units);
            }

            if (targetUnit is null && targetBuilding is null)
            {
                continue;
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
                    if (targetUnit is not null)
                    {
                        targetUnit.Hp = IntMath.Max(0, targetUnit.Hp - unit.Def.AttackDamage);
                    }
                    else if (targetBuilding is not null)
                    {
                        targetBuilding.Hp = IntMath.Max(0, targetBuilding.Hp - unit.Def.AttackDamage);
                    }

                    combat.ReloadCooldownTicks = unit.Def.ReloadTicks;
                    tickAttacks.Add(new AttackEventSnapshot(
                        unit.Id,
                        unit.OwnerId,
                        unit.Pos,
                        targetPos,
                        unit.Def.AttackDamage));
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

    private static UnitEntity? AcquireNearestEnemyUnit(UnitEntity attacker, IReadOnlyList<UnitEntity> units)
    {
        long rangeSq = (long)attacker.Def.AttackRangeMilli * attacker.Def.AttackRangeMilli;
        UnitEntity? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < units.Count; i++)
        {
            var candidate = units[i];
            if (candidate.IsDestroyed || candidate.OwnerId == attacker.OwnerId)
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
