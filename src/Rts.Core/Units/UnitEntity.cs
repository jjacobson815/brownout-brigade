using Rts.Core.Math;
using Rts.Core.Progression;
using Rts.Core.Rules;
using Rts.Core.Simulation;

namespace Rts.Core.Units;

public enum HarvesterFsmState
{
    Idle = 0,
    MovingToOre = 1,
    Harvesting = 2,
    ReturningToRefinery = 3,
    Unloading = 4
}

public sealed class HarvesterState
{
    public HarvesterFsmState State { get; internal set; } = HarvesterFsmState.Idle;
    public int Cargo { get; internal set; }
    public Int2? TargetOreTile { get; internal set; }
    public int? TargetRefineryId { get; internal set; }
    public int UnloadTicksRemaining { get; internal set; }
    public int CompletedCycles { get; internal set; }

    /// <summary>Set by a Stop order: the harvester stays put until it is ordered to move.</summary>
    public bool IsHalted { get; internal set; }
}

public sealed class CombatState
{
    public int? TargetEntityId { get; internal set; }
    public int ReloadCooldownTicks { get; internal set; }

    /// <summary>
    /// Where the weapon points, independent of the hull. A turret swings at its turn rate and only fires once on target;
    /// a unit without one aims instantly by turning its whole body.
    /// </summary>
    public Heading AimHeading { get; internal set; } = Heading.South;
    public Heading PrevAimHeading { get; internal set; } = Heading.South;

    /// <summary>Destination of an attack-move in progress, or null.</summary>
    public Int2? AttackMoveGoal { get; internal set; }

    /// <summary>True while an attack-move is paused to fight; the unit resumes toward the goal afterwards.</summary>
    public bool IsAttackMovePaused { get; internal set; }

    /// <summary>True when the active attack-move uses shared group flow-field navigation.</summary>
    public bool AttackMoveUseFlowField { get; internal set; }

    /// <summary>Last observed tile of an explicit attack target, used to pursue into fog before dropping.</summary>
    public Int2? LastKnownTargetTile { get; internal set; }

    /// <summary>True when TargetEntityId refers to an enemy building (live or remembered in fog).</summary>
    public bool TargetIsBuilding { get; internal set; }

    /// <summary>True while pursuing a target's last-known tile after losing direct vision.</summary>
    public bool IsPursuingLastKnownTile { get; internal set; }

    /// <summary>Whether the owner could see the ordered target when the last tick ended, alive or dying.</summary>
    internal bool IsTargetInSight { get; set; }

    /// <summary>
    /// Enemy a turret picked for itself. It stays on that one, because swinging to whichever is nearest each tick could keep
    /// it from ever firing.
    /// </summary>
    internal int? AutoTargetId { get; set; }

    /// <summary>Ticks before looking for a path again after finding none, since a failed search covers the whole map.</summary>
    internal int RepathDelayTicks { get; set; }

    internal void ClearOrders()
    {
        IsTargetInSight = false;
        AutoTargetId = null;
        RepathDelayTicks = 0;
        TargetEntityId = null;
        AttackMoveGoal = null;
        IsAttackMovePaused = false;
        AttackMoveUseFlowField = false;
        LastKnownTargetTile = null;
        TargetIsBuilding = false;
        IsPursuingLastKnownTile = false;
    }
}

/// <summary>
/// Authoritative simulation state for a unit, composing movement, harvester, and combat state.
/// </summary>
public sealed class UnitEntity : ITierable
{
    public int Id { get; }
    public int OwnerId { get; }
    public string DefId { get; }
    public UnitDef Def { get; }
    public MilliPos Pos { get; internal set; }
    public MilliPos PrevPos { get; internal set; }
    public int Hp { get; internal set; }
    public int MaxHp => Def.MaxHp;
    public bool IsDestroyed => Hp <= 0;
    public int Tier { get; internal set; } = TierSystem.BaseTier;

    public List<Int2> Waypoints { get; } = new();
    public int WaypointIndex { get; internal set; }
    public bool HasWaypoints => WaypointIndex < Waypoints.Count;
    public bool HasPath => HasWaypoints || FlowGoalTile.HasValue;
    public bool PathAdjacentToBlockedGoal { get; internal set; }
    public Int2? PathGoalTile { get; internal set; }

    /// <summary>Active shared flow-field destination tile for group movement, or null.</summary>
    public Int2? FlowGoalTile { get; internal set; }

    /// <summary>Goal tile this unit last settled around, enabling outward-wave arrival settling for large groups.</summary>
    public Int2? LastSettledFlowGoal { get; internal set; }

    /// <summary>Consecutive movement ticks without net forward progress toward the active flow step.</summary>
    public int StuckTicks { get; internal set; }

    /// <summary>Position at the start of the previous flow step (post-collision), used for true net progress tracking.</summary>
    internal MilliPos LastFlowTickPos { get; set; }
    internal bool HasLastFlowTickPos { get; set; }

    /// <summary>Which way the hull points: the direction of travel for ground units, the flight direction for aircraft.</summary>
    public Heading Heading { get; internal set; } = Heading.South;
    public Heading PrevHeading { get; internal set; } = Heading.South;

    // Allocated only for units that actually receive a queued order.
    private List<QueuedGroundOrder>? _pendingGroundOrders;
    internal IReadOnlyList<QueuedGroundOrder> PendingGroundOrders =>
        _pendingGroundOrders ?? (IReadOnlyList<QueuedGroundOrder>)Array.Empty<QueuedGroundOrder>();

    public const int MaxPendingGroundOrders = 32;

    internal void EnqueueGroundOrder(QueuedGroundOrder order)
    {
        // Preserve the first 32 pending orders; a full line rejects only the new order.
        if (PendingGroundOrders.Count >= MaxPendingGroundOrders) return;
        (_pendingGroundOrders ??= new()).Add(order);
    }

    internal void RemoveFirstGroundOrder()
    {
        _pendingGroundOrders!.RemoveAt(0);
        if (_pendingGroundOrders.Count == 0) _pendingGroundOrders = null;
    }

    internal void ClearGroundOrders() => _pendingGroundOrders = null;

    public HarvesterState? Harvester { get; }
    public CombatState? Combat { get; }
    public AircraftState? Aircraft { get; }

    /// <summary>False for aircraft on their pad, which can be hit like any ground unit.</summary>
    public bool IsAirborne => Aircraft is { AltitudeMilli: > 0 };
    public TargetLayers Layer => IsAirborne ? TargetLayers.Air : TargetLayers.Ground;

    public UnitEntity(int id, int ownerId, string defId, UnitDef def, MilliPos spawnPos)
    {
        Id = id;
        OwnerId = ownerId;
        DefId = defId;
        Def = def;
        Pos = spawnPos;
        PrevPos = spawnPos;
        Hp = def.MaxHp;

        if (def.CarryCapacity > 0)
        {
            Harvester = new HarvesterState();
        }
        if (def.AttackDamage > 0)
        {
            Combat = new CombatState();
        }
        if (def.Aircraft is { } aircraft)
        {
            // In the air until it is given a pad.
            Aircraft = new AircraftState
            {
                Phase = AircraftPhase.Holding,
                AltitudeMilli = aircraft.CruiseAltitudeMilli,
                PrevAltitudeMilli = aircraft.CruiseAltitudeMilli,
                SpeedMilli = def.SpeedMilliPerTick,
                Ammo = aircraft.MaxAmmo,
                HomePos = spawnPos
            };
        }
    }

    public void SetPath(IReadOnlyList<Int2> waypoints, Int2 goalTile, bool allowAdjacentToBlockedGoal = false)
    {
        Waypoints.Clear();
        for (int i = 0; i < waypoints.Count; i++)
        {
            Waypoints.Add(waypoints[i]);
        }
        WaypointIndex = 0;
        FlowGoalTile = null;
        LastSettledFlowGoal = null;
        StuckTicks = 0;
        PathGoalTile = goalTile;
        PathAdjacentToBlockedGoal = allowAdjacentToBlockedGoal;
    }

    public void SetFlowGoal(Int2 goalTile)
    {
        Waypoints.Clear();
        WaypointIndex = 0;
        PathAdjacentToBlockedGoal = false;
        FlowGoalTile = goalTile;
        PathGoalTile = goalTile;
        LastSettledFlowGoal = null;
        StuckTicks = 0;
        LastFlowTickPos = Pos;
        HasLastFlowTickPos = false;
    }

    public void ClearPath(bool settledAtFlowGoal = false)
    {
        LastSettledFlowGoal = settledAtFlowGoal ? FlowGoalTile : null;
        Waypoints.Clear();
        WaypointIndex = 0;
        FlowGoalTile = null;
        PathGoalTile = null;
        PathAdjacentToBlockedGoal = false;
        StuckTicks = 0;
        HasLastFlowTickPos = false;
    }
}
