using Rts.Core.Math;
using Rts.Core.Vision;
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
        IPassabilityMap map,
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

    /// <param name="map">The real ground, which decides whether a step can be taken.</param>
    /// <param name="knownMap">The ground as the unit's owner knows it, which decides where the unit tries to go.</param>
    public static void StepUnit(
        UnitEntity unit,
        GridMap map,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints,
        IReadOnlyList<UnitEntity>? allUnits = null,
        SpatialHash? spatialHash = null,
        List<UnitEntity>? scratchNeighbors = null,
        int currentTick = 0)
    {
        if (unit.IsDestroyed || !unit.HasPath || unit.Def.SpeedMilliPerTick <= 0)
        {
            return;
        }

        if (unit.FlowGoalTile is { } flowGoal)
        {
            StepFlowUnit(unit, flowGoal, map, knownMap, currentTick, milliPerTile, allUnits, spatialHash, scratchNeighbors);
            return;
        }

        if (!unit.HasWaypoints)
        {
            unit.ClearPath();
            return;
        }

        int remaining = unit.Def.SpeedMilliPerTick;

        while (remaining > 0 && unit.HasWaypoints)
        {
            Int2 nextTile = unit.Waypoints[unit.WaypointIndex];
            Int2 curTile = unit.Pos.ToTile(milliPerTile);

            if (!IsStepValid(curTile, nextTile, map))
            {
                if (unit.PathGoalTile is { } goal &&
                    pathfinder.TryFindPath(knownMap, curTile, goal, scratchWaypoints, unit.PathAdjacentToBlockedGoal) &&
                    scratchWaypoints.Count > 0)
                {
                    unit.SetPath(scratchWaypoints, goal, unit.PathAdjacentToBlockedGoal);
                    nextTile = unit.Waypoints[0];
                    if (!IsStepValid(curTile, nextTile, map))
                    {
                        break; // Something was built here this tick. The owner sees it by the next one.
                    }
                }
                else
                {
                    unit.ClearPath();
                    break;
                }
            }

            MilliPos targetPos = MilliPos.FromTileCenter(nextTile, milliPerTile);
            int dist = unit.Pos.Distance(targetPos);

            if ((spatialHash is not null && scratchNeighbors is not null || allUnits is not null) &&
                unit.WaypointIndex == unit.Waypoints.Count - 1 &&
                IsFinalWaypointBlockedByUnit(unit, targetPos, allUnits, spatialHash, scratchNeighbors))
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

        if (!unit.HasWaypoints)
        {
            unit.ClearPath();
        }
    }

    /// <summary>
    /// Points the hull along this tick's movement. Small nudges are ignored so a settling unit does not twitch.
    /// </summary>
    public static void UpdateHeading(UnitEntity unit)
    {
        long moved = unit.Pos.DistanceSquared(unit.PrevPos);
        if (moved * 16 >= (long)unit.Def.SpeedMilliPerTick * unit.Def.SpeedMilliPerTick)
        {
            unit.Heading = Heading.Between(unit.PrevPos, unit.Pos, unit.Heading);
        }
    }

    private static void StepFlowUnit(
        UnitEntity unit,
        Int2 goalTile,
        GridMap map,
        PlayerMap knownMap,
        int currentTick,
        int milliPerTile,
        IReadOnlyList<UnitEntity>? allUnits,
        SpatialHash? spatialHash,
        List<UnitEntity>? scratchNeighbors)
    {
        const int settleStuckTicks = 6;
        const int goalAdjacentStuckTicks = 8;
        const int sidestepIntervalTicks = 8;
        const int maxStuckTimeoutTicks = 180;

        if (!knownMap.IsPassable(goalTile))
        {
            if (knownMap.FindNearestPassableTile(goalTile) is not { } relocated)
            {
                unit.ClearPath();
                return;
            }
            goalTile = relocated;
            unit.FlowGoalTile = relocated;
            unit.PathGoalTile = relocated;
        }

        FlowField field = knownMap.FlowFields.GetOrBuild(knownMap, goalTile, currentTick);
        Int2 curTile = unit.Pos.ToTile(milliPerTile);
        int speed = unit.Def.SpeedMilliPerTick;
        MilliPos goalCenter = MilliPos.FromTileCenter(goalTile, milliPerTile);

        // Measure true net progress across the previous full tick (including collision resolution).
        if (unit.HasLastFlowTickPos)
        {
            Int2 prevTickTile = unit.LastFlowTickPos.ToTile(milliPerTile);
            int prevTickIntegration = field.GetIntegration(prevTickTile);
            int curTickIntegration = field.GetIntegration(curTile);
            int netMoved = unit.Pos.Distance(unit.LastFlowTickPos);
            int prevGoalDist = unit.LastFlowTickPos.Distance(goalCenter);
            int curGoalDist = unit.Pos.Distance(goalCenter);

            bool madeNetProgress =
                (curTickIntegration < prevTickIntegration) ||
                (prevGoalDist - curGoalDist >= IntMath.Max(1, speed / 4)) ||
                (curTickIntegration == prevTickIntegration && netMoved >= IntMath.Max(1, speed / 2) && curTile != goalTile);

            if (madeNetProgress)
            {
                unit.StuckTicks = 0;
            }
            else
            {
                unit.StuckTicks++;
            }
        }
        unit.LastFlowTickPos = unit.Pos;
        unit.HasLastFlowTickPos = true;

        // Arrived on the goal tile itself: finish sliding to center or settle if center is already occupied.
        if (curTile == goalTile)
        {
            int distToCenter = unit.Pos.Distance(goalCenter);
            if (distToCenter <= speed || unit.StuckTicks >= 2)
            {
                if (distToCenter <= speed)
                {
                    unit.Pos = goalCenter;
                }
                unit.ClearPath(settledAtFlowGoal: true);
                return;
            }

            long gdx = goalCenter.X - unit.Pos.X;
            long gdy = goalCenter.Y - unit.Pos.Y;
            int stepX = (int)((gdx * speed) / distToCenter);
            int stepY = (int)((gdy * speed) / distToCenter);
            if (stepX == 0 && gdx != 0) stepX = gdx > 0 ? 1 : -1;
            if (stepY == 0 && gdy != 0) stepY = gdy > 0 ? 1 : -1;
            var goalCandidate = new MilliPos(unit.Pos.X + stepX, unit.Pos.Y + stepY);
            if (IsStepValid(curTile, goalCandidate.ToTile(milliPerTile), map))
            {
                unit.Pos = goalCandidate;
            }
            else
            {
                unit.ClearPath(settledAtFlowGoal: true);
            }
            return;
        }

        int curIntegration = field.GetIntegration(curTile);
        if (curIntegration == FlowField.Unreachable)
        {
            unit.ClearPath();
            return;
        }

        Int2 dir = field.GetDirection(curTile);
        if (dir == Int2.Zero)
        {
            unit.ClearPath(settledAtFlowGoal: true);
            return;
        }

        Int2 nextTile = curTile + dir;
        if (unit.StuckTicks >= sidestepIntervalTicks &&
            ((unit.StuckTicks / sidestepIntervalTicks) & 1) == 1 &&
            field.TryGetAlternateStep(curTile, nextTile, knownMap, out Int2 altTile))
        {
            nextTile = altTile;
        }

        MilliPos targetPos = MilliPos.FromTileCenter(nextTile, milliPerTile);
        long desX = targetPos.X - unit.Pos.X;
        long desY = targetPos.Y - unit.Pos.Y;
        int desDist = IntMath.ISqrt(desX * desX + desY * desY);

        int flowVelX = 0;
        int flowVelY = 0;
        if (desDist > 0)
        {
            flowVelX = (int)((desX * speed) / desDist);
            flowVelY = (int)((desY * speed) / desDist);
            if (flowVelX == 0 && desX != 0) flowVelX = desX > 0 ? 1 : -1;
            if (flowVelY == 0 && desY != 0) flowVelY = desY > 0 ? 1 : -1;
        }

        // Gather local neighbors for steering & outward-wave arrival settling.
        IReadOnlyList<UnitEntity>? neighbors = null;
        if (spatialHash is not null && scratchNeighbors is not null)
        {
            int queryRadius = unit.Def.RadiusMilli + spatialHash.MaxRadiusMilli + speed * 2 + 250;
            spatialHash.QueryCircle(unit.Pos, queryRadius, scratchNeighbors);
            neighbors = scratchNeighbors;
        }
        else if (allUnits is not null)
        {
            neighbors = allUnits;
        }

        long steerX = 0;
        long steerY = 0;
        bool blockedBySettledSameGoal = false;
        bool blockedNearGoal = false;
        long unitGoalDistSq = unit.Pos.DistanceSquared(goalCenter);

        if (neighbors is not null)
        {
            for (int i = 0; i < neighbors.Count; i++)
            {
                var other = neighbors[i];
                if (other.IsDestroyed || other.Id == unit.Id || other.Aircraft is not null)
                {
                    continue;
                }

                long sepX = unit.Pos.X - other.Pos.X;
                long sepY = unit.Pos.Y - other.Pos.Y;
                long distSq = sepX * sepX + sepY * sepY;
                int minDist = unit.Def.RadiusMilli + other.Def.RadiusMilli;
                int avoidDist = minDist + 160;

                if (distSq > 0 && distSq < (long)avoidDist * avoidDist)
                {
                    int dist = IntMath.ISqrt(distSq);
                    int strength = ((avoidDist - dist) * speed) / avoidDist;
                    steerX += (sepX * strength) / dist;
                    steerY += (sepY * strength) / dist;
                }

                int settleCheckRange = minDist + speed * 2;
                if (!other.HasPath && distSq <= (long)settleCheckRange * settleCheckRange)
                {
                    long otherGoalDistSq = other.Pos.DistanceSquared(goalCenter);
                    bool otherCloserToGoal = otherGoalDistSq <= unitGoalDistSq;
                    if (other.LastSettledFlowGoal == goalTile && otherCloserToGoal)
                    {
                        blockedBySettledSameGoal = true;
                    }
                    else if (curTile.ChebyshevDistance(goalTile) <= 2 && otherCloserToGoal)
                    {
                        blockedNearGoal = true;
                    }
                }
            }
        }

        if (blockedBySettledSameGoal && unit.StuckTicks >= settleStuckTicks)
        {
            unit.ClearPath(settledAtFlowGoal: true);
            return;
        }

        if (blockedNearGoal && unit.StuckTicks >= goalAdjacentStuckTicks)
        {
            unit.ClearPath(settledAtFlowGoal: true);
            return;
        }

        if (unit.StuckTicks >= maxStuckTimeoutTicks)
        {
            unit.ClearPath(settledAtFlowGoal: curTile.ChebyshevDistance(goalTile) <= 4);
            return;
        }

        long combinedX = flowVelX + steerX / 2;
        long combinedY = flowVelY + steerY / 2;
        long combinedMagSq = combinedX * combinedX + combinedY * combinedY;
        if (combinedMagSq > (long)speed * speed)
        {
            int mag = IntMath.ISqrt(combinedMagSq);
            combinedX = (combinedX * speed) / mag;
            combinedY = (combinedY * speed) / mag;
        }

        // Apply movement while strictly preserving tile passability and no-corner-cutting.
        var steeredPos = new MilliPos(unit.Pos.X + (int)combinedX, unit.Pos.Y + (int)combinedY);
        if (IsStepValid(curTile, steeredPos.ToTile(milliPerTile), map))
        {
            unit.Pos = steeredPos;
        }
        else
        {
            var pureFlowPos = new MilliPos(unit.Pos.X + flowVelX, unit.Pos.Y + flowVelY);
            if (IsStepValid(curTile, pureFlowPos.ToTile(milliPerTile), map))
            {
                unit.Pos = pureFlowPos;
            }
            else
            {
                // Slide along whichever single cardinal axis remains passable so units hug walls cleanly into chokepoints.
                var slideX = new MilliPos(unit.Pos.X + flowVelX, unit.Pos.Y);
                var slideY = new MilliPos(unit.Pos.X, unit.Pos.Y + flowVelY);
                if (flowVelX != 0 && IsStepValid(curTile, slideX.ToTile(milliPerTile), map))
                {
                    unit.Pos = slideX;
                }
                else if (flowVelY != 0 && IsStepValid(curTile, slideY.ToTile(milliPerTile), map))
                {
                    unit.Pos = slideY;
                }
            }
        }
    }

    /// <summary>
    /// Deterministically separates overlapping units using integer circle-circle collision resolution.
    /// Uses <paramref name="spatialHash"/> when supplied to avoid O(N^2) pair scans.
    /// </summary>
    public static void ResolveCollisions(
        IReadOnlyList<UnitEntity> units,
        GridMap map,
        int milliPerTile,
        SpatialHash? spatialHash = null,
        List<UnitEntity>? scratchNeighbors = null)
    {
        const int iterations = 3;

        for (int iter = 0; iter < iterations; iter++)
        {
            if (spatialHash is not null && scratchNeighbors is not null)
            {
                spatialHash.Rebuild(units);
                int maxRadius = spatialHash.MaxRadiusMilli;

                for (int i = 0; i < units.Count; i++)
                {
                    var a = units[i];
                    if (!CanCollide(a))
                    {
                        continue;
                    }

                    // Slack accounts for mid-pass nudges of neighbors relative to their rebuild-time cells.
                    int queryRadius = a.Def.RadiusMilli + maxRadius * 2;
                    spatialHash.QueryCircle(a.Pos, queryRadius, scratchNeighbors, sortById: true);

                    for (int n = 0; n < scratchNeighbors.Count; n++)
                    {
                        var b = scratchNeighbors[n];
                        if (b.Id <= a.Id || !CanCollide(b))
                        {
                            continue;
                        }

                        ResolvePair(a, b, map, milliPerTile);
                    }
                }
            }
            else
            {
                for (int i = 0; i < units.Count; i++)
                {
                    var a = units[i];
                    if (!CanCollide(a))
                    {
                        continue;
                    }

                    for (int j = i + 1; j < units.Count; j++)
                    {
                        var b = units[j];
                        if (!CanCollide(b))
                        {
                            continue;
                        }

                        ResolvePair(a, b, map, milliPerTile);
                    }
                }
            }
        }
    }

    private static bool CanCollide(UnitEntity unit) =>
        !unit.IsDestroyed && unit.Def.RadiusMilli > 0 && unit.Aircraft is null;

    /// <summary>
    /// A harvester on its way to ore or a refinery passes through its owner's other units. It follows a fixed path,
    /// so meeting one head-on would push both back every tick and stop the owner's income for good.
    /// Enemy units still block it.
    /// </summary>
    private static bool HasHarvesterRightOfWay(UnitEntity a, UnitEntity b) =>
        a.OwnerId == b.OwnerId && (IsHarvesterOnRoute(a) || IsHarvesterOnRoute(b));

    private static bool IsHarvesterOnRoute(UnitEntity unit) =>
        unit.Harvester?.State is HarvesterFsmState.MovingToOre or HarvesterFsmState.ReturningToRefinery;

    private static void ResolvePair(UnitEntity a, UnitEntity b, GridMap map, int milliPerTile)
    {
        if (HasHarvesterRightOfWay(a, b))
        {
            return;
        }

        long dx = b.Pos.X - a.Pos.X;
        long dy = b.Pos.Y - a.Pos.Y;
        long minDist = a.Def.RadiusMilli + b.Def.RadiusMilli;
        long distSq = dx * dx + dy * dy;

        if (distSq >= minDist * minDist)
        {
            return;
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
                return;
            }

            int halfA = overlap / 2;
            int halfB = overlap - halfA;

            pushAX = -RoundDiv(dx * halfA, dist);
            pushAY = -RoundDiv(dy * halfA, dist);
            pushBX = RoundDiv(dx * halfB, dist);
            pushBY = RoundDiv(dy * halfB, dist);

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

    private static bool IsFinalWaypointBlockedByUnit(
        UnitEntity unit,
        MilliPos targetPos,
        IReadOnlyList<UnitEntity>? allUnits,
        SpatialHash? spatialHash,
        List<UnitEntity>? scratchNeighbors)
    {
        IReadOnlyList<UnitEntity> candidates;
        if (spatialHash is not null && scratchNeighbors is not null)
        {
            // Slack covers neighbor displacement earlier within the same tick's StepUnit pass.
            int queryRadius = unit.Def.RadiusMilli + spatialHash.MaxRadiusMilli + unit.Def.SpeedMilliPerTick * 3 + 250;
            spatialHash.QueryCircle(unit.Pos, queryRadius, scratchNeighbors);
            candidates = scratchNeighbors;
        }
        else if (allUnits is not null)
        {
            candidates = allUnits;
        }
        else
        {
            return false;
        }

        int unitDistToGoal = unit.Pos.Distance(targetPos);

        for (int i = 0; i < candidates.Count; i++)
        {
            var other = candidates[i];
            if (other.IsDestroyed || other.Id == unit.Id || other.Aircraft is not null)
            {
                continue;
            }

            // A harvester only waits its turn behind another working harvester, not behind a friendly unit parked there.
            if (IsHarvesterOnRoute(unit) && other.OwnerId == unit.OwnerId &&
                (other.Harvester is null || other.Harvester.State == HarvesterFsmState.Idle))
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

    private static int RoundDiv(long numerator, int denominator)
    {
        if (numerator >= 0)
        {
            return (int)((numerator + denominator / 2) / denominator);
        }
        return -(int)((-numerator + denominator / 2) / denominator);
    }
}
