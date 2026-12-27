using Rts.Core.Math;

namespace Rts.Core.Simulation;

/// <summary>
/// Marker interface for all immutable player/simulation commands drained at tick start.
/// </summary>
public interface ISimCommand
{
    int PlayerId { get; }
}

/// <summary>The receiving player accepts the designated opponent's surrender offer.</summary>
public sealed record AcceptConcessionCommand(int PlayerId, int OpponentPlayerId) : ISimCommand;

public sealed record QueueBuildCommand(int PlayerId, string DefId) : ISimCommand;

public sealed record CancelBuildCommand(int PlayerId, string DefId) : ISimCommand;

public sealed record PlaceBuildingCommand(int PlayerId, string DefId, Int2 OriginTile) : ISimCommand;

/// <summary>Move to a tile. Aircraft ignore this; they only fly strikes.</summary>
public sealed record MoveUnitsCommand(int PlayerId, IReadOnlyList<int> UnitIds, Int2 TargetTile) : ISimCommand;

public sealed record AttackTargetCommand(int PlayerId, IReadOnlyList<int> UnitIds, int TargetEntityId) : ISimCommand;

/// <summary>
/// Advance to a tile, stopping to fight anything that comes into weapon range on the way. Aircraft ignore this.
/// </summary>
public sealed record AttackMoveCommand(int PlayerId, IReadOnlyList<int> UnitIds, Int2 TargetTile) : ISimCommand;

/// <summary>A ground order appended to the selected owned units' line of orders.</summary>
public interface IQueuedGroundCommand : ISimCommand
{
    IReadOnlyList<int> UnitIds { get; }
}

public sealed record QueueMoveUnitsCommand(int PlayerId, IReadOnlyList<int> UnitIds, Int2 TargetTile) : IQueuedGroundCommand;
public sealed record QueueAttackMoveCommand(int PlayerId, IReadOnlyList<int> UnitIds, Int2 TargetTile) : IQueuedGroundCommand;
public sealed record QueueAttackTargetCommand(int PlayerId, IReadOnlyList<int> UnitIds, int TargetEntityId) : IQueuedGroundCommand;

/// <summary>
/// Send aircraft to bomb a ground tile, seen or not. Other units ignore it. To bomb an enemy, use
/// <see cref="AttackTargetCommand"/>.
/// </summary>
public sealed record AirStrikeCommand(int PlayerId, IReadOnlyList<int> UnitIds, Int2 TargetTile) : ISimCommand;

/// <summary>
/// Drop all orders. Combat units still defend themselves; harvesters stay put until ordered to move; aircraft return to base.
/// </summary>
public sealed record StopCommand(int PlayerId, IReadOnlyList<int> UnitIds) : ISimCommand;

/// <summary>Remove an owned building for a partial credit refund.</summary>
public sealed record SellBuildingCommand(int PlayerId, int BuildingId) : ISimCommand;

/// <summary>Toggle continuous drip-spend repair on an owned building.</summary>
public sealed record RepairBuildingCommand(int PlayerId, int BuildingId) : ISimCommand;

/// <summary>Set where units completed at an owned production building move to.</summary>
public sealed record SetRallyPointCommand(int PlayerId, int BuildingId, Int2 TargetTile) : ISimCommand;

/// <summary>Make an owned production building the one that spawns completed units of its category.</summary>
public sealed record SetPrimaryBuildingCommand(int PlayerId, int BuildingId) : ISimCommand;

/// <summary>STUB: request a tier upgrade for an owned unit or building. Currently always rejected; see <c>TierSystem</c>.</summary>
public sealed record UpgradeTierCommand(int PlayerId, int EntityId) : ISimCommand;
