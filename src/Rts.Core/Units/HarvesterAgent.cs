using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Vision;
using Rts.Core.World;

namespace Rts.Core.Units;

/// <summary>
/// Autonomous Harvester FSM: Idle -> MovingToOre -> Harvesting -> ReturningToRefinery -> Unloading -> loop.
/// It only heads for ore its owner has seen, and only learns that a field is gone by looking.
/// </summary>
public static class HarvesterAgent
{
    public static void Step(
        UnitEntity unit,
        PlayerState owner,
        IReadOnlyList<BuildingEntity> buildings,
        GridMap map,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        RulesDatabase rules,
        List<Int2> scratchWaypoints)
    {
        var h = unit.Harvester;
        if (h is null || unit.IsDestroyed)
        {
            return;
        }

        int milliPerTile = rules.Sim.MilliPerTile;
        Int2 unitTile = unit.Pos.ToTile(milliPerTile);

        switch (h.State)
        {
            case HarvesterFsmState.Idle:
                StepIdle(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
                break;

            case HarvesterFsmState.MovingToOre:
                StepMovingToOre(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
                break;

            case HarvesterFsmState.Harvesting:
                StepHarvesting(unit, h, unitTile, buildings, map, knownMap, pathfinder, rules, scratchWaypoints);
                break;

            case HarvesterFsmState.ReturningToRefinery:
                StepReturningToRefinery(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
                break;

            case HarvesterFsmState.Unloading:
                StepUnloading(unit, h, unitTile, owner, buildings, knownMap, pathfinder, rules, scratchWaypoints);
                break;
        }
    }

    private static void StepIdle(
        UnitEntity unit,
        HarvesterState h,
        Int2 unitTile,
        IReadOnlyList<BuildingEntity> buildings,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        if (unit.HasPath || h.IsHalted)
        {
            return;
        }

        if (h.Cargo > 0)
        {
            TransitionToRefinery(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
            return;
        }

        TryStartMovingToNearestOre(unit, h, unitTile, knownMap, pathfinder, milliPerTile, scratchWaypoints);
    }

    private static void StepMovingToOre(
        UnitEntity unit,
        HarvesterState h,
        Int2 unitTile,
        IReadOnlyList<BuildingEntity> buildings,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        if (h.Cargo >= unit.Def.CarryCapacity)
        {
            TransitionToRefinery(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
            return;
        }

        if (h.TargetOreTile is not { } oreTile || knownMap.GetOre(oreTile) <= 0 || !knownMap.IsPassable(oreTile))
        {
            if (!TryStartMovingToNearestOre(unit, h, unitTile, knownMap, pathfinder, milliPerTile, scratchWaypoints))
            {
                if (h.Cargo > 0)
                {
                    TransitionToRefinery(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
                }
                else
                {
                    unit.ClearPath();
                    h.TargetOreTile = null;
                    h.State = HarvesterFsmState.Idle;
                }
            }
            return;
        }

        MilliPos oreCenter = MilliPos.FromTileCenter(oreTile, milliPerTile);
        if (unit.Pos == oreCenter || (unitTile == oreTile && !unit.HasPath))
        {
            unit.ClearPath();
            h.State = HarvesterFsmState.Harvesting;
            return;
        }

        if (!unit.HasPath)
        {
            if (!UnitMover.AssignPath(unit, oreTile, knownMap, pathfinder, milliPerTile, scratchWaypoints))
            {
                h.TargetOreTile = null;
                h.State = HarvesterFsmState.Idle;
            }
        }
    }

    private static void StepHarvesting(
        UnitEntity unit,
        HarvesterState h,
        Int2 unitTile,
        IReadOnlyList<BuildingEntity> buildings,
        GridMap map,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        RulesDatabase rules,
        List<Int2> scratchWaypoints)
    {
        int milliPerTile = rules.Sim.MilliPerTile;

        if (h.Cargo >= unit.Def.CarryCapacity)
        {
            TransitionToRefinery(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
            return;
        }

        if (h.TargetOreTile is not { } oreTile || map.GetOre(oreTile) <= 0)
        {
            HandleOreDepleted(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
            return;
        }

        int space = unit.Def.CarryCapacity - h.Cargo;
        int want = IntMath.Min(space, rules.Ore.HarvestRatePerTick);
        int taken = map.ExtractOre(oreTile, want);
        h.Cargo += taken;

        if (h.Cargo >= unit.Def.CarryCapacity)
        {
            TransitionToRefinery(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
        }
        else if (map.GetOre(oreTile) <= 0)
        {
            HandleOreDepleted(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
        }
    }

    private static void StepReturningToRefinery(
        UnitEntity unit,
        HarvesterState h,
        Int2 unitTile,
        IReadOnlyList<BuildingEntity> buildings,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        var refinery = FindNearestOwnedRefinery(unit.OwnerId, unitTile, buildings);
        if (refinery is null)
        {
            unit.ClearPath();
            h.TargetRefineryId = null;
            h.State = HarvesterFsmState.Idle;
            return;
        }

        Int2 dockTile = ResolveDockTile(refinery, knownMap);
        MilliPos dockCenter = MilliPos.FromTileCenter(dockTile, milliPerTile);

        if (unit.Pos == dockCenter || (unitTile == dockTile && !unit.HasPath))
        {
            unit.ClearPath();
            h.TargetRefineryId = refinery.Id;
            h.UnloadTicksRemaining = unit.Def.UnloadTicks;
            h.State = HarvesterFsmState.Unloading;
            return;
        }

        if (!unit.HasPath || h.TargetRefineryId != refinery.Id || unit.PathGoalTile != dockTile)
        {
            h.TargetRefineryId = refinery.Id;
            if (!UnitMover.AssignPath(unit, dockTile, knownMap, pathfinder, milliPerTile, scratchWaypoints))
            {
                h.State = HarvesterFsmState.Idle;
            }
        }
    }

    private static void StepUnloading(
        UnitEntity unit,
        HarvesterState h,
        Int2 unitTile,
        PlayerState owner,
        IReadOnlyList<BuildingEntity> buildings,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        RulesDatabase rules,
        List<Int2> scratchWaypoints)
    {
        if (FindOwnedRefineryById(unit.OwnerId, h.TargetRefineryId, buildings) is null)
        {
            // The refinery was lost mid-unload: take the cargo to another one, or idle with it if there is none.
            TransitionToRefinery(unit, h, unitTile, buildings, knownMap, pathfinder, rules.Sim.MilliPerTile, scratchWaypoints);
            return;
        }

        if (h.UnloadTicksRemaining > 0)
        {
            h.UnloadTicksRemaining--;
            return;
        }

        int earned = h.Cargo * rules.Ore.CreditsPerUnit;
        owner.Credits += earned;
        h.Cargo = 0;
        h.CompletedCycles++;

        if (TryStartMovingToNearestOre(unit, h, unitTile, knownMap, pathfinder, rules.Sim.MilliPerTile, scratchWaypoints))
        {
            return;
        }

        h.TargetOreTile = null;
        h.State = HarvesterFsmState.Idle;
    }

    private static void HandleOreDepleted(
        UnitEntity unit,
        HarvesterState h,
        Int2 unitTile,
        IReadOnlyList<BuildingEntity> buildings,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        if (TryStartMovingToNearestOre(unit, h, unitTile, knownMap, pathfinder, milliPerTile, scratchWaypoints))
        {
            return;
        }

        if (h.Cargo > 0)
        {
            TransitionToRefinery(unit, h, unitTile, buildings, knownMap, pathfinder, milliPerTile, scratchWaypoints);
        }
        else
        {
            unit.ClearPath();
            h.TargetOreTile = null;
            h.State = HarvesterFsmState.Idle;
        }
    }

    private static bool TryStartMovingToNearestOre(
        UnitEntity unit,
        HarvesterState h,
        Int2 unitTile,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        Int2? nearestOre = knownMap.FindNearestOreTile(unitTile);
        if (nearestOre is not { } oreTile)
        {
            return false;
        }

        h.TargetOreTile = oreTile;
        h.State = HarvesterFsmState.MovingToOre;
        if (unit.Pos == MilliPos.FromTileCenter(oreTile, milliPerTile))
        {
            unit.ClearPath();
            h.State = HarvesterFsmState.Harvesting;
            return true;
        }

        if (!UnitMover.AssignPath(unit, oreTile, knownMap, pathfinder, milliPerTile, scratchWaypoints))
        {
            h.TargetOreTile = null;
            h.State = HarvesterFsmState.Idle;
            return false;
        }

        return true;
    }

    private static void TransitionToRefinery(
        UnitEntity unit,
        HarvesterState h,
        Int2 unitTile,
        IReadOnlyList<BuildingEntity> buildings,
        PlayerMap knownMap,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        h.TargetOreTile = null;
        var refinery = FindNearestOwnedRefinery(unit.OwnerId, unitTile, buildings);
        if (refinery is null)
        {
            unit.ClearPath();
            h.TargetRefineryId = null;
            h.State = HarvesterFsmState.Idle;
            return;
        }

        h.TargetRefineryId = refinery.Id;
        Int2 dockTile = ResolveDockTile(refinery, knownMap);
        h.State = HarvesterFsmState.ReturningToRefinery;

        if (unit.Pos == MilliPos.FromTileCenter(dockTile, milliPerTile))
        {
            unit.ClearPath();
            h.UnloadTicksRemaining = unit.Def.UnloadTicks;
            h.State = HarvesterFsmState.Unloading;
            return;
        }

        if (!UnitMover.AssignPath(unit, dockTile, knownMap, pathfinder, milliPerTile, scratchWaypoints))
        {
            h.State = HarvesterFsmState.Idle;
        }
    }

    private static BuildingEntity? FindOwnedRefineryById(int ownerId, int? id, IReadOnlyList<BuildingEntity> buildings)
    {
        if (id is not { } targetId) return null;
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (!b.IsDestroyed && b.Id == targetId && b.OwnerId == ownerId && b.Def.DockOffset is not null)
            {
                return b;
            }
        }
        return null;
    }

    private static BuildingEntity? FindNearestOwnedRefinery(int ownerId, Int2 fromTile, IReadOnlyList<BuildingEntity> buildings)
    {
        BuildingEntity? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (b.IsDestroyed || b.OwnerId != ownerId || b.Def.DockOffset is null)
            {
                continue;
            }

            long distSq = fromTile.DistanceSquared(b.DockTile);
            if (distSq < bestDistSq || (distSq == bestDistSq && best is not null && b.Id < best.Id))
            {
                bestDistSq = distSq;
                best = b;
            }
        }

        return best;
    }

    private static Int2 ResolveDockTile(BuildingEntity refinery, PlayerMap knownMap)
    {
        if (knownMap.IsPassable(refinery.DockTile))
        {
            return refinery.DockTile;
        }
        return knownMap.FindNearestPassableTile(refinery.DockTile) ?? refinery.DockTile;
    }
}
