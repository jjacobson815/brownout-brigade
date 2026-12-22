using Rts.Core.Math;

namespace Rts.Core.Units;

public enum AircraftPhase
{
    /// <summary>On its pad, rearming or waiting for an order.</summary>
    Parked = 0,
    TakingOff = 1,
    /// <summary>Flying to a strike and lining up on it.</summary>
    Inbound = 2,
    /// <summary>Flying straight and level while releasing bombs.</summary>
    BombRun = 3,
    Returning = 4,
    Landing = 5,
    /// <summary>Circling because there is no pad to return to.</summary>
    Holding = 6
}

/// <summary>
/// What a jet has been told to bomb: a ground point (no <paramref name="TargetId"/>) or an enemy entity.
/// </summary>
/// <param name="TargetPos">Where the target was last seen by the jet's owner.</param>
/// <param name="Aim">Where the middle of the bomb stick should land, leading a moving target.</param>
/// <param name="IsTargetLost">True once a unit has slipped into fog; its last seen position is then bombed instead.</param>
/// <param name="ChaseTicks">Ticks spent close to a moving target without getting lined up on it.</param>
public readonly record struct StrikeOrder(
    int? TargetId,
    bool TargetIsBuilding,
    MilliPos TargetPos,
    MilliPos Aim,
    bool IsTargetLost,
    int ChaseTicks)
{
    public static StrikeOrder At(MilliPos point) => new(null, false, point, point, false, 0);

    public static StrikeOrder On(int targetId, bool isBuilding, MilliPos pos) => new(targetId, isBuilding, pos, pos, false, 0);

    public bool IsSameOrderAs(StrikeOrder other) =>
        TargetId == other.TargetId && (TargetId is not null || TargetPos == other.TargetPos);
}

public sealed class AircraftState
{
    public AircraftPhase Phase { get; internal set; }
    public int AltitudeMilli { get; internal set; }
    public int PrevAltitudeMilli { get; internal set; }

    /// <summary>Forward speed in normal flight.</summary>
    public int SpeedMilli { get; internal set; }

    /// <summary>Movement per tick while hovering in to land, when the jet can drift in any direction.</summary>
    internal MilliPos HoverVelocity { get; set; }

    public int Ammo { get; internal set; }
    public int RearmTicks { get; internal set; }

    /// <summary>Ticks to wait on the pad so jets that share an order take off one after another.</summary>
    public int LaunchDelayTicks { get; internal set; }

    public StrikeOrder? Strike { get; internal set; }

    /// <summary>Ticks before the next bomb can be released, in this run or another.</summary>
    public int BombCooldownTicks { get; internal set; }

    /// <summary>The airfield whose pad is reserved for this jet, or null once that airfield is gone.</summary>
    public int? HomeAirfieldId { get; internal set; }
    public int PadIndex { get; internal set; }

    /// <summary>Position of the reserved pad, or of the last one: a jet without a home circles there.</summary>
    public MilliPos HomePos { get; internal set; }

    /// <summary>Ticks spent without a pad to return to.</summary>
    public int HomelessTicks { get; internal set; }
}
