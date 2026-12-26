using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Vision;
using Rts.Core.World;

namespace Rts.Core.Units;

/// <param name="IsFromHidden">In a player's snapshot, true when the shooter is in fog. Everything about it is then blank.</param>
/// <param name="IsToHidden">In a player's snapshot, true when the victim is in fog. Everything about it is then blank.</param>
public sealed record AttackEventSnapshot(
    int AttackerId,
    int AttackerOwnerId,
    MilliPos FromPos,
    MilliPos ToPos,
    int Damage,
    int TargetOwnerId,
    string WarheadId,
    int ToAltitudeMilli,
    bool IsFromHidden = false,
    bool IsToHidden = false);

/// <summary>
/// Handles combat unit target acquisition, chasing, firing, and reload cooldowns. Orders and chases go by each player's own
/// <see cref="PlayerMap"/> and vision.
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
        PlayerMap map,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints)
    {
        // Aircraft only take strike orders.
        var ownedUnits = CollectOwnedUnits(playerId, unitIds, units);
        ownedUnits.RemoveAll(u => u.Aircraft is not null);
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
            if (unit.Aircraft is { } air)
            {
                AircraftSystem.CancelStrike(air);
            }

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
    /// Sends a freshly produced unit to its producer's rally point, picking a nearby tile that no other unit of the player
    /// holds or is bound for, and no enemy in sight stands on.
    /// </summary>
    public static void SendToRallyPoint(
        UnitEntity unit,
        Int2 rallyPoint,
        IReadOnlyList<UnitEntity> units,
        PlayerMap map,
        VisibilityGrid ownerGrid,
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
            if (other.IsDestroyed || other.Id == unit.Id || other.Aircraft is not null)
            {
                continue;
            }
            if (other.OwnerId == unit.OwnerId)
            {
                taken.Add(other.PathGoalTile ?? other.Pos.ToTile(milliPerTile));
            }
            else if (VisionSystem.IsUnitVisibleTo(unit.OwnerId, ownerGrid, other, milliPerTile))
            {
                taken.Add(other.Pos.ToTile(milliPerTile));
            }
        }

        Int2 goal = PickSpreadGoalTile(baseGoal, 0, map, taken);
        UnitMover.AssignPath(unit, goal, map, pathfinder, milliPerTile, scratchWaypoints);
    }

    /// <summary>The player's living units among the given IDs, in ascending ID order.</summary>
    internal static List<UnitEntity> CollectOwnedUnits(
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
        IReadOnlyList<BuildingEntity> buildings,
        RulesDatabase? rules = null,
        int milliPerTile = 1000,
        IReadOnlyDictionary<int, VisibilityGrid>? visibilityByPlayer = null)
    {
        if (FindAttackOrderTarget(cmd.PlayerId, cmd.TargetEntityId, units, buildings, rules, milliPerTile,
                visibilityByPlayer) is not { } target)
            return;

        string armorType = target.ArmorType;
        var layer = target.Layer;
        bool isBuilding = target.IsBuilding;
        var targetUnit = target.Unit;
        Int2 unitTargetTile = target.UnitTile;
        Int2 buildingOrigin = target.BuildingOrigin;
        Int2 buildingFootprint = target.BuildingFootprint;

        var attackers = CollectOwnedUnits(cmd.PlayerId, cmd.UnitIds, units);
        if (layer == TargetLayers.Ground)
        {
            MilliPos aim = targetUnit?.Pos ?? new MilliPos(
                buildingOrigin.X * milliPerTile + buildingFootprint.X * milliPerTile / 2,
                buildingOrigin.Y * milliPerTile + buildingFootprint.Y * milliPerTile / 2);
            AircraftSystem.AssignStrike(
                attackers.FindAll(u => u.Def.Bomb is { } bomb && bomb.Warhead.ComputeDamage(bomb.Damage, armorType) > 0),
                StrikeOrder.On(cmd.TargetEntityId, isBuilding, aim));
        }

        foreach (var unit in attackers)
        {
            // Ignore the order for units whose weapon cannot hurt this target at all.
            if (unit.Combat is null || !unit.Def.CanHit(layer, armorType))
            {
                continue;
            }

            unit.Combat.ClearOrders();
            unit.Combat.TargetEntityId = cmd.TargetEntityId;
            unit.Combat.TargetIsBuilding = isBuilding;
            unit.Combat.IsTargetInSight = !isBuilding;
            unit.Combat.LastKnownTargetTile = isBuilding
                ? FindClosestFootprintTile(buildingOrigin, buildingFootprint, unit.Pos, milliPerTile)
                : unitTargetTile;
        }
    }

    private readonly record struct AttackOrderTarget(string ArmorType, TargetLayers Layer, bool IsBuilding,
        UnitEntity? Unit, Int2 UnitTile, Int2 BuildingOrigin, Int2 BuildingFootprint);

    // Reuse exactly the same local-vision and remembered-building checks at queue admission and dispatch.
    internal static bool CanQueueAttack(UnitEntity attacker, int targetEntityId, IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings, RulesDatabase rules, int milliPerTile,
        IReadOnlyDictionary<int, VisibilityGrid> visibilityByPlayer) =>
        attacker.Aircraft is null && attacker.Combat is not null &&
        FindAttackOrderTarget(attacker.OwnerId, targetEntityId, units, buildings, rules, milliPerTile,
            visibilityByPlayer) is { } target && attacker.Def.CanHit(target.Layer, target.ArmorType);

    private static AttackOrderTarget? FindAttackOrderTarget(int playerId, int targetEntityId,
        IReadOnlyList<UnitEntity> units, IReadOnlyList<BuildingEntity> buildings, RulesDatabase? rules,
        int milliPerTile, IReadOnlyDictionary<int, VisibilityGrid>? visibilityByPlayer)
    {
        VisibilityGrid? viewerGrid = null;
        visibilityByPlayer?.TryGetValue(playerId, out viewerGrid);

        ResolveTarget(playerId, targetEntityId, units, buildings, out var targetUnit, out var targetBuilding);

        string? armorType = null;
        bool isBuilding = false;
        var layer = TargetLayers.Ground;
        Int2 unitTargetTile = default;
        Int2 buildingOrigin = default;
        Int2 buildingFootprint = default;

        if (targetUnit is not null)
        {
            if (viewerGrid is not null && !VisionSystem.IsUnitVisibleTo(playerId, viewerGrid, targetUnit, milliPerTile))
            {
                return null;
            }
            armorType = targetUnit.Def.ArmorType;
            layer = targetUnit.Layer;
            unitTargetTile = targetUnit.Pos.ToTile(milliPerTile);
        }
        else if (targetBuilding is not null)
        {
            if (viewerGrid is not null &&
                !VisionSystem.IsBuildingVisibleTo(playerId, viewerGrid, targetBuilding) &&
                !viewerGrid.TryGetRememberedBuilding(targetBuilding.Id, out _))
            {
                return null;
            }
            armorType = targetBuilding.Def.ArmorType;
            isBuilding = true;
            buildingOrigin = targetBuilding.OriginTile;
            buildingFootprint = targetBuilding.Def.Footprint;
        }
        else if (viewerGrid is not null &&
                 rules is not null &&
                 viewerGrid.TryGetRememberedBuilding(targetEntityId, out var remembered) &&
                 rules.TryGetBuilding(remembered.DefId, out var rememberedDef) &&
                 rememberedDef is not null)
        {
            // Allow ordering an attack on a fogged remembered building even if it was destroyed in fog (no leak).
            armorType = rememberedDef.ArmorType;
            isBuilding = true;
            buildingOrigin = remembered.OriginTile;
            buildingFootprint = remembered.Footprint;
        }

        if (armorType is null)
        {
            return null;
        }

        return new AttackOrderTarget(armorType, layer, isBuilding, targetUnit, unitTargetTile,
            buildingOrigin, buildingFootprint);
    }

    /// <summary>
    /// Notes whether each ordered unit target is in its hunter's sight now that everything has moved, so a death that happens
    /// out of sight changes nothing the hunter's owner can notice.
    /// </summary>
    /// <param name="destroyed">Everything that died this tick.</param>
    public static void TrackTargets(
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<DestructionEventSnapshot> destroyed,
        IReadOnlyDictionary<int, VisibilityGrid> visibilityByPlayer,
        GridMap map,
        int milliPerTile)
    {
        for (int i = 0; i < units.Count; i++)
        {
            if (units[i].Combat is not { TargetEntityId: { } targetId, TargetIsBuilding: false } combat)
            {
                continue;
            }

            combat.IsTargetInSight = VisionSystem.TryLocateUnit(targetId, units, destroyed, out var pos, out bool isAirborne, out _) &&
                                     VisionSystem.IsSpotVisible(visibilityByPlayer[units[i].OwnerId], pos, isAirborne, milliPerTile);
            if (combat.IsTargetInSight)
            {
                combat.LastKnownTargetTile = map.ClampToBounds(pos.ToTile(milliPerTile));
            }
        }
    }

    public static void StepCombat(
        IReadOnlyList<UnitEntity> units,
        IReadOnlyList<BuildingEntity> buildings,
        IReadOnlyDictionary<int, PlayerMap> maps,
        IReadOnlyDictionary<int, VisibilityGrid> visibilityByPlayer,
        AStarPathfinder pathfinder,
        int milliPerTile,
        List<Int2> scratchWaypoints,
        List<AttackEventSnapshot> tickAttacks,
        SpatialHash spatialHash,
        List<UnitEntity> scratchNeighbors)
    {
        const int repathDelayTicks = 10;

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
            if (combat.RepathDelayTicks > 0)
            {
                combat.RepathDelayTicks--;
            }

            PlayerMap map = maps[unit.OwnerId];
            VisibilityGrid ownerGrid = visibilityByPlayer[unit.OwnerId];

            UnitEntity? targetUnit = null;
            BuildingEntity? targetBuilding = null;
            bool handledFogPursuit = false;

            if (combat.TargetEntityId is { } targetId)
            {
                ResolveTarget(unit.OwnerId, targetId, units, buildings, out targetUnit, out targetBuilding);

                if (combat.TargetIsBuilding)
                {
                    if (targetBuilding is not null && VisionSystem.IsBuildingVisibleTo(unit.OwnerId, ownerGrid, targetBuilding))
                    {
                        combat.IsPursuingLastKnownTile = false;
                        combat.LastKnownTargetTile = FindClosestFootprintTile(
                            targetBuilding.OriginTile, targetBuilding.Def.Footprint, unit.Pos, milliPerTile);
                    }
                    else if (ownerGrid.TryGetRememberedBuilding(targetId, out var remembered))
                    {
                        // March toward the fogged remembered building without firing until re-scouted.
                        targetUnit = null;
                        targetBuilding = null;
                        Int2 goalTile = FindClosestFootprintTile(
                            remembered.OriginTile, remembered.Footprint, unit.Pos, milliPerTile);
                        combat.LastKnownTargetTile = goalTile;
                        if (!combat.IsPursuingLastKnownTile || !unit.HasPath || unit.PathGoalTile != goalTile || !unit.PathAdjacentToBlockedGoal)
                        {
                            bool hadAttempted = combat.IsPursuingLastKnownTile;
                            combat.IsPursuingLastKnownTile = true;
                            if (!hadAttempted)
                            {
                                UnitMover.AssignPath(unit, goalTile, map, pathfinder, milliPerTile, scratchWaypoints, allowAdjacentToBlockedGoal: true);
                                if (!unit.HasPath)
                                {
                                    DropExplicitTarget(unit, combat);
                                }
                            }
                            else if (!unit.HasPath)
                            {
                                DropExplicitTarget(unit, combat);
                            }
                        }
                        handledFogPursuit = true;
                    }
                    else
                    {
                        // Building is neither visible nor remembered (confirmed destroyed/sold).
                        targetUnit = null;
                        targetBuilding = null;
                        DropExplicitTarget(unit, combat);
                    }
                }
                else
                {
                    if (targetUnit is not null && VisionSystem.IsUnitVisibleTo(unit.OwnerId, ownerGrid, targetUnit, milliPerTile))
                    {
                        combat.IsPursuingLastKnownTile = false;
                        combat.LastKnownTargetTile = map.ClampToBounds(targetUnit.Pos.ToTile(milliPerTile));
                        if (!unit.Def.CanHit(targetUnit.Layer, targetUnit.Def.ArmorType))
                        {
                            // A parked jet that has taken off is out of reach for ground weapons.
                            targetUnit = null;
                            DropExplicitTarget(unit, combat);
                        }
                    }
                    else if (targetBuilding is not null && VisionSystem.IsBuildingVisibleTo(unit.OwnerId, ownerGrid, targetBuilding))
                    {
                        combat.TargetIsBuilding = true;
                        combat.IsPursuingLastKnownTile = false;
                        combat.LastKnownTargetTile = FindClosestFootprintTile(
                            targetBuilding.OriginTile, targetBuilding.Def.Footprint, unit.Pos, milliPerTile);
                    }
                    else
                    {
                        // Unit target moved out of vision or died. If it died in fog that must not show, so the unit
                        // then goes for the last known tile regardless.
                        bool diedInSight = targetUnit is null && combat.IsTargetInSight;
                        targetUnit = null;
                        targetBuilding = null;

                        if (diedInSight || combat.LastKnownTargetTile is not { } lastTile)
                        {
                            DropExplicitTarget(unit, combat);
                        }
                        else
                        {
                            Int2 unitTile = unit.Pos.ToTile(milliPerTile);
                            if (unitTile == lastTile)
                            {
                                DropExplicitTarget(unit, combat);
                            }
                            else if (!combat.IsPursuingLastKnownTile)
                            {
                                combat.IsPursuingLastKnownTile = true;
                                UnitMover.AssignPath(
                                    unit, FindNearestStandableTile(lastTile, map), map, pathfinder, milliPerTile, scratchWaypoints);
                                if (!unit.HasPath)
                                {
                                    DropExplicitTarget(unit, combat);
                                }
                            }
                            else if (!unit.HasPath)
                            {
                                // Arrived at or could no longer reach LastKnownTargetTile; target still unseen -> drop.
                                DropExplicitTarget(unit, combat);
                            }
                            handledFogPursuit = true;
                        }
                    }
                }
            }

            if (handledFogPursuit)
            {
                combat.AutoTargetId = null;
                RestTurret(unit, combat);
                continue;
            }

            bool hasExplicitTarget = targetUnit is not null || targetBuilding is not null;
            if (hasExplicitTarget)
            {
                combat.AutoTargetId = null;
            }
            else
            {
                targetUnit = AcquireEnemyUnit(unit, combat.AutoTargetId, spatialHash, scratchNeighbors, ownerGrid, milliPerTile);
                combat.AutoTargetId = unit.Def.TurretTurnRate > 0 ? targetUnit?.Id : null;

                // Buildings are only worth engaging when idle or attack-moving, not during a plain move.
                if (targetUnit is null && (combat.AttackMoveGoal is not null || !unit.HasPath))
                {
                    targetBuilding = AcquireEnemyBuilding(unit, buildings, milliPerTile, ownerGrid);
                }
            }

            if (targetUnit is null && targetBuilding is null)
            {
                ContinueAttackMove(unit, combat, map, pathfinder, milliPerTile, scratchWaypoints);
                RestTurret(unit, combat);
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

            bool isOnTarget = Aim(unit, combat, Heading.Between(unit.Pos, targetPos, combat.AimHeading));
            long distSq = unit.Pos.DistanceSquared(targetPos);
            long rangeSq = (long)unit.Def.AttackRangeMilli * unit.Def.AttackRangeMilli;

            if (distSq <= rangeSq)
            {
                if (hasExplicitTarget && unit.HasPath)
                {
                    unit.ClearPath();
                }

                if (combat.ReloadCooldownTicks == 0 && isOnTarget)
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
                        damage,
                        targetUnit?.OwnerId ?? targetBuilding!.OwnerId,
                        unit.Def.Warhead!.Id,
                        targetUnit?.Aircraft?.AltitudeMilli ?? 0));
                }
            }
            else if (hasExplicitTarget)
            {
                Int2 goalTile;
                bool allowAdjacent;
                if (targetUnit is not null)
                {
                    // A jet can be over a building or on its pad, where no ground unit can stand.
                    goalTile = FindNearestStandableTile(map.ClampToBounds(targetUnit.Pos.ToTile(milliPerTile)), map);
                    allowAdjacent = false;
                }
                else
                {
                    goalTile = FindClosestFootprintTile(targetBuilding!.OriginTile, targetBuilding.Def.Footprint, unit.Pos, milliPerTile);
                    allowAdjacent = true;
                }

                if (combat.RepathDelayTicks == 0 &&
                    (!unit.HasPath || unit.PathGoalTile != goalTile || unit.PathAdjacentToBlockedGoal != allowAdjacent))
                {
                    UnitMover.AssignPath(unit, goalTile, map, pathfinder, milliPerTile, scratchWaypoints, allowAdjacent);
                    if (!unit.HasPath)
                    {
                        // A failed explicit chase must not permanently block the rest of a queued line.
                        // Ordinary attack orders retain their original periodic retry behavior.
                        if (unit.PendingGroundOrders.Count != 0)
                            DropExplicitTarget(unit, combat);
                        else
                            combat.RepathDelayTicks = repathDelayTicks;
                    }
                }
            }
        }
    }

    /// <summary>Swings the weapon toward a direction. True once it points there.</summary>
    private static bool Aim(UnitEntity unit, CombatState combat, Heading desired)
    {
        combat.AimHeading = unit.Def.TurretTurnRate > 0
            ? combat.AimHeading.TurnToward(desired, unit.Def.TurretTurnRate)
            : desired;
        return combat.AimHeading == desired;
    }

    /// <summary>With nothing to shoot at, a turret swings back to face the way the hull does.</summary>
    private static void RestTurret(UnitEntity unit, CombatState combat) => Aim(unit, combat, unit.Heading);

    /// <summary>
    /// With nothing left to shoot, resumes a paused attack-move, or ends it once the mover has finished the path.
    /// </summary>
    private static void ContinueAttackMove(
        UnitEntity unit,
        CombatState combat,
        PlayerMap map,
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

    private static void DropExplicitTarget(UnitEntity unit, CombatState combat)
    {
        combat.TargetEntityId = null;
        combat.LastKnownTargetTile = null;
        combat.TargetIsBuilding = false;
        combat.IsPursuingLastKnownTile = false;
        if (combat.AttackMoveGoal is null)
        {
            unit.ClearPath();
        }
    }

    /// <summary>
    /// The nearest enemy unit in range, or the one already picked for as long as it can still be shot.
    /// </summary>
    private static UnitEntity? AcquireEnemyUnit(
        UnitEntity attacker,
        int? currentTargetId,
        SpatialHash spatialHash,
        List<UnitEntity> candidates,
        VisibilityGrid ownerGrid,
        int milliPerTile)
    {
        spatialHash.QueryCircle(attacker.Pos, attacker.Def.AttackRangeMilli, candidates);

        long rangeSq = (long)attacker.Def.AttackRangeMilli * attacker.Def.AttackRangeMilli;
        UnitEntity? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (candidate.IsDestroyed ||
                candidate.OwnerId == attacker.OwnerId ||
                !attacker.Def.CanHit(candidate.Layer, candidate.Def.ArmorType))
            {
                continue;
            }

            if (!VisionSystem.IsUnitVisibleTo(attacker.OwnerId, ownerGrid, candidate, milliPerTile))
            {
                continue;
            }

            long distSq = attacker.Pos.DistanceSquared(candidate.Pos);
            if (distSq <= rangeSq && candidate.Id == currentTargetId)
            {
                return candidate;
            }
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
        int milliPerTile,
        VisibilityGrid ownerGrid)
    {
        long rangeSq = (long)attacker.Def.AttackRangeMilli * attacker.Def.AttackRangeMilli;
        BuildingEntity? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < buildings.Count; i++)
        {
            var candidate = buildings[i];
            if (candidate.IsDestroyed ||
                candidate.OwnerId == attacker.OwnerId ||
                !attacker.Def.CanHit(TargetLayers.Ground, candidate.Def.ArmorType))
            {
                continue;
            }

            if (!VisionSystem.IsBuildingVisibleTo(attacker.OwnerId, ownerGrid, candidate))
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

    private static Int2 FindClosestFootprintTile(Int2 originTile, Int2 footprint, MilliPos from, int milliPerTile)
    {
        Int2 best = originTile;
        long bestDistSq = long.MaxValue;

        for (int dy = 0; dy < footprint.Y; dy++)
        {
            for (int dx = 0; dx < footprint.X; dx++)
            {
                var tile = new Int2(originTile.X + dx, originTile.Y + dy);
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

    /// <summary>However far that is: the middle of a lake can be a long way from the shore.</summary>
    private static Int2 FindNearestStandableTile(Int2 tile, PlayerMap map) =>
        map.FindNearestPassableTile(tile, IntMath.Max(map.Width, map.Height)) ?? tile;

    private static Int2 PickSpreadGoalTile(Int2 baseGoal, int index, PlayerMap map, HashSet<Int2> taken)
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
