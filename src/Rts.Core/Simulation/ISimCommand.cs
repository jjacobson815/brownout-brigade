using Rts.Core.Math;

namespace Rts.Core.Simulation;

/// <summary>
/// Marker interface for all immutable player/simulation commands drained at tick start.
/// </summary>
public interface ISimCommand
{
    int PlayerId { get; }
}

public sealed record QueueBuildCommand(int PlayerId, string DefId) : ISimCommand;

public sealed record CancelBuildCommand(int PlayerId, string DefId) : ISimCommand;

public sealed record PlaceBuildingCommand(int PlayerId, string DefId, Int2 OriginTile) : ISimCommand;

public sealed record MoveUnitsCommand(int PlayerId, IReadOnlyList<int> UnitIds, Int2 TargetTile) : ISimCommand;

public sealed record AttackTargetCommand(int PlayerId, IReadOnlyList<int> UnitIds, int TargetEntityId) : ISimCommand;
