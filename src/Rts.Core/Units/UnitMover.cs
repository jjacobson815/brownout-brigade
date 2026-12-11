using Rts.Core.Math;
using Rts.Core.World;

namespace Rts.Core.Units;

/// <summary>
/// Pure integer path follower reusable across harvesters and combat units.
/// </summary>
public static class UnitMover
{
    public static bool AssignPath(
        UnitEntity unit,
        Int2 goalTile,
        GridMap map,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints,
        bool allowAdjacentToBlockedGoal = false)
    {
        Int2 startTile = unit.Pos.ToTile(milliPerTile);
        if (!pathfinder.TryFindPath(map, startTile, goalTile, scratchWaypoints, allowAdjacentToBlockedGoal))
        {
            unit.ClearPath();
            return false;
        }

        unit.SetPath(scratchWaypoints, goalTile, allowAdjacentToBlockedGoal);
        return true;
    }

    public static void StepUnit(
        UnitEntity unit,
        GridMap map,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints,
        IReadOnlyList<UnitEntity>? allUnits = null)
    {
        if (unit.IsDestroyed || !unit.HasPath || unit.Def.SpeedMilliPerTick <= 0)
        {
            return;
        }

        int remaining = unit.Def.SpeedMilliPerTick;

        while (remaining > 0 && unit.HasPath)
        {
            Int2 nextTile = unit.Waypoints[unit.WaypointIndex];
            Int2 curTile = unit.Pos.ToTile(milliPerTile);

            if (!IsStepValid(curTile, nextTile, map))
            {
                if (unit.PathGoalTile is { } goal &&
                    pathfinder.TryFindPath(map, curTile, goal, scratchWaypoints, unit.PathAdjacentToBlockedGoal) &&
                    scratchWaypoints.Count > 0)
                {
                    unit.SetPath(scratchWaypoints, goal, unit.PathAdjacentToBlockedGoal);
                    nextTile = unit.Waypoints[0];
                }
                else
                {
                    unit.ClearPath();
                    break;
                }
            }

            MilliPos targetPos = MilliPos.FromTileCenter(nextTile, milliPerTile);
            int dist = unit.Pos.Distance(targetPos);

            if (allUnits is not null &&
                unit.WaypointIndex == unit.Waypoints.Count - 1 &&
                IsFinalWaypointBlockedByUnit(unit, targetPos, allUnits))
            {
                unit.ClearPath();
                break;
            }

            if (dist <= remaining)
            {
                unit.Pos = targetPos;
                remaining -= dist;
                unit.WaypointIndex++;
            }
            else
            {
                long dx = targetPos.X - unit.Pos.X;
                long dy = targetPos.Y - unit.Pos.Y;
                int stepX = (int)((dx * remaining) / dist);
                int stepY = (int)((dy * remaining) / dist);

                if (stepX == 0 && dx != 0) stepX = dx > 0 ? 1 : -1;
                if (stepY == 0 && dy != 0) stepY = dy > 0 ? 1 : -1;

                unit.Pos = new MilliPos(unit.Pos.X + stepX, unit.Pos.Y + stepY);
                remaining = 0;
            }
        }

        if (!unit.HasPath)
        {
            unit.ClearPath();
        }
    }

    /// <summary>
    /// Deterministically separates overlapping units using integer circle-circle collision resolution.
    /// </summary>
    public static void ResolveCollisions(IReadOnlyList<UnitEntity> units, GridMap map, int milliPerTile)
    {
        const int iterations = 2;

        for (int iter = 0; iter < iterations; iter++)
        {
            for (int i = 0; i < units.Count; i++)
            {
                var a = units[i];
                if (a.IsDestroyed || a.Def.RadiusMilli <= 0)
                {
                    continue;
                }

                for (int j = i + 1; j < units.Count; j++)
                {
                    var b = units[j];
                    if (b.IsDestroyed || b.Def.RadiusMilli <= 0)
                    {
                        continue;
                    }

                    long dx = b.Pos.X - a.Pos.X;
                    long dy = b.Pos.Y - a.Pos.Y;
                    long minDist = a.Def.RadiusMilli + b.Def.RadiusMilli;
                    long distSq = dx * dx + dy * dy;

                    if (distSq >= minDist * minDist)
                    {
                        continue;
                    }

                    int pushAX;
                    int pushAY;
                    int pushBX;
                    int pushBY;

                    if (distSq == 0)
                    {
                        int dir = (a.Id + b.Id) & 3;
                        int dirX = dir == 0 ? 1 : (dir == 2 ? -1 : 0);
                        int dirY = dir == 1 ? 1 : (dir == 3 ? -1 : 0);
                        int half = (int)((minDist + 1) / 2);
                        pushAX = -dirX * half;
                        pushAY = -dirY * half;
                        pushBX = dirX * half;
                        pushBY = dirY * half;
                    }
                    else
                    {
                        int dist = IntMath.ISqrt(distSq);
                        int overlap = (int)(minDist - dist);
                        if (overlap <= 0)
                        {
                            continue;
                        }

                        int halfA = overlap / 2;
                        int halfB = overlap - halfA;

                        pushAX = -(int)((dx * halfA) / dist);
                        pushAY = -(int)((dy * halfA) / dist);
                        pushBX = (int)((dx * halfB) / dist);
                        pushBY = (int)((dy * halfB) / dist);

                        if (pushAX == 0 && pushAY == 0 && pushBX == 0 && pushBY == 0)
                        {
                            if (IntMath.Abs(dx) >= IntMath.Abs(dy))
                            {
                                pushBX = dx >= 0 ? 1 : -1;
                            }
                            else
                            {
                                pushBY = dy >= 0 ? 1 : -1;
                            }
                        }
                    }

                    var candidateA = new MilliPos(a.Pos.X + pushAX, a.Pos.Y + pushAY);
                    var candidateB = new MilliPos(b.Pos.X + pushBX, b.Pos.Y + pushBY);
                    bool canMoveA = map.IsPassable(candidateA.ToTile(milliPerTile));
                    bool canMoveB = map.IsPassable(candidateB.ToTile(milliPerTile));

                    if (canMoveA && canMoveB)
                    {
                        a.Pos = candidateA;
                        b.Pos = candidateB;
                    }
                    else if (canMoveA)
                    {
                        var fullA = new MilliPos(a.Pos.X + pushAX - pushBX, a.Pos.Y + pushAY - pushBY);
                        a.Pos = map.IsPassable(fullA.ToTile(milliPerTile)) ? fullA : candidateA;
                    }
                    else if (canMoveB)
                    {
                        var fullB = new MilliPos(b.Pos.X + pushBX - pushAX, b.Pos.Y + pushBY - pushAY);
                        b.Pos = map.IsPassable(fullB.ToTile(milliPerTile)) ? fullB : candidateB;
                    }
                }
            }
        }
    }

    private static bool IsFinalWaypointBlockedByUnit(
        UnitEntity unit,
        MilliPos targetPos,
        IReadOnlyList<UnitEntity> allUnits)
    {
        int unitDistToGoal = unit.Pos.Distance(targetPos);

        for (int i = 0; i < allUnits.Count; i++)
        {
            var other = allUnits[i];
            if (other.IsDestroyed || other.Id == unit.Id)
            {
                continue;
            }

            int minDist = unit.Def.RadiusMilli + other.Def.RadiusMilli;
            int otherDistToGoal = other.Pos.Distance(targetPos);
            bool otherHasPriority = !other.HasPath ||
                                    otherDistToGoal < unitDistToGoal ||
                                    (otherDistToGoal == unitDistToGoal && other.Id < unit.Id);

            if (otherHasPriority &&
                otherDistToGoal < minDist &&
                unit.Pos.Distance(other.Pos) <= minDist + unit.Def.SpeedMilliPerTick)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsStepValid(Int2 curTile, Int2 nextTile, GridMap map)
    {
        if (!map.IsPassable(nextTile))
        {
            return false;
        }

        int dx = nextTile.X - curTile.X;
        int dy = nextTile.Y - curTile.Y;
        if (IntMath.Abs(dx) == 1 && IntMath.Abs(dy) == 1)
        {
            if (!map.IsPassable(new Int2(curTile.X + dx, curTile.Y)) ||
                !map.IsPassable(new Int2(curTile.X, curTile.Y + dy)))
            {
                return false;
            }
        }

        return true;
    }
}
