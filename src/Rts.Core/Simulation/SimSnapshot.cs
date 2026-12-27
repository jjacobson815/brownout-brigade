using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Units;
using Rts.Core.Vision;

namespace Rts.Core.Simulation;

public sealed record ProductionQueueSnapshot(
    ProductionTab Tab,
    string? ActiveDefId,
    int ProgressPct,
    int SpentCredits,
    bool IsReady,
    bool IsPausedNoCredits,
    IReadOnlyList<string> QueuedDefIds,
    bool IsWaitingForPad = false);

public sealed record TechItemSnapshot(
    string DefId,
    string DisplayName,
    int Cost,
    int Power,
    bool IsUnlocked,
    ProductionTab Tab);

public sealed record PlayerSnapshot(
    int PlayerId,
    int Credits,
    int PowerProduced,
    int PowerConsumed,
    bool IsLowPower,
    ProductionQueueSnapshot BuildingQueue,
    ProductionQueueSnapshot VehicleQueue,
    IReadOnlyList<TechItemSnapshot> AvailableBuildings,
    IReadOnlyList<TechItemSnapshot> AvailableUnits,
    ProductionQueueSnapshot InfantryQueue,
    bool IsDefeated,
    ProductionQueueSnapshot DefenseQueue,
    ProductionQueueSnapshot AircraftQueue,
    int AircraftCount,
    int AircraftPads);

public sealed record MatchSnapshot(
    MatchPhase Phase,
    int? WinnerPlayerId,
    int? EndedAtTick,
    int? ConcededPlayerId = null);

public sealed record BuildingSnapshot(
    int Id,
    int OwnerId,
    string DefId,
    Int2 OriginTile,
    Int2 Footprint,
    int Hp,
    int MaxHp,
    bool ProvidesBuildRadius,
    bool IsRepairing,
    bool IsRepairPausedNoCredits,
    bool IsProducer,
    bool IsPrimary,
    Int2? RallyPoint,
    bool IsArmed,
    bool IsWeaponOnline,
    int? TargetEntityId,
    Heading AimHeading,
    bool IsRemembered = false);

public sealed record UnitSnapshot(
    int Id,
    int OwnerId,
    string DefId,
    MilliPos PrevPos,
    MilliPos Pos,
    int Hp,
    int MaxHp,
    HarvesterFsmState? HarvesterState,
    int Cargo,
    int CarryCapacity,
    int? TargetEntityId,
    Int2? AttackMoveGoal,
    Heading PrevHeading,
    Heading Heading,
    // Null for units without a weapon to aim.
    Heading? PrevAimHeading,
    Heading? AimHeading,
    int PrevAltitudeMilli,
    int AltitudeMilli,
    AircraftSnapshot? Aircraft,
    IReadOnlyList<QueuedGroundOrderSnapshot>? QueuedOrders = null,
    Int2? QueuedLineActiveMoveGoal = null);

public enum GroundOrderKind { Move = 0, AttackMove = 1, Attack = 2 }

/// <summary>Only the owner (or omniscient snapshot) may see pending ground orders.</summary>
public sealed record QueuedGroundOrderSnapshot(GroundOrderKind Kind, Int2? TargetTile, int? TargetEntityId, long Sequence);

internal readonly record struct QueuedGroundOrder(
    long Sequence, GroundOrderKind Kind, Int2? TargetTile, int? TargetEntityId);

/// <summary>What only the owner of an aircraft knows about it.</summary>
public sealed record AircraftSnapshot(
    AircraftPhase Phase,
    int Ammo,
    int MaxAmmo,
    bool HasPad,
    MilliPos? StrikeAim,
    int? StrikeTargetId);

public sealed record BombSnapshot(
    int Id,
    int OwnerId,
    MilliPos PrevPos,
    MilliPos Pos,
    int PrevAltitudeMilli,
    int AltitudeMilli);

/// <summary>A unit or building that was destroyed this tick. Sold buildings are not reported.</summary>
/// <param name="OriginTile">Corner tile of a building, or the tile a unit was on.</param>
public sealed record DestructionEventSnapshot(
    int EntityId,
    int OwnerId,
    string DefId,
    bool IsBuilding,
    MilliPos Pos,
    Int2 OriginTile,
    int AltitudeMilli,
    Heading Heading,
    Heading AimHeading);

public sealed record OreTileSnapshot(
    Int2 Tile,
    int Amount,
    int MaxAmount);

public sealed record VisibilitySnapshot(
    int Width,
    int Height,
    IReadOnlyList<VisibilityState> States)
{
    public VisibilityState GetState(Int2 tile) =>
        tile.X >= 0 && tile.X < Width && tile.Y >= 0 && tile.Y < Height
            ? States[tile.Y * Width + tile.X]
            : VisibilityState.Unexplored;
}

/// <summary>
/// Immutable read-only simulation snapshot for presentation layers (Godot) and test assertions.
/// </summary>
public sealed record SimSnapshot(
    int CurrentTick,
    int MapWidth,
    int MapHeight,
    int MilliPerTile,
    int BuildRadiusTiles,
    IReadOnlyList<PlayerSnapshot> Players,
    IReadOnlyList<BuildingSnapshot> Buildings,
    IReadOnlyList<UnitSnapshot> Units,
    IReadOnlyList<OreTileSnapshot> OreTiles,
    IReadOnlyList<AttackEventSnapshot> RecentAttacks,
    IReadOnlyList<BombSnapshot> Bombs,
    IReadOnlyList<ExplosionEventSnapshot> RecentExplosions,
    IReadOnlyList<DestructionEventSnapshot> RecentDestructions,
    MatchSnapshot Match,
    int? ViewerPlayerId = null,
    VisibilitySnapshot? Visibility = null,
    MissionSnapshot? Mission = null)
{
    public PlayerSnapshot? GetPlayer(int playerId)
    {
        for (int i = 0; i < Players.Count; i++)
        {
            if (Players[i].PlayerId == playerId) return Players[i];
        }
        return null;
    }
}
